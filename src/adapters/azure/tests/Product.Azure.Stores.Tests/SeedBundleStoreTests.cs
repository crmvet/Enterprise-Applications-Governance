using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Validation;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The seed bundles in the row stores (host.SeedBundle on Azure SQL, SeedBundle in SQLite): a kept bundle reads back
// exactly, Balanced's whole composed bundle included, for its own working set only and in the order it was staged; a
// bundle is kept once and never changes; and engine dumps leave the table out. The same cases run on SQLite and, when
// PRODUCT_TEST_SQLSERVER is set, on Azure SQL. Every case uses a working set key of its own, so the Azure SQL cases can
// share one database.
public abstract class SeedBundleStoreTests
{
    protected static readonly DateTime Staged = new(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Lazy<JsonTreeNode> Balanced = new(() => Compose("balanced"));

    protected abstract StoreKind Kind { get; }

    [Fact]
    public void AKeptBundleReadsBackExactlyForItsOwnSetInTheOrderItWasStaged()
    {
        using RowStoreUnderTest store = Create();
        string set = SetKey();
        string draft = Guid.NewGuid().ToString("D");
        var later = new SeedBundle(Guid.NewGuid().ToString("D"), set, SeedBundleSources.Upgrade, null, draft, new[] { "balanced", "small-team" }, Small(set), Staged.AddDays(30));
        var first = new SeedBundle(Guid.NewGuid().ToString("D"), set, SeedBundleSources.Bootstrap, 1, null, new[] { "balanced" }, Balanced.Value, Staged);
        store.Store.KeepSeedBundle(later);
        store.Store.KeepSeedBundle(first);
        store.Store.KeepSeedBundle(new SeedBundle(Guid.NewGuid().ToString("D"), set + "-other", SeedBundleSources.Seed, 1, null, new[] { "starter" }, Small(set + "-other"), Staged));

        IReadOnlyList<SeedBundle> kept = store.Store.SeedBundles(set);
        Assert.Equal(new[] { first.SeedBundleId, later.SeedBundleId }, kept.Select(b => b.SeedBundleId));

        SeedBundle bootstrap = kept[0];
        Assert.Equal(set, bootstrap.ConfigurationSetKey);
        Assert.Equal(SeedBundleSources.Bootstrap, bootstrap.Source);
        Assert.Equal(1, bootstrap.VersionNumber);
        Assert.Null(bootstrap.ConfigurationDraftId);
        Assert.Equal(new[] { "balanced" }, bootstrap.PresetKeys);
        Assert.Equal(Balanced.Value, bootstrap.Content);
        Assert.Equal(CanonicalHash.ComputeContentHash(Balanced.Value), bootstrap.ContentHash);
        Assert.Equal(first.ContentHash, bootstrap.ContentHash);
        Assert.Equal(Staged, bootstrap.StagedOnUtc);
        Assert.Equal(DateTimeKind.Utc, bootstrap.StagedOnUtc.Kind);

        SeedBundle upgrade = kept[1];
        Assert.Equal(SeedBundleSources.Upgrade, upgrade.Source);
        Assert.Null(upgrade.VersionNumber);
        Assert.Equal(draft, upgrade.ConfigurationDraftId);
        Assert.Equal(new[] { "balanced", "small-team" }, upgrade.PresetKeys);
        Assert.Equal(later.ContentHash, upgrade.ContentHash);
        Assert.Equal(Staged.AddDays(30), upgrade.StagedOnUtc);

        Assert.Single(store.Store.SeedBundles(set + "-other"));
        Assert.Empty(store.Store.SeedBundles(SetKey()));
        Assert.Empty(store.Store.SeedBundles("Not A Key"));
    }

    [Fact]
    public void ABundleIsKeptOnceAndNeverChanges()
    {
        using RowStoreUnderTest store = Create();
        string set = SetKey();
        string id = Guid.NewGuid().ToString("D");
        store.Store.KeepSeedBundle(new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, new[] { "balanced" }, Small(set), Staged));
        StoreConflictException conflict = Assert.Throws<StoreConflictException>(() =>
            store.Store.KeepSeedBundle(new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, new[] { "starter" }, Small(set + "-changed"), Staged.AddDays(1))));
        Assert.Contains("kept already", conflict.Message, StringComparison.Ordinal);
        SeedBundle kept = Assert.Single(store.Store.SeedBundles(set));
        Assert.Equal(new[] { "balanced" }, kept.PresetKeys);
        Assert.Equal(Staged, kept.StagedOnUtc);
    }

    [Fact]
    public void EngineDumpsAndRowReadsLeaveTheBundlesOut()
    {
        using RowStoreUnderTest store = Create();
        string set = SetKey();
        string before = store.Dump();
        store.Store.KeepSeedBundle(new SeedBundle(Guid.NewGuid().ToString("D"), set, SeedBundleSources.Seed, 1, null, new[] { "balanced" }, Small(set), Staged));
        Assert.DoesNotContain("SeedBundle", store.Dump(), StringComparison.Ordinal);
        Assert.Equal(before.Length, store.Dump().Length);
        Assert.Null(store.Records.GetByKey("configuration-set", set));
    }

    private protected RowStoreUnderTest Create()
    {
        return Kind == StoreKind.Sqlite ? Stores.NewSqlite() : Stores.NewSqlServer();
    }

    // A working set key of the test's own: a configuration key, at most 64 characters.
    protected static string SetKey()
    {
        return "fixture-set-" + Guid.NewGuid().ToString("N").Substring(0, 20);
    }

    // A small bundle that is still a bundle.
    protected static JsonTreeNode Small(string marker)
    {
        return CanonicalJson.Parse("{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"bundle\",\"configurationSetKey\":\"" + marker + "\"},\"entities\":{}}");
    }

    private static JsonTreeNode Compose(string preset)
    {
        var issues = new ValidationIssues();
        ComposedConfiguration composed = new ConfigurationComposer(World.Catalog).Compose(ContentSource.Preset(preset), ValidationMode.Activation, issues);
        Assert.True(composed.IsComplete, string.Join(" | ", issues.Items.Select(i => i.Reason.Code)));
        return composed.Bundle;
    }
}

