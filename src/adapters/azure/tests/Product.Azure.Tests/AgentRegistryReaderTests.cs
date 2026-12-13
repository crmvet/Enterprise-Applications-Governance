using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Product.Azure.Host;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend;
using Xunit;

namespace Product.Azure.Tests;

// Wave 11 (C-104): Microsoft's agent registry as the gap check's second estate, read by AgentRegistryReader over recorded,
// fictional Agent 365 Package Management API responses on Microsoft Graph with a fake token source: what it asks for (the
// whole list by its next page links, sorted by package ID, and the details of one slice of the page size), how it maps an
// agent (package ID, agent identity, app ID, the first person among its owners, whether any owner is listed, unknown when
// a detail cannot be read), how it answers in plain words (the role, the permission and the licence), that it reads only
// once turned on and only for a person, and that the gap check on the local server reads it with a short skip token and
// stores no owner list. No tenant, no network.
public sealed class AgentRegistryReaderTests
{
    private const string Packages = AgentRegistryReader.PackagesUrl;
    private const string AiAdministrator = "d2562ede-74db-457e-a7b6-544e236ebb61";
    private const string Registry = DirectoryOptions.AgentRegistryEstate;
    private const string Expense = "00000000-0000-4000-8000-000000000901";
    private const string Leave = "00000000-0000-4000-8000-000000000902";
    private const string Shift = "00000000-0000-4000-8000-000000000903";
    private const string ListedPerson = "00000000-0000-4000-8000-0000000009b1";
    private const string OwningGroup = "00000000-0000-4000-8000-0000000009c1";

    private static readonly BackendCaller Admin = DirectoryRig.Person(Personas.MikeId, AiAdministrator);

    private static DirectoryOptions TurnedOn(int pageSize = 25)
    {
        return new DirectoryOptions
        {
            Mode = DirectoryReadMode.Live,
            InventoryEstateKeys = new[] { DirectoryOptions.PowerPlatformEstate, Registry },
            AgentRegistryPageSize = pageSize,
        };
    }

    // One call reads the whole list, both Graph pages (the second behind a skip token of more than 500 characters), sorts
    // it by package ID and reads the details of its slice only.
    [Fact]
    public void TheRegistryReaderReadsTheWholeListInPackageOrderAndTheSlicesDetails()
    {
        using DirectoryRig rig = DirectoryRig.Create(RecordedHttpHandler.Create(), TurnedOn());

        InventoryPage page = Answer(rig.Registry.Query(Admin, Registry, null, null));

        Assert.Equal(new[] { Expense, Leave, Shift }, page.Items.Select(i => i.ExternalId).ToArray());
        Assert.Null(page.NextSkipToken);
        Assert.Equal(0, page.OwnersNotRead);
        Assert.Equal("AI administrator", page.AdminRoleUsed);

        // Every agent is of the registry's kind and source type, and links the registry's page.
        Assert.All(page.Items, i =>
        {
            Assert.Equal(EngineKeys.AgentRegistryComponentKind, i.ComponentKindKey);
            Assert.Equal(AgentRegistryReader.SourceType, i.SourceType);
            Assert.Equal(AgentRegistryReader.RegistryPageUrl, i.Url);
        });

        // A person and a group own the first agent: the person is the listed owner, and an owner is listed.
        InventoryItem expense = page.Items[0];
        Assert.Equal(("Fixture expense helper", "Copilot Studio"), (expense.LabelAsSeen, expense.TargetAsSeen));
        Assert.Equal(("00000000-0000-4000-8000-000000000911", "00000000-0000-4000-8000-000000000921"), (expense.AgentIdentityId, expense.AppId));
        Assert.Equal((ListedPerson, ListedPerson, (bool?)true), (expense.ListedOwnerObjectId, expense.SuggestedClaimantObjectId, expense.ListsOwner));

        // The registry lists no owner for the second agent.
        InventoryItem leave = page.Items[1];
        Assert.Equal(((string?)null, (bool?)false), (leave.ListedOwnerObjectId, leave.ListsOwner));
        Assert.Null(leave.AgentIdentityId);

        // A group alone owns the third: an owner is listed, and no person is.
        InventoryItem shift = page.Items[2];
        Assert.Equal(((string?)null, (bool?)true), (shift.ListedOwnerObjectId, shift.ListsOwner));
        Assert.Equal("Fixture organization", shift.TargetAsSeen);

        // The list's two pages and each agent's detail once, all GET, all on the Graph host, all recorded.
        SeenRequest[] requests = rig.Handler.Requests.ToArray();
        Assert.All(requests, r => Assert.True(r.Recorded && r.Method == "GET" && r.Url.StartsWith(Packages, StringComparison.Ordinal), r.ToString()));
        Assert.Equal(5, requests.Length);
        Assert.Equal(3, requests.Count(r => Uri.UnescapeDataString(r.Url).StartsWith(Packages + "/", StringComparison.Ordinal)));
        Assert.Contains(requests, r => Uri.UnescapeDataString(r.Url).Length > 500 + Packages.Length);
        Assert.All(requests, r => Assert.StartsWith("Bearer " + FakeTokenSource.GraphToken, r.Authorization, StringComparison.Ordinal));
    }

