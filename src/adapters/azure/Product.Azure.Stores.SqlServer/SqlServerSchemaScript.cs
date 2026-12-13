using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime.Callers;

namespace Product.Azure.Stores.SqlServer;

// Writes the Azure SQL scripts that follow from the logical model: sql/0001-tables.sql (a table per first-release
// entity), sql/0002-security.sql (row-level security on SESSION_CONTEXT), sql/0003-app-user.sql (the app's database
// user and its least-privilege role), sql/0008-data-taxonomy.sql (the data taxonomy's tables, the subject check on
// Owner Assignment, and the security policy again over every table), sql/0011-promoted-indexes.sql (the promoted
// columns and indexes of the engine's filtered reads), sql/0012-state-snapshot.sql (O28 State Snapshot's table, wave 8),
// sql/0013-fix-request.sql (O29 Fix Request's table and the Team Lead column, wave 9) and
// sql/0014-fix-request-open-item.sql (one open Fix Request per item, wave 10).
// The text is deterministic: the checked-in files must equal it
// (the drift test), and the local server's schema-script command writes it. sql/0004-host.sql to
// sql/0007-record-numbers.sql, 0009 and 0010 are written by hand.
public static class SqlServerSchemaScript
{
    public const string TablesFile = "0001-tables.sql";
    public const string SecurityFile = "0002-security.sql";

    /// <summary>The one row-level security policy of 0002: every filter and block predicate on every product table.</summary>
    public const string PolicyName = "ProductPolicy";
    public const string AppUserFile = "0003-app-user.sql";

    // The data taxonomy (D-37, settled by D-41; document 22, B22-14).
    public const string DataTaxonomyFile = "0008-data-taxonomy.sql";

    // The promoted columns and indexes of the engine's filtered reads (EntityCatalog.IndexedReads).
    public const string PromotedIndexesFile = "0011-promoted-indexes.sql";

    // O28 State Snapshot (wave 8, W8-01-5): one row of counts per UTC day, in an append-only ledger table.
    public const string StateSnapshotFile = "0012-state-snapshot.sql";

    // O29 Fix Request and the Principal Reference's promoted Team Lead (wave 9, W9-04-11 and W9-05-3).
    public const string FixRequestFile = "0013-fix-request.sql";

    // One open O29 Fix Request per item, held by the database (wave 10, W10-06; S9-06).
    public const string FixRequestOpenItemFile = "0014-fix-request-open-item.sql";

    // The model version each generated script was first generated from. A deployed database never runs a recorded script
    // again, so an earlier script keeps the model it was written for, and a later model version changes only the scripts
    // that follow it. A script not listed here names the model compiled into the engine core.
    private static readonly IReadOnlyDictionary<int, string> ScriptModelVersions = new Dictionary<int, string>
    {
        [1] = "0.1.0",
        [8] = "0.1.0",
        [11] = "0.1.0",
        [12] = "0.2.0",
        [13] = "0.3.0",
        [14] = "0.3.1",
    };

