using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Product.Azure.Host;
using Product.Azure.Host.Seeding;
using Product.Azure.Stores;
using Product.Azure.Stores.Sqlite;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend;
using Xunit;

namespace Product.Azure.Tests;

// The gap check in a demo (wave 4b review). With the directory mode Demo (a local run) the inventory is the demo's fictional
// inventory: the register's own components, the items of the claims, and the items of the demo inventory file. So
// run_gap_check answers instead of upstream_unavailable, the first run opens a claim for each new item of the file, and a
// second run opens none. The mode Off still binds no reader (DirectoryOptionsTests).
public sealed class DemoInventoryTests
{
    private const string NewFlow = "demo-flow-expense-copy";

    [Fact]
    public async Task InTheDemoModeTheGapCheckRunsAndASecondRunOpensNoNewClaim()
    {
        await using ProductTestHost host = ProductTestHost.Start(DemoMode(InventoryFile()));
        Assert.IsType<DemoInventoryReader>(host.Services.GetService<IInventoryReader>());

        JsonNode first = await host.Call(Personas.Mike, "run_gap_check");
        Assert.True(first["ok"]!.GetValue<bool>(), first.ToJsonString());
        JsonNode data = first["data"]!;
        Assert.Equal(DemoInventoryReader.AdminRoleUsedMarker, data["adminRoleUsed"]!.GetValue<string>());
        Assert.False(data["more"]!.GetValue<bool>());
        Assert.Equal("read", data["evidenceLevelKey"]!.GetValue<string>());
        Assert.Equal(new[] { "Expense reminder (copy)" }, data["newClaims"]!.AsArray().Select(c => c!["labelAsSeen"]!.GetValue<string>()).ToArray());
        Assert.Equal(Personas.EmilyId, data["newClaims"]![0]!["suggestedClaimant"]!["objectId"]!.GetValue<string>());

        // Every registered component of a covered kind is in the demo's inventory, so nothing vanished.
        Assert.Empty(data["vanished"]!.AsArray());
        Assert.True(data["itemsSeen"]!.GetValue<int>() > 1, data.ToJsonString());

        JsonNode second = await host.Call(Personas.Mike, "run_gap_check");
        Assert.True(second["ok"]!.GetValue<bool>(), second.ToJsonString());
        Assert.Empty(second["data"]!["newClaims"]!.AsArray());
        Assert.Empty(second["data"]!["vanished"]!.AsArray());
        Assert.Equal(data["itemsSeen"]!.GetValue<int>(), second["data"]!["itemsSeen"]!.GetValue<int>());
    }

