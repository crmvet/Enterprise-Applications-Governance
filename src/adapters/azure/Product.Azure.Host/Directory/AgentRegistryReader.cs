using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Product.Engine.Core.Contract;
using Product.Mcp.Core.Backend;

namespace Product.Azure.Host;

/// <summary>
/// Microsoft's agent registry as the signed-in admin (wave 11, C-104), behind the MCP core's <see cref="IInventoryReader"/>
/// port for the estate <see cref="DirectoryOptions.AgentRegistryEstate"/>: the Agent 365 Package Management API on Microsoft
/// Graph v1.0. Each call reads the whole list, <c>GET /copilot/admin/catalog/packages</c> (by default only titles that
/// hold an agent), following <c>@odata.nextLink</c> as an opaque link on the Graph host up to
/// <see cref="DirectoryOptions.MaxPages"/> pages, list only; sorts it by package ID; and takes the slice at the offset its
/// own skip token names, <see cref="DirectoryOptions.AgentRegistryPageSize"/> agents. So the tool's skip token is only the
/// offset, short whatever Graph's own skip token is, and a slice never depends on Graph giving the same page twice (review
/// of wave 11). Only the slice's agents have their detail read, <c>GET /copilot/admin/catalog/packages/{id}</c>, for their
/// owners: five at a time, inside the request's budget. A detail that answers 403 or 404, or not in time, leaves that
/// agent's owner state unknown for this run (no flag set, none cleared), and the page goes on and counts it. Each agent
/// becomes an item of the component kind <see cref="EngineKeys.AgentRegistryComponentKind"/>: its package ID as External
/// Id, its agent identity and app ID for the match, the first owner entry that reads as a person with an object ID as the
/// listed owner (C-145 compares it), and whether it lists any owner at all: any entry counts, a group too. The owner list
/// itself is never kept, and the reader never writes to the registry: owners are reassigned in the Microsoft 365 admin
/// center.
/// </summary>
/// <remarks>
/// Permissions: the delegated Graph permission CopilotPackages.Read.All (least) with admin consent on the API app
/// registration, which the existing Graph scope (<see cref="DirectoryOptions.GraphScope"/>) then carries; the signed-in
/// admin holds the AI Administrator or Global Administrator role; and the tenant holds a Microsoft Agent 365 licence, which
/// the Package Management API needs. Read on Microsoft Learn on 2026-12-13 (docs/plan/wave-11.md). UNVERIFIED on a tenant:
/// the shape of an owner entry (packageAccessEntity, read here by <c>resourceId</c> or <c>id</c>, and <c>resourceType</c>
/// or <c>@odata.type</c>; an entry that cannot be read still counts as an owner), and the answer Graph gives a tenant
/// without the licence.
/// </remarks>
public sealed class AgentRegistryReader : IInventoryReader
{
    /// <summary>The list of agents in the registry.</summary>
    public const string PackagesUrl = DirectoryOptions.GraphBaseUrl + "copilot/admin/catalog/packages";

    /// <summary>
    /// The source type of every registry item: a fixed value of this build, since a package's own <c>type</c> (custom,
    /// external, shared) can change and a claim's key must not.
    /// </summary>
    public const string SourceType = "agent-registry-package";

    /// <summary>
    /// The registry's page in the Microsoft 365 admin center (Agents, All agents, Registry), the link every registry item
    /// carries: Microsoft documents no link to one agent, so the page is the evidence the product links.
    /// </summary>
    public const string RegistryPageUrl = AgentRegistry.PageUrl;

    // The details read at once, inside the request's budget.
    internal const int DetailConcurrency = 5;

    // The Microsoft Entra roles the Package Management API answers, by role template ID (the wids claim), in the order the
    // admin role used is reported. https://learn.microsoft.com/entra/identity/role-based-access-control/permissions-reference
    private static readonly (string Id, string Name)[] RegistryRoles =
    {
        ("62e90394-69f5-4237-9190-012177145e10", "Global administrator"),
        ("d2562ede-74db-457e-a7b6-544e236ebb61", "AI administrator"),
    };

    private readonly DirectoryHttp _http;
    private readonly IOptions<DirectoryOptions> _options;

