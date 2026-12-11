using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Engine.Testing.InMemory;
using Xunit;

namespace Product.Azure.Stores.Tests;

// One open O29 Fix Request per item (wave 10, W10-06; S9-06), held by the database as well as the engine. The engine
// refuses a second ask while one is open, inside the call's transaction; two calls that race both pass that check, and
// the database lets only the first commit. The second call's commit is a store conflict, the engine runs the call once
// more, and the second run sees the first ask and refuses as fix.already-asked. The behavior on every row store is in
// StoreConformanceTests (RowStoresHoldOneOpenFixRequestPerItem); the script's text is in SqlScriptTests.
public sealed class FixRequestOpenItemTests
{
    private const string Signal = "owner-coverage";

    // ---- Through the engine ----

    // Two asks for one item that race: the other call's ask commits after this call's engine check read no open ask and
    // before this call commits. The store refuses this call's ask, the engine runs the call once more, and the second run
    // refuses it as already asked, naming the other ask. One open ask stays, the other call's.
    [Fact]
    public void TwoAsksThatRaceEndAsTheEnginesAlreadyAskedRefusal()
    {
        using IDisposable caller = TestCaller.Enter();
        using RowStoreUnderTest store = Stores.NewSqlite();
        store.SeedVersion(World.Version(1));
        string application = World.SeedDirectoryAndEstate(store);
        string racing = Guid.NewGuid().ToString("D");
        var records = new RacingRecords(store.Records, () =>
        {
            using IStoreTransaction tx = store.Records.Begin();
            tx.Create("fix-request", racing, null, Ask(application, "open", "FIX-0900"));
            tx.Commit();
        });
        var runtime = new EngineRuntime(records, store.Configuration, World.Catalog, clock: new ManualClock(World.AsOf));

        RuntimeOutcome outcome = runtime.Compose(World.PersonTwo, new ComposeRequest("ask_for_fix"), call => call.AskForFix(new FixAsk
        {
            Signal = Signal,
            ItemEntity = "business-application",
            ItemId = application,
            SubjectApplicationId = application,
            AskedPrincipalId = World.Person1,
            AskedPrincipalKind = "user",
            AskerBasis = "platform-admin",
            AskedBasis = "owner",
            ItemStands = true,
            AskedCanRead = true,
        }));

        Assert.True(records.Raced);
        Assert.Equal(2, records.Begun);
        Assert.Equal(OperationOutcomes.Refused, outcome.Outcome);
        Reason refusal = Assert.Single(outcome.Reasons, r => r.Severity == ReasonSeverity.Error);
        Assert.Equal(ReasonCodes.FixAlreadyAsked, refusal.Code);
        Assert.Contains("FIX-0900", refusal.Message);
        StoredRow open = Assert.Single(store.Records.Query(RowQuery.For("fix-request").Where("state", "open")));
        Assert.Equal(racing, open.Id);
    }

    // The same call with no race asks once and commits: the store's key refuses only a second open ask.
    [Fact]
    public void AnAskWithNoRaceCommitsOnce()
    {
        using IDisposable caller = TestCaller.Enter();
        using RowStoreUnderTest store = Stores.NewSqlite();
        store.SeedVersion(World.Version(1));
        string application = World.SeedDirectoryAndEstate(store);
        var records = new RacingRecords(store.Records, null);
        var runtime = new EngineRuntime(records, store.Configuration, World.Catalog, clock: new ManualClock(World.AsOf));

        RuntimeOutcome outcome = runtime.Compose(World.PersonTwo, new ComposeRequest("ask_for_fix"), call => call.AskForFix(new FixAsk
        {
            Signal = Signal,
            ItemEntity = "business-application",
            ItemId = application,
            SubjectApplicationId = application,
            AskedPrincipalId = World.Person1,
            AskedPrincipalKind = "user",
            AskerBasis = "platform-admin",
            AskedBasis = "owner",
            ItemStands = true,
            AskedCanRead = true,
        }));

        Assert.True(outcome.Succeeded, outcome.ToString());
        Assert.Equal(1, records.Begun);
        Assert.Single(store.Records.Query(RowQuery.For("fix-request").Where("state", "open")));
    }

    // ---- A SQLite file from an earlier build ----

