# S-24 Reporting: is governance working?

| | |
|---|---|
| Persona | Jason Brooks, PMO |
| Use cases | A-MEASURES, UC-12 |
| Screens | Reporting, the applications register |
| Time | 2 minutes in full; deep dive only |
| End-to-end spec | `src/tests/e2e/specs/S-24-reporting.spec.ts` |
| Story section | W9 Run it and measure it |
| Ready check | `demo check --base <url> --scenario S-24` |

**Before it starts.** Act as Jason Brooks ("Jason Brooks, PMO"). Reporting is in the bar (Home, Reporting) from 1024 px,
and at `/app/reporting` at any width. The page counts the store as it stands, in six windows of 30 days by default,
so its numbers move with what was played before: the script names the tiles, the lines and the panels, and the
end-to-end test reads the same numbers from get_reporting and finds them on the page. Nothing on the page is typed in:
the earlier windows read the daily snapshot (on the demo, six months of fictional history), and the newest window
reads the records now.

**Reset.** Nothing: S-24 only reads. It plays after S-23 and before S-25, on the same store.

## Steps

### S-24.1 The four tiles

- **Persona:** Jason Brooks.
- **Page and clicks:** Reporting (`/app/reporting`).
- **Say:** "Is governance working? Four figures answer it before any chart: how many applications are registered,
  how many have their owners named, how many decisions were answered on time, and how many approvals an AI gave."
- **Proof on screen:** the title "Is governance working?" and the tiles "Registered applications" (the register's
  count), "Owner coverage now" (a percent, with the change from the window before), "Decisions on time" (a percent,
  with "N of M requests answered on time, newest window") and "AI approvals" 0, "AI drafts, people decide". Each tile
  shows what get_reporting counts for Jason.
- **Reset:** nothing.

### S-24.2 A coverage line and its target

- **Persona:** Jason Brooks.
- **Page and clicks:** "Coverage over time", the Owner coverage line.
- **Say:** "Each line is a governance figure over six months, against the target the configuration sets. The earlier
  points are the daily snapshot; the newest is the records now."
- **Proof on screen:** under "Coverage over time", Owner coverage with the sentence "Owner coverage over 6 windows of
  30 days: from A% to B%. Target 95%." (A and B are get_reporting's oldest and newest values), and the key "Daily
  snapshot", "Records now", "Target". Documents current reads "Target 90%."
- **Reset:** nothing.

### S-24.3 The approval flow

- **Persona:** Jason Brooks.
- **Page and clicks:** the Approval flow panel.
- **Say:** "Are the approvers keeping up? Requests asked and answered in each window, those answered on time, and
  those still open past their expiry."
- **Proof on screen:** "Approval flow" and its sentence "Approval requests per window. Newest window: A asked, B
  answered, C on time, D overdue at its end.", the newest window as get_reporting counts it, with the key "Asked",
  "Answered", "Answered on time" and "Overdue at the window's end".
- **Reset:** nothing.

### S-24.4 AI work, and no AI approval

- **Persona:** Jason Brooks.
- **Page and clicks:** the AI work panel.
- **Say:** "AI drafts a growing share of the work; people still make every decision. An AI approval is counted from the
  approval records themselves, and the engine refuses any record with an AI approver."
- **Proof on screen:** "AI work" and its sentence "AI drafts against decisions by a person, per window. Newest window:
  A AI drafts, B person decisions. AI approvals in every window: 0.", with the key "AI drafts", "Decisions by a
  person" and "AI approvals".
- **Reset:** nothing.

### S-24.5 One figure, the records behind it

- **Persona:** Jason Brooks.
- **Page and clicks:** "Tier by stage", the cell with the most applications ("N applications: <stage>, <tier>").
- **Say:** "Every figure opens the records behind it. A count on this page is a list in the product, never a number
  typed into a slide."
- **Proof on screen:** the applications register opens filtered to that tier and stage, and lists the applications
  get_reporting names behind the cell.
- **Reset:** nothing.
