# Build log: Enterprise Applications Governance, the next version

How the next version of Enterprise Applications Governance was designed, and how its first code core was built, over the weekend of Saturday 2026-11-21 and Sunday 2026-11-22. How the technical work went public early on Monday 2026-11-23, with the first working software after it. And how, from that Monday to Thursday 2026-11-26, it was built in waves into a web app, an MCP server and an engine that run as a demo install with fictional data. All times are US Eastern. Counts are as of about 8:45 PM on the Sunday, unless a row or a heading says otherwise. "How it is tested" gives the counts of Thursday 2026-11-26 and Friday 2026-11-27, and wave 5's counts of Saturday 2026-11-28.

AI sessions drafted, built and checked the work. The author made every decision in the decision records.

## Read this first

- **Built and tested, with no release yet.** The next version is built and tested; runs as a demo install with fictional data; no release yet. The demo install runs on a local machine and in a sandbox in the author's own Azure subscription. The rows from the weekend were written while the product was in design, so they say what it is designed to do. Anything that is not built and covered by a test is still only something the product is designed to do.
- **The platform.** The first release is designed to run in the client's own Azure subscription ([D-26][dec]). The demo install runs on Azure Functions (Flex Consumption) and Azure SQL, with Entra sign-in.
- **What runs today.** A web app (React 19 on shadcn/ui), an MCP server, and a portable engine built for .NET Framework 4.8 and .NET 10. On a local machine it runs over SQLite with a development identity. No real install exists yet. A real install's first configuration version comes from a command of the local server, never through the API; the command is tested on the SQLite store and has not run against a real install. The Azure SQL cases of the store tests need a new, empty test database. They are opt-in, and CI has no database, so it skips them. On 2026-11-28 they ran against new, empty Azure SQL test databases, and in the counted run 240 of 264 cases passed, with none failed ("How it is tested"). On 2026-12-01, on the wave 6 tree, 243 of 270 passed, again with none failed. On 2026-12-02, on the wave 7 tree, 285 of 313 passed, with none failed, and every migration, 0001 to 0011, applied from empty. On 2026-12-06, on the wave 8 tree, 287 of 316 passed, with none failed, and every migration, 0001 to 0012, applied from empty.
- **The technical work is open source under the MIT License** ([D-27][dec]): the [source](../../src/), the [product documentation](../../src/docs/), the [overview](../overview.md), the [architecture pages](../architecture/), the [step 2 design documents](../design/step2/), the [decision records](../decisions/) and the [diagrams](../diagrams/).
- **The 2021 release** is still the only release. It is a Microsoft Dataverse solution, open source under MIT since 2021 and no longer maintained. Its source is in [Solutions](../../Solutions/). It was the author's own work ([D-23][dec]).
- **"The author"** below is the product's author and owner.
- **Decision numbers** (D-01 to D-42) match the [decision records][dec]. D-21, D-34 and D-42 are not about the technical design, so they are not published. Their numbers are kept so the sequence has no gaps.

## How it is tested

These counts are from Thursday 2026-11-26. The browser suite ran on the code of the waves 4 and 4b commit. Later that day a privacy pass went over the code, with its review fixes. It edited comments, descriptions, test titles and notes, one docs check and one field name in the demo kit's scenario list, and wrote the walkthrough transcript and a generated field list again. Then the check runner and the web app checks ran again, ending at about 11:46 PM and 11:47 PM, and their counts did not move. On Friday 2026-11-27 a public pass changed wording that people and MCP clients read, not what the engine decides. The check runner ran again on the code published that day, with the same totals, and the browser suite ran again on the changed code, with the same result. The [test report](test-report-2026-11-26.md) in this folder gives the details, and its section 6 covers 2026-11-27.

| Check | What it covers | Result |
|---|---|---|
| The full check run | One command, `node tools/ci.mjs` from `src/`, run in Linux under WSL2 (the maintainers skip the scrub gate there with `--skip scrub`; a copy of this repository runs `--no-scrub`): the build, the tests, the presets, the fixtures, the replays, the dash, JSON, model and content checks, the package checks, the demo kit's tests, the browser suite's checks without a browser, the docs check and the generated files | All checks passed; the scrub gate is skipped here and runs separately before the push |
| Engine and MCP tests | The engine and the MCP server core, on .NET 10 | 1,294 of 1,294 passed |
| Azure host tests | The host: sign-in, the REST API, the MCP endpoint and the demo install | 256 passed, 1 skipped |
| Store tests | The SQLite and Azure SQL stores | 167 passed, 85 skipped: the Azure SQL cases, which need an empty test database and are opt-in, and the row store cases that the in-memory store skips |
| Engine fixtures and replays | Test cases with expected answers, and recorded engine calls replayed | 871 fixtures and 14 replays passed |
| The web app | `src/ui/harness`: lint, unit tests and both builds | Lint clean, 487 of 487 tests passed, both builds passed |
| The browser suite | Playwright, in `src/tests/e2e`, on a fresh local demo store: 23 scenario specs, one test per presenter step | 201 of 201 steps on a desktop at 1280 px and 201 of 201 on a phone at 390 px. None failed, none was skipped, and no write was skipped. All 74 side sheets of the web app and all 40 write tools were performed for real |
| The demo check | `demo check`: the preconditions of every scenario | GO for all 23 scenarios |

**Wave 5, on Saturday 2026-11-28,** after its last fix round, ran the same checks on its own code. The full check run passed. Engine and MCP tests: 1,450 of 1,450 passed (engine 1,044, MCP 406). Azure host tests: 288 passed, 1 skipped. Store tests: 175 passed, 89 skipped, for the same reasons as above. Engine fixtures and replays: 984 fixtures and 14 replays passed. The web app: lint clean, 556 of 556 tests passed, both builds passed. The browser suite, on a fresh local demo store: 214 of 214 steps at 1280 px and 214 of 214 at 390 px, with all 75 side sheets and all 41 write tools performed for real, and no write skipped. The demo check: GO for all 23 scenarios. The [test report of 2026-11-28](test-report-2026-11-28.md) in this folder gives the details of these runs and of the run against Azure SQL below, as the [test report of 2026-11-26](test-report-2026-11-26.md) does for the earlier ones.

**Wave 6, on Tuesday 2026-12-01,** after its last fix round, ran the same checks on its own code, now 22 of them with the web app's lint, unit tests and both builds in the check runner. The full check run passed. Engine and MCP tests: 1,466 of 1,466 passed (engine 1,054, MCP 412). Azure host tests: 294 passed, 1 skipped. Store tests: 178 passed, 92 skipped (the Azure SQL cases, the row store cases the in-memory store skips, and three opt-in Azure SQL measurement cases). Engine fixtures and replays: 984 fixtures and 14 replays passed. The web app: lint clean, 564 of 564 tests passed, both builds passed. The browser suite, on a fresh local demo store: 214 of 214 steps at 1280 px and 214 of 214 at 390 px, with all 75 side sheets and all 41 write tools performed for real, and no write skipped. On fresh stores the same morning, a read-only run passed 214 of 214 at each width, a read-only run on a store whose seeded estate reads 3 days old passed 214 of 214 at each width with 10 age-bound counts listed as not checkable, and a run against an older web app build stopped before its first step. The demo check: GO for all 23 scenarios. The [test report of 2026-12-01](test-report-2026-12-01.md) gives the details. Later that day, against two new Azure SQL databases deleted after the run, the store suite passed 243 of 270 cases with none failed and 27 skipped, and the three measurement cases ran once (section 5 of the report). Their numbers are indicative: row-level security added about 0.5 ms of worker time and 24 logical reads per engine call; a bootstrap of Balanced wrote 735 store key rows; and a planned failover returned error 40613, which the retries cover, and, at the moment the connection broke, error number 0, which they do not, so one read failed through to its caller.