    // A slice of the page size, continued by offset to the end: each call reads the whole list again and the details of
    // its own slice only, and its token is the offset alone, however long Graph's own skip token is (review of wave 11).
    [Fact]
    public void ASliceOfThePageSizeContinuesByOffsetToTheEnd()
    {
        using DirectoryRig rig = DirectoryRig.Create(RecordedHttpHandler.Create(), TurnedOn(pageSize: 1));

        InventoryPage one = Answer(rig.Registry.Query(Admin, Registry, null, null));
        InventoryPage two = Answer(rig.Registry.Query(Admin, Registry, null, one.NextSkipToken));
        InventoryPage three = Answer(rig.Registry.Query(Admin, Registry, null, two.NextSkipToken));

        Assert.Equal(Expense, Assert.Single(one.Items).ExternalId);
        Assert.Equal(("1", "2"), (one.NextSkipToken, two.NextSkipToken));
        Assert.Equal(Leave, Assert.Single(two.Items).ExternalId);
        Assert.Equal(Shift, Assert.Single(three.Items).ExternalId);
        Assert.Null(three.NextSkipToken);
        Assert.Equal(3, rig.Handler.Requests.Count(r => Uri.UnescapeDataString(r.Url).StartsWith(Packages + "/", StringComparison.Ordinal)));
        Assert.Equal(6, rig.Handler.Requests.Count(r => !Uri.UnescapeDataString(r.Url).StartsWith(Packages + "/", StringComparison.Ordinal)));
    }

    // A detail that answers 403 leaves that agent's owner state unknown for this run, never "no owner": the page goes on
    // with the agent in it, and counts the detail it could not read.
    [Fact]
    public void ADetailThatAnswers403LeavesItsAgentsOwnerStateUnknown()
    {
        using DirectoryRig rig = DirectoryRig.Create(
            RecordedHttpHandler.Create(RecordedHttpHandler.Exchange("GET", Packages + "/" + Leave, (403, "{\"error\":{\"code\":\"Forbidden\",\"message\":\"Fictional.\"}}", null))),
            TurnedOn());

        InventoryPage page = Answer(rig.Registry.Query(Admin, Registry, null, null));

        Assert.Equal(new[] { Expense, Leave, Shift }, page.Items.Select(i => i.ExternalId).ToArray());
        Assert.Equal(1, page.OwnersNotRead);
        InventoryItem leave = page.Items[1];
        Assert.Equal(((bool?)null, (string?)null), (leave.ListsOwner, leave.ListedOwnerObjectId));
        Assert.Equal("Fixture leave helper", leave.LabelAsSeen);
        Assert.Equal((bool?)true, page.Items[0].ListsOwner);
    }

