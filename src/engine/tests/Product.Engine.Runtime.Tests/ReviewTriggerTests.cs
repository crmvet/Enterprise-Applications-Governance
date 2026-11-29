using System.Collections.Generic;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// The configured review trigger (document 23, P04 step 1; document 25, B25-26): when a decision that fixes an
// application's tier answers is accepted (a tier decision about a registered application, or an accepted intake that
// registers one), the engine opens one review of each type its counted answers name (C10 Triggers Json), in the same
// transaction, as engine-nested writes of the open-review effect. Trigger tier answer trigger, due the person's day plus
// review-request-due-days, one review-triggered Audit Entry each. A due review of the type is reused. Answers alone, on a
// draft, open nothing.
public sealed class ReviewTriggerTests
{
    // Every applicable question answered at tier 1, but for the answers given.
    private static string Answers(params (string Question, string Answer)[] raised)
    {
        var answers = new Dictionary<string, string>
        {
            { "data-change", "reads-only" },
            { "failure-impact", "little" },
            { "reach", "small-team" },
            { "sensitivity", "none" },
        };
        foreach ((string question, string answer) in raised)
        {
            answers[question] = answer;
        }

        return "[" + string.Join(",", answers.OrderBy(a => a.Key).Select(a => "{\"questionKey\":\"" + a.Key + "\",\"answerKey\":\"" + a.Value + "\"}")) + "]";
    }

    [Fact]
    public void ATierDecisionWithARestrictedDataAnswerOpensTheArchitectureReview()
    {
        Harness h = Harness.Create();
        string decision = TierDecision(h, h.ApplicationId, Answers(("sensitivity", "restricted")));

        ApproveAll(h, decision);

        Assert.Equal("accepted", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        StoredRow review = Assert.Single(Triggered(h, h.ApplicationId));
        Assert.Equal("architecture", Harness.Text(review, "reviewType"));
        Assert.Equal("due", Harness.Text(review, "statusMeaning"));
        Assert.Equal("tier-answer-trigger", Harness.Text(review, "trigger"));
        Assert.Equal("2026-12-06", Harness.Text(review, "dueOn"));
        Assert.Equal("Opened by the rules: Sensitive data: Restricted.", Harness.Text(review, "description"));
        Assert.Equal("engine", Harness.Text(review, "performedByActorKind"));
        Assert.StartsWith("REV-", Harness.Text(review, "recordNumber"));

        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "review-triggered");
        Assert.Equal(review.Id, Harness.Text(audit, "rowId"));
        JsonTreeNode? values = audit.Column("changedValuesJson");
        Assert.Equal(decision, RuntimeJsonTestHelpers.Text(values, "basisDecision"));
        Assert.Equal("architecture", RuntimeJsonTestHelpers.Text(values, "reviewType"));
        Assert.Equal(new[] { "sensitivity/restricted" }, RuntimeJsonTestHelpers.Strings(values, "answers"));
        Assert.False(RuntimeJsonTestHelpers.Flag(values, "foundOpen"));
    }

