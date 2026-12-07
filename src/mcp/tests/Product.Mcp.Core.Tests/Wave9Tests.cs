using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Wave 9, W9-03: hand an approval request to another holder (reassign_approval_request, tool 106). It changes who is asked,
// never who may answer; the engine checks the caller, the request's kind and the person it is handed to; an AI client is
// never served it. The scenario: the travel planner's retirement asks its business owner (the owner, who also proposed
// it), and the travel planner has a deputy business owner.
public sealed class ReassignToolTests
{
    private const string Reason = "On leave from 8 December.";

    private static string HandOff(McpHarness h, string record, string to, string token = McpHarness.TokenOwnerWeb)
    {
        return "{\"approvalRecordId\":\"" + record + "\",\"toPrincipalId\":\"" + to + "\",\"reason\":\"" + Reason + "\"}";
    }

    [Fact]
    public void TheOwnerHandsTheRequestToTheDeputyAndAnyHolderMayStillAnswer()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.TravelRetirementWithDeputy(h);
        StoredRow before = h.Store.Get("approval-record", record)!;
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), server: web));
        Assert.Equal(McpHarness.Deputy, McpHarness.Text(data, "request.handedTo.objectId"));
        Assert.Equal(record, McpHarness.Text(data, "canceledRecordId"));

        // The old request is canceled; the new one asks the deputy, with the same requirement and Expires On, Asked Principal
        // empty, and the three hand-off columns.
        Assert.Equal("cancelled", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));
        StoredRow fresh = h.Store.Rows("approval-record").Single(r => r.Text("reassignedFrom") == record);
        Assert.Equal("pending", fresh.Text("outcomeMeaning"));
        Assert.Null(fresh.Text("askedPrincipal"));
        Assert.Equal(before.Text("requiredOwnerRole"), fresh.Text("requiredOwnerRole"));
        Assert.Equal(before.Text("approvalRule") ?? before.Text("decisionRight"), fresh.Text("approvalRule") ?? fresh.Text("decisionRight"));
        Assert.Equal(before.Text("expiresOn"), fresh.Text("expiresOn"));
        Assert.Equal(McpHarness.Owner, fresh.Text("reassignedBy"));
        Assert.Equal(Reason, fresh.Text("reassignReason"));
        Assert.Equal("[\"" + McpHarness.Deputy + "\"]", Js.Write(fresh.Column("askedPrincipalsJson")!));
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "approval-reassigned");

        // The deputy sees it first in My work, with the owner's reason.
        JsonTreeNode queue = McpHarness.Data(h.Ok(McpHarness.TokenDeputyWeb, "get_my_queue", "{\"kinds\":[\"approval\"]}", server: web));
        JsonTreeNode first = Js.Items(queue, "items").First();
        Assert.StartsWith("Handed to you by ", McpHarness.Text(first, "why"));
        Assert.Contains(Reason, McpHarness.Text(first, "why"));

        // Who may answer did not change: the business owner still answers it.
        h.Ok(McpHarness.TokenOwnerWeb, "answer_approval", "{\"approvalRecordId\":\"" + fresh.Id + "\",\"answer\":\"approve\",\"reason\":\"Still fine by me\"}", server: web);
    }

    [Fact]
    public void TheDryRunListsWhoItMayBeHandedToAndWritesNothing()
    {
        McpHarness h = McpHarness.Create();
        string record = Scenarios.TravelRetirementWithDeputy(h);
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", "{\"approvalRecordId\":\"" + record + "\",\"validateOnly\":true}", server: h.PersonServer()));
        JsonTreeNode deputy = Js.Items(data, "candidates").Single(c => McpHarness.Text(c, "person.objectId") == McpHarness.Deputy);
        Assert.Equal("true", McpHarness.Text(deputy, "mayAnswer"));
        Assert.Equal("deputy", McpHarness.Text(deputy, "holds"));
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));
        Assert.DoesNotContain(h.Store.Rows("approval-record"), r => r.Text("reassignedFrom") != null);
    }

    [Fact]
    public void TheEngineRefusesWhoMayNotHandOffAndWhoMayNotTakeIt()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.TravelRetirementWithDeputy(h);

        // An AI client is never served the tool (D-36, D-38).
        h.Fails(McpHarness.TokenOwner, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), McpErrorCodes.AiCannotDoThis);

        // A person the request does not ask, who did not propose it and is not a platform admin.
        h.Fails(McpHarness.TokenReaderWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), McpErrorCodes.NotAuthorized, server: web);

        // The caller, a person who holds no business owner role on the travel planner, and a short reason.
        h.Fails(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Owner), McpErrorCodes.RuleViolation, server: web);
        h.Fails(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Architect), McpErrorCodes.RuleViolation, server: web);
        h.Fails(McpHarness.TokenOwnerWeb, "reassign_approval_request", "{\"approvalRecordId\":\"" + record + "\",\"toPrincipalId\":\"" + McpHarness.Deputy + "\",\"reason\":\"short\"}", McpErrorCodes.Validation, server: web);

        // Nothing was written.
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));

        // An expired request is asked again, never handed off.
        McpHarness other = McpHarness.Create();
        Scenarios.SeedTravelDeputy(other);
        string expired = Scenarios.ExpiringRetirementApproval(other, -1);
        other.Fails(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(other, expired, McpHarness.Deputy), McpErrorCodes.RuleViolation, server: other.PersonServer());
    }

    [Fact]
    public void TheDecisionPageAndTheApprovalsListSayWhoMayHandItOff()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.TravelRetirementWithDeputy(h);
        string decision = h.Store.Get("approval-record", record)!.Text("decision")!;
        JsonTreeNode asOwner = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_decision", "{\"decisionId\":\"" + decision + "\"}", server: web));
        Assert.Contains("\"reassignable\":true", Js.Write(asOwner));
        JsonTreeNode asReader = McpHarness.Data(h.Ok(McpHarness.TokenReaderWeb, "get_decision", "{\"decisionId\":\"" + decision + "\"}", server: web));
        Assert.DoesNotContain("\"reassignable\":true", Js.Write(asReader));
        JsonTreeNode asAi = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "list_approvals", "{\"view\":\"mine\"}"));
        Assert.DoesNotContain("\"reassignable\":true", Js.Write(asAi));

        // After the hand-off the request line says who it is handed to, by whom.
        h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), server: web);
        JsonTreeNode after = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_decision", "{\"decisionId\":\"" + decision + "\"}", server: web));
        Assert.Contains("\"handedBy\":", Js.Write(after));
        Assert.Contains(Reason, Js.Write(after));
    }

    [Fact]
    public void AHandedOffRequestWhosePersonCannotActGoesBackToTheRules()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.TravelRetirementWithDeputy(h);
        h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), server: web);
        StoredRow handed = h.Store.Rows("approval-record").Single(r => r.Text("reassignedFrom") == record);

        // The deputy is disabled in Entra; the daily refresh asks the role again, as the rules ask it.
        StoredRow deputy = h.Store.Rows("principal-reference").Single(r => string.Equals(r.Text("entraObjectId"), McpHarness.Deputy, StringComparison.OrdinalIgnoreCase));
        h.Store.Tamper("principal-reference", deputy.Id, Js.With(deputy.Columns, ("directoryState", JsonTreeNode.FromString("disabled"))));
        h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{}", server: web);
        Assert.Equal("cancelled", h.Store.Get("approval-record", handed.Id)!.Text("outcomeMeaning"));
        StoredRow again = h.Store.Rows("approval-record").Single(r => r.Text("movedFrom") == handed.Id);
        Assert.Equal("pending", again.Text("outcomeMeaning"));
        Assert.Null(again.Text("reassignedFrom"));
        Assert.Contains(McpHarness.Owner, Js.Write(again.Column("askedPrincipalsJson")!));
    }

    [Fact]
    public void AskAgainAfterAHandOffAsksAsTheRulesAsk()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        Scenarios.SeedTravelDeputy(h);
        string record = Scenarios.ExpiringRetirementApproval(h, 1);
        h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), server: web);
        StoredRow handed = h.Store.Rows("approval-record").Single(r => r.Text("reassignedFrom") == record);
        h.Ok(McpHarness.TokenOwnerWeb, "renew_approval_request", "{\"approvalRecordId\":\"" + handed.Id + "\"}", server: web);
        StoredRow renewed = h.Store.Rows("approval-record").Single(r => r.Text("outcomeMeaning") == "pending");
        Assert.Null(renewed.Text("reassignedFrom"));
        Assert.DoesNotContain(McpHarness.Deputy, Js.Write(renewed.Column("askedPrincipalsJson") ?? Js.EmptyArray));
    }

    [Fact]
    public void TheHealthBoardOffersTheHandOffBesideAskAgainAndSaysWhenItWasHandedOff()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        Scenarios.SeedTravelDeputy(h);
        string record = Scenarios.ExpiringRetirementApproval(h, 1);
        string board = Js.Write(McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_health", "{\"row\":\"estate\",\"signal\":\"approvals-expiring\"}", server: web)));
        Assert.Contains("\"key\":\"hand-off\"", board);
        Assert.Contains("\"reassignable\":true", board);
        h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), server: web);
        string after = Js.Write(McpHarness.Data(h.Ok(McpHarness.TokenReaderWeb, "get_health", "{\"row\":\"estate\",\"signal\":\"approvals-expiring\"}", server: web)));
        Assert.Contains("handed to ", after);
        Assert.Contains("\"reassignable\":false", after);
    }

    // Security review S9-02 (W9-SEC-2): the target's kind comes from the directory. A group that holds the owner role (it has
    // no reference row) and an object neither the directory nor a reference can say is a user are both refused.
    [Fact]
    public void AGroupOrAnObjectOfUnknownKindIsNeverHandedARequest()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.TravelRetirementWithDeputy(h);
        const string group = "00000000-0000-4000-8000-000000000110";
        const string unknown = "00000000-0000-4000-8000-000000000111";
        foreach (string holder in new[] { group, unknown })
        {
            h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Travel + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + holder
                + "\",\"isDeputy\":true,\"deputyFor\":\"00000000-0000-4000-8000-000000000554\",\"startOn\":\"2026-02-01\"}");
        }

        h.Directory.NotGroups.Add(unknown);
        h.Directory.States[unknown] = new DirectoryUserState("deleted");
        string asGroup = Js.Write(h.Fails(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, group), McpErrorCodes.RuleViolation, server: web));
        Assert.Contains("never to a group", asGroup);
        string asUnknown = Js.Write(h.Fails(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, unknown), McpErrorCodes.RuleViolation, server: web));
        Assert.Contains("says the object is a user", asUnknown);
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));
    }

    // Security review S9-09 (W9-SEC-8): the hand-off's Audit Entry records why the caller may hand it off.
    [Fact]
    public void TheHandOffAuditEntryRecordsTheCallersBasis()
    {
        McpHarness h = McpHarness.Create();
        string record = Scenarios.TravelRetirementWithDeputy(h);
        h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", HandOff(h, record, McpHarness.Deputy), server: h.PersonServer());
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "approval-reassigned");
        Assert.Contains("\"callerBasis\":\"asked\"", Js.Write(audit.Column("changedValuesJson")!));
    }
}

