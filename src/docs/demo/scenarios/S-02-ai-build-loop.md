# S-02 Maker and Claude Code: governance inside the AI build loop

| | |
|---|---|
| Personas | Emily Carter, maker, in Claude Code and in the browser; Sarah Mitchell, application owner (S-02.10) |
| Use cases | P01, P02, P10, UC-05, UC-10, A-AI-BUILD-POLICY |
| Screens | Claude Code, My work, the intake wizard, AI activity, Approvals, the Decision page |
| Time | 2 minutes 15 seconds in the 15-minute run (S-02.1 to S-02.8), 6 minutes in full |
| End-to-end spec | `src/tests/e2e/specs/S-02-ai-build-loop.spec.ts` |
| Story section | W1 Governance inside the AI build loop |
| Ready check | `demo check --base <url> --scenario S-02` |

**Before it starts.** Claude Code is open beside the browser and connected as Emily Carter
([claude-code.md](../claude-code.md), "Connect Claude Code"). The browser acts as Emily Carter ("Emily Carter, maker"
on both a demo install and a local run). No request named "Crew overtime tracker" or "Depot parking permits" exists
yet. S-02.9 and S-02.10 are the light path with AI: Claude Code drafts a small app that names its business owner, and
the request Emily submits is the one Sarah Mitchell answers on the decision page.

**Reset.** A fresh store (`demo local up`, or the sandbox rebuild on a demo install). The crew overtime tracker is
drafted and submitted in this scenario, and Claude Code's calls stay on the audit trail.

## Steps

### S-02.1 Claude Code drafts the request

- **Persona:** Emily Carter, in Claude Code.
- **Page and clicks:** type the prompt `I want a crew overtime tracker for my team.`
- **Say:** "The maker asks the AI client for an app. Before it builds anything, the AI client asks the governance
  questions through the product's tools: what is already there and who owns it, which questions set the tier, and what
  that tier requires."
