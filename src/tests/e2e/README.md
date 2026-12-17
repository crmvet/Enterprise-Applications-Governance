# The end-to-end suite

One Playwright Test spec per demo scenario, played in the web app against a running server, the way the presenter
plays it. The scenarios, their steps and the words each step proves on screen are in
[the scenario catalog](../../docs/demo/scenarios.md) and its presenter scripts. Every person, group, application, host
and ID the suite uses is fictional, except the two Microsoft portal hosts that the Defender and Purview link kinds name
(S-23.36 links to them; the paths and IDs are fictional).

- **One test per presenter step.** The test title starts with the step ID, such as `S-03.2 Who is asked, and who only
  advises`, so a failing test names the presenter step to look at.
- **Two projects:** `desktop-1280` (1280 by 900) and `phone-390` (390 by 844).
- **A screenshot per step and width**, `<scenario>-<step>-<width>.png` (such as `S-03-2-1280.png`): the
  pictures of each step.
- **A read-only mode** for a deployed Demo install, or for any store that must not change.
- **The installed Chrome** (Playwright's `chrome` channel). No browser is downloaded.

## Install

Node.js 22 or later and Google Chrome. In `src/tests/e2e`:

```
PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1 npm ci --ignore-scripts
```

The only package is `@playwright/test` 1.65.0 (Apache-2.0) with its two parts, pinned in `package-lock.json` and listed
in `src/THIRD-PARTY.md`. Set `E2E_CHROME` to a Chrome executable when Chrome is not installed where the `chrome`
channel looks.

## Run it against a local demo

The suite needs a server with a fresh demo store: the demo estate, seeded, and the demo director run after it. On a
local run that is `node src/demo/kit/demo.mjs local up` (port 5080 by default; `--port` and `--folder` choose others).
The server runs with the development sign-in, the demo flag and the directory mode Demo, as the kit starts it.

Then, from `src/tests/e2e`:

```
node run.mjs --base http://127.0.0.1:5080/app/ --reset "node ../../demo/kit/demo.mjs local reset" --kit-folder <folder>
```

`run.mjs` plays every scenario in order on `desktop-1280`, runs the reset command, then plays them again on
`phone-390`. `demo local reset` puts back the store `local up` saved right after the director and restarts the server
on it, in seconds; `demo local up` again does the same from the seed, in a few minutes. Any command that leaves the
same server on a fresh demo store will do. Pass the kit's own `--folder` (and `--port` for `local up`) when the server
is not the default one. Without `--reset` (or `E2E_RESET_COMMAND`) it plays the desktop project only and says so: a writing run
changes the store, so each project needs its own fresh store. `--projects phone-390` plays one project; spec names
after the options narrow the run, such as `node run.mjs S-04` for one scenario. `--kit-folder` names the kit's
`--folder` of the local server (`E2E_KIT_FOLDER`): S-23.28 runs the kit's `demo local fail-card` there to make a failed
approval card, and S-05.8 runs `demo local itsm-report` there to stand in for the change tool of the linked portfolio.
A writing run against a local server is refused without it, and it fails when any step skipped a write:
on a fresh local store every state a step needs is there, so a skip means an earlier step went wrong. From Git Bash,
put `MSYS_NO_PATHCONV=1` in front, or the folder reaches the suite as a Windows path.

Playwright's own command line works too, one project at a time on a fresh store, with the kit's folder for S-23.28
(without it that step fails on a local run, since its failed card cannot be made):

```
E2E_KIT_FOLDER=<folder> E2E_BASE_URL=http://127.0.0.1:5080/app/ npx playwright test --project=desktop-1280
E2E_BASE_URL=http://127.0.0.1:5080/app/ npx playwright test --project=desktop-1280 specs/S-16-teams-and-committees.spec.ts
```

A writing run that selects both projects at once is refused before the first step, with the reason. Write `--project=<name>` with the equals sign: `--project` takes several names, so a spec after `--project <name>` would be read as another project.

### The web app the server serves

Before the first step the global setup (`lib/global-setup.ts`) checks that the server serves the web app of this tree,
built from its current source:

- It reads the entry script that the server's `/app/` names and the one that this tree's
  `ui/harness/dist/app/index.html` names. Vite names the entry by a hash of the build, so the same entry means the
  same build. The rule is the demo kit's own (`webEntry()` in `src/demo/kit/lib/local.mjs`).
- It asks the demo kit whether that dist is older than the web app's source, or missing (`webAppIsStale()`, the rule
  `demo local up` builds by). The entries alone match when the server and the suite read the same old dist.

