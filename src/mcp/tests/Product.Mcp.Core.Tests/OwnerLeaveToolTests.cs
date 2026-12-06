using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// When an owner leaves, the open approvals that wait only on people who cannot act move, and the deputy acts (document
// 23, P08; document 25, B25-26), through the tools. A leave the leaving person or a platform admin records as a person
// counts; once its day has come, the open requests that ask only people who can no longer answer are canceled and asked
// again of someone who can.
// Nothing is approved by this: the deputy still decides. A leave another owner or an AI client reports waits for the
// platform admin. The owner check and the daily refresh move them too. The person who cannot act is refused.
public sealed class OwnerLeaveToolTests
{
    private static readonly string Today = McpHarness.AsOf.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void RecordOwnerLeaveTodayMovesTheOpenApprovalsAndSaysWhere()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        (string expenseDecision, string expenseRecord) = SubmittedRetirement(h, McpHarness.Expense);
        (string travelDecision, string travelRecord) = SubmittedRetirement(h, McpHarness.Travel);

        // The platform admin records the business owner's leave, today, as a person: it counts at once.
        JsonTreeNode envelope = h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, Today), server: web);
        JsonTreeNode data = McpHarness.Data(envelope);
        Assert.Equal("true", McpHarness.Text(data, "leaveConfirmed"));
        Assert.Equal("null", McpHarness.Text(data, "approvalsMoveOn"));

        // The expense app has a deputy, so its request moves to the deputy. The travel planner has nobody else, so its
        // request stays and says so.
        JsonTreeNode moved = Assert.Single(Js.Items(data, "movedApprovals"));
        Assert.Equal(expenseRecord, McpHarness.Text(moved, "approvalRecordId"));
        Assert.Equal(expenseDecision, McpHarness.Text(moved, "decisionId"));
        Assert.Equal(McpHarness.Deputy, McpHarness.Text(Assert.Single(Js.Items(moved, "askedNow")), "objectId"));
        Assert.Equal(McpHarness.Owner, McpHarness.Text(Assert.Single(Js.Items(moved, "cannotAnswer")), "objectId"));
        string fresh = Assert.Single(Js.Strings(moved, "newApprovalRecordIds"));
        JsonTreeNode stays = Assert.Single(Js.Items(data, "notMovedApprovals"));
        Assert.Equal(travelRecord, McpHarness.Text(stays, "approvalRecordId"));
        Assert.Equal("false", McpHarness.Text(stays, "moved"));
        string summary = Js.Text(envelope, "summary")!;
        Assert.Contains("1 open approval moved to someone who can answer it.", summary);
        Assert.Contains("1 approval stays open, because nobody else can answer it now", summary);
        Assert.DoesNotContain("Pending approvals move to the deputy", summary);
        Assert.DoesNotContain(Today, Js.Text(envelope, "summary")!.Replace("The leave on " + Today, string.Empty));

        // The old request is canceled, the new one asks the deputy and names it; the decision is still proposed.
        Assert.Equal("cancelled", h.Store.Get("approval-record", expenseRecord)!.Text("outcomeMeaning"));
        StoredRow opened = h.Store.Get("approval-record", fresh)!;
        Assert.Equal("pending", opened.Text("outcomeMeaning"));
        Assert.Equal(expenseRecord, opened.Text("movedFrom"));
        Assert.Equal("proposed", h.Store.Get("decision", expenseDecision)!.Text("statusMeaning"));
        Assert.Equal("pending", h.Store.Get("approval-record", travelRecord)!.Text("outcomeMeaning"));

        // The decision page shows who each request asked, the move, and the request nobody can answer.
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_decision", "{\"decisionId\":\"" + expenseDecision + "\"}"));
        IReadOnlyList<JsonTreeNode> records = Js.Items(Js.Member(page, "approvals"), "records");
        JsonTreeNode old = records.Single(r => McpHarness.Text(r, "approvalRecordId") == expenseRecord);
        Assert.Equal(new[] { fresh }, Js.Strings(old, "movedTo"));
        JsonTreeNode asked = records.Single(r => McpHarness.Text(r, "approvalRecordId") == fresh);
        Assert.Equal(expenseRecord, McpHarness.Text(asked, "movedFrom"));
        Assert.Equal(McpHarness.Deputy, McpHarness.Text(Assert.Single(Js.Items(asked, "askedPeople")), "objectId"));
        Assert.Equal("false", McpHarness.Text(asked, "nobodyCanAnswer"));
        JsonTreeNode travelPage = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_approval_status", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + travelDecision + "\"}"));
        Assert.Equal("true", McpHarness.Text(Js.Items(travelPage, "records").Single(r => McpHarness.Text(r, "approvalRecordId") == travelRecord), "nobodyCanAnswer"));

        // The deputy's My work says why the request is theirs now; the owner who left can no longer answer it.
        JsonTreeNode work = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenDeputyWeb, "get_my_queue", "{\"kinds\":[\"approval\"]}", server: web)), "items")
            .Single(i => McpHarness.Text(i, "subjectId") == expenseDecision);
        Assert.EndsWith("can no longer answer, and you are the deputy business owner. Answer it on the decision page.", McpHarness.Text(work, "why"), StringComparison.Ordinal);
        JsonTreeNode refused = h.Fails(McpHarness.TokenOwnerWeb, "answer_approval", "{\"approvalRecordId\":\"" + fresh + "\",\"answer\":\"approve\"}", McpErrorCodes.NotAuthorized, server: web);
        Assert.StartsWith("You can no longer answer this request", McpHarness.Text(refused, "error.message"), StringComparison.Ordinal);
        h.Ok(McpHarness.TokenDeputyWeb, "answer_approval", "{\"approvalRecordId\":\"" + fresh + "\",\"answer\":\"approve\"}", server: web);

        // One Audit Entry per move, in its own words.
        JsonTreeNode trail = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_audit_trail", "{\"operations\":[\"approval-moved\"]}"));
        Assert.Equal("Approval moved", McpHarness.Text(Assert.Single(Js.Items(trail, "items")), "what"));
    }

    [Fact]
    public void AFutureLeaveSaysWhenTheApprovalsMoveAndTheRefreshMovesThemOnItsDay()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        (_, string record) = SubmittedRetirement(h, McpHarness.Expense);
        string later = McpHarness.AsOf.AddDays(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        JsonTreeNode check = h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, later).TrimEnd('}') + ",\"validateOnly\":true}", server: web);
        Assert.Contains("Open approvals that wait only on Fixture user 201 would move on " + later + ", through the daily check.", Js.Text(check, "summary"));
        JsonTreeNode envelope = h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, later), server: web);
        Assert.Equal(later, McpHarness.Text(McpHarness.Data(envelope), "approvalsMoveOn"));
        Assert.Empty(Js.Items(McpHarness.Data(envelope), "movedApprovals"));
        // The same words as the web app's check (QA of wave 5), and what never moves (P08 step 3).
        Assert.Contains("Open approvals that wait only on Fixture user 201 move on " + later + ", through the daily check. A consent and a product role request never move, and a request nobody else can answer stays open.", Js.Text(envelope, "summary"));
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));

        // The day comes (test setup: the stored leave date moves to today, its confirmation kept, as the harness's tokens
        // last only a few hours): the platform admin's "Run it now" moves the request, and says so.
        StoredRow reference = h.Store.Query(RowQuery.For("principal-reference").Where("entraObjectId", McpHarness.Owner)).Single();
        Assert.Equal(McpHarness.Admin, reference.Text("leaveConfirmedBy"));
        h.Store.Tamper("principal-reference", reference.Id, Js.With(reference.Columns, ("leavesOn", JsonTreeNode.FromString(Today))));
        JsonTreeNode refreshed = h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{}", server: web);
        JsonTreeNode move = Assert.Single(Js.Items(Js.Member(McpHarness.Data(refreshed), "approvals"), "moved"));
        Assert.Equal(record, McpHarness.Text(move, "movedFrom"));
        Assert.Contains("moved to someone who can answer it.", Js.Text(refreshed, "summary"));
        Assert.Equal("cancelled", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));
    }

    [Fact]
    public void ACheckedLeaveShowsWhatWouldMoveAndWritesNothing()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        (_, string record) = SubmittedRetirement(h, McpHarness.Expense);
        string before = h.Store.Dump();
        JsonTreeNode envelope = h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, Today, ",\"validateOnly\":true"), server: web);
        JsonTreeNode wouldMove = Assert.Single(Js.Items(McpHarness.Data(envelope), "movedApprovals"));
        Assert.Equal(record, McpHarness.Text(wouldMove, "approvalRecordId"));
        Assert.Empty(Js.Strings(wouldMove, "newApprovalRecordIds"));
        Assert.Contains("would move", Js.Text(envelope, "summary"));
        Assert.Equal(before, h.Store.Dump());
    }

    // A leave an AI client reports, or a fellow owner records, is reported and not confirmed: it opens the owner checks
    // and moves nothing, until the platform admin confirms it by recording the same leave.
    [Fact]
    public void ALeaveAnAiClientReportsMovesNothingUntilThePlatformAdminConfirmsIt()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        (_, string record) = SubmittedRetirement(h, McpHarness.Expense);

        JsonTreeNode reported = h.Ok(McpHarness.TokenOwner, "record_owner_leave", Leave(McpHarness.Owner, Today));
        Assert.Equal("false", McpHarness.Text(McpHarness.Data(reported), "leaveConfirmed"));
        Assert.Empty(Js.Items(McpHarness.Data(reported), "movedApprovals"));
        Assert.Contains("reported, not confirmed", Js.Text(reported, "summary"));
        Assert.NotEmpty(Js.Strings(McpHarness.Data(reported), "ownerCheckReviewIds").Concat(Js.Strings(McpHarness.Data(reported), "reusedOwnerCheckReviewIds")));
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));

        JsonTreeNode confirmed = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, Today), server: web));
        Assert.Equal("true", McpHarness.Text(confirmed, "leaveConfirmed"));
        Assert.Equal(record, McpHarness.Text(Assert.Single(Js.Items(confirmed, "movedApprovals")), "approvalRecordId"));
    }

    // The owner check finds a disabled owner: a person's run moves the open requests that wait only on them; an AI
    // client's run says what would move and moves nothing.
    [Fact]
    public void RunOwnerCheckThatFindsADisabledOwnerMovesTheirApprovals()
    {
        McpHarness h = McpHarness.Create();
        (_, string record) = SubmittedRetirement(h, McpHarness.Expense);
        h.Directory.States[McpHarness.Owner] = new Backend.DirectoryUserState("disabled");

        JsonTreeNode ai = h.Ok(McpHarness.TokenAdmin, "run_owner_check", "{\"principalObjectIds\":[\"" + McpHarness.Owner + "\"]}");
        Assert.Equal("false", McpHarness.Text(McpHarness.Data(ai), "approvalsMoved"));
        Assert.Equal(record, McpHarness.Text(Assert.Single(Js.Items(McpHarness.Data(ai), "movedApprovals")), "approvalRecordId"));
        Assert.Contains("would move", Js.Text(ai, "summary"));
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));

        JsonTreeNode person = h.Ok(McpHarness.TokenAdminWeb, "run_owner_check", "{\"principalObjectIds\":[\"" + McpHarness.Owner + "\"]}", server: h.PersonServer());
        Assert.Equal("true", McpHarness.Text(McpHarness.Data(person), "approvalsMoved"));
        JsonTreeNode move = Assert.Single(Js.Items(McpHarness.Data(person), "movedApprovals"));
        Assert.Equal(McpHarness.Deputy, McpHarness.Text(Assert.Single(Js.Items(move, "askedNow")), "objectId"));
        Assert.Equal("cancelled", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));
    }

    // A confirmed leave whose day has come, for a person no open request waits on alone: nothing moves, and the answer
    // says so without claiming that nothing waits on them, because a consent and a product role request never move.
    [Fact]
    public void ALeaveTodayWithNothingToMoveSaysWhatNeverMoves()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        JsonTreeNode envelope = h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, Today), server: web);
        Assert.Empty(Js.Items(McpHarness.Data(envelope), "movedApprovals"));
        Assert.Empty(Js.Items(McpHarness.Data(envelope), "notMovedApprovals"));
        string summary = Js.Text(envelope, "summary")!;
        Assert.Contains("No open approval moves. A consent and a product role request never move, and no other open approval waits only on Fixture user 201.", summary);
        Assert.DoesNotContain("No open approval waits only on", summary);
    }

    // The daily refresh's "Run it now" counts what it moved (P08 step 3): a confirmed leave whose day has come moves the
    // request that waits only on the leaver, and the answer lists it and says so; the request nobody else can answer stays.
    // A second run moves nothing more.
    [Fact]
    public void RunDueStateRefreshCountsTheMovedApprovals()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        (_, string expense) = SubmittedRetirement(h, McpHarness.Expense);
        (_, string travel) = SubmittedRetirement(h, McpHarness.Travel);
        string later = McpHarness.AsOf.AddDays(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, later), server: web);

        // The day comes (test setup, as above): the stored leave date moves to today, its confirmation kept.
        StoredRow reference = h.Store.Query(RowQuery.For("principal-reference").Where("entraObjectId", McpHarness.Owner)).Single();
        h.Store.Tamper("principal-reference", reference.Id, Js.With(reference.Columns, ("leavesOn", JsonTreeNode.FromString(Today))));
        JsonTreeNode refreshed = h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{}", server: web);
        JsonTreeNode approvals = Js.Member(McpHarness.Data(refreshed), "approvals")!;
        JsonTreeNode move = Assert.Single(Js.Items(approvals, "moved"));
        Assert.Equal(expense, McpHarness.Text(move, "movedFrom"));
        Assert.Contains(McpHarness.Text(move, "approvalRecordId"), Js.Strings(approvals, "openedRecordIds"));
        Assert.Contains("1 open approval moved to someone who can answer it.", Js.Text(refreshed, "summary"));
        Assert.Equal("cancelled", h.Store.Get("approval-record", expense)!.Text("outcomeMeaning"));
        Assert.Equal("pending", h.Store.Get("approval-record", travel)!.Text("outcomeMeaning"));

        JsonTreeNode again = h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{}", server: web);
        Assert.Empty(Js.Items(Js.Member(McpHarness.Data(again), "approvals"), "moved"));
        Assert.DoesNotContain("moved to someone who can answer", Js.Text(again, "summary"));
    }

    // A confirmed leave stays (security review of wave 5): a fellow owner's report and an AI client's owner check
    // never clear the platform admin's confirmation or change its date, and the report says it changes nothing without
    // naming the date on record.
    [Fact]
    public void AnUnconfirmedReportAndAnAiClientsOwnerCheckKeepAConfirmedLeave()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string later = McpHarness.AsOf.AddDays(10).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, later), server: web);

        JsonTreeNode reported = h.Ok(McpHarness.TokenOwner, "record_owner_leave", Leave(McpHarness.Owner, Today));
        Assert.StartsWith("A confirmed leave for ", Js.Text(reported, "summary"));
        Assert.Contains("this report changes nothing", Js.Text(reported, "summary"));
        Assert.DoesNotContain(later, Js.Text(reported, "summary"));
        Assert.Contains(Js.Items(reported, "warnings"), w => Js.Text(w, "code") == "leave.confirmed-kept");

        h.Directory.States[McpHarness.Owner] = new Backend.DirectoryUserState("enabled", DateTime.SpecifyKind(McpHarness.AsOf.AddDays(30), DateTimeKind.Utc));
        h.Ok(McpHarness.TokenAdmin, "run_owner_check", "{\"principalObjectIds\":[\"" + McpHarness.Owner + "\"]}");

        StoredRow reference = h.Store.Query(RowQuery.For("principal-reference").Where("entraObjectId", McpHarness.Owner)).Single();
        Assert.Equal(later, reference.Text("leavesOn"));
        Assert.Equal(McpHarness.Admin, reference.Text("leaveConfirmedBy"));
    }

    // W8-06-1: the deputy covers the expense app's request once its business owner leaves. The platform admin names a
    // successor (the admin) through propose_owner_change; the deputy answers for the owner who left and the successor
    // consents on the decision page. The last answer accepts the ownership decision, and the request the deputy covered
    // moves to the successor in the same call: the summary says so, the opened and canceled lists leave it out, and the
    // new request asks the successor.
    [Fact]
    public void AcceptingTheSuccessorMovesTheRequestTheDeputyCovered()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        (string retirement, string first) = SubmittedRetirement(h, McpHarness.Expense);
        h.Ok(McpHarness.TokenAdminWeb, "record_owner_leave", Leave(McpHarness.Owner, Today), server: web);
        string covered = h.Store.Query(RowQuery.For("approval-record").Where("decision", retirement).Where("outcomeMeaning", "pending")).Single(r => !r.Flag("isConsultation")).Id;
        Assert.NotEqual(first, covered);

        JsonTreeNode proposed = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "propose_owner_change", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\",\"changes\":[{\"ownerRoleKey\":\"business-owner\",\"addObjectId\":\""
            + McpHarness.Admin + "\",\"endAssignmentId\":\"" + McpHarness.OwnerAssignment + "\"}],\"reason\":\"The owner left; the admin takes the role.\"}", server: web));
        string handOver = McpHarness.Text(proposed, "recordId");
        h.Ok(McpHarness.TokenAdminWeb, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + handOver + "\"}", server: web);
        List<StoredRow> cards = h.Store.Query(RowQuery.For("approval-record").Where("decision", handOver).Where("outcomeMeaning", "pending")).Where(r => !r.Flag("isConsultation")).ToList();
        StoredRow consent = cards.Single(r => r.Text("approvalRule") == "ownership-proposed-owners");
        StoredRow owner = cards.Single(r => r.Id != consent.Id);
        h.Ok(McpHarness.TokenDeputyWeb, "answer_approval", "{\"approvalRecordId\":\"" + owner.Id + "\",\"answer\":\"approve\",\"reason\":\"The admin takes over.\"}", server: web);
        Assert.Equal("pending", h.Store.Get("approval-record", covered)!.Text("outcomeMeaning"));

        JsonTreeNode accepted = h.Ok(McpHarness.TokenAdminWeb, "answer_approval", "{\"approvalRecordId\":\"" + consent.Id + "\",\"answer\":\"approve\",\"reason\":\"I take the role.\"}", server: web);

        Assert.Equal("accepted", h.Store.Get("decision", handOver)!.Text("statusMeaning"));
        string summary = Js.Text(accepted, "summary")!;
        Assert.Contains("The engine accepted the decision.", summary);
        Assert.Contains("1 open approval of the application moved to the new owner. Nothing is approved by this: the new owner decides.", summary);
        JsonTreeNode data = McpHarness.Data(accepted);
        Assert.DoesNotContain(covered, Js.Strings(data, "cancelledApprovalRecordIds"));
        Assert.Equal("cancelled", h.Store.Get("approval-record", covered)!.Text("outcomeMeaning"));
        StoredRow now = h.Store.Query(RowQuery.For("approval-record").Where("decision", retirement).Where("outcomeMeaning", "pending")).Single(r => !r.Flag("isConsultation"));
        Assert.DoesNotContain(now.Id, Js.Strings(data, "openedApprovalRecordIds"));
        Assert.Null(now.Text("movedFrom"));
        Assert.Contains(McpHarness.Admin, now.Column("askedPrincipalsJson")!.Items.Select(i => i.GetString()));
        Assert.Equal("proposed", h.Store.Get("decision", retirement)!.Text("statusMeaning"));
    }

    private static string Leave(string person, string on, string extra = "")
    {
        return "{\"principalObjectId\":\"" + person + "\",\"leavesOn\":\"" + on + "\",\"kind\":\"leave\"" + extra + "}";
    }

    // A retirement the owner proposed through Claude Code and submitted: its decision and its one pending request, which
    // asks the application's business owner.
    private static (string Decision, string Record) SubmittedRetirement(McpHarness h, string application)
    {
        JsonTreeNode proposed = h.Ok(McpHarness.TokenOwner, "save_decision_proposal", "{\"decisionTypeKey\":\"retirement\",\"subjectKind\":\"business-application\",\"subjectId\":\"" + application
            + "\",\"statement\":\"Retire it\",\"context\":\"Replaced\",\"proposedOutcomeKey\":\"complete\",\"reason\":\"A duplicate\"}");
        string decision = McpHarness.Text(McpHarness.Data(proposed), "recordId");
        h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}");
        string record = h.Store.Query(RowQuery.For("approval-record").Where("decision", decision).Where("outcomeMeaning", "pending")).Single(r => !r.Flag("isConsultation")).Id;
        return (decision, record);
    }
}
