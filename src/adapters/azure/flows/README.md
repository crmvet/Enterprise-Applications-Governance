# flows: the approval runner as Power Automate flows

The product never approves anything. A person approves, on a Power Automate approval card in Outlook, Teams or the
Power Automate action center, and the engine decides whether that answer counts. This folder holds the template of the
**approval runner**: two solution-aware cloud flows in the client's tenant that carry approval requests from the
product to the people asked, and carry each person's answer back (document 23, S1; working default Q19), and since wave
10 a third flow that delivers the reminders, escalations and flag notices of the product's daily check by Outlook email
or a Teams chat message (document 23, S2; "The notices" below).

Early work, not a release: nobody has imported this template into a tenant yet, so no card has gone out from it. The
tests check the template's files, and a stand-in plays the runner in the local steps. "Not verified yet" at the end
lists what a first test import must confirm.

The runner is optional: a person can answer every approval on the product's decision page, where Teams and Outlook
messages link. The setup steps are guide [S5](../../../docs/setup/S5-connect-the-approval-runner.md), the day to day is
guide [A4](../../../docs/admin/A4-approval-runner-operations.md), and the Admin page's outbox and "Send again" are in
[`admin.md`](../../../docs/admin.md#the-admin-page).

| File | What it is |
|---|---|
| `approval-runner/solution.json` | The solution manifest: its name, the six environment variables, the six connection references and the three flows. `{{prefix}}` stands for the client's publisher prefix |
| `approval-runner/workflows/pull-approval-requests.json` | The parent flow. Every five minutes it claims waiting requests from the product's API and starts the child flow once for each |
| `approval-runner/workflows/send-card-and-wait.json` | The child flow. It sends one approval card for one request, reports the card as sent, waits for the first answer and posts it to the product. With step-up sign-in on it sends a link-only email instead, reports it as sent and stops |
| `approval-runner/workflows/deliver-notices.json` | The notice flow (wave 10). Every five minutes it claims waiting notices from the product's API, sends each by Outlook email or a Teams chat message from the Flow bot, and reports it as sent or gives it back |
| `build-solution.mjs` | Writes the unpacked solution for one prefix, outside the repository, for `pac solution pack`. Node 20 or later, no packages |

Nothing generated is kept here: no solution XML, no zip, no tenant ID, client ID, certificate or URL of a real tenant.
The tests in `../tests/Product.Azure.Tests/FlowTemplateTests.cs` check that.

## How it works

The runner pulls. The product's API keeps an **approval outbox**: when the engine opens an Approval Record, the same
database transaction adds an outbox row, and when the engine writes the record's final outcome the same transaction
settles the row. The runner reads the outbox through three routes and answers through a fourth. All four take only an
app-only token with the `Approval.Write` app role, and the product serves the caller only when it holds a current
Workload Grant for the `approval-writer` role in the configuration in force.

| Step | Flow | Call |
|---|---|---|
| 1. Claim | Parent, every five minutes | `POST /engine/v1/approval-runner/claims` with `{"max": 10, "leaseSeconds": 900}`. Before it leases anything, the product has the engine expire the requests past their Expires On, open their restarts, cancel what settled decisions still hold open, and move a request whose asked people can no longer answer to someone who can, as the runner. The answer lists each leased request: the Approval Record and Decision IDs, a claim ID, the card's title and Markdown details (text a person or an AI client wrote is escaped), an https record link, Requested On and Expires On, whether a typed reason is required, whether it is a consultation, the channel, who to ask, and the configuration keys to answer with |
| 2. Start the child | Parent | One child run per request, up to five at a time |
| 3a. Link only? | Child | With step-up sign-in on (`Product:WebApp:StepUp`), the claim says `"delivery": "link-only"`, on the claim and on every item. The child then sends each person an email (Office 365 Outlook, **Send an email (V2)**) whose subject is the product's title and whose body holds only fixed words and the record link, reports it as sent with the card reference `link-only:<recordId>`, and stops. It creates no approval and waits for nothing: the person answers on the product's decision page, where the fresh sign-in is checked (D-38). A failed email gives the request back (`send-failed`). With step-up off the claim says `"delivery": "card"` and the steps below run |
| 3. Resolve who to ask | Child | For an owner role, the people the product lists (users only): those the engine asked when it opened the request, less anyone who can no longer answer. For a product role, the members of each Entra group bound to it, through the Office 365 Groups connector, keeping only members whose type is `#microsoft.graph.user`. No one to ask: the child gives the request back (`release`, reason `no-approvers`) |
| 4. Send the card | Child | Approvals, **Create an approval**, type Basic (first to respond), assigned to the resolved users by object ID, reassignment off, with the product's title, details and record link |
| 5. Report it | Child | `POST /engine/v1/approval-runner/items/{id}/sent` with the claim ID, the approval's name as the card reference and the run's link. The child then answers the parent, so the parent's run ends |
| 6. Wait | Child, in parallel with step 5 | Approvals, **Wait for an approval**, at most 27 days |
| 7. Post the answer | Child | `POST /engine/v1/approval-records/{id}/outcome` with the responder's object ID, the outcome key for Approve or Reject from the claim's hints, the actor kind key for a person, Responded On, the comments as the typed reason, whether the responder was among the users asked, and the run's link, with the header `Idempotency-Key: <recordId>:<responderId>:<respondedOn>` |
| 8. Give it back | Child | On a timeout, a failed card or a refused answer other than 409: `POST /engine/v1/approval-runner/items/{id}/release` with a reason from a closed list. The request is pending again with one more attempt, and becomes failed after `Product:ApprovalRunner:MaxAttempts` |

What the product does with the answer:

- The engine counts an answer only from a person who signed in as a user, holds the role the card asks for and passes
  the separation rules. An answer from an AI client, an agent user, an agent identity or any other non-user principal
  is stored as recommendation only. When the responder's Principal Reference records a non-user kind, that kind
  replaces the one the runner sent. When the Office 365 Users lookup of the responder fails, the child sends
  `service-principal`, so the answer is stored but never counts.
- The engine counts one person once per requirement: a second answer from someone whose answer already counts does
  not count again.
- The same answer sent again with the same Idempotency-Key returns the first result and writes nothing. The same key
  with another body is a conflict. Another answer for a record that already holds a final outcome (an answer, expired or
  cancelled) is a conflict (409), never a second outcome.
- An answer given at or after the record's Expires On is kept but does not count. When an answer does not count, the
  engine opens a new request for the same requirement in the same transaction, and the next poll sends its card. A
  request the engine expired or cancelled is never offered again, and an answer to it is a 409.

### One card per Approval Record

The engine opens one Approval Record for each required answer (document 23, S1, step 3), and each record holds one
answer. So every card is **first to respond**, whatever the rule's Approval Mode says: the first answer is the record's
answer, and a later answer to the same record is refused.

- A rule with **Minimum Count above 1** (the strict separation overlay asks two change board members to decide an
  exception) gets that many records, so that many cards, and is met when that many different people have approved.
  **Everyone must approve** is met at Minimum Count too.
- A **sequential** group opens one step at a time: the next step's record opens when the earlier step is satisfied.
- For an owner role, the product leaves out of the next card the holders whose approval already counts. For a product
  role the child lists the group's members and cannot tell who already answered, so a person may get a second card for
  the same requirement; that answer does not count, and the engine asks again.
- When the decision is accepted or rejected, the engine cancels the records still pending, and their cards reach
  nothing (below).

### When the person asked can no longer answer

When an owner can no longer act (their confirmed leave date has come, or their account is disabled or deleted), the
engine cancels each open request that asks only people who cannot act and asks it again of the deputy or another holder
who can (document 23, P08). It does so when a leave is recorded or confirmed, in the owner check, in the daily due-state
refresh, and in the claim's own refresh, before any card goes out. A consent is never moved, nor a product role request,
nor a request nobody else can answer.

- One commit cancels the old request and opens the new one, so the old request's outbox row settles as `cancelled` and
  the new request gets its own pending row. The claim's `refresh` counts the new requests as `movedRecords` (they are
  also counted in `cancelledRecords` and `openedRecords`).
