using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using Product.Engine.Runtime.Ports;

namespace Product.Azure.Stores.Sqlite;

// One SQLite file: every row of every entity in one table, keyed by entity and ID, with the row's columns as canonical
// JSON, an optimistic version and the entity's unique key value (null for a row outside the key's scope, such as a closed
// Fix Request, so the partial unique index leaves it out); the store keys of the rows (StoreKeys.cs); plus the
// rate limit counters, the approval outbox, the notice outbox and the schema version. A pooled connection per operation.
// The caller context is ignored (SQLite has no row-level security).
internal sealed class SqliteRowDatabase : IRowDatabase
{
    // The schema this build creates. 2 adds the approval outbox; 3 adds the store keys; 4 builds the store keys again,
    // because the data location key now counts locations in service only (a withdrawn draft no longer holds its External
    // Id; StoreKeyScope.InServiceRows); 5 adds the seed bundles; 6 sets the unique key values again, because O29 Fix
    // Request has a unique key now, one open request per item (wave 10, W10-06; EntityInfo.UniqueScope); 7 adds the
    // notice outbox (wave 10, W10-03). A file at an earlier version gets the new tables on first use, a file before
    // version 4 gets its store keys built from the rows it holds, and a file before version 6 gets its unique key values
    // set from them. A file before version 7 gets the notice outbox empty: the notices it recorded earlier stay recorded
    // only, as they were, and only notices recorded from then on are delivered.
    public const int SchemaVersion = 7;

    // The last schema version that changed how store keys are built. A file recorded below it builds them again.
    private const int StoreKeysVersion = 4;

    // The last schema version that changed which rows hold a unique key value. A file recorded below it sets them again.
    private const int UniqueKeysVersion = 6;

    // SQLite result codes for a constraint failure (19) on a unique index (2067) or on the primary key (1555).
    private const int ConstraintError = 19;
    private const int UniqueError = 2067;
    private const int PrimaryKeyError = 1555;

    private static readonly string[] SchemaStatements =
    {
        "CREATE TABLE IF NOT EXISTS \"Row\" ("
            + "\"Entity\" TEXT NOT NULL, \"Id\" TEXT NOT NULL, \"Key\" TEXT NULL, \"Columns\" TEXT NOT NULL, \"Version\" INTEGER NOT NULL, "
            + "\"UniqueKey\" TEXT NULL, \"CreatedOn\" TEXT NOT NULL, \"ModifiedOn\" TEXT NOT NULL, "
            + "PRIMARY KEY (\"Entity\", \"Id\")) WITHOUT ROWID",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"UX_Row_UniqueKey\" ON \"Row\" (\"Entity\", \"UniqueKey\") WHERE \"UniqueKey\" IS NOT NULL",
        "CREATE INDEX IF NOT EXISTS \"IX_Row_Key\" ON \"Row\" (\"Entity\", \"Key\")",
        "CREATE TABLE IF NOT EXISTS \"RateLimitCounter\" (\"CounterKey\" TEXT NOT NULL PRIMARY KEY, \"WindowStart\" TEXT NOT NULL, \"Count\" INTEGER NOT NULL)",
        "CREATE TABLE IF NOT EXISTS \"SchemaVersion\" (\"Version\" INTEGER NOT NULL PRIMARY KEY, \"AppliedOn\" TEXT NOT NULL)",

        // The approval outbox (sql/0005-approval-outbox.sql on Azure SQL): IDs, states and times only.
        "CREATE TABLE IF NOT EXISTS \"ApprovalOutbox\" ("
            + "\"ApprovalRecordId\" TEXT NOT NULL PRIMARY KEY, \"DecisionId\" TEXT NOT NULL, \"EnqueuedOn\" TEXT NOT NULL, "
            + "\"State\" TEXT NOT NULL CHECK (\"State\" IN ('pending', 'claimed', 'sent', 'answered', 'expired', 'cancelled', 'failed')), "
            + "\"ClaimId\" TEXT NULL, \"ClaimedUntil\" TEXT NULL, \"Attempts\" INTEGER NOT NULL, \"CardRef\" TEXT NULL, \"RunnerRunUrl\" TEXT NULL, "
            + "\"UpdatedOn\" TEXT NOT NULL, \"RowVersion\" INTEGER NOT NULL) WITHOUT ROWID",
        "CREATE INDEX IF NOT EXISTS \"IX_ApprovalOutbox_State\" ON \"ApprovalOutbox\" (\"State\", \"EnqueuedOn\")",

        // The notice outbox (sql/0015-notice-outbox.sql on Azure SQL): IDs, states and times only.
        "CREATE TABLE IF NOT EXISTS \"NoticeOutbox\" ("
            + "\"AuditEntryId\" TEXT NOT NULL PRIMARY KEY, \"EnqueuedOn\" TEXT NOT NULL, "
            + "\"State\" TEXT NOT NULL CHECK (\"State\" IN ('pending', 'claimed', 'sent', 'failed', 'skipped')), "
            + "\"ClaimId\" TEXT NULL, \"ClaimedUntil\" TEXT NULL, \"Attempts\" INTEGER NOT NULL, \"MessageRef\" TEXT NULL, \"RunnerRunUrl\" TEXT NULL, "
            + "\"SkipReason\" TEXT NULL CHECK (\"SkipReason\" IS NULL OR \"SkipReason\" IN ('no-recipient', 'no-subject', 'no-persona', 'before-presenter', 'demo-cap')), "
            + "\"UpdatedOn\" TEXT NOT NULL, \"RowVersion\" INTEGER NOT NULL) WITHOUT ROWID",
        "CREATE INDEX IF NOT EXISTS \"IX_NoticeOutbox_State\" ON \"NoticeOutbox\" (\"State\", \"EnqueuedOn\")",

        // The store keys (sql/0006-store-keys.sql on Azure SQL): the SHA-256 of each key value, never the value itself.
        "CREATE TABLE IF NOT EXISTS \"RowKey\" (\"Entity\" TEXT NOT NULL, \"KeyName\" TEXT NOT NULL, \"ValueHash\" BLOB NOT NULL, \"Id\" TEXT NOT NULL, "
            + "PRIMARY KEY (\"Entity\", \"KeyName\", \"ValueHash\")) WITHOUT ROWID",
        "CREATE INDEX IF NOT EXISTS \"IX_RowKey_Row\" ON \"RowKey\" (\"Entity\", \"Id\")",

        // The record number counters (sql/0007-record-numbers.sql on Azure SQL): the last number given per entity. A file
        // of an earlier build gets the table empty on first use; the numbers its rows hold count all the same.
        "CREATE TABLE IF NOT EXISTS \"RecordNumber\" (\"Entity\" TEXT NOT NULL PRIMARY KEY, \"LastNumber\" INTEGER NOT NULL) WITHOUT ROWID",

        // The seed bundles (sql/0010-seed-bundle.sql on Azure SQL): kept once, never changed. A file of an earlier build
        // gets the table empty on first use, so its versions have no kept seed and an upgrade reads the rows' Origin.
        "CREATE TABLE IF NOT EXISTS \"SeedBundle\" ("
            + "\"SeedBundleId\" TEXT NOT NULL PRIMARY KEY, \"ConfigurationSetKey\" TEXT NOT NULL, "
            + "\"Source\" TEXT NOT NULL CHECK (\"Source\" IN ('seed', 'bootstrap', 'upgrade')), "
            + "\"VersionNumber\" INTEGER NULL CHECK (\"VersionNumber\" > 0), \"ConfigurationDraftId\" TEXT NULL, "
            + "\"PresetKeys\" TEXT NOT NULL CHECK (json_valid(\"PresetKeys\")), \"ContentHash\" TEXT NOT NULL, "
            + "\"Content\" TEXT NOT NULL CHECK (json_valid(\"Content\")), \"StagedOn\" TEXT NOT NULL, "
            + "CHECK ((\"Source\" = 'upgrade' AND \"ConfigurationDraftId\" IS NOT NULL AND \"VersionNumber\" IS NULL) "
            + "OR (\"Source\" <> 'upgrade' AND \"VersionNumber\" IS NOT NULL AND \"ConfigurationDraftId\" IS NULL))) WITHOUT ROWID",
        "CREATE INDEX IF NOT EXISTS \"IX_SeedBundle_Set\" ON \"SeedBundle\" (\"ConfigurationSetKey\", \"StagedOn\")",
    };