    // The demo inventory pages by its own token, so a run with more pages than one continues where it stopped, and the
    // environment filter, which the fictional items cannot honor, is refused in plain words. A component an earlier page
    // saw never vanishes on the last page (the run's seen list holds component row IDs, wave 4b).
    [Fact]
    public async Task TheDemoInventoryPagesAndRefusesAnEnvironmentFilter()
    {
        HostSettings settings = DemoMode(InventoryFile());
        settings.Settings["Product:Directory:InventoryPageSize"] = "2";
        await using ProductTestHost host = ProductTestHost.Start(settings);

        JsonNode first = await host.Call(Personas.Mike, "run_gap_check");
        Assert.True(first["ok"]!.GetValue<bool>(), first.ToJsonString());
        Assert.True(first["data"]!["more"]!.GetValue<bool>(), first.ToJsonString());
        int seen = first["data"]!["itemsSeen"]!.GetValue<int>();
        int newClaims = first["data"]!["newClaims"]!.AsArray().Count;
        JsonNode page = first;
        while (page["data"]!["more"]!.GetValue<bool>())
        {
            string next = "{\"gapCheckRunId\":\"" + page["data"]!["gapCheckRunId"]!.GetValue<string>() + "\",\"skipToken\":\"" + page["data"]!["skipToken"]!.GetValue<string>() + "\"}";
            page = await host.Call(Personas.Mike, "run_gap_check", next);
            Assert.True(page["ok"]!.GetValue<bool>(), page.ToJsonString());
            seen += page["data"]!["itemsSeen"]!.GetValue<int>();
            newClaims += page["data"]!["newClaims"]!.AsArray().Count;
        }

        Assert.Equal(1, newClaims);
        // The components the first page stamped count as seen on the last page (OP-13 takes their row IDs), so none vanished.
        Assert.True(page["data"]!["vanished"]!.AsArray().Count == 0, page.ToJsonString());
        Assert.True(seen > 2);

        JsonNode filtered = await host.Call(Personas.Mike, "run_gap_check", "{\"environmentIds\":[\"field-ops-prod\"]}");
        Assert.False(filtered["ok"]!.GetValue<bool>());
        Assert.Equal("upstream_unavailable", filtered["error"]!["code"]!.GetValue<string>());
        Assert.Contains("has no environments to choose from", filtered["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // A file the setting names but the deployment lacks is reported on the run, never read half.
    [Fact]
    public async Task ANamedInventoryFileThatIsMissingIsReportedOnTheRun()
    {
        await using ProductTestHost host = ProductTestHost.Start(DemoMode(Path.Combine(TestPaths.NewScratchFolder(), "missing.json")));

        JsonNode run = await host.Call(Personas.Mike, "run_gap_check");

        Assert.Equal("upstream_unavailable", run["error"]!["code"]!.GetValue<string>());
        Assert.Contains("which is not in this deployment", run["error"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // The file keeps only what a demo may show: https links and fictional object IDs, the listed owners among them.
    [Fact]
    public void TheFileKeepsOnlyHttpsLinksAndFictionalObjectIds()
    {
        (var items, var absent, var listedOwners) = DemoInventoryReader.ReadFile("{\"items\":[{\"externalId\":\"a\",\"labelAsSeen\":\"A\",\"componentKindKey\":\"cloud-flow\",\"url\":\"http://flows.example.org/a\",\"suggestedClaimantObjectId\":\"11111111-2222-3333-4444-555555555555\"}],\"absent\":[\"b\"],"
            + "\"listedOwners\":{\"a\":\"" + Personas.EmilyId + "\",\"b\":\"11111111-2222-3333-4444-555555555555\",\"c\":\"not-an-object-id\",\"d\":7,\" e \":\" " + Personas.MikeId + " \"}}");

        InventoryItem item = Assert.Single(items);
        Assert.Equal("cloud-flow", item.SourceType);
        Assert.Null(item.Url);
        Assert.Null(item.SuggestedClaimantObjectId);
        Assert.Null(item.ListedOwnerObjectId);
        Assert.Equal(new[] { "b" }, absent);
        Assert.Equal(new[] { ("a", Personas.EmilyId), ("e", Personas.MikeId) }, listedOwners.OrderBy(o => o.Key, StringComparer.Ordinal).Select(o => (o.Key, o.Value)).ToArray());
        Assert.Throws<InvalidOperationException>(() => DemoInventoryReader.ReadFile("{\"items\":[{\"externalId\":\"a\"}]}"));
        Assert.Throws<InvalidOperationException>(() => DemoInventoryReader.ReadFile("{\"items\":[],\"listedOwners\":[\"a\"]}"));
        Assert.Empty(DemoInventoryReader.ReadFile("{\"items\":[]}").ListedOwners);
    }

    // The file's listed owners reach the item with that External Id, whether the register holds it (a component) or only
    // the file does, matched without case; a model-driven app never lists one, as the live reader has it; an item the map
    // does not name lists none.
    [Fact]
    public async Task TheFilesListedOwnersReachTheirItemsButNeverAModelDrivenApp()
    {
        const string canvas = "00000000-0000-0000-0000-000000000201";
        const string modelDriven = "00000000-0000-0000-0000-000000000202";
        string file = Path.Combine(TestPaths.NewScratchFolder(), "demo-inventory.json");
        File.WriteAllText(file, "{\"items\":[{\"externalId\":\"" + NewFlow + "\",\"componentKindKey\":\"cloud-flow\",\"labelAsSeen\":\"Expense reminder (copy)\"}],"
            + "\"listedOwners\":{\"" + canvas + "\":\"" + Personas.MikeId + "\",\"" + modelDriven + "\":\"" + Personas.MikeId + "\",\"" + NewFlow.ToUpperInvariant() + "\":\"" + Personas.EmilyId + "\"}}");
        await using ProductTestHost host = ProductTestHost.Start(DemoMode(file));
        var reader = Assert.IsType<DemoInventoryReader>(host.Services.GetService<IInventoryReader>());

        DirectoryAnswer<InventoryPage> page = reader.Query(DirectoryRig.Person(Personas.MikeId), DirectoryOptions.PowerPlatformEstate, null, null);

        Assert.True(page.Answered, page.Problem);
        var items = page.Value.Items.ToDictionary(i => i.ExternalId, StringComparer.Ordinal);
        Assert.Equal(Personas.MikeId, items[canvas].ListedOwnerObjectId);
        Assert.Equal("model-driven-app", items[modelDriven].ComponentKindKey);
        Assert.Null(items[modelDriven].ListedOwnerObjectId);
        Assert.Equal(Personas.EmilyId, items[NewFlow].ListedOwnerObjectId);
        Assert.All(items.Values.Where(i => i.ExternalId != canvas && i.ExternalId != NewFlow), i => Assert.Null(i.ListedOwnerObjectId));
    }

    // The demo's own inventory file lists owners for two flows (S-22.15): Send inspection reminders of Inspection Scheduler
    // lists a demo person who is not one of its owners, so the gap check finds it differs; Desk Booking calendar connector
    // lists Desk Booking's business owner, so it agrees. Each is checked at the run's moment, at or after the test's start
    // (a moment, never a day). Every other component lists no owner and keeps its seeded flag and date.
    [Fact]
    public async Task InTheDemoModeTheGapCheckComparesTheListedOwners()
    {
        const string inspectionScheduler = "00000000-0000-4000-8000-000000000511";
        const string deskBooking = "00000000-0000-4000-8000-000000001309";
        const string reminders = "00000000-0000-4000-8000-000000003000";
        const string calendar = "00000000-0000-4000-8000-000000003050";
        string shipped = Path.Combine(TestPaths.Adapter, "seed", "demo-inventory.json");
        Dictionary<string, string> listed = DemoInventoryReader.ReadFile(File.ReadAllText(shipped)).ListedOwners;
        Assert.True(listed.ContainsKey("flow-2b91d0") && listed.ContainsKey("flow-6d02b8"), "seed/demo-inventory.json lists the owners of flow-2b91d0 and flow-6d02b8 under listedOwners.");

        string database = Path.Combine(TestPaths.NewScratchFolder(), "product.db");
        using (var seeded = new SqliteProductStore(new SqliteStoreOptions { ConnectionString = ProductTestHost.ConnectionString(database), NewSeedId = RowIds.EntityCounter() }))
        {
            seeded.EnsureSchema();
            ProductSeeding.SeedDemo(seeded, DemoSeed.Catalog, DemoSeed.Preset, null, DemoSeed.Binding, ProductSeeding.ReadJson(Path.Combine(TestPaths.Adapter, "seed", "demo-estate.json")), DemoSeed.ValidatedOn);
        }

        HostSettings settings = DemoMode(shipped);
        settings.DatabaseFile = database;
        await using ProductTestHost host = ProductTestHost.Start(settings);
        IRecordStore records = host.Get<IRecordStore>();
        var before = records.Query(RowQuery.For("technical-component")).ToDictionary(c => c.Id, Compared, StringComparer.Ordinal);
        host.Clock.Advance(TimeSpan.FromMinutes(7));
        DateTime start = host.Clock.UtcNow;

        JsonNode page = await host.Call(Personas.Mike, "run_gap_check");
        Assert.True(page["ok"]!.GetValue<bool>(), page.ToJsonString());
        while (page["data"]!["more"]!.GetValue<bool>())
        {
            string next = "{\"gapCheckRunId\":\"" + page["data"]!["gapCheckRunId"]!.GetValue<string>() + "\",\"skipToken\":\"" + page["data"]!["skipToken"]!.GetValue<string>() + "\"}";
            page = await host.Call(Personas.Mike, "run_gap_check", next);
            Assert.True(page["ok"]!.GetValue<bool>(), page.ToJsonString());
        }

        JsonNode inspection = (await host.Call(Personas.Mike, "get_application_owners", "{\"businessApplicationId\":\"" + inspectionScheduler + "\"}"))["data"]!;
        JsonNode desk = (await host.Call(Personas.Mike, "get_application_owners", "{\"businessApplicationId\":\"" + deskBooking + "\"}"))["data"]!;
        Assert.True(inspection["microsoftOwnerDiffers"]!.GetValue<bool>(), inspection.ToJsonString());
        Assert.False(desk["microsoftOwnerDiffers"]!.GetValue<bool>(), desk.ToJsonString());
        Assert.True(Moment(inspection["ownerCheckedOn"]!.GetValue<string>()) >= start, inspection.ToJsonString());
        Assert.True(Moment(desk["ownerCheckedOn"]!.GetValue<string>()) >= start, desk.ToJsonString());

        // The listed owner differs from Inspection Scheduler's owners and is one of Desk Booking's.
        Assert.DoesNotContain(inspection["owners"]!.AsArray(), o => string.Equals(o!["principal"]?["objectId"]?.GetValue<string>(), listed["flow-2b91d0"], StringComparison.OrdinalIgnoreCase));
        Assert.Contains(desk["owners"]!.AsArray(), o => string.Equals(o!["principal"]?["objectId"]?.GetValue<string>(), listed["flow-6d02b8"], StringComparison.OrdinalIgnoreCase));

        // Wave 11: the run read Microsoft's agent registry after the Power Platform inventory, as the demo's inventory serves it. The package that names
        // Visit Report Agent's Entra agent identity matched that registered identity, and lists Visit Report Agent's
        // business owner, so it agrees; the registry lists no owner for Expense Assistant's registered agent, so the run
        // recorded that and opened its flagged-agent decision.
        Assert.Equal(new[] { DirectoryOptions.PowerPlatformEstate, DirectoryOptions.AgentRegistryEstate }, page["data"]!["estatesCovered"]!.AsArray().Select(e => e!.GetValue<string>()).ToArray());
        StoredRow identity = records.Query(RowQuery.For("technical-component")).Single(c => c.Text("externalId") == "agent-id-visit-report");
        StoredRow expenseAgent = records.Query(RowQuery.For("technical-component")).Single(c => c.Text("externalId") == "pkg-expense-assistant");
        Assert.False(identity.Flag("ownerDiffers"));
        Assert.True(Moment(identity.Text("ownerCheckedOn")!) >= start, identity.Id);
        Assert.False(identity.Flag("listedOwnerMissing"));
        Assert.True(Moment(identity.Text("lastSeenOn")!) >= start, identity.Id);
        Assert.True(expenseAgent.Flag("listedOwnerMissing"));
        Assert.True(Moment(expenseAgent.Text("listedOwnerCheckedOn")!) >= start, expenseAgent.Id);
        StoredRow flagged = Assert.Single(records.Query(RowQuery.For("decision")), d => d.Text("decisionType") == "flagged-agent" && d.Text("subjectApplication") == expenseAgent.Text("businessApplication"));
        Assert.Equal("proposed", flagged.Text("statusMeaning"));
        Assert.DoesNotContain(records.Query(RowQuery.For("claim")), c => c.Text("componentKind") == "microsoft-365-agent");

        // The two flows were compared at the run's moment; every other component is as seeded.
        foreach (StoredRow component in records.Query(RowQuery.For("technical-component")))
        {
            if (component.Id == reminders || component.Id == calendar)
            {
                Assert.Equal(component.Id == reminders, component.Flag("ownerDiffers"));
                Assert.True(Moment(component.Text("ownerCheckedOn")!) >= start, component.Id);
            }
            else if (component.Id == identity.Id || component.Id == expenseAgent.Id)
            {
                continue;
            }
            else if (before.TryGetValue(component.Id, out string? seeded))
            {
                Assert.True(seeded == Compared(component), component.Id + " changed its owner comparison: " + seeded + " to " + Compared(component));
            }
        }

        static string Compared(StoredRow component)
        {
            return (component.Column("ownerDiffers")?.ToString() ?? "absent") + " " + (component.Column("ownerCheckedOn")?.ToString() ?? "absent");
        }
    }

    // Wave 4b QA: with the directory mode Demo the owner check reads the demo's fictional directory, the states and leave
    // dates the store's principal references record, so "Check the owners" answers in a demo. The summary names the demo's
    // directory and never claims a live read of Entra; a disabled account the store records is a finding.
    [Fact]
    public async Task InTheDemoModeTheOwnerCheckReadsTheDemosFictionalDirectory()
    {
        await using ProductTestHost host = ProductTestHost.Start(DemoMode(InventoryFile()));
        Assert.IsType<DemoDirectoryReader>(host.Services.GetService<IDirectoryReader>());

        JsonNode check = await host.Call(Personas.Mike, "run_owner_check");
        Assert.True(check["ok"]!.GetValue<bool>(), check.ToJsonString());
        string summary = check["summary"]!.GetValue<string>();
        Assert.Contains("checked in the demo's fictional directory", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("Entra", summary, StringComparison.Ordinal);
        Assert.True(check["data"]!["principalsChecked"]!.GetValue<int>() > 0, check.ToJsonString());
        Assert.All(check["data"]!["findings"]!.AsArray(), f => Assert.False(f!["directoryState"]!.GetValue<string>() == "enabled" && f["leavesOn"] == null, "An enabled owner with no leave date is not a finding: " + f.ToJsonString()));
    }

    private static DateTime Moment(string text)
    {
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture).UtcDateTime;
    }

    // A local run: Development, the development identity, the directory mode Demo, no test inventory.
    private static HostSettings DemoMode(string file)
    {
        var settings = new HostSettings { Inventory = false };
        settings.Settings["Product:Directory:Mode"] = "Demo";
        settings.Settings["Product:Directory:DemoInventoryFile"] = file;
        return settings;
    }

    // A demo inventory file with one item no application holds.
    private static string InventoryFile()
    {
        string file = Path.Combine(TestPaths.NewScratchFolder(), "demo-inventory.json");
        File.WriteAllText(file, "{\"items\":[{\"externalId\":\"" + NewFlow + "\",\"componentKindKey\":\"cloud-flow\",\"labelAsSeen\":\"Expense reminder (copy)\",\"targetAsSeen\":\"Default environment\",\"suggestedClaimantObjectId\":\"" + Personas.EmilyId + "\",\"url\":\"https://flows.example.org/default/" + NewFlow + "\"}]}");
        return file;
    }
}
