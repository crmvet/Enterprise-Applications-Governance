# Test report: 2026-12-02

The record of the test runs behind wave 7, made on Wednesday 2026-12-02. All times are US Eastern.

**Status:** built and tested; runs as a demo install with fictional data; no release yet. The 2021 Dataverse solution in
[Solutions](../../Solutions/) is still the only release. Every person, team and application in the demo is fictional.

AI sessions ran the tests and wrote this report. The author decides what is published.

The [test report of 2026-12-01](test-report-2026-12-01.md) records the runs of wave 6, the
[test report of 2026-11-28](test-report-2026-11-28.md) those of wave 5, and the
[test report of 2026-11-26](test-report-2026-11-26.md) those of waves 1 to 4b.

## 1. What was run, and on which tree

- **The tree.** Wave 7 built the items wave 6 carried that need no tenant ([the build log](README.md)). After its last
  fix round and the docs, the check runner, the web app checks and the browser suite ran on one `src/` tree, the tree
  of the private working repository's commit of that day. The browser suite ran from about 11:20 AM to 12:04 PM. Earlier
  that morning, on the tree of the last fix round, the verify runs played the browser suite in a writing run and in two
  read-only runs (section 4). In the afternoon, after the collation witness of section 5, the engine's reserved key
  check took up the letters the witness found; the check runner then ran again on that final tree, and section 2 gives
  its counts. That change touches only how the engine reads a key outside ASCII, which no browser step sends.