When the entries differ, or the dist is older than its source, the run stops before the first step, says which
(with both entries when they differ), and says how to fix it: build the web app of this tree and serve that build. `demo local up` builds a stale
web app before it starts the server; `demo local up --rebuild`, or `npm run build:app` in `ui/harness`, builds it
anyway. `E2E_WEB_BUILD=any` plays another build on purpose: the setup prints what it found and goes on. `run.json`
and `summary.json` record what the check found (`webApp`), and `run.mjs` prints one line beside the counts when the
check was bypassed, so a pass count never hides that the run played another build. When the setup stops a run, it
writes `setup-stopped.json` (the projects, the problems and the build check), `summary.json` lists the stop
(`stoppedInSetup`), and `run.mjs` closes with "played nothing: the global setup stopped the run before the first step"
or, when another project played, names the stopped one beside the projects played ("played desktop-1280; phone-390
stopped before the first step"), with the problems again, never with a stopped project as played. A run the setup
stopped exits 1.

### On Windows with Smart App Control

Smart App Control can stop the product's freshly built server from running on Windows, so the server runs in WSL and
the suite runs from Windows against it. WSL forwards its loopback ports to Windows, and the development sign-in takes
loopback requests only. `demo local up` from Windows does this on its own: it builds the web app, copies `src/` into
WSL and starts the server there. Keep the store and the build on WSL's own disk, never under `/mnt`.

## Read only

```
node run.mjs --base http://127.0.0.1:5080/app/ --read-only
```

`--read-only` (or `E2E_READ_ONLY=1`) skips every write: each step opens its pages and checks what they show before
anyone acts, and the summary lists each write it skipped. Both projects then play on the same store. A step whose
proof is the result of a write checks the state before the write and says what it skipped. Claude Code's reads on
the MCP endpoint still run on a local server; its refused calls and drafts are skipped.

A step that stands on a record an earlier step writes (S-22.25 corrects the deployment S-22.5 records) finds that
record first. When it is not on the store, the step calls `demo.missing()`: a read-only run skips the step and the
summary names what was missing, and a local writing run fails it, since every earlier write ran there. So a read-only
run on a fresh store passes, and a writing run still proves the whole story in order.

### On an older store

The counts the presenter scripts name are those of a store made on the day it is played. The demo kit moves the
estate's dates to that day (or to `--demo-day`), so a store read days after it was made reads that many days old:
reviews fall due and documents go stale. The suite reads the store's age once per worker from the estate's anchor,
the seeded deployment of Invoice Matching 1.12.1 to Finance Prod, which finished six days before the estate day
(`storeAge()` in `lib/api.ts` and `lib/store-age.mjs`, with the kit's `src/adapters/azure/seed/estate-dates.mjs`).
`demo check` reads the same row for its "Estate day" line.

- **A store that reads as on today:** every count is checked exactly.
- **An older store:** the overdue and stale counts of S-01.1, S-01.2 and S-01.4 are checked as a lower bound, since
  they only grow on a store nobody writes to, and each exact count is recorded as not checkable, never failed
  (`demo.onEstateDay`). `summary.json` lists them per step (`notCheckable`) with a total, `run.mjs` prints "N checks
  not checkable on this store (its age)", and `demo check` warns to make the store again. The other S-01 checks that
  may move with age (the approvals waiting, old drafts and data gaps of S-01.2, the flagged list and Coming up of
  S-01.5) stay exact.
- **A store made for a later demo day** (`--demo-day` after today) is played on that day. Before it, the store reads
  as ahead of today: the wrapped counts only check that a number shows and are recorded as not checkable, and the
  suite claims nothing for the other steps.
- **The demo director's own rows** (S-20.1's draft, the director's approvals and drafts) are stamped when the director
  runs. With `--demo-day` that is the real clock, so only the seeded estate ages. S-20.1 counts its draft's age from
  the draft's own stamp, as the page does.

On a store made with `demo local up --demo-day` three days back, whose seeded estate read 3 days old and whose
director's rows were new, S-01, S-05, S-06, S-10 and S-20 passed read only at both widths, with S-01's five wrapped
counts per width listed as not checkable, and `demo check` showed the Estate day warning.

### A store made days ago

`demo local up --made-days-ago 3` (1 to 3) makes a store whose seeded estate, director's rows and server stamps all
read 3 days old: the kit moves the estate, runs the server's development clock and the director 3 days back, checks
both ages itself, saves the copy `demo local reset` puts back, and restarts the server on the real clock. Make it in a
folder and on a port of its own, so a fresh store can stay up beside it:

```
node src/demo/kit/demo.mjs local up --made-days-ago 3 --port 5085 --folder <its own folder>
node run.mjs --base http://127.0.0.1:5085/app/ --read-only --made-days-ago 3
```

Before the first step the global setup reads two ages in the reader's days: the estate's, from its anchor, and the
director's rows', from Laura Bennett's own draft "Depot first-aid kit checks" (`performedBy.stampedOn`, the stamp
S-20.1's "Last saved" line counts from). The rule is the kit's own (`directorDraftAgeOf` in `seed/estate-dates.mjs`).
Both go to `run.json` and `summary.json` as `estateDays` and `directorDays` on every run, and `run.mjs` prints "Store
age: the estate reads 3 days old, the director's draft 3 days old (expected 3 days)". `--made-days-ago <n>`
(`E2E_MADE_DAYS_AGO`, 0 to 3) names the age the run expects: the setup stops each project, before its first step,
unless both ages read it. A fresh store expects 0. S-20.1 passes at any age, so without this check "Last saved 3 days
ago" would rest on a number nobody asserts.

On the first read-only run over a store made 3 days ago, every step but one passed at both widths. The one, S-07.7,
failed on the web app's text, not on the store's age: the record number's 24 px link box puts a space before ", a
draft". With that fixed and `--made-days-ago 3` given, the run passed 215 of 215 at each width, with both ages 3 in
`summary.json`. No check had to be loosened or listed for the store's age beyond S-01's five wrapped counts per
width: the director's five-day approval requests still wait, so S-04.2 still reads "Expires in N days" (about 2
left), S-20.1 reads its draft's age from the draft's stamp ("Last saved 3 days ago"), and every other step passed as
written.

### The install's own bindings

A demo install may bind its own real groups as well as the demo's, through the `--extra-binding` file of
`demo sandbox rebuild`. Give the suite the same file:

```
node run.mjs --base <url> --read-only --extra-binding <file>
```

`--extra-binding` (or `E2E_EXTRA_BINDING`) makes the steps that count rules, teams or bindings (S-10.1, S-11.4,
S-16.1, S-21.4) add what the file adds, with a note that says how many; S-11.4 checks that every group of the demo
exists and lets the binding check name the install's own (`lib/install-own.ts`). Without the file nothing changes.

### A deployed Demo install

A Demo install signs in with Microsoft Entra ID, which the suite never does. The demo operator starts Chrome with its
DevTools port open on 127.0.0.1 and a profile of their own, signs in to the web app in one tab, and the suite drives
that tab, read only:

```
"C:\Program Files\Google\Chrome\Application\chrome.exe" --remote-debugging-port=9333 --user-data-dir=<a profile folder> https://<the install's host>/app/
read -rs PRODUCT_DEMO_TOKEN && export PRODUCT_DEMO_TOKEN    # bash; PowerShell: $env:PRODUCT_DEMO_TOKEN = Read-Host -MaskInput
E2E_MODE=demo E2E_CDP_PORT=9333 E2E_READ_ONLY=1 node run.mjs --base https://<the install's host>/app/ --read-only
unset PRODUCT_DEMO_TOKEN
```

The persona switch picks each step's persona in that tab (the same storage key the web app's "Acting as" menu uses),
and the checks behind the pages call the REST API with the operator's bearer token and the persona header. The token
comes from `PRODUCT_DEMO_TOKEN` (`E2E_TOKEN_ENV` names another variable); copy it from the Authorization header of a
request the page sends to `/api`, as for the demo director. It is never printed or stored, and in demo mode the suite records no Playwright trace (a trace's network log keeps
request headers, the bearer token among them). On an install rebuilt by `demo sandbox rebuild`, Claude Code's seeded
work is there (the kit's director runs in dev mode over the install's database): set `E2E_AI_SEEDED=1` so the steps
check it. Claude Code's calls are
skipped there: the MCP endpoint takes no development identity on a Demo install. When the run ends, the tab acts as the
operator again.

