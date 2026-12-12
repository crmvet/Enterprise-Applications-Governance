using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Data.SqlClient;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;

namespace Product.Azure.Stores.SqlServer;

// One Azure SQL database: a table per entity (sql/0001-tables.sql), plus the host tables for the rate limit counters
// (0004), the approval outbox (0005), the store keys (0006), the record numbers (0007), the seed bundles (0010) and the
// notice outbox (0015). A
// pooled connection per operation, and on each connection the caller in SESSION_CONTEXT, read-only for the connection's
// life (document 22, section 11.1; a pooled connection is reset before reuse, which clears it). Reads and writes are parameterized; the only names in SQL text come
// from the entity catalog and from column names RowStore checked to be plain identifiers. Transient failures and a
// broken connection are retried by the rule each call site names, as SqlTransientRetry describes. A unique text key
// (Request Key, Idempotency Key, the version's Configuration Set key) is written and read in its escaped form
// (PromotedColumn.StoredText), so SQL Server's padding of trailing spaces never makes "k" and "k " one key.
internal sealed class SqlServerRowDatabase : IRowDatabase
{
    // SQL Server error numbers: a duplicate key in a unique index (2601) or a unique or primary key constraint (2627), and
    // a write refused by a row-level security block predicate (33504).
    private const int DuplicateKeyRow = 2601;
    private const int DuplicateKeyConstraint = 2627;
    private const int BlockPredicate = 33504;

    private const string RowColumns = "[Id], [Key], [Columns], [Version]";

    private const string OutboxColumns = "[ApprovalRecordId], [DecisionId], [EnqueuedOn], [State], [ClaimId], [ClaimedUntil], [Attempts], [CardRef], [RunnerRunUrl], [UpdatedOn], [RowVersion]";

    private const string NoticeColumns = "[AuditEntryId], [EnqueuedOn], [State], [ClaimId], [ClaimedUntil], [Attempts], [MessageRef], [RunnerRunUrl], [SkipReason], [UpdatedOn], [RowVersion]";

    private const string SeedBundleColumns = "[SeedBundleId], [ConfigurationSetKey], [Source], [VersionNumber], [ConfigurationDraftId], [PresetKeys], [ContentHash], [Content], [StagedOn]";

    // A new pending row, once per Approval Record.
    private const string OutboxEnqueue =
        "INSERT INTO [host].[ApprovalOutbox] ([ApprovalRecordId], [DecisionId], [EnqueuedOn], [State], [Attempts], [UpdatedOn], [RowVersion])\n"
        + "SELECT @id, @decision, @on, 'pending', 0, @on, 1\n"
        + "WHERE NOT EXISTS (SELECT 1 FROM [host].[ApprovalOutbox] WITH (UPDLOCK, HOLDLOCK) WHERE [ApprovalRecordId] = @id);";

    // A settled row never changes again.
    private const string OutboxSettle =
        "UPDATE [host].[ApprovalOutbox] SET [State] = @state, [UpdatedOn] = @on, [RowVersion] = [RowVersion] + 1\n"
        + "WHERE [ApprovalRecordId] = @id AND [State] NOT IN ('answered', 'expired', 'cancelled');";

    // A new pending notice row, once per notice Audit Entry (host.NoticeOutbox, sql/0015-notice-outbox.sql).
    private const string NoticeEnqueue =
        "INSERT INTO [host].[NoticeOutbox] ([AuditEntryId], [EnqueuedOn], [State], [Attempts], [UpdatedOn], [RowVersion])\n"
        + "SELECT @id, @on, 'pending', 0, @on, 1\n"
        + "WHERE NOT EXISTS (SELECT 1 FROM [host].[NoticeOutbox] WITH (UPDLOCK, HOLDLOCK) WHERE [AuditEntryId] = @id);";

    // The store keys (host.StoreKey, sql/0006-store-keys.sql).
    private const string StoreKeyRemoveAll = "DELETE FROM [host].[StoreKey] WHERE [Entity] = @entity AND [RowId] = @id;";
    private const string StoreKeyRemove = "DELETE FROM [host].[StoreKey] WHERE [Entity] = @entity AND [RowId] = @id AND [KeyName] = @name;";
    private const string StoreKeyAdd = "INSERT INTO [host].[StoreKey] ([Entity], [KeyName], [ValueHash], [RowId]) VALUES (@entity, @name, @hash, @id);";

    // The longest entity key the store key table holds (varchar(64)).
    internal const int MaxEntityKeyLength = 64;

    private readonly string _connectionString;
    private readonly EntityCatalog _catalog;
    private readonly int _commandTimeoutSeconds;
    private readonly bool _setSessionContext;
    private readonly SqlTransientRetry _retry;
    private readonly Action<SqlConnection>? _afterOpen;
    private readonly Func<Exception, SqlFailureKind> _classify;
    private readonly Action<SqlConnection>? _open;
    private readonly Action _clearPool;
    private readonly Action<SqlConnection>? _beforeCommit;
    private readonly ConcurrentDictionary<string, string> _statements = new(StringComparer.Ordinal);

    // afterOpen and seams are test seams and null in the product: the store tests' measure cases run afterOpen on each
    // new connection, after the open and before the session context is set, and the retry tests use the seams
    // (SqlStoreSeams). Only the store tests and the internal SqlServerProductStore constructor pass them;
    // SqlServerStoreOptions has no member that sets them.
    public SqlServerRowDatabase(string connectionString, EntityCatalog catalog, int commandTimeoutSeconds, bool setSessionContext, SqlTransientRetry? retry = null, Action<SqlConnection>? afterOpen = null, SqlStoreSeams? seams = null)
    {
        _connectionString = connectionString;
        _catalog = catalog;
        _commandTimeoutSeconds = commandTimeoutSeconds;
        _setSessionContext = setSessionContext;
        _retry = retry ?? new SqlTransientRetry();
        _afterOpen = afterOpen;
        _classify = seams?.Classify ?? _retry.Classify;
        _open = seams?.Open;
        _clearPool = seams?.ClearPool ?? ClearPool;
        _beforeCommit = seams?.BeforeCommit;
    }

