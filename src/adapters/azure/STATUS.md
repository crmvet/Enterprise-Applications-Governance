# Status of the Azure binding

As of 2026-12-17.

In short: built and tested; runs as a demo install with fictional data; no release yet. The binding builds clean, and
the product runs end to end on one machine over SQLite with the development identity: the MCP endpoint, the REST API,
the product's web app (the four first page designs plus the work and record pages, D-36), the approval loop with a
stand-in for the approval runner (rules that need several answers, expiry and restarts, a rejection that sends the work
back to its draft, and a request moved when nobody it asked can still act, never a consent or a product role request,
included, and since wave 8 the open approvals an accepted ownership decision moves to the owner role's new holder in the
same call), and the directory reads over recorded responses; on 2026-12-12 a local run read a real tenant live (below).
On Azure it runs as a demo install with fictional data, over
Azure SQL; the store tests passed against new, empty Azure SQL databases (2026-11-28, the wave 5 tree: every
migration from empty, 240 of 264 cases passed, none failed, 24 skipped; 2026-12-01, the wave 6 tree: 243 of 270
passed, none failed, 27 skipped; 2026-12-02, the wave 7 tree: 0001 to 0011 from empty, 285 of 313 passed, none
failed, 28 skipped; 2026-12-16, the wave 12 tree: 0001 to 0015 from empty, 324 of 354 passed, none failed, 30 skipped;
[sql/README.md](sql/README.md)), and no real install exists. So the wave 7 store changes
(migration 0011 and its fill, the reads by promoted column, the retry rule's live cases and the key escape) ran and
passed on Azure SQL; a planned failover with the new retry rule ran the
same day on a database of its own: no operation of the store with the retry rule failed through to its caller (0 of
292; the store with no retries, 5 of 286).
The bootstrap command writes version 1 with the client binding patch on the SQLite store in the host tests, and the
upgrade command proposes the upgrade draft there; neither has run against a real install.

**2026-12-17: the last message kinds seen in a tenant, and a deployment that waits for a paused database.** On the demo
install a requester was told in Teams that a request came back and how another was decided, each with a link to the
request; and with step-up sign-in on for a test, the approval request arrived as the link-only Outlook email. The same
day's deployment met a serverless database that had paused itself: the migrate step failed on the first connection
(error 40613) and passed when run again. The migrate command now tries its connection again, for up to about two minutes
(`SqlTransientRetryTests.TheMigrationRunnerWaitsForADatabaseThatIsNotAvailableYet`).

**2026-12-16, wave 13: a person is told what a decision did to their own work.** Built and tested; on the demo install
since 2026-12-17. When an answer settles a decision, the engine records a notice for the person whose work it touched:
a rejection sent it back, or their intake request was decided. The runner's notice flow delivers it with the others, within
minutes and not at the next daily check; nobody is told of their own answer, and the message never carries the typed reason
(`docs/design/step2/25-engine.md`, B25-30). The Admin page counts these apart from the daily check's notices.

**2026-12-16, wave 12: the parts of built claims that no test covered.** Built and tested; on the demo install since
2026-12-17. Tests were written for what the claims list had to leave out, and four of them found a fault
(`docs/design/step2/25-engine.md`, B25-29):

- **A gate holds only a decision that would pass it** (G-14). A person can now park, redirect or decline an intake
  request that has no business owner yet, and a go-live "no go", a priority "defer" or "stop" and a design "rework" no
  longer wait for what the gate still misses. A person always answers such a decision: the engine's acceptance with no
  approval request covers only an outcome that lets the request through. Once a request is over, its own open accept
  decision is withdrawn and its approval requests are canceled. The request's page offers "Park, redirect or decline"
  to who may decide it (S-23.38).
- **A gate requirement counts only a yes that stands.** An autonomy level accepted as "decline", or an acceptance test
  recorded as "reject", used to meet the requirement; a decision a later one superseded did too.
- **The decider is recorded.** The engine writes who decided when people's answers settle a decision. Before, only the
  demo's seeded rows held it, so a decision made in the product named nobody.
- **What a deployment report says is kept.** The record step and `record_deployment` accepted six fields that no code
  read: the source repository, who deployed, who merged and the actor kind, the stages run, and the reported code
  approvals. They are stored, read back and shown on the deployment's page under "As reported", as evidence only. A
  correction keeps them, and no longer drops the AI-only code approval flag. The separation rule on the deployer reads
  the person a pipeline names, beside the pipeline that sent the report.

- **A dropped connection no longer takes an open sheet away.** After a write the page reads its data again; when the
  read of who is signed in broke, the page offered nothing and removed the sheet with its answer. A read whose connection
  broke is now asked once more; a write never is (`ui/harness/src/data/apiClient.ts`).

Tests: `DecisionOutcomeTests`, `ReviewChangeClaimToolTests`, `PolicyTests` and `IntakeAndDecisionToolTests` in the MCP
core, `DemoEstateContentTests` (every row of the demo data holds only made-up IDs, example.org links and no email
address), three engine fixtures, and the presenter steps S-05.6 and S-23.38
([test report of 2026-12-16](../../../docs/build-log/test-report-2026-12-16.md)).

**2026-12-14: approval cards answered in Teams and inside Outlook, and the day's notices.** On the demo install, an intake submitted in
the web app (S-20.2 to S-20.4, as Laura Bennett) asked its business owner; about 90 seconds later the approval runner's
card "For Sarah Mitchell, application owner" was in the presenter's Approvals app in Teams. It was approved there, with
a comment, and about a minute later the decision page read "Sarah Mitchell answered", with the comment, and the
decision was accepted, last changed by the approval runner. Earlier answers were given in the Power Automate approvals
list. A second card, for a request filed the same way, was answered inside the Outlook message (Approve, a comment,
Submit): the message then read "Approved" with the comment, and within two minutes the decision page read "Sarah
Mitchell answered" and the decision was accepted. The same morning the daily check woke the notice
flow for the notices the demo's seed had recorded: 3 were sent as Teams chat messages ("for" the persona, with the
record link), and 11 were skipped by the demo's rules (6 for people who are not personas, 4 over the demo's 3 a day,
1 with nobody who can still act). In Balanced only the approval reminder goes
by Outlook, 2 days after a request is asked; the first three were sent on 2026-12-17 and seen in the inbox.

**2026-12-13: the change tool's report from a real app registration (S-05.8 on the demo install).** The app role
`ChangeAuthorization.Record` is now declared on the demo install's API app registration, and a second app
registration stands in for an organization's change tool: it holds that app role, signs in with a certificate (client
credentials, no secret), and the demo's binding grants it the authorization reporter role (a Workload Grant and its
principal reference). Run once on the demo install: S-05.7 was played in the web app (a linked change with the change
tool's number), then the bash sample (`../../samples/itsm-steps/report-authorization.sh`), run with the stand-in's
token, reported it authorized: "recorded: ... is a new fact (authorized)", and the change record read "Authorized:
reported by the change tool." The same report sent again with the same report time (so the same default key) answered
"already recorded: this key was reported before, and nothing new was written". Before the grant, the same token was
refused with 403 ("holds no current workload grant"). No vendor's change tool has called the sample; the browser suite
still skips S-05.8 on a demo install, because the stand-in's key stays with the operator.

**2026-12-13: the silent sign-in page.** Seen on the demo install: MSAL 5 renews a token silently in a hidden frame
that loads the redirect URI, and the web app's page is framed by no one (`frame-ancestors 'none'`), so once the
browser's refresh token ran out (about a day) a person was sent to sign in again. The web app now has a second page,
`blank.html` (`ui/harness/blank.html`, `src/auth/silentBridge.ts`: MSAL's redirect bridge and nothing else), used as
the redirect URI of silent requests only (`src/auth/silentRequest.ts`). The service serves it with the page's own
policy, never cached, and `frame-ancestors 'self'` with `X-Frame-Options: SAMEORIGIN`
(`ProductWebApp.SilentSignInPage`); every other page keeps `frame-ancestors 'none'`. An install registers
`https://<host>/app/blank.html` as a second single-page application redirect URI (`infra/README.md` section 4,
`docs/install.md`, guide S4). Tests: `WebAppTests.ThePageAndItsFilesAreServedWithTheirCachingAndPolicy`,
`auth/silentRequest.test.ts`. Not yet seen live: a renewal after the refresh token ran out on the demo install.

**2026-12-13, wave 11: Microsoft's agent registry in the gap check (W11-01 to W11-06; claim C-104 stays "designed
to").** Built and tested over recorded, fictional Agent 365 Package Management API responses, the MCP harness and the
demo's fictional inventory. It has not read a tenant: the Package Management API needs a Microsoft Agent 365 licence,
and no tenant the product is tested in has one. What is built:

- **A second estate.** The presets add the estate `microsoft-365-agent-registry` and the component kind
  `microsoft-365-agent` (Balanced builds into 659 rows). An installed product gets both through an upgrade draft
  (`fixtures/upgrade/release-adds-the-agent-registry-planned.json`). OP-13 lets only that estate hold that kind
  (`EngineKeys.AgentRegistryEstate`), so the Power Platform run never raises a vanished claim for an agent only the
  registry sees, and the registry run never for an app or a flow.
- **The reader.** `AgentRegistryReader` reads `GET /v1.0/copilot/admin/catalog/packages` on Microsoft Graph with the
  person's exchanged Graph token. Each call reads the whole list by its opaque next page links (Graph host only, at
  most `MaxPages` pages), sorts it by package ID and takes the slice of `Product:Directory:AgentRegistryPageSize`
  agents (default 25) at the offset its token names, so the tool's skip token stays short whatever Graph's own is.
  Only the slice's details are read, five at a time inside the request's budget; a detail that answers 403 or 404, or
  not in time, leaves that agent's owner state unknown for the run (no flag set or cleared), and the answer counts it
  (`ownersNotRead`). Any owner entry lists an owner; the listed owner is the first entry that reads as a person with an
  object ID. `LiveInventoryReader` sends each estate to its reader. The registry is off until
  `Product:Directory:InventoryEstateKeys` names it, and a gap check that names no estates reads only the estates the
  server reads (`IInventoryReader.ReadsEstate`), in the estate list's order (the Power Platform inventory first), so an
  install without the licence and the permission `CopilotPackages.Read.All` reads the Power Platform inventory as
  before. A run with environment IDs leaves the registry out and says so; naming the registry with them is refused. A
  continued run keeps the estates it started with, and Admin Role Used keeps the first role a page names. 401, 403
  (the AI Administrator or Global Administrator role, the permission and the licence), a refusal that names the
  licence and a next page link to another address answer in plain words; a 429 is retried once, as every read.
- **The match.** An agent matches a registered component by package ID, then Entra agent identity, then app ID: the
  first that finds one is stamped, and whether the registry lists an owner goes to every component it names by any of
  the three, so no component keeps a stale flag. An agent that matches nothing opens a claim of the registry's kind,
  which stores none of the three IDs.
- **No owner listed.** For a registered agent whose package lists no owner, no person and no group, the run writes
  Listed Owner Missing and Listed Owner Checked On on its component (model 0.4.0: two O03 columns in the row's JSON, no
  migration), never the owner list. `list_agents` flags it `registry-no-owner`, with the component's link to the
  registry's page as a restricted-read `evidenceUrl` (never a component's own link), and the run opens a proposed
  flagged-agent decision about the agent's application when the flag turns on in that run, or when the application has
  none at all, and never while one is open: a decided "keep" is not asked again every run. The platform admin who ran
  the check completes it, and the AI lead decides. The first person among the owners is the listed owner of C-145's
  comparison; a group counts as an owner and is never compared. The product never changes an owner in the registry.
- **The demo.** Expense Assistant holds its registry agent; the demo's inventory file lists no owner for it and names
  Visit Report Agent's Entra agent identity in one package, which matches that registered identity. The demo director
  runs the gap check over the registry just before its Power Platform run, so the Agents page shows the flag and the
  decision (S-08.7), Gap check shows 2 runs (S-03.5), and S-22.15 reads the registry after the Power Platform
  inventory. S-10.1 counts 703 rules.
- **Fixed on the way.** A run over two estates set Finished On after the first estate's last page and could not go on
  to the second; a run with `includeVanished` false never set it. Finished On now follows the last page of the last
  estate.

Tests: `tests/Product.Azure.Tests` 359 (358 passed, 1 skipped), with `AgentRegistryReaderTests` (a recorded next page
link with a skip token over 500 characters, a 403 on one detail) and the demo's registry run in `DemoInventoryTests`; the
MCP core's `AgentRegistryGapCheckTests`; 13 new OP-13 fixtures and one upgrade fixture. The web app reads the list
values page after page (`useListValueRows`): with the new estate they are 101, one more than a page.
Still open: a run against a tenant with an Agent 365 licence, which also settles the shape of an owner entry, the answer
Graph gives without the licence, and whether Microsoft documents a link to one agent (the reader links the registry page
of the Microsoft 365 admin center).

