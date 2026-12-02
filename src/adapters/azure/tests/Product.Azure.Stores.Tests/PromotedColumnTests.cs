using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.SqlClient;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The promoted columns of sql/0011-promoted-indexes.sql on a live Azure SQL database (PRODUCT_TEST_SQLSERVER; skipped
// without it): a read by a value the column cannot hold goes through JSON_VALUE and still finds its rows, the fill sets
// the columns a row lacks or holds stale and is safe to run twice, and a read by the promoted column answers the rows
// a read by JSON_VALUE answers. Each case writes Intake Request rows with a Business Application value of its own, so
// the shared database's other rows do not count.
[Collection(SqlServerCollection.Name)]
[Trait("Store", "SqlServer")]
public sealed class PromotedColumnTests
{
    private const string Table = "[ops].[IntakeRequest]";

    [Fact]
    public void AValueTheColumnCannotHoldIsReadThroughJsonValue()
    {
        using RowStoreUnderTest store = Stores.NewSqlServer();
        using IDisposable caller = TestCaller.Enter();
        string app = NewValue();
        string tooLong = app + new string('x', 70);
        string fits = store.Seed("intake-request", Row(app, "fits"));
        string longRow = store.Seed("intake-request", Row(tooLong, "too long"));
        string empty = store.Seed("intake-request", Row(string.Empty, "empty " + app));

        Assert.Equal(new[] { fits }, Ids(store.Records.Query(RowQuery.For("intake-request").Where("businessApplication", app))));
        Assert.Equal(new[] { longRow }, Ids(store.Records.Query(RowQuery.For("intake-request").Where("businessApplication", tooLong))));
        Assert.Contains(empty, Ids(store.Records.Query(RowQuery.For("intake-request").Where("businessApplication", string.Empty).Where("title", "empty " + app))));
        Assert.Equal(new[] { fits, longRow }.OrderBy(i => i, StringComparer.Ordinal), Ids(((IKeySetReader)store.Store).QueryIn("intake-request", "businessApplication", new[] { app, tooLong })));

        // The store wrote null for the value too long to hold, and the value itself for the one that fits.
        Assert.Null(Column(longRow));
        Assert.Equal(app, Column(fits));
    }

    [Fact]
    public void TheFillSetsMissingAndStaleColumnsAndIsSafeToRunTwice()
    {
        using RowStoreUnderTest store = Stores.NewSqlServer();
        string app = NewValue();
        string missing;
        string stale;
        string kept;
        using (TestCaller.Enter())
        {
            missing = store.Seed("intake-request", Row(app, "missing"));
            stale = store.Seed("intake-request", Row(app, "stale"));
            kept = store.Seed("intake-request", Row(app, "kept"));
        }

        // As an older build would leave them: one row written before the column, one changed without it.
        Execute("UPDATE " + Table + " SET [BusinessApplicationId] = NULL WHERE [Id] = @id;", missing);
        Execute("UPDATE " + Table + " SET [BusinessApplicationId] = N'stale' WHERE [Id] = @id;", stale);
        Assert.Null(Column(missing));

        using (var connection = new SqlConnection(SqlServerTarget.RequireConnectionString()))
        {
            connection.Open();
            Assert.True(SqlServerMigrations.Fill(connection, EntityCatalog.Embedded, TextWriter.Null) >= 2);
            Assert.Equal(0, SqlServerMigrations.Fill(connection, EntityCatalog.Embedded, TextWriter.Null));
        }

        Assert.Equal(app, Column(missing));
        Assert.Equal(app, Column(stale));
        Assert.Equal(app, Column(kept));
        using (TestCaller.Enter())
        {
            Assert.Equal(new[] { missing, stale, kept }.OrderBy(i => i, StringComparer.Ordinal), Ids(store.Records.Query(RowQuery.For("intake-request").Where("businessApplication", app))));
        }
    }

    // The promoted column compares ordinally and JSON_VALUE in the database's collation, which may ignore case. The store
    // filters both exactly, so for the values the engine writes, and for a value that differs only in case or in a
    // trailing space, the rows a read answers are the same.
    [Fact]
    public void AReadByThePromotedColumnAnswersTheRowsAReadByJsonValueAnswers()
    {
        using RowStoreUnderTest store = Stores.NewSqlServer();
        using IDisposable caller = TestCaller.Enter();
        string app = NewValue();
        string upper = app.ToUpperInvariant();
        var rows = new List<string>
        {
            store.Seed("intake-request", Row(app, "lower")),
            store.Seed("intake-request", Row(upper, "upper")),
            store.Seed("intake-request", Row(app + " ", "trailing space")),
        };

        foreach (string value in new[] { app, upper, app + " " })
        {
            IReadOnlyList<string> promoted = Ids(store.Records.Query(RowQuery.For("intake-request").Where("businessApplication", value)));
            IReadOnlyList<string> json = JsonValueRead(value);
            Assert.Equal(json, promoted);
            Assert.Single(promoted);
            Assert.Contains(promoted[0], rows);
        }
    }

    private static string NewValue()
    {
        return Guid.NewGuid().ToString("D");
    }

    private static string Row(string application, string title)
    {
        return "{\"requester\":\"" + World.Person1 + "\",\"title\":\"" + title + "\",\"need\":\"Fixture need\",\"businessApplication\":\"" + application + "\"}";
    }

    private static IReadOnlyList<string> Ids(IEnumerable<StoredRow> rows)
    {
        return rows.Select(r => r.Id).OrderBy(i => i, StringComparer.Ordinal).ToList();
    }

    // The rows a read by JSON_VALUE answers once filtered exactly, as the store filters it: as the database owner.
    private static IReadOnlyList<string> JsonValueRead(string value)
    {
        using var connection = new SqlConnection(SqlServerTarget.RequireConnectionString());
        connection.Open();
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT [Id], JSON_VALUE([Columns], N'$.\"businessApplication\"') FROM " + Table + " WHERE JSON_VALUE([Columns], N'$.\"businessApplication\"') = @v;";
        command.Parameters.Add(new SqlParameter("@v", System.Data.SqlDbType.NVarChar, 4000) { Value = value });
        var ids = new List<string>();
        using SqlDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), value, StringComparison.Ordinal))
            {
                ids.Add(reader.GetString(0));
            }
        }

        return ids.OrderBy(i => i, StringComparer.Ordinal).ToList();
    }

    private static string? Column(string id)
    {
        using var connection = new SqlConnection(SqlServerTarget.RequireConnectionString());
        connection.Open();
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT [BusinessApplicationId] FROM " + Table + " WHERE [Id] = @id;";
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
