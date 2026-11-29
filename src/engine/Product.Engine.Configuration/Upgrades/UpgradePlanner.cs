using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Product.Engine.Configuration.Json;
using Product.Engine.Configuration.Model;
using Product.Engine.Core.Canonical;

namespace Product.Engine.Configuration.Upgrades;

// How one row of the working set fares in an upgrade (document 21, section 4.9).
public enum UpgradeItemKind
{
    // A shipped row the client did not change, which the new seed changed: proposed as an update.
    Update,

    // A row new in the new seed: proposed as an addition.
    Addition,

    // Kept as it is and listed for a configuration admin: a shipped row the client changed while the new seed changed it
    // too, a new seed row whose key a client's own row holds, or a new seed row whose key the client retired.
    Conflict,

    // A row the new seed no longer has. Never deleted or retired by the upgrade: listed only.
    NoLongerShipped,
}

// One row of the plan: its entity and key path, what happens to it and why, and the fields involved.
public sealed class UpgradeItem
{
    internal UpgradeItem(string entity, string keyPath, UpgradeItemKind kind, string reason, IEnumerable<string>? fields = null, IEnumerable<string>? clientFields = null, IEnumerable<string>? keptFields = null)
    {
        Entity = entity;
        KeyPath = keyPath;
        Kind = kind;
        Reason = reason;
        Fields = new ReadOnlyCollection<string>((fields ?? Enumerable.Empty<string>()).ToList());
        ClientFields = new ReadOnlyCollection<string>((clientFields ?? Enumerable.Empty<string>()).ToList());
        KeptFields = new ReadOnlyCollection<string>((keptFields ?? Enumerable.Empty<string>()).ToList());
    }

    // The entity key, such as "link-kind".
    public string Entity { get; }

    // The key, or "parent/child" for a child row.
    public string KeyPath { get; }

    public UpgradeItemKind Kind { get; }

    // update, addition, conflict or no-longer-shipped.
    public string KindWire => Kind switch
    {
        UpgradeItemKind.Update => "update",
        UpgradeItemKind.Addition => "addition",
        UpgradeItemKind.Conflict => "conflict",
        _ => "no-longer-shipped",
    };

    // One plain sentence, for the rationale and the printed plan.
    public string Reason { get; }

    // The fields the new seed changed (an update or a conflict).
    public IReadOnlyList<string> Fields { get; }

    // The fields the client changed (a conflict, when the old seed is known).
    public IReadOnlyList<string> ClientFields { get; }

    // The fields the new seed no longer has, which an upsert cannot clear: they stay as they are.
    public IReadOnlyList<string> KeptFields { get; }

    public string LogicalName => ConfigurationEntities.LogicalNameOf(Entity);

    public JsonTreeNode ToJson()
    {
        var members = new List<KeyValuePair<string, JsonTreeNode>>
        {
            JsonNodes.Member("entity", Entity),
            JsonNodes.Member("key", KeyPath),
            JsonNodes.Member("change", KindWire),
            JsonNodes.Member("reason", Reason),
        };
        if (Fields.Count > 0)
        {
            members.Add(JsonNodes.Member("fields", JsonTreeNode.CreateArray(Fields.Select(JsonTreeNode.FromString))));
        }

        if (ClientFields.Count > 0)
        {
            members.Add(JsonNodes.Member("clientFields", JsonTreeNode.CreateArray(ClientFields.Select(JsonTreeNode.FromString))));
        }

        if (KeptFields.Count > 0)
        {
            members.Add(JsonNodes.Member("keptFields", JsonTreeNode.CreateArray(KeptFields.Select(JsonTreeNode.FromString))));
        }

        return JsonTreeNode.CreateObject(members);
    }
}