    // The migration that creates each table the first release did not have. A deployed database never runs a script it
    // has recorded again (SqlServerMigrations), so 0001 keeps the tables it had when the first database was deployed, and
    // a table the model adds later is created by the numbered script of its own. An entity not listed here is in 0001.
    public static readonly IReadOnlyDictionary<string, int> LaterTables = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["C47"] = 8,
        ["C48"] = 8,
        ["C49"] = 8,
        ["C50"] = 8,
        ["O25"] = 8,
        ["O26"] = 8,
        ["O27"] = 8,
        ["O28"] = EntityCatalog.StateSnapshotMigration,
        ["O29"] = EntityCatalog.FixRequestMigration,
    });

    // The database role of the app's managed identity, and the role whose members may seed and migrate.
    public const string AppRole = "product_app";
    public const string MigratorRole = "product_migrator";

    private static readonly string[] Schemas = { "config", "ops", "audit", "security", "host" };

    // The deployment identity: the database owner (the Entra administrator maps to dbo, principal ID 1) or a member of
    // the migrator role. IS_ROLEMEMBER answers 0 for dbo, so both tests are needed.
    private static readonly string Migrator = "(DATABASE_PRINCIPAL_ID() = 1 OR IS_ROLEMEMBER(N'" + MigratorRole + "') = 1)";

    // Every generated script, by file name.
    public static IReadOnlyList<KeyValuePair<string, string>> GenerateAll(EntityCatalog catalog)
    {
        return new[]
        {
            new KeyValuePair<string, string>(TablesFile, GenerateTables(catalog)),
            new KeyValuePair<string, string>(SecurityFile, GenerateSecurity(catalog)),
            new KeyValuePair<string, string>(AppUserFile, GenerateAppUser(catalog)),
            new KeyValuePair<string, string>(DataTaxonomyFile, GenerateDataTaxonomy(catalog)),
            new KeyValuePair<string, string>(PromotedIndexesFile, GeneratePromotedIndexes(catalog)),
            new KeyValuePair<string, string>(StateSnapshotFile, GenerateStateSnapshot(catalog)),
            new KeyValuePair<string, string>(FixRequestFile, GenerateFixRequest(catalog)),
            new KeyValuePair<string, string>(FixRequestOpenItemFile, GenerateFixRequestOpenItem(catalog)),
        };
    }

    // The migration that creates the entity's table: 1, or the number LaterTables gives.
    public static int TableMigration(EntityInfo entity)
    {
        if (entity == null)
        {
            throw new ArgumentNullException(nameof(entity));
        }

        return LaterTables.TryGetValue(entity.ModelId, out int migration) ? migration : 1;
    }

    // The entities whose tables one migration creates.
    public static IReadOnlyList<EntityInfo> TablesOf(EntityCatalog catalog, int migration)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        return catalog.Entities.Where(e => TableMigration(e) == migration).ToList();
    }

    // ---- 0001: tables ----

    public static string GenerateTables(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        IReadOnlyList<EntityInfo> entities = TablesOf(catalog, 1);
        int temporal = entities.Count(e => e.Storage == EntityStorage.Temporal);
        int updatable = entities.Count(e => e.Storage == EntityStorage.UpdatableLedger);
        int appendOnly = entities.Count(e => e.Storage == EntityStorage.AppendOnlyLedger);
        var w = new Writer();
        w.Line("-- Azure SQL migration 0001: one table per entity of the first release.");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateTables from the logical model compiled into the engine core (model " + ModelVersion(catalog, 1) + ").");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- Every table holds the engine's rows in the shape of its storage ports: the row ID, the configuration key path (null");
        w.Line("-- for operational rows), the row's columns as canonical JSON in logical names, and an optimistic version. Beside them");
        w.Line("-- are the performer of the last write and the promoted columns that the unique keys, the version probe and the");
        w.Line("-- row-level security block predicates read, copied from the JSON by the store in the same statement.");
        w.Line("-- History (document 22, sections 2.3 and 11.2): " + temporal + " system-versioned temporal tables, " + updatable + " updatable ledger tables");
        w.Line("-- (" + string.Join(", ", entities.Where(e => e.Storage == EntityStorage.UpdatableLedger).Select(e => e.ModelId)) + ") and " + appendOnly
            + " append-only ledger tables (" + string.Join(", ", entities.Where(e => e.Storage == EntityStorage.AppendOnlyLedger).Select(e => e.ModelId)) + ").");
        w.Line("-- Every statement checks before it acts, so the script can run again after a stop part way.");
        w.Line();
        foreach (string schema in Schemas)
        {
            w.Line("IF SCHEMA_ID(N'" + schema + "') IS NULL EXEC (N'CREATE SCHEMA [" + schema + "]');");
        }

        w.Go();
        Tables(w, entities);
        return w.ToString();
    }

    // The promoted columns a table has when the migration that creates it runs: every column of the first release, and a
    // later column only when the table is as late as the column or later.
    public static IReadOnlyList<PromotedColumn> CreatedColumns(EntityInfo entity)
    {
        if (entity == null)
        {
            throw new ArgumentNullException(nameof(entity));
        }

        int migration = TableMigration(entity);
        return entity.Promoted.Where(p => p.Migration <= migration).ToList();
    }

    // The promoted columns a later migration adds to a table that exists already.
    public static IReadOnlyList<PromotedColumn> AddedColumns(EntityInfo entity, int migration)
    {
        if (entity == null)
        {
            throw new ArgumentNullException(nameof(entity));
        }

        return entity.Promoted.Where(p => p.Migration == migration && TableMigration(entity) < migration).ToList();
    }

    // CREATE TABLE and the indexes of each entity, in the shape of the storage ports (see 0001's header).
    private static void Tables(Writer w, IEnumerable<EntityInfo> entities)
    {
        foreach (EntityInfo e in entities)
        {
            IReadOnlyList<PromotedColumn> promoted = CreatedColumns(e);
            w.Line("-- " + e.ModelId + " " + e.LogicalName + " (" + e.Key + "): history class " + e.HistoryClass + ", " + StorageText(e.Storage) + ". Delete policy: " + e.DeletePolicy + ".");
            w.Line("IF OBJECT_ID(N'" + e.QualifiedTable + "', N'U') IS NULL");
            w.Line("BEGIN");
            w.Line("    CREATE TABLE " + e.QualifiedTable);
            w.Line("    (");
            var items = new List<string>
            {
                "[Id] varchar(" + RowStore.MaxIdLength + ") COLLATE Latin1_General_BIN2 NOT NULL",
                "[Key] nvarchar(" + RowStore.MaxKeyLength + ") COLLATE Latin1_General_BIN2 NULL",
                "[Columns] nvarchar(max) NOT NULL",
                "[Version] bigint NOT NULL",
            };
            items.AddRange(promoted.Select(p => "[" + p.SqlName + "] " + p.SqlType + " NULL"));
            items.Add("[CreatedOn] datetime2(3) NOT NULL CONSTRAINT [DF_" + e.Table + "_CreatedOn] DEFAULT (SYSUTCDATETIME())");
            items.Add("[ModifiedOn] datetime2(3) NOT NULL CONSTRAINT [DF_" + e.Table + "_ModifiedOn] DEFAULT (SYSUTCDATETIME())");
            if (e.Storage == EntityStorage.Temporal)
            {
                items.Add("[ValidFrom] datetime2(7) GENERATED ALWAYS AS ROW START HIDDEN NOT NULL");
                items.Add("[ValidTo] datetime2(7) GENERATED ALWAYS AS ROW END HIDDEN NOT NULL");
                items.Add("PERIOD FOR SYSTEM_TIME ([ValidFrom], [ValidTo])");
            }

            items.Add("CONSTRAINT [PK_" + e.Table + "] PRIMARY KEY CLUSTERED ([Id])");
            items.Add("CONSTRAINT [CK_" + e.Table + "_Columns] CHECK (ISJSON([Columns]) = 1)");
            for (int i = 0; i < items.Count; i++)
            {
                w.Line("        " + items[i] + (i < items.Count - 1 ? "," : string.Empty));
            }

            w.Line("    )");
            switch (e.Storage)
            {
                case EntityStorage.Temporal:
                    w.Line("    WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = " + e.QualifiedHistoryTable + "));");
                    break;
                case EntityStorage.UpdatableLedger:
                    w.Line("    WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = " + e.QualifiedHistoryTable + "), LEDGER = ON);");
                    break;
                default:
                    w.Line("    WITH (LEDGER = ON (APPEND_ONLY = ON));");
                    break;
            }

            w.Line("END;");
            w.Go();

            Index(w, e, "IX_" + e.Table + "_Key", unique: false, new[] { "Key" });
            foreach (IGrouping<string?, PromotedColumn> group in promoted.Where(p => p.IsUnique).GroupBy(p => p.UniqueGroup))
            {
                Index(w, e, "UX_" + e.Table + "_" + group.Key, unique: true, group.Select(p => p.SqlName).ToArray(), e.UniqueScope);
            }

            foreach (PromotedColumn column in promoted.Where(p => p.Indexed))
            {
                Index(w, e, "IX_" + e.Table + "_" + column.SqlName, unique: false, new[] { column.SqlName });
            }

            w.Go();
        }
    }

    // ---- 0002: row-level security ----

    public static string GenerateSecurity(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        // The final meanings come from the engine's contract lists and guard (G-05, G-06, G-16), never a copy here.
        string[] decisionFinal = EngineContract.DecisionStatusMeanings.WireValues
            .Where(v => EngineContract.DecisionStatusMeanings.TryParse(v, out DecisionStatusMeaning m) && ContractFacts.IsFinal(m))
            .ToArray();
        string pending = EngineContract.ApprovalOutcomeMeanings.ToWire(ApprovalOutcomeMeaning.Pending);
        string[] runnerOutcomes =
        {
            EngineContract.ApprovalOutcomeMeanings.ToWire(ApprovalOutcomeMeaning.Approved),
            EngineContract.ApprovalOutcomeMeanings.ToWire(ApprovalOutcomeMeaning.Rejected),
            EngineContract.ApprovalOutcomeMeanings.ToWire(ApprovalOutcomeMeaning.RecommendationOnly),
        };
        string[] draftOpen =
        {
            EngineContract.DraftStatusMeanings.ToWire(DraftStatusMeaning.Draft),
            EngineContract.DraftStatusMeanings.ToWire(DraftStatusMeaning.Submitted),
        };
        string runner = EngineContract.ActorKindMeanings.ToWire(ActorKindMeaning.ApprovalRunner);
        string personKind = EngineContract.ActorKindMeanings.ToWire(ActorKindMeaning.Person);
        string engineKind = EngineContract.ActorKindMeanings.ToWire(ActorKindMeaning.Engine);
        string actorKind = "CAST(SESSION_CONTEXT(N'ActorKind') AS nvarchar(64))";
        string operation = "CAST(SESSION_CONTEXT(N'EngineOperation') AS nvarchar(32))";
        string answered = "CAST(SESSION_CONTEXT(N'AnsweredApprovalId') AS varchar(36))";

        // A person answering their own Approval Record through answer_approval on the person entry (D-38): the host names
        // the record in AnsweredApprovalId for that request only.
        string personAnswer = "(" + actorKind + " = N'" + personKind + "' AND CAST(SESSION_CONTEXT(N'Entry') AS nvarchar(16)) = N'"
            + SqlServerRowDatabase.EntryWire(CallerEntry.Person) + "' AND " + answered + " IS NOT NULL)";

        // The request reaches only the records of the answered record's own decision: the answer itself and the recompute
        // the engine runs on that decision. AnsweredApprovalId comes from the caller's argument before the engine checks
        // it, so the predicate never trusts it beyond that one decision. The decision is read from the row's JSON, as the
        // store writes it, so no column is added to a table that already holds rows.
        string approvalTable = catalog.Entities.First(e => e.Key == "approval-record").QualifiedTable;
        string sameDecision = "EXISTS (SELECT 1 FROM " + approvalTable + " AS [answered] WHERE [answered].[Id] = " + answered
            + " AND JSON_VALUE([answered].[Columns], N'$.decision') = JSON_VALUE(@Columns, N'$.decision'))";

        // A write in that request is the caller's own: the engine stamps the caller's principal on the answer and on every
        // nested recompute write (WriteGuard, Stamps), so a row stamped with anyone else is not the engine's.
        string byCaller = "LOWER(@PerformedByPrincipalId) = LOWER(CAST(SESSION_CONTEXT(N'PrincipalId') AS nvarchar(64)))";

        var w = new Writer();
        w.Line("-- Azure SQL migration 0002: row-level security on SESSION_CONTEXT (document 22, sections 11.1 and 11.3).");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateSecurity from the logical model and the engine's contract lists.");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- The store sets the caller in SESSION_CONTEXT, read-only, on every connection it opens: PrincipalId, Entry, ActorKind,");
        w.Line("-- OnBehalfOfId, ClientApp, ClientAppVerified, Roles, CorrelationId, EngineOperation (read, write, activation or");
        w.Line("-- seed) and, for a person's answer through answer_approval (D-38), AnsweredApprovalId. The filter predicate hides every");
        w.Line("-- product row from a connection without a caller, except for the deployment identity. The block predicates are a");
        w.Line("-- backstop behind the engine's guard: they refuse what the engine never writes.");
        w.Line("--   fn_ConfigWriter: live configuration rows change only inside an activation (or a seed by the deployment identity).");
        w.Line("--   fn_DraftOpen: a Configuration Draft changes only while " + string.Join(" or ", draftOpen) + ".");
        w.Line("--   fn_DecisionOpen: a final Decision (" + string.Join(", ", decisionFinal) + ") changes once more only to set Superseded By.");
        w.Line("--   fn_ApprovalPending: an Approval Record changes only while " + pending + ", or in the approval runner's request, or in a");
        w.Line("--     person's own answer request (D-38) on a record of the answered record's decision, where the engine's recompute");
        w.Line("--     rewrites what counts. Final records of every other decision stay locked in that request.");
        w.Line("--   fn_ApprovalOutcomeWriter: only the approval runner writes " + string.Join(", ", runnerOutcomes) + ", or, in a person's own");
        w.Line("--     answer request, a write stamped with that person on a record of the answered record's decision: the answer on");
        w.Line("--     the record the request names, and the engine's recompute on records already answered.");
        w.Line("--   fn_AssessmentOpen and fn_GapRunOpen: a Tier Assessment with a Tier Decision and a finished Gap Check Run are final.");
        w.Line("-- Read scoping by role (intake, claim, portfolio and audit readers) stays in the tool outputs in this release: the engine");
        w.Line("-- reads every fact it evaluates. Ledger history tables get no predicate; 0003 denies the app every history table and");
        w.Line("-- ledger view instead. One security policy holds every filter and block predicate: Azure SQL lets only one enabled");
        w.Line("-- policy reference a table (error 33264). It is dropped first so the functions can change, then created again; the");
        w.Line("-- two policy names of earlier drafts of this script are dropped too.");
        w.Line();
        w.Line("IF OBJECT_ID(N'[security].[" + PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + PolicyName + "];");
        w.Line("IF OBJECT_ID(N'[security].[ProductWritePolicy]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[ProductWritePolicy];");
        w.Line("IF OBJECT_ID(N'[security].[ProductReadPolicy]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[ProductReadPolicy];");
        w.Go();

        Function(w, "fn_HasCaller", "@Id varchar(36)",
            "SESSION_CONTEXT(N'PrincipalId') IS NOT NULL",
            "DATABASE_PRINCIPAL_ID() = 1",
            "IS_ROLEMEMBER(N'" + MigratorRole + "') = 1");
        Function(w, "fn_ConfigWriter", "@Id varchar(36)",
            operation + " = N'" + RowStoreOperations.Activation + "'",
            "(" + operation + " = N'" + RowStoreOperations.Seed + "' AND " + Migrator + ")");
        Function(w, "fn_DraftOpen", "@DraftStatus nvarchar(32)",
            "@DraftStatus IS NULL",
            "@DraftStatus IN (" + List(draftOpen) + ")",
            Migrator);
        Function(w, "fn_DecisionOpen", "@StatusMeaning nvarchar(32), @SupersededById nvarchar(64)",
            "@StatusMeaning IS NULL",
            "@StatusMeaning NOT IN (" + List(decisionFinal) + ")",
            "@SupersededById IS NULL",
            Migrator);
        Function(w, "fn_ApprovalPending", "@OutcomeMeaning nvarchar(32), @Columns nvarchar(max)",
            "@OutcomeMeaning IS NULL",
            "@OutcomeMeaning = N'" + pending + "'",
            actorKind + " = N'" + runner + "'",
            "(" + personAnswer + " AND " + sameDecision + ")",
            Migrator);
        Function(w, "fn_ApprovalOutcomeWriter", "@OutcomeMeaning nvarchar(32), @Id varchar(36), @PerformedByActorKind nvarchar(32), @PerformedByPrincipalId nvarchar(64), @Columns nvarchar(max)",
            "@OutcomeMeaning IS NULL",
            "@OutcomeMeaning NOT IN (" + List(runnerOutcomes) + ")",
            actorKind + " = N'" + runner + "'",
            "(" + personAnswer + " AND (@Id = " + answered + " OR @PerformedByActorKind = N'" + engineKind + "') AND " + byCaller + " AND " + sameDecision + ")",
            Migrator);
        Function(w, "fn_AssessmentOpen", "@TierDecisionId nvarchar(64)",
            "@TierDecisionId IS NULL",
            Migrator);
        Function(w, "fn_GapRunOpen", "@FinishedOn nvarchar(40)",
            "@FinishedOn IS NULL",
            Migrator);

        Policy(w, PolicyName, PolicyPredicates(TablesOf(catalog, 1)));
        return w.ToString();
    }

    // Every filter and block predicate of the one security policy on the given tables: the filters first, then the
    // blocks, both in table order. The filters and the blocks go into one policy (see 0002's header): two enabled
    // policies on one table are refused.
    private static List<string> PolicyPredicates(IEnumerable<EntityInfo> entities)
    {
        EntityInfo[] tables = entities.ToArray();
        var filters = new List<string>();
        foreach (EntityInfo e in tables)
        {
            filters.Add("ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON " + e.QualifiedTable);
            if (e.Storage == EntityStorage.Temporal)
            {
                filters.Add("ADD FILTER PREDICATE [security].[fn_HasCaller]([Id]) ON " + e.QualifiedHistoryTable);
            }
        }

        var blocks = new List<string>();
        foreach (EntityInfo e in tables)
        {
            if (e.IsConfiguration && e.Key != "configuration-draft")
            {
                blocks.Add("ADD BLOCK PREDICATE [security].[fn_ConfigWriter]([Id]) ON " + e.QualifiedTable + " AFTER INSERT");
                if (e.Storage != EntityStorage.AppendOnlyLedger)
                {
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_ConfigWriter]([Id]) ON " + e.QualifiedTable + " AFTER UPDATE");
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_ConfigWriter]([Id]) ON " + e.QualifiedTable + " BEFORE DELETE");
                }
            }

            switch (e.Key)
            {
                case "configuration-draft":
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_DraftOpen]([DraftStatus]) ON " + e.QualifiedTable + " BEFORE UPDATE");
                    break;
                case "decision":
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_DecisionOpen]([StatusMeaning], [SupersededById]) ON " + e.QualifiedTable + " BEFORE UPDATE");
                    break;
                case "approval-record":
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_ApprovalPending]([OutcomeMeaning], [Columns]) ON " + e.QualifiedTable + " BEFORE UPDATE");
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_ApprovalOutcomeWriter]([OutcomeMeaning], [Id], [PerformedByActorKind], [PerformedByPrincipalId], [Columns]) ON " + e.QualifiedTable + " AFTER INSERT");
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_ApprovalOutcomeWriter]([OutcomeMeaning], [Id], [PerformedByActorKind], [PerformedByPrincipalId], [Columns]) ON " + e.QualifiedTable + " AFTER UPDATE");
                    break;
                case "tier-assessment":
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_AssessmentOpen]([TierDecisionId]) ON " + e.QualifiedTable + " BEFORE UPDATE");
                    break;
                case "gap-check-run":
                    blocks.Add("ADD BLOCK PREDICATE [security].[fn_GapRunOpen]([FinishedOn]) ON " + e.QualifiedTable + " BEFORE UPDATE");
                    break;
            }
        }

        return filters.Concat(blocks).ToList();
    }

    // ---- 0003: the app's database user ----

    public static string GenerateAppUser(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        string[] neverDeleted = TablesOf(catalog, 1)
            .Where(e => e.Schema == "ops" && e.DeletePolicy == "never")
            .Select(e => e.QualifiedTable)
            .ToArray();

        var w = new Writer();
        w.Line("-- Azure SQL migration 0003: the app's database user and its least-privilege role (document 22, section 11.1).");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateAppUser from the logical model's delete policies.");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- Variable $(AppIdentityName): the name of the app's user-assigned managed identity, as Microsoft Entra ID shows it.");
        w.Line("-- Empty skips the user (a test server without Microsoft Entra ID). Run by the deployment identity, which is the database");
        w.Line("-- owner; another deployment identity is added to " + MigratorRole + " (and given its DDL rights) by a person.");
        w.Line("--");
        w.Line("-- " + AppRole + ": reads and writes the engine's rows and nothing else. No DDL. No delete in config or audit, and none on the");
        w.Line("-- operational tables whose rows are never deleted (document 22, section 2.5); the engine decides which drafts go.");
        w.Line("-- No read of history tables or ledger views: the engine reads current rows only, and auditors read history elsewhere.");
        w.Line("-- The approval outcome columns are written only in the approval runner's request or in a person's own answer request");
        w.Line("-- (0002, D-38). The separate approval_writer principal of document 22 needs a second identity and connection and is");
        w.Line("-- not in this release.");
        w.Line();
        w.Line("IF DATABASE_PRINCIPAL_ID(N'" + AppRole + "') IS NULL CREATE ROLE [" + AppRole + "];");
        w.Line("IF DATABASE_PRINCIPAL_ID(N'" + MigratorRole + "') IS NULL CREATE ROLE [" + MigratorRole + "];");
        w.Go();
        w.Line("GRANT SELECT, INSERT, UPDATE ON SCHEMA::[config] TO [" + AppRole + "];");
        w.Line("GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[ops] TO [" + AppRole + "];");
        w.Line("GRANT SELECT, INSERT ON SCHEMA::[audit] TO [" + AppRole + "];");
        foreach (string table in neverDeleted)
        {
            w.Line("DENY DELETE ON " + table + " TO [" + AppRole + "];");
        }

        foreach (string schema in Schemas)
        {
            w.Line("DENY ALTER ON SCHEMA::[" + schema + "] TO [" + AppRole + "];");
        }

        w.Go();
        DenyHistoryReads(w);
        w.Line("IF N'$(AppIdentityName)' <> N'' AND DATABASE_PRINCIPAL_ID(N'$(AppIdentityName)') IS NULL");
        w.Line("    EXEC (N'CREATE USER [$(AppIdentityName)] FROM EXTERNAL PROVIDER');");
        w.Line("IF N'$(AppIdentityName)' <> N'' AND NOT EXISTS (");
        w.Line("    SELECT 1 FROM sys.database_role_members AS m");
        w.Line("    WHERE m.[role_principal_id] = DATABASE_PRINCIPAL_ID(N'" + AppRole + "') AND m.[member_principal_id] = DATABASE_PRINCIPAL_ID(N'$(AppIdentityName)'))");
        w.Line("    EXEC (N'ALTER ROLE [" + AppRole + "] ADD MEMBER [$(AppIdentityName)]');");
        w.Go();
        return w.ToString();
    }

    // The app may not read a history table or a ledger view. The names are read from the catalog views when the script
    // runs, so the block denies every one that exists then, and a later script runs it again for the tables it adds.
    private static void DenyHistoryReads(Writer w)
    {
        w.Line("DECLARE @deny nvarchar(max);");
        w.Line("SELECT @deny = STRING_AGG(CAST(N'DENY SELECT ON ' + QUOTENAME(s.[name]) + N'.' + QUOTENAME(o.[name]) + N' TO [" + AppRole + "];' AS nvarchar(max)), NCHAR(10))");
        w.Line("FROM");
        w.Line("(");
        w.Line("    SELECT h.[schema_id], h.[name] FROM sys.tables AS t JOIN sys.tables AS h ON h.[object_id] = t.[history_table_id]");
        w.Line("    WHERE SCHEMA_NAME(t.[schema_id]) IN (N'config', N'ops', N'audit')");
        w.Line("    UNION ALL");
        w.Line("    SELECT v.[schema_id], v.[name] FROM sys.tables AS t JOIN sys.views AS v ON v.[object_id] = t.[ledger_view_id]");
        w.Line("    WHERE SCHEMA_NAME(t.[schema_id]) IN (N'config', N'ops', N'audit')");
        w.Line(") AS o");
        w.Line("JOIN sys.schemas AS s ON s.[schema_id] = o.[schema_id];");
        w.Line("IF @deny IS NOT NULL EXEC sys.sp_executesql @deny;");
        w.Go();
    }

    // ---- 0008: the data taxonomy ----

    // The data taxonomy (D-37, settled by D-41; document 22, B22-14): the tables of C47 to C50 and O25 to O27, the check
    // that an Owner Assignment names exactly one subject, the one security policy again over every table, and the app's
    // history reads denied on the new history tables. The functions of 0002 do not change, so they are not written again.
    public static string GenerateDataTaxonomy(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        IReadOnlyList<EntityInfo> entities = TablesOf(catalog, 8);
        EntityInfo[] checkedTables = catalog.Entities.Where(e => e.SubjectCheck != null).ToArray();
        var w = new Writer();
        w.Line("-- Azure SQL migration 0008: the data taxonomy (D-37, settled by D-41; document 22, B22-14).");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateDataTaxonomy from the logical model compiled into the engine core (model " + ModelVersion(catalog, 8) + ").");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- A deployed database has run 0001 to 0007 and never runs them again, so this script adds what the data taxonomy needs:");
        w.Line("--   1. A table for each data taxonomy entity (" + string.Join(", ", entities.Select(e => e.ModelId)) + "), in the shape of 0001:");
        w.Line("--      system-versioned temporal tables with a history table, like the other class E and V tables.");
        w.Line("--   2. The subject check of " + string.Join(", ", checkedTables.Select(e => e.ModelId + " " + e.LogicalName)) + " (document 22, section 2.6): exactly one subject column");
        w.Line("--      holds a value, and Subject Kind names it. An empty Subject Kind means the first subject, so every row written");
        w.Line("--      before the data taxonomy, which names its application only, passes. The check reads the row's JSON as the store");
        w.Line("--      writes it, and the store makes the same check before a write reaches the database (EntityInfo.SubjectCheck).");
        w.Line("--      O09 Decision's subjects stay the engine's to check: its tools also write Subject Application beside a subject of");
        w.Line("--      another kind, and its frozen ledger rows could never be corrected.");
        w.Line("--   3. The one security policy of 0002, dropped before the subject check changes a table it covers and created again");
        w.Line("--      over every table, the new ones included, because a schema-bound policy names each table it covers. The");
        w.Line("--      predicate functions of 0002 are unchanged.");
        w.Line("--   4. The app's reads of the new history tables denied, as 0003 does for the others. The schema grants of 0003 cover");
        w.Line("--      the new tables; none of them is in the list the app may never delete from.");
        w.Line("-- Every statement checks before it acts, so the script can run again after a stop part way.");
        w.Line();
        Tables(w, entities);

        // The policy is schema-bound to every table it names, so it goes before the constraint changes a table it covers,
        // and comes back over every table once they are done.
        w.Line("IF OBJECT_ID(N'[security].[" + PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + PolicyName + "];");
        w.Go();
        foreach (EntityInfo e in checkedTables)
        {
            SubjectCheck check = e.SubjectCheck!;
            string name = "CK_" + e.Table + "_" + check.Name;
            w.Line("IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE [name] = N'" + name + "' AND [parent_object_id] = OBJECT_ID(N'" + e.QualifiedTable + "'))");
            w.Line("    ALTER TABLE " + e.QualifiedTable + " WITH CHECK ADD CONSTRAINT [" + name + "] CHECK");
            w.Line("    (");
            w.Line("        " + string.Join("\n        + ", check.Subjects.Select(s => "CASE WHEN " + Member(s.Value) + " IS NULL THEN 0 ELSE 1 END")) + " = 1");
            w.Line("        AND");
            w.Line("        (");
            w.Line("            (" + Member(check.KindColumn) + " IS NULL AND " + Member(check.Subjects[0].Value) + " IS NOT NULL)");
            foreach (KeyValuePair<string, string> subject in check.Subjects)
            {
                w.Line("            OR (" + Member(check.KindColumn) + " = N'" + subject.Key + "' AND " + Member(subject.Value) + " IS NOT NULL)");
            }

            w.Line("        )");
            w.Line("    );");
            w.Go();
        }

        Policy(w, PolicyName, PolicyPredicates(TablesUpTo(catalog, 8)));
        DenyHistoryReads(w);
        return w.ToString();
    }

    // ---- 0011: the promoted columns of the engine's filtered reads ----

    // The engine's filtered reads that grew with the rows of a table (sql/README.md, "Reads that grow with the
    // rows"): a nullable promoted column per indexed read, its own nonclustered index, and the security of 0008 again.
    // The store writes each column in the same statement as the row's JSON, and the migration runner fills the rows
    // written before (SqlServerMigrations.Fill), so the script adds the columns empty.
    public static string GeneratePromotedIndexes(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        int migration = EntityCatalog.IndexedReadsMigration;
        EntityInfo[] altered = catalog.Entities.Where(e => AddedColumns(e, migration).Count > 0).ToArray();
        var w = new Writer();
        w.Line("-- Azure SQL migration 0011: the promoted columns of the engine's filtered reads.");
        w.Line("-- Generated by SqlServerSchemaScript.GeneratePromotedIndexes from the entity catalog (EntityCatalog.IndexedReads) and the");
        w.Line("-- logical model compiled into the engine core (model " + ModelVersion(catalog, EntityCatalog.IndexedReadsMigration) + ").");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- A filtered read of the engine compared JSON_VALUE of the row's JSON, so it read every row of its entity. This script adds,");
        w.Line("-- for each column the engine narrows a read by, a nullable promoted column with its own nonclustered index, on " + altered.Length + " tables:");
        w.Line("--   " + string.Join(", ", altered.Select(e => e.ModelId)) + ".");
        w.Line("--   1. The one security policy of 0002 and 0008 is dropped first: it is schema-bound to every table it names.");
        w.Line("--   2. Each column is added empty. A nullable column is the one schema change a system-versioned temporal table and an");
        w.Line("--      updatable ledger table take, and both add it to their history table too. No column goes on an append-only");
        w.Line("--      ledger table or on a table behind the configuration writer's block predicate.");
        w.Line("--   3. Each column gets its index. The text columns compare ordinally (binary collation); the store filters every");
        w.Line("--      read exactly, so the rows a read answers do not change.");
        w.Line("--   4. The security policy is created again over every table, and the app's reads of history tables and ledger views");
        w.Line("--      are denied again, as 0008 does.");
        w.Line("-- The store writes each column in the same statement as the row's JSON. The migration runner then fills the column of");
        w.Line("-- every row written before, from its JSON, in batches, each time it runs (SqlServerMigrations.Fill), so a row an older");
        w.Line("-- build wrote during the upgrade is filled by the next run.");
        w.Line("-- Every statement checks before it acts, so the script can run again after a stop part way.");
        w.Line("-- The runner applies the script in one transaction (the line below), so a stop part way rolls it all back and the");
        w.Line("-- policy is never left off. Requests wait for the transaction while it holds its locks.");
        w.Line(SqlServerMigrations.OneTransactionMarker);
        w.Line();
        w.Line("IF OBJECT_ID(N'[security].[" + PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + PolicyName + "];");
        w.Go();
        foreach (EntityInfo e in altered)
        {
            w.Line("-- " + e.ModelId + " " + e.LogicalName + " (" + e.Key + "): " + StorageText(e.Storage) + ".");
            foreach (PromotedColumn column in AddedColumns(e, migration))
            {
                w.Line("IF COL_LENGTH(N'" + e.QualifiedTable + "', N'" + column.SqlName + "') IS NULL");
                w.Line("    ALTER TABLE " + e.QualifiedTable + " ADD [" + column.SqlName + "] " + column.SqlType + " NULL;");
            }

            w.Go();
            foreach (PromotedColumn column in AddedColumns(e, migration))
            {
                Index(w, e, "IX_" + e.Table + "_" + column.SqlName, unique: false, new[] { column.SqlName });
            }

            w.Go();
        }

        Policy(w, PolicyName, PolicyPredicates(TablesUpTo(catalog, migration)));
        DenyHistoryReads(w);
        return w.ToString();
    }

    // ---- 0012: O28 State Snapshot ----

    // The daily state figures (wave 8, W8-01-5): O28's table as an append-only ledger table, created with its promoted
    // Snapshot Day and that column's unique index (never a column added to an append-only ledger table after, which
    // 0011's rule forbids), and the security of 0011 again over every table, the new one included.
    public static string GenerateStateSnapshot(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        int migration = EntityCatalog.StateSnapshotMigration;
        IReadOnlyList<EntityInfo> entities = TablesOf(catalog, migration);
        var w = new Writer();
        w.Line("-- Azure SQL migration 0012: O28 State Snapshot, the state figures of one UTC day (wave 8, W8-01).");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateStateSnapshot from the logical model compiled into the engine core (model " + ModelVersion(catalog, migration) + ").");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- A deployed database has run 0001 to 0011 and never runs them again, so this script adds the daily snapshot of counts:");
        w.Line("--   1. The one security policy of 0002, 0008 and 0011 is dropped first: it is schema-bound to every table it names.");
        w.Line("--   2. A table for " + string.Join(", ", entities.Select(e => e.ModelId + " " + e.LogicalName)) + ", in the shape of 0001: an append-only ledger table, like the other");
        w.Line("--      class A tables, so a row is inserted once and never changed. Its promoted Snapshot Day is created with the table,");
        w.Line("--      with a unique index: one row per UTC day, and two daily checks racing on one day meet it. 0011's rule that no");
        w.Line("--      column goes on an append-only ledger table is about adding one to a table that holds rows already.");
        w.Line("--   3. The security policy is created again over every table, the new one included, with its filter predicate. The");
        w.Line("--      predicate functions of 0002 are unchanged, and no block predicate is needed: an append-only ledger table refuses");
        w.Line("--      an update on its own, and the engine's guard refuses every other writer (snapshot.engine-only).");
        w.Line("--   4. The app may never delete from the new table, as 0003 denies it for the other operational tables whose rows are");
        w.Line("--      never deleted (the append-only ledger table refuses a delete too), and its reads of history tables and ledger views");
        w.Line("--      are denied again, as 0003 does, so the new table's ledger view is denied too. The schema grants of 0003 cover it.");
        w.Line("-- Every statement checks before it acts, so the script can run again after a stop part way.");
        w.Line("-- The runner applies the script in one transaction (the line below), so a stop part way rolls it all back and the");
        w.Line("-- policy is never left off. Requests wait for the transaction while it holds its locks.");
        w.Line(SqlServerMigrations.OneTransactionMarker);
        w.Line();
        w.Line("IF OBJECT_ID(N'[security].[" + PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + PolicyName + "];");
        w.Go();
        Tables(w, entities);
        foreach (EntityInfo e in entities.Where(e => e.Schema == "ops" && e.DeletePolicy == "never"))
        {
            w.Line("DENY DELETE ON " + e.QualifiedTable + " TO [" + AppRole + "];");
        }

        w.Go();
        Policy(w, PolicyName, PolicyPredicates(TablesUpTo(catalog, migration)));
        DenyHistoryReads(w);
        return w.ToString();
    }

    // ---- 0013: O29 Fix Request and the Team Lead column ----

    // Wave 9 (W9-04-11, W9-05-3): O29's table, in the shape of 0001 (a class M entity, so a system-versioned temporal table)
    // with its promoted columns and their indexes created with it, the Principal Reference table's promoted Team Lead and
    // its index added empty, and the security of 0012 again over every table, the new one included.
    public static string GenerateFixRequest(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        int migration = EntityCatalog.FixRequestMigration;
        IReadOnlyList<EntityInfo> entities = TablesOf(catalog, migration);
        EntityInfo[] altered = catalog.Entities.Where(e => AddedColumns(e, migration).Count > 0).ToArray();
        var w = new Writer();
        w.Line("-- Azure SQL migration 0013: O29 Fix Request, and the promoted Team Lead of the Principal Reference table (wave 9).");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateFixRequest from the entity catalog and the logical model compiled into the engine core (model " + ModelVersion(catalog, migration) + ").");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- A deployed database has run 0001 to 0012 and never runs them again, so this script adds:");
        w.Line("--   1. The one security policy of 0002, 0008, 0011 and 0012 is dropped first: it is schema-bound to every table it names.");
        w.Line("--   2. A table for " + string.Join(", ", entities.Select(e => e.ModelId + " " + e.LogicalName)) + ", in the shape of 0001: a class M entity, so a system-versioned");
        w.Line("--      temporal table, with its promoted Asked Principal, Subject Application and State created with it, and an index on");
        w.Line("--      each of the first two: the asked person's My work and the board's \"asked\" line read by them.");
        w.Line("--   3. On " + string.Join(", ", altered.Select(e => e.ModelId + " " + e.LogicalName)) + ": the promoted Team Lead, added empty with its own index, as 0011");
        w.Line("--      adds a column (a nullable column is the one schema change a temporal table takes, with its history table). whoami");
        w.Line("--      reads the teams a person leads by it on every page load. No row written before this script has a lead, so there");
        w.Line("--      is nothing to fill.");
        w.Line("--   4. The security policy is created again over every table, the new one included, with its filter predicate. The");
        w.Line("--      predicate functions of 0002 are unchanged.");
        w.Line("--   5. The app may never delete from the new table (a fix request is never deleted), as 0003 denies it for the other");
        w.Line("--      operational tables whose rows are never deleted, and its reads of history tables and ledger views are denied");
        w.Line("--      again, as 0003 does, so the new table's history table is denied too. The schema grants of 0003 cover it.");
        w.Line("-- Every statement checks before it acts, so the script can run again after a stop part way.");
        w.Line("-- The runner applies the script in one transaction (the line below), so a stop part way rolls it all back and the");
        w.Line("-- policy is never left off. Requests wait for the transaction while it holds its locks.");
        w.Line(SqlServerMigrations.OneTransactionMarker);
        w.Line();
        w.Line("IF OBJECT_ID(N'[security].[" + PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + PolicyName + "];");
        w.Go();
        Tables(w, entities);
        foreach (EntityInfo e in altered)
        {
            w.Line("-- " + e.ModelId + " " + e.LogicalName + " (" + e.Key + "): " + StorageText(e.Storage) + ".");
            foreach (PromotedColumn column in AddedColumns(e, migration))
            {
                w.Line("IF COL_LENGTH(N'" + e.QualifiedTable + "', N'" + column.SqlName + "') IS NULL");
                w.Line("    ALTER TABLE " + e.QualifiedTable + " ADD [" + column.SqlName + "] " + column.SqlType + " NULL;");
            }

            w.Go();
            foreach (PromotedColumn column in AddedColumns(e, migration).Where(c => c.Indexed))
            {
                Index(w, e, "IX_" + e.Table + "_" + column.SqlName, unique: false, new[] { column.SqlName });
            }

            w.Go();
        }

        foreach (EntityInfo e in entities.Where(e => e.Schema == "ops" && e.DeletePolicy == "never"))
        {
            w.Line("DENY DELETE ON " + e.QualifiedTable + " TO [" + AppRole + "];");
        }

        w.Go();
        Policy(w, PolicyName, PolicyPredicates(TablesUpTo(catalog, migration)));
        DenyHistoryReads(w);
        return w.ToString();
    }

    // ---- 0014: one open O29 Fix Request per item ----

    // Wave 10 (W10-06; S9-06). The engine refuses a second ask while one is open, inside the call's transaction, so two
    // calls that race could both pass that check and both commit. This script makes the database hold the model's key:
    // O29's promoted Signal Key, Item Entity and Item Id, added empty and filled from the rows' JSON with the runner's own
    // fill statements, a stop when two open requests already share an item, then the unique index on the three, filtered
    // to open requests, and the security of 0013 again.
    public static string GenerateFixRequestOpenItem(EntityCatalog catalog)
    {
        if (catalog == null)
        {
            throw new ArgumentNullException(nameof(catalog));
        }

        int migration = EntityCatalog.FixRequestOpenItemMigration;
        EntityInfo e = catalog.Get("fix-request");
        PromotedColumn[] added = AddedColumns(e, migration).ToArray();
        UniqueScope scope = e.UniqueScope ?? throw new InvalidOperationException(e + ": the one open request per item counts open requests, so its unique key has a scope.");
        if (added.Length == 0 || !added.SequenceEqual(e.UniqueColumns) || added.Select(c => c.UniqueGroup).Distinct(StringComparer.Ordinal).Count() != 1)
        {
            throw new InvalidOperationException(e + ": migration " + migration + " adds exactly the columns of its one unique key.");
        }

        string index = "UX_" + e.Table + "_" + added[0].UniqueGroup;
        string[] names = added.Select(c => c.SqlName).ToArray();
        var w = new Writer();
        w.Line("-- Azure SQL migration 0014: one open O29 Fix Request per item, held by the database (wave 10, W10-06).");
        w.Line("-- Generated by SqlServerSchemaScript.GenerateFixRequestOpenItem from the entity catalog and the logical model compiled into the engine core (model " + ModelVersion(catalog, migration) + ").");
        w.Line("-- Do not edit by hand: run the local server's schema-script command, or the store tests with PRODUCT_WRITE_SQL=1.");
        w.Line("--");
        w.Line("-- A deployed database has run 0001 to 0013 and never runs them again. The engine refuses a second ask for an item while");
        w.Line("-- one is open (fix.already-asked), inside the call's transaction, so two calls that race could both pass that check and");
        w.Line("-- both commit. This script makes the database refuse the second, as the model's key says (" + e.ModelId + " Signal Key, Item Entity");
        w.Line("-- and Item Id, among open requests):");
        w.Line("--   1. The one security policy of 0002 to 0013 is dropped first: it is schema-bound to every table it names.");
        w.Line("--   2. On " + e.ModelId + " " + e.LogicalName + ": the promoted " + string.Join(", ", names.Take(names.Length - 1)) + " and " + names[names.Length - 1] + ", added empty (a nullable");
        w.Line("--      column is the one schema change a temporal table takes, with its history table). Each holds one character more");
        w.Line("--      than the engine's own limit, so the escape of a value that ends in a space always fits.");
        w.Line("--   3. Each column is filled from the rows' JSON in the form the store writes (a value that ends in a space or in U+FFFF");
        w.Line("--      gains one U+FFFF, so SQL Server's padding never makes two items one), with the statements the migration runner");
        w.Line("--      runs on every run after it (SqlServerMigrations.Fill), which fill a row an older build writes during the upgrade.");
        w.Line("--   4. The script stops with error 50014, and nothing of it stays, when two open requests already ask for one item:");
        w.Line("--      withdraw one of them with the earlier build, then run the migration again.");
        w.Line("--   5. " + index + ": a unique index on the three, filtered to open requests (" + scope.SqlFilter + "). A closed");
        w.Line("--      request holds no value, so the item can be asked again once its request closes. The store answers the index's");
        w.Line("--      refusal as a conflict, and the engine runs the call once more and refuses it as fix.already-asked.");
        w.Line("--   6. The security policy is created again over every table, unchanged, and the app's reads of history tables and");
        w.Line("--      ledger views are denied again, as 0013 does.");
        w.Line("-- Every statement checks before it acts, so the script can run again after a stop part way.");
        w.Line("-- The runner applies the script in one transaction (the line below), so a stop part way rolls it all back and the");
        w.Line("-- policy is never left off. Requests wait for the transaction while it holds its locks.");
        w.Line(SqlServerMigrations.OneTransactionMarker);
        w.Line();
        w.Line("IF OBJECT_ID(N'[security].[" + PolicyName + "]', N'SP') IS NOT NULL DROP SECURITY POLICY [security].[" + PolicyName + "];");
        w.Go();
        w.Line("-- " + e.ModelId + " " + e.LogicalName + " (" + e.Key + "): " + StorageText(e.Storage) + ".");
        foreach (PromotedColumn column in added)
        {
            w.Line("IF COL_LENGTH(N'" + e.QualifiedTable + "', N'" + column.SqlName + "') IS NULL");
            w.Line("    ALTER TABLE " + e.QualifiedTable + " ADD [" + column.SqlName + "] " + column.SqlType + " NULL;");
        }

        w.Go();
        foreach (PromotedColumn column in added)
        {
            w.Line("-- " + column.SqlName + " from each row's " + column.JsonName + ".");
            w.Line(SqlServerMigrations.FillStatement(e, column));
            w.Go();
        }

        string where = string.Join(" AND ", names.Select(n => "[" + n + "] IS NOT NULL").Concat(new[] { scope.SqlFilter }));
        w.Line("IF EXISTS");
        w.Line("(");
        w.Line("    SELECT 1 FROM " + e.QualifiedTable);
        w.Line("    WHERE " + where);
        w.Line("    GROUP BY " + string.Join(", ", names.Select(n => "[" + n + "]")));
        w.Line("    HAVING COUNT(*) > 1");
        w.Line(")");
        w.Line("BEGIN");
        w.Line("    THROW 50014, N'Migration 0014 makes the database hold one open fix request per item, but two open fix requests already ask for one item. Withdraw one of them with the earlier build, then run the migration again.', 1;");
        w.Line("END;");
        w.Go();
        Index(w, e, index, unique: true, names, scope);
        w.Go();
        Policy(w, PolicyName, PolicyPredicates(TablesUpTo(catalog, migration)));
        DenyHistoryReads(w);
        return w.ToString();
    }

    // The tables that exist once a migration has run: those it and every earlier migration created. A script's security
    // policy names exactly these, so an earlier script, generated again from a later model, never names a table it does
    // not create.
    private static IEnumerable<EntityInfo> TablesUpTo(EntityCatalog catalog, int migration)
    {
        return catalog.Entities.Where(e => TableMigration(e) <= migration);
    }

    // The model version a script names in its header (ScriptModelVersions).
    private static string ModelVersion(EntityCatalog catalog, int migration)
    {
        return ScriptModelVersions.TryGetValue(migration, out string? version) ? version : catalog.ModelVersion;
    }

    // A member of the row's JSON as the subject check reads it: its scalar value, ordinal, with the empty string as null.
    private static string Member(string jsonName)
    {
        return "NULLIF(JSON_VALUE([Columns], N'$." + jsonName + "'), N'') COLLATE Latin1_General_BIN2";
    }

    private static string StorageText(EntityStorage storage)
    {
        switch (storage)
        {
            case EntityStorage.Temporal:
                return "system-versioned temporal table";
            case EntityStorage.UpdatableLedger:
                return "updatable ledger table";
            default:
                return "append-only ledger table";
        }
    }

    // A unique index leaves out the rows with an empty part, as a Dataverse alternate key does, and the rows outside its
    // key's scope (EntityInfo.UniqueScope), when it has one.
    private static void Index(Writer w, EntityInfo e, string name, bool unique, string[] columns, UniqueScope? scope = null)
    {
        w.Line("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE [object_id] = OBJECT_ID(N'" + e.QualifiedTable + "') AND [name] = N'" + name + "')");
        string filter = unique
            ? " WHERE " + string.Join(" AND ", columns.Select(c => "[" + c + "] IS NOT NULL").Concat(scope == null ? Enumerable.Empty<string>() : new[] { scope.SqlFilter }))
            : string.Empty;
        w.Line("    CREATE " + (unique ? "UNIQUE " : string.Empty) + "INDEX [" + name + "] ON " + e.QualifiedTable + " (" + string.Join(", ", columns.Select(c => "[" + c + "]")) + ")" + filter + ";");
    }

    private static void Function(Writer w, string name, string parameters, params string[] allowedWhen)
    {
        w.Line("CREATE OR ALTER FUNCTION [security].[" + name + "] (" + parameters + ")");
        w.Line("RETURNS TABLE");
        w.Line("WITH SCHEMABINDING");
        w.Line("AS");
        w.Line("RETURN SELECT 1 AS [Allowed]");
        for (int i = 0; i < allowedWhen.Length; i++)
        {
            w.Line((i == 0 ? "    WHERE " : "       OR ") + allowedWhen[i] + (i == allowedWhen.Length - 1 ? ";" : string.Empty));
        }

        w.Go();
    }

    private static void Policy(Writer w, string name, IReadOnlyList<string> predicates)
    {
        w.Line("CREATE SECURITY POLICY [security].[" + name + "]");
        for (int i = 0; i < predicates.Count; i++)
        {
            w.Line("    " + predicates[i] + (i < predicates.Count - 1 ? "," : string.Empty));
        }

        w.Line("WITH (STATE = ON, SCHEMABINDING = ON);");
        w.Go();
    }

    private static string List(IEnumerable<string> values)
    {
        return string.Join(", ", values.Select(v => "N'" + v + "'"));
    }

    // Text with "\n" line ends, whatever the platform.
    private sealed class Writer
    {
        private readonly StringBuilder _text = new();

        public void Line(string line = "")
        {
            _text.Append(line).Append('\n');
        }

        public void Go()
        {
            _text.Append("GO\n\n");
        }

        public override string ToString()
        {
            return _text.ToString().TrimEnd('\n') + "\n";
        }
    }
}
