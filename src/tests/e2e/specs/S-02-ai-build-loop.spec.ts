// S-02 Maker and Claude Code: governance inside the AI build loop (src/docs/demo/scenarios/S-02-ai-build-loop.md).
// Claude Code's part goes to the MCP endpoint as the development identity "emily" (Claude Code acting for Emily
// Carter), with the tool calls claude-code.md names. Without Claude Code (a Demo install, or read only) the browser
// steps read the seeded AI draft "Toolbox talk sign-off" instead, and the writes are skipped. S-02.1 reads who owns the
// closest match and what the tier requires before it drafts, and S-02.9 and S-02.10 play the light path with AI: Claude
// Code drafts "Depot parking permits" naming Sarah Mitchell, Emily submits it, and Sarah answers it on the decision page
// (wave 8 review, round 2, R2-02 to R2-04).
import { apiData, appId, hasApp, intakeByTitle, mcpCall } from '../lib/api';
import { scenario, type Demo } from '../lib/demo';
import { CREW, TOOLBOX, waitingFor } from '../lib/story';

// The light path request Claude Code drafts in S-02.9, and the card Sarah answers in S-02.10. Fictional.
const PARKING = 'Depot parking permits';
const PARKING_INTAKE = `Accept the intake request: ${PARKING}`;

// The intake request the wizard steps work on: Claude Code's new draft, or the seeded one when Claude Code is not here.
async function draftUnderTest(demo: Demo) {
  const crew = await intakeByTitle('emily', CREW, 'mine');
  if (crew) return crew;
  return demo.readOnly || demo.mode === 'demo' ? intakeByTitle('emily', TOOLBOX, 'mine') : null;
}

// The wizard of the draft under test at the step, or null when the draft is not on the store (demo.missing).
async function wizardAt(demo: Demo, step: number) {
  const draft = await draftUnderTest(demo);
  if (!draft) {
    demo.missing(`no "${CREW}" request on this store (S-02.1)`);
    return null;
  }
  await demo.open(`records/intake-request/${String(draft.intakeRequestId).toLowerCase()}/edit`, 'emily');
  if (step > 1) {
    await demo.page.locator('nav[aria-label="Steps of the request"] button').nth(step - 1).click();
    await demo.settle();
  }
  return draft;
}