- The new card's details say, in fixed words, that the request is asked again because the person first asked can no
  longer answer it. They never give a date or a cause.
- For an owner role or a request by name, the product leaves out of the card anyone who can no longer answer, and an
  answer relayed from such a person is recorded as from someone who does not hold the role: it never counts, and the
  engine asks again.
- The first card cannot be withdrawn (below). An answer to it is a 409 whose message names the request opened in its
  place. The child does not give the request back for a 409.

### On a demo install: the presenter

A demo install's people are fictional, so no card asks them could reach an inbox. With
`Product:WebApp:DemoPresenterObjectId` and `Product:WebApp:DemoPresenterFrom` set (wave 10; a demo install only), the
product hands the runner cards for one real account, the presenter. The flows need no change:

- Each item asks one principal, the presenter, and no group. Its title begins "For <persona label>: ", its details say
  the answer counts as that persona's, and `demoPersona` names the persona.
- Only the requests of a decision a demo operator asked live, through the persona switch at or after the start, come to
  the runner (and the later requests of a decision whose earlier request already went to the presenter). The story's
  requests, the requests the demo keeper asks again and anything asked before the start are settled as `cancelled` in
  the outbox with no card; they stay open on the decision page. The claim counts them in `demoPresenter`.
- The child posts the presenter's answer as it posts any answer. The product records it as the answer of the persona the
  card named, with the Idempotency-Key rewritten to name the persona, and the audit entry reads "approval runner, demo
  presenter". A request no persona stands for gets no card, and a presenter's answer to it is refused (403).

