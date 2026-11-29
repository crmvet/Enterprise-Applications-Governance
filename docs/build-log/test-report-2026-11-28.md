# Test report: 2026-11-28

The record of the test runs behind wave 5, made on Saturday 2026-11-28. All times are US Eastern.

**Status:** built and tested; runs as a demo install with fictional data; no release yet. The 2021 Dataverse solution in
[Solutions](../../Solutions/) is still the only release. Every person, team and application in the demo is fictional.

AI sessions ran the tests and wrote this report. The author decides what is published.

The [test report of 2026-11-26](test-report-2026-11-26.md) records the runs of waves 1 to 4b and of 2026-11-27.

## 1. What was run, and on which tree

- **The tree.** Wave 5 built the parts of the design that need no tenant ([the build log](README.md), Friday
  2026-11-27 and Saturday 2026-11-28). After its last fix round, the check runner, the web app checks, the browser
  suite and the demo check ran on one `src/` tree, the tree of the private working repository's commit of that
  evening. The check runner ended at about 9:45 PM and the web app checks at about 9:46 PM. The browser suite ran from
  about 9:47 to 10:30 PM, and the demo check at about 10:32 PM. The public pass after that commit changed wording
  in 25 files of `src/`. One of them is text the web app shows: the configuration builder's tier hint now reads "Tiers
  are rows with a rank, so the number of tiers is configuration." instead of saying the engine runs any number of
  them, and demo step S-10.7's test checks the new words. So the web app checks ran again (lint clean, 556 of 556
  tests, both builds), the browser suite's offline checks ran again (clean), and scenario S-10 played again on a
  fresh local demo store: 7 of 7 steps at 1280 px and 7 of 7 at 390 px. No other code, no assertion and no migration
  changed. The CI run on this commit runs the fixtures and every other check on the published tree. The 25 files:
  - the tier hint in `src/ui/harness/src/pages/configuration/builder.tsx`, its check in
    `src/tests/e2e/specs/S-10-configuration.spec.ts`, the same words in the S-10 presenter script
    (`src/docs/demo/scenarios/S-10-configuration.md`), in `src/docs/admin.md` and in
    `src/docs/guide/configuration-admin.md`, and comments in `src/ui/harness/src/data/configRows.ts` and
    `src/ui/harness/src/pages/configuration/logic.ts`;
  - which PowerShell the change tool step samples' test runs, in `src/samples/itsm-steps/README.md`;
  - comments in `src/adapters/azure/seed/demo-director.mjs` and in three web app files:
    `src/ui/harness/src/data/writes.ts`, `src/ui/harness/src/pages/Records.tsx` and
    `src/ui/harness/src/pages/work-approvals/decisionSheets.tsx`;
  - comments that said "any number of tiers" and now name the tier counts the tests run, in two test files
    (`src/adapters/azure/tests/Product.Azure.Tests/WebAppApiTests.cs` and
    `src/mcp/tests/Product.Mcp.Core.Tests/FlowTests.cs`), the fixture generator `src/fixtures/tier-presets.gen.mjs`, the
    web app test `src/ui/harness/src/data/tiers.wave5.test.ts` and two web app pages
    (`src/ui/harness/src/pages/Overview.tsx` and `src/ui/harness/src/pages/register-extras/ApplicationsRegister.tsx`);
  - the license notes in `src/THIRD-PARTY.md`;
  - status and test lines in `src/adapters/azure/STATUS.md`;
  - the Azure SQL run's wording in `src/adapters/azure/sql/README.md`;
  - a heading in `src/fixtures/README.md`;
  - the description text of three engine fixtures in `src/fixtures/op-09/`: `four-tiers-valid.json`,
    `four-tiers-activation-valid.json` and `four-tiers-working-set-valid.json`. The fixtures check does not read a
    fixture's description.
- **The Azure SQL run** ended earlier, at about 7:55 PM (section 5). After it, no engine, store or migration code and no
  store test changed in `src/`: the later edits were to documentation, comments, fixture descriptions, the content
  check and the one web app hint above.
  It is the one run in this report that used a cloud service: one new, empty database, made for the run and deleted
  after it.
