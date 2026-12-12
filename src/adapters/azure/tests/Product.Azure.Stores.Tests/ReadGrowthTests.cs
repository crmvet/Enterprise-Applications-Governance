using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using Product.Azure.Stores.Sqlite;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The engine's reads that grow with the rows in a table (sql/README.md, "Reads that grow with the rows"). A recorder
// over the row database runs the parity scenario on SQLite, once on a new store and once after 20 earlier rounds, and
// keeps each read of each engine call: its kind, entity, condition columns and rows. SQLite's query plan of each read
// says whether it seeks its rows by an index or reads every row of its entity. A read that reads every row of its
// entity grows with the rows, so the gate is the plan: every read the scenario makes seeks, except the named reads of a
// whole entity by design. A rows count cannot be the gate: a narrowed read returns only matching rows even when it scans.
// The static inventory covers the reads the scenario does not reach: every literal RowQuery and QueryIn site of the
// engine runtime needs an index or a named allowance.
public sealed class ReadGrowthTests
{
    // The earlier rounds of the padded run: each seeds an estate of its own and runs the scenario's calls on it.
    private const int PaddingRounds = 20;

    // PRODUCT_READ_GROWTH_OUT: a file the plan check writes its read list to, for the build notes and sql/README.md.
    private const string OutVariable = "PRODUCT_READ_GROWTH_OUT";

    // The engine reads with no index, by design (sql/README.md, "Reads that grow with the rows"), each with its reason.
    // The key is the entity and the condition columns joined by commas, "*" for none. They are carried to a pass of their
    // own, not hidden: the reason says what bounds each one.
    internal static readonly IReadOnlyDictionary<string, string> NamedReads = new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        // The directory: a caller's principal references, read whole to resolve the caller; bounded by the people and
        // groups the install knows.
        ["principal-reference *"] = "the directory",

        // Views and sweeps of the whole estate: the data tree (every owner, location, mapping, use, application and
        // dependency) and the due states sweep (every review, link, deployment, application and owner).
        ["business-application *"] = "a whole-estate view",
        ["data-location *"] = "a whole-estate view",
        ["data-mapping *"] = "a whole-estate view",
        ["data-use *"] = "a whole-estate view",
        ["dependency *"] = "a whole-estate view",
        ["deployment-record *"] = "a whole-estate view",
        ["document-link *"] = "a whole-estate view",
        ["owner-assignment *"] = "a whole-estate view",
        ["review *"] = "a whole-estate view",

        // Open work by its status alone: bounded by the items open now, not by the rows kept. A status is not indexed:
        // it narrows little, and the planner would take it over a reference beside it.
        ["approval-record outcomeMeaning"] = "open work by status",
        ["change-request statusMeaning"] = "open work by status",
        ["claim statusMeaning"] = "open work by status",
        ["configuration-draft draftStatus"] = "open work by status",
        ["decision statusMeaning"] = "open work by status",
        ["intake-request statusMeaning"] = "open work by status",

        // Wave 9 (W9-04-6): the open fix requests, by their state alone.
        ["fix-request state"] = "open work by status",

