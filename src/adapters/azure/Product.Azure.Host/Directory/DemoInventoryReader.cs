using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Backend;

namespace Product.Azure.Host;

// The Power Platform inventory of a demo install and of a local run (wave 4b review): fictional, read from the product's own
// store and an optional file, never from Microsoft. It follows DemoDirectoryReader: in the Demo environment, and with the
// directory mode Demo in Development, the live reads come from fictional data, so run_gap_check answers instead of
// upstream_unavailable and "Run the gap check" can be performed in a demo.
//
// Choice (D-41, recorded in document 24, tool 35, and the Azure STATUS): the demo's inventory is the tenant the demo
// estate describes. It holds
//   1. every registered component of a kind the gap check covers that has an External Id and is not retired, as the
//      register holds it now (so a component a person registers or claims during the demo is in the next run too);
//   2. the item of every unregistered claim, whatever its status (an item a person dismissed still runs in the tenant);
//   3. the items of the demo inventory file, when there is one (Product:Directory:DemoInventoryFile, default
//      seed/demo-inventory.json): fictional items no application holds yet, each of which opens a claim the first time;
// and leaves out
//   4. every component that already has a vanished claim (it went from the tenant and stays gone, as the demo director's
//      recorded inventory has it: the Timesheets canvas app of the retired Legacy Timesheet App), and
//   5. the External Ids the file lists under "absent".
// A static list alone would not do: every registered component it missed would raise a vanished claim on the final page.
// So a first run opens a claim for each new file item and a second run opens none; the vanished claim is seen again.
// The file is optional, so a demo without one still runs the gap check (no new claim, the vanished one seen again).
// File shape: { "items": [ { "externalId", "labelAsSeen", "componentKindKey", "sourceType", "targetAsSeen", "url",
// "suggestedClaimantObjectId", "agentIdentityId", "appId" } ], "absent": [ "<External Id>" ],
// "listedOwners": { "<External Id>": "<object ID>" } }.
// Only https links and fictional object IDs are kept.
// The owner the demo's tenant lists (wave 7): "listedOwners" maps an External Id to the fictional object ID the item lists
// as its owner, the inventory's properties.ownerId on a real tenant. It applies to whichever item has that External Id
// (a registered component, a claim's item or a file item), so the gap check compares it with the register's owners of a
// component the item matches. An item the map does not name lists no owner, and a model-driven app never lists one, as
// the live reader has it. The listed owner is read here only; the gap check stores whether it differs, never the ID.
// It pages by its own skip token (InventoryPageSize items a page, 25 at most, in External Id order) and names the admin role it used
// as AdminRoleUsedMarker. Environment IDs narrow nothing here: the fictional items carry none, so a run that names them is
// refused with a plain message instead of being read whole.
// Microsoft's agent registry (wave 11): the demo also reads the estate microsoft-365-agent-registry when its file holds a
// registry package (an item of the kind microsoft-365-agent) or the settings name the estate. Each estate holds its own
// kinds, as OP-13 has them: the registry the Microsoft 365 agents of the store, the claims and the file, and the Power
// Platform inventory every other kind. A file item may name "agentIdentityId" and "appId", so it matches a registered
// Entra agent identity or app registration, and a registry item lists an owner exactly when "listedOwners" names its
// External Id: one it does not name is an agent the registry lists without an owner.
public sealed class DemoInventoryReader : IInventoryReader
{
    // What the gap check run records as the admin role used (O22 Admin Role Used).
    public const string AdminRoleUsedMarker = "demo: the demo's fictional inventory";

    // The default file, next to the content root or one folder up, as the persona file.
    public static readonly string DefaultFile = Path.Combine("seed", "demo-inventory.json");

    private const string TokenPrefix = "demo:";

    // The demo's fictional inventory pages by 25 at most on every install (wave 4b review; document 24, tool 35), so
    // a run shows "Continue the run" as a large tenant does, on a demo install as on a local run. A smaller
    // InventoryPageSize still counts.
    private const int DemoPageSize = 25;

