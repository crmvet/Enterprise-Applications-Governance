# Test report: 2026-12-01

The record of the test runs behind wave 6, made on Tuesday 2026-12-01. All times are US Eastern.

**Status:** built and tested; runs as a demo install with fictional data; no release yet. The 2021 Dataverse solution in
[Solutions](../../Solutions/) is still the only release. Every person, team and application in the demo is fictional.

AI sessions ran the tests and wrote this report. The author decides what is published.

The [test report of 2026-11-28](test-report-2026-11-28.md) records the runs of wave 5, and the
[test report of 2026-11-26](test-report-2026-11-26.md) those of waves 1 to 4b.

## 1. What was run, and on which tree

- **The tree.** Wave 6 built the rest of what needs no tenant ([the build log](README.md)). After its last fix round,
  the check runner, the web app checks and the browser suite ran on one `src/` tree, the tree of the private working
  repository's commit of that morning. The browser suite ran from about 7:38 to 8:22 AM. Earlier that morning, on the
  tree of the last fix round, the verify runs played the browser suite in a writing run, in two read-only runs and
  against an older web app build (section 4).
- **The public CI.** The CI run on this commit repeats the build, the .NET tests on net10.0 and net48, and the offline
  checks on GitHub's Windows runner: [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) runs
  `node tools/ci.mjs --no-scrub` from `src/`. Since wave 6 the check runner also runs the web app's lint, unit tests and
  both builds (the `web` check), so CI runs 22 checks. Its runs are listed on the repository's
  [Actions page](https://github.com/crmvet/Enterprise-Applications-Governance/actions/workflows/ci.yml).
- **Where the runs of sections 2 to 4 ran.** On one developer machine, with no cloud, no tenant and no sign-in as a
  person:
  - The check runner ran on Linux (WSL2), so the .NET tests ran on their net10.0 target only. The CI job on Windows
    also runs the three engine test projects on .NET Framework 4.8, so its totals for them are larger than the counts
    below.
  - The browser suite ran in Chrome against local demo servers on a loopback address.
- **Azure SQL.** The runs above used no cloud service. Later the same day, on the wave 6 tree, the store suite and the
  three opt-in measurement cases new in wave 6 ran against two new Azure SQL databases, deleted after the run
  (section 5).

## 2. Totals

| Suite | Command | Result |
|---|---|---|
| Every check of the check runner | `node tools/ci.mjs` from `src/` | All checks passed; the scrub gate ran separately |
| Engine and MCP tests (net10.0) | the runner's `test` check | 1,466 of 1,466 passed: engine 1,054 and MCP 412 |
| Azure host tests | the runner's `azure` check | 294 passed, 1 skipped |
| Store tests | the runner's `azure` check | 178 passed, 92 skipped |
| Engine fixtures | the runner's `fixtures` check | 984 passed, none failed |
| Replay records | the runner's `replay` check | 14 passed, none failed |
| Presets | the runner's `presets` check | Every full preset built and valid |
| Content check | the runner's `content` check | The playbook and guidelines clean, and the check's own 7 tests passed |
| Web app | the runner's `web` check (new in wave 6) | Lint clean, 564 of 564 unit tests passed, both builds built |
| Pipeline record step samples | the runner's `samples` check | 33 of 33 passed |
| Change tool step samples | the runner's `samples` check | 8 passed, 8 skipped |
| Demo kit tests | the runner's `kit` check | 56 of 56 passed |
| Second MCP client (TypeScript SDK) | the runner's `mcp-clients` check | 2 of 2 passed |
| The browser suite without a browser | the runner's `e2e` check | Clean: 23 specs and 214 steps match the presenter scripts, the 245 counts the scripts' proofs name are each checked, and each of the 75 side sheets is performed by a step |
| Browser suite, desktop-1280 | `node run.mjs` in `src/tests/e2e` | 214 of 214 steps passed |
| Browser suite, phone-390 | the same run | 214 of 214 steps passed |
| Demo readiness check | `node src/demo/kit/demo.mjs check` | GO for all 23 scenarios |

The skips:

- **The one Azure host test skipped** is the read speed timing (`ReadSpeedTests`). It runs only with
  `PRODUCT_TIME_READS=1`.
- **The 92 store tests skipped** are of three kinds. 66 are the Azure SQL cases, which run only when
  `PRODUCT_TEST_SQLSERVER` names an empty test database. 23 are shared store cases that apply only to the row stores,
  which the in-memory store skips. 3 are the measurement cases new in wave 6, which run only when
  `PRODUCT_MEASURE_SQLSERVER` names a database of their own.
- **The 8 change tool step sample cases skipped** are the PowerShell sample's. They run where `pwsh` or Windows
  PowerShell is, and the Linux machine had neither. The bash sample's 8 cases passed.

The check runner's other checks passed too: dashes, JSON, the logical model, the web app's packages, the product docs
and the model generators. [The testing guide](../../src/docs/testing.md) says what each one does.

## 3. The browser run

- **When.** 2026-12-01, from about 7:38 to 8:22 AM.
- **Against what.** A local demo that the demo kit started (`demo local up`) on a fresh store seeded with the fictional
  demo estate, with the demo director run after it. Before the phone project, the reset command put the same fresh
  store back.
- **How.** `run.mjs`, a writing run, on one worker, in file order, with no retries, in the installed Chrome, with the
  kit's folder given. A step passes only when every check in it passed and every side sheet it declares was sent for
  real and answered ok. Before the first step, the suite checked that the server serves the web app this tree builds
  (section 4).

| Project | Viewport | Steps passed | Failed | Skipped | Skipped writes | Side sheets performed | Write tools performed |
|---|---|---|---|---|---|---|---|
| desktop-1280 | 1280 by 900 | 214 of 214 | 0 | 0 | 0 | 75 of 75 | 41 of 41 |
| phone-390 | 390 by 844 | 214 of 214 | 0 | 0 | 0 | 75 of 75 | 41 of 41 |
| **Both** | | **428 of 428** | **0** | **0** | **0** | | |

Wave 6 added no step: the 23 specs and 214 steps are those of wave 5 ([the scenario catalog](../../src/docs/demo/scenarios.md)).
The table of the 23 specs, with a link to each, is in [the test report of 2026-11-28](test-report-2026-11-28.md),
section 3, "The scenario specs"; the specs and their step counts are the same in wave 6.
It changed what some steps check: S-02.3's and S-21.8's titles, the leaver's words in S-23.37, the version stamps
S-15.3 reads, and the measures history S-13 reads. One screenshot per step and width, the summary and Playwright's
report stay in a run folder that git ignores.

## 4. The verify runs

Earlier the same morning, on fresh stores built from the tree of the last fix round, each between about 4:40 and 6:00
AM:

| Run | What it checks | Result |
|---|---|---|
| A writing run | The same suite as section 3 | 214 of 214 at each width, 0 skipped writes |
| A read-only run on a fresh store | The suite reads and never writes; each write step's check is read from the store | 214 of 214 at each width, nothing listed as not checkable |
| A read-only run on a store whose seeded estate reads 3 days old | A store made with `demo local up --demo-day` three days back (the director's rows on it are new) | 214 of 214 at each width. 10 counts in S-01.1, S-01.2 and S-01.4 move with the store's age; they are checked as a lower bound and listed as not checkable, never failed. The demo check gave GO with its warning that the estate day is past |
| A run against an older web app build | A server that serves a web app built from an older tree | Stopped before the first step, as it should: the suite names the build it found and the build this tree makes, and plays nothing |
| The demo check on a fresh store | Health, configuration, every persona's sign-in, the story's approval requests, each persona's pending work and every scenario's preconditions | GO for all 23 scenarios |

[The testing guide](../../src/docs/testing.md) explains the read-only mode, the store's age and the build check, and
[the browser suite's README](../../src/tests/e2e/README.md) has the options.

## 5. Azure SQL: the store suite and the measurement cases

Wave 6 added three opt-in cases to the store tests (`SqlServerMeasureTests`): the cost of the row-level security
predicates per engine call, the store key rows a bootstrap writes, and the error numbers a planned failover returns to
the store's transient retries. They run only against a database of their own, named by `PRODUCT_MEASURE_SQLSERVER`,
so in the runs of sections 2 to 4 they were skipped.

- **When and where.** From about 11:26 AM on 2026-12-01 to 9:01 PM, on the wave 6 tree, from WSL on the developer
  machine. A script made a new resource group with one server (Microsoft Entra only authentication, the test
  identity as admin, a firewall rule for this client's address only) and two new General Purpose serverless databases
  (Gen5, 1 vCore, auto-pause off), and deleted the resource group after the run.
- **The store suite**, on the first database (`PRODUCT_TEST_SQLSERVER`): 270 cases, 243 passed, 0 failed, 27 skipped.
  The skips: the 23 cases of the in-memory store that do not apply to it, 1 Azure SQL case that needs a database of its
  own, and the 3 measurement cases. Every migration, 0001 to 0010, applied from empty. Wave 5's counted run on its own
  tree had 264 cases and 240 passed ([its report](test-report-2026-11-28.md), section 5).
- **The measurement cases**, on the second database, with 20 rounds per phase and the planned failover started from
  the script through the Azure Resource Manager API once the failover case signalled: 3 of 3 passed. The row-level
  security case ran for about 9 hours, because it opens a new connection for each store call.

What they found, as indicative numbers from one run ([the Azure SQL scripts README](../../src/adapters/azure/sql/README.md),
"Measured on 2026-12-01", has the full figures):

| Case | Result |
|---|---|
| The store key rows of a bootstrap | Balanced wrote 666 engine rows and 735 store key rows, the same 735 as on SQLite. The store key statements took 46 ms of worker time and 3,235 logical reads |
| The row-level security cost per engine call | About 0.5 ms of worker time and 24 logical reads per call more than with the policy off, about a fifth more. The two "on" phases differ by about 110%, because the cost of a call grew with the rows each round added, so the figure is an order of size, not a value |
| What a planned failover returns | Error 40613 while the database was away, which the store's retries waited out (the longest operation took 46 seconds), and error number 0 with class 20 at the moment the connection broke, which is not in the store's transient list: one read on the store with retries failed through to its caller |

Two follow-ups come from them: the error at the moment a connection breaks (a retry is safe for a read, not for a
commit whose outcome is unknown), and engine reads whose cost grows with the rows in a table.

## 6. What does not run in CI

| What | Why not | Where its result is public |
|---|---|---|
| The browser suite | It needs Chrome and a running demo server | This report, sections 3 and 4 |
| The demo readiness check | It needs a running demo server | This report, section 4 |
| The Azure SQL store tests | They need a new, empty test database, named by `PRODUCT_TEST_SQLSERVER` | This report, section 5, on the wave 6 tree; [the test report of 2026-11-28](test-report-2026-11-28.md), section 5, on the wave 5 tree |
| The Azure SQL measurement cases | They need a database of their own, named by `PRODUCT_MEASURE_SQLSERVER` | This report, section 5: one run, indicative numbers |
| The read speed timings | They are opt in, with `PRODUCT_TIME_READS=1` | Nowhere yet: skipped in these runs too |

The web app's lint, unit tests and builds now run in CI. CI also runs the offline part of the browser suite (the `e2e`
check), the second MCP client check and the step samples, each against a local stub or a local server of its own.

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

Add `--read-only` for a run that writes nothing. [The demo kit README](../../src/demo/kit/README.md) has the kit's
options, `--demo-day` among them.

The Azure SQL store tests and the measurement cases, from `src/adapters/azure`: see
[the Azure SQL scripts README](../../src/adapters/azure/sql/README.md#run-against-a-live-database).