- **The public CI.** The CI run on this commit repeats the build, the .NET tests on net10.0 and net48, and the offline
  checks on GitHub's Windows runner: [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) runs
  `node tools/ci.mjs --no-scrub` from `src/`, 22 checks. Its runs are listed on the repository's
  [Actions page](https://github.com/crmvet/Enterprise-Applications-Governance/actions/workflows/ci.yml).
- **Where the runs of sections 2 to 4 ran.** On one developer machine, with no cloud, no tenant and no sign-in as a
  person:
  - The check runner ran on Linux (WSL2), so the .NET tests ran on their net10.0 target only. The CI job on Windows
    also runs the three engine test projects on .NET Framework 4.8, so its totals for them are larger than the counts
    below.
  - The browser suite ran in Chrome against local demo servers on a loopback address.
- **Azure SQL.** The runs above used no cloud service. At midday, on the wave 7 tree, the store suite ran against a new
  Azure SQL database, with the collation witness new in wave 7, and the database was deleted after the run (section 5).

## 2. Totals

| Suite | Command | Result |
|---|---|---|
| Every check of the check runner | `node tools/ci.mjs` from `src/` | All checks passed; the scrub gate ran separately |
| Engine and MCP tests (net10.0) | the runner's `test` check | 1,876 of 1,876 passed: engine 1,438 and MCP 438 |
| Azure host tests | the runner's `azure` check | 307 passed, 1 skipped |
| Store tests | the runner's `azure` check | 210 passed, 103 skipped |
| Engine fixtures | the runner's `fixtures` check | 992 passed, none failed |
| Replay records | the runner's `replay` check | 14 passed, none failed |
| Presets | the runner's `presets` check | Every full preset built and valid |
| Content check | the runner's `content` check | The playbook and guidelines clean, and the check's own 7 tests passed |
| Web app | the runner's `web` check | Lint clean, 607 of 607 unit tests passed, both builds built |
| Pipeline record step samples | the runner's `samples` check | 34 of 34 passed |
| Change tool step samples | the runner's `samples` check | 8 passed, 8 skipped |
| Demo kit tests | the runner's `kit` check | 64 of 64 passed |
| Second MCP client (TypeScript SDK) | the runner's `mcp-clients` check | 2 of 2 passed |
| The browser suite without a browser | the runner's `e2e` check | Clean: 23 specs and 215 steps match the presenter scripts, the 246 counts the scripts' proofs name are each checked, each of the 75 side sheets is performed by a step, and each of the 41 write tools |
| Browser suite, desktop-1280 | `node run.mjs` in `src/tests/e2e` | 215 of 215 steps passed |
| Browser suite, phone-390 | the same run | 215 of 215 steps passed |
| Accessibility at each step's end | the same run | 0 issues at 215 step ends at each width (label in name and target size) |
| Demo readiness check | `node src/demo/kit/demo.mjs check` | GO for all 23 scenarios |

The skips:

- **The one Azure host test skipped** is the read speed timing (`ReadSpeedTests`). It runs only with
  `PRODUCT_TIME_READS=1`.
- **The 103 store tests skipped** are of three kinds. 75 are the Azure SQL cases, which run only when
  `PRODUCT_TEST_SQLSERVER` names an empty test database. 24 are shared store cases that apply only to the row stores,
  which the in-memory store skips. 4 are opt-in cases: the three measurement cases, which need a database of their own
  (`PRODUCT_MEASURE_SQLSERVER`), and the collation witness, which runs only when `PRODUCT_COLLATION_WITNESS_OUT` names
  a folder for its files.
- **The 8 change tool step sample cases skipped** are the PowerShell sample's. They run where `pwsh` or Windows
  PowerShell is, and the Linux machine had neither. The bash sample's 8 cases passed.

The check runner's other checks passed too: dashes, JSON, the logical model, the web app's packages, the product docs
and the model generators. [The testing guide](../../src/docs/testing.md) says what each one does.

## 3. The browser run

- **When.** 2026-12-02, from about 11:20 AM to 12:04 PM.
- **Against what.** A local demo that the demo kit started (`demo local up`) on a fresh store seeded with the fictional
  demo estate, with the demo director run after it. Before the phone project, the reset command put the same fresh
  store back.
- **How.** `run.mjs`, a writing run, on one worker, in file order, with no retries, in the installed Chrome, with the
  kit's folder given. A step passes only when every check in it passed and every side sheet it declares was sent for
  real and answered ok. At the end of every step, the suite checks the page for two WCAG 2.2 rules, label in name
  (2.5.3) and target size (2.5.8), and counts each hit as an issue. This is a check of two rules, not a conformance
  claim.

| Project | Viewport | Steps passed | Failed | Skipped | Skipped writes | Side sheets performed | Write tools performed | Accessibility issues |
|---|---|---|---|---|---|---|---|---|
| desktop-1280 | 1280 by 900 | 215 of 215 | 0 | 0 | 0 | 75 of 75 | 41 of 41 | 0 |
| phone-390 | 390 by 844 | 215 of 215 | 0 | 0 | 0 | 75 of 75 | 41 of 41 | 0 |
| **Both** | | **430 of 430** | **0** | **0** | **0** | | | **0** |

Wave 7 added one step, S-13.4: the measure windows end on the reader's own day, and the page says which day that is
([the scenario catalog](../../src/docs/demo/scenarios.md)). It changed what some steps check: S-22.15 now runs the gap
check and reads the owner comparison it makes, and every step's end runs the two accessibility rules. One screenshot
per step and width, the summary and Playwright's report stay in a run folder that git ignores.

## 4. The verify runs

Earlier the same morning, on fresh stores built from the tree of the last fix round, between about 9:00 and 10:45 AM:

| Run | What it checks | Result |
|---|---|---|
| A writing run | The same suite as section 3 | 215 of 215 at each width, 0 skipped writes, 0 accessibility issues |
| A read-only run on a fresh store | The suite reads and never writes; each write step's check is read from the store | 215 of 215 at each width, nothing listed as not checkable, 0 accessibility issues |
| A read-only run on a store made 3 days ago | A store made with `demo local up --made-days-ago 3`: its seeded estate, the director's rows and the engine's stamps all read 3 days old, and the run checks that they do | 215 of 215 at each width. 10 counts in S-01.1, S-01.2 and S-01.4 move with the store's age; they are checked as a lower bound and listed as not checkable, never failed. The demo check gave GO with its warning that the estate day is past |
| The demo check on a fresh store | Health, configuration, every persona's sign-in, the story's approval requests, each persona's pending work and every scenario's preconditions | GO for all 23 scenarios |
| The accessibility sweep | `a11y.mjs` in `src/ui/harness/scripts` opens every page, and on each the main action sheet the persona sees (plus the listed sheets), at 1280 and 390 pixels, runs the two rules, and cross-checks with axe-core's matching rules | 0 issues |

[The testing guide](../../src/docs/testing.md) explains the read-only mode, the store's age and the accessibility
checks, and [the browser suite's README](../../src/tests/e2e/README.md) has the options.

## 5. Azure SQL: the store suite and the collation witness

CI runs no SQL Server, so the Azure SQL cases run only against a real database. This run was the first on SQL Server
of what wave 7 changed in the Azure SQL store: migration 0011 (the promoted columns and their indexes, and the fill),
the promoted column reads, the retry rule for a broken connection, and the escape of a key that ends in a space.
A planned failover with the new retry rule ran the same afternoon on a database of its own (the last item below); the
second measurement of the row-level security cost ran on 2026-12-04 (the last item below).

- **When and where.** From about 12:05 to 12:25 PM on 2026-12-02, on the wave 7 tree, from WSL on the developer
  machine. A script made a new resource group with one server (Microsoft Entra only authentication, the test identity
  as admin, a firewall rule for this client's address only) and one new General Purpose serverless database (Gen5, 1
  vCore, auto-pause off), and deleted the resource group after the run.
- **The store suite** (`PRODUCT_TEST_SQLSERVER`): 313 cases, 285 passed, 0 failed, 28 skipped. The skips: the 24 cases
  of the in-memory store that do not apply to it, 1 Azure SQL case that needs a database of its own, and the 3
  measurement cases. Every migration, 0001 to 0011, applied from empty. Wave 6's run on its own tree had 270 cases and
  243 passed ([its report](test-report-2026-12-01.md), section 5).
- **The collation witness** (`CollationWitnessTests`, with `PRODUCT_COLLATION_WITNESS_OUT`) read three collations
  that ignore case and accents, `Latin1_General_100_CI_AI_SC`, `Latin1_General_CI_AI` and
  `SQL_Latin1_General_CP1_CI_AI`, into files of the code points each one equates with a piece of a reserved key form.
  The engine's reserved key check missed 22 readings of letters in them, such as the open e (U+025B), which
  these collations equate with "e". Its fold table took them up the same day: it now
  holds 356 code points with 362 readings, and the engine's witness test reads every line of the three files on every
  run. 18 marks that repeat or lengthen the character before them, such as the iteration mark U+3005, are recorded in
  the test as known misses and carried: the witness reads each as the character before it in its frame, so folding
  them as one letter would be wrong, and a check that reads them needs a design of its own.
- **A planned failover with the new retry rule** (`WhatAPlannedFailoverReturnsToTheStore`), from about 1:20 to 1:30 PM
  on another new database of its own, deleted after the run. The failover call was accepted. Over 201 seconds of
  probes, no operation of the store with the product's retry rule failed through to its caller (0 of 292); the store
  with no retries, the baseline, had 5 of 286 fail through: error number 0, class 20, once at the moment the connection
  broke, and error 40613 four times while the database was away. The longest operation of the default store took 51
  seconds. In wave 6's run, one read of the default store failed through with number 0. One run, so this is
  indicative, not a claim that the store rides out every failover
  ([the Azure SQL scripts README](../../src/adapters/azure/sql/README.md), "Measured on 2026-12-02").
- **The second row-level security measurement** (`TheCostOfTheRowLevelSecurityPredicatesPerEngineCall`, with the
  bootstrap key case), from about 7:20 PM to 11:22 PM ET on 2026-12-04, on the same tree, on another new database of
  its own, deleted after the run: 3 cases, 2 passed, 0 failed, 1 skipped (the failover, not asked for). The estate size
  stayed the same in each phase (27 estates seeded first, 8 rounds a phase, 272 engine calls a phase). The worker time
  per call differed by 0.2 ms between the policy on and off, less than the 23.5% drift between the two on phases, and
  reads per call were fewer with the policy on: no measurable cost per call at this estate size. The growth seen on
  2026-12-01 came from the rows each round added. One run, so indicative
  ([the Azure SQL scripts README](../../src/adapters/azure/sql/README.md), "Measured on 2026-12-04").

The product's own stores compare keys under a binary collation, so the witness concerns a store that would compare keys
ignoring case and accents, not the stores the product ships.

## 6. What does not run in CI

| What | Why not | Where its result is public |
|---|---|---|
| The browser suite | It needs Chrome and a running demo server | This report, sections 3 and 4 |
| The demo readiness check | It needs a running demo server | This report, section 4 |
| The accessibility sweep | It needs a running demo server | This report, section 4 |
| The Azure SQL store tests | They need a new, empty test database, named by `PRODUCT_TEST_SQLSERVER` | This report, section 5, on the wave 7 tree; [the test report of 2026-12-01](test-report-2026-12-01.md), section 5, on the wave 6 tree |
| The collation witness | It needs a SQL Server database | This report, section 5; its files are in the engine's tests, which CI runs |
| The Azure SQL measurement cases | They need a database of their own, named by `PRODUCT_MEASURE_SQLSERVER` | [The test report of 2026-12-01](test-report-2026-12-01.md), section 5: one run, indicative numbers; this report, section 5, the failover (2026-12-02) and the second row-level security measurement (2026-12-04) |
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

Add `--read-only` for a run that writes nothing. [The demo kit README](../../src/demo/kit/README.md) has the kit's
options, `--made-days-ago` among them.

The Azure SQL store tests, the measurement cases and the collation witness, from `src/adapters/azure`: see
[the Azure SQL scripts README](../../src/adapters/azure/sql/README.md#run-against-a-live-database).
