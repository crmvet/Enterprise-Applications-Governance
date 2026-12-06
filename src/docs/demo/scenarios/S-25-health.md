# S-25 Health: what needs fixing?

| | |
|---|---|
| Personas | Mike Donovan, platform admin; Jason Brooks, PMO and deputy business owner of Field Knowledge MCP Server; Sarah Mitchell, application owner |
| Use cases | A-MEASURES, P08 |
| Screens | Health, its side panel, the owner change sheet, the Decision page, Approvals |
| Time | 4 minutes in full; deep dive only |
| End-to-end spec | `src/tests/e2e/specs/S-25-health.spec.ts` |
| Story section | W9 Run it and measure it |
| Ready check | `demo check --base <url> --scenario S-25` |

**Before it starts.** Act as Mike Donovan ("Mike Donovan, platform admin"). Health is his landing page: the empty
`/app/` path opens it. The board counts the store as it stands, so the verdict's numbers move with what was played
before; the script names the rows, the cell and the item, which every earlier scenario leaves as they are. On a fresh
store the verdict starts "Estate red.": the estate is judged on its own totals, and two of them reach their red bound
there, the slide-back signals that fire (the refused AI calls and the gap check's claims) and the owner roles of people
leaving with no successor (Natalie Brooks's, and Paul Jenkins's from the director's leave).

S-25.4 to S-25.6 end on the fix: they name the successor to Greg Wilson, whose leave S-23.37 records and confirms, so
they need S-23.37 played on the same store. Greg Wilson was business owner of Field Knowledge MCP Server, and his
deputy, Jason Brooks, has answered for him since: the open go-live approval moved to Jason. When the approvers accept
the successor, that approval moves on to the new business owner (decision W8-06-1 of the wave 8 plan).

**Reset.** A fresh store when S-25.3 has proposed the successor; until then nothing changes. It plays after S-23 on the
same store: no other step reads Travel Requests' business owner, and no step after S-23.37 reads Field Knowledge MCP
Server's owners.

## Steps

### S-25.1 The verdict and the board

- **Persona:** Mike Donovan.
- **Page and clicks:** Health (`/app/health`), the landing page of a platform admin.
- **Say:** "Is everything green? One sentence says how the estate stands, the list under it says what to fix first,
  and the board shows each portfolio and support team against the signals the configuration sets thresholds for."
- **Proof on screen:** the title "Health" and the verdict line, which starts with the estate's status and counts the
  portfolios and teams by status, as get_health counts them. "Fix these first" lists the items that most need a person,
  red first. "The board" shows the estate, the portfolios (Accounts payable under Finance) and the support teams under
  "Teams"; People and workplace reads Red on Owners leaving.
- **Reset:** nothing.

### S-25.2 A red cell and its side panel

- **Persona:** Mike Donovan.
- **Page and clicks:** the board, the Owners leaving cell of People and workplace.
- **Say:** "Every cell opens what is behind it, with the threshold that colors it and where that threshold comes from.
  Here is red: an owner who left, with no successor."
- **Proof on screen:** the side panel "People and workplace: owners leaving", Red, and the line "Green at 0, from the
  health-thresholds setting. Red from 1, from the health-thresholds setting." Under "What needs fixing": "Travel
  Requests: business owner Natalie Brooks is disabled in Entra", with "Name the successor".
- **Reset:** nothing.

### S-25.3 Name the successor from the panel

- **Persona:** Mike Donovan.
- **Page and clicks:** in the panel, "Name the successor" on Travel Requests. Successor "Karen Webb", the sponsor; a
  reason. Check first, Propose, then "Send for approval". Then the same cell again.
- **Say:** "The fix is the product's own owner change, opened from the board. A proposed fix is not a fix: the cell
  stays red until the decision is accepted, and the item says it is waiting, so nobody proposes twice."
- **Proof on screen:** the sheet "Propose a successor" ends "Natalie Brooks, Business owner"; the engine answers
  "Submitted." Back on the board, the Owners leaving cell of People and workplace still reads Red, and its item
  reads "proposed, waiting for approval" in place of the fix button.
- **Reset:** a fresh store.

### S-25.4 Name the successor to a confirmed leave

- **Persona:** Mike Donovan.
- **Page and clicks:** the board, the Owners leaving cell of Shared platforms. In the panel, "Name the successor" on
  "Field Knowledge MCP Server: business owner Greg Wilson left on ..." (today). Successor "Sarah Mitchell"; a reason.
  Check first, Propose, then "Send for approval".
- **Say:** "Greg Wilson left today. His deputy answers for him, but a deputy is cover, not an owner. The fix names the
  successor, and the engine asks the deputy, for the owner who left, and the successor herself."
- **Proof on screen:** the sheet "Propose a successor" ends "Greg Wilson, Business owner"; the engine answers
  "Submitted. 2 approvals are asked.", with Sarah Mitchell "asked by name about the business owner role". A confirmed
  leave with a successor proposed leaves the Owners leaving list (the signal counts confirmed leaves with no successor
  proposed), so the item is gone from the panel.
- **Reset:** a fresh store.

### S-25.5 The approvers accept on the decision page

- **Persona:** switch to Jason Brooks, then Sarah Mitchell.
- **Page and clicks:** as Jason, Approvals, Waiting for me, Answer on the owner change of Field Knowledge MCP Server;
  Approve with a typed reason. As Sarah, the same: she is asked by name, and approves.
- **Say:** "People accept the fix, on the decision page. Once the successor holds the role, the approvals that waited
  on the business owner go to her: the deputy's cover ends."
- **Proof on screen:** Jason's answer: "The decision stays proposed." Sarah reads "You are asked by name."; her answer:
  "The decision is now accepted." and "N open approvals of the application moved to the new owner. Nothing is approved
  by this: the new owner decides." (N is the open approvals Jason covered on Field Knowledge MCP Server: 1 on a fresh
  store after S-23, the go-live request).
- **Reset:** a fresh store.

### S-25.6 The board again, and the approval with its new owner

- **Persona:** Mike Donovan, then Sarah Mitchell.
- **Page and clicks:** as Mike, Health, the Owners leaving cell of Shared platforms. As Sarah, Approvals, Waiting for
  me, then the go-live decision of Field Knowledge MCP Server.
- **Say:** "The board reads the store again: the role has its owner, so the item is gone and the count is lower. And
  the go-live approval waits on the new owner, not on the deputy."
- **Proof on screen:** the Owners leaving cell of Shared platforms counts one less than before S-25.4, and neither its
  panel nor "Fix these first" lists Field Knowledge MCP Server. Sarah's "Waiting for me" lists "Go live with the
  read-only tools for the field service desk."; on its decision page Jason's request reads canceled: "the business
  owner role has a new holder, so the decision now asks Sarah Mitchell".
- **Reset:** a fresh store.
