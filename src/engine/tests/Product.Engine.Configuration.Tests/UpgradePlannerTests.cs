using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Json;
using Product.Engine.Configuration.Patches;
using Product.Engine.Configuration.Upgrades;
using Product.Engine.Configuration.Validation;
using Product.Engine.Core.Canonical;
using Xunit;

namespace Product.Engine.Configuration.Tests;

// The upgrade planner (document 21, section 4.9; B21-12): one test per row of the section's table, the
// fallback by Origin for a store that kept no seed, and the plan's draft validated against Balanced. The bundles are
// small and fictional; the planner reads rows and never validates them.
public sealed class UpgradePlannerTests
{
    // A bundle with the rows given as "entity": [rows], each row a JSON object without its origin; origin is stamped
    // shipped unless the row says local.
    private static JsonTreeNode Bundle(string entitiesJson)
    {
        return CanonicalJson.Parse("{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"bundle\",\"configurationSetKey\":\"working-set\"},\"entities\":" + entitiesJson + "}");
    }

    private const string Tier1 = "{\"key\":\"tier-1\",\"label\":\"Tier 1\",\"rank\":1,\"origin\":\"shipped\"}";
    private const string Tier2 = "{\"key\":\"tier-2\",\"label\":\"Tier 2\",\"rank\":2,\"description\":\"Department use.\",\"origin\":\"shipped\"}";

    private static UpgradePlan Plan(string? old, string next, string working, int version = 3)
    {
        return UpgradePlanner.Plan(old == null ? null : Bundle(old), Bundle(next), Bundle(working), version);
    }

    private static JsonTreeNode Op(UpgradePlan plan, string key)
    {
        return plan.Operations.Single(o => JsonNodes.GetString(o, "key") == key);
    }

    [Fact]
    public void AShippedRowTheClientDidNotChangeAndTheSeedChangedIsAnUpdate()
    {
        string next = "{\"tier\":[" + Tier1 + "," + Tier2.Replace("Department use.", "Department or business unit use.") + "]}";
        UpgradePlan plan = Plan("{\"tier\":[" + Tier1 + "," + Tier2 + "]}", next, "{\"tier\":[" + Tier1 + "," + Tier2 + "]}");

        UpgradeItem update = Assert.Single(plan.Updates);
        Assert.Equal("tier-2", update.KeyPath);
        Assert.Equal(new[] { "description" }, update.Fields);
        Assert.Empty(plan.Conflicts);
        JsonTreeNode op = Assert.Single(plan.Operations);
        Assert.Equal("upsert", JsonNodes.GetString(op, "op"));
        Assert.Equal("{\"description\":\"Department or business unit use.\"}", CanonicalJson.Write(JsonNodes.Get(op, "values")!, CanonicalProfile.Snapshot));
        Assert.True(plan.HasChanges);
    }

    [Fact]
    public void ARowTheClientChangedIsKeptAndListedAsAConflict()
    {
        string old = "{\"tier\":[" + Tier2 + "]}";
        string next = "{\"tier\":[" + Tier2.Replace("Department use.", "Department or business unit use.") + "]}";
        string working = "{\"tier\":[" + Tier2.Replace("\"label\":\"Tier 2\"", "\"label\":\"Silver\"").Replace("shipped", "local") + "]}";
        UpgradePlan plan = Plan(old, next, working);

        UpgradeItem conflict = Assert.Single(plan.Conflicts);
        Assert.Equal("tier-2", conflict.KeyPath);
        Assert.Equal(new[] { "description" }, conflict.Fields);
        Assert.Equal(new[] { "label" }, conflict.ClientFields);
        Assert.Empty(plan.Operations);
        Assert.False(plan.HasChanges);
        Assert.Contains(plan.RationaleLines, l => l.StartsWith("Conflict, kept as it is: Tier `tier-2`", StringComparison.Ordinal));
    }

    [Fact]
    public void ARowAnEarlierUpgradeUpdatedStillReadsAsUnchangedByTheClient()
    {
        // Origin local, as every row an accepted draft touches, but equal to the old seed: the seed's change is an update.
        string old = "{\"tier\":[" + Tier2 + "]}";
        string next = "{\"tier\":[" + Tier2.Replace("Department use.", "Department or business unit use.") + "]}";
        UpgradePlan plan = Plan(old, next, "{\"tier\":[" + Tier2.Replace("shipped", "local") + "]}");
        Assert.Single(plan.Updates);
        Assert.Empty(plan.Conflicts);
    }