**Wave 7, on Wednesday 2026-12-02,** after its last fix round, ran the same checks on its own code. The full check run passed. Engine and MCP tests: 1,876 of 1,876 passed (engine 1,438, MCP 438). Azure host tests: 307 passed, 1 skipped. Store tests: 210 passed, 103 skipped (the Azure SQL cases, the row store cases the in-memory store skips, and four opt-in Azure SQL cases: three measurement cases and the collation witness). Engine fixtures and replays: 992 fixtures and 14 replays passed. The web app: lint clean, 607 of 607 tests passed, both builds passed. The browser suite, on a fresh local demo store: 215 of 215 steps at 1280 px and 215 of 215 at 390 px, with all 75 side sheets and all 41 write tools performed for real, no write skipped, and 0 issues at every step's end for two WCAG 2.2 rules, label in name and target size (a check of two rules, not a conformance claim). On fresh stores the same morning, a read-only run passed 215 of 215 at each width, and a read-only run on a store made 3 days ago, whose estate, director's rows and engine stamps all read 3 days old, passed 215 of 215 at each width with 10 age-bound counts listed as not checkable. The demo check: GO for all 23 scenarios. At midday, against a new Azure SQL database deleted after the run, the store suite passed 285 of 313 cases with none failed and 28 skipped, the first run on SQL Server of migration 0011, the promoted column reads, the retry rule's live cases and the escape of a key that ends in a space. A planned failover with the new retry rule ran the same afternoon (no operation of the store with the retry rule failed through, 0 of 292), and a second row-level security measurement, with the same estate size in each phase, ran on 2026-12-04 (no measurable cost per call at that size); both are one run each, indicative only. The same run read three SQL Server collations that ignore case and accents for the engine's reserved key check; the check took up the 22 letter readings it missed, and 18 marks that repeat the character before them are carried. The [test report of 2026-12-02](test-report-2026-12-02.md) gives the details.

**Wave 8, on Sunday 2026-12-06,** after its two review rounds and the security fixes, ran the same checks on its own code. The full check run passed. Engine and MCP tests: 1,916 of 1,916 passed. Azure host tests: 310 passed, 1 skipped. Store tests: 211 passed, 105 skipped (77 Azure SQL cases, 24 row store cases the in-memory store skips, and four opt-in Azure SQL cases: three measurement cases and the collation witness). Engine fixtures and replays: 1,001 fixtures and 14 replays passed. The web app: lint clean, 663 of 663 tests passed, both builds passed. The demo kit: 73 of 73. The browser suite, on a fresh local demo store: 228 of 228 steps at 1280 px and 228 of 228 at 390 px, with all 75 side sheets and all 41 write tools performed for real, no write skipped, and 0 issues at every step's end for two WCAG 2.2 rules, label in name and target size (a check of two rules, not a conformance claim). On a second fresh store the same night, a read-only run passed 228 of 228 at each width with nothing listed as not checkable, and the accessibility sweep of every page, the Reporting page and the health board among them, at both widths and cross-checked with axe-core, found 0 issues in 1,254 checks. The demo check: GO for all 25 scenarios. In the night, against a new Azure SQL database deleted after the run, the store suite passed 287 of 316 cases with none failed and 29 skipped, and migrations 0001 to 0012 applied from empty, the first run on SQL Server of the state snapshot's append-only ledger table. The [test report of 2026-12-06](test-report-2026-12-06.md) gives the details.

**Wave 9, on the evening of Sunday 2026-12-06,** after its security review and fixes, ran the same checks on its own code, now 23 of them with the new `infra` check of the Azure templates. The full check run passed, the scrub gate run on its own. Engine and MCP tests: 1,947 of 1,947 passed. Azure host tests: 311 passed, 1 skipped. Store tests: 211 passed, 105 skipped, for the same reasons as in wave 8. The Azure templates: the Bicep build clean and 9 of 9 structure tests passed. Engine fixtures and replays: 1,004 fixtures and 14 replays passed. The web app: lint clean, 696 of 696 tests passed, both builds passed. The demo kit: 74 of 74. The browser suite, on a fresh local demo store: 234 of 234 steps at 1280 px and 234 of 234 at 390 px, with all 79 side sheets and all 45 write tools performed for real, no write skipped, and 0 issues at every step's end for two WCAG 2.2 rules, label in name and target size (a check of two rules, not a conformance claim), and for the new product rule that no table scrolls sideways at 1024 px or wider. On a second fresh store the same evening, a read-only run passed 234 of 234 at each width with nothing listed as not checkable, and the accessibility sweep of every page at both widths, with the new product rule and cross-checked with axe-core, found 0 issues in 1,280 checks. The demo check: GO for all 25 scenarios. The same day, against a new Azure SQL database deleted after the run, migrations 0001 to 0013 applied from empty and the store suite passed 286 of 316 cases, with 29 skipped and 1 failed: a stale assertion that pinned the schema version to 12, not a store fault, since fixed and not run again live. The [test report of 2026-12-06b](test-report-2026-12-06b.md) gives the details.

**Wave 12, on Wednesday 2026-12-16,** ran the same checks on its own code, 22 of 23 with the scrub gate run on its own. The full check run passed. Engine and MCP tests: 1,976 of 1,976 passed. Azure host tests: 363 passed, 1 skipped. Store tests: 234 passed, 120 skipped, and 324 of 354 passed with none failed against a new Azure SQL database, migrations 0001 to 0015 from empty. The browser suite: 236 of 236 steps at both widths. The [test report of 2026-12-16](test-report-2026-12-16.md) has the runs; waves 10 and 11 are in [What works today](../../src/adapters/azure/STATUS.md).

**The store tests against Azure SQL, on Saturday 2026-11-28.** In the counted run, the store suite ran against a new, empty Azure SQL Database, which was deleted after the run. Every migration, 0001 to 0010, applied from empty, and 240 of 264 cases passed, none failed, and 24 were skipped: 23 cases of the in-memory store that do not apply to it, and one Azure SQL case that needs a database of its own. Two earlier attempts each had a new, empty database of their own, deleted the same way. The first stopped before any test ran, on a fault in the script that set up the run. The second ran every case and found one fault, in a test: it wrote live configuration rows outside an activation, which the database's row-level security refuses, so 4 cases failed. The test was fixed before the counted run ([the Azure SQL scripts](../../src/adapters/azure/sql/README.md), and section 5 of the [test report of 2026-11-28](test-report-2026-11-28.md)). No real install exists.

This repository's CI runs the same full check run on every push, on Windows, where the .NET Framework 4.8 tests run too, with `--no-scrub`: it skips the scrub gate, whose terms are not public, and runs the content check as for a copy without the maintainers' source pointers file. Since wave 6 it also runs the web app's lint, unit tests and both builds. The browser suite needs a running demo server and a browser, so it does not run there. Its results are in the test report.