// The plan of one upgrade (document 21, section 4.9; B21-12): the rows the upgrade draft proposes to change, the
// rows it keeps and lists, and the draft's patch document. The engine never applies it on its own: the upgrade draft
// goes through validation, submit and acceptance like any configuration change.
public sealed class UpgradePlan
{
    internal UpgradePlan(bool hasOldSeed, int baseVersionNumber, IEnumerable<UpgradeItem> items, IEnumerable<JsonTreeNode> operations)
    {
        HasOldSeed = hasOldSeed;
        BaseVersionNumber = baseVersionNumber;
        List<UpgradeItem> all = items.ToList();
        Updates = new ReadOnlyCollection<UpgradeItem>(all.Where(i => i.Kind == UpgradeItemKind.Update).ToList());
        Additions = new ReadOnlyCollection<UpgradeItem>(all.Where(i => i.Kind == UpgradeItemKind.Addition).ToList());
        Conflicts = new ReadOnlyCollection<UpgradeItem>(all.Where(i => i.Kind == UpgradeItemKind.Conflict).ToList());
        NoLongerShipped = new ReadOnlyCollection<UpgradeItem>(all.Where(i => i.Kind == UpgradeItemKind.NoLongerShipped).ToList());
        Operations = new ReadOnlyCollection<JsonTreeNode>(operations.ToList());
    }

    // True when the seed the version in force came from was kept, so the compare is three-way. False for a store from an
    // earlier build: the compare then reads Origin (shipped rows that differ are updates, local rows are conflicts).
    public bool HasOldSeed { get; }

    // The version in force, which the upgrade draft starts from.
    public int BaseVersionNumber { get; }

    public IReadOnlyList<UpgradeItem> Updates { get; }

    public IReadOnlyList<UpgradeItem> Additions { get; }

    public IReadOnlyList<UpgradeItem> Conflicts { get; }

    public IReadOnlyList<UpgradeItem> NoLongerShipped { get; }

    // The draft operations, parents before children: an upsert per update and addition, a retire for an update the new seed
    // retires.
    public IReadOnlyList<JsonTreeNode> Operations { get; }

    // True when the plan proposes a change. A plan with only conflicts and rows no longer shipped proposes no draft.
    public bool HasChanges => Operations.Count > 0;

    // "3 updates and 2 additions" in words.
    public string Summary
    {
        get
        {
            return "Upgrade to the shipped presets: " + Count(Updates.Count, "update", "updates") + " and " + Count(Additions.Count, "addition", "additions")
                + (Conflicts.Count + NoLongerShipped.Count == 0 ? string.Empty : "; " + Count(Conflicts.Count, "conflict", "conflicts") + " and " + Count(NoLongerShipped.Count, "row no longer shipped", "rows no longer shipped") + " kept as they are")
                + ".";
        }
    }

    // The upgrade draft's rationale (C46 Proposal Rationale): what the engine proposes, and every row it keeps and lists.
    public IReadOnlyList<string> RationaleLines
    {
        get
        {
            var lines = new List<string>
            {
                "The engine proposes this upgrade to the presets the release ships (document 21, section 4.9). Nothing changes until a configuration admin accepts it, and a client's own changes are kept.",
                Summary,
                HasOldSeed
                    ? "Compared three ways: the seed the version in force came from, the new seed, and the working set."
                    : "No seed was kept for the version in force, so rows are compared by origin: a shipped row that differs is an update, a local row that differs is a conflict.",
            };
            lines.AddRange(Conflicts.Select(i => "Conflict, kept as it is: " + i.LogicalName + " `" + i.KeyPath + "`: " + i.Reason));
            lines.AddRange(NoLongerShipped.Select(i => "No longer shipped, kept as it is: " + i.LogicalName + " `" + i.KeyPath + "`."));
            lines.AddRange(Updates.Where(i => i.KeptFields.Count > 0).Select(i => "Kept fields the new seed no longer has: " + i.LogicalName + " `" + i.KeyPath + "`: " + string.Join(", ", i.KeptFields) + "."));
            return lines;
        }
    }

    public string Rationale => string.Join("\n", RationaleLines);

    // The upgrade draft's patch document: { schemaVersion, manifest, operations } (document 21, section 8.2).
    public JsonTreeNode PatchDocument => JsonTreeNode.CreateObject(
        JsonNodes.Member("schemaVersion", "1.0"),
        JsonNodes.Member("manifest", JsonTreeNode.CreateObject(
            JsonNodes.Member("kind", "patch"),
            JsonNodes.Member("baseVersionNumber", JsonTreeNode.FromInt64(BaseVersionNumber)),
            JsonNodes.Member("summary", Summary))),
        JsonNodes.Member("operations", JsonTreeNode.CreateArray(Operations)));