    [Fact]
    public void ANewSeedRowIsAnAdditionAndChildrenComeAfterTheirParents()
    {
        string list = "{\"key\":\"tool\",\"label\":\"Tool\",\"isExtensible\":true,\"origin\":\"shipped\",\"values\":[{\"key\":\"github\",\"label\":\"GitHub\",\"origin\":\"shipped\"}]}";
        string listWithDefender = list.Replace("]}", ",{\"key\":\"defender\",\"label\":\"Microsoft Defender\",\"origin\":\"shipped\"}]}");
        string kind = "{\"key\":\"defender-finding\",\"label\":\"Defender finding\",\"linkCategory\":\"evidence\",\"toolKey\":\"defender\",\"origin\":\"shipped\"}";
        string old = "{\"value-list\":[" + list + "],\"link-kind\":[]}";
        string next = "{\"value-list\":[" + listWithDefender + "],\"link-kind\":[" + kind + "]}";
        UpgradePlan plan = Plan(old, next, old);

        Assert.Equal(new[] { "defender-finding", "tool/defender" }, plan.Additions.Select(a => a.KeyPath).ToArray());
        Assert.Equal(new[] { "defender-finding", "tool/defender" }, plan.Operations.Select(o => JsonNodes.GetString(o, "key")).ToArray());
        Assert.Equal("list-value", JsonNodes.GetString(Op(plan, "tool/defender"), "entity"));

        // The addition carries the row's own fields, never its origin.
        Assert.Null(JsonNodes.Get(JsonNodes.Get(Op(plan, "defender-finding"), "values")!, "origin"));
        Assert.Equal("evidence", JsonNodes.GetString(JsonNodes.Get(Op(plan, "defender-finding"), "values")!, "linkCategory"));
    }

    [Fact]
    public void ANewKeyTheClientRetiredStaysRetired()
    {
        string retired = "{\"key\":\"tier-3\",\"label\":\"Tier 3\",\"rank\":3,\"isActive\":false,\"origin\":\"local\"}";
        string shipped = "{\"key\":\"tier-3\",\"label\":\"Tier 3\",\"rank\":3,\"origin\":\"shipped\"}";
        UpgradePlan plan = Plan("{\"tier\":[" + Tier1 + "]}", "{\"tier\":[" + Tier1 + "," + shipped + "]}", "{\"tier\":[" + Tier1 + "," + retired + "]}");

        UpgradeItem conflict = Assert.Single(plan.Conflicts);
        Assert.Contains("retired", conflict.Reason, StringComparison.Ordinal);
        Assert.Empty(plan.Additions);
        Assert.Empty(plan.Operations);
    }

    [Fact]
    public void ANewKeyAClientsOwnRowHoldsIsAConflict()
    {
        string own = "{\"key\":\"tier-3\",\"label\":\"Gold\",\"rank\":3,\"origin\":\"local\"}";
        string shipped = "{\"key\":\"tier-3\",\"label\":\"Tier 3\",\"rank\":3,\"origin\":\"shipped\"}";
        UpgradePlan plan = Plan("{\"tier\":[" + Tier1 + "]}", "{\"tier\":[" + Tier1 + "," + shipped + "]}", "{\"tier\":[" + Tier1 + "," + own + "]}");

        UpgradeItem conflict = Assert.Single(plan.Conflicts);
        Assert.Contains("its own row", conflict.Reason, StringComparison.Ordinal);
        Assert.Equal(new[] { "label" }, conflict.Fields);
        Assert.Empty(plan.Operations);

        // The same key with the same values is no conflict: nothing to do.
        Assert.Empty(Plan("{\"tier\":[" + Tier1 + "]}", "{\"tier\":[" + Tier1 + "," + shipped + "]}", "{\"tier\":[" + Tier1 + "," + shipped.Replace("shipped", "local") + "]}").Conflicts);
    }

