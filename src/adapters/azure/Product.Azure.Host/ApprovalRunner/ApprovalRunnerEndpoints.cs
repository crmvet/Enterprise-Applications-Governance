using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Product.Azure.Stores;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Runtime.Snapshots;
using Product.Mcp.Core.Backend.InProcess;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Envelope;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// The approval runner's routes over the approval outbox. The runner pulls: it claims pending items with a lease, sends
/// one approval card per item, reports the card as sent, and gives an item back when it cannot send or wait. The answer
/// goes to <c>POST /engine/v1/approval-records/{id}/outcome</c>, where the engine records and counts it.
/// <para>
/// Every route takes only an app-only token with the <c>Approval.Write</c> app role (the approval writer policy), and
/// each handler resolves the caller against the configuration in force: only a workload holding a current approval
/// writer Workload Grant is the approval runner. A person, an AI client, a pipeline and an agent identity get 403.
/// </para>
/// </summary>
public static class ApprovalRunnerEndpoints
{
    /// <summary>The members a claim may name.</summary>
    internal static readonly string[] ClaimMembers = { "max", "leaseSeconds" };

    /// <summary>The members of a sent report, all required.</summary>
    internal static readonly string[] SentMembers = { "claimId", "cardRef", "runnerRunUrl" };

    /// <summary>The members of a release, all required.</summary>
    internal static readonly string[] ReleaseMembers = { "claimId", "reason" };

    /// <summary>Why a runner gives an item back. A closed list, so nothing a person wrote reaches the log.</summary>
    internal static readonly string[] ReleaseReasons = { "timeout", "send-failed", "no-approvers", "outcome-refused", "other" };

    internal const int MaxClaimIdLength = 64;
    internal const int MaxCardRefLength = 400;
    internal const int MaxRunUrlLength = 2048;

    // Candidates read per claim beyond the items it may return, so rows that settle on the way do not starve it.
    private const int CandidateSlack = 50;