// Wave 9, W9-04: ask a named person to fix a board item (ask_for_fix 107, answer_fix_request 108, list_fix_requests 109).
public sealed class FixRequestTests
{
    private static string Ask(string record, string person, string note = "Can you ask it again this week?")
    {
        return "{\"signal\":\"approvals-expiring\",\"itemEntity\":\"approval-record\",\"itemId\":\"" + record + "\",\"askedPrincipalId\":\"" + person + "\",\"note\":\"" + note + "\"}";
    }

    [Fact]
    public void APlatformAdminAsksTheOwnerAndTheAskShowsInMyWorkAndOnTheBoard()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), server: web));
        Assert.Equal("FIX-0001", McpHarness.Text(data, "fixRequest.recordNumber"));
        Assert.Equal("open", McpHarness.Text(data, "fixRequest.state"));
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "fix-requested");

        JsonTreeNode queue = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "get_my_queue", "{\"kinds\":[\"fix-request\"]}", server: web));
        JsonTreeNode item = Assert.Single(Js.Items(queue, "items"));
        Assert.Equal("fix-request", McpHarness.Text(item, "kind"));
        Assert.Equal("true", McpHarness.Text(item, "fixRequest.stillOnBoard"));
        Assert.StartsWith("Fixture user 202 asks you to fix: ", McpHarness.Text(item, "title"));

        string board = Js.Write(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "get_health", "{\"row\":\"estate\",\"signal\":\"approvals-expiring\"}", server: web)));
        Assert.Contains("\"state\":\"open\"", board);
        Assert.Contains(McpHarness.Owner, board);

        // One open ask per item.
        h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Deputy), McpErrorCodes.RuleViolation, server: web);
    }

    [Fact]
    public void TheEngineRefusesWhoMayNotAskAndWhoCannotFixIt()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        h.Fails(McpHarness.TokenAdmin, "ask_for_fix", Ask(record, McpHarness.Owner), McpErrorCodes.AiCannotDoThis);
        h.Fails(McpHarness.TokenReaderWeb, "ask_for_fix", Ask(record, McpHarness.Owner), McpErrorCodes.NotAuthorized, server: web);
        h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Admin), McpErrorCodes.RuleViolation, server: web);
        h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.NoRole), McpErrorCodes.RuleViolation, server: web);
        h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", "{\"signal\":\"approvals-expiring\",\"itemEntity\":\"approval-record\",\"itemId\":\"00000000-0000-4000-8000-000000000999\",\"askedPrincipalId\":\"" + McpHarness.Owner + "\"}", McpErrorCodes.RuleViolation, server: web);
        Assert.Empty(h.Store.Rows("fix-request"));
    }

    [Fact]
    public void TheAskedPersonDeclinesWithANoteAndTheAskerMayAskAgain()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string id = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), server: web)), "fixRequest.fixRequestId");
        h.Fails(McpHarness.TokenOwnerWeb, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"declined\"}", McpErrorCodes.Validation, server: web);
        h.Fails(McpHarness.TokenOwnerWeb, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"withdraw\"}", McpErrorCodes.NotAuthorized, server: web);
        h.Fails(McpHarness.TokenAdminWeb, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"done\"}", McpErrorCodes.NotAuthorized, server: web);
        JsonTreeNode answered = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"declined\",\"note\":\"The deputy owns it; ask her.\"}", server: web));
        Assert.Equal("declined", McpHarness.Text(answered, "closeReason"));

        // The board says who declined and why, and offers the ask again; the request is unchanged.
        string board = Js.Write(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "get_health", "{\"row\":\"estate\",\"signal\":\"approvals-expiring\"}", server: web)));
        Assert.Contains("\"state\":\"declined\"", board);
        Assert.Contains("The deputy owns it; ask her.", board);
        Assert.Contains("\"key\":\"ask-for-fix\"", board);
        Assert.Equal("pending", h.Store.Get("approval-record", record)!.Text("outcomeMeaning"));
        h.Fails(McpHarness.TokenOwnerWeb, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"done\"}", McpErrorCodes.RuleViolation, server: web);
    }

    [Fact]
    public void TheAskerWithdrawsIt()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string id = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), server: web)), "fixRequest.fixRequestId");
        h.Ok(McpHarness.TokenAdminWeb, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"withdraw\"}", server: web);
        Assert.Equal("withdrawn", h.Store.Get("fix-request", id)!.Text("closeReason"));
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "fix-withdrawn");
    }

    [Fact]
    public void TheDailyCheckClosesAnAskWhoseItemIsGoneAndARerunClearsNothingNew()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string id = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), server: web)), "fixRequest.fixRequestId");
        Assert.Equal("open", h.Backend.CloseClearedFixRequests().Succeeded ? h.Store.Get("fix-request", id)!.Text("state") : "failed");

        // The owner asks the request again: the expired item changes identity, so the board no longer lists it.
        h.Ok(McpHarness.TokenOwnerWeb, "renew_approval_request", "{\"approvalRecordId\":\"" + record + "\"}", server: web);
        Assert.True(h.Backend.CloseClearedFixRequests().Succeeded);
        StoredRow closed = h.Store.Get("fix-request", id)!;
        Assert.Equal("closed", closed.Text("state"));
        Assert.Equal("cleared", closed.Text("closeReason"));
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "fix-cleared");
        Assert.True(h.Backend.CloseClearedFixRequests().Succeeded);
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "fix-cleared");
    }

    [Fact]
    public void AnAiClientReadsTheAsksButNeverMakesOne()
    {
        McpHarness h = McpHarness.Create();
        string id = Scenarios.FixRequest(h);
        JsonTreeNode list = McpHarness.Data(h.Ok(McpHarness.TokenReader, "list_fix_requests", "{\"state\":\"open\"}"));
        Assert.Equal(id, McpHarness.Text(Js.Items(list, "items").Single(), "fixRequestId"));
        Assert.Equal("false", McpHarness.Text(Js.Items(list, "items").Single(), "mayAnswer"));
        h.Fails(McpHarness.TokenOwner, "answer_fix_request", "{\"fixRequestId\":\"" + id + "\",\"action\":\"done\"}", McpErrorCodes.AiCannotDoThis);
    }

    // Security review S9-01 (W9-SEC-1): list_fix_requests gives the note, the decline note and the application only to the
    // asker, the asked person, a platform admin, or a reader who may see the item. Here the item is an approval request on
    // the owner's intake, which the reader may not read (intake-visibility own in Balanced).
    [Fact]
    public void ListFixRequestsHidesTheWordsOfAnItemTheReaderMayNotSee()
    {
        McpHarness h = McpHarness.Create();
        string intake = Scenarios.SubmittedIntake(h);
        string decision = h.Store.Rows("decision").First(d => d.Text("subjectIntakeRequest") == intake).Id;
        StoredRow record = h.Store.Rows("approval-record").First(r => r.Text("decision") == decision);
        h.Store.Seed("fix-request", "{\"name\":\"Fix: approvals-expiring\",\"recordNumber\":\"FIX-0001\",\"signalKey\":\"approvals-expiring\",\"itemEntity\":\"approval-record\",\"itemId\":\"" + record.Id
            + "\",\"subjectApplication\":\"" + McpHarness.Expense + "\",\"askedPrincipal\":\"" + McpHarness.Owner + "\",\"askedBy\":\"" + McpHarness.Admin
            + "\",\"askedOn\":\"2026-11-21T09:00:00Z\",\"note\":\"The payroll outsourcing intake is stuck on security\",\"state\":\"closed\",\"closeReason\":\"declined\",\"closedOn\":\"2026-11-21T10:00:00Z\",\"closedBy\":\""
            + McpHarness.Owner + "\",\"closeNote\":\"Ask the security reviewer about the payroll intake\"}", id: "00000000-0000-4000-8000-000000000931");

        JsonTreeNode asReader = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenReader, "list_fix_requests", "{}")), "items").Single();
        Assert.Equal("null", McpHarness.Text(asReader, "note"));
        Assert.Equal("null", McpHarness.Text(asReader, "closeNote"));
        Assert.Equal("null", McpHarness.Text(asReader, "application"));
        Assert.DoesNotContain("payroll", Js.Write(asReader));

        foreach (string token in new[] { McpHarness.TokenOwner, McpHarness.TokenAdmin })
        {
            JsonTreeNode asParty = Js.Items(McpHarness.Data(h.Ok(token, "list_fix_requests", "{}")), "items").Single();
            Assert.Contains("payroll", McpHarness.Text(asParty, "note"));
            Assert.Contains("payroll", McpHarness.Text(asParty, "closeNote"));
            Assert.Equal(McpHarness.Expense, McpHarness.Text(asParty, "application.businessApplicationId"));
        }
    }

    // Security review S9-04 (W9-SEC-4): a tool every role may call (renew_approval_request) never makes someone fit to be
    // asked; a plain reader is never asked. The decision's proposer is.
    [Fact]
    public void AReaderIsNeverAskedThroughAToolEveryRoleMayCall()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string refused = Js.Write(h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Reader), McpErrorCodes.RuleViolation, server: web));
        Assert.Contains("no role, owner role or portfolio", refused);
        JsonTreeNode dry = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", "{\"signal\":\"approvals-expiring\",\"itemEntity\":\"approval-record\",\"itemId\":\"" + record + "\",\"validateOnly\":true}", server: web));
        Assert.DoesNotContain(Js.Items(dry, "suggested"), p => McpHarness.Text(p, "person.objectId") == McpHarness.Reader && McpHarness.Text(p, "canBeAsked") == "true");
        h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), server: web);
        Assert.Contains("\"askedBasis\":\"proposer\"", Js.Write(Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "fix-requested").Column("changedValuesJson")!));
    }

    // Security review S9-02 (W9-SEC-2): a group made the portfolio's accountable person is still never asked.
    [Fact]
    public void AGroupIsNeverAskedToFix()
    {
        McpHarness h = McpHarness.Create();
        const string group = "00000000-0000-4000-8000-000000000112";
        StoredRow portfolio = h.Store.Get("portfolio", McpHarness.Portfolio)!;
        h.Store.Tamper("portfolio", portfolio.Id, Js.With(portfolio.Columns, ("accountablePrincipal", JsonTreeNode.FromString(group))));
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string refused = Js.Write(h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, group), McpErrorCodes.RuleViolation, server: h.PersonServer()));
        Assert.Contains("never a group", refused);
        Assert.Empty(h.Store.Rows("fix-request"));
    }

    // W9-SEC-5: at most 25 open asks of one person at once.
    [Fact]
    public void OnePersonIsAskedAtMostTwentyFiveOpenFixesAtOnce()
    {
        McpHarness h = McpHarness.Create();
        for (int i = 0; i < Product.Engine.Runtime.EngineRuntime.FixOpenPerPersonMax; i++)
        {
            h.Store.Seed("fix-request", "{\"name\":\"Fix: reviews-overdue\",\"recordNumber\":\"FIX-9" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + "\",\"signalKey\":\"reviews-overdue\",\"itemEntity\":\"review\",\"itemId\":\"seeded-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "\",\"askedPrincipal\":\"" + McpHarness.Owner + "\",\"askedBy\":\"" + McpHarness.Admin + "\",\"askedOn\":\"2026-11-21T09:00:00Z\",\"state\":\"open\"}");
        }

        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string refused = Js.Write(h.Fails(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), McpErrorCodes.RuleViolation, server: h.PersonServer()));
        Assert.Contains("open asks already", refused);
    }

    // W9-SEC-6: only the engine closes an ask as cleared; a person's composed call is refused and changes nothing.
    [Fact]
    public void OnlyTheEngineClosesAnAskAsCleared()
    {
        McpHarness h = McpHarness.Create();
        string id = Scenarios.FixRequest(h);
        RuntimeOutcome outcome = h.Runtime.Compose(Product.Engine.Runtime.Callers.CallerIdentity.Person(McpHarness.Admin, new[] { McpHarness.PlatformAdminGroup }), new ComposeRequest("close_cleared_fix_requests"), call =>
        {
            call.CloseClearedFixRequests(new[] { id });
            return null;
        });
        Assert.False(outcome.Succeeded);
        Assert.Equal("open", h.Store.Get("fix-request", id)!.Text("state"));
    }

    // W9-SEC-7: an ask whose approval request was handed to someone else closes as handed-off, not cleared.
    [Fact]
    public void AnAskWhoseRequestWasHandedOffClosesAsHandedOff()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        Scenarios.SeedTravelDeputy(h);
        string record = Scenarios.ExpiringRetirementApproval(h, 1);
        string id = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "ask_for_fix", Ask(record, McpHarness.Owner), server: web)), "fixRequest.fixRequestId");
        h.Ok(McpHarness.TokenOwnerWeb, "reassign_approval_request", "{\"approvalRecordId\":\"" + record + "\",\"toPrincipalId\":\"" + McpHarness.Deputy + "\",\"reason\":\"On leave from 8 December.\"}", server: web);
        Assert.True(h.Backend.CloseClearedFixRequests().Succeeded);
        StoredRow closed = h.Store.Get("fix-request", id)!;
        Assert.Equal("closed", closed.Text("state"));
        Assert.Equal("handed-off", closed.Text("closeReason"));
    }
}

