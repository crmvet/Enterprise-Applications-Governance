# Test report: 2026-12-06, wave 9

The record of the test runs behind wave 9, made on the evening of Sunday 2026-12-06. All times are US Eastern. The
[test report of 2026-12-06](test-report-2026-12-06.md), from the night before, records the runs of wave 8; this one
has the same date, so its name ends in "b".

**Status:** built and tested; runs as a demo install with fictional data; no release yet. The 2021 Dataverse solution in
[Solutions](../../Solutions/) is still the only release. Every person, team and application in the demo is fictional.

AI sessions ran the tests and wrote this report. The author decides what is published.

The [test report of 2026-12-06](test-report-2026-12-06.md) records the runs of wave 8, the
[test report of 2026-12-02](test-report-2026-12-02.md) those of wave 7, the
[test report of 2026-12-01](test-report-2026-12-01.md) those of wave 6, the
[test report of 2026-11-28](test-report-2026-11-28.md) those of wave 5, and the
[test report of 2026-11-26](test-report-2026-11-26.md) those of waves 1 to 4b.

## 1. What was run, and on which tree

- **The tree.** Wave 9 fitted the wide tables at 1280 pixels (the Portfolios list and the Data mapping matrices, with a
  new product check that fails a table that scrolls sideways at 1024 pixels or wider), fixed the Timeline's lane groups
  on the first load, and built three new things: handing a pending approval request to another holder of the same role
  (`reassign_approval_request`, tool 106), asking a named person to fix one item of the health board (Fix Request,
  tools 107 to 109, migration 0013), and a team's lead (`save_team_lead`, tool 110). The Azure templates gained the
  custom domain. After the security review and its fixes, the check runner, the demo check, the browser suite and the
  accessibility sweep ran on one `src/` tree, the tree of the private working repository's commit of that day.
- **The public CI.** The CI run on this commit repeats the build, the .NET tests on net10.0 and net48, and the offline
  checks on GitHub's Windows runner: [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) runs
  `node tools/ci.mjs --no-scrub` from `src/`, now 23 checks with the new `infra` check. Its runs are listed on the
  repository's [Actions page](https://github.com/crmvet/Enterprise-Applications-Governance/actions/workflows/ci.yml).
- **Where the runs of sections 2 to 4 ran.** On one developer machine, with no cloud, no tenant and no sign-in as a
  person:
  - The check runner ran on Linux (WSL2), so the .NET tests ran on their net10.0 target only. The CI job on Windows
    also runs the three engine test projects on .NET Framework 4.8, so its totals for them are larger than the counts
    below.
  - The browser suite, the demo check and the accessibility sweep ran in Chrome against two local demo servers on a
    loopback address, each on a fresh store of its own.
- **Azure SQL.** The runs above used no cloud service. The same day, on the wave 9 tree, the store suite ran against a
  new Azure SQL database, the first run of migration 0013 on SQL Server, and the database was deleted after the run
  (section 5).

## 2. Totals

| Suite | Command | Result |
|---|---|---|
| Every check of the check runner | `node tools/ci.mjs` from `src/` | All checks passed: 22 of 23, with the scrub gate skipped (the maintainers run it on its own) |
| Engine and MCP tests (net10.0) | the runner's `test` check | 1,947 of 1,947 passed |
| Azure host tests | the runner's `azure` check | 311 passed, 1 skipped |
| Store tests | the runner's `azure` check | 211 passed, 105 skipped |
| Azure templates | the runner's `infra` check (new) | The Bicep build clean, and 9 of 9 structure tests passed |
| Engine fixtures | the runner's `fixtures` check | 1,004 passed, none failed |
| Replay records | the runner's `replay` check | 14 passed, none failed |
| Presets | the runner's `presets` check | Every full preset built and valid |
| Content check | the runner's `content` check | The playbook and guidelines clean, and the check's own 7 tests passed |
| Web app | the runner's `web` check | Lint clean, 696 of 696 unit tests passed, both builds built |
| Pipeline record step samples | the runner's `samples` check | 34 of 34 passed |
| Change tool step samples | the runner's `samples` check | 8 passed, 8 skipped |
| Demo kit tests | the runner's `kit` check | 74 of 74 passed |
| Second MCP client (TypeScript SDK) | the runner's `mcp-clients` check | 2 of 2 passed |
| The browser suite without a browser | the runner's `e2e` check | Clean: 25 specs and 234 steps match the presenter scripts, the 263 counts the scripts' proofs name are each checked, each of the 79 side sheets is performed by a step, and each of the 45 write tools |
| Browser suite, desktop-1280 | `node run.mjs` in `src/tests/e2e` | 234 of 234 steps passed |
| Browser suite, phone-390 | the same run | 234 of 234 steps passed |
| Accessibility at each step's end | the same run | 0 issues at 234 step ends at each width (label in name and target size), and the new `wide-table` product rule found no table that scrolls sideways |
| Demo readiness check | `node src/demo/kit/demo.mjs check` | GO for all 25 scenarios, on each of the two fresh stores |