    [Fact]
    public void ARowTheNewSeedNoLongerHasIsListedAndNeverRetired()
    {
        UpgradePlan plan = Plan("{\"tier\":[" + Tier1 + "," + Tier2 + "]}", "{\"tier\":[" + Tier1 + "]}", "{\"tier\":[" + Tier1 + "," + Tier2 + "]}");
        UpgradeItem gone = Assert.Single(plan.NoLongerShipped);
        Assert.Equal("tier-2", gone.KeyPath);
        Assert.Empty(plan.Operations);
        Assert.Contains("No longer shipped, kept as it is: Tier `tier-2`.", plan.RationaleLines);
    }

    [Fact]
    public void AClientsOwnRowIsUntouched()
    {
        string binding = "{\"key\":\"readers\",\"label\":\"readers\",\"roleKey\":\"reader\",\"entraGroupObjectId\":\"00000000-0000-4000-8000-000000000902\",\"origin\":\"local\"}";
        UpgradePlan plan = Plan("{\"tier\":[" + Tier1 + "]}", "{\"tier\":[" + Tier1 + "]}", "{\"tier\":[" + Tier1 + "],\"role-group-binding\":[" + binding + "]}");
        Assert.False(plan.HasChanges);
        Assert.Empty(plan.Updates.Concat(plan.Additions).Concat(plan.Conflicts).Concat(plan.NoLongerShipped));
    }

    [Fact]
    public void ARowTheSeedRetiresIsRetiredAndARetiredNewRowIsNeverAdded()
    {
        string retiredTier2 = Tier2.Replace("\"rank\":2,", "\"rank\":2,\"isActive\":false,");
        string retiredNew = "{\"key\":\"tier-9\",\"label\":\"Tier 9\",\"rank\":9,\"isActive\":false,\"origin\":\"shipped\"}";
        UpgradePlan plan = Plan("{\"tier\":[" + Tier1 + "," + Tier2 + "]}", "{\"tier\":[" + Tier1 + "," + retiredTier2 + "," + retiredNew + "]}", "{\"tier\":[" + Tier1 + "," + Tier2 + "]}");

        Assert.Equal("retire", JsonNodes.GetString(Op(plan, "tier-2"), "op"));
        Assert.Empty(plan.Additions);
        Assert.Single(plan.Operations);
    }

    [Fact]
    public void AFieldTheSeedDropsStaysAndAnAbsentFieldEqualsNull()
    {
        string withoutDescription = "{\"key\":\"tier-2\",\"label\":\"Tier 2\",\"rank\":2,\"origin\":\"shipped\"}";
        UpgradePlan plan = Plan("{\"tier\":[" + Tier2 + "]}", "{\"tier\":[" + withoutDescription + "]}", "{\"tier\":[" + Tier2 + "]}");
        UpgradeItem update = Assert.Single(plan.Updates);
        Assert.Equal(new[] { "description" }, update.KeptFields);
        Assert.Empty(plan.Operations);
        Assert.Contains(plan.RationaleLines, l => l.StartsWith("Kept fields the new seed no longer has: Tier `tier-2`", StringComparison.Ordinal));

        // An explicit null and an absent field are the same content.
        string nullDescription = "{\"key\":\"tier-2\",\"label\":\"Tier 2\",\"rank\":2,\"description\":null,\"origin\":\"shipped\"}";
        Assert.False(Plan("{\"tier\":[" + withoutDescription + "]}", "{\"tier\":[" + nullDescription + "]}", "{\"tier\":[" + withoutDescription + "]}").HasChanges);
    }

