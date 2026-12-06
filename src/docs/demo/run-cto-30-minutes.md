# The 30-minute run: outcome first, for a CTO

"Govern AI development of your apps", told as the outcomes a CTO weighs, each shown by the steps that carry it, then
what implementing looks like. Twenty-nine steps of ten scenarios. Where the [15-minute run](run-15-minutes.md) tours
sixteen scenarios, this run follows one request from the AI build loop to the register, one owner who leaves and the
successor who takes over the approval the deputy covered, and the three answers a CTO is asked for: what needs fixing,
whether governance is working, and the evidence for an auditor.

**Set up.** A fresh store made for the demo day (with `--demo-day` when it is made a day or more before), the director
run and `demo check` all GO ([preparing.md](preparing.md)); `demo check --track cto-30` checks only the scenarios this
run plays. Claude Code is open beside the browser, connected as Emily Carter ([claude-code.md](claude-code.md)). No
request named "Crew overtime tracker" or "Depot parking permits" exists yet. The browser starts on the Overview as
Jason Brooks.

**Rhythm.** One sentence of why, then the screen proves it, then the act's outcome in one sentence that names the
mechanism behind it. Switch persona with the "Acting as" menu (demo install) or the account menu (local run).

## The run

| Time | Act | Steps | Persona | The point |
|---|---|---|---|---|
| 0:00 | 0. The question | | | AI helps people build apps and agents in days; governance built for slow builds blocks the builders, or they go around it. Three questions for the audience |
| 3:00 | 1. The portfolio: [S-01](scenarios/S-01-portfolio-overview.md), [S-03](scenarios/S-03-triage-gap-check-places-leavers.md) | S-01.1, S-01.2, S-01.3, S-03.5, S-03.6 | Jason, then Mike | One register; the owner gaps of Field operations; an item the gap check finds unregistered is claimed, and its application's owner is asked to confirm |
| 6:00 | 2. The AI build loop: [S-02](scenarios/S-02-ai-build-loop.md) | S-02.1, S-02.3, S-02.4, S-02.5, S-02.6, S-02.7, S-02.9 | Emily | Claude Code asks before it drafts: what to reuse, who owns it, the tier questions and what the tier needs. Tier 2 asks one approval and consults three; the light path with AI asks only the named business owner |
| 13:00 | 3. A person decides: [S-02](scenarios/S-02-ai-build-loop.md) | S-02.2, S-02.10 | Emily, then Sarah | Claude Code cannot approve; Sarah answers act 2's request on the decision page, and Depot parking permits joins the register |
| 15:30 | 4. Control where it matters: [S-06](scenarios/S-06-reviews-and-exceptions.md), [S-17](scenarios/S-17-dependency-map.md), [S-05](scenarios/S-05-changes-and-deployments.md) | S-06.7, S-17.1, S-05.1, S-05.2, S-05.3, S-05.6 | Rachel, then Greg | A tier answer opens its own review; what breaks within three hops; a change with its window and who authorizes it; the deployments only an AI approved, flagged |
| 19:30 | 5. An owner leaves: [S-23](scenarios/S-23-every-other-action.md), [S-25](scenarios/S-25-health.md) | S-23.37, S-25.4, S-25.5, S-25.6 | Jason, Mike, Greg and Amanda, then Mike, Jason and Sarah | A confirmed leave moves the approvals that waited only on Greg to his deputy; once the successor's ownership decision is accepted, the approval the deputy covered moves to her |
| 23:30 | 6. Prove it: [S-25](scenarios/S-25-health.md), [S-24](scenarios/S-24-reporting.md), [S-15](scenarios/S-15-auditor.md) | S-25.1, S-25.2, S-25.6, S-24.1, S-24.5, S-15.1 | Mike, Jason, Amanda | What needs fixing, with its threshold and its fix; whether governance is working, each figure a list of records; the evidence pack |
| 27:00 | 7. Implementing and the next step | | | Five steps, the status once, and the next step the audience chooses |
| 30:00 | | | | End |

S-25.6 plays in two halves: its approval check closes act 5 (as Sarah), and its board check follows S-25.2 in act 6
(as Mike). S-02.2 plays at the start of act 3, after S-02.9 and before Sarah answers in S-02.10.

## What to say at each turn

- **0:00** "AI can help people build a working app or agent in days. Governance built for slow builds fails both
  ways: it blocks builders, or builders go around it." Then three questions: how many apps and agents their people
  built with AI this quarter, and who owns each one; how long the approved path takes compared with just building it;
  what their last audit or outage asked that took longest to answer.
