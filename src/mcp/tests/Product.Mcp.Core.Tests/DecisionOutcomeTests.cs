using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// What an accepted decision leaves in the store, for the outcomes no other test plays through the tools: a decision that
// supersedes an earlier one (document 22, section 8.1), the intake outcomes besides accept (Balanced: park, redirect to
// reuse and decline), and who decided a portfolio decision and when.
public sealed class DecisionOutcomeTests
{
    // A later decision, once a person accepts it, names the earlier one as superseded. Both are kept: the earlier keeps
    // its outcome, its decider and its day, and reads Superseded By. Until then nothing about the earlier one changes.
    [Fact]
    public void AnAcceptedDecisionMarksTheOneItSupersedesAndBothAreKept()
    {
        McpHarness h = McpHarness.Create();
        string earlier = Propose(h, "portfolio", "keep", "Keep the expense app for another year");
        Approve(h, earlier);
        StoredRow before = h.Store.Get("decision", earlier)!;
        Assert.Equal("accepted", before.Text("statusMeaning"));

        string later = Propose(h, "portfolio", "replace", "Replace the expense app with the ledger's own module", earlier);
        Assert.Equal("null", McpHarness.Text(Read(h, earlier), "decision.supersededBy"));
        Approve(h, later);

        JsonTreeNode earlierRead = Read(h, earlier);
        Assert.Equal(later, McpHarness.Text(earlierRead, "decision.supersededBy"));
        Assert.Equal("accepted", McpHarness.Text(earlierRead, "decision.status.meaning"));
        Assert.Equal("keep", McpHarness.Text(earlierRead, "decision.outcome.key"));
        JsonTreeNode laterRead = Read(h, later);
        Assert.Equal(earlier, McpHarness.Text(laterRead, "decision.supersedes"));
        Assert.Equal("accepted", McpHarness.Text(laterRead, "decision.status.meaning"));
        StoredRow after = h.Store.Get("decision", earlier)!;
        Assert.Equal(before.Text("decidedOn"), after.Text("decidedOn"));
        Assert.Equal(before.Text("decider"), after.Text("decider"));
        Assert.Equal(before.Text("statement"), after.Text("statement"));
    }

    // A portfolio decision reads back the person who decided it and the day, from the answer a person gave.
    [Fact]
    public void APortfolioDecisionReadsBackWhoDecidedItAndWhen()
    {
        McpHarness h = McpHarness.Create();
        string decision = Propose(h, "portfolio", "invest", "Invest in the expense app");
        Assert.Equal("null", McpHarness.Text(Read(h, decision), "decision.decidedOn"));
        Approve(h, decision);
        JsonTreeNode read = Read(h, decision);
        Assert.Equal("invest", McpHarness.Text(read, "decision.outcome.key"));
        Assert.Equal(McpHarness.Owner, McpHarness.Text(read, "decision.decider.objectId"));
        Assert.StartsWith("2026-11-22", McpHarness.Text(read, "decision.decidedOn"));
    }

