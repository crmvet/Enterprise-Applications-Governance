# src: the product's source

**Status: built and tested; runs as a demo install with fictional data; no release yet.**

This folder holds the product's code. Everything here builds and tests offline, with no sign-in and no tenant.
For what the product is and does, start with [`docs/overview.md`](../docs/overview.md) at the repository root. To see
it run, read [the product demo](docs/demo/README.md) and the [install guide](docs/install.md).

## What is here

| Path | What |
|---|---|
| `Product.sln` | The solution with every .NET project except the Azure adapter, which has its own (`adapters/azure/Product.Azure.sln`) |
| `Directory.Build.props` | Language version, nullable, warnings as errors, target lists, net48 reference assemblies |
| `Directory.Build.targets` | Keeps test runs offline: removes the test platform telemetry hook |
| `Directory.Packages.props` | Central, exact package versions |
| `global.json` | .NET 10 SDK, tests on Microsoft.Testing.Platform |
| `config/schema/` | Configuration JSON Schemas, draft 2020-12 |
| `config/presets/` | Presets as per-entity files |
| `config/build/` | Built bundles. Generated, ignored by git |
| `model/` | Logical model JSON and generators |
| `engine/Product.Engine.Core/` | Pure engine core: contract records, the reason code catalog, the snapshot model, canonical hashing, and the operations OP-01 to OP-08 and OP-10 to OP-17, OP-15 to OP-17 being the data taxonomy's (`Operations/`, with `OperationJson`, the one wire path for every caller; OP-08 is the write guard, which takes each entity's history class and column list from the logical model compiled in as a resource, and `Model/LogicalModelView.cs` gives a public read-only view of that model). net10.0, net48, netstandard2.0. Base class library only |
| `engine/Product.Engine.Configuration/` | Preset and patch readers, wildcard expansion, the snapshot compiler, the diff, draft rebase, activation and the bootstrap of version 1 with the client binding patch (`Activation/`), the upgrade planner that compares the seed a version came from with a release's seed (`Upgrades/`), and the OP-09 validator (V01 to V44, the data taxonomy's V49 to V60, and the engine checks of document 25, section 5.11). Same three targets |
| `engine/Product.Engine.Runtime/` | The engine runtime: plan, fetch, evaluate; the storage ports; the snapshot cache with the version probe; roles resolved from the configuration in force; every write through OP-08 with its effects in one transaction (activation included). No store of its own: the in-memory store adapter lives in `Product.Engine.Testing`, and a dependency test keeps test doubles out. `Compose` runs one product operation (one MCP tool) as one engine call: one snapshot, one actor, one transaction, validateOnly as a dry run. Same three targets |
| `engine/Product.Engine.Testing/` | Fixture runner (OP-01 to OP-17, rebase, activate, bootstrap, proposal rights and the approval answer check); the design invariants of document 25, section 10 (`Invariants/`, INV-01 to INV-11, with the selection generator); the replay tool of section 9 (`Replay/`); and `InMemory/InMemoryStore` with `ManualClock`, the in-memory store adapter for tests and the local harness. Only test projects and the command line reference it. net10.0 and net48 |
| `engine/Product.Engine.Cli/` | Command line: validate, build presets, run fixtures, replay recorded calls and capture them. net10.0 |
| `engine/tests/` | Engine tests. net10.0 and net48 |
| `fixtures/` | One JSON file per case: `fixtures/<operation>/<case>.json` (`op-01` to `op-17`, `rebase`, `activate`, `bootstrap`, `upgrade`, `proposal-right`, `approval-answer`). `fixtures/presets/` holds fictional presets that only fixtures use (among them a four-tier and a two-tier set), and `fixtures/replay/` the replay records |
| `mcp/contracts/` | Tool schemas, envelope, error codes, Tool Policy seed |
| `mcp/Product.Mcp.Core/` | MCP server core, independent of store and host: the contracts (embedded), the tool registry, the envelope and the 12 fixed error codes, Tool Policy (proposed C41) with its rate limit counted in the store port, `X-Toolsets`, the Known Client check (proposed C45), the R1 resources, input validation, the token validation interface, telemetry without tokens or typed text (the caller hash salt is a host setting with no default; without it no caller field is sent), the backend port, and the in-process backend (the Azure shape) with the tools of `mcp/contracts/tools.json`. Two caller entries: the AI client on the MCP endpoint, and the person through the product's web app, open only to the web app client IDs a host declares. For hosts: a public engine-to-error map, a mapper for the record tools' answers and a callback for internal failures. The core references no MCP library: `PassThroughMcpAdapter` behind `IMcpLibraryAdapter` serves the core's own tests. The Azure host's MCP endpoint runs the core's own JSON-RPC handling by default, and runs on the official MCP C# SDK server transport (`ModelContextProtocol.AspNetCore`, stateless streamable HTTP) with `Product:Mcp:Transport` = `sdk`. net10.0 |
| `mcp/Product.Mcp.Testing/` | The stand-ins for tests and the local harness: the mock identity (`MockTokenValidator`), the in-memory rate limit counter and the repeatable GUID wrapper over the in-memory store. No host references it, and a dependency test proves the core holds no test double. net10.0 |
| `mcp/tests/` | MCP contract tests through the whole core on the in-memory store: every R1 tool and resource, every fixed error code, policy, identity, telemetry. net10.0 |
| `adapters/` | The platform adapters around the portable engine. `azure/` is the first; a `dataverse/` adapter stays possible later. See `adapters/README.md` |
| `adapters/azure/` | The Azure adapter, which runs the demo install on Azure with fictional data. No release. Hosts and stores around the engine and the MCP server core, through their public surface only: a host library with the MCP endpoint, a REST API (the web app's tokens act as the person), the product's web app under `/app`, the record and approval outcome endpoints, the approval runner's routes over an approval outbox, the directory reads on behalf of the signed-in admin, request limits per caller counted in the store, and Microsoft Entra ID sign-in (`Product.Azure.Host`); the approval runner as a Power Automate template (`flows/`); a local Kestrel server with a development identity for local runs only (`Product.Azure.Server`); an Azure Functions wrapper (`Product.Azure.Functions`); a SQLite store for local runs and tests and an Azure SQL store, with 80 of the logical model's 83 store keys enforced in the database (`Product.Azure.Stores*`, with the scripts in `sql/`); an Azure Developer CLI template with Bicep (`infra/`, which has provisioned the demo install); and two test projects. Its own solution, `Product.Azure.sln`. It runs on one machine over SQLite with no Azure subscription and no sign-in (see "The Azure adapter" below). Read [`adapters/azure/README.md`](adapters/azure/README.md) and [`adapters/azure/STATUS.md`](adapters/azure/STATUS.md) |
| `ui/` | The web app, where a signed-in person does their work; its writes reach the same engine and its write guard (OP-08) as every other way in, under the person's own roles. The four first page designs (Overview, Application 360, dependency map, timeline) are in `design/pages.md`. The React and shadcn/ui pages in `harness/`, with their unit tests, are built two ways from one source (the harness on fictional fixtures, and the web app on the product's REST API with Microsoft Entra sign-in, which the Azure adapter serves under `/app`), and `screenshots/`. See `ui/README.md` |
| `content/` | The playbook (23 chapters, 0 to 22, the processes P01 to P11 and the diagrams) and the guidelines G1 to G24 as Markdown |
| `docs/` | The product documentation: concepts, a guide per role, the admin, install, Claude Code (MCP), REST API and testing guides, and the setup and admin guide drafts. See [`docs/README.md`](docs/README.md) |
| `samples/pipeline-steps/` | Copy-paste record step samples (Azure DevOps, GitHub Actions, a Power Platform Pipelines extension flow) against the record endpoint contract, a local stub that validates each request, and the Node test. See `samples/pipeline-steps/README.md` |
| `samples/itsm-steps/` | Generic change tool step samples (bash and PowerShell) for a portfolio in linked change mode: they report a change's authorization to `POST /api/change-authorizations`, fail soft, retry with the same key and send no stored secret, with a Node test against the same local stub. No vendor's own step. See `samples/itsm-steps/README.md` |
| `demo/walkthrough/` | The scripted walkthrough: eight steps through the MCP server core with fictional people, its transcript (`transcript.json`) and a renderer that turns the transcript into an HTML page. The runner is a test, `mcp/tests/Product.Mcp.Core.Tests/Walkthrough/`, so it runs in the `test` check. See `demo/walkthrough/README.md` |
| `demo/kit/` | The demo kit: one command line, `demo`, that starts a local demo with fresh fictional data, refreshes a demo before a meeting, checks every scenario, plays a scenario in a browser, and is designed to rebuild a demo install on Azure (only its dry run is tested). See `demo/kit/README.md` and [the product demo](docs/demo/README.md) |
| `tests/e2e/` | The browser end-to-end suite (Playwright): one spec per demo scenario, 23 in all, at desktop (1280 by 900) and phone (390 by 844) width, against a running server. The `e2e` check reads its files only; the browser run is separate. See `tests/e2e/README.md` and [`docs/testing.md`](docs/testing.md) |
| `tests/mcp-clients/` | The second MCP client check: the official MCP TypeScript SDK client against a local server the check starts itself, over a fresh SQLite store with the fictional demo estate. See `tests/mcp-clients/README.md` |
| `tools/` | Checks and scripts (see below) |
| `THIRD-PARTY.md` | Every package, version and license |