    // A file of schema version 5 holds fix requests without their unique values. On first use the open ones gain them, so
    // a second open ask for the item is refused, and the closed one holds none, so it never blocks an ask.
    [Fact]
    public void ASqliteFileFromVersionFiveGetsTheOpenItemValuesOfItsOpenRequests()
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            using (IDisposable caller = TestCaller.Enter())
            using (RowStoreUnderTest store = Stores.NewSqlite(file))
            {
                store.Seed("fix-request", Ask("item-open", "open", "FIX-0001").ToString(), "ask-open");
                store.Seed("fix-request", Ask("item-closed", "closed", "FIX-0002").ToString(), "ask-closed");
            }

            ToVersionFive(file);
            Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM \"Row\" WHERE \"Entity\" = 'fix-request' AND \"UniqueKey\" IS NOT NULL"));

            using (IDisposable caller = TestCaller.Enter())
            using (RowStoreUnderTest upgraded = Stores.NewSqlite(file, "00000000-0000-4000-9003-"))
            {
                upgraded.Store.EnsureSchema();
                Assert.True(upgraded.Store.CanConnect());
                Assert.Throws<StoreConflictException>(() => upgraded.Seed("fix-request", Ask("item-open", "open", "FIX-0003").ToString(), Guid.NewGuid().ToString("D")));
                upgraded.Seed("fix-request", Ask("item-closed", "open", "FIX-0004").ToString(), Guid.NewGuid().ToString("D"));
            }

            // Wave 10 (W10-03): 7 adds the notice outbox, so the file goes to version 7.
            Assert.Equal(7L, Scalar(file, "SELECT MAX(\"Version\") FROM \"SchemaVersion\""));
            Assert.Equal(2L, Scalar(file, "SELECT COUNT(*) FROM \"Row\" WHERE \"Entity\" = 'fix-request' AND \"UniqueKey\" IS NOT NULL"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Stores.TryDelete(folder);
        }
    }

    // An earlier build could commit two open asks for one item in a race. Such a file is refused with the key named, and
    // left as it was: still at version 5, no unique value set.
    [Fact]
    public void ASqliteFileWithTwoOpenRequestsForOneItemIsRefusedAndLeftAsItWas()
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            using (IDisposable caller = TestCaller.Enter())
            using (RowStoreUnderTest store = Stores.NewSqlite(file))
            {
                store.Seed("fix-request", Ask("item-twice", "open", "FIX-0001").ToString(), "ask-1");
                store.Seed("fix-request", Ask("item-other", "open", "FIX-0002").ToString(), "ask-2");
            }

            // What a race under the earlier build left: both asks open for one item.
            ToVersionFive(file);
            Execute(file, "UPDATE \"Row\" SET \"Columns\" = '" + Ask("item-twice", "open", "FIX-0002") + "' WHERE \"Entity\" = 'fix-request' AND \"Id\" = 'ask-2'");

            using (RowStoreUnderTest upgraded = Stores.NewSqlite(file))
            {
                InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => upgraded.Store.EnsureSchema());
                Assert.Contains("two rows with one value of a unique key", refused.Message);
                Assert.Contains("fix-request signalKey and itemEntity and itemId \"" + Signal + "/business-application/item-twice\"", refused.Message);
                Assert.Contains("among the rows whose state is open", refused.Message);
                Assert.Contains("withdraw one", refused.Message);
                Assert.False(upgraded.Store.CanConnect());
            }

            Assert.Equal(5L, Scalar(file, "SELECT MAX(\"Version\") FROM \"SchemaVersion\""));
            Assert.Equal(0L, Scalar(file, "SELECT COUNT(*) FROM \"Row\" WHERE \"Entity\" = 'fix-request' AND \"UniqueKey\" IS NOT NULL"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Stores.TryDelete(folder);
        }
    }

    // ---- Helpers ----

    // An ask's columns as the engine writes them, for an item of the owner coverage signal.
    internal static JsonTreeNode Ask(string itemId, string state, string recordNumber)
    {
        return JsonTreeNode.CreateObject(new Dictionary<string, JsonTreeNode>(StringComparer.Ordinal)
        {
            { "recordNumber", JsonTreeNode.FromString(recordNumber) },
            { "name", JsonTreeNode.FromString("Fix: " + Signal) },
            { "signalKey", JsonTreeNode.FromString(Signal) },
            { "itemEntity", JsonTreeNode.FromString("business-application") },
            { "itemId", JsonTreeNode.FromString(itemId) },
            { "askedPrincipal", JsonTreeNode.FromString(World.Person1) },
            { "askedBy", JsonTreeNode.FromString(World.Person2) },
            { "askedOn", JsonTreeNode.FromString("2026-11-22T09:00:00Z") },
            { "state", JsonTreeNode.FromString(state) },
        });
    }

    // Makes the file look as schema version 5 left it: no unique value on any fix request.
    private static void ToVersionFive(string file)
    {
        SqliteConnection.ClearAllPools();
        Execute(file, "UPDATE \"Row\" SET \"UniqueKey\" = NULL WHERE \"Entity\" = 'fix-request'; DELETE FROM \"SchemaVersion\"; INSERT INTO \"SchemaVersion\" (\"Version\", \"AppliedOn\") VALUES (5, '2026-12-06T09:00:00.000Z');");
        Assert.Equal(5L, Scalar(file, "SELECT MAX(\"Version\") FROM \"SchemaVersion\""));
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
        SqliteConnection.ClearAllPools();
        using var connection = new SqliteConnection("Data Source=" + file);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    // The engine's record port with one race: just before the first transaction the engine begins is committed, another
    // call's work commits first (null: no race). Counts the transactions the engine begins.
    private sealed class RacingRecords : IRecordStore
    {
        private readonly IRecordStore _inner;
        private readonly Action? _race;

        public RacingRecords(IRecordStore inner, Action? race)
        {
            _inner = inner;
            _race = race;
        }

        public int Begun { get; private set; }

        public bool Raced { get; private set; }

        public string StoreId => _inner.StoreId;

        public StoredRow? Get(string entity, string id) => _inner.Get(entity, id);

        public StoredRow? GetByKey(string entity, string key) => _inner.GetByKey(entity, key);

        public IReadOnlyList<StoredRow> Query(RowQuery query) => _inner.Query(query);

        public IStoreTransaction Begin()
        {
            Begun++;
            return new Transaction(this, _inner.Begin());
        }

        private void BeforeCommit()
        {
            if (_race != null && !Raced)
            {
                Raced = true;
                _race();
            }
        }

        private sealed class Transaction : IStoreTransaction
        {
            private readonly RacingRecords _owner;
            private readonly IStoreTransaction _inner;

            public Transaction(RacingRecords owner, IStoreTransaction inner)
            {
                _owner = owner;
                _inner = inner;
            }

            public StoredRow? Get(string entity, string id) => _inner.Get(entity, id);

            public StoredRow? GetByKey(string entity, string key) => _inner.GetByKey(entity, key);

            public IReadOnlyList<StoredRow> Query(RowQuery query) => _inner.Query(query);

            public string NewId(string entity) => _inner.NewId(entity);

            public long NextRecordNumber(string entity, string prefix) => _inner.NextRecordNumber(entity, prefix);

            public void Create(string entity, string id, string? key, JsonTreeNode columns) => _inner.Create(entity, id, key, columns);

            public void Update(string entity, string id, JsonTreeNode columns) => _inner.Update(entity, id, columns);

            public void Delete(string entity, string id) => _inner.Delete(entity, id);

            public void Commit()
            {
                _owner.BeforeCommit();
                _inner.Commit();
            }

            public void Dispose() => _inner.Dispose();
        }
    }
}