### The notices: the third flow (wave 10)

The product's daily check (the due-state refresh) records each reminder, repeat, escalation, overdue review, expired
approval request and flagged deployment as an Audit Entry, with who to tell and the channel (document 23, S2). Since
wave 10 the same database transaction adds a row to a **notice outbox**, and the runner's third flow, "Approval runner:
deliver notices", pulls from it. Same identity and checks as the approval routes: an app-only token with
`Approval.Write`, a current `approval-writer` Workload Grant, and `Product:ApprovalRunner:Enabled`.

| Step | Call |
|---|---|
| 1. Claim | Every five minutes: `POST /engine/v1/notice-runner/claims` with `{"max": 10, "leaseSeconds": 900}`. Each item: the Audit Entry ID, a claim ID, the notice kind, the channel (`outlook`, else `teams`), a subject line, a short plain body and an HTML body (the product's words; text a person wrote is encoded), the record link (the decision page for an approval notice, the record's page otherwise) and `recipients`: `principalIds` (the people the notice names, the current holders of its owner role and, for an escalation to the deputies, its deputies, users who can still act only) and `groupIds` (the Entra groups bound to the roles it names). A notice with nobody to tell, or about a record that is gone, never reaches the flow: the product settles it as skipped |
| 2. Resolve addresses | For each person, Office 365 Users **Get user profile (V2)** (the mail address, else the user principal name); for each group, Office 365 Groups **List group members**, users only. A person the directory cannot find is left out |
| 3. Nobody to reach | No address for the notice's channel: `POST /engine/v1/notice-runner/items/{id}/release` with `"reason": "no-address"` |
| 4. Send it | `outlook`: Office 365 Outlook **Send an email (V2)** to every address, with the product's subject and HTML body. `teams`: Microsoft Teams **Post message in a chat or channel**, posted as the Flow bot in its chat with each person (by user principal name), with the HTML body |
| 5. Report it | `POST /engine/v1/notice-runner/items/{id}/sent` with the claim ID, the message reference (the run's name and the Audit Entry ID: a Foreach gives no item index) and the run's link. The notice is delivered and never changes again |
| 6. Give it back | The email or a Teams message failed: `release` with `"reason": "send-failed"`. The notice is pending again with one more attempt, and becomes failed after `Product:ApprovalRunner:MaxAttempts` |

On a demo install with a presenter, every notice goes to the presenter alone, its subject beginning "For <persona
label>: "; notices recorded before `Product:WebApp:DemoPresenterFrom`, and notices no demo persona stands for, are
skipped, and `Product:WebApp:DemoPresenterNoticesPerDay` (default 3, 0 sends none) caps them per UTC day. The Admin page
shows the notices recorded and, apart from them, the notice outbox by state: delivered is only what the flow reported
sent.

### Pull, not push

Document 23 (S1, bindings) has the API push each request to an HTTP-triggered flow. This template pulls instead: the
API stays inbound-only, with no outgoing credential, no timer and no queue to run. The cost is the poll interval (five
minutes by default) and the Power Platform requests of the polls. This is a proposal for the design pass. On the
product's side a poll with nothing to do costs no database time: with the work signals on (the template's default), it
is answered from a small blob and the serverless database can pause ([`../README.md`](../README.md), "The work
signals").

## Before you import

1. **An approvals environment.** A Power Platform environment with Dataverse, used only for the runner. Microsoft
   ([Get started with approvals](https://learn.microsoft.com/power-automate/get-started-approvals)): "When you create
   approval flows, they're saved in Dataverse." The environment then holds the cards' titles and details, not the
   product's records.
2. **The runner's identity.** An app registration with a certificate credential, and on the product's API app
   registration the app role `Approval.Write` assigned to the runner's service principal. Then record a Workload
   Grant for the `approval-writer` role for that service principal, with a reason and an expiry, through a configuration
   change, and a Principal Reference that records it as a service principal. The grant records whether the identity
   uses a federated credential: this one does not (it uses a certificate), so its grant has `usesFederatedCredential`
   false. The schema says a false value is flagged, but no check in this release reads the column yet (guide S5, open
   point 1). No secretless way for a cloud flow's HTTP action to sign in to an Entra-protected API was confirmed for
   this template.
3. **Key Vault.** Two secrets: the certificate as base64 PFX content, and its password. The HTTP action's Active
   Directory OAuth authentication with the certificate credential type takes both (`pfx` and `password`; for the
   password, Microsoft's table for the same HTTP action in Azure Logic Apps reads "Yes, but only for the "Certificate"
   credential type";
   [Secure access and data for workflows in Azure Logic Apps](https://learn.microsoft.com/azure/logic-apps/set-up-security-permissions#access-for-outbound-calls-to-other-services-and-systems)).
   Give the Power Platform environment read access to them as Microsoft describes in
   [Use environment variables for Azure Key Vault secrets](https://learn.microsoft.com/power-apps/maker/data-platform/environmentvariables-azure-key-vault-secrets).
4. **Connections.** One connection each for Approvals, Office 365 Users, Office 365 Groups, Office 365 Outlook (the
   link-only email when step-up sign-in is on, and the notices sent by email), Microsoft Teams (the notices sent as a
   chat message from the Flow bot; connection reference `<prefix>_RunnerTeams`, wave 10) and Microsoft Dataverse,
   owned by the account that owns the flows. The notice emails go out from that account's mailbox. Microsoft notes for the Approvals connector
   ([Standard approvals connector](https://learn.microsoft.com/connectors/approvals/)): "The creator of the flow will
   always be shown in the Approval details (email content and all clients)."
5. **The product.** Set `Product:ApprovalRunner:Enabled` to `true` on the API (on Azure,
   `azd env set PRODUCT_APPROVAL_RUNNER_ENABLED true`, then `azd provision`). The other settings have defaults:
   `DefaultLeaseSeconds` 900, `MaxClaim` 10, `MaxAttempts` 3, and `MaxRefresh` 50 (the most decisions one claim brings
   up to date; the next claim goes on with the rest).

## Build, pack and import

```
node build-solution.mjs --prefix <prefix> --out <folder outside the repository> --publisher-name "<publisher>"
pac solution pack --zipfile <file>.zip --folder <that folder> --packagetype Unmanaged
pac solution create-settings --solution-zip <file>.zip --settings-file <settings>.json
pac solution import --path <file>.zip --settings-file <settings>.json
```

The prefix is the client's own publisher prefix. A second build for the same prefix gives the same flow IDs, so an
import upgrades the flows. Fill the settings file with the connection IDs and the environment variable values below,
or set them in the maker portal after import. The flows import turned off: turn on the child flow, then the parent,
then "Approval runner: deliver notices".

| Environment variable | Type | Value |
|---|---|---|
| `<prefix>_ApiBaseUrl` | Text | The product's public base URL, with no trailing slash |
| `<prefix>_ApiAudience` | Text | The Application ID URI of the product's API app registration |
| `<prefix>_TenantId` | Text | The client's tenant ID |
| `<prefix>_RunnerClientId` | Text | The runner app registration's client ID |
| `<prefix>_RunnerCertificate` | Secret (Azure Key Vault) | The Key Vault secret that holds the PFX content |
| `<prefix>_RunnerCertificatePassword` | Secret (Azure Key Vault) | The Key Vault secret that holds the PFX password |

The flows read the two secrets at run time with the Dataverse action `RetrieveEnvironmentVariableSecretValue`, with
secure inputs and outputs, because Microsoft states
([Use environment variables for Azure Key Vault secrets](https://learn.microsoft.com/power-apps/maker/data-platform/environmentvariables-azure-key-vault-secrets)):
"Environment variables referencing secrets aren't currently available from the dynamic content selector for use in
Power Automate flows." Every HTTP action has secure inputs, so
the certificate never shows in the run history.

## Licenses: what Microsoft says

Checked on Microsoft Learn on 2026-11-23. Prices change and are not given here: see Microsoft's
[Power Automate pricing](https://www.microsoft.com/power-platform/products/power-automate/pricing) page.

**The runner's flows.** All three flows use the HTTP action, and the flows run unattended for many requesters. Microsoft on
the HTTP action
([Migrate from classic workflows to Power Automate flows in SharePoint](https://learn.microsoft.com/sharepoint/dev/business-apps/power-automate/guidance/migrate-from-classic-workflows-to-power-automate-flows)):
"Flow also has a generic HTTP connector (as an action), but it is a Premium connector." The working default is one
Process license on a flow group that holds both flows.

- [Power Automate licensing FAQ](https://learn.microsoft.com/power-platform/admin/power-automate-licensing/faqs):
  "You can assign a Process license directly to one solution-aware cloud flow or to a flow group. A flow group lets up
  to 25 solution-aware cloud flows share one Process license. You must explicitly add every parent and child flow that
  should use the group's capacity."
- The same FAQ lists, among the cases that need a Process license: "Your flows are running under Application user
  (flow owner is a Service Principal)." and "Your premium flow is invoked by multiple users. In this case, either
  everyone needs a Premium license, or the flow needs a Process license."
- The same FAQ: "The flow must be in a solution before a Process license can be assigned."
- [Share Process license capacity with flow groups](https://learn.microsoft.com/power-automate/flow-groups): "A group
  can contain up to 25 solution-aware cloud flows. Parent and child flows are separate group members; adding a parent
  flow to a group doesn't add its child flows automatically." and "Only flows that you explicitly add to the group use
  its shared Process capacity." Its limits table also says "A flow can belong to only one group at a time" and gives
  the scope as "Single environment".
- [Create child flows](https://learn.microsoft.com/power-automate/create-child-flows): "A child flow doesn't inherit
  Process license capacity from a parent flow's flow group. To use the same shared capacity, explicitly add both the
  parent and child flow to the same flow group. Each flow counts separately toward the 25-flow limit."
- [Create and manage a flow group](https://learn.microsoft.com/power-automate/create-flow-group): "Flow groups start
  rolling out in July 2026. The feature becomes available automatically; no admin action is required to enable it."

So: create one flow group in the approvals environment, assign it one Process license, and add **all three** flows to
it (the parent, the child and, since wave 10, the notice flow), as three of the group's 25 members.

**The approvers.**

- [Power Automate licensing FAQ](https://learn.microsoft.com/power-platform/admin/power-automate-licensing/faqs),
  answering whether approvers of a premium flow need a Premium license: "Users who respond to approval requests don't
  need a Premium license."
- [Get started with approvals](https://learn.microsoft.com/power-automate/get-started-approvals): "After you assign an
  approval request to a user, they can respond directly from an Outlook email, a Microsoft Teams adaptive card, or the
  Power Automate action center if they have a Power Automate license or an Office 365 or a Dynamics 365 license with
  built-in Power Automate capabilities."
- The same page: "When you assign an approval to users who aren't in your environment, they're automatically given the
  Approvals User Dataverse security role." It lists the tenant configurations that don't allow this: "When the
  AllowAdHocSubscriptions setting in Microsoft Entra is disabled.", "If a security group was used to control which
  users have access to the Dataverse environment." and "Power Automate US Government plans." Do not lock the approvals
  environment to a security group unless every approver is in it.
- [Approvals known issues](https://learn.microsoft.com/power-automate/approvals-known-issues), for guests: "The guest
  user must be assigned a valid Power Automate license (per user license or Microsoft 365-based user license) to view
  or respond to the approval."

## Limits to know

- **28 days.** Microsoft ([Approvals known issues](https://learn.microsoft.com/power-automate/approvals-known-issues)):
  "An approval flow can wait for 28 days. If the wait time exceeds 28 days, that flow fails.
  This only impacts the flow itself, meaning that the approval continues to exist in the action center." The child
  waits at most 27 days and then gives the request back; the old card stays in the action center until someone
  cancels it there. A new card goes out on the next poll if the record has not expired; if it has, the engine expires
  it on that poll and opens a restart, whose card goes out instead.
- **Create and wait together.** Microsoft warns that an answer given before the flow reaches **Wait for an approval**
  can leave the flow stuck
  ([Split create and wait actions](https://learn.microsoft.com/power-automate/approvals-known-issues#split-create-and-wait-actions)),
  so the child starts waiting right after it creates the card, in parallel with its sent report.
- **No cancel from the product.** The engine expires and cancels records itself, but the Approvals connector lists no
  action that cancels an open approval ([its actions](https://learn.microsoft.com/connectors/approvals/#actions)). A
  card for an expired or cancelled record can still be answered; the product then answers 409 and records nothing. For
  a request the engine moved to someone who can answer it, the 409 names the new request.
- **Expiry needs the poll.** The engine writes expired during a claim, so while the parent flow is off no record is
  written as expired (every read still judges a pending record past its Expires On as expired), and no restart goes
  out until the polls resume.
- **Reassignment is off**, so only the people asked can answer. A person who answers without holding the role is
  recorded as not holding it, and the answer does not count. For an owner role the product checks the application's
  Owner Assignments itself, whatever the flow reports, and for an owner role or a request by name it also checks that
  the responder can still act. It refuses an answer whose responder is the runner's own identity or any other workload.

## Not verified yet

These need a test import in an approvals environment, which nobody has done for this template:

- That the generated solution imports as is: the environment variable definitions (type and Key Vault store), the
  connection references, and the child flow link by workflow ID. `pac solution pack` packs it, but warns that the
  environment variables are root components it does not find in the customizations file.
- That `responses[].responder.id` of **Wait for an approval** is the responder's Microsoft Entra object ID, and that
  `responseDate` is the time of the answer.
- That **List group members** returns `@odata.type` for each member, and whether it lists agent users. If it returns no
  type, the child asks no one and gives the request back.
- That **Run a Child Flow** ends when the child answers with **Respond to a PowerApp or flow**, not when the child's
  run ends.
- That a cloud flow's HTTP action can sign in with a federated credential instead of a certificate.
- That **Send an email (V2)** from the flow owner's mailbox reaches each person asked, and that **Get user profile (V2)**
  gives a mail address for every user the product asks; a user with no mailbox makes the email fail and the request is
  given back.
- The notice flow (wave 10): that **Post message in a chat or channel** posts as the Flow bot in its chat with a user
  named by user principal name, with the parameters the template writes (`poster` "Flow bot", `location` "Chat with
  Flow bot", `body/recipient`, `body/messageBody`), and that its HTML body shows as the product wrote it; that **Get
  user profile (V2)** with `$select=id,mail,userPrincipalName` answers for every person the product names; and that a
  notice whose people have no address goes back and becomes failed after its attempts, as the product counts it.