    private readonly IRecordReader _rows;
    private readonly DirectoryOptions _options;
    private readonly IReadOnlyList<InventoryItem> _fileItems;
    private readonly HashSet<string> _absent;
    private readonly Dictionary<string, string> _listedOwners;
    private readonly string? _fileProblem;

    public DemoInventoryReader(IRecordReader rows, DirectoryOptions options, IReadOnlyList<InventoryItem>? fileItems = null, IEnumerable<string>? absent = null, string? fileProblem = null, IReadOnlyDictionary<string, string>? listedOwners = null)
    {
        _rows = rows ?? throw new ArgumentNullException(nameof(rows));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _fileItems = fileItems ?? Array.Empty<InventoryItem>();
        _absent = new HashSet<string>(absent ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        _listedOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> owner in listedOwners ?? new Dictionary<string, string>())
        {
            if (!string.IsNullOrWhiteSpace(owner.Key) && ProductDemo.IsFictionalId(owner.Value))
            {
                _listedOwners[owner.Key.Trim()] = owner.Value.Trim();
            }
        }

        _fileProblem = fileProblem;
    }

    // The items the file added (for the tests).
    public IReadOnlyList<InventoryItem> FileItems => _fileItems;

    // The owners the file lists, by External Id (for the tests).
    public IReadOnlyDictionary<string, string> ListedOwners => _listedOwners;

    // The reader for this host: over the product's store, with the demo inventory file when one is found. A file named in
    // Product:Directory:DemoInventoryFile that is missing or unreadable is reported on each run, never served half read.
    public static DemoInventoryReader From(IServiceProvider services)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        IHostEnvironment environment = services.GetRequiredService<IHostEnvironment>();
        DirectoryOptions options = services.GetRequiredService<IOptions<DirectoryOptions>>().Value;
        IRecordReader rows = services.GetRequiredService<IRecordStore>();
        string? named = string.IsNullOrWhiteSpace(options.DemoInventoryFile) ? null : options.DemoInventoryFile.Trim();
        string? file = named != null
            ? ProductDemo.ResolveFile(named, environment)
            : new[] { DefaultFile, Path.Combine("..", DefaultFile) }.Select(c => ProductDemo.ResolveFile(c, environment)).FirstOrDefault(File.Exists);
        if (file == null)
        {
            return new DemoInventoryReader(rows, options);
        }

        if (!File.Exists(file))
        {
            return new DemoInventoryReader(rows, options, fileProblem: "Product:Directory:DemoInventoryFile names " + named + ", which is not in this deployment.");
        }