    // The owner entries (review of wave 11): any entry lists an owner, even one the reader cannot read; the listed owner is
    // the first entry that reads as a person with an object ID; and owners the detail does not give as a list are unknown,
    // never "no owner".
    [Fact]
    public void AnyOwnerEntryListsAnOwnerAndOnlyAPersonWithAnObjectIdIsTheListedOwner()
    {
        var package = new JsonObject { ["id"] = Expense, ["displayName"] = "Fixture expense helper" };
        InventoryItem Of(string? owners) => AgentRegistryReader.ItemOf(package, owners == null ? new JsonObject() : (JsonObject)JsonNode.Parse("{\"owners\":" + owners + "}")!);

        Assert.Equal((bool?)false, Of("[]").ListsOwner);
        Assert.Equal(((bool?)true, (string?)null), (Of("[{}]").ListsOwner, Of("[{}]").ListedOwnerObjectId));
        Assert.Equal(((bool?)true, (string?)null), (Of("[\"not an entry\"]").ListsOwner, Of("[\"not an entry\"]").ListedOwnerObjectId));
        InventoryItem mixed = Of("[{\"resourceType\":\"group\",\"resourceId\":\"" + OwningGroup + "\"},{\"resourceType\":\"user\",\"resourceId\":\"not-an-object-id\"},{\"resourceType\":\"User\",\"resourceId\":\"" + ListedPerson + "\"}]");
        Assert.Equal(((bool?)true, ListedPerson), (mixed.ListsOwner, mixed.ListedOwnerObjectId));
        Assert.Equal(ListedPerson, Of("[{\"@odata.type\":\"#microsoft.graph.user\",\"id\":\"" + ListedPerson + "\"}]").ListedOwnerObjectId);
        Assert.Null(Of("\"someone\"").ListsOwner);
        Assert.Null(Of("{\"value\":[]}").ListsOwner);
        Assert.Null(Of(null).ListsOwner);
        Assert.Null(AgentRegistryReader.ItemOf(package, null).ListsOwner);
    }

    // Refusals in plain words: the role, the permission and the licence; a refusal that names the licence says so alone; a
    // token Graph does not accept; and no registry at the address.
    [Theory]
    [InlineData(403, "{\"error\":{\"code\":\"Forbidden\",\"message\":\"Fictional: the caller lacks a required role.\"}}", "AI Administrator or Global Administrator", "CopilotPackages.Read.All")]
    [InlineData(403, "{\"error\":{\"code\":\"Forbidden\",\"message\":\"Fictional: this tenant has no Microsoft Agent 365 license.\"}}", "needs a Microsoft Agent 365 licence", "compare_inventory_list")]
    [InlineData(401, "{\"error\":{\"code\":\"InvalidAuthenticationToken\",\"message\":\"Fictional.\"}}", "did not accept the exchanged token", "InvalidAuthenticationToken")]
    [InlineData(404, "{\"error\":{\"code\":\"ResourceNotFound\",\"message\":\"Fictional.\"}}", "has no agent registry at this address", "404")]
    public void TheRegistryAnswersInPlainWords(int status, string body, string says, string alsoSays)
    {
        using DirectoryRig rig = DirectoryRig.Create(RecordedHttpHandler.Only(RecordedHttpHandler.Exchange("GET", Packages, (status, body, null))), TurnedOn());

        DirectoryAnswer<InventoryPage> page = rig.Registry.Query(DirectoryRig.Person(Personas.MikeId), Registry, null, null);

        Assert.False(page.Answered);
        Assert.Contains(says, page.Problem, StringComparison.Ordinal);
        Assert.Contains(alsoSays, page.Problem, StringComparison.Ordinal);
        if (status == 403 && says.StartsWith("AI", StringComparison.Ordinal))
        {
            Assert.Contains("Your token names neither role", page.Problem, StringComparison.Ordinal);
            Assert.Contains("Microsoft Agent 365 licence", page.Problem, StringComparison.Ordinal);
        }
    }

