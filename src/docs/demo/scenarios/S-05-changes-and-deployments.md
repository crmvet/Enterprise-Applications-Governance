# S-05 Change manager: changes and flagged deployments

| | |
|---|---|
| Personas | Greg Wilson, change manager; Emily Carter, maker |
| Use cases | P03, P05, A-EXCEPTIONS, A-DEPENDENCIES |
| Screens | New change, Timeline, the change record, Changes (List), Deployments (Flagged), the deployment record, a change in linked mode |
| Time | 1 minute in the 15-minute run, 6 minutes in full |
| End-to-end spec | `src/tests/e2e/specs/S-05-changes-and-deployments.spec.ts` |
| Story section | W4 Changes, releases and what they touch |
| Ready check | `demo check --base <url> --scenario S-05` |

**Before it starts.** Act as Greg Wilson ("Greg Wilson, change manager"). Pick a window about a week ahead for
the new change.

**Reset.** A fresh store: the new Crew Roster change is drafted and submitted here, and so is a change in linked mode,
whose authorization the change tool reports and the change manager attests.

## Steps

### S-05.1 A new change on Crew Roster

- **Persona:** Greg Wilson, change manager.
- **Page and clicks:** Changes, New change, with Crew Roster chosen
  (`/app/changes/new?app=00000000-0000-4000-8000-000000000513`).
- **Say:** "The application's tier sets who authorizes the change, and the dependency walk proposes what it touches."
- **Proof on screen:** "1. The application": Crew Roster, Tier 2, Operate, Business owner Megan Ward. "Who authorizes
  it, by type": Emergency, change manager; Normal, business owner; Standard, no authorization when an approved
  standard model fits. "Applications that depend on it": Crew Shift Mobile and Shift Swap Requests, "Directly".
- **Reset:** nothing.

### S-05.2 Plan the change

- **Persona:** Greg Wilson.
- **Page and clicks:** "Plan the change". Title "Crew Roster 5.4: overtime column", Change type Normal, What changes
  "Adds an overtime column to the shift view, so supervisors see who is near the limit.", a one-hour window next week,
  Planned target "Field Ops Prod, production". Leave both dependants ticked. "Check first", then "Save draft".
- **Say:** "The person sets the type. An AI client never decides that a change is standard."
- **Proof on screen:** the check: "This change needs authorization before it is deployed. 2 other applications would
  be marked as affected. WILL BE ASKED ONCE SUBMITTED: Business owner of the application (everyone must approve)." The
  save: "The change request is saved as a draft (built-in mode)."
- **Reset:** a fresh store.

### S-05.3 Check and submit

- **Persona:** Greg Wilson.
- **Page and clicks:** close the sheet. Read "3. Check and submit", then Submit on the page, Submit in the sheet (with
  its note), and Submit again on "Submit this change?": three presses.
- **Say:** "The engine checks the standard models, names who authorizes it and the gate level at the target before
  anyone is asked."
- **Proof on screen:** STANDARD CHANGE CHECK "Does not fit a standard change model"; WHO WILL AUTHORIZE IT "Business
  owner of the application"; GATE LEVEL AT THE TARGET "Advise". The answer: "Submitted. 1 approval is asked."
- **Reset:** a fresh store.

### S-05.4 The window on the Timeline

- **Persona:** Greg Wilson.
- **Page and clicks:** More, Record, Timeline (`/app/timeline`). Choose the Crew Roster 5.4 window.
- **Say:** "Every planned window and every deployment, by target. A window opens its change."
- **Proof on screen:** the bar's label "Change window: Crew Roster 5.4: overtime column, ... Submitted. Open the change
  record." The change record shows "Submitted", "Normal", "Not authorized yet" and "Affected applications" 2.
- **Reset:** nothing.

### S-05.5 Changes closed before the demo

- **Persona:** Greg Wilson.
- **Page and clicks:** Changes, the List view (`/app/changes?view=list`).
- **Say:** "Past changes keep how they ended, with their evidence: a removal and an emergency fix."
- **Proof on screen:** "Remove the Timesheets canvas app", Legacy Timesheet App, Normal, Closed, Authorized. "Fix the
  shift export after a payroll change", Crew Roster, Emergency, Closed, Authorized.
- **Reset:** nothing.

### S-05.6 Deployments that only an AI approved