## 1. Timeline

### Saturday 2026-11-21

| Time | What happened |
|---|---|
| About 4:30 PM | Work on the next version starts. A first research pass covers the 2021 release and Microsoft's governance and ALM tools. |
| About 6:00 PM | The research pass ends with a synthesis, checked by a completeness critic. |
| By 6:41 PM | A first plan, an upgrade of the 2021 release, is put on hold. The author chooses a clean, design-first rebuild: first the problems and the Microsoft fit, then the design, then the build. |
| 6:51 to 7:00 PM | Research notes on the problems, the fit with Microsoft's tools, and the interface options. |
| 7:14 to 7:28 PM | Three diagram style samples: a hub, layers, and "who asks what". |
| Shortly before 7:21 PM | [D-01][dec]: the product is an operating model plus a product. A playbook, guidelines, processes and an engine bring the business, IT, AI builders, citizen developers, the PMO, change control and architects together. It is designed never to rebuild what a Microsoft tool already does, and to link to that tool or listen to it instead. |
| 7:21 PM | The problems and fit study, draft 1. |
| 7:21 to 7:41 PM | [D-02][dec]: people and AI clients use the product through MCP first. [D-03][dec]: the change gate (record, flag, advise or enforce) is left open, chosen per client through configuration. [D-04][dec]: the diagrams use all three sample styles, in one palette. |
| 7:36 PM | Research notes on the operating model and on overlap with Microsoft's tools. |
| About 9:10 PM | [D-05][dec]: the product needs a name, not a version label. Until it has one, text says "the product". |
| About 9:23 PM | [D-06][dec]: risk tiers are configuration. Three are designed to ship by default, and a client can have any number. Nothing is hardcoded. [D-07][dec]: decision rights are configuration too, with ready-made presets to start from. |
| About 9:26 PM | [D-08][dec]: change management is built in by default, or linked to the client's own change tool. |
| About 10:25 PM | [D-09][dec]: the product can have its own MCP server. |
| About 10:27 PM | [D-10][dec]: every rule is configuration, and the engine is code. AI is designed to make configuration changes on an admin's instruction. Nobody edits rules by hand. |
| About 10:29 PM | [D-11][dec]: the product is designed to give people its roles only through Entra groups. |
| About 10:37 PM | [D-12][dec]: planning tools are linked, Azure DevOps first, plus Planner and GitHub. The product is designed never to track work itself. [D-13][dec]: change windows are designed to be recorded and flagged, with planned changes on the timeline. [D-14][dec] leaves the AI lead role open for discussion. |
| 10:40 PM | Research note on MCP and Copilot options, checked on Microsoft Learn. |
| About 10:58 PM | [D-15][dec]: no scheduled copy of Microsoft's inventory. An on-demand gap check instead. |
| About 10:59 PM | [D-16][dec]: no Copilot or Teams agent. The product is designed for MCP clients, the app and approval cards. Claude Code is the reference client. |
| About 11:01 PM | [D-17][dec]: the product is designed to require, link and track documentation. People's own AI tools write it. |
| About 11:04 PM | [D-18][dec]: modern pages are the core interface: Overview, Application 360, the dependency map and the timeline. Classic forms are not the main experience. |
| About 11:06 PM | [D-19][dec]: the product is designed never to build pipelines. It is designed to map them, record deployments and offer copy-paste steps. |
| About 11:08 PM | [D-20][dec]: an AI lead role is designed to ship in the default configuration, configurable per client. This settles D-14. |
| 11:14 PM | The problems and fit study, draft 2. |
| 11:35 PM | The author steps away for about 18 hours, with short check-ins overnight. The AI sessions keep working under written rules (section 5.3). |
| Late evening to about 12:10 AM | A Microsoft news sweep: six research notes. Twelve corrections to Microsoft facts are recorded and applied. |

### Sunday 2026-11-22, overnight

| Time | What happened |
|---|---|
| About 12:05 AM | [D-22][dec]: the platform is chosen by what the product needs and what it costs to run, not by the 2021 release. The product needs a secure data store with managed access, not Power Apps. The licensing facts are checked on Microsoft Learn. |
| About 12:40 AM | The step 2 logical design starts, written for both possible data stores. |
| About 12:50 AM | [D-23][dec]: the author confirms that the 2021 release and its name are the author's own work. |
| About 12:58 AM | The foundation study is complete. It compares Dataverse with a database in the client's own Azure on the author's two tests, running cost and admin effort, with security a must. Three independent AI judges rank the client's own Azure first. The author decides later. |
| About 1:18 AM | The step 2 logical design is finished: glossary, configuration model, logical data model, 11 processes, the MCP tool surface, a portable engine and a security model. A critic finds 16 internal conflicts and 23 questions. 17 questions become working defaults, and 6 stay open design questions. |
| About 1:48 AM | The systems map's first Visio set: the product in the middle and Microsoft's tools around it, 105 diagram pages. |
| About 2:13 AM | Visio batch 1: the two foundation options, the naming diagram, and two overview diagrams, a value stream and an ecosystem hub. |
| About 2:30 AM | The solution code starts, offline, from the step 2 design. |
| About 3:52 AM | Visio batch 2: six step 2 diagrams (18 pages) and a naming diagram. |
| About 4:00 AM | Code build 1: 958 of 958 tests pass. |
| About 5:25 AM | Code build 2: 11 of 11 checks pass. |
| About 6:53 AM | The systems map's text generator is fixed: none of its 6,859 text pieces is cut mid-sentence. |
| About 7:14 AM | Code build 3: 13 of 13 checks pass. |
| About 8:45 AM | Code build 4: 14 of 14 checks pass. The review finds no path for an AI to approve, accept or activate. |
| About 9:13 AM | All 16 systems map diagrams are rebuilt in Visio, every connector glued. The final picture critic passes. |
| About 10:01 AM | The systems map is closed: 98 views, 105 images, 1,557 internal links, scrub clean. |
| About 12:12 PM | Code build 5: 15 of 15 checks pass. The MCP security review passes. Seventeen adversarial probes find older gaps in the write guard. |
| About 1:50 PM | Code build 6: the write guard is hardened, then attacked with 108 probes. It holds on 90. No probe gets an AI to approve, accept or activate. 16 of the 18 breaks are fixed, and 2 stay open as design questions. |
| About 2:25 PM | Code build 7 and a design reconciliation: the code's proposals (57 reason codes, 20 data model items) are folded back into the design documents, marked as proposals. |
| About 3:05 PM | Code build 8: a scripted walkthrough in eight steps, with fictional people. In step 4 the AI tries to approve three ways and is refused each time. |

### Sunday 2026-11-22, evening

