# S-20 Requester: a request from the web app, with no AI

| | |
|---|---|
| Personas | Laura Bennett, requester; Sarah Mitchell, application owner; Mike Donovan, platform admin |
| Use cases | P01, P02, UC-05, UC-07 |
| Screens | Intake (My requests), the intake wizard, Approvals, the Decision page |
| Time | 4 minutes in full |
| End-to-end spec | `src/tests/e2e/specs/S-20-requester.spec.ts` |
| Story section | W7 From request to retirement |
| Ready check | `demo check --base <url> --scenario S-20` |

**Before it starts.** Act as Laura Bennett ("Laura Bennett, requester"). Her draft "Depot first-aid kit checks" is not
submitted yet, and her request "Spare parts returns from field vans" is submitted, waiting for the platform admin.

**Reset.** A fresh store: Laura's draft is finished and submitted, and Sarah accepts the role, here; then Mike sends her
other request back, and she submits it again.

## Steps

### S-20.1 The requester's own requests

- **Persona:** Laura Bennett, requester.
- **Page and clicks:** Intake, the My requests view (`/app/intake?view=mine`).
- **Say:** "People do their work in the web app too. Every save goes through the same engine checks as an AI client's."
- **Proof on screen:** "My requests" with the count 2: "Spare parts returns from field vans", Submitted, "Suggested
  Tier 2"; "Depot first-aid kit checks", "Draft. Last saved today.", with Continue.
- **Reset:** nothing.

### S-20.2 Finish the draft

- **Persona:** Laura Bennett.
- **Page and clicks:** Continue on "Depot first-aid kit checks". In Business owner type `Sarah` and choose Sarah
  Mitchell. "Save draft", then "Save draft" in the sheet "Save the draft".
- **Say:** "The Accept gate needs a business owner, and the person named is asked by name to accept the role."
- **Proof on screen:** the sheet lists Title "Depot first-aid kit checks", Business owner "Sarah Mitchell", Proposed
  kind "Power Platform app", Horizon "Later". The answer: "The intake request is saved as a draft. It goes nowhere until
  it is submitted."
- **Reset:** a fresh store.

### S-20.3 A tier 1 answer

- **Persona:** Laura Bennett.
- **Page and clicks:** Next twice, to Tier questions. Choose "Reads only, or changes only the person's own items",
  "Little", "The builder or a small team" and "No". "Save tier answers", then "Save answers".
- **Say:** "A small, low-risk app gets the lightest path."
- **Proof on screen:** "Suggested tier: Tier 1. Only an accepted tier decision sets the tier."
- **Reset:** a fresh store.

### S-20.4 Submit

- **Persona:** Laura Bennett.
- **Page and clicks:** close the sheet, Next twice, to Review and submit. Read WHO DECIDES NEXT. Submit, then Submit in
  the sheet "Submit the request".
- **Say:** "At the lowest tier no approval request is needed beyond the owner's yes."
- **Proof on screen:** "The rules in force list no approval for the intake decision at this tier. At the lowest tier
  the engine accepts the intake on submit, with no approval request beyond a yes from the named business owner". The
  answer: "Submitted. The engine accepts the decision with no other approval request once the business owner the
  request names accepts the role." ASKED NOW: "Sarah Mitchell, asked by name about the business owner role".
- **Reset:** a fresh store.

### S-20.5 The owner says yes

- **Persona:** switch to Sarah Mitchell.
- **Page and clicks:** Approvals, Answer on "Accept the intake request: Depot first-aid kit checks". Approve with a
  typed reason.
- **Say:** "Her answer is the only one needed, and the application is registered."
- **Proof on screen:** before: "You are asked by name." and "The accept gate is not ready yet. If it is
  still not ready once every approval is in, the decision stays proposed until it is". After: "The decision is now accepted."
  "Depot first-aid kit checks" is in the register at the stage "Prioritize and fund", with Sarah Mitchell as business
  owner.
- **Reset:** a fresh store.

### S-20.6 The platform admin sends a request back

- **Persona:** switch to Mike Donovan, platform admin.
- **Page and clicks:** Approvals, Waiting for me, "Answer" on "Accept the intake request: Spare parts returns from
  field vans" (Laura's other request, submitted before the demo). "Reject", Reason "Say which depots and van routes it
  covers, so the architect can check reuse with the stores app.", "Check my answer", Reject, Reject.
- **Say:** "A no from an approver is not the end of the request. It goes back to the person who asked, with the
  reason."
- **Proof on screen:** "The engine rejected the decision, and the request goes back to Laura Bennett as a draft." and "The
  decision is now rejected."
- **Reset:** a fresh store.

### S-20.7 The requester revises and submits again

- **Persona:** switch to Laura Bennett.
- **Page and clicks:** Intake, My requests: "Spare parts returns from field vans" reads Draft and Sent back. Continue:
  the wizard opens with the alert "Sent back to its draft". In The need, add "It covers the north and east depots and
  their van routes, and the stores app keeps the stock." "Save draft", then "Save draft" in the sheet. Next to Review
  and submit, keeping the business owner. Submit, then Submit in the sheet "Submit the request".
- **Say:** "She sees who said no and why, fixes it and submits again. The rejected decision stays on record."
- **Proof on screen:** My requests: "Sent back: Mike Donovan rejected DEC-nnnn on" the day, "Change it and submit it
  again." The alert names Mike's reason. The submit asks again: "Submitted. 2 approvals are asked, and 3 people are
  consulted." The request's page then shows the new intake decision Proposed, and "Decisions about this request" keeps
  the earlier one Rejected.
- **Reset:** a fresh store.
