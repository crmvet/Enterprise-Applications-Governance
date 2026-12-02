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

## Who runs them

A deployment identity that owns the database: the server's Microsoft Entra administrator, which maps to `dbo`. The
local server's `migrate` command calls `SqlServerMigrations.Apply` with `Authentication=Active Directory Default`, and the
Azure Developer CLI template's post-provision hook runs that command as the person who deployed. Another deployment
identity needs `product_migrator` membership and DDL rights from a person.

The app's managed identity never runs DDL. At startup `SqlServerProductStore.EnsureSchema` only checks that
`host.SchemaVersion` has reached the version the build needs and stops the host when it has not.

`0003-app-user.sql` takes one variable in the sqlcmd form: `$(AppIdentityName)`, the managed identity's name as
Microsoft Entra ID shows it. An empty value skips the user, for a test server without Microsoft Entra ID.

Every statement checks before it acts, so a script that stops part way can run again from the start. A recorded
script never runs again.

## Row shape

Each table keeps the engine's rows in the shape of its storage ports: `Id` (the row ID, binary collation), `Key` (the
configuration key path, null for operational rows), `Columns` (the row's columns as canonical JSON in logical names) and
`Version` (the optimistic version). Beside them are the performer of the last write and a few promoted columns the
store copies from the JSON in the same statement: the two unique keys (Audit Entry Request Key, Deployment Record
Idempotency Key), the Configuration Set Version pair, the version probe, and the columns the block predicates read.

Audit Entry Request Key is unique on its own, which is stricter than the model's Operation and Request Key pair and is
what the engine's replay lookup reads.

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

## The approval outbox

`host.ApprovalOutbox` is not an engine table and is not in the entity catalog. The store writes a pending row when an
engine commit inserts a pending Approval Record, and settles the row (answered, expired or cancelled) when a commit
writes the record's final outcome, in the same transaction as the engine's rows, so the two never disagree after a
commit or a rollback. The approval runner's routes in the host (`/engine/v1/approval-runner/...`) claim rows with a
lease, mark them sent and give them back, each as a compare and set on `RowVersion`. A row holds IDs, states and times
only, never a name or text a person wrote. The SQLite store keeps the same table for local runs and tests.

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
one is refused. Each database was deleted after its run.

To run the store suite and the migrations against a database again, set `PRODUCT_TEST_SQLSERVER` to the connection
string of a new, empty Azure SQL Database (or SQL Server 2022) database whose identity owns it, and optionally
`PRODUCT_TEST_SQLSERVER_APP_IDENTITY`. Use a new database for each run: ledger rows can never be deleted. The tests
apply every migration once, from empty, before the first Azure SQL case. Every class with Azure SQL cases runs in one
collection, one case at a time, because the cases share the database and a version one case seeds moves the version
another case reads; each is marked with the trait `Store=SqlServer`, so
`dotnet test --project tests/Product.Azure.Stores.Tests -- --filter-trait Store=SqlServer` runs them alone.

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
  estate and keys of its own. Per phase: client milliseconds per step (median and p95), and, from the query stats
  around each round, the worker time in microseconds, logical reads and statements per engine call, leaving out the
  harness's own statements (marked `/*eag-measure*/`). The results: on minus off per call, and the drift between the
  two on phases in percent, which shows how much of a difference is noise. The case turns the policy off only on its
  own database, turns it on again in a `finally` block, and ends by checking that `sys.security_policies` shows it
  enabled.
- **What a planned failover returns to the store** (`WhatAPlannedFailoverReturnsToTheStore`, report
  `failover-errors.json`). Two stores on the database: raw (`TransientRetries` 0) and default (3 retries, 5 seconds
  before the first). Every 500 ms each alternates a read of one row and a commit that changes it. When probing starts,
  the case writes the file that `PRODUCT_MEASURE_FAILOVER_SIGNAL` names; the failover is then started from outside, and
  the case never calls Azure management. For every failure: the store, the operation, the exception type, every
  SqlError Number, Class and State, whether `SqlTransientRetry.IsTransient` holds, and the second. Also: the outage
  window, the operations that failed through the default store's retries, the longest operation on that store, every
  error number seen, and the numbers not in `SqlTransientRetry.TransientErrorNumbers`. It stops 120 seconds after the
  first success that follows a failure, or after `PRODUCT_MEASURE_FAILOVER_MINUTES`, and fails with "no failover
  observed" when nothing failed.

A setup runs once per test run, before the first case: it stops unless the database is empty and is not the
`PRODUCT_TEST_SQLSERVER` one, applies migrations 0001 to 0010, creates `measure_app` in `product_app`, and runs the
bootstrap measurement, so the other cases find version 1 in any order. With unpooled connections SqlClient would ask
for an access token on every open, so the setup keeps each token until five minutes before it expires (a test-only
wrapper around SqlClient's own provider). The reports hold numbers, SQL error numbers, the edition and service
objective, and the retry settings only: never the server, the database, a tenant or an address.

| Variable | What it holds |
|---|---|
| `PRODUCT_MEASURE_SQLSERVER` | Required. The connection string of a new, empty database of its own, never the store tests' database, whose identity owns it (`Authentication=Active Directory Default`) |
| `PRODUCT_MEASURE_OUT` | The folder for the reports. Default: the test run's output folder |
| `PRODUCT_MEASURE_ROUNDS` | The counted rounds per phase of the row-level security case. Default 20 |
| `PRODUCT_MEASURE_PRESET` | The preset of the bootstrap measurement: `balanced` (the default install preset), `starter` or `regulated` |
| `PRODUCT_MEASURE_FAILOVER_SIGNAL` | Required by the failover case: the path of the file it writes when probing starts |
| `PRODUCT_MEASURE_FAILOVER_MINUTES` | The failover case's longest wait. Default 10 |

The command: `dotnet test --project tests/Product.Azure.Stores.Tests -- --filter-trait Store=SqlServerMeasure`. The
row-level security case opens a new connection for each store call, so it takes the longest of the three: about nine
hours with the default 20 rounds on the database below (about 8.5 minutes a round). A smaller
`PRODUCT_MEASURE_ROUNDS` shortens it.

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

So, on this run, the retries cover what a failover returns while the database is away, but not the error at the moment
the connection breaks. Retrying that error is safe for a read but not for a commit, whose outcome is unknown, so it
waits for a change of its own with its own tests; until then a caller can see one failed request at a failover.
