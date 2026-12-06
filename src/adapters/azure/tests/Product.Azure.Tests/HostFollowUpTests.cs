using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Telemetry;
using Xunit;

namespace Product.Azure.Tests;

// Wave 4, the list reads and speed slice: the host follow-ups. A request the client canceled is one information line,
// never a server failure; the telemetry lines always name a caller (by hash); Strict-Transport-Security on every https
// answer but a loopback one; /mcp answers 401 to any message before sign-in; the person's local day reaches the tools.
// Wave 7: the measure windows end on the person's day on the web app's REST entry only.
public sealed class HostFollowUpTests
{
    private const string Ping = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";

    // ---- Canceled requests (wave 3 QA: "Unexpected end of request content" was logged as a failure) ----

    [Fact]
    public async Task ARequestTheClientCanceledIsOneInformationLineAndNoFailure()
    {
        var logs = new ListLogger();

        // The body ended early: Kestrel's own 400, answered as 400, logged at information with no stack.
        DefaultHttpContext cut = Context(logs);
        await ProductPipeline.FailureGuard(cut, _ => throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Unexpected end of request content.", StatusCodes.Status400BadRequest));
        Assert.Equal(400, cut.Response.StatusCode);

        // The browser went away: any exception after the abort is the abort's, and nothing is answered.
        DefaultHttpContext gone = Context(logs);
        using var abort = new CancellationTokenSource();
        gone.RequestAborted = abort.Token;
        await abort.CancelAsync();
        await ProductPipeline.FailureGuard(gone, _ => throw new IOException("The client reset the connection."));
        await ProductPipeline.FailureGuard(gone, _ => throw new OperationCanceledException());

        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal(3, logs.Entries.Count(e => e.Level == LogLevel.Information));
        Assert.All(logs.Entries, e => Assert.DoesNotContain("   at ", e.Text, StringComparison.Ordinal));
        Assert.Contains(logs.Entries, e => e.Text.Contains("ended the body of request", StringComparison.Ordinal));
        Assert.Contains(logs.Entries, e => e.Text.Contains("canceled the request", StringComparison.Ordinal));

        // A real failure is still an error with the correlation ID.
        Assert.False(ProductPipeline.ClientWentAway(Context(logs), new InvalidOperationException("A server bug.")));
    }

    // ---- The caller field of the telemetry lines ----

    [Fact]
    public async Task WithoutAConfiguredSaltTheTelemetryStillNamesTheCallerByAHashOfThisProcess()
    {
        var events = new ConcurrentQueue<TelemetryEvent>();
        HostSettings settings = new();
        settings.Settings["Product:TelemetrySalt"] = string.Empty;
        settings.Services = services => services.Replace(ServiceDescriptor.Singleton<ITelemetrySink>(new Recorder(events)));
        await using ProductTestHost host = ProductTestHost.Start(settings);

        Assert.Equal(200, (await host.Post("/mcp", Personas.Emily, Ping)).Status);
        Assert.Equal(200, (await host.Post("/mcp", Personas.Emily, Ping)).Status);
        Assert.Equal(200, (await host.Post("/api/find_applications", Personas.EmilyWeb, "{\"text\":\"crew\"}")).Status);

        TelemetryEvent[] seen = events.ToArray();
        Assert.True(seen.Length >= 3);
        Assert.All(seen, e => Assert.False(string.IsNullOrEmpty(e.CallerHash)));
        Assert.Single(seen.Select(e => e.CallerHash).Distinct());
        Assert.DoesNotContain(seen, e => e.CallerHash!.Contains(Personas.EmilyId, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(host.Logs.Entries, l => l.Contains("No Product:TelemetrySalt is set", StringComparison.Ordinal));
    }

    // ---- Strict-Transport-Security ----

    [Theory]
    [InlineData("https", "product.example.org", null, true)]
    [InlineData("http", "product.example.org", "https", true)]
    [InlineData("http", "product.example.org", null, false)]
    [InlineData("https", "localhost", null, false)]
    [InlineData("http", "127.0.0.1", "https", false)]
    [InlineData("https", "[::1]", null, false)]
    public void EveryHttpsAnswerButALoopbackOneCarriesStrictTransportSecurity(string scheme, string hostName, string? forwarded, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(hostName);
        if (forwarded != null)
        {
            context.Request.Headers["X-Forwarded-Proto"] = forwarded;
        }

        Assert.Equal(expected, ProductPipeline.StrictTransportFor(context.Request, configured: false));

        // A host whose public URL is https outside Development sends it on every answer, as before.
        Assert.True(ProductPipeline.StrictTransportFor(context.Request, configured: true));
    }

    [Fact]
    public async Task ADevelopmentHostBehindAnHttpsFrontEndSendsStrictTransportSecurity()
    {
        await using ProductTestHost host = ProductTestHost.Start();

        HttpCall local = await host.Get("/health/live");
        Assert.Null(local.Header("Strict-Transport-Security"));

        HttpCall fronted = await host.Send(HttpMethod.Get, "/health/live", null, null, request =>
        {
            request.Headers.Host = "product.example.org";
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        });
        Assert.Equal(ProductPipeline.StrictTransportSecurity, fronted.Header("Strict-Transport-Security"));
    }

    // ---- /mcp before sign-in ----

    [Theory]
    [InlineData("core", "{}")]
    [InlineData("sdk", "{}")]
    [InlineData("core", "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}")]
    [InlineData("sdk", "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}")]
    public async Task TheMcpEndpointAnswers401ToAnyMessageBeforeSignIn(string transport, string message)
    {
        var settings = new HostSettings();
        settings.Settings["Product:Mcp:Transport"] = transport;
        await using ProductTestHost host = ProductTestHost.Start(settings);

        HttpCall call = await host.Post("/mcp", null, message, request => request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream"));
        Assert.True(call.Status == 401, transport + ": " + call);
        Assert.StartsWith("Bearer resource_metadata=", call.Header("WWW-Authenticate"), StringComparison.Ordinal);
    }

    // ---- The person's local day ----

    [Fact]
    public async Task ThePersonsLocalDayReachesTheDateTheServerStamps()
    {
        HostSettings settings = new();
        await using ProductTestHost host = ProductTestHost.Start(settings);
        string day = host.Clock.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        HttpCall recorded = await host.Post("/api/record_document_link", Personas.SarahWeb, "{\"businessApplicationId\":\"" + Personas.InspectionScheduler + "\",\"documentTypeKey\":\"wiki-page\","
            + "\"url\":\"https://devops.example.org/field-ops/wiki/inspection-scheduler\",\"clientRequestId\":\"local-day-link-1\"}");
        Assert.True(recorded.Status == 200, recorded + "\n" + host.Logs);
        string link = recorded.Json!["data"]!["documentLinkId"]!.GetValue<string>();

        HttpCall checkedToday = await host.Post("/api/confirm_document_checked", Personas.SarahWeb, "{\"documentLinkId\":\"" + link + "\",\"stillTrue\":true}", request => request.Headers.TryAddWithoutValidation("X-Product-Local-Day", day));
        Assert.True(checkedToday.Status == 200, checkedToday + "\n" + host.Logs);
        Assert.Equal(day, checkedToday.Json!["data"]!["lastCheckedOn"]!.GetValue<string>());
    }

    // Wave 7: the measure windows end on the reader's own day. At 01:30 UTC on 2 Dec it is still the evening of 1 Dec
    // on the US east coast. The web app's call with the person's day gets windows that end on 1 Dec and dayBasis
    // caller; without the header, the UTC day and dayBasis utc. The host passes the header on the person entry only:
    // /mcp (the AI client entry, on either transport) and the REST API from a client that is not the web app answer
    // the UTC day with the header sent. The host code is unchanged; this test proves the wiring end to end.
    [Theory]
    [InlineData("core")]
    [InlineData("sdk")]
    public async Task TheMeasureWindowsEndOnThePersonsDayThroughTheApi(string transport)
    {
        var settings = new HostSettings();
        settings.Settings["Product:Mcp:Transport"] = transport;
        await using ProductTestHost host = ProductTestHost.Start(settings);
        host.Clock.UtcNow = new DateTime(2026, 12, 2, 1, 30, 0, DateTimeKind.Utc);
        const string Evening = "2026-12-01";
        const string UtcDay = "2026-12-02";
        Action<HttpRequestMessage> withDay = request => request.Headers.TryAddWithoutValidation("X-Product-Local-Day", Evening);

        // The web app with the person's day: the windows end on it.
        HttpCall web = await host.Post("/api/get_measures", Personas.JasonWeb, "{}", withDay);
        AssertWindows(web, "caller", Evening, "your calendar day", "REST, web app, with the day");

        // The web app without the header: the UTC day, named as one.
        HttpCall webNoDay = await host.Post("/api/get_measures", Personas.JasonWeb, "{}");
        AssertWindows(webNoDay, "utc", UtcDay, "a UTC day", "REST, web app, no day");

        // A client that is not the web app on the REST API sends the header: the host drops it.
        HttpCall otherClient = await host.Post("/api/get_measures", Personas.Jason, "{}", withDay);
        AssertWindows(otherClient, "utc", UtcDay, "a UTC day", "REST, other client, with the day");

        // An AI client on /mcp sends the header: the host drops it on this transport too.
        string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"get_measures\",\"arguments\":{}}}";
        HttpCall mcp = await host.Post("/mcp", Personas.Jason, body, request =>
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            withDay(request);
        });
        Assert.True(mcp.Status == 200, transport + ": " + mcp);
        string json = mcp.Body.TrimStart().StartsWith('{')
            ? mcp.Body
            : mcp.Body.Split('\n').Select(l => l.TrimEnd('\r')).Single(l => l.StartsWith("data:", StringComparison.Ordinal)).Substring(5);
        JsonNode envelope = JsonNode.Parse(json)!["result"]!["structuredContent"]!;
        AssertEnvelope(envelope, "utc", UtcDay, "a UTC day", transport + ": /mcp, AI client, with the day");
    }

    private static void AssertWindows(HttpCall call, string basis, string end, string words, string what)
    {
        Assert.True(call.Status == 200, what + ": " + call);
        AssertEnvelope(call.Json!, basis, end, words, what);
    }

    private static void AssertEnvelope(JsonNode envelope, string basis, string end, string words, string what)
    {
        Assert.True(envelope["ok"]!.GetValue<bool>(), what + ": " + envelope.ToJsonString());
        JsonNode data = envelope["data"]!;
        Assert.True(basis == data["dayBasis"]!.GetValue<string>(), what + ": " + data["dayBasis"]);
        Assert.Equal(end, data["asOf"]!.GetValue<string>());
        JsonArray windows = data["windows"]!.AsArray();
        Assert.Equal(6, windows.Count);
        Assert.Equal(end, windows[5]!["to"]!.GetValue<string>());
        Assert.Contains("the newest ending " + end + ", " + words, envelope["summary"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // ---- The daily refresh past a store conflict (document 25, B25-27) ----

    // One item of the timer's run meets a key another row holds in the SQLite store: a person's Audit Entry under the key
    // of the review the run would open, as a store written before the engine reserved its keys could hold it (a concurrent
    // writer that wins twice gives the same refusal). The row store's unique key refusal reaches the engine's catch as the
    // in-memory store's does: the run finishes as the engine, reports that item alone as failed with
    // due-state.item-conflict and words that name no key, still opens the other review that is due, and writes its run
    // Audit Entry with the failed item's IDs and code. The next run reports the same one failure and finishes again.
    [Fact]
    public async Task TheTimerRunFinishesWhenOneItemMeetsAStoreConflict()
    {
        await using ProductTestHost host = ProductTestHost.Start();
        IStoreSeeder seeder = host.Get<IStoreSeeder>();
        IRecordStore records = host.Get<IRecordStore>();
        string today = host.Clock.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string stuck = seeder.Seed("review", CanonicalJson.Parse(DoneReview(Personas.InspectionScheduler, today, "REV-0901")));
        string other = seeder.Seed("review", CanonicalJson.Parse(DoneReview(Personas.RoutePlanner, today, "REV-0902")));
        string taken = EngineRuntime.DueStateKeyPrefix + "open-review|" + stuck + "|" + today;
        seeder.Seed("audit-entry", CanonicalJson.Parse("{\"entityName\":\"Intake Request\",\"rowId\":\"fixture-intake-old\",\"operation\":\"create\",\"actor\":\"" + Personas.EmilyId + "\",\"actorKind\":\"person\","
            + "\"clientApp\":\"Product page\",\"occurredOn\":\"2026-11-01T09:00:00Z\",\"correlationId\":\"call-older\",\"requestKey\":\"" + taken + "\"}"));

        RuntimeOutcome run = DueStateRefreshRunner.RunOnce(host.Get<EngineRuntime>(), DueStateRefreshRequest.TimerTrigger, dryRun: false, DueStateRefreshRequest.DefaultMaxItems, null);

        Assert.True(run.Succeeded, run + "\n" + host.Logs);
        Assert.Equal(RuntimeOutcome.Allowed, run.Outcome);
        Assert.Equal(1, Count(run, "failed"));
        Assert.Equal(1, Count(run, "reviewsOpened"));
        AssertConflict(Assert.Single(Js.Member(run.Payload, "failed")!.Items), stuck);
        Assert.DoesNotContain(run.Reasons, r => r.Severity == ReasonSeverity.Error);
        Assert.Contains(run.Reasons, r => r.Code == "due-state.item-failed" && r.Severity == ReasonSeverity.Warning && r.Ref == stuck);
        Assert.All(run.Reasons, r => Assert.DoesNotContain(taken, r.Message, StringComparison.Ordinal));
        Assert.DoesNotContain(taken, Js.Write(run.Payload!), StringComparison.Ordinal);

        // The stuck review opened nothing; the other review that is due opened, as the engine.
        Assert.Equal(new[] { stuck }, records.Query(RowQuery.For("review").Where("businessApplication", Personas.InspectionScheduler)).Select(r => r.Id));
        StoredRow opened = Assert.Single(records.Query(RowQuery.For("review").Where("businessApplication", Personas.RoutePlanner)), r => r.Id != other);
        Assert.Equal("due", opened.Text("statusMeaning"));
        Assert.Equal(today, opened.Text("dueOn"));
        Assert.Equal("engine", opened.Text("performedByActorKind"));

        // The run's Audit Entry, as the engine, names the failed item by IDs and code only. The older row is untouched.
        StoredRow entry = Assert.Single(RunEntries(records));
        Assert.Equal(EngineKeys.EnginePrincipalId, entry.Text("actor"));
        Assert.Equal("engine", entry.Text("actorKind"));
        AssertFailedItem(entry, stuck);
        StoredRow older = Assert.Single(records.Query(RowQuery.For("audit-entry").Where("requestKey", taken)));
        Assert.Equal("person", older.Text("actorKind"));

        // The next run on the same day: the same one failure, and the run finishes again with one more run entry.
        RuntimeOutcome again = DueStateRefreshRunner.RunOnce(host.Get<EngineRuntime>(), DueStateRefreshRequest.TimerTrigger, dryRun: false, DueStateRefreshRequest.DefaultMaxItems, null);
        Assert.True(again.Succeeded, again + "\n" + host.Logs);
        Assert.Equal(1, Count(again, "failed"));
        Assert.Equal(0, Count(again, "reviewsOpened"));
        AssertConflict(Assert.Single(Js.Member(again.Payload, "failed")!.Items), stuck);
        Assert.Equal(2, RunEntries(records).Count);
        Assert.All(RunEntries(records), e => AssertFailedItem(e, stuck));
        Assert.Equal(2, records.Query(RowQuery.For("review").Where("businessApplication", Personas.RoutePlanner)).Count);
    }

    // ---- Helpers ----

    // A done owner check whose next one is due on the given day.
    private static string DoneReview(string application, string nextDueOn, string number)
    {
        return "{\"businessApplication\":\"" + application + "\",\"reviewType\":\"owner-check\",\"status\":\"review-done\",\"statusMeaning\":\"done\",\"trigger\":\"cadence\","
            + "\"dueOn\":\"2025-11-20\",\"doneOn\":\"2025-11-22\",\"reviewer\":\"" + Personas.SarahId + "\",\"nextDueOn\":\"" + nextDueOn + "\",\"recordNumber\":\"" + number + "\"}";
    }

    // A failed item of the refresh's report as an item conflict: the review, the code and the fixed words, which name no
    // key.
    private static void AssertConflict(JsonTreeNode failed, string reviewId)
    {
        Assert.Equal("review", Js.Text(failed, "entity"));
        Assert.Equal(reviewId, Js.Text(failed, "rowId"));
        Assert.Equal("due-state.item-conflict", Js.Text(failed, "code"));
        Assert.Equal("Another write to a row this item writes came first, or another row holds a key it writes, so it was not written. The rest of the run went on.", Js.Text(failed, "message"));
    }

    // The run Audit Entry's failed items: the one review, with entity, row ID and code only, never a message.
    private static void AssertFailedItem(StoredRow runEntry, string reviewId)
    {
        JsonTreeNode item = Assert.Single(Js.Member(runEntry.Column("changedValuesJson"), "failedItems")!.Items);
        Assert.Equal(new[] { "code", "entity", "rowId" }, item.Members.Select(m => m.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("review", Js.Text(item, "entity"));
        Assert.Equal(reviewId, Js.Text(item, "rowId"));
        Assert.Equal("due-state.item-conflict", Js.Text(item, "code"));
    }

    private static List<StoredRow> RunEntries(IRecordStore records)
    {
        return records.Query(RowQuery.For("audit-entry").Where("operation", EngineRuntime.DueStateRunOperation)).ToList();
    }

    private static int Count(RuntimeOutcome outcome, string name)
    {
        JsonTreeNode? value = Js.Member(Js.Member(outcome.Payload, "counts"), name);
        return value != null && value.TryGetInt64(out long n) ? (int)n : -1;
    }

    private static DefaultHttpContext Context(ListLogger logs)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(new LoggerFactory(new[] { logs }));
        services.AddSingleton<IRequestCorrelation>(new RequestCorrelation());
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Request.Path = "/api/list_approvals";
        return context;
    }

    private sealed class Recorder : ITelemetrySink
    {
        private readonly ConcurrentQueue<TelemetryEvent> _events;

        public Recorder(ConcurrentQueue<TelemetryEvent> events)
        {
            _events = events;
        }

        public void Track(TelemetryEvent telemetryEvent)
        {
            _events.Enqueue(telemetryEvent);
        }
    }

    // Every log line at every level, with its level.
    private sealed class ListLogger : ILoggerProvider
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Text)> _entries = new();

        public IReadOnlyList<(LogLevel Level, string Text)> Entries => _entries.ToArray();

        public ILogger CreateLogger(string categoryName)
        {
            return new Logger(this);
        }

        public void Dispose()
        {
        }

        private sealed class Logger : ILogger
        {
            private readonly ListLogger _owner;

            public Logger(ListLogger owner)
            {
                _owner = owner;
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                _owner._entries.Enqueue((logLevel, formatter(state, exception) + (exception == null ? string.Empty : "\n" + exception)));
            }
        }
    }
}
