# The demo kit

One command line, `demo`, for the fictional demo of the product: start a local demo with fresh data, refresh a demo
before a meeting so no approval has expired, check every scenario before going on stage, play a scenario in a visible
browser, and a command that is designed to rebuild a demo install on Azure (only its dry run is tested). Every person, group, application, host and ID in the demo is fictional
(`../../adapters/azure/seed`).

It needs Node.js 22 or later and no packages (22.13 or later for the two rehearsal aids, which use the built-in
`node:sqlite`). `demo play` starts the end-to-end suite in `src/tests/e2e`, which has its own package. The server part
needs the .NET 10 SDK where the server runs.

```
node src/demo/kit/demo.mjs <command> [options]     # anywhere
src\demo\kit\demo.cmd <command> [options]          # Windows
sh src/demo/kit/demo <command> [options]           # Linux, macOS, WSL
```

Run `demo help` for the options. Exit codes: 0 done or ready, 1 a step failed or a scenario is not ready, 2 bad usage.

The product documentation puts the kit in context: a local run and a demo install on Azure in
[`install.md`](../../docs/install.md), the demo routines in [`admin.md`](../../docs/admin.md#the-demo-install), and
the checks in [`testing.md`](../../docs/testing.md). Each role's guide in [`../../docs/guide`](../../docs/README.md#the-guide-per-role)
has an "In the demo" section with the scenarios its persona plays.

| Command | What it does |
|---|---|
| `demo local up` | Builds the Release server and the web app if they are missing or stale, creates a fresh SQLite store, seeds the demo estate, starts the server on loopback, runs the demo director, and prints the URL and the personas |
| `demo local reset` | Puts back the store `local up` saved right after the director (`<folder>/data/demo.after-director.db`) and restarts the server on it: a fresh demo in seconds. A store made days ago is put back as made |
| `demo local down` | Stops the server `local up` started, by the PID it recorded |
| `demo local status` | Says whether that server runs and is ready |
| `demo local age-request --decision <number>` | Rehearsal and test aid, local run only: one pending request of that decision now expires within 48 hours, so "Ask again" shows for it |
| `demo local fail-card --decision <number> [--settled]` | Rehearsal and test aid, local run only: the approval card of one pending request of that decision fails, so the Admin page offers "Send again"; with `--settled`, the closed card of a request already answered, canceled or expired fails, so the Admin page offers "Close the card" |
| `demo local itsm-report --change <number> --state <state>` | Rehearsal and test aid, local run only: the fictional change tool of the linked portfolio reports a change in linked mode as authorized, not authorized or canceled, through the record endpoint, so the change record reads "Authorized: reported by the change tool" |
| `demo refresh --base <url>` | Asks again every story approval request that expired or expires within 48 hours, then reruns the director. Prints what it renewed. On a demo install the demo keeper asks them again by itself once a day (wave 10) |
| `demo check --base <url>` | Go or no-go: health, config, personas, pending counts, the story's requests, the day the store reads as on, and every scenario's preconditions. Exit 1 if any scenario is not ready |
| `demo play <id> --base <url>` | Plays one scenario, a run (`run-5`, `run-15`, `cto-30`) or a role track (`scenarios.json` "runs") in a visible browser through the Playwright suite |
| `demo sandbox rebuild` | Designed to rebuild a demo install on Azure step by step, reading every value from the azd environment. `--dry-run` prints the commands and runs nothing. The kit's tests run the dry run, and a run of some steps with a fake runner and a fake server: what it shows, its step logs and the deploy step's web app check |

## demo local up

```
node src/demo/kit/demo.mjs local up --port 5080
```

What it does, in order:

1. **Builds what is missing or stale.** The Release build of `Product.Azure.Server` is rebuilt when any source of the
   engine, the MCP core and its contracts, the presets or the Azure hosts and stores is newer than the built
   assembly. The web app (`src/ui/harness`, `npm run build:app`) is rebuilt when its sources are newer than
   `dist/app/index.html`; `npm ci --ignore-scripts` runs first when its packages are not installed. `--rebuild`
   builds both anyway; `--no-build` and `--no-web-build` use what is built.
2. **A fresh store.** It deletes `<folder>/data/demo.db` and seeds it with the Balanced preset, the demo binding
   (`seed/demo-binding.patch.json`) and the demo estate (`seed/demo-estate.json`). `--keep-store` keeps the store
   as it is. The estate is told from one day, 2026-11-28 (`seed/estate-dates.mjs`), and the product reads with the
   real clock, so the kit seeds a copy of both files in `<folder>/seed/` whose dates are moved by whole days: on the
   demo day the estate reads as on that day, with the same deployments flagged in the last 30 days, the same change
   windows coming up and the same reviews overdue, whatever day the store is made. The demo day is today (the
   calendar day of the machine that makes the store) or `--demo-day <YYYY-MM-DD>` for a store made before the demo.
   `--fixed-dates` seeds the files as written, and the story then ages as real days pass. Only a whole date or date
   and time moves; names and running text keep their words. The estate's six months of fictional history
   (`seed/demo-history.json`, wave 8: one state snapshot a day from the day after the install to the day before the
   demo day, and backdated decisions with their approval answers, AI drafts, deployments and reviews, at least 36 days
   old, plus answered approvals and done reviews 10 to 26 days old that carry the trend into the newest window, on
   applications no scenario reads) goes into the same rows file after the estate's rows, with the same move, so the Reporting page's earlier
   windows have values. `--no-history` seeds the estate alone.
3. **The server.** It starts the server on `http://127.0.0.1:<port>` in the Development environment, with the
   development identity, the demo flag (`--Product:WebApp:Demo=true`: the demo's own reads; the web
   app shows no data label, D-51) and the directory mode Demo (`--Product:Directory:Mode=Demo`: role holders, the binding check and team
   members come from the fictional personas; the gap check reads the demo's fictional inventory, in pages of 25 as on every install, and the owner check the
   demo's fictional directory). The server runs detached, so it outlives the command. Its PID, port and
   store are in `<folder>/state.json`, its log in `<folder>/server.log`.
4. **The director.** It runs `seed/demo-director.mjs` against the server, so every persona has live work (log in
   `<folder>/director.log`). `--no-director` starts with the estate only. When the director finishes, the kit stops
   the server, copies the store to `<folder>/data/demo.after-director.db` for `demo local reset`, and starts it again.
   A fresh store removes the copy an earlier run saved, so after `--no-director` there is nothing for `demo local reset`
   to put back until a director run finishes.
5. **The summary.** The web app's URL, the MCP endpoint with the Claude Code command to add it, and the personas. The
   development sign-in page offers each persona by its name and role, such as "Laura Bennett, requester"; the kit and the
   director call the API as `demo-<name>`.

Options: `--port <n>` (default 5080), `--folder <dir>` (the work folder), `--timeout <s>` (the director's wait for
one answer, default 180), `--ready-timeout <s>` (default 180), `--rebuild`, `--no-build`, `--no-web-build`,
`--no-director`, `--keep-store`, `--demo-day <date>`, `--fixed-dates`, `--no-history`, `--made-days-ago <n>`.

### A store made days ago

```
MSYS_NO_PATHCONV=1 node src/demo/kit/demo.mjs local up --made-days-ago 3 --port 5084 --folder /root/eag-aged
node src/demo/kit/demo.mjs check --base http://127.0.0.1:5084
```

`--made-days-ago <n>` (1 to 3) makes a store whose seeded estate, director rows and engine stamps all read n days
old, as if it was made n days ago and kept. With `--demo-day` alone only the estate reads older: the director's rows
and the server's stamps come from the real clock, so they read as made today. Waiting days is not a test, so the kit
moves the clock instead:

1. The estate moves to the day n days before today, as `--demo-day <that day>` moves it, and the seed takes that day
   as its validation day (`--validated-on`).
2. The server starts with its development clock n days back (`--Product:DevClock:DaysBack=<n>`): the engine's clock
   is the system clock less n whole days. The server refuses the setting unless the environment is Development, the
   development sign-in is on and the store is SQLite, so it never reaches an install.
3. The director runs with `--days-back <n>`: its own dates and its local day header go back the same days.
4. The kit checks the age itself: the estate's anchor and the director's own draft ("Depot first-aid kit checks", the
   draft S-20.1 reads) must both read n days old in this machine's days, or the command fails.
5. The server stops, the kit saves the after-director copy, and the server starts again on the real clock. The store
   keeps reading n days old, and `demo check` shows the Estate day warning ("n days before today").

The top is 3: at 4 days the director's five-day approval requests have under a day left, and S-04.2 would read
"Expires in N hours", a state no other run shows. It takes no `--demo-day`, `--fixed-dates`, `--keep-store` or
`--no-director`, and `demo sandbox rebuild` refuses it: a demo install's server keeps the real clock. Use its own
`--folder` and `--port`, so a fresh store and an aged one can run side by side (`local up` wipes its folder's store).

The kit stops the server on the shifted clock on every exit path it controls: a failed start, a director failure, a
failed age check, an error, and Ctrl+C or a stop signal (SIGINT, SIGTERM, SIGHUP), which also stop the director.
`state.json` records `madeDaysAgo`, `madeOn` and `makeComplete` through every restart and `local reset`;
`makeComplete` turns true only once the copy is saved. `local reset` puts back the aged copy and refuses a make that
did not finish (a partly directed store with no copy). `demo refresh` refuses both, on the same port: it would ask
again and rerun the director on the real clock and un-age the store. Run the make again instead.

### From Windows: it drives WSL

On Windows the kit drives WSL, because Smart App Control can stop freshly built .NET assemblies from running there.
It builds the web app on Windows, where its packages are installed, copies `src/` into `<folder>/src` inside WSL with
rsync (build output, packages, local stores and azd state left out; the built web app kept), and runs this same kit
natively there with the same options. The server listens on loopback inside WSL, and the browser on Windows reaches
it at the same `http://127.0.0.1:<port>` address.

- `--folder` names a folder on WSL's own disk, default `/root/eag-demo-local`. Not under `/mnt`.
- `--wsl-distro <name>` (default `Ubuntu`) and `--wsl-user <name>` (default `root`). WSL needs the .NET 10 SDK,
  Node.js 22 or later and rsync.
- `--native` runs on Windows itself, where Smart App Control does not block the build.
- In Git Bash, put `MSYS_NO_PATHCONV=1` in front of a command that passes a Linux path, or Git Bash changes
  `/root/x` into a Windows path before the kit sees it. PowerShell and cmd leave it alone.

```
MSYS_NO_PATHCONV=1 node src/demo/kit/demo.mjs local up --port 5086 --folder /root/eag-kit
node src/demo/kit/demo.mjs check --base http://127.0.0.1:5086
MSYS_NO_PATHCONV=1 node src/demo/kit/demo.mjs local down --folder /root/eag-kit
```

## demo local down and status

`local down` reads `<folder>/state.json`, checks that the PID is still the demo server on that port (its command line
names the server and the URL), stops it, and says whether the port is free. It never stops a process by name. A
folder with no running server is not an error. `local status` exits 0 when the server runs and is ready.

## demo local age-request and fail-card: rehearsal and test aids

```
node src/demo/kit/demo.mjs local age-request --decision DEC-0206 [--hours 40] [--role <key>] [--json]
node src/demo/kit/demo.mjs local fail-card --decision DEC-0206 [--role <key>] [--json]
```

On a fresh local store every story request is days from its expiry and no approval card has failed, so the web app
rightly hides two of its actions: "Ask again" (a request that expired or has fewer than 48 hours left) and "Send
again" (a failed card in the Admin page's approval outbox). These two commands set up each case on a local run, so a
presenter can rehearse the action and the end-to-end suite can perform it for real:

- `local age-request` moves one pending request of the decision into its last 48 hours: its Expires On becomes now
  plus `--hours` (default 40, from 1 to 47). Its proposer and a platform admin then see "Ask again" on the decision
  page, the proposer also under Waiting on others in My work, and the engine asks it again. A request with no expiry never shows
  "Ask again", so the command refuses a decision whose requests have none.
- `local fail-card` marks the approval outbox row of one pending request of the decision failed, after the runner's
  default 3 attempts. A platform admin then sees "Send again" for it under "Requests that need a look" on the Admin
  page. With `--settled` it takes a request of the decision that is already answered, canceled or expired, and fails
  its closed card: the Admin page then offers "Close the card" for it. Live, the engine closes a card in the same commit as the
  answer, so only this aid reaches that state (the end-to-end test of S-23.28 uses both).
- The decision is named by its number (`DEC-0206`, or `206`) and must be proposed. When it has several pending
  requests, the command takes the oldest; `--role <key>` takes the one that asks that role or owner role. `--json`
  prints the result as JSON, for a test.

Both edit the SQLite store of `--folder` directly, past the engine, while the server runs or not. The audit trail does
not show the edit, and the changed row's Modified On is later than its Engine Checked On, as for any write outside the
engine. `demo local reset` undoes it. They refuse anything but a local run: the folder's `state.json` must name the
store `local up` created, `--base` (default: the folder's server) must be a loopback http URL of that server, `--mode
demo` is refused, and a server that answers must offer the development sign-in, not a demo install's persona switch.
They never reach Azure SQL, and they are not for a real install. From Windows they run in WSL with this checkout's
kit. They need Node.js 22.13 or later (the built-in `node:sqlite` module).

## demo local itsm-report: the change tool of the linked portfolio

```
node src/demo/kit/demo.mjs local itsm-report --change CHG0031742 --state authorized [--evidence-url <url>] [--note <text>] [--json]
```

The demo binding puts the portfolio Customer services in linked change mode: it keeps its own change tool, so a change
there records the change tool's number and link, and the product asks nobody to authorize it. The change tool's step
reports the authorization through the record endpoint (`POST /api/change-authorizations`). A local run has no change
tool, so `local itsm-report` stands in for it (S-05.8):

- It finds the change by its number (`CHG-0234`, or `234`) or by the change tool's number (`CHG0031742`), reading
  the store only. The change must be in linked mode and past its draft.
- It posts one report as the change tool's workload: the development identity `change-tool`, an app-only caller with
  the `ChangeAuthorization.Record` app role, which the demo binding grants the authorization reporter role (Workload
  Grant `change-tool`). The state is `authorized`, `not-authorized` or `cancelled`; the link is the change's own
  link to the change tool unless `--evidence-url` names another; the report holds when it was sent.
- The engine checks the report and writes the fact, as for a real change tool: the change record then reads
  "Authorized: reported by the change tool", and the fact is stamped as the change tool's workload. Each run reports a
  new fact with its own idempotency key; `--key` sends a given one, to show that a retry returns the first fact.
- It refuses what age-request and fail-card refuse, and a folder whose server does not answer. On a demo install the
  kit does not play the change tool: the operator runs the change tool sample (`samples/itsm-steps`) with the token of
  an app registration that stands in for the change tool, holds the `ChangeAuthorization.Record` app role and has a
  Workload Grant for `authorization-reporter`. Without such a stand-in, S-05.8 is skipped there.

## demo refresh

```
node src/demo/kit/demo.mjs refresh --base http://127.0.0.1:5080
read -rs PRODUCT_DEMO_TOKEN && export PRODUCT_DEMO_TOKEN     # bash; PowerShell: $env:PRODUCT_DEMO_TOKEN = Read-Host -MaskInput
node src/demo/kit/demo.mjs refresh --base https://<the install's host>
unset PRODUCT_DEMO_TOKEN
```

On a demo install the token is the operator's bearer token for the web app, copied from the Authorization header of a
request the page sends to `/api`. Reading it without echo keeps it out of the shell history.

The engine expires an approval request when its rule's time runs out (five days for a change authorization, ten for
a risk acceptance or a data use). A demo held days after the director ran meets expired cards. Refresh is the answer,
not longer expiries:

1. `get_demo_freshness` lists the story's requests that expired, or expire within 48 hours (`--within-hours`, up to
   48: "Ask again" takes a request in its last 48 hours only).
2. `renew_approval_request` ("Ask again", tool 100) asks each one again, as the platform admin persona `mike`
   (`--as <persona>`; the proposer of a decision may also ask again). The engine closes the old request and opens a
   new one with the expiry its rule gives. A request asked again already is left as it is.
3. The director runs again (`--no-director` skips it). It checks before it creates, so it adds only what is missing.
4. `get_demo_freshness` again. The kit prints each request it renewed, with who is asked and until when, and the
   state after.

On a demo install the host does steps 1 and 2 itself (wave 10, the demo keeper): once a day the Functions timer
`due-state-refresh` asks again each story request that expired or expires within 48 hours, as the platform admin
persona, stamped "Web app, demo keeper", and logs what it renewed. It runs in the daily check's hour
(`PRODUCT_DUE_STATE_REFRESH_HOUR_UTC`), or in hour 0 UTC when none is set; until 2026-12-11 it ran every hour, which kept
the database awake. It never runs the director. So `demo refresh` on a demo install is for what the keeper does not do:
the director's rerun, the dry run, and a store the keeper has not reached yet (a rebuild before the keeper's hour). On a local run nothing asks again by itself, and `demo refresh` stays the way.
On a demo install with a demo presenter (guide S5, "On a demo install"), the requests refresh asks again get no card,
but anything the director makes again through the persona switch counts as asked live and gets one: add
`--no-director` there.

Refresh moves no dates. The estate keeps the dates of the day its store was made for, so a store made days before
the demo reads that many days older; make it again with `--demo-day` (`demo local up` or `demo sandbox rebuild`) when
the dates must read as on the demo day. The fictional install is 175 days before the estate day, so the 180-day
configuration review falls 5 days after it: on a store that reads more than 5 days old, refresh ends with a warning
that the review is late (the Admin page names it and the configuration-not-kept signal fires), because asking again
cannot move it. The exit code stays the requests' own.

On a local run, refresh first reads the work folder's `state.json` (`--folder`, as `local up` took it, or the kit's
default folder). When it names the same port and a store made with `--made-days-ago`, or a make that did not finish,
refresh stops before it writes anything: its renewals and the director would write rows on the real clock beside rows
made days ago. `--dry-run` still runs, since it writes nothing.

`--dry-run` sends each "Ask again" with `validateOnly` and skips the director: nothing is written. `--json` prints the
result as JSON. Exit 1 when a request could not be asked again, the director failed, or the demo is still not fresh.

## demo check

```
node src/demo/kit/demo.mjs check --base http://127.0.0.1:5080 [--scenario S-04 | --track data-governance]
                             [--extra-binding <file>] [--json]
```

`--track` takes a run or a track of `scenarios.json` (`runs`), such as `run-15` or `pmo`, and checks only the
scenarios it plays, including the scenarios of its `before` steps (the steps played off-screen first): `--track pmo`
checks S-03 for its S-03.3 as well as S-01, S-04, S-09, S-13, S-16 and S-17.

It writes nothing. It prints a table of the global checks, each persona's pending work, and one row per scenario:

- **Health:** `/health/live` and `/health/ready` answer 200.
- **Config:** `/app/config.json` says `demo: true`. On a demo install every persona of the persona file is offered by
  the persona switch; on a local run the development sign-in lists them.
- **Persona count and sign-in:** each persona of `seed/demo-personas.json` signs in as itself (`GET /api/me`) on a
  configuration version in force.
- **Story requests:** none has expired (`get_demo_freshness`). One that expires within 48 hours makes the check name
  `demo refresh`.
- **Estate day:** the day the store reads as on. The seeded estate moves with the day the store is made, so the kit
  reads it from the estate's anchor, Invoice Matching 1.12.1 to Finance Prod (`get_deployments` as `greg`), which
  finished six days before that day (`seed/estate-dates.mjs`). It is never a failure. It is ok on a store that reads as
  on today. It is a warning on a store made days before: S-01's overdue and stale counts are then higher than the
  script's, so it names the rebuild, `demo local up` or `demo sandbox rebuild` with `--demo-day` when the store is made
  before the demo day. On a store that reads more than 5 days old it also says the 180-day configuration review is
  late (the install is 175 days before the estate day, wave 8), which the Admin page, Measures and the health board
  show. It is also a warning on a store made for a later demo day (its counts match the script on that day) and when
  the anchor cannot be read.
- **Pending work by persona:** approvals asked of them (their own proposals counted), waiting on others, drafts (by
  AI), reviews, documents, owner gaps, claims and the length of My work.
- **Scenarios:** each scenario of `scenarios.json` with its preconditions met or not, and what is missing.

`--extra-binding <file>` names the install's own bindings: the same file `demo sandbox rebuild` took, such as the
install's real admin groups. Their groups are not the demo's, so the demo directory does not know them. The check
prints one line about them (how many bindings, groups and configuration rows the file adds, and the roles of its own
groups, never a group's ID or name), and a precondition that names `installOwnGroup` leaves the items of those groups
out of its count and names them by their role. S-11's binding check is one: with the file, it stays GO on an install
that binds its own groups too.

Exit 1 when a global check fails or any scenario checked is not ready. On a demo install the preconditions marked
`"needs": "ai-client"` (Claude Code's seeded work) are checked only when the operator's Claude Code token is set
(`PRODUCT_DEMO_MCP_TOKEN`, or the variable `--ai-token-env` names), because the director does that work only then.

### scenarios.json

The catalog of scenarios the kit checks, validated by `scenarios.schema.json`, with the same IDs as the presenter
scripts of `src/docs/demo` (catalog: `src/docs/demo/scenarios.md`). S-01 to S-16 are the 15-minute guided story
(`story` is the time slot in that run); S-17 to S-22 are the deep dive (`story` null). Each entry names its presenter
script (`script`), the story section it belongs to (`section`) and its end-to-end spec in `src/tests/e2e` (`spec`,
`specs/<ID>-<slug>.spec.ts`).

A precondition is one read the kit makes as a persona, through `POST /api/{tool}`, with a read-only tool only (the
kit's tests check each tool's contract):

```json
{ "label": "Kevin is asked about Visit Report Agent's use", "as": "kevin", "tool": "list_approvals", "input": { "view": "mine" },
  "where": { "decision.statement": { "contains": "Visit Report Agent" } }, "count": { "min": 1 } }
```

- **A list** (`list`, default `data.items`, read to its last page unless `page` is false): the items that meet
  `where` are counted against `count` (`min`, `max`, `equals`; default at least 1).
- **One value** (`value`, a dot path such as `data.ownerGaps`): it meets `expect`, or, for an object such as
  `data.counts`, `where`.
- **A pending count** (`pending` and `field`): one persona's count from the pending table.
- **Matchers:** a plain value is equality (text ignores case); or `contains`, `in`, `min`, `max`, `exists`, `some` and
  `none` (an array with an element that meets, or none that meets, a nested `where`), and `length`.
- **Lookups:** an input value `{"$lookup": {"tool", "input", "list", "where", "pick"}}` is the field `pick` of the
  first item of that read that meets `where`, such as a portfolio's ID by its name.
- **Days:** an input value `{"$day": n}` is the day `n` days from today (UTC) as `YYYY-MM-DD`, such as the `from` and
  `to` of a read of the next 14 days, anywhere in the input, a `$lookup`'s own input included. The kit moves the
  estate's dates to the day the store is made, and the director's work counts from the day it ran, so a precondition
  on what a page shows in the coming or the last days ages with the store, as the page does. No precondition names a
  calendar date.
- **The install's own groups:** `installOwnGroup` is the dot path of a group's object ID in each item of a list, such
  as `group.objectId`. With `--extra-binding`, an item whose group the file binds and the demo binding does not is
  left out of the count and named by its role.

## demo play

```
node src/demo/kit/demo.mjs play S-04 --base http://127.0.0.1:5080 [--record] [--phone] [--slow-mo 600] [--read-only]
                            [--extra-binding <file>]
```

It plays one scenario in a visible browser at human pace, with a caption bar naming the step and the persona, using
the same steps as the scenario's end-to-end test. The browser part is the Playwright suite in `src/tests/e2e`
([its README](../../tests/e2e/README.md)): the kit finds the scenario's spec in `scenarios.json` and starts the suite
headed, with one worker and no retries, on the project `desktop-1280` (`--phone`: `phone-390`). Install the suite
once with `PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1 npm ci --ignore-scripts` in `src/tests/e2e`; until then the command says
so and exits 2. A scenario that writes needs a fresh store, as any writing run of the suite does.

The settings the suite reads in play mode (`lib/play.mjs`, `playPlan`): `E2E_BASE_URL`, `DEMO_PLAY=1`,
`DEMO_SLOW_MO_MS`, `DEMO_CAPTIONS=1`, `DEMO_RECORD=1` for `--record` (one video of the scenario in the run
folder's `videos/`), `E2E_READ_ONLY=1` for `--read-only`, and `E2E_EXTRA_BINDING` for `--extra-binding` (the steps
that count bindings, rules or teams count without the install's own). The suite uses the installed Chrome, with no
browser download.

## demo sandbox rebuild

```
node src/demo/kit/demo.mjs sandbox rebuild --dry-run
node src/demo/kit/demo.mjs sandbox rebuild --yes [--steps seed,director,check] [--extra-binding <file>] [--extra-rows <file>] [--demo-day <date>]
```

The rebuild of a demo install on Azure, from `src/adapters/azure` (the azd project), in seven steps:

| Step | What it runs |
|---|---|
| `files` | Writes the role binding patch and the rows the seed writes into `--folder` (default `src/adapters/azure/.azure/demo-kit`, which git ignores): the demo's own files, plus `--extra-binding` (a file with `bindingOperations`, such as the install's own admin groups) and `--extra-rows` (a file with `rows`, which may not reuse a demo row's ID). The demo's own files get the estate's dates moved to the demo day, as `local up` does (`--demo-day <date>`, default today; `--fixed-dates` keeps them as written); the extras keep theirs. The estate's six months of history (`seed/demo-history.json`) follows the demo rows with the same move, unless `--no-history`. It says how many bindings are the install's own |
| `reset` | `az sql db delete`: the database, so the provision creates it empty |
| `provision` | `azd env set PRODUCT_DEMO_PERSONAS true`; `azd env set PRODUCT_DUE_STATE_REFRESH_HOUR_UTC 6` (the daily check, and so the day's State Snapshot for the Reporting page, at 06:00 UTC); `azd provision --no-prompt --no-state` (after a reset the templates are unchanged, and a plain provision would skip the deployment that creates the database). `--client-ip <address>` sets `SQL_CLIENT_IP_ADDRESS` first |
| `deploy` | Builds the web app with the project's hook script (`sh ./infra/hooks/build-web-app.sh` on Linux and macOS, `pwsh -NoProfile -File ./infra/hooks/build-web-app.ps1` on Windows), because azd runs the project's prepackage hook around `azd package`, the command it is named for, and a bare `azd deploy` did not run it in wave 5; then `azd deploy --no-prompt`, which runs the template's post-deploy hook: the migrations once more, so a deploy over an existing database migrates it and fills the promoted columns of rows an older build wrote during the deploy. On Linux and macOS both run with umask 022, because the Functions package keeps file modes. Then `/health/ready`, `/app/config.json` (demo true, every persona offered) and `/app/`, whose entry script must be the one in this tree's `ui/harness/dist/app/index.html`; it asks again every 20 seconds for up to 5 minutes, because Flex Consumption may serve an old instance for minutes, and then fails with "The install serves another build of the web app" |
| `seed` | Builds the Release server and seeds the demo estate in the Demo environment over the install's database, signed in as the person signed in to the Azure CLI |
| `director` | Starts a local server on loopback (`--local-port`, default 5099) over the install's database, in Development with the development identity, the demo flag and the directory mode Demo, and this tree's web app as its web root (`--Product:WebApp:RootPath=../../ui/harness/dist/app`, which the server reads from `src/adapters/azure`, the folder it starts in), and runs the director through it in dev mode (`--timeout`, default 240). The development personas carry the same fictional object IDs and groups as the demo personas, and no person's token is handled. Claude Code's seeded work is done too, as `emily` over the local MCP endpoint. The rows say "Web app" ("Claude Code" for Claude Code's); only a live persona switch on the install stamps "Web app, demo operator" |
| `check` | The install's health, config.json and web app (`/app/`, as the deploy step reads them), then `demo check` through the same local server, which stops after the last step that uses it. With `--extra-binding`, the check gets the same file (printed as `<extra-binding-file>`), so it names the install's own groups and leaves them out of its counts |

Every value comes from the azd environment (`azd env get-values`: `AZURE_RESOURCE_GROUP`, `AZURE_SQL_SERVER_NAME`,
`AZURE_SQL_SERVER_FQDN`, `AZURE_SQL_DATABASE_NAME`, `PRODUCT_PUBLIC_BASE_URL`, `PRODUCT_DEMO`), or from `--env-file`.
Every command is printed before it runs, with `$NAME` in place of each value, so no value of the install reaches the
screen; `--client-ip` prints as `<this machine>`. A local path is printed relative to `src/adapters/azure`, where every
command runs, such as `.azure/demo-kit/sandbox-world.json`, with an azd environment's own folder under `.azure/` as
`<env>`; a file outside the source tree is printed as `<folder>/<file>` or as "the `--extra-binding` file", so no
checkout path, drive letter or home folder shows either.

The output of az, azd, dotnet and the web app build goes to `<folder>/<step>.log` as it is: the one full record of a
run, which stays on the machine that ran it (the default folder, under `.azure/`, is git-ignored). Of it the kit shows
the last 8 lines that are left after these rules, then one line, such as "azd: done; the full output is in
`.azure/demo-kit/provision.log`":

- azd's lines that name the install are left out: its `SUCCESS:` lines (each is followed by the resource group and a
  portal link), any line about the resource group or the Azure Portal, its `(✓) Done:` lines, and its `Subscription:`,
  `Location:` and `Endpoint:` lines.
- The seed's line names "the install's database" in place of its store, and keeps the version, hash and row count.
- Every value of the azd environment (every key `azd env get-values` prints, not only the ones above) is shown as
  `$NAME`, ignoring case, except values under 4 characters, true, false and numbers.
- The kit's own `src` folder is shown as `src`, so the build's last line reads "The web app is built in
  src/ui/harness/dist/app."
- A name Bicep derives from the resource token (`func-`, `plan-`, `appi-`, `log-`, `kv-`, `sql-` or `id-directory-`
  with the 13-character token, and the storage account, `st` with a token that holds a digit) is shown as
  `<resource>`.
- IDs, URLs, host names and addresses are left out, as before.

A failed command shows its last 8 lines with every rule but the first, so no line of its error is left out, and the
error line that ends the run follows the same rules. `--dry-run` prints the steps and commands and runs nothing: no az, azd
or dotnet command, and no file written. A real run needs `--yes` whatever `--steps` says, and stops before its first step unless
`PRODUCT_DEMO` is true in the azd environment (it runs on a demo install only). Run it where .NET runs and where the
install's azd environment is: on Windows with Smart App Control, a clone of the repository inside WSL, with
`azd auth login` and `az login` run there (the copy `demo local up` makes leaves out `.azure/`).

## The director's options the kit uses

`seed/demo-director.mjs --timeout <seconds>` (default 180) is how long the director waits for one answer. A local
server answers in well under a second; the default leaves room for a slow connection between a server and a demo
install's database. The sandbox rebuild passes 240.

`seed/demo-director.mjs --days-back <n>` (0 to 30, default 0; dev mode only) moves the director's own "now" back n
whole days: the days its windows, leaves and deployments count from, and the local day it sends as
`X-Product-Local-Day`. `local up --made-days-ago <n>` passes it, beside a server whose development clock runs the same
days back.

## Tests

`test/kit.test.mjs` tests the kit offline, against a small fake server on 127.0.0.1: the command line, the copy rules
into WSL, the scenario file (unique IDs, known personas, read-only tools), the precondition language, `check` and
`refresh` (go and no-go, renewed and refused requests, dry run, a track with its `before` steps), the sandbox dry run
(every step and command printed with `$NAME`, no value and no absolute path printed, no file written, no real run
without `--yes`, and no command at all on an install whose `PRODUCT_DEMO` is not true), the `play` hook (a scenario,
and a run or track grouped by scenario) and the two rehearsal aids on a small SQLite store (the request and the card
they change, and their refusals of a demo install, a non-loopback base and `--mode demo`), and the install's own
bindings (what an `--extra-binding` file adds, the binding check that leaves its groups out and stays GO, the sandbox
dry run that counts them and passes the file to its check, and `play` that hands it to the suite). Since wave 6 they
also test the estate day (the days between two days, the estate day read from the anchor of the moved seed, and the
check's ok and warnings), what the sandbox rebuild shows of a run (azd's lines that name the install left out, the
seed's line, every value as `$NAME`, the names Bicep derives as `<resource>`, an azd environment's folder as `<env>`,
and a run of the provision and seed steps with a fake runner that prints no value and keeps the raw output in its
logs), and the web app it deploys (the build before `azd deploy`, the local server's web root, the entry script
compared, a deploy step with a fake runner and a fake server that fails on another build after its retries and passes
on this one, umask 022 on Linux and macOS, and `webAppIsStale` on a temporary harness folder). Since wave 7 they test
a store made days ago: `--made-days-ago` and its refusals (0, 4, a demo install, and the options it cannot go with),
the made day, the seed's validation day and the server's clock argument on the first start only, the director's
`--days-back` (its local day header against a fake server, and its refusals), the age check on a store whose estate
or director draft is not n days old, the make's order with a fake server and director (and the stopped server, the
missing copy and the incomplete `state.json` after a director failure, a failed age check or an error), and `reset`
and `refresh` on an aged store and an incomplete make. They also model the measure windows as the server counts them:
the windows end on the reader's own day, and a row whose UTC day is after it, up to the UTC day of now, counts in the
newest window. The model meets the server's own rule in a test, and the seeded measure history holds on each demo day
and on a store made 3 days ago. They test the history (wave 8): 174 daily snapshots after the install, every event
after it, nothing left open, the story's direction, the same file on every run, and its seeding after the estate; and
the health board on each demo day, counted from the estate's rows to the grid `HealthDemoTests` pins, with nothing
added by the history. They also test the owners the demo's inventory file lists for the gap check: Send
inspection reminders lists a person who is none of Inspection Scheduler's owners, Desk Booking calendar connector
lists Desk Booking's business owner, and no step or director owner change names that person there or touches Desk
Booking, so the comparison gives the same two answers in every run. From `src/`:

```
node --test demo/kit/test/kit.test.mjs
```

`tools/ci.mjs` runs it as its `kit` check.

## Choices and reasons

Recorded when the kit was built:

- **One kit, natively or through WSL.** The kit runs the product where .NET runs. From Windows it copies the source
  into WSL and runs itself there, so there is one code path for the server and the Windows side only builds the web
  app and copies files. Why: Smart App Control blocks freshly built .NET on Windows, and a second, Windows-only server
  path would drift.
- **The server is detached and stopped by its recorded PID only,** after checking that the PID is still the server on
  that port. Why: other demo and test servers run on the same machine, and stopping by name could stop theirs.
- **Refresh renews as the platform admin persona.** "Ask again" allows the proposer or a platform admin; one persona
  covers every story request. Why: the proposers differ per request, and the audit trail still names who asked.
- **Refresh looks at most 48 hours ahead,** the engine's window for asking again early. Why: a wider window would list
  requests the engine refuses to renew.
- **Preconditions are data, not code.** The scenario file holds them, so the documentation phase can complete the
  catalog without touching the kit, and the schema and the kit's tests keep every precondition a read-only call.
- **A precondition about Claude Code's seeded work is marked `needs: ai-client`.** Why: on a demo install the director
  does Claude Code's part only with the operator's Claude Code token; without it the demo shows Claude Code live, and
  the check must not call that scenario not ready.
- **An expired story request is a no-go; one that expires within 48 hours is a warning.** Why: an expired card cannot
  be answered on stage, while one with hours left still works, and the warning names `demo refresh`.
- **The sandbox rebuild prints `$NAME`, never a value, and dry run touches nothing.** Why: the install's names and
  addresses stay off screens and recordings, and a dry run can be shown or reviewed safely.
- **The Change board's work in the demo is an exception about a change.** Under Balanced only the change board holds
  the decision right and the approval of an exception about a standard, normal or emergency change, so the director
  has Brian Cooper propose one on the Desk Booking calendar connector update, and the Change board's card waits.
- **The demo check stops before any step on an install that is not a demo, and every real rebuild needs `--yes`.**
  Why: the reset deletes a database and the director writes through the persona switch; a selected production
  environment must never reach either (security review, fix round 1).
- **`local up` saves the store after the director, and `local reset` puts it back.** Why: a fresh demo for the next
  audience in seconds, instead of the seed and 65 director steps again; the server stops first, so SQLite has written
  everything to the file.
- **`demo play` holds the end of each step, and the caption moves beside an open sheet.** Why: a step with nothing to
  click went by in three seconds in a video, and the caption hid a sheet's final button.

Recorded in wave 4B (2026-11-25):

- **`demo check --track` checks the scenarios of the track's `before` steps too.** Why: the presenter plays those
  steps off-screen first, and the track's own steps stand on them, so a scenario that is not ready there breaks the
  track as surely as one it plays on screen.
- **The sandbox rebuild prints local paths relative to `src/adapters/azure`, or as a placeholder outside the source
  tree, and the seed command runs with the same relative path.** Why: the dry run is meant for a shared screen, and the
  full checkout path names a person's folders; every command runs in `src/adapters/azure`, so the relative path is the
  one it uses.
- **"Ask again" and "Send again" are rehearsed with two kit commands that edit a local store, not with a server
  switch or a test-only tool.** Why: on a fresh store both actions are rightly hidden, and waiting two days or breaking
  the approval runner is no rehearsal. A server switch or tool would ship a way to forge expiry and delivery state in
  every install; a kit command that refuses anything but the SQLite store of a local run keeps it off every real
  install and off the audit trail's normal path, and `demo local reset` undoes it.
- **The rehearsal aids take the decision's number and the oldest pending request, with `--role` to pick another.**
  Why: a presenter and a test name a decision by the number the page shows; the oldest request is the one the story
  asked first, and `--role` keeps a decision with several requests deterministic.
- **`age-request` defaults to 40 hours and accepts 1 to 47.** Why: the engine asks a request again in its last 48
  hours and the web app offers "Ask again" with fewer than 48 left, so 40 leaves the card valid for a whole rehearsal
  day with the button showing.
- **`fail-card` sets the runner's default 3 attempts.** Why: a card fails after its attempts, so the Admin page's
  "3 attempts to send" matches what a real failure shows.
- **From Windows the rehearsal aids run this checkout's kit in WSL, not the copy `local up` made.** Why: a folder
  started by an older kit has a copy without these commands, and the store is the same either way.

Recorded in wave 5 (2026-11-27):

- **`demo check`, the sandbox rebuild's check and `demo play` take the install's own bindings as the same
  `--extra-binding` file the rebuild seeds.** Why: on a demo install that binds its own admin groups too, S-11 was NO GO
  and three counts of the suite were too high, by design of that install, not by a fault in it. The file is the one
  record of what the install adds, so the kit and the suite read it instead of guessing which groups are the demo's.
- **The check names the install's own groups by their role, never by their ID or name.** Why: they are a real
  organization's groups, and the check's output is meant for a shared screen.
- **Only a precondition that says `installOwnGroup` leaves them out.** Why: every other count is the demo's own and
  must stay exact; S-11's binding check is the one that reads the groups.
- **The change tool of the linked portfolio is played by a kit command, `local itsm-report`, that posts through the
  record endpoint as the change tool's workload.** Why: linked mode needs a change tool to report an authorization,
  and a local run has none. The command goes through the same route, token check and Workload Grant as a real change
  tool's step, so the engine's checks and the audit trail are the real ones; it refuses any install but a local run,
  because a demo install's change tool needs its app role on a real app registration first.
- **Customer services is the linked portfolio.** Why: every portfolio of the demo has changes in the director's story
  or the specs, so none could switch to linked mode with nothing else moving. Customer services was the design's
  choice, and its two open changes (the Contractor Portal sign-in page update, submitted, and the Customer Feedback Bot
  pilot, a draft) take the change tool's fictional numbers. No step of the suite counted either: the submitted one now
  asks nobody, and it is the seeded linked change that S-05.9 attests. It opens no authorization decision, so the
  decision numbers after it are one lower (S-18.3 searches DEC-0220 for the hotfix exception).

Recorded in wave 6 (2026-11-30):

- **The deploy step builds the web app itself, with the project's hook script, before `azd deploy`.** Why: azd runs
  the project's prepackage hook around `azd package`, and a bare `azd deploy` did not run it, so the install served
  the web app of an earlier build beside the new server for a whole wave. Building first keeps the commands the
  install guide names; moving the hook to the service level would change its paths and need its own proof.
- **The deploy and check steps compare the entry script the install serves at `/app/` with this tree's build.** Why:
  every other check reads the API, so a stale web app went unseen. Vite names the entry by a hash of the build, and
  the comparison waits up to 5 minutes, because Flex Consumption may serve an old instance for minutes.
- **The build and the deploy run with umask 022 on Linux and macOS, set in the kit's own process.** Why: the Functions
  package keeps file modes; a `sh -c` around the commands would change the printed commands. The mask covers every
  file those two commands write, azd's own among them, so with an operator's stricter mask (such as 077) those files
  can be read by group and others; when that is so, the kit prints a note before each of the two commands (the web
  build and `azd deploy`). The step logs, which hold the raw output, are written after the mask is put back, so they
  keep the operator's own mask. WSL's default mask is 022, so nothing changes there.
- **What the kit shows of a run is filtered, then each value is replaced, then redacted; the step logs keep it all.**
  Why: patterns alone miss the names azd takes from the environment, values alone miss the names Bicep derives, and
  the full log is the only record of a failed provision. The `src` folder is replaced before the values, so a value
  that a checkout path holds cannot break that match. Values are matched ignoring case, because Azure names ignore
  case and some tools print them in lower or upper case.
- **A failure's lines are not filtered, only replaced and redacted, and the token rule covers them too.** Why: a
  failure is when an operator is most likely to paste the screen, and its error must stay readable.
- **The kit's line after a command names the command that ran** ("azd: done", "dotnet: done", "sh: done"). Why: most
  steps run other commands than azd.
- **"Estate day" in `demo check` is a warning, never a failure, and names `demo local up`, not `--rebuild`.** Why: an
  older store still demos, only the counts in the script differ; `local up` always makes a fresh store, and
  `--rebuild` only rebuilds the server and the web app.

Recorded in wave 7 (2026-12-02):

- **A store made days ago moves the server's clock, not the rows after the fact.** Why: the director's rows and the
  engine's stamps are written by the engine, and editing them in the store would skip the engine's own rules; a
  development clock that the server refuses outside a local Development run on SQLite keeps the option out of every
  install.
- **The kit checks the age itself, from the anchor and the director's own draft.** Why: S-20.1 accepts the draft's age
  from its own stamp at any age, so without the check a store that read 0 days old would still pass the run, and the
  demo's "Last saved 3 days ago" would rest on a number nobody asserts.
- **The draft's stamp is the witness of the director's rows.** Why: it is the stamp the intake list counts "Last
  saved" from, a configuration draft carries no engine stamp, and the director saves it and never submits it.
- **The made fields live in `state.json`, and `refresh` and `reset` read them.** Why: a refresh on the real clock or a
  reset of a half made store leaves a store that is neither fresh nor aged, which a later run would misread.
- **`refresh` finds the folder by `--folder` or the default, and matches it by port.** Why: refresh talks to a URL,
  not a folder; the port is what ties the two, and an aged store always runs on its own port.
