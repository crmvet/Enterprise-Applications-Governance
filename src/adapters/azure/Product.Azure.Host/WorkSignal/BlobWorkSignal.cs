using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Product.Azure.Stores;

namespace Product.Azure.Host;

/// <summary>
/// The work signals as blobs in the function app's own storage account (<see cref="WorkSignalMode.Blob"/>): one small
/// JSON blob per outbox (<c>approval-outbox.json</c>, <c>notice-outbox.json</c>) in the container the settings name, read
/// and written over the Blob service REST API with the app's managed identity, so the host takes no storage package.
/// A raise is a plain write, which always gives the blob a new ETag; a clear is a conditional write on the ETag the claim
/// read (<c>If-Match</c>), or, for a signal never written, a create that fails when the blob exists
/// (<c>If-None-Match: *</c>). A blob that cannot be read counts as work waiting. The blob holds a state, times, the
/// configuration version number and a salted hash of the runner's object ID; never an ID, a name or a person's text.
/// The log carries the signal's name and the HTTP status only, never the URL or the token.
/// </summary>
public sealed class BlobWorkSignal : IWorkSignal, IDisposable
{
    /// <summary>The Blob service REST API version every request names.</summary>
    public const string ApiVersion = "2023-11-03";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    // A raise runs right after a commit, in the request that made it, so it waits at most this long for each of its two
    // tries, and a try that timed out is not repeated.
    private static readonly TimeSpan RaiseTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TokenMargin = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly string _container;
    private readonly WorkSignalTokenSource _tokens;
    private readonly ILogger _logger;
    private readonly object _tokenGate = new();
    private WorkSignalToken? _token;

    /// <summary>Creates the signals over the storage account the options name.</summary>
    public BlobWorkSignal(WorkSignalOptions options, WorkSignalTokenSource tokens, ILogger<BlobWorkSignal> logger)
        : this(options, tokens, logger, new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
    }

    // Tests give a handler that plays the Blob service.
    internal BlobWorkSignal(WorkSignalOptions options, WorkSignalTokenSource tokens, ILogger logger, HttpMessageHandler handler)
    {
        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        if (!Uri.TryCreate(options.BlobServiceUri, UriKind.Absolute, out Uri? service) || service.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The blob service endpoint is an https URL.", nameof(options));
        }

        if (!IsContainerName(options.Container))
        {
            throw new ArgumentException("The container is a blob container name.", nameof(options));
        }

        _container = service.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" + options.Container;
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _http = new HttpClient(handler ?? throw new ArgumentNullException(nameof(handler))) { Timeout = RequestTimeout };
    }

    /// <inheritdoc />
    public bool Enabled => true;

