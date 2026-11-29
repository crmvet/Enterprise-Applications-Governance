using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;

namespace Product.Azure.Stores;

// The seed bundles: the shipped presets and overlays a version of the working set came from, composed as one bundle, so
// a product upgrade can compare the seed the client started from, the seed this build ships and the working set in force
// (document 21, sections 4.8 and 4.9). A host table (host.SeedBundle on Azure SQL, sql/0010-seed-bundle.sql; SeedBundle
// in SQLite) outside the entity catalog: never a configuration row, never read by the engine, and left out of engine
// dumps. The local server's seed, bootstrap and upgrade-configuration commands write it. A bundle is kept once and never
// changes. It holds shipped preset content only, never the client binding patch, a name or other text a person wrote.

// Where a bundle came from.
public static class SeedBundleSources
{
    // The seed command of a local run or a demo install: version 1, seeded past the engine.
    public const string Seed = "seed";

    // The bootstrap command of an install: version 1, accepted by the person named as decider.
    public const string Bootstrap = "bootstrap";

    // The upgrade-configuration command: the seed of an upgrade draft, which gives a version once it is accepted.
    public const string Upgrade = "upgrade";

    public static readonly IReadOnlyList<string> All = new ReadOnlyCollection<string>(new[] { Seed, Bootstrap, Upgrade });
}

// One kept seed bundle. Immutable.
public sealed class SeedBundle
{
    // The longest preset key list the Azure SQL column holds (nvarchar(4000), as JSON text).
    public const int MaxPresetKeysLength = 4000;

    // A new bundle: its Content Hash is computed from the content, as the engine hashes a snapshot (canonical JSON,
    // SHA-256). A bundle from the seed or the bootstrap names the version it gave; a bundle from an upgrade names the
    // upgrade draft, and no version until that draft is accepted.
    public SeedBundle(
        string seedBundleId,
        string configurationSetKey,
        string source,
        int? versionNumber,
        string? configurationDraftId,
        IEnumerable<string> presetKeys,
        JsonTreeNode content,
        DateTime stagedOnUtc)
        : this(seedBundleId, configurationSetKey, source, versionNumber, configurationDraftId, presetKeys, content, null, stagedOnUtc)
    {
    }

    private SeedBundle(
        string seedBundleId,
        string configurationSetKey,
        string source,
        int? versionNumber,
        string? configurationDraftId,
        IEnumerable<string> presetKeys,
        JsonTreeNode content,
        string? storedHash,
        DateTime stagedOnUtc)
    {
        if (!IsId(seedBundleId))
        {
            throw new ArgumentException("A seed bundle ID is 1 to " + RowStore.MaxIdLength + " printable ASCII characters, such as a GUID.", nameof(seedBundleId));
        }

        if (!ConfigurationKey.IsValid(configurationSetKey))
        {
            throw new ArgumentException("A seed bundle names its working set by a configuration key.", nameof(configurationSetKey));
        }

        if (source == null || !SeedBundleSources.All.Contains(source))
        {
            throw new ArgumentException("The seed bundle source \"" + source + "\" is not one of " + string.Join(", ", SeedBundleSources.All) + ".", nameof(source));
        }

        bool upgrade = source == SeedBundleSources.Upgrade;
        if (upgrade && (versionNumber.HasValue || !IsId(configurationDraftId)))
        {
            throw new ArgumentException("An upgrade bundle names its upgrade draft and no version: the draft gives the version once it is accepted.", nameof(configurationDraftId));
        }

        if (!upgrade && (!versionNumber.HasValue || versionNumber.Value < 1 || configurationDraftId != null))
        {
            throw new ArgumentException("A bundle from the " + source + " command names the version it gave and no draft.", nameof(versionNumber));
        }

        List<string> keys = (presetKeys ?? throw new ArgumentNullException(nameof(presetKeys))).ToList();
        if (keys.Count == 0 || keys.Any(k => !ConfigurationKey.IsValid(k)) || keys.Distinct(StringComparer.Ordinal).Count() != keys.Count)
        {
            throw new ArgumentException("A seed bundle lists its full preset first and then its overlays, each once, by configuration key.", nameof(presetKeys));
        }

        if (content == null || content.Kind != JsonTreeKind.Object)
        {
            throw new ArgumentException("A seed bundle's content is a bundle: a JSON object.", nameof(content));
        }

        SeedBundleId = seedBundleId;
        ConfigurationSetKey = configurationSetKey;
        Source = source;
        VersionNumber = versionNumber;
        ConfigurationDraftId = configurationDraftId;
        PresetKeys = new ReadOnlyCollection<string>(keys);
        Content = content;
        ContentHash = storedHash ?? CanonicalHash.ComputeContentHash(content);
        StagedOnUtc = Utc(stagedOnUtc);
        if (PresetKeysText.Length > MaxPresetKeysLength)
        {
            throw new ArgumentException("The preset key list is longer than " + MaxPresetKeysLength + " characters.", nameof(presetKeys));
        }
    }