| Time | What happened |
|---|---|
| About 5:50 PM | [D-24][dec]: the code stays private until the main design choices are settled. D-27 replaces this at 8:25 PM. |
| About 6:00 PM | [D-25][dec]: the technical reference lives in this repository: an overview, the Microsoft fit, the architecture pages and one decision record per decision. |
| About 6:10 PM | [D-26][dec]: the first release is designed to run in the client's own Azure subscription. Most of the people it is designed for are owners and reviewers, not builders, and the product is designed so they need no Power Platform license for it. It is designed so that nothing locks it to one platform and the data stays in the client's subscription. The engine stays a portable library, so a Dataverse edition could come later without a rewrite. |
| 8:17 PM | First commit of the working repository: 1,894 files. |
| About 8:25 PM | [D-27][dec]: the technical work is public under the MIT License: the code after a public pass, design documents written for readers, the decision records, the diagrams and this log. Internal notes, goals and plans are not published. This supersedes D-24. |
| About 8:28 PM | [D-28][dec]: the core idea is governing AI development of the apps. The product is designed to enable AI development, not to slow it down. One playbook has an organization track and an IT track, and it opens by naming the old ways of working to avoid. The product's own MCP server is designed so the AI builder can ask the governance questions while it builds. Application portfolio management stays as the record underneath. |
| About 8:30 PM | The platform decision is carried into the design documents, each change marked, not rewritten. |
| About 8:45 PM | The author confirms D-27. The public pass makes the technical files public-grade and writes one public decision record per decision, for the author to review and push. [D-29][dec] changes who pushes at about 11:15 PM. |

### Sunday 2026-11-22, late evening, and Monday 2026-11-23, early morning

| Time | What happened |
|---|---|
| About 11:15 PM | [D-29][dec]: the author decides that an AI session, not the author, commits and pushes. The AI session working in the product's workspace pushes both repositories, the private backup and this one, and it pushes this one only after the final checks pass. There is never a force push, and history is never rewritten. The license line becomes "Copyright (c) 2021-2026 crmvet". |
| By 11:17 PM | The two tracks of D-28 are written, as drafts: chapter 0 on governing AI development of the apps, chapter 17 on the old paradigms and how not to slide back, chapters 18 to 22, and guidelines G21 to G24. |
| 11:17 PM | The working repository is committed and pushed to a private GitHub repository, as a backup. A check confirms that no sensitive files reached it. |
| By 11:23 PM | [D-30][dec]: for about sixteen hours, an AI session builds and publishes within fixed limits: no sign-in as a person, so nothing is deployed to Azure; no release or version tag; nothing private in public. |
| Monday 12:25 AM | Commit `4faba8f` changes 1,460 files in this repository. It adds 1,458 of them: the code, the playbook with 23 chapters and 24 numbered guidelines, the technical design, decision records D-01 to D-28, the architecture pages, the diagrams with their Visio source, this build log and the public CI. It also updates the license line and the README. |
| Monday, about 12:26 AM | `4faba8f` is pushed after the final checks pass: the scan for private material is clean on the files and on the commit range, 1,734 of 1,734 tests pass on a fresh copy, 0 of 1,445 links are broken, a privacy search is clean, and an independent re-check agrees. The GitHub Actions CI run (45117742107) succeeds. |
| Monday 12:30 AM | Commit `60a08bc` adds the decision records [D-29][dec] and [D-30][dec]. The CI run (45118242078) succeeds. |
| Monday 12:51 AM | Commit `f68a0ef` updates this build log with D-29, D-30 and the first public pushes. |
| Monday 1:00 AM | Commit `79a1b22` publishes seven more systems map pages, rebuilt, with their Visio source. The other pages in their three sets now carry the platform line of [D-26][dec]. |
| Monday 2:12 to 2:22 AM | Working software under [D-30][dec]. Commit `2c5c227` adds an early Azure adapter: a host with the MCP endpoint and a read API over the engine, SQLite and Azure SQL stores, an Azure Functions wrapper and an azd template. Commits `629a35d` and `055d445` fix two details of the CI build. Nothing is deployed. |
| Monday 5:06 AM | Commit `cffb7da` adds the web app with its four read-only pages on the product's own API, the approval runner's routes with a Power Automate flow template, and directory reads on behalf of the signed-in admin, tested against recorded, fictional responses. It runs end to end on one machine over SQLite with a development identity. Tests: engine and MCP core 1,782 of 1,782, Azure host 141 of 141, Azure stores 102 passed and 48 skipped (39 Azure SQL cases that need a test database, and 9 cases that only the row stores support), web app 49 of 49. Nothing is deployed. |

### Monday 2026-11-23, afternoon and evening

| Time | What happened |
|---|---|
| 1:52 PM | Commit `746c2ef` adds [D-31][dec]: the product's name is Enterprise Applications Governance. Public text always uses the full name, and "EAGov" is only for technical keys. The code keeps its placeholder names until a rename of its own. |
| 2:21 PM | Commit `48d8a06` brings the reader documents' status lines, screenshots and counts up to date. |
| 3:01 PM | Commit `74376c7`. The engine gains approvals that need several answers, and approval expiry. The Azure adapter gains store keys that the database enforces, request limits per signed-in caller, security headers, structured logging, and retries for transient Azure SQL failures. The setup and admin guides grow to seven and four. Tests: engine and MCP core 1,813 passed, Azure adapter 194 of 194, stores 138 passed and 72 skipped, engine fixtures 617, replays 14. Nothing is deployed. |
| By 3:07 PM | The sixteen-hour window of [D-30][dec] closes. |
| 6:07 PM | Commit `856edc2`, [D-32][dec]: the author asks whether the interface was designed and what it is built on, and chooses shadcn/ui if nothing is better. The four pages move from Fluent UI to shadcn/ui (React 19, Radix primitives, Tailwind CSS 4, lucide icons) on the same Academy palette, light only. Three AI agents port the pages and the shell in parallel on a shared foundation. The type check, the 49 unit tests, the package check, the accessibility check at 1280 px and 390 px and the screenshots pass. |
| 6:31 PM | Commit `44ee6e0`, [D-33][dec]: to see the product in a sandbox subscription before the bootstrap route exists, the author chooses a demo install now and the real bootstrap next. The web app gets a demo switch and badge, and the seed command an environment named Demo. The local checks move into Linux under WSL2, where every check passes. |
| 6:44 PM | Commit `74b335d`, [D-35][dec]: the author asks whether the pages can look close to Microsoft's own screens. Three looks of the same pages are rendered side by side, and the author chooses Fluent 2's shape and colors, with navy text. The header now shows the product's name. The accessibility check passes on every page at both widths. |
| 7:13 PM | Commit `0ab5d42` adds the stub of D-34, which is not published, and keeps LF line endings for shell scripts. |
| 8:39 PM | A fix for the first demo install, in a sandbox in the author's own Azure subscription. Its first deployment to a real Azure SQL database had stopped in the row-level security script, because Azure SQL refuses two enabled security policies on one table. The fix makes one policy with every filter and block predicate, and a new test checks that the scripts create exactly one. |
| 9:22 PM | The applications list becomes a register: search by name or purpose, filters for stage, tier, kind and portfolio with counts, sort, and the filters kept in the address. The fictional demo estate grows to 696 rows. |
| By 10:16 PM | After the first demo of the sandbox install, the author finds that the web app does not show the use cases the design describes. [D-36][dec]: the web app acts. People do their work in it, and the engine checks every write from it as it checks an AI client's. [D-37][dec]: data places become business data domains, configured per install and mapped to technical locations of any vendor. [D-38][dec]: a person answers an approval on the decision page, and Teams and Outlook messages are designed to link to it. [D-39][dec]: a demo install switches roles with a demo-only persona switch. [D-40][dec]: self-approval stays as the Balanced preset has it. A map of every use case to the screens it needs, and a screen design, are written down. |