public sealed class SqliteSeedBundleTests : SeedBundleStoreTests
{
    protected override StoreKind Kind => StoreKind.Sqlite;

    // A file of schema version 4 has no seed bundle table: the store adds it on first use and records version 5, and
    // builds no store key again.
    [Fact]
    public void AFileOfVersionFourGetsTheTableOnFirstUse()
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            using (RowStoreUnderTest store = Stores.NewSqlite(file))
            {
                store.Seed("claim", "{\"claimKey\":\"unregistered|app|fixture-1\"}", "claim-1");
            }

            SqliteConnection.ClearAllPools();
            Execute(file, "DROP TABLE \"SeedBundle\"; DELETE FROM \"SchemaVersion\"; INSERT INTO \"SchemaVersion\" (\"Version\", \"AppliedOn\") VALUES (4, '2026-11-26T09:00:00.000Z');"
                + "INSERT INTO \"RowKey\" (\"Entity\", \"KeyName\", \"ValueHash\", \"Id\") VALUES ('claim', 'marker', X'00', 'claim-1');");

            string set = SetKey();
            using (RowStoreUnderTest upgraded = Stores.NewSqlite(file))
            {
                Assert.False(upgraded.Store.CanConnect());
                Assert.Empty(upgraded.Store.SeedBundles(set));
                Assert.True(upgraded.Store.CanConnect());
                upgraded.Store.KeepSeedBundle(new SeedBundle(Guid.NewGuid().ToString("D"), set, SeedBundleSources.Seed, 1, null, new[] { "balanced" }, Small(set), DateTime.UtcNow));
                Assert.Single(upgraded.Store.SeedBundles(set));
            }

            // The file goes to the schema version this build creates (6 sets the unique key values again, 7 adds the
            // notice outbox).
            SqliteConnection.ClearAllPools();
            Assert.Equal(7L, Scalar(file, "SELECT MAX(\"Version\") FROM \"SchemaVersion\""));

            // A file of version 4 keeps its store keys as they are: the marker row is still there.
            Assert.Equal(1L, Scalar(file, "SELECT COUNT(*) FROM \"RowKey\" WHERE \"KeyName\" = 'marker'"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Stores.TryDelete(folder);
        }
    }

    // A kept bundle whose content no longer hashes to its Content Hash was changed outside the product: the store
    // refuses to read it rather than let an upgrade compare against it.
    [Fact]
    public void ABundleChangedOutsideTheProductIsRefusedWhenRead()
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            string set = SetKey();
            using (RowStoreUnderTest store = Stores.NewSqlite(file))
            {
                store.Store.KeepSeedBundle(new SeedBundle("bundle-1", set, SeedBundleSources.Seed, 1, null, new[] { "balanced" }, Small(set), DateTime.UtcNow));
            }

            SqliteConnection.ClearAllPools();
            Execute(file, "UPDATE \"SeedBundle\" SET \"Content\" = '{\"entities\":{},\"manifest\":{},\"schemaVersion\":\"1.0\"}' WHERE \"SeedBundleId\" = 'bundle-1'");
            using (RowStoreUnderTest reopened = Stores.NewSqlite(file))
            {
                InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => reopened.Store.SeedBundles(set));
                Assert.Contains("does not hash to its Content Hash", refused.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Stores.TryDelete(folder);
        }
    }

    // What a bundle must name: its version (seed and bootstrap) or its upgrade draft (upgrade), never both; its full preset
    // first and each key once; a bundle as content.
    [Fact]
    public void ABundleNamesItsVersionOrItsUpgradeDraftAndItsPresets()
    {
        string set = SetKey();
        string id = Guid.NewGuid().ToString("D");
        JsonTreeNode content = Small(set);
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Bootstrap, null, null, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Seed, 0, null, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Bootstrap, 1, id, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Upgrade, null, null, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Upgrade, 2, id, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, "activation", 1, null, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, "Working Set", SeedBundleSources.Seed, 1, null, new[] { "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, Array.Empty<string>(), content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, new[] { "balanced", "balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, new[] { "Balanced" }, content, Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, new[] { "balanced" }, CanonicalJson.Parse("[]"), Staged));
        Assert.Throws<ArgumentException>(() => new SeedBundle("not an id", set, SeedBundleSources.Seed, 1, null, new[] { "balanced" }, content, Staged));

        var local = new SeedBundle(id, set, SeedBundleSources.Seed, 1, null, new[] { "balanced", "small-team" }, content, new DateTime(2026, 11, 27, 9, 0, 0, DateTimeKind.Unspecified));
        Assert.Equal(DateTimeKind.Utc, local.StagedOnUtc.Kind);
        Assert.Equal("[\"balanced\",\"small-team\"]", local.PresetKeysText);
        Assert.Equal(64, local.ContentHash.Length);
    }

    private static void Execute(string file, string sql)
    {
        using var connection = new SqliteConnection("Data Source=" + file);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(string file, string sql)
    {
        using var connection = new SqliteConnection("Data Source=" + file);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}

// Skipped unless PRODUCT_TEST_SQLSERVER is set.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class SqlServerSeedBundleTests : SeedBundleStoreTests
{
    protected override StoreKind Kind => StoreKind.SqlServer;
}