    public JsonTreeNode ToJson()
    {
        return JsonTreeNode.CreateObject(
            JsonNodes.Member("comparedBy", HasOldSeed ? "kept-seed" : "origin"),
            JsonNodes.Member("baseVersionNumber", JsonTreeNode.FromInt64(BaseVersionNumber)),
            JsonNodes.Member("summary", Summary),
            JsonNodes.Member("counts", JsonTreeNode.CreateObject(
                JsonNodes.Member("updates", JsonTreeNode.FromInt64(Updates.Count)),
                JsonNodes.Member("additions", JsonTreeNode.FromInt64(Additions.Count)),
                JsonNodes.Member("conflicts", JsonTreeNode.FromInt64(Conflicts.Count)),
                JsonNodes.Member("noLongerShipped", JsonTreeNode.FromInt64(NoLongerShipped.Count)),
                JsonNodes.Member("operations", JsonTreeNode.FromInt64(Operations.Count)))),
            JsonNodes.Member("updates", JsonTreeNode.CreateArray(Updates.Select(i => i.ToJson()))),
            JsonNodes.Member("additions", JsonTreeNode.CreateArray(Additions.Select(i => i.ToJson()))),
            JsonNodes.Member("conflicts", JsonTreeNode.CreateArray(Conflicts.Select(i => i.ToJson()))),
            JsonNodes.Member("noLongerShipped", JsonTreeNode.CreateArray(NoLongerShipped.Select(i => i.ToJson()))));
    }

    private static string Count(int n, string one, string many)
    {
        return n + " " + (n == 1 ? one : many);
    }
}

// The compare of a product upgrade (document 21, section 4.9; B21-12). Pure: it reads three bundles and returns
// a plan; it writes nothing and reads no clock.
//
// For each entity and key path (child rows too, each a row of its own; a parent is compared without its child array):
// | Case                                                         | The plan                                              |
// | Shipped row the client did not change, changed in the new seed | Update (an upsert of the fields the seed changed)    |
// | Shipped row the client changed, changed in the new seed too   | Conflict: kept, listed                                |
// | Row new in the new seed                                       | Addition, unless the client retired or holds the key  |
// | Row the new seed no longer has                                | No longer shipped: never deleted, listed              |
// | Row the client added                                          | Untouched                                             |
//
// "The client did not change it" means the working set row equals the old seed row, with origin ignored. So a row an
// earlier upgrade updated (origin local, as every row an accepted draft touches) still reads as unchanged by the client.
// Without the old seed (a store from an earlier build) the compare reads Origin instead: a shipped row that differs from
// the new seed is an update, a local row that differs is a conflict, and a local row the new seed lacks is the client's.
// Retired rows of the new seed are never added, and a field the new seed no longer has stays (an upsert cannot clear it).
public static class UpgradePlanner
{
    public static UpgradePlan Plan(JsonTreeNode? oldSeedBundle, JsonTreeNode newSeedBundle, JsonTreeNode workingSetBundle, int baseVersionNumber)
    {
        if (newSeedBundle == null)
        {
            throw new ArgumentNullException(nameof(newSeedBundle));
        }

        if (workingSetBundle == null)
        {
            throw new ArgumentNullException(nameof(workingSetBundle));
        }

        if (baseVersionNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(baseVersionNumber), "Version numbers start at 1.");
        }

        bool hasOld = oldSeedBundle != null && oldSeedBundle.Kind == JsonTreeKind.Object;
        Dictionary<string, ContentRow> old = hasOld ? Index(oldSeedBundle!) : new Dictionary<string, ContentRow>(StringComparer.Ordinal);
        Dictionary<string, ContentRow> next = Index(newSeedBundle);
        Dictionary<string, ContentRow> working = Index(workingSetBundle);

        var items = new List<UpgradeItem>();
        var parentOps = new List<KeyValuePair<string, JsonTreeNode>>();
        var childOps = new List<KeyValuePair<string, JsonTreeNode>>();

