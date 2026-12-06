using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// When an owner leaves, the open approvals that wait only on people who cannot act move, and the deputy acts (document
// 23, P08; document 25, B25-26). A person cannot act from their confirmed leave date, once disabled or deleted, or once
// erased. A pending request whose asked people cannot act is canceled and asked again of someone who can, naming the
// old request as Moved From, with one approval-moved Audit Entry. A consent and a product role request never move, a
// request nobody else can answer stays, and a move never settles the decision. Only the leaving person or a platform
// admin, as a person, confirms a leave date.
public sealed class OwnerLeaveApprovalTests
{
    private const string Today = "2026-11-22";

    // The business owner leaves today. Their retirement approval, asked through the owner role, moves to the deputy: the
    // old request is canceled, the new one names it as Moved From and asks the deputy, the decision stays proposed, and
    // the deputy's answer accepts it. The leaver's late answer on the old request is refused.
    [Fact]
    public void ALeaveTodayMovesAnOwnerRoleRequestToTheDeputy()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (string decision, string old) = Retirement(h);
        StoredRow first = h.Row("approval-record", old);
        Assert.Equal(new[] { Harness.Person1 }, Asked(first));

        RuntimeOutcome recorded = RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal("pending", Harness.Text(moved, "outcomeMeaning"));
        Assert.Equal("business-owner", Harness.Text(moved, "requiredOwnerRole"));
        Assert.Equal(new[] { Harness.Person3 }, Asked(moved));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.True(recorded.HasReason(ReasonCodes.ApprovalMoved), recorded.ToString());
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation);
        Assert.Equal("approval-moved|" + old, Harness.Text(audit, "requestKey"));
        Assert.Equal(new[] { moved.Id }, RuntimeJsonTestHelpers.Strings(audit.Column("changedValuesJson"), "newRecordIds"));
        Assert.Equal(new[] { Harness.Person1 }, RuntimeJsonTestHelpers.Strings(audit.Column("changedValuesJson"), "cannotAct"));
        StoredRow reference = Reference(h, Harness.Person1);
        Assert.Equal(Harness.Person2, Harness.Text(reference, "leaveConfirmedBy"));

        // The leaver can no longer answer: the old request is closed, and the new one refuses them.
        RuntimeOutcome late = h.Runtime.AnswerApproval(Harness.PersonOne, new ApprovalAnswerCommand(moved.Id, approve: true));
        Assert.False(late.Succeeded);
        Assert.True(late.HasReason(ReasonCodes.ApprovalAnswerNotAsked) || late.HasReason(ReasonCodes.ApprovalAnswerCannotAct), late.ToString());

        Harness.Ok(h.Answer(moved.Id, "approval-approved", Harness.Person3));
        Assert.Equal("accepted", Harness.Text(h.Row("decision", decision), "statusMeaning"));

        // A second move changes nothing: no request is left to move.
        RuntimeOutcome again = Move(h, Harness.PersonTwo, new[] { Harness.Person1 });
        Assert.False(again.HasReason(ReasonCodes.ApprovalMoved));
        Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation);
    }

    // A person who can no longer act is refused on their own request before any move runs (the answer check, step 4a).
    [Fact]
    public void ThePersonWhoCannotActIsRefusedOnTheirOwnRequest()
    {
        Harness h = Harness.Create();
        (string decision, string record) = Retirement(h);
        string reference = Reference(h, Harness.Person1).Id;
        Harness.Ok(h.Runtime.Compose(Harness.PersonTwo, new ComposeRequest("record_owner_leave"), call =>
        {
            call.RecordPrincipalFacts(reference, Today, null);
            return null;
        }));

        RuntimeOutcome answer = h.Runtime.AnswerApproval(Harness.PersonOne, new ApprovalAnswerCommand(record, approve: true));

        Assert.Equal("refused", answer.Outcome);
        Assert.True(answer.HasReason(ReasonCodes.ApprovalAnswerCannotAct), answer.ToString());
        // The words say what P08 step 3 does, and promise no move: the request moves only when nobody else who was asked
        // can answer it and someone else can, and if there is nobody, it stays open. They make no claim about what is
        // recorded, because a refused write can itself be on record.
        string words = answer.Reasons.Single(r => r.Code == ReasonCodes.ApprovalAnswerCannotAct).Message;
        Assert.Equal(
            "You can no longer answer this request: a leave or account change is on record for you. If nobody else who was asked can answer it, the engine asks someone who can. If there is nobody, the request stays open.",
            words);
        Assert.DoesNotContain("Nothing is recorded", words, StringComparison.Ordinal);
        Assert.DoesNotContain("it asked", words, StringComparison.Ordinal);
        Assert.DoesNotContain("consent", words, StringComparison.Ordinal);
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", record), "outcomeMeaning"));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
    }

    // A co-owner reports the leave: it is recorded, but not confirmed, so it moves nothing and refuses nobody until the
    // platform admin confirms it by recording the same leave.
    [Fact]
    public void ALeaveACoOwnerRecordsWaitsForThePlatformAdmin()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (_, string old) = Retirement(h);

        RecordLeave(h, Harness.PersonOf(Harness.Person3), Harness.Person1, Today);

        StoredRow reference = Reference(h, Harness.Person1);
        Assert.Equal(Today, Harness.Text(reference, "leavesOn"));
        Assert.Equal(Harness.Person3, Harness.Text(reference, "leaveReportedBy"));
        Assert.Null(reference.Text("leaveConfirmedBy"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        Assert.DoesNotContain(h.Store.Rows("approval-record"), r => Harness.Text(r, "movedFrom") == old);

        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        Assert.Contains(h.Store.Rows("approval-record"), r => Harness.Text(r, "movedFrom") == old);
    }

    // An AI client reports its person's own leave: an AI client never confirms, so nothing moves until a person does.
    [Fact]
    public void ALeaveAnAiClientReportsMovesNothingUntilAPersonConfirmsIt()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (_, string old) = Retirement(h);

        RecordLeave(h, Harness.AiClientOf1, Harness.Person1, Today);

        Assert.Null(Reference(h, Harness.Person1).Text("leaveConfirmedBy"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));

        RecordLeave(h, Harness.PersonOne, Harness.Person1, Today);

        Assert.Equal(Harness.Person1, Harness.Text(Reference(h, Harness.Person1), "leaveConfirmedBy"));
        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
    }

    // A confirmed leave still ahead moves nothing until its day. On that day the daily refresh moves the request, once.
    [Fact]
    public void AFutureLeaveMovesNothingUntilItsDayAndTheRefreshMovesItOnce()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (_, string old) = Retirement(h);

        RecordLeave(h, Harness.PersonTwo, Harness.Person1, "2026-11-25");
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));

        h.Clock.UtcNow = new DateTime(2026, 11, 25, 9, 0, 0, DateTimeKind.Utc);
        RuntimeOutcome run = Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), new DueStateRefreshRequest(DueStateRefreshRequest.TimerTrigger)));

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal(new[] { Harness.Person3 }, Asked(moved));
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation);
        Assert.Equal("due-state-refresh", RuntimeJsonTestHelpers.Text(audit.Column("changedValuesJson"), "trigger"));

        // The run's report names the move: who could not act and who is asked now (wave 5, a note from the MCP build).
        JsonTreeNode move = Assert.Single(RuntimeJsonTestHelpers.Member(RuntimeJsonTestHelpers.Member(run.Payload, "approvals"), "moves")!.Items);
        Assert.Equal(old, RuntimeJsonTestHelpers.Text(move, "approvalRecordId"));
        Assert.True(RuntimeJsonTestHelpers.Flag(move, "moved"));
        Assert.Equal(new[] { Harness.Person1 }, RuntimeJsonTestHelpers.Strings(move, "cannotAct"));
        Assert.Equal(new[] { Harness.Person3 }, RuntimeJsonTestHelpers.Strings(move, "askedNow"));

        int records = h.Store.Rows("approval-record").Count;
        Harness.Ok(h.Runtime.RefreshDueStates(CallerIdentity.Engine(), new DueStateRefreshRequest(DueStateRefreshRequest.TimerTrigger)));
        Assert.Equal(records, h.Store.Rows("approval-record").Count);
        Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation);
    }

    // Nobody else can answer: the application's business owner has no deputy. The request stays open and the result
    // says why; the decision stays proposed.
    [Fact]
    public void NobodyElseCanAnswerSoTheRequestStaysAndSaysWhy()
    {
        Harness h = Harness.Create();
        (string decision, string old) = Retirement(h);

        RuntimeOutcome recorded = RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        Assert.True(recorded.HasReason(ReasonCodes.ApprovalNoOneElseToAsk), recorded.ToString());
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation);
    }

    // A consent is personal and never moves: the business owner an intake names consents themselves, whatever their
    // account state. A product role request never moves either: Entra decides who holds the role.
    [Fact]
    public void AConsentAndAProductRoleRequestNeverMove()
    {
        Harness h = Harness.Create();
        (_, string decision, JsonTreeNode? requested) = ReturnToDraftTests.SubmittedIntake(h, businessOwner: Harness.Person3);
        string consent = h.ConsentRecord(requested);
        string productRole = h.CountingRecord(requested);
        Assert.Equal("platform-admin", Harness.Text(h.Row("approval-record", productRole), "requiredRole"));
        Assert.Empty(Asked(h.Row("approval-record", productRole)));
        Patch(h, "principal-reference", Reference(h, Harness.Person3).Id, "{\"directoryState\":\"disabled\"}");
        Patch(h, "principal-reference", Reference(h, Harness.Person2).Id, "{\"directoryState\":\"disabled\"}");

        Move(h, Harness.PersonOne, null);

        Assert.Equal("pending", Harness.Text(h.Row("approval-record", consent), "outcomeMeaning"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", productRole), "outcomeMeaning"));
        Assert.DoesNotContain(h.Store.Rows("approval-record"), r => Harness.Text(r, "decision") == decision && r.Text("movedFrom") != null);

        // The business owner who can no longer act is refused on their consent, and the words say that it stays open:
        // a consent is never asked of anyone else, so nothing promises a move.
        RuntimeOutcome answer = h.Runtime.AnswerApproval(Harness.PersonOf(Harness.Person3), new ApprovalAnswerCommand(consent, approve: true));
        Assert.Equal("refused", answer.Outcome);
        string words = answer.Reasons.Single(r => r.Code == ReasonCodes.ApprovalAnswerCannotAct).Message;
        Assert.Equal(
            "You can no longer answer this request: a leave or account change is on record for you. A consent is never asked of anyone else, so it stays open.",
            words);
        Assert.DoesNotContain("the engine asks someone", words, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing is recorded", words, StringComparison.Ordinal);
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", consent), "outcomeMeaning"));
    }

    // While one person a request asked can still act, nothing moves.
    [Fact]
    public void WhileOneAskedPersonCanActNothingMoves()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (_, string old) = Retirement(h);
        Patch(h, "approval-record", old, "{\"askedPrincipalsJson\":[\"" + Harness.Person1 + "\",\"" + Harness.Person2 + "\"]}");

        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
    }

    // The approval runner's claim refresh moves a request whose asked people cannot act before any card goes out.
    [Fact]
    public void TheRunnersClaimRefreshMovesARequestBeforeItsCard()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (string decision, string old) = Retirement(h);
        Patch(h, "principal-reference", Reference(h, Harness.Person1).Id, "{\"directoryState\":\"deleted\"}");

        RuntimeOutcome found = Harness.Ok(h.Runtime.FindDueApprovals(Harness.ApprovalRunner));
        Assert.Contains(decision, RuntimeJsonTestHelpers.Strings(found.Payload, "decisionIds"));
        Harness.Ok(h.Runtime.RefreshApprovals(Harness.ApprovalRunner, decision));

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal(new[] { Harness.Person3 }, Asked(moved));
        Assert.Equal("runner-claim", RuntimeJsonTestHelpers.Text(h.Store.Rows("audit-entry").Single(a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation).Column("changedValuesJson"), "trigger"));
    }

    // The key of a move is the engine's own (settle 3 of fix round 3): "approval-moved|" and the canceled request's ID. An
    // AI client that sends it first, as the clientRequestId of a keyed write or as the key of a table write, is refused
    // as malformed input and nothing is written. The platform admin's leave then still moves the request, under the
    // engine's key, and a second move finds nothing left. Reason: a caller who took this key first made the leave fail
    // with a store conflict, and nothing was recorded.
    [Fact]
    public void AKeyInTheMovesOwnFormIsRefusedAndTheLeaveStillMoves()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (string decision, string old) = Retirement(h);
        string taken = EngineRuntime.ApprovalMovedKeyPrefix + old;
        const string draft = "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Squat\",\"need\":\"Squat need\"}";
        string dump = h.Store.Dump();

        RuntimeOutcome composed = h.Runtime.Compose(Harness.AiClientOf1, new ComposeRequest("save_intake_draft", CanonicalJson.Parse("{\"title\":\"Squat\"}")) { IdempotencyKey = taken }, call =>
            RuntimeJsonTestHelpers.Object(("recordId", JsonTreeNode.FromString(call.Write(WriteCommand.Create("intake-request", draft)).RowId))));
        Assert.Equal(Core.Operations.OperationOutcomes.InvalidInput, composed.Outcome);
        Assert.True(composed.HasReason(ReasonCodes.InputMalformed), composed.ToString());
        Assert.Contains("its own records", composed.ToString(), StringComparison.Ordinal);
        Assert.Equal(EngineRuntime.ClientRequestIdField, Assert.Single(composed.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);
        RuntimeOutcome write = h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", draft, taken));
        Assert.Equal(Core.Operations.OperationOutcomes.InvalidInput, write.Outcome);
        Assert.True(write.HasReason(ReasonCodes.InputMalformed), write.ToString());
        Assert.Equal(EngineRuntime.IdempotencyKeyField, Assert.Single(write.Reasons, r => r.Code == ReasonCodes.InputMalformed).Ref);
        Assert.Equal(dump, h.Store.Dump());

        RuntimeOutcome recorded = RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        Assert.True(recorded.HasReason(ReasonCodes.ApprovalMoved), recorded.ToString());
        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal(new[] { Harness.Person3 }, Asked(moved));
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("requestKey") == taken);
        Assert.Equal(EngineRuntime.ApprovalMovedOperation, Harness.Text(audit, "operation"));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.False(Move(h, Harness.PersonTwo, new[] { Harness.Person1 }).HasReason(ReasonCodes.ApprovalMoved));
    }

    // A check (validateOnly) says what would move and writes nothing.
    [Fact]
    public void ACheckShowsWhatWouldMoveAndWritesNothing()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (_, string old) = Retirement(h);
        Patch(h, "principal-reference", Reference(h, Harness.Person1).Id, "{\"directoryState\":\"disabled\"}");
        IReadOnlyList<ApprovalMove> preview = Array.Empty<ApprovalMove>();

        Harness.Ok(h.Runtime.Compose(Harness.PersonTwo, new ComposeRequest("record_owner_leave") { DryRun = true }, call =>
        {
            preview = call.MoveOpenApprovals(new[] { Harness.Person1 }, "record-owner-leave", preview: true);
            return null;
        }));

        ApprovalMove move = Assert.Single(preview);
        Assert.True(move.Moved);
        Assert.Equal(old, move.ApprovalRecordId);
        Assert.Equal(new[] { Harness.Person3 }, move.AskedNow);
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
    }

    // A confirmed leave stays (security review of wave 5): an AI client's report or a co-owner's report never changes
    // the date or clears the platform admin's confirmation, so nobody can make a confirmed leave count no more. The leaving
    // person, as a person, may bring it earlier, and a leave of today then moves the request.
    [Fact]
    public void AnUnconfirmedReportNeverClearsAConfirmedLeave()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (_, string old) = Retirement(h);
        RecordLeave(h, Harness.PersonTwo, Harness.Person1, "2026-12-01");
        Assert.Equal(Harness.Person2, Harness.Text(Reference(h, Harness.Person1), "leaveConfirmedBy"));

        RuntimeOutcome ai = RecordLeave(h, Harness.AiClientOf1, Harness.Person1, "2026-12-15");
        Assert.True(ai.HasReason(ReasonCodes.LeaveConfirmedKept), ai.ToString());
        RuntimeOutcome coOwner = RecordLeave(h, Harness.PersonOf(Harness.Person3), Harness.Person1, Today);
        Assert.True(coOwner.HasReason(ReasonCodes.LeaveConfirmedKept), coOwner.ToString());
        RuntimeOutcome same = RecordLeave(h, Harness.AiClientOf1, Harness.Person1, "2026-12-01");
        Assert.False(same.HasReason(ReasonCodes.LeaveConfirmedKept));

        StoredRow reference = Reference(h, Harness.Person1);
        Assert.Equal("2026-12-01", Harness.Text(reference, "leavesOn"));
        Assert.Equal(Harness.Person2, Harness.Text(reference, "leaveConfirmedBy"));
        Assert.Equal(Harness.Person2, Harness.Text(reference, "leaveReportedBy"));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));

        RecordLeave(h, Harness.PersonOne, Harness.Person1, Today);
        Assert.Equal(Today, Harness.Text(Reference(h, Harness.Person1), "leavesOn"));
        Assert.Equal(Harness.Person1, Harness.Text(Reference(h, Harness.Person1), "leaveConfirmedBy"));
        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
    }

    // The leaving person cannot push their own confirmed leave later and keep acting (security review of wave 5):
    // the report changes nothing. A platform admin moves it later.
    [Fact]
    public void TheLeaverCannotPushAConfirmedDateLater()
    {
        Harness h = Harness.Create();
        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        RuntimeOutcome later = RecordLeave(h, Harness.PersonOne, Harness.Person1, "2027-01-31");
        Assert.True(later.HasReason(ReasonCodes.LeaveConfirmedKept), later.ToString());
        Assert.Equal(Today, Harness.Text(Reference(h, Harness.Person1), "leavesOn"));
        Assert.Equal(Harness.Person2, Harness.Text(Reference(h, Harness.Person1), "leaveConfirmedBy"));

        RecordLeave(h, Harness.PersonTwo, Harness.Person1, "2027-01-31");
        Assert.Equal("2027-01-31", Harness.Text(Reference(h, Harness.Person1), "leavesOn"));
    }

    // P08 step 4: the business owner leaves with nobody else to answer, so the request stays. Once the ownership
    // decision that makes person 3 the business owner is accepted, the request moves to the successor in the same call
    // (W8-06-1), who answers it; a later move finds nothing left to move.
    [Fact]
    public void TheSuccessorAnswersOnceTheOwnershipDecisionIsAccepted()
    {
        Harness h = Harness.Create();
        (string decision, string old) = Retirement(h);
        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));

        // The hand-over: the portfolio's accountable person answers for the business owner who left, the successor consents.
        Patch(h, "portfolio", h.PortfolioId, "{\"accountablePrincipal\":\"" + Harness.Person2 + "\"}");
        string assignment = h.Store.Rows("owner-assignment").Single(o => Harness.Text(o, "businessApplication") == h.ApplicationId && !o.Flag("isDeputy")).Id;
        string handOver = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"ownership\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Hand the business owner role to person 3\","
            + "\"outcome\":\"assign\",\"status\":\"decision-proposed\",\"proposedChangesJson\":{\"owners\":[{\"ownerRoleKey\":\"business-owner\",\"addObjectId\":\"" + Harness.Person3 + "\",\"endAssignmentId\":\"" + assignment + "\"}]}}"))).RowId!;
        string[] cards = RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, handOver)).Payload, "approvalRecordIds");
        string successorCard = cards.Single(c => h.Row("approval-record", c).Text("approvalRule") == "ownership-proposed-owners");
        string ownerCard = cards.Single(c => c != successorCard);
        Assert.Equal(Harness.Person2, h.Row("approval-record", ownerCard).Text("askedPrincipal"));
        Harness.Ok(h.Answer(ownerCard, "approval-approved", Harness.Person2));
        RuntimeOutcome accepted = Harness.Ok(h.Answer(successorCard, "approval-approved", Harness.Person3));
        Assert.Equal("accepted", Harness.Text(h.Row("decision", handOver), "statusMeaning"));
        Assert.True(accepted.HasReason(ReasonCodes.ApprovalMoved), accepted.ToString());
        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));

        RuntimeOutcome again = Move(h, Harness.PersonTwo, null);
        Assert.False(again.HasReason(ReasonCodes.ApprovalMoved), again.ToString());
        StoredRow asked = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal(new[] { Harness.Person3 }, Asked(asked));
        Harness.Ok(h.Answer(asked.Id, "approval-approved", Harness.Person3));
        Assert.Equal("accepted", Harness.Text(h.Row("decision", decision), "statusMeaning"));
    }

    // W8-06-1: the deputy covers for a business owner who left, and once the ownership decision that names the successor
    // is accepted, the request the deputy covered moves to the successor in the same call. The deputy's request is
    // canceled, the new one asks the successor, names no Moved From (the deputy can still act: it is asked again from the
    // start, not as a request nobody can answer), and the decision stays proposed until the successor answers.
    [Fact]
    public void TheDeputysRequestMovesToTheSuccessorOnceTheOwnershipDecisionIsAccepted()
    {
        Harness h = Harness.Create();
        SeedDeputy(h, Harness.Person3);
        (string decision, string old) = Retirement(h);
        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);
        StoredRow covered = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal(new[] { Harness.Person3 }, Asked(covered));

        // The hand-over names person 2 as the business owner: the deputy answers for the owner who left, person 2 consents.
        string assignment = h.Store.Rows("owner-assignment").Single(o => Harness.Text(o, "businessApplication") == h.ApplicationId && !o.Flag("isDeputy")).Id;
        string handOver = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"ownership\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Hand the business owner role to person 2\","
            + "\"outcome\":\"assign\",\"status\":\"decision-proposed\",\"proposedChangesJson\":{\"owners\":[{\"ownerRoleKey\":\"business-owner\",\"addObjectId\":\"" + Harness.Person2 + "\",\"endAssignmentId\":\"" + assignment + "\"}]}}"))).RowId!;
        string[] cards = RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, handOver)).Payload, "approvalRecordIds");
        string successorCard = cards.Single(c => h.Row("approval-record", c).Text("approvalRule") == "ownership-proposed-owners");
        string ownerCard = cards.Single(c => c != successorCard);
        Assert.Equal(new[] { Harness.Person3 }, Asked(h.Row("approval-record", ownerCard)));
        Harness.Ok(h.Answer(ownerCard, "approval-approved", Harness.Person3));
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", covered.Id), "outcomeMeaning"));

        RuntimeOutcome accepted = Harness.Ok(h.Answer(successorCard, "approval-approved", Harness.Person2));

        Assert.Equal("accepted", Harness.Text(h.Row("decision", handOver), "statusMeaning"));
        Assert.True(accepted.HasReason(ReasonCodes.ApprovalMoved), accepted.ToString());
        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", covered.Id), "outcomeMeaning"));
        StoredRow successor = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "decision") == decision && Harness.Text(r, "outcomeMeaning") == "pending");
        Assert.Equal(new[] { Harness.Person2 }, Asked(successor));
        Assert.Null(successor.Text("movedFrom"));
        Assert.Equal("business-owner", successor.Text("requiredOwnerRole"));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        StoredRow audit = h.Store.Rows("audit-entry").Single(a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation && Harness.Text(a, "requestKey") == "approval-moved|" + covered.Id);
        Assert.Equal(new[] { successor.Id }, RuntimeJsonTestHelpers.Strings(audit.Column("changedValuesJson"), "newRecordIds"));
        Assert.Empty(RuntimeJsonTestHelpers.Strings(audit.Column("changedValuesJson"), "cannotAct"));

        // The deputy no longer answers it; the successor does, and the decision is accepted.
        Harness.Ok(h.Answer(successor.Id, "approval-approved", Harness.Person2));
        Assert.Equal("accepted", Harness.Text(h.Row("decision", decision), "statusMeaning"));
    }

    // Wave 8 security review S8-03 (W8-06-7): on a tier 3 application the successor is the person who proposed the decision the
    // deputy covers. no-self-approval-tier-3 would refuse the successor's answer, so the request is not moved to them: it
    // stays pending with the deputy, the call says why, nothing is canceled or audited as a move, and the deputy's answer
    // still counts.
    [Fact]
    public void TheDeputysRequestStaysWhenTheSuccessorProposedTheDecisionAtTierThree()
    {
        Harness h = Harness.Create();
        StoredRow app = h.Row("business-application", h.ApplicationId);
        h.Store.Tamper("business-application", h.ApplicationId, CanonicalJson.Parse(
            "{\"recordNumber\":\"APP-0001\",\"purpose\":\"Fixture expense approvals\",\"applicationKind\":\"power-platform-app\",\"portfolio\":\"" + h.PortfolioId
            + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-3\",\"lifecycleStage\":\"operate\",\"stageSince\":\"2026-01-05T00:00:00Z\",\"configurationSetVersion\":1}"));
        Assert.NotNull(app);
        SeedDeputy(h, Harness.Person3);

        // Person 2 proposes the retirement; its business owner request asks person 1 through the owner role.
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"retirement\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Retire the expense app\",\"outcome\":\"complete\",\"status\":\"decision-proposed\"}"))).RowId!;
        string[] opened = RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decision)).Payload, "approvalRecordIds");
        string old = opened.Single(r => h.Row("approval-record", r).Text("requiredOwnerRole") == "business-owner");
        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);
        StoredRow covered = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == old);
        Assert.Equal(new[] { Harness.Person3 }, Asked(covered));

        // The hand-over makes person 2, the retirement's proposer, the business owner.
        string assignment = h.Store.Rows("owner-assignment").Single(o => Harness.Text(o, "businessApplication") == h.ApplicationId && !o.Flag("isDeputy")).Id;
        string handOver = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"ownership\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Hand the business owner role to person 2\","
            + "\"outcome\":\"assign\",\"status\":\"decision-proposed\",\"proposedChangesJson\":{\"owners\":[{\"ownerRoleKey\":\"business-owner\",\"addObjectId\":\"" + Harness.Person2 + "\",\"endAssignmentId\":\"" + assignment + "\"}]}}"))).RowId!;
        string[] cards = RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, handOver)).Payload, "approvalRecordIds");
        string successorCard = cards.Single(c => h.Row("approval-record", c).Text("approvalRule") == "ownership-proposed-owners");
        foreach (string card in cards.Where(c => c != successorCard))
        {
            StoredRow row = h.Row("approval-record", card);
            Harness.Ok(h.Answer(card, "approval-approved", row.Text("askedPrincipal") ?? Asked(row).First()));
        }

        RuntimeOutcome accepted = Harness.Ok(h.Runtime.AnswerApproval(CallerIdentity.Person(Harness.Person2, null, "Product page"), new ApprovalAnswerCommand(successorCard, approve: true, reason: "I take it on")));
        Assert.Equal("accepted", Harness.Text(h.Row("decision", handOver), "statusMeaning"));

        // Not moved: the deputy's request stays pending, nothing names it as moved, and the reason names the rule.
        Assert.False(accepted.HasReason(ReasonCodes.ApprovalMoved), accepted.ToString());
        Assert.True(accepted.HasReason(ReasonCodes.ApprovalKeptWithDeputy), accepted.ToString());
        Product.Engine.Core.Reason why = accepted.Reasons.First(r => r.Code == ReasonCodes.ApprovalKeptWithDeputy);
        Assert.Equal(covered.Id, why.Ref);
        Assert.Contains("separation rule", why.Message, StringComparison.Ordinal);
        Assert.Equal("pending", Harness.Text(h.Row("approval-record", covered.Id), "outcomeMeaning"));
        Assert.Equal(new[] { Harness.Person3 }, Asked(h.Row("approval-record", covered.Id)));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "requestKey") == "approval-moved|" + covered.Id);
        JsonTreeNode kept = Assert.Single(RuntimeJsonTestHelpers.Member(accepted.Payload, "keptWithDeputy")!.Items);
        Assert.Equal(covered.Id, RuntimeJsonTestHelpers.Text(kept, "approvalRecordId"));
        Assert.Contains("separation rule", RuntimeJsonTestHelpers.Text(kept, "why"), StringComparison.Ordinal);

        // The successor's own answer would be refused; the deputy's counts.
        RuntimeOutcome own = h.Runtime.AnswerApproval(CallerIdentity.Person(Harness.Person2, null, "Product page"), new ApprovalAnswerCommand(covered.Id, approve: true, reason: "Mine"));
        Assert.False(own.Succeeded);
        Assert.True(own.HasReason(ReasonCodes.ApprovalAnswerSeparation), own.ToString());
        Harness.Ok(h.Answer(covered.Id, "approval-approved", Harness.Person3));
        Assert.True(h.Row("approval-record", covered.Id).Flag("countsTowardRequirement"));
    }

    // W8-06-1: an ownership decision that only names a deputy moves nothing: the main holder who was asked can still act.
    [Fact]
    public void NamingADeputyMovesNoRequest()
    {
        Harness h = Harness.Create();
        (string decision, string old) = Retirement(h);
        string handOver = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"ownership\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Name person 3 deputy business owner\","
            + "\"outcome\":\"assign\",\"status\":\"decision-proposed\",\"proposedChangesJson\":{\"owners\":[{\"ownerRoleKey\":\"business-owner\",\"addObjectId\":\"" + Harness.Person3 + "\",\"isDeputy\":true}]}}"))).RowId!;
        foreach (string card in RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, handOver)).Payload, "approvalRecordIds"))
        {
            StoredRow row = h.Row("approval-record", card);
            Harness.Ok(h.Answer(card, "approval-approved", row.Text("approvalRule") == "ownership-proposed-owners" ? Harness.Person3 : Asked(row).FirstOrDefault() ?? row.Text("askedPrincipal") ?? Harness.Person1));
        }

        Assert.Equal("pending", Harness.Text(h.Row("approval-record", old), "outcomeMeaning"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == EngineRuntime.ApprovalMovedOperation);
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
    }

    // The deputy acts for a data owner who cannot (P08 step 3): a data use request asks the domain's data owner by name,
    // and once the owner's confirmed leave has begun it is asked again of the deputy data owner, by name.
    [Fact]
    public void ADataOwnerRequestNamedToALeaverIsAskedAgainOfTheDeputyByName()
    {
        Harness h = Harness.Create(DataTree);
        string main = h.Store.Seed("owner-assignment", "{\"subjectKind\":\"data-domain\",\"subjectDataDomain\":\"field-operations\",\"ownerRole\":\"data-owner\",\"principal\":\"" + Harness.Person3 + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}");
        h.Store.Seed("owner-assignment", "{\"subjectKind\":\"data-domain\",\"subjectDataDomain\":\"field-operations\",\"ownerRole\":\"data-owner\",\"principal\":\"" + Harness.Person2 + "\",\"isDeputy\":true,\"deputyFor\":\"" + main + "\",\"startOn\":\"2026-01-05\"}");
        string use = h.Store.Seed("data-use", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"dataDomain\":\"parts-catalog\",\"access\":\"read\",\"purpose\":\"Fixture purpose.\",\"reachesAi\":true,"
            + "\"isDeidentified\":false,\"status\":\"data-use-registered\",\"statusMeaning\":\"registered\",\"startOn\":\"2026-11-22\"}");
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("decision",
            "{\"decisionType\":\"data-use\",\"subjectKind\":\"data-use\",\"subjectDataUse\":\"" + use + "\",\"subjectApplication\":\"" + h.ApplicationId
            + "\",\"statement\":\"The application may send parts data to its model.\",\"outcome\":\"allow\",\"status\":\"decision-proposed\"}"))).RowId!;
        string record = h.CountingRecord(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonOne, decision)).Payload);
        Assert.Equal(Harness.Person3, h.Row("approval-record", record).Text("askedPrincipal"));

        RecordLeave(h, Harness.PersonTwo, Harness.Person3, Today);

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", record), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == record);
        Assert.Equal(Harness.Person2, moved.Text("askedPrincipal"));
        Assert.Equal("data-owner", moved.Text("requiredOwnerRole"));
        Assert.Equal("proposed", Harness.Text(h.Row("decision", decision), "statusMeaning"));
    }

    // P08 step 3: a consultation moves too, opened again as "Ask again" does, so advice comes from whoever answers now. A data
    // retention decision consults the application's business owner; once the owner's leave has begun, the deputy business
    // owner is consulted instead.
    [Fact]
    public void AConsultationIsAskedAgainOfTheActingDeputy()
    {
        Harness h = Harness.Create(DataTree);
        SeedDeputy(h, Harness.Person3);
        h.Store.Seed("owner-assignment", "{\"subjectKind\":\"data-domain\",\"subjectDataDomain\":\"field-operations\",\"ownerRole\":\"data-owner\",\"principal\":\"" + Harness.Person2 + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}");
        string use = h.Store.Seed("data-use", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"dataDomain\":\"parts-catalog\",\"access\":\"write\",\"purpose\":\"Fixture purpose.\",\"reachesAi\":false,"
            + "\"isDeidentified\":false,\"status\":\"data-use-registered\",\"statusMeaning\":\"registered\",\"startOn\":\"2026-11-22\"}");
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"data-retention\",\"subjectKind\":\"data-use\",\"subjectDataUse\":\"" + use + "\",\"subjectApplication\":\"" + h.ApplicationId
            + "\",\"statement\":\"Archive the parts data at retirement.\",\"outcome\":\"archive\",\"status\":\"decision-proposed\"}"))).RowId!;
        string[] records = RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decision)).Payload, "approvalRecordIds");
        string consultation = records.Single(r => h.Row("approval-record", r).Flag("isConsultation"));
        Assert.Equal("business-owner", h.Row("approval-record", consultation).Text("requiredOwnerRole"));
        Assert.Equal(new[] { Harness.Person1 }, Asked(h.Row("approval-record", consultation)));

        RecordLeave(h, Harness.PersonTwo, Harness.Person1, Today);

        Assert.Equal("cancelled", Harness.Text(h.Row("approval-record", consultation), "outcomeMeaning"));
        StoredRow moved = h.Store.Rows("approval-record").Single(r => Harness.Text(r, "movedFrom") == consultation);
        Assert.True(moved.Flag("isConsultation"));
        Assert.Equal(new[] { Harness.Person3 }, Asked(moved));
    }

    // P08 step 2: the Ask chain ends at someone who can act. A hand-over asks the nearest portfolio's Accountable Principal for
    // the business owner; one whose confirmed leave has begun is skipped for the next portfolio up.
    [Fact]
    public void AnAccountablePersonWhoCannotActIsSkipped()
    {
        const string Parent = "00000000-0000-4000-8000-00000000c001";
        const string Above = "00000000-0000-4000-8000-000000000204";
        Harness h = Harness.Create();
        h.Store.Seed("portfolio", "{\"level\":\"division\",\"isActive\":true,\"accountablePrincipal\":\"" + Above + "\"}", Parent);
        Patch(h, "portfolio", h.PortfolioId, "{\"accountablePrincipal\":\"" + Harness.Person2 + "\",\"parentPortfolio\":\"" + Parent + "\"}");
        RecordLeave(h, Harness.PersonTwo, Harness.Person2, Today);

        string assignment = h.Store.Rows("owner-assignment").Single(o => Harness.Text(o, "businessApplication") == h.ApplicationId && !o.Flag("isDeputy")).Id;
        string handOver = Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("decision",
            "{\"decisionType\":\"ownership\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Hand the business owner role to person 3\","
            + "\"outcome\":\"assign\",\"status\":\"decision-proposed\",\"proposedChangesJson\":{\"owners\":[{\"ownerRoleKey\":\"business-owner\",\"addObjectId\":\"" + Harness.Person3 + "\",\"endAssignmentId\":\"" + assignment + "\"}]}}"))).RowId!;
        string[] cards = RuntimeJsonTestHelpers.Strings(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonOne, handOver)).Payload, "approvalRecordIds");
        StoredRow owner = cards.Select(c => h.Row("approval-record", c)).Single(r => r.Text("approvalRule") != "ownership-proposed-owners");
        Assert.Equal("business-owner", owner.Text("requiredOwnerRole"));
        Assert.Equal(Above, owner.Text("askedPrincipal"));
    }

    // ---- Helpers ----

    // Two data domains with one subdomain, on Balanced, as the data taxonomy fixtures name them.
    private const string DataTree = "["
        + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"field-operations\",\"values\":{\"label\":\"Field operations\",\"levelKey\":\"domain\",\"classificationKey\":\"internal\"}},"
        + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"parts-catalog\",\"values\":{\"label\":\"Parts catalog\",\"parentKey\":\"field-operations\",\"levelKey\":\"subdomain\"}}"
        + "]";

    // A deputy business owner for the harness application's business owner (person 1).
    private static void SeedDeputy(Harness h, string deputy)
    {
        string main = h.Store.Rows("owner-assignment").Single(o => Harness.Text(o, "businessApplication") == h.ApplicationId && !o.Flag("isDeputy")).Id;
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + deputy + "\",\"isDeputy\":true,\"deputyFor\":\"" + main + "\",\"startOn\":\"2026-01-05\"}");
    }

    // A retirement of the harness application, requested: its approval asks the business owner through the owner role.
    private static (string Decision, string Record) Retirement(Harness h)
    {
        string decision = Harness.Ok(h.Runtime.Write(Harness.PersonTwo, WriteCommand.Create("decision",
            "{\"decisionType\":\"retirement\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + h.ApplicationId + "\",\"statement\":\"Retire the expense app\",\"outcome\":\"complete\",\"status\":\"decision-proposed\"}"))).RowId!;
        string record = h.CountingRecord(Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonTwo, decision)).Payload);
        Assert.Equal("business-owner", Harness.Text(h.Row("approval-record", record), "requiredOwnerRole"));
        return (decision, record);
    }

    private static StoredRow Reference(Harness h, string principal)
    {
        return h.Store.Rows("principal-reference").Single(r => Harness.Text(r, "entraObjectId") == principal);
    }

    // record_owner_leave as the engine serves it: the leave date on the Principal Reference, then the move of the open
    // approvals that ask the person.
    private static RuntimeOutcome RecordLeave(Harness h, CallerIdentity caller, string principal, string leavesOn)
    {
        string reference = Reference(h, principal).Id;
        return Harness.Ok(h.Runtime.Compose(caller, new ComposeRequest("record_owner_leave"), call =>
        {
            call.RecordPrincipalFacts(reference, leavesOn, null);
            call.MoveOpenApprovals(new[] { principal }, "record-owner-leave");
            return null;
        }));
    }

    private static RuntimeOutcome Move(Harness h, CallerIdentity caller, IReadOnlyCollection<string>? principals)
    {
        return Harness.Ok(h.Runtime.Compose(caller, new ComposeRequest("run_owner_check"), call =>
        {
            call.MoveOpenApprovals(principals, "run-owner-check");
            return null;
        }));
    }

    // Changes stored columns outside the engine, as a directory read or an earlier build would have left them.
    private static void Patch(Harness h, string entity, string id, string json)
    {
        StoredRow row = h.Row(entity, id);
        JsonTreeNode add = CanonicalJson.Parse(json);
        h.Store.Tamper(entity, id, JsonTreeNode.CreateObject(row.Columns.Members.Where(m => !add.TryGetMember(m.Key, out _)).Concat(add.Members)));
    }

    private static string[] Asked(StoredRow record)
    {
        JsonTreeNode? asked = record.Column("askedPrincipalsJson");
        return asked == null || asked.Kind != JsonTreeKind.Array ? Array.Empty<string>() : asked.Items.Select(i => i.GetString()).ToArray();
    }
}
