using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Snapshots;
using Xunit;

namespace Product.Engine.Configuration.Tests;

// Wave 5 (document 25, B25-26): the rules linked change mode and the configured review trigger share between the runtime
// and the write guard. Linked change mode: the mode a change takes from its portfolio path (28 Q2), the roles allowed to
// attest (the accountable letter in scope and the change manager, 28 Q22), and how a stored Evidence Link reads as an
// OP-14 fact. The trigger: which review types the counted tier answers name, over every shipped selection.
public sealed class LinkedChangeAndTriggerTests
{
    private const string Parent = "00000000-0000-4000-8000-00000000a001";
    private const string Child = "00000000-0000-4000-8000-00000000a002";
    private const string Other = "00000000-0000-4000-8000-00000000a003";

    // The most specific change-management-mode row on the portfolio path wins (28 Q2): a row for the application's own
    // portfolio beats one for a portfolio above it, which beats the setting without a portfolio. A portfolio with no row
    // on its path keeps the install's mode.
    [Fact]
    public void TheMostSpecificModeRowOnThePortfolioPathWins()
    {
        string operations = "["
            + Narrowing("change-management-mode-parent", Parent, "linked") + ","
            + Narrowing("change-management-mode-child", Child, "built-in") + "]";
        ConfigurationSnapshot snapshot = OperationTestData.Snapshot("balanced", operations).Snapshot;

        Assert.Equal(ChangeManagementMode.BuiltIn, LinkedChanges.ModeFor(snapshot, new[] { Child, Parent }));
        Assert.Equal(ChangeManagementMode.Linked, LinkedChanges.ModeFor(snapshot, new[] { Other, Parent }));
        Assert.Equal(ChangeManagementMode.Linked, LinkedChanges.ModeFor(snapshot, new[] { Parent.ToUpperInvariant() }));
        Assert.Equal(ChangeManagementMode.BuiltIn, LinkedChanges.ModeFor(snapshot, new[] { Other }));
        Assert.Equal(ChangeManagementMode.BuiltIn, LinkedChanges.ModeFor(snapshot, Array.Empty<string>()));

        // The linked overlay sets the install's mode; a built-in row for one portfolio keeps that portfolio built in.
        ConfigurationSnapshot linked = OperationTestData.Snapshot("balanced", "[" + Narrowing("change-management-mode-child", Child, "built-in") + "]", "linked-change-management").Snapshot;
        Assert.Equal(ChangeManagementMode.Linked, LinkedChanges.ModeFor(linked, new[] { Other }));
        Assert.Equal(ChangeManagementMode.BuiltIn, LinkedChanges.ModeFor(linked, new[] { Child, Parent }));
    }

    // The attesters of a linked change in Balanced: the accountable letter for change authorization in the change's scope
    // (the business owner for a tier 1 or 2 normal change, the change manager for tier 3 and emergencies) and the change
    // manager, who attests where no change tool step reports (28 Q22). Every key is an active role or owner role, so OP-14
    // takes them.
    [Theory]
    [InlineData("tier-1", "normal", "business-owner,change-manager")]
    [InlineData("tier-2", "normal", "business-owner,change-manager")]
    [InlineData("tier-3", "normal", "change-manager")]
    [InlineData("tier-1", "emergency", "change-manager")]
    public void TheAttestersAreTheAccountableHolderAndTheChangeManager(string tier, string changeType, string expected)
    {
        foreach (string[] overlays in new[] { Array.Empty<string>(), new[] { "linked-change-management" } })
        {
            ConfigurationSnapshot snapshot = OperationTestData.Snapshot("balanced", null, overlays).Snapshot;
            IReadOnlyList<string> roles = LinkedChanges.AttesterRoleKeys(snapshot, new ApprovalScopeRequest(EngineKeys.ChangeAuthorizationDecisionType, tierKey: tier, changeTypeKey: changeType, applicationKindKey: "power-platform-app", targetStageKey: "production"));
            Assert.Equal(expected.Split(','), roles.ToArray());
        }
    }

