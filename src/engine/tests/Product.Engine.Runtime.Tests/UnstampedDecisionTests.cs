using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// A decision without a configuration version stamp (document 25, section 5.5). The engine stamps every decision it
// creates, so an unstamped decision is seeded or imported history, such as the demo estate's decisions from before its
// install day. A final one (accepted, rejected, superseded or withdrawn) is judged under version 1, the earliest rules the
// store knows, never the version in force: a later version that tightens the rules then still finds the data uses it
// allowed under looser rules, as it finds the same decision stamped 1. A proposed decision without a stamp stays on the
// version in force, as before.
public sealed class UnstampedDecisionTests
{
    // Field operations is internal and Parts catalog inherits it, so a use of Parts catalog that reaches AI needs a
    // decision (Balanced: internal data to AI is a decision).
    private const string Tree = "["
        + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"field-operations\",\"values\":{\"label\":\"Field operations\",\"levelKey\":\"domain\",\"classificationKey\":\"internal\"}},"
        + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"parts-catalog\",\"values\":{\"label\":\"Parts catalog\",\"parentKey\":\"field-operations\",\"levelKey\":\"subdomain\"}}"
        + "]";

    // Version 2 tightens Parts catalog to confidential, a higher rank than the internal it was allowed under.
    private const string TighterTree = "["
        + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"field-operations\",\"values\":{\"label\":\"Field operations\",\"levelKey\":\"domain\",\"classificationKey\":\"internal\"}},"
        + "{\"op\":\"upsert\",\"entity\":\"data-domain\",\"key\":\"parts-catalog\",\"values\":{\"label\":\"Parts catalog\",\"parentKey\":\"field-operations\",\"levelKey\":\"subdomain\",\"classificationKey\":\"confidential\"}}"
        + "]";

    private static string Use(Harness h)
    {
        return h.Store.Seed("data-use", "{\"businessApplication\":\"" + h.ApplicationId + "\",\"dataDomain\":\"parts-catalog\",\"access\":\"read\",\"purpose\":\"Fixture purpose.\",\"reachesAi\":true"
            + ",\"isDeidentified\":false,\"status\":\"data-use-registered\",\"statusMeaning\":\"registered\",\"startOn\":\"2026-01-05\"}");
    }

    // A data-use decision as a seed writes it: no engine write, and a stamp only when one is given.
    private static string SeedDecision(Harness h, string useId, string meaning, long? stamp)
    {
        return h.Store.Seed("decision", "{\"decisionType\":\"data-use\",\"subjectKind\":\"data-use\",\"subjectDataUse\":\"" + useId + "\",\"subjectApplication\":\"" + h.ApplicationId
            + "\",\"statement\":\"The application may send the parts catalog to its model.\",\"outcome\":\"allow\",\"status\":\"decision-" + meaning + "\",\"statusMeaning\":\"" + meaning + "\""
            + (meaning == "proposed" ? string.Empty : ",\"decidedOn\":\"2026-06-01T09:00:00Z\"")
            + (stamp.HasValue ? ",\"configurationSetVersion\":" + stamp.Value : string.Empty) + "}");
    }

    private static long Op02Version(RuntimeOutcome outcome)
    {
        JsonTreeNode? version = RuntimeJsonTestHelpers.Member(outcome.Results["OP-02"], "configurationVersion");
        return version != null && version.TryGetInt64(out long number) ? number : -1;
    }

    // The 13 seeded data-use decisions of the demo estate are of this kind: accepted before the install, with no stamp.
    // Once a version 2 tightens the domain, the use reads as needing a new decision, exactly as the same decision stamped
    // with version 1 does. Under the version in force it would read as allowed, and never be flagged.
    [Fact]
    public void AnUnstampedAcceptedDataUseIsJudgedUnderVersion1()
    {
        Harness h = Harness.Create(Tree);
        string unstampedUse = Use(h);
        string stampedUse = Use(h);
        string unstamped = SeedDecision(h, unstampedUse, "accepted", stamp: null);
        SeedDecision(h, stampedUse, "accepted", stamp: 1);

        Assert.Equal("allowed", Harness.Ok(h.Runtime.EvaluateDataUse(Harness.PersonOne, unstampedUse)).Outcome);
        Assert.Equal("allowed", Harness.Ok(h.Runtime.EvaluateDataUse(Harness.PersonOne, stampedUse)).Outcome);

        h.Store.SeedVersion(Harness.Compile(2, TighterTree));

        RuntimeOutcome unstampedState = Harness.Ok(h.Runtime.EvaluateDataUse(Harness.PersonOne, unstampedUse));
        RuntimeOutcome stampedState = Harness.Ok(h.Runtime.EvaluateDataUse(Harness.PersonOne, stampedUse));
        Assert.Equal(2, unstampedState.ConfigurationVersion);
        Assert.Equal("re-decide", stampedState.Outcome);
        Assert.Equal("re-decide", unstampedState.Outcome);

        // Its approvals are the ones version 1 asked for, as its page shows them.
        Assert.Equal(1, Op02Version(Harness.Ok(h.Runtime.GetRequiredApprovals(Harness.PersonOne, unstamped))));
        Assert.Null(h.Row("decision", unstamped).Number("configurationSetVersion"));
    }

    // Today's behavior, pinned: a proposed decision without a stamp is read under the version in force.
    [Fact]
    public void AnUnstampedOpenDecisionStaysOnTheVersionInForce()
    {
        Harness h = Harness.Create(Tree);
        string open = SeedDecision(h, Use(h), "proposed", stamp: null);
        Assert.Equal(1, Op02Version(Harness.Ok(h.Runtime.GetRequiredApprovals(Harness.PersonOne, open))));

        h.Store.SeedVersion(Harness.Compile(2, TighterTree));

        Assert.Equal(2, Op02Version(Harness.Ok(h.Runtime.GetRequiredApprovals(Harness.PersonOne, open))));
    }

    // The rule covers every final status meaning, and nothing else: a stamp always wins, a final decision without one is
    // judged under version 1, and a proposed decision or a row without a known status meaning has no version of its own
    // (null: the version in force).
    [Fact]
    public void EveryFinalStatusWithoutAStampIsJudgedUnderVersion1()
    {
        foreach (string meaning in new[] { "accepted", "rejected", "superseded", "withdrawn" })
        {
            Assert.Equal(EngineRuntime.UnstampedFinalDecisionVersion, EngineRuntime.JudgedVersion(Decision("{\"statusMeaning\":\"" + meaning + "\"}")));
            Assert.Equal(3, EngineRuntime.JudgedVersion(Decision("{\"statusMeaning\":\"" + meaning + "\",\"configurationSetVersion\":3}")));
        }

        Assert.Equal(1, EngineRuntime.UnstampedFinalDecisionVersion);
        Assert.Null(EngineRuntime.JudgedVersion(Decision("{\"statusMeaning\":\"proposed\"}")));
        Assert.Equal(2, EngineRuntime.JudgedVersion(Decision("{\"statusMeaning\":\"proposed\",\"configurationSetVersion\":2}")));
        Assert.Null(EngineRuntime.JudgedVersion(Decision("{}")));
        Assert.Null(EngineRuntime.JudgedVersion(Decision("{\"statusMeaning\":\"archived\"}")));
    }

    private static StoredRow Decision(string columnsJson)
    {
        return new StoredRow("decision", "fixture-decision-1", null, CanonicalJson.Parse(columnsJson));
    }
}