    public string SeedBundleId { get; }

    public string ConfigurationSetKey { get; }

    // One of SeedBundleSources.
    public string Source { get; }

    // The version the bundle gave: 1 for the seed and the bootstrap; null for an upgrade, whose draft says it.
    public int? VersionNumber { get; }

    // The upgrade draft (C46) that proposes the bundle, for an upgrade.
    public string? ConfigurationDraftId { get; }

    // The full preset first, then the overlays in the order they were applied.
    public IReadOnlyList<string> PresetKeys { get; }

    // The composed bundle: { "schemaVersion", "manifest", "entities" }, every row stamped with its shipped origin.
    public JsonTreeNode Content { get; }

    // SHA-256 over the content's canonical JSON, 64 lowercase hex characters.
    public string ContentHash { get; }

    public DateTime StagedOnUtc { get; }

    // The preset keys as the stores keep them: a JSON array of strings.
    public string PresetKeysText => CanonicalJson.Write(JsonTreeNode.CreateArray(PresetKeys.Select(JsonTreeNode.FromString)), CanonicalProfile.Request);

    // The content as the stores keep it: canonical JSON that keeps every array in order, so it reads back exactly as it
    // was kept. The Content Hash is the snapshot form's, which sorts the rows of each entity by key, as for a version.
    public string ContentText => CanonicalJson.Write(Content, CanonicalProfile.Request);

    // A bundle as a store read it back: the hash it was kept with must be the hash of the content it holds, so a row
    // changed outside the product is refused rather than compared.
    public static SeedBundle FromStored(
        string seedBundleId,
        string configurationSetKey,
        string source,
        int? versionNumber,
        string? configurationDraftId,
        string presetKeysText,
        string contentHash,
        string contentText,
        DateTime stagedOnUtc)
    {
        JsonTreeNode content = CanonicalJson.Parse(contentText);
        if (!CanonicalHash.IsHash(contentHash) || !string.Equals(CanonicalHash.ComputeContentHash(content), contentHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Seed bundle " + seedBundleId + " holds content that does not hash to its Content Hash " + contentHash + ". A kept bundle never changes; remove the store or keep the row as evidence and stage the seed again.");
        }

        JsonTreeNode keys = CanonicalJson.Parse(presetKeysText);
        if (keys.Kind != JsonTreeKind.Array || keys.Items.Any(k => k.Kind != JsonTreeKind.String))
        {
            throw new InvalidOperationException("Seed bundle " + seedBundleId + " keeps its preset keys as something other than a JSON array of strings.");
        }

        return new SeedBundle(seedBundleId, configurationSetKey, source, versionNumber, configurationDraftId, keys.Items.Select(k => k.GetString()), content, contentHash, stagedOnUtc);
    }

    public override string ToString()
    {
        return "seed bundle " + SeedBundleId + " (" + Source + ", " + string.Join("+", PresetKeys) + ", " + ContentHash + ", staged " + StagedOnUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + ")";
    }

    private static bool IsId(string? id)
    {
        return !string.IsNullOrEmpty(id) && id!.Length <= RowStore.MaxIdLength && id.All(c => c >= '!' && c <= '~');
    }

    private static DateTime Utc(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc ? value : value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }
}

// The kept seed bundles of a store. Host bookkeeping for the install and upgrade commands; never an engine row.
public interface ISeedBundleStore
{
    // Keeps a bundle. Throws StoreConflictException when a bundle with this ID is kept already: a kept bundle never
    // changes.
    void KeepSeedBundle(SeedBundle bundle);

    // The bundles kept for a working set, oldest Staged On first, then by ID (ordinal).
    IReadOnlyList<SeedBundle> SeedBundles(string configurationSetKey);
}