- **The public CI.** The CI run on this commit repeats the build, the .NET tests on net10.0 and net48, and the offline
  checks on GitHub's Windows runner: [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml) runs
  `node tools/ci.mjs --no-scrub` from `src/`. Since wave 5 the check runner also runs the change tool's step samples
  and the second MCP client check. Its runs are listed on the repository's
  [Actions page](https://github.com/crmvet/Enterprise-Applications-Governance/actions/workflows/ci.yml).
- **Where the runs in this report ran.** The check runner, the web app checks, the browser suite and the demo check ran
  on one developer machine, with no cloud, no tenant and no sign-in as a person:
  - The check runner ran on Linux (WSL2), so the .NET tests ran on their net10.0 target only. The CI job on Windows
    also runs the three engine test projects on .NET Framework 4.8, so its totals for them are larger than the counts
    below.
  - The web app checks ran with Node.js.
  - The browser suite ran in Chrome against a local demo server on a loopback address (section 3).

## 2. Totals

| Suite | Command | Result |
|---|---|---|
| Every check of the check runner | `node tools/ci.mjs --no-scrub` from `src/` | All checks passed; the scrub gate is skipped here and runs separately before the push |
| Engine and MCP tests (net10.0) | the runner's `test` check | 1,450 of 1,450 passed: engine 1,044 (Core 478, Configuration 387, Runtime 179) and MCP 406 |
| Azure host tests | the runner's `azure` check | 288 passed, 1 skipped |
| Store tests | the runner's `azure` check | 175 passed, 89 skipped |
| Engine fixtures | the runner's `fixtures` check | 984 passed, none failed |
| Replay records | the runner's `replay` check | 14 passed, none failed |
| Presets | the runner's `presets` check | Every full preset built and valid |
| Pipeline record step samples | the runner's `samples` check | 33 of 33 passed |
| Change tool step samples | the runner's `samples` check | 8 passed, 8 skipped |
| Demo kit tests | the runner's `kit` check | 40 of 40 passed |
| Second MCP client (TypeScript SDK) | the runner's `mcp-clients` check | 2 of 2 passed |
| The browser suite without a browser | the runner's `e2e` check | Clean: 23 specs and 214 steps match the presenter scripts, the 245 counts the scripts' proofs name are each checked, and each of the 75 side sheets is performed by a step |
| Web app type check and package check | `npm run lint` in `src/ui/harness` | Clean |
| Web app unit tests | `npm test` in `src/ui/harness` | 556 of 556 passed |
| Web app builds | `npm run build:app` and `npm run build` in `src/ui/harness` | Both built |
| Browser suite, desktop-1280 | `node run.mjs` in `src/tests/e2e` | 214 of 214 steps passed |
| Browser suite, phone-390 | the same run | 214 of 214 steps passed |
| Demo readiness check | `node src/demo/kit/demo.mjs check` | GO for all 23 scenarios |
| Store tests against Azure SQL | the store tests with `PRODUCT_TEST_SQLSERVER` set (section 5) | 240 passed, none failed, 24 skipped |

The skips:

- **The one Azure host test skipped** is the read speed timing (`ReadSpeedTests`). It runs only with
  `PRODUCT_TIME_READS=1`.
- **The 89 store tests skipped** are of two kinds: the Azure SQL cases, which run only when `PRODUCT_TEST_SQLSERVER`
  names an empty test database, and the shared store cases that apply only to the row stores, which the in-memory
  store skips. Section 5 has the run with a database.
- **The 8 change tool step sample cases skipped** are the PowerShell sample's. They run where `pwsh` or Windows
  PowerShell is, and the Linux machine had neither. The check reports a sample it cannot run as skipped, never as
  passed. The bash sample's 8 cases passed.

The check runner's other checks passed too: dashes, JSON, the logical model, the playbook and guidelines content, the
web app's packages, the product docs and the model generators. [The testing guide](../../src/docs/testing.md) says
what each one does.

## 3. The browser run

- **When.** 2026-11-28, from about 9:47 to 10:30 PM (02:47 to 03:30 UTC on 2026-11-29).
- **Against what.** A local demo that the demo kit started (`demo local up`): the server on a loopback address with the
  development sign-in and the demo flag, a fresh store seeded with the fictional demo estate, and the demo director run
  after it. Before the phone project, the reset command put the same fresh store back, so each project played on a
  fresh store.
- **How.** `run.mjs`, a writing run (not read only), on one worker, in file order, with no retries, in the installed
  Chrome, with the kit's folder given. Each test is one presenter step. A step passes only when every check in it
  passed and every side sheet it declares was sent for real and answered ok.

| Project | Viewport | Steps passed | Failed | Skipped | Skipped writes | Side sheets performed | Write tools performed |
|---|---|---|---|---|---|---|---|
| desktop-1280 | 1280 by 900 | 214 of 214 | 0 | 0 | 0 | 75 of 75 | 41 of 41 |
| phone-390 | 390 by 844 | 214 of 214 | 0 | 0 | 0 | 75 of 75 | 41 of 41 |
| **Both** | | **428 of 428** | **0** | **0** | **0** | | |

- **Side sheets.** A side sheet is a form through which a person writes. The web app has 75 of them, with 41 write
  tools behind them, as [`check-actions.mjs`](../../src/tests/e2e/tools/check-actions.mjs) counts them from the
  source. Each project performed all 75 for real. Wave 5 added one: the change manager's attestation of a linked
  change's authorization, which S-05.9 performs.
- **Steps that stand in for another tool.** S-05.8 plays the change tool of a linked portfolio with the kit's
  `demo local itsm-report`, which posts through the record endpoint as the change tool's workload identity, so it
  performs no side sheet. S-23.28 makes a failed approval card with the kit's `demo local fail-card`. Both need the
  kit's folder and run only against a local server.
- **Refusals the steps expect.** In each project, two steps prove a refusal, and the run lists it as a refused write.
  In S-07.6, an AI use rule of "never" on payroll data refuses a data use, and nothing is written. In S-22.7, linking
  the same runbook a second time is refused after the first link is recorded. Both steps passed, because the refusal
  is what they check.
- **Pacing.** To stay under the server's request limit, 7 steps waited before a page load in desktop-1280, and 8 in
  phone-390. Each wait is a note in the run's summary, not a failure.
- **The leave.** In each project, S-23.37, the last step, notes that the confirmed leave moved 4 open approvals to
  someone who can answer them.
- **What the run leaves.** One screenshot per step and width, the summary JSON and Playwright's HTML report, in a run
  folder that git ignores. They are not part of this repository.

### The scenario specs

The presenter scripts behind the specs are in [the scenario catalog](../../src/docs/demo/scenarios.md). S-22 and S-23
play last and perform the sheets that the earlier scenarios do not. Across the 23 specs, every side sheet the web app
offers is performed.

| Scenario | What it plays | Spec | Steps | New in wave 5 |
|---|---|---|---|---|
| S-01 | PMO: the portfolio at a glance | [S-01-portfolio-overview.spec.ts](../../src/tests/e2e/specs/S-01-portfolio-overview.spec.ts) | 5 | |
| S-02 | Maker and Claude Code: governance inside the AI build loop | [S-02-ai-build-loop.spec.ts](../../src/tests/e2e/specs/S-02-ai-build-loop.spec.ts) | 8 | |
| S-03 | Platform admin: triage, the gap check, places and leavers | [S-03-triage-gap-check-places-leavers.spec.ts](../../src/tests/e2e/specs/S-03-triage-gap-check-places-leavers.spec.ts) | 9 | |
| S-04 | Business owner: approvals, owners and the lifecycle | [S-04-business-owner-approvals.spec.ts](../../src/tests/e2e/specs/S-04-business-owner-approvals.spec.ts) | 11 | |
| S-05 | Change manager: changes and flagged deployments | [S-05-changes-and-deployments.spec.ts](../../src/tests/e2e/specs/S-05-changes-and-deployments.spec.ts) | 9 | S-05.7 to S-05.9 |
| S-06 | Architect: reviews and exceptions | [S-06-reviews-and-exceptions.spec.ts](../../src/tests/e2e/specs/S-06-reviews-and-exceptions.spec.ts) | 7 | S-06.7 |
| S-07 | Data: domains, a data-use card, the never rule and copies | [S-07-data-taxonomy.spec.ts](../../src/tests/e2e/specs/S-07-data-taxonomy.spec.ts) | 11 | |
| S-08 | AI lead and security reviewer: agents | [S-08-agents.spec.ts](../../src/tests/e2e/specs/S-08-agents.spec.ts) | 6 | |
| S-09 | PMO, business owner and platform admin: demand, the portfolio and retirement | [S-09-demand-portfolio-retirement.spec.ts](../../src/tests/e2e/specs/S-09-demand-portfolio-retirement.spec.ts) | 11 | |
| S-10 | Configuration admins: change the rules safely | [S-10-configuration.spec.ts](../../src/tests/e2e/specs/S-10-configuration.spec.ts) | 7 | S-10.7 |
| S-11 | Platform admin: roles and access | [S-11-roles-and-access.spec.ts](../../src/tests/e2e/specs/S-11-roles-and-access.spec.ts) | 4 | |
| S-12 | Maker: guidelines and the playbook | [S-12-guidelines.spec.ts](../../src/tests/e2e/specs/S-12-guidelines.spec.ts) | 3 | |
| S-13 | PMO: measures and slide-back signals | [S-13-measures.spec.ts](../../src/tests/e2e/specs/S-13-measures.spec.ts) | 3 | |
| S-14 | Platform admin: run the product | [S-14-admin.spec.ts](../../src/tests/e2e/specs/S-14-admin.spec.ts) | 5 | |
| S-15 | Auditor: answer from the record | [S-15-auditor.spec.ts](../../src/tests/e2e/specs/S-15-auditor.spec.ts) | 4 | |
| S-16 | Teams and committees: who answers, who supports, what waits | [S-16-teams-and-committees.spec.ts](../../src/tests/e2e/specs/S-16-teams-and-committees.spec.ts) | 6 | |
| S-17 | Architect: the dependency map and what breaks | [S-17-dependency-map.spec.ts](../../src/tests/e2e/specs/S-17-dependency-map.spec.ts) | 5 | |
| S-18 | Reader: search, filters and what a reader may do | [S-18-search-and-lists.spec.ts](../../src/tests/e2e/specs/S-18-search-and-lists.spec.ts) | 6 | |
| S-19 | Auditor: the decision log and the documents | [S-19-decision-log-and-documents.spec.ts](../../src/tests/e2e/specs/S-19-decision-log-and-documents.spec.ts) | 4 | |
| S-20 | Requester: a request from the web app, with no AI | [S-20-requester.spec.ts](../../src/tests/e2e/specs/S-20-requester.spec.ts) | 7 | S-20.6, S-20.7 |
| S-21 | Claude Code over MCP: what an AI client may do, and what it may not | [S-21-claude-code-refusals.spec.ts](../../src/tests/e2e/specs/S-21-claude-code-refusals.spec.ts) | 8 | |
| S-22 | Everyday records: the work between the decisions | [S-22-everyday-records.spec.ts](../../src/tests/e2e/specs/S-22-everyday-records.spec.ts) | 38 | |
| S-23 | Every other action: drafts, answers, rules and records | [S-23-every-other-action.spec.ts](../../src/tests/e2e/specs/S-23-every-other-action.spec.ts) | 37 | S-23.32 to S-23.37 |
| **23 specs** | | | **214** | **13** |

### The 13 steps wave 5 added

| Step | Title |
|---|---|
| S-05.7 | A change in a portfolio with its own change tool |
| S-05.8 | The change tool reports the authorization |
| S-05.9 | The change manager attests where no step reports |
| S-06.7 | A review the rules opened |
| S-10.7 | Tiers are rows: check a fourth tier |
| S-20.6 | The platform admin sends a request back |
| S-20.7 | The requester revises and submits again |
| S-23.32 | The change manager sends a change back |
| S-23.33 | Revise the sent-back change and submit it again |
| S-23.34 | A configuration admin rejects the import |
| S-23.35 | Revise the discarded draft as a new draft |
| S-23.36 | Link a Defender finding and a Purview audit record |
| S-23.37 | A leave today moves the approvals that wait only on the leaver |

## 4. The demo check

At about 10:32 PM, after the browser run, `demo local up` made another fresh local store, and `demo check` gave GO for
all 23 scenarios. It writes nothing. It checks the server's health, the configuration, every persona's sign-in, the
story's approval requests, each persona's pending work and every scenario's preconditions.
[The demo kit README](../../src/demo/kit/README.md) has the precondition language and every option.

## 5. The store tests against Azure SQL

- **When.** 2026-11-28, ending at about 7:55 PM, on the wave 5 tree of that evening (section 1).
- **Against what.** A new, empty Azure SQL Database (serverless), made for this run, with Microsoft Entra only
  authentication and the test identity as its admin. It was deleted after the run.
- **What ran.** The whole store test project, with `PRODUCT_TEST_SQLSERVER` naming that database. The tests applied
  every migration, 0001 to 0010, from empty. Then they ran every Azure SQL case of the store conformance, engine
  parity, approval outbox and seed bundle tests, one case at a time.

| Cases | Passed | Failed | Skipped |
|---|---|---|---|
| 264 | 240 | 0 | 24 |

- **The skips.** 23 are cases of the in-memory store that do not apply to it. One is an Azure SQL case that needs a
  database of its own.
- **Beside section 2.** Without a database, the same 264 cases gave 175 passed and 89 skipped, so 65 more cases passed
  here.
- **The fault the database found.** Two earlier attempts each had a new, empty database of their own, deleted the same
  way. The first stopped before any test ran, on a fault in the script that set up the run. The second ran every case,
  and 4 cases failed, all from one fault, in a test. The store conformance test wrote four live configuration rows of
  the data taxonomy outside an activation, and the `fn_ConfigWriter` block predicate of the database's row-level
  security refused them. SQLite has no row-level security, so the runs without a database never met it. The test now
  writes those rows inside an activation, and on Azure SQL it also checks that a plain write of one is refused. The
  run counted above is on the fixed test.
- **Not measured.** The cost of the row-level security predicates per request, the cost of the store key rows on a
  bootstrap, and the error numbers a failover returns to the store's transient retries (`SqlTransientRetry`). The run
  used one database and no failover.
- **What it is not.** It is a test run against an empty test database, not an install. No real install exists.
  [The Azure SQL scripts README](../../src/adapters/azure/sql/README.md#run-against-a-live-database) records the same
  run.

## 6. What does not run in CI

| What | Why not | Where its result is public |
|---|---|---|
| The browser suite | It needs Chrome and a running demo server | This report, section 3 |
| The web app's unit tests and builds | The check runner checks the web app's packages, not its tests or builds | This report, section 2 |
| The demo readiness check | It needs a running demo server | This report, section 4 |
| The Azure SQL store tests | They need a new, empty test database, named by `PRODUCT_TEST_SQLSERVER` | This report, section 5: one counted run, on 2026-11-28 |
| The read speed timings | They are opt in, with `PRODUCT_TIME_READS=1` | Nowhere yet: skipped in these runs too |

CI does run the offline part of the browser suite, the runner's `e2e` check. It holds every spec to its presenter
script (one test per step, with the same IDs, titles and order), checks each count a script names, and holds every
side sheet of the web app to a step that performs it. CI also runs the second MCP client check, which starts a local
server of its own on a loopback address, and the step samples, each against a local stub.

## 7. How to rerun them

The runs need the .NET 10 SDK, Node.js 22 or later and, for the browser suite, Google Chrome.
[The testing guide](../../src/docs/testing.md) has every option. On Windows with Smart App Control, run the .NET checks
on Linux, for example in WSL, as the guide explains.

The check runner, from `src/` (`--no-scrub` skips the scrub gate and the content check's working default anchors,
whose files are not in this repository):

```
node tools/ci.mjs --no-scrub
```

The web app, from `src/ui/harness`:

```
npm ci --ignore-scripts
npm run lint
npm test
npm run build:app
npm run build
```

The second MCP client alone, from `src/tests/mcp-clients`, after the Azure adapter is built
(`dotnet build Product.Azure.sln -c Release` in `src/adapters/azure`). [Its README](../../src/tests/mcp-clients/README.md)
says what it checks:

```
npm ci --ignore-scripts
node --test check.mjs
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

A writing run against a local server needs `--kit-folder`, because S-05.8 and S-23.28 run the kit's commands there.
[The demo kit README](../../src/demo/kit/README.md) has the kit's options, its folder and the reset.

The Azure SQL store tests, from `src/adapters/azure`, against a new, empty test database whose identity owns it:

```
PRODUCT_TEST_SQLSERVER="<connection string of a new, empty test database>" dotnet test --project tests/Product.Azure.Stores.Tests -c Release
```

Use a new database for each run: ledger rows can never be deleted. Adding `-- --filter-trait Store=SqlServer` runs
the Azure SQL cases alone. `PRODUCT_TEST_SQLSERVER_APP_IDENTITY` optionally names the managed identity of the app's
database user, which migration 0003 makes. [The Azure SQL scripts README](../../src/adapters/azure/sql/README.md#run-against-a-live-database)
has the details.
