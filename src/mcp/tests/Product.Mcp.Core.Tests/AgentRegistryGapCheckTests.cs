using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Wave 11 (C-104; document 23, P06 step 9): Microsoft's agent registry is a second estate of the gap check. A run that
// names no estates reads only the estates the server reads; an agent matches by package ID, then agent identity, then
// app ID; an unregistered agent opens a claim; a registered agent the registry lists without an owner gets Listed Owner
// Missing and its date on its component, the registry-no-owner flag on list_agents with Microsoft's link as a
// restricted-read link, and one flagged-agent decision for the AI lead. Nothing stores an owner list, an agent identity or
// an app ID, and nothing changes an owner in Microsoft's registry. Every ID below is a fictional test value.
public sealed class AgentRegistryGapCheckTests
{
    private const string Admin = McpHarness.TokenAdmin;
    private const string Registry = EngineKeys.AgentRegistryEstate;
    private const string AgentKind = EngineKeys.AgentRegistryComponentKind;
    private const string Agent = "00000000-0000-4000-8000-000000000903";
    private const string AgentComponent = "00000000-0000-4000-8000-000000000904";
    private const string IdentityComponent = "00000000-0000-4000-8000-000000000905";
    private const string Package = "00000000-0000-4000-8000-000000000901";
    private const string Identity = "00000000-0000-4000-8000-000000000911";
    private const string AppId = "00000000-0000-4000-8000-000000000921";
    private const string Stranger = "00000000-0000-4000-8000-0000000009f1";
    private const string RegistryLink = "https://admin.microsoft.com/#/agents/all/registry";
    private const string IdentityLink = "https://entra.example.org/agents/fixture-identity";

    private static InventoryItem Package_(string id, bool? listsOwner, string? listedOwner = null, string? identity = null, string? app = null, string label = "Fixture expense helper")
    {
        return new InventoryItem(id, "agent-registry-package", label, "Copilot Studio", AgentKind, listedOwner, RegistryLink, listedOwner, identity, app, listsOwner);
    }

    // A registered agent with one component of the registry's kind and one Entra agent identity.
    private static McpHarness WithAgent(string? agentUrl = RegistryLink)
    {
        McpHarness h = McpHarness.Create();
        h.Store.Seed("business-application", "{\"name\":\"Fixture expense helper\",\"recordNumber\":\"APP-0009\",\"purpose\":\"Helps staff file expense claims\",\"applicationKind\":\"agent\","
            + "\"portfolio\":\"" + McpHarness.Portfolio + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-2\",\"lifecycleStage\":\"build\","
            + "\"usesAi\":true,\"agreedAutonomyLevel\":\"assist\",\"configurationSetVersion\":1}", id: Agent);
        h.Store.Seed("owner-assignment", "{\"businessApplication\":\"" + Agent + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + McpHarness.Owner + "\",\"isDeputy\":false,\"startOn\":\"2026-11-01\"}", id: "00000000-0000-4000-8000-000000000906");
        h.Store.Seed("technical-component", "{\"businessApplication\":\"" + Agent + "\",\"componentKind\":\"" + AgentKind + "\",\"linkKind\":\"entra-object\",\"externalId\":\"" + Package + "\","
            + (agentUrl == null ? string.Empty : "\"url\":\"" + agentUrl + "\",") + "\"labelAsSeen\":\"Fixture expense helper\"}", id: AgentComponent);
        h.Store.Seed("technical-component", "{\"businessApplication\":\"" + Agent + "\",\"componentKind\":\"entra-agent-identity\",\"linkKind\":\"entra-object\",\"externalId\":\"" + Identity + "\","
            + "\"url\":\"" + IdentityLink + "\",\"labelAsSeen\":\"Fixture expense helper identity\"}", id: IdentityComponent);
        return h;
    }

