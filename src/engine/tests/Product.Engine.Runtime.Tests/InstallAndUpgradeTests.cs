using System;
using System.Linq;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Patches;
using Product.Engine.Configuration.Validation;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Testing.InMemory;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// Wave 5: the install from version 1 with the client binding patch (document 21, section 4.8; B21-5), and the
// upgrade draft of a product release (section 4.9), through the in-memory store.
public sealed class InstallAndUpgradeTests
{
    private static readonly CallerIdentity UpgradeCommand = CallerIdentity.Engine(clientApp: EngineKeys.UpgradeClientApp);

    private static string BindingArray => "[" + Harness.Binding("configuration-admins", "configuration-admin", Harness.ConfigurationAdminGroup) + ","
        + Harness.Binding("requesters", "requester", Harness.RequesterGroup) + "]";

    // The install records the Principal Reference of each group it binds (kind group) before the bootstrap.
    private static void SeedGroup(InMemoryStore store, string group)
    {
        store.Seed("principal-reference", "{\"principalKind\":\"group\",\"entraObjectId\":\"" + group + "\",\"displayLabel\":\"Fixture group " + group.Substring(group.Length - 3) + "\",\"isErased\":false}");
    }

    // Version 1 binds the product roles, so a person in the configuration admin group makes the second change
    // through an ordinary draft; a person outside it, and the engine without the upgrade reason, cannot.
    [Fact]
    public void AnEmptyStoreBootstrapsVersion1WithTheBindingAndTheFirstChangeNeedsAPerson()
    {
        var store = new InMemoryStore("install-store");
        var runtime = new EngineRuntime(store, store, Harness.Catalog, clock: new ManualClock(Harness.AsOf));
        SeedGroup(store, Harness.ConfigurationAdminGroup);

        // A bound group with no Principal Reference is refused before anything is written.
        RuntimeOutcome unknown = runtime.Bootstrap(CallerIdentity.Person(Harness.Person1, null, "bootstrap command"), "balanced", null, hasInstallRights: true, clientBinding: CanonicalJson.Parse(BindingArray));
        Assert.Equal(OperationOutcomes.InvalidInput, unknown.Outcome);
        Assert.Contains("Role Group Binding requesters names group " + Harness.RequesterGroup + ", which has no Principal Reference", unknown.Reasons.Single().Message, StringComparison.Ordinal);
        Assert.Null(store.ProbeInForceVersion());
        SeedGroup(store, Harness.RequesterGroup);

        RuntimeOutcome installed = Harness.Ok(runtime.Bootstrap(CallerIdentity.Person(Harness.Person1, null, "bootstrap command"), "balanced", null, hasInstallRights: true, clientBinding: CanonicalJson.Parse(BindingArray)));
        Assert.Equal(1, store.ProbeInForceVersion()!.VersionNumber);
        StoredRow binding = store.GetByKey("role-group-binding", "configuration-admins")!;
        Assert.Equal("configuration-admin", binding.Text("roleKey"));
        Assert.Equal(Harness.ConfigurationAdminGroup, binding.Text("entraGroupObjectId"));
        StoredRow decision = store.Get("decision", installed.RowId!)!;
        Assert.Equal(Harness.Person1, decision.Text("decider"));
        Assert.EndsWith("from preset balanced, and the client binding patch.", decision.Text("statement"), StringComparison.Ordinal);
        Assert.Contains("With the client binding patch: 2 operation(s), the client's own rows.", Harness.Text(store.Rows("configuration-set-version").Single(), "changeSummary"), StringComparison.Ordinal);

        const string Change = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":["
            + "{\"op\":\"upsert\",\"entity\":\"tier\",\"key\":\"tier-2\",\"values\":{\"label\":\"Tier 2: department\"}}]}";
        RuntimeOutcome admin = Harness.Ok(runtime.ProposeConfigurationChange(
            CallerIdentity.AiClient(Harness.Person1, new[] { Harness.ConfigurationAdminGroup }, "Claude Code"),
            new ConfigurationProposal(CanonicalJson.Parse(Change), 1, "The department tier gets its name.")));
        Assert.Equal("draft", store.Get("configuration-draft", admin.RowId!)!.Text("draftStatus"));

        RuntimeOutcome outsider = runtime.ProposeConfigurationChange(CallerIdentity.Person(Harness.Person2, new[] { Harness.RequesterGroup }), new ConfigurationProposal(CanonicalJson.Parse(Change), 1, "A requester tries."));
        Assert.Equal("refused", outsider.Outcome);
        Assert.True(outsider.HasReason(ReasonCodes.ConfigNotConfigurationAdmin));

        RuntimeOutcome engine = runtime.ProposeConfigurationChange(UpgradeCommand, new ConfigurationProposal(CanonicalJson.Parse(Change), 1, "The engine tries an ordinary draft."));
        Assert.Equal("refused", engine.Outcome);
        Assert.True(engine.HasReason(ReasonCodes.ConfigNotConfigurationAdmin));
    }