    private const string RowColumns = "\"Id\", \"Key\", \"Columns\", \"Version\"";

    // The read statements, one text per shape. The store tests read their query plans (ReadGrowthTests), so a read's
    // text and the text the plan check explains are the same.
    internal const string GetText = "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = $entity AND \"Id\" = $id";

    internal const string GetByKeyText = "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = $entity AND \"Key\" = $key ORDER BY \"Id\"";

    internal const string GetManyText = "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = $entity AND \"Id\" IN (SELECT \"value\" FROM json_each($ids)) ORDER BY \"Id\"";

    internal const string ProbeText = "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = 'configuration-set' AND \"Key\" IS NOT NULL "
        + "AND json_type(\"Columns\", '$.isInForce') = 'true' ORDER BY \"Id\" LIMIT 1";

    internal const string VersionRowsText = "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = 'configuration-set-version' "
        + "AND json_extract(\"Columns\", '$.\"configurationSet\"') = $set AND json_extract(\"Columns\", '$.versionNumber') = $number ORDER BY \"Id\"";

    // A string column of the row's JSON, as the reads compare it and the expression indexes hold it. The name is a plain
    // identifier (RowStore checks it).
    internal static string Member(string column)
    {
        return "json_extract(\"Columns\", '$.\"" + column + "\"')";
    }

    // The rows of an entity whose columns equal $p0, $p1 and so on, in the order given.
    internal static string QueryText(IReadOnlyList<string> columns)
    {
        string sql = "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = $entity";
        for (int i = 0; i < columns.Count; i++)
        {
            sql += " AND " + Member(columns[i]) + " = $p" + i.ToString(CultureInfo.InvariantCulture);
        }

        return sql + " ORDER BY \"Id\"";
    }

    // The rows of an entity whose column holds one of the values of the JSON array $values.
    internal static string QueryInText(string column)
    {
        return "SELECT " + RowColumns + " FROM \"Row\" WHERE \"Entity\" = $entity AND " + Member(column) + " IN (SELECT \"value\" FROM json_each($values)) ORDER BY \"Id\"";
    }

    // One expression index per column the engine filters by (EntityCatalog.IndexedReads), on the entity and the same
    // expression the reads compare, so a filtered read seeks its rows instead of reading every row of its entity. Partial:
    // a row without the member is left out, and a comparison with a value implies the member is there. An index is made
    // if it is missing on every open, so a file of an earlier build gains it.
    internal static IReadOnlyList<string> IndexStatements(EntityCatalog catalog)
    {
        return catalog.IndexedReads
            .Select(r => r.Column)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .Select(c => "CREATE INDEX IF NOT EXISTS \"IX_Row_" + c + "\" ON \"Row\" (\"Entity\", " + Member(c) + ") WHERE " + Member(c) + " IS NOT NULL")
            .ToList();
    }