    public StoredRowData? Get(EntityInfo entity, string id)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + RowColumns + " FROM " + entity.QualifiedTable + " WHERE [Id] = @id");
            command.Parameters.Add(IdParameter("@id", id));
            List<StoredRowData> rows = Read(command, entity.Key);
            return rows.Count == 0 ? null : rows[0];
        });
    }

    public IReadOnlyList<StoredRowData> GetByKey(EntityInfo entity, string key)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + RowColumns + " FROM " + entity.QualifiedTable + " WHERE [Key] = @key ORDER BY [Id]");
            command.Parameters.Add(KeyParameter("@key", key));
            return Read(command, entity.Key);
        });
    }

    public IReadOnlyList<StoredRowData> Query(EntityInfo entity, IReadOnlyList<KeyValuePair<string, string>> textConditions)
    {
        return Read(connection => QueryOnce(connection, entity, textConditions));
    }

    private IReadOnlyList<StoredRowData> QueryOnce(SqlConnection connection, EntityInfo entity, IReadOnlyList<KeyValuePair<string, string>> textConditions)
    {
        using SqlCommand command = Command(connection, QueryText(entity, textConditions));
        for (int i = 0; i < textConditions.Count; i++)
        {
            PromotedColumn? column = ReadColumn(entity, textConditions[i].Key, new[] { textConditions[i].Value });
            command.Parameters.Add(new SqlParameter("@p" + i.ToString(CultureInfo.InvariantCulture), SqlDbType.NVarChar, column?.MaxLength ?? RowStore.MaxNarrowingLength)
            {
                Value = ComparedValue(column, textConditions[i].Value),
            });
        }

        return Read(command, entity.Key);
    }

    // The text of Query: each condition compares the entity's promoted column when it has one for the member and every
    // value fits it (ReadColumn), else JSON_VALUE of the row's JSON. The column name is a plain identifier (RowStore
    // checks it). A promoted text column compares ordinally (binary collation) and JSON_VALUE in the database collation,
    // which may ignore case: RowStore filters the result exactly either way, so the rows a read answers are the same.
    internal static string QueryText(EntityInfo entity, IReadOnlyList<KeyValuePair<string, string>> textConditions)
    {
        var sql = new StringBuilder("SELECT " + RowColumns + " FROM " + entity.QualifiedTable);
        for (int i = 0; i < textConditions.Count; i++)
        {
            PromotedColumn? column = ReadColumn(entity, textConditions[i].Key, new[] { textConditions[i].Value });
            sql.Append(i == 0 ? " WHERE " : " AND ")
                .Append(column != null ? "[" + column.SqlName + "]" : JsonMember(textConditions[i].Key))
                .Append(" = @p").Append(i.ToString(CultureInfo.InvariantCulture));
        }

        return sql.Append(" ORDER BY [Id]").ToString();
    }

    // The promoted text column a read compares for this member, or null for JSON_VALUE: only when every value is
    // non-empty and its stored form (PromotedColumn.StoredText) fits the column, because the store writes null for an
    // empty value and for one too long to hold, so a read of such a value by the column would miss its rows.
    internal static PromotedColumn? ReadColumn(EntityInfo entity, string member, IEnumerable<string> values)
    {
        PromotedColumn? column = entity.Promoted.FirstOrDefault(p => p.Kind == PromotedKind.Text && string.Equals(p.JsonName, member, StringComparison.Ordinal));
        return column != null && values.All(v => v.Length > 0 && column.StoredText(v).Length <= column.MaxLength) ? column : null;
    }

    // The value a read sends for one condition: as the promoted column holds it (a unique key escaped, so a trailing
    // space is part of the key), or as the JSON holds it for JSON_VALUE.
    internal static string ComparedValue(PromotedColumn? column, string value)
    {
        return column == null ? value : column.StoredText(value);
    }

    private static string JsonMember(string member)
    {
        return "JSON_VALUE([Columns], N'$.\"" + member + "\"')";
    }

    // One read for many IDs: the IDs travel as one JSON array parameter, which OPENJSON opens into typed rows, so the
    // clustered key is sought for each.
    public IReadOnlyList<StoredRowData> GetMany(EntityInfo entity, IReadOnlyList<string> ids)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + RowColumns + " FROM " + entity.QualifiedTable
                + " WHERE [Id] IN (SELECT [v] FROM OPENJSON(@ids) WITH ([v] varchar(" + RowStore.MaxIdLength + ") N'$')) ORDER BY [Id]");
            command.Parameters.Add(new SqlParameter("@ids", SqlDbType.NVarChar, -1) { Value = JsonArray(ids) });
            return Read(command, entity.Key);
        });
    }

    // One read for many values of one column, as Query narrows by one value.
    public IReadOnlyList<StoredRowData> QueryIn(EntityInfo entity, string column, IReadOnlyList<string> values)
    {
        return Read(connection =>
        {
            PromotedColumn? promoted = ReadColumn(entity, column, values);
            using SqlCommand command = Command(connection, QueryInText(entity, column, values));
            command.Parameters.Add(new SqlParameter("@values", SqlDbType.NVarChar, -1) { Value = JsonArray(values.Select(v => ComparedValue(promoted, v))) });
            return Read(command, entity.Key);
        });
    }

    // The text of QueryIn: the promoted column when every value fits it (ReadColumn), else JSON_VALUE, as Query reads. The
    // values are typed in the promoted column's binary collation, so the comparison has one collation.
    internal static string QueryInText(EntityInfo entity, string column, IReadOnlyList<string> values)
    {
        PromotedColumn? promoted = ReadColumn(entity, column, values);
        string compared = promoted != null ? "[" + promoted.SqlName + "]" : JsonMember(column);
        string value = promoted != null
            ? "[v] COLLATE Latin1_General_BIN2 FROM OPENJSON(@values) WITH ([v] nvarchar(" + promoted.MaxLength.ToString(CultureInfo.InvariantCulture) + ") N'$')"
            : "[v] FROM OPENJSON(@values) WITH ([v] nvarchar(" + RowStore.MaxNarrowingLength.ToString(CultureInfo.InvariantCulture) + ") N'$')";
        return "SELECT " + RowColumns + " FROM " + entity.QualifiedTable + " WHERE " + compared + " IN (SELECT " + value + ") ORDER BY [Id]";
    }

    // A JSON array of strings, as one parameter.
    private static string JsonArray(IEnumerable<string> values)
    {
        return RowJson.Write(Product.Engine.Core.Canonical.JsonTreeNode.CreateArray(values.Select(Product.Engine.Core.Canonical.JsonTreeNode.FromString)));
    }

    public StoredRowData? ProbeInForce()
    {
        EntityInfo set = _catalog.Get("configuration-set");
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT TOP (1) " + RowColumns + " FROM " + set.QualifiedTable + " WHERE [IsInForce] = 1 AND [Key] IS NOT NULL ORDER BY [Id]");
            List<StoredRowData> rows = Read(command, set.Key);
            return rows.Count == 0 ? null : rows[0];
        });
    }

    public IReadOnlyList<StoredRowData> GetVersionRows(string configurationSetKey, int versionNumber)
    {
        EntityInfo version = _catalog.Get("configuration-set-version");
        PromotedColumn setColumn = version.Promoted.Single(p => p.JsonName == "configurationSet");
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + RowColumns + " FROM " + version.QualifiedTable + " WHERE [ConfigurationSetKey] = @set AND [VersionNumber] = @number ORDER BY [Id]");
            string stored = setColumn.StoredText(configurationSetKey);
            command.Parameters.Add(new SqlParameter("@set", SqlDbType.NVarChar, setColumn.MaxLength) { Value = stored.Length <= setColumn.MaxLength ? stored : string.Empty });
            command.Parameters.Add(new SqlParameter("@number", SqlDbType.Int) { Value = versionNumber });
            return Read(command, version.Key);
        });
    }

    // One database transaction, under the commit rule (SqlTransientRetry): a transient failure before the transaction is
    // told to commit, or a broken connection after the open and before the commit, is retried whole on a fresh
    // connection (the server rolled the transaction back); a failure during the commit is never retried.
    public void Apply(IReadOnlyList<RowChange> changes, StoreCallContext? context, string engineOperation, IReadOnlyList<ApprovalOutboxWrite>? outbox = null, IReadOnlyList<NoticeOutboxWrite>? notices = null)
    {
        if (context == null && !string.Equals(engineOperation, RowStoreOperations.Seed, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("An engine write on Azure SQL runs as its caller: the host enters a StoreCallContext for the request before the engine runs, so row-level security can read it.");
        }

        Run(StoreRetryRule.Commit, attempt =>
        {
            ApplyOnce(changes, context, engineOperation, outbox, notices, attempt);
            return true;
        });
    }

    private void ApplyOnce(IReadOnlyList<RowChange> changes, StoreCallContext? context, string engineOperation, IReadOnlyList<ApprovalOutboxWrite>? outbox, IReadOnlyList<NoticeOutboxWrite>? notices, Attempt attempt)
    {
        using SqlConnection connection = OpenOnce(context, engineOperation, attempt);
        using SqlTransaction transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

        // The outbox writes first (host.ApprovalOutbox, sql/0005-approval-outbox.sql): a row change that fails afterwards
        // rolls them back with the rest.
        foreach (ApprovalOutboxWrite write in outbox ?? Array.Empty<ApprovalOutboxWrite>())
        {
            using SqlCommand command = Command(connection, write.IsEnqueue ? OutboxEnqueue : OutboxSettle);
            command.Transaction = transaction;
            command.Parameters.Add(IdParameter("@id", write.ApprovalRecordId));
            command.Parameters.Add(new SqlParameter("@on", SqlDbType.DateTime2) { Value = write.OnUtc });
            if (write.IsEnqueue)
            {
                command.Parameters.Add(new SqlParameter("@decision", SqlDbType.VarChar, RowStore.MaxIdLength) { Value = write.DecisionId });
            }
            else
            {
                command.Parameters.Add(new SqlParameter("@state", SqlDbType.VarChar, 16) { Value = write.State });
            }

            command.ExecuteNonQuery();
        }

        // The notice outbox rows (host.NoticeOutbox, sql/0015-notice-outbox.sql), in the same transaction.
        foreach (NoticeOutboxWrite write in notices ?? Array.Empty<NoticeOutboxWrite>())
        {
            using SqlCommand command = Command(connection, NoticeEnqueue);
            command.Transaction = transaction;
            command.Parameters.Add(IdParameter("@id", write.AuditEntryId));
            command.Parameters.Add(new SqlParameter("@on", SqlDbType.DateTime2) { Value = write.EnqueuedOnUtc });
            command.ExecuteNonQuery();
        }

        foreach (RowChange change in changes)
        {
            using SqlCommand command = Command(connection, Statement(change));
            command.Transaction = transaction;
            command.Parameters.Add(IdParameter("@id", change.Id));
            if (change.Kind != RowChangeKind.Insert)
            {
                command.Parameters.Add(new SqlParameter("@version", SqlDbType.BigInt) { Value = change.ExpectedVersion });
            }

            if (change.Kind != RowChangeKind.Delete)
            {
                command.Parameters.Add(KeyParameter("@key", change.Key));
                command.Parameters.Add(new SqlParameter("@columns", SqlDbType.NVarChar, -1) { Value = change.ColumnsText });
                foreach (PromotedColumn column in change.Entity.Promoted)
                {
                    command.Parameters.Add(PromotedParameter(column, column.StoredValueOf(change.Columns!)));
                }
            }

            int affected;
            try
            {
                affected = command.ExecuteNonQuery();
            }
            catch (SqlException e) when (e.Number == DuplicateKeyRow || e.Number == DuplicateKeyConstraint)
            {
                throw e.Message.IndexOf("'PK_", StringComparison.Ordinal) >= 0
                    ? RowStore.RowCreatedFirst(change.Entity, change.Id)
                    : RowStore.UniqueKeyTaken(change.Entity, change.Columns);
            }
            catch (SqlException e) when (e.Number == BlockPredicate)
            {
                throw new InvalidOperationException(
                    "Azure SQL refused " + change + " by a row-level security block predicate (operation " + engineOperation + ", actor kind "
                    + (context?.ActorKindWire ?? "none") + "). The engine's guard should have refused it first.",
                    e);
            }

            if (affected != 1)
            {
                throw RowStore.RowChangedFirst(change.Entity, change.Id);
            }
        }

        ApplyStoreKeys(connection, transaction, changes);
        attempt.Committing = true;
        _beforeCommit?.Invoke(connection);
        Commit(transaction, engineOperation);
    }

    // The commit itself (CommitOrUnknown).
    internal static void Commit(SqlTransaction transaction, string engineOperation)
    {
        CommitOrUnknown(transaction.Commit, engineOperation);
    }

    // Runs a commit. Any failure of the commit itself leaves its outcome unknown, since the server may have saved the
    // transaction before the connection broke, so it reaches the caller as StoreCommitOutcomeUnknownException, with the
    // failure as its inner exception (its SqlError numbers and classes stay readable for the logs and a failover
    // report). The store never retries it (StoreRetryRule.Commit, and the exception is no SqlException), and it is no
    // StoreConflictException, so the engine's conflict retry never takes it either.
    internal static void CommitOrUnknown(Action commit, string engineOperation)
    {
        try
        {
            commit();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new StoreCommitOutcomeUnknownException(
                "Azure SQL failed during the commit of an engine write (operation " + engineOperation + "), so whether the transaction was saved is unknown.",
                e);
        }
    }

    // Every removal of the commit first, then every addition (RowDatabase.cs, IRowDatabase.Apply).
    private void ApplyStoreKeys(SqlConnection connection, SqlTransaction transaction, IReadOnlyList<RowChange> changes)
    {
        foreach (RowChange change in changes)
        {
            StoreKeyChanges keys = change.StoreKeys;
            if (keys.RemovesAll)
            {
                using SqlCommand command = Command(connection, StoreKeyRemoveAll);
                command.Transaction = transaction;
                command.Parameters.Add(EntityParameter(change.Entity.Key));
                command.Parameters.Add(IdParameter("@id", change.Id));
                command.ExecuteNonQuery();
            }

            foreach (StoreKey key in keys.Removed)
            {
                using SqlCommand command = Command(connection, StoreKeyRemove);
                command.Transaction = transaction;
                command.Parameters.Add(EntityParameter(change.Entity.Key));
                command.Parameters.Add(IdParameter("@id", change.Id));
                command.Parameters.Add(new SqlParameter("@name", SqlDbType.VarChar, StoreKey.MaxNameLength) { Value = key.Name });
                command.ExecuteNonQuery();
            }
        }

        foreach (RowChange change in changes)
        {
            foreach (StoreKeyValue value in change.StoreKeys.Added)
            {
                using SqlCommand command = Command(connection, StoreKeyAdd);
                command.Transaction = transaction;
                command.Parameters.Add(EntityParameter(value.Key.EntityKey));
                command.Parameters.Add(new SqlParameter("@name", SqlDbType.VarChar, StoreKey.MaxNameLength) { Value = value.Key.Name });
                command.Parameters.Add(new SqlParameter("@hash", SqlDbType.Binary, 32) { Value = value.Hash });
                command.Parameters.Add(IdParameter("@id", change.Id));
                try
                {
                    command.ExecuteNonQuery();
                }
                catch (SqlException e) when (e.Number == DuplicateKeyRow || e.Number == DuplicateKeyConstraint)
                {
                    throw RowStore.StoreKeyTaken(value);
                }
            }
        }
    }

    // One statement that commits on its own: only the connection open is retried.
    public long Increment(string counterKey, DateTime windowStartUtc, TimeSpan windowLength)
    {
        using SqlConnection connection = Open(StoreCallContext.Current, RowStoreOperations.Write);
        using SqlCommand command = Command(connection,
            "SET NOCOUNT ON; SET XACT_ABORT ON;\n"
            + "DECLARE @count bigint;\n"
            + "BEGIN TRANSACTION;\n"
            + "UPDATE [host].[RateLimitCounter] WITH (UPDLOCK, HOLDLOCK)\n"
            + "SET @count = [Count] = CASE WHEN [WindowStart] = @start THEN [Count] + 1 ELSE 1 END, [WindowStart] = @start\n"
            + "WHERE [CounterKey] = @key;\n"
            + "IF @@ROWCOUNT = 0\n"
            + "BEGIN\n"
            + "    INSERT INTO [host].[RateLimitCounter] ([CounterKey], [WindowStart], [Count]) VALUES (@key, @start, 1);\n"
            + "    SET @count = 1;\n"
            + "END;\n"
            + "COMMIT TRANSACTION;\n"
            + "SELECT @count;");
        command.Parameters.Add(new SqlParameter("@key", SqlDbType.NVarChar, 400) { Value = counterKey });
        command.Parameters.Add(new SqlParameter("@start", SqlDbType.DateTime2) { Value = windowStartUtc });
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    // One transaction that commits on its own (sql/0007-record-numbers.sql): the counter row locked, the highest number
    // the entity's table holds with this prefix, and the counter moved to the next number before the lock is let go.
    // The caller's session context lets the read see every row of the table. Only the connection open is retried.
    public long NextRecordNumber(EntityInfo entity, string prefix)
    {
        using SqlConnection connection = Open(StoreCallContext.Current, RowStoreOperations.Write);
        using SqlCommand command = Command(connection,
            "SET NOCOUNT ON; SET XACT_ABORT ON;\n"
            + "DECLARE @last bigint, @high bigint, @next bigint;\n"
            + "BEGIN TRANSACTION;\n"
            + "SELECT @last = [LastNumber] FROM [host].[RecordNumber] WITH (UPDLOCK, HOLDLOCK) WHERE [Entity] = @entity;\n"
            + "SELECT @high = MAX(TRY_CONVERT(bigint, SUBSTRING(JSON_VALUE([Columns], '$.recordNumber'), @start, 19))) FROM " + entity.QualifiedTable
            + " WHERE JSON_VALUE([Columns], '$.recordNumber') LIKE @pattern;\n"
            + "SET @next = (CASE WHEN ISNULL(@high, 0) > ISNULL(@last, 0) THEN ISNULL(@high, 0) ELSE ISNULL(@last, 0) END) + 1;\n"
            + "IF @last IS NULL INSERT INTO [host].[RecordNumber] ([Entity], [LastNumber]) VALUES (@entity, @next);\n"
            + "ELSE UPDATE [host].[RecordNumber] SET [LastNumber] = @next WHERE [Entity] = @entity;\n"
            + "COMMIT TRANSACTION;\n"
            + "SELECT @next;");
        command.Parameters.Add(EntityParameter(entity.Key));
        command.Parameters.Add(new SqlParameter("@start", SqlDbType.Int) { Value = prefix.Length + 2 });
        command.Parameters.Add(new SqlParameter("@pattern", SqlDbType.NVarChar, 64) { Value = prefix + "-[0-9]%" });
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public ApprovalOutboxItem? OutboxGet(string approvalRecordId)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + OutboxColumns + " FROM [host].[ApprovalOutbox] WHERE [ApprovalRecordId] = @id;");
            command.Parameters.Add(IdParameter("@id", approvalRecordId));
            List<ApprovalOutboxItem> items = ReadOutbox(command);
            return items.Count == 0 ? null : items[0];
        });
    }

    public IReadOnlyList<ApprovalOutboxItem> OutboxClaimable(DateTime nowUtc, int limit)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT TOP (@limit) " + OutboxColumns + " FROM [host].[ApprovalOutbox] "
                + "WHERE [State] = 'pending' OR ([State] = 'claimed' AND [ClaimedUntil] <= @now) ORDER BY [EnqueuedOn], [ApprovalRecordId];");
            command.Parameters.Add(new SqlParameter("@limit", SqlDbType.Int) { Value = limit });
            command.Parameters.Add(new SqlParameter("@now", SqlDbType.DateTime2) { Value = nowUtc });
            return ReadOutbox(command);
        });
    }

    public IReadOnlyList<ApprovalOutboxItem> OutboxAll(int limit)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT TOP (@limit) " + OutboxColumns + " FROM [host].[ApprovalOutbox] ORDER BY [EnqueuedOn], [ApprovalRecordId];");
            command.Parameters.Add(new SqlParameter("@limit", SqlDbType.Int) { Value = limit });
            return ReadOutbox(command);
        });
    }

    public DateTime? OutboxEarliestLeaseEnd()
    {
        return EarliestLeaseEnd("[host].[ApprovalOutbox]");
    }

    // A compare and set in one statement: only the connection open is retried, so a set that may have happened is never
    // made twice.
    public bool OutboxSet(ApprovalOutboxItem next)
    {
        using SqlConnection connection = Open(StoreCallContext.Current, RowStoreOperations.Write);
        using SqlCommand command = Command(connection, "UPDATE [host].[ApprovalOutbox] SET [State] = @state, [ClaimId] = @claim, [ClaimedUntil] = @until, [Attempts] = @attempts, "
            + "[CardRef] = @card, [RunnerRunUrl] = @run, [UpdatedOn] = @updated, [RowVersion] = @version WHERE [ApprovalRecordId] = @id AND [RowVersion] = @expected "
            + "AND [State] NOT IN ('answered', 'expired', 'cancelled');");
        command.Parameters.Add(IdParameter("@id", next.ApprovalRecordId));
        command.Parameters.Add(new SqlParameter("@state", SqlDbType.VarChar, 16) { Value = next.State });
        command.Parameters.Add(new SqlParameter("@claim", SqlDbType.VarChar, 64) { Value = (object?)next.ClaimId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@until", SqlDbType.DateTime2) { Value = next.ClaimedUntilUtc.HasValue ? next.ClaimedUntilUtc.Value : (object)DBNull.Value });
        command.Parameters.Add(new SqlParameter("@attempts", SqlDbType.Int) { Value = next.Attempts });
        command.Parameters.Add(new SqlParameter("@card", SqlDbType.NVarChar, 400) { Value = (object?)next.CardRef ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@run", SqlDbType.NVarChar, 2048) { Value = (object?)next.RunnerRunUrl ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@updated", SqlDbType.DateTime2) { Value = next.UpdatedOnUtc });
        command.Parameters.Add(new SqlParameter("@version", SqlDbType.BigInt) { Value = next.RowVersion });
        command.Parameters.Add(new SqlParameter("@expected", SqlDbType.BigInt) { Value = next.RowVersion - 1 });
        return command.ExecuteNonQuery() == 1;
    }

    public NoticeOutboxItem? NoticeGet(string auditEntryId)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + NoticeColumns + " FROM [host].[NoticeOutbox] WHERE [AuditEntryId] = @id;");
            command.Parameters.Add(IdParameter("@id", auditEntryId));
            List<NoticeOutboxItem> items = ReadNotices(command);
            return items.Count == 0 ? null : items[0];
        });
    }

    public IReadOnlyList<NoticeOutboxItem> NoticeClaimable(DateTime nowUtc, int limit)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT TOP (@limit) " + NoticeColumns + " FROM [host].[NoticeOutbox] "
                + "WHERE [State] = 'pending' OR ([State] = 'claimed' AND [ClaimedUntil] <= @now) ORDER BY [EnqueuedOn], [AuditEntryId];");
            command.Parameters.Add(new SqlParameter("@limit", SqlDbType.Int) { Value = limit });
            command.Parameters.Add(new SqlParameter("@now", SqlDbType.DateTime2) { Value = nowUtc });
            return ReadNotices(command);
        });
    }

    public IReadOnlyList<NoticeOutboxItem> NoticeAll(int limit)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT TOP (@limit) " + NoticeColumns + " FROM [host].[NoticeOutbox] ORDER BY [EnqueuedOn], [AuditEntryId];");
            command.Parameters.Add(new SqlParameter("@limit", SqlDbType.Int) { Value = limit });
            return ReadNotices(command);
        });
    }

    public DateTime? NoticeEarliestLeaseEnd()
    {
        return EarliestLeaseEnd("[host].[NoticeOutbox]");
    }

    // The table name is one of the two constants above, never a caller's text.
    private DateTime? EarliestLeaseEnd(string table)
    {
        return Read<DateTime?>(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT MIN([ClaimedUntil]) FROM " + table + " WHERE [State] = 'claimed';");
            return command.ExecuteScalar() is DateTime value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null;
        });
    }

    public IReadOnlyDictionary<string, int> NoticeCounts()
    {
        return Read<IReadOnlyDictionary<string, int>>(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT [State], COUNT(*) FROM [host].[NoticeOutbox] GROUP BY [State] ORDER BY [State];");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            using SqlDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }

            return counts;
        });
    }

    // A compare and set in one statement, as OutboxSet: only the connection open is retried.
    public bool NoticeSet(NoticeOutboxItem next)
    {
        using SqlConnection connection = Open(StoreCallContext.Current, RowStoreOperations.Write);
        using SqlCommand command = Command(connection, "UPDATE [host].[NoticeOutbox] SET [State] = @state, [ClaimId] = @claim, [ClaimedUntil] = @until, [Attempts] = @attempts, "
            + "[MessageRef] = @message, [RunnerRunUrl] = @run, [SkipReason] = @skip, [UpdatedOn] = @updated, [RowVersion] = @version WHERE [AuditEntryId] = @id AND [RowVersion] = @expected "
            + "AND [State] NOT IN ('sent', 'skipped');");
        command.Parameters.Add(IdParameter("@id", next.AuditEntryId));
        command.Parameters.Add(new SqlParameter("@state", SqlDbType.VarChar, 16) { Value = next.State });
        command.Parameters.Add(new SqlParameter("@claim", SqlDbType.VarChar, 64) { Value = (object?)next.ClaimId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@until", SqlDbType.DateTime2) { Value = next.ClaimedUntilUtc.HasValue ? next.ClaimedUntilUtc.Value : (object)DBNull.Value });
        command.Parameters.Add(new SqlParameter("@attempts", SqlDbType.Int) { Value = next.Attempts });
        command.Parameters.Add(new SqlParameter("@message", SqlDbType.NVarChar, 400) { Value = (object?)next.MessageRef ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@run", SqlDbType.NVarChar, 2048) { Value = (object?)next.RunnerRunUrl ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@skip", SqlDbType.VarChar, 32) { Value = (object?)next.SkipReason ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@updated", SqlDbType.DateTime2) { Value = next.UpdatedOnUtc });
        command.Parameters.Add(new SqlParameter("@version", SqlDbType.BigInt) { Value = next.RowVersion });
        command.Parameters.Add(new SqlParameter("@expected", SqlDbType.BigInt) { Value = next.RowVersion - 1 });
        return command.ExecuteNonQuery() == 1;
    }

    // One INSERT (sql/0010-seed-bundle.sql). Only the connection open is retried, so a bundle that may have been kept is
    // never inserted twice; a second insert of one ID is a conflict.
    public void SeedBundleAdd(SeedBundle bundle)
    {
        using SqlConnection connection = Open(StoreCallContext.Current, RowStoreOperations.Write);
        using SqlCommand command = Command(connection, "INSERT INTO [host].[SeedBundle] (" + SeedBundleColumns + ") VALUES (@id, @set, @source, @version, @draft, @presets, @hash, @content, @staged);");
        command.Parameters.Add(IdParameter("@id", bundle.SeedBundleId));
        command.Parameters.Add(new SqlParameter("@set", SqlDbType.VarChar, ConfigurationKey.MaxLength) { Value = bundle.ConfigurationSetKey });
        command.Parameters.Add(new SqlParameter("@source", SqlDbType.VarChar, 16) { Value = bundle.Source });
        command.Parameters.Add(new SqlParameter("@version", SqlDbType.Int) { Value = bundle.VersionNumber.HasValue ? bundle.VersionNumber.Value : (object)DBNull.Value });
        command.Parameters.Add(new SqlParameter("@draft", SqlDbType.VarChar, RowStore.MaxIdLength) { Value = (object?)bundle.ConfigurationDraftId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@presets", SqlDbType.NVarChar, SeedBundle.MaxPresetKeysLength) { Value = bundle.PresetKeysText });
        command.Parameters.Add(new SqlParameter("@hash", SqlDbType.Char, CanonicalHash.HexLength) { Value = bundle.ContentHash });
        command.Parameters.Add(new SqlParameter("@content", SqlDbType.NVarChar, -1) { Value = bundle.ContentText });
        command.Parameters.Add(new SqlParameter("@staged", SqlDbType.DateTime2) { Value = bundle.StagedOnUtc });
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqlException e) when (e.Number == DuplicateKeyConstraint || e.Number == DuplicateKeyRow)
        {
            throw new StoreConflictException("Seed bundle " + bundle.SeedBundleId + " is kept already, and a kept bundle never changes.");
        }
    }

    public IReadOnlyList<SeedBundle> SeedBundleList(string configurationSetKey)
    {
        return Read(connection =>
        {
            using SqlCommand command = Command(connection, "SELECT " + SeedBundleColumns + " FROM [host].[SeedBundle] WHERE [ConfigurationSetKey] = @set ORDER BY [StagedOn], [SeedBundleId];");
            command.Parameters.Add(new SqlParameter("@set", SqlDbType.VarChar, ConfigurationKey.MaxLength) { Value = configurationSetKey });
            var bundles = new List<SeedBundle>();
            using SqlDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                bundles.Add(SeedBundle.FromStored(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)));
            }

            return (IReadOnlyList<SeedBundle>)bundles;
        });
    }

    public void EnsureSchema(EntityCatalog catalog)
    {
        int applied = Run(StoreRetryRule.Read, attempt =>
        {
            using SqlConnection connection = OpenOnce(null, RowStoreOperations.Read, attempt, plain: true);
            return SqlServerMigrations.AppliedVersion(connection);
        });
        if (applied < SqlServerMigrations.RequiredVersion)
        {
            throw new InvalidOperationException(
                "The Azure SQL schema is at version " + applied + " and this build needs version " + SqlServerMigrations.RequiredVersion
                + ". A deployment identity applies the migrations (the local server's migrate command); the app identity never runs DDL.");
        }
    }

    public bool CanConnect()
    {
        try
        {
            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            using SqlCommand command = Command(connection, "SELECT 1");
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
    }

    // The session context keys of document 22, section 11.1, read-only for the connection's life. Without a caller
    // context only a seed sets keys (as the deployment identity); every other connection sets none, and the row-level
    // security filter then hides every product row. A seed is always setup work, whoever runs it.
    internal static IReadOnlyList<KeyValuePair<string, object>> SessionValues(StoreCallContext? context, string engineOperation)
    {
        var values = new List<KeyValuePair<string, object>>();
        bool seed = string.Equals(engineOperation, RowStoreOperations.Seed, StringComparison.Ordinal);
        if (context == null && !seed)
        {
            return values;
        }

        void Add(string key, object? value)
        {
            if (value != null && !(value is string text && text.Length == 0))
            {
                values.Add(new KeyValuePair<string, object>(key, value));
            }
        }

        Add("PrincipalId", context?.PrincipalId ?? "seed");
        Add("Entry", seed ? EntryWire(null) : EntryWire(context?.Entry));
        Add("ActorKind", context?.ActorKindWire);
        Add("OnBehalfOfId", context?.OnBehalfOfId);
        Add("ClientApp", context?.ClientApp);
        Add("ClientAppVerified", context == null ? null : context.ClientAppVerified);
        Add("Roles", context == null || context.RoleKeys.Count == 0 ? null : string.Join(",", context.RoleKeys));
        Add("CorrelationId", context?.CorrelationId);
        Add("EngineOperation", engineOperation);
        Add("AnsweredApprovalId", seed ? null : context?.AnsweredApprovalId);
        return values;
    }

    internal static string EntryWire(CallerEntry? entry)
    {
        switch (entry)
        {
            case CallerEntry.Person:
                return "person";
            case CallerEntry.AiClient:
                return "ai-client";
            case CallerEntry.Workload:
                return "workload";
            case CallerEntry.Engine:
                return "engine";
            default:
                return "setup";
        }
    }

    private static SqlParameter IdParameter(string name, string id)
    {
        return new SqlParameter(name, SqlDbType.VarChar, RowStore.MaxIdLength) { Value = id };
    }

    private static SqlParameter EntityParameter(string entityKey)
    {
        return new SqlParameter("@entity", SqlDbType.VarChar, MaxEntityKeyLength) { Value = entityKey };
    }

    private static SqlParameter KeyParameter(string name, string? key)
    {
        return new SqlParameter(name, SqlDbType.NVarChar, RowStore.MaxKeyLength) { Value = (object?)key ?? DBNull.Value };
    }

    private static SqlParameter PromotedParameter(PromotedColumn column, object? value)
    {
        string name = "@" + column.SqlName;
        switch (column.Kind)
        {
            case PromotedKind.Flag:
                return new SqlParameter(name, SqlDbType.Bit) { Value = value ?? DBNull.Value };
            case PromotedKind.Number:
                return new SqlParameter(name, SqlDbType.Int) { Value = value ?? DBNull.Value };
            default:
                return new SqlParameter(name, SqlDbType.NVarChar, column.MaxLength) { Value = value ?? DBNull.Value };
        }
    }

    private static List<ApprovalOutboxItem> ReadOutbox(SqlCommand command)
    {
        var items = new List<ApprovalOutboxItem>();
        using SqlDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new ApprovalOutboxItem(
                reader.GetString(0),
                reader.GetString(1),
                DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Utc),
                reader.GetInt64(10)));
        }

        return items;
    }

    private static List<NoticeOutboxItem> ReadNotices(SqlCommand command)
    {
        var items = new List<NoticeOutboxItem>();
        using SqlDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new NoticeOutboxItem(
                reader.GetString(0),
                DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Utc),
                reader.GetInt64(10)));
        }

        return items;
    }

    private static List<StoredRowData> Read(SqlCommand command, string entityKey)
    {
        var rows = new List<StoredRowData>();
        using SqlDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            string id = reader.GetString(0);
            string? key = reader.IsDBNull(1) ? null : reader.GetString(1);
            rows.Add(new StoredRowData(new StoredRow(entityKey, id, key, RowJson.Parse(reader.GetString(2))), reader.GetInt64(3)));
        }

        return rows;
    }

    // The INSERT, UPDATE or DELETE of a change, cached per entity.
    private string Statement(RowChange change)
    {
        EntityInfo e = change.Entity;
        return _statements.GetOrAdd(change.Kind + " " + e.Key, _ =>
        {
            string promotedNames = string.Concat(e.Promoted.Select(p => ", [" + p.SqlName + "]"));
            string promotedValues = string.Concat(e.Promoted.Select(p => ", @" + p.SqlName));
            string promotedSets = string.Concat(e.Promoted.Select(p => ", [" + p.SqlName + "] = @" + p.SqlName));
            switch (change.Kind)
            {
                case RowChangeKind.Insert:
                    return "INSERT INTO " + e.QualifiedTable + " ([Id], [Key], [Columns], [Version]" + promotedNames + ") VALUES (@id, @key, @columns, 1" + promotedValues + ");";
                case RowChangeKind.Update:
                    return "UPDATE " + e.QualifiedTable + " SET [Key] = @key, [Columns] = @columns, [Version] = [Version] + 1, [ModifiedOn] = SYSUTCDATETIME()" + promotedSets
                        + " WHERE [Id] = @id AND [Version] = @version;";
                default:
                    return "DELETE FROM " + e.QualifiedTable + " WHERE [Id] = @id AND [Version] = @version;";
            }
        });
    }

    private SqlCommand Command(SqlConnection connection, string sql)
    {
        SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        return command;
    }

    // One attempt of a call: whether its connection's Open() had returned, and whether its transaction had been told to
    // commit, when it failed.
    private sealed class Attempt
    {
        public bool Opened { get; set; }

        public bool Committing { get; set; }
    }

    // Runs one call under the rule its call site names (SqlTransientRetry.ShouldRetry). Each attempt opens its own
    // connection. Before the first retry of a broken connection the pool is cleared, once per call.
    private T Run<T>(StoreRetryRule rule, Func<Attempt, T> call)
    {
        var current = new Attempt();
        bool cleared = false;
        return _retry.RunWhen(
            () =>
            {
                current = new Attempt();
                return call(current);
            },
            e => SqlTransientRetry.ShouldRetry(rule, _classify(e), current.Opened, current.Committing),
            e =>
            {
                if (!cleared && _classify(e) == SqlFailureKind.BrokenConnection)
                {
                    cleared = true;
                    _clearPool();
                }
            });
    }

    // A read under the read rule, on a connection with the caller's session context.
    private T Read<T>(Func<SqlConnection, T> read)
    {
        return Run(StoreRetryRule.Read, attempt =>
        {
            using SqlConnection connection = OpenOnce(StoreCallContext.Current, RowStoreOperations.Read, attempt);
            return read(connection);
        });
    }

    // A connection with its session context for a statement that commits on its own: only this open is retried, on a
    // transient failure only (the open-only rule).
    private SqlConnection Open(StoreCallContext? context, string engineOperation)
    {
        return Run(StoreRetryRule.OpenOnly, attempt => OpenOnce(context, engineOperation, attempt));
    }

    // Clears the connection pool of this store's connection string, the pool the broken connection came from: after a
    // failover every pooled connection is dead, and each would otherwise spend an attempt. The broken connection itself
    // is disposed by then, so a new, unopened one names the pool.
    private void ClearPool()
    {
        using var named = new SqlConnection(_connectionString);
        SqlConnection.ClearPool(named);
    }

    // plain: no seam after the open and no session context (the schema check's version read).
    private SqlConnection OpenOnce(StoreCallContext? context, string engineOperation, Attempt attempt, bool plain = false)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            if (_open != null)
            {
                _open(connection);
            }
            else
            {
                connection.Open();
            }

            attempt.Opened = true;
            if (plain)
            {
                return connection;
            }

            _afterOpen?.Invoke(connection);
            if (_setSessionContext)
            {
                IReadOnlyList<KeyValuePair<string, object>> values = SessionValues(context, engineOperation);
                if (values.Count > 0)
                {
                    var sql = new StringBuilder();
                    using SqlCommand command = Command(connection, string.Empty);
                    for (int i = 0; i < values.Count; i++)
                    {
                        string name = "@v" + i.ToString(CultureInfo.InvariantCulture);
                        sql.Append("EXEC sys.sp_set_session_context @key = N'").Append(values[i].Key).Append("', @value = ").Append(name).Append(", @read_only = 1;\n");
                        command.Parameters.Add(values[i].Value is bool flag
                            ? new SqlParameter(name, SqlDbType.Bit) { Value = flag }
                            : new SqlParameter(name, SqlDbType.NVarChar, 4000) { Value = values[i].Value });
                    }

                    command.CommandText = sql.ToString();
                    command.ExecuteNonQuery();
                }
            }

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

// The retry tests' seams on SqlServerRowDatabase (wave 7). The product passes none. SqlException has no public
// constructor, so Classify lets a test mark any exception as transient, broken or neither; Open stands in for
// SqlConnection.Open(), so a test runs a call site past the open with no database (the connection stays closed, and
// the call's first statement fails); ClearPool counts the pool clears; BeforeCommit runs after the transaction was told
// to commit and before Commit(), so a test on a live database can break the commit.
internal sealed class SqlStoreSeams
{
    public Func<Exception, SqlFailureKind>? Classify { get; init; }

    public Action<SqlConnection>? Open { get; init; }

    public Action? ClearPool { get; init; }

    public Action<SqlConnection>? BeforeCommit { get; init; }
}
