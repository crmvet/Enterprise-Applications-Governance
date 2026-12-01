using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Engine.Testing.InMemory;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The store key rows the engine bootstrap writes, on SQLite, without Azure: the store key table holds exactly the rows
// the entity catalog computes for every row the store holds. The measure case on Azure SQL
// (SqlServerMeasureTests.TheBootstrapWritesTheseStoreKeyRows) compares its own counts with this same bootstrap.
public sealed class BootstrapStoreKeyTests
{
    [Fact]
    public void TheBootstrapOfBalancedWritesTheStoreKeyRowsTheCatalogComputes()
    {
        BootstrapKeys.SqliteRun run = BootstrapKeys.OnSqlite("balanced");

        Assert.True(run.Outcome == RuntimeOutcome.Allowed, run.Outcome);
        Assert.Equal(run.Computed, run.After);

        // The directory was seeded before the bootstrap and keeps its keys; every other key row is the bootstrap's.
        Assert.Equal(World.DirectoryKinds().Count(), run.Before["principal-reference / Entra Object Id"]);
        Assert.Equal(new[] { "principal-reference / Entra Object Id" }, run.Before.Keys);
        Assert.Equal(run.Before["principal-reference / Entra Object Id"], run.After["principal-reference / Entra Object Id"]);

        // Every live configuration row of version 1 holds its key path; the client binding patch's three bindings and two
        // grants hold their alternate keys; the accepted bootstrap decision holds its record number.
        Assert.All(run.LiveRowsByEntity, e => Assert.Equal(e.Value, run.Written[e.Key + " / Key"]));
        Assert.True(run.LiveRowsByEntity.Count > 20, run.LiveRowsByEntity.Count.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(3, run.Written["role-group-binding / Role+Entra Group+Binding Method"]);
        Assert.Equal(2, run.Written["workload-grant / Principal+Workload Role"]);
        Assert.Equal(1, run.Written["decision / Record Number"]);
        Assert.Equal(run.Written.Values.Sum(), run.After.Values.Sum() - run.Before.Values.Sum());
    }
}

// The engine bootstrap with the fixture client binding patch, and the store key rows it leaves, counted per entity and
// key name as "entity / Key Name".
internal static class BootstrapKeys
{
    // One bootstrap on a new SQLite file: the key rows before (the directory) and after, the catalog's computation over
    // every row after, and the live configuration rows per entity.
    public sealed record SqliteRun(
        string Outcome,
        SortedDictionary<string, long> Before,
        SortedDictionary<string, long> After,
        SortedDictionary<string, long> Computed,
        SortedDictionary<string, long> LiveRowsByEntity)
    {
        public SortedDictionary<string, long> Written => Changes(Before, After);
    }

    // The directory is in the store already. Runs as the fixture's first person with install rights, on the fixture date.
    public static RuntimeOutcome Run(IStoreUnderTest store, string presetKey)
    {
        using IDisposable caller = TestCaller.Enter();
        var runtime = new EngineRuntime(store.Records, store.Configuration, World.Catalog, clock: new ManualClock(World.AsOf));
        return runtime.Bootstrap(World.PersonOne, presetKey, null, hasInstallRights: true, clientBinding: World.ClientBinding);
    }

    public static SqliteRun OnSqlite(string presetKey)
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            using RowStoreUnderTest store = Stores.NewSqlite(file);
            World.SeedDirectory(store);
            SortedDictionary<string, long> before = SqliteRows(file);
            RuntimeOutcome outcome = Run(store, presetKey);
            SortedDictionary<string, long> after = SqliteRows(file);
            var live = new SortedDictionary<string, long>(StringComparer.Ordinal);
            foreach (EntityInfo entity in store.Store.Catalog.Entities.Where(e => e.StoreKeys.Any(k => k.UsesKeyPath)))
            {
                long rows = store.Store.Rows(entity.Key).Count(r => r.Key != null);
                if (rows > 0)
                {
                    live[entity.Key] = rows;
                }
            }

            return new SqliteRun(outcome.Outcome, before, after, Computed(store.Store), live);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Stores.TryDelete(folder);
        }
    }

    // The key rows the catalog computes for every row the store holds.
    public static SortedDictionary<string, long> Computed(RowStore store)
    {
        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (EntityInfo entity in store.Catalog.Entities.Where(e => e.StoreKeys.Count > 0))
        {
            foreach (StoredRow row in store.Rows(entity.Key))
            {
                foreach (StoreKeyValue value in StoreKeyChanges.Values(entity.StoreKeys, row.Key, row.Columns))
                {
                    Add(counts, entity.Key + " / " + value.Key.Name, 1);
                }
            }
        }

        return counts;
    }

    // The SQLite store's key table (RowKey), read through a connection of its own.
    public static SortedDictionary<string, long> SqliteRows(string file)
    {
        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        using var connection = new SqliteConnection("Data Source=" + file + ";Mode=ReadOnly;Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT \"Entity\", \"KeyName\", COUNT(*) FROM \"RowKey\" GROUP BY \"Entity\", \"KeyName\"";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            counts[reader.GetString(0) + " / " + reader.GetString(1)] = reader.GetInt64(2);
        }

        return counts;
    }

    // after minus before, per key; keys whose count did not change are left out.
    public static SortedDictionary<string, long> Changes(IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> after)
    {
        var changes = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (string key in before.Keys.Union(after.Keys))
        {
            long change = (after.TryGetValue(key, out long a) ? a : 0) - (before.TryGetValue(key, out long b) ? b : 0);
            if (change != 0)
            {
                changes[key] = change;
            }
        }

        return changes;
    }

    public static void Add(IDictionary<string, long> counts, string key, long count)
    {
        counts[key] = (counts.TryGetValue(key, out long now) ? now : 0) + count;
    }
}