    // The registry is read only once this server is set to read it, only for a person, over the whole registry, and only
    // through a link on the Graph host and the packages path: anything else is refused before a token is asked for.
    [Fact]
    public void TheRegistryIsReadOnlyWhenTurnedOnForAPersonAndOnTheGraphHost()
    {
        using DirectoryRig off = DirectoryRig.Create(RecordedHttpHandler.Create());
        DirectoryAnswer<InventoryPage> notOn = off.Registry.Query(Admin, Registry, null, null);
        Assert.False(notOn.Answered);
        Assert.Contains("does not read Microsoft's agent registry", notOn.Problem, StringComparison.Ordinal);
        Assert.Contains("InventoryEstateKeys", notOn.Problem, StringComparison.Ordinal);
        Assert.False(off.Registry.ReadsEstate(Registry));
        Assert.False(off.Live.ReadsEstate(Registry));
        Assert.True(off.Live.ReadsEstate(DirectoryOptions.PowerPlatformEstate));
        Assert.Empty(off.Handler.Requests);
        Assert.Empty(off.Tokens.Asked);

        using DirectoryRig rig = DirectoryRig.Create(RecordedHttpHandler.Create(), TurnedOn());
        Assert.True(rig.Registry.ReadsEstate(Registry));
        Assert.True(rig.Live.ReadsEstate(Registry));
        Assert.False(rig.Registry.ReadsEstate(DirectoryOptions.PowerPlatformEstate));
        BackendCaller agent = new(Personas.MikeId, PrincipalKind.AgentIdentity, Personas.ClaudeCode, Array.Empty<string>(), Array.Empty<string>());
        foreach ((DirectoryAnswer<InventoryPage> refused, string says) in new[]
        {
            (rig.Registry.Query(agent, Registry, null, null), "Only a person reads Microsoft's agent registry"),
            (rig.Registry.Query(Admin, Registry, new[] { "field-ops-prod" }, null), "has no environments to choose from"),
            (rig.Registry.Query(Admin, DirectoryOptions.PowerPlatformEstate, null, null), "reads only the estate"),
            (rig.Registry.Query(Admin, Registry, null, "0|https://evil.example.org/v1.0/copilot/admin/catalog/packages"), "not one the agent registry reader returned"),
            (rig.Registry.Query(Admin, Registry, null, "-1"), "not one the agent registry reader returned"),
            (rig.Registry.Query(Admin, Registry, null, "99999999999"), "not one the agent registry reader returned"),
            (rig.Registry.Query(Admin, Registry, null, "not-a-token"), "not one the agent registry reader returned"),
            (rig.Inventory.Query(Admin, Registry, null, null), "does not hold Microsoft's agent registry"),
        })
        {
            Assert.False(refused.Answered);
            Assert.Contains(says, refused.Problem, StringComparison.Ordinal);
        }

        Assert.Empty(rig.Handler.Requests);
        Assert.Empty(rig.Tokens.Asked);

        // A next page link Graph sends to another address stops the read, and no token goes there.
        using DirectoryRig moved = DirectoryRig.Create(
            RecordedHttpHandler.Only(RecordedHttpHandler.Exchange("GET", Packages, (200, "{\"value\":[],\"@odata.nextLink\":\"https://evil.example.org/v1.0/copilot/admin/catalog/packages?$skiptoken=x\"}", null))),
            TurnedOn());
        DirectoryAnswer<InventoryPage> stopped = moved.Registry.Query(Admin, Registry, null, null);
        Assert.False(stopped.Answered);
        Assert.Contains("next page link to another address", stopped.Problem, StringComparison.Ordinal);
        Assert.Single(moved.Handler.Requests);
    }

    // The live reader sends the registry's estate to the registry reader and every other estate to the Power Platform
    // inventory.
    [Fact]
    public void TheLiveReaderSendsEachEstateToItsReader()
    {
        using DirectoryRig rig = DirectoryRig.Create(RecordedHttpHandler.Create(), TurnedOn());

        InventoryPage registry = Answer(rig.Live.Query(Admin, Registry, null, null));
        InventoryPage platform = Answer(rig.Live.Query(DirectoryRig.Person(Personas.MikeId, "11648597-926c-4cf3-9c36-bcebb0ba8dcc"), DirectoryOptions.PowerPlatformEstate, null, null));

        Assert.All(registry.Items, i => Assert.Equal(EngineKeys.AgentRegistryComponentKind, i.ComponentKindKey));
        Assert.DoesNotContain(platform.Items, i => i.ComponentKindKey == EngineKeys.AgentRegistryComponentKind);
        Assert.Contains(rig.Handler.Requests, r => r.Method == "POST");
        Assert.Contains(rig.Handler.Requests, r => r.Method == "GET" && r.Url.StartsWith(Packages, StringComparison.Ordinal));
    }