        // The cap on open asks per person (W9-SEC-5): a seek on the promoted, indexed AskedPrincipalId (migration 13), which
        // the indexed reads list does not hold because the column is promoted.
        ["fix-request askedPrincipal"] = "promoted and indexed",
    };

    // The store's own configuration reads, outside the engine's query sites: the version probe and the set by its key
    // path, and the rows of one version. Bounded by the configuration sets and their activations.
    internal static readonly IReadOnlyList<string> StoreReads = new[]
    {
        "configuration-set *",
        "configuration-set-version configurationSet",
    };

    // A site whose column is a variable: the columns the variable can hold, read from the code around the site. The site
    // passes when every one is indexed.
    internal static readonly IReadOnlyDictionary<string, string[]> VariableColumns = new SortedDictionary<string, string[]>(StringComparer.Ordinal)
    {
        // EngineRuntime.Compose.cs, a data-use decision about a data use or a data mapping.
        ["decision (column)"] = new[] { "subjectDataMapping", "subjectDataUse" },

        // EngineRuntime.Data.cs, DataDecisionFacts, called with the same two columns.
        ["decision (subjectColumn)"] = new[] { "subjectDataMapping", "subjectDataUse" },
    };

    [Fact]
    public void NoParityCallScansItsEntityExceptTheNamedReads()
    {
        using ScenarioReads plain = ScenarioReads.Run(0);
        using ScenarioReads padded = ScenarioReads.Run(PaddingRounds);

        // The padded run makes the same reads, by step, kind, entity and columns, as the plain run.
        Assert.Equal(plain.Reads.Select(r => r.Step + " " + r.Shape), padded.Reads.Select(r => r.Step + " " + r.Shape));

        var failures = new List<string>();
        var report = new StringBuilder();
        foreach (IGrouping<string, RecordedRead> shape in padded.Reads.GroupBy(r => r.Shape).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            RecordedRead first = shape.First();
            IReadOnlyList<string> plan = padded.Explain(first);
            bool seeks = Plans.Seeks(plan);
            bool named = NamedReads.ContainsKey(first.EntityAndColumns) || StoreReads.Contains(first.EntityAndColumns);
            int plainRows = plain.Reads.Where(r => r.Shape == shape.Key).Sum(r => r.Rows);
            int paddedRows = shape.Sum(r => r.Rows);
            report.Append(shape.Key).Append(" | calls ").Append(shape.Count())
                .Append(" | rows ").Append(plainRows).Append(" -> ").Append(paddedRows)
                .Append(" | ").Append(seeks ? "seeks" : named ? "named" : "SCANS")
                .Append(" | ").Append(string.Join("; ", plan)).Append('\n');
            if (!seeks && !named)
            {
                failures.Add(shape.Key + ": " + string.Join("; ", plan));
            }
        }

        string? output = Environment.GetEnvironmentVariable(OutVariable);
        if (!string.IsNullOrWhiteSpace(output))
        {
            File.WriteAllText(output, report.ToString(), new UTF8Encoding(false));
        }

        Assert.True(failures.Count == 0, "These reads of the parity scenario read every row of their entity:\n" + string.Join("\n", failures));
    }

    // Every literal RowQuery.For("entity") site with its Where columns, and every literal QueryIn("entity", "column")
    // site, in the engine runtime's source: a site passes when one of its condition columns has an index (a seek by one
    // column stops the scan; the other conditions filter what it found) or when the site is a named read.
    [Fact]
    public void EveryLiteralQuerySiteHasAnIndexOrANamedAllowance()
    {
        IReadOnlyList<QuerySite> sites = QuerySite.Inventory();
        Assert.True(sites.Count >= 70, "the inventory found " + sites.Count + " sites; the engine runtime's source moved?");
        var indexed = new HashSet<string>(EntityCatalog.Embedded.IndexedReads.Select(r => r.Entity + "." + r.Column), StringComparer.Ordinal);
        var failures = new List<string>();
        foreach (QuerySite site in sites)
        {
            bool seeks = site.Columns.Any(c => indexed.Contains(site.Entity + "." + c)
                || (VariableColumns.TryGetValue(site.Entity + " " + c, out string[]? held) && held.All(h => indexed.Contains(site.Entity + "." + h))));
            if (!seeks && !NamedReads.ContainsKey(site.EntityAndColumns))
            {
                failures.Add(site.ToString());
            }
        }

        Assert.True(failures.Count == 0, "These engine reads have no index and no named allowance:\n" + string.Join("\n", failures));
    }

    // A file an earlier build wrote has neither the expression indexes nor the planner's statistics: the store makes both
    // when it opens the file, and keeps the rows.
    [Fact]
    public void AFileOfAnEarlierBuildGainsTheIndexesAndThePlannerStatistics()
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            string dump;
            using (RowStoreUnderTest first = Stores.NewSqlite(file))
            using (TestCaller.Enter())
            {
                first.SeedVersion(World.Version(1));
                World.SeedDirectoryAndEstate(first);
                dump = first.Dump();
            }

            string raw = new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString();
            using (var connection = new SqliteConnection(raw))
            {
                connection.Open();
                foreach (string index in Indexes(connection).Where(i => i.StartsWith("IX_Row_", StringComparison.Ordinal) && i != "IX_Row_Key"))
                {
                    Execute(connection, "DROP INDEX \"" + index + "\"");
                }

                Execute(connection, "DROP TABLE sqlite_stat1");
                Assert.DoesNotContain("IX_Row_businessApplication", Indexes(connection));
            }

            using (RowStoreUnderTest second = Stores.NewSqlite(file, "00000000-0000-4000-9001-"))
            {
                Assert.Equal(dump, second.Dump());
            }

            using (var connection = new SqliteConnection(raw))
            {
                connection.Open();
                IReadOnlyList<string> indexes = Indexes(connection);
                foreach (string column in EntityCatalog.Embedded.IndexedReads.Select(r => r.Column).Distinct(StringComparer.Ordinal))
                {
                    Assert.Contains("IX_Row_" + column, indexes);
                }

                using SqliteCommand stats = connection.CreateCommand();
                stats.CommandText = "SELECT COUNT(*) FROM sqlite_stat1 WHERE \"tbl\" = 'Row'";
                Assert.Equal((long)indexes.Count, (long)stats.ExecuteScalar()!);
            }
        }
        finally
        {
            Stores.TryDelete(folder);
        }

        static IReadOnlyList<string> Indexes(SqliteConnection connection)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT \"name\" FROM pragma_index_list('Row')";
            var names = new List<string>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return names;
        }

        static void Execute(SqliteConnection connection, string sql)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }

    // Every index the catalog lists is on a column some site reads by, and every named read and variable is one a site
    // makes, so no list keeps a stale entry.
    [Fact]
    public void TheIndexListAndTheNamedReadsHoldNoStaleEntry()
    {
        IReadOnlyList<QuerySite> sites = QuerySite.Inventory();
        foreach (IndexedRead read in EntityCatalog.Embedded.IndexedReads)
        {
            Assert.True(sites.Any(s => s.Entity == read.Entity && s.Columns.Contains(read.Column)), read + " is indexed but no engine site reads by it");
        }

        foreach (string named in NamedReads.Keys)
        {
            Assert.True(sites.Any(s => s.EntityAndColumns == named), named + " is a named read but no engine site makes it");
        }

        foreach (string variable in VariableColumns.Keys)
        {
            Assert.True(sites.Any(s => s.Columns.Any(c => s.Entity + " " + c == variable)), variable + " is a variable column but no engine site reads by it");
        }

        Assert.Equal(EntityCatalog.Embedded.IndexedReads.Count, EntityCatalog.Embedded.IndexedReads.Select(r => r.ToString()).Distinct(StringComparer.Ordinal).Count());

        // The counts sql/README.md gives.
        // Wave 8 (W8-01-5): State Snapshot by Snapshot Day, the daily check's read of the day's row and the measures' reads
        // of past days, joins the list (its promoted unique column holds the index on Azure SQL).
        Assert.Equal(27, EntityCatalog.Embedded.IndexedReads.Count);
        Assert.Equal(19, EntityCatalog.Embedded.IndexedReads.Select(r => r.Entity).Distinct(StringComparer.Ordinal).Count());
    }
}

