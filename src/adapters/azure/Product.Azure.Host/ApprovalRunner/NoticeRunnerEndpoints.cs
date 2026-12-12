using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend.InProcess;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Envelope;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// The approval runner's notice routes over the notice outbox (wave 10, W10-03; claim C-094). The daily due-state refresh
/// records each reminder, escalation and flag notice as an Audit Entry; the store opens a notice outbox row for each in the
/// same commit. The runner's third flow pulls: it claims pending notices with a lease, sends each one by Outlook email or
/// a Teams chat message, reports it as sent, and gives a notice back when it cannot send it.
/// <para>
/// The same callers as the approval routes (<see cref="ApprovalRunnerEndpoints"/>): only an app-only token with the
/// <c>Approval.Write</c> app role, for a workload holding a current approval writer Workload Grant. A person, an AI
/// client, a pipeline and an agent identity get 403, and with <c>Product:ApprovalRunner:Enabled</c> off every route
/// answers not_found. The logs carry IDs and counts only.
/// </para>
/// </summary>
public static class NoticeRunnerEndpoints
{
    /// <summary>The members a claim may name.</summary>
    internal static readonly string[] ClaimMembers = { "max", "leaseSeconds" };

    /// <summary>The members of a sent report, all required.</summary>
    internal static readonly string[] SentMembers = { "claimId", "messageRef", "runnerRunUrl" };

    /// <summary>The members of a release, all required.</summary>
    internal static readonly string[] ReleaseMembers = { "claimId", "reason" };

    /// <summary>Why the runner gives a notice back. A closed list, so nothing a person wrote reaches the log.</summary>
    internal static readonly string[] ReleaseReasons = { "send-failed", "no-address", "other" };

    /// <summary>The store counter of the demo presenter's notices in one UTC day; it holds no ID.</summary>
    internal const string DemoCounterKey = "demo-presenter-notices";

    private const int MaxMessageRefLength = 400;

    // Candidates read per claim beyond the items it may return, so rows the claim skips do not starve it.
    private const int CandidateSlack = 50;