// Migration 0014 on a live Azure SQL database (PRODUCT_TEST_SQLSERVER; skipped without it): the target is migrated 0001
// to the last script in order, so 0014 runs on a database at version 13. The three promoted columns and their unique
// index filtered to open requests are there under the policy; a fix request an older build wrote without the columns is
// outside the index until the runner's fill sets them, the fill stops with the key named when two open asks for one
// item meet, and once one of them is closed the fill sets the rest and the item takes no second open ask. Each case asks
// for items of its own, so the shared database's other rows do not count.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class FixRequestOpenItemSqlTests
{
    private const string Table = "[ops].[FixRequest]";

    [Fact]
    public void Migration14HoldsOneOpenFixRequestPerItemAsAFilteredUniqueIndex()
    {
        string connectionString = SqlServerTarget.RequireConnectionString();
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        Assert.True(SqlServerMigrations.AppliedVersion(connectionString) >= EntityCatalog.FixRequestOpenItemMigration);

        foreach ((string column, int length) in new[] { ("SignalKey", 41), ("ItemEntity", 65), ("ItemId", 201) })
        {
            Assert.Equal(2 * length, Scalar(connection, "SELECT COL_LENGTH(N'" + Table + "', N'" + column + "');"));
            Assert.Equal(2 * length, Scalar(connection, "SELECT COL_LENGTH(N'[ops].[FixRequestHistory]', N'" + column + "');"));
        }

        Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM sys.indexes WHERE [object_id] = OBJECT_ID(N'" + Table + "') AND [name] = N'UX_FixRequest_OpenItem' AND [is_unique] = 1 AND [has_filter] = 1 "
            + "AND [filter_definition] LIKE N'%[[]State]=N''open''%';"));
        Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM sys.security_predicates AS p JOIN sys.security_policies AS s ON s.[object_id] = p.[object_id] "
            + "WHERE s.[name] = N'" + SqlServerSchemaScript.PolicyName + "' AND s.[is_enabled] = 1 AND p.[predicate_type] = 0 AND p.[target_object_id] = OBJECT_ID(N'" + Table + "');"));
    }

    [Fact]
    public void TheFillSetsTheColumnsAnOlderBuildLeftEmptyAndStopsAtTwoOpenAsksForOneItem()
    {
        using RowStoreUnderTest store = Stores.NewSqlServer();
        string item = Guid.NewGuid().ToString("D") + " ";
        string older;
        string second;
        using (TestCaller.Enter())
        {
            older = store.Seed("fix-request", FixRequestOpenItemTests.Ask(item, "open", "FIX-9001").ToString());
        }

        // As an older build would leave it, written during the upgrade: the columns of 0014 empty, so the index does not
        // hold it, and a second open ask for the item commits.
        Execute("UPDATE " + Table + " SET [SignalKey] = NULL, [ItemEntity] = NULL, [ItemId] = NULL WHERE [Id] = @id;", older);
        using (TestCaller.Enter())
        {
            second = store.Seed("fix-request", FixRequestOpenItemTests.Ask(item, "open", "FIX-9002").ToString());
        }

        using (var connection = new SqlConnection(SqlServerTarget.RequireConnectionString()))
        {
            connection.Open();
            InvalidOperationException stopped = Assert.Throws<InvalidOperationException>(() => SqlServerMigrations.Fill(connection, EntityCatalog.Embedded, TextWriter.Null));
            Assert.Contains("[ops].[FixRequest].[ItemId]", stopped.Message);
            Assert.Contains("withdraw one", stopped.Message);
        }

        // One of them closes: the fill sets the rest, in the escaped form (the item ends in a space), and a second fill
        // changes nothing.
        using (TestCaller.Enter())
        {
            store.Replace("fix-request", second, FixRequestOpenItemTests.Ask(item, "closed", "FIX-9002").ToString());
        }

        using (var connection = new SqlConnection(SqlServerTarget.RequireConnectionString()))
        {
            connection.Open();
            Assert.True(SqlServerMigrations.Fill(connection, EntityCatalog.Embedded, TextWriter.Null) >= 1);
            Assert.Equal(0, SqlServerMigrations.Fill(connection, EntityCatalog.Embedded, TextWriter.Null));
        }

        Assert.Equal(item + PromotedColumn.PaddingEscape, Column(older, "ItemId"));
        using (TestCaller.Enter())
        {
            Assert.Throws<StoreConflictException>(() => store.Seed("fix-request", FixRequestOpenItemTests.Ask(item, "open", "FIX-9003").ToString()));
        }
    }

    private static int Scalar(SqlConnection connection, string sql)
    {
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string? Column(string id, string column)
    {
        using var connection = new SqlConnection(SqlServerTarget.RequireConnectionString());
        connection.Open();
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT [" + column + "] FROM " + Table + " WHERE [Id] = @id;";
        command.Parameters.Add(new SqlParameter("@id", System.Data.SqlDbType.VarChar, 36) { Value = id });
        object? value = command.ExecuteScalar();
        return value == null || value is DBNull ? null : (string)value;
    }

    private static void Execute(string sql, string id)
    {
        using var connection = new SqlConnection(SqlServerTarget.RequireConnectionString());
        connection.Open();
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.Add(new SqlParameter("@id", System.Data.SqlDbType.VarChar, 36) { Value = id });
        Assert.Equal(1, command.ExecuteNonQuery());
    }
}
