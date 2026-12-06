# ui

The web app: the four first page designs (Overview, Application 360, the dependency map and the timeline) plus the
work and record pages (D-36). React 19 and shadcn/ui (Radix primitives, Tailwind CSS 4, lucide icons; D-32), in
Microsoft's Fluent 2 shape and colors with navy text (D-35), light only. One source gives two builds:

- **the harness**: the four first pages on fictional fixture JSON shaped by the MCP tool output schemas (`src/mcp/contracts/`),
  for design review and screenshots. No sign-in, no server;
- **the web app**: the same pages and the work and record pages on the product's REST API, with Entra ID sign-in, served by the product's host under
  `/app/` on the same origin as the API. For local runs it signs in as a fictional persona instead.

The web app acts (D-36): a signed-in person does their work in it. Every write path goes through the engine's write
guard (OP-08): a person's write meets the same rules under the person's own roles, and an AI client's write also meets
the AI rules. A person answers an approval on the decision page (D-38); AI drafts and a person accepts (D-28). Of the
four first pages, the overview, the dependency map and the timeline only read; Application 360 also offers actions,
such as declaring a data use. The work pages (My work, Approvals, decisions, intake, owners, reviews, changes, data,
configuration and the others, with their record pages) act through side sheets that show the engine's answer.

Built and tested; runs as a demo install with fictional data; no release yet. The web app runs locally against the
Azure adapter's local server with fictional personas, and in the demo install on Azure, where a demo operator acts as
the fictional personas (D-39). It has not run in an organization's own tenant.

