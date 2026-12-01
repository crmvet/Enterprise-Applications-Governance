using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Reads of history the engine never wrote: seeded or imported rows (a demo estate's history from before its install
// day). Such a decision has no configuration version stamp, and an AI draft a person took forward has no AI call on
// record. The reads say so, or read the row's own dates, and never put the version in force or an empty date in their
// place. Every name is fictional and every ID a patterned placeholder.
public sealed class SeededHistoryTests
{
    private const string UnstampedDataUse = "00000000-0000-4000-8000-0000000006e1";
    private const string StampedDataUse = "00000000-0000-4000-8000-0000000006e2";
    private const string UnstampedRetirement = "00000000-0000-4000-8000-0000000006e3";
    private const string StampedRetirement = "00000000-0000-4000-8000-0000000006e4";
    private const string DraftWithCreatedOn = "00000000-0000-4000-8000-0000000006e5";
    private const string DraftWithoutCreatedOn = "00000000-0000-4000-8000-0000000006e6";

    // Version 2 adds a retirement rule more specific than Balanced's retirement-approval, so a trace under version 2
    // names it and a trace under version 1 never does.
    private const string Version2Operations = "[{\"op\":\"upsert\",\"entity\":\"approval-rule\",\"key\":\"retirement-fixture-architect\",\"values\":{\"label\":\"Fixture: the architect approves a retirement\","
        + "\"decisionTypeKey\":\"retirement\",\"subjectKind\":\"business-application\",\"approverRoleKey\":\"architect\",\"approvalMode\":\"first-to-respond\"}}]";

    // An accepted data-use decision on the expense app's use of Expense claims, as a seed writes it: no engine write,
    // and a stamp only when one is given.
    internal static string SeedDataUseDecision(McpHarness h, string id, string recordNumber, long? stamp)
    {
        return h.Store.Seed("decision", "{\"recordNumber\":\"" + recordNumber + "\",\"decisionType\":\"data-use\",\"subjectKind\":\"data-use\",\"subjectDataUse\":\"" + DataWorld.ExpenseReadsClaims
            + "\",\"subjectApplication\":\"" + McpHarness.Expense + "\",\"statement\":\"The expense app may read expense claims in production.\",\"outcome\":\"allow\",\"status\":\"decision-accepted\",\"statusMeaning\":\"accepted\""
            + ",\"decidedOn\":\"2026-06-01T09:00:00Z\"" + (stamp.HasValue ? ",\"configurationSetVersion\":" + stamp.Value : string.Empty) + "}", id: id);
    }

    private static void SeedRetirement(McpHarness h, string id, string meaning, long? stamp)
    {
        h.Store.Seed("decision", "{\"decisionType\":\"retirement\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + McpHarness.Travel
            + "\",\"statement\":\"Retire the travel planner\",\"outcome\":\"complete\",\"status\":\"decision-" + meaning + "\",\"statusMeaning\":\"" + meaning + "\""
            + (meaning == "proposed" ? string.Empty : ",\"decidedOn\":\"2026-06-01T09:00:00Z\"") + (stamp.HasValue ? ",\"configurationSetVersion\":" + stamp.Value : string.Empty) + "}", id: id);
    }

    // get_decision and get_decision_log give the decision's own stamp: null for a decision the engine never stamped, in
    // both of get_decision's fields (the decision and its data view), and the stamp for one it did. The version in force
    // is never put in its place.
    [Fact]
    public void AnUnstampedDecisionReadsNoVersionOnBothDecisionReads()
    {
        McpHarness h = McpHarness.Create(withData: true);
        SeedDataUseDecision(h, UnstampedDataUse, "DEC-0901", stamp: null);
        SeedDataUseDecision(h, StampedDataUse, "DEC-0902", stamp: 1);

        JsonTreeNode unstamped = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_decision", "{\"decisionId\":\"" + UnstampedDataUse + "\"}"));
        Assert.Equal("null", McpHarness.Text(unstamped, "decision.configurationSetVersion"));
        Assert.Equal("data-use", McpHarness.Text(unstamped, "data.subjectKind"));
        Assert.Equal("null", McpHarness.Text(unstamped, "data.configurationSetVersion"));

        JsonTreeNode stamped = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_decision", "{\"decisionId\":\"" + StampedDataUse + "\"}"));
        Assert.Equal(1, Js.Number(Js.Member(stamped, "decision"), "configurationSetVersion"));
        Assert.Equal(1, Js.Number(Js.Member(stamped, "data"), "configurationSetVersion"));

        // Version 2 in force changes neither: a stamp is the decision's own, and an unstamped decision still has none.
        h.Store.SeedVersion(McpHarness.Compile(2, withData: true));
        JsonTreeNode later = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_decision", "{\"decisionId\":\"" + UnstampedDataUse + "\"}"));
        Assert.Equal("null", McpHarness.Text(later, "decision.configurationSetVersion"));
        Assert.Equal("null", McpHarness.Text(later, "data.configurationSetVersion"));
        Assert.Equal(1, Js.Number(Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_decision", "{\"decisionId\":\"" + StampedDataUse + "\"}")), "decision"), "configurationSetVersion"));

        var log = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_decision_log", "{}")), "items");
        Assert.Equal("null", McpHarness.Text(log.Single(i => Js.Text(i, "decisionId") == UnstampedDataUse), "configurationSetVersion"));
        Assert.Equal(1, Js.Number(log.Single(i => Js.Text(i, "decisionId") == StampedDataUse), "configurationSetVersion"));
    }

    // explain_rules takes the engine's rule (EngineRuntime.JudgedVersion): an unstamped accepted decision is traced under
    // version 1 while version 2 is in force, and its summary and configurationSetVersion name version 1. A decision stamped
    // 2 and an unstamped proposed one are traced under version 2, where the rule version 2 added wins.
    [Fact]
    public void ExplainRulesTracesAnUnstampedFinalDecisionUnderVersion1()
    {
        McpHarness h = McpHarness.Create();
        SeedRetirement(h, UnstampedRetirement, "accepted", stamp: null);
        SeedRetirement(h, StampedRetirement, "accepted", stamp: 2);
        h.Store.SeedVersion(McpHarness.Compile(2, Version2Operations));

        JsonTreeNode explained = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "explain_rules", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + UnstampedRetirement + "\",\"aspects\":[\"approvals\"]}"));
        Assert.Equal(1, Js.Number(explained, "configurationSetVersion"));
        Assert.EndsWith("under configuration version 1.", Js.Text(explained, "summary"));
        JsonTreeNode approvals = Js.Items(explained, "aspects").Single(a => Js.Text(a, "aspect") == "approvals");
        Assert.Equal("retirement-approval", McpHarness.Text(approvals, "winner.key"));
        Assert.DoesNotContain(Js.Items(approvals, "trace"), t => Js.Text(t, "key") == "retirement-fixture-architect");

        JsonTreeNode twin = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "explain_rules", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + StampedRetirement + "\",\"aspects\":[\"approvals\"]}"));
        Assert.Equal(2, Js.Number(twin, "configurationSetVersion"));
        Assert.EndsWith("under configuration version 2.", Js.Text(twin, "summary"));
        Assert.Equal("retirement-fixture-architect", McpHarness.Text(Js.Items(twin, "aspects").Single(a => Js.Text(a, "aspect") == "approvals"), "winner.key"));

        // The same rule the engine uses: version 1 for the unstamped final decision, the stamp for the stamped one.
        Assert.Equal(EngineRuntime.UnstampedFinalDecisionVersion, EngineRuntime.JudgedVersion(h.Store.Get("decision", UnstampedRetirement)!));
        Assert.Equal(2, EngineRuntime.JudgedVersion(h.Store.Get("decision", StampedRetirement)!));

        // A proposed decision without a stamp stays on the version in force, as the engine reads it.
        const string open = "00000000-0000-4000-8000-0000000006e7";
        SeedRetirement(h, open, "proposed", stamp: null);
        JsonTreeNode proposed = McpHarness.Data(h.Ok(McpHarness.TokenOwner, "explain_rules", "{\"subjectKind\":\"decision\",\"subjectId\":\"" + open + "\",\"aspects\":[\"approvals\"]}"));
        Assert.Equal(2, Js.Number(proposed, "configurationSetVersion"));
        Assert.Equal("retirement-fixture-architect", McpHarness.Text(Js.Items(proposed, "aspects").Single(a => Js.Text(a, "aspect") == "approvals"), "winner.key"));
    }

    // A seeded AI draft a person took forward has no AI call on record, and its last stamp is the person's. get_ai_activity
    // reads its drafted day as the AI work accepted measure does: its Created On, else its last engine check. Both land
    // in the same measure window, so the AI lead's list and the measure agree.
    [Fact]
    public void ASeededAiDraftReadsItsDateAsTheMeasureDoes()
    {
        McpHarness h = McpHarness.Create();
        SeedTakenForwardDraft(h, DraftWithCreatedOn, "Retire the travel planner", createdOn: "2026-09-01T10:00:00Z", engineCheckedOn: "2026-10-30T10:00:00Z");
        SeedTakenForwardDraft(h, DraftWithoutCreatedOn, "Retire the travel booking form", createdOn: null, engineCheckedOn: "2026-10-10T10:00:00Z");

        var items = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "get_ai_activity", "{}")), "items");
        JsonTreeNode withCreated = items.Single(i => Js.Text(i, "kind") == "draft" && McpHarness.Text(i, "record.recordId") == DraftWithCreatedOn);
        JsonTreeNode withoutCreated = items.Single(i => Js.Text(i, "kind") == "draft" && McpHarness.Text(i, "record.recordId") == DraftWithoutCreatedOn);
        Assert.Equal("2026-09-01T10:00:00Z", Js.Text(withCreated, "occurredOn"));
        Assert.Equal("2026-10-10T10:00:00Z", Js.Text(withoutCreated, "occurredOn"));
        foreach (JsonTreeNode draft in new[] { withCreated, withoutCreated })
        {
            Assert.Equal("decided", Js.Text(draft, "state"));
            Assert.Equal("person", McpHarness.Text(draft, "takenForward.actorKind"));
            Assert.Equal("false", McpHarness.Text(draft, "takenForward.fromHistory"));
            Assert.Equal(McpHarness.ClaudeCode, Js.Text(draft, "clientApp"));
        }

        // The measure's windows on the harness day (2026-11-22, 30 days each, index 5 newest): 2026-09-01 is in index 3,
        // 2026-10-10 in index 4, and the newest window, where the first draft's last engine check falls, holds none.
        JsonTreeNode measure = Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_measures", "{}")), "measures").Single(m => McpHarness.Text(m, "key") == "ai-work-accepted");
        var held = Js.Items(measure, "trend").Where(t => Js.Member(t, "value")!.Kind != JsonTreeKind.Null).Select(t => Js.Number(t, "index")).ToArray();
        Assert.Equal(new long?[] { 3, 4 }, held);
        Assert.Equal(3, Js.Number(Js.Member(measure, "baseline"), "index"));
    }

    // An accepted retirement an AI client drafted for the owner and the owner took forward, as a seed writes it: the AI
    // mark and the person's last stamp, no call history.
    private static void SeedTakenForwardDraft(McpHarness h, string id, string statement, string? createdOn, string engineCheckedOn)
    {
        h.Store.Seed("decision", "{\"decisionType\":\"retirement\",\"subjectKind\":\"business-application\",\"subjectApplication\":\"" + McpHarness.Travel + "\",\"statement\":\"" + statement
            + "\",\"outcome\":\"complete\",\"status\":\"decision-accepted\",\"statusMeaning\":\"accepted\",\"decider\":\"" + McpHarness.Owner + "\",\"decidedOn\":\"" + engineCheckedOn + "\""
            + ",\"isAiCreated\":true,\"draftedByClientApp\":\"" + McpHarness.ClaudeCode + "\",\"draftedForPrincipal\":\"" + McpHarness.Owner + "\",\"createdByPrincipal\":\"" + McpHarness.Owner + "\""
            + ",\"performedByActorKind\":\"person\",\"performedByPrincipal\":\"" + McpHarness.Owner + "\",\"engineCheckedOn\":\"" + engineCheckedOn + "\""
            + (createdOn == null ? string.Empty : ",\"createdOn\":\"" + createdOn + "\"") + ",\"configurationSetVersion\":1}", id: id);
    }
}