    /// <summary>True for a blob container name: 3 to 63 lower-case letters, digits and single hyphens, not at either end.</summary>
    public static bool IsContainerName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length < 3 || name.Length > 63 || name[0] == '-' || name[name.Length - 1] == '-' || name.Contains("--", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public void Raise(WorkSignalKind kind)
    {
        byte[] body = WaitingBody(DateTime.UtcNow);
        string outcome = "no answer";
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(RaiseTimeout);
                using HttpRequestMessage request = Put(BlobUri(kind), body, timeout.Token);
                using HttpResponseMessage response = _http.Send(request, timeout.Token);
                if (response.StatusCode == HttpStatusCode.Created)
                {
                    return;
                }

                outcome = "HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // The container is missing (a deployment that predates it): make it, then write again.
                    CreateContainer(timeout.Token);
                    continue;
                }

                if (!Transient(response.StatusCode))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                // Timed out: not tried again, so a commit never waits on storage for long.
                outcome = "timeout";
                break;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A network failure or no token: tried once more, then logged. A raise never throws.
                outcome = exception.GetType().Name;
            }
        }

        _logger.LogWarning(
            "The {Signal} work signal could not be raised ({Outcome}). The work stays in the outbox; a poll runs on the store again at the signal's wake time or after the daily check.",
            WorkSignalKinds.Name(kind),
            outcome);
    }

    /// <inheritdoc />
    public async Task<WorkSignalState> ReadAsync(WorkSignalKind kind, CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = NewRequest(HttpMethod.Get, BlobUri(kind), cancellationToken);
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return WorkSignalState.Absent;
            }

            string? tag = response.Headers.ETag?.ToString();
            if (response.StatusCode != HttpStatusCode.OK || string.IsNullOrEmpty(tag))
            {
                _logger.LogWarning("The {Signal} work signal could not be read (HTTP {Status}); the poll runs on the store.", WorkSignalKinds.Name(kind), (int)response.StatusCode);
                return WorkSignalState.Unreadable;
            }

            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            WorkSignalIdle? idle = ParseIdle(text);
            return idle == null ? WorkSignalState.Waiting(tag) : WorkSignalState.IdleSince(tag, idle);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning("The {Signal} work signal could not be read ({Failure}); the poll runs on the store.", WorkSignalKinds.Name(kind), exception.GetType().Name);
            return WorkSignalState.Unreadable;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryClearAsync(WorkSignalKind kind, string tag, WorkSignalIdle idle, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(tag) || idle == null)
        {
            return false;
        }

        byte[] body = IdleBody(idle);
        try
        {
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                using HttpRequestMessage request = Put(BlobUri(kind), body, cancellationToken);
                if (string.Equals(tag, WorkSignalState.AbsentTag, StringComparison.Ordinal))
                {
                    request.Headers.TryAddWithoutValidation("If-None-Match", "*");
                }
                else
                {
                    request.Headers.TryAddWithoutValidation("If-Match", tag);
                }

                using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Created)
                {
                    return true;
                }

                if (response.StatusCode == HttpStatusCode.NotFound && attempt == 1 && string.Equals(tag, WorkSignalState.AbsentTag, StringComparison.Ordinal))
                {
                    CreateContainer(cancellationToken);
                    continue;
                }

                // 412 or 409: a raise changed the signal after the claim read it, so it stays raised.
                return false;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning("The {Signal} work signal could not be cleared ({Failure}); the next poll runs on the store.", WorkSignalKinds.Name(kind), exception.GetType().Name);
        }

        return false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _http.Dispose();
    }

    // The blob's text for a raise.
    internal static byte[] WaitingBody(DateTime raisedOnUtc)
    {
        var json = new JsonObject
        {
            ["state"] = "waiting",
            ["raisedOn"] = Text(raisedOnUtc),
        };
        return Encoding.UTF8.GetBytes(json.ToJsonString());
    }

    // The blob's text for a clear.
    internal static byte[] IdleBody(WorkSignalIdle idle)
    {
        var json = new JsonObject
        {
            ["state"] = "idle",
            ["clearedOn"] = Text(idle.ClearedOnUtc),
            ["wakeAt"] = idle.WakeAtUtc.HasValue ? Text(idle.WakeAtUtc.Value) : null,
            ["configurationVersion"] = idle.ConfigurationVersion,
            ["runner"] = idle.RunnerHash,
        };
        return Encoding.UTF8.GetBytes(json.ToJsonString());
    }

    // The idle record of a blob's text, or null for anything else: a raised signal, or text this build cannot read, which
    // counts as work waiting.
    internal static WorkSignalIdle? ParseIdle(string? text)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text) || JsonNode.Parse(text) is not JsonObject json || json["state"]?.GetValue<string>() != "idle")
            {
                return null;
            }

            string? cleared = json["clearedOn"]?.GetValue<string>();
            string? wake = json["wakeAt"]?.GetValue<string>();
            string? runner = json["runner"]?.GetValue<string>();
            int? version = json["configurationVersion"]?.GetValue<int>();
            if (cleared == null || runner == null || !version.HasValue || !TryTime(cleared, out DateTime clearedOn))
            {
                return null;
            }

            DateTime? wakeAt = null;
            if (wake != null)
            {
                if (!TryTime(wake, out DateTime parsed))
                {
                    return null;
                }

                wakeAt = parsed;
            }

            return new WorkSignalIdle(clearedOn, wakeAt, version.Value, runner);
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static string Text(DateTime utc)
    {
        return utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
    }

    private static bool TryTime(string text, out DateTime value)
    {
        bool ok = DateTime.TryParseExact(text, "yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value);
        value = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return ok;
    }

    private static bool Transient(HttpStatusCode status)
    {
        int code = (int)status;
        return code >= 500 || status == HttpStatusCode.RequestTimeout || status == HttpStatusCode.TooManyRequests;
    }

    private Uri BlobUri(WorkSignalKind kind)
    {
        return new Uri(_container + "/" + WorkSignalKinds.Name(kind) + ".json");
    }

    // Makes the container: created, or there already. Anything else is left to the caller's next write to report.
    private void CreateContainer(CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = NewRequest(HttpMethod.Put, new Uri(_container + "?restype=container"), cancellationToken);
        request.Content = new ByteArrayContent(Array.Empty<byte>());
        using HttpResponseMessage response = _http.Send(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Created && response.StatusCode != HttpStatusCode.Conflict)
        {
            _logger.LogWarning("The work signals' container could not be made (HTTP {Status}).", (int)response.StatusCode);
        }
    }

    private HttpRequestMessage Put(Uri uri, byte[] body, CancellationToken cancellationToken)
    {
        HttpRequestMessage request = NewRequest(HttpMethod.Put, uri, cancellationToken);
        request.Headers.TryAddWithoutValidation("x-ms-blob-type", "BlockBlob");
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    private HttpRequestMessage NewRequest(HttpMethod method, Uri uri, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(cancellationToken));
        request.Headers.TryAddWithoutValidation("x-ms-version", ApiVersion);
        request.Headers.TryAddWithoutValidation("x-ms-date", DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture));
        return request;
    }

    // The token, from the source when there is none yet or it ends within five minutes.
    private string Token(CancellationToken cancellationToken)
    {
        lock (_tokenGate)
        {
            if (_token == null || _token.ExpiresOn - TokenMargin <= DateTimeOffset.UtcNow)
            {
                _token = _tokens(cancellationToken);
            }

            return _token.Value;
        }
    }
}