    /// <summary>
    /// <c>POST /engine/v1/approval-runner/claims</c>: leases up to <c>max</c> pending items. With a work signal on, a poll
    /// the signal answers as idle opens no store and gives the same empty claim (<see cref="RunnerPoll"/> has the order of
    /// the checks: the role is checked on the token before the signal is read).
    /// </summary>
    public static async Task HandleClaims(HttpContext context)
    {
        using RunnerPoll poll = await RunnerPoll.Start(context, WorkSignalKind.Approval).ConfigureAwait(false);
        IdleClaim? idle = await poll.Idle(ClaimMembers).ConfigureAwait(false);
        if (idle != null)
        {
            await AnswerIdle(context, idle).ConfigureAwait(false);
            return;
        }

        if (!await poll.GoOnToTheStore().ConfigureAwait(false))
        {
            return;
        }

        RunnerCall? call = await Begin(context, ClaimMembers, Array.Empty<string>()).ConfigureAwait(false);
        if (call == null)
        {
            return;
        }

        if (!WholeNumber(call.Body, "max", out long? maxValue) || (maxValue.HasValue && maxValue.Value < 1))
        {
            await call.Fail(new McpError(McpErrorCodes.Validation, "max is a whole number of 1 or more.", "max")).ConfigureAwait(false);
            return;
        }

        if (!WholeNumber(call.Body, "leaseSeconds", out long? leaseValue)
            || (leaseValue.HasValue && (leaseValue.Value < ApprovalRunnerOptions.MinLeaseSeconds || leaseValue.Value > ApprovalRunnerOptions.MaxLeaseSeconds)))
        {
            await call.Fail(new McpError(McpErrorCodes.Validation, "leaseSeconds is a whole number from " + ApprovalRunnerOptions.MinLeaseSeconds + " to " + ApprovalRunnerOptions.MaxLeaseSeconds + ".", "leaseSeconds")).ConfigureAwait(false);
            return;
        }

        int max = (int)Math.Min(maxValue ?? call.Options.MaxClaim, call.Options.MaxClaim);
        int lease = (int)(leaseValue ?? call.Options.DefaultLeaseSeconds);
        IServiceProvider services = context.RequestServices;
        EngineRuntime runtime = services.GetRequiredService<EngineRuntime>();
        IConfigurationStore configuration = services.GetRequiredService<IConfigurationStore>();
        IRecordStore records = services.GetRequiredService<IRecordStore>();
        CompiledSnapshot snapshot = call.Snapshot;

        // Step-up sign-in on (D-38; document 26, B26-17): a person answers only on the decision page, so each item tells the
        // runner to send a link-only notification there, never an answerable card.
        ProductStepUpOptions stepUp = services.GetService<IOptions<ProductWebAppOptions>>()?.Value.StepUp ?? new ProductStepUpOptions();
        bool linkOnly = stepUp.Mode != ProductStepUpMode.Off;
        var cards = new ApprovalRequestCards(
            records,
            snapshot,
            version => runtime.Cache.LoadVersion(configuration, snapshot.ConfigurationSetKey, version).Snapshot,
            services.GetRequiredService<InProcessBackend>().Options.RecordUrlBase,
            linkOnly);

        // First the engine brings the due approvals up to date, as the approval runner: it expires what passed its
        // Expires On, cancels what a settled decision still holds open, opens the restarts, and moves a request nobody it
        // asked can answer any more to someone who can (document 23, P08 step 3; document 25, B25-26), so no card goes
        // to a person who can no longer act. Its own commits settle and add the outbox rows (a move settles the old row
        // as canceled and opens the new one in the same commit), so the claim below sees the result.
        var refresh = new ApprovalRefresh(runtime, call.Identity, call.Logger, records);
        refresh.Due(call.Options.MaxRefresh);

        // A demo install with a presenter (wave 10, W10-02): only the requests of a decision a demo operator asked live get
        // a card, and each asks the presenter for the persona it stands for. The rest settle here with no card and stay
        // open on the decision page.
        DemoPresenter? presenter = DemoPresenter.Of(services);
        int notLive = 0;
        int noPersona = 0;

        var items = new List<JsonTreeNode>();
        int settled = 0;
        IReadOnlyList<ApprovalOutboxItem> candidates = call.Outbox.Candidates(call.Now, max + CandidateSlack);
        foreach (ApprovalOutboxItem candidate in candidates)
        {
            if (items.Count >= max)
            {
                break;
            }

            StoredRow? record = records.Get("approval-record", candidate.ApprovalRecordId);
            StoredRow? decision = record == null ? null : records.Get("decision", record.Text("decision") ?? candidate.DecisionId);
            string? state = ApprovalRequestCards.SettledState(record, decision, call.Now);
            if (state != null)
            {
                // A record the engine still holds pending (the refresh above stopped at its batch, say) is brought up to
                // date by the engine now; its commit settles the row. The settle below changes nothing then, and stops
                // the card in any case.
                if (decision != null && string.Equals(record?.Text("outcomeMeaning"), "pending", StringComparison.Ordinal))
                {
                    refresh.Decision(decision.Id);
                }

                call.Outbox.Settle(candidate.ApprovalRecordId, state, call.Now);
                settled++;
                continue;
            }

            DemoPresenterCard? demo = null;
            if (presenter != null)
            {
                bool live = presenter.AsksPresenter(records, call.Outbox, record!);
                ProductDemoPersona? persona = live ? presenter.StandsFor(records, snapshot.Snapshot, record!) : null;
                if (persona == null)
                {
                    // No card: a story request, one asked before the presenter's start, or one no demo persona stands for.
                    // Cancelled is the outbox's state for "no card is needed"; the Approval Record stays pending.
                    if (call.Outbox.Settle(candidate.ApprovalRecordId, ApprovalOutboxStates.Cancelled, call.Now))
                    {
                        if (live)
                        {
                            noPersona++;
                        }
                        else
                        {
                            notLive++;
                        }
                    }

                    continue;
                }

                demo = new DemoPresenterCard(presenter.ObjectId, persona);
            }

            ApprovalOutboxItem? claimed = call.Outbox.TryClaim(candidate, NewClaimId(), call.Now, TimeSpan.FromSeconds(lease), call.Options.MaxAttempts);
            if (claimed != null)
            {
                items.Add(cards.Item(claimed, record!, decision!, call.Now, demo));
            }
        }

        if (presenter != null && notLive + noPersona > 0)
        {
            call.Logger.LogInformation(
                "Demo install with a presenter: {NotLive} request(s) were not asked live through the persona switch after the presenter's start, and {NoPersona} ask no demo persona, so they got no card; their outbox rows are settled as cancelled and the requests stay open on the decision page.",
                notLive,
                noPersona);
        }

        call.Logger.LogInformation(
            "Approval runner claimed {Claimed} item(s) for {LeaseSeconds} seconds; {Settled} item(s) needed no card. The refresh brought {Decisions} decision(s) up to date: {Expired} record(s) expired, {Cancelled} canceled, {Opened} opened, {Moved} of them asked again because nobody first asked can answer any more.",
            items.Count,
            lease,
            settled,
            refresh.Decisions,
            refresh.Expired,
            refresh.Cancelled,
            refresh.Opened,
            refresh.Moved);

        // Nothing leased, every claimable row seen and the refresh done: the signal goes idle until a lease ends, a request
        // expires or the idle cap, unless a raise came in since the poll read it.
        if (items.Count == 0 && candidates.Count < max + CandidateSlack && refresh.Complete)
        {
            await poll.Clear(call, NextWake(call, records)).ConfigureAwait(false);
        }

        (JsonTreeNode data, string summary) = ClaimAnswer(items, lease, linkOnly, refresh.Summary(), presenter, notLive, noPersona);
        await call.Succeed(data, summary).ConfigureAwait(false);
    }

