using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Azure.Stores;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Presets;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host.Seeding;

/// <summary>
/// The work of the local server's install commands, apart from reading the command line: the bootstrap of version 1 on
/// an empty store (document 21, section 4.8) and the comparison an upgrade starts from (section 4.9). Only the person who
/// can run the migrations against the database runs these commands; no HTTP route reaches them, because before version 1
/// no role is bound, so a route would be open to anyone.
/// </summary>
public static class ProductInstall
{
    /// <summary>The client app the bootstrap names as performer.</summary>
    public const string BootstrapClientApp = "bootstrap command";

    /// <summary>The client app the upgrade names as performer.</summary>
    public const string UpgradeClientApp = "upgrade-configuration command";

    /// <summary>
    /// Bootstraps version 1 on an empty store: the full preset and overlays the installer chose and the client binding
    /// patch, which the engine's bootstrap takes and applies after the presets, accepted by the person named as decider
    /// (the install right is the command's: no HTTP caller ever has it). The seed bundle version 1 came from is kept after
    /// the engine commits. Refuses a store that already has a version, a decider that is not an Entra object ID, and a
    /// selection or client binding patch that does not validate as version 1, before anything is written; the engine
    /// refuses a binding file that also carries draft operations.
    /// <para>
    /// The decider is named on the command line, not signed in: the engine stamps the writes with that person as the
    /// decider and the command as the client app, and the bootstrap's Audit Entry also records who ran the command
    /// (<paramref name="installOperator"/>, by default the operating system account, <see cref="CurrentOperator"/>) and
    /// that the decider was named, not signed in. Anyone who can write to the database can name any object ID, so the
    /// operator is what says who ran it.
    /// </para>
    /// <para>
    /// Version 1 binds the product roles to the client's groups through the client binding patch, so a person in the
    /// configuration admin group makes the second change. Each group the patch binds gets its Principal Reference (kind
    /// group, labeled as its binding is) before the engine runs, as the engine checks that a binding names a group; a
    /// reference already on record is kept. When the engine refuses, the references this command wrote are removed again,
    /// so a refused bootstrap leaves the store as it was. Without a binding patch, version 1 binds no role.
    /// </para>
    /// </summary>
    public static InstallOutcome Bootstrap(
        IProductStore store,
        PresetCatalog catalog,
        string presetKey,
        IEnumerable<string>? overlays,
        JsonTreeNode? clientBinding,
        string deciderObjectId,
        DateTime? nowUtc = null,
        string? installOperator = null)
    {
        if (store == null)
        {
            throw new ArgumentNullException(nameof(store));
        }

        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        List<string> overlayKeys = overlays?.ToList() ?? new List<string>();
        if (!Guid.TryParseExact(deciderObjectId ?? string.Empty, "D", out Guid decider))
        {
            return InstallOutcome.Refused("The decider is named by an Entra object ID (a GUID, such as 00000000-0000-4000-8000-000000000000): the person who accepts version 1.");
        }

        // Setup work as the person named: on Azure SQL every read and write of the command carries that person, so the
        // row-level security filter shows the store's rows whatever identity runs the command.
        string deciderId = decider.ToString("D", CultureInfo.InvariantCulture);
        using IDisposable caller = StoreCallContext.Enter(new StoreCallContext(deciderId, null, ActorKindMeaning.Person, "bootstrap-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), clientApp: BootstrapClientApp));
        if (store.HasInForceVersion)
        {
            return InstallOutcome.Refused("The store already has a configuration version in force, so nothing was written. Every change now follows a configuration change decision, not the bootstrap.");
        }

        DateTime now = nowUtc.HasValue ? DateTime.SpecifyKind(nowUtc.Value, DateTimeKind.Utc) : DateTime.UtcNow;

        // The groups the client binding patch binds, each with the label of its first binding.
        IReadOnlyList<KeyValuePair<string, string>> groups = BindingGroups(clientBinding);
        List<KeyValuePair<string, PrincipalKind>> kinds = PrincipalKinds(store).ToList();
        var newGroups = groups.Where(g => !kinds.Any(k => string.Equals(k.Key, g.Key, StringComparison.OrdinalIgnoreCase))).ToList();
        kinds.AddRange(newGroups.Select(g => new KeyValuePair<string, PrincipalKind>(g.Key, PrincipalKind.Group)));

        // Version 1 as the installer asked for it, validated before any write, so a wrong key or a binding to a user
        // instead of a group is refused with the validator's reasons.
        try
        {
            ProductSeeding.CompileVersion(catalog, presetKey, overlayKeys, clientBinding, kinds, now);
        }
        catch (ConfigurationInputException e)
        {
            return InstallOutcome.Invalid(e.Code + " " + e.Message);
        }
        catch (InvalidOperationException e)
        {
            return InstallOutcome.Invalid(e.Message);
        }

        // The Principal Reference of each group the binding names and the store does not hold yet (kind group), so the
        // engine can check that every binding names a group (document 21, section 4.8).
        List<string> written = RecordGroups((IRecordStore)store, newGroups);

        var runtime = new EngineRuntime(store, store, catalog);
        string ranBy = string.IsNullOrWhiteSpace(installOperator) ? CurrentOperator() : installOperator!.Trim();
        RuntimeOutcome outcome = runtime.Bootstrap(CallerIdentity.Person(deciderId, null, BootstrapClientApp), presetKey, overlayKeys, hasInstallRights: true, clientBinding: clientBinding, installOperator: ranBy);
        if (!outcome.Succeeded)
        {
            RemoveRows((IRecordStore)store, "principal-reference", written);
            return new InstallOutcome(InstallOutcome.Refusal, false, outcome.Reasons.Select(r => r.Code + ": " + r.Message).Concat(new[] { "Nothing was written." }), outcome);
        }

        InForceVersion probe = ((IConfigurationStore)store).ProbeInForceVersion()
            ?? throw new InvalidOperationException("The bootstrap committed, but the store answers no version in force.");
        var lines = new List<string>
        {
            "Bootstrapped " + probe.ConfigurationSetKey + " version " + probe.VersionNumber + " (" + outcome.SnapshotHash + ") from preset " + presetKey
                + (overlayKeys.Count == 0 ? string.Empty : " with overlays " + string.Join(", ", overlayKeys)) + ".",
            "Decided by " + deciderId + " (named, not signed in) as decision " + outcome.RowId + ", performed by the " + BootstrapClientApp + ", run by " + ranBy + ".",
        };
        if (groups.Count > 0)
        {
            int bindings = ArrayItems(BindingOperations(clientBinding)).Count(o => Js.Text(o, "entity") == "role-group-binding");
            lines.Add("Bound the product roles to " + groups.Count + " group" + (groups.Count == 1 ? string.Empty : "s") + " through " + bindings + " role group binding" + (bindings == 1 ? string.Empty : "s")
                + (written.Count == 0 ? "." : ", and recorded the Principal Reference of " + written.Count + " group" + (written.Count == 1 ? string.Empty : "s") + "."));
        }

        // Version 1 is committed. A seed bundle that cannot be kept leaves a store an upgrade still reads: it falls back
        // to the presets version 1 names, as for a store from an earlier build.
        SeedBundle bundle = ProductSeedBundles.Compose(catalog, probe.ConfigurationSetKey, presetKey, overlayKeys, SeedBundleSources.Bootstrap, probe.VersionNumber, null, now);
        try
        {
            store.KeepSeedBundle(bundle);
            lines.Add("Kept seed bundle " + bundle.ContentHash + ".");
        }
        catch (Exception e) when (e is StoreConflictException || e is System.Data.Common.DbException)
        {
            lines.Add("Version 1 is in force, but its seed bundle was not kept (" + e.Message + "). An upgrade reads the presets version 1 names instead.");
            return new InstallOutcome(InstallOutcome.Bootstrapped, true, lines, outcome);
        }

        return new InstallOutcome(InstallOutcome.Bootstrapped, true, lines, outcome, bundle);
    }

    /// <summary>
    /// Who runs an install command, as this machine knows them: the operating system account and the machine name
    /// ("operating system account installer@build-01"). The bootstrap records it as its operator, because the decider it
    /// names never signed in.
    /// </summary>
    public static string CurrentOperator()
    {
        string user = string.IsNullOrWhiteSpace(Environment.UserName) ? "unknown" : Environment.UserName;
        string machine = string.IsNullOrWhiteSpace(Environment.MachineName) ? "unknown" : Environment.MachineName;
        return "operating system account " + user + "@" + machine;
    }

    /// <summary>
    /// The configuration upgrade (document 21, section 4.9): the version in force, the seed it came from (the kept
    /// bundle, or none for a store from an earlier build), the seed this build's presets give for the same selection, and
    /// any upgrade draft still open. When the seeds differ, the engine's upgrade planner compares the three and the engine
    /// proposes the result as one Configuration Draft it creates itself (draft reason upgrade), and the command keeps the
    /// new seed with that draft's ID. Nothing is accepted on its own: configuration admins submit and accept the draft like
    /// any change. A dry run plans and validates, and writes nothing. With nothing to change, no draft is created.
    /// </summary>
    public static InstallOutcome CompareForUpgrade(IProductStore store, PresetCatalog catalog, bool dryRun, DateTime? nowUtc = null)
    {
        if (store == null)
        {
            throw new ArgumentNullException(nameof(store));
        }

        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        using IDisposable caller = StoreCallContext.Enter(new StoreCallContext(EngineKeys.EnginePrincipalId, CallerEntry.Engine, ActorKindMeaning.Engine, "upgrade-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture), clientApp: UpgradeClientApp, clientAppVerified: true));
        InForceVersion? probe = ((IConfigurationStore)store).ProbeInForceVersion();
        if (probe == null)
        {
            return InstallOutcome.Refused("No configuration version is in force, so there is nothing to upgrade. Run the bootstrap first.");
        }

        IReadOnlyList<SeedBundle> bundles = store.SeedBundles(probe.ConfigurationSetKey);
        OpenUpgradeDraft? open = ProductSeedBundles.OpenUpgrade(bundles, store);
        if (open != null)
        {
            return new InstallOutcome(InstallOutcome.UpgradeOpen, true, new[]
            {
                "An upgrade draft is open: Configuration Draft " + open.ConfigurationDraftId + " (" + open.DraftStatus + "), staged " + Day(open.Bundle.StagedOnUtc) + " from seed " + open.Bundle.ContentHash + ".",
                "Submit and accept it, or withdraw it, before the next upgrade. Nothing was written.",
            }, openDraft: open);
        }

        SeedBundle? kept = ProductSeedBundles.InForce(bundles, store, probe.VersionNumber);
        IReadOnlyList<string>? selection = kept?.PresetKeys ?? SelectionOf(((IConfigurationStore)store).GetVersion(probe.ConfigurationSetKey, probe.VersionNumber)?.ContentJson, catalog);
        if (selection == null || selection.Count == 0)
        {
            return InstallOutcome.Refused("Version " + probe.VersionNumber + " names no preset it was based on, and the store keeps no seed bundle, so this build cannot tell which presets to compare.");
        }

        // This build's seed for the same selection, to compare by Content Hash. It is never kept from here: an upgrade keeps
        // its bundle with the upgrade draft it proposes.
        SeedBundle next;
        try
        {
            next = ProductSeedBundles.Compose(catalog, probe.ConfigurationSetKey, selection[0], selection.Skip(1), SeedBundleSources.Seed, probe.VersionNumber, null, nowUtc ?? DateTime.UtcNow);
        }
        catch (ConfigurationInputException e)
        {
            return InstallOutcome.Invalid("This build cannot compose the presets " + string.Join(", ", selection) + ": " + e.Message);
        }

        string from = kept == null ? "no seed is kept for it (a store from an earlier build)" : "it came from seed " + kept.ContentHash + " (" + string.Join(", ", kept.PresetKeys) + ")";
        if (kept != null && string.Equals(kept.ContentHash, next.ContentHash, StringComparison.Ordinal))
        {
            return new InstallOutcome(InstallOutcome.UpToDate, true, new[]
            {
                probe.ConfigurationSetKey + " version " + probe.VersionNumber + " is in force, and " + from + ".",
                "This build's presets give the same seed, so there is nothing to upgrade. Nothing was written.",
            }, keptBundle: kept, nextBundle: next);
        }

        var lines = new List<string>
        {
            probe.ConfigurationSetKey + " version " + probe.VersionNumber + " is in force, and " + from + ".",
            "This build's presets give seed " + next.ContentHash + " (" + string.Join(", ", next.PresetKeys) + ").",
        };

        // The engine plans the upgrade and proposes it as its own draft (B21-12; document 26, B26-23): only the engine's
        // caller, which this command builds in process, reaches it.
        var runtime = new EngineRuntime(store, store, catalog);
        RuntimeOutcome outcome = runtime.ProposeUpgrade(CallerIdentity.Engine(clientApp: UpgradeClientApp), kept?.Content, next.Content, dryRun);
        if (!outcome.Succeeded)
        {
            lines.AddRange(outcome.Reasons.Select(r => r.Code + ": " + r.Message));
            lines.Add("Nothing was written.");
            return new InstallOutcome(InstallOutcome.Refusal, false, lines, outcome, keptBundle: kept, nextBundle: next);
        }

        JsonTreeNode? planned = Js.Member(outcome.Payload, "plan");
        lines.Add("The plan: " + (Js.Text(planned, "summary") ?? "no summary") + (Js.Text(planned, "comparedBy") == "origin" ? " Rows were compared by origin, as no seed is kept." : string.Empty));
        long errors = Js.Number(outcome.Payload, "errorCount") ?? 0;
        long warnings = Js.Number(outcome.Payload, "warningCount") ?? 0;
        string? draftId = Js.Text(outcome.Payload, "configurationDraftId");
        if (dryRun)
        {
            lines.Add(Js.Flag(outcome.Payload, "isValid") == false
                ? "The draft would not validate: " + errors + " error(s) and " + warnings + " warning(s). Nothing was written."
                : "The draft would validate, with " + warnings + " warning(s). Nothing was written.");
            return new InstallOutcome(InstallOutcome.UpgradePlanned, true, lines, outcome, keptBundle: kept, nextBundle: next);
        }

        if (draftId == null)
        {
            lines.Add("Nothing in the version in force needs to change, so no upgrade draft was created.");
            return new InstallOutcome(InstallOutcome.UpToDate, true, lines, outcome, keptBundle: kept, nextBundle: next);
        }

        // The new seed is kept with the upgrade draft, so the next upgrade compares against it once the draft is accepted.
        SeedBundle proposed = ProductSeedBundles.Compose(catalog, probe.ConfigurationSetKey, selection[0], selection.Skip(1), SeedBundleSources.Upgrade, null, draftId, nowUtc ?? DateTime.UtcNow);
        try
        {
            store.KeepSeedBundle(proposed);
        }
        catch (Exception e) when (e is StoreConflictException || e is System.Data.Common.DbException)
        {
            lines.Add("Configuration Draft " + draftId + " proposes the upgrade, but its seed bundle was not kept (" + e.Message + "). The next run compares against the seed of the version in force.");
            return new InstallOutcome(InstallOutcome.UpgradeProposed, true, lines, outcome, keptBundle: kept, nextBundle: next);
        }

        lines.Add("Configuration Draft " + draftId + " proposes the upgrade (" + (errors == 0 ? "valid" : errors + " error(s)") + ", " + warnings + " warning(s)); kept seed bundle " + proposed.ContentHash + " with it.");
        lines.Add("Nothing changes until a configuration admin submits it and the change is accepted. Where the separation rules ask for it, a second admin accepts it.");
        return new InstallOutcome(InstallOutcome.UpgradeProposed, true, lines, outcome, keptBundle: kept, nextBundle: next);
    }

    // The groups a client binding patch binds: each Entra group object ID of a role group binding upsert, once, with the
    // label of its first binding (a group named only by ID is labeled by it).
    private static IReadOnlyList<KeyValuePair<string, string>> BindingGroups(JsonTreeNode? clientBinding)
    {
        var groups = new List<KeyValuePair<string, string>>();
        foreach (JsonTreeNode op in ArrayItems(BindingOperations(clientBinding)))
        {
            JsonTreeNode? values = Js.Member(op, "values");
            string? group = Js.Text(op, "entity") == "role-group-binding" && Js.Text(op, "op") == "upsert" ? Js.Text(values, "entraGroupObjectId") : null;
            if (group != null && !groups.Any(g => string.Equals(g.Key, group, StringComparison.OrdinalIgnoreCase)))
            {
                groups.Add(new KeyValuePair<string, string>(group, Js.Text(values, "label") ?? "Group " + group));
            }
        }

        return groups;
    }

    // The operations of a client binding patch, in the forms an install gives it: an array, or a patch document with
    // operations or bindingOperations.
    private static JsonTreeNode? BindingOperations(JsonTreeNode? clientBinding)
    {
        if (clientBinding == null || clientBinding.Kind == JsonTreeKind.Null)
        {
            return null;
        }

        return clientBinding.Kind == JsonTreeKind.Array ? clientBinding : Js.Member(clientBinding, "bindingOperations") ?? Js.Member(clientBinding, "operations");
    }

    private static IReadOnlyList<JsonTreeNode> ArrayItems(JsonTreeNode? array)
    {
        return array != null && array.Kind == JsonTreeKind.Array ? array.Items : Array.Empty<JsonTreeNode>();
    }

    // Records a Principal Reference of kind group for each group, in one transaction. Returns the new row IDs.
    private static List<string> RecordGroups(IRecordStore store, IReadOnlyList<KeyValuePair<string, string>> groups)
    {
        var ids = new List<string>();
        if (groups.Count == 0)
        {
            return ids;
        }

        using IStoreTransaction tx = store.Begin();
        foreach (KeyValuePair<string, string> group in groups)
        {
            string id = tx.NewId("principal-reference");
            tx.Create("principal-reference", id, null, Js.Obj(
                ("principalKind", JsonTreeNode.FromString(EngineContract.PrincipalKinds.ToWire(PrincipalKind.Group))),
                ("entraObjectId", JsonTreeNode.FromString(group.Key)),
                ("displayLabel", JsonTreeNode.FromString(group.Value)),
                ("isErased", JsonTreeNode.False)));
            ids.Add(id);
        }

        tx.Commit();
        return ids;
    }

    // Removes rows this command wrote, when the bootstrap that needed them was refused.
    private static void RemoveRows(IRecordStore store, string entity, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        using IStoreTransaction tx = store.Begin();
        foreach (string id in ids)
        {
            tx.Delete(entity, id);
        }

        tx.Commit();
    }

    // The preset selection a version's content names: its manifest's Based On Preset Key, then the overlays it applied.
    private static IReadOnlyList<string>? SelectionOf(JsonTreeNode? content, PresetCatalog catalog)
    {
        JsonTreeNode? manifest = Js.Member(content, "manifest");
        string? full = Js.Text(manifest, "basedOnPresetKey");
        if (full == null || !ConfigurationKey.IsValid(full))
        {
            return null;
        }

        var keys = new List<string> { full };
        foreach (JsonTreeNode applied in Js.Items(manifest, "appliedPresets"))
        {
            string? key = Js.Text(applied, "presetKey");
            if (key != null && key != full && catalog.TryGet(key, out PresetSource? preset) && preset.IsOverlay && !keys.Contains(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    // The principal kinds of the store's Principal References, as the engine's bootstrap reads them.
    private static IReadOnlyList<KeyValuePair<string, PrincipalKind>> PrincipalKinds(IRecordReader store)
    {
        var kinds = new List<KeyValuePair<string, PrincipalKind>>();
        foreach (StoredRow row in store.Query(RowQuery.For("principal-reference")))
        {
            string? objectId = row.Text("entraObjectId");
            if (objectId != null && EngineContract.PrincipalKinds.TryParse(row.Text("principalKind"), out PrincipalKind kind))
            {
                kinds.Add(new KeyValuePair<string, PrincipalKind>(objectId, kind));
            }
        }

        return kinds;
    }

    private static string Day(DateTime utc)
    {
        return utc.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
    }
}

/// <summary>What an install command did, as lines for the person who ran it.</summary>
public sealed class InstallOutcome
{
    /// <summary>Version 1 was created.</summary>
    public const string Bootstrapped = "bootstrapped";

    /// <summary>The command was refused; nothing was written.</summary>
    public const string Refusal = "refused";

    /// <summary>The selection or the binding does not validate; nothing was written.</summary>
    public const string Invalidity = "invalid";

    /// <summary>The seed of the version in force equals this build's seed.</summary>
    public const string UpToDate = "up-to-date";

    /// <summary>An upgrade draft is open; the command returns it.</summary>
    public const string UpgradeOpen = "upgrade-open";

    /// <summary>The seeds differ, and the engine proposed the upgrade as its own draft.</summary>
    public const string UpgradeProposed = "upgrade-proposed";

    /// <summary>A dry run: the seeds differ, and the plan was made and validated with nothing written.</summary>
    public const string UpgradePlanned = "upgrade-planned";

    /// <summary>Creates the outcome.</summary>
    public InstallOutcome(
        string outcome,
        bool succeeded,
        IEnumerable<string> lines,
        RuntimeOutcome? engine = null,
        SeedBundle? keptBundle = null,
        SeedBundle? nextBundle = null,
        OpenUpgradeDraft? openDraft = null)
    {
        Outcome = outcome;
        Succeeded = succeeded;
        Lines = lines.ToList();
        Engine = engine;
        KeptBundle = keptBundle;
        NextBundle = nextBundle;
        OpenDraft = openDraft;
    }

    /// <summary>One of the outcome words above.</summary>
    public string Outcome { get; }

    /// <summary>True when the command did what it was asked, or found nothing to do.</summary>
    public bool Succeeded { get; }

    /// <summary>What to print.</summary>
    public IReadOnlyList<string> Lines { get; }

    /// <summary>The engine's answer, for the bootstrap and the upgrade.</summary>
    public RuntimeOutcome? Engine { get; }

    /// <summary>The bootstrap's kept bundle, or the bundle the version in force came from.</summary>
    public SeedBundle? KeptBundle { get; }

    /// <summary>The seed this build's presets give, for an upgrade.</summary>
    public SeedBundle? NextBundle { get; }

    /// <summary>The upgrade draft still open.</summary>
    public OpenUpgradeDraft? OpenDraft { get; }

    internal static InstallOutcome Refused(string line)
    {
        return new InstallOutcome(Refusal, false, new[] { line });
    }

    internal static InstallOutcome Invalid(string line)
    {
        return new InstallOutcome(Invalidity, false, new[] { line });
    }
}
