using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Runtime;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The database of the measure cases (SqlServerMeasureTests, sql/README.md "Measurements"), set up once per test run:
// PRODUCT_MEASURE_SQLSERVER names a new, empty Azure SQL database of its own, never the store tests' database
// (PRODUCT_TEST_SQLSERVER), whose identity owns it. The setup applies every migration, creates the user measure_app
// WITHOUT LOGIN in the product_app role, and runs the bootstrap measurement once, so the other cases find version 1 in
// any order. Every report holds numbers, SQL error numbers, the service objective and the retry settings only: never
// the server, the database, a tenant or an address.
internal sealed class MeasureTarget
{
    public const string ConnectionVariable = "PRODUCT_MEASURE_SQLSERVER";
    public const string OutVariable = "PRODUCT_MEASURE_OUT";
    public const string RoundsVariable = "PRODUCT_MEASURE_ROUNDS";
    public const string PresetVariable = "PRODUCT_MEASURE_PRESET";
    public const string SignalVariable = "PRODUCT_MEASURE_FAILOVER_SIGNAL";
    public const string MinutesVariable = "PRODUCT_MEASURE_FAILOVER_MINUTES";

    // The database user the app-identity store runs as (EXECUTE AS), a member of product_app like the app's managed
    // identity.
    public const string AppUser = "measure_app";

    // Marks the harness's own statements, which the query stats leave out.
    public const string Marker = "/*eag-measure*/";

    private const string QueryStatsSql = Marker + "\n"
        + "SELECT CASE WHEN CHARINDEX(N'[host].[StoreKey]', t.[text]) > 0 THEN 1 ELSE 0 END,\n"
        + "    SUM(s.[total_worker_time]), SUM(s.[total_logical_reads]), SUM(s.[execution_count])\n"
        + "FROM sys.dm_exec_query_stats AS s CROSS APPLY sys.dm_exec_sql_text(s.[sql_handle]) AS t\n"
        + "WHERE CHARINDEX(N'" + Marker + "', t.[text]) = 0\n"
        + "GROUP BY CASE WHEN CHARINDEX(N'[host].[StoreKey]', t.[text]) > 0 THEN 1 ELSE 0 END;";

    private static readonly Lazy<MeasureTarget> Shared = new(() => new MeasureTarget(Environment.GetEnvironmentVariable(ConnectionVariable)!), LazyThreadSafetyMode.ExecutionAndPublication);