### Tuesday 2026-11-24

From here the build runs in waves. Each wave is a set of use cases, built across the engine, the tools and the screens, then checked, reviewed and fixed before it is committed to the private working repository. Waves 1 to 4b reach this repository together, in one public pass on the Thursday.

| Time | What happened |
|---|---|
| 1:31 AM | The data taxonomy design of D-37 is written down, with nine detail questions. [D-41][dec] settles them: a data use that a "never" rule forbids is refused when it is saved, for people and AI clients alike, and the other details follow the design's recommendations. |
| 5:33 AM | Wave 1 is committed: the web app acts ([D-36][dec]). A signed-in person proposes, answers and records through the same operations an AI client uses. A person answers an approval on the decision page ([D-38][dec]), through a tool served only to a person, never to an AI client. A demo-only persona switch covers 14 fictional personas ([D-39][dec]). Self-approval follows the Balanced preset as it stands ([D-40][dec]). New pages: My work, Approvals, the decision page, the intake wizard, Owners, Reviews, Changes and the record pages, each acting through a side sheet that shows the engine's answer. A security review's findings are fixed before the commit. Checks: every check passes in Linux under WSL2, and the web app's 144 tests pass. |
| By 6:38 AM | The sandbox's demo install is rebuilt on wave 1, with the persona switch. A read-only browser walk over its data passes My work for all 14 personas, and Approvals, a decision page, intake, owners, reviews and changes, at 1280 px and 390 px. The walk shows that some pages make hundreds of database round trips, which is slow over a long network path. Wave 4 batches those reads. |
| 2:31 PM | Wave 2 is committed: accepted decisions take effect. When a decision is accepted, the engine changes its record in the same transaction, with one audit entry: owners, tier, autonomy and stage change, an accepted intake registers the application, and an authorized change is scheduled. Reviews complete and changes close, both served only to a person. Records get numbers. Before a person answers, the page asks the engine who may answer and which rule refuses. New screens: the Application 360 panels, Deployments, Places, AI activity, Audit, Agents, the Demo guide, the decision log, Documents, Portfolios, Demand, Retirement, the gap check and Search. On a demo install, Claude Code may act for a persona on the MCP endpoint, under every AI rule, stamped "Claude Code, demo operator". Checks: every check passes, with 734 engine fixtures and 14 replays, and the web app's 276 tests pass. |
| 4:34 PM | The sandbox's demo install is rebuilt on wave 2. |

### Wednesday 2026-11-25

| Time | What happened |
|---|---|
| 3:59 AM | Wave 3 is committed: the data taxonomy ([D-37][dec], [D-41][dec]). Business data domains sit in a tree with owners at any level, with classifications, technical locations from any vendor, mappings, and the data uses of each application, on a new Azure SQL migration. Ten data tools, among them `check_data_use`, which tells an AI builder before it builds whether a use needs a decision or breaks a never rule. New screens: Data (domains, locations, mapping, uses and gaps), four data record pages, the Data panel of Application 360, Configuration with a draft builder, Roles and access, Guidelines, Measures and Admin. The daily due-state refresh is built: a timer in the Functions app, and Run now for a platform admin. The demo gains the data rows, a data governance lead and a second configuration admin. QA, three reviews and two fix rounds come before the commit. Checks: every check passes, with 863 engine fixtures; the web app's 400 tests pass; the scrub and dash checks are clean. |
| During the day | The sandbox's demo install is rebuilt on wave 3. Wave 4 starts with teams and committees: two new reads, a Teams page and a page per team. Each shows who is in the team, which product role it holds, which decisions it answers, which applications it supports and what waits on it now. Committees and support teams are worked out from the groups the install already knows, and membership stays in Entra. |
| During the day | Wave 4 batches the heaviest reads by key set. On a generated estate of 2,000 fictional applications, the overview's summary makes 22 database reads instead of 27,099, and tests hold each heavy read under a ceiling. |
| During the day | Wave 4 adds the demo kit, one command each: `demo local up` starts a local demo on a fresh store, `demo refresh` asks expired story approvals again, `demo check` gives go or no-go for every scenario, and `demo play` plays a scenario in a visible browser with captions and can record it. `demo sandbox rebuild` is designed to rebuild a demo install on Azure step by step; its dry run, which prints every step and runs nothing, is tested. It adds the scenarios and presenter scripts: a catalog, one script per scenario with an ID for every step, runs of 5, 15 and 45 minutes, seven role tracks, the exact Claude Code prompts and a one-page cheat sheet. It adds the Playwright browser suite: one spec per scenario and one test per presenter step with the same ID, on a desktop at 1280 px and a phone at 390 px, with a screenshot per step and a read-only mode. It drives the installed Chrome and downloads no browser. And it adds the product documentation in `src/docs`: concepts, a guide per role, the admin and install guides, Claude Code and MCP, the REST API and testing, checked against the code. |
| Later in the day | Wave 4's QA walks, its product, security and docs claims reviews, and two fix rounds. A new scenario plays the everyday records that no scenario showed yet, and the bugs it finds are fixed. |
| Late in the day | Wave 4b starts. The author asks for the web app's actions that no scenario shows to be demoed and tested too, and the goal becomes every write action the web app offers. A new scenario plays every other action: drafts, answers, rules and records. A seventeenth fictional persona joins, so an approval shown on stage is not a self-approval. The gap check runs in a demo, over a fictional inventory. The new steps find product bugs, which are fixed: a data move whose mapping would collide is refused instead of failing, and withdrawing a draft application withdraws its ownership decision. |

### Thursday 2026-11-26

| Time | What happened |
|---|---|
| Early morning | Wave 4b's two fix rounds. Coverage is now counted per side sheet: a check holds each of the web app's 74 side sheets to a presenter step whose test performs it, and at run time a write counts only when the page sent it for real and it was answered. A withdrawn draft location now frees its external ID, with Azure SQL migration 0009 (schema version 9). |
| 6:04 AM | Waves 4 and 4b are committed to the private working repository, after a second verify round on a fresh store. Every check passes, and the browser suite passes 201 of 201 steps at each width ("How it is tested"). The public decision records D-36 to D-41 are written, with a stub for D-42, which is not published. |
| After the commit | The public pass of waves 1 to 4b for this repository: the decision records, this log, the test report, the reader documents, a privacy pass of the source, and the final checks (scrub, privacy, build, license and links) before the push. There is no release and no version tag. |

### Friday 2026-11-27

| Time | What happened |
|---|---|
| During the day | Wave 5 is built: the parts of the design that need no tenant. A rejection of the decision a submit opened sends an intake or change request back to its draft, and discards a configuration draft, so the person revises and submits again. When an owner can no longer act (a confirmed leave date has come, or the account is disabled or deleted), each open request that asks only them by name or through an owner role is canceled and asked again of the deputy or another holder who can act, and their own answer to such a request is refused; a consent and a product role request never move, and a request nobody else can answer stays open. Linked change mode runs per portfolio: the change tool's step reports a change's authorization through the record endpoint, or a person who holds an attester role attests it on the change page, with one new tool served only to a person. Accepting a tier decision, or an intake that registers an application, opens the reviews the tier answers name. Four-tier and two-tier configurations run in the tests. Two evidence link kinds, for Microsoft Defender findings and Microsoft Purview Audit records, join the default configuration. A second official MCP SDK client, the TypeScript one, checks the MCP endpoint. The engine's bootstrap takes the client binding patch, and the engine's upgrade compare and upgrade draft are built. The local server's install commands did not call them yet. Three decision record titles are reworded to say no more than the tests show ([decision records][dec]). |

