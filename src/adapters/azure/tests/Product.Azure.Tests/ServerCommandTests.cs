using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Product.Azure.Host.Seeding;
using Product.Azure.Server;
using Product.Azure.Stores;
using Product.Azure.Stores.Sqlite;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;
using Product.Engine.Testing.InMemory;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Azure.Tests;

// The local server's install commands on a SQLite file: bootstrap (version 1 of an install, accepted by the person named,
// with the command as performer) and upgrade-configuration (the comparison with the presets this build ships), and the
// seed bundles they and the seed command keep. No HTTP route reaches either command. Also the local server's
// development clock and its guard.
public sealed class ServerCommandTests
{
    private const string Decider = "00000000-0000-4000-8000-000000000231";

    [Fact]
    public void BootstrapRefusesAStoreWithAVersion()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(0, Run(ServerCommands.Seed, file, out string seeded, "--validated-on", "2026-11-22"));
            Assert.Contains("version 1", seeded, StringComparison.Ordinal);
            string before = Dump(file);

            Assert.Equal(1, Run(ServerCommands.Bootstrap, file, out string refused, "--preset", "balanced", "--binding", TestPaths.DemoBinding, "--decider", Decider));
            Assert.Contains("already has a configuration version in force", refused, StringComparison.Ordinal);
            Assert.Equal(before, Dump(file));
            using SqliteProductStore store = Open(file);
            SeedBundle kept = Assert.Single(store.SeedBundles("working-set"));
            Assert.Equal(SeedBundleSources.Seed, kept.Source);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // An install binds roles and nothing else (document 21, section 4.8): the demo's seed patch also carries draft
    // operations, so the engine refuses it as a client binding patch, and the command removes the group references it
    // recorded for it. Nothing is written.
    [Fact]
    public void TheBootstrapCommandRefusesABindingWithDraftOperationsAndWritesNothing()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(1, Run(ServerCommands.Bootstrap, file, out string output, "--preset", "balanced", "--binding", TestPaths.DemoBinding, "--decider", Decider));
            Assert.Contains("Nothing was written", output, StringComparison.Ordinal);
            using SqliteProductStore store = Open(file);
            Assert.False(store.HasInForceVersion);
            Assert.Empty(store.Query(RowQuery.For("decision")));
            Assert.Empty(store.Query(RowQuery.For("principal-reference")));
            Assert.Empty(store.SeedBundles("working-set"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // The bootstrap command installs version 1 with the client binding patch (security review of wave 5): each
    // bound group gets its Principal Reference (kind group) first, the engine binds the product roles to the groups, and
    // the web app then works with the bound roles at once. A person in no bound group holds no role.
    [Fact]
    public async Task BootstrapThenTheWebAppWorksWithTheBoundRoles()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            string binding = BindingOnly(folder);
            Assert.Equal(0, Run(ServerCommands.Bootstrap, file, out string output, "--preset", "balanced", "--binding", binding, "--decider", Decider));
            Assert.Contains("Bootstrapped working-set version 1", output, StringComparison.Ordinal);
            Assert.Contains("Bound the product roles to ", output, StringComparison.Ordinal);
            Assert.Contains("recorded the Principal Reference of ", output, StringComparison.Ordinal);

            using (SqliteProductStore store = Open(file))
            {
                Assert.Equal(1, store.ProbeInForceVersion()!.VersionNumber);
                StoredRow requesters = store.Query(RowQuery.For("role-group-binding")).Single(b => b.Text("entraGroupObjectId") == Personas.RequesterGroup);
                Assert.Equal("requester", requesters.Text("roleKey"));
                StoredRow group = store.Query(RowQuery.For("principal-reference")).Single(r => r.Text("entraObjectId") == Personas.ConfigurationAdminGroup);
                Assert.Equal("group", group.Text("principalKind"));
                Assert.Equal(SeedBundleSources.Bootstrap, Assert.Single(store.SeedBundles("working-set")).Source);
            }

            SqliteConnection.ClearAllPools();
            await using (ProductTestHost host = ProductTestHost.Start(new HostSettings { DatabaseFile = file, Seed = false }))
            {
                Assert.Contains("platform-admin", await Roles(host, Personas.OwenWeb));
                string[] priya = await Roles(host, Personas.PriyaWeb);
                Assert.Contains("requester", priya);
                Assert.Contains("maker", priya);
                Assert.Contains("reader", await Roles(host, Personas.MateoWeb));

                // The configuration admin makes the second change through an ordinary draft; a requester cannot.
                const string Change = "{\"operations\":[{\"op\":\"upsert\",\"entity\":\"tier\",\"key\":\"tier-2\",\"values\":{\"label\":\"Tier 2: department\"}}],"
                    + "\"baseVersionNumber\":1,\"proposalRationale\":\"The department tier gets its name.\"}";
                JsonNode admin = await host.Call(Personas.AllRoles, "propose_configuration_change", Change);
                Assert.True(admin["ok"]!.GetValue<bool>(), admin.ToJsonString());
                JsonNode requester = await host.Call(Personas.Priya, "propose_configuration_change", Change);
                Assert.False(requester["ok"]!.GetValue<bool>(), requester.ToJsonString());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    [Fact]
    public void BootstrapNeedsThePresetTheBindingAndTheDecider()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(1, Run(ServerCommands.Bootstrap, file, out string noDecider, "--preset", "balanced", "--binding", TestPaths.DemoBinding));
            Assert.Contains("needs --preset, --binding and --decider", noDecider, StringComparison.Ordinal);
            Assert.Equal(1, Run(ServerCommands.Bootstrap, file, out string noFile, "--preset", "balanced", "--binding", Path.Combine(folder, "missing.json"), "--decider", Decider));
            Assert.Contains("does not exist", noFile, StringComparison.Ordinal);
            Assert.False(File.Exists(file));
            Assert.Contains("bootstrap ", ServerCommands.Usage, StringComparison.Ordinal);
            Assert.Contains("upgrade-configuration", ServerCommands.Usage, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // The engine's bootstrap through the install work: version 1 from the preset, the configuration change decision
    // accepted by the person named, the command as the client app of every write, and the seed bundle kept, which is the
    // preset composed and nothing else. The decider never signed in, so the bootstrap's Audit Entry also says who ran
    // the command and that the decider was named (security review of wave 5). A second bootstrap is refused and keeps
    // nothing more.
    [Fact]
    public void ABootstrapWritesVersionOneDecidedByThePersonNamedAndKeepsItsSeed()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            using SqliteProductStore store = Open(Path.Combine(folder, "product.db"));
            InstallOutcome outcome = ProductInstall.Bootstrap(store, DemoSeed.Catalog, "balanced", null, null, Decider.ToUpperInvariant(), DemoSeed.Start, "operating system account installer@build-01");
            Assert.True(outcome.Succeeded, string.Join("\n", outcome.Lines));
            Assert.Equal(InstallOutcome.Bootstrapped, outcome.Outcome);

            InForceVersion probe = store.ProbeInForceVersion()!;
            Assert.Equal(1, probe.VersionNumber);
            StoredRow decision = store.Get("decision", outcome.Engine!.RowId!)!;
            Assert.Equal("accepted", decision.Text("statusMeaning"));
            Assert.Equal("configuration-change", decision.Text("decisionType"));
            Assert.Equal(Decider, decision.Text("decider"));
            IReadOnlyList<StoredRow> audit = store.Query(RowQuery.For("audit-entry"));
            Assert.NotEmpty(audit);
            Assert.All(audit, a => Assert.Equal(ProductInstall.BootstrapClientApp, a.Text("clientApp")));
            StoredRow activated = Assert.Single(audit, a => a.Text("operation") == "configuration-activated");
            JsonTreeNode values = activated.Column("changedValuesJson")!;
            Assert.Equal("operating system account installer@build-01", Js.Text(values, "installOperator"));
            Assert.Equal(Decider, Js.Text(values, "decider"));
            Assert.Equal(true, Js.Flag(values, "deciderNamedNotSignedIn"));
            Assert.Contains(outcome.Lines, l => l.Contains("(named, not signed in)", StringComparison.Ordinal) && l.Contains("run by operating system account installer@build-01", StringComparison.Ordinal));

            SeedBundle kept = Assert.Single(store.SeedBundles(probe.ConfigurationSetKey));
            Assert.Equal(SeedBundleSources.Bootstrap, kept.Source);
            Assert.Equal(1, kept.VersionNumber);
            Assert.Equal(new[] { "balanced" }, kept.PresetKeys);
            Assert.Equal(DemoSeed.Start, kept.StagedOnUtc);
            Assert.Equal(ProductSeedBundles.Compose(DemoSeed.Catalog, probe.ConfigurationSetKey, "balanced", null, SeedBundleSources.Seed, 1, null, DemoSeed.Start).ContentHash, kept.ContentHash);
            Assert.Contains(outcome.Lines, l => l.Contains("Decided by " + Decider, StringComparison.Ordinal));

            InstallOutcome again = ProductInstall.Bootstrap(store, DemoSeed.Catalog, "balanced", null, null, Decider);
            Assert.False(again.Succeeded);
            Assert.Equal(InstallOutcome.Refusal, again.Outcome);
            Assert.Single(store.SeedBundles(probe.ConfigurationSetKey));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // What cannot be version 1 is refused before anything is written: a decider that is not an Entra object ID, an unknown
    // preset, an overlay given as the full preset, and a binding that gives a group a workload role.
    [Fact]
    public void TheBootstrapRefusesWhatCannotBeVersionOne()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            using SqliteProductStore store = Open(Path.Combine(folder, "product.db"));
            Assert.Equal(InstallOutcome.Refusal, ProductInstall.Bootstrap(store, DemoSeed.Catalog, "balanced", null, null, "not-an-object-id").Outcome);
            Assert.Equal(InstallOutcome.Invalidity, ProductInstall.Bootstrap(store, DemoSeed.Catalog, "no-such-preset", null, null, Decider).Outcome);
            Assert.Equal(InstallOutcome.Invalidity, ProductInstall.Bootstrap(store, DemoSeed.Catalog, "small-team", null, null, Decider).Outcome);
            JsonTreeNode workloadByGroup = CanonicalJson.Parse("[{\"op\":\"upsert\",\"entity\":\"role-group-binding\",\"key\":\"runner-group\",\"values\":{\"label\":\"runner group\","
                + "\"roleKey\":\"approval-writer\",\"entraGroupObjectId\":\"" + Personas.RequesterGroup + "\",\"bindingMethod\":\"entra-app-role-assignment\",\"bindingDetail\":\"App role approval-writer\"}}]");
            InstallOutcome invalid = ProductInstall.Bootstrap(store, DemoSeed.Catalog, "balanced", null, workloadByGroup, Decider);
            Assert.Equal(InstallOutcome.Invalidity, invalid.Outcome);
            Assert.Contains(invalid.Lines, l => l.Contains("workload role", StringComparison.Ordinal));
            Assert.False(store.HasInForceVersion);
            Assert.Empty(store.Query(RowQuery.For("audit-entry")));
            Assert.Empty(store.SeedBundles("working-set"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // A store seeded by this build came from this build's presets: the upgrade finds nothing to do, with or without
    // --dry-run, and writes nothing.
    [Fact]
    public void UpgradeDryRunWritesNothing()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(0, Run(ServerCommands.Seed, file, out _, "--validated-on", "2026-11-22"));
            string before = Dump(file);
            string bundlesBefore = Bundles(file);

            Assert.Equal(0, Run(ServerCommands.UpgradeConfiguration, file, out string dry, "--dry-run"));
            Assert.Contains("Dry run of the configuration upgrade, nothing written", dry, StringComparison.Ordinal);
            Assert.Contains("nothing to upgrade", dry, StringComparison.Ordinal);
            Assert.Equal(0, Run(ServerCommands.UpgradeConfiguration, file, out string run));
            Assert.Contains("nothing to upgrade", run, StringComparison.Ordinal);

            Assert.Equal(before, Dump(file));
            Assert.Equal(bundlesBefore, Bundles(file));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // A store from an earlier build keeps no seed: the upgrade reads the presets from the version in force, composes
    // this build's seed for them, and the engine plans by origin. A dry run plans and validates, and writes nothing.
    [Fact]
    public void WhenTheSeedsDifferADryRunPlansAndWritesNothing()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            using SqliteProductStore earlier = Open(Path.Combine(folder, "earlier.db"));
            earlier.SeedVersion(DemoSeed.Version, DemoSeed.ValidatedOn);
            string before = earlier.Dump();
            InstallOutcome noSeed = ProductInstall.CompareForUpgrade(earlier, DemoSeed.Catalog, dryRun: true);
            Assert.True(noSeed.Succeeded, string.Join("\n", noSeed.Lines));
            Assert.Equal(InstallOutcome.UpgradePlanned, noSeed.Outcome);
            Assert.Null(noSeed.KeptBundle);
            Assert.Equal(new[] { "balanced" }, noSeed.NextBundle!.PresetKeys);
            Assert.Contains(noSeed.Lines, l => l.Contains("no seed is kept", StringComparison.Ordinal));
            Assert.Contains(noSeed.Lines, l => l.StartsWith("The plan: ", StringComparison.Ordinal));
            Assert.Contains(noSeed.Lines, l => l.Contains("Nothing was written", StringComparison.Ordinal));
            Assert.Equal(before, earlier.Dump());
            Assert.Empty(earlier.SeedBundles("working-set"));
            Assert.Empty(earlier.Query(RowQuery.For("configuration-draft")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // When the kept seed differs from this build's, the engine plans the upgrade and proposes it as one upgrade draft it
    // creates itself (security review of wave 5), and the command keeps the new seed with the draft's ID. Nothing
    // in the version in force changes, and a second run returns the open draft. The kept seed here says version 1 came
    // from Balanced with the small team overlay while its content is Balanced alone, so the overlay's rows are the
    // release's changes.
    [Fact]
    public void AnUpgradeCreatesOneDraftAndKeepsItsSeed()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(0, Run(ServerCommands.Seed, file, out _, "--validated-on", "2026-11-22"));
            using SqliteProductStore store = Open(file);
            JsonTreeNode balanced = ProductSeedBundles.Compose(DemoSeed.Catalog, "working-set", "balanced", null, SeedBundleSources.Seed, 1, null, DemoSeed.Start).Content;
            store.KeepSeedBundle(new SeedBundle(Guid.NewGuid().ToString("D"), "working-set", SeedBundleSources.Bootstrap, 1, null, new[] { "balanced", "small-team" }, balanced, DateTime.UtcNow.AddMinutes(5)));
            string before = store.Dump();

            InstallOutcome dry = ProductInstall.CompareForUpgrade(store, DemoSeed.Catalog, dryRun: true);
            Assert.Equal(InstallOutcome.UpgradePlanned, dry.Outcome);
            Assert.Equal(before, store.Dump());

            InstallOutcome proposed = ProductInstall.CompareForUpgrade(store, DemoSeed.Catalog, dryRun: false);
            Assert.True(proposed.Succeeded, string.Join("\n", proposed.Lines));
            Assert.Equal(InstallOutcome.UpgradeProposed, proposed.Outcome);
            string draftId = Js.Text(proposed.Engine!.Payload, "configurationDraftId")!;
            StoredRow draft = store.Get("configuration-draft", draftId)!;
            Assert.Equal("draft", draft.Text("draftStatus"));
            Assert.Equal(EngineKeys.EnginePrincipalId, draft.Text("instructedBy"));
            Assert.Single(store.Query(RowQuery.For("configuration-draft")));
            Assert.Equal(1, store.ProbeInForceVersion()!.VersionNumber);
            SeedBundle upgrade = store.SeedBundles("working-set").Single(b => b.Source == SeedBundleSources.Upgrade);
            Assert.Equal(draftId, upgrade.ConfigurationDraftId);
            Assert.Equal(new[] { "balanced", "small-team" }, upgrade.PresetKeys);
            Assert.Contains(proposed.Lines, l => l.Contains("Configuration Draft " + draftId + " proposes the upgrade", StringComparison.Ordinal));

            InstallOutcome again = ProductInstall.CompareForUpgrade(store, DemoSeed.Catalog, dryRun: false);
            Assert.Equal(InstallOutcome.UpgradeOpen, again.Outcome);
            Assert.Equal(draftId, again.OpenDraft!.ConfigurationDraftId);
            Assert.Single(store.Query(RowQuery.For("configuration-draft")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // While an upgrade draft is open, a second run returns it and writes nothing. The draft row stands in for the one the
    // engine's upgrade path makes.
    [Fact]
    public void ASecondUpgradeRunReturnsTheOpenDraft()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(0, Run(ServerCommands.Seed, file, out _, "--validated-on", "2026-11-22"));
            string draft = Guid.NewGuid().ToString("D");
            using (SqliteProductStore store = Open(file))
            {
                store.Seed("configuration-draft", CanonicalJson.Parse("{\"configurationSet\":\"working-set\",\"draftStatus\":\"submitted\",\"baseVersionNumber\":1}"), draft);
                store.KeepSeedBundle(ProductSeedBundles.Compose(DemoSeed.Catalog, "working-set", "balanced", new[] { "small-team" }, SeedBundleSources.Upgrade, null, draft, DemoSeed.Start));
            }

            SqliteConnection.ClearAllPools();
            string before = Dump(file);
            string bundlesBefore = Bundles(file);
            Assert.Equal(0, Run(ServerCommands.UpgradeConfiguration, file, out string again));
            Assert.Contains("An upgrade draft is open: Configuration Draft " + draft + " (submitted)", again, StringComparison.Ordinal);
            Assert.Equal(before, Dump(file));
            Assert.Equal(bundlesBefore, Bundles(file));

            // Once that draft is discarded, the version in force still came from the seed, and nothing is open.
            using (SqliteProductStore store = Open(file))
            {
                store.Replace("configuration-draft", draft, CanonicalJson.Parse("{\"configurationSet\":\"working-set\",\"draftStatus\":\"discarded\",\"baseVersionNumber\":1}"));
                InstallOutcome settled = ProductInstall.CompareForUpgrade(store, DemoSeed.Catalog, dryRun: true);
                Assert.Equal(InstallOutcome.UpToDate, settled.Outcome);
                Assert.Equal(SeedBundleSources.Seed, settled.KeptBundle!.Source);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // The bundle a version came from: the one that gave the highest version at or below the version in force. A seed or
    // bootstrap bundle names its version; an upgrade bundle counts once its draft is activated, with the draft's
    // Resulting Version. The open draft is the latest upgrade bundle whose draft is a draft or submitted.
    [Fact]
    public void TheKeptSeedInForceFollowsTheUpgradeDraftsThatBecameVersions()
    {
        DateTime t0 = DemoSeed.Start;
        JsonTreeNode content = CanonicalJson.Parse("{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"bundle\"},\"entities\":{}}");
        SeedBundle seed = new(Guid.NewGuid().ToString("D"), "working-set", SeedBundleSources.Bootstrap, 1, null, new[] { "balanced" }, content, t0);
        SeedBundle activated = new(Guid.NewGuid().ToString("D"), "working-set", SeedBundleSources.Upgrade, null, "draft-a", new[] { "balanced" }, content, t0.AddDays(1));
        SeedBundle discarded = new(Guid.NewGuid().ToString("D"), "working-set", SeedBundleSources.Upgrade, null, "draft-b", new[] { "balanced" }, content, t0.AddDays(2));
        SeedBundle open = new(Guid.NewGuid().ToString("D"), "working-set", SeedBundleSources.Upgrade, null, "draft-c", new[] { "balanced" }, content, t0.AddDays(3));
        var drafts = new Drafts(
            new StoredRow("configuration-draft", "draft-a", null, CanonicalJson.Parse("{\"draftStatus\":\"activated\",\"resultingVersion\":3}")),
            new StoredRow("configuration-draft", "draft-b", null, CanonicalJson.Parse("{\"draftStatus\":\"discarded\"}")),
            new StoredRow("configuration-draft", "draft-c", null, CanonicalJson.Parse("{\"draftStatus\":\"draft\"}")));
        SeedBundle[] all = { seed, activated, discarded, open };

        Assert.Same(seed, ProductSeedBundles.InForce(all, drafts, 2));
        Assert.Same(activated, ProductSeedBundles.InForce(all, drafts, 3));
        Assert.Same(activated, ProductSeedBundles.InForce(all, drafts, 7));
        Assert.Null(ProductSeedBundles.InForce(new[] { activated, open }, drafts, 2));
        Assert.Null(ProductSeedBundles.InForce(Array.Empty<SeedBundle>(), drafts, 1));

        OpenUpgradeDraft found = ProductSeedBundles.OpenUpgrade(all, drafts)!;
        Assert.Same(open, found.Bundle);
        Assert.Equal("draft-c", found.ConfigurationDraftId);
        Assert.Equal("draft", found.DraftStatus);
        Assert.Null(ProductSeedBundles.OpenUpgrade(new[] { seed, activated, discarded }, drafts));
    }

    // The seed command keeps the seed bundle version 1 came from: the preset only, never the seed patch, staged at the
    // seed moment.
    [Fact]
    public void TheSeedCommandKeepsThePresetsItSeededFrom()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string file = Path.Combine(folder, "product.db");
            Assert.Equal(0, Run(ServerCommands.Seed, file, out _, "--validated-on", "2026-11-22"));
            using SqliteProductStore store = Open(file);
            SeedBundle kept = Assert.Single(store.SeedBundles("working-set"));
            Assert.Equal(SeedBundleSources.Seed, kept.Source);
            Assert.Equal(1, kept.VersionNumber);
            Assert.Equal(new[] { "balanced" }, kept.PresetKeys);
            string text = kept.ContentText;
            Assert.DoesNotContain(Personas.RequesterGroup, text, StringComparison.Ordinal);
            Assert.Contains("\"origin\":\"shipped\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"origin\":\"local\"", text, StringComparison.Ordinal);
            Assert.Equal(ProductSeedBundles.Compose(DemoSeed.Catalog, "working-set", "balanced", null, SeedBundleSources.Seed, 1, null, DateTime.UtcNow).ContentHash, kept.ContentHash);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // The demo estate names the day its fictional install was made (installedOn, at the top of the rows file). The seed
    // command publishes version 1 then, so the estate's history from before that day was never checked under version 1;
    // the seed bundle stays staged at the seed moment.
    [Fact]
    public void TheSeedCommandPublishesVersion1AtTheRowsFilesInstalledOn()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string rows = Path.Combine(folder, "rows.json");
            File.WriteAllText(rows, Js.Write(Js.With(DemoSeed.Rows, ("installedOn", JsonTreeNode.FromString("2026-08-01T09:00:00Z")))), new UTF8Encoding(false));
            string file = Path.Combine(folder, "product.db");
            DateTime before = DateTime.UtcNow;
            Assert.Equal(0, Run(ServerCommands.Seed, file, out string seeded, "--validated-on", "2026-11-22", "--rows", rows));
            DateTime after = DateTime.UtcNow;
            Assert.Contains("version 1", seeded, StringComparison.Ordinal);

            using SqliteProductStore store = Open(file);
            Assert.Equal(new DateTime(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc), PublishedOn(store));
            SeedBundle kept = Assert.Single(store.SeedBundles("working-set"));
            Assert.InRange(kept.StagedOnUtc, before.AddSeconds(-1), after.AddSeconds(1));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // SeedDemo reads installedOn itself, so every caller that seeds the demo estate gets the same published moment: rows
    // with a top-level installedOn give version 1 that Published On and keep the bundle's Staged On at the seed moment;
    // rows without one publish at the seed moment, as before. A value that is not a date and time seeds nothing.
    [Fact]
    public void SeedDemoPublishesVersion1AtInstalledOnAndStagesItsBundleAtTheSeedMoment()
    {
        string folder = TestPaths.NewScratchFolder();
        try
        {
            DateTime installed = new(2026, 8, 1, 9, 0, 0, DateTimeKind.Utc);
            using (SqliteProductStore store = Open(Path.Combine(folder, "installed.db")))
            {
                JsonTreeNode rows = Js.With(DemoSeed.Rows, ("installedOn", JsonTreeNode.FromString("2026-08-01T09:00:00Z")));
                Assert.Equal(installed, ProductSeeding.InstalledOn(rows));
                SeedResult result = ProductSeeding.SeedDemo(store, DemoSeed.Catalog, DemoSeed.Preset, null, DemoSeed.Binding, rows, DemoSeed.ValidatedOn, DemoSeed.Start);
                Assert.Equal(1, result.VersionNumber);
                Assert.Equal(installed, PublishedOn(store));
                Assert.Equal(DemoSeed.Start, Assert.Single(store.SeedBundles("working-set")).StagedOnUtc);
            }

            using (SqliteProductStore store = Open(Path.Combine(folder, "today.db")))
            {
                Assert.Null(ProductSeeding.InstalledOn(DemoSeed.Rows));
                ProductSeeding.SeedDemo(store, DemoSeed.Catalog, DemoSeed.Preset, null, DemoSeed.Binding, DemoSeed.Rows, DemoSeed.ValidatedOn, DemoSeed.Start);
                Assert.Equal(DemoSeed.Start, PublishedOn(store));
                Assert.Equal(DemoSeed.Start, Assert.Single(store.SeedBundles("working-set")).StagedOnUtc);
            }

            using (SqliteProductStore store = Open(Path.Combine(folder, "typo.db")))
            {
                JsonTreeNode typo = Js.With(DemoSeed.Rows, ("installedOn", JsonTreeNode.FromString("the first of August")));
                InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => ProductSeeding.SeedDemo(store, DemoSeed.Catalog, DemoSeed.Preset, null, DemoSeed.Binding, typo, DemoSeed.ValidatedOn, DemoSeed.Start));
                Assert.Contains("installedOn", refused.Message, StringComparison.Ordinal);
                Assert.False(store.HasInForceVersion);
                Assert.Empty(store.SeedBundles("working-set"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // The development clock (Product:DevClock:DaysBack) sets the local server's clock back so the demo kit can make a
    // store whose rows read days old. Above 0 it runs only in Development, with the development sign-in on, over the
    // SQLite store, on loopback addresses with no trusted forwarding headers, and only from 0 to 30; the guard refuses
    // it before the host is built and again when it starts. The
    // local server's own arguments, as the demo kit passes them, take it.
    [Fact]
    public void TheDevClockRunsOnlyInDevelopmentWithTheDevSignInOnSqlite()
    {
        var development = new ClockEnvironment("Development");
        (string, string)[] local = { ("Product:DevIdentity:Enabled", "true"), ("Product:Store:Provider", "sqlite") };

        // Refused: another environment, the development sign-in off, the Azure SQL store, and a number outside 0 to 30.
        Assert.Contains("the environment is Production", Refused(new ClockEnvironment("Production"), local.Append((DevClock.DaysBackKey, "3")).ToArray()), StringComparison.Ordinal);
        Assert.Contains("the environment is Demo", Refused(new ClockEnvironment("Demo"), local.Append((DevClock.DaysBackKey, "3")).ToArray()), StringComparison.Ordinal);
        Assert.Contains("the development sign-in is off", Refused(development, ("Product:Store:Provider", "sqlite"), (DevClock.DaysBackKey, "3")), StringComparison.Ordinal);
        Assert.Contains("the development sign-in is off", Refused(development, ("Product:DevIdentity:Enabled", "false"), ("Product:Store:Provider", "sqlite"), (DevClock.DaysBackKey, "3")), StringComparison.Ordinal);
        Assert.Contains("the store is sqlserver", Refused(development, ("Product:DevIdentity:Enabled", "true"), ("Product:Store:Provider", "sqlserver"), (DevClock.DaysBackKey, "3")), StringComparison.Ordinal);
        // A server that is not a local run, refused by the clock's own guard (a host may register the clock without the
        // development sign-in's startup check): a public listen address, and trusted forwarding headers.
        string open = Refused(development, local.Append(("urls", "http://0.0.0.0:5080")).Append((DevClock.DaysBackKey, "3")).ToArray());
        Assert.Contains(DevClock.DaysBackKey + " is 3, but the server is not a local run.", open, StringComparison.Ordinal);
        Assert.Contains("listen on http://0.0.0.0:5080", open, StringComparison.Ordinal);
        Assert.Contains("is not a local run", Refused(development, local.Append(("urls", "http://127.0.0.1:5080")).Append(("FORWARDEDHEADERS_ENABLED", "true")).Append((DevClock.DaysBackKey, "3")).ToArray()), StringComparison.Ordinal);
        Assert.Equal(3, DevClockGuard.Validate(development, ClockSettings(local.Append(("urls", "http://127.0.0.1:5080")).Append((DevClock.DaysBackKey, "3")).ToArray())));
        foreach (string outside in new[] { "31", "-1", "3.5", "three", "+3", "1e1" })
        {
            Assert.Contains("must be a whole number from 0 to 30", Refused(development, local.Append((DevClock.DaysBackKey, outside)).ToArray()), StringComparison.Ordinal);
        }

        // Accepted: 0 or no setting anywhere (the real clock), and 1 to 30 on a local run.
        Assert.Equal(0, DevClockGuard.Validate(new ClockEnvironment("Production"), ClockSettings((DevClock.DaysBackKey, "0"))));
        Assert.Equal(0, DevClockGuard.Validate(new ClockEnvironment("Production"), ClockSettings()));
        Assert.Equal(1, DevClockGuard.Validate(development, ClockSettings(local.Append((DevClock.DaysBackKey, "1")).ToArray())));
        Assert.Equal(30, DevClockGuard.Validate(development, ClockSettings(local.Append((DevClock.DaysBackKey, "30")).ToArray())));
        var manual = new ManualClock(DateTime.UtcNow);
        Assert.Same(manual, DevClock.Over(manual, new ClockEnvironment("Production"), ClockSettings()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DevClock(manual, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DevClock(manual, 31));

        // The server refuses before the host is built.
        InvalidOperationException production = Assert.Throws<InvalidOperationException>(() => ProductServer.Build(new[] { "--environment=Production", DevClockArgument(3) }));
        Assert.Contains(DevClock.DaysBackKey + " is 3, but the environment is Production", production.Message, StringComparison.Ordinal);
        InvalidOperationException signedOut = Assert.Throws<InvalidOperationException>(() => ProductServer.Build(new[] { "--environment=Development", "--Product:Store:Provider=sqlite", DevClockArgument(3) }));
        Assert.Contains("the development sign-in is off", signedOut.Message, StringComparison.Ordinal);

        // A test host gets its settings after the program built it, and the startup check refuses them there.
        var hosted = new HostSettings { Environment = "Production", DevIdentity = false, Seed = false, Inventory = false };
        hosted.Settings[DevClock.DaysBackKey] = "3";
        Assert.Contains(DevClock.DaysBackKey + " is 3, but the environment is Production", StartupFailures.Messages(hosted), StringComparison.Ordinal);
        var withoutSignIn = new HostSettings { DevIdentity = false, Seed = false, Inventory = false };
        withoutSignIn.Settings[DevClock.DaysBackKey] = "3";
        Assert.Contains("the development sign-in is off", StartupFailures.Messages(withoutSignIn), StringComparison.Ordinal);

        // The local server's arguments (the demo kit's serverArgs in demo/kit/lib/local.mjs) with the clock 3 days back.
        string folder = TestPaths.NewScratchFolder();
        try
        {
            string[] arguments =
            {
                "--environment", "Development",
                "--urls", "http://127.0.0.1:5199",
                "--Product:DevIdentity:Enabled=true",
                "--Product:WebApp:Demo=true",
                "--Product:Directory:Mode=Demo",
                "--Product:Store:Provider=sqlite",
                "--Product:Store:Sqlite:ConnectionString=Data Source=" + Path.Combine(folder, "product.db"),
                DevClockArgument(3),
            };
            using (WebApplication app = ProductServer.Build(arguments))
            {
                DevClock clock = Assert.IsType<DevClock>(app.Services.GetRequiredService<IEngineClock>());
                Assert.Equal(3, clock.DaysBack);
                TimeSpan behind = DateTime.UtcNow - clock.UtcNow;
                Assert.InRange(behind, TimeSpan.FromDays(3) - TimeSpan.FromMinutes(1), TimeSpan.FromDays(3) + TimeSpan.FromMinutes(1));
            }

            // Without the setting the same arguments read the system clock itself.
            using (WebApplication app = ProductServer.Build(arguments.Take(arguments.Length - 1).ToArray()))
            {
                Assert.Same(SystemClock.Instance, app.Services.GetRequiredService<IEngineClock>());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestPaths.TryDelete(folder);
        }
    }

    // At DaysBack 3 the stamps the engine writes read three days before the clock it was given: an intake draft saved
    // through the MCP endpoint, as the demo director saves one, carries the engine's stamp (the Performed By stamp the
    // web app reads for "Last saved") and audit entries three days before the test clock, and moving the test clock
    // moves the server's clock with it.
    [Fact]
    public async Task TheDevClockMovesEveryStampBack()
    {
        var settings = new HostSettings();
        settings.Settings[DevClock.DaysBackKey] = "3";
        await using ProductTestHost host = ProductTestHost.Start(settings);

        DevClock clock = Assert.IsType<DevClock>(host.Get<IEngineClock>());
        Assert.Equal(3, clock.DaysBack);
        Assert.Equal(host.Clock.UtcNow.AddDays(-3), clock.UtcNow);

        IRecordStore records = host.Get<IRecordStore>();
        HashSet<string> audited = records.Query(RowQuery.For("audit-entry")).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        JsonNode saved = await host.Call(Personas.Priya, "save_intake_draft", "{\"title\":\"Depot key register\",\"need\":\"Keys go missing.\",\"proposedKindKey\":\"power-platform-app\"}");
        Assert.True(saved["ok"]!.GetValue<bool>(), saved.ToJsonString());
        string intake = saved["data"]!["recordId"]!.GetValue<string>();

        DateTime expected = host.Clock.UtcNow.AddDays(-3);
        StoredRow draft = records.Get("intake-request", intake)!;
        Assert.Equal(expected, Js.ParseMoment(draft.Text("engineCheckedOn")));
        StoredRow[] entries = records.Query(RowQuery.For("audit-entry")).Where(r => !audited.Contains(r.Id)).ToArray();
        Assert.Contains(entries, e => e.Text("rowId") == intake);
        Assert.All(entries, e => Assert.Equal(expected, Js.ParseMoment(e.Text("occurredOn"))));

        // The record read gives the same stamp as the draft's Performed By, the stamp the web app counts days from.
        JsonNode read = await host.Call(Personas.Priya, "get_intake_request", "{\"intakeRequestId\":\"" + intake + "\"}");
        Assert.True(read["ok"]!.GetValue<bool>(), read.ToJsonString());
        Assert.Equal(expected, Js.ParseMoment(FindStampedOn(read)));

        host.Clock.Advance(TimeSpan.FromHours(5));
        Assert.Equal(host.Clock.UtcNow.AddDays(-3), clock.UtcNow);
    }

    // The first performedBy.stampedOn in an answer.
    private static string? FindStampedOn(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject item:
                if (item["performedBy"] is JsonObject performed && performed["stampedOn"] is JsonValue stamp)
                {
                    return stamp.GetValue<string>();
                }

                foreach (KeyValuePair<string, JsonNode?> member in item)
                {
                    string? found = FindStampedOn(member.Value);
                    if (found != null)
                    {
                        return found;
                    }
                }

                return null;
            case JsonArray items:
                foreach (JsonNode? member in items)
                {
                    string? found = FindStampedOn(member);
                    if (found != null)
                    {
                        return found;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    private static string Refused(ClockEnvironment environment, params (string Key, string Value)[] values)
    {
        return Assert.Throws<InvalidOperationException>(() => DevClockGuard.Validate(environment, ClockSettings(values))).Message;
    }

    private static string DevClockArgument(int days)
    {
        return "--" + DevClock.DaysBackKey + "=" + days.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IConfiguration ClockSettings(params (string Key, string Value)[] values)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in values)
        {
            data[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(data).Build();
    }

    // Version 1's Published On, as the store keeps it on the Configuration Set Version row.
    private static DateTime? PublishedOn(SqliteProductStore store)
    {
        StoredRow version = Assert.Single(store.Query(RowQuery.For("configuration-set-version")), v => v.Number("versionNumber") == 1);
        return Js.ParseMoment(version.Text("publishedOn"));
    }

    private static int Run(Func<string[], TextWriter, int> command, string file, out string output, params string[] args)
    {
        using var writer = new StringWriter();
        int code = command(args.Concat(new[] { "--environment=Development", "--Product:Store:Provider=sqlite", "--Product:Store:Sqlite:ConnectionString=Data Source=" + file }).ToArray(), writer);
        output = writer.ToString();
        SqliteConnection.ClearAllPools();
        return code;
    }

    // The demo's role group bindings alone, as an install's client binding patch: the product roles bound to the
    // fictional groups, and nothing else.
    private static string BindingOnly(string folder)
    {
        JsonTreeNode demo = CanonicalJson.Parse(File.ReadAllText(TestPaths.DemoBinding, Encoding.UTF8));
        JsonTreeNode bindings = JsonTreeNode.CreateArray(Js.Items(demo, "bindingOperations").Where(o => Js.Text(o, "entity") == "role-group-binding"));
        string path = Path.Combine(folder, "client-binding.json");
        File.WriteAllText(path, Js.Write(bindings), new UTF8Encoding(false));
        return path;
    }

    private static async Task<string[]> Roles(ProductTestHost host, Persona persona)
    {
        HttpCall whoami = await host.Post("/api/whoami", persona, "{}");
        Assert.True(whoami.Status == 200, whoami.ToString());
        return whoami.Json!["data"]!["productRoles"]!.AsArray().Select(r => r!["roleKey"]!.GetValue<string>()).ToArray();
    }

    private static SqliteProductStore Open(string file)
    {
        return new SqliteProductStore(new SqliteStoreOptions { ConnectionString = "Data Source=" + file });
    }

    private static string Dump(string file)
    {
        using SqliteProductStore store = Open(file);
        string dump = store.Dump();
        SqliteConnection.ClearAllPools();
        return dump;
    }

    private static string Bundles(string file)
    {
        using SqliteProductStore store = Open(file);
        string text = string.Join("\n", store.SeedBundles("working-set").Select(b => b.ToString()));
        SqliteConnection.ClearAllPools();
        return text;
    }

    // Draft rows by ID, for the bundle reads.
    private sealed class Drafts : IRecordReader
    {
        private readonly Dictionary<string, StoredRow> _rows;

        public Drafts(params StoredRow[] rows)
        {
            _rows = rows.ToDictionary(r => r.Id, StringComparer.Ordinal);
        }

        public StoredRow? Get(string entity, string id)
        {
            return entity == "configuration-draft" && _rows.TryGetValue(id, out StoredRow? row) ? row : null;
        }

        public StoredRow? GetByKey(string entity, string key)
        {
            return null;
        }

        public IReadOnlyList<StoredRow> Query(RowQuery query)
        {
            return Array.Empty<StoredRow>();
        }
    }

    // A host environment by name, for the guard's direct checks.
    private sealed class ClockEnvironment : IHostEnvironment
    {
        public ClockEnvironment(string name)
        {
            EnvironmentName = name;
        }

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "Product.Azure.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