## Accessibility at each step end

The suite checks two WCAG 2.2 rules at the end of every step, after its screenshot, over the whole
document: label in name (SC 2.5.3: a control that shows words holds them as one unbroken run in its accessible name)
and target size (SC 2.5.8: a pointer target is 24 by 24 CSS px, or spaced as the criterion allows, or inline in a
sentence). The rules are the web app's own module, `ui/harness/scripts/a11y-rules.mjs`, which the web app's
`scripts/a11y.mjs` sweep runs too, so the sweep and the suite judge a page alike (`lib/a11y.ts`).

- **A hit is a failed check on its step,** one per rule ("WCAG 2.5.3 label in name", "WCAG 2.5.8 target size"), naming
  up to 10 targets with what was found, such as `button "Store": shows "Save" but is named "Store"`. The step goes
  on, as with any check.
- **`summary.json` counts them:** each step's `accessibility` (the hits per rule, the names and targets measured, and
  up to 10 targets per rule; null when the step end was not checked), and `accessibility` at the top with the step ends
  checked, the issues, and the step ends with an issue, in all and per project. `run.mjs` prints one line per project,
  such as "desktop-1280: Accessibility (label in name, target size): 0 issues at 215 step ends".
- **The collector checks itself first.** With the check on, the global setup opens a headless Chrome on a test page
  that holds one button that shows "Save" and is named "Store" and one 16 by 16 px link beside it, runs the collector
  there, and stops the run unless both hits come back. A collector that finds nothing cannot pass the suite.