    // The claim's answer, the same for a claim on the store and an idle poll: an idle poll is a claim that leased nothing.
    private static (JsonTreeNode Data, string Summary) ClaimAnswer(IReadOnlyList<JsonTreeNode> items, int lease, bool linkOnly, JsonTreeNode refresh, DemoPresenter? presenter, int notLive, int noPersona)
    {
        JsonTreeNode data = Js.Obj(
            ("items", Js.Arr(items)),
            ("leaseSeconds", JsonTreeNode.FromInt64(lease)),
            ("delivery", JsonTreeNode.FromString(linkOnly ? ApprovalRequestCards.LinkOnlyDelivery : ApprovalRequestCards.CardDelivery)),
            ("refresh", refresh),
            ("demoPresenter", presenter == null ? null : Js.Obj(
                ("notAskedLive", JsonTreeNode.FromInt64(notLive)),
                ("noPersona", JsonTreeNode.FromInt64(noPersona)))));
        string summary = items.Count == 0
            ? "No approval request is waiting for a card."
            : items.Count.ToString(CultureInfo.InvariantCulture) + (items.Count == 1 ? " approval request is" : " approval requests are") + " claimed for " + lease.ToString(CultureInfo.InvariantCulture) + " seconds. "
                + (linkOnly
                    ? "Step-up sign-in is on: send each person a notification that links to the decision page, never an answerable card, then report it as sent. The answer comes from the page."
                    : "Send one card for each, then report it as sent.");
        if (presenter != null)
        {
            summary += " Demo install: each card asks the demo presenter for the persona it names" + (notLive + noPersona > 0
                ? ", and " + (notLive + noPersona).ToString(CultureInfo.InvariantCulture) + " request(s) not asked live got no card and stay open on the decision page."
                : ".");
        }

        return (data, summary);
    }

