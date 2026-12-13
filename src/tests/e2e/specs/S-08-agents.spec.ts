// S-08 AI lead and security reviewer: agents (src/docs/demo/scenarios/S-08-agents.md).
import { scenario } from '../lib/demo';
import { STATEMENT, waitingFor } from '../lib/story';

scenario('S-08', 'AI lead and security reviewer: agents', step => {
  step('S-08.1 The agent register', async ({ demo }) => {
    await demo.open('agents', 'daniel');
    await demo.count('Agents', 6);
    await demo.count('No autonomy level', 3);
    await demo.count('Autonomy decisions', 1);
    await demo.see(/Supplier Price Agent.{0,120}Tier 3/, { what: 'Supplier Price Agent is tier 3' });
    await demo.see('Risk and tier');
    await demo.see(/Supplier Price Agent.{0,400}Not agreed/, { what: 'its autonomy is not agreed' });
    await demo.see('Needed before go-live');
    await demo.see('No security review');
    await demo.see('Propose autonomy level');
  });

  step('S-08.2 Propose an autonomy level', async ({ demo }) => {
    demo.writes('save_decision_proposal@pages/ai-audit/agentSheets#ProposeAutonomySheet', 'submit_record@pages/data/sheetParts#SubmitFollowUp');
    await demo.open('agents', 'daniel');
    await demo.act('The AI lead proposes "assist" for Supplier Price Agent and sends it for approval', async () => {
      await demo.proposeAndSubmit({
        open: { text: 'Propose autonomy level', near: 'Supplier Price Agent', scope: 'main' },
        fill: async () => {
          await demo.select('Choose a level', 'Assist');
          for (const level of ['Execute', 'Route']) await demo.see(level, { scope: 'dialog', what: `the levels include ${level}` });
          await demo.fill('What the agent does', 'Compares supplier price lists with the parts catalog and drafts a price change list for the buyer.', 'dialog');
          await demo.fill('Why this level', 'A buyer checks and sends every price change; the agent changes nothing itself.', 'dialog');
        },
        preview: 'Check first',
        previewShows: ['The decider would hold the role "Security reviewer".'],
        submit: 'Propose',
        what: 'Propose the autonomy level',
        sendShows: ['Submitted. 1 approval is asked, and 1 person is consulted.', /Security reviewer/, /AI lead/],
      });
    });
  });

  step('S-08.3 Flagged agents', async ({ demo }) => {
    await demo.open('agents?view=flagged', 'daniel');
    await demo.count('Agents that need attention', 6);
    await demo.see(/Onboarding Buddy Agent.{0,300}A flagged-agent decision waits for people to decide\./, { what: 'Onboarding Buddy Agent: a flagged-agent decision waits' });
    await demo.see('Decisions on flagged agents');
    await demo.see('Keep Onboarding Buddy Agent, shared with the pilot group only until its go-live gate is met.');
    await demo.see('Proposed by Mike Donovan');
    await demo.see(/Keep Onboarding Buddy Agent.{0,300}Answer/, { what: 'the AI lead can answer it' });
  });

  step('S-08.4 An AI answer is a recommendation only', async ({ demo }) => {
    await demo.open('ai-activity?view=answers', 'daniel');
    await demo.count('Approval answers by an AI actor', 1);
    await demo.see('Authorize "Invoice Matching 1.12" in the November 14 window.');
    await demo.see('Finance Approvals Agent answered "Recommendation only"');
    await demo.see('Not counted');
  });

  step('S-08.5 The security reviewer agrees the level', async ({ demo }) => {
    demo.writes('answer_approval@components/actions#AnswerSheet');
    await demo.as('nicole');
    const card = (await waitingFor('nicole')).find(s => s.startsWith(STATEMENT.autonomy));
    if (!card) {
      demo.missing('no autonomy card waits for the security reviewer on this store (S-08.2)');
      await demo.open('approvals?view=mine');
      return;
    }
    await demo.openCard(card);
    await demo.act('The security reviewer agrees the level on its decision page', async () => {
      await demo.answer('Assist fits: a buyer sends every price change, and the agent writes nothing.', {
        answerShows: ['The engine accepted the decision.', '1 request that is no longer needed was canceled.'],
      });
      await demo.decisionIs('accepted', 'the engine accepts the autonomy level');
    });
  });

  step('S-08.6 A security review before the pilot', async ({ demo }) => {
    await demo.open('reviews?state=due&type=security-review', 'nicole');
    await demo.count('Due reviews', 4);
    await demo.see(/Security review.{0,300}Customer Feedback Bot/, { what: "Customer Feedback Bot's security review is due" });
    if (!demo.phone) {
      await demo.see('Asked for by a person');
      await demo.see(/Security owner:? ?Nicole Adams/, { what: 'its security owner is Nicole Adams' });
    }
    await demo.see('Yours');
  });

  step("S-08.7 An agent Microsoft's registry lists without an owner", async ({ demo }) => {
    await demo.open('agents?view=flagged', 'daniel');
    await demo.see(/Expense Assistant.{0,400}Microsoft's agent registry lists no owner for Expense Assistant\./, { what: "Expense Assistant: Microsoft's agent registry lists no owner" });
    await demo.see('Open the registry', { what: "the flag links the agent in Microsoft's agent registry" });
    await demo.see("No owner in Microsoft's registry");
    await demo.see(/Expense Assistant.{0,600}A flagged-agent decision waits for people to decide\./, { what: 'Expense Assistant: its flagged-agent decision waits' });
    await demo.see('Decisions on flagged agents');
    await demo.see("Decide whether to keep, reassign, consolidate or retire Expense Assistant, which Microsoft's agent registry lists without an owner.");
    await demo.see(/lists without an owner\..{0,300}Proposed by Mike Donovan/, { what: 'the gap check opened it as Mike Donovan, who ran it' });
    await demo.see('Not submitted yet: nobody is asked until its proposer submits it');
  });
});
