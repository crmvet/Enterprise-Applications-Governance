using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// Linked change mode end to end in the engine (document 23, P03 linked mode; document 25, OP-14 and B25-26): the change
// tool's step reports a change's authorization with the authorization reporter grant, or a person who holds an attester
// role attests it on the change page. Each report is one Evidence Link (class A), and no workflow runs: the change's
// authorization reads from OP-14 over the stored facts, a deployment record that arrives later takes its missing-approval
// flag from it, and records already written keep theirs. A recorded number alone never counts.
public sealed class LinkedChangeTests
{
    // The harness, in linked mode for the whole install, with the change manager bound to the platform admins' group
    // (person 2) and the release pipeline holding the authorization reporter grant: the change tool's step. Person 1 is
    // the estate application's business owner, its accountable owner for a tier 1 normal change.
    private static readonly string LinkedOperations = "["
        + Harness.Binding("change-managers", "change-manager", Harness.PlatformAdminGroup) + ","
        + Harness.Grant("change-tool", "authorization-reporter", Harness.NewPipeline, Harness.GrantExpiry) + ","
        + "{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"change-management-mode\",\"values\":{\"value\":\"linked\"}}]";

    private static readonly CallerIdentity ChangeTool = Harness.ReleasePipeline;

    private static readonly DateTime Reported = new(2026, 11, 22, 8, 50, 0, DateTimeKind.Utc);