| Path | What |
|---|---|
| `design/pages.md` | The page specs: calls, panels, states, phone layout, fallbacks, working defaults, the web app, open points |
| `harness/` | The one package: Vite, React 19, shadcn/ui on Tailwind CSS 4 and Radix, TypeScript, MSAL for the browser (web app only) |
| `harness/src/pages/` | The four original pages (`Overview`, `Application360`, `DependencyMap`, `Timeline`). They see only the `Host` and the `ToolClient`, so both builds render the same components. The work pages run in the web app only, one file or folder per page group, such as `Work`, `Approvals`, `Decision`, `Intake`, `Owners`, `Reviews`, `Changes`, `Records`, `data/`, `configuration/`, `admin/` and `teams/`; wave 8 adds `reporting/` (the Reporting page, on `get_reporting`) and `health/` (the health board, on `get_health`) |
| `harness/src/components/` | `blocks.tsx`: panel, status badge, KPI tile, bar list, page header, links, the in-page switch; `rows.tsx`: list row; `actions.tsx`: the one action pattern (the side sheet that runs a write and shows the engine's answer, form fields, the guideline chip, approve and reject); `stamps.tsx`: the AI mark and the stamp line |
| `harness/src/components/charts/` | The Reporting page's charts (wave 8): stacked bars, trend lines with a target band, a heat grid (an HTML table), a ring for the dependency network, each in a `<figure>` with a one-sentence label and its numbers as a table. Written in the app, with no chart package |
| `harness/src/components/ui/` | The shadcn/ui components, MIT source copied from the shadcn registry, with their license and the changes made (`README.md`) |
| `harness/src/styles/` | `globals.css`: the theme tokens (Fluent 2 shape and colors, navy text; D-35), the `narrow:` and `medium:` breakpoints; `shadcn-tailwind.css`: shadcn's Tailwind helpers |
| `harness/src/data/` | Contract types (reads and writes), the `ToolClient` and the refresh after a write, the fixture client (harness), the API client (web app), `writes.ts` (the retry ID and the engine's answer), labels, meanings, formatting |
| `harness/src/app/` | The web app: entry, shell, routes (`routes.ts`) and the top menu (`menu.ts`), links between pages (`links.ts`), `config.json` checks (including `demo`, which marks a demo install of the fictional demo estate with no data label (D-51), and `demoPersonas`), the demo persona switch (`demoPersona.ts`, `DemoPersonaMenu.tsx`; D-39), sign-in pages, the applications list, dialogs |
| `harness/src/auth/` | Sign-in for the web app: Entra ID through MSAL (`msalAuth.ts`) and the development persona (`devAuth.ts`) |
| `harness/src/main.tsx`, `App.tsx` | The harness entry and shell |
| `harness/public/config.json` | The web app's settings for the Vite dev loop only (development sign-in). Never copied into a build |
| `harness/fixtures/<tool>/<case>.input.json` and `.output.json` | Fictional tool inputs and envelopes. `tools/json-check.mjs` validates both halves against the MCP tool schemas |
| `harness/scripts/check-packages.mjs` | Exact versions, registry sources, licenses, and `THIRD-PARTY.md` against the lock file (the `ui` check of `tools/ci.mjs`) |
| `harness/scripts/run-tests.mjs` | The unit tests: bundles `src/**/*.test.ts` with esbuild and runs them with Node's test runner |
| `harness/scripts/screenshots.mjs` | Renders the harness pages at 1280 px and 390 px with headless Chrome |
| `screenshots/` | `overview`, `application-360`, `dependency-map` and `timeline` from the harness, each at `-1280` and `-390` |

## Commands

You need Node 22 or later. Run everything in `src/ui/harness`.

| Command | What it does |
|---|---|
| `npm ci --ignore-scripts` | Installs the packages from `package-lock.json`, with no install scripts |
| `npm run build` | Typecheck, then the harness into `dist/harness/` |
| `npm run build:app` | Typecheck, then the web app into `dist/app/`, with the base path `/app/` |
| `npm run dev:app` | The web app on the Vite dev server at `http://127.0.0.1:4319/app/`, `/api` proxied to the local server |
| `npm run preview` | Serves `dist/harness/` on `http://127.0.0.1:4318/` |
| `npm test` | The unit tests (API client, sign-in guards, `config.json` checks, routes, the menu, the demo persona switch, writes, stamps, time zones) |
| `npm run lint` | The strict TypeScript check of both builds and the tests, then the package check |

`dist/` is build output: git ignores it and the file checks skip it.

## Run the harness

```
cd src/ui/harness
npm ci --ignore-scripts
npm run build
npm run preview
```

Pages: `#/overview`, `#/app/10000000-0000-4000-8000-000000000001`, `#/map/10000000-0000-4000-8000-000000000001`, `#/timeline`.
Design review switches: `?fail=get_change_schedule,get_application_owners` answers those tools with a failure,
`?slow=1` shows the loading state. The harness shows every time in UTC, so each render is the same.

Screenshots, from Git Bash (Chrome on Windows needs absolute Windows paths, so `cygpath` converts them):

```
cd src/ui/harness
npm run build
node scripts/screenshots.mjs --out "$(cygpath -aw ../screenshots)" \
  --chrome "$(cygpath -aw '/c/Program Files/Google/Chrome/Application/chrome.exe')"
```

The script starts `vite preview` on 127.0.0.1, starts Chrome headless with its own temporary profile, blocks every
host except 127.0.0.1, waits until every tool call has answered, and writes full-page PNGs. It fails when a page logs
an error or scrolls sideways.

## Run the web app locally

Everything here runs on one machine with no Azure subscription and no sign-in: the local server over a SQLite file,
the fictional demo estate, and the development identity in place of Entra ID. You need Node 22 or later and the
.NET 10 SDK.

**1. Seed the demo and start the local server.** From `src/adapters/azure`, as its README says under "Run it locally":

```
dotnet run --project Product.Azure.Server -- seed --environment Development
dotnet run --project Product.Azure.Server -- --environment Development --urls http://127.0.0.1:5080 --Product:DevIdentity:Enabled=true
```

The development identity works only in the Development environment, with the switch on the command line, and for
loopback requests with no forwarding header.

**2. Open the web app.** Either way works:

- *From the local server, one origin.* Build once with `npm run build:app` in `src/ui/harness`. The local server
  serves `dist/app/` at `http://127.0.0.1:5080/app/` (its `appsettings.Development.json` names the folder) and writes
  `config.json` itself.
- *With the Vite dev server,* for page work with instant reloads: `npm run dev:app` in `src/ui/harness`, then open
  `http://127.0.0.1:4319/app/`. Vite serves `public/config.json` and proxies `/api` to `http://127.0.0.1:5080`. The
  proxy keeps the loopback host name and adds no `X-Forwarded-*` header, so the server's development identity takes
  the requests. No CORS is involved: the page and `/api` share one origin.

**3. Choose a persona.** The sign-in page lists the fictional personas of `config.json`. The web app's personas end
in `-web`: the same people and groups as the server's `sarah`, `emily`, `mike`, `jason` and `config-admin`, signed in
through the web app's own fictional client ID, so the server takes each call as the person (actor kind `person`).
The page sends the persona's name in the `X-Product-Dev-Identity` header with each call, and keeps the choice for the
browser tab only. The page refuses the development sign-in on any host name that is not loopback, and the server
keeps its own guards.

**4. Try it.**

- Overview is the home page. The Applications tile, or a bar of the stage, tier or kind charts, opens the matching
  applications list; each application opens its Application 360. The other tiles show the request for an AI client.
- A record link, such as `http://127.0.0.1:5080/app/records/business-application/00000000-0000-4000-8000-000000000511`,
  opens Application 360. A record link of another entity shows a plain "not shown here" panel. In a local run the
  tools write their record links on `https://localhost`, because `Product:PublicBaseUrl` is empty; put
  `http://127.0.0.1:5080` in place of `https://localhost` to open one.
- "Propose" on an owner gap shows the request to give to an AI client. The page itself writes nothing.
- The refresh button in the top bar reads every panel again. Stop the server and press it: each panel shows its own
  failure with the correlation ID, and the rest of the page keeps working.
- **Reporting** (`/app/reporting`) draws the estate's charts over six windows; **Health** (`/app/health`) shows the
  estate, each portfolio and each support team green, yellow or red, and a cell opens its items with their fixes. A
  platform admin, a PMO and a portfolio's accountable person land on Health from an empty `/app/` address; everyone
  else lands on My work ([the admin guide](../docs/admin.md#reporting-and-the-health-board)).
- Below 720 px the pages switch to one column, and the map and the timeline open in their list views.
- Times show in your own time zone, and the pages name it.

The demo estate has no deployments and no planned changes. To see the timeline fill, record a deployment through the
record endpoint with the `pipeline` persona (the example in the adapter's README), or ask an AI client connected as a
persona to save a change request draft with a window.

## Play the demo end to end

The end-to-end suite is its own package, `src/tests/e2e` ([its README](../tests/e2e/README.md)): one Playwright Test
spec per demo scenario, each presenter step one test, on a desktop and a phone width, against a running web app. It
replaces the wave 3 story script `scripts/story-e2e.mjs` and its `npm run e2e`, which are retired. The package-free
`scripts/a11y.mjs` and `scripts/screenshots.mjs` stay here.

## The web app against a tenant

The product's host serves the web app under `/app/` on the API's own origin and writes `/app/config.json` from its
settings (`Product:WebApp` in the Azure adapter), with no secret in it. The Azure template builds the pages before it
packages the app, and the client's administrator registers the web app as a single-page application
(`src/adapters/azure/infra/README.md`, "4. The web app"). The configuration the page reads:

```
{
  "schemaVersion": 1,
  "apiBase": "/api",
  "auth": {
    "mode": "entra",
    "authority": "https://login.microsoftonline.com/<tenant ID>",
    "clientId": "<the web app registration's client ID>",
    "apiScope": "api://<the API registration's app ID>/api.access"
  }
}
```

- **Sign-in.** MSAL for the browser (`@azure/msal-browser`) with a single-page application registration: the
  authorization code flow with PKCE and a full-page redirect. The redirect URI is exactly `https://<host>/app/`. The
  cache is the tab's `sessionStorage`. Each API call asks `acquireTokenSilent` first and falls back to
  `acquireTokenRedirect`; a 401 from the API starts sign-in again. MSAL Browser 5 needs its redirect bridge at the
  redirect URI ([Migrate from MSAL Browser v4 to v5](https://learn.microsoft.com/entra/msal/javascript/browser/v4-migration)):
  the page runs it when the address carries a sign-in response, before anything else, and then stops. Microsoft's
  guidance is a dedicated redirect page that runs only the bridge script
  ([Sign in users](https://learn.microsoft.com/entra/msal/javascript/browser/login-user#redirecturi-considerations)).
  This page differs from that, and the difference is not checked against a real tenant yet.
- **Tokens.** The page asks for one scope, `api.access`. The bearer token goes only to `apiBase`, which is the
  page's own origin by default; the page sends no cookies. The API validates the token and never forwards it.
- **Roles.** Product roles come from Entra app roles assigned to groups, through the configuration's Role Group
  Bindings. The page shows the signed-in person's roles and the group that grants each (`GET /api/me`).
- **Checks before anything runs.** The page refuses a `config.json` with an authority that is not https, a
  cross-origin API base that is not https, a client ID that is not a GUID, or the development sign-in on a host name
  that is not loopback, and says why on the page.
- **Hosting notes.** `index.html` and `config.json` must not be cached; the files under `assets/` carry a content
  hash and can be cached for a year. The Content-Security-Policy needs `script-src 'self'`, `style-src 'self'
  'unsafe-inline'` (Radix writes a style tag when a dialog or popover locks page scrolling), and `connect-src` and `frame-src` for the sign-in host.
  The pages under `/app/` must not send a `Cross-Origin-Opener-Policy` header, because MSAL's redirect bridge does
  not work with one
  ([Set up the redirect bridge page in MSAL Browser](https://learn.microsoft.com/entra/msal/javascript/browser/redirect-bridge)).

## How the pages get data

Pages call tools by their document 24 names through one `ToolClient` (`harness/src/data/toolClient.ts`):

- the harness answers from the fixtures (`fixtureClient.ts`). All names, people, teams and URLs in the fixtures are
  made up; URLs use `example.org`;
- the web app calls `POST /api/<tool>` with the tool's input as the JSON body (`apiClient.ts`). The body of every
  answer is the tool's envelope, on every status. A timeout (30 seconds) or a network fault becomes an
  `upstream_unavailable` envelope, so the panel shows it like any other failure;
- on binding A a generative page would call the custom API `<prefix>_<ToolName>`.

The web app also reads `GET /api/me` (the signed-in caller and roles) and `GET /api/info` (engine version, MCP
endpoint, configuration in force). It reads through the same tools an AI client reads.

## Not in this release

- **Step-up sign-in beyond approval answers.** Step-up sign-in covers a person's approval answer only (a host
  setting, off by default and in the demo); step-up for tier 3 and configuration changes is not built.
- In the harness build, lists other than applications (owner gaps, overdue reviews, documents, old drafts) open a dialog with the request
  for an AI client instead of a list.