The skips:

- **The one Azure host test skipped** is the read speed timing (`ReadSpeedTests`). It runs only with
  `PRODUCT_TIME_READS=1`.
- **The 105 store tests skipped** are of three kinds. 77 are the Azure SQL cases, which run only when
  `PRODUCT_TEST_SQLSERVER` names an empty test database (section 5). 24 are shared store cases that apply only to the
  row stores, which the in-memory store skips. 4 are opt-in cases: the three measurement cases, which need a database
  of their own (`PRODUCT_MEASURE_SQLSERVER`), and the collation witness, which runs only when
  `PRODUCT_COLLATION_WITNESS_OUT` names a folder for its files.
- **The 8 change tool step sample cases skipped** are the PowerShell sample's. They run where `pwsh` or Windows
  PowerShell is, and the Linux machine had neither. The bash sample's 8 cases passed.

The check runner's other checks passed too: dashes, JSON, the logical model, the web app's packages, the product docs
and the model generators. [The testing guide](../../src/docs/testing.md) says what each one does.

## 3. The browser run

- **When.** 2026-12-06, from about 6:40 to 7:25 PM.
- **Against what.** A local demo that the demo kit started (`demo local up --rebuild`) on a fresh store seeded with the
  fictional demo estate and its history, with the demo director run after it, from the final tree, after the security
  fixes. Before the phone project, the reset command put the same fresh store back.
- **How.** `run.mjs`, a writing run, on one worker, in file order, with no retries, in the installed Chrome, with the
  kit's folder given. A step passes only when every check in it passed and every side sheet it declares was sent for
  real and answered ok. At the end of every step, the suite checks the page for two WCAG 2.2 rules, label in name
  (2.5.3) and target size (2.5.8), and counts each hit as an issue. This is a check of two rules, not a conformance
  claim. Since wave 9 the step end also runs the product rule `wide-table` (`src/ui/harness/scripts/a11y-product.mjs`)
  at 1024 pixels and wider: no table may scroll sideways. It is a product rule, never filed as WCAG, which permits a
  scrolling table.

| Project | Viewport | Steps passed | Failed | Skipped | Skipped writes | Side sheets performed | Write tools performed | Accessibility issues |
|---|---|---|---|---|---|---|---|---|
| desktop-1280 | 1280 by 900 | 234 of 234 | 0 | 0 | 0 | 79 of 79 | 45 of 45 | 0 |
| phone-390 | 390 by 844 | 234 of 234 | 0 | 0 | 0 | 79 of 79 | 45 of 45 | 0 |
| **Both** | | **468 of 468** | **0** | **0** | **0** | | | **0** |

The store read as made that day: the estate and the director's draft both 0 days old, and no check was listed as not
checkable. Wave 9 added 6 steps, 228 to 234: S-16.7 and S-16.8 name a team's lead and land the lead on the board
narrowed to the team, S-25.7 and S-25.8 hand a pending approval request to another holder of the same role, and S-25.9
and S-25.10 ask a named person to fix an item and play that person's answer. S-05.4 now holds the read of the stage
labels for 1.5 seconds and checks that the Timeline draws each stage heading once, with its lanes, and S-07.8 checks the
Data mapping matrix's blocks at 1280 pixels ([the scenario catalog](../../src/docs/demo/scenarios.md)). One screenshot
per step and width, the summary and Playwright's report stay in a run folder that git ignores.

**What the earlier runs of the same evening found.** The run above is the last of the evening, on the final tree. The
runs before it found two things, each fixed before the run above:

- A first read-only run and a first writing run on fresh stores failed 3 steps, each on a count that wave 9's five new
  tools had changed and its presenter script still named: the Tool Policy counts 110 tools now (S-14.5), so the data
  governance lead may call 73 (S-11.2) and Emily Carter 76 (S-21.1). The scripts, the specs and
  `src/docs/demo/claude-code.md` now name the new counts; the three steps then passed read only at each width.