// One read the row database served, in one engine call.
internal sealed class RecordedRead
{
    public RecordedRead(string kind, string entity, IReadOnlyList<string> columns, int rows, string sql)
    {
        Kind = kind;
        Entity = entity;
        Columns = columns;
        Rows = rows;
        Sql = sql;
    }

    public string Step { get; set; } = string.Empty;

    // get, get by key, get many, query, query in, probe, version rows.
    public string Kind { get; }

    public string Entity { get; }

    public IReadOnlyList<string> Columns { get; }

    public int Rows { get; }

    // The SQLite text of the read.
    public string Sql { get; }

    public string EntityAndColumns => Entity + " " + (Columns.Count == 0 ? "*" : string.Join(",", Columns));

    public string Shape => Kind + " " + EntityAndColumns;
}

// The row database with a recorder in front: every read is kept until the step that made it closes.
internal sealed class RecordingRowDatabase : IRowDatabase
{
    private readonly IRowDatabase _inner;
    private readonly List<RecordedRead> _open = new();

    public RecordingRowDatabase(IRowDatabase inner)
    {
        _inner = inner;
    }

    public List<RecordedRead> Reads { get; } = new();

    // Drops the reads not yet given to a step (the seeding's).
    public void Forget()
    {
        _open.Clear();
    }

    // Gives the open reads to the step that made them.
    public void CloseStep(string step)
    {
        foreach (RecordedRead read in _open)
        {
            read.Step = step;
            Reads.Add(read);
        }

        _open.Clear();
    }

