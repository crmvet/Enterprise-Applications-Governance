using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// The configured review trigger through the tools (document 23, P04 step 1; document 25, B25-26): when the platform admin
// accepts a tier decision on the decision page, the engine opens the review the application's tier answers name, in the
// same transaction. The answer names the opened review, the Reviews list and the review page say the rules opened it and
// with which answer, and the architect's My work lists it with the same words. Answers alone open nothing, and a review
// of the type that is still due is reused.
public sealed class ReviewTriggerToolTests
{
    // The security reviewer role bound to the architects' group: a tier 3 decision asks the platform admin and the
    // security reviewer (Balanced), and the architect answers the second. The owner is also the expense app's builder,
    // who proposes its tier decision (Balanced's responsible letter), so nobody approves their own proposal.
    private static McpHarness Create()
    {
        McpHarness h = McpHarness.Create("[" + McpHarness.BindingOperation("security-reviewer", McpHarness.ArchitectGroup) + "]");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + McpHarness.Expense + "\",\"ownerRole\":\"builder\",\"principal\":\"" + McpHarness.Owner + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}");
        return h;
    }

    // Every applicable question answered for the expense app; reach organization names the architecture review (Balanced).
    private const string Answers = "[{\"questionKey\":\"data-change\",\"answerKey\":\"reads-only\"},{\"questionKey\":\"sensitivity\",\"answerKey\":\"none\"},"
        + "{\"questionKey\":\"reach\",\"answerKey\":\"organization\"},{\"questionKey\":\"failure-impact\",\"answerKey\":\"little\"}]";

    [Fact]
    public void TheArchitectSeesTheTriggeredReviewInMyWork()
    {
        McpHarness h = Create();
        h.Ok(McpHarness.TokenOwner, "answer_tier_questions", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\",\"answers\":" + Answers + "}");
        Assert.Empty(h.Store.Rows("review"));

        SubmittedTierDecision(h, out string decision);
        JsonTreeNode answer = ApproveAll(h, decision, h.PersonServer());
        Assert.Equal("accepted", McpHarness.Text(McpHarness.Data(answer), "decisionStatus.meaning"));
        string review = Assert.Single(Js.Strings(McpHarness.Data(answer), "openedReviewIds"));
        Assert.Contains("The rules opened the architecture review of Fixture expense approvals", Js.Text(answer, "summary"));

        StoredRow row = h.Store.Get("review", review)!;
        Assert.Equal("tier-answer-trigger", row.Text("trigger"));
        Assert.Equal("2026-12-06", row.Text("dueOn"));

        // The Reviews list and the review page: opened by the rules, with the answer and the decision.
        JsonTreeNode item = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenArchitect, "list_reviews", "{\"state\":\"due\"}")), "items").Single(i => McpHarness.Text(i, "reviewId") == review);
        JsonTreeNode openedBy = Js.Member(item, "openedBy")!;
        Assert.Equal(row.Text("description"), McpHarness.Text(openedBy, "words"));
        Assert.StartsWith("Opened by the rules: ", McpHarness.Text(openedBy, "words"), StringComparison.Ordinal);
        Assert.Equal(decision, McpHarness.Text(openedBy, "decisionId"));
        JsonTreeNode counted = Assert.Single(Js.Items(openedBy, "answers"));
        Assert.Equal("reach", McpHarness.Text(counted, "questionKey"));
        Assert.Equal("organization", McpHarness.Text(counted, "answerKey"));
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenArchitect, "get_review", "{\"reviewId\":\"" + review + "\"}"));
        Assert.Equal(McpHarness.Text(openedBy, "words"), McpHarness.Text(page, "review.openedBy.words"));

        // My work: the architect's line says the rules opened it.
        JsonTreeNode mine = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenArchitect, "get_my_queue", "{\"kinds\":[\"review\"]}")), "items").Single(i => McpHarness.Text(i, "subjectId") == review);
        Assert.StartsWith(McpHarness.Text(openedBy, "words") + " ", McpHarness.Text(mine, "why"), StringComparison.Ordinal);

        // The audit trail names the trigger in words.
        JsonTreeNode trail = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_audit_trail", "{}"));
        Assert.Contains(Js.Items(trail, "items"), e => McpHarness.Text(e, "what") == "Review opened by the rules");
    }

    // The web app sends the person's own day; the review the trigger opens falls due from it (review-request-due-days).
    [Fact]
    public void TheDueDateCountsFromThePersonsDay()
    {
        McpHarness h = Create();
        h.Ok(McpHarness.TokenOwner, "answer_tier_questions", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\",\"answers\":" + Answers + "}");
        SubmittedTierDecision(h, out string decision);
        McpServerCore web = McpHarness.NewServer(h.Backend, h.Telemetry, h.Clock, configure: o =>
        {
            McpHarness.PersonEntry(o);
            o.CallerLocalDay = "2026-11-21";
        });
        JsonTreeNode answer = ApproveAll(h, decision, web);
        string review = Assert.Single(Js.Strings(McpHarness.Data(answer), "openedReviewIds"));
        Assert.Equal("2026-12-05", h.Store.Get("review", review)!.Text("dueOn"));
    }

    [Fact]
    public void ADueReviewIsReusedAndNothingNewIsWritten()
    {
        McpHarness h = Create();
        string requested = Scenarios.ArchitectureReview(h);
        h.Ok(McpHarness.TokenOwner, "answer_tier_questions", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\",\"answers\":" + Answers + "}");
        SubmittedTierDecision(h, out string decision);
        JsonTreeNode answer = ApproveAll(h, decision, h.PersonServer());
        Assert.Equal("accepted", McpHarness.Text(McpHarness.Data(answer), "decisionStatus.meaning"));
        Assert.Empty(Js.Strings(McpHarness.Data(answer), "openedReviewIds"));
        Assert.DoesNotContain("The rules opened", Js.Text(answer, "summary"));
        Assert.Equal(requested, Assert.Single(h.Store.Rows("review")).Id);

        // The requested review stays a request: it says nothing about the rules.
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenArchitect, "get_review", "{\"reviewId\":\"" + requested + "\"}"));
        Assert.Equal("request", McpHarness.Text(page, "review.trigger"));
        Assert.Equal("null", McpHarness.Text(page, "review.openedBy"));
    }

    // A review an earlier build or an import wrote with the trigger, and no entry of the trigger: the page says only that a
    // tier answer named it.
    [Fact]
    public void AReviewWithNoTriggerEntrySaysOnlyThatATierAnswerNamedIt()
    {
        McpHarness h = McpHarness.Create();
        const string Seeded = "00000000-0000-4000-8000-000000000615";
        h.Store.Seed("review", "{\"businessApplication\":\"" + McpHarness.Expense + "\",\"reviewType\":\"architecture\",\"status\":\"review-due\",\"statusMeaning\":\"due\",\"trigger\":\"tier-answer-trigger\",\"dueOn\":\"2026-11-30\"}", id: Seeded);
        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_review", "{\"reviewId\":\"" + Seeded + "\"}"));
        Assert.Equal("Opened by the rules: a tier answer named this review.", McpHarness.Text(page, "review.openedBy.words"));
        Assert.Equal("null", McpHarness.Text(page, "review.openedBy.decisionId"));
        Assert.Empty(Js.Items(Js.Member(Js.Member(page, "review"), "openedBy"), "answers"));
    }

    // The builder proposes the expense app's tier decision through Claude Code, at the tier its answers compute, and
    // submits it. Nothing opens yet.
    private static void SubmittedTierDecision(McpHarness h, out string decision)
    {
        JsonTreeNode proposed = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_decision_proposal", "{\"decisionTypeKey\":\"tier\",\"subjectKind\":\"business-application\",\"subjectId\":\"" + McpHarness.Expense
            + "\",\"statement\":\"Raise the expense app to tier 3\",\"context\":\"The whole organization uses it now\",\"proposedOutcomeKey\":\"raise\",\"tierKey\":\"tier-3\",\"reason\":\"Wider reach\"}"));
        decision = McpHarness.Text(proposed, "recordId");
        JsonTreeNode submitted = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}"));
        Assert.Empty(Js.Strings(submitted, "openedReviewIds"));
        Assert.DoesNotContain(h.Store.Rows("review"), r => r.Text("trigger") == "tier-answer-trigger");
    }

    // Every pending request of the decision answered approve on the decision page, the platform admin's by the platform
    // admin and the security reviewer's by the architect (who holds that role here), until it settles: the last answer.
    private static JsonTreeNode ApproveAll(McpHarness h, string decision, McpServerCore web)
    {
        JsonTreeNode? last = null;
        for (int round = 0; round < 4 && h.Store.Get("decision", decision)!.Text("statusMeaning") == "proposed"; round++)
        {
            foreach (StoredRow record in h.Store.Query(RowQuery.For("approval-record").Where("decision", decision).Where("outcomeMeaning", "pending")).Where(r => !r.Flag("isConsultation")).OrderBy(r => r.Id, StringComparer.Ordinal).ToList())
            {
                string token = record.Text("requiredRole") == "security-reviewer" ? McpHarness.TokenArchitectWeb : McpHarness.TokenAdminWeb;
                last = h.Ok(token, "answer_approval", "{\"approvalRecordId\":\"" + record.Id + "\",\"answer\":\"approve\",\"reason\":\"The answers are checked.\"}", server: web);
            }
        }

        return last ?? throw new InvalidOperationException("The decision had no pending request.");
    }
}
