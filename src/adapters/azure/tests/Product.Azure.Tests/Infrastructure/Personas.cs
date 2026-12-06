using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Contract;
using Product.Mcp.Testing;

namespace Product.Azure.Tests;

// One fictional caller: the claims an Entra token for it would carry. The HTTP host signs it in through the local
// development identity (a persona named in a header); the in-process world signs the same claims in through the MCP
// core's mock identity (an opaque "mock-" token). Every ID is a patterned placeholder.
internal sealed class Persona
{
    public Persona(string name, string objectId, string principalKind = "user", string[]? groups = null, bool appOnly = false, string[]? appRoles = null, string[]? scopes = null, string tenantId = Personas.Tenant, string clientAppId = Personas.ClaudeCode, string? mockToken = null)
    {
        Name = name;
        ObjectId = objectId;
        PrincipalKind = principalKind;
        Groups = groups ?? Array.Empty<string>();
        AppOnly = appOnly;
        AppRoles = appRoles ?? Array.Empty<string>();
        Scopes = scopes ?? new[] { "mcp.access", "api.access" };
        TenantId = tenantId;
        ClientAppId = clientAppId;
        MockToken = mockToken ?? "mock-" + name;
    }

    public string Name { get; }

    public string ObjectId { get; }

    public string PrincipalKind { get; }

    public string[] Groups { get; }

    public bool AppOnly { get; }

    public string[] AppRoles { get; }

    public string[] Scopes { get; }

    public string TenantId { get; }

    public string ClientAppId { get; }

    // The bearer value the in-process world's mock identity maps to these claims.
    public string MockToken { get; }

    // The development identity settings for this persona (section Product:DevIdentity:Personas:<name>).
    public IEnumerable<KeyValuePair<string, string>> Settings()
    {
        string prefix = "Product:DevIdentity:Personas:" + Name + ":";
        yield return Pair(prefix + "ObjectId", ObjectId);
        yield return Pair(prefix + "TenantId", TenantId);
        yield return Pair(prefix + "ClientAppId", ClientAppId);
        yield return Pair(prefix + "PrincipalKind", PrincipalKind);
        yield return Pair(prefix + "AppOnly", AppOnly ? "true" : "false");
        for (int i = 0; i < Groups.Length; i++)
        {
            yield return Pair(prefix + "Groups:" + i.ToString(CultureInfo.InvariantCulture), Groups[i]);
        }

        for (int i = 0; i < Scopes.Length; i++)
        {
            yield return Pair(prefix + "Scopes:" + i.ToString(CultureInfo.InvariantCulture), Scopes[i]);
        }

        for (int i = 0; i < AppRoles.Length; i++)
        {
            yield return Pair(prefix + "AppRoles:" + i.ToString(CultureInfo.InvariantCulture), AppRoles[i]);
        }
    }

    // The same claims as a mock token for the MCP core's mock identity.
    public MockToken Token(DateTime expiresOnUtc)
    {
        EngineContract.PrincipalKinds.TryParse(PrincipalKind, out PrincipalKind kind);
        return new MockToken(ObjectId, Personas.Audience, TenantId, ClientAppId, expiresOnUtc)
        {
            PrincipalKind = kind,
            GroupObjectIds = Groups,
            Scopes = Scopes,
            IsAppOnly = AppOnly,
        };
    }

    private static KeyValuePair<string, string> Pair(string key, string value)
    {
        return new KeyValuePair<string, string>(key, value);
    }
}

// The callers of the tests: the walkthrough's people and workloads (the same object IDs and groups as the MCP core's
// walkthrough world and the demo seed), and a few more for the refusals.
internal static class Personas
{
    public const string Tenant = "00000000-0000-4000-8000-0000000000aa";
    public const string Audience = "00000000-0000-4000-8000-0000000000ab";
    public const string ClaudeCode = "00000000-0000-4000-8000-0000000000ac";

    // An AI client that is not a Known Client of the demo binding.
    public const string OtherClient = "00000000-0000-4000-8000-0000000000ad";