    [Fact]
    public void WithoutAKeptSeedTheCompareReadsOrigin()
    {
        string newTier2 = Tier2.Replace("Department use.", "Department or business unit use.");
        string localTier1 = Tier1.Replace("\"label\":\"Tier 1\"", "\"label\":\"Bronze\"").Replace("shipped", "local");
        string shippedGone = "{\"key\":\"tier-4\",\"label\":\"Tier 4\",\"rank\":4,\"origin\":\"shipped\"}";
        string localOwn = "{\"key\":\"tier-5\",\"label\":\"Platinum\",\"rank\":5,\"origin\":\"local\"}";
        UpgradePlan plan = Plan(null, "{\"tier\":[" + Tier1 + "," + newTier2 + "]}", "{\"tier\":[" + localTier1 + "," + Tier2 + "," + shippedGone + "," + localOwn + "]}");

        Assert.False(plan.HasOldSeed);
        Assert.Equal("origin", JsonNodes.GetString(plan.ToJson(), "comparedBy"));
        Assert.Equal("tier-2", Assert.Single(plan.Updates).KeyPath);
        Assert.Equal("tier-1", Assert.Single(plan.Conflicts).KeyPath);
        Assert.Equal("tier-4", Assert.Single(plan.NoLongerShipped).KeyPath);
        Assert.Single(plan.Operations);
    }

    [Fact]
    public void ThePlanIsOneDraftPatchThatValidatesOnBalanced()
    {
        // The older seed lacks the two evidence link kinds and their tool values; the release adds them (document 21, B21-12).
        var composer = new ConfigurationComposer(TestData.Catalog);
        JsonTreeNode next = composer.Compose(ContentSource.Preset("balanced"), ValidationMode.Activation, new ValidationIssues()).Bundle;
        JsonTreeNode old = Without(next, ("link-kind", "purview-audit-record"), ("link-kind", "defender-finding"));
        old = WithoutChildren(old, "value-list", "tool", "values", "purview", "defender");
        UpgradePlan plan = UpgradePlanner.Plan(old, next, old, 2);

        Assert.Equal(4, plan.Additions.Count);
        JsonTreeNode patch = plan.PatchDocument;
        Assert.Equal(2, JsonNodes.Get(JsonNodes.Get(patch, "manifest")!, "baseVersionNumber")!.TryGetInt64(out long number) ? number : 0);
        Assert.Equal("Upgrade to the shipped presets: 0 updates and 4 additions.", JsonNodes.GetString(JsonNodes.Get(patch, "manifest")!, "summary"));

        ValidationOutcome outcome = TestData.Validator.Validate(new ValidationRequest(
            ContentSource.Bundle(old, "older seed").WithPatch(ConfigurationPatch.FromDocument(patch, PatchKind.Draft, "upgrade draft")),
            ValidationMode.Draft,
            ContentSource.Bundle(old, "older seed"),
            versionNumber: 3,
            facts: new ValidationFacts(baseVersionNumber: 2, activeVersionNumber: 2)));
        Assert.Equal("valid", outcome.Outcome);
        Assert.Equal(new[] { "Added Link Kind `defender-finding`.", "Added Link Kind `purview-audit-record`.", "Added List Value `tool/defender`.", "Added List Value `tool/purview`." }, outcome.Report.ChangeSummary);

        // Applied, the plan leaves nothing more to propose.
        UpgradePlan again = UpgradePlanner.Plan(next, next, outcome.Candidate!.Bundle, 3);
        Assert.False(again.HasChanges);
    }

    private static JsonTreeNode Without(JsonTreeNode bundle, params (string Entity, string Key)[] rows)
    {
        JsonTreeNode entities = JsonNodes.Get(bundle, "entities")!;
        foreach ((string entity, string key) in rows)
        {
            entities = JsonNodes.With(entities, entity, JsonTreeNode.CreateArray(JsonNodes.Get(entities, entity)!.Items.Where(r => JsonNodes.GetString(r, "key") != key)));
        }

        return JsonNodes.With(bundle, "entities", entities);
    }

    private static JsonTreeNode WithoutChildren(JsonTreeNode bundle, string entity, string parentKey, string childField, params string[] childKeys)
    {
        JsonTreeNode entities = JsonNodes.Get(bundle, "entities")!;
        IEnumerable<JsonTreeNode> rows = JsonNodes.Get(entities, entity)!.Items.Select(r => JsonNodes.GetString(r, "key") != parentKey ? r
            : JsonNodes.With(r, childField, JsonTreeNode.CreateArray(JsonNodes.Get(r, childField)!.Items.Where(c => !childKeys.Contains(JsonNodes.GetString(c, "key"))))));
        return JsonNodes.With(bundle, "entities", JsonNodes.With(entities, entity, JsonTreeNode.CreateArray(rows)));
    }
}