## How to run the checks

You need the .NET 10 SDK and Node.js 22 or later. No sign-in and no tenant.

```
cd src
node tools/ci.mjs --no-scrub
```

It runs these checks in order and prints a summary. The exit code is 1 if any check fails.

| Check | What it does |
|---|---|
| packages | `npm ci --ignore-scripts` in `tools/` when the Node packages are missing or stale |
| restore | `dotnet restore Product.sln` |
| build | `dotnet build Product.sln -c Release` for net10.0, net48 and netstandard2.0 |
| offline | Fails if any test project registers the test platform telemetry extension |
| test | `dotnet test --solution Product.sln -c Release` on net10.0 and net48 |
| azure | `dotnet build adapters/azure/Product.Azure.sln -c Release`, the same telemetry check for its test projects, then `dotnet test` on its two test projects (the engine and MCP suites already ran in `test`). The Azure SQL store tests skip unless `PRODUCT_TEST_SQLSERVER` names an empty test database, so no secret and no database is needed |
| presets | The engine command line builds every full preset into `config/build/` and runs OP-09 on each, alone and with each allowed overlay combination |
| fixtures | The engine command line runs every fixture under `fixtures/` and reports pass or fail per fixture |
| replay | The engine command line replays every record under `fixtures/replay/` against its snapshot version. Each record must show exactly the differences it expects, and none for a true record |
| dash | `tools/dash-check.mjs`: no U+2013 and no U+2014 in any text file |
| scrub | A content scan the maintainers run outside this repository. Pass `--no-scrub` to skip it here; `--no-scrub` also runs the content check with `--no-sources` |
| json | `tools/json-check.mjs`: every JSON file parses, every `*.schema.json` compiles, mapped files validate, schema examples validate |
| model | `model/check-model.mjs`: the logical model validates and its cross-checks hold |
| content | `tools/content-check.mjs`: every guideline and process a chapter cites exists (and no retired guideline is cited), chapter headers match their text, the indexes and cross-references agree, the guideline files match the Balanced guideline rows, links resolve, every image has alt text and is shown by a page, and the content files carry no internal markers. Then it runs its own tests. With `--no-sources` (which `--no-scrub` passes), a file that carries the source pointers marker line fails |
| ui | `ui/harness/scripts/check-packages.mjs`: the page harness pins exact versions, takes packages from the npm registry only, keeps to the license list, and `THIRD-PARTY.md` lists every package of its lock file. Reads files only; building it is the `web` check; its screenshots stay a separate step (`ui/README.md`) |
| web | The web app in `ui/harness`: `npm ci --ignore-scripts` when its install is missing or older than the lock file, then `npm run lint`, `npm test`, `npm run build:app` and `npm run build`. All four run even when one fails, and the summary names the failures. No browser and no server (after `ui` and `azure`) |
| samples | `samples/pipeline-steps/test/record-steps.test.mjs`: runs the record step samples against a local stub on 127.0.0.1 that validates every request against the record endpoint contract; checks fail soft, retries, idempotency, both URL shapes and that no secret is sent. Then `samples/itsm-steps/test/itsm-steps.test.mjs` runs the change tool's step samples against the same stub: the bash sample where bash and curl are, and the PowerShell sample where `pwsh` (or Windows PowerShell on Windows) is. A sample it cannot run here, such as the PowerShell one on Linux without `pwsh`, is reported as skipped, never as passed |
| kit | `demo/kit/test/kit.test.mjs`: the demo kit's own tests, offline, against a fake server on 127.0.0.1 |
| mcp-clients | `tests/mcp-clients/check.mjs`: its packages by the web app's rules, then the official MCP TypeScript SDK client against a local server on 127.0.0.1 (after `azure`, which builds it) |
| e2e | The end-to-end suite without a browser or a server: its packages by the web app's rules, its specs against the presenter scripts (one test per step), every count a script names, every write tool the web app calls played in a step whose test performs it, and, on fake results, the step end accessibility check's counting and the store-age reading. Running the suite itself needs a browser and a server (`tests/e2e/README.md`) |
| docs | `tools/docs-gen.mjs --check`: the generated parts of `docs/` (the tool list, the error codes, the roles and what each may call) match the contracts, and every link in `docs/` resolves inside `src/`. `node tools/docs-gen.mjs` writes them |
| generated | `model/check-generated.mjs`: two runs of the model generators give the same bytes, and `model/generated/` matches a fresh run. The outputs are drafts. Nothing is applied to any database or environment |