    /// <summary>Creates the reader.</summary>
    public AgentRegistryReader(DirectoryHttp http, IOptions<DirectoryOptions> options)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>True for the registry's estate, once this server is set to read it (Product:Directory:InventoryEstateKeys).</summary>
    public bool ReadsEstate(string estateKey)
    {
        return string.Equals(estateKey, DirectoryOptions.AgentRegistryEstate, StringComparison.Ordinal)
            && _options.Value.EffectiveInventoryEstateKeys.Contains(estateKey, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public DirectoryAnswer<InventoryPage> Query(BackendCaller asAdmin, string estateKey, IReadOnlyList<string>? environmentIds, string? skipToken)
    {
        if (asAdmin == null)
        {
            throw new ArgumentNullException(nameof(asAdmin));
        }

        if (asAdmin.PrincipalKind != PrincipalKind.User)
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("Only a person reads Microsoft's agent registry through the product. Agent identities, agent users and workloads never do.");
        }

        if (!string.Equals(estateKey, DirectoryOptions.AgentRegistryEstate, StringComparison.Ordinal))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("The agent registry reader reads only the estate " + DirectoryOptions.AgentRegistryEstate + ", not " + estateKey + ".");
        }

        if (!ReadsEstate(estateKey))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable(
                "This server does not read Microsoft's agent registry. An operator turns it on by adding " + DirectoryOptions.AgentRegistryEstate
                + " to Product:Directory:InventoryEstateKeys, once the API app has the Graph permission CopilotPackages.Read.All and the tenant a Microsoft Agent 365 licence. Until then, use compare_inventory_list with a list from the registry.");
        }