    /// <summary>
    /// <c>POST /engine/v1/notice-runner/claims</c>: leases up to <c>max</c> pending notices. With a work signal on, a poll
    /// the signal answers as idle opens no store and gives the same empty claim (<see cref="RunnerPoll"/>).
    /// </summary>
    public static async Task HandleClaims(HttpContext context)
    {
        using RunnerPoll poll = await RunnerPoll.Start(context, WorkSignalKind.Notice).ConfigureAwait(false);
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

        ApprovalRunnerEndpoints.RunnerCall? call = await ApprovalRunnerEndpoints.Begin(context, ClaimMembers, Array.Empty<string>()).ConfigureAwait(false);
        if (call == null)
        {
            return;
        }

        if (!ApprovalRunnerEndpoints.WholeNumber(call.Body, "max", out long? maxValue) || (maxValue.HasValue && maxValue.Value < 1))
        {
            await call.Fail(new McpError(McpErrorCodes.Validation, "max is a whole number of 1 or more.", "max")).ConfigureAwait(false);
            return;
        }

        if (!ApprovalRunnerEndpoints.WholeNumber(call.Body, "leaseSeconds", out long? leaseValue)
            || (leaseValue.HasValue && (leaseValue.Value < ApprovalRunnerOptions.MinLeaseSeconds || leaseValue.Value > ApprovalRunnerOptions.MaxLeaseSeconds)))
        {
            await call.Fail(new McpError(McpErrorCodes.Validation, "leaseSeconds is a whole number from " + ApprovalRunnerOptions.MinLeaseSeconds + " to " + ApprovalRunnerOptions.MaxLeaseSeconds + ".", "leaseSeconds")).ConfigureAwait(false);
            return;
        }

        int max = (int)Math.Min(maxValue ?? call.Options.MaxClaim, call.Options.MaxClaim);
        int lease = (int)(leaseValue ?? call.Options.DefaultLeaseSeconds);
        IServiceProvider services = context.RequestServices;
        NoticeOutbox outbox = Outbox(services);
        var messages = new NoticeMessages(services.GetRequiredService<IRecordStore>(), call.Snapshot, services.GetRequiredService<InProcessBackend>().Options.RecordUrlBase);

        // A demo install with a presenter (W10-02): every notice goes to the presenter only, for the persona it stands for,
        // and only notices recorded at or after the start, at most Product:WebApp:DemoPresenterNoticesPerDay in one UTC day.
        // The rest are settled as skipped with their reason; they stay recorded on the Admin page.
        DemoPresenter? presenter = DemoPresenter.Of(services);
        ICounterStore counters = services.GetRequiredService<ICounterStore>();
        DateTime day = DateTime.SpecifyKind(call.Now.Date, DateTimeKind.Utc);

        var skipped = NoticeSkipReasons.All.ToDictionary(r => r, r => 0, StringComparer.Ordinal);
        var items = new List<JsonTreeNode>();
        IReadOnlyList<NoticeOutboxItem> candidates = outbox.Candidates(call.Now, max + CandidateSlack);
        foreach (NoticeOutboxItem candidate in candidates)
        {
            if (items.Count >= max)
            {
                break;
            }

            NoticeMessage? message = messages.Read(candidate, call.Now, out string? skip);
            DemoPresenterCard? demo = null;
            if (message != null && presenter != null)
            {
                ProductDemoPersona? persona = presenter.StandsForNotice(message.PrincipalIds, message.GroupIds);
                if (candidate.EnqueuedOnUtc < presenter.FromUtc)
                {
                    skip = NoticeSkipReasons.BeforePresenter;
                }
                else if (persona == null)
                {
                    skip = NoticeSkipReasons.NoPersona;
                }
                else if (presenter.NoticesPerDay == 0 || counters.Increment(DemoCounterKey, day, TimeSpan.FromDays(1)) > presenter.NoticesPerDay)
                {
                    // The day's count goes up before the lease, in one atomic store statement, so two runner calls never
                    // both take the last one. A lease another call wins first still uses up one of the day's count.
                    skip = NoticeSkipReasons.DemoCap;
                }
                else
                {
                    demo = new DemoPresenterCard(presenter.ObjectId, persona);
                }
            }

            if (skip != null)
            {
                // A compare and set on the row as this claim read it, so a notice another runner call leased meanwhile
                // stays with that call.
                if (outbox.Skip(candidate, skip, call.Now))
                {
                    skipped[skip]++;
                }

                continue;
            }

            NoticeOutboxItem? claimed = outbox.TryClaim(candidate, ApprovalRunnerEndpoints.NewClaimId(), call.Now, TimeSpan.FromSeconds(lease), call.Options.MaxAttempts);
            if (claimed != null)
            {
                items.Add(message!.Item(claimed, demo));
            }
        }

        ILogger logger = Logger(services);
        int skippedTotal = skipped.Values.Sum();
        logger.LogInformation(
            "Notice runner claimed {Claimed} notice(s) for {LeaseSeconds} seconds; {Skipped} settled with no message ({NoRecipient} no recipient, {NoSubject} no subject, {NoPersona} no persona, {BeforePresenter} before the presenter, {DemoCap} over the demo cap).",
            items.Count,
            lease,
            skippedTotal,
            skipped[NoticeSkipReasons.NoRecipient],
            skipped[NoticeSkipReasons.NoSubject],
            skipped[NoticeSkipReasons.NoPersona],
            skipped[NoticeSkipReasons.BeforePresenter],
            skipped[NoticeSkipReasons.DemoCap]);
        // Nothing leased and every claimable row seen: the signal goes idle until a lease ends or the idle cap, unless a
        // raise came in since the poll read it.
        if (items.Count == 0 && candidates.Count < max + CandidateSlack)
        {
            await poll.Clear(call, outbox.EarliestLeaseEnd()).ConfigureAwait(false);
        }

        (JsonTreeNode data, string summary) = ClaimAnswer(items, lease, skipped, presenter);
        await call.Succeed(data, summary).ConfigureAwait(false);
    }