- **3:00** "One register for apps and agents, whatever they are built on. Each application needs a business owner and
  a deputy, and the owner gaps show where one is missing. What the gap check finds in the inventory but not in the
  register opens a claim."
- **6:00** "Here Claude Code asks the governance questions inside the build loop, before anything is built: what to
  reuse, who owns it, the tier questions and what the tier needs. The person checks and submits; the tier sets the
  path." Under the default configuration, at the lowest tier the engine accepts the intake once the named business
  owner says yes, with no other approval: a working default for an open design question.
- **13:00** "AI drafts; a named person decides." Said once, in ten seconds, before Sarah answers.
- **15:30** "Light where the tier is low, control where it matters: a tier answer opens its own review, the map shows
  what breaks, the change names who authorizes it, and the engine flags a deployment only an AI approved."
- **19:30** "People leave; the apps stay owned: a confirmed leave moves each approval that waited only on the leaver to
  someone who can answer it, and an accepted successor takes over what the deputy covered. Nothing is approved by a
  move: the people asked now decide."
- **23:30** "What needs fixing, whether governance is working, and the auditor's answer, each from the record."
- **27:00** "Implementing is designed to take five steps: assess, configure from a preset, connect the AI clients and
  the pipelines' record step, go live with one portfolio, then measure and expand." Then the status, once, as one
  line: built and tested; runs as a demo install with fictional data; no release yet.

## Microsoft's words in the run

- 0:00, [Build reusable assets and golden paths](https://learn.microsoft.com/en-us/agents/center-of-excellence/reusable-assets):
  "When the approved way to build an agent is slower than the improvised way, makers improvise. This friction creates
  shadow IT, not bad intent."
- 12:00, [Govern agents by risk](https://learn.microsoft.com/en-us/agents/center-of-excellence/govern-agents-risk):
  "Keep the path light so people can build and adopt without waiting on a committee."
- 15:30, the same page: "A single governance checklist applied to every agent fails in both directions."
- 19:30, [Organizational readiness for AI agents](https://learn.microsoft.com/en-us/azure/cloud-adoption-framework/ai-agents/organizational-readiness):
  "Agents fail more often from unclear ownership than from technical problems."

This is not a Microsoft product, and Microsoft does not endorse it.

## If it runs long

Drop, in this order: S-01.2 and S-01.3, then click through S-02.4 and S-02.6, S-06.7, S-05.2 and S-05.3, S-25.6's
approval check, and S-24.5. Keep S-02.1, S-02.7, S-02.9, S-02.10, S-23.37, S-25.4, S-25.5, S-24.1 and S-15.1: they
carry the story.

## Order and the kit

The run plays ten scenarios on one fresh store, in its own order rather than the catalog's
([scenarios.md](scenarios.md#order-between-scenarios)). Each move is safe:

- S-03.5 and S-03.6 play before S-02, and S-06.7 and S-17.1 before S-05: no step of S-02 or S-05 reads the gap check,
  Visit Report Agent, Contract Clause Finder's review or Inspection Scheduler's map.
- S-02.2 plays between S-02.9 and S-02.10: it reads and writes nothing.
- S-23.37 plays alone, before S-25.4 to S-25.6, which need its confirmed leave. Its test needs only the director's
  go-live decision of Field Knowledge MCP Server, and no later step of the run needs Greg Wilson's answers.
- S-25.4 to S-25.6 play before S-25.1, S-25.2, S-24 and S-15.1, which only read: the board and Reporting count the
  store as it stands, and the scripts name rows, cells and tiles, not numbers. No step of the run adds a decision, a
  change or a deployment to Invoice Matching, so its evidence pack reads as in S-15.1.

S-25.6 checks that the Owners leaving cell of Shared platforms counts one less after the fix, not that it turns green.
The demo board shows the estate's deliberate yellow and red cells.

The `cto-30` entry in `src/demo/kit/scenarios.json` (`runs`) lists the table's steps, in its order, so
`demo check --base <url> --track cto-30` checks only the scenarios the run plays. `demo play cto-30` groups the steps
of one scenario that stand next to each other and plays each group in its spec's order, so a rehearsal plays S-02.2
right after S-02.1, and S-25.1 and S-25.2 before S-25.4. All three only read, so no count the run names changes.

## After the run

Reset with a fresh store before the next audience: most steps above write. See [preparing.md](preparing.md).