Options: `--skip dash,scrub` skips checks by name. `--configuration Debug` changes the build configuration.

## The Azure adapter

`adapters/azure/` is not a release. It runs as a demo install on Azure with fictional data, and on one machine over a
SQLite file, with a fictional demo estate and a development identity in place of Microsoft Entra ID sign-in. The local
run needs no Azure subscription, no tenant and no sign-in. From `src/adapters/azure`:

```
dotnet run --project Product.Azure.Server -- seed --environment Development
dotnet run --project Product.Azure.Server -- --environment Development --urls http://127.0.0.1:5080 --Product:DevIdentity:Enabled=true
```

The first command writes version 1 of the demo configuration and the demo estate to
`Product.Azure.Server/data/product.db` (git ignores it). The second serves the MCP endpoint at
`http://127.0.0.1:5080/mcp`, the REST API, the record endpoint and the approval outcome endpoint, and, once the pages
are built (Node 22 or later: `npm ci --ignore-scripts`, then `npm run build:app`, in `ui/harness`), the web app at
`http://127.0.0.1:5080/app/`. Each request names a fictional persona in the `X-Product-Dev-Identity` header; the web
app offers its personas on its sign-in page. The
development identity works only in the Development environment, with the switch on the command line, on a loopback
address. The `azure` check of `tools/ci.mjs` builds
`Product.Azure.sln` and runs its tests.