    // The local server with live reads and the registry turned on: run_gap_check over the registry reads every page, opens
    // a claim of the registry's kind for each agent the register lacks, with the registry's link, and stores neither the
    // person nor the group the registry lists as owners, nor an agent's identity or app ID. A run that names no estates
    // reads the registry, then the Power Platform inventory. Without the setting the default run reads the inventory alone.
    [Fact]
    public async Task TheGapCheckReadsTheRegistryOnceTurnedOnAndStoresNoOwnerList()
    {
        var tokens = new FakeTokenSource();
        RecordedHttpHandler handler = RecordedHttpHandler.Create();
        HostSettings settings = DirectoryReadTests.Live(handler, tokens);
        settings.Settings["Product:Directory:InventoryEstateKeys:0"] = DirectoryOptions.PowerPlatformEstate;
        settings.Settings["Product:Directory:InventoryEstateKeys:1"] = Registry;
        settings.Settings["Product:Directory:AgentRegistryPageSize"] = "1";
        await using ProductTestHost host = ProductTestHost.Start(settings);
        Assert.IsType<LiveInventoryReader>(host.Services.GetService<IInventoryReader>());

        // One agent a call, to the end: Graph's skip token is over 500 characters, the tool's stays well inside its 500.
        JsonNode page = await host.Call(Personas.Mike, "run_gap_check", "{\"estateKeys\":[\"" + Registry + "\"]}");
        Assert.True(page["ok"]!.GetValue<bool>(), page.ToJsonString());
        int claims = page["data"]!["newClaims"]!.AsArray().Count;
        int calls = 1;
        while (page["data"]!["more"]!.GetValue<bool>())
        {
            string token = page["data"]!["skipToken"]!.GetValue<string>();
            Assert.True(token.Length <= 500, token.Length + " characters");
            page = await host.Call(Personas.Mike, "run_gap_check", "{\"estateKeys\":[\"" + Registry + "\"],\"gapCheckRunId\":\"" + page["data"]!["gapCheckRunId"]!.GetValue<string>() + "\",\"skipToken\":\"" + token + "\"}");
            Assert.True(page["ok"]!.GetValue<bool>(), page.ToJsonString());
            claims += page["data"]!["newClaims"]!.AsArray().Count;
            calls++;
        }

        Assert.Equal((3, 3), (claims, calls));
        Assert.Equal(0, page["data"]!["ownersNotRead"]!.GetValue<int>());
        Assert.Empty(page["data"]!["noListedOwner"]!.AsArray());
        IRecordStore records = host.Get<IRecordStore>();
        var opened = records.Query(RowQuery.For("claim")).Where(c => c.Text("componentKind") == EngineKeys.AgentRegistryComponentKind).ToList();
        Assert.Equal(new[] { Expense, Leave, Shift }, opened.Select(c => c.Text("externalId")).OrderBy(i => i, StringComparer.Ordinal).ToArray());
        Assert.All(opened, c => Assert.Equal(AgentRegistryReader.RegistryPageUrl, c.Text("url")));
        string stored = string.Join("\n", records.Query(RowQuery.For("claim")).Select(c => c.Columns.ToString()))
            + string.Join("\n", records.Query(RowQuery.For("technical-component")).Select(c => c.Columns.ToString()));
        foreach (string never in new[] { OwningGroup, "00000000-0000-4000-8000-000000000911", "00000000-0000-4000-8000-000000000921" })
        {
            Assert.DoesNotContain(never, stored, StringComparison.OrdinalIgnoreCase);
        }

        // The person the registry lists stays only as the suggested claimant of the unregistered agent's claim (C-086).
        Assert.Equal(ListedPerson, opened.Single(c => c.Text("externalId") == Expense).Text("suggestedClaimant"));

        // A run that names no estates reads the Power Platform inventory first (the estate list's order), then the registry.
        JsonNode both = await host.Call(Personas.Mike, "run_gap_check");
        Assert.True(both["ok"]!.GetValue<bool>(), both.ToJsonString());
        Assert.Equal(new[] { DirectoryOptions.PowerPlatformEstate, Registry }, both["data"]!["estatesCovered"]!.AsArray().Select(e => e!.GetValue<string>()).ToArray());
    }

    private static T Answer<T>(DirectoryAnswer<T> answer)
    {
        Assert.True(answer.Answered, answer.Problem);
        return answer.Value;
    }
}
