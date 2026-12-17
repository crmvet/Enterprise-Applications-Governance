# P08 Owner leaves

**Status: built and tested; runs as a demo install with fictional data; no release yet.** This page describes the design. Demo scenario [S-03](../../../src/docs/demo/scenarios/S-03-triage-gap-check-places-leavers.md) plays it on fictional data, step S-23.37 of [S-23](../../../src/docs/demo/scenarios/S-23-every-other-action.md) records a leave today that moves the approvals that wait only on the leaver, and the [processes index](README.md) says where the built product differs, such as approvals answered on the decision page instead of on cards. Its reads of Entra ran live in one real tenant, the author's, on 2026-12-12; the demo plays over demo responses. Roles, steps and approvals are the default configuration, and each organization can change them.

## In short

This process is designed to make sure no application is left without an owner who can answer for it. A deputy holds the owner role all along, so they may answer its requests, and unanswered reminders escalate to them. When an owner can no longer act, because their confirmed leave date has come or their account is disabled or deleted, each open request that asks only them by name or through an owner role is canceled and asked again of the deputy or another holder of the role who can act, and their own answer to such a request is refused. A consent and a product role request never move. Nothing is approved by a move: the deputy still decides. A successor is named before access goes. Agents flagged by Microsoft are designed to get a business decision; no reader of Microsoft's agent registry is built yet.

The product never removes anyone's access. That is done in Microsoft Entra and in the deployment tools.

## Trigger

- **Announced:** the owner, or their manager, records a planned leave or role change, with a date.
- **An Entra signal:** an owner's account is disabled, deleted or has a leave date. The design notices this in two ways:
  - an **owner check** that an admin runs on demand, like the gap check. The product's MCP server reads the owners' accounts from Microsoft Entra with the admin's own delegated sign-in. This is part of the product;
  - an optional **leaver workflow sample** for organizations that have Microsoft Entra ID Governance: a Lifecycle Workflows custom task calls an Azure Logic App, which calls the product's API.
  - The design does not use an unattended read with an application permission over all users.
- **An agent signal:** the gap check over Microsoft's agent registry flags a registered agent the registry lists without an owner, and opens a decision for the AI lead. Built and tested over recorded fictional responses; it needs a Microsoft Agent 365 licence and has not read a tenant yet.
- **Review:** the owner check review comes due.

## Who does what (default configuration)

| Step or decision | Does the work | Decides | Asked first | Told after | AI client |
|---|---|---|---|---|---|
| Record the leave or the signal | Leaving owner, platform admin | Platform admin | | Deputy, business owner | Drafts the record; a leave it records waits for a person to confirm it |
| Confirm a leave someone else reported | Platform admin, or the leaving owner | Platform admin, or the leaving owner | | Deputy | none |
| Name the successor and hand over | Deputy, platform admin | Business owner | Leaving owner, successor (who must accept) | PMO | Drafts the hand-over |
| Hand over when the business owner leaves | Deputy, platform admin | Sponsor | Leaving owner, successor (who must accept) | PMO | Drafts the hand-over |
| Move open approvals | The engine, once a confirmed leave date has come or the account is disabled or deleted | Platform admin, who records or confirms the leave. A move approves nothing | | Deputy, successor (in My work) | none |
| Decide on a flagged agent | Platform admin | AI lead | Business owner | | Drafts the options |

When the business owner is the one leaving, the default configuration passes the decision to the sponsor, then to the portfolio's accountable person. These are configuration rows.

## Steps

1. **Detect.** The leave arrives through one of the triggers. The engine records the leave date and the account state on the person's reference, and who recorded the leave, and opens an owner check review, due now, for every application where that person holds an owner role. A leave counts once the leaving person or a platform admin records or confirms it, as a person. A leave that a co-owner, the data governance lead or an AI client records shows as "Leave reported, not confirmed": it opens the owner check, and moves nothing and refuses nobody until a platform admin confirms it with the same Record a leave sheet. A confirmed leave stays as it is: a later report by anyone else, or an owner check an AI client runs, changes nothing on it, the leaving person may only bring the date earlier, and only a platform admin moves it later. A disabled or deleted account counts at once.
2. **Deputy acts.** From the confirmed leave date, or once the account is disabled or deleted, the person can no longer act: their answer to a request asked of them by name or through an owner role is refused ("You can no longer answer this request"). The deputy holds the owner role all along, so they may answer its requests while the owner can still act too. Reminders go to the holders who can act, else the deputies who can act, and escalations to the deputies who can act. Each owner role that requires a deputy must have one.
3. **Move open approvals.** Each open request that asks only people who can no longer act is canceled and asked again of the deputy or another holder of the required role who can act. The new request names the canceled one, and the canceled approval record stays, marked canceled. A consent (a proposed owner's, or a named business owner's) and a product role request are never moved. A request nobody else can answer stays open, and the decision page says "Nobody can answer this request now. Propose a successor." The move runs when a confirmed leave is recorded for today or earlier, in the owner check, in the daily refresh (so a leave date that arrives with no call is covered), and before the approval runner sends any card. "Check first" says what would move and writes nothing. One audit entry records each move. No decision page, card or audit entry shows the leave date or its cause: they say "can no longer answer". The Owners page and the person page show the date only to the person and to platform admins.
4. **Name a successor.** The engine proposes an ownership decision: the deputy becomes the owner, or a named successor does. The successor must accept, on the decision page by default. A new deputy is then required. Once the ownership decision is accepted, the next move asks the successor, as a holder of the role, a request that stayed because nobody else could answer it.
5. **End the old assignment.** On acceptance, the leaver's owner assignments end and new ones start. The leaver's name stays on past decisions, held only as an Entra ID and a display label.
6. **Access is Entra's job.** Removing the leaver's access happens in Microsoft Entra and the deployment tools, not in the product. For an urgent removal, disable the user's account in Entra.
7. **Agents.** For an agent owned by the leaver, or shown as ownerless by Microsoft, the AI lead records keep, reassign, consolidate or retire, with the reason and a link to Microsoft's evidence. Reassigning the owner happens in the Microsoft 365 admin center, not in the product.

