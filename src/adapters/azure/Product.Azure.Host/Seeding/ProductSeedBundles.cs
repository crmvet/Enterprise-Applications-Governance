using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Product.Azure.Stores;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Presets;
using Product.Engine.Configuration.Validation;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;

namespace Product.Azure.Host.Seeding;

/// <summary>
/// The seed bundles a store keeps (<see cref="ISeedBundleStore"/>): what a preset selection of this build composes to,
/// which kept bundle the version in force came from, and the upgrade draft that is still open (document 21, sections
/// 4.8 and 4.9). Reads and composes only: the seed, bootstrap and upgrade-configuration commands keep the bundles.
/// </summary>
public static class ProductSeedBundles
{
    // The composed bundle of each selection, per catalog: a catalog never changes once loaded, and a composition is the
    // same every time, so the seed of a selection is composed once per catalog.
    private static readonly ConditionalWeakTable<PresetCatalog, ConcurrentDictionary<string, JsonTreeNode>> Composed = new();

    /// <summary>
    /// Composes the shipped presets of a selection as one seed bundle of the working set: the full preset, then the
    /// overlays in order, every row stamped with its shipped origin. Never the client binding patch, which is the
    /// client's own. Throws <see cref="ConfigurationInputException"/> for a selection that cannot be composed, such as
    /// an unknown preset key or an overlay given as the full preset.
    /// </summary>
    public static SeedBundle Compose(
        PresetCatalog catalog,
        string configurationSetKey,
        string presetKey,
        IEnumerable<string>? overlays,
        string source,
        int? versionNumber,
        string? configurationDraftId,
        DateTime stagedOnUtc)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        List<string> overlayKeys = overlays?.ToList() ?? new List<string>();
        string selection = configurationSetKey + " " + string.Join("+", new[] { presetKey }.Concat(overlayKeys));
        JsonTreeNode content = Composed.GetValue(catalog, _ => new ConcurrentDictionary<string, JsonTreeNode>(StringComparer.Ordinal)).GetOrAdd(selection, _ =>
        {
            var issues = new ValidationIssues();
            ComposedConfiguration composed = new ConfigurationComposer(catalog).Compose(ContentSource.Preset(presetKey, overlayKeys), ValidationMode.Activation, issues, configurationSetKey);
            if (!composed.IsComplete)
            {
                string problems = string.Join(" | ", issues.Items.Where(i => i.Severity == ReasonSeverity.Error).Take(5).Select(i => i.Reason.Code + " " + i.Reason.Message));
                throw new ConfigurationInputException(Product.Engine.Core.Reasons.ReasonCodes.InputMalformed, "The presets " + string.Join(", ", new[] { presetKey }.Concat(overlayKeys)) + " do not compose: " + problems);
            }

            return composed.Bundle;
        });

        return new SeedBundle(
            Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture),
            configurationSetKey,
            source,
            versionNumber,
            configurationDraftId,
            new[] { presetKey }.Concat(overlayKeys),
            content,
            stagedOnUtc);
    }

    /// <summary>
    /// The kept bundle the version in force came from: of the bundles kept for the set, the one that gave the highest
    /// version at or below the version in force, the later staged on a tie. A seed or bootstrap bundle names its
    /// version; an upgrade bundle gives the Resulting Version of its upgrade draft once that draft is activated. Null
    /// when the store keeps none that gave a version, as for a store from a build before the seed bundles.
    /// </summary>
    public static SeedBundle? InForce(IReadOnlyList<SeedBundle> bundles, IRecordReader records, int versionInForce)
    {
        if (bundles == null)
        {
            throw new ArgumentNullException(nameof(bundles));
        }

        if (records == null)
        {
            throw new ArgumentNullException(nameof(records));
        }

        SeedBundle? best = null;
        int bestVersion = 0;
        foreach (SeedBundle bundle in bundles)
        {
            int? version = bundle.VersionNumber ?? ResultingVersion(records, bundle.ConfigurationDraftId);
            if (version.HasValue && version.Value <= versionInForce && version.Value >= bestVersion)
            {
                best = bundle;
                bestVersion = version.Value;
            }
        }

        return best;
    }

    /// <summary>
    /// The upgrade draft still open: the latest upgrade bundle whose Configuration Draft is a draft or submitted. Null when
    /// every upgrade draft was activated or discarded, or none was made.
    /// </summary>
    public static OpenUpgradeDraft? OpenUpgrade(IReadOnlyList<SeedBundle> bundles, IRecordReader records)
    {
        if (bundles == null)
        {
            throw new ArgumentNullException(nameof(bundles));
        }

        if (records == null)
        {
            throw new ArgumentNullException(nameof(records));
        }

        foreach (SeedBundle bundle in bundles.Where(b => b.Source == SeedBundleSources.Upgrade).Reverse())
        {
            StoredRow? draft = records.Get("configuration-draft", bundle.ConfigurationDraftId!);
            if (draft != null && EngineContract.DraftStatusMeanings.TryParse(draft.Text("draftStatus"), out DraftStatusMeaning status)
                && (status == DraftStatusMeaning.Draft || status == DraftStatusMeaning.Submitted))
            {
                return new OpenUpgradeDraft(bundle, draft.Id, EngineContract.DraftStatusMeanings.ToWire(status));
            }
        }

        return null;
    }

    private static int? ResultingVersion(IRecordReader records, string? draftId)
    {
        if (string.IsNullOrEmpty(draftId))
        {
            return null;
        }

        StoredRow? draft = records.Get("configuration-draft", draftId!);
        long? number = draft?.Number("resultingVersion");
        return draft != null && EngineContract.DraftStatusMeanings.TryParse(draft.Text("draftStatus"), out DraftStatusMeaning status)
            && status == DraftStatusMeaning.Activated && number.HasValue && number.Value > 0 && number.Value <= int.MaxValue
            ? (int)number.Value
            : null;
    }
}

/// <summary>An upgrade draft that is still open, with the seed bundle it proposes.</summary>
public sealed class OpenUpgradeDraft
{
    /// <summary>Creates the answer.</summary>
    public OpenUpgradeDraft(SeedBundle bundle, string configurationDraftId, string draftStatus)
    {
        Bundle = bundle;
        ConfigurationDraftId = configurationDraftId;
        DraftStatus = draftStatus;
    }

    /// <summary>The seed the draft proposes.</summary>
    public SeedBundle Bundle { get; }

    /// <summary>The open Configuration Draft.</summary>
    public string ConfigurationDraftId { get; }

    /// <summary>draft or submitted.</summary>
    public string DraftStatus { get; }
}