- **It is on by default** (`A11Y_STEP_END_DEFAULT` in `lib/a11y-summary.mjs`), since the web app's own sweep is
  clean. `E2E_A11Y=0` turns it off for one run, and `run.mjs` then says "not checked, the step end check is off".
  `run.json` records which (`accessibility`).

This is a check of two rules, not a conformance claim. The browserless part (`npm run check`) holds the wiring and
the counting; the check itself needs Chrome and a server, so CI does not run it.

## What a run leaves

Each run writes one folder, `runs/<run>/` (git ignores `runs/`):

| Path | What it holds |
|---|---|
| `screenshots/` | One full-page screenshot per step and width, `<scenario>-<step>-<width>.png`, taken at the end of the step, also when it failed, from the top of the page |
| `summary.json` | Every step played: project, outcome, seconds, the checks that failed, the writes it skipped, the write tools the page performed (`performed`: sent for real and answered ok), the side sheets it performed (`sites`, as `tool@sheet`), the writes the server refused (`refusedWrites`), the engine's answer of each side sheet (`answers`), its notes, the checks it could not make on this store (`notCheckable`, with the reason), its screenshot and what the step end accessibility check found (`accessibility`); totals per project, the failed steps, the total not checkable, the accessibility totals (`accessibility`), how old the store read (`estateDays`, `directorDays` and `expectedDaysAgo`, as in `run.json`), the build check (`webApp`, as in `run.json`; when the run played nothing, the check of the invocation the setup stopped, so a run folder used again never shows an earlier run's check), and each invocation the global setup stopped before its first step, with its problems (`stoppedInSetup`) |
| `report/index.html` | Playwright's HTML report (`npx playwright show-report runs/<run>/report`) |
| `test-results/` | For a failed step: its trace (`npx playwright show-trace <file>`) and the error context |
| `videos/` | `demo play --record` only: one video per scenario, `<scenario>-<width>.avi` (Motion JPEG) |
| `setup-stopped.json` | Only when the global setup stopped the last invocation before its first step: its projects, its problems and the build check it made |
| `run.json` | The run's settings: the web app, the mode, read only or not, the projects, whether the step end accessibility check is on (`accessibility`), how old the store read before the first step (`estateDays` from the estate's anchor, `directorDays` from the director's own draft, `expectedDaysAgo` from `--made-days-ago`, with `estateDay`, `directorStampedOn` and `storeAgeNotes` saying why an age is missing), and the build check (`webApp`: the entry the server names, this tree's entry, whether they match, whether the dist is stale, and whether `E2E_WEB_BUILD=any` was set) |

The run's name is its start time, or `--run <name>` (`E2E_RUN_ID`).

## demo play

```
node src/demo/kit/demo.mjs play S-04 --base http://127.0.0.1:5080 [--phone] [--record] [--slow-mo 600] [--read-only]
```

The demo kit plays one scenario's spec in a visible Chrome at human pace: headed, one worker, no retries, a pause of
`--slow-mo` milliseconds between browser actions, and a caption bar at the foot of the page naming the step and the
persona. `--record` saves a video of the scenario in the run folder's `videos/`. The suite reads the kit's settings
from `DEMO_PLAY`, `DEMO_SLOW_MO_MS`, `DEMO_CAPTIONS`, `DEMO_RECORD` and `E2E_READ_ONLY` (`lib/env.ts`). A scenario
that writes needs a fresh store, as any writing run does.

## Checks without a browser

`npm run check` here, or the `e2e` check of `node tools/ci.mjs` from `src/`:

- `tools/check-suite.mjs`: every scenario of `src/demo/kit/scenarios.json` has its spec and its presenter script, and
  each spec has one test per step of the script, with the same ID and title, in the same order, and no other test. No
  spec throws for a state an earlier step or the demo director makes ("did not run on this store", "(the director
  submits it)"). `savedWords` (`lib/saved-words.mjs`) gives "today", "1 day ago", "2 days ago" and "3 days ago" for 0
  to 3 days, as the intake list writes them: no run shows the words for 2 or 3 days, since the draft S-20.1 reads is
  saved on the day the store is made. `storeAgeOf` (`lib/store-age.mjs`) reads the store's age from the estate's
  anchor for a store made today, three days back (across a month end and a year end), for a later day, and with no
  anchor or only its correction. The step end accessibility check is wired: `finish()` runs it after the screenshot,
  `lib/a11y.ts` sends the web app's rule module to the page, the global setup runs the self check when the check is
  on, and the reporter and `run.mjs` read its notes. Its counting (`lib/a11y-summary.mjs`) is checked on fake results:
  the notes a step leaves, the row and the totals per project, the lines `run.mjs` prints, the switch, and how the
  setup judges the self check. The store's ages (`readStoreAges`, `ageProblems`, `expectedAgeOf`) are checked on fake
  stores: one made today, one made 3 days ago, one whose estate moved but whose director ran today, one whose anchor
  cannot be read and one without the director's draft; a run that expects another age stops, and one that names none
  does not. The global setup, the reporter and `run.mjs` are checked to call them.