        if (environmentIds != null && environmentIds.Any(e => !string.IsNullOrWhiteSpace(e)))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("Microsoft's agent registry has no environments to choose from. Run the gap check over the whole registry.");
        }

        if (!TryReadToken(skipToken, out int offset))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("The skip token is not one the agent registry reader returned.");
        }

        // The whole list, every Graph page, then in package ID order.
        string? adminRole = AdminRoleUsed(asAdmin);
        DirectoryReply list = _http.GetPages(asAdmin, PackagesUrl);
        if (!list.Answered)
        {
            return DirectoryAnswer<InventoryPage>.Unavailable(list.Problem!);
        }

        if (!list.Ok)
        {
            return DirectoryAnswer<InventoryPage>.Unavailable(Problem(list, "list the registry's agents", adminRole));
        }

        List<JsonObject> packages = list.Items
            .Where(p => DirectoryJson.Text(p, "id") is string id && id.Length <= 400)
            .GroupBy(p => DirectoryJson.Text(p, "id")!, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(p => DirectoryJson.Text(p, "id"), StringComparer.Ordinal)
            .ToList();

        // The slice at the offset, each with its detail for the owners, five at a time. A detail that cannot be read leaves
        // its agent's owner state unknown; a token Graph refuses (401) stops the page.
        int size = Math.Max(1, Math.Min(_options.Value.AgentRegistryPageSize, 100));
        List<JsonObject> slice = packages.Skip(offset).Take(size).ToList();
        var details = new DirectoryReply?[slice.Count];
        Parallel.For(0, slice.Count, new ParallelOptions { MaxDegreeOfParallelism = DetailConcurrency }, i =>
        {
            details[i] = _http.Get(DownstreamApi.MicrosoftGraph, asAdmin, PackagesUrl + "/" + Uri.EscapeDataString(DirectoryJson.Text(slice[i], "id")!));
        });

        var items = new List<InventoryItem>();
        int notRead = 0;
        for (int i = 0; i < slice.Count; i++)
        {
            DirectoryReply detail = details[i]!;
            if (detail.Answered && detail.Status == 401)
            {
                return DirectoryAnswer<InventoryPage>.Unavailable(Problem(detail, "read an agent's owners", adminRole));
            }

            bool read = detail.Ok && detail.Body is JsonObject;
            if (!read)
            {
                notRead++;
            }

            items.Add(ItemOf(slice[i], read ? (JsonObject)detail.Body! : null));
        }

        string? next = offset + slice.Count < packages.Count ? Token(offset + slice.Count) : null;
        return DirectoryAnswer<InventoryPage>.Of(new InventoryPage(items, next, adminRole, notRead));
    }

    // The directory role the admin used, from the token's wids claim. Null when it names none of the registry's roles.
    internal static string? AdminRoleUsed(BackendCaller caller)
    {
        foreach ((string id, string name) in RegistryRoles)
        {
            if (caller.DirectoryRoleIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }

    // One agent as an item the gap check compares: the list entry, with the owners its detail lists. The detail's fields
    // win over the list's when both carry one. With no detail (it could not be read), an owners value that is not a list,
    // or no owners value at all, the owner state is unknown (null), never "no owner". An empty list lists no owner; any
    // entry lists one, whatever it holds (review of wave 11). The listed owner is the first entry that reads as a person
    // with an object ID.
    internal static InventoryItem ItemOf(JsonObject package, JsonObject? detail)
    {
        string id = DirectoryJson.Text(package, "id") ?? DirectoryJson.Text(detail, "id") ?? string.Empty;
        string? Field(string name) => DirectoryJson.Text(detail, name) ?? DirectoryJson.Text(package, name);
        string label = Field("displayName") ?? id;
        string? target = Field("platform") ?? PublisherOf(detail) ?? PublisherOf(package);

        bool? listsOwner = null;
        string? firstPerson = null;
        if (detail != null && detail["owners"] is JsonArray owners)
        {
            listsOwner = owners.Count > 0;
            firstPerson = owners.OfType<JsonObject>().Select(Owner).FirstOrDefault(o => o.IsPerson && DirectoryJson.IsGuid(o.Id)).Id;
        }

        return new InventoryItem(
            Cut(id, 400),
            SourceType,
            Cut(label, 200),
            target == null ? null : Cut(target, 200),
            EngineKeys.AgentRegistryComponentKind,
            firstPerson,
            RegistryPageUrl,
            firstPerson,
            Field("agentIdentityId"),
            Field("appId"),
            listsOwner);
    }

    // An owner entry (packageAccessEntity): its object ID and whether it reads as a person. UNVERIFIED: the field names,
    // read in both forms Graph uses for such entries.
    private static (string? Id, bool IsPerson) Owner(JsonObject entry)
    {
        string? id = DirectoryJson.Text(entry, "resourceId") ?? DirectoryJson.Text(entry, "id");
        string kind = (DirectoryJson.Text(entry, "resourceType") ?? DirectoryJson.Text(entry, "@odata.type") ?? string.Empty).TrimStart('#');
        bool person = kind.Equals("user", StringComparison.OrdinalIgnoreCase) || kind.Equals("microsoft.graph.user", StringComparison.OrdinalIgnoreCase);
        return (id, person);
    }

    private static string? PublisherOf(JsonObject? node)
    {
        if (node == null)
        {
            return null;
        }

        return node["publisher"] is JsonObject publisher ? DirectoryJson.Text(publisher, "displayName") ?? DirectoryJson.Text(publisher, "name") : DirectoryJson.Text(node, "publisher");
    }

    // The reader's own skip token: the offset in the registry's list, sorted by package ID. Short whatever Graph's own skip
    // token is, so the tool's token stays well inside its 500 characters (review of wave 11).
    internal static string Token(int offset)
    {
        return offset.ToString(CultureInfo.InvariantCulture);
    }

    internal static bool TryReadToken(string? token, out int offset)
    {
        offset = 0;
        return token == null || (token.Length <= 9 && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out offset) && offset <= 100000);
    }

    // A refusal in plain words: the token, the admin role, the permission and the licence.
    private static string Problem(DirectoryReply reply, string what, string? adminRole)
    {
        string code = reply.ErrorCode == null ? string.Empty : " (" + reply.ErrorCode + ")";
        string message = reply.Body is JsonObject body && body["error"] is JsonObject error ? DirectoryJson.Text(error, "message") ?? string.Empty : string.Empty;
        if (reply.Status == 401)
        {
            return "Microsoft Graph did not accept the exchanged token to read Microsoft's agent registry" + code + ".";
        }

        if (reply.Status == 402 || ((reply.Status == 403) && (message.Contains("licen", StringComparison.OrdinalIgnoreCase) || (reply.ErrorCode ?? string.Empty).Contains("licen", StringComparison.OrdinalIgnoreCase))))
        {
            return "Microsoft's agent registry refused to " + what + code + ": the Package Management API needs a Microsoft Agent 365 licence in the tenant. "
                + "Until the tenant has one, compare a list from the registry with compare_inventory_list.";
        }

        if (reply.Status == 403)
        {
            return "Microsoft's agent registry refused to " + what + " (403" + (reply.ErrorCode == null ? string.Empty : ", " + reply.ErrorCode) + "). It answers only a signed-in AI Administrator or Global Administrator. "
                + (adminRole == null ? "Your token names neither role. " : "Your token names " + adminRole + ". ")
                + "The product's API app also needs the delegated Microsoft Graph permission CopilotPackages.Read.All with admin consent, and the tenant a Microsoft Agent 365 licence.";
        }

        if (reply.Status == 404)
        {
            return "Microsoft Graph has no agent registry at this address (404" + (reply.ErrorCode == null ? string.Empty : ", " + reply.ErrorCode) + "), so the product could not " + what + ".";
        }

        return "Microsoft's agent registry answered HTTP " + reply.Status.ToString(CultureInfo.InvariantCulture) + code + " when asked to " + what + ".";
    }

    private static string Cut(string text, int length)
    {
        return text.Length <= length ? text : text.Substring(0, length);
    }
}