    // A stored Evidence Link reads as an OP-14 fact only when it sets the three Authorization columns. The recorder is the
    // row's own stamp: the change tool's step reads as a pipeline workload, a person's own attestation as a person who
    // attested it themselves holding an attester role, and an AI client's row as AI, which OP-14 never counts.
    [Fact]
    public void AStoredEvidenceLinkReadsAsAnOp14Fact()
    {
        Assert.Null(LinkedChanges.FactFromRow("fixture-link-1", Row("evidence-url", null, null, null, "person", "fixture-person-1")));

        AuthorizationFact step = LinkedChanges.FactFromRow("fixture-link-2", Row("itsm-authorization", "itsm-step", "authorized", "2026-11-22T08:00:00Z", "pipeline", "fixture-tool-1"))!;
        Assert.Equal(AuthorizationFactSourceKind.ItsmStep, step.SourceKind);
        Assert.Equal(ActorKindMeaning.Pipeline, step.ActorKind);
        Assert.Equal(PrincipalKind.ServicePrincipal, step.PrincipalKind);
        Assert.True(step.HasEvidenceUrl);
        Assert.Empty(LinkedAuthorizationOperation.FailedTests(step, true));

        AuthorizationFact person = LinkedChanges.FactFromRow("fixture-link-3", Row("itsm-authorization", "attestation", "authorized", "2026-11-22T08:00:00Z", "person", "fixture-person-1"))!;
        Assert.True(person.AttestedByThePerson);
        Assert.True(person.AttesterHoldsRole);
        Assert.Empty(LinkedAuthorizationOperation.FailedTests(person, true));

        AuthorizationFact ai = LinkedChanges.FactFromRow("fixture-link-4", Row("itsm-authorization", "attestation", "authorized", "2026-11-22T08:00:00Z", "ai-client-for-person", "fixture-person-1"))!;
        Assert.False(ai.AttestedByThePerson);
        Assert.Contains(ReasonCodesOf(ai), c => c == "authorization.ai-not-counted");

        // A row the engine never stamped (an import, a write outside the engine) carries no attester and no own entry.
        JsonTreeNode unstamped = Row("itsm-authorization", "attestation", "authorized", "2026-11-22T08:00:00Z", "person", "fixture-person-1", stamped: false);
        AuthorizationFact outside = LinkedChanges.FactFromRow("fixture-link-5", unstamped)!;
        Assert.False(outside.AttestedByThePerson);
        Assert.False(outside.AttesterHoldsRole);
        Assert.NotEmpty(LinkedAuthorizationOperation.FailedTests(outside, true));
    }

    // Over every shipped selection, every active answer option that names review types in its Triggers Json opens exactly
    // those types, for a kind the question applies to, and nothing for a kind it does not apply to. A due review of a type
    // is reused, and a retired type is skipped, never replaced.
    [Fact]
    public void TheCountedAnswersOpenExactlyTheReviewTypesTheyName()
    {
        int checkedOptions = 0;
        foreach (KeyValuePair<string, string[]> selection in OperationTestData.ShippedSelections())
        {
            ConfigurationSnapshot snapshot = OperationTestData.Snapshot(selection.Key, null, selection.Value).Snapshot;
            foreach (SnapshotRow option in snapshot.TryGetEntity("tier-answer-option", out SnapshotEntity? options) ? options.ActiveRows : Enumerable.Empty<SnapshotRow>())
            {
                IReadOnlyList<string> types = option.TryGetColumn("triggers", out JsonTreeNode? triggers) ? Strings(triggers, "reviewTypeKeys") : Array.Empty<string>();
                if (types.Count == 0)
                {
                    continue;
                }

                Assert.True(snapshot.TryGetRow("tier-question", option.ParentKey!, out SnapshotRow? question));
                IReadOnlyList<string> kinds = Strings(question!.Columns, "appliesToKindKeys");
                string kind = kinds.Count > 0 ? kinds[0] : "power-platform-app";
                JsonTreeNode answers = Answer(option.ParentKey!, option.Key);

                IReadOnlyList<TriggeredReview> plan = ReviewTriggers.Plan(snapshot, kind, answers, null);
                Assert.Equal(types.OrderBy(t => t, StringComparer.Ordinal).ToArray(), plan.Select(r => r.ReviewTypeKey).ToArray());
                Assert.All(plan, r => Assert.True(r.Opens, selection.Key + " " + option.KeyPath + " " + r.ReviewTypeKey));
                Assert.All(plan, r => Assert.Equal(option.KeyPath, Assert.Single(r.Answers).KeyPath));

                if (kinds.Count > 0)
                {
                    Assert.Empty(ReviewTriggers.Plan(snapshot, "power-platform-app", answers, null));
                }

                JsonTreeNode due = CanonicalJson.Parse("{\"id\":\"fixture-review-9\",\"reviewType\":\"" + types[0] + "\",\"statusMeaning\":\"due\"}");
                TriggeredReview reused = ReviewTriggers.Plan(snapshot, kind, answers, new[] { due }).Single(r => r.ReviewTypeKey == types[0]);
                Assert.False(reused.Opens);
                Assert.Equal("fixture-review-9", reused.DueReviewId);
                checkedOptions++;
            }
        }

        Assert.True(checkedOptions > 0);

        ConfigurationSnapshot retired = OperationTestData.Snapshot("balanced", "[{\"op\":\"retire\",\"entity\":\"review-type\",\"key\":\"security-review\"}]").Snapshot;
        IReadOnlyList<TriggeredReview> agent = ReviewTriggers.Plan(retired, "agent", Answer("agent-autonomy", "executes"), null);
        Assert.Equal(new[] { "architecture", "security-review" }, agent.Select(r => r.ReviewTypeKey).ToArray());
        Assert.True(agent[0].Opens);
        Assert.True(agent[1].Skipped);
        Assert.False(agent[1].Opens);
    }