- `tools/check-actions.mjs`: every side sheet of the web app (each `<ActionSheet>` in `src/ui/harness/src`, keyed
  `<path>#<component>`, such as `pages/app360/sheets#DocumentCurrentSheet`) is declared by a step's test
  (`demo.writes('<tool>@<key>')`) and has a row in the catalog's table "Every side sheet of the web app", and each
  row's steps perform its sheet. Each sheet's `site` attribute must be its key; every tool in `WRITE_TOOLS`
  (`ui/harness/src/data/contracts.ts`) has a sheet; a tool or a site written other than as a string literal fails.
  `--list` prints each sheet with its steps.
- `tools/check-scripts.mjs`: every count a step's "Proof on screen" names (such as "Submitted. 2 approvals are asked.")
  appears in the test of the same step, so a script cannot promise a number no test checks. Dates, times, IDs,
  version numbers and links do not count. A count that falls as the store ages is written as N, with what a fresh
  store shows in brackets ending "on a fresh store"; `--list` prints each proof a miss stands in.
- `node ui/harness/scripts/check-packages.mjs --package tests/e2e`: exact versions, packages from the public registry
  with sha512 hashes, allowed licenses, and `THIRD-PARTY.md` against the lock file.

## How a spec is written

```ts
import { scenario } from '../lib/demo';

scenario('S-01', 'PMO: the portfolio at a glance', step => {
  step('S-01.1 The whole register', async ({ demo }) => {
    await demo.open('overview', 'jason');
    await demo.see('All portfolios. 48 applications in the register.');
    await demo.count('Owner gaps', 6);
  });
});
```

`step` is the suite's Playwright `test`, so the report points at the spec's own line. Its title is the step ID, a
space and the step's title from the presenter script; `tools/check-suite.mjs` holds the two together. The scenario's
hooks set the caption and the trace before each step and take its screenshot after it, also when it failed.