    // An install binds roles and nothing else: draft operations with the binding are refused before anything is written.
    [Fact]
    public void TheBootstrapRefusesDraftOperationsWithTheBinding()
    {
        var store = new InMemoryStore("install-draft-ops");
        var runtime = new EngineRuntime(store, store, Harness.Catalog, clock: new ManualClock(Harness.AsOf));
        SeedGroup(store, Harness.ConfigurationAdminGroup);
        SeedGroup(store, Harness.RequesterGroup);
        string seed = "{\"bindingOperations\":" + BindingArray + ",\"draftOperations\":[{\"op\":\"upsert\",\"entity\":\"tier\",\"key\":\"tier-2\",\"values\":{\"label\":\"Two\"}}]}";

        RuntimeOutcome refused = runtime.Bootstrap(CallerIdentity.Person(Harness.Person1), "balanced", null, hasInstallRights: true, clientBinding: CanonicalJson.Parse(seed));
        Assert.Equal(OperationOutcomes.InvalidInput, refused.Outcome);
        Assert.Contains("client binding patch only", refused.Reasons.Single().Message, StringComparison.Ordinal);
        Assert.Null(store.ProbeInForceVersion());
        Assert.Equal(0, store.CommitCount);

        // The object form the seed command reads, with binding operations only, bootstraps.
        Harness.Ok(runtime.Bootstrap(CallerIdentity.Person(Harness.Person1), "balanced", null, hasInstallRights: true, clientBinding: CanonicalJson.Parse("{\"bindingOperations\":" + BindingArray + "}")));
        Assert.NotNull(store.GetByKey("role-group-binding", "requesters"));
    }

    // The upgrade draft proposes the release's changes to rows the client did not change, keeps and
    // lists the row the client changed, is created by the engine with the upgrade reason, and changes no live row until
    // configuration admins accept it like any change.
    [Fact]
    public void AnUpgradeDraftKeepsLocalRowsAndListsConflicts()
    {
        // Version 1: Balanced, the client binding patch, and the client's own label on the evidence link kind.
        Harness h = Harness.Create("[{\"op\":\"upsert\",\"entity\":\"link-kind\",\"key\":\"evidence-url\",\"values\":{\"label\":\"Our evidence page\"}}]");
        var composer = new ConfigurationComposer(Harness.Catalog);
        JsonTreeNode oldSeed = composer.Compose(ContentSource.Preset("balanced"), ValidationMode.Activation, new ValidationIssues()).Bundle;
        const string Release = "[{\"op\":\"upsert\",\"entity\":\"tier\",\"key\":\"tier-2\",\"values\":{\"description\":\"Department or business unit use.\"}},"
            + "{\"op\":\"upsert\",\"entity\":\"link-kind\",\"key\":\"evidence-url\",\"values\":{\"label\":\"Evidence record\"}},"
            + "{\"op\":\"upsert\",\"entity\":\"link-kind\",\"key\":\"fixture-release-kind\",\"values\":{\"label\":\"Fixture release kind\",\"linkCategory\":\"evidence\",\"toolKey\":\"other\"}}]";
        JsonTreeNode newSeed = composer.Compose(ContentSource.Preset("balanced").WithPatch(ConfigurationPatch.FromOperations(CanonicalJson.Parse(Release), PatchKind.Draft, "fixture release")), ValidationMode.Activation, new ValidationIssues()).Bundle;

        // Only the engine proposes it.
        int commits = h.Store.CommitCount;
        RuntimeOutcome person = h.Runtime.ProposeUpgrade(Harness.PersonOne, oldSeed, newSeed);
        Assert.Equal("refused", person.Outcome);
        Assert.True(person.HasReason(ReasonCodes.ConfigUpgradeEngineOnly));

        // A dry run plans and validates, and writes nothing.
        RuntimeOutcome dry = Harness.Ok(h.Runtime.ProposeUpgrade(UpgradeCommand, oldSeed, newSeed, dryRun: true));
        Assert.False(RuntimeJsonTestHelpers.Flag(dry.Payload, "created"));
        Assert.True(RuntimeJsonTestHelpers.Flag(dry.Payload, "isValid"));
        Assert.Equal(commits, h.Store.CommitCount);
        Assert.Empty(h.Store.Rows("configuration-draft"));

        RuntimeOutcome proposed = Harness.Ok(h.Runtime.ProposeUpgrade(UpgradeCommand, oldSeed, newSeed));
        Assert.True(RuntimeJsonTestHelpers.Flag(proposed.Payload, "created"));
        JsonTreeNode counts = RuntimeJsonTestHelpers.Member(RuntimeJsonTestHelpers.Member(proposed.Payload, "plan"), "counts")!;
        Assert.Equal("{\"additions\":1,\"conflicts\":1,\"noLongerShipped\":0,\"operations\":2,\"updates\":1}", CanonicalJson.Write(counts, CanonicalProfile.Snapshot));
        StoredRow draft = h.Row("configuration-draft", proposed.RowId!);
        Assert.Equal("draft", draft.Text("draftStatus"));
        Assert.Equal(EngineKeys.EnginePrincipalId, draft.Text("instructedBy"));
        Assert.Contains("Conflict, kept as it is: Link Kind `evidence-url`", draft.Text("proposalRationale"), StringComparison.Ordinal);
        string[] keys = RuntimeJsonTestHelpers.Member(draft.Column("changeJson"), "operations")!.Items.Select(o => RuntimeJsonTestHelpers.Text(o, "key")!).ToArray();
        Assert.Equal(new[] { "fixture-release-kind", "tier-2" }, keys);
        Assert.Contains(h.Store.Rows("audit-entry"), a => a.Text("operation") == "configuration-upgrade-proposed" && a.Text("actorKind") == "engine");

        // Nothing changes until configuration admins accept it: submit, approve, and version 2 is in force.
        Assert.Null(h.Store.GetByKey("link-kind", "fixture-release-kind"));
        RuntimeOutcome submitted = Harness.Ok(h.Runtime.SubmitConfigurationDraft(Harness.PersonOne, draft.Id));
        string record = Assert.Single(RuntimeJsonTestHelpers.Strings(submitted.Payload, "approvalRecordIds"));
        Harness.Ok(h.Answer(record, "approval-approved", Harness.Person1, typedReason: "Reviewed the upgrade: one update and one addition; our evidence label stays."));
        Assert.Equal(2, h.Store.ProbeInForceVersion()!.VersionNumber);
        Assert.NotNull(h.Store.GetByKey("link-kind", "fixture-release-kind"));
        Assert.Equal("Department or business unit use.", h.Store.GetByKey("tier", "tier-2")!.Text("description"));
        Assert.Equal("Our evidence page", h.Store.GetByKey("link-kind", "evidence-url")!.Text("label"));
        Assert.Equal("configuration-change", h.Row("decision", submitted.RowId!).Text("decisionType"));

        // After the upgrade, the same seeds propose nothing more than the conflict the client keeps.
        RuntimeOutcome again = Harness.Ok(h.Runtime.ProposeUpgrade(UpgradeCommand, newSeed, newSeed));
        Assert.False(RuntimeJsonTestHelpers.Flag(again.Payload, "created"));
    }

