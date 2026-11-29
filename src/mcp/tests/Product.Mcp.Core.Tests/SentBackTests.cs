using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// A rejection sends the work back to the draft (document 25, B25-26), through the tools: the rejection of the
// decision a submit opened sends the request back to whoever submitted it, in the same call, and the reads say who
// rejected it and why. The requester revises it and submits again, and the new submit opens a new decision. A rejected
// configuration change is discarded and revised as a new draft. A data use stays confirmed and needs a decision again.
// An application draft stays a draft. The approver who rejected never resubmits or withdraws the requester's draft.
public sealed class SentBackTests
{
    private const string Reason = "Say which depots it covers, so the architect can check reuse.";

    [Fact]
    public void AnIntakeSentBackIsRevisedAndSubmittedAgain()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string intake = Scenarios.SubmittedIntake(h);
        string first = h.Store.Get("intake-request", intake)!.Text("triageDecision")!;

        // A PMO's decline proposal about the same request (test setup): the requester's resubmit never sends it.
        const string Decline = "00000000-0000-4000-8000-0000000009d1";
        h.Store.Seed("decision", "{\"decisionType\":\"" + EngineKeys.IntakeDecisionType + "\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake
            + "\",\"statement\":\"Decline the request\",\"outcome\":\"decline\",\"status\":\"decision-proposed\",\"statusMeaning\":\"proposed\",\"createdByPrincipal\":\"" + McpHarness.Admin + "\"}", id: Decline);

        // The platform admin rejects on the decision page: the request goes back to the requester as a draft, in the same
        // call, and the answer says so.
        JsonTreeNode answer = h.Ok(McpHarness.TokenAdminWeb, "answer_approval", Answer(PendingRecord(h, first), "reject", Reason), server: web);
        Assert.Equal("rejected", McpHarness.Text(McpHarness.Data(answer), "decisionStatus.meaning"));
        JsonTreeNode returned = Js.Member(McpHarness.Data(answer), "subjectReturned")!;
        Assert.Equal("true", McpHarness.Text(returned, "returned"));
        Assert.Equal("intake-request", McpHarness.Text(returned, "subjectKind"));
        Assert.Equal(McpHarness.Owner, McpHarness.Text(returned, "returnedTo.objectId"));
        Assert.Equal("draft", McpHarness.Text(returned, "status.meaning"));
        Assert.Contains("The engine rejected the decision, and the request goes back to", Js.Text(answer, "summary"));
        Assert.EndsWith("as a draft.", Js.Text(answer, "summary"), StringComparison.Ordinal);