| Helper | What it does |
|---|---|
| `demo.as(persona)`, `demo.open(path, persona)` | Signs in as the persona from the next page load (the development persona on a local run, the demo persona on a Demo install) and opens a page of the web app |
| `demo.see(text or pattern)`, `demo.count(label, n)`, `demo.notSee(...)` | Checks what the page shows. A quoted string also matches without its punctuation, because a heading and the line under it read as one sentence in the scripts |
| `demo.click({ text, near, scope, role })`, `fill`, `choose`, `select`, `person`, `setValue` | Acts the way a person does: by the words on the control, in the open side sheet or the page |
| `demo.sheet({...})`, `demo.answer(reason)`, `demo.openCard(statement)`, `demo.proposeAndSubmit({...})` | Side sheets with "Check first", confirms and the engine's answer; an approval answered on the decision page; a proposal sent for approval the way the page offers (`proposalShows`: what the proposal's own answer says, such as "You are the decider.") |
| `demo.act(what, fn)` | A write and what it checks after. Read-only mode skips it and the summary names it |
| `demo.writes('tool@sheet', ...)` | Declares the side sheets the step performs in the web app, by the sheet's key (`data-action-site` on the page). The step fails when one was not submitted for real (not "Check first") and answered ok, unless the run is read only or the step skipped its write (`demo.skip(why)`). A plain `'tool'` declares a tool from any sheet |
| `demo.missing(what)` | A state an earlier step makes is not on the store: skipped on a demo install, a read-only run or a store without Claude Code's seeded work, and a failed check on a local writing run. Every step that stands on an earlier step's record calls it, never a thrown error, and returns |
| `demo.onEstateDay(label, n, { atLeast })` | A count that moves as the store ages: exact on a store that reads as on today; on an older one, with `atLeast`, at least `n`, and the exact count recorded as not checkable ([On an older store](#on-an-older-store)) |
| `demo.notCheckable(what, why)` | A check this store cannot answer, with the reason: listed in `summary.json`, never a failure |
| `demo.noRefusedReads(what)` | Once the page settles, no read the page made this step was refused with 403 (writes left out). Opt in, per step (S-04.10) |
| `sheet({ closes: true })` | The sheet closes itself after the write (its record leaves the page), so the step checks the page after it. Without it, a sheet that closed with no answer and no `answerShows` is a failed check |
| `demo.mcp(what, fn)`, `demo.mcpRead(what, fn)` | Claude Code's calls on the MCP endpoint (`lib/api.ts`, `mcpCall`) as a development identity; writes and refusals, or reads |
| `demo.api(what, fn)` | A check that reads the REST API as a persona |
| `demo.phone` | True on the phone project, where a card shows less than a table row |

Rules the specs follow:

- **No state passes between steps in memory.** A step finds what it needs on the server by name (`lib/api.ts`,
  `lib/story.ts`), so any step or scenario plays alone, and `demo play` can start anywhere.
- **Counts follow the run's order.** Where a count depends on an earlier scenario, the step reads the state and
  expects the matching count, as the presenter script says ("Without S-02 the board shows On the table 6").
- **A check names what it proves**, so a failure reads like the presenter script.

## Choices and reasons

Recorded on 2026-11-25, when the suite was built:

1. **One test per step, inside one describe per scenario, on one worker, in file order.** Why: the scenarios share one
   store and follow the 15-minute run's order; a failed step must not skip the steps after it, so the tests are not in
   Playwright's serial mode.
2. **One browser context per worker, kept across steps.** Why: a scenario plays like one person's session and `demo
   play --record` gives one video per scenario. A failed step restarts the worker, so the next step starts clean.
3. **Checks are soft, actions are hard.** A check that fails is recorded and the step goes on; an action that cannot
   finish stops the step with what it was doing. Why: one wrong count should not hide the rest of the step's proof.
4. **A writing run plays one project per fresh store; `run.mjs` resets between projects.** Why: the second project
   would otherwise meet the first one's answers, and its checks of the state before each write would fail. Read-only
   runs share one store.
5. **The phone project sets the width only (390 by 844), with no touch emulation.** Why: the layout follows the width;
   touch emulation changes how Playwright clicks, not what the page shows.
6. **The persona switch writes the web app's own storage key before the page loads.** Why: it is what the account
   menu's Development persona list and the "Acting as" menu store, so the page signs in exactly as a presenter's does.
7. **Controls are found by their words, then clicked by Playwright.** Why: the scripts name buttons by their words,
   and Playwright's click waits until the control can take it.
8. **story-e2e.mjs is retired.** Its fifteen steps are ported into these specs (S-01 to S-15), with its checks, and
   the specs add S-16 to S-22. The package-free `a11y.mjs` and `screenshots.mjs` in `ui/harness` stay.
9. **The `e2e` check of `tools/ci.mjs` runs without a browser.** Why: the CI checks run on Linux with no Chrome and no
   server; the suite itself runs on a machine with both.
10. **The suite paces each persona under the server's request limit.** The server counts a person's REST calls, the
    page's and the suite's alike, against `Product:Limits:ApiPerMinute` (300 a minute by default), and one page can
    send 60 calls (the portfolio review pack). Before each page load the suite keeps the persona under 200 calls in the
    last minute, and when the page or a sheet answers "Too many requests just now" it waits as the answer says and goes
    on. Why: the suite reads faster than a person, and a refused read is not what the step proves. Each wait is a note
    in `summary.json`.
11. **`--record` writes Chrome's own screencast as a Motion JPEG AVI.** Why: Playwright's video needs an ffmpeg
    binary that it downloads, and this suite downloads nothing. VLC and Windows Media Player play the file; any video
    tool converts it to another format. While a video records, the step screenshots are of the viewport, so the video
    never shows a full-page capture. The caption bar is hidden for every screenshot except while a video records (it
    blinked off at the end of every step in the video). The video starts at the first page load and ends one second
    after the last step, so it holds no blank start and no teardown frame.
12. **demo play holds the end of each step** (`--hold`, `DEMO_HOLD_MS`, 4 seconds by default), and the caption runs
    along the foot of the page, beside an open side sheet or at the top when the sheet fills a phone's width. Why: a
    step with nothing to click went by in three seconds in a video, and the caption hid a sheet's final button.
13. **A step declares the side sheets it performs, and the run holds it to them** (wave 4b; QA, fix round 1).
    An init script wraps the page's fetch: each POST to `/api/<write tool>` is reported with the sheet that was open
    (`data-action-site`), whether it was a check only (`validateOnly`), and whether the server answered it ok. A write
    counts as performed only when it was sent for real and answered ok (review). Why: "every web action demoed and
    tested" is then a fact the run checks per sheet, not per tool, and `tools/check-actions.mjs` holds the declared
    sheets to the web app's own sheets without a browser. A side sheet that closes once its record leaves the page (an
    ended mapping or use, a withdrawn draft) says `closes: true`, and the step checks what the page says next and, where
    the page cannot show it, the record through the API.
14. **Coverage is per side sheet, and an entry point that opens a sheet already played is listed, not played again**
    (QA, fix round 1, D-41). The catalog table has one row per sheet, with the other buttons that open the same
    sheet in its last column. Why: a sheet is one form, one write and one answer; playing it from every button would
    double the suite for the same proof. Two entry points are played on their own all the same: the evidence pack's
    "Add evidence", because an auditor's page writes there, and the review's and Owners page's "Submit for approval",
    because it is a sheet of its own.

Recorded in wave 5 (2026-11-27):

15. **A missing earlier record goes through `demo.missing()`, never a thrown error.** Why: the suite was proved only in
    writing mode, and a read-only run against a demo install failed 53 steps for it, most of them in S-22 and S-23,
    where each step builds on the one before. Each step now finds its record by name and says which step makes it.
16. **The suite counts with the install's own bindings when it is given the file.** Why: a demo install that binds its
    real admin groups shows 3 more rules and teams than the demo has, and S-10.1, S-16.1 and S-21.4 failed by exactly
    that. The file says what the install adds; the counts the scripts name stay the demo's own.
17. **The step screenshot scrolls to the top first.** Why: a full-page picture taken while the page was scrolled put
    the sticky top bar part way down 79 of 402 pictures. While a video records the picture is the viewport as it is.
18. **Work sent back is played on records the story already has.** S-20.6 sends Laura's submitted request back, S-23.32
    the change S-23.5 submits, and S-23.34 the import S-23.20 submits; the person who submitted each then revises it in
    the next step. Why: a rejection sends back only the submit's own decision, so the step needs a request, a change
    and a configuration draft that were submitted in the story, and the counts of the steps after them stay as they
    were: S-20.7 keeps the business owner, so S-22.11 still cancels 5 waiting approvals.
19. **The leave that moves approvals plays after every step that needs Greg Wilson's answer (S-23.37; only S-23.38, S-24
    and S-25 follow), and it plays the confirmation.** Jason
    Brooks, a co-owner, reports Greg Wilson's leave for today, which moves nothing, and the platform admin confirms
    it. Why: from then on Greg can no longer answer, and earlier steps need his answers; and a leave counts only once the
    person or a platform admin records or confirms it, so the step shows both halves with one sheet.
20. **The change tool of the linked portfolio is the demo kit's `demo local itsm-report` (S-05.8).** It posts through
    the record endpoint as the change tool's workload identity, so the route, the token check and the Workload Grant
    are the real ones. Why: a local run has no change tool; on a demo install the step is skipped until the app role
    exists on its app registration.
21. **No proof depends on the day the store was made or on the hour of the run** (fix round 3 of wave 5). The demo kit
    moves the estate's dates to the day the store is made, so the counts the scripts name hold on any day, and a step
    that needs a moment of the estate reads it from the store (S-22.5 and S-22.25 read the window of "Rotate the
    reminder flow connection"). The suite's API calls send the run's own calendar day (`X-Product-Local-Day`), and
    `day(n)` counts from it, as the web app does. A run that crosses midnight accepts what the new day shows: S-20.1
    reads its draft's age from the draft's own stamp and accepts one day more, and S-14.3 runs the new day's daily
    check through the API first, so the page still shows a rerun that changes nothing. Why: S-01.5 failed on stores
    made after the estate's deployment left the 30-day range, and S-20.1 failed on a run that passed midnight.

Recorded in wave 6 (2026-11-30):

22. **The suite stops before it plays a web app of another build, or a build older than its source.** Why: a demo
    install served a web app built days before the server beside it, and the steps that failed on it read like product
    faults; `summary.json` alone could not tell them apart. The entries alone match when the server and the suite read
    the same old dist, so the setup also asks the kit's `webAppIsStale()`: one rule in the kit and the suite.
    `E2E_WEB_BUILD=any` is the way out when another build is played on purpose, or if Vite ever names the same source
    by another hash on another platform.
23. **The store's age comes from the estate's anchor, one seeded deployment record.** Why: the kit moves it with the
    estate, whatever day the store is made for, no step writes it, and the kit's "Estate day" check reads the same row
    by the same rule (`isEstateAnchor` and `estateDayFromAnchor` in the kit's `seed/estate-dates.mjs`). The kit never
    imports the suite.
24. **On an older store an overdue or stale count is a lower bound, and its exact number is not checkable, never a
    failure.** Why: those counts only grow on a store nobody writes to, so the tile is still checked, and an older
    store still demos; only the numbers in the script differ. S-01.2 and S-01.4 are wrapped too: Inspection
    Scheduler's owner check falls due two days after the estate day, so Field operations' overdue count moves on a
    store 3 days old.
25. **S-20.1 counts its draft's age from the draft's own stamp, not from the store's age.** Why: the demo director
    saves the draft when it runs, with the real clock, so the director's day, not the estate's, decides that line.
26. **S-10.7 waits 35 seconds for the rules check, and stops when the page gave up.** Why: the web app itself stops
    waiting at 30 seconds and says it did not answer; a longer wait cannot help, and a page that gave up is one failed
    check, not a list of missing lines.
27. **The check that a page makes no read the role is refused is opt in, on one step (S-04.10, Application 360 as
    the application owner).** Why: some steps show a refusal on purpose, so a check on every step would fail them; a
    wider sweep can follow once a run shows which pages it catches.
28. **Checks that hold at any store age read the history through the API.** S-13.1 reads `get_measures`: Decisions on
    time and AI work accepted hold values in earlier windows, and each baseline is older than the newest value. S-10.1
    reads version 1 by its number (`list_configuration_changes`): it is published on the install day, 175 days before
    the day the store reads as on, and before the oldest approval stamped with a version in the packs that hold the
    seeded approvals. Why: the estate's history moves with the store, so these properties hold on an older store and
    after S-10.4 has put version 2 in force, where the numbers on the page do not.

Recorded in wave 7 (2026-12-02):

29. **Two WCAG 2.2 rules run at the end of every step, from the web app's own rule module, and the collector checks
    itself before the first step.** Why: the web app's sweep opens each page once, and the steps reach states no sweep
    does (an open sheet, an answer, a persona's own rows); one module means the two never judge a page apart. A
    collector that broke would return nothing and pass every step, so the setup proves it finds a known hit of each
    rule first. The check was built off and turned on once the sweep's hits were fixed, so no other run failed on
    them.
30. **S-13.4 sends a day of its own choosing, and none at all, to prove where the measure windows end.** `apiCall`
    and `apiData` take `{ localDay }`: left out, the call sends the run's calendar day as before; a day sends that day;
    null sends no `X-Product-Local-Day`. The step reads the page line and the six window labels, then asks
    `get_measures` with the day before the UTC day (the reader's day of a US evening, worked out from the UTC date,
    never from `day(-1)`) and with no day, and asks it once more when the UTC day changed during the call. On a local
    run it also asks over MCP, where the day is never read. Why: the page line holds at any hour in any zone, so only
    a chosen day proves the evening case on any machine at any time, and a day that turns during the call must not
    fail the step.
31. **The global setup reads the store's two ages on every run, and stops a run that expects another age.** The
    estate's age comes from its anchor and the director's rows' age from Laura Bennett's own draft, by the kit's own rule,
    and both go to `run.json` and `summary.json`. `--made-days-ago <n>` names the age a run expects, 0 for a fresh
    store. Why: S-20.1 passes at any age, so "Last saved 3 days ago" would otherwise rest on a number nobody asserts,
    and a run named for a store made 3 days ago must not pass on a fresh one. Without the option the ages are only
    recorded, so a store made with `--demo-day`, or a Demo install's store, still plays.
32. **S-22.15 checks the owner comparison through the API and on Application 360.** After the run, Inspection
    Scheduler's `microsoftOwnerDiffers` is true and Desk Booking's false, each `ownerCheckedOn` at or after the step's
    start moment (to the whole second below it), and each owners panel dates the comparison by the local day of that
    moment, with the difference line on Inspection Scheduler's only. Why: `ownerCheckedOn` is a UTC moment, so a check
    by day fails in a US evening, and the server's clock may trail the suite's by milliseconds; the page line is what
    the presenter shows.
33. **S-24 reads the Reporting page's numbers from get_reporting, and S-25 ends on an accepted fix.** S-24 only reads:
    each tile, the owner coverage sentence, the approval flow and the AI work sentence are built from get_reporting
    as Jason reads it, and found on the page; the drill opens the tier and stage cell with the most applications and
    finds the names get_reporting lists behind it. S-25.4 to S-25.6 name Sarah Mitchell successor to Greg Wilson on
    Field Knowledge MCP Server, have Jason (the deputy) and Sarah accept it, and read the board again: the Owners
    leaving count of Shared platforms is one lower than S-25.4 read, and the go-live approval Jason covered waits on
    Sarah. Why: both pages count the store as it stands after S-23, so a fixed number would fail whenever an earlier
    step changes; and the successor steps need S-23.37's confirmed leave, so they call `demo.missing()` without it.
34. **S-02.9 and S-02.10 play the light path with AI on a request of their own.** Claude Code drafts "Depot parking
    permits" naming Sarah Mitchell, answers its tier questions as a draft (Tier 1) and reads what Tier 1 needs; Emily
    accepts and submits it, and Sarah answers it on the decision page. Why: the crew overtime tracker is Tier 2 and
    asks the platform admin, so the light path needs its own request; it registers one more application (tier 1, no
    portfolio, no AI), which no count of a later step reads.