    // An idle poll (RunnerPoll): the empty claim, from the options and the signal alone. No store is read.
    private static Task AnswerIdle(HttpContext context, IdleClaim idle)
    {
        IServiceProvider services = context.RequestServices;
        ProductStepUpOptions stepUp = services.GetService<IOptions<ProductWebAppOptions>>()?.Value.StepUp ?? new ProductStepUpOptions();
        (JsonTreeNode data, string summary) = ClaimAnswer(Array.Empty<JsonTreeNode>(), idle.LeaseSeconds, stepUp.Mode != ProductStepUpMode.Off, ApprovalRefresh.SummaryOf(0, 0, 0, 0, 0), DemoPresenter.Of(services), 0, 0);
        services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApprovalRunnerEndpoints).FullName!)
            .LogDebug("Approval runner poll answered from the idle work signal; no store was opened.");
        return HttpJson.Write(context, StatusCodes.Status200OK, Envelope.Success(data, summary, idle.Now, idle.ConfigurationVersion, ProductRequest.CorrelationId(context)));
    }

    // When a poll must run on the store again with no raise: the earliest lease end of a claimed row, or the earliest
    // Expires On of a pending Approval Record (the claim's refresh expires it and opens its restart). Null when neither.
    private static DateTime? NextWake(RunnerCall call, IRecordReader records)
    {
        DateTime? wake = call.Outbox.EarliestLeaseEnd();
        foreach (StoredRow record in records.Query(RowQuery.For("approval-record").Where("outcomeMeaning", "pending")))
        {
            DateTime? expires = RecordEndpoints.Moment(record.Text("expiresOn"));
            if (expires.HasValue && (!wake.HasValue || expires.Value < wake.Value))
            {
                wake = expires;
            }
        }

        return wake;
    }

    /// <summary><c>POST /engine/v1/approval-runner/items/{id}/sent</c>: the card for a claimed item went out.</summary>
    public static async Task HandleSent(HttpContext context)
    {
        RunnerCall? call = await Begin(context, SentMembers, SentMembers).ConfigureAwait(false);
        if (call == null)
        {
            return;
        }

        string id = RouteId(context);
        string claimId = Js.Text(call.Body, "claimId")!;
        string cardRef = Js.Text(call.Body, "cardRef")!;
        string runUrl = Js.Text(call.Body, "runnerRunUrl")!;
        McpError? problem = CheckId(id) ?? CheckClaimId(claimId);
        if (problem == null && cardRef.Length > MaxCardRefLength)
        {
            problem = new McpError(McpErrorCodes.Validation, "cardRef is at most " + MaxCardRefLength + " characters.", "cardRef");
        }

        if (problem == null && (runUrl.Length > MaxRunUrlLength || !Uri.TryCreate(runUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            problem = new McpError(McpErrorCodes.Validation, "runnerRunUrl is an https URL of at most " + MaxRunUrlLength + " characters.", "runnerRunUrl");
        }

        if (problem != null)
        {
            await call.Fail(problem).ConfigureAwait(false);
            return;
        }

        ApprovalOutboxResult result = call.Outbox.MarkSent(id, claimId, cardRef, runUrl, call.Now);
        switch (result.Kind)
        {
            case ApprovalOutboxResultKind.NotFound:
                await call.Fail(new McpError(McpErrorCodes.NotFound, "No approval request " + id + " is in the outbox.", "id")).ConfigureAwait(false);
                return;
            case ApprovalOutboxResultKind.StaleClaim:
                await call.Fail(StaleClaim(id, result.Item)).ConfigureAwait(false);
                return;
        }

        bool repeated = result.Kind == ApprovalOutboxResultKind.Repeated;
        JsonTreeNode data = Js.Obj(
            ("approvalRecordId", JsonTreeNode.FromString(id)),
            ("state", JsonTreeNode.FromString(result.Item!.State)),
            ("repeated", JsonTreeNode.FromBoolean(repeated)));
        await call.Succeed(data, repeated ? "This card was reported as sent before, so nothing changed." : "The card is recorded as sent. Post the answer to the approval outcome endpoint when it comes.").ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /engine/v1/approval-runner/items/{id}/release</c>: gives a claimed item back. It is pending again with one
    /// more attempt, or failed once it has used its attempts.
    /// </summary>
    public static async Task HandleRelease(HttpContext context)
    {
        RunnerCall? call = await Begin(context, ReleaseMembers, ReleaseMembers).ConfigureAwait(false);
        if (call == null)
        {
            return;
        }

        string id = RouteId(context);
        string claimId = Js.Text(call.Body, "claimId")!;
        string reason = Js.Text(call.Body, "reason")!;
        McpError? problem = CheckId(id) ?? CheckClaimId(claimId);
        if (problem == null && Array.IndexOf(ReleaseReasons, reason) < 0)
        {
            problem = new McpError(McpErrorCodes.Validation, "reason is one of " + string.Join(", ", ReleaseReasons) + ".", "reason");
        }

        if (problem != null)
        {
            await call.Fail(problem).ConfigureAwait(false);
            return;
        }

        ApprovalOutboxResult result = call.Outbox.Release(id, claimId, call.Now, call.Options.MaxAttempts);
        switch (result.Kind)
        {
            case ApprovalOutboxResultKind.NotFound:
                await call.Fail(new McpError(McpErrorCodes.NotFound, "No approval request " + id + " is in the outbox.", "id")).ConfigureAwait(false);
                return;
            case ApprovalOutboxResultKind.StaleClaim:
                await call.Fail(StaleClaim(id, result.Item)).ConfigureAwait(false);
                return;
        }

        ApprovalOutboxItem item = result.Item!;
        call.Logger.LogInformation("Approval runner released {ApprovalRecordId} ({Reason}); attempts {Attempts}, now {State}.", id, reason, item.Attempts, item.State);
        JsonTreeNode data = Js.Obj(
            ("approvalRecordId", JsonTreeNode.FromString(id)),
            ("state", JsonTreeNode.FromString(item.State)),
            ("attempts", JsonTreeNode.FromInt64(item.Attempts)));
        string summary = item.State == ApprovalOutboxStates.Failed
            ? "The request is given back and has used its attempts, so it is failed: an admin looks at it. No new card goes out for it."
            : "The request is given back and waits for the next claim.";
        await call.Succeed(data, summary).ConfigureAwait(false);
    }

    // ---- Shared (the notice routes use the same call and checks; NoticeRunnerEndpoints) ----

    internal sealed class RunnerCall
    {
        private readonly HttpContext _context;
        private readonly ContractSet _contracts;

        public RunnerCall(HttpContext context, ContractSet contracts, JsonTreeNode body, CompiledSnapshot snapshot, DateTime now, ApprovalRunnerOptions options, ApprovalOutbox outbox, ILogger logger, CallerIdentity identity)
        {
            _context = context;
            _contracts = contracts;
            Body = body;
            Snapshot = snapshot;
            Now = now;
            Options = options;
            Outbox = outbox;
            Logger = logger;
            Identity = identity;
        }

        public JsonTreeNode Body { get; }

        // The caller as the engine sees it: the approval runner, resolved against the configuration in force.
        public CallerIdentity Identity { get; }

        public CompiledSnapshot Snapshot { get; }

        public DateTime Now { get; }

        public ApprovalRunnerOptions Options { get; }

        public ApprovalOutbox Outbox { get; }

        public ILogger Logger { get; }

        public Task Fail(McpError error)
        {
            return HttpJson.WriteFailure(_context, error, _contracts, Now, Snapshot.VersionNumber);
        }

        public Task Succeed(JsonTreeNode data, string summary)
        {
            return HttpJson.Write(_context, StatusCodes.Status200OK, Envelope.Success(data, summary, Now, Snapshot.VersionNumber, ProductRequest.CorrelationId(_context)));
        }
    }

    // The checks every runner route makes before it acts: an app-only caller, the routes switched on, a configuration in
    // force, the caller resolved as the approval runner, and a closed JSON body. Writes the refusal and returns null when
    // one fails. The notice routes (wave 10, W10-03) make the same checks: the notice flow is a flow of the same runner,
    // under the same app registration and Workload Grant.
    internal static async Task<RunnerCall?> Begin(HttpContext context, string[] allowed, string[] required)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        IServiceProvider services = context.RequestServices;
        ContractSet contracts = services.GetRequiredService<ContractSet>();
        CallerClaims? caller = ProductRequest.Caller(context);
        if (caller == null || !caller.IsAppOnly)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.NotAuthorized, NotRunner), contracts).ConfigureAwait(false);
            return null;
        }

        ApprovalRunnerOptions options = services.GetService<IOptions<ApprovalRunnerOptions>>()?.Value ?? new ApprovalRunnerOptions();
        if (!options.Enabled)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.NotFound, "The approval runner's routes are switched off on this server (Product:ApprovalRunner:Enabled)."), contracts).ConfigureAwait(false);
            return null;
        }

        EngineRuntime runtime = services.GetRequiredService<EngineRuntime>();
        DateTime now = CallerFacts.Utc(runtime.Clock.UtcNow);
        CompiledSnapshot? snapshot = runtime.Cache.Load(services.GetRequiredService<IConfigurationStore>(), SnapshotPurpose.Read, now).Snapshot;
        if (snapshot == null)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.ConfigurationUnavailable, "No configuration version is in force, so no Workload Grant names an approval runner yet."), contracts).ConfigureAwait(false);
            return null;
        }

        CallerIdentity identity = services.GetRequiredService<CallerFacts>().Identity(caller, "approval runner");
        CallerResolution resolution = CallerResolver.Resolve(snapshot.Snapshot, identity, now);
        if (resolution.Actor == null || resolution.Actor.ActorKind != ActorKindMeaning.ApprovalRunner)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.NotAuthorized, NotRunner + (resolution.Refusal == null ? string.Empty : " " + resolution.Refusal.Message)), contracts, now, snapshot.VersionNumber).ConfigureAwait(false);
            return null;
        }

        string? text = await HttpJson.ReadBody(context, services.GetRequiredService<IOptions<ProductHostOptions>>().Value.MaxRequestBytes).ConfigureAwait(false);
        if (text == null || !HttpJson.IsJson(context.Request.ContentType) || !CanonicalJson.TryParse(text, out JsonTreeNode? body, out _) || body.Kind != JsonTreeKind.Object)
        {
            await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, HttpJson.ObjectBodyWords, "body"), contracts, now, snapshot.VersionNumber).ConfigureAwait(false);
            return null;
        }

        foreach (KeyValuePair<string, JsonTreeNode> member in body.Members)
        {
            if (Array.IndexOf(allowed, member.Key) < 0)
            {
                await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, "The member " + member.Key + " is not part of this request. It takes " + string.Join(", ", allowed) + ".", member.Key), contracts, now, snapshot.VersionNumber).ConfigureAwait(false);
                return null;
            }
        }

        foreach (string name in required)
        {
            if (Js.Text(body, name) is not string value || value.Length == 0)
            {
                await HttpJson.WriteFailure(context, new McpError(McpErrorCodes.Validation, name + " is required, as a string.", name), contracts, now, snapshot.VersionNumber).ConfigureAwait(false);
                return null;
            }
        }

        ApprovalOutbox outbox = services.GetService<ApprovalOutbox>() ?? new ApprovalOutbox(services.GetRequiredService<IProductStore>());
        ILogger logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApprovalRunnerEndpoints).FullName!);
        return new RunnerCall(context, contracts, body, snapshot, now, options, outbox, logger, identity);
    }

    // The engine's approval refresh, run as the approval runner (the caller of the claim): the engine finds the decisions
    // with approval work due and, decision by decision, writes expired or cancelled, opens the restarts, and moves the
    // requests nobody they asked can answer any more (document 23, S1 step 9, S2 step 1 and P08 step 3). Every write is
    // the engine's own; the host only asks and counts. A move is counted as one canceled and one opened record, and as
    // moved: an opened record that names a Moved From. A refused or failed refresh is logged with its reason code and
    // left for the next claim: it never stops the claim.
    private sealed class ApprovalRefresh
    {
        private readonly EngineRuntime _runtime;
        private readonly CallerIdentity _runner;
        private readonly ILogger _logger;
        private readonly IRecordReader _records;
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);

        public ApprovalRefresh(EngineRuntime runtime, CallerIdentity runner, ILogger logger, IRecordReader records)
        {
            _runtime = runtime;
            _runner = runner;
            _logger = logger;
            _records = records;
        }

        public int Decisions { get; private set; }

        public int Expired { get; private set; }

        public int Cancelled { get; private set; }

        public int Opened { get; private set; }

        // The opened records that ask again a request nobody it asked can answer any more (O10 Moved From).
        public int Moved { get; private set; }

        // False when the engine did not list the approvals due, or listed more than one claim refreshes: then the claim
        // does not clear the work signal, so the next poll goes on.
        public bool Complete { get; private set; } = true;

        // Refreshes up to max decisions the engine lists as due, in its order.
        public void Due(int max)
        {
            RuntimeOutcome found = _runtime.FindDueApprovals(_runner, max);
            if (!found.Succeeded)
            {
                Complete = false;
                _logger.LogWarning("The engine did not list the approvals due ({Outcome}, {Reason}).", found.Outcome, Code(found));
                return;
            }

            foreach (string decisionId in Strings(found.Payload, "decisionIds"))
            {
                Decision(decisionId);
            }

            if (Js.Member(found.Payload!, "more")?.Kind == JsonTreeKind.True)
            {
                Complete = false;
                _logger.LogInformation("More decisions have approval work due than one claim refreshes ({Max}); the next claim goes on.", max);
            }
        }

        // Refreshes one decision, once per claim.
        public void Decision(string decisionId)
        {
            if (!_done.Add(decisionId))
            {
                return;
            }

            RuntimeOutcome outcome = _runtime.RefreshApprovals(_runner, decisionId);
            if (!outcome.Succeeded)
            {
                _logger.LogWarning("The approval refresh of decision {DecisionId} did not run ({Outcome}, {Reason}).", decisionId, outcome.Outcome, Code(outcome));
                return;
            }

            Decisions++;
            Expired += Strings(outcome.Payload, "expiredRecordIds").Count;
            Cancelled += Strings(outcome.Payload, "cancelledRecordIds").Count;
            IReadOnlyList<string> opened = Strings(outcome.Payload, "openedRecordIds");
            Opened += opened.Count;
            Moved += opened.Count(o => _records.Get("approval-record", o)?.Text("movedFrom") != null);
        }

        public JsonTreeNode Summary()
        {
            return SummaryOf(Decisions, Expired, Cancelled, Opened, Moved);
        }

        public static JsonTreeNode SummaryOf(int decisions, int expired, int cancelled, int opened, int moved)
        {
            return Js.Obj(
                ("decisions", JsonTreeNode.FromInt64(decisions)),
                ("expiredRecords", JsonTreeNode.FromInt64(expired)),
                ("cancelledRecords", JsonTreeNode.FromInt64(cancelled)),
                ("openedRecords", JsonTreeNode.FromInt64(opened)),
                ("movedRecords", JsonTreeNode.FromInt64(moved)));
        }

        private static IReadOnlyList<string> Strings(JsonTreeNode? payload, string name)
        {
            JsonTreeNode? list = payload == null ? null : Js.Member(payload, name);
            return list == null || list.Kind != JsonTreeKind.Array
                ? Array.Empty<string>()
                : list.Items.Where(i => i.Kind == JsonTreeKind.String).Select(i => i.GetString()).ToList();
        }

        private static string Code(RuntimeOutcome outcome)
        {
            return outcome.Reasons.Count == 0 ? "no reason" : outcome.Reasons[0].Code;
        }
    }

    private const string NotRunner = "Only the approval runner uses this route: an app-only token with the Approval.Write app role, for a workload that holds a current approval writer Workload Grant. AI clients never approve.";

    // True when the caller resolves, against the configuration in force, as the approval runner: an app-only workload
    // holding a current approval writer Workload Grant, and not an agent identity.
    internal static bool IsApprovalRunner(IServiceProvider services, CallerClaims caller, DateTime nowUtc)
    {
        if (caller == null || !caller.IsAppOnly)
        {
            return false;
        }

        EngineRuntime runtime = services.GetRequiredService<EngineRuntime>();
        CompiledSnapshot? snapshot = runtime.Cache.Load(services.GetRequiredService<IConfigurationStore>(), SnapshotPurpose.Read, nowUtc).Snapshot;
        if (snapshot == null)
        {
            return false;
        }

        CallerResolution resolution = CallerResolver.Resolve(snapshot.Snapshot, services.GetRequiredService<CallerFacts>().Identity(caller, "approval runner"), nowUtc);
        return resolution.Actor != null && resolution.Actor.ActorKind == ActorKindMeaning.ApprovalRunner;
    }

    private static McpError StaleClaim(string id, ApprovalOutboxItem? item)
    {
        string state = item == null ? "gone" : item.State;
        return new McpError(McpErrorCodes.Conflict, "The claim is not the current claim of approval request " + id + " (it is " + state + " now): another runner call claimed it, its lease ran out and it was claimed again, or it moved on. Drop this card's work; do not send a second card.");
    }

    internal static string RouteId(HttpContext context)
    {
        return context.Request.RouteValues.TryGetValue("id", out object? value) ? value as string ?? string.Empty : string.Empty;
    }

    private static McpError? CheckId(string id)
    {
        return string.IsNullOrWhiteSpace(id) || id.Length > RowStore.MaxIdLength ? new McpError(McpErrorCodes.Validation, "The route names the Approval Record by its ID.", "id") : null;
    }

    internal static McpError? CheckClaimId(string claimId)
    {
        return claimId.Length > MaxClaimIdLength ? new McpError(McpErrorCodes.Validation, "claimId is at most " + MaxClaimIdLength + " characters, as the claim gave it.", "claimId") : null;
    }

    // True when the member is absent, null or a whole number; the value when it is a number.
    internal static bool WholeNumber(JsonTreeNode body, string name, out long? value)
    {
        value = null;
        JsonTreeNode? member = Js.Member(body, name);
        if (member == null || member.Kind == JsonTreeKind.Null)
        {
            return true;
        }

        if (member.Kind != JsonTreeKind.Number)
        {
            return false;
        }

        value = Js.Number(body, name);
        return value.HasValue;
    }

    internal static string NewClaimId()
    {
        return "claim-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
    }
}