    // The claim's answer, the same for a claim on the store and an idle poll: an idle poll is a claim that leased nothing.
    private static (JsonTreeNode Data, string Summary) ClaimAnswer(IReadOnlyList<JsonTreeNode> items, int lease, IReadOnlyDictionary<string, int> skipped, DemoPresenter? presenter)
    {
        int skippedTotal = skipped.Values.Sum();
        JsonTreeNode data = Js.Obj(
            ("items", Js.Arr(items)),
            ("leaseSeconds", JsonTreeNode.FromInt64(lease)),
            ("skipped", Js.Obj(NoticeSkipReasons.All.Select(r => new KeyValuePair<string, JsonTreeNode>(r, JsonTreeNode.FromInt64(skipped.TryGetValue(r, out int n) ? n : 0))))),
            ("demoPresenter", presenter == null ? null : Js.Obj(
                ("noticesPerDay", JsonTreeNode.FromInt64(presenter.NoticesPerDay)))));
        string summary = items.Count == 0
            ? "No notice is waiting to be sent."
            : items.Count.ToString(CultureInfo.InvariantCulture) + (items.Count == 1 ? " notice is" : " notices are") + " claimed for " + lease.ToString(CultureInfo.InvariantCulture)
                + " seconds. Send each by its channel (outlook: an email; teams: a chat message), then report it as sent, or give it back.";
        if (skippedTotal > 0)
        {
            summary += " " + skippedTotal.ToString(CultureInfo.InvariantCulture) + (skippedTotal == 1 ? " notice was" : " notices were") + " settled with no message; they stay recorded.";
        }

        return (data, summary);
    }

    // An idle poll (RunnerPoll): the empty claim, from the options and the signal alone. No store is read.
    private static Task AnswerIdle(HttpContext context, IdleClaim idle)
    {
        IServiceProvider services = context.RequestServices;
        (JsonTreeNode data, string summary) = ClaimAnswer(Array.Empty<JsonTreeNode>(), idle.LeaseSeconds, new Dictionary<string, int>(StringComparer.Ordinal), DemoPresenter.Of(services));
        Logger(services).LogDebug("Notice runner poll answered from the idle work signal; no store was opened.");
        return HttpJson.Write(context, StatusCodes.Status200OK, Envelope.Success(data, summary, idle.Now, idle.ConfigurationVersion, ProductRequest.CorrelationId(context)));
    }