    private MeasureTarget(string connectionString)
    {
        ConnectionString = connectionString;
        CheckNotTheStoreTestsDatabase(connectionString);
        int tables = Convert.ToInt32(Scalar(Marker + " SELECT COUNT(*) FROM sys.tables WHERE [is_ms_shipped] = 0;"), CultureInfo.InvariantCulture);
        if (tables != 0)
        {
            throw new InvalidOperationException("The measure database holds " + tables + " tables. The measure cases need a new, empty database for each run (sql/README.md, Measurements).");
        }

        // After the first connection, so SqlClient has loaded its Microsoft Entra provider.
        TokenCacheInstalled = MeasureTokenCache.Install(new SqlConnectionStringBuilder(connectionString).Authentication);
        SqlServerMigrations.Apply(connectionString, new Dictionary<string, string> { { "AppIdentityName", string.Empty } }, TextWriter.Null);
        Execute(Marker + " IF DATABASE_PRINCIPAL_ID(N'" + AppUser + "') IS NULL EXEC (N'CREATE USER [" + AppUser + "] WITHOUT LOGIN');");
        Execute(Marker + " IF IS_ROLEMEMBER(N'product_app', N'" + AppUser + "') = 0 EXEC (N'ALTER ROLE [product_app] ADD MEMBER [" + AppUser + "]');");
        Edition = Convert.ToString(Scalar(Marker + " SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Edition') AS nvarchar(128));"), CultureInfo.InvariantCulture) ?? string.Empty;
        ServiceObjective = Convert.ToString(Scalar(Marker + " SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'ServiceObjective') AS nvarchar(128));"), CultureInfo.InvariantCulture) ?? string.Empty;
        string? preset = Environment.GetEnvironmentVariable(PresetVariable);
        PresetKey = string.IsNullOrWhiteSpace(preset) ? "balanced" : preset.Trim();
        Bootstrap = MeasureBootstrap();
    }

    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable));

    public string ConnectionString { get; }

    public string Edition { get; }

    public string ServiceObjective { get; }

    // The preset of the bootstrap measurement: Balanced, the default install preset, unless PRODUCT_MEASURE_PRESET names
    // another (starter or regulated).
    public string PresetKey { get; }

    public bool TokenCacheInstalled { get; }

    public BootstrapMeasurement Bootstrap { get; }

    // Counted rounds per phase of the row-level security case (PRODUCT_MEASURE_ROUNDS, default 8). The first measurement
    // took 20, about 9 hours in all.
    public static int Rounds => PositiveVariable(RoundsVariable, 8);

    // The failover case's longest wait (PRODUCT_MEASURE_FAILOVER_MINUTES, default 10).
    public static int FailoverMinutes => PositiveVariable(MinutesVariable, 10);

    // Where the reports go: PRODUCT_MEASURE_OUT, or the test run's output folder.
    public static string OutFolder
    {
        get
        {
            string? folder = Environment.GetEnvironmentVariable(OutVariable);
            return string.IsNullOrWhiteSpace(folder) ? AppContext.BaseDirectory : folder;
        }
    }

    public static void SkipUnlessConfigured()
    {
        Assert.SkipUnless(IsConfigured, "Set " + ConnectionVariable + " to a connection string of a new, empty Azure SQL database of its own to run the measure cases (sql/README.md, Measurements).");
    }

    public static MeasureTarget Require()
    {
        SkipUnlessConfigured();
        return Shared.Value;
    }

    // A store as the database owner: row-level security lets the owner through, so seeding and setup never meet it.
    // pool: when set, the store's connections carry it as their Application Name, so the store has a connection pool of
    // its own (a pool is per connection string) and another store's pool clear never touches it.
    public RowStoreUnderTest NewOwnerStore(int retries = SqlTransientRetry.DefaultRetries, string? pool = null)
    {
        string connection = pool == null ? ConnectionString : new SqlConnectionStringBuilder(ConnectionString) { ApplicationName = pool }.ConnectionString;
        var store = new SqlServerProductStore(new SqlServerStoreOptions
        {
            ConnectionString = connection,
            StoreId = "measure-owner-" + Guid.NewGuid().ToString("N"),
            TransientRetries = retries,
        });
        store.EnsureSchema();
        return new RowStoreUnderTest(StoreKind.SqlServer, store);
    }

    // A store whose every connection runs as measure_app, a product_app member as the app's managed identity is, so the
    // row-level security predicates do the work they do for the product. Each connection is new (Pooling=false): an
    // impersonated connection cannot go back to the pool, and the seam runs on every open.
    public RowStoreUnderTest NewAppStore()
    {
        var builder = new SqlConnectionStringBuilder(ConnectionString) { Pooling = false };
        var store = new SqlServerProductStore(
            new SqlServerStoreOptions
            {
                ConnectionString = builder.ConnectionString,
                StoreId = "measure-app-" + Guid.NewGuid().ToString("N"),
            },
            AsAppUser);
        store.EnsureSchema();
        return new RowStoreUnderTest(StoreKind.SqlServer, store);
    }

    // The query stats of every statement but the harness's own, as totals for the statements that touch the store key
    // table and for all others.
    public ServerStats Stats()
    {
        var storeKey = default(StatementTotals);
        var other = default(StatementTotals);
        using SqlConnection connection = Open();
        using SqlCommand command = new(QueryStatsSql, connection) { CommandTimeout = 120 };
        using SqlDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            var totals = new StatementTotals(Number(reader, 1), Number(reader, 2), Number(reader, 3));
            if (Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture) == 1)
            {
                storeKey = totals;
            }
            else
            {
                other = totals;
            }
        }

        return new ServerStats(storeKey, other);
    }

    public void SetPolicy(bool enabled)
    {
        Execute(Marker + " ALTER SECURITY POLICY [security].[ProductPolicy] WITH (STATE = " + (enabled ? "ON" : "OFF") + ");");
    }

    public bool PolicyEnabled()
    {
        return Convert.ToBoolean(Scalar(Marker + " SELECT [is_enabled] FROM sys.security_policies WHERE [object_id] = OBJECT_ID(N'[security].[ProductPolicy]');"), CultureInfo.InvariantCulture);
    }

    public void ClearProcedureCache()
    {
        Execute(Marker + " ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE;");
    }

    // host.StoreKey rows per entity and key name, as "entity / Key Name".
    public SortedDictionary<string, long> StoreKeyRows()
    {
        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        using SqlConnection connection = Open();
        using SqlCommand command = new(Marker + " SELECT [Entity], [KeyName], COUNT_BIG(*) FROM [host].[StoreKey] GROUP BY [Entity], [KeyName];", connection);
        using SqlDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            counts[reader.GetString(0) + " / " + reader.GetString(1)] = reader.GetInt64(2);
        }

        return counts;
    }

    // The store key table's reserved and used space in KB, from the partition stats sp_spaceused reads.
    public (long ReservedKb, long UsedKb) StoreKeySpace()
    {
        using SqlConnection connection = Open();
        using SqlCommand command = new(Marker + " SELECT ISNULL(SUM([reserved_page_count]), 0) * 8, ISNULL(SUM([used_page_count]), 0) * 8 FROM sys.dm_db_partition_stats WHERE [object_id] = OBJECT_ID(N'[host].[StoreKey]');", connection);
        using SqlDataReader reader = command.ExecuteReader();
        reader.Read();
        return (Number(reader, 0), Number(reader, 1));
    }

    // The settings every report starts with.
    public Dictionary<string, object?> Header(string measurement)
    {
        return new Dictionary<string, object?>
        {
            ["measurement"] = measurement,
            ["measuredOnUtc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["edition"] = Edition,
            ["serviceObjective"] = ServiceObjective,
            ["sqlClientRetry"] = new Dictionary<string, object?>
            {
                ["defaultRetries"] = SqlTransientRetry.DefaultRetries,
                ["firstDelaySeconds"] = SqlTransientRetry.DefaultFirstDelay.TotalSeconds,
                ["maxDelaySeconds"] = SqlTransientRetry.MaxDelay.TotalSeconds,
                ["randomExtraUpTo"] = 0.25,
                ["transientErrorNumbers"] = SqlTransientRetry.TransientErrorNumbers.ToArray(),
            },
            ["tokenCache"] = TokenCacheInstalled,
        };
    }

    // Writes one report as indented JSON in OutFolder and returns its path.
    public static string WriteReport(string fileName, object report)
    {
        string folder = OutFolder;
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, fileName);
        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        return path;
    }

    public static double Median(IReadOnlyList<double> values)
    {
        return Percentile(values, 0.5);
    }

    // The nearest-rank percentile: the smallest value with at least that share of the values at or below it.
    public static double Percentile(IReadOnlyList<double> values, double share)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        double[] sorted = values.OrderBy(v => v).ToArray();
        int rank = Math.Max(1, (int)Math.Ceiling(share * sorted.Length));
        return sorted[rank - 1];
    }

    private static void AsAppUser(SqlConnection connection)
    {
        using SqlCommand command = new(Marker + " EXECUTE AS USER = N'" + AppUser + "';", connection);
        command.ExecuteNonQuery();
    }

    // The bootstrap of the preset with the fixture client binding patch, on the empty store after the directory: the
    // client time, the query stats around it, and the store key rows and space before and after; then the same
    // bootstrap on SQLite.
    private BootstrapMeasurement MeasureBootstrap()
    {
        using RowStoreUnderTest owner = NewOwnerStore();
        using (TestCaller.Enter())
        {
            World.SeedDirectory(owner);
        }

        SortedDictionary<string, long> keysBefore = StoreKeyRows();
        (long ReservedKb, long UsedKb) spaceBefore = StoreKeySpace();
        ServerStats statsBefore = Stats();
        long start = Stopwatch.GetTimestamp();
        RuntimeOutcome outcome = BootstrapKeys.Run(owner, PresetKey);
        double clientMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        ServerStats statsAfter = Stats();
        SortedDictionary<string, long> keysAfter = StoreKeyRows();
        (long ReservedKb, long UsedKb) spaceAfter = StoreKeySpace();

        var engineRows = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var write in outcome.Writes)
        {
            BootstrapKeys.Add(engineRows, write.Entity + " / " + write.Operation, 1);
        }

        BootstrapKeys.SqliteRun sqlite = BootstrapKeys.OnSqlite(PresetKey);
        return new BootstrapMeasurement(
            outcome.Outcome,
            string.Join(",", outcome.Reasons.Select(r => r.Code)),
            clientMs,
            engineRows,
            keysBefore,
            keysAfter,
            BootstrapKeys.Changes(keysBefore, keysAfter),
            sqlite.Outcome,
            sqlite.Written,
            spaceBefore,
            spaceAfter,
            statsAfter.Minus(statsBefore));
    }

    private static void CheckNotTheStoreTestsDatabase(string connectionString)
    {
        string? tests = Environment.GetEnvironmentVariable(SqlServerTarget.ConnectionVariable);
        if (!string.IsNullOrWhiteSpace(tests) && SameDatabase(connectionString, tests))
        {
            throw new InvalidOperationException(ConnectionVariable + " names the store tests' database (" + SqlServerTarget.ConnectionVariable + "). The measure cases turn row-level security off for a while and need a database of their own.");
        }
    }

    private static bool SameDatabase(string first, string second)
    {
        var a = new SqlConnectionStringBuilder(first);
        var b = new SqlConnectionStringBuilder(second);
        return string.Equals(Host(a.DataSource), Host(b.DataSource), StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.InitialCatalog, b.InitialCatalog, StringComparison.OrdinalIgnoreCase);
    }

    private static string Host(string dataSource)
    {
        string host = dataSource.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? dataSource.Substring(4) : dataSource;
        int comma = host.IndexOf(',');
        return (comma >= 0 ? host.Substring(0, comma) : host).Trim();
    }

    private static int PositiveVariable(string name, int fallback)
    {
        string? text = Environment.GetEnvironmentVariable(name);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0 ? value : fallback;
    }

    private static long Number(SqlDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? 0 : Convert.ToInt64(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
    }

    private SqlConnection Open()
    {
        var connection = new SqlConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    private void Execute(string sql)
    {
        using SqlConnection connection = Open();
        using SqlCommand command = new(sql, connection) { CommandTimeout = 120 };
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using SqlConnection connection = Open();
        using SqlCommand command = new(sql, connection) { CommandTimeout = 120 };
        object? value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }
}

// Worker time in microseconds, logical reads and executions, summed over statements.
internal readonly record struct StatementTotals(long WorkerTimeMicroseconds, long LogicalReads, long Executions)
{
    public StatementTotals Minus(StatementTotals before)
    {
        return new StatementTotals(WorkerTimeMicroseconds - before.WorkerTimeMicroseconds, LogicalReads - before.LogicalReads, Executions - before.Executions);
    }

    public StatementTotals Plus(StatementTotals other)
    {
        return new StatementTotals(WorkerTimeMicroseconds + other.WorkerTimeMicroseconds, LogicalReads + other.LogicalReads, Executions + other.Executions);
    }
}

// The query stats of the statements that touch host.StoreKey and of all others.
internal readonly record struct ServerStats(StatementTotals StoreKey, StatementTotals Other)
{
    public StatementTotals All => StoreKey.Plus(Other);

    public ServerStats Minus(ServerStats before)
    {
        return new ServerStats(StoreKey.Minus(before.StoreKey), Other.Minus(before.Other));
    }
}

// What the setup measured of the bootstrap.
internal sealed record BootstrapMeasurement(
    string Outcome,
    string Reasons,
    double ClientMilliseconds,
    SortedDictionary<string, long> EngineRowsWritten,
    SortedDictionary<string, long> StoreKeyRowsBefore,
    SortedDictionary<string, long> StoreKeyRowsAfter,
    SortedDictionary<string, long> StoreKeyRowsWritten,
    string SqliteOutcome,
    SortedDictionary<string, long> SqliteStoreKeyRowsWritten,
    (long ReservedKb, long UsedKb) SpaceBefore,
    (long ReservedKb, long UsedKb) SpaceAfter,
    ServerStats Statements);

// Keeps the access token SqlClient's own provider gives until five minutes before it expires. The app-identity store
// opens every connection unpooled, so without it SqlClient would ask for a new token on every open, and with a
// developer sign-in each ask can take a second or more. Test-only: the measure setup installs it, and nothing else.
internal sealed class MeasureTokenCache : SqlAuthenticationProvider
{
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    private readonly SqlAuthenticationProvider _inner;
    private readonly Func<DateTimeOffset> _now;
    private readonly ConcurrentDictionary<string, SqlAuthenticationToken> _tokens = new(StringComparer.Ordinal);
    private int _asked;

    public MeasureTokenCache(SqlAuthenticationProvider inner, Func<DateTimeOffset>? now = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // How many times the inner provider was asked.
    public int Asked => Volatile.Read(ref _asked);

    // Wraps the provider SqlClient holds for the method; false when there is none to wrap.
    public static bool Install(SqlAuthenticationMethod method)
    {
        if (method == SqlAuthenticationMethod.NotSpecified || method == SqlAuthenticationMethod.SqlPassword)
        {
            return false;
        }

        SqlAuthenticationProvider? inner = GetProvider(method);
        if (inner == null)
        {
            return false;
        }

        return inner is MeasureTokenCache || SetProvider(method, new MeasureTokenCache(inner));
    }

    public override bool IsSupported(SqlAuthenticationMethod authenticationMethod)
    {
        return _inner.IsSupported(authenticationMethod);
    }

    public override async Task<SqlAuthenticationToken> AcquireTokenAsync(SqlAuthenticationParameters parameters)
    {
        string key = string.Join("|", parameters.AuthenticationMethod, parameters.Authority, parameters.Resource, parameters.UserId);
        if (_tokens.TryGetValue(key, out SqlAuthenticationToken? kept) && kept.ExpiresOn - _now() > Margin)
        {
            return kept;
        }

        Interlocked.Increment(ref _asked);
        SqlAuthenticationToken fresh = await _inner.AcquireTokenAsync(parameters).ConfigureAwait(false);
        _tokens[key] = fresh;
        return fresh;
    }
}
