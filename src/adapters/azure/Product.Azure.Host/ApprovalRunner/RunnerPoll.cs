using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Telemetry;

namespace Product.Azure.Host;

/// <summary>Endpoint metadata: a claims route of the approval runner that a work signal may answer while idle.</summary>
internal sealed class WorkSignalPoll
{
    public WorkSignalPoll(WorkSignalKind kind)
    {
        Kind = kind;
    }

    public WorkSignalKind Kind { get; }
}

/// <summary>What an idle poll answers with: no store was read for it.</summary>
internal sealed class IdleClaim
{
    public IdleClaim(DateTime now, int configurationVersion, int leaseSeconds)
    {
        Now = now;
        ConfigurationVersion = configurationVersion;
        LeaseSeconds = leaseSeconds;
    }

    public DateTime Now { get; }

    public int ConfigurationVersion { get; }

    public int LeaseSeconds { get; }
}

/// <summary>
/// One poll of a runner's claims route with the work signals (demo idle cost, 2026-12-11; <c>WorkSignal.cs</c> in the
/// store library has the rules). The order, which keeps the security posture and never loses work:
/// <list type="number">
/// <item>Authorization runs before the route, on the token alone: a caller without an app-only token holding the
/// <c>Approval.Write</c> app role gets 403 and the signal is never read. The caller context middleware reads no store for
/// these routes when a signal is on (it defers the store call context and the request count to the route).</item>
/// <item>The route reads the signal (<see cref="Start"/>), before anything reads the outbox.</item>
/// <item>The poll is answered from the signal alone (<see cref="Idle"/>) only when the signal is idle and its wake time has
/// not come, the routes are on, the body is a valid claim, and the caller is the runner the signal was cleared for (the
/// salted hash of its object ID): a claim that ran on the store resolved that caller as the approval runner against the
/// configuration in force. Any other caller, a grant's holder or not, goes on to the store, where today's checks decide.
/// The idle answer is the empty claim the store would give: no items, nothing about pending work.</item>
/// <item>Otherwise the poll goes on to the store as before (<see cref="GoOnToTheStore"/>): the deferred store call
/// context, the request count, the configuration in force, the runner's Workload Grant, the claim.</item>
/// <item>A claim that leased nothing and saw every claimable row clears the signal (<see cref="Clear"/>), with a
/// conditional write on the tag read in step 2: a raise after that read changes the tag, so the clear fails and the
/// signal stays raised. The idle record wakes at the earliest lease end, request expiry or the idle cap.</item>
/// </list>
/// </summary>
internal sealed class RunnerPoll : IDisposable
{
    // The salt of the runner's hash in an idle signal. It hides the object ID; it is not a secret.
    private const string RunnerSalt = "work-signal-runner";

    private readonly HttpContext _context;
    private readonly IWorkSignal _signal;
    private IDisposable? _scope;

    private RunnerPoll(HttpContext context, WorkSignalKind kind, IWorkSignal signal, WorkSignalState state)
    {
        _context = context;
        Kind = kind;
        _signal = signal;
        State = state;
    }

    public WorkSignalKind Kind { get; }

    // The signal as the poll read it, before the claim read the outbox.
    public WorkSignalState State { get; }

    /// <summary>
    /// True when the caller context middleware leaves the store to the route: the route is a claims poll and a work
    /// signal is on. Reads no store.
    /// </summary>
    public static bool DefersStore(HttpContext context)
    {
        return context.GetEndpoint()?.Metadata.GetMetadata<WorkSignalPoll>() != null
            && context.RequestServices.GetService<IWorkSignal>() is { Enabled: true };
    }

    /// <summary>The runner's hash an idle signal keeps: never the object ID itself.</summary>
    public static string RunnerHash(string objectId)
    {
        return TelemetryEvent.HashCaller(objectId, RunnerSalt);
    }