// Wave 9, W9-05: team leads (save_team_lead 110, whoami's ledTeamIds, get_health's team filter, the Teams page's lead).
public sealed class TeamLeadTests
{
    [Fact]
    public void APlatformAdminNamesAndClearsALead()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string args = "{\"groupObjectId\":\"" + McpHarness.PlatformAdminGroup + "\",\"leadObjectId\":\"" + McpHarness.Admin + "\",\"reason\":\"Runs the weekly triage\"}";
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "save_team_lead", args, server: web));
        Assert.Equal(McpHarness.Admin, McpHarness.Text(data, "lead.person.objectId"));
        Assert.Single(h.Store.Rows("audit-entry"), a => a.Text("operation") == "team-lead-set");
        JsonTreeNode me = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "whoami", "{}", server: web));
        Assert.Contains(McpHarness.PlatformAdminGroup, Js.Strings(me, "ledTeamIds"));
        JsonTreeNode team = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_team", "{\"teamId\":\"" + McpHarness.PlatformAdminGroup + "\"}"));
        Assert.Equal(McpHarness.Admin, McpHarness.Text(team, "lead.person.objectId"));

        h.Ok(McpHarness.TokenAdminWeb, "save_team_lead", "{\"groupObjectId\":\"" + McpHarness.PlatformAdminGroup + "\",\"leadObjectId\":null}", server: web);
        Assert.Empty(Js.Strings(McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "whoami", "{}", server: web)), "ledTeamIds"));
    }

    [Fact]
    public void OnlyAPlatformAdminAsAPersonNamesALeadWhoCanAct()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string args = "{\"groupObjectId\":\"" + McpHarness.PlatformAdminGroup + "\",\"leadObjectId\":\"" + McpHarness.Admin + "\"}";
        h.Fails(McpHarness.TokenAdmin, "save_team_lead", args, McpErrorCodes.AiCannotDoThis);
        h.Fails(McpHarness.TokenOwnerWeb, "save_team_lead", args, McpErrorCodes.NotAuthorized, server: web);
        h.Directory.NotGroups.Add("00000000-0000-4000-8000-000000000999");
        h.Fails(McpHarness.TokenAdminWeb, "save_team_lead", "{\"groupObjectId\":\"00000000-0000-4000-8000-000000000999\",\"leadObjectId\":\"" + McpHarness.Admin + "\"}", McpErrorCodes.RuleViolation, server: web);
        StoredRow reader = h.Store.Rows("principal-reference").Single(r => string.Equals(r.Text("entraObjectId"), McpHarness.Reader, StringComparison.OrdinalIgnoreCase));
        h.Store.Tamper("principal-reference", reader.Id, Js.With(reader.Columns, ("directoryState", JsonTreeNode.FromString("disabled"))));
        h.Fails(McpHarness.TokenAdminWeb, "save_team_lead", "{\"groupObjectId\":\"" + McpHarness.PlatformAdminGroup + "\",\"leadObjectId\":\"" + McpHarness.Reader + "\"}", McpErrorCodes.RuleViolation, server: web);
        Assert.DoesNotContain(h.Store.Rows("principal-reference"), r => r.Text("teamLead") != null);
    }

    [Fact]
    public void TheBoardNarrowsToOneTeamAndRefusesTwoFilters()
    {
        McpHarness h = McpHarness.Create();
        JsonTreeNode board = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_health", "{\"team\":\"" + McpHarness.PlatformAdminGroup + "\"}"));
        Assert.Equal("false", McpHarness.Text(board, "team.holdsApplications"));
        Assert.Equal(new[] { "estate", "team" }, Js.Items(board, "rows").Select(r => McpHarness.Text(r, "kind")).ToArray());
        Assert.Equal("grey", McpHarness.Text(Js.Items(board, "rows").Last(), "status"));
        h.Fails(McpHarness.TokenReader, "get_health", "{\"team\":\"" + McpHarness.PlatformAdminGroup + "\",\"portfolio\":\"" + McpHarness.Portfolio + "\"}", McpErrorCodes.Validation);
    }

    // Security review S9-03 (W9-SEC-3): an object that only holds an owner assignment is not a group, so it gets no lead and
    // no group reference; a group's reference is stored with a lower-case object ID, so another spelling finds it.
    [Fact]
    public void AnOwnerWhoIsNotAGroupGetsNoLeadAndAGroupGetsOneReference()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        const string user = "00000000-0000-4000-8000-000000000209";
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Travel + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + user + "\",\"isDeputy\":false,\"startOn\":\"2026-02-01\"}");
        h.Directory.NotGroups.Add(user);
        h.Fails(McpHarness.TokenAdminWeb, "save_team_lead", "{\"groupObjectId\":\"" + user + "\",\"leadObjectId\":\"" + McpHarness.Admin + "\"}", McpErrorCodes.RuleViolation, server: web);
        Assert.DoesNotContain(h.Store.Rows("principal-reference"), r => string.Equals(r.Text("entraObjectId"), user, StringComparison.OrdinalIgnoreCase));

        const string group = "00000000-0000-4000-8000-0000000001ab";
        h.Ok(McpHarness.TokenAdminWeb, "save_team_lead", "{\"groupObjectId\":\"" + group.ToUpperInvariant() + "\",\"leadObjectId\":\"" + McpHarness.Admin + "\"}", server: web);
        h.Ok(McpHarness.TokenAdminWeb, "save_team_lead", "{\"groupObjectId\":\"" + group + "\",\"leadObjectId\":\"" + McpHarness.Deputy + "\"}", server: web);
        StoredRow reference = Assert.Single(h.Store.Rows("principal-reference"), r => string.Equals(r.Text("entraObjectId"), group, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(group, reference.Text("entraObjectId"));
        Assert.Equal(McpHarness.Deputy, reference.Text("teamLead"));
    }

    // Security review S9-13 (W9-SEC-12): an erased group's lead asks nothing as its team lead.
    [Fact]
    public void AnErasedGroupsLeadIsNoLongerATeamLeadForAsks()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        const string group = "00000000-0000-4000-8000-000000000113";
        h.Store.Seed("principal-reference", "{\"principalKind\":\"group\",\"entraObjectId\":\"" + group + "\",\"displayLabel\":\"Fixture travel support\",\"isErased\":false,\"teamLead\":\"" + McpHarness.Reader + "\"}", id: "00000000-0000-4000-8000-000000000932");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Travel + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + group + "\",\"isDeputy\":false,\"startOn\":\"2026-02-01\"}");
        string record = Scenarios.ExpiringRetirementApproval(h, -1);
        string args = "{\"signal\":\"approvals-expiring\",\"itemEntity\":\"approval-record\",\"itemId\":\"" + record + "\",\"validateOnly\":true}";
        h.Ok(McpHarness.TokenReaderWeb, "ask_for_fix", args, server: web);

        StoredRow reference = h.Store.Get("principal-reference", "00000000-0000-4000-8000-000000000932")!;
        h.Store.Tamper("principal-reference", reference.Id, Js.With(reference.Columns, ("isErased", JsonTreeNode.True)));
        h.Fails(McpHarness.TokenReaderWeb, "ask_for_fix", args, McpErrorCodes.NotAuthorized, server: web);
    }
}