        // The request reads draft, still names the rejected decision, and says who rejected it and why.
        JsonTreeNode read = h.Ok(McpHarness.TokenOwner, "get_intake_request", "{\"intakeRequestId\":\"" + intake + "\"}");
        JsonTreeNode request = Js.Member(McpHarness.Data(read), "intake")!;
        Assert.Equal("draft", McpHarness.Text(request, "status.meaning"));
        Assert.Equal(first, McpHarness.Text(request, "triageDecision.decisionId"));
        Assert.Equal(first, McpHarness.Text(request, "sentBack.decisionId"));
        Assert.Equal(McpHarness.Admin, McpHarness.Text(Assert.Single(Js.Items(Js.Member(request, "sentBack"), "rejectedBy")), "objectId"));
        Assert.Equal(new[] { Reason }, Js.Strings(Js.Member(request, "sentBack"), "reasons"));
        Assert.Contains("was sent back to its draft", Js.Text(read, "summary"));
        JsonTreeNode listed = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "list_intake_requests", "{\"view\":\"mine\"}")), "items").Single(i => McpHarness.Text(i, "intakeRequestId") == intake);
        Assert.Equal(first, McpHarness.Text(listed, "sentBack.decisionId"));

        // My work lists it first among the drafts, and says who sent it back.
        Scenarios.Intake(h, title: "Fixture other draft");
        IReadOnlyList<JsonTreeNode> drafts = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_my_queue", "{\"kinds\":[\"draft\"]}")), "items");
        Assert.Equal(intake, McpHarness.Text(drafts[0], "subjectId"));
        Assert.StartsWith("Sent back: ", McpHarness.Text(drafts[0], "why"), StringComparison.Ordinal);
        Assert.Equal(first, McpHarness.Text(drafts[0], "sentBack.decisionId"));
        Assert.All(drafts.Skip(1), d => Assert.Equal("null", McpHarness.Text(d, "sentBack")));

        // The approver who rejected it is On Behalf Of on the engine's return write, and still never resubmits or
        // withdraws the requester's draft.
        Assert.Equal(McpHarness.Admin, h.Store.Get("intake-request", intake)!.Text("onBehalfOf"));
        h.Fails(McpHarness.TokenAdminWeb, "submit_record", Submit("intake-request", intake), McpErrorCodes.NotAuthorized, server: web);
        h.Fails(McpHarness.TokenAdminWeb, "withdraw_record", "{\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake + "\",\"reason\":\"Not mine to withdraw\"}", McpErrorCodes.NotAuthorized, server: web);

        // The requester revises it and submits again: a new decision with a new request, never the PMO's decline.
        h.Ok(McpHarness.TokenOwner, "save_intake_draft", "{\"intakeRequestId\":\"" + intake + "\",\"title\":\"Fixture travel requests\",\"need\":\"Replace the shared spreadsheet at the three depots\",\"proposedKindKey\":\"power-platform-app\",\"businessApplicationId\":\"" + McpHarness.Expense + "\"}");
        JsonTreeNode again = h.Ok(McpHarness.TokenOwner, "submit_record", Submit("intake-request", intake));
        Assert.DoesNotContain(Js.Items(again, "warnings"), w => Js.Text(w, "code") == "submit.unchanged-since-rejection");
        string second = McpHarness.Text(McpHarness.Data(again), "decisionId");
        Assert.NotEqual(first, second);
        Assert.NotEqual(Decline, second);
        Assert.Equal("proposed", h.Store.Get("decision", Decline)!.Text("statusMeaning"));
        Assert.NotEmpty(h.Store.Query(RowQuery.For("approval-record").Where("decision", second).Where("outcomeMeaning", "pending")));
        Assert.Equal("submitted", h.Store.Get("intake-request", intake)!.Text("statusMeaning"));
        Assert.Equal("rejected", h.Store.Get("decision", first)!.Text("statusMeaning"));

        // The new decision's page lists the rejected one among the earlier decisions about the request.
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_decision", "{\"decisionId\":\"" + second + "\"}"));
        Assert.Contains(Js.Items(page, "earlierDecisions"), e => McpHarness.Text(e, "decisionId") == first && McpHarness.Text(e, "status.meaning") == "rejected");
        Assert.Equal("null", McpHarness.Text(page, "subjectReturned"));
        JsonTreeNode rejectedPage = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_decision", "{\"decisionId\":\"" + first + "\"}"));
        Assert.Equal("intake-request", McpHarness.Text(rejectedPage, "subjectReturned.subjectKind"));
        Assert.Equal("true", McpHarness.Text(rejectedPage, "subjectReturned.returned"));
        Assert.Contains("went back to", McpHarness.Text(rejectedPage, "subjectReturned.text"));
        Assert.Equal("null", McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_intake_request", "{\"intakeRequestId\":\"" + intake + "\"}")), "intake.sentBack"));

        // The audit trail names the return in its own words, never as an applied decision.
        JsonTreeNode trail = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_audit_trail", "{\"operations\":[\"subject-returned\"]}"));
        JsonTreeNode entry = Assert.Single(Js.Items(trail, "items"));
        Assert.Equal("Sent back to its draft", McpHarness.Text(entry, "what"));
        Assert.Equal(intake, McpHarness.Text(entry, "record.recordId"));
    }

    // An AI client redrafts a change sent back and submits it again for the person: the unchanged resubmit is warned and
    // still goes ahead; a later return is narrowed with removeAffected before it goes again.
    [Fact]
    public void AnAiClientRedraftsASentBackChangeAndResubmitsItForThePerson()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string change = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft",
            Scenarios.ChangeArguments().TrimEnd('}') + ",\"affected\":[{\"businessApplicationId\":\"" + McpHarness.Travel + "\",\"impactRoleKey\":\"depends-on-change\"}]}")), "recordId");
        Assert.Single(h.Store.Query(RowQuery.For("affected-application").Where("changeRequest", change)));

        // Submitted, nobody narrows it: removeAffected edits a draft only.
        string first = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "submit_record", Submit("change-request", change))), "decisionId");
        h.Fails(McpHarness.TokenOwner, "save_change_request_draft", Edit(change, "\"removeAffected\":[\"" + McpHarness.Travel + "\"]"), McpErrorCodes.RuleViolation);

        // The deputy rejects: the change is a draft again, and the AI client sends it again unchanged. The engine warns and
        // submits it anyway, with a new decision.
        h.Ok(McpHarness.TokenDeputyWeb, "answer_approval", Answer(PendingRecord(h, first), "reject", "Too broad: leave the travel planner out."), server: web);
        Assert.Equal("draft", h.Store.Get("change-request", change)!.Text("statusMeaning"));
        JsonTreeNode unchanged = h.Ok(McpHarness.TokenOwner, "submit_record", Submit("change-request", change));
        Assert.Contains(Js.Items(unchanged, "warnings"), w => Js.Text(w, "code") == "submit.unchanged-since-rejection");
        string second = McpHarness.Text(McpHarness.Data(unchanged), "decisionId");
        Assert.NotEqual(first, second);

        // Rejected again; this time the AI client drops the travel planner and submits the narrower change, with no warning.
        h.Ok(McpHarness.TokenDeputyWeb, "answer_approval", Answer(PendingRecord(h, second), "reject", "Still too broad."), server: web);
        h.Fails(McpHarness.TokenOwner, "save_change_request_draft", Edit(change, "\"removeAffected\":[\"" + McpHarness.Expense + "\"]"), McpErrorCodes.Validation);
        JsonTreeNode narrowed = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_change_request_draft", Edit(change, "\"removeAffected\":[\"" + McpHarness.Travel + "\"]")));
        Assert.Equal(new[] { McpHarness.Travel }, Js.Strings(narrowed, "removedAffectedApplicationIds"));
        Assert.Empty(h.Store.Query(RowQuery.For("affected-application").Where("changeRequest", change)));
        JsonTreeNode third = h.Ok(McpHarness.TokenOwner, "submit_record", Submit("change-request", change));
        Assert.DoesNotContain(Js.Items(third, "warnings"), w => Js.Text(w, "code") == "submit.unchanged-since-rejection");
        Assert.Equal("submitted", h.Store.Get("change-request", change)!.Text("statusMeaning"));
        Assert.True(h.Store.Get("change-request", change)!.Flag("isAiCreated"));
    }

    // A configuration admin rejects a configuration change: the engine discards the submitted draft (Discard Reason
    // rejected), no version is made, and the admin who instructed it revises it as a new draft. A withdrawal's typed
    // reason goes on the withdrawn decision, and the draft takes the model value withdrawn.
    [Fact]
    public void ARejectedConfigurationChangeIsDiscardedAndRevisedAsANewDraft()
    {
        McpHarness h = McpHarness.Create();
        int versions = h.Store.Rows("configuration-set-version").Count;
        string draft = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change", Scenarios.ProposalArguments())), "configurationDraftId");
        h.Ok(McpHarness.TokenConfigAdmin, "submit_record", Submit("configuration-draft", draft));
        long open = Js.Number(Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "list_configuration_changes", "{}")), "counts"), "openDrafts") ?? -1;
        string decision = h.Store.Get("configuration-draft", draft)!.Text("changeDecision")!;

        // Another configuration admin rejects it on the decision page (the engine's person path).
        RuntimeOutcome rejected = h.Runtime.AnswerApproval(
            new CallerIdentity(SecondConfigAdmin, PrincipalKind.User, CallerEntry.Person, new[] { McpHarness.ConfigurationAdminGroup }, "Web app", true),
            new ApprovalAnswerCommand(PendingRecord(h, decision), approve: false, reason: "Keep the page size as it is until the reports move."));
        Assert.True(rejected.Succeeded, string.Join(" | ", rejected.Reasons.Select(r => r.Code + ": " + r.Message)));

        StoredRow discarded = h.Store.Get("configuration-draft", draft)!;
        Assert.Equal("discarded", discarded.Text("draftStatus"));
        Assert.Equal(EngineKeys.DiscardReasonRejected, discarded.Text("discardReason"));
        Assert.Equal(decision, discarded.Text("changeDecision"));
        Assert.Equal(versions, h.Store.Rows("configuration-set-version").Count);
        JsonTreeNode read = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_configuration_draft", "{\"configurationDraftId\":\"" + draft + "\"}"));
        Assert.Equal("rejected", McpHarness.Text(read, "draft.discardReason"));
        Assert.Equal(open - 1, Js.Number(Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "list_configuration_changes", "{}")), "counts"), "openDrafts"));
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_decision", "{\"decisionId\":\"" + decision + "\"}"));
        Assert.Equal("true", McpHarness.Text(page, "subjectReturned.returned"));
        Assert.Equal("configuration-draft", McpHarness.Text(page, "subjectReturned.subjectKind"));
        Assert.Equal(McpHarness.ConfigAdmin, McpHarness.Text(page, "subjectReturned.returnedTo.objectId"));
        Assert.Contains("can revise it as a new draft", McpHarness.Text(page, "subjectReturned.text"));

        // The audit trail names the rejected draft by its number and change, never its row ID, and says it was discarded
        // (QA of wave 5).
        JsonTreeNode returnedEntry = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_audit_trail", "{\"operations\":[\"subject-returned\"]}")), "items")
            .Single(e => McpHarness.Text(e, "record.recordId") == draft);
        Assert.Equal("Discarded by a rejection", McpHarness.Text(returnedEntry, "what"));
        string label = McpHarness.Text(returnedEntry, "record.label");
        Assert.StartsWith(discarded.Text("recordNumber") + ": ", label, StringComparison.Ordinal);
        Assert.DoesNotContain(draft, label, StringComparison.OrdinalIgnoreCase);

        // The discarded draft is final; the admin revises the change as a new draft from the same operations.
        h.Fails(McpHarness.TokenConfigAdmin, "submit_record", Submit("configuration-draft", draft), McpErrorCodes.RuleViolation);
        string revised = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change", Scenarios.ProposalArguments().Replace("Lower the largest page", "Revises the rejected draft."))), "configurationDraftId");
        Assert.NotEqual(draft, revised);
        Assert.Equal("draft", h.Store.Get("configuration-draft", revised)!.Text("draftStatus"));

        // A withdrawal keeps the typed reason on the decision, however long, and the draft takes the model value.
        h.Ok(McpHarness.TokenConfigAdmin, "submit_record", Submit("configuration-draft", revised));
        string revisedDecision = h.Store.Get("configuration-draft", revised)!.Text("changeDecision")!;
        const string Long = "The reporting team asked for one more week before the page size changes.";
        h.Ok(McpHarness.TokenConfigAdmin, "withdraw_record", "{\"subjectKind\":\"configuration-draft\",\"subjectId\":\"" + revised + "\",\"reason\":\"" + Long + "\"}");
        Assert.Equal(EngineKeys.DiscardReasonWithdrawn, h.Store.Get("configuration-draft", revised)!.Text("discardReason"));
        Assert.Equal(Long, h.Store.Get("decision", revisedDecision)!.Text("reason"));
    }

    // The data owner rejects a data use: the use stays confirmed, its state reads Needed again, and its item says who
    // rejected it and why; the Design gate's data uses decided stays unmet (DC-05 still lists it).
    [Fact]
    public void ARejectedDataUseStaysConfirmedAndReadsNeededWithTheRejection()
    {
        McpHarness h = McpHarness.Create(withData: true);
        McpServerCore web = h.PersonServer();
        string useId = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_data_use", DataWorld.Use("expenses"))), "dataUseId");
        JsonTreeNode confirmed = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "save_data_use", DataWorld.Use("expenses", extra: "\"dataUseId\":\"" + useId + "\",\"confirm\":true"), server: web));
        string record = McpHarness.Text(Js.Items(confirmed, "approvalsRequested").Single(a => McpHarness.Text(a, "isConsultation") == "false"), "approvalRecordId");
        h.Ok(McpHarness.TokenDeputyWeb, "answer_approval", Answer(record, "reject", "Read the claims through the finance API instead."), server: web);

        Assert.Equal("registered", h.Store.Get("data-use", useId)!.Text("statusMeaning"));
        JsonTreeNode listEnvelope = h.Ok(McpHarness.TokenReader, "list_data_uses", "{\"dataUseIds\":[\"" + useId + "\"]}");
        JsonTreeNode item = Assert.Single(Js.Items(McpHarness.Data(listEnvelope), "items"));
        Assert.Equal("needed", McpHarness.Text(item, "state"));
        Assert.Equal(McpHarness.Deputy, McpHarness.Text(Assert.Single(Js.Items(Js.Member(item, "lastRejection"), "rejectedBy")), "objectId"));
        Assert.Equal(new[] { "Read the claims through the finance API instead." }, Js.Strings(Js.Member(item, "lastRejection"), "reasons"));
        Assert.Contains("items[].lastRejection.reasons[]", Js.Strings(listEnvelope, "untrustedFields"));
        JsonTreeNode gaps = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_data_gaps", "{\"domainKey\":\"expenses\"}"));
        Assert.Contains(Js.Items(gaps, "items"), f => McpHarness.Text(f, "check") == "DC-05" && McpHarness.Text(f, "subjectId") == useId);
    }

    // The proposed owner refuses the ownership a draft application proposes: the application stays a draft, nothing is
    // assigned, and the card says who rejected the proposal and why, so its creator proposes the owners again.
    [Fact]
    public void ARejectedOwnerProposalLeavesTheDraftApplicationToRevise()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        JsonTreeNode saved = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_application_draft", "{\"name\":\"Fixture depot rota\",\"purpose\":\"Plan the depot shifts\",\"applicationKindKey\":\"power-platform-app\",\"portfolioId\":\"" + McpHarness.Portfolio
            + "\",\"proposedOwners\":[{\"ownerRoleKey\":\"business-owner\",\"objectId\":\"" + McpHarness.Deputy + "\"}]}"));
        string app = McpHarness.Text(saved, "recordId");
        StoredRow ownership = h.Store.Query(RowQuery.For("decision").Where("subjectApplication", app)).Single(d => d.Text("decisionType") == EngineKeys.OwnershipDecisionType);
        StoredRow? asked = h.Store.Query(RowQuery.For("approval-record").Where("decision", ownership.Id)).FirstOrDefault(r => r.Text("outcomeMeaning") == "pending" && r.Text("askedPrincipal") == McpHarness.Deputy);
        if (asked == null)
        {
            h.Ok(McpHarness.TokenOwner, "submit_record", Submit("decision", ownership.Id));
            asked = h.Store.Query(RowQuery.For("approval-record").Where("decision", ownership.Id)).First(r => r.Text("outcomeMeaning") == "pending" && r.Text("askedPrincipal") == McpHarness.Deputy);
        }

        h.Ok(McpHarness.TokenDeputyWeb, "answer_approval", Answer(asked.Id, "reject", "I move to the audit team next month."), server: web);
        Assert.Equal("rejected", h.Store.Get("decision", ownership.Id)!.Text("statusMeaning"));
        Assert.Equal("draft", h.Store.Get("business-application", app)!.Text("statusMeaning"));
        Assert.Empty(h.Store.Query(RowQuery.For("owner-assignment").Where("businessApplication", app)));
        JsonTreeNode card = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_application_card", "{\"businessApplicationId\":\"" + app + "\"}"));
        Assert.Equal(ownership.Id, McpHarness.Text(card, "application.sentBack.decisionId"));
        Assert.Equal(new[] { "I move to the audit team next month." }, Js.Strings(Js.Member(Js.Member(card, "application"), "sentBack"), "reasons"));
    }

    private const string SecondConfigAdmin = "00000000-0000-4000-8000-0000000002c9";

    private static string Answer(string record, string answer, string reason)
    {
        return "{\"approvalRecordId\":\"" + record + "\",\"answer\":\"" + answer + "\",\"reason\":\"" + reason + "\"}";
    }

    private static string Submit(string kind, string id)
    {
        return "{\"subjectKind\":\"" + kind + "\",\"subjectId\":\"" + id + "\"}";
    }

    private static string Edit(string change, string extra)
    {
        return Scenarios.ChangeArguments().TrimEnd('}') + ",\"changeRequestId\":\"" + change + "\"," + extra + "}";
    }

    // The one pending request of a decision that counts (not a consultation).
    private static string PendingRecord(McpHarness h, string decision)
    {
        return h.Store.Query(RowQuery.For("approval-record").Where("decision", decision).Where("outcomeMeaning", "pending")).Single(r => !r.Flag("isConsultation")).Id;
    }
}