    public StoredRowData? Get(EntityInfo entity, string id)
    {
        StoredRowData? row = _inner.Get(entity, id);
        Keep("get", entity.Key, Array.Empty<string>(), row == null ? 0 : 1, SqliteRowDatabase.GetText);
        return row;
    }

    public IReadOnlyList<StoredRowData> GetByKey(EntityInfo entity, string key)
    {
        return Keep("get by key", entity.Key, Array.Empty<string>(), _inner.GetByKey(entity, key), SqliteRowDatabase.GetByKeyText);
    }

    public IReadOnlyList<StoredRowData> Query(EntityInfo entity, IReadOnlyList<KeyValuePair<string, string>> textConditions)
    {
        string[] columns = textConditions.Select(c => c.Key).ToArray();
        return Keep("query", entity.Key, columns, _inner.Query(entity, textConditions), SqliteRowDatabase.QueryText(columns));
    }

    public IReadOnlyList<StoredRowData> GetMany(EntityInfo entity, IReadOnlyList<string> ids)
    {
        return Keep("get many", entity.Key, Array.Empty<string>(), _inner.GetMany(entity, ids), SqliteRowDatabase.GetManyText);
    }

    public IReadOnlyList<StoredRowData> QueryIn(EntityInfo entity, string column, IReadOnlyList<string> values)
    {
        return Keep("query in", entity.Key, new[] { column }, _inner.QueryIn(entity, column, values), SqliteRowDatabase.QueryInText(column));
    }

    public StoredRowData? ProbeInForce()
    {
        StoredRowData? row = _inner.ProbeInForce();
        Keep("probe", "configuration-set", Array.Empty<string>(), row == null ? 0 : 1, SqliteRowDatabase.ProbeText);
        return row;
    }

    public IReadOnlyList<StoredRowData> GetVersionRows(string configurationSetKey, int versionNumber)
    {
        return Keep("version rows", "configuration-set-version", new[] { "configurationSet" }, _inner.GetVersionRows(configurationSetKey, versionNumber), SqliteRowDatabase.VersionRowsText);
    }

    public void Apply(IReadOnlyList<RowChange> changes, StoreCallContext? context, string engineOperation, IReadOnlyList<ApprovalOutboxWrite>? outbox = null, IReadOnlyList<NoticeOutboxWrite>? notices = null)
    {
        _inner.Apply(changes, context, engineOperation, outbox, notices);
    }

    public ApprovalOutboxItem? OutboxGet(string approvalRecordId)
    {
        return _inner.OutboxGet(approvalRecordId);
    }

    public IReadOnlyList<ApprovalOutboxItem> OutboxClaimable(DateTime nowUtc, int limit)
    {
        return _inner.OutboxClaimable(nowUtc, limit);
    }

    public IReadOnlyList<ApprovalOutboxItem> OutboxAll(int limit)
    {
        return _inner.OutboxAll(limit);
    }

    public DateTime? OutboxEarliestLeaseEnd()
    {
        return _inner.OutboxEarliestLeaseEnd();
    }

    public bool OutboxSet(ApprovalOutboxItem next)
    {
        return _inner.OutboxSet(next);
    }

    public NoticeOutboxItem? NoticeGet(string auditEntryId)
    {
        return _inner.NoticeGet(auditEntryId);
    }

    public IReadOnlyList<NoticeOutboxItem> NoticeClaimable(DateTime nowUtc, int limit)
    {
        return _inner.NoticeClaimable(nowUtc, limit);
    }

    public IReadOnlyList<NoticeOutboxItem> NoticeAll(int limit)
    {
        return _inner.NoticeAll(limit);
    }

    public DateTime? NoticeEarliestLeaseEnd()
    {
        return _inner.NoticeEarliestLeaseEnd();
    }

    public IReadOnlyDictionary<string, int> NoticeCounts()
    {
        return _inner.NoticeCounts();
    }

    public bool NoticeSet(NoticeOutboxItem next)
    {
        return _inner.NoticeSet(next);
    }

    public void SeedBundleAdd(SeedBundle bundle)
    {
        _inner.SeedBundleAdd(bundle);
    }

    public IReadOnlyList<SeedBundle> SeedBundleList(string configurationSetKey)
    {
        return _inner.SeedBundleList(configurationSetKey);
    }

    public long Increment(string counterKey, DateTime windowStartUtc, TimeSpan windowLength)
    {
        return _inner.Increment(counterKey, windowStartUtc, windowLength);
    }