        try
        {
            (List<InventoryItem> items, List<string> absent, Dictionary<string, string> listedOwners) = ReadFile(File.ReadAllText(file));
            return new DemoInventoryReader(rows, options, items, absent, listedOwners: listedOwners);
        }
        catch (Exception exception) when (exception is JsonException || exception is IOException || exception is InvalidOperationException || exception is UnauthorizedAccessException)
        {
            return new DemoInventoryReader(rows, options, fileProblem: "The demo inventory file " + Path.GetFileName(file) + " could not be read: " + exception.Message);
        }
    }

    // The file's items, absent External Ids and listed owners. An item without an External Id or a label is a mistake in
    // the file and stops the read, and so is a "listedOwners" that is not an object; a link that is not https and an object
    // ID that is not fictional are left off the item, and a listed owner that is not a fictional object ID is left out.
    public static (List<InventoryItem> Items, List<string> Absent, Dictionary<string, string> ListedOwners) ReadFile(string json)
    {
        JsonNode? root = JsonNode.Parse(json);
        if (root is not JsonObject body)
        {
            throw new InvalidOperationException("The file is not a JSON object.");
        }

        var items = new List<InventoryItem>();
        foreach (JsonObject item in (body["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            string? externalId = Text(item, "externalId");
            string? label = Text(item, "labelAsSeen");
            if (externalId == null || label == null)
            {
                throw new InvalidOperationException("Each item has an externalId and a labelAsSeen.");
            }

            string? kind = Text(item, "componentKindKey");
            string? url = Text(item, "url");
            string? claimant = Text(item, "suggestedClaimantObjectId");
            items.Add(new InventoryItem(
                externalId,
                Text(item, "sourceType") ?? kind ?? "unknown",
                label,
                Text(item, "targetAsSeen"),
                kind,
                ProductDemo.IsFictionalId(claimant) ? claimant!.Trim() : null,
                url != null && url.StartsWith("https://", StringComparison.Ordinal) ? url : null,
                agentIdentityId: Text(item, "agentIdentityId"),
                appId: Text(item, "appId")));
        }

        var absent = (body["absent"] as JsonArray ?? new JsonArray()).Select(a => a is JsonValue v && v.TryGetValue(out string? s) ? s : null).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();

        var listedOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        JsonNode? owners = body["listedOwners"];
        if (owners != null && owners is not JsonObject)
        {
            throw new InvalidOperationException("listedOwners maps an External Id to an object ID.");
        }

        foreach (KeyValuePair<string, JsonNode?> owner in (owners as JsonObject) ?? new JsonObject())
        {
            string? objectId = owner.Value is JsonValue value && value.TryGetValue(out string? text) ? text : null;
            if (!string.IsNullOrWhiteSpace(owner.Key) && ProductDemo.IsFictionalId(objectId))
            {
                listedOwners[owner.Key.Trim()] = objectId!.Trim();
            }
        }

        return (items, absent, listedOwners);
    }

    // The estates the demo reads: those the settings name (the Power Platform inventory by default), and Microsoft's agent
    // registry when the file holds a registry package or the settings name it (wave 11).
    public bool ReadsEstate(string estateKey)
    {
        return _options.EffectiveInventoryEstateKeys.Contains(estateKey ?? string.Empty, StringComparer.Ordinal)
            || (string.Equals(estateKey, DirectoryOptions.AgentRegistryEstate, StringComparison.Ordinal)
                && _fileItems.Any(i => string.Equals(i.ComponentKindKey, EngineKeys.AgentRegistryComponentKind, StringComparison.Ordinal)));
    }

    public DirectoryAnswer<InventoryPage> Query(BackendCaller asAdmin, string estateKey, IReadOnlyList<string>? environmentIds, string? skipToken)
    {
        if (asAdmin == null)
        {
            throw new ArgumentNullException(nameof(asAdmin));
        }

        if (asAdmin.PrincipalKind != PrincipalKind.User)
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("Only a person reads the inventory through the product. Agent identities, agent users and workloads never do.");
        }

        if (!ReadsEstate(estateKey ?? string.Empty))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("The estate " + estateKey + " has no inventory in this demo. Use compare_inventory_list with a list from your own tool.");
        }

        if (environmentIds != null && environmentIds.Any(e => !string.IsNullOrWhiteSpace(e)))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("The demo's fictional inventory has no environments to choose from. Run the gap check over the whole estate.");
        }

        if (_fileProblem != null)
        {
            return DirectoryAnswer<InventoryPage>.Unavailable(_fileProblem);
        }

        int offset = 0;
        if (skipToken != null && (!skipToken.StartsWith(TokenPrefix, StringComparison.Ordinal) || !int.TryParse(skipToken.Substring(TokenPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out offset)))
        {
            return DirectoryAnswer<InventoryPage>.Unavailable("The skip token is not one the demo inventory returned.");
        }

        List<InventoryItem> all = Items(estateKey!);
        int size = Math.Max(1, Math.Min(_options.InventoryPageSize, DemoPageSize));
        List<InventoryItem> page = all.Skip(offset).Take(size).ToList();
        string? next = offset + size < all.Count ? TokenPrefix + (offset + size).ToString(CultureInfo.InvariantCulture) : null;
        return DirectoryAnswer<InventoryPage>.Of(new InventoryPage(page, next, AdminRoleUsedMarker));
    }

    // The whole inventory of one estate, in External Id order, one item per External Id (a registered component before a
    // claim's item, a claim's item before the file's). Microsoft's agent registry holds the Microsoft 365 agents, and every
    // other estate the other kinds (wave 11).
    internal List<InventoryItem> Items(string estateKey = DirectoryOptions.PowerPlatformEstate)
    {
        bool registry = string.Equals(estateKey, DirectoryOptions.AgentRegistryEstate, StringComparison.Ordinal);
        var covered = new HashSet<string>(
            _rows.Query(RowQuery.For("component-kind")).Where(k => k.Key != null && k.Flag("isActive") && k.Flag("isGapCheckCovered")).Select(k => k.Key!),
            StringComparer.Ordinal);
        IReadOnlyList<StoredRow> claims = _rows.Query(RowQuery.For("claim"));
        var gone = new HashSet<string>(
            claims.Where(c => c.Text("findingKind") == "vanished").Select(c => c.Text("registeredComponent")).Where(id => id != null).Select(id => id!),
            StringComparer.OrdinalIgnoreCase);
        var goneIds = new HashSet<string>(
            claims.Where(c => c.Text("findingKind") == "vanished").Select(c => c.Text("externalId")).Where(id => id != null).Select(id => id!),
            StringComparer.OrdinalIgnoreCase);

        var byId = new Dictionary<string, InventoryItem>(StringComparer.OrdinalIgnoreCase);
        void Add(InventoryItem item)
        {
            bool agent = string.Equals(item.ComponentKindKey, EngineKeys.AgentRegistryComponentKind, StringComparison.Ordinal);
            if (agent == registry && !_absent.Contains(item.ExternalId) && !byId.ContainsKey(item.ExternalId))
            {
                byId[item.ExternalId] = WithListedOwner(item, registry);
            }
        }

        foreach (StoredRow component in _rows.Query(RowQuery.For("technical-component")))
        {
            string? externalId = component.Text("externalId");
            string? kind = component.Text("componentKind");
            if (externalId == null || kind == null || component.Text("retiredOn") != null || !covered.Contains(kind) || gone.Contains(component.Id) || goneIds.Contains(externalId))
            {
                continue;
            }

            Add(new InventoryItem(externalId, kind, component.Text("labelAsSeen") ?? component.Text("name") ?? externalId, component.Text("targetAsSeen"), kind, null, Https(component.Text("url"))));
        }

        foreach (StoredRow claim in claims.Where(c => c.Text("findingKind") != "vanished"))
        {
            string? externalId = claim.Text("externalId");
            if (externalId == null)
            {
                continue;
            }

            string? kind = claim.Text("componentKind");
            Add(new InventoryItem(externalId, claim.Text("sourceTypeAsSeen") ?? kind ?? "unknown", claim.Text("labelAsSeen") ?? externalId, claim.Text("targetAsSeen"), kind, claim.Text("suggestedClaimant"), Https(claim.Text("url"))));
        }

        foreach (InventoryItem item in _fileItems)
        {
            Add(item);
        }

        return byId.Values.OrderBy(i => i.ExternalId, StringComparer.Ordinal).ToList();
    }

    // The item with the owner the file lists for its External Id, if any (never for a model-driven app). A registry item
    // says whether it lists an owner (wave 11): it does exactly when the file names one for it.
    private InventoryItem WithListedOwner(InventoryItem item, bool registry)
    {
        string? owner = _listedOwners.TryGetValue(item.ExternalId, out string? listed) ? PowerPlatformInventoryReader.ListedOwnerOf(item.ComponentKindKey, listed) : null;
        if (registry)
        {
            return new InventoryItem(item.ExternalId, AgentRegistryReader.SourceType, item.LabelAsSeen, item.TargetAsSeen, item.ComponentKindKey, item.SuggestedClaimantObjectId ?? owner, item.Url, owner, item.AgentIdentityId, item.AppId, owner != null);
        }

        return owner == null
            ? item
            : new InventoryItem(item.ExternalId, item.SourceType, item.LabelAsSeen, item.TargetAsSeen, item.ComponentKindKey, item.SuggestedClaimantObjectId, item.Url, owner);
    }

    private static string? Https(string? url)
    {
        return url != null && url.StartsWith("https://", StringComparison.Ordinal) ? url : null;
    }

    private static string? Text(JsonObject node, string name)
    {
        return node[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
    }
}
