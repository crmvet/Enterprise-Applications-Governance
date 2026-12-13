using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Callers;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The Azure SQL scripts: the checked-in files equal their generator, the runner reads them in order and splits them as
// sqlcmd does, every entity has its table and history type, row-level security covers every table, and the app's role
// cannot delete what the model never deletes. No database is needed; the live test is in the Azure SQL conformance class.
public sealed class SqlScriptTests
{
    // PRODUCT_WRITE_SQL=1 writes the generated scripts into sql/ instead of failing on a difference.
    [Fact]
    public void TheGeneratedScriptsEqualTheCheckedInFiles()
    {
        bool write = Environment.GetEnvironmentVariable("PRODUCT_WRITE_SQL") == "1";
        foreach (KeyValuePair<string, string> script in SqlServerSchemaScript.GenerateAll(EntityCatalog.Embedded))
        {
            string path = Path.Combine(Paths.Sql, script.Key);
            if (write)
            {
                File.WriteAllText(path, script.Value, new UTF8Encoding(false));
            }

            Assert.True(File.Exists(path), script.Key + " is missing: run the store tests with PRODUCT_WRITE_SQL=1.");
            Assert.True(script.Value == Normalize(File.ReadAllText(path)), script.Key + " differs from its generator: run the store tests with PRODUCT_WRITE_SQL=1 and review the change.");
        }
    }