    [Fact]
    public void AnAcceptedIntakeOpensTheReviewsItsAnswersTrigger()
    {
        Harness h = Harness.Create("[{\"op\":\"retire\",\"entity\":\"gate-requirement\",\"key\":\"accept-business-owner\"}]");
        RuntimeOutcome intake = Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request",
            "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture visit planner\",\"need\":\"Plan store visits\",\"proposedKind\":\"power-platform-app\",\"status\":\"intake-submitted\"}")));
        Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("tier-assessment",
            "{\"intakeRequest\":\"" + intake.RowId + "\",\"answersJson\":" + Answers(("data-change", "own-identity")) + ",\"assessedBy\":\"" + Harness.Person1 + "\"}")));
        string decision = Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("decision",
            "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake.RowId + "\",\"statement\":\"Accept the visit planner intake\",\"status\":\"decision-proposed\"}"))).RowId!;
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Update("decision", decision, "{\"outcome\":\"accept\"}")));
        Assert.Empty(h.Store.Rows("review"));

        ApproveAll(h, decision);

        Assert.Equal("accepted", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        string app = Harness.Text(h.Row("intake-request", intake.RowId!), "businessApplication");
        StoredRow review = Assert.Single(Triggered(h, app));
        Assert.Equal("architecture", Harness.Text(review, "reviewType"));
        Assert.Equal("Opened by the rules: Data change: Own identity.", Harness.Text(review, "description"));
        Assert.Equal("registered", Harness.Text(h.Row("business-application", app), "statusMeaning"));
    }

    [Fact]
    public void AnAgentAnswerOpensTheSecurityAndArchitectureReviews()
    {
        Harness h = Harness.Create();
        string agent = h.Store.Seed("business-application", "{\"recordNumber\":\"APP-0003\",\"purpose\":\"Fixture triage agent\",\"applicationKind\":\"agent\",\"portfolio\":\"" + h.PortfolioId + "\","
            + "\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-1\",\"lifecycleStage\":\"operate\",\"configurationSetVersion\":1}");
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + agent + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Harness.Person1 + "\",\"isDeputy\":false,\"startOn\":\"2026-01-05\"}");
        string answers = Answers(("agent-autonomy", "executes"));
        string decision = TierDecision(h, agent, answers);

        ApproveAll(h, decision);

        StoredRow[] reviews = Triggered(h, agent).OrderBy(r => Harness.Text(r, "reviewType")).ToArray();
        Assert.Equal(new[] { "architecture", "security-review" }, reviews.Select(r => Harness.Text(r, "reviewType")).ToArray());
        Assert.All(reviews, r => Assert.Equal("Opened by the rules: Agent autonomy: Executes.", Harness.Text(r, "description")));
        Assert.Equal(2, h.Store.Rows("audit-entry").Count(a => Harness.Text(a, "operation") == "review-triggered"));
    }

    [Fact]
    public void AnswersOnADraftOpenNothing()
    {
        Harness h = Harness.Create();
        Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("tier-assessment",
            "{\"businessApplication\":\"" + h.ApplicationId + "\",\"answersJson\":" + Answers(("sensitivity", "restricted"), ("reach", "organization")) + ",\"assessedBy\":\"" + Harness.Person1 + "\"}")));
        RuntimeOutcome intake = Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request",
            "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture draft request\",\"need\":\"A need\",\"proposedKind\":\"power-platform-app\",\"status\":\"intake-draft\"}")));
        Harness.Ok(h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("tier-assessment",
            "{\"intakeRequest\":\"" + intake.RowId + "\",\"answersJson\":" + Answers(("data-change", "own-identity")) + ",\"assessedBy\":\"" + Harness.Person1 + "\"}")));

        Assert.Empty(h.Store.Rows("review"));
        Assert.DoesNotContain(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "review-triggered");
    }

    [Fact]
    public void ADueReviewIsReusedAndNothingNewIsWritten()
    {
        Harness h = Harness.Create();
        string due = h.Store.Seed("review", "{\"recordNumber\":\"REV-0001\",\"businessApplication\":\"" + h.ApplicationId + "\",\"reviewType\":\"architecture\",\"status\":\"review-due\",\"statusMeaning\":\"due\","
            + "\"trigger\":\"request\",\"dueOn\":\"2026-12-01\",\"configurationSetVersion\":1}");
        string decision = TierDecision(h, h.ApplicationId, Answers(("data-change", "own-identity"), ("reach", "organization")));

        ApproveAll(h, decision);

        Assert.Equal("accepted", Harness.Text(h.Row("decision", decision), "statusMeaning"));
        Assert.Equal(due, Assert.Single(h.Store.Rows("review")).Id);
        StoredRow audit = Assert.Single(h.Store.Rows("audit-entry"), a => Harness.Text(a, "operation") == "review-triggered");
        Assert.Equal(due, Harness.Text(audit, "rowId"));
        Assert.True(RuntimeJsonTestHelpers.Flag(audit.Column("changedValuesJson"), "foundOpen"));
        Assert.Equal(new[] { "data-change/own-identity", "reach/organization" }, RuntimeJsonTestHelpers.Strings(audit.Column("changedValuesJson"), "answers"));
    }

    // The person's day, when the web app sends it, sets the due date (UsePersonDay): the day before the UTC day counts.
    [Fact]
    public void ThePersonsDayGivesTheDueDate()
    {
        Harness h = Harness.Create();
        string decision = TierDecision(h, h.ApplicationId, Answers(("sensitivity", "restricted")));
        string[] records = Pending(h, decision);
        string last = records.Last();
        foreach (string record in records.Take(records.Length - 1))
        {
            Harness.Ok(h.Answer(record, "approval-approved", Responder(h, record), typedReason: "The answers are checked."));
        }

        // The last answer through a composed call that carries the person's day, as the web app's entry passes it on.
        Harness.Ok(h.Runtime.Compose(Harness.ApprovalRunner, new ComposeRequest("answer_approval"), call =>
        {
            call.UsePersonDay("2026-11-21");
            call.Write(WriteCommand.Update("approval-record", last, "{\"outcome\":\"approval-approved\",\"approver\":\"" + Responder(h, last) + "\",\"approverActorKind\":\"person\",\"approverPrincipalKind\":\"user\","
                + "\"respondedOn\":\"2026-11-22T09:00:00Z\",\"approverHoldsRequiredRole\":true,\"channel\":\"teams\",\"typedReason\":\"The answers are checked.\"}"));
            Assert.Single(call.OpenedReviewIds);
            return null;
        }));

        Assert.Equal("2026-12-05", Harness.Text(Assert.Single(Triggered(h, h.ApplicationId)), "dueOn"));
    }

    // ---- Helpers ----

    private static string TierDecision(Harness h, string app, string answers)
    {
        Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("tier-assessment",
            "{\"businessApplication\":\"" + app + "\",\"answersJson\":" + answers + ",\"assessedBy\":\"" + Harness.Person1 + "\"}")));
        return Harness.Ok(h.Runtime.Write(Harness.PersonOne, WriteCommand.Create("decision",
            "{\"decisionType\":\"tier\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + app + "\",\"statement\":\"Confirm the tier the answers compute\",\"outcome\":\"confirm\",\"status\":\"decision-proposed\"}"))).RowId!;
    }

    // Requests the decision's approvals and answers every counting request approved, each by its own person, until the
    // decision settles.
    private static void ApproveAll(Harness h, string decision)
    {
        Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonOne, decision));
        for (int round = 0; round < 6 && Harness.Text(h.Row("decision", decision), "statusMeaning") == "proposed"; round++)
        {
            foreach (string record in Pending(h, decision))
            {
                Harness.Ok(h.Answer(record, "approval-approved", Responder(h, record), typedReason: "The answers are checked."));
            }
        }

    }

    private static string[] Pending(Harness h, string decision)
    {
        if (!h.Store.Rows("approval-record").Any(r => Harness.Text(r, "decision") == decision))
        {
            Harness.Ok(h.Runtime.RequestApprovals(Harness.PersonOne, decision));
        }

        return h.Store.Rows("approval-record")
            .Where(r => Harness.Text(r, "decision") == decision && Harness.Text(r, "outcomeMeaning") == "pending" && !r.Flag("isConsultation"))
            .OrderBy(r => r.Id)
            .Select(r => r.Id)
            .ToArray();
    }

    // A person who may answer the request: the one it asks by name, else person 2 for a role (the platform admin) and
    // person 3 for any other, so no person counts twice and nobody approves their own proposal.
    private static string Responder(Harness h, string record)
    {
        StoredRow row = h.Row("approval-record", record);
        if (row.Text("askedPrincipal") is string asked)
        {
            return asked;
        }

        return Harness.Text(row, "requiredRole") == "platform-admin" ? Harness.Person2 : Harness.Person3;
    }

    private static StoredRow[] Triggered(Harness h, string app)
    {
        return h.Store.Rows("review").Where(r => Harness.Text(r, "businessApplication") == app && Harness.Text(r, "trigger") == "tier-answer-trigger").ToArray();
    }
}
