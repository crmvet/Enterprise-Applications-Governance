using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Product.Engine.Core.Contract;

namespace Product.Mcp.Core.Backend;

// Live Microsoft reads as the signed-in person, behind ports. Tests bind recorded fixtures; no real client is built
// yet. The server exchanges the person's token for a Graph or Power Platform API token on behalf of the person
// (document 24, section 4.1, hop 5). Rosters and the inventory are read live and never stored (D-15). With no client bound, the tools that need one answer upstream_unavailable.

// Microsoft Graph as the person: group members, a group's existence and users' account state.
public interface IDirectoryReader
{
    // The members of an Entra group, as far as Graph lets the person see them.
    DirectoryAnswer<IReadOnlyList<DirectoryObject>> GroupMembers(BackendCaller asPerson, string groupObjectId);

    // The group, or null when it does not exist.
    DirectoryAnswer<DirectoryObject?> Group(BackendCaller asPerson, string groupObjectId);

    // A user's account state and leave date.
    DirectoryAnswer<DirectoryUserState> UserState(BackendCaller asPerson, string objectId);

    // Direct app role assignments of the server's app, with the role each grants (for check_role_bindings).
    DirectoryAnswer<IReadOnlyList<DirectAssignment>> DirectAssignments(BackendCaller asPerson);

    // The groups among groupObjectIds the member is in (list_teams with memberObjectId, the person page's "member of").
    // A directory that can answers in one read for the person (Graph: the person's transitive groups), not one read
    // per group (security review). By default: the members of each group, read one group at a time; a group
    // that did not answer is left out and counted in notRead.
    DirectoryAnswer<IReadOnlyList<string>> MemberGroups(BackendCaller asPerson, string memberObjectId, IReadOnlyList<string> groupObjectIds, out int notRead)
    {
        notRead = 0;
        var found = new List<string>();
        foreach (string group in groupObjectIds)
        {
            DirectoryAnswer<IReadOnlyList<DirectoryObject>> answer = GroupMembers(asPerson, group);
            if (!answer.Answered)
            {
                notRead++;
                continue;
            }

            if (answer.Value.Any(m => string.Equals(m.ObjectId, memberObjectId, StringComparison.OrdinalIgnoreCase)))
            {
                found.Add(group);
            }
        }

        return DirectoryAnswer<IReadOnlyList<string>>.Of(found);
    }
}

// Marks a directory reader that answers from the demo personas, not from Entra (a demo install or a local run): pages
// then say where the holders come from.
public interface IDemoDirectory
{
}

// An estate's inventory as the admin: the Power Platform inventory (POST {PowerPlatformAPI url}/resourcequery/resources/query,
// delegated only), and Microsoft's agent registry (GET {Graph}/copilot/admin/catalog/packages, wave 11), each read live.
public interface IInventoryReader
{
    DirectoryAnswer<InventoryPage> Query(BackendCaller asAdmin, string estateKey, IReadOnlyList<string>? environmentIds, string? skipToken);

    // True when this reader reads the estate live (wave 11). A gap check run that names no estates reads every active
    // estate this answers true for, so an estate the install has not turned on, such as Microsoft's agent registry
    // without its licence and permission, never stops the run; a run that names one answers what the reader says. By
    // default every estate but the agent registry, which a reader reads only when it says so.
    bool ReadsEstate(string estateKey) => !string.Equals(estateKey, EngineKeys.AgentRegistryEstate, StringComparison.Ordinal);
}

// One answer from a live read: the value, or why the upstream did not answer. Never a token.
public sealed class DirectoryAnswer<T>
{
    private DirectoryAnswer(bool answered, T value, string? problem)
    {
        Answered = answered;
        Value = value;
        Problem = problem;
    }

    public bool Answered { get; }

    public T Value { get; }

    public string? Problem { get; }

    public static DirectoryAnswer<T> Of(T value)
    {
        return new DirectoryAnswer<T>(true, value, null);
    }

    public static DirectoryAnswer<T> Unavailable(string problem)
    {
        return new DirectoryAnswer<T>(false, default!, problem);
    }
}

public sealed class DirectoryObject
{
    public DirectoryObject(string objectId, string displayLabel, string principalKind = "user")
    {
        ObjectId = objectId;
        DisplayLabel = displayLabel;
        PrincipalKind = principalKind;
    }

    public string ObjectId { get; }

    public string DisplayLabel { get; }

    // An engine principal kind: user, group, service-principal, managed-identity, agent-identity, agent-user.
    public string PrincipalKind { get; }
}

public sealed class DirectoryUserState
{
    public DirectoryUserState(string state, DateTime? leavesOnUtc = null, string? displayLabel = null)
    {
        State = state;
        LeavesOnUtc = leavesOnUtc;
        DisplayLabel = displayLabel;
    }

    // enabled, disabled, deleted or unknown.
    public string State { get; }