- The security fixes made the engine refuse to ask a person to fix an item unless the item's fix serves them: the
  overdue access check of Contractor Portal is the business owner's, so S-25.9 now asks Sarah Mitchell, the business
  owner, instead of an architect, and S-25.10 plays her answer. The demo kit's test holds that an architect is not
  asked.

## 4. The other runs on fresh stores

On the same final tree, on a second fresh store of its own (its own folder and port), from about 6:40 PM:

| Run | What it checks | Result |
|---|---|---|
| The demo check | Health, configuration, every persona's sign-in, the story's approval requests, each persona's pending work and every scenario's preconditions | GO for all 25 scenarios. The store of section 3 gave GO for all 25 too, before its run |
| A read-only run on the fresh store | The suite reads and never writes; each write step's check is read from the store | 234 of 234 at each width, 0 failed, 0 skipped, nothing listed as not checkable, 0 accessibility issues at 234 step ends at each width; 280 writes skipped, as read-only mode does. About 6:41 to 6:55 PM |
| The accessibility sweep | `a11y.mjs` in `src/ui/harness/scripts` opens every page of the web app (the page list of `a11y-pages.mjs`), and on each the main action sheet the persona sees, at 1280 and 390 pixels, as five personas (a requester, an application owner, the platform admin, the PMO and a configuration admin), runs its checks, the two rules and, at 1024 pixels and wider, the `wide-table` product rule, and cross-checks with axe-core's WCAG 2.0, 2.1 and 2.2 A and AA rules | 1,280 checks, 0 issues: 922 page checks and 358 sheet checks; no table scrolls sideways at 1280, so the rule's allowance list stays empty. About 6:55 to 7:45 PM |

The read-only run and the sweep ran on the store the demo check had read, and neither writes, so each saw a fresh
store. [The testing guide](../../src/docs/testing.md) explains the read-only mode, the store's age and the accessibility
checks, and [the browser suite's README](../../src/tests/e2e/README.md) has the options.

## 5. Azure SQL: the store suite and migration 0013

CI runs no SQL Server, so the Azure SQL cases run only against a real database. This run was the first on SQL Server
of what wave 9 changed in the Azure SQL store: migration 0013, the Fix Request table (a system-versioned temporal
table with its promoted columns and indexes) and the promoted Team Lead of the Principal Reference table, with the
security policy dropped and created again over every table.

- **When and where.** On 2026-12-06, on the wave 9 tree before the security fixes of section 1 (they changed no store
  code). A script made one temporary server and one new, empty serverless database, and deleted them after the run.
- **The store suite** (`PRODUCT_TEST_SQLSERVER`): 316 cases, 286 passed, 1 failed, 29 skipped. Every migration, 0001 to
  0013, applied from empty.
- **The one failure** was a stale assertion, not a store fault:
  `StateSnapshotSqlTests.Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate` pinned the applied schema
  version to exactly 12, and with 0013 it is 13. The test now asks for at least 12. It was not run again against a live
  database; the offline runs of section 2 ran the changed test file, where the Azure SQL cases skip. Wave 8's run on
  its own tree had 316 cases and 287 passed ([its report](test-report-2026-12-06.md), section 5).

## 6. What does not run in CI

| What | Why not | Where its result is public |
|---|---|---|
| The browser suite | It needs Chrome and a running demo server | This report, sections 3 and 4 |
| The demo readiness check | It needs a running demo server | This report, section 4 |
| The accessibility sweep | It needs a running demo server | This report, section 4 |
| The Azure SQL store tests | They need a new, empty test database, named by `PRODUCT_TEST_SQLSERVER` | This report, section 5, on the wave 9 tree; [the test report of 2026-12-06](test-report-2026-12-06.md), section 5, on the wave 8 tree |
| The read speed timings | They are opt in, with `PRODUCT_TIME_READS=1` | Nowhere yet: skipped in these runs too |
| The custom domain from the templates | It needs a provision on Azure; the `infra` check only builds the templates | Not yet run |

## 7. How to rerun them

The runs need the .NET 10 SDK, Node.js 22 or later and, for the browser suite, Google Chrome. The `infra` check needs
the Bicep CLI or the Azure CLI on the path, and skips without them. [The testing guide](../../src/docs/testing.md) has
every option. On Windows with Smart App Control, run the .NET checks on Linux, for example in WSL, as the guide
explains.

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

Then the run, from `src/tests/e2e`. It plays desktop-1280, puts the fresh store back, then plays phone-390. Two runs
started in the same second share one run folder, so give each a name with `--run`:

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