**2026-12-12, wave 10: the directory reads against a real tenant (W10-04; claim C-089).** A local run of the server
(SQLite, the Development environment, the development identity off) with `Product:Directory:Mode` `Live`, signed in
to a real Microsoft Entra tenant as a platform admin who holds Power Platform Administrator, through the MCP endpoint:
the Azure CLI was the client (on the Known Client list, pre-authorized on the API's `mcp.access` scope) and its v2
token carried the groups claim. The on-behalf-of exchange proved the API app with a certificate-signed client assertion
read from a file (`SignedAssertionFilePath`): no client secret. The managed identity credential of an Azure install and
the web app's person entry have not run against a tenant yet. What ran:

- Before admin consent, the reads answered `upstream_unavailable` with the reason and who can grant the consent.
- `get_role_holders` for three roles read each bound group's members live; `check_role_bindings` found the three bound
  groups, no direct assignment and no finding.
- `run_owner_check` read the account state of the two owners of a two-application test register, reported the disabled
  one (a tier 3 application with no deputy) and opened an owner check review.
- `run_gap_check` read the tenant's Power Platform inventory in two pages, about 600 items (Copilot Studio agents,
  model-driven apps, cloud flows, canvas apps), and a second run opened no new claim. A real flow claimed into an
  application with `claim_resource` was seen by the next run, and its listed owner agreed with the register's owner
  (C-145 on real data).

What the run changed:

- **Inventory paging (fix).** The query sent `"Skip": 0` beside the skip token. The service lets an offset override the
  token's own offset, so every continuation returned the first page again and a run never ended on a large tenant
  ("Offset; don't include when using SkipToken", Microsoft's ResourceQueryRequestOptions). The options now carry `Top`
  and `SkipToken` only (`PowerPlatformInventoryReader.Body`); `DirectoryReadTests.TheGapCheckReadsTheInventoryOnePageAtATime`
  asserts that no page sends `Skip`.
- **The admin role the gap check records (setup).** It comes from the token's `wids` claim. Microsoft Entra emits
  `wids` in an access token only through `groupMembershipClaims` `All` or `DirectoryRole`; the guides asked for
  `ApplicationGroup` alone, so the run recorded "unknown", and adding `wids` as an optional claim did not add it. The
  groups claim now also selects "Directory roles" (`ApplicationGroup, DirectoryRole`; `infra/README.md` step 7,
  `docs/install.md`, guides S4 and S7).

What the tenant settled: the inventory lists `properties.ownerId` on every cloud flow, Copilot Studio agent and canvas
app it held, and on no model-driven app, as the reader assumed. One Copilot Studio agent carried the same ID in five
environments; the gap check compares it once, as one component in several environments. Still open: the least
permissions (the run used the full set). `tests/Product.Azure.Tests`: 348 tests, 347 passed, 1 skipped.

**2026-12-11, demo idle cost: an idle install lets its database pause.** Built and tested offline; not yet on the demo
install. The runner's two flows poll the claims routes every five minutes, and each poll opened Azure SQL (the
configuration in force, the request count, the outbox), so the serverless database of an install nobody used never
paused. No table, column or migration; no package.

- **The work signals.** One flag per outbox outside the database (`IWorkSignal`, `Product.Azure.Stores/WorkSignal.cs`):
  `Product:WorkSignal:Mode` `Blob` (the template's default: one small JSON blob per outbox in the app's storage account,
  container `work-signals`, over the Blob service REST API with the managed identity), `Memory` (tests) or `None` (the
  default of a local run: every poll runs on the store, as before). The store raises the signal after a commit that adds
  an outbox row, after a release or an admin's retry back to pending, and after an activation; the daily check raises
  both after it runs. A claim that ran on the store, leased nothing, saw every claimable row and finished its refresh
  clears it with a conditional write on the ETag the poll read before it read the outbox, so a raise in between wins.
  An idle signal wakes at the earliest lease end, the earliest Expires On of a pending Approval Record, or
  `Product:WorkSignal:MaxIdleMinutes` (default 1440). A signal that cannot be read counts as work waiting; a failed
  raise is logged and never fails the commit.
- **The claims routes.** Authorization still checks the token first (403 without the `Approval.Write` app role, before
  the signal is read); the caller context middleware defers its store reads for these two routes to the route
  (`RunnerPoll`). A poll that finds the signal idle, from the runner a claim on the store resolved (a salted hash in the
  signal), answers the same empty claim and opens no store; anything else goes on to the store, as before. An idle poll
  is not counted against the request limit; a poll on the store is.
- **The timer.** `due-state-refresh` still fires hourly, but asks the settings-only `DueStateSchedule` first and makes
  nothing that opens the store outside the daily check's hour. The demo keeper now runs once a day, in that hour (hour
  0 UTC when none is set), not every hour; its 48-hour look-ahead covers the day between runs.
- **The template.** `sqlAutoPauseDelayMinutes` defaults to 15 (was 60), the Azure minimum. `PRODUCT_WORK_SIGNAL`
  (`workSignal`, `Blob` or `None`) and the `work-signals` container. `SQL_FREE_OFFER` (`sqlFreeOffer`, default `false`)
  creates the database on the Azure SQL Database free offer with `BillOverUsage`, for a rebuild into a new subscription;
  a new database only ([infra/README.md](infra/README.md), "Idle cost").

Tests: `WorkSignalTests` (16: an idle poll opens no store and answers what the store does, on a warm instance and on a
cold one that never opens its store; a new card, a new notice, a release and a lease that runs out bring the next poll
back to the store; a clear loses to a raise during the claim; an unreadable signal counts as work waiting; 403 before
the signal is read; the idle answer only to the runner; idle polls not counted; the timer's quiet hours; the blob
protocol), `WorkSignalStoreTests` (SQLite 7; the 5 Azure SQL cases run at the next live run), `DemoKeeperTests` (once a
day), `infra.test.mjs` (3 more). `tests/Product.Azure.Tests`: 348 tests, 347 passed, 1 skipped;
`tests/Product.Azure.Stores.Tests`: 354 tests, 234 passed, 120 skipped.

**2026-12-10, wave 10: the notice delivery (W10-03; claim C-094).** Built and tested offline, then run on the demo
install on Azure SQL with the runner in a real tenant on 2026-12-11: migration 0015 applied, and a flag notice and an
overdue-review notice arrived as Teams chat messages from the Workflows bot, with the record link, and were reported as
sent. No notice email (the outlook channel) has gone out in a tenant yet. Reminders, escalations and flag notices the
daily due-state refresh records now have a way out by Outlook email or a Teams chat message:

- **The notice outbox.** `host.NoticeOutbox` (migration `0015-notice-outbox.sql`, by hand; **the host now requires
  schema version 15**, so a deployed database needs `migrate`) and `NoticeOutbox` in SQLite (schema version 7, added
  empty on first use). One row per notice Audit Entry (operation `reminder-sent` or `flag-notice-sent`), keyed by its ID,
  opened by the row store's commit hook in the same transaction as the entry. IDs, states and times only: pending,
  claimed, sent, failed, skipped, with the approval outbox's lease, attempts, compare and set and failed after the last
  attempt; sent and skipped never change again. A skipped row names its reason from a closed list. The same grants as
  the approval outbox and no row-level security. Notices recorded before the migration stay recorded only.