    [Fact]
    public void AFactOnTheChangeFeedsTheMissingApprovalFlagOfTheNextDeployment()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        StoredRow before = h.Row("deployment-record", Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Deployment(h, change, "run-3001-prod"))).RowId!);
        Assert.True(before.Flag("isMissingApproval"));

        RuntimeOutcome reported = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-1", AuthorizationState.Authorized)));
        Assert.True(reported.Created);
        StoredRow fact = h.Row("evidence-link", reported.RowId!);
        Assert.Equal("itsm-authorization", Harness.Text(fact, "linkKind"));
        Assert.Equal("itsm-step", Harness.Text(fact, "authorizationSourceKind"));
        Assert.Equal("authorized", Harness.Text(fact, "authorizationState"));
        Assert.Equal("pipeline", Harness.Text(fact, "performedByActorKind"));
        Assert.Equal("as-reported", Harness.Text(fact, "evidenceLevel"));
        Assert.True(RuntimeJsonTestHelpers.Flag(RuntimeJsonTestHelpers.Member(reported.Payload, "authorization"), "authorized"));
        Assert.Equal("itsm-step", RuntimeJsonTestHelpers.Text(RuntimeJsonTestHelpers.Member(reported.Payload, "authorization"), "basis"));

        StoredRow after = h.Row("deployment-record", Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Deployment(h, change, "run-3002-prod"))).RowId!);
        Assert.False(after.Flag("isMissingApproval"));

        // A deployment record is evidence of what was known when it arrived (class F): the first one keeps its flag.
        Assert.True(h.Row("deployment-record", before.Id).Flag("isMissingApproval"));
        Assert.Equal("submitted", Harness.Text(h.Row("change-request", change), "statusMeaning"));
    }

    [Fact]
    public void ACancelledReportAfterAuthorizedRemovesTheAuthorization()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-1", AuthorizationState.Authorized)));
        RuntimeOutcome cancelled = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-2", AuthorizationState.Cancelled, Reported.AddMinutes(5))));

        JsonTreeNode authorization = RuntimeJsonTestHelpers.Member(cancelled.Payload, "authorization")!;
        Assert.False(RuntimeJsonTestHelpers.Flag(authorization, "authorized"));
        Assert.Equal("none", RuntimeJsonTestHelpers.Text(authorization, "basis"));
        Assert.Equal(cancelled.RowId, RuntimeJsonTestHelpers.Text(authorization, "decidingFactId"));
        Assert.Equal(2, h.Store.Rows("evidence-link").Count(l => Harness.Text(l, "subjectChangeRequest") == change));

        StoredRow deployed = h.Row("deployment-record", Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Deployment(h, change, "run-3003-prod"))).RowId!);
        Assert.True(deployed.Flag("isMissingApproval"));
        Assert.Equal("submitted", Harness.Text(h.Row("change-request", change), "statusMeaning"));
    }

    [Fact]
    public void ARecordedNumberAloneNeverCounts()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);

        RuntimeOutcome read = Harness.Ok(h.Runtime.Compose(Harness.PersonOne, new ComposeRequest("get_change_request") { ReadOnly = true }, call =>
        {
            Core.EvaluationResult<JsonTreeNode?> result = call.LinkedAuthorization(change)!;
            Assert.Equal("not-authorized", result.Outcome);
            Assert.Contains(result.Reasons, r => r.Code == ReasonCodes.AuthorizationNumberOnly);
            return result.Payload;
        }));
        Assert.False(RuntimeJsonTestHelpers.Flag(read.Payload, "authorized"));
        Assert.Equal("none", RuntimeJsonTestHelpers.Text(read.Payload, "basis"));

        StoredRow deployed = h.Row("deployment-record", Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Deployment(h, change, "run-3004-prod"))).RowId!);
        Assert.True(deployed.Flag("isMissingApproval"));
    }

    // Where no change tool step reports, the change manager attests on the change page (D-38): a person's own entry, a
    // composed call of the web app. The fact is the person's, it counts, and the change reads authorized by attestation.
    [Fact]
    public void TheChangeManagerAttestsOnTheChangePage()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        Assert.True(CanAttest(h, Harness.PersonTwo, change));
        Assert.True(CanAttest(h, Harness.PersonOne, change));
        Assert.False(CanAttest(h, Harness.PersonOf(Harness.Person3), change));
        Assert.False(CanAttest(h, Harness.AiClientOf1, change));

        RuntimeOutcome attested = Attest(h, Harness.PersonTwo, Report(change, "attest-1", AuthorizationState.Authorized));
        Harness.Ok(attested);
        StoredRow fact = h.Row("evidence-link", attested.RowId!);
        Assert.Equal("attestation", Harness.Text(fact, "authorizationSourceKind"));
        Assert.Equal("person", Harness.Text(fact, "performedByActorKind"));
        Assert.Equal(Harness.Person2, Harness.Text(fact, "createdByPrincipal"));
        Assert.Equal("checked", Harness.Text(fact, "evidenceLevel"));
        Assert.Equal("attestation", RuntimeJsonTestHelpers.Text(RuntimeJsonTestHelpers.Member(attested.Payload, "authorization"), "basis"));

        StoredRow deployed = h.Row("deployment-record", Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Deployment(h, change, "run-3005-prod"))).RowId!);
        Assert.False(deployed.Flag("isMissingApproval"));
    }

    // The business owner holds the accountable letter for a tier 1 normal change (C31), so they attest too.
    [Fact]
    public void TheAccountableBusinessOwnerAttests()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        RuntimeOutcome attested = Harness.Ok(Attest(h, Harness.PersonOne, Report(change, "attest-2", AuthorizationState.Authorized)));
        Assert.Equal("attestation", RuntimeJsonTestHelpers.Text(RuntimeJsonTestHelpers.Member(attested.Payload, "authorization"), "basis"));
    }

    [Fact]
    public void APersonWithoutAnAttesterRoleIsRefused()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        int links = h.Store.Rows("evidence-link").Count;

        RuntimeOutcome refused = Attest(h, Harness.PersonOf(Harness.Person3), Report(change, "attest-3", AuthorizationState.Authorized));
        Assert.False(refused.Succeeded);
        Assert.Equal("refused", refused.Outcome);
        Assert.True(refused.HasReason(ReasonCodes.ChangeAttesterNotInRole));
        Assert.Equal(links, h.Store.Rows("evidence-link").Count);
    }

    // AI never attests: an AI client acting for the change manager is refused, whatever the person holds.
    [Fact]
    public void AnAiClientNeverAttests()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);

        RuntimeOutcome refused = Attest(h, Harness.AiClientOf1, Report(change, "attest-4", AuthorizationState.Authorized));
        Assert.False(refused.Succeeded);
        Assert.True(refused.HasReason(ReasonCodes.ChangeAuthorizationSource));
        Assert.DoesNotContain(h.Store.Rows("evidence-link"), l => Harness.Text(l, "subjectChangeRequest") == change);
    }

    [Fact]
    public void AStepWithoutTheAuthorizationReporterGrantIsRefused()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);

        RuntimeOutcome refused = h.Runtime.RecordChangeAuthorization(Harness.BuildPipeline, Report(change, "chg-0042-9", AuthorizationState.Authorized));
        Assert.False(refused.Succeeded);
        Assert.True(refused.HasReason(ReasonCodes.ActorWorkloadGrantMissing));
    }

    [Fact]
    public void ANumberMismatchAndABuiltInChangeAreRefused()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        ChangeAuthorizationReport other = Report(change, "chg-0043-1", AuthorizationState.Authorized);
        other.ExternalChangeNumber = "CHG0043";
        RuntimeOutcome mismatch = h.Runtime.RecordChangeAuthorization(ChangeTool, other);
        Assert.False(mismatch.Succeeded);
        Assert.True(mismatch.HasReason(ReasonCodes.ChangeExternalNumberMismatch));

        // A built-in change in this linked install, as an earlier build left it: the engine now sets the mode of a new change.
        string builtIn = h.Store.Seed("change-request", "{\"title\":\"Built-in change\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-submitted\","
            + "\"statusMeaning\":\"submitted\",\"mode\":\"built-in\",\"plannedTarget\":\"" + h.TargetId + "\",\"createdByPrincipal\":\"" + Harness.Person1 + "\"}");
        ChangeAuthorizationReport onBuiltIn = Report(builtIn, "chg-0044-1", AuthorizationState.Authorized);
        onBuiltIn.ExternalChangeNumber = null;
        RuntimeOutcome notLinked = h.Runtime.RecordChangeAuthorization(ChangeTool, onBuiltIn);
        Assert.False(notLinked.Succeeded);
        Assert.True(notLinked.HasReason(ReasonCodes.ChangeNotLinked));

        RuntimeOutcome missing = h.Runtime.RecordChangeAuthorization(ChangeTool, Report("change-request-999999", "chg-0045-1", AuthorizationState.Authorized));
        Assert.Equal(RuntimeOutcome.NotFound, missing.Outcome);
    }

    // A retry with the same idempotency key returns the first fact and writes nothing; the same key with another report is
    // a conflict (document 25, section 8), as on the deployment route.
    [Fact]
    public void TheSameKeyReturnsTheFirstFactAndAnotherReportIsAConflict()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        RuntimeOutcome first = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-1", AuthorizationState.Authorized)));
        string dump = h.Store.Dump();

        RuntimeOutcome again = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-1", AuthorizationState.Authorized)));
        Assert.True(again.IsReplay);
        Assert.False(again.Created);
        Assert.Equal(first.RowId, again.RowId);
        Assert.False(RuntimeJsonTestHelpers.Flag(again.Payload, "created"));
        Assert.Equal(dump, h.Store.Dump());

        RuntimeOutcome conflict = h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-1", AuthorizationState.NotAuthorized));
        Assert.Equal(RuntimeOutcome.Conflict, conflict.Outcome);
        Assert.True(conflict.HasReason(ReasonCodes.RequestIdempotencyKeyReused));
        Assert.Equal(dump, h.Store.Dump());
    }

    // A recorded key answers only the caller that recorded it (security review of wave 5), and every caller has keys of
    // their own (G-15 per caller, fix round 3). The change manager attests with a key; the change tool's step that sends
    // the same key and the same report is never handed the person's attestation: its report is a fact of its own. A
    // step's key never blocks the person either. Each caller's own retry replays its own first fact, and nothing new is
    // written.
    [Fact]
    public void AnotherCallersKeyIsNeverReplayedAndNeverBlocks()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        RuntimeOutcome attested = Harness.Ok(Attest(h, Harness.PersonTwo, Report(change, "chg-0042-shared", AuthorizationState.Authorized)));

        RuntimeOutcome step = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-shared", AuthorizationState.Authorized)));
        Assert.True(step.Created);
        Assert.False(step.IsReplay);
        Assert.NotEqual(RuntimeJsonTestHelpers.Text(attested.Payload, "evidenceLinkId"), step.RowId);
        Assert.Equal("itsm-step", Harness.Text(h.Row("evidence-link", step.RowId!), "authorizationSourceKind"));
        Assert.Equal("itsm-step", RuntimeJsonTestHelpers.Text(step.Payload, "sourceKind"));
        string dump = h.Store.Dump();

        RuntimeOutcome stepAgain = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-shared", AuthorizationState.Authorized)));
        Assert.True(stepAgain.IsReplay);
        Assert.Equal(step.RowId, stepAgain.RowId);
        RuntimeOutcome again = Harness.Ok(Attest(h, Harness.PersonTwo, Report(change, "chg-0042-shared", AuthorizationState.Authorized)));
        Assert.False(RuntimeJsonTestHelpers.Flag(again.Payload, "created"));
        Assert.Equal(RuntimeJsonTestHelpers.Text(attested.Payload, "evidenceLinkId"), RuntimeJsonTestHelpers.Text(again.Payload, "evidenceLinkId"));
        Assert.Equal(dump, h.Store.Dump());

        RuntimeOutcome reported = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-step", AuthorizationState.Authorized)));
        RuntimeOutcome person = Harness.Ok(Attest(h, Harness.PersonTwo, Report(change, "chg-0042-step", AuthorizationState.Authorized)));
        Assert.True(RuntimeJsonTestHelpers.Flag(person.Payload, "created"));
        Assert.NotEqual(reported.RowId, RuntimeJsonTestHelpers.Text(person.Payload, "evidenceLinkId"));
        dump = h.Store.Dump();
        Assert.True(Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-step", AuthorizationState.Authorized))).IsReplay);
        Assert.Equal(reported.RowId, h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-step", AuthorizationState.Authorized)).RowId);
        Assert.Equal(dump, h.Store.Dump());

        // The same key with another report from the same caller is still a conflict.
        RuntimeOutcome conflict = h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-shared", AuthorizationState.NotAuthorized));
        Assert.Equal(RuntimeOutcome.Conflict, conflict.Outcome);
        Assert.True(conflict.HasReason(ReasonCodes.RequestIdempotencyKeyReused), conflict.ToString());
        Assert.Equal(dump, h.Store.Dump());
    }

    // The change tool step's default key is predictable (itsm-<number>-<state>-<reportedOn>, the itsm-steps samples). An
    // AI client that sends it first as the clientRequestId of any keyed write, such as save_intake_draft, takes nothing
    // from the step (G-15 per caller, fix round 3): the step's later "not authorized" report is recorded and decides, so an
    // earlier "authorized" fact no longer counts, and the step's retry replays its own report.
    [Fact]
    public void AnAiClientThatTakesTheStepsKeyFirstDoesNotStopItsReport()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "itsm-CHG0042-authorized-2026-11-22T08:50:00Z", AuthorizationState.Authorized)));
        DateTime later = Reported.AddMinutes(10);
        const string stepKey = "itsm-CHG0042-not-authorized-2026-11-22T09:00:00Z";
        Harness.Ok(h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft", CanonicalJson.Parse("{\"title\":\"Squat\"}")) { IdempotencyKey = stepKey }, call =>
            RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Squat\",\"need\":\"Squat need\"}")).RowId)))));
        Assert.Single(h.Store.Rows("audit-entry"), r => Harness.Text(r, "requestKey") == stepKey);

        RuntimeOutcome report = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, stepKey, AuthorizationState.NotAuthorized, later)));
        Assert.True(report.Created);
        JsonTreeNode authorization = RuntimeJsonTestHelpers.Member(report.Payload, "authorization")!;
        Assert.False(RuntimeJsonTestHelpers.Flag(authorization, "authorized"));
        Assert.Equal(report.RowId, RuntimeJsonTestHelpers.Text(authorization, "decidingFactId"));
        StoredRow recorded = h.Store.Rows("audit-entry").Single(r => Harness.Text(r, "operation") == EngineRuntime.ChangeAuthorizationRecordedOperation && Harness.Text(r, "rowId") == report.RowId);
        Assert.StartsWith(EngineRuntime.CallerKeyPrefix, Harness.Text(recorded, "requestKey"), StringComparison.Ordinal);

        string dump = h.Store.Dump();
        RuntimeOutcome retry = Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, stepKey, AuthorizationState.NotAuthorized, later)));
        Assert.True(retry.IsReplay);
        Assert.Equal(report.RowId, retry.RowId);
        Assert.Equal(dump, h.Store.Dump());
    }

    // A change authorization's key takes up to 200 characters, room for any of the engine's own key forms (settle 3 of
    // fix round 3). The change manager's attestation under a due-state key and the change tool's report under an approval
    // move's key are both refused as malformed input, and nothing is written; the same report under a key of its own is
    // then recorded.
    [Fact]
    public void AKeyInTheEnginesOwnFormIsRefusedOnAnAttestationAndAReport()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        string dump = h.Store.Dump();

        RuntimeOutcome attested = Attest(h, Harness.PersonTwo, Report(change, EngineRuntime.DueStateKeyPrefix + "expired|approval-record|00000000-0000-4000-8000-00000000d001", AuthorizationState.Authorized));
        RuntimeOutcome reported = h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, EngineRuntime.ApprovalMovedKeyPrefix + "00000000-0000-4000-8000-00000000d001", AuthorizationState.Authorized));
        foreach (RuntimeOutcome refused in new[] { attested, reported })
        {
            Assert.Equal(Core.Operations.OperationOutcomes.InvalidInput, refused.Outcome);
            Assert.True(refused.HasReason(ReasonCodes.InputMalformed), refused.ToString());
            // The field at fault is the report's idempotencyKey, never the key's value.
            Assert.Equal(EngineRuntime.IdempotencyKeyField, Assert.Single(refused.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);
        }

        Assert.Equal(dump, h.Store.Dump());
        Assert.True(Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "itsm-CHG0042-authorized-2026-11-22T08:50:00Z", AuthorizationState.Authorized))).Created);
    }

    // A linked change needs no decision: it is submitted with nobody asked and closed with its result, and it keeps the
    // mode it was created with (change.mode-fixed). A direct write of the authorization columns is refused: only the
    // change authorization step writes a fact.
    [Fact]
    public void ALinkedChangeClosesWithoutADecisionKeepsItsModeAndTakesNoDirectFact()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        RuntimeOutcome moved = h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", change, "{\"mode\":\"built-in\"}"));
        Assert.False(moved.Succeeded);
        Assert.True(moved.HasReason(ReasonCodes.ChangeModeFixed));

        RuntimeOutcome direct = h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("evidence-link",
            "{\"subjectKind\":\"change-request\",\"subjectChangeRequest\":\"" + change + "\",\"linkKind\":\"itsm-authorization\",\"url\":\"https://itsm.example.test/change/CHG0042\","
            + "\"label\":\"Attestation: authorized\",\"evidenceLevel\":\"checked\",\"capturedOn\":\"2026-11-22T09:00:00Z\",\"authorizationSourceKind\":\"attestation\",\"authorizationState\":\"authorized\",\"reportedOn\":\"2026-11-22T08:50:00Z\"}"));
        Assert.False(direct.Succeeded);
        Assert.True(direct.HasReason(ReasonCodes.EngineEffectOnly));

        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", change, "{\"status\":\"change-completed\",\"result\":\"succeeded\"}")));
        Assert.Equal("completed", Harness.Text(h.Row("change-request", change), "statusMeaning"));
        Assert.Null(h.Row("change-request", change).Text("authorizationDecision"));
    }

    // The mode per portfolio (28 Q2): a row that narrows change-management-mode to linked for one portfolio makes the
    // changes of its applications, and of the portfolios below it, linked, while the install stays built in.
    [Fact]
    public void TheMostSpecificModeRowOnThePortfolioPathGivesANewChangeItsMode()
    {
        const string Linked = "00000000-0000-4000-8000-00000000b001";
        const string Below = "00000000-0000-4000-8000-00000000b002";
        Harness h = Harness.Create("[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"change-management-mode-customer-services\",\"values\":{\"label\":\"Customer services keeps its own change tool\","
            + "\"valueType\":\"contract:change-management-mode\",\"value\":\"linked\",\"narrowsSettingKey\":\"change-management-mode\",\"portfolioId\":\"" + Linked + "\"}}]");
        h.Store.Seed("portfolio", "{\"level\":\"department\",\"isActive\":true}", Linked);
        h.Store.Seed("portfolio", "{\"level\":\"team\",\"isActive\":true,\"parentPortfolio\":\"" + Linked + "\"}", Below);
        string inside = h.Store.Seed("business-application", "{\"recordNumber\":\"APP-0002\",\"purpose\":\"Fixture case desk\",\"applicationKind\":\"power-platform-app\",\"portfolio\":\"" + Below + "\","
            + "\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-1\",\"lifecycleStage\":\"operate\",\"configurationSetVersion\":1}");

        RuntimeOutcome modes = Harness.Ok(h.Runtime.Compose(Harness.PersonOne, new ComposeRequest("save_change_request_draft") { ReadOnly = true }, call =>
            RuntimeJsonTestHelpers.Object(
                ("inside", JsonTreeNode.FromString(call.ChangeManagementMode(inside))),
                ("outside", JsonTreeNode.FromString(call.ChangeManagementMode(h.ApplicationId))))));
        Assert.Equal("linked", RuntimeJsonTestHelpers.Text(modes.Payload, "inside"));
        Assert.Equal("built-in", RuntimeJsonTestHelpers.Text(modes.Payload, "outside"));
    }

    // The engine sets the mode (security review of wave 5): a caller who names linked mode for an application whose
    // portfolio path gives built-in mode is refused, a new change without a mode takes its path's mode, and a linked draft
    // never moves to an application of a built-in portfolio, where it would skip that application's approvals.
    [Fact]
    public void TheEngineSetsTheModeAndALinkedDraftNeverMovesToABuiltInApplication()
    {
        const string Linked = "00000000-0000-4000-8000-00000000b011";
        Harness h = Harness.Create("[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"change-management-mode-customer-services\",\"values\":{\"label\":\"Customer services keeps its own change tool\","
            + "\"valueType\":\"contract:change-management-mode\",\"value\":\"linked\",\"narrowsSettingKey\":\"change-management-mode\",\"portfolioId\":\"" + Linked + "\"}}]");
        h.Store.Seed("portfolio", "{\"level\":\"department\",\"isActive\":true}", Linked);
        string inside = h.Store.Seed("business-application", "{\"recordNumber\":\"APP-0002\",\"purpose\":\"Fixture case desk\",\"applicationKind\":\"power-platform-app\",\"portfolio\":\"" + Linked + "\","
            + "\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-1\",\"lifecycleStage\":\"operate\",\"configurationSetVersion\":1}");

        RuntimeOutcome chosen = h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"Chosen mode\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-draft\",\"mode\":\"linked\","
            + "\"externalChangeNumber\":\"CHG0050\",\"externalChangeUrl\":\"https://itsm.example.test/change/CHG0050\"}"));
        Assert.False(chosen.Succeeded);
        Assert.True(chosen.HasReason(ReasonCodes.ChangeModeFixed), chosen.ToString());

        string draft = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"Case desk change\",\"businessApplication\":\"" + inside + "\",\"changeType\":\"normal\",\"status\":\"change-draft\","
            + "\"externalChangeNumber\":\"CHG0051\",\"externalChangeUrl\":\"https://itsm.example.test/change/CHG0051\"}"))).RowId!;
        Assert.Equal("linked", Harness.Text(h.Row("change-request", draft), "mode"));

        RuntimeOutcome moved = h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", draft, "{\"businessApplication\":\"" + h.ApplicationId + "\"}"));
        Assert.False(moved.Succeeded);
        Assert.True(moved.HasReason(ReasonCodes.ChangeModeFixed), moved.ToString());
        Assert.Equal(inside, Harness.Text(h.Row("change-request", draft), "businessApplication"));

        string builtIn = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"Estate change\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-draft\"}"))).RowId!;
        Assert.Equal("built-in", Harness.Text(h.Row("change-request", builtIn), "mode"));
    }

    // An attestation stands where the change authorization approval would (security review of wave 5): the
    // separation rules in force judge it. Balanced refuses self-approval at tier 3, so the change manager who created a tier
    // 3 linked change does not attest it, and another attester does. The change page's read asks the same rules
    // (canAttest), so it never offers the creator an attestation the engine refuses.
    [Fact]
    public void TheCreatorOfATierThreeChangeDoesNotAttestIt()
    {
        Harness h = Harness.Create(LinkedOperations);
        string app = h.Store.Seed("business-application", "{\"recordNumber\":\"APP-0003\",\"purpose\":\"Fixture payments\",\"applicationKind\":\"power-platform-app\",\"portfolio\":\"" + h.PortfolioId + "\","
            + "\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-3\",\"lifecycleStage\":\"operate\",\"configurationSetVersion\":1}");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + app + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Harness.Person1 + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}");
        string change = SubmittedLinkedChange(h, Harness.PersonTwo, app);
        Assert.False(CanAttest(h, Harness.PersonTwo, change));

        RuntimeOutcome own = Attest(h, Harness.PersonTwo, Report(change, "attest-own", AuthorizationState.Authorized));
        Assert.False(own.Succeeded);
        Assert.True(own.HasReason(ReasonCodes.ChangeAttesterSeparation), own.ToString());
        Assert.DoesNotContain(h.Store.Rows("evidence-link"), l => Harness.Text(l, "subjectChangeRequest") == change);

        string other = SubmittedLinkedChange(h, Harness.PersonOne, app);
        Assert.True(CanAttest(h, Harness.PersonTwo, other));
        RuntimeOutcome attested = Harness.Ok(Attest(h, Harness.PersonTwo, Report(other, "attest-other", AuthorizationState.Authorized)));
        Assert.Equal("attestation", RuntimeJsonTestHelpers.Text(RuntimeJsonTestHelpers.Member(attested.Payload, "authorization"), "basis"));
    }

    // The attester attests where no change tool step reports (28 Q22; security review of wave 5): once the change
    // tool's step has reported, its report decides. A later attestation that says authorized never turns the change tool's
    // not authorized into authorized, and the next deployment is flagged.
    [Fact]
    public void AnAttestationNeverOverridesTheChangeToolsReport()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        Harness.Ok(h.Runtime.RecordChangeAuthorization(ChangeTool, Report(change, "chg-0042-no", AuthorizationState.NotAuthorized)));

        RuntimeOutcome attested = Harness.Ok(Attest(h, Harness.PersonTwo, Report(change, "attest-over", AuthorizationState.Authorized, Reported.AddMinutes(10))));
        JsonTreeNode authorization = RuntimeJsonTestHelpers.Member(attested.Payload, "authorization")!;
        Assert.False(RuntimeJsonTestHelpers.Flag(authorization, "authorized"));
        Assert.Equal("none", RuntimeJsonTestHelpers.Text(authorization, "basis"));

        RuntimeOutcome read = Harness.Ok(h.Runtime.Compose(Harness.PersonOne, new ComposeRequest("get_change_request") { ReadOnly = true }, call =>
        {
            Core.EvaluationResult<JsonTreeNode?> result = call.LinkedAuthorization(change)!;
            Assert.Contains(result.Reasons, r => r.Code == ReasonCodes.AuthorizationStepReports);
            return result.Payload;
        }));
        Assert.False(RuntimeJsonTestHelpers.Flag(read.Payload, "authorized"));
        StoredRow deployed = h.Row("deployment-record", Harness.Ok(h.Runtime.RecordDeployment(Harness.BuildPipeline, Deployment(h, change, "run-3006-prod"))).RowId!);
        Assert.True(deployed.Flag("isMissingApproval"));
    }

    // An attestation is judged like an approval answer (security review of wave 5): the business owner, an attester
    // at tier 1, can no longer attest once their confirmed leave has begun, and the refusal says why without the date.
    [Fact]
    public void AnOwnerWhoCannotActNoLongerAttests()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        Assert.True(CanAttest(h, Harness.PersonOne, change));
        string reference = h.Store.Rows("principal-reference").Single(r => Harness.Text(r, "entraObjectId") == Harness.Person1).Id;
        Harness.Ok(h.Runtime.Compose(Harness.PersonTwo, new ComposeRequest("record_owner_leave"), call =>
        {
            call.RecordPrincipalFacts(reference, "2026-11-22", null);
            return null;
        }));

        Assert.False(CanAttest(h, Harness.PersonOne, change));
        RuntimeOutcome refused = Attest(h, Harness.PersonOne, Report(change, "attest-leaver", AuthorizationState.Authorized));
        Assert.False(refused.Succeeded);
        Assert.True(refused.HasReason(ReasonCodes.ChangeAttesterNotInRole), refused.ToString());
        Assert.Contains("can no longer act", refused.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("2026-11-22", refused.ToString(), StringComparison.Ordinal);
        Assert.True(CanAttest(h, Harness.PersonTwo, change));
    }

    // "Can still act" applies to an owner role only (canAttest, fix round 3 settle): a product role held through a group
    // counts as long as the binding stands, as an approval answer through a product role does. The change manager
    // (person 2, through the platform admins' group) whose confirmed leave has begun still reads canAttest true, and the
    // write takes the attestation.
    [Fact]
    public void AProductRoleAttesterPastALeaveDateStillAttests()
    {
        Harness h = Harness.Create(LinkedOperations);
        string change = SubmittedLinkedChange(h);
        string reference = h.Store.Rows("principal-reference").Single(r => Harness.Text(r, "entraObjectId") == Harness.Person2).Id;
        Harness.Ok(h.Runtime.Compose(Harness.PersonTwo, new ComposeRequest("record_owner_leave"), call =>
        {
            call.RecordPrincipalFacts(reference, "2026-11-22", null);
            return null;
        }));

        Assert.True(CanAttest(h, Harness.PersonTwo, change));
        RuntimeOutcome attested = Harness.Ok(Attest(h, Harness.PersonTwo, Report(change, "attest-manager-on-leave", AuthorizationState.Authorized)));
        Assert.Equal("attestation", RuntimeJsonTestHelpers.Text(RuntimeJsonTestHelpers.Member(attested.Payload, "authorization"), "basis"));
    }

    // ---- Helpers ----

    // A linked change the caller drafts for the application and submits: nobody is asked.
    private static string SubmittedLinkedChange(Harness h, CallerIdentity caller, string application)
    {
        string change = Harness.Ok(h.Runtime.Write(caller, WriteCommand.Create("change-request",
            "{\"title\":\"Fixture linked change\",\"businessApplication\":\"" + application + "\",\"changeType\":\"normal\",\"status\":\"change-draft\","
            + "\"externalChangeNumber\":\"CHG0042\",\"externalChangeUrl\":\"https://itsm.example.test/change/CHG0042\",\"plannedTarget\":\"" + h.TargetId + "\","
            + "\"windowStart\":\"2026-11-22T08:00:00Z\",\"windowEnd\":\"2026-11-22T10:00:00Z\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(caller, WriteCommand.Update("change-request", change, "{\"status\":\"change-submitted\"}")));
        return change;
    }

    // Person 1 drafts a normal change for the estate application in linked mode, with the change tool's number and link,
    // and submits it: nobody is asked.
    private static string SubmittedLinkedChange(Harness h)
    {
        string change = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"Fixture linked change\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-draft\",\"mode\":\"linked\","
            + "\"externalChangeNumber\":\"CHG0042\",\"externalChangeUrl\":\"https://itsm.example.test/change/CHG0042\",\"plannedTarget\":\"" + h.TargetId + "\","
            + "\"windowStart\":\"2026-11-22T08:00:00Z\",\"windowEnd\":\"2026-11-22T10:00:00Z\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", change, "{\"status\":\"change-submitted\"}")));
        return change;
    }

    private static ChangeAuthorizationReport Report(string change, string key, AuthorizationState state, DateTime? reportedOn = null)
    {
        return new ChangeAuthorizationReport(key, change, state, "https://itsm.example.test/change/CHG0042", reportedOn ?? Reported) { ExternalChangeNumber = "CHG0042" };
    }

    private static RuntimeOutcome Attest(Harness h, CallerIdentity caller, ChangeAuthorizationReport report)
    {
        return h.Runtime.Compose(caller, new ComposeRequest(EngineRuntime.ChangeAuthorizationApi), call =>
        {
            call.RecordChangeAuthorization(report, out JsonTreeNode? payload);
            return payload;
        });
    }

    private static bool CanAttest(Harness h, CallerIdentity caller, string change)
    {
        RuntimeOutcome read = Harness.Ok(h.Runtime.Compose(caller, new ComposeRequest("get_change_request") { ReadOnly = true }, call =>
            RuntimeJsonTestHelpers.Object(("canAttest", JsonTreeNode.FromBoolean(call.CanAttest(change))))));
        return RuntimeJsonTestHelpers.Flag(read.Payload, "canAttest");
    }

    private static DeploymentReport Deployment(Harness h, string change, string key)
    {
        return new DeploymentReport(key, h.ApplicationId, "fixture-solution", "1.0.0", new DateTime(2026, 11, 22, 8, 55, 0, DateTimeKind.Utc))
        {
            TargetExternalId = "fixture-env-prod",
            ArtifactKindKey = "solution",
            ChangeRequestId = change,
            RunUrl = "https://pipelines.example.test/runs/3001",
            CodeApprovalKind = CodeApprovalKind.Person,
        };
    }
}