        IEnumerable<string> ids = next.Keys.Union(old.Keys, StringComparer.Ordinal).Union(working.Keys, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal);
        foreach (string id in ids)
        {
            old.TryGetValue(id, out ContentRow? o);
            next.TryGetValue(id, out ContentRow? n);
            working.TryGetValue(id, out ContentRow? w);
            ContentRow any = (n ?? w ?? o)!;
            List<KeyValuePair<string, JsonTreeNode>> ops = IsChild(any.Entity) ? childOps : parentOps;

            if (w == null)
            {
                // Not in the working set: a row new in the seed is an addition. A retired new row is never added.
                if (n != null && n.IsActive)
                {
                    items.Add(new UpgradeItem(n.Entity, n.KeyPath, UpgradeItemKind.Addition, "new in the release's presets."));
                    ops.Add(Op(id, Upsert(n.Entity, n.KeyPath, Values(n, all: true))));
                }

                continue;
            }

            if (n == null)
            {
                // The new seed no longer has the row. Listed when it was shipped, and kept as it is; a client's own row is
                // untouched.
                bool wasShipped = hasOld ? o != null : !IsLocal(w);
                if (wasShipped && w.IsActive)
                {
                    items.Add(new UpgradeItem(w.Entity, w.KeyPath, UpgradeItemKind.NoLongerShipped, "the release's presets no longer have this row, so it stays as it is."));
                }

                continue;
            }

            if (hasOld && o == null)
            {
                // A key new in the seed that the working set already holds: the client's own row, or one it retired.
                if (Same(w, n))
                {
                    continue;
                }

                string why = !w.IsActive
                    ? "the release adds this key, and the client retired a row with it, so it stays retired."
                    : "the release adds this key, and the client has its own row with it, so the client's row stays.";
                items.Add(new UpgradeItem(w.Entity, w.KeyPath, UpgradeItemKind.Conflict, why, ChangedFields(w, n)));
                continue;
            }

            if (hasOld)
            {
                // Three-way: the seed changed the row only when the new seed differs from the old one.
                if (Same(o!, n))
                {
                    continue;
                }

                if (Same(w, o!))
                {
                    AddUpdate(items, ops, id, w, n);
                }
                else
                {
                    items.Add(new UpgradeItem(w.Entity, w.KeyPath, UpgradeItemKind.Conflict, "the client changed this row and the release changes it too, so the client's row stays.", ChangedFields(o!, n), ChangedFields(o!, w)));
                }

                continue;
            }

            // No old seed: compare by Origin.
            if (Same(w, n))
            {
                continue;
            }

            if (IsLocal(w))
            {
                items.Add(new UpgradeItem(w.Entity, w.KeyPath, UpgradeItemKind.Conflict, "the row is local (the client changed it) and differs from the release's presets, so the client's row stays.", ChangedFields(w, n)));
            }
            else
            {
                AddUpdate(items, ops, id, w, n);
            }
        }