- **The routes.** `POST /engine/v1/notice-runner/claims` (`{max?, leaseSeconds?}`), `.../items/{id}/sent`
  (`{claimId, messageRef, runnerRunUrl}`) and `.../items/{id}/release` (`{claimId, reason}`, reason one of
  `send-failed`, `no-address`, `other`), the approval runner's callers and status codes, served only with
  `Product:ApprovalRunner:Enabled`. A claimed item carries the channel (`outlook`, else `teams`), a subject line and a
  short plain and HTML body the product writes, the record link (the decision page for an approval notice, the
  subject's record page otherwise) and the recipients: the notice's people plus, for an owner role, its current holders
  (and deputies when it tells the deputies), users who can still act only, and the Entra groups bound to its roles. A
  notice with nobody to tell is skipped (`no-recipient`), one about a record that is gone too (`no-subject`). Logs carry
  IDs and counts only.
- **The demo presenter.** On a demo install with a presenter every claimed notice goes to the presenter alone, its
  subject beginning "For <persona label>: "; a notice recorded before the start is skipped (`before-presenter`), one no
  persona stands for too (`no-persona`), and `Product:WebApp:DemoPresenterNoticesPerDay` (default 3, 0 sends none;
  `PRODUCT_DEMO_PRESENTER_NOTICES_PER_DAY` on Azure) caps them per UTC day (`demo-cap`).
- **The flow.** `flows/approval-runner/workflows/deliver-notices.json`, "Approval runner: deliver notices", a third
  flow of the runner solution under the same app registration, every five minutes, with the new connection reference
  `<prefix>_RunnerTeams` (Microsoft Teams). Not imported or run anywhere yet: the Teams action's parameters
  (`PostMessageToConversation`, Flow bot, chat with the Flow bot) are written from Microsoft's documentation and the
  exported shape of that action, not yet seen working.
- **The Admin page.** The daily check's figures say recorded (the Audit Entries) and a delivery line counts the notice
  outbox by state; delivered is only the sent rows (`get_admin_status`, `notices.delivery`).

Tests: `NoticeOutboxStoreTests` (SQLite 8; the 7 Azure SQL cases run at the next live run), `SqlScriptTests` (0015),
`NoticeRunnerTests` (5), `DemoPresenterTests` (3 more), `FlowTemplateTests` (1 more), `RouteParityTests` (the three
routes). `tests/Product.Azure.Stores.Tests`: 342 tests, 227 passed, 115 skipped; `tests/Product.Azure.Tests`: 332
tests, 331 passed, 1 skipped.

**2026-12-09, wave 10: one open fix request per item (W10-06, S9-06).** Built and tested offline; not yet run on Azure
SQL or the demo install. The model's key on O29 Signal Key, Item Entity and Item Id is now the store's, among open
requests (model 0.3.1), so two asks that race for one item cannot both commit. One migration,
`0014-fix-request-open-item.sql` (generated by `SqlServerSchemaScript.GenerateFixRequestOpenItem`): the three promoted
columns, filled from the rows' JSON, and `UX_FixRequest_OpenItem`, a unique index on them filtered to open requests; it
stops with error 50014 when two open requests already share an item. **The host now requires schema version 14**, so a
deployed database needs `migrate`; the runner's fill also covers the three columns, for asks an older build writes
during the upgrade. A SQLite file goes to its schema version 6 on first use (the unique values set from its rows). The
second of two racing asks fails at commit as a store conflict; the engine runs the call once more and refuses it as
`fix.already-asked`, as without a race ([sql/README.md](sql/README.md), "One open fix request per item").
`tests/Product.Azure.Stores.Tests`: 326 tests, 217 passed, 109 skipped (316, 211 and 105 before); the new Azure SQL
cases (`FixRequestOpenItemSqlTests`, 2, and the Azure SQL case of `RowStoresHoldOneOpenFixRequestPerItem`) run at the
next live run.

**2026-12-09, wave 10: the demo presenter and the demo keeper (W10-01, W10-02).** Built and tested; not yet on the demo
install. These two added no table, column or migration.

- **The demo presenter.** On a demo install only, `Product:WebApp:DemoPresenterObjectId` names one real account of the
  tenant the approval runner sends cards in, and `Product:WebApp:DemoPresenterFrom` (a UTC date and time, required with
  it) says when it starts. On Azure they are `PRODUCT_DEMO_PRESENTER_OBJECT_ID` and `PRODUCT_DEMO_PRESENTER_FROM`, set
  only with the persona switch; outside the Demo environment both refuse to start. The claim then gives a card only for
  the requests of a decision whose first request a demo operator asked through the persona switch at or after the start,
  or whose earlier request already went to the presenter. The card asks the presenter alone (one principal, no group, so
  the flows are unchanged), its title begins "For <persona label>: ", and `demoPersona` names the persona. Every other
  candidate (the story's requests, the keeper's renewals, the sandbox director's work, anything asked before the start)
  is settled as cancelled in the outbox with no card and stays open on the decision page; the claim counts them in
  `demoPresenter`. The presenter's answer counts as the persona's: the outcome route writes the persona as the approver
  and the Idempotency-Key with the persona's ID, so the store keeps no ID of the presenter, and the audit entry reads
  "approval runner, demo presenter". Who a card stands for comes only from what the request stored (the person asked by
  name; the asked set less anyone whose answer counted before it; the personas in a product role's groups), so the claim
  and the answer name the same persona; two requests of one rule asked together stand for two personas in turn. Tests:
  `DemoPresenterTests` (6).
- **The demo keeper.** On a demo install the Functions timer `due-state-refresh` also runs `DemoKeeper` every hour,
  whatever `Product:DueStateRefresh:HourUtc` says: `get_demo_freshness`, then `renew_approval_request` for each story
  request that expired or expires within 48 hours, as the first persona bound to the platform admin role (Mike Donovan),
  stamped "Web app, demo keeper". It never runs the director, and it logs each request it asked again. Off on every other
  install, a local Development run with the demo flag among them; the local server's `refresh-due-states` command does
  not run it. Tests: `DemoKeeperTests` (2).
- The host may set `BackendCaller.ClientAppLabel` (the MCP core): the keeper calls the backend's tools itself.
- `tests/Product.Azure.Tests`: 321 tests, 320 passed, 1 skipped (313 before). `infra/test/infra.test.mjs`: 11 (9 before).

**2026-12-06, wave 9: hand-offs, fix requests, team leads and the custom domain in the templates.** Built and tested;
runs as a demo install. One migration, `0013-fix-request.sql` (generated by `SqlServerSchemaScript.GenerateFixRequest`):
the table of O29 Fix Request, a system-versioned temporal table with its promoted Asked Principal, Subject Application
and State, and on O05 Principal Reference the promoted Team Lead with its own index; the security policy is dropped
first and created again over every table, the new one included. **The host now requires schema version 13**, so a
deployed database needs `migrate` (the `postdeploy` hook runs it after a code deploy). Tests:
`StateSnapshotHostTests.TheHostRequiresSchemaVersion13`, the 0013 cases of `SqlScriptTests`,
`MigrationTransactionTests`, `LogicalModelConformanceTests` and `EntityCatalogTests`. On 2026-12-06 the store suite
ran on the wave 9 tree (before its security fixes, which change no store code) against a new, empty Azure SQL database
on a temporary server, deleted after the run: migrations 0001 to 0013 applied from empty, and of 316 cases 286 passed,
1 failed and 29 were skipped. The failure was a stale assertion, not a store fault:
`StateSnapshotSqlTests.Migration12CreatesAnAppendOnlyLedgerTableUnderTheFilterPredicate` pinned the applied schema
version to exactly 12; it now asks for at least 12 and was not run again live ([sql/README.md](sql/README.md),
"`0013` on Azure SQL").

- **Approval cards after a hand-off.** `ApprovalRequestCards` sends the card of a request handed to a person to that
  person, and follows Reassigned From from the old request to the one to answer now
  (`HandOffCardTests.TheChainFollowsReassignedFromToTheRequestToAnswerNow`). The REST API serves tools 106 to 110 with
  the same contracts as the MCP endpoint (`ContractConformanceTests`).
- **The custom domain in the templates.** `main.bicep` takes `customHostName` (from `PRODUCT_CUSTOM_HOST_NAME`); when
  it names a host, `modules/custom-domain.bicep` binds it to the Function App with a managed certificate and SNI, and
  the public base URL follows it. The new `infra` check of `tools/ci.mjs` builds the templates with the Bicep CLI, fails
  on any error or warning but BCP081, and runs `infra/test/infra.test.mjs` (8 tests) on the compiled template
  ([infra/README.md](infra/README.md), "Custom domain"). Compiled locally; not yet provisioned.

**2026-12-06, wave 8: state snapshots, the Reporting page, the demo's history and the health board.** Built and
tested; runs as a demo install. One migration, `0012-state-snapshot.sql`: **the host now requires schema version 12**,
so a deployed database needs `migrate` (the `postdeploy` hook runs it after a code deploy). On 2026-12-06 the store
suite ran on the wave 8 tree against a new, empty Azure SQL database, deleted after the run: migrations 0001 to 0012
applied from empty, `0012`'s append-only ledger table among them in the script's one transaction, and 287 of 316 cases
passed, none failed, 29 skipped, `StateSnapshotSqlTests` among the passed ([sql/README.md](sql/README.md), "Run
against a live database"). The sandbox at the demo address gets wave 8 at its rebuild.

- **The daily check's state snapshot.** After each due-state refresh, on all three triggers (the Functions timer, a
  platform admin's run on the web app, the local server's `refresh-due-states` command), the host takes the day's
  State Snapshot (O28, counts only) as the engine; never on a dry run, and a snapshot failure never changes the
  refresh's answer. A second run the same UTC day writes nothing, and two racing runs meet the unique Snapshot Day.
  Tests: `StateSnapshotHostTests.TheTimerRunTakesTheDaysSnapshotOnceAsTheEngine`,
  `StateSnapshotHostTests.TheHostRequiresSchemaVersion12`, and in the engine and the MCP core `StateSnapshotTests`
  and `ReportingTests`.
- **The daily check's hour on Azure.** `main.bicep` takes `dueStateRefreshHourUtc`, mapped from
  `PRODUCT_DUE_STATE_REFRESH_HOUR_UTC`, and sets `Product__DueStateRefresh__HourUtc` only when it names an hour
  ([infra/README.md](infra/README.md)). The demo kit's sandbox rebuild sets 6. Compiled locally; not yet provisioned.
- **Two read tools on the REST tool route and `/mcp`, with no host change:** `get_reporting` (tool 104) and
  `get_health` (tool 105). Both answer every role that holds them under the Tool Policy, and an AI client reads them
  too. Their record links take the loopback http base of a local run, as every other tool's do
  (`ReportingTests.DrillLinksOnALocalHttpBasePassTheSchema`). `ReadSpeedTests` time `get_health` at 2,000
  applications; `get_reporting` has no row there yet. `ContractConformanceTests` cover 105 tools.
- **The web app:** the Reporting page (`/app/reporting`) and the health board (`/app/health`), the landing page for a
  platform admin, a PMO and a portfolio's accountable person. A demo install shows no data label (D-51); the demo
  flag, the persona switch and every demo-only guard stay.
- **The demo's history.** `seed/demo-history.json` (432 rows: 174 daily snapshots and backdated decisions, approval
  answers, deployments, artifact versions and reviews) goes into the seed after the estate, moved by the same days; the
  fictional install moves to 175 days before the estate day. `HealthDemoTests.TheDemoBoardShowsTheEstatesOwnFacts`
  pins the demo board. The seed still runs only in the Development and Demo environments.

**2026-12-02, wave 7: the measure windows on the person's day, the transports' words, a development clock, the owner
comparison, the retry rule for a broken connection, an unknown commit outcome, and indexes for the engine's reads.**
One migration, `0011-promoted-indexes.sql`: **the host now requires schema version 11**, so a deployed database needs
`migrate` (since this wave `azd deploy` and `azd up` run the migrations again after the code deploy, through a
`postdeploy` hook in `azure.yaml`). A SQLite file keeps its schema version 5 and gains its indexes on first use. The
Azure SQL parts below (the retry rule's call sites, the commit wrap, 0011 and its fill, the reads by its columns and the
key escape) are built and tested offline, and their Azure SQL cases passed on a new, empty database on 2026-12-02. A
planned failover with the new retry rule ran the same day: 0 of 292 operations of the default store failed through
([sql/README.md](sql/README.md), "Measured on 2026-12-02").

- The measure windows through the API: no host code changed. The host passes `X-Product-Local-Day` to the core on the
  person entry only, so `get_measures` on the REST API as the web app ends its windows on the person's day
  (`dayBasis` caller), and without the header, from a REST client that is not the web app, or on `/mcp` on either
  transport, on the UTC day (`HostFollowUpTests.TheMeasureWindowsEndOnThePersonsDayThroughTheApi`).
- A body the product does not read is refused with words that name valid Unicode text: the MCP endpoint answers
  -32700, 400 with "The body is not JSON text this server reads: send one JSON-RPC message as UTF-8 JSON, with every
  string valid Unicode text." on both transports; the tool route and the record, approval outcome and runner routes
  answer `validation` on `body` with their own sentence (`HttpJson.ToolBodyWords`, `HttpJson.ObjectBodyWords`). The SDK
  transport's gate reads and checks the body with the product's reader before the SDK does, and hands the SDK the
  checked text, so the SDK never answers such a body with its internal error. The record endpoint's local stub in
  `samples/pipeline-steps` refuses a body that is not JSON, not one object or holds a lone surrogate, with the record
  route's words. Tests: `McpEndpointTests.ALoneSurrogateInAKeyIsAParseErrorOnBothTransports`,
  `RecordEndpointTests.AKeyWithALoneSurrogateIs400` (bytes that are not UTF-8 read as U+FFFD, so two keys of one
  caller that differ only in them give one record), `WebAppApiTests.AToolBodyWithALoneSurrogateIs400`,
  `EngineRefusalTests.ALoneSurrogateKeyRefusalMapsToValidation`.
- A development clock for the local server only: `Product:DevClock:DaysBack` (0 to 30, 0 in
  `appsettings.Development.json`) runs the engine clock that many days back, so the demo kit can make a store whose
  rows read days old. `DevClockGuard` refuses it above 0 outside Development, without the development sign-in, on the
  Azure SQL store, or off a loopback address, before the host is built and again at startup
  (`ServerCommandTests.TheDevClockRunsOnlyInDevelopmentWithTheDevSignInOnSqlite`,
  `ServerCommandTests.TheDevClockMovesEveryStampBack`). The REST deployment correction's last fallback for Finished On
  is now the server clock's moment of the call, as the MCP tool's is.
- The gap check's listed owner: the live inventory reader passes an item's `properties.ownerId` as its listed owner,
  never `createdBy`, and none for a model-driven app or a value that is not a GUID; the suggested claimant keeps its
  fallback to the creator. The demo inventory reader takes an optional `listedOwners` map from the demo inventory file,
  fictional object IDs only, and applies it through the same rule. The recorded inventory page gives Inspection
  Scheduler an `ownerId` found in no row. Tests:
  `DirectoryReadTests.TheGapCheckReadsTheListedOwnerAndNeverTheCreatorAsOwner` and the widened live gap check
  (Inspection Scheduler differs, the listed ID in no row and no answer),
  `DemoInventoryTests.TheFilesListedOwnersReachTheirItemsButNeverAModelDrivenApp` and
  `DemoInventoryTests.InTheDemoModeTheGapCheckComparesTheListedOwners` (over the shipped file, Inspection Scheduler
  differs and Desk Booking agrees). [README.md](README.md), "The owner Microsoft lists".
- The Azure SQL store retries a broken connection (an error of number 0, class 20 or more, the error the measured
  failover returned at the cut) on a read and on a transaction that failed before its commit, only after the
  connection opened, never at the open, during the commit or after a one-statement write was sent; it clears its
  connection pool once before the first such retry. A failure of the commit itself reaches the caller as
  `StoreCommitOutcomeUnknownException` and is never retried; the host's failure guard answers it 503
  `upstream_unavailable` with "The server lost its connection while saving this change and cannot tell whether it was
  saved. Read the record first, or send it again only with the same key." and the correlation ID, where every other
  failure keeps its 500. Tests: `SqlTransientRetryTests` (offline, every call site through internal seams the product
  never sets), `FailureAnswerTests.AnUnknownCommitOutcomeIs503WithTheReadFirstWords`; `SqlRetryLiveTests` skip without
  an Azure SQL database and passed on one on 2026-12-02. [sql/README.md](sql/README.md), "Retries".
- Indexes for the engine's filtered reads: 0011 adds 21 nullable promoted columns, each with a nonclustered index, on 14
  tables, re-applies 0008's security policy and DENY block, and runs in one transaction; every run of the migrations
  from then on fills the columns from the rows' JSON. A read uses a column when every value fits it, else the JSON as
  before. SQLite gets one expression index per indexed column and writes its planner's statistics for `Row` on every
  open. Tests: `ReadGrowthTests` (every read of the parity scenario seeks by its plan, except the named whole-entity
  reads, and every literal query site of the engine has an index or a named allowance), `SqlScriptTests`,
  `MigrationTransactionTests`; `PromotedColumnTests` and `MigrationTransactionLiveTests` skip without an Azure SQL
  database and passed on one on 2026-12-02. [sql/README.md](sql/README.md), "Reads that grow with the rows".
- A unique key that ends in a space or in U+FFFF is stored with one U+FFFF added in its Azure SQL promoted column,
  because SQL Server pads strings before it compares them, so "k" and "k " are two keys
  (`StoreConformanceTests.UniqueKeysThatDifferOnlyInCaseAMarkOrATrailingSpaceNeverCollide` on the in-memory store and
  SQLite; its Azure SQL case skips without a database and passed on one on 2026-12-02). The opt-in
  `CollationWitnessTests` reads three SQL Server collations for the engine's reserved key check; it ran on 2026-12-02
  (714 ranges for `Latin1_General_100_CI_AI_SC`, 480 each for the two version 80 collations), the fold table took up
  the 22 readings of letters the check missed, and 18 marks that repeat or lengthen the character before them are
  carried as latent misses ([sql/README.md](sql/README.md), "Run against a live database", "The collation
  witness").

**2026-11-30, wave 6: deployment keys per caller, the daily refresh goes on past a store conflict, and the demo seed
publishes version 1 on the estate's install day.** No route, table, column or migration was added: the schema version
stays 10.

- The record endpoint asks the engine for the caller's own Deployment Record under the key
  (`EngineRuntime.OwnDeploymentRecordId`) and no longer reads the store by the key itself, so it never computes the
  caller's form of a key and never reads another caller's record. A retry from the same caller with the same body
  returns that caller's first record (200). The same key from that caller with another body is still the route's
  409, compared only with that caller's own record. A key another caller's record holds is recorded as this caller's
  own new record (201) under the caller's own form of the key (`caller|` and a SHA-256, 71 characters, which the
  column holds), and nothing of the other record is returned. A key that starts with `caller|`, `approval-moved|` or
  `due-state|` is refused on both deployment routes as `validation` with `error.field` `idempotencyKey` (400), and a
  workload without the deployment recorder grant is refused by the same read (403), as before. The route makes one
  more read per request (`RecordEndpointTests.AKeyAnotherCallerHoldsIsRecordedAsThePipelinesOwn`,
  `RecordEndpointTests.AKeyInAnEngineFormIs400`).
- A second record is now possible where the 409 used to stop it: the same key sent by two callers (a person and
  their AI client are two callers), or by one workload whose actor kind changes between a report and its retry
  because a grant was added, gives two records, and a deployment record is never removed. No shipped sender does
  either, and the pipeline step samples' README says to send each deployment from one identity.
- The daily refresh reports an item whose write meets a key another row holds as failed
  (`due-state.item-conflict`, in words that name no key), and the rest of the run goes on; the run's Audit Entry then
  names the failed items by entity, row ID and code. On the SQLite store the row store's unique key refusal reaches
  that catch as the in-memory store's does: the timer run finishes, still opens the other review that is due, and the
  next run reports the same one failure (`HostFollowUpTests.TheTimerRunFinishesWhenOneItemMeetsAStoreConflict`). A
  second conflict on a request path still answers 500 with the correlation ID, as before. The words name both causes
  the store's conflict covers: a key another row holds, or a row another write changed first.
- The demo seed (`ProductSeeding.SeedDemo`) reads the rows file's top-level `installedOn` and publishes version 1 at
  that moment; without it, at the seed moment as before. The validation facts and the seed bundle's Staged On keep the
  seed moment, and a value that is not a date and time seeds nothing. Every path that seeds the demo estate gets the
  same day: the seed command (local up, the sandbox rebuild, the second MCP client check, the accessibility scripts)
  and the host tests that seed `demo-estate.json`. A real install's bootstrap does not read it
  (`ServerCommandTests.TheSeedCommandPublishesVersion1AtTheRowsFilesInstalledOn`,
  `ServerCommandTests.SeedDemoPublishesVersion1AtInstalledOnAndStagesItsBundleAtTheSeedMoment`).
- The seeded approval history of the demo estate is read through the engine on the SQLite store: each seeded approval
  record names a rule its decision requires under version 1, with the same role, owner role and consultation flag; a
  person's answer comes from the person asked or a holder of the role, after the request; and an answer counts only
  when it came in time. `get_decision` then returns those records with their rule, approver and whether each counted
  (`DemoPersonaTests.TheSeededApprovalHistoryNamesTheRulesItsDecisionsRequire`).

**2026-11-27, wave 5: a rejection sends the work back, and an approval request moves when nobody it asked can still
act; a consent and a product role request never move.** Neither needs a route, a store or a SQL change: the engine
does both in its own transactions, and the new columns of the Approval Record (Asked Principals Json, Moved From) and
the Principal Reference (Leave Confirmed By) live in the row's Columns JSON, so there is no migration.

- A rejection of the decision a submit opened sends the request back to its draft, in the transaction of the answer,
  on every path. On the SQLite store: a rejection on a card sends the change back to its creator's draft
  (`TwoAnswerApprovalTests.ARejectionSettlesTheDecisionAndCancelsTheOtherCard`), and a platform admin's rejection on
  the decision page sends an intake back to its requester, who reads who rejected it and why, revises it and submits it
  again, which opens a new decision; the approver who rejected it cannot submit it for the requester
  (`WebAppApiTests.ARejectionOnTheDecisionPageSendsTheRequestBackAndTheRequesterSubmitsItAgain`, signed in as two
  people).
- When the person asked can no longer act (disabled, deleted or erased, or on or after a confirmed leave date, the
  engine's one rule), the runner path follows the engine. The claim's refresh has the engine move a request nobody it
  asked can answer, other than a consent or a product role request, before it leases anything, and counts the moves
  (`refresh.movedRecords`, also counted as canceled and opened). An owner role card asks the people the engine
  recorded it asked, less anyone who cannot act, and a card for a moved request says in fixed words that it is asked
  again because the person first asked can no longer answer it, never the date or the cause. The outcome route records
  a responder who cannot act as not holding the role of an owner role or by-name request, so the answer does not count
  and the record is answered. The engine's recompute then opens a new request for any requirement still unmet, as for
  any answer that does not count, whether or not someone else the first request asked can answer: an owner role
  request asks the holders who can act (the deputy, in the test), and a consent opens a new consent request of the
  same person. An answer to a moved request's old card is a 409 that names the request opened in its place. A move is
  one commit, so the outbox settles the old row as canceled and opens the new one. Wave 8 (W8-06-1): an accepted
  ownership decision also moves the application's open approvals of that owner role to the role's new holder in the
  same call (a request nobody can answer, and a request the deputy covered); the replacement of a request the deputy
  covered names no Moved From, so its card carries no "asked again" line; the outbox keeps no state of its
  own for a move. Tests: `ApprovalRunnerTests.AMovedRequestsRowIsCanceledAndTheDeputyGetsTheNextCard`,
  `TheClaimMovesARequestWhoseAskedPeopleCannotActBeforeAnyCard`,
  `ALateAnswerToAMovedRequestIsAConflictThatNamesTheNewRequest` and `AnOwnerRoleAnswerRelayedFromALeaverNeverCounts`;
  `ApprovalOutboxStoreTests.ACancelAndAReaskInOneCommitSettleOneRowAndOpenAnother` (SQLite, and its Azure SQL case in
  the counted live database run); `WebAppApiTests.ALeaveRecordedOnTheWebAppMovesTheApprovalsAsThePerson`.
- Not built: a real card from the runner for either (the stand-in runner plays the flows), and withdrawing a card
  already sent, because the Approvals connector has no cancel.

**2026-11-27, wave 5: the change tool's step reports a linked change's authorization, a configured trigger opens a
review, and configurations with more or fewer tiers.** One new route and no store or SQL change: an authorization fact is an Evidence Link
whose new columns (Authorization Source Kind, Authorization State, Reported On) live in the row's Columns JSON, and the
review the trigger opens is an ordinary Review row the engine writes.

- `POST /api/change-authorizations`, the record endpoint's operation record-change-authorization: only an app-only
  token with the app role `ChangeAuthorization.Record` (`Product:Auth:ChangeAuthorizationAppRole`) gets through the
  door, and the engine writes the fact only for a workload with a current Workload Grant for `authorization-reporter`,
  with the source kind itsm-step set from the caller. The body is checked against its request schema (`reportedOn`
  required, and refused more than five minutes after the server's clock), the answer against its response schema.
  201 for a new fact, 200 for a retry with the same key (the first fact, nothing written) or `validateOnly` (the
  engine runs the write and rolls it back), 409 for the same key with another body, 422 for a change in built-in mode
  or another change number, 404 for no such change. The route counts in the record endpoint's request limit. Tests:
  `RecordEndpointTests` (the step with its grant, a deployment that arrives later taking its missing-approval flag
  from the fact while the first record keeps its own, a later cancellation; without the grant; a person, an AI client,
  an agent and the other workloads refused at the door; the retry and the conflict; the rules' refusals; every
  operation of the contract mapped behind its app role) and `EntraSignInTests.TheChangeToolsTokenReachesOnlyItsOwnRoute`
  (the production sign-in path with the test token issuer). The live directory read maps the app role to
  `authorization-reporter`.
- The attestation on the change page: `record_change_authorization` on the person entry needs no host route, and it
  follows the approval answer's step-up setting (`Product:WebApp:StepUp`). Tests:
  `WebAppApiTests.TheChangeManagerAttestsOnTheChangePage` (the change manager attests as the person; Claude Code
  acting for him and a person with no attester role are refused; the same key returns the first fact) and
  `WithStepUpOnAnAttestationNeedsAFreshSignIn`.
- The change tool's step samples (`../../samples/itsm-steps`): a bash and a PowerShell sample that call the route,
  fail soft, retry with the same key and send no stored secret, tested against the local stub of the record endpoint.
  The local server has a `change-tool` development persona with the app role; the demo binding's Workload Grant for
  it is the demo kit's.
- A configured trigger: accepting a tier decision on the decision page opens the review its tier answers name, in the
  same call (`WebAppApiTests.AcceptingATierDecisionOnTheDecisionPageOpensTheReview`); the answers alone open nothing,
  and the daily refresh, run twice as the timer runs it, opens nothing more.
- More tiers than three: the web app's reads on a four-tier configuration (Balanced with the fixture overlay
  `fixture-four-tiers`): the tier list, the questions, an intake's computed tier, the Overview counts in rank order, the
  register's tier facet and the application card (`WebAppApiTests.AFourTierConfigurationServesTheWebApp`).
- Not built here: the `ChangeAuthorization.Record` app role on a real app registration, which waits for a real
  tenant (`infra/README.md` declares it), and a vendor's own outbound step.

**2026-11-27, wave 5: the install commands and the seed bundles.** The local server has two install commands,
and no HTTP route reaches them: before version 1 no role is bound, so the person who can run `migrate` against the
database holds the install right.

- `bootstrap --preset <key> [--overlay <key>] --binding <file> --decider <Entra object ID>` refuses a store that has a
  version, then checks the presets and the client binding patch as version 1: an unknown preset, an overlay given as
  the full preset, or a group given a workload role is refused with the validator's reasons. It records the Principal
  Reference of each group the binding names (kind group, labeled as its binding is) that the store does not hold yet,
  and runs the engine's bootstrap with the binding: version 1 binds the product roles to the groups, the configuration
  change decision is accepted by the person named, the command is the client app of every write, and the seed bundle
  is kept. A binding file that also carries draft operations is refused by the engine, and the command removes the
  group references it recorded, so nothing is written. On the SQLite store, after the command the web app works with
  the bound roles at once, and a person in the configuration admin group makes the second change through an ordinary
  draft (`ServerCommandTests.BootstrapThenTheWebAppWorksWithTheBoundRoles`,
  `TheBootstrapCommandRefusesABindingWithDraftOperationsAndWritesNothing`,
  `ABootstrapWritesVersionOneDecidedByThePersonNamedAndKeepsItsSeed`).
- `upgrade-configuration [--dry-run]` finds the version in force, the seed bundle it came from (for a store from an
  earlier build, the presets its content names), and the seed this build's presets give for the same selection. It
  answers that there is nothing to upgrade when the two match, and returns an upgrade draft that is still open. When
  they differ, the engine's upgrade planner compares the three and the engine proposes the result as one Configuration
  Draft it creates itself (draft reason upgrade); the command keeps the new seed bundle with the draft's ID. Nothing
  changes until a configuration admin submits the draft and the change is accepted; where the separation rules ask for
  it, a second admin accepts it. A dry run plans and validates, and writes nothing (`AnUpgradeCreatesOneDraftAndKeepsItsSeed`,
  `WhenTheSeedsDifferADryRunPlansAndWritesNothing`, `UpgradeDryRunWritesNothing`, `ASecondUpgradeRunReturnsTheOpenDraft`).
- The seed bundles: a new host table, `host.SeedBundle` (Azure SQL migration `sql/0010-seed-bundle.sql`, by hand; the
  same table in SQLite). A row is the seed a version came from: the shipped presets and overlays composed as one
  bundle, never the client binding patch, with its preset keys, its Content Hash and when it was staged. The seed
  command keeps its bundle too. A bundle is kept once and never changes; the app identity reads and inserts rows and
  never updates or deletes them; a bundle whose content no longer hashes to its Content Hash is refused when read.
  **The host now requires schema version 10**, so a deployed database needs `migrate`. A SQLite file goes to its
  schema version 5 on first use, and a file at version 4 keeps its store keys as they are.
- The Azure SQL store tests: every class with Azure SQL cases (store conformance, approval outbox, seed bundles and
  engine parity) is in the one collection that never runs beside another, because the cases share one database and a
  version one case seeds moves the version another case's engine calls read. Each is marked `Store=SqlServer`, so a
  run against a new, empty database can take them alone (`--filter-trait Store=SqlServer`). They passed in one counted
  run against a new, empty Azure SQL database on 2026-11-28; an earlier run, on another new database, found one fault,
  in a test, which was fixed first ([sql/README.md](sql/README.md) has the counts).

**2026-11-28, wave 5 fix round 3: who ran the bootstrap, and a key answers only its own caller.** No route, table,
column or migration was added: the schema version stays 10.

- The `bootstrap` command names its decider, who never signs in, so the Audit Entry of version 1 also records
  `decider`, `deciderNamedNotSignedIn` and `installOperator`: by default the operating system account and the machine
  name (`ProductInstall.CurrentOperator`). The command's output reads "Decided by <object ID> (named, not signed in)
  as decision ..., performed by the bootstrap command, run by <operator>."
  (`ServerCommandTests.ABootstrapWritesVersionOneDecidedByThePersonNamedAndKeepsItsSeed`).
- A recorded idempotency key answers only the caller that recorded it: the same principal and actor kind, or for a
  Deployment Record the same Performed By stamps, and nobody else gets anything from the first call. A key another
  caller holds is recorded under the caller's own form of it (`caller|` and a SHA-256), so a change authorization
  report goes ahead as the step's own. On this date a deployment report under a key another caller's record holds was
  still refused as a conflict; since wave 6 (2026-11-30, above) it is recorded as that caller's own, as every other
  key is. The engine and MCP tests cover it (document 25, B25-26 and B25-27), and since wave 6 a host test sends a
  deployment key as a second caller. A key that starts with `caller|`, `approval-moved|` or `due-state|` is refused as
  malformed input, because the engine keeps those forms for its own keys: the engine tests cover it, and since wave 6
  a host test sends one to both deployment routes.
- `step_up_required` names both calls that ask for it, an approval answer and an attestation.

**2026-11-28, wave 5 fix round 4: the approval outcome route reads keys per caller.** No route, table, column or
migration was added: the schema version stays 10.

- The outcome route's own check before the engine (`ApprovalOutcomeEndpoint.Conflict`) takes an answer as a replay
  only when the runner itself wrote the Audit Entry under its key: the runner's principal with the approval runner's
  actor kind. An entry another caller wrote under the same key is theirs, so another responder's answer with the same
  outcome to a record that holds its final outcome is still the route's 409, and nothing is recorded
  (`ApprovalRunnerTests.AnotherCallersEntryUnderTheRunnersKeyIsNoReplayForASecondResponder`, with that entry seeded).
  On this date that was the one host test with another caller's entry under a key; the engine and MCP tests cover the
  rest. Wave 6 adds a person's entry under an engine key in the daily refresh's host test (2026-11-30, above).
- A key that starts with `caller|`, `approval-moved|` or `due-state|` is refused as `validation` with `error.field`
  naming the input field that carried it, `clientRequestId` or `idempotencyKey`, never the key's value (engine and MCP
  tests; since wave 6 also the host test `RecordEndpointTests.AKeyInAnEngineFormIs400`).
- The `seed` command's pages say what it does: it runs in Development, or in the environment named `Demo` for a demo
  install, and nowhere else.

**2026-11-26, wave 4b fix round 2: a withdrawn draft location frees its External Id (D-41).** The
store key of O25 (Data Platform and External Id) counts the locations in service: no Retired On, and not archived, as
the engine counts them (`StoreKeyScope.InServiceRows`). Before, a draft location withdrawn with an External Id kept its
value, and adding the same ID again passed the check and then answered HTTP 500. New Azure SQL migration
`sql/0009-location-key-in-service.sql` (by hand) removes the key rows that earlier builds kept for archived locations.
**The host now requires schema version 9**, so a deployed database needs `migrate` (a sandbox rebuild runs it). A
SQLite file goes to its schema version 4 and builds its store keys again on first use. `DataLocationKeyHostTests`
covers both sides on SQLite.

**2026-11-25, wave 4b: every web action demoed (D-41).** The owner check runs in a demo too:
`DemoDirectoryReader` answers an account state from the store's Principal References (enabled for a persona with none,
unknown otherwise), and the run says "checked in the demo's fictional directory". `seed/demo-inventory.json` adds one
item and leaves two out, so the first run of a demo opens a claim and raises two vanished items. Fixes the demo steps
found: a data move whose mapping would collide is refused (it answered an internal error), withdrawing a draft
application withdraws its ownership decision, and marking a registered application as holding no business data
answers within its output contract. Marcus Reed is the seventeenth demo persona.

**2026-11-25, wave 4b: the backend follow-ups (D-41).** The gap check runs in a demo: the Demo
environment, and Development with the directory mode Demo, bind `DemoInventoryReader` (the register's covered components,
the claims' items and the optional `seed/demo-inventory.json`, less the components that vanished), so `run_gap_check`
answers instead of `upstream_unavailable`; a run of more than one page no longer raises a false vanished claim for the
components of its earlier pages. The seed writes Published On on version 1, so "in force since" and the configuration
review date are stable. The local run offers seventeen development personas (`demo-marcus`, architect and change board).
The MCP request log line reports the request's database round trips. The Data tabs' later pages read the list the first
page worked out (60 seconds, emptied by any write); the decision log, the approvals, the measures, the owner list and the
Data tabs prefetch, and the leave reads its owners and reviews in two reads: at 2,000 applications every page of them
stays under its ceiling in `ReadSpeedTests` (for example `get_measures` 219 to 24 reads, the leave's preview 3.3 s to
0.3 s, the application card 1.2 s to 0.4 s). New setting `review-request-due-days` (14) in Balanced, so the replay
records carry the new Balanced hash. No table, column or migration: the schema version stays 8.

**2026-11-25, wave 4: the demo kit (D-41).** `src/demo/kit` runs the local demo in one command (`demo local up`, `down`, `status`), checks every scenario before a demo (`demo check`), asks expired story approvals again (`demo refresh`, through `renew_approval_request`) and prints the rebuild of a demo install (`demo sandbox rebuild --dry-run`). The host change: on a local run `DemoDirectoryReader` adds every login of a named persona to that person, so `demo-emily` and `demo-mike`, which carry the teams, make Emily Carter a member of Field Apps Support and Mike Donovan of Platform Team (before, the two teams showed no members locally; `DemoPersonaTests.OnALocalRunEverySupportTeamListsItsPersonas`). The demo director takes `--timeout` and proposes an exception about the Desk Booking calendar connector update, so work waits on the Change board. No table, column or migration was added: the schema version stays 8.

**2026-11-25, wave 4: the engine leftovers (D-41).** The REST API serves tools 99 to 102 with the same contracts as the MCP endpoint. The host gives the backend its approval outbox (`ApprovalOutboxPort` over `ApprovalOutbox`, `InProcessBackendOptions.ApprovalOutbox`), so a platform admin sends a failed or long-sent card again from the Admin page (`retry_approval_card`, person entry only): the row goes back to pending with no attempts used, a compare and set like the runner's own changes, and the call's Audit Entry names the person and the host row (`EngineLeftoverHostTests.APlatformAdminSendsAFailedCardAgainThroughTheRestApi`, `ApprovalOutboxStoreTests.ARetryPutsAFailedOrLongSentRowBackToPendingAndLeavesOtherRowsAlone`). `HostFacts.HoldsDemoEstate` carries `Product:WebApp:Demo`, so `get_demo_freshness` answers on a Demo install and on a local Development run that holds the demo estate, and not_found anywhere else. The seed's demo patch adds the measure targets the demo sponsor agreed. No table, column or migration was added: the schema version stays 8. A deployed database needs nothing new: the decision's Slide Back Signal is one more member of its JSON columns, and the two new settings arrive with the configuration (a rebuilt sandbox gets them from Balanced; an installed one through an upgrade draft).

**2026-11-25, wave 4: teams and committees (D-41).** The REST API serves the two new reads, `list_teams` (95) and `get_team` (96), with the same contracts as the MCP endpoint. A demo persona may name `teams`, fictional groups that bind no role: `DemoDirectoryReader` lists the persona among each team's members, and a request as the persona still carries only its role groups. The shipped personas put Emily Carter in Field Apps Support, Chris Walker in Finance Apps Support, Greg Wilson and Tyler Grant in Service Desk and Mike Donovan in Platform Team, and the development personas carry the same `Teams` (`DemoPersonaTests.OnTheDemoEstateTheTeamsAreTheCommitteesAndSupportTeamsWithTheirPersonas` reads the demo estate's 19 teams through the REST API as a persona). No table, column or migration was added: the schema version stays 8. A deployed demo install shows the support teams' members once it runs with this persona file.

**2026-11-25, the wave 3 verification fixes (D-36 to D-41).** On a demo install or a local run, `get_role_holders` answers `readFrom` "Demo personas" and names each fictional group for the role it is bound to ("Reader group (demo)"), as the binding check does; `DemoDirectoryReader` itself names a group "Demo group", never for one of its members, and leaves out a development login with no name of its own ("A configuration admin"), so the story's two configuration admins are the only holders. The answer to a runner's card says when every approval is in and the gate still holds the decision. No table, column or migration was added: the schema version stays 8, and nothing here needs a deployed database to change.

**2026-11-25, the wave 3 fix pass (D-36 to D-41).** The host gains the directory mode `Demo` (`Product:Directory:Mode=Demo`, Development or Demo only): `DemoDirectoryReader` lists role holders and answers the binding check from the fictional demo personas and their groups (the persona file on a Demo install, the development identity's personas locally), reads no Entra and holds no token; a Demo install with personas uses it whatever the mode. It knows no account state, so the owner check and the gap check still say the directory is not connected, and the demo has no app role assignments, so a workload grant reads as having none. Record links follow a request's own address only when the request is loopback. The MCP initialize instructions of both transports say people answer approvals on the decision page. The demo director runs Claude Code's part on a Demo install when `PRODUCT_DEMO_MCP_TOKEN` holds the operator's Claude Code token for the MCP endpoint (`--ai-token-env` names another variable); without it those steps are skipped, as before. The estate names Nicole Adams security owner of Customer Feedback Bot and Emily Carter technical owner of Mileage Claims (909 rows). No table, column or migration was added: the schema version stays 8. The deployed sandbox gets the Balanced wording changes (G2, the sensitivity answer) through a configuration change, and the estate changes when it is seeded again.

**2026-11-25, the demo data of the data taxonomy and the demo of every wave 3 screen (D-37, D-39, D-41).** The demo estate (906 rows) holds the demo data of the data taxonomy (`docs/architecture/data-taxonomy.md`): 22 data locations, 28 mappings, 30 confirmed data uses, the owners of data domains and locations with their accepted ownership decisions, and one tier answer; the 25-row domain tree is configuration, written by the generator into `seed/demo-binding.patch.json` (the demo configuration patch, compiled into version 1 by the seed command). A sixteenth demo persona, Chris Walker, is a second configuration admin. The demo director makes the data cards, a copy and a retention decision, a configuration change, the daily refresh and a security review request live. One runtime fix: the data checks read a tier answer as the tools store it, so DC-09 fires from a stored answer. No table, column or migration was added: the schema version stays 8. The deployed sandbox gets the tree and the data rows only when it is seeded again from these files (seeding fills an empty store only).

**2026-11-24, the reads and the write of the screens still missing (D-36, D-41).** The REST API serves tools 87 to 94 with the same contracts as the MCP endpoint: the configuration versions and drafts and one draft, role access (holders read live through the host's Graph client), the guidelines and playbook chapters, the measures and slide-back signals, the Admin page's status, the agents, and a security review request. The host gives `get_admin_status` the settings that are safe to show through `HostFactsReader` (`InProcessBackendOptions.HostFacts`): the environment name, the demo flag, the step-up mode, the refresh hour, the store kind and the schema version this build needs, and the approval outbox by state with its failed and long-sent rows; never a URL, key, connection string, client ID or tenant ID (`LeftoverHostTests.TheAdminPageShowsTheHostSettingsThatAreSafeToShow`). A platform admin retires a deployment target in the web app, and the record endpoint refuses a new deployment to it with the reason (`deployment.target-retired`). O15 gains Retired On and Retired Reason in its JSON columns: no table, column or migration was added, and the schema version stays 8.

**2026-11-24, the wave 2 leftovers (D-36, D-38, D-41).** The engine's daily due-state refresh runs: the
Functions app's timer `due-state-refresh` fires at five past every hour and runs the refresh, as the engine, in the hour
`Product:DueStateRefresh:HourUtc` names (off while unset); the local server's `refresh-due-states` command runs it once;
a platform admin runs it now on the web app (`run_due_state_refresh`, REST only). The store's call context names the
engine (`Entry` engine, actor kind engine) for every row it writes. With step-up sign-in on, the runner's claim answer says
`"delivery": "link-only"` and the flow template sends a link-only email instead of an answerable card. On a local run with
no public base URL, record links follow the request's own loopback address. One package was added for the timer
(Microsoft.Azure.Functions.Worker.Extensions.Timer 4.3.1, MIT, in `../../THIRD-PARTY.md`). No table, column or migration
was added: the schema version stays 8. The template in `infra/` does not set `Product__DueStateRefresh__HourUtc` yet, so
a deployed install runs no daily refresh until that app setting is added.

**2026-11-24, the data tools (D-36, D-37, D-41).** The REST API serves the ten data tools (76 to 85)
with the same contracts as the MCP endpoint: six reads for any role, and `save_data_use`, `save_data_location`,
`save_data_mapping` and `move_data_references` for a person in the web app (an AI client writes them on the MCP endpoint,
and only previews a move). A person's data use whose governing rule is never is refused on the REST API with
`rule_violation` and a message that names the rule and where it is set (`WebAppApiTests`). No table, column or
migration was added: the schema version stays 8. The deployed sandbox needs the data configuration rows of slices 1
and 2 through a configuration change before the data tools have anything to read.

**2026-11-24, the data taxonomy model (D-37, D-41).** Seven tables join the store: C47 Data
Classification, C48 Data Domain Level, C49 Data Domain, C50 Data Platform, O25 Data Location, O26 Data Mapping and O27
Data Use. SQLite and the in-memory store keep them with no change of schema. On Azure SQL a new migration,
`sql/0008-data-taxonomy.sql`, creates them as system-versioned temporal tables, adds the check that an Owner Assignment
names exactly one subject (an application, a data domain or a data location; every existing row names its application
and passes), creates the one security policy again over every table, and denies the app the new history tables;
`0001` to `0007` do not change. **The host now requires schema version 8**, so a deployed database needs `migrate`
before the new build starts. The store makes the same subject check before a write on both providers, and holds three
new store keys (a location by platform and External Id, a mapping by domain, location and origin, a data use by its
DU record number). The demo binding binds the new role data-governance-lead to a fictional group, played by Jennifer
Hughes. The new configuration rows reach a deployed install only through a configuration change (seeding fills an
empty store only); until then every configuration draft reports the missing link kind of category data location
(V17) and the two data settings (V38).

**2026-11-24, fixes from the wave 2 QA run, security review and product review.** The approval
runner's outcome route refuses a person's answer relayed from a card while step-up sign-in is on (a card then only
links to the decision page, D-38), and writes nothing. In the Demo environment only, the MCP endpoint takes the persona
header from the operator's AI client, so Claude Code acts for a persona on a demo install, stamped "Claude Code, demo
operator"; the operator's ID never reaches the store. `record_deployment` answers a person's hand-recorded deployment
(route person-in-app) without the HTTP 500 its output check gave. The demo estate makes Jason Brooks the sponsor of
Claims Triage Agent and Sarah Mitchell the deputy business owner of Legacy Timesheet App, and the demo director records
one deployment by hand. The intake request gains a Portfolio column, a JSON member of the row, so no migration was
added and the schema version stays 7. Request visibility, the refused-call budget (60 per caller and hour in the
ledger), leave dates and the restricted demand fields are in the MCP core (document 24, B24-14).

**2026-11-24, reads and writes for the remaining screens.** The REST API serves five tools to the
person entry only: the three above and `save_deployment_target` (a platform admin registers a place deployments land,
so `record_deployment` takes it) and `save_portfolio`. Every tool call that writes now leaves one audit entry, and a call
refused by a rule, a role or the AI rules leaves one in a transaction of its own (operation `call-refused`); both are JSON
rows of the existing audit table, so no migration was added and the schema version stays 7. New reads: the audit trail
(auditor and platform admin), the evidence pack, the AI activity, the tier assessment, the documentation list, the
deployment targets and the gap check runs; `save_dependency` writes the dependency map. The demo director, in a local
run, has Claude Code try to approve for Emily, so the AI activity shows the refused attempt.

**2026-11-24, completion and record fixes.** The REST API serves three tools to the person entry
only: `answer_approval`, and now `complete_review` (a review done once its outcome decision is accepted) and
`complete_change` (an authorized change closed with its result). An AI client on REST or MCP gets `ai_cannot_do_this` for
them, and the engine refuses an AI actor's done or completed on every path. The deployment record's AI-only code
approval flag is stored like the other flags; it is a JSON member of the row, so no migration was added and the schema
version stays 7. Seeded change authorizations, recorded as accepted with no approval request, now read
`settledBy: recorded`, so no page counts their approvals as missing. Step-up sign-in stays with approval answers only.

## What works today

### Build

`Product.Azure.sln` builds with 0 warnings and 0 errors. A clean first build of the Functions project may show the known
AZFW0108 notice (its extensions project is restored during the build); the next build shows none. The Bicep template in
`infra/` compiles with `az bicep build` with no warnings and no sign-in (checked before the demo persona switch added
the `demoPersonas` parameter on 2026-11-24; that change has not been compiled, because no Azure command was run for it).
The web app builds with `npm run build:app` in `../../ui/harness`, its type and package check is clean (`npm run lint`),
and its 607 unit tests pass (`npm test`; run of 2026-12-02).

### Tests

| Project | Total | Passed | Skipped | Failed |
|---|---|---|---|---|
| `tests/Product.Azure.Tests` | 308 | 307 | 1 | 0 |
| `tests/Product.Azure.Stores.Tests` | 313 | 210 | 103 | 0 |
The counts of the two Azure projects are from the run of 2026-12-02 in WSL, on the wave 7 tree. The one skipped host
test is the read speed timing (`ReadSpeedTests`), which runs only with `PRODUCT_TIME_READS=1`. Of the 103 skipped store
tests, 75 are the Azure SQL cases, which run only when `PRODUCT_TEST_SQLSERVER` names an empty test database; 24 are the
cases only the row stores support (such as row versions, store keys and a second create of one ID), which the in-memory
store skips; 3 are the opt-in measurement cases, which run only when `PRODUCT_MEASURE_SQLSERVER` names a database of
their own ([sql/README.md](sql/README.md), Measurements); and 1 is the opt-in collation witness, which also needs
`PRODUCT_COLLATION_WITNESS_OUT`. With a new, empty Azure SQL database named, the 313 cases of the wave 7 tree gave
285 passed, none failed and 28 skipped on 2026-12-02 (24 cases of the in-memory store, the one Azure SQL case that
needs a database of its own and the 3 measurement cases; the collation witness ran and passed), the 264 cases of the
wave 5 tree gave 240 passed, none failed and 24 skipped on 2026-11-28 ([sql/README.md](sql/README.md)), and the
270 cases of the wave 6 tree gave 243 passed, none failed and 27 skipped on 2026-12-01, when the three measurement
cases also ran once (sql/README.md, "Measured on 2026-12-01"). The engine
and MCP core suites are part of the solution too; the `test` check of `tools/ci.mjs` runs them. The run of 2026-12-02
(in WSL, so net10.0 only; the net48 targets run on Windows): 1,876 engine and MCP tests (engine 1,438, MCP 438), all
passing. The engine command line runs the 992 fixtures and the 14 replay records, all passing.

One host test, `DirectoryOptionsTests.LiveReadsWithoutTheManagedIdentityClientIdFailStartupOutsideDevelopment`, once
failed in a full run with "Cannot access a disposed object", the in-memory test server's report that its service
provider was already disposed. That report says nothing about the startup checks, so the startup failure tests now try
such a start again, up to three times; a start that fails a startup check is never tried again. The cause in the test
server is not found yet.

Known wording issue: in the `Recorded` directory mode, `get_role_holders` still answers `"readFrom": "Entra, live"`
(the MCP core writes that text whatever reader is bound). The data is the recorded, fictional set; nothing is read
live.

What the host tests cover, as counted at 210 tests on 2026-11-24 (the tests added since are named in the dated notes
above):

| Area | Tests |
|---|---|
| The directory reads: role holders, the owner check, role bindings and the gap check over recorded fictional responses, paging, 429 and 403 answers, foreign links refused, no token in a log or a wrong request (20); the on-behalf-of exchange with a fake token endpoint and the production JWT path (6); startup checks, no client secret anywhere (8); the product's own wiring (2); every directory request carries the marker that keeps it out of HTTP client traces, and the server's tracing leaves marked requests out (2) | 38 |
| Request limits per caller: 429 with `Retry-After` on each route group, one caller's count never limits another or another group, a new minute starts a new count, anonymous requests are never counted, the count lives in the store and survives a restart, the switches, startup checks, no object ID in the counter key | 27 |
| The approval runner: outbox rows in the engine's own commit, claims and leases, sent reports, idempotent answers, conflicts, the engine's expiry of a request and its judgment of a late answer, the refresh batch per claim, releases, restarts of the server, the routes closed to everyone but the runner (15); a rule that needs two answers: two different people, one person counted once, an AI's answer never counted, a rejection that cancels the other card, an expired request refused by the engine and restarted (3); the whole loop through the product's wiring, from an AI draft to a person's answer on a card to the web app's view of it (2) | 20 |
| The approver's ID: an agent user's, the approval runner's or the release pipeline's ID spelled another way (without hyphens, in braces, in parentheses) is refused and nothing is written (4); an agent user's answer in the usual form is a recommendation only, a self-approval is refused however the proposer's ID is spelled, an ID in capitals is stored in lower case, a second person's same answer that races the first is a conflict (4); an answer that says it was given before its request was made is refused (1) | 9 |
| Security probes: path spellings of the MCP endpoint on both transports, body size, browser preflights, proxy headers, response headers, the development identity guards, SQL passwords outside Development | 18 |
| The web app: off unless switched on, the page, its files and their caching, the Content-Security-Policy, nothing outside its folder, `config.json` for Entra sign-in and for a local run, startup checks, the Functions request delegate (8); a demo install: the demo flag in `config.json` and the seed in the `Demo` environment, refused in every other (2); the person entry: `/api/me` and `whoami` answer `person`, `SESSION_CONTEXT` names the person, a person files and submits an intake as the person, an AI client still writes only through the MCP endpoint and no tool approves, the Tool Policy and the engine refuse a person without the role or the decision right and nothing is written, only the declared web app, agents hold no role (7); a person answers the approval request they were asked through `answer_approval` and the engine moves the decision, with the person not asked, a missing typed reason and a second answer refused, and an AI client or a workload never answers an approval on any entry and nothing is written (2); the Approvals list and the decision page read through the REST API: the web app offers the person `answer_approval` on a request that asks them, an AI client reads the same list with no next tool, and the page evaluates the rules while the decision is proposed and shows the stored records once it is settled (1) | 20 |
| The demo persona switch (D-39), with Microsoft Entra tokens in the `Demo` environment: a demo operator acts as the persona the header names (its object ID, name and roles), and its write is stamped with the persona and the Client App label "Web app, demo operator" in the row, the audit entries and `SESSION_CONTEXT`, with nothing naming the operator; a persona the install does not name is refused and nothing is written; the header is ignored for an AI client on both entries, for an agent, and outside the Demo environment; a host with demo personas outside Demo refuses to start, and the personas are checked (fictional IDs only, one list, the file present, the web app known); `config.json` lists them only in Demo; the Functions request delegate switches as the local server does; the shipped personas play all fifteen human roles through the demo binding, with a second configuration admin | 9 |
| Sign-in refusals on every product route, the development identity switch, the core's token rules over HTTP | 9 |
| MCP endpoint: initialize, tool lists per caller, a read and a write tool, resources, the REST facade, the official SDK client | 9 |
| The health probes: anonymous, status only; 503 while the store refuses and ready again without a restart; 503 within the time budget when the store hangs, with no second check started; the budget's startup check | 6 |
| Tool list against the contracts on disk (names, schemas, annotations) through both MCP transports | 6 |
| The engine's refusals: approvals from an AI actor on every path, the record endpoint's role and grant | 5 |
| The approval responder: the runner never answers as itself, a Workload Grant holder never answers, an owner role's answer counts only from a current owner of the application, a run link is an https URL | 5 |
| The approval runner's flow template: it parses, calls only the runner and outcome routes, sends exactly the members each route takes, takes credentials only from environment variables, holds no secret | 5 |
| Microsoft Entra JWT bearer in Production with a test signing key: expired, foreign, unsigned and mis-addressed tokens (4); the Agent ID facet claims: an agent's user account holds no role, an agent identity is never the approval runner, an agent client is never the person entry (3) | 7 |
| The same routes and answers from the Functions wrapper's request delegate as from the local server, and the route table | 4 |
| Walkthrough replay (below) | 4 |
| Load: concurrent requests against one limit are counted exactly; many callers read and write at once with no server failure; concurrent duplicates of one deployment record one row | 3 |
| A server failure on a product route answers only the correlation ID, and outside Development logs the exception's type and stack, never its message | 2 |
| Response headers: every answer refuses framing, referrers and cross-origin reads; the web app's page keeps its own policy | 2 |
| Persistence across a restart | 2 |

### Replay parity

The MCP core's walkthrough (`src/demo/walkthrough/transcript.json`, 22 exchanges, 16 of them MCP calls) is replayed
against the local server on SQLite three ways: over raw HTTP, through the official MCP C# SDK client, and with the SDK
server transport behind the endpoint. Each replay is compared with a fresh in-process run of the core on the in-memory
store. Every outcome digest and every answer matches (correlation IDs masked), and both stores hold the same rows at
the end. A fourth test checks that the in-process run still answers what the transcript recorded.

### Local run

Run by hand on 2026-11-23 from the README steps, with the web app freshly built (`npm ci --ignore-scripts`,
`npm test`, `npm run build:app`) and the server started from the Release build that `tools/ci.mjs` makes, each store in
its own SQLite file outside the repository (`--Product:Store:Sqlite:ConnectionString`):

1. Seed: version 1 of the configuration (the Balanced preset with the demo binding) and the walkthrough estate,
   32 rows.
2. Start the server in Development on a loopback address with the development identity, the approval runner's routes
   and the recorded directory reads switched on. `/health/ready` answers `{"status":"ready"}` with the hardening
   headers; `whoami` answers that Emily acts through Claude Code as `ai-client-for-person` with the roles maker and
   requester, and that the agent user is `not_authorized`; the record call answers 201, then 200 for the same key.
3. The web app: `/app` redirects to `/app/`; the page carries its Content-Security-Policy and is not cached;
   `/app/config.json` offers the five `*-web` personas; three encoded paths outside the web app's folder answer 404.
   `/api/me` as Sarah on the web app answers her name, `person` and her role; Mike on the web app reads the platform
   admins from the recorded directory; a write tool on the REST API answered that the pages are read-only (this run came before D-36 opened the write tools to the person; the host tests cover the new answers). In headless
   Chrome (`ui/harness/scripts/a11y.mjs --app`), the Overview, Application 360, the dependency map, the timeline, the
   applications list, a missing page and the development sign-in open at 1280 and 390 pixels with no issue (14 page
   loads). The same check on the harness build (`npm run build`, then `a11y.mjs`) opens the four pages on their
   fixtures, and again with every tool failing, at both widths with no issue (16 page loads).
4. The approval loop of the README: Emily submits an intake through the MCP endpoint; the runner persona claims it
   (the claim's `refresh` reports nothing due) and reports the card as sent. Mike's ID without hyphens and in braces
   answers 400 on `approver`, and an answer that says it was given before the request answers 400 on `respondedOn`;
   Emily, Mike, Mike on the web app and the agent user get 403 on the outcome route. Then the runner posts Mike's
   approval with its Idempotency-Key. The answer counts; the decision stays proposed because the new intake has no
   business owner, which the answer's warnings say (`gate.not-ready`, `gate.requirement-owner-missing`). The same
   answer again returns the first result, and nothing is left to claim. 29 checks with steps 2 and 3, all passed.
5. A rule that needs two answers: a second store seeded with the README's two-answer options (the change authorization
   rule at Minimum Count 2, and Megan Ward as a second business owner of Inspection Scheduler; 33 rows). Emily submits a
   change; the engine opens two requests, each asking both owners. Emily, Sarah and Sarah on the web app get 403 on the
   outcome route, and Emily on the claims route. Sarah approves both cards: the first counts, the second does not
   (`approval.responder-already-counted`), and the engine opens a third request that asks only Megan. The runner reports
   an AI client's answer for Megan: stored as recommendation only, and the engine opens a fourth request. Megan approves
   it: two different people, and the engine accepts the decision. The same answer replays; another person's answer to
   that request is a 409; Emily on the web app sees two counting answers; nothing is left to claim. 27 checks, all
   passed.
6. Stop the process on the second store (killed, not shut down cleanly) and start it again on the same file. The same
   configuration version; the same approval status, field for field; the same answer replays; nothing to claim.
7. A load run on a newly seeded store (`load/run-load.mjs --requests 2000 --concurrency 32`, reads only, eight call
   kinds over the REST API and the MCP endpoint): 2000 calls in 7.7 seconds, 1850 answered 200 and 150 answered 429 by
   the request limits per caller, none failed and no server failure logged; 31 ms at the median, 608 ms at the 95th
   percentile, 1388 ms at the 99th. The 150 is the limits' arithmetic: each of the five AI client personas sends 150
   MCP calls against the default of 120 a minute, and each web app persona sends 250 REST calls, under its 300. So the
   counts repeat only for a run that starts on fresh counters and ends inside one UTC minute: a second run inside the
   same minute answered 200 to 250 calls and 429 to 1750. The times depend on the machine.
8. Before version 1 (a server on an empty store): both probes answer 200, the protected resource metadata names the
   resource and the issuer, `POST /mcp` with no token answers 401 with `WWW-Authenticate`, and a signed-in call answers
   `configuration_unavailable`. The engine command line's dry runs of guide S1 answer as the guide says: Balanced with
   the small-team overlay in activation mode is valid with no warning, the CoE baseline is valid with its two V29
   warnings, and a binding patch in the schema's format over Balanced is valid with no V37 warning.
9. Stop. Nothing left running.

The server refuses to start with the development identity switched on in the Production environment or on a URL that
is not loopback. Both refusals were checked by hand in the same run. Expiry was not tried by hand, because the local
server keeps real time and the demo's rules wait five or ten days; the tests move a manual clock instead.

### Read speed (wave 4, 2026-11-25)

The three heaviest reads of the web app, timed on the SQLite store by `ReadSpeedTests` (opt in with
`PRODUCT_TIME_READS=1`; the numbers below are from WSL Ubuntu on the author's machine, so the times depend on it).
Each database read is one round trip on Azure SQL. "Off" reads row by row, as before wave 4 (`EngineRuntime.BatchReads`
false, the same reads the wave 3 code made: 767, 616, 633, 76 and 75 on the demo estate); "on" is the read cache and the
key set reads of document 25, B25-23. The 2,000-application estate is the demo estate with its applications copied, each
with its owners, decisions, reviews, documents, deployments, changes, components, links, dependencies and data uses, and
pending approvals on every fourth copy (`ScaledEstate`).

| Read (persona) | Demo estate, 48 apps: reads off / on | Time off / on | 2,000 apps: reads off / on | Time off / on |
|---|---|---|---|---|
| Overview, `get_portfolio_summary` (Jason) | 766 / 22 | 141 ms / 53 ms | 27,099 / 22 | 45.1 s / 1.34 s |
| My work, `get_my_queue` (Sarah, owner) | 615 / 29 | 109 ms / 38 ms | 21,133 / 30 | 46.8 s / 1.12 s |
| My work, `get_my_queue` (Mike, platform admin) | 632 / 29 | 97 ms / 55 ms | 21,564 / 30 | 49.3 s / 1.25 s |
| Applications, `find_applications` (Emily) | 74 / 6 | 23 ms / 10 ms | 79 / 6 | 231 ms / 86 ms |
| Applications by owner, `find_applications` (Emily) | 73 / 6 | 28 ms / 8 ms | 2,079 / 6 | 15.2 s / 389 ms |

What it means: on Azure SQL each of these reads is one round trip, so over a slow connection a page's time follows the
count of reads, not the time to build the answer. The count no longer grows with the estate:
`ReadSpeedTests.TheHeavyReadsMakeAFewDatabaseReadsWhateverTheSizeOfTheEstate` holds every read to a ceiling (25, 34,
34, 8 and 8) on the demo estate and on 480 applications, and
`ReadSpeedTests.TheBatchedReadsGiveTheSameAnswersAsReadingRowByRow` shows 17 reads answer the same with the cache on and
off.

### The demo director

Run by hand on 2026-11-24 against a local server on a fresh SQLite store seeded with `seed/demo-estate.json` (681
rows), with the development identity on: `seed/demo-director.mjs` (README, "Make the demo's open work live") made 30
steps live as the fourteen demo personas: 4 intake requests (2 submitted with tier 2 answers, 1 drafted by Claude Code
through the MCP endpoint), 11 change requests (9 submitted), an architecture review request, 9 decision proposals, 2
owner changes and an owner leave, and 2 documents to confirm. A second run did nothing (30 steps already there), and a
run after a half-done one finished only the missing submits. Every persona except the auditor then had work of their
own in `get_my_queue` and `list_approvals`; the auditor answers nothing under Balanced and sees the open approvals of the
estate. Each of the 23 approval requests asked of a persona was tried with `answer_approval` and `validateOnly` (a dry
run): 21 would count, and the change manager's 2 on his own tier 3 proposals were refused by `no-self-approval-tier-3`,
as the rules say. The demo mode (a demo install, the operator's token and `X-Product-Demo-Persona`) was not run,
because no demo install exists yet; with a token the server refuses, the director stops before it writes anything.

**Since then (2026-11-24):** Balanced follows the process documents, so a
fresh run asks differently. An intake opens three consultation cards beside the platform admin's card; the ownership
steps ask the successor by name and the sponsor for the business owner role that changes hands (Safety Findings
Tracker: Megan Ward; Claims Triage Agent: Heather Collins); the new tier 3 data use on Field Knowledge MCP Server asks
Kevin Shaw's deputy and the security reviewer. The regenerated estate has 724 rows. The director was not run again
against this build; its own checks and step code are unchanged apart from the new proposal and the summary of who is
asked. The runner sends a card that names a person (Asked Principal) to that person only.

**Data for every wave 2 page (2026-11-24).** The estate (733 rows) and the director now give every page of the web app
rows to show (README, "Make the demo's open work live").
Run by hand on a fresh SQLite store seeded with `seed/demo-estate.json`, against a Release server on port 5081 with the
development identity on: 52 steps done, none failed; a second and a third run did nothing (52 already there). A
script then read each page's tools as the persona who uses it, and each had rows: the Demand page four scored requests
and one priority waiting; Deployments three AI-only code approvals, one recorded from Claude Code through the MCP
endpoint; Places thirteen targets with People Test; the gap check one finished run (33 items in one final page) with
two open claims, one claimed, one dismissed and one vanished (Timesheets); AI activity, for the AI lead, drafts taken
forward, edited first, withdrawn and waiting, three refused calls, one AI answer (a recommendation only) and three
AI-only code approvals; Reviews Quote Builder's architecture review done with the Design gate met; Changes the closed
Legacy Timesheet App removal change; the Retirement tracker of Legacy Timesheet App with steps 1 to 5 done and the
vanished component waiting; the exceptions register two standing exceptions and one waiting; the audit trail and
the Invoice Matching evidence pack. Every live step of the demo story was then tried with `validateOnly` as its
persona, and each would be written, except the data owner's own answer on the tier 3 data use, which
`no-self-approval-tier-3` refuses, as the story says. The demo mode was not run (no demo install).

**The data taxonomy and the wave 3 screens (2026-11-25, data taxonomy slice 5).** Run by hand on a fresh SQLite store on
WSL's own disk, seeded with `seed/demo-estate.json` (906 rows) and the demo binding, against a Release
server on 127.0.0.1:5081 with the development identity on and `--Product:WebApp:Demo=true`: the director made 63 steps
live as the sixteen personas, none failed, and a second run created nothing (63 already there; the owner change steps
first proposed their decision again, because the engine's statement no longer names IDs, and now find it by its
proposed changes). A script then read each screen's tools as the persona who uses it, and every one had rows: the six
wave 3 screens (Data with its domains, locations, mappings, uses and gaps; the data domain record; Configuration with
its rules, versions, drafts, presets and the draft record; Roles and access; Guidelines; Measures; Admin) and the
earlier screens. The Gaps tab counted DC-01 2, DC-03 2, DC-04 3, DC-05 4, DC-06 1, DC-08 2, DC-09 1, DC-10 13, DC-11 1
and DC-12 2 (each count is true of the estate: a recorded leave makes DC-04 3, four applications that use AI and declare
no data use make DC-10 13, and DC-13 shows once a retirement is proposed complete). The
live steps were then run as their personas: Visit Report Agent's use of safety findings with AI went from 0 of 2 to 1
of 2 when Kevin Shaw approved and to allowed when Nicole Adams approved; Emily Carter's save of Expense Assistant's
AI use of bank details was refused (422 `rule_violation`, naming the rule and where it is set); Chris Walker accepted
Ryan Sullivan's configuration change, and version 2 was in force; a proposed retirement of Legacy Timesheet App made
DC-13 appear. The server was stopped by its PID. The demo mode was not run (no demo install).

**The role-by-role accessibility pass (2026-11-25).** `ui/harness/scripts/a11y.mjs --app` now opens
every page of the routes (`ui/harness/scripts/a11y-pages.mjs`, 69 pages and views, each record page on a demo record;
the claim, gap check run and configuration draft the director makes are read first through the REST API), as three
development personas (`--personas`, default `demo-laura`, `sarah-web`, `mike-web`: a requester, an application owner and
the platform admin), at 1280 and 390 pixels, and on each page opens the first action sheet the persona sees: the sheet
gets the same checks, plus focus moving into it, staying in it, Escape closing it and focus going back to its trigger.
A unit test (`src/app/a11yPages.test.ts`) fails when a page kind of the routes is not on the list. Run on a fresh
SQLite store on WSL's own disk, seeded with `seed/demo-estate.json` and directed (63 steps, none failed),
against a Release server on 127.0.0.1:5084 with the development identity on and `--Product:WebApp:Demo=true`, with
Chrome on Windows: 612 page and sheet states (420 page loads, 192 open sheets), 12 with issues, all of them
`aria-controls` on a collapsed disclosure that names a panel not rendered yet (the register's Owner filter, and each
guideline's toggle on the Guidelines page). Every sheet passed. The first run, three personas in parallel, passed the
REST API limit of 300 requests a minute per caller (`Product:Limits:ApiPerMinute`), and the 429 answers left KPI tiles
on Demand, Portfolios and the Data gaps tab marked as loading for good; the run that counts was made with that limit
off (`--Product:Limits:ApiPerMinute=0`, this server only). The server was stopped by its PID.

**The wave 4 accessibility pass (2026-11-25).** The page list (`ui/harness/scripts/a11y-pages.mjs`) now has 87 pages
and views: the Teams list (all, committees, support teams, a text search), three team pages (a committee, a support
team, a role group), the register's uses AI filter, the audit trail by client, and one entry for each wave 4 sheet that
is not a page's main action. Such an entry (`sheetOnly`) opens only its own trigger: "What depends on it?" on Application
360, a place and a data location, "Record a decision" on Measures, "Import data domains" on Configuration, "Ask again"
on My work and the decision page, and "Send again" on Admin. `--clock-days <n>` moves the page's clock ahead, so "Ask
again" (a request's last 48 hours) can be checked on a fresh store. Run on a fresh SQLite store (balanced preset, the
demo binding and estate, 909 rows), directed (64 steps, none failed), against a Release server on 127.0.0.1:5084 with
the development identity, `--Product:WebApp:Demo=true`, `--Product:Directory:Mode=Demo` and the API limit off as in wave
3, with Chrome on Windows: 744 page and sheet states for the three personas (522 page loads, 222 open sheets) passed
the script's own checks, and so did "Import data domains" as `config-admin-web` and "Ask again" as `demo-laura` with
`--clock-days 4`. The harness target passes too. The same pass with axe-core 4.13 (`--axe`) found two rules on pages
built before wave 4, none on the Teams pages or any sheet: `link-in-text-block` (links inside a sentence drawn with
`font-normal`, no underline and 1.12 to 1 against the text around them, on My work, Approvals and a data domain) and
`target-size` (16 px links stacked 2 px apart in link-only lists, and the Timeline's 10 to 12 px markers at 1280 px).
Not reached: "Send again" (a local run has no card that needs a look) and "Ask again" on the decision page (its demo
decision, DEC-0101, is accepted). The server was stopped by its PID.

**The wave 7 accessibility pass (2026-12-02).** Two WCAG 2.2 rules are now checked by script, from one rule module with
no package (`ui/harness/scripts/a11y-rules.mjs`): label in name (2.5.3) and target size (2.5.8). `a11y.mjs --app` runs
them on every page and open sheet beside its own checks, and the end-to-end suite runs them at the end of every step at
both widths. The first sweep, before any fix (`demo-laura`, `sarah-web` and `mike-web`, `config-admin-web` for "Import
data domains", `--clock-days 4` for "Ask again", at 1280 and 390 pixels, sheets on), found 1,948 hits on 272 controls
(1,703 label in name, 245 target size) in 345 of 758 page and sheet checks, and no hit of the script's other rules. The
fixes give names that start with the visible words and make standalone small links at least 24 px tall
(`app/a11yLabels.ts`, and `small` on `TextLink` and `LinkButton`). The second sweep, on a fresh store built from the
fixed tree, found 0 in all 758 checks; after the fix rounds, 740 page and sheet checks found 0 hits of any rule (5,691
names and 31,392 targets checked), and the two "Ask again" pages with `--clock-days 4` found 0 in 18. The harness target
passes 16 of 16, a small link that holds a record number among them. The end-to-end writing run on a fresh local store
reported 0 issues at 215 step ends at each width. The `a11y.mjs` sweep with `--axe` on the verified tree, cross-checked
with axe-core's matching rules, found 0 issues. This is still not a claim of conformance.

### Security posture today

- Production sign-in is Microsoft Entra ID JWT bearer with app roles. The development identity lives only in the local
  server and needs the Development environment, an explicit switch and a loopback request. The development clock
  (`Product:DevClock:DaysBack`) needs all of that and the SQLite store too, and the engine never reads the setting.
- The engine runs as the caller. People get product roles only through Entra groups bound in the configuration.
- The web app's tokens are the person entry only for the client IDs the host declares, matched against the token's
  verified `azp`; any other client is an AI client acting for the person and passes the Known Client check. Agent users
  and agent identities hold no role on any entry, whether a Principal Reference or the token's own Agent ID facet
  claims (`xms_sub_fct`, `xms_act_fct`) say so, and an agent client is never the person entry. On the person entry the
  REST API serves the person's write tools (D-36) through the same Tool Policy roles and engine guards as the MCP
  endpoint; on the REST API an AI client's write tool answers `not_found`, so an AI client writes only through the MCP
  endpoint. `answer_approval` (D-38) is served only on the person entry: an AI client gets `ai_cannot_do_this` on the
  REST API and on the MCP endpoint, which does not list it.
- AI clients never approve: no tool an AI client is served approves; a person answers through `answer_approval` only
  after the engine's approval answer check allowed it for the signed-in person the request asks; the approval outcome
  endpoint and the runner's routes take only the approval runner's app-only token and then require its current Workload
  Grant, which an agent identity never holds; the engine refuses an approval outcome from any other actor; an answer from a responder whose Principal Reference is
  not a user is stored as recommendation only, in the engine and again at the endpoint; an answer whose responder is a
  workload (the runner itself or a Workload Grant holder) is refused; an owner role's answer counts only from a current
  holder of that owner role, as the product's own Owner Assignments show. The engine counts one person once per
  requirement, so a rule that needs two answers needs two different people, and it never counts an answer given after
  the request expired. Only the approval runner may run the engine's approval refresh, which writes only expired,
  cancelled, Counts Toward Requirement and new pending records, never an answer.
- One person has one ID. The outcome endpoint takes the approver's object ID only in the 36-character form with hyphens
  and stores it in lower case, so another spelling of an agent's, a workload's or the proposer's ID cannot pass the
  checks that tell people apart. The engine compares principal IDs in one form too, for the count of one person once
  and for every separation rule. An answer that says it was given before its request was made is refused, and a second
  person's same answer that races the first is a conflict.
- Every signed-in caller's requests are limited per route group and minute, counted in the store, never in a server's
  memory; over the limit the answer is 429 with `Retry-After`. On a demo install, the operator's requests as the demo
  personas are counted apart, under `Product:Limits:DemoOperatorPerMinute` (default 1,200 a minute; document 24,
  B24-21). Every answer refuses framing, referrers and
  cross-origin reads, and every answer outside the web app carries a Content-Security-Policy that lets nothing load.
- A server failure on any route answers a failure envelope with only the correlation ID; outside Development the log
  keeps the exception's type and stack, never its message. A request the client canceled, or whose body it cut off,
  is one information line, never a failure. Outside Development every answer carries Strict-Transport-Security, and in
  any environment every answer to a request that came over https (directly or through the platform's front end) does,
  except to a loopback host. The MCP endpoint answers 401 with its challenge to any message before sign-in. Telemetry
  names every caller by a salted hash, with a salt made for the process when none is configured.
- No route forwards a caller's token. The directory reads exchange it at the Microsoft Entra token endpoint for a new
  token for Microsoft Graph or the Power Platform API, and only that token leaves the service. Their request URLs name
  people, so they stay out of the request logs and, with Azure Monitor on, out of the HTTP client traces.
- Step-up sign-in for a person's approval answer is the host setting `Product:WebApp:StepUp` (Off by default and in
  the demo; FreshSignIn or AuthenticationContext). With it on, an answer without the fresh sign-in answers
  `step_up_required` (401) with a claims challenge and writes nothing (document 26, B26-9;
  `WebAppApiTests.WithStepUpOnAnAnswerNeedsAFreshSignIn`, `StepUpCheckTests.AFreshSignInMustBeWithinTheMaximumAge`).
- No secrets in files. The Azure SQL connection uses a managed identity; outside Development the server refuses a
  connection string with a password and any configured client secret; the directory reads use a federated identity
  credential that trusts a managed identity.

## Designed but not built yet

- **The rest of the notice delivery in a tenant.** Built (wave 10, W10-03, above), and the Teams message as the Flow
  bot is seen working (2026-12-11). Still unproven in a tenant: a notice email, whether a group's member list leaves out
  agent users, and a notice the runner cannot address. The Azure SQL row security around a final Approval Record does
  not name the actor kind engine (document 25, B25-18, choice 9).
- **Step-up sign-in beyond approval answers and the attestation.** The pages call the person's write tools (D-36) and answer approvals on
  the decision page (D-38), and the web app's "Acting as" menu sends `X-Product-Demo-Persona` on a demo install
  (D-39). Step-up sign-in covers approval answers and the attestation of a linked change only; step-up for tier 3
  and configuration changes is not built.
- **The approval runner in a tenant.** The flows are a template (`flows/README.md`), run in one tenant for the demo install. Not checked there: a
  secretless way for the flow's HTTP action to sign in (the template uses a certificate in a Key Vault-backed
  environment variable, so its grant has `usesFederatedCredential` false, which no check reads yet), the responder
  output of the Approvals connector, whether group member listing leaves out agent users, and the 28-day wait limit.
  For a product role the runner cannot leave out a group member whose answer already counts. A card for a request the
  engine moved stays in the first person's action center until someone cancels it there.
- **The least Microsoft Graph and Power Platform API permissions** for the directory reads (document 24, spike 14).
- **Deployment.** The azd template in `infra/` has been provisioned as a demo install with fictional data and the
  persona switch on. Still to do for a real install: a run of the `bootstrap` and `upgrade-configuration` commands
  against a real install's database (both are built and tested on the SQLite store), a run on Azure SQL of the retry
  rule for the error a failover returns at the moment the connection breaks (number 0, class 20; the store now retries
  it for a read after the open and never for a commit whose outcome is unknown, built and tested offline in
  `SqlTransientRetryTests`), a run on Azure SQL of the indexes for the engine reads whose cost grew with the rows in a
  table (`0011-promoted-indexes.sql` and the SQLite expression indexes, built and tested offline in `ReadGrowthTests`;
  [sql/README.md](sql/README.md), "Reads that grow with the rows"), and a check that the real Functions worker behaves
  as the tests' request delegate does. Also not built: the engine endpoints
  other than the approval outcome and the runner's routes, the separate approval writer database principal, ledger
  digest storage and the private data tier option.
- **Typed schema.** Both stores keep each row's columns as JSON beside a few real columns. Of the logical model's 86
  store keys, the database now enforces 83: 5 through unique indexes (version number per configuration set, the
  deployment idempotency key, the audit request key, since wave 8 the State Snapshot day, from `0012`, run on Azure SQL
  on 2026-12-06, and since wave 10 one open Fix Request per item, from `0014`, run on Azure SQL on 2026-12-16) and 78 through
  the store key table (`sql/0006-store-keys.sql`).
  The engine's record numbers come from a counter table (`sql/0007-record-numbers.sql`, `host.RecordNumber`; the same
  table in SQLite), which reserves the next number after the highest the table holds (document 25, B25-9). A deployed
  database needs `migrate` to reach schema version 15 (wave 10: `0015` adds the notice outbox). 15 of those 83 are
  held on scoped terms, each to match what the engine writes and checks: the 10 configuration alternate keys count
  active rows only, Technical Component Link Kind and External Id counts components with no Retired On, Data Location Data Platform and External Id counts the
  locations in service (no Retired On, and not archived), Data Mapping's key counts open rows (no Ended On, as the
  model's key says), Fix Request Signal Key, Item Entity and Item Id counts open requests (a filtered unique index), and
  List Value Key is held as Value List and Key, because every shipped preset uses one value key
  in several lists, which the model's Key within the set would refuse. The other 3 are held back on purpose, because a
  documented engine behavior writes rows they would refuse (`sql/README.md`). A test lists every key, and every
  narrowing, so a new one cannot slip by
  (`LogicalModelConformanceTests.TheStoresHoldEveryStoreKeyOfTheModelButTheOnesHeldBack`). The fully typed schema the
  model generator drafts is the target of a later migration; it still holds the model's keys as stated, so its List
  Value key would refuse the shipped presets, and its Data Mapping and Fix Request keys are not filtered to open rows.

## Engine and MCP core changes

`ENGINE-CHANGES-NEEDED.md` has each with its reason and workaround.

| Item | Change | State |
|---|---|---|
| 1 | The caller entry, so the web app acts as the person | Done; the REST API uses it for the web app's tokens |
| 2 | A public mapper for the record tools' data | Done; the record endpoint answers through it |
| 3 | A public engine to error map | Done; the record and approval endpoints map through it |
| 4 | A public read-only view of the compiled logical model | Done; the stores' entity catalog reads it |
| 8 | A failure callback on the MCP core | Done; the host logs failures there |
| 11 | `ai_cannot_do_this` only for an AI caller, and the runner's different second answer as a conflict | Done; the outcome endpoint answers the engine's 409 |
| 12 | The approver's principal kind from its Principal Reference | Done; the endpoint keeps its own check as a second layer |
| 13 | One Approval Record per required answer | Done; the runner sends one card per record |
| 14 | Approval expiry and restarts | Done; every claim runs the engine's approval refresh |
| 15 | A person answering their own approval on the product's page | Design needed |
| 19 | A timely answer that reaches the product after the refresh expired its record | Design needed |
| 5 | Pass the resolved actor to the store for `SESSION_CONTEXT` | Optional |
| 6 | Match role bindings by app role value as well as group | Optional |
| 9 | Let the runtime name the operation of a transaction | Optional |
| 10 | Allowed transitions of final rows in a stored procedure | Optional |
| 16 | The engine checks an owner role's answer against Owner Assignments and refuses workload responders | Optional; the endpoint does both before the engine runs |
| 17 | The same outcome from another responder as a conflict | Optional; the endpoint answers 409 first |
| 18 | A warning for a late answer | Optional |
| 7 | Asynchronous storage and live read ports | Later |

## Package licenses

Every package this folder restores is listed in `../../THIRD-PARTY.md` (section ".NET: adapters/azure"), and every
package of the web app in its section "Node: ui/harness only". Two transitive Microsoft packages carry the Microsoft
Software License Terms instead of MIT, Apache 2.0 or BSD: the native SQL Server network layer that
Microsoft.Data.SqlClient brings (Microsoft.Data.SqlClient.SNI.runtime), and the sign-in broker runtime that the
SqlClient Azure extension brings (Microsoft.Identity.Client.NativeInterop). They are restored from NuGet under
Microsoft's terms and are not part of this repository's MIT-licensed source. Giving SqlClient its token through a
callback in place of the Azure extension would remove the broker runtime from every build; that change needs a live
Azure SQL database to verify and is not made yet.

The accessibility check (`ui/harness/scripts/a11y.mjs`) can also run axe-core from a file the person running it
provides. axe-core is licensed MPL-2.0, so it is never a dependency of any package here.
