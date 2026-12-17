# Azure SQL scripts

The schema of the Azure SQL store (`Product.Azure.Stores.SqlServer`). The scripts are compiled into that assembly and
applied in file order by `SqlServerMigrations`, which records each one in `host.SchemaVersion`.

| File | Written | What it does |
|---|---|---|
| `0001-tables.sql` | Generated | One table per first-release entity of the logical model, in the schema of its kind (`config`, `ops`, `audit`), with its history class applied: system-versioned temporal tables, updatable ledger tables for C46, O08, O09 and O10, append-only ledger tables for C02, O14, O20 and O24 (document 22, sections 2.3 and 11.2) |
| `0002-security.sql` | Generated | Row-level security on `SESSION_CONTEXT`: a filter predicate that hides every product row from a connection without a caller, and block predicates that back up the engine's guard (document 22, section 11.3) |
| `0003-app-user.sql` | Generated | The `product_app` role (read and write the engine's rows, no DDL, no delete where the model never deletes, no read of history tables or ledger views), the `product_migrator` role, and the app's managed identity as a database user in `product_app` |
| `0004-host.sql` | By hand | `host.RateLimitCounter`, the Tool Policy call counters, and the app's read of `host.SchemaVersion` |
| `0005-approval-outbox.sql` | By hand | `host.ApprovalOutbox`, the approval runner's work list: one row per Approval Record the engine opens, written in the same transaction as the engine's rows. IDs, states and times only. The app reads, inserts and updates it and never deletes from it |
| `0006-store-keys.sql` | By hand | `host.StoreKey`, the keys the logical model asks the store to enforce beyond the unique indexes of 0001: one row per key value of an engine row, with the entity, the key's name and the value's SHA-256 as the primary key. Hashes and IDs only. The app reads, inserts and deletes its rows and never updates them. Runs only on a database whose engine tables are still empty |
| `0007-record-numbers.sql` | By hand | `host.RecordNumber`, the last record number the engine gave per entity (document 25, B25-9). The store reserves the next number in a transaction of its own: it locks the entity's counter row, reads the highest number with the prefix that the entity's table holds, and moves the counter one above the larger. Entity keys and numbers only. The app reads, inserts and updates it and never deletes from it. Builds nothing from existing rows: the first number counts what the table holds |
| `0008-data-taxonomy.sql` | Generated | The data taxonomy (D-37; document 22, B22-14): the seven tables of C47 to C50 and O25 to O27 as system-versioned temporal tables in the shape of `0001`; `CK_OwnerAssignment_OneSubject`, a check on the row's JSON that exactly one of Business Application, Subject Data Domain and Subject Data Location holds a value and Subject Kind names it (an empty kind means the application, so every existing row passes `WITH CHECK`); the one security policy dropped and created again over every table; and the app's reads of the new history tables denied, as `0003` does for the others. `SqlServerSchemaScript.LaterTables` says which migration creates each table that came after the first release |
| `0009-location-key-in-service.sql` | By hand | The Data Location key (Data Platform and External Id) counts the locations in service: no Retired On, and not archived, as the engine counts them (wave 4b). Removes the key rows of archived locations, so a draft location withdrawn under an earlier build gives its External Id back. Changes no engine row |
| `0010-seed-bundle.sql` | By hand | `host.SeedBundle`, the seed each version of the working set came from: the shipped presets and overlays composed as one bundle (never the client binding patch), its preset keys, its Content Hash and when it was staged, written by the local server's `seed`, `bootstrap` and `upgrade-configuration` commands. A row names either the version it gave (seed and bootstrap) or its upgrade draft (upgrade). The app reads and inserts rows and never updates or deletes them. Builds nothing from existing rows: a version from an earlier build has no kept seed |
| `0011-promoted-indexes.sql` | Generated | The promoted columns of the engine's filtered reads (`EntityCatalog.IndexedReads`): a nullable column with a nonclustered index of its own for each reference or key the engine narrows a read by, on the temporal and updatable ledger tables that take one; the one security policy dropped and created again over every table, and the app's history reads denied again, as `0008` does. The columns are added empty; the migration runner fills them from the rows' JSON on every run once the schema is at version 11 (see "Reads that grow with the rows") |
| `0012-state-snapshot.sql` | Generated | O28 State Snapshot (wave 8, W8-01): the daily state figures, counts only, one row per UTC day, as an append-only ledger table created with its promoted `SnapshotDay` (`nvarchar(10)`, binary collation) and that column's unique index `UX_StateSnapshot_SnapshotDay`, which holds the model's key and which the snapshot reads seek by; the one security policy dropped and created again over every table, with the new table's filter predicate (no block predicate: the ledger table refuses an update, and the engine's guard refuses every writer but the daily check); the app's delete denied and its history and ledger view reads denied again. In one transaction, like `0011`. The host requires schema version 12. Built and tested offline (its text in `SqlScriptTests`, the drift test, and the same entity on SQLite) and on Azure SQL on 2026-12-06: `StateSnapshotSqlTests` is written and runs at the next Azure SQL run ("Run against a live database") |
| `0013-fix-request.sql` | Generated | O29 Fix Request and the team lead (wave 9, W9-04 and W9-05): the one security policy dropped first; a table for O29 Fix Request in the shape of `0001`, a class M entity, so a system-versioned temporal table, with its promoted Asked Principal, Subject Application and State and an index on each of the first two (the asked person's My work and the health board's "asked" line read by them); on O05 Principal Reference the promoted Team Lead, added empty with its own index, which whoami reads; then the security policy created again over every table, the new one included. Written by `SqlServerSchemaScript.GenerateFixRequest`. Applied from empty on Azure SQL on 2026-12-06 ("`0013` on Azure SQL" below) |
| `0014-fix-request-open-item.sql` | Generated | One open O29 Fix Request per item (wave 10, W10-06; S9-06), in one transaction: the policy dropped; the promoted `SignalKey`, `ItemEntity` and `ItemId` (`nvarchar(41)`, `(65)`, `(201)`, binary collation: one more than the engine's limit, for the escape) added empty and filled from the rows' JSON with the runner's own fill statements; a stop with error 50014 when two open requests already share an item; the unique index `UX_FixRequest_OpenItem` on the three, filtered to `[State] = N'open'`; the policy again, unchanged. Written by `SqlServerSchemaScript.GenerateFixRequestOpenItem`; the host requires schema version 14. Built and tested offline; not yet run on Azure SQL ("One open fix request per item" below) |
| `0015-notice-outbox.sql` | By hand | `host.NoticeOutbox` (wave 10, W10-03; claim C-094), the approval runner's notice flow's work list: one row per notice Audit Entry the daily due-state refresh writes (operation `reminder-sent` or `flag-notice-sent`), keyed by its ID and written in the same transaction as the entry. IDs, states and times only (pending, claimed, sent, failed, skipped, and a skip reason from a closed list); the same grants as `0005`: the app reads, inserts and updates it and never deletes from it, and no row-level security. Notices recorded before it stay recorded only. The host requires schema version 15. Built and tested offline (`SqlScriptTests`, `NoticeOutboxStoreTests` on SQLite); not yet run on Azure SQL |

## Who runs them

A deployment identity that owns the database: the server's Microsoft Entra administrator, which maps to `dbo`. The
local server's `migrate` command calls `SqlServerMigrations.Apply` with `Authentication=Active Directory Default`, and the
Azure Developer CLI template's post-provision hook runs that command as the person who deployed; its post-deploy hook
runs the same script again after `azd deploy` and at the end of `azd up`. Another deployment identity needs
`product_migrator` membership and DDL rights from a person.

The app's managed identity never runs DDL. At startup `SqlServerProductStore.EnsureSchema` only checks that
`host.SchemaVersion` has reached the version the build needs and stops the host when it has not.

`0003-app-user.sql` takes one variable in the sqlcmd form: `$(AppIdentityName)`, the managed identity's name as
Microsoft Entra ID shows it. An empty value skips the user, for a test server without Microsoft Entra ID.

Every statement checks before it acts, so a script that stops part way can run again from the start. A recorded
script never runs again. A script that holds the line `-- Runs in one transaction.` (`0011` to `0014`) runs with its record in
one transaction: a stop part way rolls back every batch it ran, so a script that drops the security policy never leaves
it off. Requests wait while that transaction holds its locks.

## Row shape

Each table keeps the engine's rows in the shape of its storage ports: `Id` (the row ID, binary collation), `Key` (the
configuration key path, null for operational rows), `Columns` (the row's columns as canonical JSON in logical names) and
`Version` (the optimistic version). Beside them are the performer of the last write and a few promoted columns the
store copies from the JSON in the same statement: the two unique keys (Audit Entry Request Key, Deployment Record
Idempotency Key), the Configuration Set Version pair, the version probe, the columns the block predicates read, and,
from `0011-promoted-indexes.sql`, the references and keys the engine's filtered reads compare (see "Reads that grow with
the rows").

Audit Entry Request Key is unique on its own, which is stricter than the model's Operation and Request Key pair and is
what the engine's replay lookup reads.

**Unique keys and trailing spaces.** SQL Server pads the shorter of two strings with spaces before it compares them,
under the columns' binary collation (`Latin1_General_BIN2`) and in a unique index too, so "k" and "k " would be one
key there. On the other stores they are two, and the engine's per-caller key rule and its reserved key check count on
that. So the store writes a unique text key (Request Key, Idempotency Key, the Configuration Set Version's set key, the
State Snapshot day and, from `0014`, a Fix Request's Signal Key, Item Entity and Item Id)
that ends in a space or in U+FFFF with one U+FFFF appended (`PromotedColumn.StoredText`). The mapping is one to one: a
stored value ends in U+FFFF only when it was escaped, and no stored value ends in a space, so padding never equates two
keys. The row's JSON keeps the key as sent; only the promoted column holds the escaped form. Every read by one of these
columns (a query, a read of several values, the version rows) sends the escaped form. The length check counts the
escaped form, on every row store alike: a key of 400 characters that ends in a space is refused as a longer one is. No
migration: an older row keeps its unescaped value. No release exists, and the product's own keys never end in a space,
so only a key that a client sent with a trailing space to an Azure SQL store of an earlier build would be missed by a
read now. The store conformance case `UniqueKeysThatDifferOnlyInCaseAMarkOrATrailingSpaceNeverCollide` runs keys that
differ only in case, in a mark or by a trailing space through every store; on Azure SQL it passed in the run of
2026-12-02, as did `RowStoresCountAUniqueKeysEscapeInItsLength`.

## Reads that grow with the rows

A filtered read of the engine (a query by a column, or by one of several values of a column) compared a member of the
row's JSON: `JSON_VALUE` on Azure SQL, `json_extract` on SQLite. No index held those members, so each such read read
every row of its entity, and its cost grew with the rows in the table: in the measurement of 2026-12-01 the logical
reads per engine call grew from about 86 to 179 as rounds added estates. This section says how the reads were found,
what now has an index, and what is left.

**How they were found.** `ReadGrowthTests` in the store tests puts a recorder in front of the SQLite row database and
runs the parity scenario twice: on a new store, and after 20 earlier rounds, each with an estate of its own and the rows
its calls wrote. For each read of each engine call it keeps the kind, the entity, the condition columns and the rows
returned, and asks SQLite for the read's query plan (`EXPLAIN QUERY PLAN` of the same statement text the store runs). A
plan that searches the entity alone reads every row of it. A rows count could not find these reads: a narrowed read
returns only its matching rows even when it scans, and the padded run returned the same rows per call as the plain one.
`PRODUCT_READ_GROWTH_OUT` names a file the test writes the list to.

**What has an index.** `EntityCatalog.IndexedReads` lists each pair of an entity and a column that the engine narrows a
read by, where the column holds a reference to another row or a key: 27 pairs over 19 entities, such as Decision by
Subject Application, Approval Record by Decision, Owner Assignment by Business Application, Tier Assessment by Intake
Request and Deployment Target by External Id.

- **SQLite** gives each listed column a partial expression index on the entity and the same `json_extract` the read
  compares (`IX_Row_<column>`), made if missing on every open, so a file of an earlier build gains them. The read text
  does not change. Without statistics, SQLite takes a search by the entity alone over an index, because the primary
  key also gives the ID order every read asks for, so the store writes the planner's statistics for the `Row` table
  itself on every open (`sqlite_stat1`): fixed numbers that say an entity holds many rows and each index narrows it to a
  few. They describe the shape of the data, not its size, and nothing in the product runs an `ANALYZE` that measures
  the `Row` table (the store's own `ANALYZE sqlite_schema` only loads the statistics it wrote).
- **Azure SQL** gets a promoted column for each listed pair whose table takes one, with a nonclustered index of its
  own, from `0011-promoted-indexes.sql`: 21 columns on 14 tables. A nullable column is the one schema change a
  system-versioned temporal table and an updatable ledger table take, so no computed column is used and versioning
  stays on. No column goes on an append-only ledger table or on a live configuration table. The script drops the one
  security policy first, because it is schema-bound to the tables, then creates it again over every table and denies
  the app's history reads again, as `0008` does. The runner applies it in one transaction, so a stop part way rolls
  back every change and the policy is never left off; requests wait for it while the indexes build. The store writes
  each column in the same statement as the row's JSON.
- A read on Azure SQL compares the promoted column (`[SubjectApplicationId] = @p0`) when the entity has one for the
  member and the value is non-empty and fits it, and `JSON_VALUE` otherwise: the store writes null for an empty value
  and for one too long to hold, so a read of such a value by the column would miss its rows. A read of several values
  uses the column only when every value fits. The unique keys and the Entra Object Id of the first release are read
  the same way.
- **The case rule.** A promoted text column compares ordinally (binary collation); `JSON_VALUE` compares in the
  database's collation, which may ignore case. The store filters every read exactly, by code point, so a read answers
  the same rows either way, a value that differs in case or in a trailing space included. `PromotedColumnTests` holds
  the case for Azure SQL; it passed there in the run of 2026-12-02.
- **The fill.** `0011` adds the columns empty. Once the schema is at version 11, every run of the migration runner
  sets each column from its row's JSON where the column is null or differs, in batches of 5,000 rows, table by table,
  so it also mends a value an older build left stale when it changed a row's JSON without the column. Since `0014` it
  fills that script's three Fix Request columns too, in the escaped form the store writes. It is safe to run
  again: a row whose column already holds its value is not touched. Each change is an update, so a temporal or ledger
  table keeps a history row for it. The fill runs as the deployment identity; the app identity never runs it.
- **The order of an upgrade.** The template's post-provision hook runs the migrations before the code is deployed, so
  an older build still serving in the upgrade window writes rows without the columns. The new build reads by the
  columns as soon as it starts, so the migration runner has to run once more after the code deploy to fill those
  rows. The template's post-deploy hook does that (`azure.yaml` runs the post-provision script again after `azd
  deploy` and at the end of `azd up`), and so does the demo kit's sandbox deploy step; by hand it is `azd hooks run
  postprovision`. Until it has run, a filtered read can miss a row written in that window: a row the older build
  wrote after the first fill has no column, so the new build does not see it in a read by that reference (a pending
  approval by its decision, an open decision by its subject), and the engine judges a state that is not the stored
  one. The window runs from the new build's start to the end of the post-deploy fill, and it needs writes during the
  upgrade. To keep it closed, hold writes for the upgrade, and if a deploy stops before its hook, run `azd hooks run
  postprovision` at once. A read that falls back to `JSON_VALUE` until a fill has finished is not built; it goes with
  the first release's upgrade path.

**What is left, by design or carried.** `ReadGrowthTests` holds each with its reason, and fails on a new read with no
index and no reason, in the scenario or in the engine's source:

- Reads of a whole entity by design: the directory of principal references a call resolves its caller from, and the
  views and sweeps of the whole estate (the data tree and the due states sweep). They read every row on purpose.
- Open work by status alone (pending approval records, open claims, submitted intakes, changes and drafts, proposed
  decisions): bounded by the items open now. A status is not indexed: it narrows little, and SQLite would take it
  over a reference beside it.
- The store's own configuration reads: the version probe, the set by its key path and the rows of one version, bounded
  by the configuration sets and their activations.
- On Azure SQL, the reads of append-only ledger tables by a column they do not promote: Deployment Record by Change
  Request and Evidence Link by Subject Change Request. They still read every row of their table there; SQLite has
  their indexes.
- Reads made by the MCP and host tools rather than by the engine, such as the whole audit entry reads: the recorder and
  the inventory read the engine's sites only, so these need a pass of their own.

The store suite runs `0011` and the reads by promoted column from empty, with the fill over rows written without the
columns, in `PromotedColumnTests`, and `MigrationTransactionLiveTests` checks that a script in one transaction rolls
back whole. On Azure SQL they passed in the run of 2026-12-02.

## Store keys

The other keys the logical model asks the store to enforce are rows of `host.StoreKey` (`0006-store-keys.sql`): business
keys such as Record Number, Claim Key and Entra Object Id, the configuration keys within the set in force, and alternate
keys such as Link Kind and External Id. The store computes each key's value from the row it writes, takes its SHA-256,
and writes or removes the key row in the same transaction as the engine's row, so the primary key refuses a second row
with the same value in any transaction. The store answers that refusal as a conflict, and the engine retries the call
once, so a concurrent duplicate sees the first result (document 25, section 8). The SQLite store keeps the same table.

- A row holds no value for a key when a part of it is empty, as a unique index ignores nulls and a Dataverse alternate
  key ignores empty values: a document link without a requirement, a portfolio without a parent.
- A live configuration row's key is its key path, unique in its table, retired rows included. Configuration Set is not
  a part: the live tables hold the rows of the working set in force only. A List Value's key path holds its list's key,
  so List Value Key is held as Value List and Key: the model's Key within the set would refuse every shipped preset,
  which uses one value key (such as `other` or `medium`) in several lists.
- The alternate keys of the configuration entities (tier rank, stage rank, a binding's role, group and method, and
  others) count active rows only, as the engine's own checks of tier and stage ranks do: a retired row keeps its values
  and an active row may take them again.
- Technical Component Link Kind and External Id counts components with no Retired On, as the engine's key of the entity
  does, so a resource registered again after its component retired is a new component.
- Data Location Data Platform and External Id counts locations in service: no Retired On, and a status meaning other
  than archived, as the engine counts them. A draft location that is withdrawn is archived with no Retired On, so it
  gives its External Id back for a location added again (`0009-location-key-in-service.sql` removes the key rows that
  an earlier build kept). Data Mapping Data Domain, Data Location and Data Origin counts mappings with no Ended On.
- A string that is a GUID compares without regard to case, as the engine compares Microsoft IDs; other text compares
  exactly, trailing spaces included.
- Within one commit the store removes every value it gives up before it adds any, so values that move between rows (two
  tiers that swap ranks) never collide with themselves.

Three store keys of the model are held back, because a documented engine behavior writes rows they would refuse:
Configuration Set Version Content Hash (a version that returns to earlier content has its hash), Artifact Version
Artifact Name and Version (the record step looks an artifact up by application as well), and Review Business
Application, Review Type and Due On (two changes to one application finished on the same day open two post-change
reviews). `StoreKeyCatalog.HeldBack` gives each reason, and the store tests list every key of the model
(`LogicalModelConformanceTests`), so a key the model adds needs a decision.

`0006-store-keys.sql` builds no key for rows a database already holds, so it stops with error 50006 on a database whose
engine tables hold rows; a database created from these scripts is empty until its first seed or bootstrap. A SQLite file
from an earlier build gets its keys from its rows on first use, and is refused with the key named when two of its rows
share a value.

The fully typed schema in `model/generated/azure-sql-0001-initial.draft.sql` stays the target of a later migration, once
its open questions (circular required foreign keys at the bootstrap, constraints on ledger tables) are settled.

## One open fix request per item

The model's key on O29 Signal Key, Item Entity and Item Id counts open requests only (model 0.3.1, wave 10, W10-06).
The engine refuses a second ask while one is open (`fix.already-asked`), but it checks inside the call's transaction,
so two calls that race could both pass and both commit. The database now refuses the second:

- **Azure SQL** (`0014-fix-request-open-item.sql`): the three promoted columns and `UX_FixRequest_OpenItem`, a unique
  index on them filtered to `[State] = N'open'`. Values are written in the escaped form, so items that differ only by a
  trailing space stay two. The script fills the columns of the rows already there and stops with error 50014, changing
  nothing, when two open requests already share an item. A request an older build writes during the upgrade has the
  columns empty, so the index does not hold it until the runner's fill sets them (the post-deploy hook runs it); a fill
  that meets two open asks for one item stops with the key named, and one of them must be withdrawn first.
- **SQLite**: the same key through the file's one unique index (`UX_Row_UniqueKey`): a closed request writes no unique
  value (`EntityInfo.UniqueScope`). Schema version 6 sets the unique values of a file from an earlier build on first
  use, and refuses a file that holds two open asks for one item, with the key named.
- **How a race surfaces.** The second commit is a `StoreConflictException`; the engine runs the call once more, sees the
  first ask, and refuses as `fix.already-asked` naming it, the same refusal as without a race. No 500.
- The in-memory store leaves the key to the engine, as before.

Tests: `RowStoresHoldOneOpenFixRequestPerItem` (store conformance, every row store), `FixRequestOpenItemTests` (the race
through the engine, a SQLite file from version 5), `SqlScriptTests.TheOpenItemScriptFillsTheKeyColumnsAndHoldsOneOpenFixRequestPerItem`,
and on Azure SQL `FixRequestOpenItemSqlTests` and the Azure SQL case of the conformance test, which run at the next live
run ("Run against a live database").

## The approval outbox

`host.ApprovalOutbox` is not an engine table and is not in the entity catalog. The store writes a pending row when an
engine commit inserts a pending Approval Record, and settles the row (answered, expired or cancelled) when a commit
writes the record's final outcome, in the same transaction as the engine's rows, so the two never disagree after a
commit or a rollback. The approval runner's routes in the host (`/engine/v1/approval-runner/...`) claim rows with a
lease, mark them sent and give them back, each as a compare and set on `RowVersion`. A row holds IDs, states and times
only, never a name or text a person wrote. The SQLite store keeps the same table for local runs and tests.

## The notice outbox

`host.NoticeOutbox` (`0015`, wave 10, W10-03) is the approval outbox's twin for the notices the engine records, and like
it is not an engine table and not in the entity catalog. The store writes a pending row when an engine commit inserts a
notice Audit Entry (operation `reminder-sent`, `flag-notice-sent` or, since wave 13, `outcome-notice-sent`), at the
entry's Occurred On, in the same
transaction, so a committed notice always has its row and a rolled back refresh leaves none. The notice routes in the
host (`/engine/v1/notice-runner/...`) claim rows with a lease, mark them sent and give them back, each as a compare and
set on `RowVersion`, with the approval outbox's attempts and failed after the last one. The host settles a row it finds
no message for as skipped, with a reason from a closed list (`no-recipient`, `no-subject`, `no-persona`,
`before-presenter`, `demo-cap`). Sent and skipped are settled: the store refuses any later change to them. The Admin
page's delivery counts read every row grouped by state in one statement. A row holds IDs, states and times only. The
SQLite store keeps the same table from its schema version 7, added empty to a file of an earlier build.

## The seed bundles

`host.SeedBundle` is not an engine table and is not in the entity catalog; the engine never reads it, and engine dumps
leave it out. A product upgrade compares three things (document 21, section 4.9): the seed the client's version came
from, the seed this build's presets give for the same selection, and the working set in force. The first is the kept
bundle, so each one is written once and never changed: the bootstrap writes the bundle of version 1 after the engine
commits, the seed command writes the bundle of a local or demo version 1, and the upgrade writes the bundle its upgrade
draft proposes, which counts once that draft is activated (the draft's Resulting Version). The store checks on every
read that a bundle's content still hashes to its Content Hash (SHA-256 over canonical JSON, as for a version) and
refuses a row that does not. A bundle holds shipped preset content only, so the table needs no row-level security. The
SQLite store keeps the same table.

## Session context

The store sets these keys on every connection it opens, read-only for the connection's life: `PrincipalId`, `Entry`
(`person`, `ai-client`, `workload` or `setup`), `ActorKind`, `OnBehalfOfId`, `ClientApp`, `ClientAppVerified`, `Roles`,
`CorrelationId` and `EngineOperation` (`read`, `write`, `activation` or `seed`). The host enters the caller for each
request (`StoreCallContext.Enter`) before the engine runs; a connection without a caller sees no product row, and an
engine write without one is refused before it reaches the database.

## Retries

The store retries what Microsoft's guidance for Azure SQL Database calls transient (`SqlTransientRetry`): SqlClient's
own list of transient error numbers plus the connection drops 64, 10053 and 10054. It waits at least 5 seconds before
the first retry and twice as long before each next one, up to 60 seconds, plus up to a quarter more at random; the
options set 0 to 10 retries (3 by default). A second kind of failure is a broken connection: a SqlException with an
error of number 0 and class 20 or more, which a planned failover returned at the moment it cut the connection
(measured on 2026-12-01). Each call site names its rule:

| Rule | Call sites | Retried |
|---|---|---|
| Read | Every read (`Get`, `GetByKey`, `GetMany`, `Query`, `QueryIn`, `ProbeInForce`, `GetVersionRows`, the three outbox reads, the four notice outbox reads, `SeedBundleList`) and the schema check's version read | A transient failure, at the open or after it; a broken connection only after `Open()` returned (setting the session context counts as after the open) |
| Commit | `Apply`, one transaction | As a read, while the failure came before the transaction was told to commit (the server rolls such a transaction back); never during the commit |
| Open only | `Increment`, `NextRecordNumber`, `OutboxSet`, `NoticeSet`, `SeedBundleAdd`: one statement that commits on its own | Only the open and its session context, on a transient failure only; never after the statement was sent, a broken connection included |

A broken connection at `Open()` itself is not retried: on Linux the client's managed network layer reports many failures
to connect as number 0, class 20, so a retry there would spend every attempt on a server that refuses the connection or
is misconfigured. Before it retries a broken connection, the store clears its connection pool once per call, since
after a failover every pooled connection is dead. A failure during the commit leaves its outcome unknown: the
transaction may have been saved. The store never retries it and answers it as `StoreCommitOutcomeUnknownException`,
with the failure as its inner exception; the host and the MCP endpoint answer that as `upstream_unavailable`, with words
that say to read the record first or to send the change again only with the same key. A statement that commits on its
own is never sent twice (a second increment would count twice; a second outbox update would answer "lost the claim" for
an update that was made). The rules and the call sites are tested without a database (`SqlTransientRetryTests`),
through a test seam of the store that the product leaves null: a classifier that marks an exception as transient,
broken or neither, and an open that leaves the connection closed, so a call fails after the open. On Azure SQL,
`SqlRetryLiveTests` passed in the run of 2026-12-02: a broken connection after the open is retried on a read, and a
commit that fails is an unknown outcome, never retried. A planned failover with these rules ran on 2026-12-02: no
operation of the store with the retry rule failed through ("Measured on 2026-12-02").

## Changing a generated script

Change the logical model, rebuild, and run the store tests with `PRODUCT_WRITE_SQL=1`
(`tests/Product.Azure.Stores.Tests`), then review the difference. The tests fail while a generated file differs from
its generator. A change to a table that already exists in a database needs a new numbered script: ledger tables accept
only new nullable columns, and the security policies are schema-bound, so a new script drops and recreates them as
`0002-security.sql` does.

## Run against a live database

The scripts were written without a database; the store tests check their text, and the same store logic runs against
SQLite. In the counted run of 2026-11-28 the store suite ran against a new, empty Azure SQL Database (serverless,
Microsoft Entra only authentication, the test identity as its admin). The tests applied every migration, 0001 to 0010,
from empty, then ran every Azure SQL case of the store conformance, engine parity, approval outbox and seed bundle
tests. 240 of 264 cases passed, none failed, and 24 were skipped: 23 cases of the in-memory store that do not apply to
it, and one Azure SQL case that needs a database of its own. An earlier run, on another new and empty database, found
one fault, in a test: it wrote live configuration rows outside an activation, which the `fn_ConfigWriter` block
predicate refuses. The test now writes them inside an activation, and on Azure SQL it also checks that a plain write of
one is refused. In the run of 2026-12-02, on the wave 7 tree and another new, empty database of the same kind, the tests
applied 0001 to 0011 from empty: 285 of 313 cases passed, none failed, and 28 were skipped (24 cases of the in-memory
store, the one Azure SQL case that needs a database of its own, and the 3 measurement cases). So `0011` and its fill,
the reads by promoted column, the retry rule's live cases, the key escape and the collation witness ran and passed on
Azure SQL. The same day a planned failover ran with the new retry rule, on a database of its own ("Measured on
2026-12-02"). Each database was deleted after its run.

**`0012` on Azure SQL (wave 8).** In the run of 2026-12-06, on the wave 8 tree and another new, empty serverless
database of the same kind (Microsoft Entra only authentication, a firewall rule for this client's address only), on a
temporary server deleted after the run, the tests applied 0001 to 0012 from empty: 287 of 316 cases passed, none
failed, and 29 were skipped (24 cases of the in-memory store, the one Azure SQL case that needs a database of its own,
the 3 measurement cases and the collation witness). `CREATE TABLE ... LEDGER = ON` ran inside `0012`'s one transaction.
Both Azure SQL cases of the state snapshot passed:
`StateSnapshotSqlTests.Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate` (an append-only ledger
table, its unique Snapshot Day index and its filter predicate) and
`StateSnapshotSqlTests.TheDatabaseRefusesAnUpdateADeleteAndASecondRowForTheSameDay` (the database refuses an update that goes
around the store, and a second row for the same day is a store conflict). So the database's own refusal of a changed
or second snapshot is built and tested on Azure SQL, beside the engine's refusal.

**`0013` on Azure SQL (wave 9).** In the run of 2026-12-06, on the wave 9 tree before its security fixes (which change
no store code), on a new, empty serverless database of the same kind, on a temporary server deleted after the run, the
tests applied 0001 to 0013 from empty: of 316 cases, 286 passed, 1 failed and 29 were skipped. The one failure was a
stale assertion, not a store fault: `StateSnapshotSqlTests.Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate`
pinned the applied schema version to exactly 12, and with 0013 it is 13. The test now asks for at least 12; it was not
run again against a live database.

**`0014` and `0015` (wave 10) on Azure SQL.** In the run of 2026-12-16, on the wave 12 tree, on a new, empty serverless
database of the same kind, on a temporary server deleted after the run, the tests applied 0001 to 0015 from empty: of 354
cases, 324 passed, none failed and 30 were skipped. `StateSnapshotSqlTests` passed on it, with the append-only table
refusing a delete as it refuses an update. These cases cover `0014`:
`FixRequestOpenItemSqlTests.Migration14HoldsOneOpenFixRequestPerItemAsAFilteredUniqueIndex`,
`FixRequestOpenItemSqlTests.TheFillSetsTheColumnsAnOlderBuildLeftEmptyAndStopsAtTwoOpenAsksForOneItem` and
`SqlServerConformanceTests.RowStoresHoldOneOpenFixRequestPerItem`.

To run the store suite and the migrations against a database again, set `PRODUCT_TEST_SQLSERVER` to the connection
string of a new, empty Azure SQL Database (or SQL Server 2022) database whose identity owns it, and optionally
`PRODUCT_TEST_SQLSERVER_APP_IDENTITY`. Use a new database for each run: ledger rows can never be deleted. The tests
apply every migration once, from empty, before the first Azure SQL case. Every class with Azure SQL cases runs in one
collection, one case at a time, because the cases share the database and a version one case seeds moves the version
another case reads; each is marked with the trait `Store=SqlServer`, so
`dotnet test --project tests/Product.Azure.Stores.Tests -- --filter-trait Store=SqlServer` runs them alone.

**The collation witness.** `CollationWitnessTests` (trait `Store=SqlServerWitness`, a collection of its own) reads three
collations that ignore case and accents, `Latin1_General_CI_AI`, `Latin1_General_100_CI_AI_SC` and
`SQL_Latin1_General_CP1_CI_AI`, into the CSV files the engine's reserved key check is tested against
(`engine/tests/Product.Engine.Runtime.Tests/CollationWitness`, whose README gives the format). It runs only when both
`PRODUCT_TEST_SQLSERVER` and `PRODUCT_COLLATION_WITNESS_OUT` (the folder for the files) are set; it reads no table and
writes none. For every code point from U+0000 to U+10FFFF but the surrogates, 65,536 at a time, it compares inside a
frame, `N'a' + NCHAR(cp) + N'b' = N'a' + piece + N'b'`, so padding gives no false hit, and sends a supplementary code
point as its surrogate pair. A code point equal to a piece of a reserved form, or to nothing, is written with that
reading, and neighbors with one reading are written as one range. It ran in the run of 2026-12-02:
`Latin1_General_100_CI_AI_SC` gave 714 ranges, and `Latin1_General_CI_AI` and `SQL_Latin1_General_CP1_CI_AI` 480
each. The engine's fold table took up the 22 readings of letters the check missed, and 18 marks that repeat or
lengthen the character before them are carried as known misses (the witness folder's README has the detail).

## Measurements

The counted run used one database and no failover, so it left three costs open. Three opt-in cases in
`tests/Product.Azure.Stores.Tests` measure them (`SqlServerMeasureTests`, trait `Store=SqlServerMeasure`, in a
collection of their own that runs one case at a time). They skip unless `PRODUCT_MEASURE_SQLSERVER` is set, so CI and
every `Store=SqlServer` run leave them out. Their numbers are indicative, never a claim: one serverless database, one
client, one run.

- **The store key rows of a bootstrap** (`TheBootstrapWritesTheseStoreKeyRows`, report `bootstrap-store-keys.json`).
  The engine bootstrap of Balanced with a fictional client binding patch, on the empty store after a small fictional
  directory: the engine rows it writes per entity; the `host.StoreKey` rows per entity and key name, and in total; the
  store key table's reserved and used KB before and after (the partition stats that `sp_spaceused` reads); the
  bootstrap's client milliseconds; and the query stats over the bootstrap (worker time, logical reads, executions),
  split between the statements that touch `[host].[StoreKey]` and all others. The case checks that the key rows equal
  those of the same bootstrap on SQLite, and `BootstrapStoreKeyTests` checks the SQLite rows against the entity catalog
  in CI.
- **The cost of the row-level security predicates per engine call** (`TheRowLevelSecurityCostPerCall`, report
  `rls-cost.json`). Every predicate but the configuration writer's has `DATABASE_PRINCIPAL_ID() = 1` as an OR term
  (the configuration writer's has it only inside its seed branch), so the database owner can skip predicate work that
  the app identity pays. The case therefore calls as a member of `product_app`, as the app's managed
  identity is: the user `measure_app`, created `WITHOUT LOGIN`, through `EXECUTE AS USER` on each new connection. That
  runs through a test seam of the store, which the product leaves null and no public member sets; connection pooling is
  off, because an impersonated connection cannot go back to the pool. Each call runs with its own caller's store call
  context, as the host enters it per request. Seeding runs as the owner, outside the measured part. The phases run in
  the order on, off, on (`ALTER SECURITY POLICY [security].[ProductPolicy] WITH (STATE = OFF)` and back). Each starts
  with `ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE` and one warm-up round that does not count, then
  `PRODUCT_MEASURE_ROUNDS` rounds of the engine calls of the parity scenario (`EngineScenario.cs`), each round with an
  estate and keys of its own. Every round's estate is seeded before the first phase, as the owner, and each round then
  runs its calls on its own estate, so the estate is the same size in each phase and the tables differ between phases
  only by the rows the calls write. Each round still seeds its configuration version as the owner, outside the
  measured part. Per phase: client milliseconds per step (median and p95), and, from the query stats
  around each round, the worker time in microseconds, logical reads and statements per engine call, leaving out the
  harness's own statements (marked `/*eag-measure*/`). The results: on minus off per call, and the drift between the
  two on phases in percent, which shows how much of a difference is noise. The case turns the policy off only on its
  own database, turns it on again in a `finally` block, and ends by checking that `sys.security_policies` shows it
  enabled.
- **What a planned failover returns to the store** (`WhatAPlannedFailoverReturnsToTheStore`, report
  `failover-errors.json`). Two stores on the database: raw (`TransientRetries` 0) and default (3 retries, 5 seconds
  before the first), each with a connection pool of its own (its own Application Name), so the default store's pool
  clear leaves the raw store a no-retry baseline. Every 500 ms each alternates a read of one row and a commit that
  changes it. When probing starts, the case writes the file that `PRODUCT_MEASURE_FAILOVER_SIGNAL` names; the failover
  is then started from outside, and the case never calls Azure management. For every failure: the store, the operation,
  the exception type, every SqlError Number, Class and State, whether `SqlTransientRetry.IsTransient` and
  `IsBrokenConnection` hold, whether a commit's outcome was unknown, and the second. Also: the outage window, the
  operations that failed through the default store's retries, for each store the reads and commits that failed through
  with their numbers and classes and how many commits had an unknown outcome, the longest operation on that store, every
  error number seen, and the numbers not in `SqlTransientRetry.TransientErrorNumbers`. It asserts only that a failover
  was observed. It stops 120 seconds after the first success that follows a failure, or after
  `PRODUCT_MEASURE_FAILOVER_MINUTES`, and fails with "no failover observed" when nothing failed.

A setup runs once per test run, before the first case: it stops unless the database is empty and is not the
`PRODUCT_TEST_SQLSERVER` one, applies every migration, creates `measure_app` in `product_app`, and runs the
bootstrap measurement, so the other cases find version 1 in any order. With unpooled connections SqlClient would ask
for an access token on every open, so the setup keeps each token until five minutes before it expires (a test-only
wrapper around SqlClient's own provider). The reports hold numbers, SQL error numbers, the edition and service
objective, and the retry settings only: never the server, the database, a tenant or an address.

| Variable | What it holds |
|---|---|
| `PRODUCT_MEASURE_SQLSERVER` | Required. The connection string of a new, empty database of its own, never the store tests' database, whose identity owns it (`Authentication=Active Directory Default`) |
| `PRODUCT_MEASURE_OUT` | The folder for the reports. Default: the test run's output folder |
| `PRODUCT_MEASURE_ROUNDS` | The counted rounds per phase of the row-level security case. Default 8 |
| `PRODUCT_MEASURE_PRESET` | The preset of the bootstrap measurement: `balanced` (the default install preset), `starter` or `regulated` |
| `PRODUCT_MEASURE_FAILOVER_SIGNAL` | Required by the failover case: the path of the file it writes when probing starts |
| `PRODUCT_MEASURE_FAILOVER_MINUTES` | The failover case's longest wait. Default 10 |

The command: `dotnet test --project tests/Product.Azure.Stores.Tests -- --filter-trait Store=SqlServerMeasure`. The
row-level security case opens a new connection for each store call, so it takes the longest of the three. The first
measurement ran 20 rounds a phase, about nine hours on the database below (about 8.5 minutes a round); the default is
now 8, 27 rounds in all with the warm-ups. A smaller `PRODUCT_MEASURE_ROUNDS` shortens it further.

The database: a new one for each run, General Purpose serverless, Gen5 at 1 vCore, with auto-pause off, so that a
resume's error 40613 is never taken for the failover's; Microsoft Entra only authentication, with the person who runs
the cases as its admin; a firewall rule for that one client address; and deleted after the run. With the Azure CLI:

```sh
az sql db create --resource-group <resource-group> --server <server> --name <database> \
  --edition GeneralPurpose --compute-model Serverless --family Gen5 --capacity 1 --auto-pause-delay -1
```

The failover: Azure SQL Database has no `az sql db failover` command. Once the signal file is there, start a planned
failover through the Azure Resource Manager API (in PowerShell, `Invoke-AzSqlDatabaseFailover`; in the portal,
Restart):

```sh
az rest --method post --url "https://management.azure.com/subscriptions/<subscription-id>/resourceGroups/<resource-group>/providers/Microsoft.Sql/servers/<server>/databases/<database>/failover?api-version=2025-01-01"
```

Expect 202 Accepted (or 200). Azure takes one failover call per database every 15 minutes; when it refuses the call,
record the error code it answers. When the case reports "no failover observed", run it again on a new database.

### Measured on 2026-12-01

One run of the three cases on the wave 6 tree, 2026-12-01 and early 2026-12-02 (UTC), on a new General Purpose
serverless database (Gen5, 1 vCore, auto-pause off, Microsoft Entra only authentication), with one client in WSL over
the internet, deleted after the run. All three cases passed. The numbers are indicative, never a claim: one database,
one client, one run. Before them, the store suite ran on another new database of the same run: 270 cases, 243
passed, 0 failed, 27 skipped (23 cases of the in-memory store that do not apply, 1 Azure SQL case that needs a database
of its own, and the 3 measurement cases).

**The store key rows of a bootstrap.** Balanced wrote 666 engine rows and 735 `host.StoreKey` rows, the same 735 as the
same bootstrap on SQLite: 661 are the `Key` row of a configuration row, 73 are the second key that 9 entities add (such
as a rank, or `Number+Version` on a guideline), and 1 is the record number of the one decision. The key table grew from
32 KB used to 280 KB used (144 KB to 336 KB reserved). Over the bootstrap, the statements on `[host].[StoreKey]` took 46
ms of worker time and 3,235 logical reads in 735 executions; all other statements took 168 ms and 6,144 logical reads in
2,002 executions. The bootstrap took 363 seconds at the client, nearly all of it in opening a new connection for each
call, which this case does and the product, which pools its connections, does not.

**The cost of the row-level security predicates per engine call.** 20 counted rounds per phase, 34 engine calls a
round, so 680 calls per phase:

| Phase | Worker time per call | Logical reads per call | Statements per call | Client median per step |
|---|---|---|---|---|
| On | 1,945 µs | 85.7 | 9.94 | 3,845 ms |
| Off | 2,521 µs | 108.3 | 9.70 | 3,821 ms |
| On again | 4,125 µs | 178.9 | 9.94 | 3,868 ms |

On minus off, per call: 514 µs of worker time, 24 logical reads and 0.24 statements, about a fifth more than with the
policy off. The drift between the two on phases is 112% for worker time and 109% for logical reads: every round adds an
estate of its own, and the cost of a call grew with the rows in the tables, from the first phase to the last. The
order on, off, on cancels a cost that grows evenly; a cost that grows faster than that would not cancel, so the on
minus off figure is the order of the predicates' cost, not its value. That reads per call grow with the row count
suggests that some engine reads touch rows beyond their own estate; their query plans are the next thing to read before
a large estate. The client
times (3.8 s median, 25.5 s at p95, per step) are those of an impersonated connection opened for each store call; they
say nothing of the product's response time, and the predicates add 35 ms to them, within their noise.

**What a planned failover returns to the store.** The failover call was answered without an error. The probes ran for
189 seconds (546 operations). The first failure came 22 seconds after probing started, the last at 45 seconds, and the
first success after a failure at 69 seconds. Two error numbers came back:

- **Number 0, class 20,** once on each store at the moment the connection was cut (a commit on the raw store, a read on
  the default store), each within 161 ms. It is not in `SqlTransientRetry.TransientErrorNumbers`, so the default store
  did not retry it, and that one read failed through to its caller.
- **40613, class 20, state 1** ("database not currently available"), three times on the raw store, each after about 11
  seconds. It is in the list. The default store recorded no failure in that window; its longest operation took 46
  seconds, its retries waiting out the outage.

So, on this run, the retries covered what a failover returns while the database is away, but not the error at the
moment the connection breaks. Since then the store retries that error on a read after the open and before a commit
(see "Retries"); a failure during a commit is still not retried, since its outcome is unknown. This run measured the
store before that change.

### Measured on 2026-12-02

The failover case again, on the wave 7 tree, which retries a broken connection on a read and before a commit (see
"Retries"), from WSL on the developer machine, on a new General Purpose serverless database (Gen5, 1 vCore, auto-pause
off) of its own, deleted after the run. One run, so the numbers are indicative.

**What a planned failover returns to the store.** The failover call was answered without an error (202 Accepted). The
probes ran for 201 seconds: 292 operations on the default store, 286 on the raw store. The first failure came 23.5
seconds after probing started, the last at 57.6 seconds, and the first success after a failure at 80.3 seconds.

| Store | Operations | Failed through to the caller | Errors |
|---|---|---|---|
| Default (3 retries, the product's rules) | 292 | 0 | none reached the caller |
| Raw (no retries, the baseline) | 286 | 5 (3 commits, 2 reads) | number 0, class 20, once, at the cut (a commit, 109 ms); 40613 four times (three of class 20, one of class 14), each after about 11 seconds |

The longest operation on the default store took 50.8 seconds, its retries waiting out the outage. On 2026-12-01 one
read on the default store failed through with number 0; this time none did. The report counts what failed through, not
what the default store retried, so it does not show whether the cut reached the default store with number 0 or with
40613. No commit on either store had an unknown outcome.

### Measured on 2026-12-04

The row-level security cost again, on the same tree and the same kind of database (General Purpose serverless, Gen5,
1 vCore, auto-pause off, its own, deleted after the run), changed so the estate size stays the same in each phase: 27
estates seeded before the first phase, 8 counted rounds per phase, 34 engine calls a round, so 272 calls per phase. One
run, so the numbers are indicative.

| Phase | Worker time per call | Logical reads per call | Statements per call | Client median per step |
|---|---|---|---|---|
| On | 1,825 µs | 76.9 | 9.94 | 3,861 ms |
| Off | 1,824 µs | 95.7 | 9.94 | 3,874 ms |
| On again | 2,255 µs | 82.7 | 9.94 | 3,846 ms |

On minus off, per call: 217 µs of worker time, 15.8 fewer logical reads, the same statements, and 20 ms less at the
client. The drift between the two on phases is 23.5% for worker time and 7.5% for logical reads, down from 112% and 109%
when every round added an estate; the growth on 2026-12-01 came from the rows, not the predicates. The worker time
difference is smaller than the drift between the two on phases, so on this run the predicates' cost is within the
noise: no measurable cost per call at this estate size. Reads per call are fewer with the policy on, which fits the
predicates narrowing what a read touches to the caller's own estate. The client times (3.9 s median, 25.8 s at p95,
per step) are again those of an impersonated connection opened for each store call, not the product's response time.

The bootstrap key case ran again with it and agreed with the 2026-12-01 run (368 seconds at the client, the same rows
written).