    public DateTime? LeavesOnUtc { get; }

    public string? DisplayLabel { get; }
}

public sealed class DirectAssignment
{
    public DirectAssignment(DirectoryObject principal, string roleKey, string where)
    {
        Principal = principal;
        RoleKey = roleKey;
        Where = where;
    }

    public DirectoryObject Principal { get; }

    public string RoleKey { get; }

    // Where the assignment was found, such as "app role assignment on the server's app".
    public string Where { get; }
}

public sealed class InventoryItem
{
    public InventoryItem(
        string externalId,
        string sourceType,
        string labelAsSeen,
        string? targetAsSeen = null,
        string? componentKindKey = null,
        string? suggestedClaimantObjectId = null,
        string? url = null,
        string? listedOwnerObjectId = null,
        string? agentIdentityId = null,
        string? appId = null,
        bool? listsOwner = null)
    {
        ExternalId = externalId;
        SourceType = sourceType;
        LabelAsSeen = labelAsSeen;
        TargetAsSeen = targetAsSeen;
        ComponentKindKey = componentKindKey;
        SuggestedClaimantObjectId = suggestedClaimantObjectId;
        Url = url;
        ListedOwnerObjectId = listedOwnerObjectId != null && Guid.TryParse(listedOwnerObjectId, out _) ? listedOwnerObjectId : null;
        AgentIdentityId = string.IsNullOrWhiteSpace(agentIdentityId) || agentIdentityId.Length > 400 ? null : agentIdentityId.Trim();
        AppId = string.IsNullOrWhiteSpace(appId) || appId.Length > 400 ? null : appId.Trim();

        // A listed owner is an owner the source lists, so an item that names one lists an owner.
        ListsOwner = ListedOwnerObjectId != null && listsOwner == false ? true : listsOwner;
    }

    public string ExternalId { get; }

    public string SourceType { get; }

    public string LabelAsSeen { get; }

    public string? TargetAsSeen { get; }

    public string? ComponentKindKey { get; }

    public string? SuggestedClaimantObjectId { get; }

    // A link that opens the item in its tool, when the source gives one (O23 Url). The Power Platform inventory gives
    // none, so the live reader leaves it empty; an admin's own list may carry one (compare_inventory_list).
    public string? Url { get; }

    // The owner Microsoft lists for the item (the inventory's properties.ownerId, never its creator), as an object ID.
    // The gap check compares it with the owners of a registered component the item matches and keeps only whether they
    // differ and when it compared (document 23, the matched step); the ID itself is never stored. Null when the item
    // lists no owner. An empty or non-GUID value reads as none, so a stray value never stops a run.
    public string? ListedOwnerObjectId { get; }

    // The Microsoft Entra agent identity an agent in Microsoft's agent registry names (its package's agentIdentityId). A
    // registered component that holds it as its External Id matches the item when none holds the package ID (wave 11).
    // Compared, never stored.
    public string? AgentIdentityId { get; }

    // The app ID a registry package names (appId): matched after the package ID and the agent identity. Never stored.
    public string? AppId { get; }

    // Whether the source lists any owner for the item, a person or a group. Null when the source does not say (the Power
    // Platform inventory). Microsoft's agent registry says: false for an agent it lists without an owner, which the run
    // records on the component it matches (Listed Owner Missing) and brings to a flagged-agent decision (wave 11).
    public bool? ListsOwner { get; }
}

public sealed class InventoryPage
{
    public InventoryPage(IEnumerable<InventoryItem> items, string? nextSkipToken, string? adminRoleUsed, int ownersNotRead = 0)
    {
        Items = new ReadOnlyCollection<InventoryItem>((items ?? Enumerable.Empty<InventoryItem>()).ToList());
        NextSkipToken = nextSkipToken;
        AdminRoleUsed = adminRoleUsed;
        OwnersNotRead = Math.Max(0, ownersNotRead);
    }

    // The items of this page whose owners could not be read (Microsoft's agent registry: an agent's detail answered 403 or
    // 404, or did not answer in time). Their owner state is unknown for this run, so no flag is set or cleared (wave 11).
    public int OwnersNotRead { get; }

    public IReadOnlyList<InventoryItem> Items { get; }

    // Null on the last page.
    public string? NextSkipToken { get; }

    // The directory role the admin used, when the token's wids claim names it (document 24, tool 35; UNVERIFIED).
    public string? AdminRoleUsed { get; }
}

// Microsoft's agent registry (wave 11, C-104).
public static class AgentRegistry
{
    // The registry's page in the Microsoft 365 admin center (Agents, All agents, Registry): the evidence every registry item
    // and the registry-no-owner flag link. Microsoft documents no link to one agent, so the page is the link, never a
    // component's own Url.
    public const string PageUrl = "https://admin.microsoft.com/#/agents/all/registry";
}