    // The planner's statistics for the Row table, written by the store, never measured: an entity holds many rows, and
    // the primary key, the key path, the unique key and each expression index narrow it to one or a few. Without them,
    // SQLite judges a search by the entity alone as cheap as one by an index and takes the primary key, which also gives
    // the ID order every read asks for, so a filtered read would still read every row of its entity. The numbers say
    // the shape of the data, not its size; the store writes them again on every open, and nothing in the product runs an
    // ANALYZE that measures the Row table, which would replace them with measured ones (ANALYZE sqlite_schema below only
    // loads what the store wrote).
    private static void WritePlannerStats(SqliteConnection connection, SqliteTransaction transaction)
    {
        void Run(string sql, params (string Name, object Value)[] parameters)
        {
            using SqliteCommand command = Command(connection, sql);
            command.Transaction = transaction;
            foreach ((string name, object value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            command.ExecuteNonQuery();
        }

        // ANALYZE of the schema table measures nothing; it makes sqlite_stat1 if the file has none, and later it makes
        // the connection read the statistics again.
        Run("ANALYZE sqlite_schema");
        Run("DELETE FROM sqlite_stat1 WHERE \"tbl\" = 'Row'");
        var indexes = new List<string>();
        using (SqliteCommand list = Command(connection, "SELECT \"name\" FROM pragma_index_list('Row') ORDER BY \"name\""))
        {
            list.Transaction = transaction;
            using SqliteDataReader reader = list.ExecuteReader();
            while (reader.Read())
            {
                indexes.Add(reader.GetString(0));
            }
        }

        foreach (string index in indexes)
        {
            bool expression = index.StartsWith("IX_Row_", StringComparison.Ordinal) && index != "IX_Row_Key";
            Run("INSERT INTO sqlite_stat1 (\"tbl\", \"idx\", \"stat\") VALUES ('Row', $index, $stat)", ("$index", index), ("$stat", expression ? "1000000 20000 4" : "1000000 20000 1"));
        }

        Run("ANALYZE sqlite_schema");
    }

    private const string OutboxColumns = "\"ApprovalRecordId\", \"DecisionId\", \"EnqueuedOn\", \"State\", \"ClaimId\", \"ClaimedUntil\", \"Attempts\", \"CardRef\", \"RunnerRunUrl\", \"UpdatedOn\", \"RowVersion\"";

    private const string NoticeColumns = "\"AuditEntryId\", \"EnqueuedOn\", \"State\", \"ClaimId\", \"ClaimedUntil\", \"Attempts\", \"MessageRef\", \"RunnerRunUrl\", \"SkipReason\", \"UpdatedOn\", \"RowVersion\"";

    private const string SeedBundleColumns = "\"SeedBundleId\", \"ConfigurationSetKey\", \"Source\", \"VersionNumber\", \"ConfigurationDraftId\", \"PresetKeys\", \"ContentHash\", \"Content\", \"StagedOn\"";

    private readonly string _connectionString;
    private readonly EntityCatalog _catalog;
    private readonly string? _filePath;
    private readonly bool _inMemory;
    private readonly int _busyTimeoutMilliseconds;
    private readonly object _gate = new();
    private SqliteConnection? _keepAlive;
    private volatile bool _ready;
    private bool _disposed;

    public SqliteRowDatabase(SqliteConnectionStringBuilder builder, int busyTimeoutMilliseconds, EntityCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        if (string.Equals(builder.DataSource, ":memory:", StringComparison.Ordinal))
        {
            throw new ArgumentException("A private in-memory SQLite database lives only as long as one connection. Use a file, or \"Data Source=<name>;Mode=Memory;Cache=Shared\".", nameof(builder));
        }

        _inMemory = builder.Mode == SqliteOpenMode.Memory;
        _filePath = _inMemory ? null : Path.GetFullPath(builder.DataSource);
        _busyTimeoutMilliseconds = busyTimeoutMilliseconds;
        _connectionString = builder.ToString();
    }

    public StoredRowData? Get(EntityInfo entity, string id)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, GetText);
        command.Parameters.AddWithValue("$entity", entity.Key);
        command.Parameters.AddWithValue("$id", id);
        List<StoredRowData> rows = Read(command, entity);
        return rows.Count == 0 ? null : rows[0];
    }