### Saturday 2026-11-28

| Time | What happened |
|---|---|
| During the day | Wave 5's fix rounds, on the findings of its reviews and verify rounds. The local server's `bootstrap` command passes the client binding patch to the engine's bootstrap and records who ran it, and `upgrade-configuration` has the engine propose the upgrade draft; both are tested on the SQLite store and have not run against a real install. Only the admin a configuration draft names may revise it, and a recorded idempotency key answers only the caller that recorded it. The change page offers the attestation only to a person the engine would let attest. The demo kit seeds the fictional estate with its dates moved by whole days to the demo day, so a store made on a later day reads as the scenarios expect; a store used days after it was made still ages. The browser suite passes 214 of 214 steps at each width ("How it is tested"). |
| Evening | The store tests run against Azure SQL for the first time, on new, empty databases, one per run, each deleted after its run. The first attempt stops before any test, on a fault in the script that sets up the run. The first full run finds one fault, in a test, and 4 cases fail. After the fix, a run on another new database applies every migration from empty, and 240 of 264 cases pass, with none failed ("How it is tested"). |

### Monday 2026-11-30 and Tuesday 2026-12-01

| Time | What happened |
|---|---|
| Monday evening to Tuesday morning | Wave 6 is built: the rest of what needs no tenant. The demo kit's shown output names nothing of the install, and its deploy step builds the web app; the browser suite stops before it plays a web app of another build. The read-only suite reads the store's age, so a store whose seeded estate reads a few days old passes, with the age-bound counts listed as not checkable. A deployment record's key is the caller's own, and the reserved key forms are refused in every reading the check makes. One item's store conflict in the daily refresh fails that item alone. The demo seed tells one story in time: version 1 of the configuration is published on a fictional install day, and history from before it reads "No version stamp (seeded data)". Lines on the AI activity, approvals, Application 360 and Demo guide pages say no more than the tests show. The check runner runs the web app's checks. Three opt-in Azure SQL measurement cases are ready to run. Five fix rounds settle the reviews' findings, and the checks pass ("How it is tested"). |

### Wednesday 2026-12-02

| Time | What happened |
|---|---|
| Overnight to morning | Wave 7 is built: the items wave 6 carried that need no tenant. For a component it matches, the gap check compares the owner the inventory lists with the register's owners and keeps only whether they differ and when it compared. Migration 0011 promotes columns the Azure SQL store reads by, the store retries a broken connection, and it escapes a key that ends in a space. Two WCAG 2.2 rules, label in name and target size, are checked by script on every page and at the end of every browser suite step. Two fix rounds settle the reviews' findings, and the checks pass ("How it is tested"). |
| About 12:05 to 12:25 PM | The store tests run against a new Azure SQL database, deleted after the run: migrations 0001 to 0011 apply from empty, and 285 of 313 cases pass, with none failed. The same run reads three SQL Server collations for the engine's reserved key check ([the test report of 2026-12-02](test-report-2026-12-02.md), section 5). |
| Afternoon | The engine's reserved key check takes up the 22 letter readings the collations showed it missed, and the check runner passes again on that tree. |

### Saturday 2026-12-05 and Sunday 2026-12-06

| Time | What happened |
|---|---|
| Saturday evening to early Sunday | Wave 8 is built: a daily state snapshot (counts only, written only by the engine, migration 0012), the Reporting page (`get_reporting`), six months of fictional history in the demo, and the health board (`get_health`). Two new demo scenarios, S-24 and S-25, and an accepted ownership decision now moves the open approvals of that owner role to its new holder. Two review rounds and a security review settle their findings. |
| About 12:49 to 1:32 AM Sunday | The store tests run against a new Azure SQL database, deleted after the run: migrations 0001 to 0012 apply from empty, and 287 of 316 cases pass, with none failed ([the test report of 2026-12-06](test-report-2026-12-06.md), section 5). |
| About 2:32 to 3:15 AM Sunday | The full check run passes, and on a fresh local demo store the browser suite passes 228 of 228 steps at each width ([the test report of 2026-12-06](test-report-2026-12-06.md)). |
| Sunday afternoon and evening | Wave 9 is built: the wide tables fit at 1280 pixels, the Timeline draws its lane groups on the first load, a pending approval request can be handed to another holder of the same role, a person can be asked to fix one item of the health board (migration 0013), a team can have a lead, and the Azure templates bind a custom domain. Migrations 0001 to 0013 apply from empty on a new Azure SQL database, deleted after the run ([the test report of 2026-12-06b](test-report-2026-12-06b.md), section 5). |
| About 6:40 to 7:25 PM Sunday | After the security fixes, the full check run passes, and on a fresh local demo store the browser suite passes 234 of 234 steps at each width ([the test report of 2026-12-06b](test-report-2026-12-06b.md)). |

## 2. What the design produced

### 2.1 Design documents

| Document | What it holds |
|---|---|
| Problems and fit study | The problems the product is meant to solve, and how it fits next to Microsoft's tools. A final version after two drafts. |
| Step 2 logical design, seven documents | Glossary and entities, the configuration model, the logical data model, 11 processes, the MCP tool surface, the engine and the security model. Written for both possible data stores, so the platform choice did not mean redoing it. |
| Step 2 working defaults | The 16 internal conflicts settled, the 17 questions adopted as working defaults, and the 6 open design questions. |
| Technical reference for readers | The overview, the Microsoft fit, and the architecture pages: configuration and presets, the data model, one page per process, the MCP tools, sign-in and security, the rules engine and the screens. |
| Use case map and screen design | Written on the Monday night, after D-36: every use case of the 11 processes mapped to the screens it needs. They are working files and are not published. The [screens page](../architecture/screens.md) describes the screens for readers. |
| Data taxonomy design | Written overnight into the Tuesday, for D-37: three approaches weighed, and nine detail questions, each with options and a recommendation. D-41 answered them. It is a working file and is not published. The records [D-37][dec] and [D-41][dec] give its choices, and the [data taxonomy page](../architecture/data-taxonomy.md) describes the design as built. |
| Decision records | One per decision, D-01 to D-42, each with its context, options, choice and reasons. D-21, D-34 and D-42 are not published. |
| Research notes | 24 notes at the first commit (8:17 PM), on Microsoft's tools, MCP and Copilot options, a Microsoft news sweep and a foundation study. Two more followed that evening, on governing AI development and the playbook outline. They are working files and are not published. Public documents cite Microsoft Learn directly. |

### 2.2 Diagrams

Every diagram starts as a layout file. A build script draws it in Visio. Counts are Visio pages.

| Set | Visio files | Pages |
|---|---|---|
| Systems map: the product in the middle and Microsoft's tools around it | 16 | 105 |
| Step 2 design: configuration, data model, processes, MCP and identity, engine, security | 6 | 18 |
| Foundation options: two platform options side by side | 1 | 2 |
| Overview diagrams: value stream and ecosystem hub | 2 | 2 |
| Naming architecture: the places the product name appears | 1 | 1 |
| **Total** | **26** | **128** |

