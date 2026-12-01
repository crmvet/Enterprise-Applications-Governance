using System;
using System.Linq;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// The daily due-state refresh (document 23, S2 and S1 step 9; document 25, B25-18): the engine's own
// identity, or a platform admin running it now, opens the next review on its Next Due On, expires approval requests past
// their Expires On with the escalation to the deputy, moves a document past its Stale On to stale, sends today's
// reminders and escalations and the flag notices, audits every change, and changes nothing on a second run.
public sealed class DueStateRefreshTests
{
    private static DueStateRefreshRequest Timer(bool dryRun = false) => new(DueStateRefreshRequest.TimerTrigger, dryRun);

    [Fact]
    public void TheTimerOpensTheNextReviewOnItsNextDueOnOnceAsTheEngine()
    {
        Harness h = Harness.Create();
        string done = h.Store.Seed("review", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"reviewType\":\"owner-check\",\"status\":\"review-done\",\"statusMeaning\":\"done\","
            + "\"trigger\":\"cadence\",\"dueOn\":\"2025-11-20\",\"doneOn\":\"2025-11-22\",\"reviewer\":\"" + Harness.Person1 + "\",\"nextDueOn\":\"2026-11-22\",\"recordNumber\":\"REV-0001\"}");

        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        StoredRow opened = h.Store.Rows("review").Single(r => r.Id != done);
        Assert.Equal("due", opened.Text("statusMeaning"));
        Assert.Equal("cadence", opened.Text("trigger"));
        Assert.Equal("2026-11-22", opened.Text("dueOn"));
        Assert.StartsWith("REV-", opened.Text("recordNumber"));
        Assert.Equal("engine", opened.Text("performedByActorKind"));
        Assert.Equal(EngineKeys.EnginePrincipalId, opened.Text("performedByPrincipal"));
        Assert.Equal(EngineKeys.EngineClientApp, opened.Text("clientApp"));
        Assert.Equal(1, Count(run, "reviewsOpened"));
        Assert.Contains(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.DueStateRefreshedOperation && a.Text("rowId") == opened.Id);
        Assert.Contains(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.DueStateRunOperation);

        // The run plans again once it opened a review (document 25, B25-20), so it also sends the new review's reminder for
        // today (its cadence repeats every seven days from fourteen days before its due date) in the same run.
        JsonTreeNode reminder = Assert.Single(Notices(run));
        Assert.Equal(opened.Id, RuntimeJsonTestHelpers.Text(reminder, "rowId"));
        Assert.Equal(new[] { Harness.Person1 }, RuntimeJsonTestHelpers.Strings(Member(reminder, "to"), "principalIds"));

        // A second run on the same day opens and sends nothing.
        RuntimeOutcome again = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        Assert.Equal(0, Count(again, "reviewsOpened"));
        Assert.Equal(2, h.Store.Rows("review").Count);
        Assert.Empty(Notices(again));

        // Idempotent: a third run changes and sends nothing.
        int audits = h.Store.Rows("audit-entry").Count;
        RuntimeOutcome third = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        Assert.Empty(Notices(third));
        Assert.Equal(2, h.Store.Rows("review").Count);
        Assert.Equal(audits, h.Store.Rows("audit-entry").Count);
    }