## What is recorded

| Record | What happens |
|---|---|
| Person reference | The account state, the leave date, who reported the leave and who confirmed it, and the date they were read |
| Owner assignment | The old assignment ends; new ones start |
| Decision | Ownership; decisions on agents |
| Approval record | Each request records who it asked. A moved request stays on record as canceled, and its new request names it |
| Audit entry | One per move ("Approval moved"), with record IDs only, never the leave date or its cause |
| Review | Owner check reviews |

## Approvals (people only)

| Decision | Approver in the default configuration | Approval mode |
|---|---|---|
| Ownership (successor) | The successor accepts, and the business owner approves (the sponsor when the business owner is leaving) | Everyone must approve |
| Decision on a flagged agent | AI lead | First to respond |

## What an organization can configure

- The owner roles, whether each needs a deputy, and how many people may hold it.
- Who decides ownership, including who decides when the business owner leaves.
- How often owner checks come due.
- When reminders escalate to the deputy.
- Whether to use the optional leaver workflow sample.
- The AI lead role: rename it, map it to another group, or drop it.

## MCP tools

Every tool runs as the signed-in person.

| Tool | What it does |
|---|---|
| `record_owner_leave` | Records a planned leave or role change. For a confirmed leave whose day has come, it moves each open approval that asks only people who can no longer act and says where; for one still ahead, it says the day they move. A consent and a product role request never move |
| `run_owner_check` | Reads the owners' accounts from Entra, for admins only, with the admin's own delegated sign-in. A person's run moves each open approval of the owners it finds disabled, deleted or past a confirmed leave date that asks only people who can no longer act, never a consent or a product role request; an AI client's run only says what would move |
| `propose_owner_change` | Names a successor and opens the ownership decision |
| `get_portfolio_summary` | Lists the apps with no current owner or no deputy |
| `get_application_owners` | Shows the owners and deputies of one app, and any gaps |

## Microsoft tools linked, never rebuilt

- Microsoft Entra users and groups.
- [Lifecycle Workflows](https://learn.microsoft.com/entra/id-governance/lifecycle-workflow-extensibility) in Microsoft Entra ID Governance, used by the optional leaver sample.
- The [Agent 365 registry](https://learn.microsoft.com/microsoft-agent-365/admin/agent-registry-overview), for agents without owners, and [agent ownership actions](https://learn.microsoft.com/microsoft-agent-365/admin/agent-actions) in the Microsoft 365 admin center.

## Where it runs on Azure (in design)

| Concern | Designed to run on |
|---|---|
| Owner check | The MCP server in the one Azure Functions app, with the admin's delegated token, like the gap check |
| Leaver workflow sample | An Azure Logic App, called by Lifecycle Workflows, calls the API endpoint with the same name as the tool. The Logic App signs in as a workload identity that holds a recorded grant |
| Moving approvals | The engine cancels and asks again in one transaction, and the approval outbox settles the old row and opens a new one. The approval runner's claim moves a request before it sends any card. A card already sent cannot be withdrawn, because the Approvals connector has no cancel; an answer to it gets a 409 that names the new request. Built and tested through a stand-in for the runner |
| Records | Owner assignments keep their start and end dates in Azure SQL Database. Decisions and approval records are ledger tables |

## Open design questions

- Whether a non-human workload, such as the Logic App in the leaver sample, may hold a narrow workload role directly, as a recorded grant that expires. This is the same question as for pipeline identities ([P05](p05-deployment-record.md)).

## Microsoft sources

All checked on Microsoft Learn on 2026-11-22.

- Lifecycle Workflows "currently support creating custom task extensions to call out to Azure Logic Apps." https://learn.microsoft.com/entra/id-governance/lifecycle-workflow-extensibility
- "Using this feature requires Microsoft Entra ID Governance or Microsoft Entra Suite licenses." https://learn.microsoft.com/entra/id-governance/what-are-lifecycle-workflows
- The agent registry shows "Agents without owners": "The number of agents that no longer have owners at your organization." "Shared agents can become ownerless when you delete the user who created them from the organization." https://learn.microsoft.com/microsoft-agent-365/admin/agent-registry-overview
- "IT administrators can reassign ownership for agents that don't have an owner or that are active." https://learn.microsoft.com/microsoft-agent-365/admin/agent-actions
- The Power Platform inventory lists, as one of its tasks, "Prevent orphaned resources: Proactively find resources owned by departing users to allow seamless ownership transfers and ensure business continuity." https://learn.microsoft.com/power-platform/admin/power-platform-inventory

Previous: [P07 Documentation tracking](p07-documentation-tracking.md). Next: [P09 Retirement](p09-retirement.md).