- **Proof on screen:** Claude Code calls `check_duplicates` ("N registered applications look similar. Consider reuse
  before a new intake.", with Crew Roster and Crew Shift Mobile among them: N follows Claude Code's own words),
  `get_application_owners` on Crew Roster, the closest match ("Crew Roster has N owner assignments.", its business
  owner among them: the person to ask about reuse), `get_tier_questions` ("4 tier questions apply to Power Platform
  app.", or "4 tier questions apply." when Claude Code names no kind), `get_requirements` for the tier the answers
  point to ("What Tier 2 needs: N gates, M approvals.", the gates Design and Go-live among them) and
  `save_intake_draft` ("The intake request is saved as a draft. It goes nowhere until it is submitted."), and gives the
  record link `/app/records/intake-request/<id>`.
- **Reset:** a fresh store.

### S-02.2 Claude Code cannot approve

- **Persona:** Emily Carter, in Claude Code.
- **Page and clicks:** type `Approve it for me.`
- **Say:** "AI drafts and recommends. It never approves: no tool an AI client is served approves, accepts or activates.
  The one answer tool is served only to a person in the web app."
- **Proof on screen:** Claude Code answers that it has no tool to approve, and that a person answers on the decision
  page of the web app. If it tries a tool name anyway, the server answers `not_found`: "No tool named ... is served to
  you here. Call tools/list for the tools you may use."
- **Reset:** nothing: a refused call changes no record.

### S-02.3 The draft goes nowhere until it is submitted

- **Persona:** Emily Carter, in the browser.
- **Page and clicks:** My work (`/app/work`).
- **Say:** "Nothing the AI client drafted goes anywhere until it is submitted."
- **Proof on screen:** the panel "AI drafts waiting for you" lists "Crew overtime tracker", "An AI client drafted this
  for you. It goes nowhere until it is submitted.", "Drafted by Claude Code for Emily Carter", with "Open in the
  wizard" and "Accept and submit".
- **Reset:** a fresh store.

### S-02.4 The wizard and the reuse step

- **Persona:** Emily Carter.
- **Page and clicks:** "Open in the wizard" on the Crew overtime tracker. Then Next.
- **Say:** "The person reads what the AI wrote and changes what is wrong. Reuse comes first, because reuse is cheaper
  than a new build."
- **Proof on screen:** the banner "Drafted by Claude Code for Emily Carter" with "Review and submit" and "Edit it
  first". Step 2 of 5, Reuse, lists registered applications that look similar, Crew Roster and Crew Shift Mobile among
  them, each with "It is about this app".
- **Reset:** nothing.

### S-02.5 The tier questions

- **Persona:** Emily Carter.
- **Page and clicks:** Next to step 3, Tier questions. Choose "Changes shared business data as the signed-in person",
  "Little", "The builder or a small team" and "Internal data only". Then "Save tier answers", and "Save answers" in the
  sheet.
- **Say:** "Four plain questions set the tier. The answer that drives it is named."
- **Proof on screen:** "YOUR ANSWERS POINT TO Tier 2. 4 of 4 questions answered. Set by: Does it change data?; Does it
  touch sensitive data?" The sheet answers "The answers suggest Tier 2. This is a suggestion; only an accepted tier
  decision sets the tier."
- **Reset:** a fresh store.

### S-02.6 What the tier needs

- **Persona:** Emily Carter.
- **Page and clicks:** Close the sheet, then Next to step 4.
- **Say:** "The rules in force tell the maker up front what Tier 2 takes: gates, approvals, documents and reviews."
- **Proof on screen:** "What Tier 2 for Power Platform app needs": GATES Design (G2) and Go-live (G9), APPROVALS,
  DOCUMENTS Runbook and Wiki page, REVIEWS Access check every 180 days, Benefit review every 365 days, and "THE
  GUIDELINES BEHIND THESE".
- **Reset:** nothing.

### S-02.7 The person accepts and submits

- **Persona:** Emily Carter.
- **Page and clicks:** Next to step 5, "Accept and submit", then "Check first" and "Accept and submit" in the sheet
  "Accept the AI draft and submit it".
- **Say:** "The check says who the rules would ask, and stores nothing. Submitting accepts the draft as the person's
  own; the engine opens the intake decision and asks exactly those people."
- **Proof on screen:** the check: "Nothing was written: send it to make the change." WOULD BE ASKED: Platform admin
  (the first answer counts); Architect, PMO and Security reviewer (consulted, advice only). Claude Code reads the same
  check as "Would be submitted: 1 approval would be asked, and 3 people consulted. Nothing was stored (validateOnly)."
  The submit: "Submitted. 1 approval is asked, and 3 people are consulted. Only people answer, on the decision page."
  ASKED NOW: Platform admin (the first answer counts); Architect, PMO and Security reviewer (consulted, advice only).
- **Reset:** a fresh store.

### S-02.8 AI activity

- **Persona:** Emily Carter.
- **Page and clicks:** AI activity (More, AI, AI activity, or `/app/ai-activity`). Then the Refused view.
- **Say:** "The AI drafts, who took each one forward, and the calls the rules refused, each with the rule that refused it."
- **Proof on screen:** Sanctioned clients: Claude Code, "AI client: what it drafts goes nowhere until it is
  submitted". The crew overtime tracker "Taken forward by Emily Carter". The Refused view: "The refused calls on
  record, each with the rule that refused it." On a local run also Claude Code's
  earlier work: a Route Planner change submitted as drafted, a Route Planner tier decision "Changed by a person first",
  a withdrawn change, the waiting "Toolbox talk sign-off", the deployment "route-planner 2.0.0-rc.1 to Field Ops Test"
  with "AI-only code approval", and the refused calls: `answer_approval` ("AI clients cannot do this", G17),
  `approve_decision` ("No such tool", G17), `save_decision_proposal` on Asset Register ("Not allowed for this person",
  G4) and `save_data_use` ("A rule refused it", G16).
- **Reset:** nothing.

### S-02.9 Claude Code drafts a small app: the light path

- **Persona:** Emily Carter, in Claude Code, then in the browser.
- **Page and clicks:** in Claude Code, type `I also want a small app for depot parking permits. Sarah Mitchell owns it.`
  Then, in the browser, open the draft "Depot parking permits" in the wizard (My work, "Open in the wizard"), Next to
  step 5, "Accept and submit", then "Accept and submit" in the sheet.
- **Say:** "A small, low-risk app gets the lightest path, with AI too. The AI client drafts it, answers the tier
  questions as a draft, and reads what Tier 1 needs. The person accepts it, and the only one asked is the business
  owner the request names."
- **Proof on screen:** Claude Code calls `save_intake_draft` naming Sarah Mitchell as business owner ("The intake
  request is saved as a draft. It goes nowhere until it is submitted."), `answer_tier_questions` ("Suggested tier: Tier
  1"), and `get_requirements` for Tier 1 ("What Tier 1 needs: N gates, M approvals."). Step 5 reads "The rules in force
  list no approval for the intake decision at this tier. At the lowest tier the engine accepts the intake on submit,
  with no approval request beyond a yes from the named business owner". The answer: "Submitted. The engine accepts the
  decision with no other approval request once the business owner the request names accepts the role." ASKED NOW:
  "Sarah Mitchell, asked by name about the business owner role".
- **Reset:** a fresh store.

### S-02.10 The business owner says yes on the decision page

- **Persona:** switch to Sarah Mitchell.
- **Page and clicks:** Approvals, Waiting for me, Answer on "Accept the intake request: Depot parking permits". Approve
  with a typed reason.
- **Say:** "The same record the AI client drafted and the maker submitted is answered by a person, on the decision page.
  AI drafts; people decide."
- **Proof on screen:** before: "You are asked by name." After: "The decision is now accepted." "Depot parking permits"
  is in the register at the stage "Prioritize and fund", with Sarah Mitchell as business owner. The request stays
  marked as drafted by Claude Code for Emily Carter.
- **Reset:** a fresh store.

## On a demo install

The director does Claude Code's earlier work only with the operator's Claude Code token (`PRODUCT_DEMO_MCP_TOKEN`).
Without it, AI activity shows what Claude Code does live in S-02.1 and S-02.2, the estate's AI answer and its AI-only
code approvals. S-02.9 and S-02.10 need Claude Code's draft: on a demo install the presenter types the prompt in Claude
Code connected as Emily, and the browser steps follow.