- **Persona:** Greg Wilson.
- **Page and clicks:** More, Work, Deployments, the Flagged view with the flag "AI-only code approval"
  (`/app/deployments?view=flagged&flag=ai-only-code-approval`). Open Invoice Matching 1.12.1, then Route Planner
  2.0.0-rc.1.
- **Say:** "A code approval from an AI never counts as authorization. The engine raises the flag; nobody can set or
  clear it."
- **Proof on screen:** "Flagged deployments" with the count 3: Route Planner 2.0.0-rc.1 ("Drafted by Claude Code for
  Emily Carter", Owner's AI tool), Invoice Matching 1.12.1 ("Exception waiting") and Invoice Matching 1.12.0. The
  record reads "Missing approval: raised" with G12, "AI-only code approval: raised. The only code approval came from an
  AI. It never counts as authorization." with G17, and "Open the exception waiting". On Route Planner 2.0.0-rc.1, "As
  reported" holds what its report says, as evidence only: "Code approvals: An AI" with the link to where it shows.
- **Reset:** nothing.

### S-05.7 A change in a portfolio with its own change tool

- **Persona:** switch to Emily Carter, maker.
- **Page and clicks:** Changes, New change, with Customer Notice Sender chosen, an application of Customer services
  (`/app/changes/new?app=00000000-0000-4000-8000-000000001304`). "Plan the change": Title "Customer Notice Sender 4.2:
  holiday notice templates", Change type Normal, What changes "Adds the holiday templates, so the service desk sends the
  opening hours notices from one place.", a one-hour window next week, Planned target "Customer Prod, production", and
  under "Linked change management" the change tool number `CHG0031790` and the link
  `https://itsm.example.org/change/CHG0031790`. "Save draft". Then Submit on the page, Submit in the sheet, and Submit
  again.
- **Say:** "This part of the organization keeps its own change tool. The product stores the number and the link and
  runs no approval of its own."
- **Proof on screen:** the save: "The change request is saved as a draft in linked mode. The change tool authorizes
  it; the product records its number and link and asks nobody." The submit: "Submitted.
  Nobody is asked here: the change tool authorizes this change." The change record reads "Linked to the change tool", the change
  number CHG0031790, and "Not authorized. A recorded number alone never counts."
- **Reset:** a fresh store.

### S-05.8 The change tool reports the authorization

- **Persona:** Emily Carter.
- **Page and clicks:** on a local run, the presenter runs the change tool's report with the demo kit: `demo local
  itsm-report --change CHG0031790 --state authorized`. On a demo install whose operator registered a stand-in for the
  change tool (an app registration holding the `ChangeAuthorization.Record` app role, with a Workload Grant for
  `authorization-reporter`), the operator runs the change tool sample, `samples/itsm-steps/report-authorization.sh`,
  with the stand-in's token instead. Then the change record of "Customer Notice Sender 4.2: holiday notice templates"
  again.
- **Say:** "The change tool's own step tells the product when the change is authorized there, through the record
  endpoint, as a workload with a grant of its own."
- **Proof on screen:** the kit says "The change tool's report is recorded. Authorized: reported by the change tool.",
  and the change record reads "Authorized: reported by the change tool." The sample on a demo install says the report
  is recorded in its own words. On a demo install without a stand-in for the change tool, this step is skipped.
- **Reset:** a fresh store.

### S-05.9 The change manager attests where no step reports

- **Persona:** switch to Greg Wilson.
- **Page and clicks:** Changes, the List view: "Contractor Portal sign-in page update" reads Linked. Its change record:
  "Not authorized. A recorded number alone never counts." "Attest the authorization": What the change tool says
  "Authorized", the link to the change tool's record (filled in from the change), a note. Check first, Attest, and
  confirm.
- **Say:** "Where the change tool has no step, the change manager records what it says, signed in as himself, with the
  link. An AI client never attests."
- **Proof on screen:** "Authorized: attested by Greg Wilson."
- **Reset:** a fresh store.

## On a demo install

Route Planner 2.0.0-rc.1 exists only when the director ran Claude Code's part. Invoice Matching's two deployments are
in the estate on every install. S-05.8 needs a stand-in for the change tool there: the change tool reports through
the record endpoint with an app role of its own and a Workload Grant, and the kit's stand-in runs on a local run only.
An operator who registers a stand-in (the app role on the API app registration, an app registration that holds it,
and a Workload Grant for `authorization-reporter` in the demo's configuration) runs the change tool sample with its
token; without one, the step is skipped.