[`adapters/azure/README.md`](adapters/azure/README.md) has the full steps, the personas, the endpoints and how to
connect an MCP client. [`adapters/azure/STATUS.md`](adapters/azure/STATUS.md) says what works today and what is
designed but not built yet.

## The engine command line

`engine/Product.Engine.Cli` reads files only. No sign-in, no tenant, no network. After a build, from `src/`:

```
dotnet engine/Product.Engine.Cli/bin/Release/net10.0/Product.Engine.Cli.dll <command>
```

| Command | What it does |
|---|---|
| `validate <preset-key or bundle.json> [--overlay <key>]... [--patch <file>]... [--mode preset-build or draft or activation] [--version <n>] [--as-of <yyyy-MM-dd>] [--out <file>] [--json]` | OP-09 over a preset with overlays and patches, or over a bundle file. A patch may be a draft patch or a client binding patch. With a patch the mode is draft, so the result is a working set snapshot |
| `build-presets [--out <dir>] [--check]` | Builds every full preset to `config/build/<preset-key>.bundle.json`, byte-stable, and validates each full preset alone and with each allowed overlay combination. `--check` writes nothing |
| `run-fixtures <folder> [--filter <text>]` | Runs every fixture file under the folder. Prints PASS, FAIL or SKIP per fixture. An operation that is not built is skipped (every operation is built now) |
| `replay <record.json or folder> [--snapshot <bundle.json>] [--version <n>] [--ignore-messages] [--json]` | Replays each recorded call (document 25, section 9). It loads the record's snapshot version, or the bundle given, evaluates the recorded request again and reports every difference from the recorded result or plan |
| `capture <record.json> [--out <file>] [--snapshot <bundle.json>] [--version <n>]` | Evaluates the request of a replay record and writes the record with its recorded result |
| `rules` | Lists the validation rules (V01 to V44 and the data taxonomy's V49 to V60) and the engine checks this engine runs |

Exit codes: 0 clean, 1 validation errors, failed fixtures or replay differences, 2 bad usage or unreadable input.
`--root <src>` and `--presets <dir>` work with every command.

Each tool also runs alone, for example `node tools/dash-check.mjs` or `node tools/json-check.mjs`.

Notes:
- The file checks skip `bin/`, `obj/` and `dist/` (`tools/lib/files.mjs`). Third-party DLLs in `bin/` hold words
  that a content scan can match, for example localized resource strings, so scans cover source files only.
- `tools/schema-map.json` says which files validate against which schema. Add an entry when you add a schema or data files.
  An entry whose schema is not written yet shows as pending.
- Keys that start with `x-` in a schema are allowed as annotations, for example a proposal marker.
- `ci.mjs` turns off .NET telemetry for its child processes. When you run `dotnet` by hand, set `DOTNET_CLI_TELEMETRY_OPTOUT=1`.
- On Windows 11 with Smart App Control on, the checks that run what the build made (for example `test`, `azure`,
  `presets`, `fixtures` and `replay`) can fail with "An Application Control policy has blocked this file" (0x800711C7),
  because the product's own assemblies are freshly built and not signed. The build passes. Run the checks where Smart
  App Control does not apply, for example on Linux or macOS.

## Placeholders

The product's name is Enterprise Applications Governance (D-31). The code still carries two placeholders, and
swapping them is its own later step:
- `Product.` is the placeholder in names, namespaces, folders and files, for example `Product.Engine.Core`.
- `<prefix>` is the placeholder for the Dataverse publisher prefix.

Use only these two forms. One run of `tools/rename-product.mjs` swaps them in that later step:

```
node tools/rename-product.mjs --name <PascalName> --prefix <prefix>           (dry run, prints the changes)
node tools/rename-product.mjs --name <PascalName> --prefix <prefix> --apply   (writes)
```

After `--apply`, delete `bin/` and `obj/`, then run `node tools/ci.mjs --no-scrub`.

## Working defaults

Some design questions are still open (see [Open design questions](../docs/architecture/README.md#open-design-questions)).
Code built on the recommended option carries this comment: `WORKING DEFAULT (open design question N)`. Search for it
to find every place an answer would change.

## Rules for this folder

- No real company or client names, no tenant host names, no tenant IDs or GUIDs from real environments, no real people
  in data. Fixtures and samples use fictional data only.
- Never commit a client binding patch or any tenant value.
- No em dashes or en dashes anywhere.
- Packages: well-known, exact version, MIT, Apache 2.0 or BSD, recorded in `THIRD-PARTY.md`. The few exceptions are
  named there with what they are and why they come in.