    /// <summary><c>POST /engine/v1/notice-runner/items/{id}/sent</c>: the message for a claimed notice went out.</summary>
    public static async Task HandleSent(HttpContext context)
    {
        ApprovalRunnerEndpoints.RunnerCall? call = await ApprovalRunnerEndpoints.Begin(context, SentMembers, SentMembers).ConfigureAwait(false);
        if (call == null)
        {
            return;
        }

        string id = ApprovalRunnerEndpoints.RouteId(context);
        string claimId = Js.Text(call.Body, "claimId")!;
        string messageRef = Js.Text(call.Body, "messageRef")!;
        string runUrl = Js.Text(call.Body, "runnerRunUrl")!;
        McpError? problem = CheckId(id) ?? ApprovalRunnerEndpoints.CheckClaimId(claimId);
        if (problem == null && messageRef.Length > MaxMessageRefLength)
        {
            problem = new McpError(McpErrorCodes.Validation, "messageRef is at most " + MaxMessageRefLength + " characters.", "messageRef");
        }

        if (problem == null && (runUrl.Length > ApprovalRunnerEndpoints.MaxRunUrlLength || !Uri.TryCreate(runUrl, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            problem = new McpError(McpErrorCodes.Validation, "runnerRunUrl is an https URL of at most " + ApprovalRunnerEndpoints.MaxRunUrlLength + " characters.", "runnerRunUrl");
        }

        if (problem != null)
        {
            await call.Fail(problem).ConfigureAwait(false);
            return;
        }

        NoticeOutboxResult result = Outbox(context.RequestServices).MarkSent(id, claimId, messageRef, runUrl, call.Now);
        switch (result.Kind)
        {
            case ApprovalOutboxResultKind.NotFound:
                await call.Fail(new McpError(McpErrorCodes.NotFound, "No notice " + id + " is in the notice outbox.", "id")).ConfigureAwait(false);
                return;
            case ApprovalOutboxResultKind.StaleClaim:
                await call.Fail(StaleClaim(id, result.Item)).ConfigureAwait(false);
                return;
        }

        bool repeated = result.Kind == ApprovalOutboxResultKind.Repeated;
        JsonTreeNode data = Js.Obj(
            ("auditEntryId", JsonTreeNode.FromString(id)),
            ("state", JsonTreeNode.FromString(result.Item!.State)),
            ("repeated", JsonTreeNode.FromBoolean(repeated)));
        await call.Succeed(data, repeated ? "This notice was reported as sent before, so nothing changed." : "The notice is recorded as delivered.").ConfigureAwait(false);
    }

    /// <summary>
    /// <c>POST /engine/v1/notice-runner/items/{id}/release</c>: gives a claimed notice back. It is pending again with one
    /// more attempt, or failed once it has used its attempts.
    /// </summary>
    public static async Task HandleRelease(HttpContext context)
    {
        ApprovalRunnerEndpoints.RunnerCall? call = await ApprovalRunnerEndpoints.Begin(context, ReleaseMembers, ReleaseMembers).ConfigureAwait(false);
        if (call == null)
        {
            return;
        }

        string id = ApprovalRunnerEndpoints.RouteId(context);
        string claimId = Js.Text(call.Body, "claimId")!;
        string reason = Js.Text(call.Body, "reason")!;
        McpError? problem = CheckId(id) ?? ApprovalRunnerEndpoints.CheckClaimId(claimId);
        if (problem == null && Array.IndexOf(ReleaseReasons, reason) < 0)
        {
            problem = new McpError(McpErrorCodes.Validation, "reason is one of " + string.Join(", ", ReleaseReasons) + ".", "reason");
        }

        if (problem != null)
        {
            await call.Fail(problem).ConfigureAwait(false);
            return;
        }

        NoticeOutboxResult result = Outbox(context.RequestServices).Release(id, claimId, call.Now, call.Options.MaxAttempts);
        switch (result.Kind)
        {
            case ApprovalOutboxResultKind.NotFound:
                await call.Fail(new McpError(McpErrorCodes.NotFound, "No notice " + id + " is in the notice outbox.", "id")).ConfigureAwait(false);
                return;
            case ApprovalOutboxResultKind.StaleClaim:
                await call.Fail(StaleClaim(id, result.Item)).ConfigureAwait(false);
                return;
        }

        NoticeOutboxItem item = result.Item!;
        Logger(context.RequestServices).LogInformation("Notice runner released {AuditEntryId} ({Reason}); attempts {Attempts}, now {State}.", id, reason, item.Attempts, item.State);
        JsonTreeNode data = Js.Obj(
            ("auditEntryId", JsonTreeNode.FromString(id)),
            ("state", JsonTreeNode.FromString(item.State)),
            ("attempts", JsonTreeNode.FromInt64(item.Attempts)));
        string summary = item.State == NoticeOutboxStates.Failed
            ? "The notice is given back and has used its attempts, so it is failed: an admin looks at it. It stays recorded."
            : "The notice is given back and waits for the next claim.";
        await call.Succeed(data, summary).ConfigureAwait(false);
    }

    private static NoticeOutbox Outbox(IServiceProvider services)
    {
        return services.GetService<NoticeOutbox>() ?? new NoticeOutbox(services.GetRequiredService<IProductStore>());
    }

    private static ILogger Logger(IServiceProvider services)
    {
        return services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(NoticeRunnerEndpoints).FullName!);
    }

    private static McpError StaleClaim(string id, NoticeOutboxItem? item)
    {
        string state = item == null ? "gone" : item.State;
        return new McpError(McpErrorCodes.Conflict, "The claim is not the current claim of notice " + id + " (it is " + state + " now): another runner call claimed it, its lease ran out and it was claimed again, or it moved on. Drop this notice's work; do not send it again.");
    }

    private static McpError? CheckId(string id)
    {
        return string.IsNullOrWhiteSpace(id) || id.Length > RowStore.MaxIdLength ? new McpError(McpErrorCodes.Validation, "The route names the notice by its Audit Entry ID.", "id") : null;
    }
}