    // The product's own web app (Product:WebApp:ClientIds of every test host).
    public const string WebApp = "00000000-0000-4000-8000-0000000000ae";
    public const string OtherTenant = "00000000-0000-4000-8000-0000000000fe";

    public const string RequesterGroup = "00000000-0000-4000-8000-000000000101";
    public const string MakerGroup = "00000000-0000-4000-8000-000000000102";
    public const string OwnerGroup = "00000000-0000-4000-8000-000000000103";
    public const string ChangeManagerGroup = "00000000-0000-4000-8000-000000000104";
    public const string PlatformAdminGroup = "00000000-0000-4000-8000-000000000105";
    public const string ConfigurationAdminGroup = "00000000-0000-4000-8000-000000000106";
    public const string ReaderGroup = "00000000-0000-4000-8000-000000000107";
    public const string ArchitectGroup = "00000000-0000-4000-8000-000000000108";
    public const string SecurityReviewerGroup = "00000000-0000-4000-8000-000000000114";

    public const string EmilyId = "00000000-0000-4000-8000-000000000211";
    public const string SarahId = "00000000-0000-4000-8000-000000000212";
    public const string MikeId = "00000000-0000-4000-8000-000000000213";
    public const string JasonId = "00000000-0000-4000-8000-000000000214";
    public const string AllRolesId = "00000000-0000-4000-8000-000000000221";
    public const string GregId = "00000000-0000-4000-8000-000000000222";
    public const string NicoleId = "00000000-0000-4000-8000-000000000223";
    public const string RunnerId = "00000000-0000-4000-8000-000000000301";
    public const string PipelineId = "00000000-0000-4000-8000-000000000302";
    public const string UnknownWorkloadId = "00000000-0000-4000-8000-000000000303";

    // The change tool's step of a portfolio in linked change mode (the local server's change-tool persona).
    public const string ChangeToolId = "00000000-0000-4000-8000-000000000304";
    public const string ChangeToolClientId = "00000000-0000-4000-8000-000000000314";
    public const string AgentUserId = "00000000-0000-4000-8000-000000000401";

    // The walkthrough estate (src/adapters/azure/seed/walkthrough-world.json).
    public const string FieldOperations = "00000000-0000-4000-8000-000000000501";
    public const string InspectionScheduler = "00000000-0000-4000-8000-000000000511";
    public const string RoutePlanner = "00000000-0000-4000-8000-000000000512";
    public const string FieldOpsProd = "00000000-0000-4000-8000-000000000522";

    public static readonly Persona Emily = new("t-emily", EmilyId, groups: new[] { RequesterGroup, MakerGroup }, mockToken: "mock-emily-carter");
    public static readonly Persona Sarah = new("t-sarah", SarahId, groups: new[] { OwnerGroup }, mockToken: "mock-sarah-mitchell");
    public static readonly Persona Mike = new("t-mike", MikeId, groups: new[] { PlatformAdminGroup }, mockToken: "mock-mike-donovan");
    public static readonly Persona Jason = new("t-jason", JasonId, groups: new[] { ReaderGroup }, mockToken: "mock-jason-brooks");
    public static readonly Persona Pipeline = new("t-pipeline", PipelineId, "service-principal", appOnly: true, appRoles: new[] { "Deployment.Record" }, scopes: Array.Empty<string>(), mockToken: "mock-release-pipeline-app-only");
    public static readonly Persona Runner = new("t-runner", RunnerId, "service-principal", appOnly: true, appRoles: new[] { "Approval.Write" }, scopes: Array.Empty<string>());

    // The change tool's step: an app-only token with the ChangeAuthorization.Record app role (linked change mode).
    public static readonly Persona ChangeTool = new("t-change-tool", ChangeToolId, "service-principal", appOnly: true, appRoles: new[] { "ChangeAuthorization.Record" }, scopes: Array.Empty<string>(), clientAppId: ChangeToolClientId);