    private static JsonTreeNode RunRegistry(McpHarness h, string extra = "")
    {
        return McpHarness.Data(h.Ok(Admin, "run_gap_check", "{\"estateKeys\":[\"" + Registry + "\"]" + extra + "}"));
    }

    private static string? Column(McpHarness h, string id, string column)
    {
        JsonTreeNode? value = h.Store.Get("technical-component", id)!.Column(column);
        return value == null || value.Kind == JsonTreeKind.Null ? null : value.Kind == JsonTreeKind.String ? value.GetString() : Js.Write(value);
    }

    private static JsonTreeNode[] FlaggedDecisions(McpHarness h)
    {
        return h.Store.Query(RowQuery.For("decision")).Where(d => d.Text("decisionType") == EngineKeys.FlaggedAgentDecisionType && d.Text("subjectApplication") == Agent).Select(d => d.Columns).ToArray();
    }

    // An install that has not turned the registry on reads the Power Platform inventory alone when no estate is named, as
    // before; once the server reads the registry, the same run reads both, in the estate list's order (the Power Platform
    // inventory first), one estate after the other.
    [Fact]
    public void ARunThatNamesNoEstatesReadsOnlyTheEstatesTheServerReads()
    {
        McpHarness h = McpHarness.Create();

        JsonTreeNode before = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{}"));

        Assert.Equal(new[] { "power-platform-inventory" }, h.Inventory.Asked.ToArray());
        Assert.Equal(new[] { "power-platform-inventory" }, Js.Strings(before, "estatesCovered").ToArray());
        Assert.Equal("false", McpHarness.Text(before, "more"));

        h.Inventory.Asked.Clear();
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: true) };
        JsonTreeNode first = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{}"));
        Assert.Equal(new[] { "power-platform-inventory", Registry }, Js.Strings(first, "estatesCovered").ToArray());
        Assert.Equal("true", McpHarness.Text(first, "more"));
        JsonTreeNode second = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{\"gapCheckRunId\":\"" + McpHarness.Text(first, "gapCheckRunId") + "\",\"skipToken\":\"" + McpHarness.Text(first, "skipToken") + "\"}"));
        Assert.Equal("false", McpHarness.Text(second, "more"));
        Assert.Equal(new[] { "power-platform-inventory", Registry }, h.Inventory.Asked.ToArray());

        // An estate named on purpose that the server cannot read says so.
        h.Inventory.RegistryItems = null;
        h.Fails(Admin, "run_gap_check", "{\"estateKeys\":[\"" + Registry + "\"]}", McpErrorCodes.UpstreamUnavailable);
    }

    // The registry lists no owner, no person and no group, for a registered agent: the run records that and when it read
    // it, never an owner list, flags the agent on list_agents with Microsoft's link (restricted read: the reader role gets
    // the flag without it), and opens one proposed flagged-agent decision. A second run opens none; once the registry lists
    // an owner, a group here, the flag goes.
    [Fact]
    public void AnAgentTheRegistryListsWithoutAnOwnerIsFlaggedAndGetsOneDecision()
    {
        McpHarness h = WithAgent();
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: false) };

        JsonTreeNode run = RunRegistry(h);

        Assert.Equal("1", McpHarness.Text(run, "lastSeenUpdated"));
        Assert.Empty(Js.Items(run, "newClaims"));
        JsonTreeNode ownerless = Assert.Single(Js.Items(run, "noListedOwner"));
        Assert.Equal((AgentComponent, Agent, "true"), (McpHarness.Text(ownerless, "technicalComponentId"), McpHarness.Text(ownerless, "businessApplicationId"), McpHarness.Text(ownerless, "decisionOpened")));
        Assert.Equal("true", Column(h, AgentComponent, "listedOwnerMissing"));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(Column(h, AgentComponent, "listedOwnerCheckedOn")));
        Assert.Null(Column(h, AgentComponent, "ownerDiffers"));
        Assert.Null(Column(h, AgentComponent, "ownerCheckedOn"));
        Assert.Null(Column(h, IdentityComponent, "listedOwnerMissing"));

        JsonTreeNode decision = Assert.Single(FlaggedDecisions(h));
        Assert.Equal(McpHarness.Text(ownerless, "flaggedDecisionId"), h.Store.Query(RowQuery.For("decision")).Single(d => d.Text("decisionType") == EngineKeys.FlaggedAgentDecisionType).Id);
        Assert.Equal("proposed", Js.Text(decision, "statusMeaning"));
        Assert.Equal("business-application", Js.Text(decision, "subjectKind"));
        Assert.Contains("Microsoft's agent registry lists without an owner", Js.Text(decision, "statement"), StringComparison.Ordinal);
        Assert.Contains("never changes an owner in Microsoft's registry", Js.Text(decision, "context"), StringComparison.Ordinal);
        Assert.Null(Js.Text(decision, "outcome"));
        Assert.EndsWith("Microsoft's agent registry lists no owner for 1 agent; 1 flagged-agent decision is opened for the AI lead.", McpHarness.Text(h.Envelopes.Last(e => e.Tool == "run_gap_check").Envelope, "summary"), StringComparison.Ordinal);

        // list_agents: the flag, its link for a role that reads tool links, and none for the reader role.
        JsonTreeNode Flag(string token) => Js.Items(Assert.Single(Js.Items(McpHarness.Data(h.Ok(token, "list_agents", "{}")), "items")), "flags").Single(f => McpHarness.Text(f, "kind") == "registry-no-owner");
        JsonTreeNode asOwner = Flag(McpHarness.TokenOwner);
        Assert.Equal("Microsoft's agent registry lists no owner for Fixture expense helper.", McpHarness.Text(asOwner, "label"));
        Assert.Equal(RegistryLink, McpHarness.Text(asOwner, "evidenceUrl"));
        Assert.Equal("null", McpHarness.Text(Flag(McpHarness.TokenReader), "evidenceUrl"));
        JsonTreeNode agent = Assert.Single(Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenReader, "list_agents", "{\"flaggedOnly\":true}")), "items"));
        Assert.Contains(Js.Items(agent, "flags"), f => McpHarness.Text(f, "kind") == "flagged-decision-open");

        // A second run finds the decision open and opens none.
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        JsonTreeNode again = RunRegistry(h);
        JsonTreeNode still = Assert.Single(Js.Items(again, "noListedOwner"));
        Assert.Equal("false", McpHarness.Text(still, "decisionOpened"));
        Assert.Equal(McpHarness.Text(ownerless, "flaggedDecisionId"), McpHarness.Text(still, "flaggedDecisionId"));
        Assert.Single(FlaggedDecisions(h));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(Column(h, AgentComponent, "listedOwnerCheckedOn")));

        // An admin reassigns an owner in the Microsoft 365 admin center, a group here: the next run clears the flag.
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: true) };
        JsonTreeNode owned = RunRegistry(h);
        Assert.Empty(Js.Items(owned, "noListedOwner"));
        Assert.Equal("false", Column(h, AgentComponent, "listedOwnerMissing"));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(Column(h, AgentComponent, "listedOwnerCheckedOn")));
        Assert.Null(Column(h, AgentComponent, "ownerDiffers"));
        Assert.DoesNotContain(Js.Items(Assert.Single(Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenReader, "list_agents", "{}")), "items")), "flags"), f => McpHarness.Text(f, "kind") == "registry-no-owner");
    }

    // The registry lists a person as the agent's first owner: the run compares that person with the application's owners
    // (C-145) and keeps only whether they differ, and records that an owner is listed. The person is stored nowhere.
    [Fact]
    public void AListedPersonIsComparedAndNeverStored()
    {
        McpHarness h = WithAgent();
        Assert.DoesNotContain(Stranger, h.Store.Dump(), StringComparison.OrdinalIgnoreCase);
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: true, listedOwner: Stranger) };

        JsonTreeNode run = RunRegistry(h);

        Assert.Equal("true", Column(h, AgentComponent, "ownerDiffers"));
        Assert.Equal("false", Column(h, AgentComponent, "listedOwnerMissing"));
        Assert.Equal(Column(h, AgentComponent, "ownerCheckedOn"), Column(h, AgentComponent, "listedOwnerCheckedOn"));
        Assert.Empty(Js.Items(run, "noListedOwner"));
        Assert.Empty(FlaggedDecisions(h));
        Assert.DoesNotContain(Stranger, h.Store.Dump(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Stranger, Js.Write(run), StringComparison.OrdinalIgnoreCase);
    }

    // Match order: the package ID first, then the agent identity, then the app ID. An Entra agent identity matched by its
    // ID is stamped, keeps its own link, and gets the owner answer; no claim opens. The registry link rides only on a
    // component of the registry's kind, as its link.
    [Fact]
    public void AnAgentMatchesByAgentIdentityThenAppIdAndAComponentKeepsItsOwnLink()
    {
        McpHarness h = WithAgent(agentUrl: null);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        const string unknownPackage = "00000000-0000-4000-8000-000000000902";
        h.Inventory.RegistryItems = new[]
        {
            Package_(Package, listsOwner: true),
            Package_(unknownPackage, listsOwner: false, identity: Identity, app: "00000000-0000-4000-8000-000000000929", label: "Fixture second helper"),
        };

        JsonTreeNode run = RunRegistry(h);

        Assert.Equal("2", McpHarness.Text(run, "lastSeenUpdated"));
        Assert.Empty(Js.Items(run, "newClaims"));
        Assert.Equal(RegistryLink, Column(h, AgentComponent, "url"));
        Assert.Equal(IdentityLink, Column(h, IdentityComponent, "url"));
        Assert.Equal("true", Column(h, IdentityComponent, "listedOwnerMissing"));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(Column(h, IdentityComponent, "lastSeenOn")));
        Assert.Equal(IdentityComponent, McpHarness.Text(Assert.Single(Js.Items(run, "noListedOwner")), "technicalComponentId"));

        // By app ID, once neither the package ID nor the agent identity finds a component.
        McpHarness byApp = WithAgent();
        byApp.Store.Seed("technical-component", "{\"businessApplication\":\"" + Agent + "\",\"componentKind\":\"azure-resource\",\"linkKind\":\"entra-object\",\"externalId\":\"" + AppId.ToUpperInvariant() + "\","
            + "\"labelAsSeen\":\"Fixture app registration\"}", id: "00000000-0000-4000-8000-000000000907");
        byApp.Inventory.RegistryItems = new[] { Package_(unknownPackage, listsOwner: true, identity: "00000000-0000-4000-8000-000000000919", app: AppId) };
        JsonTreeNode byAppRun = RunRegistry(byApp);
        Assert.Empty(Js.Items(byAppRun, "newClaims"));
        Assert.Equal("false", Column(byApp, "00000000-0000-4000-8000-000000000907", "listedOwnerMissing"));
        Assert.Null(Column(byApp, AgentComponent, "lastSeenOn"));
    }

    // An agent no component holds, by any of its IDs, opens a claim of the registry's kind with Microsoft's link. The claim
    // keeps what a claim stores: never the agent identity, the app ID or whether an owner is listed.
    [Fact]
    public void AnUnregisteredAgentOpensAClaimOfTheRegistryKind()
    {
        McpHarness h = McpHarness.Create();
        const string unknownPackage = "00000000-0000-4000-8000-000000000908";
        h.Inventory.RegistryItems = new[] { Package_(unknownPackage, listsOwner: false, identity: Identity, app: AppId, label: "Fixture leave helper") };

        JsonTreeNode run = RunRegistry(h);

        JsonTreeNode claim = Assert.Single(Js.Items(run, "newClaims"));
        Assert.Equal(AgentKind, McpHarness.Text(claim, "componentKindKey"));
        Assert.Empty(Js.Items(run, "noListedOwner"));
        var stored = h.Store.Query(RowQuery.For("claim")).Single(c => c.Text("externalId") == unknownPackage);
        Assert.Equal((AgentKind, RegistryLink, "Fixture leave helper"), (stored.Text("componentKind"), stored.Text("url"), stored.Text("labelAsSeen")));
        Assert.DoesNotContain(Identity, h.Store.Dump(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AppId, h.Store.Dump(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("listsOwner", h.Store.Dump(), StringComparison.Ordinal);
    }

    // A run that writes nothing to the register still names the agent the registry lists without an owner, and records
    // nothing and opens no decision. A check (validateOnly) says it would open one, and leaves no decision behind.
    [Fact]
    public void ACompareOnlyRunOrACheckOpensNoDecision()
    {
        McpHarness h = WithAgent();
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: false) };

        JsonTreeNode compared = RunRegistry(h, ",\"compareOnly\":true");
        JsonTreeNode named = Assert.Single(Js.Items(compared, "noListedOwner"));
        Assert.Equal(("false", "null"), (McpHarness.Text(named, "decisionOpened"), McpHarness.Text(named, "flaggedDecisionId")));
        Assert.Null(Column(h, AgentComponent, "listedOwnerMissing"));

        JsonTreeNode checkedOnly = RunRegistry(h, ",\"validateOnly\":true");
        JsonTreeNode would = Assert.Single(Js.Items(checkedOnly, "noListedOwner"));
        Assert.Equal(("true", "null"), (McpHarness.Text(would, "decisionOpened"), McpHarness.Text(would, "flaggedDecisionId")));
        Assert.Null(Column(h, AgentComponent, "listedOwnerMissing"));
        Assert.Empty(FlaggedDecisions(h));
    }

    // Each estate raises vanished claims only for what it holds: the registry's last page never for an app, and the Power
    // Platform inventory's last page never for an agent only the registry can see.
    [Fact]
    public void EachEstateRaisesVanishedClaimsOnlyForWhatItHolds()
    {
        McpHarness h = WithAgent();
        h.Inventory.RegistryItems = Array.Empty<InventoryItem>();

        JsonTreeNode registry = RunRegistry(h);
        Assert.Equal(AgentComponent, McpHarness.Text(Assert.Single(Js.Items(registry, "vanished")), "technicalComponentId"));

        McpHarness pp = WithAgent();
        pp.Inventory.Items = Array.Empty<InventoryItem>();
        JsonTreeNode platform = McpHarness.Data(pp.Ok(Admin, "run_gap_check", "{\"estateKeys\":[\"power-platform-inventory\"]}"));
        Assert.Equal(McpHarness.ExpenseApp, McpHarness.Text(Assert.Single(Js.Items(platform, "vanished")), "technicalComponentId"));
    }

    // Review of wave 11, 2: a run that finds the same agent without an owner again opens nothing, whatever the earlier
    // decision says. Decided "keep", the next run opens none; once the registry lists an owner and then lists none again,
    // the flag turns on again and a new decision opens.
    [Fact]
    public void ADecidedFlaggedAgentIsNotAskedAgainUntilTheOwnerGoesAgain()
    {
        McpHarness h = WithAgent();
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: false) };
        RunRegistry(h);
        StoredRow first = h.Store.Query(RowQuery.For("decision")).Single(d => d.Text("decisionType") == EngineKeys.FlaggedAgentDecisionType);

        // The AI lead decides "keep" (as the engine's acceptance would leave the row).
        h.Store.Seed("decision", Js.With(first.Columns,
            ("status", JsonTreeNode.FromString("decision-accepted")),
            ("statusMeaning", JsonTreeNode.FromString("accepted")),
            ("outcome", JsonTreeNode.FromString("keep")),
            ("reason", JsonTreeNode.FromString("The agent stays; its business owner answers for it."))), id: first.Id);

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        JsonTreeNode again = RunRegistry(h);
        JsonTreeNode still = Assert.Single(Js.Items(again, "noListedOwner"));
        Assert.Equal(("false", "null"), (McpHarness.Text(still, "decisionOpened"), McpHarness.Text(still, "flaggedDecisionId")));
        Assert.Single(FlaggedDecisions(h));
        Assert.EndsWith("no new flagged-agent decision is opened.", McpHarness.Text(h.Envelopes.Last(e => e.Tool == "run_gap_check").Envelope, "summary"), StringComparison.Ordinal);

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: true) };
        RunRegistry(h);
        Assert.Equal("false", Column(h, AgentComponent, "listedOwnerMissing"));
        Assert.Single(FlaggedDecisions(h));

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: false) };
        JsonTreeNode gone = RunRegistry(h);
        Assert.Equal("true", McpHarness.Text(Assert.Single(Js.Items(gone, "noListedOwner")), "decisionOpened"));
        Assert.Equal(2, FlaggedDecisions(h).Length);
    }

    // Review of wave 11, 5: run 1 matches only the agent's Entra identity and flags it; run 2 also matches a component
    // that now holds the package ID, and both carry the registry's answer; once the registry lists an owner, both clear.
    // The flag links the registry's page, never the identity's own link to Entra.
    [Fact]
    public void TheOwnerStateReachesEveryComponentAnAgentNames()
    {
        McpHarness h = WithAgent(agentUrl: null);
        const string package = "00000000-0000-4000-8000-000000000909";
        h.Inventory.RegistryItems = new[] { Package_(package, listsOwner: false, identity: Identity) };

        RunRegistry(h);
        Assert.Equal("true", Column(h, IdentityComponent, "listedOwnerMissing"));
        JsonTreeNode flag = Js.Items(Assert.Single(Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "list_agents", "{}")), "items")), "flags").Single(f => McpHarness.Text(f, "kind") == "registry-no-owner");
        Assert.Equal(AgentRegistry.PageUrl, McpHarness.Text(flag, "evidenceUrl"));
        Assert.NotEqual(IdentityLink, McpHarness.Text(flag, "evidenceUrl"));

        const string packageComponent = "00000000-0000-4000-8000-00000000090a";
        h.Store.Seed("technical-component", "{\"businessApplication\":\"" + Agent + "\",\"componentKind\":\"" + AgentKind + "\",\"linkKind\":\"entra-object\",\"externalId\":\"" + package + "\","
            + "\"labelAsSeen\":\"Fixture expense helper package\"}", id: packageComponent);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        JsonTreeNode second = RunRegistry(h);
        Assert.Equal("1", McpHarness.Text(second, "lastSeenUpdated"));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(Column(h, packageComponent, "lastSeenOn")));
        Assert.Equal(("true", "true"), (Column(h, packageComponent, "listedOwnerMissing"), Column(h, IdentityComponent, "listedOwnerMissing")));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(Column(h, IdentityComponent, "listedOwnerCheckedOn")));
        Assert.Single(FlaggedDecisions(h));

        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.RegistryItems = new[] { Package_(package, listsOwner: true, identity: Identity) };
        RunRegistry(h);
        Assert.Equal(("false", "false"), (Column(h, packageComponent, "listedOwnerMissing"), Column(h, IdentityComponent, "listedOwnerMissing")));
        Assert.DoesNotContain(Js.Items(Assert.Single(Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "list_agents", "{}")), "items")), "flags"), f => McpHarness.Text(f, "kind") == "registry-no-owner");
    }

    // Review of wave 11, 3: the registry has no environments. A run with environment IDs that names no estates leaves the
    // registry out and says so; a run that names the registry with environment IDs is refused in plain words.
    [Fact]
    public void EnvironmentIdsLeaveTheRegistryOutOrAreRefusedWithIt()
    {
        McpHarness h = WithAgent();
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: false) };

        JsonTreeNode envelope = h.Ok(Admin, "run_gap_check", "{\"environmentIds\":[\"fixture-env-prod\"]}");
        JsonTreeNode run = McpHarness.Data(envelope);
        Assert.Equal(new[] { "power-platform-inventory" }, Js.Strings(run, "estatesCovered").ToArray());
        Assert.Equal(new[] { "power-platform-inventory" }, h.Inventory.Asked.ToArray());
        Assert.EndsWith("Microsoft's agent registry was left out: it has no environments, and this run names environment IDs.", McpHarness.Text(envelope, "summary"), StringComparison.Ordinal);

        JsonTreeNode refused = h.Fails(Admin, "run_gap_check", "{\"estateKeys\":[\"" + Registry + "\"],\"environmentIds\":[\"fixture-env-prod\"]}", McpErrorCodes.Validation);
        Assert.Contains("has no environments", Js.Write(refused), StringComparison.Ordinal);
        Assert.Single(h.Inventory.Asked);
    }

    // Review of wave 11, 3: Admin Role Used keeps the first role a page names. A first page that names none leaves
    // "unknown", which the first later page that names one replaces; a named role is never replaced by a later page.
    // And Finished On stays empty after the first estate's last page of a two-estate run, until the last estate's.
    [Fact]
    public void ARunKeepsTheFirstNamedAdminRoleAndFinishesAfterItsLastEstate()
    {
        McpHarness h = WithAgent();
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: true) };
        h.Inventory.PlatformAdminRole = null;

        JsonTreeNode first = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{}"));
        string runId = McpHarness.Text(first, "gapCheckRunId");
        Assert.Equal(("unknown", "true"), (McpHarness.Text(first, "adminRoleUsed"), McpHarness.Text(first, "more")));
        Assert.Null(h.Store.Get("gap-check-run", runId)!.Text("finishedOn"));
        JsonTreeNode last = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{\"gapCheckRunId\":\"" + runId + "\",\"skipToken\":\"" + McpHarness.Text(first, "skipToken") + "\"}"));
        Assert.Equal(("AI administrator", "false"), (McpHarness.Text(last, "adminRoleUsed"), McpHarness.Text(last, "more")));
        Assert.NotNull(h.Store.Get("gap-check-run", runId)!.Text("finishedOn"));

        h.Inventory.PlatformAdminRole = "Power Platform administrator";
        JsonTreeNode named = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{}"));
        JsonTreeNode after = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{\"gapCheckRunId\":\"" + McpHarness.Text(named, "gapCheckRunId") + "\",\"skipToken\":\"" + McpHarness.Text(named, "skipToken") + "\"}"));
        Assert.Equal("Power Platform administrator", McpHarness.Text(after, "adminRoleUsed"));
    }

    // Review of wave 11, 7: the agents whose owners the registry could not give are counted in the answer, and their flags
    // stay as they were.
    [Fact]
    public void TheAnswerCountsTheOwnersThatCouldNotBeRead()
    {
        McpHarness h = WithAgent();
        h.Inventory.RegistryItems = new[] { Package_(Package, listsOwner: null) };
        h.Inventory.RegistryOwnersNotRead = 1;

        JsonTreeNode envelope = h.Ok(Admin, "run_gap_check", "{\"estateKeys\":[\"" + Registry + "\"]}");

        Assert.Equal("1", McpHarness.Text(McpHarness.Data(envelope), "ownersNotRead"));
        Assert.EndsWith("The owners of 1 agent could not be read this run, so its owner flag stays as it was.", McpHarness.Text(envelope, "summary"), StringComparison.Ordinal);
        Assert.Null(Column(h, AgentComponent, "listedOwnerMissing"));
        Assert.Equal("0", McpHarness.Text(McpHarness.Data(h.Ok(Admin, "run_gap_check", "{\"estateKeys\":[\"power-platform-inventory\"]}")), "ownersNotRead"));
    }
}