    public long NextRecordNumber(EntityInfo entity, string prefix)
    {
        return _inner.NextRecordNumber(entity, prefix);
    }

    public void EnsureSchema(EntityCatalog catalog)
    {
        _inner.EnsureSchema(catalog);
    }

    public bool CanConnect()
    {
        return _inner.CanConnect();
    }

    public void Dispose()
    {
        _inner.Dispose();
    }

    private IReadOnlyList<StoredRowData> Keep(string kind, string entity, IReadOnlyList<string> columns, IReadOnlyList<StoredRowData> rows, string sql)
    {
        Keep(kind, entity, columns, rows.Count, sql);
        return rows;
    }

    private void Keep(string kind, string entity, IReadOnlyList<string> columns, int rows, string sql)
    {
        _open.Add(new RecordedRead(kind, entity, columns, rows, sql));
    }
}

// A SQLite row store whose database is the recorder.
internal sealed class RecordingSqliteStore : RowStore
{
    public RecordingSqliteStore(RecordingRowDatabase database)
        : base(new RowStoreOptions { StoreId = "fixture-store", NewId = RowIds.Sequential("00000000-0000-4000-9000-"), NewSeedId = RowIds.EntityCounter() }, database, EntityCatalog.Embedded)
    {
    }
}

// The reads of one recorded run of the parity scenario, after some earlier rounds on the same store.
internal sealed class ScenarioReads : IDisposable
{
    private readonly string _folder;
    private readonly string _file;

    private ScenarioReads(string folder, string file, IReadOnlyList<RecordedRead> reads)
    {
        _folder = folder;
        _file = file;
        Reads = reads;
    }

    public IReadOnlyList<RecordedRead> Reads { get; }

    // Round 0 is the parity run. With earlier rounds, each runs the scenario on an estate of its own first, and the
    // recorded run is the round after them.
    public static ScenarioReads Run(int earlierRounds)
    {
        string folder = Paths.NewScratchFolder();
        string file = Path.Combine(folder, "product.db");
        try
        {
            var builder = new SqliteConnectionStringBuilder { DataSource = file };
            var recorder = new RecordingRowDatabase(new SqliteRowDatabase(builder, 5000, EntityCatalog.Embedded));
            using (var store = new RowStoreUnderTest(StoreKind.Sqlite, new RecordingSqliteStore(recorder)))
            {
                for (int round = 0; round <= earlierRounds; round++)
                {
                    recorder.Reads.Clear();
                    EngineScenario.Run(store, new ScenarioOptions
                    {
                        VersionNumber = 1 + (4 * round),
                        Round = round,
                        SeedDirectory = round == 0,
                        AfterSeeding = recorder.Forget,
                        StepTimer = (step, _) => recorder.CloseStep(step),
                        Dump = false,
                    });
                }

                return new ScenarioReads(folder, file, recorder.Reads.ToList());
            }
        }
        catch
        {
            Stores.TryDelete(folder);
            throw;
        }
    }

    // SQLite's query plan of the read, one line per plan row.
    public IReadOnlyList<string> Explain(RecordedRead read)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _file, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + read.Sql;
        foreach (string name in new[] { "$entity", "$id", "$key", "$set" })
        {
            if (read.Sql.Contains(name, StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue(name, name == "$entity" ? read.Entity : "x");
            }
        }

        foreach (string name in new[] { "$ids", "$values" })
        {
            if (read.Sql.Contains(name, StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue(name, "[\"x\",\"y\"]");
            }
        }

        if (read.Sql.Contains("$number", StringComparison.Ordinal))
        {
            command.Parameters.AddWithValue("$number", 1);
        }

        for (int i = 0; i < read.Columns.Count; i++)
        {
            string name = "$p" + i.ToString(CultureInfo.InvariantCulture);
            if (read.Sql.Contains(name, StringComparison.Ordinal))
            {
                command.Parameters.AddWithValue(name, "x");
            }
        }

        var lines = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            lines.Add(reader.GetString(3));
        }

        return lines;
    }

    public void Dispose()
    {
        Stores.TryDelete(_folder);
    }
}