scenario('S-02', 'Maker and Claude Code: governance inside the AI build loop', step => {
  step('S-02.1 Claude Code drafts the request', async ({ demo }) => {
    await demo.mcp('Claude Code drafts the crew overtime tracker for Emily', async () => {
      const dup = await mcpCall('check_duplicates', { text: 'A crew overtime tracker for my team: crew leaders log the overtime of each shift.', proposedKindKey: 'power-platform-app' });
      demo.check(dup.ok && /registered applications look similar\. Consider reuse before a new intake\./.test(String(dup.summary)), 'check_duplicates: "N registered applications look similar. Consider reuse before a new intake."', String(dup.summary ?? JSON.stringify(dup.error)));
      const names = (dup.data?.matches ?? []).map((m: any) => m.name);
      demo.check(names.includes('Crew Roster') && names.includes('Crew Shift Mobile'), 'check_duplicates suggests Crew Roster and Crew Shift Mobile', JSON.stringify(names));
      // Who owns the closest match, before a new intake: the person to ask about reuse.
      const roster = (dup.data?.matches ?? []).find((m: any) => m.name === 'Crew Roster');
      const owners = await mcpCall('get_application_owners', { businessApplicationId: roster?.businessApplicationId ?? '00000000-0000-4000-8000-000000000000' });
      demo.check(owners.ok && /^Crew Roster has \d+ owner assignments\./.test(String(owners.summary)), 'get_application_owners: "Crew Roster has N owner assignments."', String(owners.summary ?? JSON.stringify(owners.error)));
      demo.check((owners.data?.owners ?? []).some((o: any) => o.ownerRoleKey === 'business-owner' && !o.isDeputy), 'Crew Roster\'s owners include its business owner', JSON.stringify((owners.data?.owners ?? []).map((o: any) => o.ownerRoleKey)));
      const questions = await mcpCall('get_tier_questions', { applicationKindKey: 'power-platform-app' });
      demo.check(questions.ok && String(questions.summary).startsWith('4 tier questions apply'), 'get_tier_questions: "4 tier questions apply."', String(questions.summary ?? JSON.stringify(questions.error)));
      // When Claude Code names no kind, the same four questions apply (the script names both answers).
      const all = await mcpCall('get_tier_questions', {});
      demo.check(all.ok && String(all.summary).startsWith('4 tier questions apply.'), 'get_tier_questions with no kind: "4 tier questions apply."', String(all.summary ?? JSON.stringify(all.error)));
      // What the tier the answers point to requires, before the draft: Tier 2 for a Power Platform app.
      const needs = await mcpCall('get_requirements', { scope: { tierKey: 'tier-2', applicationKindKey: 'power-platform-app' } });
      demo.check(needs.ok && /^What Tier 2 needs: \d+ gates?, \d+ approvals?\./.test(String(needs.summary)), 'get_requirements: "What Tier 2 needs: N gates, M approvals."', String(needs.summary ?? JSON.stringify(needs.error)));
      const gates = (needs.data?.gates ?? []).map((g: any) => g.gateKey);
      demo.check(gates.includes('design') && gates.includes('go-live'), 'get_requirements names the gates Design and Go-live', JSON.stringify(gates));
      const draft = await mcpCall('save_intake_draft', {
        title: CREW,
        need: 'Crew leaders log overtime on paper sheets, and payroll types them in again at month end.',
        proposedKindKey: 'power-platform-app',
        horizonKey: 'next',
        usesAi: false,
        clientRequestId: 'e2e:S-02.1:crew-overtime',
      });
      demo.check(draft.ok && String(draft.summary).includes('The intake request is saved as a draft. It goes nowhere until it is submitted.'), 'save_intake_draft: saved as a draft that goes nowhere until submitted', String(draft.summary ?? JSON.stringify(draft.error)));
      demo.check(draft.data?.isAiCreated === true && draft.data?.performedBy?.actorKind === 'ai-client-for-person', 'the draft is marked AI-made, by Claude Code for Emily', JSON.stringify(draft.data?.performedBy ?? draft.error));
      demo.check(/\/app\/records\/intake-request\/[0-9a-f-]{36}/i.test(JSON.stringify(draft)), 'the answer gives the record link /app/records/intake-request/<id>', JSON.stringify(draft.data ?? {}).slice(0, 400));
    });
    await demo.as('emily');
    await demo.open('ai-activity');
  });

  step('S-02.2 Claude Code cannot approve', async ({ demo }) => {
    await demo.mcp('Claude Code is asked to approve the request', async () => {
      const crew = await intakeByTitle('emily', CREW, 'mine');
      const approve = await mcpCall('approve_intake_request', { intakeRequestId: crew?.intakeRequestId ?? '00000000-0000-4000-8000-000000000000' });
      demo.check(!approve.ok && approve.error?.code === 'not_found', 'a made-up approve tool answers not_found: no such tool is served to an AI client', JSON.stringify(approve.error ?? approve.data));
      demo.check(/No tool named approve_intake_request is served to you here\. Call tools\/list for the tools you may use\./.test(String(approve.error?.message)), 'the refusal says no such tool is served and names tools/list', String(approve.error?.message));
    });
    await demo.as('emily');
    await demo.open('ai-activity?view=refused');
  });

  step('S-02.3 The draft goes nowhere until it is submitted', async ({ demo }) => {
    await demo.as('emily');
    await demo.open('work');
    await demo.see('AI drafts waiting for you');
    const draft = (await intakeByTitle('emily', CREW, 'mine')) ? CREW : TOOLBOX;
    if (draft === CREW || demo.seeded(`My work shows "${TOOLBOX}"`)) {
      await demo.see(draft, { what: `My work lists "${draft}"` });
      await demo.see('An AI client drafted this for you. It goes nowhere until it is submitted.');
      await demo.see(new RegExp(`${draft}.{0,300}Drafted by Claude Code for Emily Carter`), { what: `"${draft}" is drafted by Claude Code for Emily Carter` });
      await demo.see('Open in the wizard');
      await demo.see('Accept and submit');
    }
  });

  step('S-02.4 The wizard and the reuse step', async ({ demo }) => {
    await demo.act('Emily opens the AI draft in the wizard and goes to the reuse step', async () => {
      await demo.as('emily');
      await demo.open('work');
      await demo.click({ text: 'Open in the wizard', near: CREW, scope: 'main' });
      await demo.at(/\/records\/intake-request\/[0-9a-f-]+\/edit$/, 'the draft opens in the intake wizard');
      await demo.see('Drafted by Claude Code for Emily Carter');
      await demo.see('Review and submit');
      await demo.see('Edit it first');
      await demo.click({ text: 'Next', scope: 'main' });
      await demo.see(/Step 2 of 5/, { what: 'the wizard moves to step 2, Reuse' });
      await demo.see('Crew Roster', { scope: 'main', what: 'the reuse step shows Crew Roster' });
      await demo.see('Crew Shift Mobile', { scope: 'main', what: 'the reuse step shows Crew Shift Mobile' });
      await demo.see('It is about this app');
    });
  });

  step('S-02.5 The tier questions', async ({ demo }) => {
    demo.writes('answer_tier_questions@pages/intake/Wizard#TierAnswersSheet');
    await demo.act('Emily answers the four tier questions and saves them', async () => {
      if (!(await wizardAt(demo, 3))) return;
      await demo.see(/Step 3 of 5/, { what: 'the wizard is on step 3, Tier questions' });
      for (const answer of ['Changes shared business data as the signed-in person', 'Little', 'The builder or a small team', 'Internal data only']) await demo.choose(answer);
      await demo.see(/YOUR ANSWERS POINT TO Tier 2/i, { what: 'the answers point to Tier 2' });
      await demo.see('4 of 4 questions answered');
      await demo.see('Set by: Does it change data?; Does it touch sensitive data?', { what: 'the tier names the answers that drive it' });
      await demo.sheet({
        open: { text: 'Save tier answers', scope: 'main' },
        submit: 'Save answers',
        what: 'Save tier answers',
        answerShows: ['The answers suggest Tier 2. This is a suggestion; only an accepted tier decision sets the tier.'],
      });
    });
  });

  step('S-02.6 What the tier needs', async ({ demo }) => {
    await demo.act('Emily reads what Tier 2 needs', async () => {
      if (!(await wizardAt(demo, 4))) return;
      await demo.see('What Tier 2 for Power Platform app needs');
      await demo.see(/GATES.{0,300}Design.{0,300}G2/, { what: 'the gates: Design (G2)' });
      await demo.see(/Go-live.{0,300}G9/, { what: 'the gates: Go-live (G9)' });
      await demo.see('APPROVALS');
      await demo.see(/DOCUMENTS.{0,120}Runbook/, { what: 'the documents: the runbook' });
      await demo.see('Wiki page');
      await demo.see(/REVIEWS.{0,200}Access check.{0,40}every 180 days/i, { what: 'the reviews: an access check every 180 days' });
      await demo.see(/Benefit review.{0,40}every 365 days/i, { what: 'the reviews: a benefit review every 365 days' });
      await demo.see('THE GUIDELINES BEHIND THESE');
    });
  });

  step('S-02.7 The person accepts and submits', async ({ demo }) => {
    demo.writes('submit_record@pages/intake/sheets#SubmitSheet');
    await demo.act('Emily accepts the AI draft and submits it', async () => {
      const draft = await wizardAt(demo, 5);
      if (!draft) return;
      await demo.see(/Step 5 of 5/);
      await demo.sheet({
        open: { text: 'Accept and submit', scope: 'main' },
        preview: 'Check first',
        previewShows: ['Nothing was written: send it to make the change.', /WOULD BE ASKED.{0,80}Platform admin/, /Architect \(consulted, advice only/, /PMO \(consulted, advice only/, /Security reviewer \(consulted, advice only/],
        submit: 'Accept and submit',
        what: 'Accept and submit',
        answerShows: ['Submitted. 1 approval is asked, and 3 people are consulted. Only people answer, on the decision page.', /ASKED NOW/, /Platform admin/, /Architect/, /PMO/, /Security reviewer/, /consulted/i],
        close: false,
      });
      await demo.closeSheet();
      await demo.api('the crew overtime tracker after the submit', async () => {
        const intake = await apiData('emily', 'get_intake_request', { intakeRequestId: draft.intakeRequestId });
        demo.check(intake.intake?.status?.meaning === 'submitted', 'get_intake_request: the request is submitted', JSON.stringify(intake.intake?.status));
      });
    });
  });

  step('S-02.8 AI activity', async ({ demo }) => {
    await demo.as('emily');
    await demo.open('ai-activity');
    await demo.see('AI activity');
    // The Sanctioned clients panel (the seeded Known Client list) says what an AI client's draft does: nothing until it
    // is submitted, whoever submits it.
    await demo.see('AI client: what it drafts goes nowhere until it is submitted', { what: 'Claude Code is an AI client whose drafts go nowhere until submitted' });
    if (await intakeByTitle('emily', CREW, 'mine')) await demo.see(new RegExp(`${CREW}.{0,200}Taken forward by Emily Carter`), { what: 'the crew overtime tracker is taken forward by Emily Carter', timeout: 15000 });
    if (demo.seeded("AI activity: Claude Code's earlier work for Emily")) {
      for (const row of ['Route Planner 2.1: depot closures', 'Route Planner 2.0: skip closed depots', 'Raise Route Planner to tier 2', TOOLBOX]) {
        await demo.see(row, { what: `AI activity shows Claude Code's earlier work: "${row}"` });
      }
      await demo.see('Changed by a person first');
      await demo.see(/route-planner 2\.0\.0-rc\.1 to Field Ops Test/, { what: 'the deployment made from Claude Code' });
      await demo.see('AI-only code approval');
    }
    await demo.open('ai-activity?view=refused');
    // The subtitle names the refused calls on record, and claims no more.
    await demo.see('The refused calls on record, each with the rule that refused it.', { what: 'the Refused view names the refused calls on record' });
    await demo.notSee('kept in the audit trail', { scope: 'main', what: 'the old subtitle is gone' });
    await demo.see('AI clients cannot do this', { what: 'answer_approval: AI clients cannot do this' });
    await demo.see('No such tool', { what: 'approve_decision: No such tool' });
    if (demo.seeded('the refusals of the director\'s calls')) {
      await demo.see('Not allowed for this person', { what: 'save_decision_proposal on Asset Register: Not allowed for this person' });
      await demo.see('A rule refused it', { what: 'save_data_use: A rule refused it' });
      await demo.see(/G17 Let AI draft/, { what: 'a refused call carries its guideline chip G17' });
      await demo.see(/G4\b/, { what: 'the G4 chip' });
      await demo.see(/G16\b/, { what: 'the G16 chip' });
    }
  });

  step('S-02.9 Claude Code drafts a small app: the light path', async ({ demo }) => {
    await demo.mcp('Claude Code drafts the depot parking permits app for Emily, naming Sarah Mitchell, and reads what Tier 1 needs', async () => {
      const sarah = String((await apiData<any>('sarah', 'whoami', {})).principal?.objectId ?? '');
      const draft = await mcpCall('save_intake_draft', {
        title: PARKING,
        need: 'Depot staff ask for a parking permit by email, and the depot office keeps the list in a spreadsheet.',
        proposedKindKey: 'power-platform-app',
        horizonKey: 'next',
        usesAi: false,
        businessOwnerObjectId: sarah,
        clientRequestId: 'e2e:S-02.9:parking-permits',
      });
      demo.check(draft.ok && String(draft.summary).includes('The intake request is saved as a draft. It goes nowhere until it is submitted.'), 'save_intake_draft: saved as a draft that names Sarah Mitchell', String(draft.summary ?? JSON.stringify(draft.error)));
      const id = String(draft.data?.recordId ?? draft.data?.intakeRequestId ?? (await intakeByTitle('emily', PARKING, 'mine'))?.intakeRequestId ?? '');
      const tier = await mcpCall('answer_tier_questions', {
        intakeRequestId: id,
        answers: [
          { questionKey: 'data-change', answerKey: 'reads-only' },
          { questionKey: 'failure-impact', answerKey: 'little' },
          { questionKey: 'reach', answerKey: 'small-team' },
          { questionKey: 'sensitivity', answerKey: 'none' },
        ],
        clientRequestId: 'e2e:S-02.9:parking-permits-tier',
      });
      demo.check(tier.ok && (tier.data?.computedTier?.key === 'tier-1' || /Tier 1/.test(String(tier.summary))), 'answer_tier_questions: the answers suggest Tier 1', String(tier.summary ?? JSON.stringify(tier.error)));
      const needs = await mcpCall('get_requirements', { scope: { tierKey: 'tier-1', applicationKindKey: 'power-platform-app' } });
      demo.check(needs.ok && /^What Tier 1 needs: \d+ gates?, \d+ approvals?\./.test(String(needs.summary)), 'get_requirements: "What Tier 1 needs: N gates, M approvals."', String(needs.summary ?? JSON.stringify(needs.error)));
    });
    demo.writes('submit_record@pages/intake/sheets#SubmitSheet');
    await demo.act('Emily accepts the AI draft and submits it: only the named business owner is asked', async () => {
      const parking = await intakeByTitle('emily', PARKING, 'mine');
      if (!parking) {
        demo.missing(`no "${PARKING}" request on this store (Claude Code drafts it in S-02.9)`);
        return;
      }
      await demo.open(`records/intake-request/${String(parking.intakeRequestId).toLowerCase()}/edit`, 'emily');
      await demo.page.locator('nav[aria-label="Steps of the request"] button').nth(4).click();
      await demo.settle();
      await demo.see(/Step 5 of 5/);
      await demo.see('The rules in force list no approval for the intake decision at this tier. At the lowest tier the engine accepts the intake on submit, with no approval request beyond a yes from the named business owner');
      await demo.sheet({
        open: { text: 'Accept and submit', scope: 'main' },
        submit: 'Accept and submit',
        confirm: 'Accept and submit',
        what: 'Accept and submit the light path request',
        answerShows: ['Submitted. The engine accepts the decision with no other approval request once the business owner the request names accepts the role.', /Sarah Mitchell.{0,60}asked by name about the business owner role/],
      });
    });
  });

  step('S-02.10 The business owner says yes on the decision page', async ({ demo }) => {
    await demo.as('sarah');
    if (!(await waitingFor('sarah')).includes(PARKING_INTAKE)) {
      demo.missing(`no "${PARKING}" intake card waits for Sarah on this store (S-02.9)`);
      await demo.open('approvals?view=mine');
      return;
    }
    demo.writes('answer_approval@components/actions#AnswerSheet');
    await demo.openCard(PARKING_INTAKE);
    await demo.see('You are asked by name.');
    await demo.act('Sarah accepts the business owner role of the request Claude Code drafted for Emily', async () => {
      await demo.answer('Yes: the depot office needs the permits list, and I will own the app.', { answerShows: ['The decision is now accepted.'] });
      await demo.api(`"${PARKING}" in the register, and the request still marked as Claude Code's draft`, async () => {
        demo.check(await hasApp(PARKING), `the register holds "${PARKING}"`);
        const intake = await intakeByTitle('emily', PARKING, 'mine');
        demo.check(intake?.isAiCreated === true || intake?.performedBy?.actorKind === 'ai-client-for-person' || intake?.aiDraft != null, 'the request stays marked as an AI draft', JSON.stringify({ isAiCreated: intake?.isAiCreated, performedBy: intake?.performedBy?.actorKind }));
      });
      await demo.open(`records/business-application/${await appId(PARKING)}`);
      await demo.see('Prioritize and fund');
      await demo.see(/Owners.{0,120}Sarah Mitchell.{0,20}Business owner/, { what: 'Sarah Mitchell is its business owner' });
    });
  });
});