    public IReadOnlyList<StoredRowData> GetByKey(EntityInfo entity, string key)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, GetByKeyText);
        command.Parameters.AddWithValue("$entity", entity.Key);
        command.Parameters.AddWithValue("$key", key);
        return Read(command, entity);
    }

    public IReadOnlyList<StoredRowData> Query(EntityInfo entity, IReadOnlyList<KeyValuePair<string, string>> textConditions)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, QueryText(textConditions.Select(c => c.Key).ToList()));
        command.Parameters.AddWithValue("$entity", entity.Key);
        for (int i = 0; i < textConditions.Count; i++)
        {
            command.Parameters.AddWithValue("$p" + i.ToString(CultureInfo.InvariantCulture), textConditions[i].Value);
        }

        return Read(command, entity);
    }

    // One read for many IDs: the IDs travel as one JSON array parameter, which json_each opens.
    public IReadOnlyList<StoredRowData> GetMany(EntityInfo entity, IReadOnlyList<string> ids)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, GetManyText);
        command.Parameters.AddWithValue("$entity", entity.Key);
        command.Parameters.AddWithValue("$ids", JsonArray(ids));
        return Read(command, entity);
    }

    // One read for many values of one column, as Query narrows by one value.
    public IReadOnlyList<StoredRowData> QueryIn(EntityInfo entity, string column, IReadOnlyList<string> values)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, QueryInText(column));
        command.Parameters.AddWithValue("$entity", entity.Key);
        command.Parameters.AddWithValue("$values", JsonArray(values));
        return Read(command, entity);
    }

    public StoredRowData? ProbeInForce()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, ProbeText);
        List<StoredRowData> rows = Read(command, "configuration-set");
        return rows.Count == 0 ? null : rows[0];
    }

    public IReadOnlyList<StoredRowData> GetVersionRows(string configurationSetKey, int versionNumber)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, VersionRowsText);
        command.Parameters.AddWithValue("$set", configurationSetKey);
        command.Parameters.AddWithValue("$number", versionNumber);
        return Read(command, "configuration-set-version");
    }

    public void Apply(IReadOnlyList<RowChange> changes, StoreCallContext? context, string engineOperation, IReadOnlyList<ApprovalOutboxWrite>? outbox = null, IReadOnlyList<NoticeOutboxWrite>? notices = null)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        string now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        // The outbox writes first: a row change that fails afterwards rolls them back with the rest.
        foreach (ApprovalOutboxWrite write in outbox ?? Array.Empty<ApprovalOutboxWrite>())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", write.ApprovalRecordId);
            command.Parameters.AddWithValue("$on", ApprovalOutboxItem.FormatUtc(write.OnUtc));
            if (write.IsEnqueue)
            {
                command.CommandText = "INSERT INTO \"ApprovalOutbox\" (" + OutboxColumns + ") VALUES ($id, $decision, $on, 'pending', NULL, NULL, 0, NULL, NULL, $on, 1) "
                    + "ON CONFLICT (\"ApprovalRecordId\") DO NOTHING";
                command.Parameters.AddWithValue("$decision", write.DecisionId);
            }
            else
            {
                command.CommandText = "UPDATE \"ApprovalOutbox\" SET \"State\" = $state, \"UpdatedOn\" = $on, \"RowVersion\" = \"RowVersion\" + 1 "
                    + "WHERE \"ApprovalRecordId\" = $id AND \"State\" NOT IN ('answered', 'expired', 'cancelled')";
                command.Parameters.AddWithValue("$state", write.State);
            }

            command.ExecuteNonQuery();
        }

        // The notice outbox rows, once per notice Audit Entry, in the same transaction.
        foreach (NoticeOutboxWrite write in notices ?? Array.Empty<NoticeOutboxWrite>())
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO \"NoticeOutbox\" (" + NoticeColumns + ") VALUES ($id, $on, 'pending', NULL, NULL, 0, NULL, NULL, NULL, $on, 1) "
                + "ON CONFLICT (\"AuditEntryId\") DO NOTHING";
            command.Parameters.AddWithValue("$id", write.AuditEntryId);
            command.Parameters.AddWithValue("$on", ApprovalOutboxItem.FormatUtc(write.EnqueuedOnUtc));
            command.ExecuteNonQuery();
        }

        foreach (RowChange change in changes)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$entity", change.Entity.Key);
            command.Parameters.AddWithValue("$id", change.Id);
            switch (change.Kind)
            {
                case RowChangeKind.Insert:
                    command.CommandText = "INSERT INTO \"Row\" (\"Entity\", \"Id\", \"Key\", \"Columns\", \"Version\", \"UniqueKey\", \"CreatedOn\", \"ModifiedOn\") "
                        + "VALUES ($entity, $id, $key, $columns, 1, $unique, $now, $now)";
                    AddRowValues(command, change, now);
                    break;
                case RowChangeKind.Update:
                    command.CommandText = "UPDATE \"Row\" SET \"Key\" = $key, \"Columns\" = $columns, \"Version\" = \"Version\" + 1, \"UniqueKey\" = $unique, \"ModifiedOn\" = $now "
                        + "WHERE \"Entity\" = $entity AND \"Id\" = $id AND \"Version\" = $version";
                    AddRowValues(command, change, now);
                    command.Parameters.AddWithValue("$version", change.ExpectedVersion);
                    break;
                default:
                    command.CommandText = "DELETE FROM \"Row\" WHERE \"Entity\" = $entity AND \"Id\" = $id AND \"Version\" = $version";
                    command.Parameters.AddWithValue("$version", change.ExpectedVersion);
                    break;
            }

            int affected;
            try
            {
                affected = command.ExecuteNonQuery();
            }
            catch (SqliteException e) when (e.SqliteErrorCode == ConstraintError && e.SqliteExtendedErrorCode == UniqueError)
            {
                throw RowStore.UniqueKeyTaken(change.Entity, change.Columns);
            }
            catch (SqliteException e) when (e.SqliteErrorCode == ConstraintError && e.SqliteExtendedErrorCode == PrimaryKeyError)
            {
                throw RowStore.RowCreatedFirst(change.Entity, change.Id);
            }

            if (affected != 1)
            {
                throw RowStore.RowChangedFirst(change.Entity, change.Id);
            }
        }

        ApplyStoreKeys(connection, transaction, changes);
        transaction.Commit();
    }

    public long Increment(string counterKey, DateTime windowStartUtc, TimeSpan windowLength)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "INSERT INTO \"RateLimitCounter\" (\"CounterKey\", \"WindowStart\", \"Count\") VALUES ($key, $start, 1) "
            + "ON CONFLICT (\"CounterKey\") DO UPDATE SET \"Count\" = CASE WHEN \"WindowStart\" = excluded.\"WindowStart\" THEN \"Count\" + 1 ELSE 1 END, "
            + "\"WindowStart\" = excluded.\"WindowStart\" RETURNING \"Count\"");
        command.Parameters.AddWithValue("$key", counterKey);
        command.Parameters.AddWithValue("$start", windowStartUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    // One immediate transaction: the counter and the highest number the entity's rows hold, read under the write lock,
    // and the counter moved to the next number before the lock is let go.
    public long NextRecordNumber(EntityInfo entity, string prefix)
    {
        using SqliteConnection connection = Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using SqliteCommand command = Command(connection,
            "SELECT MAX(COALESCE((SELECT \"LastNumber\" FROM \"RecordNumber\" WHERE \"Entity\" = $entity), 0), "
            + "COALESCE((SELECT MAX(CAST(substr(json_extract(\"Columns\", '$.recordNumber'), $start) AS INTEGER)) FROM \"Row\" "
            + "WHERE \"Entity\" = $entity AND json_extract(\"Columns\", '$.recordNumber') GLOB $pattern), 0)) + 1");
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$entity", entity.Key);
        command.Parameters.AddWithValue("$start", prefix.Length + 2);
        command.Parameters.AddWithValue("$pattern", prefix + "-[0-9]*");
        long next = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);

        using SqliteCommand keep = Command(connection, "INSERT INTO \"RecordNumber\" (\"Entity\", \"LastNumber\") VALUES ($entity, $next) "
            + "ON CONFLICT (\"Entity\") DO UPDATE SET \"LastNumber\" = excluded.\"LastNumber\"");
        keep.Transaction = transaction;
        keep.Parameters.AddWithValue("$entity", entity.Key);
        keep.Parameters.AddWithValue("$next", next);
        keep.ExecuteNonQuery();
        transaction.Commit();
        return next;
    }

    public ApprovalOutboxItem? OutboxGet(string approvalRecordId)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + OutboxColumns + " FROM \"ApprovalOutbox\" WHERE \"ApprovalRecordId\" = $id");
        command.Parameters.AddWithValue("$id", approvalRecordId);
        List<ApprovalOutboxItem> items = ReadOutbox(command);
        return items.Count == 0 ? null : items[0];
    }

    public IReadOnlyList<ApprovalOutboxItem> OutboxClaimable(DateTime nowUtc, int limit)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + OutboxColumns + " FROM \"ApprovalOutbox\" "
            + "WHERE \"State\" = 'pending' OR (\"State\" = 'claimed' AND \"ClaimedUntil\" <= $now) "
            + "ORDER BY \"EnqueuedOn\", \"ApprovalRecordId\" LIMIT $limit");
        command.Parameters.AddWithValue("$now", ApprovalOutboxItem.FormatUtc(nowUtc));
        command.Parameters.AddWithValue("$limit", limit);
        return ReadOutbox(command);
    }

    public IReadOnlyList<ApprovalOutboxItem> OutboxAll(int limit)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + OutboxColumns + " FROM \"ApprovalOutbox\" ORDER BY \"EnqueuedOn\", \"ApprovalRecordId\" LIMIT $limit");
        command.Parameters.AddWithValue("$limit", limit);
        return ReadOutbox(command);
    }

    public DateTime? OutboxEarliestLeaseEnd()
    {
        return EarliestLeaseEnd("ApprovalOutbox");
    }

    public bool OutboxSet(ApprovalOutboxItem next)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "UPDATE \"ApprovalOutbox\" SET \"State\" = $state, \"ClaimId\" = $claim, \"ClaimedUntil\" = $until, "
            + "\"Attempts\" = $attempts, \"CardRef\" = $card, \"RunnerRunUrl\" = $run, \"UpdatedOn\" = $updated, \"RowVersion\" = $version "
            + "WHERE \"ApprovalRecordId\" = $id AND \"RowVersion\" = $expected AND \"State\" NOT IN ('answered', 'expired', 'cancelled')");
        command.Parameters.AddWithValue("$id", next.ApprovalRecordId);
        command.Parameters.AddWithValue("$state", next.State);
        command.Parameters.AddWithValue("$claim", (object?)next.ClaimId ?? DBNull.Value);
        command.Parameters.AddWithValue("$until", next.ClaimedUntilUtc.HasValue ? ApprovalOutboxItem.FormatUtc(next.ClaimedUntilUtc.Value) : (object)DBNull.Value);
        command.Parameters.AddWithValue("$attempts", next.Attempts);
        command.Parameters.AddWithValue("$card", (object?)next.CardRef ?? DBNull.Value);
        command.Parameters.AddWithValue("$run", (object?)next.RunnerRunUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", ApprovalOutboxItem.FormatUtc(next.UpdatedOnUtc));
        command.Parameters.AddWithValue("$version", next.RowVersion);
        command.Parameters.AddWithValue("$expected", next.RowVersion - 1);
        return command.ExecuteNonQuery() == 1;
    }

    public NoticeOutboxItem? NoticeGet(string auditEntryId)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + NoticeColumns + " FROM \"NoticeOutbox\" WHERE \"AuditEntryId\" = $id");
        command.Parameters.AddWithValue("$id", auditEntryId);
        List<NoticeOutboxItem> items = ReadNotices(command);
        return items.Count == 0 ? null : items[0];
    }

    public IReadOnlyList<NoticeOutboxItem> NoticeClaimable(DateTime nowUtc, int limit)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + NoticeColumns + " FROM \"NoticeOutbox\" "
            + "WHERE \"State\" = 'pending' OR (\"State\" = 'claimed' AND \"ClaimedUntil\" <= $now) "
            + "ORDER BY \"EnqueuedOn\", \"AuditEntryId\" LIMIT $limit");
        command.Parameters.AddWithValue("$now", ApprovalOutboxItem.FormatUtc(nowUtc));
        command.Parameters.AddWithValue("$limit", limit);
        return ReadNotices(command);
    }

    public IReadOnlyList<NoticeOutboxItem> NoticeAll(int limit)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + NoticeColumns + " FROM \"NoticeOutbox\" ORDER BY \"EnqueuedOn\", \"AuditEntryId\" LIMIT $limit");
        command.Parameters.AddWithValue("$limit", limit);
        return ReadNotices(command);
    }

    public DateTime? NoticeEarliestLeaseEnd()
    {
        return EarliestLeaseEnd("NoticeOutbox");
    }

    // The times are stored in ApprovalOutboxItem.FormatUtc's sortable text, so the smallest text is the earliest time.
    private DateTime? EarliestLeaseEnd(string table)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT MIN(\"ClaimedUntil\") FROM \"" + table + "\" WHERE \"State\" = 'claimed' AND \"ClaimedUntil\" IS NOT NULL");
        return command.ExecuteScalar() is string text && text.Length > 0 ? ApprovalOutboxItem.ParseUtc(text) : null;
    }

    public IReadOnlyDictionary<string, int> NoticeCounts()
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT \"State\", COUNT(*) FROM \"NoticeOutbox\" GROUP BY \"State\" ORDER BY \"State\"");
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        return counts;
    }

    public bool NoticeSet(NoticeOutboxItem next)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "UPDATE \"NoticeOutbox\" SET \"State\" = $state, \"ClaimId\" = $claim, \"ClaimedUntil\" = $until, "
            + "\"Attempts\" = $attempts, \"MessageRef\" = $message, \"RunnerRunUrl\" = $run, \"SkipReason\" = $skip, \"UpdatedOn\" = $updated, \"RowVersion\" = $version "
            + "WHERE \"AuditEntryId\" = $id AND \"RowVersion\" = $expected AND \"State\" NOT IN ('sent', 'skipped')");
        command.Parameters.AddWithValue("$id", next.AuditEntryId);
        command.Parameters.AddWithValue("$state", next.State);
        command.Parameters.AddWithValue("$claim", (object?)next.ClaimId ?? DBNull.Value);
        command.Parameters.AddWithValue("$until", next.ClaimedUntilUtc.HasValue ? ApprovalOutboxItem.FormatUtc(next.ClaimedUntilUtc.Value) : (object)DBNull.Value);
        command.Parameters.AddWithValue("$attempts", next.Attempts);
        command.Parameters.AddWithValue("$message", (object?)next.MessageRef ?? DBNull.Value);
        command.Parameters.AddWithValue("$run", (object?)next.RunnerRunUrl ?? DBNull.Value);
        command.Parameters.AddWithValue("$skip", (object?)next.SkipReason ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated", ApprovalOutboxItem.FormatUtc(next.UpdatedOnUtc));
        command.Parameters.AddWithValue("$version", next.RowVersion);
        command.Parameters.AddWithValue("$expected", next.RowVersion - 1);
        return command.ExecuteNonQuery() == 1;
    }

    public void SeedBundleAdd(SeedBundle bundle)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "INSERT INTO \"SeedBundle\" (" + SeedBundleColumns + ") VALUES ($id, $set, $source, $version, $draft, $presets, $hash, $content, $staged)");
        command.Parameters.AddWithValue("$id", bundle.SeedBundleId);
        command.Parameters.AddWithValue("$set", bundle.ConfigurationSetKey);
        command.Parameters.AddWithValue("$source", bundle.Source);
        command.Parameters.AddWithValue("$version", bundle.VersionNumber.HasValue ? bundle.VersionNumber.Value : (object)DBNull.Value);
        command.Parameters.AddWithValue("$draft", (object?)bundle.ConfigurationDraftId ?? DBNull.Value);
        command.Parameters.AddWithValue("$presets", bundle.PresetKeysText);
        command.Parameters.AddWithValue("$hash", bundle.ContentHash);
        command.Parameters.AddWithValue("$content", bundle.ContentText);
        command.Parameters.AddWithValue("$staged", ApprovalOutboxItem.FormatUtc(bundle.StagedOnUtc));
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException e) when (e.SqliteErrorCode == ConstraintError && e.SqliteExtendedErrorCode == PrimaryKeyError)
        {
            throw new StoreConflictException("Seed bundle " + bundle.SeedBundleId + " is kept already, and a kept bundle never changes.");
        }
    }

    public IReadOnlyList<SeedBundle> SeedBundleList(string configurationSetKey)
    {
        using SqliteConnection connection = Open();
        using SqliteCommand command = Command(connection, "SELECT " + SeedBundleColumns + " FROM \"SeedBundle\" WHERE \"ConfigurationSetKey\" = $set ORDER BY \"StagedOn\", \"SeedBundleId\"");
        command.Parameters.AddWithValue("$set", configurationSetKey);
        var bundles = new List<SeedBundle>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            bundles.Add(SeedBundle.FromStored(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : checked((int)reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                ApprovalOutboxItem.ParseUtc(reader.GetString(8))));
        }

        return bundles;
    }

    public void EnsureSchema(EntityCatalog catalog)
    {
        Ready();
    }

    public bool CanConnect()
    {
        try
        {
            // No schema is made here: a probe only reads.
            using SqliteConnection connection = OpenRaw();
            using SqliteCommand command = Command(connection, "SELECT \"Version\" FROM \"SchemaVersion\" ORDER BY \"Version\" DESC LIMIT 1");
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) >= SchemaVersion;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _keepAlive?.Dispose();
            _keepAlive = null;
            using var connection = new SqliteConnection(_connectionString);
            SqliteConnection.ClearPool(connection);
        }
    }

    // Every removal of the commit first, then every addition (RowDatabase.cs, IRowDatabase.Apply).
    private static void ApplyStoreKeys(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<RowChange> changes)
    {
        foreach (RowChange change in changes)
        {
            StoreKeyChanges keys = change.StoreKeys;
            if (keys.RemovesAll)
            {
                using SqliteCommand command = Command(connection, "DELETE FROM \"RowKey\" WHERE \"Entity\" = $entity AND \"Id\" = $id");
                command.Transaction = transaction;
                command.Parameters.AddWithValue("$entity", change.Entity.Key);
                command.Parameters.AddWithValue("$id", change.Id);
                command.ExecuteNonQuery();
            }

            foreach (StoreKey key in keys.Removed)
            {
                using SqliteCommand command = Command(connection, "DELETE FROM \"RowKey\" WHERE \"Entity\" = $entity AND \"Id\" = $id AND \"KeyName\" = $name");
                command.Transaction = transaction;
                command.Parameters.AddWithValue("$entity", change.Entity.Key);
                command.Parameters.AddWithValue("$id", change.Id);
                command.Parameters.AddWithValue("$name", key.Name);
                command.ExecuteNonQuery();
            }
        }

        foreach (RowChange change in changes)
        {
            foreach (StoreKeyValue value in change.StoreKeys.Added)
            {
                if (!TryAddKey(connection, transaction, change.Id, value))
                {
                    throw RowStore.StoreKeyTaken(value);
                }
            }
        }
    }

    // False when the value is taken by another row.
    private static bool TryAddKey(SqliteConnection connection, SqliteTransaction transaction, string id, StoreKeyValue value)
    {
        using SqliteCommand command = Command(connection, "INSERT INTO \"RowKey\" (\"Entity\", \"KeyName\", \"ValueHash\", \"Id\") VALUES ($entity, $name, $hash, $id)");
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$entity", value.Key.EntityKey);
        command.Parameters.AddWithValue("$name", value.Key.Name);
        command.Parameters.AddWithValue("$hash", value.Hash);
        command.Parameters.AddWithValue("$id", id);
        try
        {
            command.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException e) when (e.SqliteErrorCode == ConstraintError && e.SqliteExtendedErrorCode == PrimaryKeyError)
        {
            return false;
        }
    }

    // Builds the store keys of a file that an earlier build wrote, from the rows it holds, inside the schema transaction.
    // A file that holds two rows with one key value cannot be used: the message names the key, and nothing changes.
    private void RebuildStoreKeys(SqliteConnection connection, SqliteTransaction transaction)
    {
        using (SqliteCommand clear = Command(connection, "DELETE FROM \"RowKey\""))
        {
            clear.Transaction = transaction;
            clear.ExecuteNonQuery();
        }

        var rows = new List<(string Entity, string Id, string? Key, string Columns)>();
        using (SqliteCommand read = Command(connection, "SELECT \"Entity\", \"Id\", \"Key\", \"Columns\" FROM \"Row\" ORDER BY \"Entity\", \"Id\""))
        {
            read.Transaction = transaction;
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
            }
        }

        foreach ((string entity, string id, string? key, string columns) in rows)
        {
            if (!_catalog.TryGet(entity, out EntityInfo? info) || info.StoreKeys.Count == 0)
            {
                continue;
            }

            foreach (StoreKeyValue value in StoreKeyChanges.Values(info.StoreKeys, key, RowJson.Parse(columns)))
            {
                if (!TryAddKey(connection, transaction, id, value))
                {
                    throw new InvalidOperationException(
                        "The SQLite file holds two rows with one value of a key the logical model asks the store to enforce (" + RowStore.StoreKeyTaken(value).Message
                        + ") Change or remove one of them with an earlier build, or start a new file.");
                }
            }
        }
    }

    // Sets the unique key value of every row an earlier build wrote, from its columns, inside the schema transaction, as
    // a write of this build sets it (RowChange.UniqueKey): a key the entity did not have then (O29's one open request per
    // item) gains its values. Values that change are cleared first and set after, so none meets its own earlier row. A file
    // that holds two rows with one value cannot be used: the message names the key, and nothing changes.
    private void RebuildUniqueKeys(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (EntityInfo entity in _catalog.Entities.Where(e => e.UniqueColumns.Any()))
        {
            var changed = new List<(string Id, string? Value, Product.Engine.Core.Canonical.JsonTreeNode Columns)>();
            using (SqliteCommand read = Command(connection, "SELECT \"Id\", \"Columns\", \"UniqueKey\" FROM \"Row\" WHERE \"Entity\" = $entity ORDER BY \"Id\""))
            {
                read.Transaction = transaction;
                read.Parameters.AddWithValue("$entity", entity.Key);
                using SqliteDataReader reader = read.ExecuteReader();
                while (reader.Read())
                {
                    Product.Engine.Core.Canonical.JsonTreeNode columns = RowJson.Parse(reader.GetString(1));
                    string? value = RowJson.UniqueValue(entity, columns, "\u001f");
                    string? stored = reader.IsDBNull(2) ? null : reader.GetString(2);
                    if (!string.Equals(value, stored, StringComparison.Ordinal))
                    {
                        changed.Add((reader.GetString(0), value, columns));
                    }
                }
            }

            foreach (bool clear in new[] { true, false })
            {
                foreach ((string id, string? value, Product.Engine.Core.Canonical.JsonTreeNode columns) in changed)
                {
                    if (!clear && value == null)
                    {
                        continue;
                    }

                    using SqliteCommand set = Command(connection, "UPDATE \"Row\" SET \"UniqueKey\" = $unique WHERE \"Entity\" = $entity AND \"Id\" = $id");
                    set.Transaction = transaction;
                    set.Parameters.AddWithValue("$unique", clear ? DBNull.Value : (object)value!);
                    set.Parameters.AddWithValue("$entity", entity.Key);
                    set.Parameters.AddWithValue("$id", id);
                    try
                    {
                        set.ExecuteNonQuery();
                    }
                    catch (SqliteException e) when (e.SqliteErrorCode == ConstraintError && e.SqliteExtendedErrorCode == UniqueError)
                    {
                        throw new InvalidOperationException(
                            "The SQLite file holds two rows with one value of a unique key (" + entity.Key + " " + string.Join(" and ", entity.UniqueColumns.Select(c => c.JsonName))
                            + " \"" + RowJson.UniqueValue(entity, columns, "/") + "\"" + (entity.UniqueScope == null ? string.Empty : ", among the rows whose " + entity.UniqueScope.Column.JsonName + " is " + entity.UniqueScope.Value)
                            + "). Change or remove one of them with an earlier build (for two open fix requests on one item, withdraw one), or start a new file.",
                            e);
                    }
                }
            }
        }
    }

    private static void AddRowValues(SqliteCommand command, RowChange change, string now)
    {
        command.Parameters.AddWithValue("$key", (object?)change.Key ?? DBNull.Value);
        command.Parameters.AddWithValue("$columns", change.ColumnsText);
        command.Parameters.AddWithValue("$unique", (object?)change.UniqueKey ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", now);
    }

    // A JSON array of strings, as one parameter.
    private static string JsonArray(IEnumerable<string> values)
    {
        return RowJson.Write(Product.Engine.Core.Canonical.JsonTreeNode.CreateArray(values.Select(Product.Engine.Core.Canonical.JsonTreeNode.FromString)));
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql)
    {
        SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static List<StoredRowData> Read(SqliteCommand command, EntityInfo entity)
    {
        return Read(command, entity.Key);
    }

    private static List<StoredRowData> Read(SqliteCommand command, string entityKey)
    {
        var rows = new List<StoredRowData>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string id = reader.GetString(0);
            string? key = reader.IsDBNull(1) ? null : reader.GetString(1);
            rows.Add(new StoredRowData(new StoredRow(entityKey, id, key, RowJson.Parse(reader.GetString(2))), reader.GetInt64(3)));
        }

        return rows;
    }

    private static List<ApprovalOutboxItem> ReadOutbox(SqliteCommand command)
    {
        var items = new List<ApprovalOutboxItem>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new ApprovalOutboxItem(
                reader.GetString(0),
                reader.GetString(1),
                ApprovalOutboxItem.ParseUtc(reader.GetString(2)),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : ApprovalOutboxItem.ParseUtc(reader.GetString(5)),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                ApprovalOutboxItem.ParseUtc(reader.GetString(9)),
                reader.GetInt64(10)));
        }

        return items;
    }

    private static List<NoticeOutboxItem> ReadNotices(SqliteCommand command)
    {
        var items = new List<NoticeOutboxItem>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new NoticeOutboxItem(
                reader.GetString(0),
                ApprovalOutboxItem.ParseUtc(reader.GetString(1)),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : ApprovalOutboxItem.ParseUtc(reader.GetString(4)),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                ApprovalOutboxItem.ParseUtc(reader.GetString(9)),
                reader.GetInt64(10)));
        }

        return items;
    }

    private SqliteConnection Open()
    {
        Ready();
        return OpenRaw();
    }

    private SqliteConnection OpenRaw()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(SqliteProductStore));
        }

        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using SqliteCommand pragma = Command(connection, "PRAGMA busy_timeout = " + _busyTimeoutMilliseconds.ToString(CultureInfo.InvariantCulture));
        pragma.ExecuteNonQuery();
        return connection;
    }

    // Creates the schema once per store: idempotent statements, so several processes on one file agree.
    private void Ready()
    {
        if (_ready)
        {
            return;
        }

        lock (_gate)
        {
            if (_ready)
            {
                return;
            }

            if (_filePath != null)
            {
                string? folder = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }
            }

            SqliteConnection connection = OpenRaw();
            bool keep = false;
            try
            {
                if (_filePath != null)
                {
                    using SqliteCommand wal = Command(connection, "PRAGMA journal_mode = WAL");
                    wal.ExecuteScalar();
                }

                using (SqliteTransaction transaction = connection.BeginTransaction(deferred: false))
                {
                    foreach (string statement in SchemaStatements.Concat(IndexStatements(_catalog)))
                    {
                        using SqliteCommand command = Command(connection, statement);
                        command.Transaction = transaction;
                        command.ExecuteNonQuery();
                    }

                    WritePlannerStats(connection, transaction);

                    using (SqliteCommand recorded = Command(connection, "SELECT COALESCE(MAX(\"Version\"), 0) FROM \"SchemaVersion\""))
                    {
                        recorded.Transaction = transaction;
                        long recordedVersion = Convert.ToInt64(recorded.ExecuteScalar(), CultureInfo.InvariantCulture);
                        if (recordedVersion < StoreKeysVersion)
                        {
                            RebuildStoreKeys(connection, transaction);
                        }

                        if (recordedVersion < UniqueKeysVersion)
                        {
                            RebuildUniqueKeys(connection, transaction);
                        }
                    }

                    using SqliteCommand version = Command(connection, "INSERT OR IGNORE INTO \"SchemaVersion\" (\"Version\", \"AppliedOn\") VALUES ($version, $now)");
                    version.Transaction = transaction;
                    version.Parameters.AddWithValue("$version", SchemaVersion);
                    version.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
                    version.ExecuteNonQuery();
                    transaction.Commit();
                }

                if (_inMemory)
                {
                    // A shared in-memory database lives while one connection to it is open.
                    _keepAlive = connection;
                    keep = true;
                }
            }
            finally
            {
                if (!keep)
                {
                    connection.Dispose();
                }
            }

            _ready = true;
        }
    }
}