    // The upgrade draft has no person behind it (security review of wave 5). Where the separation rules ask a second
    // configuration admin to accept a change (Regulated and strict separation: config-accepter-differs), the admin who
    // submits the upgrade draft counts as the instructing admin: their own approval does not count, and a second admin
    // accepts it. Nobody edits the engine's plan: an admin's change to the upgrade draft is refused.
    [Fact]
    public void TheAdminWhoSubmitsTheUpgradeDraftDoesNotAcceptItUnderSeparationAndNobodyEditsIt()
    {
        Harness h = Harness.Create(overlays: new[] { "strict-separation" });
        var composer = new ConfigurationComposer(Harness.Catalog);
        JsonTreeNode oldSeed = composer.Compose(ContentSource.Preset("balanced"), ValidationMode.Activation, new ValidationIssues()).Bundle;
        const string Release = "[{\"op\":\"upsert\",\"entity\":\"tier\",\"key\":\"tier-2\",\"values\":{\"description\":\"Department or business unit use.\"}}]";
        JsonTreeNode newSeed = composer.Compose(ContentSource.Preset("balanced").WithPatch(ConfigurationPatch.FromOperations(CanonicalJson.Parse(Release), PatchKind.Draft, "fixture release")), ValidationMode.Activation, new ValidationIssues()).Bundle;
        string draft = Harness.Ok(h.Runtime.ProposeUpgrade(UpgradeCommand, oldSeed, newSeed)).RowId!;

        const string Mine = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":["
            + "{\"op\":\"upsert\",\"entity\":\"tier\",\"key\":\"tier-2\",\"values\":{\"label\":\"Tier 2: mine\"}}]}";
        RuntimeOutcome edited = h.Runtime.ProposeConfigurationChange(Harness.PersonOne, new ConfigurationProposal(CanonicalJson.Parse(Mine), 1, "My own rows.") { ConfigurationDraftId = draft });
        Assert.Equal("refused", edited.Outcome);
        Assert.True(edited.HasReason(ReasonCodes.ConfigUpgradeEngineOnly), edited.ToString());

        RuntimeOutcome submitted = Harness.Ok(h.Runtime.SubmitConfigurationDraft(Harness.PersonOne, draft));
        string record = Assert.Single(RuntimeJsonTestHelpers.Strings(submitted.Payload, "approvalRecordIds"));
        RuntimeOutcome own = h.Runtime.AnswerApproval(Harness.PersonOne, new ApprovalAnswerCommand(record, approve: true, reason: "I submitted it and accept it."));
        Assert.False(own.Succeeded);
        Assert.True(own.HasReason(ReasonCodes.ApprovalAnswerSeparation), own.ToString());
        Assert.Equal(1, h.Store.ProbeInForceVersion()!.VersionNumber);

        CallerIdentity second = CallerIdentity.Person(Harness.Person3, new[] { Harness.ConfigurationAdminGroup }, "Product page");
        Harness.Ok(h.Runtime.AnswerApproval(second, new ApprovalAnswerCommand(record, approve: true, reason: "Reviewed the upgrade: one description changes.")));
        Assert.Equal(2, h.Store.ProbeInForceVersion()!.VersionNumber);
    }
}