    [Fact]
    public void AnApprovalRequestIsRemindedEscalatedToTheDeputyAndExpiredWithItsRestart()
    {
        Harness h = Harness.Create();
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Harness.Person3 + "\",\"isDeputy\":true,\"startOn\":\"2026-01-05\"}");
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"risk-acceptance\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Accept the fixture risk\",\"status\":\"decision-proposed\"}"))).RowId!;
        string record = Assert.Single(RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decision)).Payload, "approvalRecordIds"));

        // Day 2: Balanced's approval reminder repeats every two days, to the business owner the request asks.
        h.Clock.Advance(TimeSpan.FromDays(2));
        RuntimeOutcome day2 = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        JsonTreeNode remind = Assert.Single(Notices(day2));
        Assert.Equal("repeat", RuntimeJsonTestHelpers.Text(remind, "notice"));
        Assert.Equal(record, RuntimeJsonTestHelpers.Text(remind, "rowId"));
        Assert.Equal(new[] { Harness.Person1 }, RuntimeJsonTestHelpers.Strings(Member(remind, "to"), "principalIds"));
        Assert.False(RuntimeJsonTestHelpers.Flag(remind, "escalated"));
        StoredRow sent = h.Store.Rows("audit-entry").Single(a => a.Text("operation") == EngineRuntime.ReminderSentOperation);
        Assert.Equal(record, sent.Text("rowId"));
        Assert.Empty(Notices(Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()))));

        // Day 5: escalated to the deputy business owner.
        h.Clock.Advance(TimeSpan.FromDays(3));
        JsonTreeNode escalate = Assert.Single(Notices(Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()))));
        Assert.Equal("escalate", RuntimeJsonTestHelpers.Text(escalate, "notice"));
        Assert.True(RuntimeJsonTestHelpers.Flag(escalate, "escalated"));
        Assert.Equal(new[] { Harness.Person3 }, RuntimeJsonTestHelpers.Strings(Member(escalate, "to"), "principalIds"));
        Assert.True(RuntimeJsonTestHelpers.Flag(Member(escalate, "to"), "toDeputies"));

        // Day 10, at Expires On: expired, asked again, and the expiry escalated (S1 step 9).
        h.Clock.Advance(TimeSpan.FromDays(5));
        RuntimeOutcome day10 = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        Assert.Equal("expired", h.Row("approval-record", record).Text("outcomeMeaning"));
        Assert.Equal(1, Count(day10, "approvalsExpired"));
        Assert.Equal(1, Count(day10, "approvalsOpened"));
        Assert.Contains(Notices(day10), n => RuntimeJsonTestHelpers.Text(n, "notice") == "expired" && RuntimeJsonTestHelpers.Text(n, "rowId") == record);
        Assert.Equal("proposed", h.Row("decision", decision).Text("statusMeaning"));
        Assert.Contains(h.Store.Rows("approval-record"), r => r.Id != record && r.Text("outcomeMeaning") == "pending");
        Assert.Contains(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.DueStateRefreshedOperation && a.Text("rowId") == decision);
    }

    // P08 step 2: only people who can act are told. The business owner's confirmed leave has begun, so the request asks the
    // deputy business owner, and its reminder goes to the deputy, never to the owner who left.
    [Fact]
    public void RemindersForAHolderWhoCannotActGoToTheDeputy()
    {
        Harness h = Harness.Create();
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Harness.Person3 + "\",\"isDeputy\":true,\"startOn\":\"2026-01-05\"}");
        StoredRow leaver = h.Store.Rows("principal-reference").Single(r => Harness.Text(r, "entraObjectId") == Harness.Person1);
        h.Store.Tamper("principal-reference", leaver.Id, JsonTreeNode.CreateObject(leaver.Columns.Members
            .Where(m => m.Key != "leavesOn" && m.Key != "leaveReportedBy" && m.Key != "leaveConfirmedBy")
            .Concat(CanonicalJson.Parse("{\"leavesOn\":\"2026-11-22\",\"leaveReportedBy\":\"" + Harness.Person2 + "\",\"leaveConfirmedBy\":\"" + Harness.Person2 + "\"}").Members)));
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"risk-acceptance\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Accept the fixture risk\",\"status\":\"decision-proposed\"}"))).RowId!;
        string record = Assert.Single(RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decision)).Payload, "approvalRecordIds"));

        h.Clock.Advance(TimeSpan.FromDays(2));
        RuntimeOutcome day2 = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        JsonTreeNode remind = Assert.Single(Notices(day2));
        Assert.Equal(record, RuntimeJsonTestHelpers.Text(remind, "rowId"));
        Assert.Equal(new[] { Harness.Person3 }, RuntimeJsonTestHelpers.Strings(Member(remind, "to"), "principalIds"));
        Assert.True(RuntimeJsonTestHelpers.Flag(Member(remind, "to"), "toDeputies"));
        Assert.Equal("pending", h.Row("approval-record", record).Text("outcomeMeaning"));
    }

    [Fact]
    public void ACurrentDocumentPastItsStaleOnBecomesStaleAndAFlagTellsTheOwnersOnce()
    {
        Harness h = Harness.Create();
        string link = h.Store.Seed("document-link", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"documentType\":\"wiki-page\",\"linkKind\":\"ado-wiki-page\","
            + "\"url\":\"https://dev.example.org/wiki/1\",\"status\":\"document-current\",\"statusMeaning\":\"current\",\"lastCheckedOn\":\"2025-11-01\"}");
        string deployment = h.Store.Seed("deployment-record", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"deploymentTarget\":\"" + h.TargetId + "\",\"finishedOn\":\"2026-11-21T10:00:00Z\","
            + "\"gateLevelApplied\":\"flag\",\"isOutsideWindow\":true,\"isOtherPath\":false,\"isMissingApproval\":false,\"isAiOnlyCodeApproval\":false}");

        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        Assert.Equal("stale", h.Row("document-link", link).Text("statusMeaning"));
        Assert.Equal("engine", h.Row("document-link", link).Text("performedByActorKind"));
        Assert.Equal(1, Count(run, "documentsStale"));
        JsonTreeNode flag = Assert.Single(Notices(run), n => RuntimeJsonTestHelpers.Text(n, "notice") == "flag");
        Assert.Equal(deployment, RuntimeJsonTestHelpers.Text(flag, "rowId"));
        Assert.Equal(new[] { Harness.Person1 }, RuntimeJsonTestHelpers.Strings(Member(flag, "to"), "principalIds"));
        Assert.Contains("change-manager", RuntimeJsonTestHelpers.Strings(Member(flag, "to"), "roleKeys"));
        Assert.Contains(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.FlagNoticeSentOperation && a.Text("rowId") == deployment);

        RuntimeOutcome again = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        Assert.Empty(Notices(again));
        Assert.Equal(0, Count(again, "documentsStale"));
    }

    // The refresh's keys are the engine's own (settle 3 of fix round 3): "due-state|" and the item. A caller who sends one
    // first, as an AI client's clientRequestId, as a table write's key, or as the key of an engine API call, is refused as
    // malformed input and nothing is written. The run then still opens the next review and sends the flag notice, each
    // under its own key. Reason: a caller who took the overdue notice's key first meant that notice was never sent, and
    // one who took the opened review's key stopped that cadence review on every run.
    [Fact]
    public void AKeyInTheRefreshsOwnFormIsRefusedAndTheRunStillOpensAndSends()
    {
        Harness h = Harness.Create();
        string done = h.Store.Seed("review", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"reviewType\":\"owner-check\",\"status\":\"review-done\",\"statusMeaning\":\"done\","
            + "\"trigger\":\"cadence\",\"dueOn\":\"2025-11-20\",\"doneOn\":\"2025-11-22\",\"reviewer\":\"" + Harness.Person1 + "\",\"nextDueOn\":\"2026-11-22\",\"recordNumber\":\"REV-0001\"}");
        string deployment = h.Store.Seed("deployment-record", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"deploymentTarget\":\"" + h.TargetId + "\",\"finishedOn\":\"2026-11-21T10:00:00Z\","
            + "\"gateLevelApplied\":\"flag\",\"isOutsideWindow\":true,\"isOtherPath\":false,\"isMissingApproval\":false,\"isAiOnlyCodeApproval\":false}");
        string openKey = EngineRuntime.DueStateKeyPrefix + "open-review|" + done + "|2026-11-22";
        string flagKey = EngineRuntime.DueStateKeyPrefix + "flag|deployment-record|" + deployment;
        string overdueKey = EngineRuntime.DueStateKeyPrefix + "overdue|review|" + done;
        const string draft = "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Squat\",\"need\":\"Squat need\"}";
        string decision = h.IntakeDecision(tierTwo: true);
        string dump = h.Store.Dump();

        RuntimeOutcome composed = h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft", CanonicalJson.Parse("{\"title\":\"Squat\"}")) { IdempotencyKey = openKey }, call =>
            RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", draft)).RowId))));
        RuntimeOutcome write = h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", draft, flagKey));
        RuntimeOutcome api = h.Runtime.RequestApprovals(Harness.PersonOne, decision, overdueKey);
        foreach (RuntimeOutcome refused in new[] { composed, write, api })
        {
            Assert.Equal(Core.Operations.OperationOutcomes.InvalidInput, refused.Outcome);
            Assert.True(refused.HasReason(ReasonCodes.InputMalformed), refused.ToString());
        }

        // Each refusal names the field that carried the key: a composed call's clientRequestId, the idempotencyKey of a
        // table write and of an engine API call.
        Assert.Equal(EngineRuntime.ClientRequestIdField, Assert.Single(composed.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);
        Assert.Equal(EngineRuntime.IdempotencyKeyField, Assert.Single(write.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);
        Assert.Equal(EngineRuntime.IdempotencyKeyField, Assert.Single(api.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);

        Assert.Equal(dump, h.Store.Dump());

        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        Assert.Equal(1, Count(run, "reviewsOpened"));
        Assert.Contains(Notices(run), n => RuntimeJsonTestHelpers.Text(n, "notice") == "flag" && RuntimeJsonTestHelpers.Text(n, "rowId") == deployment);
        foreach (string key in new[] { openKey, flagKey })
        {
            StoredRow entry = Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("requestKey") == key);
            Assert.Equal("engine", entry.Text("actorKind"));
        }
    }

    // A row that already holds a key an item of the refresh writes fails that item alone (document 25, B25-27): here a
    // person's Audit Entry under the key of the review the run would open, as a store written before the engine's keys
    // were reserved could hold it (a concurrent writer that wins twice gives the same store conflict). The run still
    // turns the document stale, reports the review item as failed with due-state.item-conflict and fixed words with IDs
    // only, and writes its run Audit Entry with the failed item's IDs and code. The next run reports the same failure and
    // writes one more run Audit Entry, and nothing else.
    [Fact]
    public void AnItemWhoseWriteMeetsAKeyAnotherRowHoldsFailsAloneAndTheRunGoesOn()
    {
        Harness h = Harness.Create();
        string done = h.Store.Seed("review", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"reviewType\":\"owner-check\",\"status\":\"review-done\",\"statusMeaning\":\"done\","
            + "\"trigger\":\"cadence\",\"dueOn\":\"2025-11-20\",\"doneOn\":\"2025-11-22\",\"reviewer\":\"" + Harness.Person1 + "\",\"nextDueOn\":\"2026-11-22\",\"recordNumber\":\"REV-0001\"}");
        string link = h.Store.Seed("document-link", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"documentType\":\"wiki-page\",\"linkKind\":\"ado-wiki-page\","
            + "\"url\":\"https://dev.example.org/wiki/1\",\"status\":\"document-current\",\"statusMeaning\":\"current\",\"lastCheckedOn\":\"2025-11-01\"}");
        string taken = EngineRuntime.DueStateKeyPrefix + "open-review|" + done + "|2026-11-22";
        SeedCallersEntry(h, taken);

        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        Assert.Equal(RuntimeOutcome.Allowed, run.Outcome);
        Assert.Equal(1, Count(run, "failed"));
        AssertConflict(Assert.Single(Failed(run)), "review", done);
        Assert.Equal(0, Count(run, "reviewsOpened"));
        Assert.Single(h.Store.Rows("review"));
        Assert.Equal(1, Count(run, "documentsStale"));
        Assert.Equal("stale", h.Row("document-link", link).Text("statusMeaning"));
        Reason warning = Assert.Single(run.Reasons, r => r.Code == ReasonCodes.DueStateItemFailed);
        Assert.Equal(ReasonSeverity.Warning, warning.Severity);
        Assert.Equal(done, warning.Ref);
        Assert.DoesNotContain(taken, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(run.Reasons, r => r.Severity == ReasonSeverity.Error);
        AssertFailedItems(Assert.Single(RunEntries(h)), "review", done);
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("requestKey") == taken);

        string rows = h.Store.DumpWithout("audit-entry");
        int audits = h.Store.Rows("audit-entry").Count;
        RuntimeOutcome again = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        Assert.Equal(1, Count(again, "failed"));
        AssertConflict(Assert.Single(Failed(again)), "review", done);
        Assert.Empty(Notices(again));
        Assert.Equal(rows, h.Store.DumpWithout("audit-entry"));
        Assert.Equal(audits + 1, h.Store.Rows("audit-entry").Count);
        Assert.Equal(2, RunEntries(h).Count);
        foreach (StoredRow entry in RunEntries(h))
        {
            AssertFailedItems(entry, "review", done);
        }
    }

    // The same with an approval move (document 25, B25-27): a person's Audit Entry under "approval-moved|" and one request's
    // ID, as an older store could hold it, and a confirmed leave whose day has come. That decision's refresh fails alone and
    // writes nothing, so its request stays pending for the next run; the other decision's request that asked the leaver
    // still moves to the deputy, under the engine's own key.
    [Fact]
    public void AnOlderStoresRowUnderAMoveKeyFailsOnlyThatDecisionsItem()
    {
        Harness h = Harness.Create();
        string main = h.Store.Rows("owner-assignment").Single(o => Harness.Text(o, "businessApplication") == h.ApplicationId && !o.Flag("isDeputy")).Id;
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Harness.Person3 + "\",\"isDeputy\":true,\"deputyFor\":\"" + main + "\",\"startOn\":\"2026-01-05\"}");
        (string stuck, string stuckRecord) = Requested(h, "{\"decisionType\":\"retirement\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Retire the expense app\",\"outcome\":\"complete\",\"status\":\"decision-proposed\"}");
        (string other, string otherRecord) = Requested(h, "{\"decisionType\":\"risk-acceptance\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Accept the fixture risk\",\"status\":\"decision-proposed\"}");
        string taken = EngineRuntime.ApprovalMovedKeyPrefix + stuckRecord;
        SeedCallersEntry(h, taken);

        string reference = h.Store.Rows("principal-reference").Single(r => Harness.Text(r, "entraObjectId") == Harness.Person1).Id;
        Harness.Ok(h.Runtime.Compose(Harness.PersonTwo, new ComposeRequest("record_owner_leave"), call =>
        {
            call.RecordPrincipalFacts(reference, "2026-11-25", null);
            call.MoveOpenApprovals(new[] { Harness.Person1 }, "record-owner-leave");
            return null;
        }));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", stuckRecord), "outcomeMeaning"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", otherRecord), "outcomeMeaning"));

        h.Clock.UtcNow = new DateTime(2026, 11, 25, 9, 0, 0, DateTimeKind.Utc);
        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        Assert.Equal(1, Count(run, "failed"));
        AssertConflict(Assert.Single(Failed(run)), "decision", stuck);
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", stuckRecord), "outcomeMeaning"));
        Assert.DoesNotContain(h.Store.Rows("approval-record"), r => Harness.Text(r, "movedFrom") == stuckRecord);
        Assert.Equal("proposed", Harness.Text(h.Row("decision", stuck), "statusMeaning"));

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", otherRecord), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == otherRecord);
        Assert.Equal("pending", Harness.Text(moved, "outcomeMeaning"));
        Assert.Equal(other, Harness.Text(moved, "decision"));
        StoredRow move = Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("requestKey") == EngineRuntime.ApprovalMovedKeyPrefix + otherRecord);
        Assert.Equal("engine", Harness.Text(move, "actorKind"));
        AssertFailedItems(Assert.Single(RunEntries(h)), "decision", stuck);
        Assert.Equal("person", Harness.Text(Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("requestKey") == taken), "actorKind"));
    }

    [Fact]
    public void OnlyTheEngineOrAPlatformAdminRunsItAndADryRunWritesNothing()
    {
        Harness h = Harness.Create();
        h.Store.Seed("review", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"reviewType\":\"owner-check\",\"status\":\"review-done\",\"statusMeaning\":\"done\","
            + "\"dueOn\":\"2025-11-20\",\"doneOn\":\"2025-11-22\",\"reviewer\":\"" + Harness.Person1 + "\",\"nextDueOn\":\"2026-11-20\"}");

        Assert.True(h.Runtime.RefreshDueStates(Harness.AiClientOf1, new DueStateRefreshRequest(DueStateRefreshRequest.PersonTrigger)).HasReason(ReasonCodes.DueStateRefreshNotAllowed));
        Assert.True(h.Runtime.RefreshDueStates(Harness.PersonOne, new DueStateRefreshRequest(DueStateRefreshRequest.PersonTrigger)).HasReason(ReasonCodes.DueStateRefreshNotAllowed));
        Assert.True(h.Runtime.RefreshDueStates(Harness.ApprovalRunner, Timer()).HasReason(ReasonCodes.DueStateRefreshNotAllowed));

        int rows = h.Store.Rows("review").Count + h.Store.Rows("audit-entry").Count;
        RuntimeOutcome dry = Harness.Ok(h.Runtime.RefreshDueStates(Harness.PersonTwo, new DueStateRefreshRequest(DueStateRefreshRequest.PersonTrigger, dryRun: true)));
        Assert.Equal(1, Count(dry, "reviewsOpened"));
        Assert.Equal(rows, h.Store.Rows("review").Count + h.Store.Rows("audit-entry").Count);

        // A platform admin's run: every row is the engine's, on behalf of the admin who started it.
        Harness.Ok(h.Runtime.RefreshDueStates(Harness.PersonTwo, new DueStateRefreshRequest(DueStateRefreshRequest.PersonTrigger)));
        StoredRow opened = h.Store.Rows("review").Single(r => r.Text("statusMeaning") == "due");
        Assert.Equal("engine", opened.Text("performedByActorKind"));
        Assert.Equal(Harness.Person2, opened.Text("onBehalfOf"));
        StoredRow runEntry = h.Store.Rows("audit-entry").Single(a => a.Text("operation") == EngineRuntime.DueStateRunOperation);
        Assert.Equal(Harness.Person2, runEntry.Text("actor"));
    }

    // A store from an earlier build holds requests left submitted under their rejected submit decision, with nothing
    // sent back. The refresh, running as the engine, sends each back with the planner the rejection uses: the intake and
    // the change go back to draft, the configuration draft is discarded with the reason rejected, one subject-returned
    // Audit Entry each. A request whose decision is still proposed is never touched, and a second run writes nothing
    // (document 25, B25-26).
    [Fact]
    public void TheRefreshSendsBackRecordsAnEarlierBuildLeftUnderARejectedDecision()
    {
        Harness h = Harness.Create();
        string intakeDecision = h.Store.Seed("decision", "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"fixture-intake-old\",\"outcome\":\"accept\","
            + "\"status\":\"decision-rejected\",\"statusMeaning\":\"rejected\",\"decidedOn\":\"2026-11-20T09:00:00Z\",\"configurationSetVersion\":1}");
        h.Store.Seed("intake-request", "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Old intake\",\"need\":\"Old need\",\"status\":\"intake-submitted\",\"statusMeaning\":\"submitted\","
            + "\"triageDecision\":\"" + intakeDecision + "\",\"configurationSetVersion\":1}", "fixture-intake-old");
        string changeDecision = h.Store.Seed("decision", "{\"decisionType\":\"change-authorization\",\"subjectKind\":\"change-request\",\"subjectChangeRequest\":\"fixture-change-old\",\"subjectApplication\":\"" + h.ApplicationId + "\","
            + "\"outcome\":\"authorize\",\"status\":\"decision-rejected\",\"statusMeaning\":\"rejected\",\"decidedOn\":\"2026-11-20T09:00:00Z\",\"configurationSetVersion\":1}");
        h.Store.Seed("change-request", "{\"title\":\"Old change\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-submitted\",\"statusMeaning\":\"submitted\","
            + "\"authorizationDecision\":\"" + changeDecision + "\",\"createdByPrincipal\":\"" + Harness.Person1 + "\",\"configurationSetVersion\":1}", "fixture-change-old");
        string draftDecision = h.Store.Seed("decision", "{\"decisionType\":\"configuration-change\",\"subjectKind\":\"configuration-draft\",\"subjectConfigurationDraft\":\"fixture-draft-old\","
            + "\"status\":\"decision-rejected\",\"statusMeaning\":\"rejected\",\"decidedOn\":\"2026-11-20T09:00:00Z\",\"configurationSetVersion\":1}");
        h.Store.Seed("configuration-draft", "{\"draftStatus\":\"submitted\",\"changeDecision\":\"" + draftDecision + "\",\"instructedBy\":\"" + Harness.Person1 + "\",\"baseVersionNumber\":1}", "fixture-draft-old");
        string proposed = h.Store.Seed("decision", "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"fixture-intake-open\",\"outcome\":\"accept\","
            + "\"status\":\"decision-proposed\",\"statusMeaning\":\"proposed\",\"configurationSetVersion\":1}");
        h.Store.Seed("intake-request", "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Open intake\",\"need\":\"Open need\",\"status\":\"intake-submitted\",\"statusMeaning\":\"submitted\","
            + "\"triageDecision\":\"" + proposed + "\",\"configurationSetVersion\":1}", "fixture-intake-open");

        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));

        Assert.Equal("draft", Harness.Text(h.Row("intake-request", "fixture-intake-old"), "statusMeaning"));
        Assert.Equal("engine", Harness.Text(h.Row("intake-request", "fixture-intake-old"), "performedByActorKind"));
        Assert.Equal("draft", Harness.Text(h.Row("change-request", "fixture-change-old"), "statusMeaning"));
        StoredRow draft = h.Row("configuration-draft", "fixture-draft-old");
        Assert.Equal("discarded", Harness.Text(draft, "draftStatus"));
        Assert.Equal("rejected", Harness.Text(draft, "discardReason"));
        Assert.Equal("submitted", Harness.Text(h.Row("intake-request", "fixture-intake-open"), "statusMeaning"));
        Assert.Equal(3, h.Store.Rows("audit-entry").Count(a => Harness.Text(a, "operation") == "subject-returned"));
        JsonTreeNode? returned = RuntimeJsonTestHelpers.Member(run.Payload, "subjectsReturned");
        Assert.Equal(new[] { changeDecision, draftDecision, intakeDecision }.OrderBy(d => d, StringComparer.Ordinal), returned!.Items.Select(r => RuntimeJsonTestHelpers.Text(r, "decisionId")!).OrderBy(d => d, StringComparer.Ordinal));
        Assert.Contains(h.Store.Rows("audit-entry"), a => a.Text("operation") == EngineRuntime.DueStateRunOperation);

        // A second run finds nothing left to send back and writes nothing.
        int audits = h.Store.Rows("audit-entry").Count;
        RuntimeOutcome again = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), Timer()));
        Assert.Empty(RuntimeJsonTestHelpers.Member(again.Payload, "subjectsReturned")!.Items);
        Assert.Equal(audits, h.Store.Rows("audit-entry").Count);
    }

    // A person's Audit Entry under a key the engine keeps for itself, as a store written before those keys were reserved
    // could hold it (seeded outside the engine: no caller can send such a key now).
    private static void SeedCallersEntry(Harness h, string requestKey)
    {
        h.Store.Seed("audit-entry", "{\"entityName\":\"Intake Request\",\"rowId\":\"fixture-intake-old\",\"operation\":\"create\",\"actor\":\"" + Harness.Person2 + "\",\"actorKind\":\"person\","
            + "\"clientApp\":\"Product page\",\"occurredOn\":\"2026-11-01T09:00:00Z\",\"correlationId\":\"call-older\",\"requestKey\":\"" + requestKey + "\"}");
    }

    // A decision person 2 proposes, and its one counting request.
    private static (string Decision, string Record) Requested(Harness h, string decisionJson)
    {
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision", decisionJson))).RowId!;
        return (decision, h.CountingRecord(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decision)).Payload));
    }

    // A failed item of the report as an item conflict: the entity and row, the code and the fixed words, which name no key.
    private static void AssertConflict(JsonTreeNode failed, string entity, string rowId)
    {
        Assert.Equal(entity, RuntimeJsonTestHelpers.Text(failed, "entity"));
        Assert.Equal(rowId, RuntimeJsonTestHelpers.Text(failed, "rowId"));
        Assert.Equal(ReasonCodes.DueStateItemConflict, RuntimeJsonTestHelpers.Text(failed, "code"));
        Assert.Equal("Another write to a row this item writes came first, or another row holds a key it writes, so it was not written. The rest of the run went on.", RuntimeJsonTestHelpers.Text(failed, "message"));
    }

    // The run Audit Entry's failed items: entity, row ID and reason code only, never a message.
    private static void AssertFailedItems(StoredRow runEntry, string entity, string rowId)
    {
        JsonTreeNode? items = Member(runEntry.Column("changedValuesJson"), "failedItems");
        Assert.NotNull(items);
        JsonTreeNode item = Assert.Single(items!.Items);
        Assert.Equal(new[] { "code", "entity", "rowId" }, item.Members.Select(m => m.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(entity, RuntimeJsonTestHelpers.Text(item, "entity"));
        Assert.Equal(rowId, RuntimeJsonTestHelpers.Text(item, "rowId"));
        Assert.Equal(ReasonCodes.DueStateItemConflict, RuntimeJsonTestHelpers.Text(item, "code"));
    }

    private static System.Collections.Generic.List<StoredRow> RunEntries(Harness h)
    {
        return h.Store.Rows("audit-entry").Where(a => a.Text("operation") == EngineRuntime.DueStateRunOperation).ToList();
    }

    private static JsonTreeNode[] Failed(RuntimeOutcome outcome)
    {
        JsonTreeNode? failed = Member(outcome.Payload, "failed");
        return failed == null || failed.Kind != JsonTreeKind.Array ? Array.Empty<JsonTreeNode>() : failed.Items.ToArray();
    }

    private static int Count(RuntimeOutcome outcome, string name)
    {
        JsonTreeNode? value = Member(Member(outcome.Payload, "counts"), name);
        return value != null && value.TryGetInt64(out long n) ? (int)n : -1;
    }

    private static JsonTreeNode[] Notices(RuntimeOutcome outcome)
    {
        JsonTreeNode? notices = Member(outcome.Payload, "notices");
        return notices == null || notices.Kind != JsonTreeKind.Array ? Array.Empty<JsonTreeNode>() : notices.Items.ToArray();
    }

    private static JsonTreeNode? Member(JsonTreeNode? node, string name)
    {
        return node != null && node.Kind == JsonTreeKind.Object && node.TryGetMember(name, out JsonTreeNode? value) ? value : null;
    }
}