internal static class Plans
{
    // True when every plan row on the Row table seeks by more than the entity: a primary key or index search whose
    // terms name a column or an expression beside Entity. "SCAN Row", or a search by Entity alone, reads every row of
    // the entity.
    public static bool Seeks(IReadOnlyList<string> plan)
    {
        IEnumerable<string> rows = plan.Where(p => p.StartsWith("SCAN Row", StringComparison.Ordinal) || p.StartsWith("SEARCH Row ", StringComparison.Ordinal)).ToList();
        if (!rows.Any())
        {
            return false;
        }

        foreach (string row in rows)
        {
            int open = row.LastIndexOf('(');
            if (row.StartsWith("SCAN", StringComparison.Ordinal) || open < 0)
            {
                return false;
            }

            string[] terms = row.Substring(open + 1).TrimEnd(')').Split(" AND ", StringSplitOptions.RemoveEmptyEntries);
            if (!terms.Any(t => !string.Equals(t, "Entity=?", StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return true;
    }
}

// One literal query site in the engine runtime's source.
internal sealed class QuerySite
{
    private QuerySite(string file, int line, string entity, IReadOnlyList<string> columns)
    {
        File = file;
        Line = line;
        Entity = entity;
        Columns = columns;
    }

    public string File { get; }

    public int Line { get; }

    public string Entity { get; }

    // The literal condition columns; a column given by a variable reads "(variable name)".
    public IReadOnlyList<string> Columns { get; }

    public string EntityAndColumns => Entity + " " + (Columns.Count == 0 ? "*" : string.Join(",", Columns));

    public override string ToString()
    {
        return File + ":" + Line.ToString(CultureInfo.InvariantCulture) + " " + EntityAndColumns;
    }

    // Every literal RowQuery.For("entity")[.Where(column, value)...] and QueryIn("entity", "column", ...) of the engine
    // runtime's source, by file and line.
    public static IReadOnlyList<QuerySite> Inventory()
    {
        string root = Path.Combine(Paths.Source, "engine", "Product.Engine.Runtime");
        var sites = new List<QuerySite>();
        foreach (string path in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
            {
                continue;
            }

            string text = System.IO.File.ReadAllText(path);
            Scan(text, "RowQuery.For(\"", relative, sites, forQuery: true);
            Scan(text, "QueryIn(\"", relative, sites, forQuery: false);
        }

        return sites;
    }

    private static void Scan(string text, string marker, string file, List<QuerySite> sites, bool forQuery)
    {
        for (int at = text.IndexOf(marker, StringComparison.Ordinal); at >= 0; at = text.IndexOf(marker, at + 1, StringComparison.Ordinal))
        {
            int line = 1 + text.Take(at).Count(c => c == '\n');
            int start = at + marker.Length;
            int end = text.IndexOf('"', start);
            string entity = text.Substring(start, end - start);
            var columns = new List<string>();
            int i = end + 1;
            if (forQuery)
            {
                i = Expect(text, i, ")");
                while (i >= 0 && At(text, i, ".Where("))
                {
                    i += ".Where(".Length;
                    string argument = Argument(text, ref i);
                    columns.Add(Literal(argument));
                    i = SkipToClose(text, i);
                }
            }
            else
            {
                i = Expect(text, i, ",");
                string argument = Argument(text, ref i);
                columns.Add(Literal(argument));
            }

            sites.Add(new QuerySite(file, line, entity, columns));
        }
    }

    // The column a Where or QueryIn argument names: the literal's text, or the expression in parentheses.
    private static string Literal(string argument)
    {
        string trimmed = argument.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"' ? trimmed.Substring(1, trimmed.Length - 2) : "(" + trimmed + ")";
    }

    private static bool At(string text, int i, string token)
    {
        return string.CompareOrdinal(text, i, token, 0, token.Length) == 0;
    }

    private static int Expect(string text, int i, string token)
    {
        return At(text, i, token) ? i + token.Length : -1;
    }

    // The text up to the comma that ends the first argument, at depth 0; i ends after the comma.
    private static string Argument(string text, ref int i)
    {
        int depth = 0;
        int start = i;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                i = text.IndexOf('"', i + 1);
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string argument = text.Substring(start, i - start);
                i++;
                return argument;
            }
        }

        throw new InvalidOperationException("An argument of a query site does not end.");
    }

    // Past the parenthesis that closes the call whose first argument was read.
    private static int SkipToClose(string text, int i)
    {
        int depth = 0;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                i = text.IndexOf('"', i + 1);
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                if (depth == 0)
                {
                    return i + 1;
                }

                depth--;
            }
        }

        return -1;
    }
}
