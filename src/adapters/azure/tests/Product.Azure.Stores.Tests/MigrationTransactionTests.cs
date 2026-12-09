using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.SqlClient;
using Product.Azure.Stores.SqlServer;
using Xunit;

namespace Product.Azure.Stores.Tests;

// A script that drops the security policy to change the tables it covers runs in one transaction, so a stop part way
// never leaves row-level security off. No database is needed for these cases; the live case is below.
public sealed class MigrationTransactionTests
{
    [Fact]
    public void ThePromotedIndexesScriptRunsInOneTransactionAndNoEarlierScriptChanges()
    {
        // Wave 8 (W8-01-5): 0012 drops and recreates the policy too, so it runs in one transaction as well.
        // Wave 9 (W9-04-11): 0013 does as well; wave 10 (W10-06): and 0014.
        Assert.Equal(new[] { EntityCatalog.IndexedReadsMigration, EntityCatalog.StateSnapshotMigration, EntityCatalog.FixRequestMigration, EntityCatalog.FixRequestOpenItemMigration }, SqlServerMigrations.All.Where(SqlServerMigrations.RunsInOneTransaction).Select(m => m.Version).ToArray());
        Assert.Contains(SqlServerMigrations.OneTransactionMarker, SqlServerSchemaScript.GenerateStateSnapshot(EntityCatalog.Embedded), StringComparison.Ordinal);
        SqlMigration promoted = SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.IndexedReadsMigration);
        Assert.Contains("\n" + SqlServerMigrations.OneTransactionMarker + "\n", promoted.Text.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains(SqlServerMigrations.OneTransactionMarker, SqlServerSchemaScript.GeneratePromotedIndexes(EntityCatalog.Embedded), StringComparison.Ordinal);
    }

    // From 0011 on, a script that drops the policy runs in one transaction. 0002 creates it, and 0008 ran on every store
    // before this rule (a recorded script never runs again).
    [Fact]
    public void EveryLaterScriptThatDropsThePolicyRunsInOneTransaction()
    {
        foreach (SqlMigration migration in SqlServerMigrations.All.Where(m => m.Version >= EntityCatalog.IndexedReadsMigration))
        {
            if (migration.Text.Contains("DROP SECURITY POLICY", StringComparison.Ordinal))
            {
                Assert.True(SqlServerMigrations.RunsInOneTransaction(migration), migration.Name + " drops the security policy outside one transaction.");
            }
        }
    }

    [Fact]
    public void TheMarkerCountsOnlyAsAWholeLine()
    {
        Assert.True(SqlServerMigrations.RunsInOneTransaction(new SqlMigration(9001, "9001-a.sql", "-- A note.\r\n" + SqlServerMigrations.OneTransactionMarker + "\r\nSELECT 1;\r\n")));
        Assert.False(SqlServerMigrations.RunsInOneTransaction(new SqlMigration(9002, "9002-b.sql", "-- A note. " + SqlServerMigrations.OneTransactionMarker + "\nSELECT 1;\n")));
        Assert.False(SqlServerMigrations.RunsInOneTransaction(new SqlMigration(9003, "9003-c.sql", "SELECT 1;\n")));
    }
}

// The live case on the database PRODUCT_TEST_SQLSERVER names (skipped without it): a script in one transaction that
// drops the policy and then fails is rolled back, so the policy is still there and enabled, and the script is not
// recorded.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class MigrationTransactionLiveTests
{
    [Fact]
    public void AScriptThatStopsAfterDroppingThePolicyLeavesThePolicyInPlace()
    {
        string connectionString = SqlServerTarget.RequireConnectionString();
        string policy = "[security].[" + SqlServerSchemaScript.PolicyName + "]";
        var script = new SqlMigration(
            9001,
            "9001-stop-part-way.sql",
            SqlServerMigrations.OneTransactionMarker + "\n"
            + "IF OBJECT_ID(N'" + policy + "', N'SP') IS NOT NULL DROP SECURITY POLICY " + policy + ";\n"
            + "GO\n"
            + "RAISERROR(N'The test stops the script here.', 16, 1);\n"
            + "GO\n");

        using var connection = new SqlConnection(connectionString);
        connection.Open();
        Assert.Equal(1, Count(connection, "SELECT COUNT(*) FROM sys.security_policies WHERE [name] = N'" + SqlServerSchemaScript.PolicyName + "' AND [is_enabled] = 1;"));
        Assert.Throws<SqlException>(() => SqlServerMigrations.ApplyScript(connection, script, new Dictionary<string, string>(), TextWriter.Null));
        Assert.Equal(1, Count(connection, "SELECT COUNT(*) FROM sys.security_policies WHERE [name] = N'" + SqlServerSchemaScript.PolicyName + "' AND [is_enabled] = 1;"));
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM [host].[SchemaVersion] WHERE [Version] = 9001;"));
    }

    private static int Count(SqlConnection connection, string sql)
    {
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
