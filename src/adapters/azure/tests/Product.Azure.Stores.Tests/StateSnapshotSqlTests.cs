using System;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// O28 State Snapshot on a live Azure SQL database (wave 8, W8-01-5; PRODUCT_TEST_SQLSERVER, skipped without it): the
// target is migrated 0001 to 0012 in order, so 0012 runs on a database at version 11. Its table is an append-only ledger
// table under the security policy's filter predicate, the database refuses an update or a delete of a stored snapshot, and a second
// row for the same day meets the unique Snapshot Day as a store conflict, which the daily check reads as already taken.
// Ledger rows can never be deleted, so each case writes days of its own.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class StateSnapshotSqlTests
{
    private static string Row(string day)
    {
        return "{\"key\":\"state-snapshot:" + day + "\",\"snapshotDay\":\"" + day + "\",\"takenOn\":\"" + day + "T06:05:00Z\",\"trigger\":\"seed\",\"configurationVersion\":1,\"figuresVersion\":1,"
            + "\"registeredApplications\":3,\"ownerCoverage\":{\"covered\":2,\"all\":3},\"documentsCurrent\":{\"current\":1,\"all\":2},\"shareRegistered\":null,"
            + "\"reviewsOpen\":0,\"reviewsOverdue\":0,\"approvalsOpen\":0,\"approvalsOverdue\":0,\"aiDraftsWaiting\":0,\"byTierStage\":[],\"byPortfolio\":[]}";
    }

    // A day no other case or run of this database uses: a random day in the year 2400.
    private static string NewDay()
    {
        return new DateTime(2400, 1, 1).AddDays(Random.Shared.Next(0, 365 * 50)).ToString("yyyy'-'MM'-'dd", CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate()
    {
        string connectionString = SqlServerTarget.RequireConnectionString();
        using var connection = new SqlConnection(connectionString);
        connection.Open();
        // At least 12: later migrations (13, wave 9) run after it on the same database.
        Assert.True(SqlServerMigrations.AppliedVersion(connectionString) >= 12);

        // ledger_type 3: APPEND_ONLY_LEDGER_TABLE.
        Assert.Equal(3, Scalar(connection, "SELECT [ledger_type] FROM sys.tables WHERE [object_id] = OBJECT_ID(N'[ops].[StateSnapshot]');"));
        Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM sys.indexes WHERE [object_id] = OBJECT_ID(N'[ops].[StateSnapshot]') AND [name] = N'UX_StateSnapshot_SnapshotDay' AND [is_unique] = 1;"));
        Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM sys.security_predicates AS p JOIN sys.security_policies AS s ON s.[object_id] = p.[object_id] "
            + "WHERE s.[name] = N'" + SqlServerSchemaScript.PolicyName + "' AND s.[is_enabled] = 1 AND p.[predicate_type] = 0 AND p.[target_object_id] = OBJECT_ID(N'[ops].[StateSnapshot]');"));
    }

    [Fact]
    public void TheDatabaseRefusesAnUpdateADeleteAndASecondRowForTheSameDay()
    {
        using RowStoreUnderTest store = Stores.NewSqlServer();
        using IDisposable caller = TestCaller.Enter(ActorKindMeaning.Engine);
        string day = NewDay();
        string id = store.Seed("state-snapshot", Row(day), key: "state-snapshot:" + day);

        // The store refuses it first (class A), and the append-only ledger table refuses an update that went around it.
        Assert.Throws<InvalidOperationException>(() => store.Store.Replace("state-snapshot", id, CanonicalJson.Parse(Row(day))));
        using (var connection = new SqlConnection(SqlServerTarget.RequireConnectionString()))
        {
            connection.Open();
            using SqlCommand update = connection.CreateCommand();
            update.CommandText = "UPDATE [ops].[StateSnapshot] SET [Version] = [Version] + 1 WHERE [Id] = @id;";
            update.Parameters.AddWithValue("@id", id);
            Assert.Throws<SqlException>(() => update.ExecuteNonQuery());

            // Nor does the table take a delete: a snapshot leaves only with its database.
            using SqlCommand delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM [ops].[StateSnapshot] WHERE [Id] = @id;";
            delete.Parameters.AddWithValue("@id", id);
            Assert.Throws<SqlException>(() => delete.ExecuteNonQuery());
            Assert.Single(store.Records.Query(RowQuery.For("state-snapshot").Where("snapshotDay", day)));
        }

        // One row per day: a second row for the same day is a store conflict.
        Assert.Throws<StoreConflictException>(() => store.Seed("state-snapshot", Row(day), key: "state-snapshot:" + day));
        Assert.Single(store.Records.Query(RowQuery.For("state-snapshot").Where("snapshotDay", day)));
    }

    private static int Scalar(SqlConnection connection, string sql)
    {
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
