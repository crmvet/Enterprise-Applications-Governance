# Test report: 2026-12-16, wave 12

The record of the test runs behind wave 12, made on Wednesday 2026-12-16. All times are US Eastern. Waves 10 and 11 have
no report of their own: their runs are in [What works today](../../src/adapters/azure/STATUS.md), day by day. The
[test report of 2026-12-06b](test-report-2026-12-06b.md) is the last before this one.

**Status:** built and tested; runs as a demo install with fictional data; no release yet. The 2021 Dataverse solution in
[Solutions](../../Solutions/) is still the only release. Every person, team and application in the demo is fictional.

AI sessions ran the tests and wrote this report. The author decides what is published.

## 1. What was run, and on which tree

- **The tree.** Wave 12 wrote tests for the parts of built rules that no test covered, and fixed the four faults they
  found ([document 25](../design/step2/25-engine.md), B25-29): a gate holds only a decision that would pass it, a gate
  requirement counts only a yes that stands, the engine records who decided, and what a deployment report says is kept.
  The web app gained "As reported" on a deployment's page and "Park, redirect or decline" on an intake request's page.
- **Where.** Sections 2 and 3 ran on one developer machine, with no cloud and no tenant. The check runner ran on Linux
  (WSL2), so the .NET tests ran on their net10.0 target only; the public CI runs the same checks on Windows, with the
  engine tests on .NET Framework 4.8 too. Section 4 ran against a new Azure SQL database.

## 2. Totals

| Suite | Command | Result |
|---|---|---|
| Every check of the check runner | `node tools/ci.mjs` from `src/` | All checks passed, with the scrub gate skipped (the maintainers run it on its own) |
| Engine and MCP tests (net10.0) | the runner's `test` check | 1,976 of 1,976 passed |
| Azure host tests | the runner's `azure` check | 363 passed, 1 skipped (the opt-in read speed timing) |
| Store tests | the runner's `azure` check | 234 passed, 120 skipped (the Azure SQL cases of section 4, the cases the in-memory store skips and the opt-in measurements) |
| Engine fixtures | the runner's `fixtures` check | 1,021 passed, none failed |
| Replay records | the runner's `replay` check | 14 passed, none failed |
| Web app | the runner's `web` check | Lint clean, 711 of 711 unit tests passed, both builds built |
| Pipeline record step samples | the runner's `samples` check | 34 of 34 passed |
| Change tool step samples | the runner's `samples` check | 8 passed, 8 skipped (the PowerShell sample's, which run where PowerShell is) |
| Demo kit tests | the runner's `kit` check | 75 of 75 passed |
| Second MCP client (TypeScript SDK) | the runner's `mcp-clients` check | 2 of 2 passed |
| Demo readiness check | `node src/demo/kit/demo.mjs check` | GO for all 25 scenarios on the fresh store |
| Browser suite, desktop-1280 | `node run.mjs` in `src/tests/e2e` | 236 of 236 steps passed |
| Browser suite, phone-390 | the same run | 236 of 236 steps passed |

## 3. The browser run

On a fresh local demo store, seeded with the fictional estate and its history, with the demo director run after it, and
put back fresh before the phone project: a writing run, one worker, in file order, no retries, in the installed Chrome.
From about 7:26 to 8:14 PM. None of the 472 steps failed or was skipped, no write was skipped, and the accessibility checks
at each step's end (label in name, target size) found no issue at 236 step ends at each width.

Wave 12 added one step: S-23.38, where the platform admin redirects a request to an application that exists, accepts it,
and the request is over. S-05.6 now also opens a deployment whose report names an AI as its only code approver.

**What the earlier runs of the same day found.** One run stopped in the middle because the machine's disk was full;
nothing in the product caused it. The next passed every step but one, S-04.9 on the phone: the sheet that confirms a
document vanished about a second after its answer came. Its trace showed two reads whose connection broke right after
the write, one of them `whoami`, and the page read that as a person with no rights and took the action away with its
open sheet. The web app now asks a read whose connection broke once more (never a write, which might have arrived), and
a test holds it. Two wordings on the intake request's page changed too. Then the whole suite ran again on the final tree:
the run above.

## 4. Azure SQL: the store suite and migrations 0014 and 0015

CI runs no SQL Server, so the Azure SQL cases run only against a real database. A script made one temporary server and
one new, empty serverless database, and deleted them after the run.

- **The store suite** (`PRODUCT_TEST_SQLSERVER`): 354 cases, 324 passed, none failed, 30 skipped. Every migration, 0001
  to 0015, applied from empty: the suite's first reported run with `0014` and `0015`.
- `StateSnapshotSqlTests.Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate`, whose stale assertion failed
  on 2026-12-06, passed.
- `StateSnapshotSqlTests.TheDatabaseRefusesAnUpdateADeleteAndASecondRowForTheSameDay` now also tries a delete, and the
  append-only ledger table refuses it.

## 5. How to rerun them

As in the [test report of 2026-12-06b](test-report-2026-12-06b.md), section 7.