    [Fact]
    public void TheRunnerReadsEveryFileInTheSqlFolderInOrder()
    {
        string[] files = Directory.GetFiles(Paths.Sql, "*.sql").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray()!;
        Assert.Equal(files, SqlServerMigrations.All.Select(m => m.Name));
        // Wave 8 (W8-01-5): 0012 creates O28 State Snapshot's table, so the host requires schema version 12.
        // Wave 9 (W9-04-11): 0013 creates O29 Fix Request's table, so the host requires schema version 13.
        // Wave 10 (W10-06): 0014 holds one open Fix Request per item, so the host requires schema version 14.
        // Wave 10 (W10-03): 0015 creates the notice outbox, so the host requires schema version 15.
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 }, SqlServerMigrations.All.Select(m => m.Version));
        Assert.Equal(15, SqlServerMigrations.RequiredVersion);
        foreach (SqlMigration migration in SqlServerMigrations.All)
        {
            Assert.Equal(Normalize(File.ReadAllText(Path.Combine(Paths.Sql, migration.Name))), Normalize(migration.Text));
        }
    }

    [Fact]
    public void BatchesSplitOnLinesThatHoldOnlyGo()
    {
        IReadOnlyList<string> batches = SqlServerMigrations.SplitBatches("SELECT 1;\r\nGO\nSELECT 2;\n  go -- next\n-- only a comment\n\nGO\nGOTO done;\nSELECT 3; -- GO\n");
        Assert.Equal(new[] { "SELECT 1;\n", "SELECT 2;\n", "GOTO done;\nSELECT 3; -- GO\n" }, batches);
        Assert.Empty(SqlServerMigrations.SplitBatches("-- nothing\nGO\n\nGO\n"));
    }

    [Fact]
    public void EveryScriptSplitsAndNamesOnlyTheAppIdentityVariable()
    {
        foreach (SqlMigration migration in SqlServerMigrations.All)
        {
            Assert.NotEmpty(SqlServerMigrations.SplitBatches(migration.Text));
            Assert.All(SqlServerMigrations.VariablesOf(migration.Text), v => Assert.Equal("AppIdentityName", v));
        }

        Assert.Equal(new[] { "AppIdentityName" }, SqlServerMigrations.VariablesOf(SqlServerMigrations.All.Single(m => m.Version == 3).Text));
        string substituted = SqlServerMigrations.Substitute(SqlServerMigrations.All.Single(m => m.Version == 3).Text, new Dictionary<string, string> { { "appidentityname", "id-product-api" } });
        Assert.Contains("CREATE USER [id-product-api] FROM EXTERNAL PROVIDER", substituted);
        Assert.DoesNotContain("$(", substituted);
    }

    [Theory]
    [InlineData("name]; DROP TABLE x; --")]
    [InlineData("o'brien")]
    [InlineData("tab\there")]
    public void AVariableThatCouldCloseABracketOrAStringIsRefused(string value)
    {
        Assert.Throws<ArgumentException>(() => SqlServerMigrations.Substitute("[$(AppIdentityName)]", new Dictionary<string, string> { { "AppIdentityName", value } }));
    }

    [Fact]
    public void AMissingVariableIsRefused()
    {
        Assert.Throws<ArgumentException>(() => SqlServerMigrations.Substitute("[$(AppIdentityName)]", new Dictionary<string, string>()));
        Assert.Equal("[]", SqlServerMigrations.Substitute("[$(AppIdentityName)]", new Dictionary<string, string> { { "AppIdentityName", string.Empty } }));
    }

    // 0001 creates the tables of the first release and 0008 those of the data taxonomy, so every entity has its table in
    // exactly one of them.
    [Fact]
    public void EveryEntityHasItsTableHistoryTypeAndIndexes()
    {
        string first = SqlServerSchemaScript.GenerateTables(EntityCatalog.Embedded);
        string taxonomy = SqlServerSchemaScript.GenerateDataTaxonomy(EntityCatalog.Embedded);
        // Wave 8 (W8-01-5): 0012 creates O28 State Snapshot's table, so the tables come from three scripts.
        string snapshot = SqlServerSchemaScript.GenerateStateSnapshot(EntityCatalog.Embedded);
        // Wave 9 (W9-04-11): 0013 creates O29 Fix Request's table.
        string fixes = SqlServerSchemaScript.GenerateFixRequest(EntityCatalog.Embedded);
        string tables = first + taxonomy + snapshot + fixes;
        Assert.Equal(EntityCatalog.Embedded.Entities.Count, Count(tables, "    CREATE TABLE "));
        Assert.Equal(69, Count(first, "    CREATE TABLE "));
        Assert.Equal(new[] { "C47", "C48", "C49", "C50", "O25", "O26", "O27" }, SqlServerSchemaScript.TablesOf(EntityCatalog.Embedded, 8).Select(e => e.ModelId));
        Assert.Equal(new[] { "O28" }, SqlServerSchemaScript.TablesOf(EntityCatalog.Embedded, 12).Select(e => e.ModelId));
        Assert.Equal(new[] { "O29" }, SqlServerSchemaScript.TablesOf(EntityCatalog.Embedded, 13).Select(e => e.ModelId));
        foreach (EntityInfo e in EntityCatalog.Embedded.Entities)
        {
            Assert.Equal(SqlServerSchemaScript.TableMigration(e) == 1, first.Contains("    CREATE TABLE " + e.QualifiedTable + "\n", StringComparison.Ordinal));
            Assert.Equal(SqlServerSchemaScript.TableMigration(e) == 8, taxonomy.Contains("    CREATE TABLE " + e.QualifiedTable + "\n", StringComparison.Ordinal));
            Assert.Equal(SqlServerSchemaScript.TableMigration(e) == 12, snapshot.Contains("    CREATE TABLE " + e.QualifiedTable + "\n", StringComparison.Ordinal));
            Assert.Equal(SqlServerSchemaScript.TableMigration(e) == 13, fixes.Contains("    CREATE TABLE " + e.QualifiedTable + "\n", StringComparison.Ordinal));
        }
        foreach (EntityInfo e in EntityCatalog.Embedded.Entities)
        {
            int start = tables.IndexOf("    CREATE TABLE " + e.QualifiedTable + "\n", StringComparison.Ordinal);
            Assert.True(start > 0, e.QualifiedTable);
            int end = tables.IndexOf("END;", start, StringComparison.Ordinal);
            string create = tables.Substring(start, end - start);
            switch (e.Storage)
            {
                case EntityStorage.Temporal:
                    Assert.Contains("WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = " + e.QualifiedHistoryTable + "));", create);
                    Assert.Contains("PERIOD FOR SYSTEM_TIME", create);
                    break;
                case EntityStorage.UpdatableLedger:
                    Assert.Contains("WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = " + e.QualifiedHistoryTable + "), LEDGER = ON);", create);
                    Assert.DoesNotContain("PERIOD FOR SYSTEM_TIME", create);
                    break;
                default:
                    Assert.Contains("WITH (LEDGER = ON (APPEND_ONLY = ON));", create);
                    break;
            }

            // The columns of the table's own migration are in its CREATE TABLE; a later column is added by its migration.
            foreach (PromotedColumn column in e.Promoted)
            {
                Assert.Equal(column.Migration <= SqlServerSchemaScript.TableMigration(e), create.Contains("[" + column.SqlName + "] " + column.SqlType + " NULL", StringComparison.Ordinal));
            }

            Assert.Contains("CREATE INDEX [IX_" + e.Table + "_Key] ON " + e.QualifiedTable + " ([Key]);", tables);
        }

        Assert.Contains("CREATE UNIQUE INDEX [UX_AuditEntry_RequestKey] ON [audit].[AuditEntry] ([RequestKey]) WHERE [RequestKey] IS NOT NULL;", tables);
        Assert.Contains("CREATE UNIQUE INDEX [UX_DeploymentRecord_IdempotencyKey] ON [ops].[DeploymentRecord] ([IdempotencyKey]) WHERE [IdempotencyKey] IS NOT NULL;", tables);
        Assert.Contains("CREATE UNIQUE INDEX [UX_ConfigurationSetVersion_Version] ON [config].[ConfigurationSetVersion] ([ConfigurationSetKey], [VersionNumber]) WHERE [ConfigurationSetKey] IS NOT NULL AND [VersionNumber] IS NOT NULL;", tables);
        Assert.Contains("CREATE INDEX [IX_PrincipalReference_EntraObjectId] ON [ops].[PrincipalReference] ([EntraObjectId]);", tables);
    }

    // 0002 holds the policy over the tables of 0001, and 0008 the same policy over every table, its own included. The last
    // migration that writes the policy covers every table of the catalog.
    [Fact]
    public void RowLevelSecurityCoversEveryTableAndEveryTemporalHistoryTable()
    {
        string first = SqlServerSchemaScript.GenerateSecurity(EntityCatalog.Embedded);
        foreach (EntityInfo e in EntityCatalog.Embedded.Entities)
        {
            string filter = "ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON " + e.QualifiedTable;
            Assert.Equal(SqlServerSchemaScript.TableMigration(e) == 1, first.Contains(filter + ",\n", StringComparison.Ordinal) || first.Contains(filter + "\n", StringComparison.Ordinal));
        }

        // Wave 10 (W10-06): the newest script, 0014, holds the policy over every table. 0008 holds it over the tables that
        // exist once it has run, never a table a later migration creates.
        string taxonomy = SqlServerSchemaScript.GenerateDataTaxonomy(EntityCatalog.Embedded);
        string security = SqlServerSchemaScript.GenerateFixRequestOpenItem(EntityCatalog.Embedded);
        foreach (EntityInfo e in EntityCatalog.Embedded.Entities)
        {
            string filter = "ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON " + e.QualifiedTable;
            Assert.True(security.Contains(filter + ",\n", StringComparison.Ordinal) || security.Contains(filter + "\n", StringComparison.Ordinal), filter);
            Assert.Equal(SqlServerSchemaScript.TableMigration(e) <= 8, taxonomy.Contains(filter + ",\n", StringComparison.Ordinal) || taxonomy.Contains(filter + "\n", StringComparison.Ordinal));
            if (e.Storage == EntityStorage.Temporal)
            {
                Assert.Contains("ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON " + e.QualifiedHistoryTable, security);
            }
            else if (e.QualifiedHistoryTable != null)
            {
                Assert.DoesNotContain("ON " + e.QualifiedHistoryTable, security);
            }

            bool configWriter = e.IsConfiguration && e.Key != "configuration-draft";
            Assert.Equal(configWriter, security.Contains("[fn_ConfigWriter]([Id]) ON " + e.QualifiedTable + " AFTER INSERT", StringComparison.Ordinal));
        }

        Assert.Contains("[fn_ApprovalOutcomeWriter]([OutcomeMeaning], [Id], [PerformedByActorKind], [PerformedByPrincipalId], [Columns]) ON [ops].[ApprovalRecord] AFTER UPDATE", security);
        Assert.Contains("[fn_ApprovalOutcomeWriter]([OutcomeMeaning], [Id], [PerformedByActorKind], [PerformedByPrincipalId], [Columns]) ON [ops].[ApprovalRecord] AFTER INSERT", security);
        Assert.Contains("[fn_ApprovalPending]([OutcomeMeaning], [Columns]) ON [ops].[ApprovalRecord] BEFORE UPDATE", security);
        Assert.Contains("[fn_DecisionOpen]([StatusMeaning], [SupersededById]) ON [ops].[Decision] BEFORE UPDATE", security);
        Assert.Contains("[fn_AssessmentOpen]([TierDecisionId]) ON [ops].[TierAssessment] BEFORE UPDATE", security);
        Assert.Contains("[fn_GapRunOpen]([FinishedOn]) ON [ops].[GapCheckRun] BEFORE UPDATE", security);
        Assert.Contains("[fn_DraftOpen]([DraftStatus]) ON [config].[ConfigurationDraft] BEFORE UPDATE", security);
        Assert.DoesNotContain("[ConfigurationSetVersion] AFTER UPDATE", security);
    }

    // Azure SQL refuses a second enabled security policy on a table that one already references (error 33264), which the
    // first deployment to a real database hit. So 0002 creates exactly one policy, and it drops the two older names.
    [Fact]
    public void RowLevelSecurityIsOnePolicy()
    {
        string security = SqlServerSchemaScript.GenerateSecurity(EntityCatalog.Embedded);
        Assert.Equal(1, Count(security, "CREATE SECURITY POLICY "));
        Assert.Contains("CREATE SECURITY POLICY [security].[" + SqlServerSchemaScript.PolicyName + "]", security);
        foreach (string old in new[] { "ProductReadPolicy", "ProductWritePolicy", SqlServerSchemaScript.PolicyName })
        {
            Assert.Contains("IF OBJECT_ID(N'[security].[" + old + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + old + "];", security);
        }

        // 0008 drops the one policy before it creates it again, and creates no second one.
        string taxonomy = SqlServerSchemaScript.GenerateDataTaxonomy(EntityCatalog.Embedded);
        Assert.Equal(1, Count(taxonomy, "CREATE SECURITY POLICY "));
        int drop = taxonomy.IndexOf("IF OBJECT_ID(N'[security].[" + SqlServerSchemaScript.PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + SqlServerSchemaScript.PolicyName + "];", StringComparison.Ordinal);
        Assert.True(drop > 0 && drop < taxonomy.IndexOf("CREATE SECURITY POLICY ", StringComparison.Ordinal));
        Assert.DoesNotContain("CREATE OR ALTER FUNCTION", taxonomy);
    }

    // The meanings the predicates name come from the engine's contract lists, so a renamed meaning changes the script.
    [Fact]
    public void ThePredicatesNameTheEnginesFinalMeaningsAndTheApprovalRunner()
    {
        string security = SqlServerSchemaScript.GenerateSecurity(EntityCatalog.Embedded);
        Assert.Contains("@StatusMeaning NOT IN (N'accepted', N'rejected', N'superseded', N'withdrawn')", security);
        Assert.Contains("@OutcomeMeaning NOT IN (N'approved', N'rejected', N'recommendation-only')", security);
        Assert.Contains("CAST(SESSION_CONTEXT(N'ActorKind') AS nvarchar(64)) = N'approval-runner'", security);

        // D-38: a person's own answer request may write the answer on the one record it names, and the engine's recompute
        // may rewrite what counts on records already answered; nothing else in that request writes an answer.
        string personAnswer = "(CAST(SESSION_CONTEXT(N'ActorKind') AS nvarchar(64)) = N'person' AND CAST(SESSION_CONTEXT(N'Entry') AS nvarchar(16)) = N'person' AND CAST(SESSION_CONTEXT(N'AnsweredApprovalId') AS varchar(36)) IS NOT NULL)";
        string sameDecision = "EXISTS (SELECT 1 FROM [ops].[ApprovalRecord] AS [answered] WHERE [answered].[Id] = CAST(SESSION_CONTEXT(N'AnsweredApprovalId') AS varchar(36)) AND JSON_VALUE([answered].[Columns], N'$.decision') = JSON_VALUE(@Columns, N'$.decision'))";
        string byCaller = "LOWER(@PerformedByPrincipalId) = LOWER(CAST(SESSION_CONTEXT(N'PrincipalId') AS nvarchar(64)))";
        Assert.Contains("OR (" + personAnswer + " AND " + sameDecision + ")\n", security);
        Assert.Contains("OR (" + personAnswer + " AND (@Id = CAST(SESSION_CONTEXT(N'AnsweredApprovalId') AS varchar(36)) OR @PerformedByActorKind = N'engine') AND " + byCaller + " AND " + sameDecision + ")", security);
        Assert.Contains("@DraftStatus IN (N'draft', N'submitted')", security);
        Assert.Contains("CAST(SESSION_CONTEXT(N'EngineOperation') AS nvarchar(32)) = N'activation'", security);
        Assert.Contains("DATABASE_PRINCIPAL_ID() = 1", security);
    }

    // Security review: AnsweredApprovalId is the caller's own argument, read before the engine checks it, and Performed By
    // Actor Kind is copied from the row the writer sends. So in a person's answer request no predicate may open a record
    // on the strength of those alone: every person branch is tied to the answered record's decision, and a final outcome
    // must also carry the caller's own principal.
    [Fact]
    public void APersonsAnswerRequestReachesOnlyTheAnsweredRecordsDecision()
    {
        string security = SqlServerSchemaScript.GenerateSecurity(EntityCatalog.Embedded);
        string personAnswer = "(CAST(SESSION_CONTEXT(N'ActorKind') AS nvarchar(64)) = N'person' AND CAST(SESSION_CONTEXT(N'Entry') AS nvarchar(16)) = N'person' AND CAST(SESSION_CONTEXT(N'AnsweredApprovalId') AS varchar(36)) IS NOT NULL)";

        // No branch is the person's answer request on its own, in either function.
        Assert.DoesNotContain("OR " + personAnswer + "\n", security);
        Assert.DoesNotContain("OR " + personAnswer + ";", security);

        string pendingFn = Between(security, "CREATE OR ALTER FUNCTION [security].[fn_ApprovalPending]", "GO");
        string writerFn = Between(security, "CREATE OR ALTER FUNCTION [security].[fn_ApprovalOutcomeWriter]", "GO");
        foreach (string fn in new[] { pendingFn, writerFn })
        {
            Assert.Contains("FROM [ops].[ApprovalRecord] AS [answered] WHERE [answered].[Id] = CAST(SESSION_CONTEXT(N'AnsweredApprovalId') AS varchar(36))", fn);
            Assert.Contains("JSON_VALUE([answered].[Columns], N'$.decision') = JSON_VALUE(@Columns, N'$.decision')", fn);
        }

        Assert.Contains("LOWER(@PerformedByPrincipalId) = LOWER(CAST(SESSION_CONTEXT(N'PrincipalId') AS nvarchar(64)))", writerFn);
        Assert.Equal(1, Count(writerFn, "@PerformedByActorKind = N'engine'"));
    }

    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        int to = text.IndexOf("\n" + end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return text.Substring(from, to - from);
    }

    [Fact]
    public void TheAppRoleCannotDeleteWhatTheModelNeverDeletesNorReadHistory()
    {
        string user = SqlServerSchemaScript.GenerateAppUser(EntityCatalog.Embedded);
        foreach (string table in new[] { "[ops].[PrincipalReference]", "[ops].[Decision]", "[ops].[ApprovalRecord]", "[ops].[DeploymentRecord]", "[ops].[EvidenceLink]" })
        {
            Assert.Contains("DENY DELETE ON " + table + " TO [product_app];", user);
        }

        Assert.Equal(5, Count(user, "DENY DELETE ON "));
        Assert.Contains("GRANT SELECT, INSERT, UPDATE ON SCHEMA::[config] TO [product_app];", user);
        Assert.Contains("GRANT SELECT, INSERT ON SCHEMA::[audit] TO [product_app];", user);
        Assert.Contains("history_table_id", user);
        Assert.Contains("ledger_view_id", user);
        Assert.DoesNotContain("DENY CONTROL", user);
        Assert.DoesNotContain("password", user, StringComparison.OrdinalIgnoreCase);
    }

    // 0005: the approval outbox is a host table the app reads, inserts and updates but never deletes from, with the states
    // the store writes and the columns it reads, and every statement checks before it acts.
    [Fact]
    public void TheApprovalOutboxScriptMatchesTheStoreAndGrantsNoDelete()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 5);
        string script = Normalize(migration.Text);
        Assert.Equal("0005-approval-outbox.sql", migration.Name);
        Assert.Contains("IF OBJECT_ID(N'[host].[ApprovalOutbox]', N'U') IS NULL", script);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_ApprovalOutbox_State'", script);
        Assert.Contains("CHECK ([State] IN (" + string.Join(", ", ApprovalOutboxStates.All.Select(s => "'" + s + "'")) + "))", script);
        foreach (string column in new[] { "ApprovalRecordId", "DecisionId", "EnqueuedOn", "State", "ClaimId", "ClaimedUntil", "Attempts", "CardRef", "RunnerRunUrl", "UpdatedOn", "RowVersion" })
        {
            Assert.Contains("[" + column + "] ", script);
        }

        Assert.Contains("GRANT SELECT, INSERT, UPDATE ON [host].[ApprovalOutbox] TO [product_app];", script);
        Assert.Contains("DENY DELETE ON [host].[ApprovalOutbox] TO [product_app];", script);
        Assert.DoesNotContain("GRANT DELETE", script, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
        Assert.Equal(3, SqlServerMigrations.SplitBatches(script).Count);
    }

    // 0015 (wave 10, W10-03): the notice outbox is a host table beside the approval outbox, with the same grants: the app
    // reads, inserts and updates it but never deletes from it, and it has no row-level security (IDs, states and times
    // only). Its states and skip reasons are the store's, it holds the columns the store reads, it runs in batches, not
    // in one transaction, and every statement checks before it acts. It touches no engine table and no security policy.
    [Fact]
    public void TheNoticeOutboxScriptMatchesTheStoreAndGrantsNoDelete()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 15);
        string script = Normalize(migration.Text);
        Assert.Equal("0015-notice-outbox.sql", migration.Name);
        Assert.Contains("IF OBJECT_ID(N'[host].[NoticeOutbox]', N'U') IS NULL", script);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_NoticeOutbox_State'", script);
        Assert.Contains("CHECK ([State] IN (" + string.Join(", ", NoticeOutboxStates.All.Select(s => "'" + s + "'")) + "))", script);
        Assert.Contains("CHECK ([SkipReason] IS NULL OR [SkipReason] IN (" + string.Join(", ", NoticeSkipReasons.All.Select(s => "'" + s + "'")) + "))", script);
        foreach (string column in new[] { "AuditEntryId", "EnqueuedOn", "State", "ClaimId", "ClaimedUntil", "Attempts", "MessageRef", "RunnerRunUrl", "SkipReason", "UpdatedOn", "RowVersion" })
        {
            Assert.Contains("[" + column + "] ", script);
        }

        Assert.Contains("[AuditEntryId] varchar(36) COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT [PK_NoticeOutbox] PRIMARY KEY", script);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE ON [host].[NoticeOutbox] TO [product_app];", script);
        Assert.Contains("DENY DELETE ON [host].[NoticeOutbox] TO [product_app];", script);
        Assert.DoesNotContain("GRANT DELETE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECURITY POLICY", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("[ops].", script, StringComparison.Ordinal);
        Assert.DoesNotContain("[audit].", script, StringComparison.Ordinal);
        Assert.False(SqlServerMigrations.RunsInOneTransaction(migration));
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
        Assert.Equal(3, SqlServerMigrations.SplitBatches(script).Count);

        // The same grants as the approval outbox (0005), word for word but the table's name.
        string approval = Normalize(SqlServerMigrations.All.Single(m => m.Version == 5).Text);
        foreach (string grant in new[] { "GRANT SELECT, INSERT, UPDATE ON [host].[{0}] TO [product_app];", "DENY DELETE ON [host].[{0}] TO [product_app];" })
        {
            Assert.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, grant, "ApprovalOutbox"), approval);
            Assert.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, grant, "NoticeOutbox"), script);
        }
    }

    // 0007: the record number counters are a host table the app reads, inserts and updates but never deletes from, keyed
    // by the entity key the store writes, and every statement checks before it acts.
    [Fact]
    public void TheRecordNumberScriptMatchesTheStoreAndGrantsNoDelete()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 7);
        string script = Normalize(migration.Text);
        Assert.Equal("0007-record-numbers.sql", migration.Name);
        IReadOnlyList<string> batches = SqlServerMigrations.SplitBatches(script);
        Assert.Equal(2, batches.Count);
        Assert.Contains("IF OBJECT_ID(N'[host].[RecordNumber]', N'U') IS NULL\n    CREATE TABLE [host].[RecordNumber]", batches[0]);
        Assert.Contains("[Entity] varchar(" + SqlServerRowDatabase.MaxEntityKeyLength + ") COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT [PK_RecordNumber] PRIMARY KEY", batches[0]);
        Assert.Contains("[LastNumber] bigint NOT NULL", batches[0]);
        Assert.Contains("GRANT SELECT, INSERT, UPDATE ON [host].[RecordNumber] TO [product_app];", batches[1]);
        Assert.Contains("DENY DELETE ON [host].[RecordNumber] TO [product_app];", batches[1]);
        Assert.DoesNotContain("GRANT DELETE", script, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
    }

    // 0006: the store keys are a host table the app reads, inserts and deletes from but never updates, keyed by entity, key
    // name and value hash as the store writes them, and the script stops before it changes a database that already holds
    // engine rows, whose keys it could not build.
    [Fact]
    public void TheStoreKeyScriptMatchesTheStoreAndRefusesAPopulatedDatabase()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 6);
        string script = Normalize(migration.Text);
        Assert.Equal("0006-store-keys.sql", migration.Name);
        IReadOnlyList<string> batches = SqlServerMigrations.SplitBatches(script);
        Assert.Equal(4, batches.Count);

        // The guard comes first, checks before it acts, and reads the row counts of the engine's schemas only.
        Assert.StartsWith("IF OBJECT_ID(N'[host].[StoreKey]', N'U') IS NULL\n    AND EXISTS (", batches[0].Substring(batches[0].IndexOf("IF OBJECT_ID", StringComparison.Ordinal)));
        Assert.Contains("SCHEMA_NAME(t.[schema_id]) IN (N'config', N'ops', N'audit') AND p.[index_id] IN (0, 1) AND p.[rows] > 0", batches[0]);
        Assert.Contains("THROW 50006, N'Migration 0006 adds the store keys and needs empty engine tables", batches[0]);

        Assert.Contains("IF OBJECT_ID(N'[host].[StoreKey]', N'U') IS NULL\n    CREATE TABLE [host].[StoreKey]", batches[1]);
        Assert.Contains("[Entity] varchar(" + SqlServerRowDatabase.MaxEntityKeyLength + ") COLLATE Latin1_General_BIN2 NOT NULL", batches[1]);
        Assert.Contains("[KeyName] varchar(" + StoreKey.MaxNameLength + ") COLLATE Latin1_General_BIN2 NOT NULL", batches[1]);
        Assert.Contains("[ValueHash] binary(32) NOT NULL", batches[1]);
        Assert.Contains("[RowId] varchar(" + RowStore.MaxIdLength + ") COLLATE Latin1_General_BIN2 NOT NULL", batches[1]);
        Assert.Contains("CONSTRAINT [PK_StoreKey] PRIMARY KEY ([Entity], [KeyName], [ValueHash])", batches[1]);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_StoreKey_Row'", batches[2]);
        Assert.Contains("CREATE INDEX [IX_StoreKey_Row] ON [host].[StoreKey] ([Entity], [RowId]) INCLUDE ([KeyName]);", batches[2]);
        Assert.Contains("GRANT SELECT, INSERT, DELETE ON [host].[StoreKey] TO [product_app];", batches[3]);
        Assert.Contains("DENY UPDATE ON [host].[StoreKey] TO [product_app];", batches[3]);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));

        // Every entity key and key name fits the table.
        foreach (EntityInfo entity in EntityCatalog.Embedded.Entities)
        {
            Assert.True(entity.Key.Length <= SqlServerRowDatabase.MaxEntityKeyLength, entity.Key);
            Assert.All(entity.StoreKeys, k => Assert.True(k.Name.Length <= StoreKey.MaxNameLength, k.ToString()));
        }
    }

    // 0009: the data location key counts the locations in service (wave 4b, fix round 2). The script removes only the key
    // rows of archived locations, under the key's own entity and name, and changes no engine row.
    [Fact]
    public void TheLocationKeyScriptRemovesOnlyTheKeysOfArchivedLocations()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 9);
        string script = Normalize(migration.Text);
        Assert.Equal("0009-location-key-in-service.sql", migration.Name);
        IReadOnlyList<string> batches = SqlServerMigrations.SplitBatches(script);
        Assert.Single(batches);
        StoreKey key = EntityCatalog.Embedded.Get("data-location").StoreKeys.Single();
        Assert.Equal(StoreKeyScope.InServiceRows, key.Scope);
        Assert.Contains("DELETE [k]\nFROM [host].[StoreKey] AS [k]\nJOIN [ops].[DataLocation] AS [r] ON [r].[Id] = [k].[RowId]", batches[0]);
        Assert.Contains("WHERE [k].[Entity] = '" + key.EntityKey + "'", batches[0]);
        Assert.Contains("AND [k].[KeyName] = '" + key.Name + "'", batches[0]);
        Assert.Contains("AND JSON_VALUE([r].[Columns], N'$.statusMeaning') = N'archived';", batches[0]);
        Assert.DoesNotContain("UPDATE", script, StringComparison.Ordinal);
        Assert.DoesNotContain("[ops].[DataLocation] SET", script, StringComparison.Ordinal);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
    }

    // 0010: the seed bundles are a host table the app reads and inserts but never updates or deletes, with the sources,
    // the columns and the lengths the stores write, the check that a bundle names either its version or its upgrade draft,
    // and every statement checking before it acts. The script changes no engine table and no security policy.
    [Fact]
    public void TheSeedBundleScriptMatchesTheStoresAndKeepsEveryBundleOnce()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 10);
        string script = Normalize(migration.Text);
        Assert.Equal("0010-seed-bundle.sql", migration.Name);
        IReadOnlyList<string> batches = SqlServerMigrations.SplitBatches(script);
        Assert.Equal(3, batches.Count);
        Assert.Contains("IF OBJECT_ID(N'[host].[SeedBundle]', N'U') IS NULL\n    CREATE TABLE [host].[SeedBundle]", batches[0]);
        Assert.Contains("[SeedBundleId] varchar(" + RowStore.MaxIdLength + ") COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT [PK_SeedBundle] PRIMARY KEY", batches[0]);
        Assert.Contains("[ConfigurationSetKey] varchar(" + Product.Engine.Core.Contract.ConfigurationKey.MaxLength + ") COLLATE Latin1_General_BIN2 NOT NULL", batches[0]);
        Assert.Contains("CHECK ([Source] IN (" + string.Join(", ", SeedBundleSources.All.Select(s => "'" + s + "'")) + "))", batches[0]);
        Assert.Contains("[ConfigurationDraftId] varchar(" + RowStore.MaxIdLength + ") COLLATE Latin1_General_BIN2 NULL", batches[0]);
        Assert.Contains("[PresetKeys] nvarchar(" + SeedBundle.MaxPresetKeysLength + ") NOT NULL CONSTRAINT [CK_SeedBundle_PresetKeys] CHECK (ISJSON([PresetKeys]) = 1)", batches[0]);
        Assert.Contains("[ContentHash] char(" + Product.Engine.Core.Canonical.CanonicalHash.HexLength + ") COLLATE Latin1_General_BIN2 NOT NULL", batches[0]);
        Assert.Contains("[Content] nvarchar(max) NOT NULL CONSTRAINT [CK_SeedBundle_Content] CHECK (ISJSON([Content]) = 1)", batches[0]);
        Assert.Contains("[StagedOn] datetime2(7) NOT NULL", batches[0]);
        Assert.Contains("CHECK (([Source] = 'upgrade' AND [ConfigurationDraftId] IS NOT NULL AND [VersionNumber] IS NULL)", batches[0]);
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [name] = N'IX_SeedBundle_Set'", batches[1]);
        Assert.Contains("CREATE INDEX [IX_SeedBundle_Set] ON [host].[SeedBundle] ([ConfigurationSetKey], [StagedOn]);", batches[1]);
        Assert.Contains("GRANT SELECT, INSERT ON [host].[SeedBundle] TO [product_app];", batches[2]);
        Assert.Contains("DENY UPDATE, DELETE ON [host].[SeedBundle] TO [product_app];", batches[2]);
        Assert.DoesNotContain("GRANT UPDATE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GRANT DELETE", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECURITY POLICY", script, StringComparison.Ordinal);
        Assert.DoesNotContain("[config].", script, StringComparison.Ordinal);
        Assert.DoesNotContain("[ops].", script, StringComparison.Ordinal);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
    }

    // 0008: the data taxonomy's tables, temporal like the other class E and V tables; the subject check on Owner Assignment
    // that every row written before the data taxonomy passes; and the app's history reads denied on the new tables.
    [Fact]
    public void TheDataTaxonomyScriptAddsItsTablesTheSubjectCheckAndThePolicyAgain()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == 8);
        string script = Normalize(migration.Text);
        Assert.Equal(SqlServerSchemaScript.DataTaxonomyFile, migration.Name);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
        foreach (string table in new[] { "[config].[DataClassification]", "[config].[DataDomainLevel]", "[config].[DataDomain]", "[config].[DataPlatform]", "[ops].[DataLocation]", "[ops].[DataMapping]", "[ops].[DataUse]" })
        {
            int start = script.IndexOf("    CREATE TABLE " + table + "\n", StringComparison.Ordinal);
            Assert.True(start > 0, table);
            string create = script.Substring(start, script.IndexOf("END;", start, StringComparison.Ordinal) - start);
            string history = table.Substring(0, table.Length - 1) + "History]";
            Assert.Contains("WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = " + history + "));", create);
            Assert.Contains("PERIOD FOR SYSTEM_TIME", create);
            Assert.DoesNotContain("LEDGER", create);
            Assert.Contains("IF OBJECT_ID(N'" + table + "', N'U') IS NULL", script);
            Assert.Contains("ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON " + history, script);
        }

        // The configuration tables change only inside an activation, as 0002 says for the others.
        Assert.Contains("ADD BLOCK PREDICATE [security].[fn_ConfigWriter]([Id]) ON [config].[DataDomain] AFTER INSERT", script);
        Assert.DoesNotContain("[fn_ConfigWriter]([Id]) ON [ops].[DataUse]", script);

        // The subject check: exactly one subject column holds a value and Subject Kind names it; empty means the application.
        Assert.Contains("IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE [name] = N'CK_OwnerAssignment_OneSubject' AND [parent_object_id] = OBJECT_ID(N'[ops].[OwnerAssignment]'))", script);
        Assert.Contains("ALTER TABLE [ops].[OwnerAssignment] WITH CHECK ADD CONSTRAINT [CK_OwnerAssignment_OneSubject] CHECK", script);
        foreach (string member in new[] { "businessApplication", "subjectDataDomain", "subjectDataLocation" })
        {
            Assert.Contains("CASE WHEN NULLIF(JSON_VALUE([Columns], N'$." + member + "'), N'') COLLATE Latin1_General_BIN2 IS NULL THEN 0 ELSE 1 END", script);
        }

        Assert.Contains("(NULLIF(JSON_VALUE([Columns], N'$.subjectKind'), N'') COLLATE Latin1_General_BIN2 IS NULL AND NULLIF(JSON_VALUE([Columns], N'$.businessApplication'), N'') COLLATE Latin1_General_BIN2 IS NOT NULL)", script);
        Assert.Contains("OR (NULLIF(JSON_VALUE([Columns], N'$.subjectKind'), N'') COLLATE Latin1_General_BIN2 = N'data-domain' AND NULLIF(JSON_VALUE([Columns], N'$.subjectDataDomain'), N'') COLLATE Latin1_General_BIN2 IS NOT NULL)", script);
        Assert.DoesNotContain("[ops].[Decision] WITH CHECK ADD CONSTRAINT", script);

        // The new history tables are denied to the app, as 0003 denies the others.
        Assert.Contains("history_table_id", script);
        Assert.Contains("ledger_view_id", script);
    }

    // 0011: a nullable promoted column and its own index for each indexed read, only on tables that take a new column (a
    // temporal or updatable ledger table, never an append-only ledger table or a live configuration table), with the
    // security of 0008 again: the one policy dropped before the first change and created again over every table, and
    // the app's history reads denied again. No computed column.
    [Fact]
    public void ThePromotedIndexesScriptAddsNullableColumnsAndKeepsTheSecurityOf0008()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.IndexedReadsMigration);
        string script = Normalize(migration.Text);
        Assert.Equal(SqlServerSchemaScript.PromotedIndexesFile, migration.Name);
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
        Assert.DoesNotContain("CREATE TABLE", script);
        Assert.DoesNotContain(" AS JSON_VALUE", script);
        Assert.DoesNotContain("SYSTEM_VERSIONING = OFF", script);

        int added = 0;
        foreach (EntityInfo e in EntityCatalog.Embedded.Entities)
        {
            IReadOnlyList<PromotedColumn> columns = SqlServerSchemaScript.AddedColumns(e, EntityCatalog.IndexedReadsMigration);
            if (columns.Count > 0)
            {
                Assert.NotEqual(EntityStorage.AppendOnlyLedger, e.Storage);
                Assert.False(e.IsConfiguration && e.Key != "configuration-draft", e + " is behind the configuration writer's block predicate");
            }

            foreach (PromotedColumn column in columns)
            {
                added++;
                Assert.True(column.Indexed && !column.IsUnique && column.Kind == PromotedKind.Text, column.SqlName);
                Assert.Contains("IF COL_LENGTH(N'" + e.QualifiedTable + "', N'" + column.SqlName + "') IS NULL\n    ALTER TABLE " + e.QualifiedTable + " ADD [" + column.SqlName + "] " + column.SqlType + " NULL;", script);
                Assert.Contains("CREATE INDEX [IX_" + e.Table + "_" + column.SqlName + "] ON " + e.QualifiedTable + " ([" + column.SqlName + "]);", script);
            }
        }

        Assert.Equal(EntityCatalog.Embedded.IndexedReads.Count(r => r.SqlName != null), added);
        Assert.Equal(21, added);
        Assert.Equal(14, EntityCatalog.Embedded.Entities.Count(e => SqlServerSchemaScript.AddedColumns(e, EntityCatalog.IndexedReadsMigration).Count > 0));
        Assert.Equal(added, Count(script, "ALTER TABLE "));
        Assert.Contains("[SubjectApplicationId] nvarchar(64) COLLATE Latin1_General_BIN2 NULL", script);
        Assert.Contains("[SubjectDataDomainKey] nvarchar(450) COLLATE Latin1_General_BIN2 NULL", script);

        // The policy goes before the first ALTER and comes back over every table, the way 0008 leaves it.
        string drop = "IF OBJECT_ID(N'[security].[" + SqlServerSchemaScript.PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + SqlServerSchemaScript.PolicyName + "];";
        Assert.True(script.IndexOf(drop, StringComparison.Ordinal) < script.IndexOf("ALTER TABLE ", StringComparison.Ordinal));
        Assert.Equal(1, Count(script, "CREATE SECURITY POLICY "));
        Assert.True(script.IndexOf("CREATE SECURITY POLICY ", StringComparison.Ordinal) > script.LastIndexOf("ALTER TABLE ", StringComparison.Ordinal));
        string taxonomy = Normalize(SqlServerMigrations.All.Single(m => m.Version == 8).Text);
        Assert.Equal(Policy(taxonomy), Policy(script));
        Assert.Contains("history_table_id", script);
        Assert.Contains("ledger_view_id", script);
        Assert.Contains("IF @deny IS NOT NULL EXEC sys.sp_executesql @deny;", script);
    }

    // 0012 (wave 8, W8-01-5): O28 State Snapshot's table, created as an append-only ledger table with its promoted Snapshot
    // Day and that column's unique index (never a column added to an existing ledger table), the policy dropped first and
    // created again over every table with the new table's filter predicate, the app's delete denied and its history reads
    // denied again. In one transaction, like 0011. No block predicate: the ledger table refuses an update on its own.
    [Fact]
    public void TheStateSnapshotScriptCreatesItsLedgerTableAndKeepsTheSecurityOf0011()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.StateSnapshotMigration);
        string script = Normalize(migration.Text);
        Assert.Equal(SqlServerSchemaScript.StateSnapshotFile, migration.Name);
        Assert.True(SqlServerMigrations.RunsInOneTransaction(migration));
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
        Assert.Equal(1, Count(script, "    CREATE TABLE "));
        Assert.Contains("    CREATE TABLE [ops].[StateSnapshot]\n", script);
        Assert.Contains("WITH (LEDGER = ON (APPEND_ONLY = ON));", script);
        Assert.Contains("[SnapshotDay] nvarchar(10) COLLATE Latin1_General_BIN2 NULL", script);
        Assert.Contains("CONSTRAINT [CK_StateSnapshot_Columns] CHECK (ISJSON([Columns]) = 1)", script);
        Assert.Contains("CREATE UNIQUE INDEX [UX_StateSnapshot_SnapshotDay] ON [ops].[StateSnapshot] ([SnapshotDay]) WHERE [SnapshotDay] IS NOT NULL;", script);
        Assert.Contains("CREATE INDEX [IX_StateSnapshot_Key] ON [ops].[StateSnapshot] ([Key]);", script);
        Assert.Contains("DENY DELETE ON [ops].[StateSnapshot] TO [product_app];", script);
        Assert.DoesNotContain("ALTER TABLE ", script);
        Assert.DoesNotContain("BLOCK PREDICATE [security].[fn_ConfigWriter]([Id]) ON [ops].[StateSnapshot]", script);

        string drop = "IF OBJECT_ID(N'[security].[" + SqlServerSchemaScript.PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + SqlServerSchemaScript.PolicyName + "];";
        Assert.True(script.IndexOf(drop, StringComparison.Ordinal) < script.IndexOf("    CREATE TABLE ", StringComparison.Ordinal));
        Assert.Equal(1, Count(script, "CREATE SECURITY POLICY "));
        Assert.True(script.IndexOf("CREATE SECURITY POLICY ", StringComparison.Ordinal) > script.IndexOf("    CREATE TABLE ", StringComparison.Ordinal));
        Assert.Contains("ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON [ops].[StateSnapshot],", script);

        // The policy of 0011 with the new table's filter, and nothing else changed.
        string promoted = Normalize(SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.IndexedReadsMigration).Text);
        string useHistory = "    ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON [ops].[DataUseHistory],\n";
        Assert.Equal(Policy(promoted).Replace(useHistory, useHistory + "    ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON [ops].[StateSnapshot],\n"), Policy(script));
        Assert.DoesNotContain("[ops].[StateSnapshot]", promoted);
        Assert.Contains("ledger_view_id", script);
        Assert.Contains("IF @deny IS NOT NULL EXEC sys.sp_executesql @deny;", script);
    }

    // 0014 (wave 10, W10-06; S9-06): one open O29 Fix Request per item, held by the database. In one transaction, in this
    // order: the policy dropped; the promoted Signal Key, Item Entity and Item Id added empty to the table 0013 created
    // (no new table, versioning stays on); each filled from the rows' JSON with the runner's own fill statement; a stop
    // with error 50014 when two open requests already share an item; the unique index on the three, filtered to open
    // requests; then the policy of 0013, unchanged, and the history reads denied again. 0013 still names model 0.3.0.
    [Fact]
    public void TheOpenItemScriptFillsTheKeyColumnsAndHoldsOneOpenFixRequestPerItem()
    {
        SqlMigration migration = SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.FixRequestOpenItemMigration);
        string script = Normalize(migration.Text);
        Assert.Equal(SqlServerSchemaScript.FixRequestOpenItemFile, migration.Name);
        Assert.Equal("0014-fix-request-open-item.sql", migration.Name);
        Assert.True(SqlServerMigrations.RunsInOneTransaction(migration));
        Assert.Empty(SqlServerMigrations.VariablesOf(script));
        Assert.DoesNotContain("CREATE TABLE", script);
        Assert.DoesNotContain("SYSTEM_VERSIONING = OFF", script);
        Assert.DoesNotContain(" AS JSON_VALUE", script);
        Assert.Contains("(model 0.3.1)", script);

        // Model 0.4.0 (wave 11) adds two O03 columns that live in the row's JSON only, so it needs no migration and 0014
        // keeps naming the model it was written for.
        Assert.Equal("0.4.0", EntityCatalog.Embedded.ModelVersion);
        Assert.Contains("(model 0.3.0)", Normalize(SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.FixRequestMigration).Text));

        EntityInfo fix = EntityCatalog.Embedded.Get("fix-request");
        PromotedColumn[] added = SqlServerSchemaScript.AddedColumns(fix, EntityCatalog.FixRequestOpenItemMigration).ToArray();
        Assert.Equal(new[] { "SignalKey", "ItemEntity", "ItemId" }, added.Select(c => c.SqlName));
        Assert.Equal(added, fix.UniqueColumns);
        Assert.All(added, c => Assert.True(c.IsUnique && c.EscapesPadding && !c.Indexed && c.UniqueGroup == "OpenItem", c.SqlName));
        Assert.Equal(new[] { 41, 65, 201 }, added.Select(c => c.MaxLength));
        Assert.Equal("state", fix.UniqueScope!.Column.JsonName);
        Assert.Equal("[State] = N'open'", fix.UniqueScope.SqlFilter);
        Assert.Equal(added.Length, Count(script, "ALTER TABLE "));
        Assert.Contains("IF COL_LENGTH(N'[ops].[FixRequest]', N'SignalKey') IS NULL\n    ALTER TABLE [ops].[FixRequest] ADD [SignalKey] nvarchar(41) COLLATE Latin1_General_BIN2 NULL;", script);
        Assert.Contains("IF COL_LENGTH(N'[ops].[FixRequest]', N'ItemEntity') IS NULL\n    ALTER TABLE [ops].[FixRequest] ADD [ItemEntity] nvarchar(65) COLLATE Latin1_General_BIN2 NULL;", script);
        Assert.Contains("IF COL_LENGTH(N'[ops].[FixRequest]', N'ItemId') IS NULL\n    ALTER TABLE [ops].[FixRequest] ADD [ItemId] nvarchar(201) COLLATE Latin1_General_BIN2 NULL;", script);

        // The fill of each column is the runner's own, so the migration and every later run write the same values.
        int[] fills = added.Select(c => script.IndexOf(SqlServerMigrations.FillStatement(fix, c), StringComparison.Ordinal)).ToArray();
        Assert.All(fills, at => Assert.True(at > 0));

        string drop = "IF OBJECT_ID(N'[security].[" + SqlServerSchemaScript.PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + SqlServerSchemaScript.PolicyName + "];";
        string stop = "THROW 50014, N'Migration 0014 makes the database hold one open fix request per item, but two open fix requests already ask for one item. Withdraw one of them with the earlier build, then run the migration again.', 1;";
        string check = "IF EXISTS\n(\n    SELECT 1 FROM [ops].[FixRequest]\n    WHERE [SignalKey] IS NOT NULL AND [ItemEntity] IS NOT NULL AND [ItemId] IS NOT NULL AND [State] = N'open'\n"
            + "    GROUP BY [SignalKey], [ItemEntity], [ItemId]\n    HAVING COUNT(*) > 1\n)\nBEGIN\n    " + stop + "\nEND;";
        string index = "IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [object_id] = OBJECT_ID(N'[ops].[FixRequest]') AND [name] = N'UX_FixRequest_OpenItem')\n"
            + "    CREATE UNIQUE INDEX [UX_FixRequest_OpenItem] ON [ops].[FixRequest] ([SignalKey], [ItemEntity], [ItemId]) WHERE [SignalKey] IS NOT NULL AND [ItemEntity] IS NOT NULL AND [ItemId] IS NOT NULL AND [State] = N'open';";
        Assert.Contains(check, script);
        Assert.Contains(index, script);
        Assert.Equal(1, Count(script, "CREATE UNIQUE INDEX "));
        int[] order =
        {
            script.IndexOf(drop, StringComparison.Ordinal),
            script.IndexOf("ALTER TABLE ", StringComparison.Ordinal),
            fills.Min(),
            fills.Max(),
            script.IndexOf(check, StringComparison.Ordinal),
            script.IndexOf(index, StringComparison.Ordinal),
            script.IndexOf("CREATE SECURITY POLICY ", StringComparison.Ordinal),
        };
        Assert.Equal(order.OrderBy(i => i), order);
        Assert.True(order[0] > 0);

        // Each step is a batch of its own: the columns exist before the fill compiles, and the stop ends the transaction.
        IReadOnlyList<string> batches = SqlServerMigrations.SplitBatches(script);
        Assert.Contains(batches, b => b.Contains(stop, StringComparison.Ordinal) && !b.Contains("CREATE UNIQUE INDEX", StringComparison.Ordinal));
        Assert.All(added, c => Assert.Contains(batches, b => b.TrimStart('\n') == "-- " + c.SqlName + " from each row's " + c.JsonName + ".\n" + SqlServerMigrations.FillStatement(fix, c) + "\n"));

        // The policy of 0013, unchanged, and the history reads denied again.
        string fixes = Normalize(SqlServerMigrations.All.Single(m => m.Version == EntityCatalog.FixRequestMigration).Text);
        Assert.Equal(1, Count(script, "CREATE SECURITY POLICY "));
        Assert.Equal(Policy(fixes), Policy(script));
        Assert.Contains("history_table_id", script);
        Assert.Contains("IF @deny IS NOT NULL EXEC sys.sp_executesql @deny;", script);
        Assert.DoesNotContain("UX_FixRequest_OpenItem", fixes);
        Assert.DoesNotContain("[SignalKey]", fixes);
    }

    // The fill: one batch loop per promoted column of 0011 and 0014, which sets the column from the row's JSON where it is
    // null or differs, with the value the store writes (a non-empty JSON string whose stored form fits the column), and
    // stops when a batch changes fewer rows than it may. It never touches the row's JSON, version or times. A unique text
    // column of 0014 takes the escaped form (PromotedColumn.StoredText), as the store writes it, so a second fill finds it
    // equal.
    [Fact]
    public void TheFillSetsEachPromotedColumnOf0011And0014FromTheJsonInBatches()
    {
        IReadOnlyList<KeyValuePair<string, string>> fills = SqlServerMigrations.FillStatements(EntityCatalog.Embedded);
        Assert.Equal(new[] { EntityCatalog.IndexedReadsMigration, EntityCatalog.FixRequestOpenItemMigration }, SqlServerMigrations.FilledMigrations);
        Assert.Equal(EntityCatalog.Embedded.IndexedReads.Count(r => r.SqlName != null) + 3, fills.Count);
        Assert.Equal(new[] { "[ops].[FixRequest].[SignalKey]", "[ops].[FixRequest].[ItemEntity]", "[ops].[FixRequest].[ItemId]" }, fills.Where(f => f.Key.StartsWith("[ops].[FixRequest].", StringComparison.Ordinal)).Select(f => f.Key));
        string itemId = fills.Single(f => f.Key == "[ops].[FixRequest].[ItemId]").Value;
        Assert.Contains("CROSS APPLY (SELECT (CASE WHEN UNICODE(RIGHT(j.[value], 1)) IN (32, 65535) THEN j.[value] + NCHAR(65535) ELSE j.[value] END) COLLATE Latin1_General_BIN2 AS [v]) AS e", itemId);
        Assert.Contains("WHERE j.[key] = N'itemId' AND j.[type] = 1 AND DATALENGTH(e.[v]) BETWEEN 2 AND 402) AS s", itemId);
        Assert.DoesNotContain("NCHAR(65535)", fills.Single(f => f.Key == "[ops].[Decision].[SubjectApplicationId]").Value);
        KeyValuePair<string, string> decision = fills.Single(f => f.Key == "[ops].[Decision].[SubjectApplicationId]");
        Assert.Contains("UPDATE TOP (" + SqlServerMigrations.FillBatch + ") t SET t.[SubjectApplicationId] = s.[v]", decision.Value);
        Assert.Contains("WHERE j.[key] = N'subjectApplication' AND j.[type] = 1 AND DATALENGTH(j.[value]) BETWEEN 2 AND 128", decision.Value);
        Assert.Contains("WHERE (t.[SubjectApplicationId] IS NULL AND s.[v] IS NOT NULL) OR (t.[SubjectApplicationId] IS NOT NULL AND (s.[v] IS NULL OR t.[SubjectApplicationId] <> s.[v] OR DATALENGTH(t.[SubjectApplicationId]) <> DATALENGTH(s.[v])))", decision.Value);
        Assert.Contains("WHILE @n = " + SqlServerMigrations.FillBatch, decision.Value);
        Assert.Contains("BETWEEN 2 AND 900", fills.Single(f => f.Key == "[ops].[OwnerAssignment].[SubjectDataDomainKey]").Value);
        foreach (KeyValuePair<string, string> fill in fills)
        {
            Assert.DoesNotContain("[Columns] =", fill.Value);
            Assert.DoesNotContain("[Version]", fill.Value);
            Assert.DoesNotContain("[ModifiedOn]", fill.Value);
            Assert.EndsWith("SELECT @total;", fill.Value);
        }
    }

    // A read on Azure SQL compares the promoted column when the entity has one for the member and every value is
    // non-empty and fits it, since the store writes null for an empty or too long value; otherwise JSON_VALUE, as before.
    [Fact]
    public void AReadComparesThePromotedColumnOnlyWhenEveryValueFitsIt()
    {
        EntityInfo decision = EntityCatalog.Embedded.Get("decision");
        string id = "00000000-0000-4000-8000-000000000001";
        string longValue = new string('a', 65);
        Assert.Equal(
            "SELECT [Id], [Key], [Columns], [Version] FROM [ops].[Decision] WHERE [SubjectApplicationId] = @p0 AND [StatusMeaning] = @p1 ORDER BY [Id]",
            SqlServerRowDatabase.QueryText(decision, new[] { Pair("subjectApplication", id), Pair("statusMeaning", "proposed") }));
        Assert.Equal(
            "SELECT [Id], [Key], [Columns], [Version] FROM [ops].[Decision] WHERE JSON_VALUE([Columns], N'$.\"subjectApplication\"') = @p0 AND JSON_VALUE([Columns], N'$.\"decisionType\"') = @p1 ORDER BY [Id]",
            SqlServerRowDatabase.QueryText(decision, new[] { Pair("subjectApplication", string.Empty), Pair("decisionType", "intake") }));
        Assert.Contains("JSON_VALUE([Columns], N'$.\"subjectApplication\"') = @p0", SqlServerRowDatabase.QueryText(decision, new[] { Pair("subjectApplication", longValue) }));

        Assert.Equal(
            "SELECT [Id], [Key], [Columns], [Version] FROM [ops].[Decision] WHERE [SubjectApplicationId] IN (SELECT [v] COLLATE Latin1_General_BIN2 FROM OPENJSON(@values) WITH ([v] nvarchar(64) N'$')) ORDER BY [Id]",
            SqlServerRowDatabase.QueryInText(decision, "subjectApplication", new[] { id, "00000000-0000-4000-8000-000000000002" }));
        Assert.Equal(
            "SELECT [Id], [Key], [Columns], [Version] FROM [ops].[Decision] WHERE JSON_VALUE([Columns], N'$.\"subjectApplication\"') IN (SELECT [v] FROM OPENJSON(@values) WITH ([v] nvarchar(4000) N'$')) ORDER BY [Id]",
            SqlServerRowDatabase.QueryInText(decision, "subjectApplication", new[] { id, longValue }));
        Assert.Contains("JSON_VALUE", SqlServerRowDatabase.QueryInText(decision, "subjectApplication", new[] { id, string.Empty }));

        // A member with no promoted column, and the unique keys of the first release, which the reads now use too.
        Assert.Contains("[RequestKey] = @p0", SqlServerRowDatabase.QueryText(EntityCatalog.Embedded.Get("audit-entry"), new[] { Pair("requestKey", "client-request-0001") }));
        Assert.Contains("[EntraObjectId] = @p0", SqlServerRowDatabase.QueryText(EntityCatalog.Embedded.Get("principal-reference"), new[] { Pair("entraObjectId", id) }));
        Assert.Contains("JSON_VALUE([Columns], N'$.\"changeRequest\"') = @p0", SqlServerRowDatabase.QueryText(EntityCatalog.Embedded.Get("deployment-record"), new[] { Pair("changeRequest", id) }));
    }

    [Fact]
    public void NoScriptHoldsAnEnOrEmDash()
    {
        foreach (string file in Directory.GetFiles(Paths.Sql, "*.sql"))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain(((char)0x2013).ToString(), text);
            Assert.DoesNotContain(((char)0x2014).ToString(), text);
        }
    }

    // ---- The session context the store writes ----

    [Fact]
    public void TheSessionContextCarriesTheCallerAndTheOperation()
    {
        var context = new StoreCallContext("00000000-0000-4000-8000-000000000201", CallerEntry.AiClient, ActorKindMeaning.AiClientForPerson, "req-7",
            new[] { "requester", "configuration-admin", "requester" }, onBehalfOfId: "00000000-0000-4000-8000-000000000201", clientApp: "Claude Code", clientAppVerified: true);
        var values = SqlServerRowDatabase.SessionValues(context, "activation").ToDictionary(v => v.Key, v => v.Value);
        Assert.Equal("00000000-0000-4000-8000-000000000201", values["PrincipalId"]);
        Assert.Equal("ai-client", values["Entry"]);
        Assert.Equal("ai-client-for-person", values["ActorKind"]);
        Assert.Equal("00000000-0000-4000-8000-000000000201", values["OnBehalfOfId"]);
        Assert.Equal("Claude Code", values["ClientApp"]);
        Assert.Equal(true, values["ClientAppVerified"]);
        Assert.Equal("configuration-admin,requester", values["Roles"]);
        Assert.Equal("req-7", values["CorrelationId"]);
        Assert.Equal("activation", values["EngineOperation"]);
    }

    [Fact]
    public void WithoutACallerOnlyASeedSetsTheSessionContext()
    {
        Assert.Empty(SqlServerRowDatabase.SessionValues(null, "read"));
        Assert.Empty(SqlServerRowDatabase.SessionValues(null, "write"));
        var seed = SqlServerRowDatabase.SessionValues(null, "seed").ToDictionary(v => v.Key, v => v.Value);
        Assert.Equal(new[] { "EngineOperation", "Entry", "PrincipalId" }, seed.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("setup", seed["Entry"]);
        Assert.Equal("setup", SqlServerRowDatabase.SessionValues(new StoreCallContext("someone", CallerEntry.Person, null, "req-9"), "seed").Single(v => v.Key == "Entry").Value);

        var runner = new StoreCallContext("00000000-0000-4000-8000-000000000301", CallerEntry.Workload, ActorKindMeaning.ApprovalRunner, "req-8");
        var values = SqlServerRowDatabase.SessionValues(runner, "write").ToDictionary(v => v.Key, v => v.Value);
        Assert.Equal("approval-runner", values["ActorKind"]);
        Assert.Equal("workload", values["Entry"]);
        Assert.False(values.ContainsKey("Roles"));
        Assert.False(values.ContainsKey("OnBehalfOfId"));
    }

    // D-38: a person's answer through answer_approval names the record it answers, for that request only; every other
    // context carries no such key, and a seed never does.
    [Fact]
    public void APersonsAnswerRequestNamesTheRecordItAnswers()
    {
        var person = new StoreCallContext("00000000-0000-4000-8000-000000000212", CallerEntry.Person, ActorKindMeaning.Person, "req-10", new[] { "application-owner" }, clientApp: "Web app", clientAppVerified: true);
        Assert.DoesNotContain(SqlServerRowDatabase.SessionValues(person, "write"), v => v.Key == "AnsweredApprovalId");

        StoreCallContext answering = person.WithAnsweredApproval("00000000-0000-4000-8000-000000000701");
        var values = SqlServerRowDatabase.SessionValues(answering, "write").ToDictionary(v => v.Key, v => v.Value);
        Assert.Equal("00000000-0000-4000-8000-000000000701", values["AnsweredApprovalId"]);
        Assert.Equal("person", values["Entry"]);
        Assert.Equal("person", values["ActorKind"]);
        Assert.Equal("application-owner", values["Roles"]);
        Assert.Equal("Web app", values["ClientApp"]);
        Assert.DoesNotContain(SqlServerRowDatabase.SessionValues(answering, "seed"), v => v.Key == "AnsweredApprovalId");
        Assert.Null(person.AnsweredApprovalId);
    }

    [Fact]
    public void AnAzureSqlStoreNamesItselfByServerAndDatabaseAndConnectsOnlyWhenUsed()
    {
        using var store = new SqlServerProductStore(new SqlServerStoreOptions
        {
            ConnectionString = "Server=tcp:contoso-fixture.database.windows.net,1433;Database=product;Authentication=Active Directory Default;Encrypt=True",
        });
        Assert.Equal("azuresql:contoso-fixture.database.windows.net/product", store.StoreId);
        Assert.Throws<ArgumentException>(() => new SqlServerProductStore(new SqlServerStoreOptions()));
        Assert.Throws<ArgumentException>(() => new SqlServerProductStore(new SqlServerStoreOptions { ConnectionString = "Server=tcp:x.database.windows.net" }));
    }

    [Fact]
    public void AnEngineWriteWithoutACallerIsRefusedBeforeItReachesAzureSql()
    {
        using var database = new SqlServerRowDatabase("Server=tcp:127.0.0.1,1;Database=product;Encrypt=True;Connect Timeout=1", EntityCatalog.Embedded, 30, setSessionContext: true);
        RowChange insert = RowChange.Insert(EntityCatalog.Embedded.Get("portfolio"), Guid.NewGuid().ToString("D"), null, Product.Engine.Core.Canonical.CanonicalJson.Parse("{}"));
        Assert.Null(StoreCallContext.Current);
        Assert.Contains("StoreCallContext", Assert.Throws<InvalidOperationException>(() => database.Apply(new[] { insert }, null, RowStoreOperations.Write)).Message);
        Assert.Contains("StoreCallContext", Assert.Throws<InvalidOperationException>(() => database.Apply(new[] { insert }, null, RowStoreOperations.Activation)).Message);
    }

    private static string Normalize(string text)
    {
        return text.Replace("\r\n", "\n");
    }

    // The CREATE SECURITY POLICY statement of a script, to its end.
    private static string Policy(string script)
    {
        int start = script.IndexOf("CREATE SECURITY POLICY ", StringComparison.Ordinal);
        return script.Substring(start, script.IndexOf("WITH (STATE = ON, SCHEMABINDING = ON);", start, StringComparison.Ordinal) - start);
    }

    private static KeyValuePair<string, string> Pair(string key, string value)
    {
        return new KeyValuePair<string, string>(key, value);
    }

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