        IEnumerable<JsonTreeNode> operations = parentOps.Concat(childOps).Select(p => p.Value);
        return new UpgradePlan(hasOld, baseVersionNumber, items, operations);
    }

    // An update: the fields the new seed changed, as one upsert, or a retire when the new seed retires the row.
    private static void AddUpdate(List<UpgradeItem> items, List<KeyValuePair<string, JsonTreeNode>> ops, string id, ContentRow w, ContentRow n)
    {
        string[] changed = ChangedFields(w, n).ToArray();
        string[] kept = changed.Where(f => f != "isActive" && !HasValue(n, f)).ToArray();
        if (w.IsActive && !n.IsActive)
        {
            items.Add(new UpgradeItem(w.Entity, w.KeyPath, UpgradeItemKind.Update, "the release retires this row.", changed));
            ops.Add(new KeyValuePair<string, JsonTreeNode>(id, JsonTreeNode.CreateObject(
                JsonNodes.Member("op", "retire"),
                JsonNodes.Member("entity", w.Entity),
                JsonNodes.Member("key", w.KeyPath))));
            return;
        }

        var values = new List<KeyValuePair<string, JsonTreeNode>>();
        foreach (string field in changed.Where(f => !kept.Contains(f, StringComparer.Ordinal)))
        {
            values.Add(field == "isActive"
                ? JsonNodes.Member("isActive", JsonTreeNode.FromBoolean(n.IsActive))
                : new KeyValuePair<string, JsonTreeNode>(field, JsonNodes.Get(n.Node, field)!));
        }

        string reason = values.Count == 0
            ? "the release drops fields of this row, which stay as they are."
            : "the release changes " + string.Join(", ", values.Select(v => v.Key)) + ".";
        items.Add(new UpgradeItem(w.Entity, w.KeyPath, UpgradeItemKind.Update, reason, changed, keptFields: kept));
        if (values.Count > 0)
        {
            ops.Add(Op(id, Upsert(w.Entity, w.KeyPath, JsonTreeNode.CreateObject(values))));
        }
    }

    private static KeyValuePair<string, JsonTreeNode> Op(string id, JsonTreeNode op)
    {
        return new KeyValuePair<string, JsonTreeNode>(id, op);
    }

    private static JsonTreeNode Upsert(string entity, string keyPath, JsonTreeNode values)
    {
        return JsonTreeNode.CreateObject(
            JsonNodes.Member("op", "upsert"),
            JsonNodes.Member("entity", entity),
            JsonNodes.Member("key", keyPath),
            JsonNodes.Member("values", values));
    }

    // A row's own fields: without its key, its origin and its child array (each child is an operation of its own).
    private static JsonTreeNode Values(ContentRow row, bool all)
    {
        ConfigurationEntities.TryGet(row.Entity, out ConfigurationEntity? info);
        return JsonTreeNode.CreateObject(row.Node.Members.Where(m => m.Key != "key" && m.Key != "origin" && (info?.ChildField == null || m.Key != info.ChildField) && (all || m.Key != "isActive")));
    }

    // Equal as content: origin ignored, a parent without its children, an absent field the same as null, and the active
    // flag by its meaning (absent is active).
    private static bool Same(ContentRow a, ContentRow b)
    {
        return !ChangedFields(a, b).Any();
    }

    private static IEnumerable<string> ChangedFields(ContentRow before, ContentRow after)
    {
        ConfigurationEntities.TryGet(after.Entity, out ConfigurationEntity? info);
        IEnumerable<string> names = before.Node.Members.Select(m => m.Key)
            .Union(after.Node.Members.Select(m => m.Key), StringComparer.Ordinal)
            .Where(n => n != "key" && n != "origin" && (info?.ChildField == null || n != info.ChildField))
            .OrderBy(n => n, StringComparer.Ordinal);
        foreach (string name in names)
        {
            if (name == "isActive")
            {
                if (before.IsActive != after.IsActive)
                {
                    yield return name;
                }

                continue;
            }

            JsonTreeNode? a = JsonNodes.Get(before.Node, name);
            JsonTreeNode? b = JsonNodes.Get(after.Node, name);
            bool aSet = a != null && a.Kind != JsonTreeKind.Null;
            bool bSet = b != null && b.Kind != JsonTreeKind.Null;
            if (aSet != bSet || (aSet && !a!.Equals(b)))
            {
                yield return name;
            }
        }
    }

    private static bool HasValue(ContentRow row, string field)
    {
        JsonTreeNode? value = JsonNodes.Get(row.Node, field);
        return value != null && value.Kind != JsonTreeKind.Null;
    }

    private static bool IsLocal(ContentRow row)
    {
        return string.Equals(JsonNodes.GetString(row.Node, "origin"), "local", StringComparison.Ordinal);
    }

    private static bool IsChild(string entity)
    {
        return ConfigurationEntities.TryGet(entity, out ConfigurationEntity? info) && info.IsChild;
    }

    // Every keyed row of a bundle by entity and key path. A repeated key (a V03 error) keeps its first row.
    private static Dictionary<string, ContentRow> Index(JsonTreeNode bundle)
    {
        ConfigurationContent content = ConfigurationContent.FromEntitiesNode(JsonNodes.Get(bundle, "entities"));
        var index = new Dictionary<string, ContentRow>(StringComparer.Ordinal);
        foreach (ContentRow row in content.Rows)
        {
            if (row.Key == null)
            {
                continue;
            }

            string id = row.Entity + "\u0000" + row.KeyPath;
            if (!index.ContainsKey(id))
            {
                index.Add(id, row);
            }
        }

        return index;
    }
}
