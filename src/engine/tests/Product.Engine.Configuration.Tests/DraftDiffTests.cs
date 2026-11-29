using System.Linq;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Model;
using Product.Engine.Configuration.Patches;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Configuration.Validation;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Snapshots;
using Xunit;

namespace Product.Engine.Configuration.Tests;

// The configuration draft diff (document 24, B24-26, a wave 4b carried item): a row proposed as it is, such as a binding a page
// prefilled and nobody edited, is no change in the engine's diff, in the row changes rebase and activation read, and in
// the check a page's diff of the draft's operations uses. An absent field and an explicit null are the same content.
public sealed class DraftDiffTests
{
    private const string Reader = "{\"op\":\"upsert\",\"entity\":\"role-group-binding\",\"key\":\"reader-group\",\"values\":{\"label\":\"reader group\",\"roleKey\":\"reader\","
        + "\"entraGroupObjectId\":\"00000000-0000-4000-8000-000000000108\",\"bindingMethod\":\"entra-app-role-assignment\",\"bindingDetail\":\"App role reader\"}}";

    [Fact]
    public void ABindingProposedUnchangedIsNoChange()
    {
        ContentSource v1Source = ContentSource.Preset("balanced").WithPatch(ConfigurationPatch.FromOperations(CanonicalJson.Parse("[" + Reader + "]"), PatchKind.ClientBinding, "client binding patch"));
        ValidationOutcome v1 = TestData.Validator.Validate(new ValidationRequest(v1Source, ValidationMode.Activation));
        Assert.True(v1.Snapshot!.Snapshot.TryGetEntity("role-group-binding", out SnapshotEntity? bindings));
        SnapshotRow row = bindings!.Rows.Single(r => r.KeyPath == "reader-group");

        // The page proposes the row's columns as get_configuration gives them, origin included.
        JsonTreeNode operations = CanonicalJson.Parse("[{\"op\":\"upsert\",\"entity\":\"role-group-binding\",\"key\":\"reader-group\",\"values\":" + CanonicalJson.Write(row.Columns, CanonicalProfile.Snapshot) + "}]");
        ContentSource active = ContentSource.Bundle(v1.Snapshot.ContentJson, "version 1");
        ValidationOutcome draft = TestData.Validator.Validate(new ValidationRequest(active.WithPatch(ConfigurationPatch.FromOperations(operations, PatchKind.Draft, "draft")), ValidationMode.Draft, active));

        Assert.Empty(draft.Report.ChangeSummary);
        Assert.Empty(SnapshotDiff.Changes(draft.Candidate!.BeforePatches!.Content, draft.Candidate.Content));
        Assert.True(SnapshotDiff.UpsertChangesNothing(row.Columns, row.IsActive, operations.Items[0].Members.Single(m => m.Key == "values").Value));
        Assert.Equal(new[] { "Keep the group binding of Reader as it is." }, ChangeWords.Describe(v1.Snapshot.Snapshot, CanonicalJson.Parse("{\"operations\":" + CanonicalJson.Write(operations, CanonicalProfile.Snapshot) + "}")));

        // One changed value is a change, in both.
        JsonTreeNode moved = CanonicalJson.Parse("{\"label\":\"reader group\",\"entraGroupObjectId\":\"00000000-0000-4000-8000-000000000199\"}");
        Assert.False(SnapshotDiff.UpsertChangesNothing(row.Columns, row.IsActive, moved));
    }

    [Fact]
    public void AnAbsentFieldAndAnExplicitNullAreTheSameContent()
    {
        ConfigurationContent before = ConfigurationContent.FromEntitiesNode(CanonicalJson.Parse("{\"tier\":[{\"key\":\"tier-1\",\"label\":\"Tier 1\",\"rank\":1}]}"));
        ConfigurationContent after = ConfigurationContent.FromEntitiesNode(CanonicalJson.Parse("{\"tier\":[{\"key\":\"tier-1\",\"label\":\"Tier 1\",\"rank\":1,\"description\":null,\"isActive\":true,\"origin\":\"local\"}]}"));
        Assert.Empty(SnapshotDiff.Summarize(before, after));
        Assert.Empty(SnapshotDiff.Changes(before, after));

        JsonTreeNode columns = CanonicalJson.Parse("{\"label\":\"Tier 1\",\"rank\":1}");
        Assert.True(SnapshotDiff.UpsertChangesNothing(columns, true, CanonicalJson.Parse("{\"description\":null,\"isActive\":true,\"origin\":\"local\"}")));
        Assert.False(SnapshotDiff.UpsertChangesNothing(columns, true, CanonicalJson.Parse("{\"isActive\":false}")));
        Assert.False(SnapshotDiff.UpsertChangesNothing(columns, true, CanonicalJson.Parse("{\"description\":\"Personal use.\"}")));

        ConfigurationContent described = ConfigurationContent.FromEntitiesNode(CanonicalJson.Parse("{\"tier\":[{\"key\":\"tier-1\",\"label\":\"Tier 1\",\"rank\":1,\"description\":\"Personal use.\"}]}"));
        Assert.Equal(new[] { "Changed Tier `tier-1`: description." }, SnapshotDiff.Summarize(before, described));
    }
}