How the diagrams were made:

- Each diagram starts as a layout file with a browser preview.
- A build script draws it in Visio, one diagram at a time. It glues every connector, checks the routes and exports a picture.
- A critic checks every picture. Fixes go back into the layout file, and the diagram is rebuilt.
- Before a rebuilt set replaced the old one, 124 files were backed up.

The public diagrams, with their Visio source, are in [docs/diagrams](../diagrams/). Microsoft's product icons stay under Microsoft's terms, not the MIT License.

## 3. The code

This section first describes the code as of the Sunday evening: an offline core on a developer machine, with fictional data. The Monday rows in section 1 add the Azure adapter and the web app, and the rows from the Tuesday to the Thursday add the waves. The table at the end of this section says what the code holds on Thursday 2026-11-26. The pass counts come only from runs that happened, with their times. The names in the code still use the placeholder "Product". [D-31][dec] chose the name on the Monday, and the rename is planned as a change of its own.

| Module or asset | Status | What it is | Size or tests |
|---|---|---|---|
| Product.Engine.Core | exists | The rules engine library: contracts, reason codes, the engine operations, and the write guard every write passes | 450 tests on .NET 10 and 450 on .NET Framework 4.8 (run 2:13 PM) |
| Product.Engine.Configuration | exists | Preset readers, the snapshot compiler, 44 validation rules, configuration activation and the first-version setup | 313 tests on each runtime (run 2:13 PM) |
| Product.Engine.Runtime | exists | Storage ports, the snapshot cache, and one call per product operation in one transaction | 54 tests on each runtime (run 2:13 PM) |
| Product.Engine.Testing | exists | The fixture runner, 11 design invariants as generated tests, and a replay tool | Used by the test runs |
| Product.Engine.Cli | exists | Command line: validate, build presets, run fixtures, replay | Used by the checks |
| Product.Mcp.Core | exists | The MCP server core: 50 first-release tools, run in one process on an in-memory store | 99 tests on .NET 10 (run 2:13 PM); 100 with the walkthrough test (build 8) |
| Product.Mcp.Testing | exists | The mock sign-in and test doubles, kept out of the production code | Used by the tests |
| MCP tool contracts | exists | Input and output schemas for 51 tools | Every schema compiles |
| Configuration schema and presets | exists | Four full presets (Balanced, Starter, Regulated, a Microsoft CoE baseline) and three overlays | 22 preset choices, 0 errors |
| Logical model | exists | A machine-readable data model, plus generators for draft physical schemas | 75 entities: 66 for the first release, 4 proposals and 5 kept for later |
| Fixtures | exists | Test cases with expected answers | 611 passed (run 2:13 PM), plus 14 replay records |
| Page designs | exists | Overview, Application 360, dependency map and timeline, in a local React and shadcn/ui preview with made-up data | Checked at 1280 px and 390 px |
| Playbook and guidelines | exists | 16 playbook chapters, 11 processes, 20 numbered guidelines (2 retired) | Drafts. The two tracks of D-28 were not written yet at 8:45 PM. By 11:17 PM there were 23 chapters (0 to 22) and 24 numbered guidelines (2 retired), all drafts |
| Pipeline record step samples | exists | Azure DevOps, GitHub Actions and a Power Platform Pipelines extension flow | 33 of 33 tests (run 11:57 AM) |
| Setup and admin guides | exists | Five skeletons, 40 Microsoft Learn links, each with its check date | Skeletons |
| The registration effect | designed | Not built on the Sunday. The walkthrough marks it as a stand-in. Wave 2 built it on the Tuesday: an accepted intake decision registers the application (section 1) | None on the Sunday |
| The record endpoint host, the approval runner | designed | Not built on the Sunday. Both came as early work in the Azure adapter on the Monday (section 1) | None |

At the first commit the code had 11 .NET projects, 228 C# files and 1,227 files in all.

On the Monday, the early Azure adapter added a record endpoint host and the approval runner's routes, with a flow template for the runner. Its status page, [src/adapters/azure/STATUS.md](../../src/adapters/azure/STATUS.md), says what works today, the test counts, and what is designed but not built yet.

**Code builds (all on Sunday 2026-11-22):**

| Build | When | What the build added | Checks | Tests passed | Fixtures passed |
|---|---|---|---|---|---|
| 1 | Done about 4:00 AM | Scaffold, configuration schema, presets and overlays, first engine libraries with 44 validation rules, the 51 tool contracts, the logical model | Builds clean on three targets. 3 of 11 checks could not run on .NET 10 (see note) | 958 of 958 | not reported |
| 2 | Review run 5:02 to 5:20 AM | Verification on both runtimes, 28 new preset tests | 11 of 11 | 1,169 of 1,169 | 119 |
| 3 | Review run 7:00 to 7:15 AM | The engine operations, the playbook and guidelines, the page designs | 13 of 13 | 1,389 of 1,389 | 329 |
| 4 | Review run 8:36 to 8:50 AM | Standard changes, the gap check, the write guard, activation, erasure, guide skeletons, pipeline samples | 14 of 14 | 1,475 of 1,475 | 538 |
| 5 | Run 11:57 to 11:59 AM | The engine runtime, the MCP server core with 50 tools, the generators | 15 of 15 | 1,666 of 1,666 | 547 |
| 6 | Final run 1:43 to 1:44 PM | Write guard hardening; 108 adversarial probes (12:55 to 1:13 PM) | 14 of 14 (samples skipped) | 1,687 of 1,687 | 611 |
| 7 | Run 2:13 to 2:14 PM | 11 invariants as generated tests over all 22 preset choices; the replay tool | 15 of 15 (samples skipped) | 1,733 of 1,733 | 611, plus 14 of 14 replays |
| 8 | About 2:30 to 3:00 PM | The scripted walkthrough, run as a test | 15 of 15 (samples skipped) | 1,734 of 1,734 | 611 |

Note on local builds: in build 1 and later, Windows Smart App Control on the build machine sometimes refused to load newly built, unsigned files. Nobody tried to get around it. The same tests ran on .NET Framework 4.8 instead, and later builds loaded. From the Monday evening, the local checks run in Linux under WSL2.

**The code on Thursday 2026-11-26:**

| Part | What it is | Where |
|---|---|---|
| The engine | The rules engine: configuration and presets, the operations, the write guard every write passes, and the runtime. Built for .NET Framework 4.8 and .NET 10 | [src/engine](../../src/engine/) |
| The MCP server | 102 tools: 62 read and 40 write. 8 of them are served only to a person in the web app, among them answering an approval, completing a review and closing a change | [src/mcp](../../src/mcp/) |
| The Azure host | Azure Functions with the MCP endpoint, the REST API and Entra sign-in; the SQLite and Azure SQL stores, with Azure SQL at schema version 9; the azd template; the approval runner's flow templates | [src/adapters/azure](../../src/adapters/azure/), with its [status page](../../src/adapters/azure/STATUS.md) |
| The web app | React 19 on shadcn/ui, with the Fluent 2 look of [D-35][dec]. People do their work in it ([D-36][dec]) through 74 side sheets | [src/ui](../../src/ui/) |
| The demo kit | One command each: start a local demo, ask a demo's expired approvals again, check every scenario, and play one in a visible browser. A fifth command is designed to rebuild a demo install on Azure; only its dry run is tested | [src/demo/kit](../../src/demo/kit/) |
| Demo scenarios | 23 scenarios with 201 presenter steps, runs of 5, 15 and 45 minutes, seven role tracks, the Claude Code prompts and a cheat sheet. Fictional data and people only | [src/docs/demo](../../src/docs/demo/) |
| The browser suite | Playwright Test: 23 specs, one test per presenter step, at 1280 px and 390 px | [src/tests/e2e](../../src/tests/e2e/) |
| Product documentation | Concepts, a guide per role, the admin and install guides, Claude Code and MCP, the REST API and testing | [src/docs](../../src/docs/) |