    // The platform admin decides a submitted request another way: the triage decision with that outcome, once accepted,
    // is the request's Triage Decision, and the request ends (redirect completes it, decline rejects it) or stays open
    // (park). It needs no business owner and no tier first: the Accept gate holds only an acceptance. A person answers it
    // even at the lowest tier, where the engine accepts a request with no card. No application is registered from it, and
    // once the request is over its own accept card waits on nobody.
    [Theory]
    [InlineData("park", "submitted")]
    [InlineData("redirect", "completed")]
    [InlineData("decline", "rejected")]
    public void AnIntakeIsParkedRedirectedOrDeclinedByAPerson(string outcome, string meaning)
    {
        McpHarness h = McpHarness.Create();
        string intake = Scenarios.SubmittedIntake(h, linked: false);
        string accept = h.Store.Get("intake-request", intake)!.Text("triageDecision")!;
        Assert.Equal("false", McpHarness.Text(Read(h, accept), "gate.ready"));
        int applications = h.Store.Query(RowQuery.For("business-application")).Count;
        JsonTreeNode proposed = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "save_decision_proposal", "{\"decisionTypeKey\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake
            + "\",\"statement\":\"The travel planner already does this\",\"context\":\"Triage of the week\",\"proposedOutcomeKey\":\"" + outcome + "\",\"reason\":\"An application in the register covers it\"}"));
        string decision = McpHarness.Text(proposed, "recordId");
        h.Ok(McpHarness.TokenAdmin, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}");
        Assert.Equal("submitted", h.Store.Get("intake-request", intake)!.Text("statusMeaning"));
        Assert.Equal("proposed", h.Store.Get("decision", decision)!.Text("statusMeaning"));
        Assert.Equal("null", McpHarness.Text(Read(h, decision), "gate"));
        Approve(h, decision);

        JsonTreeNode read = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_intake_request", "{\"intakeRequestId\":\"" + intake + "\"}"));
        Assert.Equal(meaning, McpHarness.Text(read, "intake.status.meaning"));
        Assert.Equal(decision, McpHarness.Text(read, "intake.triageDecision.decisionId"));
        Assert.Equal(applications, h.Store.Query(RowQuery.For("business-application")).Count);
        Assert.Equal(outcome == "park" ? "proposed" : "withdrawn", h.Store.Get("decision", accept)!.Text("statusMeaning"));
        Assert.Equal(outcome == "park", h.Store.Query(RowQuery.For("approval-record").Where("decision", accept)).Any(r => r.Text("outcomeMeaning") == "pending"));
    }

    // The requester is told how the request was decided; a person who settles their own request is not told of it.
    [Fact]
    public void TheRequesterIsToldOnceAndNobodyIsToldOfTheirOwnAnswer()
    {
        McpHarness h = McpHarness.Create();
        string intake = Scenarios.SubmittedIntake(h, linked: false);
        string decision = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "save_decision_proposal", "{\"decisionTypeKey\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectId\":\"" + intake
            + "\",\"statement\":\"Decline it\",\"context\":\"Triage\",\"proposedOutcomeKey\":\"decline\",\"reason\":\"Fixture\"}")), "recordId");
        h.Ok(McpHarness.TokenAdmin, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}");
        Assert.Empty(h.Store.Query(RowQuery.For("audit-entry").Where("operation", "outcome-notice-sent")));
        Approve(h, decision);
        StoredRow told = Assert.Single(h.Store.Query(RowQuery.For("audit-entry").Where("operation", "outcome-notice-sent")));
        JsonTreeNode notice = told.Column("changedValuesJson")!;
        Assert.Equal("decided", Js.Text(notice, "notice"));
        Assert.Equal(new[] { McpHarness.Owner }, Js.Strings(Js.Member(notice, "to"), "principalIds"));
        JsonTreeNode admin = McpHarness.Data(h.Ok(McpHarness.TokenAdminWeb, "get_admin_status", "{}", server: h.PersonServer()));
        Assert.Equal("1", McpHarness.Text(admin, "notices.outcomes"));

        // The owner rejects a change of their own: it goes back to them, and no notice says what they just did.
        McpHarness own = McpHarness.Create();
        string change = Scenarios.Change(own);
        own.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}");
        StoredRow card = own.Store.Query(RowQuery.For("approval-record").Where("outcomeMeaning", "pending")).Single(r => !r.Flag("isConsultation"));
        own.Ok(McpHarness.TokenOwnerWeb, "answer_approval", "{\"approvalRecordId\":\"" + card.Id + "\",\"answer\":\"reject\",\"reason\":\"Not yet\"}", server: own.PersonServer());
        Assert.Equal("draft", own.Store.Get("change-request", change)!.Text("statusMeaning"));
        Assert.Empty(own.Store.Query(RowQuery.For("audit-entry").Where("operation", "outcome-notice-sent")));
    }

    // A no go is accepted while the Go-live gate still misses something, which is when people say it; a go stays proposed.
    [Fact]
    public void ANoGoNeverWaitsForTheGateAndAGoDoes()
    {
        McpHarness h = McpHarness.Create();
        string go = Propose(h, "go-live", "go", "Put the expense app live");
        Assert.Equal("false", McpHarness.Text(Read(h, go), "gate.ready"));
        Answer(h, go);
        Assert.Equal("proposed", h.Store.Get("decision", go)!.Text("statusMeaning"));

        string noGo = Propose(h, "go-live", "no-go", "Not this month: the acceptance test is open");
        Approve(h, noGo);
        Assert.Equal(McpHarness.Owner, McpHarness.Text(Read(h, noGo), "decision.decider.objectId"));
        Assert.Equal("proposed", h.Store.Get("decision", go)!.Text("statusMeaning"));
    }

    // The Go-live gate waits for an acceptance after testing: one whose outcome is reject does not meet it, one that
    // accepts does, and one a later decision superseded no longer does.
    [Fact]
    public void AGateRequirementCountsOnlyADecisionThatLetsTheApplicationThrough()
    {
        McpHarness h = McpHarness.Create();
        string go = Propose(h, "go-live", "go", "Put the expense app live");
        bool Met() => !Js.Items(Js.Member(Read(h, go), "gate"), "unmet").Any(r => McpHarness.Text(r, "requirementKey") == "go-live-acceptance");
        void Seed(string id, string outcome, string more = "") => h.Store.Seed("decision", "{\"decisionType\":\"acceptance\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + McpHarness.Expense
            + "\",\"statement\":\"The owner's test\",\"outcome\":\"" + outcome + "\",\"status\":\"decision-accepted\",\"statusMeaning\":\"accepted\"" + more + "}", id: id);
        Assert.False(Met());
        Seed("00000000-0000-4000-8000-000000000921", "reject");
        Assert.False(Met());
        Seed("00000000-0000-4000-8000-000000000922", "accept", ",\"supersededBy\":\"00000000-0000-4000-8000-000000000921\"");
        Assert.False(Met());
        Seed("00000000-0000-4000-8000-000000000923", "accept");
        Assert.True(Met());
    }

    // Balanced flags a production change whose only approver also deployed it. A pipeline's report names the person who
    // deployed, so the rule sees that person and not only the pipeline that sent it.
    [Theory]
    [InlineData(McpHarness.Owner, true)]
    [InlineData(McpHarness.Deputy, false)]
    public void TheDeployerAPipelineNamesCountsForTheSeparationRule(string deployer, bool flagged)
    {
        McpHarness h = McpHarness.Create();
        string change = Scenarios.Change(h);
        string decision = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}")), "decisionId");
        var report = new Product.Engine.Runtime.DeploymentReport("run-2001", McpHarness.Expense, "Expense solution", "1.0.0", new DateTime(2026, 11, 22, 8, 30, 0, DateTimeKind.Utc))
        {
            TargetId = McpHarness.Production,
            ChangeRequestId = change,
            DeployedBy = deployer,
        };
        Assert.True(h.Runtime.RecordDeployment(Product.Engine.Runtime.Callers.CallerIdentity.Workload(McpHarness.Pipeline, clientApp: "Fixture release pipeline"), report).Succeeded);
        StoredRow record = h.Store.Query(RowQuery.For("approval-record").Where("decision", decision).Where("outcomeMeaning", "pending")).Single(r => !r.Flag("isConsultation"));
        JsonTreeNode answered = h.Ok(McpHarness.TokenOwnerWeb, "answer_approval", "{\"approvalRecordId\":\"" + record.Id + "\",\"answer\":\"approve\"}", server: h.PersonServer());
        Assert.Equal("accepted", h.Store.Get("decision", decision)!.Text("statusMeaning"));
        Assert.Equal(flagged, Js.Write(answered).Contains("approval.separation-flagged", StringComparison.Ordinal));
    }

    private static string Propose(McpHarness h, string type, string outcome, string statement, string? supersedes = null)
    {
        string decision = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "save_decision_proposal", "{\"decisionTypeKey\":\"" + type + "\",\"subjectKind\":\"business-application\",\"subjectId\":\"" + McpHarness.Expense
            + "\",\"statement\":\"" + statement + "\",\"context\":\"The yearly portfolio review\",\"proposedOutcomeKey\":\"" + outcome + "\",\"reason\":\"Fixture\""
            + (supersedes == null ? string.Empty : ",\"supersedesDecisionId\":\"" + supersedes + "\"") + "}")), "recordId");
        h.Ok(McpHarness.TokenOwner, "submit_record", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + decision + "\"}");
        return decision;
    }

    // Every counting request still waiting on the decision is approved by a person who may answer it, on the decision
    // page. An AI client is never served the tool.
    private static void Approve(McpHarness h, string decision)
    {
        Answer(h, decision);
        Assert.Equal("accepted", h.Store.Get("decision", decision)!.Text("statusMeaning"));
    }

    private static void Answer(McpHarness h, string decision)
    {
        foreach (StoredRow record in h.Store.Query(RowQuery.For("approval-record").Where("decision", decision).Where("outcomeMeaning", "pending")).Where(r => !r.Flag("isConsultation")))
        {
            string token = h.Store.Get("decision", decision)!.Text("decisionType") == "intake" ? McpHarness.TokenAdminWeb : McpHarness.TokenOwnerWeb;
            h.Ok(token, "answer_approval", "{\"approvalRecordId\":\"" + record.Id + "\",\"answer\":\"approve\"}", server: h.PersonServer());
        }
    }

    private static JsonTreeNode Read(McpHarness h, string decision)
    {
        return McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_decision", "{\"decisionId\":\"" + decision + "\"}"));
    }
}