    // Greg Wilson, the change manager, through Claude Code and through the web app; Nicole Adams, the security reviewer,
    // through the web app.
    public static readonly Persona Greg = new("t-greg", GregId, groups: new[] { ChangeManagerGroup });
    public static readonly Persona GregWeb = new("t-greg-web", GregId, groups: new[] { ChangeManagerGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);
    public static readonly Persona NicoleWeb = new("t-nicole-web", NicoleId, groups: new[] { SecurityReviewerGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);

    // Every role group, so every tool the Tool Policy serves is listed.
    public static readonly Persona AllRoles = new("t-all-roles", AllRolesId, groups: new[] { RequesterGroup, MakerGroup, OwnerGroup, ChangeManagerGroup, PlatformAdminGroup, ConfigurationAdminGroup, ReaderGroup, ArchitectGroup });

    // An agent user (Entra Agent ID) in the owners group: it signs in, but resolves to no product role.
    public static readonly Persona Agent = new("t-agent", AgentUserId, "agent-user", groups: new[] { OwnerGroup });

    // The same people signed in to the product's own web app: tokens for the api.access scope that the web app asked for.
    public static readonly Persona SarahWeb = new("t-sarah-web", SarahId, groups: new[] { OwnerGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);
    public static readonly Persona MikeWeb = new("t-mike-web", MikeId, groups: new[] { PlatformAdminGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);
    public static readonly Persona EmilyWeb = new("t-emily-web", EmilyId, groups: new[] { RequesterGroup, MakerGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);
    public static readonly Persona JasonWeb = new("t-jason-web", JasonId, groups: new[] { ReaderGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);

    // The agent user with a token the web app asked for: an agent identity holds no role on any entry.
    public static readonly Persona AgentWeb = new("t-agent-web", AgentUserId, "agent-user", groups: new[] { OwnerGroup }, scopes: new[] { "api.access" }, clientAppId: WebApp);

    // Emily through an AI client that is not a Known Client.
    public static readonly Persona EmilyOtherClient = new("t-emily-other-client", EmilyId, groups: new[] { RequesterGroup, MakerGroup }, clientAppId: OtherClient);

    // Emily's claims from another tenant.
    public static readonly Persona OtherTenantEmily = new("t-other-tenant", EmilyId, groups: new[] { RequesterGroup, MakerGroup }, tenantId: OtherTenant);

    // Emily with a token for another API (no product scope).
    public static readonly Persona NoScope = new("t-no-scope", EmilyId, groups: new[] { RequesterGroup, MakerGroup }, scopes: new[] { "User.Read" });

    // An app-only identity with the workload app roles but no Workload Grant in the configuration.
    public static readonly Persona UnknownWorkload = new("t-unknown-workload", UnknownWorkloadId, "service-principal", appOnly: true, appRoles: new[] { "Approval.Write", "Deployment.Record", "ChangeAuthorization.Record" }, scopes: Array.Empty<string>());

    // The release pipeline's identity given the Approval.Write app role too: its Workload Grant is for deployment-recorder only.
    public static readonly Persona PipelineAsRunner = new("t-pipeline-as-runner", PipelineId, "service-principal", appOnly: true, appRoles: new[] { "Approval.Write" }, scopes: Array.Empty<string>());

    // The same pipeline given the ChangeAuthorization.Record app role: it holds no grant for the authorization reporter role.
    public static readonly Persona PipelineAsChangeTool = new("t-pipeline-as-change-tool", PipelineId, "service-principal", appOnly: true, appRoles: new[] { "ChangeAuthorization.Record" }, scopes: Array.Empty<string>());

    public static readonly Persona[] All = { Emily, Sarah, Mike, Jason, Pipeline, Runner, AllRoles, Agent, OtherTenantEmily, NoScope, UnknownWorkload, PipelineAsRunner, SarahWeb, MikeWeb, EmilyWeb, JasonWeb, AgentWeb, EmilyOtherClient, ChangeTool, Greg, GregWeb, NicoleWeb, PipelineAsChangeTool };

    // The persona that signs a transcript token in.
    public static Persona ForMockToken(string token)
    {
        return All.First(p => string.Equals(p.MockToken, token, StringComparison.Ordinal));
    }
}
