# Test report: 2026-12-06

The record of the test runs behind wave 8, made on Sunday 2026-12-06. All times are US Eastern.

**Status:** built and tested; runs as a demo install with fictional data; no release yet. The 2021 Dataverse solution in
[Solutions](../../Solutions/) is still the only release. Every person, team and application in the demo is fictional.

AI sessions ran the tests and wrote this report. The author decides what is published.

The [test report of 2026-12-02](test-report-2026-12-02.md) records the runs of wave 7, the
[test report of 2026-12-01](test-report-2026-12-01.md) those of wave 6, the
[test report of 2026-11-28](test-report-2026-11-28.md) those of wave 5, and the
[test report of 2026-11-26](test-report-2026-11-26.md) those of waves 1 to 4b.

## 1. What was run, and on which tree

- **The tree.** Wave 8 built state snapshots, the Reporting page (`get_reporting`, tool 104), the demo's six months of
  fictional history and the health board (`get_health`, tool 105), with two new demo scenarios: S-24 (Reporting) and
  S-25 (the health board). After its two review rounds, the security fixes and the docs, the check runner, the demo
  check, the browser suite and the accessibility sweep ran on one `src/` tree, the tree of the private working
  repository's commit of that day.
- **The public CI.** The CI run on this commit repeats the build, the .NET tests on net10.0 and net48, and the offline
  checks on GitHub's Windows runner: [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) runs
  `node tools/ci.mjs --no-scrub` from `src/`, 22 checks. Its runs are listed on the repository's
  [Actions page](https://github.com/crmvet/Enterprise-Applications-Governance/actions/workflows/ci.yml).
- **Where the runs of sections 2 to 4 ran.** On one developer machine, with no cloud, no tenant and no sign-in as a
  person:
  - The check runner ran on Linux (WSL2), so the .NET tests ran on their net10.0 target only. The CI job on Windows
    also runs the three engine test projects on .NET Framework 4.8, so its totals for them are larger than the counts
    below.
  - The browser suite, the demo check and the accessibility sweep ran in Chrome against local demo servers on a
    loopback address, each on a fresh store of its own.
- **Azure SQL.** The runs above used no cloud service. In the night, on the wave 8 tree, the store suite ran against a
  new Azure SQL database, the first run of migration 0012 on SQL Server, and the database was deleted after the run
  (section 5).

## 2. Totals

| Suite | Command | Result |
|---|---|---|
| Every check of the check runner | `node tools/ci.mjs` from `src/` | All checks passed; the scrub gate ran separately |
| Engine and MCP tests (net10.0) | the runner's `test` check | 1,916 of 1,916 passed |
| Azure host tests | the runner's `azure` check | 310 passed, 1 skipped |
| Store tests | the runner's `azure` check | 211 passed, 105 skipped |
| Engine fixtures | the runner's `fixtures` check | 1,001 passed, none failed |
| Replay records | the runner's `replay` check | 14 passed, none failed |
| Presets | the runner's `presets` check | Every full preset built and valid |
| Content check | the runner's `content` check | The playbook and guidelines clean, and the check's own 7 tests passed |
| Web app | the runner's `web` check | Lint clean, 663 of 663 unit tests passed, both builds built |
| Pipeline record step samples | the runner's `samples` check | 34 of 34 passed |
| Change tool step samples | the runner's `samples` check | 8 passed, 8 skipped |
| Demo kit tests | the runner's `kit` check | 73 of 73 passed |
| Second MCP client (TypeScript SDK) | the runner's `mcp-clients` check | 2 of 2 passed |
| The browser suite without a browser | the runner's `e2e` check | Clean: 25 specs and 228 steps match the presenter scripts, the 258 counts the scripts' proofs name are each checked, each of the 75 side sheets is performed by a step, and each of the 41 write tools |
| Browser suite, desktop-1280 | `node run.mjs` in `src/tests/e2e` | 228 of 228 steps passed |
| Browser suite, phone-390 | the same run | 228 of 228 steps passed |
| Accessibility at each step's end | the same run | 0 issues at 228 step ends at each width (label in name and target size) |
| Demo readiness check | `node src/demo/kit/demo.mjs check` | GO for all 25 scenarios |

The skips:

- **The one Azure host test skipped** is the read speed timing (`ReadSpeedTests`). It runs only with
  `PRODUCT_TIME_READS=1`.
- **The 105 store tests skipped** are of three kinds. 77 are the Azure SQL cases, which run only when
  `PRODUCT_TEST_SQLSERVER` names an empty test database; wave 8 added two of them (`StateSnapshotSqlTests`), which
  passed on Azure SQL (section 5). 24 are shared store cases that apply only to the row stores, which the in-memory
  store skips. 4 are opt-in cases: the three
  measurement cases, which need a database of their own (`PRODUCT_MEASURE_SQLSERVER`), and the collation witness,
  which runs only when `PRODUCT_COLLATION_WITNESS_OUT` names a folder for its files.
- **The 8 change tool step sample cases skipped** are the PowerShell sample's. They run where `pwsh` or Windows
  PowerShell is, and the Linux machine had neither. The bash sample's 8 cases passed.

The check runner's other checks passed too: dashes, JSON, the logical model, the web app's packages, the product docs
and the model generators. [The testing guide](../../src/docs/testing.md) says what each one does.

## 3. The browser run

- **When.** 2026-12-06, from about 2:32 to 3:15 AM.
- **Against what.** A local demo that the demo kit started (`demo local up --rebuild`) on a fresh store seeded with the
  fictional demo estate and its history, with the demo director run after it, from the final tree. Before the phone
  project, the reset command put the same fresh store back.
- **How.** `run.mjs`, a writing run, on one worker, in file order, with no retries, in the installed Chrome, with the
  kit's folder given. A step passes only when every check in it passed and every side sheet it declares was sent for
  real and answered ok. At the end of every step, the suite checks the page for two WCAG 2.2 rules, label in name
  (2.5.3) and target size (2.5.8), and counts each hit as an issue. This is a check of two rules, not a conformance
  claim.

| Project | Viewport | Steps passed | Failed | Skipped | Skipped writes | Side sheets performed | Write tools performed | Accessibility issues |
|---|---|---|---|---|---|---|---|---|
| desktop-1280 | 1280 by 900 | 228 of 228 | 0 | 0 | 0 | 75 of 75 | 41 of 41 | 0 |
| phone-390 | 390 by 844 | 228 of 228 | 0 | 0 | 0 | 75 of 75 | 41 of 41 | 0 |
| **Both** | | **456 of 456** | **0** | **0** | **0** | | | **0** |

The store read as made that day: the estate and the director's draft both 0 days old, and no check was listed as not
checkable. Wave 8 added 13 steps, 215 to 228: S-24.1 to S-24.5 play the Reporting page, S-25.1 to S-25.6 the health
board, its side panel and a fix that ends accepted, and S-02.9 and S-02.10 the light path with AI. S-02.1 now also
reads who owns the closest application and what the tier requires
([the scenario catalog](../../src/docs/demo/scenarios.md)). One screenshot per step and width, the summary and
Playwright's report stay in a run folder that git ignores.

**What the earlier runs of the same night found.** The run above is the last of the night, on the final tree. The runs
before it found four things, each fixed with a test before the run above:

- A first writing run on a fresh store failed 5 desktop steps, each on a count that wave 8 had changed and its presenter
  script still named: the Tool Policy counts 105 tools now (S-14.5), so the data governance lead may call 69 (S-11.2)
  and Emily Carter 75 (S-21.1); the demo's `health-thresholds` setting makes 701 rules in force (S-10.1); and the light
  path request of S-02.9 joins the demand board, which shows On the table 8 and To score 4 (S-09.1). The scripts and the
  specs now name the new counts. A second writing run, after the security fixes, passed 228 of 228 at each width.
- A read-only run failed S-25.3 at both widths and S-25.6 at 390 px: S-25.3 checked the state after a write the
  read-only mode skips, and at 390 px the board folds its green cells into "N signals green", so S-25.6 found no cell
  to open on a store where S-25.4 had made no fix. The spec now checks the state before the write read only, and opens
  a cell only when it is not green; S-25 then passed read only at both widths.
- The accessibility sweep's axe cross-check found the label in name rule broken on the Reporting page's bar charts: a
  tip (an SVG title) inside a bar's link, and a bar's value inside its row's link, counted as text the link's name left
  out. The tips now sit on a group around the link, and the value beside it; a web app unit test holds every chart link
  free of a title ("no chart link holds an SVG title").
- The same sweep found that closing the health board's "Confirm it checked" sheet left focus on the page body. The
  button is now the sheet's own trigger, and focus goes back to it.

## 4. The other runs on fresh stores

On the same final tree, on a second fresh store of its own (its own folder and port), between about 2:33 and 3:29 AM:

| Run | What it checks | Result |
|---|---|---|
| The demo check | Health, configuration, every persona's sign-in, the story's approval requests, each persona's pending work and every scenario's preconditions | GO for all 25 scenarios. The store of section 3 gave GO for all 25 too, before its run |
| The accessibility sweep | `a11y.mjs` in `src/ui/harness/scripts` opens every page of the web app (93 page entries, the Reporting page and the health board with their variants among them), and on each the main action sheet the persona sees, at 1280 and 390 pixels, as five personas (a requester, an application owner, the platform admin, the PMO and a configuration admin), runs its checks and the two rules, and cross-checks with axe-core's WCAG 2.0, 2.1 and 2.2 A and AA rules | 1,254 checks, 0 issues: 922 page checks and 332 sheet checks |
| A read-only run on the fresh store | The suite reads and never writes; each write step's check is read from the store | 228 of 228 at each width, 0 failed, 0 skipped, nothing listed as not checkable, 0 accessibility issues at 228 step ends at each width; 268 writes skipped, as read-only mode does |

The read-only run and the sweep ran on the store the demo check had read, and neither writes, so each saw a fresh
store. [The testing guide](../../src/docs/testing.md) explains the read-only mode, the store's age and the accessibility
checks, and [the browser suite's README](../../src/tests/e2e/README.md) has the options.

## 5. Azure SQL: the store suite and migration 0012

CI runs no SQL Server, so the Azure SQL cases run only against a real database. This run was the first on SQL Server
of what wave 8 changed in the Azure SQL store: migration 0012, the State Snapshot table, an append-only ledger table
with its unique Snapshot Day index and its filter predicate, created in the script's one transaction.

- **When and where.** From about 12:49 to 1:32 AM on 2026-12-06, on the wave 8 tree before the security fixes of
  section 1 (they changed no store code), from WSL on the developer machine. A script made a new resource group with
  one temporary server (Microsoft Entra only authentication, the test identity as admin, a firewall rule for this
  client's address only) and one new serverless database, and deleted the resource group after the run.
- **The store suite** (`PRODUCT_TEST_SQLSERVER`): 316 cases, 287 passed, 0 failed, 29 skipped. The skips: the 24 cases
  of the in-memory store that do not apply to it, 1 Azure SQL case that needs a database of its own, the 3 measurement
  cases and the collation witness. Every migration, 0001 to 0012, applied from empty, and `CREATE TABLE ... LEDGER = ON`
  ran inside 0012's one transaction. Wave 7's run on its own tree had 313 cases and 285 passed
  ([its report](test-report-2026-12-02.md), section 5).
- **The state snapshot on Azure SQL.** Both of its cases passed:
  `StateSnapshotSqlTests.Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate` (the table is an append-only
  ledger table, its Snapshot Day index is unique, and the security policy's filter predicate covers it) and
  `StateSnapshotSqlTests.TheDatabaseRefusesAnUpdateAndASecondRowForTheSameDay` (the database refuses an update that goes
  around the store, and a second row for the same day is a store conflict).

## 6. What does not run in CI

| What | Why not | Where its result is public |
|---|---|---|
| The browser suite | It needs Chrome and a running demo server | This report, sections 3 and 4 |
| The demo readiness check | It needs a running demo server | This report, section 4 |
| The accessibility sweep | It needs a running demo server | This report, section 4 |
| The Azure SQL store tests | They need a new, empty test database, named by `PRODUCT_TEST_SQLSERVER` | This report, section 5, on the wave 8 tree; [the test report of 2026-12-02](test-report-2026-12-02.md), section 5, on the wave 7 tree |
| The read speed timings | They are opt in, with `PRODUCT_TIME_READS=1` | Nowhere yet: skipped in these runs too |

## 7. How to rerun them

The runs need the .NET 10 SDK, Node.js 22 or later and, for the browser suite, Google Chrome.
[The testing guide](../../src/docs/testing.md) has every option. On Windows with Smart App Control, run the .NET checks
on Linux, for example in WSL, as the guide explains.

The check runner, from `src/` (`--no-scrub` skips the scrub gate, whose terms are not in this repository, and runs the
content check as for a copy without the maintainers' source pointers file):

```
node tools/ci.mjs --no-scrub
```

The browser suite ([its README](../../src/tests/e2e/README.md)). First a local demo on a fresh store, and the
readiness check, from the repository root:

```
node src/demo/kit/demo.mjs local up
node src/demo/kit/demo.mjs check --base http://127.0.0.1:5080
```

Then the run, from `src/tests/e2e`. It plays desktop-1280, puts the fresh store back, then plays phone-390:

```
PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1 npm ci --ignore-scripts
node run.mjs --base http://127.0.0.1:5080/app/ --reset "node ../../demo/kit/demo.mjs local reset" --kit-folder <the kit's --folder>
```

Add `--read-only` for a run that writes nothing. The Azure SQL store tests, from `src/adapters/azure`: see
[the Azure SQL scripts README](../../src/adapters/azure/sql/README.md#run-against-a-live-database). The accessibility sweep, from `src/ui/harness`, against the same
fresh store:

```
node scripts/a11y.mjs --app http://127.0.0.1:5080/app/ --personas demo-laura,sarah-web,mike-web,jason-web,config-admin-web
```

`--axe <file>` adds axe-core's cross-check, from a copy of axe-core the person running it provides
([the script's header](../../src/ui/harness/scripts/a11y.mjs) explains why it is not a dependency).