    /// <summary>Reads the signal. With no signal on, the poll goes on to the store as before.</summary>
    public static async Task<RunnerPoll> Start(HttpContext context, WorkSignalKind kind)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        IWorkSignal signal = context.RequestServices.GetService<IWorkSignal>() ?? NoWorkSignal.Instance;
        WorkSignalState state = signal.Enabled ? await signal.ReadAsync(kind, context.RequestAborted).ConfigureAwait(false) : WorkSignalState.Unreadable;
        return new RunnerPoll(context, kind, signal, state);
    }

    /// <summary>
    /// The idle answer's facts when the signal may answer this poll; null when the poll goes on to the store. Reads no
    /// store: the options, the engine clock and the request body only. The body is buffered, so the store path reads it
    /// again.
    /// </summary>
    public async Task<IdleClaim?> Idle(string[] members)
    {
        WorkSignalIdle? idle = State.Idle;
        CallerClaims? caller = ProductRequest.Caller(_context);
        if (!_signal.Enabled || idle == null || caller == null || !caller.IsAppOnly || string.IsNullOrEmpty(caller.ObjectId))
        {
            return null;
        }

        IServiceProvider services = _context.RequestServices;
        ApprovalRunnerOptions options = services.GetService<IOptions<ApprovalRunnerOptions>>()?.Value ?? new ApprovalRunnerOptions();
        DateTime now = CallerFacts.Utc(services.GetRequiredService<IEngineClock>().UtcNow);
        if (!options.Enabled || !idle.HoldsAt(now) || !string.Equals(idle.RunnerHash, RunnerHash(caller.ObjectId), StringComparison.Ordinal))
        {
            return null;
        }

        _context.Request.EnableBuffering();
        string? text = await HttpJson.ReadBody(_context, services.GetRequiredService<IOptions<ProductHostOptions>>().Value.MaxRequestBytes).ConfigureAwait(false);
        _context.Request.Body.Position = 0;
        if (text == null || !HttpJson.IsJson(_context.Request.ContentType) || !CanonicalJson.TryParse(text, out JsonTreeNode? body, out _) || body.Kind != JsonTreeKind.Object)
        {
            return null;
        }

        foreach (KeyValuePair<string, JsonTreeNode> member in body.Members)
        {
            if (Array.IndexOf(members, member.Key) < 0)
            {
                return null;
            }
        }

        if (!ApprovalRunnerEndpoints.WholeNumber(body, "max", out long? max) || (max.HasValue && max.Value < 1)
            || !ApprovalRunnerEndpoints.WholeNumber(body, "leaseSeconds", out long? lease)
            || (lease.HasValue && (lease.Value < ApprovalRunnerOptions.MinLeaseSeconds || lease.Value > ApprovalRunnerOptions.MaxLeaseSeconds)))
        {
            // The store path answers the body's error, as before.
            return null;
        }

        return new IdleClaim(now, idle.ConfigurationVersion, (int)(lease ?? options.DefaultLeaseSeconds));
    }

    /// <summary>
    /// The poll goes on to the store: the store call context and the request count the middleware deferred, then the
    /// route's own checks. False when the caller passed its request limit (the 429 is written). Not an async method on
    /// purpose: the store call context is an async local, so it is entered here, in the route's own flow, and stays
    /// entered until the poll is disposed.
    /// </summary>
    public Task<bool> GoOnToTheStore()
    {
        _scope = ProductRequest.EnterDeferredCallContext(_context);
        return _scope == null ? Task.FromResult(true) : CallerRequestLimitMiddleware.CountDeferred(_context);
    }

    /// <summary>
    /// After a claim on the store that leased nothing and saw every claimable row: the signal goes idle until wakeAt (the
    /// earliest lease end or request expiry, if any) or the idle cap, whichever comes first, unless a raise came in since
    /// the poll read it. Never throws.
    /// </summary>
    public async Task Clear(ApprovalRunnerEndpoints.RunnerCall call, DateTime? wakeAt)
    {
        CallerClaims? caller = ProductRequest.Caller(_context);
        if (!_signal.Enabled || State.Tag == null || caller == null || string.IsNullOrEmpty(caller.ObjectId))
        {
            return;
        }

        WorkSignalOptions options = _context.RequestServices.GetService<IOptions<WorkSignalOptions>>()?.Value ?? new WorkSignalOptions();
        DateTime cap = call.Now.AddMinutes(options.MaxIdleMinutes);
        DateTime wake = wakeAt.HasValue && wakeAt.Value < cap ? wakeAt.Value : cap;
        if (wake <= call.Now)
        {
            // Something is due already (a lease ran out that this claim could not take): the next poll runs on the store.
            return;
        }

        var idle = new WorkSignalIdle(call.Now, wake, call.Snapshot.VersionNumber, RunnerHash(caller.ObjectId));
        bool cleared = await _signal.TryClearAsync(Kind, State.Tag, idle, CancellationToken.None).ConfigureAwait(false);
        if (cleared)
        {
            call.Logger.LogInformation("The {Signal} work signal is idle until {WakeAt:O}: polls until then answer from the signal and open no store.", WorkSignalKinds.Name(Kind), wake);
        }
        else
        {
            call.Logger.LogInformation("The {Signal} work signal changed during the claim, so it stays raised and the next poll runs on the store.", WorkSignalKinds.Name(Kind));
        }
    }

    public void Dispose()
    {
        _scope?.Dispose();
        _scope = null;
    }
}