    // The due date and the words of a review the trigger opens: the person's day (else the UTC day) plus
    // review-request-due-days, and the question and answer labels, configuration text only.
    [Fact]
    public void ATriggeredReviewFallsDueAsARequestedReviewAndNamesItsAnswers()
    {
        ConfigurationSnapshot snapshot = OperationTestData.Snapshot("balanced").Snapshot;
        Assert.Equal("2026-12-06", ReviewTriggers.DueOn(snapshot, OperationTestData.AsOf, null));
        Assert.Equal("2026-12-05", ReviewTriggers.DueOn(snapshot, OperationTestData.AsOf, "2026-11-21"));

        ConfigurationSnapshot seven = OperationTestData.Snapshot("balanced", "[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"review-request-due-days\",\"values\":{\"value\":7}}]").Snapshot;
        Assert.Equal("2026-11-29", ReviewTriggers.DueOn(seven, OperationTestData.AsOf, null));

        JsonTreeNode answers = CanonicalJson.Parse("[{\"questionKey\":\"sensitivity\",\"answerKey\":\"restricted\"},{\"questionKey\":\"reach\",\"answerKey\":\"organization\"}]");
        TriggeredReview review = Assert.Single(ReviewTriggers.Plan(snapshot, "power-platform-app", answers, null));
        Assert.Equal("Opened by the rules: Reach: Organization or outside; Sensitive data: Restricted.", ReviewTriggers.Description(snapshot, review));
    }

    private static string Narrowing(string key, string portfolio, string value)
    {
        return "{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"" + key + "\",\"values\":{\"label\":\"Change management mode for one portfolio\",\"valueType\":\"contract:change-management-mode\","
            + "\"value\":\"" + value + "\",\"narrowsSettingKey\":\"change-management-mode\",\"portfolioId\":\"" + portfolio + "\"}}";
    }

    private static IReadOnlyList<string> Strings(JsonTreeNode? node, string member)
    {
        return node != null && node.Kind == JsonTreeKind.Object && node.TryGetMember(member, out JsonTreeNode? list) && list.Kind == JsonTreeKind.Array
            ? list.Items.Where(i => i.Kind == JsonTreeKind.String).Select(i => i.GetString()).ToArray()
            : Array.Empty<string>();
    }

    private static JsonTreeNode Answer(string question, string answer)
    {
        return CanonicalJson.Parse("[{\"questionKey\":\"" + question + "\",\"answerKey\":\"" + answer + "\"}]");
    }

    private static JsonTreeNode Row(string linkKind, string? source, string? state, string? reportedOn, string actorKind, string principal, bool stamped = true)
    {
        var members = new List<string>
        {
            "\"subjectKind\":\"change-request\"",
            "\"subjectChangeRequest\":\"fixture-change-1\"",
            "\"linkKind\":\"" + linkKind + "\"",
            "\"url\":\"https://itsm.example.test/change/CHG0042\"",
            "\"performedByActorKind\":\"" + actorKind + "\"",
            "\"performedByPrincipal\":\"" + principal + "\"",
            "\"createdByPrincipal\":\"" + principal + "\"",
        };
        if (source != null)
        {
            members.Add("\"authorizationSourceKind\":\"" + source + "\"");
        }

        if (state != null)
        {
            members.Add("\"authorizationState\":\"" + state + "\"");
        }

        if (reportedOn != null)
        {
            members.Add("\"reportedOn\":\"" + reportedOn + "\"");
        }

        if (stamped)
        {
            members.Add("\"engineCheckedOn\":\"2026-11-22T08:00:00Z\"");
        }

        return CanonicalJson.Parse("{" + string.Join(",", members) + "}");
    }

    private static IReadOnlyList<string> ReasonCodesOf(AuthorizationFact fact)
    {
        return LinkedAuthorizationOperation.FailedTests(fact, true);
    }
}
