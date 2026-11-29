using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// A rejection sends the work back (document 25, B25-26, which amends B25-8): when the engine rejects the decision a
// request's submit opened, the request goes back to whoever submitted it, in the same transaction as the rejection. An
// intake or change request goes back to draft; a configuration draft is discarded with the reason rejected, and is revised
// as a new draft. Only the submit's own decision sends a subject back, and work already done on a change keeps it
// submitted. The rejected decision stays on record, and the next submit opens a new decision with new requests.
public sealed class ReturnToDraftTests
{
    private const string RejectReason = "Say which depots and van routes it covers.";

    // ---- Intake ----

    // The platform admin rejects the requester's intake decision. In the same call the request reads draft, its Triage
    // Decision still names the rejected decision, the named business owner and the tier assessment stay, and every
    // pending request is canceled. The requester edits the draft and submits it again, which opens a new decision.
    [Fact]
    public void ARejectedIntakeGoesBackToTheRequestersDraftAndASecondSubmitOpensANewDecision()
    {
        Harness h = Harness.Create();
        (string intake, string decision, JsonTreeNode? requested) = SubmittedIntake(h, businessOwner: Harness.Person3);
        int assessments = h.Store.Rows("tier-assessment").Count(a => Harness.Text(a, "intakeRequest") == intake);

        RuntimeOutcome answered = Harness.Ok(h.Answer(h.CountingRecord(requested), "approval-rejected", Harness.Person2, typedReason: RejectReason));

        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        StoredRow back = h.Row("intake-request", intake);
        Assert.Equal("draft", Harness.Text(back, "statusMeaning"));
        Assert.Equal("intake-draft", Harness.Text(back, "status"));
        Assert.Equal(decision, Harness.Text(back, "triageDecision"));
        Assert.Equal(Harness.Person3, Harness.Text(back, "businessOwner"));
        Assert.Equal("engine", Harness.Text(back, "performedByActorKind"));
        Assert.Equal(assessments, h.Store.Rows("tier-assessment").Count(a => Harness.Text(a, "intakeRequest") == intake));
        Assert.DoesNotContain(h.Store.Rows("approval-record"), r => Harness.Text(r, "decision") == decision && Harness.Text(r, "outcomeMeaning") == "pending");
        Assert.Contains(answered.Writes, w => w.Entity == "intake-request" && w.Effect == EffectKind.UpdateSubject && w.IsEngineNested);

        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "subject-returned");
        Assert.Equal("Intake Request", Harness.Text(audit, "entityName"));
        Assert.Equal(intake, Harness.Text(audit, "rowId"));
        Assert.Equal(decision, RuntimeJsonTestHelpers.Text(audit.Column("changedValuesJson"), "basisDecision"));
        Assert.Equal(Harness.Person1, RuntimeJsonTestHelpers.Text(audit.Column("changedValuesJson"), "returnedTo"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "subject-updated");

        // The requester revises the draft and submits it again: a new decision with new requests.
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("intake-request", intake, "{\"need\":\"Track spare parts back from the north and east depots\"}")));
        (string second, JsonTreeNode? again) = Submit(h, intake);
        Assert.NotEqual(decision, second);
        Assert.Equal("submitted", Harness.Text(h.Row("intake-request", intake), "statusMeaning"));
        Assert.Equal(second, Harness.Text(h.Row("intake-request", intake), "triageDecision"));
        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.NotEmpty(RuntimeJsonTestHelpers.Strings(again, "approvalRecordIds"));
        Assert.All(RuntimeJsonTestHelpers.Strings(again, "approvalRecordIds"), id => Assert.Equal(second, Harness.Text(h.Row("approval-record", id), "decision")));
    }

    // The return never depends on the decision's outcome being set.
    [Fact]
    public void ARejectedIntakeWithNoOutcomeStillReturns()
    {
        Harness h = Harness.Create();
        (string intake, string decision, JsonTreeNode? requested) = SubmittedIntake(h, withOutcome: false);
        Assert.Null(h.Row("decision", decision).Text("outcome"));

        Harness.Ok(h.Answer(h.CountingRecord(requested), "approval-rejected", Harness.Person2, typedReason: RejectReason));

        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.Equal("draft", Harness.Text(h.Row("intake-request", intake), "statusMeaning"));
    }

    // Other decisions about the same request leave it alone: a priority decision, and a PMO's proposal to decline it.
    // Only the request's own submit decision (its Triage Decision) sends it back.
    [Fact]
    public void ARejectedPriorityDecisionAndAPmoDeclineProposalLeaveTheRequestSubmitted()
    {
        Harness h = Harness.Create();
        (string intake, string own, _) = SubmittedIntake(h, linkApplication: true);

        string priority = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"priority\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake + "\",\"statement\":\"Fund it this quarter\",\"status\":\"decision-proposed\"}"))).RowId!;
        RuntimeOutcome priorityAnswer = Harness.Ok(h.Answer(FirstCounting(h, Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, priority)).Payload), "approval-rejected", Harness.Person1, typedReason: "Not this quarter."));
        Assert.Equal("rejected", Harness.Text(h.Row("decision", priority), "statusMeaning"));
        Assert.Equal("submitted", Harness.Text(h.Row("intake-request", intake), "statusMeaning"));
        Assert.False(priorityAnswer.HasReason(ReasonCodes.SubjectChangeSkipped));

        string decline = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake + "\",\"statement\":\"Decline the request\",\"outcome\":\"decline\",\"status\":\"decision-proposed\"}"))).RowId!;
        RuntimeOutcome declineAnswer = Harness.Ok(h.Answer(h.CountingRecord(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decline)).Payload), "approval-rejected", Harness.Person2, typedReason: "Keep it open."));
        Assert.Equal("rejected", Harness.Text(h.Row("decision", decline), "statusMeaning"));
        Assert.True(declineAnswer.HasReason(ReasonCodes.SubjectChangeSkipped), declineAnswer.ToString());

        StoredRow still = h.Row("intake-request", intake);
        Assert.Equal("submitted", Harness.Text(still, "statusMeaning"));
        Assert.Equal(own, Harness.Text(still, "triageDecision"));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", own), "statusMeaning"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "subject-returned");
    }

    // The business owner the request names consented to the version that was rejected. That consent does not count for
    // the revised request: the owner consents again, to what they see, before the Accept gate counts them.
    [Fact]
    public void AConsentGivenToTheRejectedVersionIsNotCounted()
    {
        Harness h = Harness.Create();
        (string intake, string first, JsonTreeNode? requested) = SubmittedIntake(h, businessOwner: Harness.Person3);
        Harness.Ok(h.Answer(h.ConsentRecord(requested), "approval-approved", Harness.Person3));
        Harness.Ok(h.Answer(h.CountingRecord(requested), "approval-rejected", Harness.Person2, typedReason: RejectReason));
        Assert.Equal("rejected", Harness.Text(h.Row("decision", first), "statusMeaning"));
        Assert.Equal("draft", Harness.Text(h.Row("intake-request", intake), "statusMeaning"));

        (string second, JsonTreeNode? again) = Submit(h, intake);
        string consentAgain = h.ConsentRecord(again);
        Assert.Equal(Harness.Person3, Harness.Text(h.Row("approval-record", consentAgain), "askedPrincipal"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", consentAgain), "outcomeMeaning"));
        Harness.Ok(h.Answer(h.CountingRecord(again), "approval-approved", Harness.Person2));

        Assert.Equal("proposed", Harness.Text(h.Row("decision", second), "statusMeaning"));
        Assert.DoesNotContain(h.Store.Rows("owner-assignment"), o => Harness.Text(o, "principal") == Harness.Person3);

        Harness.Ok(h.Answer(h.ConsentRecord(again), "approval-approved", Harness.Person3));
        Assert.Equal("accepted", Harness.Text(h.Row("decision", second), "statusMeaning"));
        Assert.Contains(h.Store.Rows("owner-assignment"), o => Harness.Text(o, "principal") == Harness.Person3 && Harness.Text(o, "ownershipDecision") == second);
    }

    // ---- Change ----

    // A deployment record already names the change when its authorization is rejected: deployed work cannot be redrafted,
    // so the change stays submitted, its authorization reads rejected, and the engine warns.
    [Fact]
    public void AChangeDeployedBeforeItsAuthorizationStaysSubmittedWhenRejected()
    {
        Harness h = Harness.Create();
        (string change, string decision) = SubmittedChange(h, "Refresh the fleet table");
        h.Store.Seed("deployment-record", "{\"changeRequest\":\"" + change + "\",\"businessApplication\":\"" + h.ApplicationId + "\",\"deploymentTarget\":\"" + h.TargetId + "\",\"result\":\"deployment-succeeded\",\"resultMeaning\":\"completed\"}");

        RuntimeOutcome answered = Harness.Ok(h.Answer(PendingRecord(h, decision), "approval-rejected", Harness.Person1, typedReason: "The window falls in the month-end close."));

        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.Equal("submitted", Harness.Text(h.Row("change-request", change), "statusMeaning"));
        Assert.True(answered.HasReason(ReasonCodes.SubjectChangeSkipped), answered.ToString());
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "subject-returned");
    }

    // A change rejected for being too broad is narrowed on its draft: the creator removes an affected application, and
    // OP-12 counts one application fewer, so the change fits the standard change model again (at most one application).
    // An affected application is removed only while its change is a draft, and only by the change's creator.
    [Fact]
    public void ADraftChangeDropsAnAffectedApplicationAndOp12CountsOneFewer()
    {
        const string ApprovingDecision = "fixture-decision-model-approval";
        Harness h = Harness.Create("[{\"op\":\"upsert\",\"entity\":\"standard-change-model\",\"key\":\"routine-maintenance\",\"values\":{\"approvedByDecisionId\":\"" + ApprovingDecision + "\"}}]");
        h.Store.Seed("decision", "{\"decisionType\":\"configuration-change\",\"subjectKind\":\"configuration-draft\",\"status\":\"decision-accepted\",\"statusMeaning\":\"accepted\",\"configurationSetVersion\":1}", ApprovingDecision);
        string other = h.Store.Seed("business-application", "{\"recordNumber\":\"APP-0002\",\"purpose\":\"Fixture fleet table\",\"applicationKind\":\"power-platform-app\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-1\",\"lifecycleStage\":\"operate\",\"configurationSetVersion\":1}");
        string change = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"Renew the connection\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"standard\",\"standardChangeModel\":\"routine-maintenance\",\"status\":\"change-draft\",\"mode\":\"built-in\","
            + "\"windowStart\":\"2026-11-28T06:00:00Z\",\"windowEnd\":\"2026-11-28T08:00:00Z\",\"plannedTarget\":\"" + h.TargetId + "\"}"))).RowId!;
        string affected = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("affected-application", "{\"changeRequest\":\"" + change + "\",\"businessApplication\":\"" + other + "\"}"))).RowId!;
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("decision",
            "{\"decisionType\":\"change-authorization\",\"subjectKind\":\"change-request\",\"subjectChangeRequest\":\"" + change + "\",\"subjectApplication\":\"" + h.ApplicationId + "\","
            + "\"statement\":\"Authorize the change: Renew the connection\",\"outcome\":\"authorize\",\"status\":\"decision-proposed\"}"))).RowId!;
        Assert.Contains("affects 2 applications", AffectedCountFailure(h, decision) ?? string.Empty, StringComparison.Ordinal);

        RuntimeOutcome byOther = h.Runtime.Write(Harness.PersonTwo, WriteCommand.Delete("affected-application", affected));
        Assert.False(byOther.Succeeded);
        Assert.True(byOther.HasReason(ReasonCodes.RecordDeleteNotAllowed));

        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Delete("affected-application", affected)));
        Assert.Null(h.Store.Get("affected-application", affected));
        Assert.Null(AffectedCountFailure(h, decision));

        // Once the change is submitted, its affected applications stay as the approvers see them.
        string kept = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("affected-application", "{\"changeRequest\":\"" + change + "\",\"businessApplication\":\"" + other + "\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", change, "{\"status\":\"change-submitted\"}")));
        RuntimeOutcome submitted = h.Runtime.Write(Harness.PersonOne, WriteCommand.Delete("affected-application", kept));
        Assert.False(submitted.Succeeded);
        Assert.True(submitted.HasReason(ReasonCodes.RecordDeleteNotAllowed));
    }

    // ---- Configuration ----

    // The configuration admin rejects the configuration change decision of a submitted draft: the draft is discarded
    // with the reason rejected, Change Decision unchanged, no version is created, and the draft never changes again (G-16).
    [Fact]
    public void ARejectedConfigurationChangeDiscardsItsDraft()
    {
        Harness h = Harness.Create();
        const string Patch = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":["
            + "{\"op\":\"upsert\",\"entity\":\"standard-change-model\",\"key\":\"routine-maintenance\",\"values\":{\"label\":\"Routine maintenance in a short window\"}}]}";
        (string draft, string decision, string record) = SubmittedDraft(h, Patch, "configuration-change");

        Harness.Ok(h.Answer(record, "approval-rejected", Harness.Person1, typedReason: "Wait for the audit."));

        AssertDiscarded(h, draft, decision);
    }

    // The same for a gate policy change decision: it is the draft's own change decision too.
    [Fact]
    public void ARejectedGatePolicyChangeDiscardsItsDraft()
    {
        Harness h = Harness.Create();
        const string Patch = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":["
            + "{\"op\":\"upsert\",\"entity\":\"gate-policy\",\"key\":\"gp-development\",\"values\":{\"label\":\"Development stays ungoverned\"}}]}";
        (string draft, string decision, string record) = SubmittedDraft(h, Patch, "gate-policy-change");

        Harness.Ok(h.Answer(record, "approval-rejected", Harness.Person1, typedReason: "Not before the next review."));

        AssertDiscarded(h, draft, decision);
    }

    // A person withdraws a configuration draft: Discard Reason takes the model value withdrawn, never the typed text,
    // which goes on the withdrawn decision's Reason (C46 Discard Reason is text(20)).
    [Fact]
    public void AWithdrawnDraftKeepsTheModelValueAsItsDiscardReason()
    {
        Harness h = Harness.Create();
        const string Patch = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":["
            + "{\"op\":\"upsert\",\"entity\":\"standard-change-model\",\"key\":\"routine-maintenance\",\"values\":{\"label\":\"Routine maintenance in a short window\"}}]}";
        (string draft, _, _) = SubmittedDraft(h, Patch, "configuration-change");

        Harness.Ok(h.Runtime.Compose(Harness.PersonOne, new ComposeRequest("withdraw_record"), call =>
        {
            call.DiscardConfigurationDraft(draft, "The audit team asked us to wait until the quarter closes.");
            return null;
        }));

        StoredRow withdrawn = h.Row("configuration-draft", draft);
        Assert.Equal("discarded", Harness.Text(withdrawn, "draftStatus"));
        Assert.Equal("withdrawn", Harness.Text(withdrawn, "discardReason"));
    }

    // ---- The transaction ----

    // The return is part of the rejection: when the store fails to commit the return, the rejection is not written
    // either. The decision stays proposed, its requests stay pending, and the request stays submitted.
    [Fact]
    public void AStoreFailureOnTheReturnRollsBackTheRejection()
    {
        Harness h = Harness.Create();
        (string intake, string decision, JsonTreeNode? requested) = SubmittedIntake(h);
        string record = h.CountingRecord(requested);
        var failing = new FailingReturnStore(h.Store);
        var runtime = new EngineRuntime(failing, h.Store, Harness.Catalog, clock: h.Clock);
        string after = "{\"outcome\":\"approval-rejected\",\"approver\":\"" + Harness.Person2 + "\",\"approverActorKind\":\"person\",\"approverPrincipalKind\":\"user\","
            + "\"respondedOn\":\"2026-11-22T09:00:00Z\",\"approverHoldsRequiredRole\":true,\"channel\":\"teams\",\"typedReason\":\"" + RejectReason + "\"}";

        Assert.Throws<InvalidOperationException>(() => runtime.Write(Harness.ApprovalRunner, WriteCommand.Update("approval-record", record, after)));

        Assert.True(failing.Refused);
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", record), "outcomeMeaning"));
        Assert.Equal("submitted", Harness.Text(h.Row("intake-request", intake), "statusMeaning"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "subject-returned");
    }

    // A requester withdraws while an approver rejects: whichever commits first wins, and the other still holds.
    // Withdrawn first: the rejection finds the request withdrawn and final, warns, and is still written. Rejected first:
    // the request is a draft again, and the requester can still withdraw the draft.
    [Fact]
    public void ARequesterWithdrawsWhileAnApproverRejects()
    {
        Harness h = Harness.Create();
        (string withdrawnFirst, string decision1, JsonTreeNode? requested1) = SubmittedIntake(h);
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("intake-request", withdrawnFirst, "{\"status\":\"intake-withdrawn\"}")));
        RuntimeOutcome late = Harness.Ok(h.Answer(h.CountingRecord(requested1), "approval-rejected", Harness.Person2, typedReason: RejectReason));
        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision1), "statusMeaning"));
        Assert.Equal("withdrawn", Harness.Text(h.Row("intake-request", withdrawnFirst), "statusMeaning"));
        Assert.True(late.HasReason(ReasonCodes.SubjectChangeSkipped), late.ToString());

        (string rejectedFirst, string decision2, JsonTreeNode? requested2) = SubmittedIntake(h);
        Harness.Ok(h.Answer(h.CountingRecord(requested2), "approval-rejected", Harness.Person2, typedReason: RejectReason));
        Assert.Equal("draft", Harness.Text(h.Row("intake-request", rejectedFirst), "statusMeaning"));
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("intake-request", rejectedFirst, "{\"status\":\"intake-withdrawn\"}")));
        Assert.Equal("withdrawn", Harness.Text(h.Row("intake-request", rejectedFirst), "statusMeaning"));
        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision2), "statusMeaning"));
    }

    // A request a decision names is never deleted, not even as a draft sent back: the rejected decision keeps pointing at
    // it. The requester withdraws it instead.
    [Fact]
    public void ASentBackDraftIsNeverDeleted()
    {
        Harness h = Harness.Create();
        (string intake, _, JsonTreeNode? requested) = SubmittedIntake(h);
        Harness.Ok(h.Answer(h.CountingRecord(requested), "approval-rejected", Harness.Person2, typedReason: RejectReason));

        RuntimeOutcome deleted = h.Runtime.Write(Harness.PersonOne, WriteCommand.Delete("intake-request", intake));

        Assert.False(deleted.Succeeded);
        Assert.True(deleted.HasReason(ReasonCodes.RecordDeleteNotAllowed));
        Assert.NotNull(h.Store.Get("intake-request", intake));
    }

    // ---- Helpers ----

    // An intake request its requester submitted, with the intake decision the submit opened, as submit_record does: the
    // request moves to submitted, a proposed decision opens, the request's Triage Decision names it, and its approvals
    // are requested. Tier 2 answers, so a person decides.
    internal static (string Intake, string Decision, JsonTreeNode? Requested) SubmittedIntake(Harness h, string? businessOwner = null, bool withOutcome = true, bool linkApplication = false)
    {
        string intake = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("intake-request",
            "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture spare parts returns\",\"need\":\"Track spare parts back from field vans\",\"proposedKind\":\"power-platform-app\","
            + (linkApplication ? "\"businessApplication\":\"" + h.ApplicationId + "\"," : string.Empty)
            + (businessOwner == null ? string.Empty : "\"businessOwner\":\"" + businessOwner + "\",") + "\"status\":\"intake-draft\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("tier-assessment",
            "{\"intakeRequest\":\"" + intake + "\",\"answersJson\":" + Harness.Answers(tierTwo: true) + ",\"assessedBy\":\"" + Harness.Person1 + "\"}")));
        (string decision, JsonTreeNode? requested) = Submit(h, intake, withOutcome);
        return (intake, decision, requested);
    }

    // The requester submits the draft: submitted, a new intake decision, Triage Decision names it, approvals requested.
    internal static (string Decision, JsonTreeNode? Requested) Submit(Harness h, string intake, bool withOutcome = true)
    {
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("intake-request", intake, "{\"status\":\"intake-submitted\"}")));
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("decision",
            "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake + "\",\"statement\":\"Accept the intake request: spare parts returns\","
            + (withOutcome ? "\"outcome\":\"accept\"," : string.Empty) + "\"status\":\"decision-proposed\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("intake-request", intake, "{\"triageDecision\":\"" + decision + "\"}")));
        JsonTreeNode? requested = Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonOne, decision)).Payload;
        return (decision, requested);
    }

    // A change request its creator submitted, with the authorization decision its submit opened, approvals requested.
    internal static (string Change, string Decision) SubmittedChange(Harness h, string title)
    {
        string change = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("change-request",
            "{\"title\":\"" + title + "\",\"businessApplication\":\"" + h.ApplicationId + "\",\"changeType\":\"normal\",\"status\":\"change-draft\",\"mode\":\"built-in\","
            + "\"windowStart\":\"2026-11-28T06:00:00Z\",\"windowEnd\":\"2026-11-28T08:00:00Z\",\"plannedTarget\":\"" + h.TargetId + "\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", change, "{\"status\":\"change-submitted\"}")));
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("decision",
            "{\"decisionType\":\"change-authorization\",\"subjectKind\":\"change-request\",\"subjectChangeRequest\":\"" + change + "\",\"subjectApplication\":\"" + h.ApplicationId + "\","
            + "\"statement\":\"Authorize the change: " + title + "\",\"outcome\":\"authorize\",\"status\":\"decision-proposed\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("change-request", change, "{\"authorizationDecision\":\"" + decision + "\"}")));
        Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonOne, decision));
        return (change, decision);
    }

    internal static string PendingRecord(Harness h, string decision)
    {
        return h.Store.Rows("approval-record").First(r => Harness.Text(r, "decision") == decision && Harness.Text(r, "outcomeMeaning") == "pending" && !r.Flag("isConsultation")).Id;
    }

    private static string FirstCounting(Harness h, JsonTreeNode? requested)
    {
        return RuntimeJsonTestHelpers.Strings(requested, "approvalRecordIds").First(id => !h.Row("approval-record", id).Flag("isConsultation"));
    }

    private static (string Draft, string Decision, string Record) SubmittedDraft(Harness h, string patch, string decisionType)
    {
        RuntimeOutcome proposed = Harness.Ok(h.Runtime.ProposeConfigurationChange(Harness.AiClientOf1, new ConfigurationProposal(CanonicalJson.Parse(patch), 1, "A fixture change.")));
        RuntimeOutcome submitted = Harness.Ok(h.Runtime.SubmitConfigurationDraft(Harness.AiClientOf1, proposed.RowId!));
        Assert.Equal(decisionType, Harness.Text(h.Row("decision", submitted.RowId!), "decisionType"));
        string record = RuntimeJsonTestHelpers.Strings(submitted.Payload, "approvalRecordIds").First(id => !h.Row("approval-record", id).Flag("isConsultation"));
        return (proposed.RowId!, submitted.RowId!, record);
    }

    private static void AssertDiscarded(Harness h, string draft, string decision)
    {
        Assert.Equal("rejected", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        StoredRow discarded = h.Row("configuration-draft", draft);
        Assert.Equal("discarded", Harness.Text(discarded, "draftStatus"));
        Assert.Equal("rejected", Harness.Text(discarded, "discardReason"));
        Assert.Equal("2026-11-22T09:00:00Z", Harness.Text(discarded, "discardedOn"));
        Assert.Equal(decision, Harness.Text(discarded, "changeDecision"));
        Assert.Null(discarded.Number("resultingVersion"));
        Assert.Equal(1, h.Store.ProbeInForceVersion()!.VersionNumber);
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "subject-returned");
        Assert.Equal("Configuration Draft", Harness.Text(audit, "entityName"));
        Assert.Equal(Harness.Person1, RuntimeJsonTestHelpers.Text(audit.Column("changedValuesJson"), "returnedTo"));

        // G-16: a discarded draft is final. An edit is refused.
        RuntimeOutcome edit = h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("configuration-draft", draft, "{\"proposalRationale\":\"Try again\"}"));
        Assert.False(edit.Succeeded);
        Assert.True(edit.HasReason(ReasonCodes.ConfigDraftFrozen));
    }

    // What OP-12 says about the count of affected applications for the decision's change: the failed condition's words,
    // or null when the count fits the model.
    private static string? AffectedCountFailure(Harness h, string decision)
    {
        RuntimeOutcome required = h.Runtime.GetRequiredApprovals(Harness.PersonOne, decision);
        Assert.True(required.Results.TryGetValue("OP-12", out JsonTreeNode? op12), required.ToString());
        JsonTreeNode? failed = RuntimeJsonTestHelpers.Member(RuntimeJsonTestHelpers.Member(op12, "payload"), "failedConditions");
        return failed == null ? null : failed.Items.Where(c => RuntimeJsonTestHelpers.Text(c, "conditionKind") == "max-affected-applications").Select(c => RuntimeJsonTestHelpers.Text(c, "why")).FirstOrDefault();
    }

    // A store that refuses to commit a transaction that sends an intake request back to its draft, as a store failure in
    // the middle of the rejection would. Everything else passes through to the in-memory store.
    private sealed class FailingReturnStore : IRecordStore
    {
        private readonly Product.Engine.Testing.InMemory.InMemoryStore _inner;

        public FailingReturnStore(Product.Engine.Testing.InMemory.InMemoryStore inner)
        {
            _inner = inner;
        }

        public bool Refused { get; private set; }

        public string StoreId => _inner.StoreId;

        public StoredRow? Get(string entity, string id) => _inner.Get(entity, id);

        public StoredRow? GetByKey(string entity, string key) => _inner.GetByKey(entity, key);

        public IReadOnlyList<StoredRow> Query(RowQuery query) => _inner.Query(query);

        public IStoreTransaction Begin() => new Transaction(_inner.Begin(), this);

        private sealed class Transaction : IStoreTransaction
        {
            private readonly IStoreTransaction _tx;
            private readonly FailingReturnStore _owner;
            private bool _returns;

            public Transaction(IStoreTransaction tx, FailingReturnStore owner)
            {
                _tx = tx;
                _owner = owner;
            }

            public StoredRow? Get(string entity, string id) => _tx.Get(entity, id);

            public StoredRow? GetByKey(string entity, string key) => _tx.GetByKey(entity, key);

            public IReadOnlyList<StoredRow> Query(RowQuery query) => _tx.Query(query);

            public string NewId(string entity) => _tx.NewId(entity);

            public long NextRecordNumber(string entity, string prefix) => _tx.NextRecordNumber(entity, prefix);

            public void Create(string entity, string id, string? key, JsonTreeNode columns) => _tx.Create(entity, id, key, columns);

            public void Update(string entity, string id, JsonTreeNode columns)
            {
                if (entity == "intake-request" && RuntimeJsonTestHelpers.Text(columns, "statusMeaning") == "draft")
                {
                    _returns = true;
                }

                _tx.Update(entity, id, columns);
            }

            public void Delete(string entity, string id) => _tx.Delete(entity, id);

            public void Commit()
            {
                if (_returns)
                {
                    _owner.Refused = true;
                    throw new InvalidOperationException("The fixture store fails the commit that sends the request back.");
                }

                _tx.Commit();
            }

            public void Dispose() => _tx.Dispose();
        }
    }
}