**What wave 5 changed in that table, on Friday 2026-11-27:** the MCP server has 103 tools: 62 read and 41 write, and 9 of them are served only to a person in the web app, among them attesting a linked change's authorization. Azure SQL is at schema version 10, with a table that keeps the seed each configuration version came from. The web app has 75 side sheets. The demo scenarios have 214 presenter steps, and the browser suite one test for each. A second MCP client check runs the official MCP TypeScript SDK client against a local server ([src/tests/mcp-clients](../../src/tests/mcp-clients/README.md)).

## 4. Verification practice

| Practice | What it does | Weekend numbers |
|---|---|---|
| The scrub gate | A list of terms that must never go public, run over every file before it can ship | The code's own scrub step ran over 1,226 source files in build 7. The gate also runs before anything is pushed to this repository |
| The claims check | Every statement about the next version is checked against the design. Next-version features are always "designed to", never present tense | Run on public drafts before they ship. This log follows the same rule |
| Adversarial probes | Attacks written to break the rules, run against the code | 17 probes in build 5 found older gaps. 108 probes in build 6: the guard held on 90, 16 breaks were fixed, and 2 stay open as design questions |
| Adversarial fact checks | Independent checkers try to prove a claim wrong | Three checkers matched every Microsoft quote in one set of drafts to its live Microsoft Learn page. One adversarial pass on the foundation study |
| Critics | A separate agent reviews each deliverable before it counts as done | On the step 2 design, the diagrams, the pictures and each code build |
| Microsoft Learn re-checks | Microsoft facts are checked against Microsoft Learn, with the check date | A news sweep with 12 corrections. Licensing facts checked on Learn when the question came up. 40 Learn links in the guides, each dated |
| Code checks | One command runs every check: build, tests, presets, fixtures, replays, dashes, scrub, JSON, model, content, pages, samples and generated files | 15 of 15 on the last runs |

From the Tuesday on, every wave ran the same practices, with more:

- QA walks of the scenarios in a browser, and an accessibility check over every route at 1280 px and 390 px;
- independent product and security reviews of each wave, and from wave 4 a review of the documentation's claims against the code;
- fix rounds before each commit, and for waves 4 and 4b a verify round on a fresh store;
- the claims check now counts a capability as built only when the code has it and a test covers it. Anything else stays "designed to";
- the browser suite and the demo kit's check ("How it is tested").

## 5. How it was made with AI

### 5.1 Who did what

The author:

- started the rebuild, and chose a clean, design-first start over an upgrade of the 2021 release;
- made every decision in the decision records, one question at a time;
- set the two tests for the platform, running cost and admin effort, with security a must;
- chose the platform ([D-26][dec]), opened the technical work under MIT ([D-27][dec]) and set the core idea, governing AI development of the apps ([D-28][dec]);
- decided who pushes ([D-29][dec]) and set sixteen hours of independent work within fixed limits ([D-30][dec]);
- chose the name ([D-31][dec]), and keeps the six step 2 design questions and the change gate open for now;
- after the first demo of the sandbox install, asked for a web app that acts ([D-36][dec]), set the shape of the data taxonomy ([D-37][dec]), and chose where a person answers an approval ([D-38][dec]), the demo persona switch ([D-39][dec]) and the self-approval rule ([D-40][dec]);
- ruled that a use a "never" rule forbids is refused when it is saved, for anyone, and let the design's recommendations settle the data taxonomy's other details ([D-41][dec]);
- asked for every write action of the web app to be demoed and tested;
- decides what is published in this repository, and when there is a release.

The AI sessions:

- researched Microsoft's tools and checked facts on Microsoft Learn;
- drafted every document and every option, and recorded each decision with what it means for the design;
- wrote the step 2 logical design for both possible data stores;
- built the 128 Visio diagram pages from layout files;
- wrote the offline code core and its tests, attacked it, fixed what broke, and kept two open points open instead of guessing;
- built waves 1 to 4b: the screens, the engine and tool changes behind them, the demo kit, the scenarios and presenter scripts, the browser suite and the product documentation, and ran QA, reviews and fix rounds on each wave;
- ran the scrub gate, the claims checks, the critics and the adversarial checks;
- compared the platforms and recommended one. They did not decide. AI never picked the platform or the name;
- under [D-29][dec], the AI session in the product's workspace pushed the private backup and, after the final checks passed, this repository (`4faba8f` and `60a08bc` first, then each later commit on the Monday), never by force. Waves 1 to 4b reach this repository in one public pass, after the same final checks.

### 5.2 The decision practice

A person decides. AI drafts the options and applies the answer.

- Each question came with background, an example, options with pros and cons, a recommendation, and what the answer changes.
- Each answer was recorded with its date, time and reason, and with what it means for the design. Agents read the decisions before they write.
- When a later answer changes an earlier one, the record says what it supersedes or amends. For example, D-26 superseded the Dataverse back end of D-02, D-27 superseded D-24, and D-36 amended the read-only pages of D-18.
- Nothing settled is asked again.
- Two decisions recorded questions left open at the time (D-03 and D-14).
- From [D-41][dec] on, the author left the detail questions of a design to its recommendations. The AI session applies the recommended option, records it with its reason, and shows the result. Questions that only the author can answer, such as a release, wait for the author.

### 5.3 Rules for unattended work

While the author was away on the Saturday night and the Sunday, the AI sessions worked under written rules:

- no commit, no push and no branch;
- no sign-in as a person, no interactive sign-in, no writes to any cloud tenant, and no outbound actions such as emails or posts;
- nothing internal goes into the public repository;
- no AI session can approve or decide anything for the author;
- open questions go into one list for the author, each with background, options and a recommendation.

For the second window, which [D-30][dec] set late on the Sunday, one rule changed: the AI session in the product's workspace commits and pushes, and it pushes this repository only after the final checks pass ([D-29][dec]). The other limits stand: no sign-in as a person, so nothing is deployed to Azure; no release or version tag; nothing private in public.

Later windows without the author, from the Tuesday to the Thursday, kept the core limits: no release or version tag without the author, nothing private in public, and this repository is pushed only after the final checks pass.

### 5.4 Workflows

The work ran in Claude Code sessions. Inside a session, larger jobs ran as workflows: one agent builds, another integrates, and a critic checks the result before it counts as done.

Each wave ran the same way. The backend slices came first, each leaving the full check run green. Then came the screens, then the demo kit, the scenarios and the documentation in parallel, then the browser suite. QA, the reviews, the fix rounds and a verify round came last.

[dec]: ../decisions/
