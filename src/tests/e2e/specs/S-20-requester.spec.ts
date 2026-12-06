// S-20 Requester: a request from the web app, with no AI (src/docs/demo/scenarios/S-20-requester.md). S-20.6 and
// S-20.7 play a rejection that sends the request back: Mike rejects Laura's other request, and she revises it and
// submits it again. S-22.11 withdraws it later.
import { appId, day, daysBetween, hasApp, intakeByTitle, localDayOf, savedWords } from '../lib/api';
import { scenario, shows, type Demo } from '../lib/demo';
import { FIRST_AID, STATEMENT, waitingFor } from '../lib/story';

// Laura's request the director submits, and what Mike and Laura write about it. All fictional.
const SPARE = 'Spare parts returns from field vans';
const SPARE_STATEMENT = `Accept the intake request: ${SPARE}`;
const SPARE_NEED = 'Technicians return unused parts by email, and the stores team cannot see what is coming back or when.';
const SEND_BACK = 'Say which depots and van routes it covers, so the architect can check reuse with the stores app.';

async function wizardAt(demo: Demo, step: number) {
  const draft = await intakeByTitle('laura', FIRST_AID, 'mine');
  if (!draft) throw new Error(`no "${FIRST_AID}" request for Laura Bennett`);
  await demo.open(`records/intake-request/${String(draft.intakeRequestId).toLowerCase()}/edit`, 'laura');
  if (step > 1) {
    await demo.page.locator('nav[aria-label="Steps of the request"] button').nth(step - 1).click();
    await demo.settle();
  }
  return draft;
}

scenario('S-20', 'Requester: a request from the web app, with no AI', step => {
  step("S-20.1 The requester's own requests", async ({ demo }) => {
    await demo.open('intake?view=mine', 'laura');
    await demo.count('My requests', 2);
    await demo.see(/Spare parts returns from field vans.{0,300}Submitted/, { what: 'Spare parts returns from field vans is submitted' });
    await demo.see('Suggested Tier 2');
    const draft = await intakeByTitle('laura', FIRST_AID, 'mine');
    if (draft?.status?.meaning === 'draft') {
      // The director saved it when it ran, so its age is the days from the local day of its own stamp to today, as the
      // page counts them, not the store's estate day. A run that crosses midnight after the read sees one day more, which
      // is right too, so the proof never depends on the hour (fix round 3 of wave 5).
      const stamped = draft.performedBy?.stampedOn;
      if (stamped && !Number.isNaN(Date.parse(stamped))) {
        const n = Math.max(0, daysBetween(localDayOf(new Date(stamped)), day(0)));
        const words = [savedWords(n), savedWords(n + 1)];
        await demo.see(new RegExp(`${FIRST_AID}.{0,300}Draft\\. Last saved (${words.join('|')})\\.`), { what: `"${FIRST_AID}" is a draft, last saved ${words[0]} (or ${words[1]} after midnight)` });
      } else {
        await demo.see(new RegExp(`${FIRST_AID}.{0,300}Draft\\.`), { what: `"${FIRST_AID}" is a draft` });
        demo.notCheckable(`"${FIRST_AID}" reads "Last saved today"`, 'the draft has no saved stamp on this store');
      }
      await demo.see('Continue');
    }
  });

  step('S-20.2 Finish the draft', async ({ demo }) => {
    demo.writes('save_intake_draft@pages/intake/Wizard#Wizard');
    await demo.open('intake?view=mine', 'laura');
    await demo.act('Laura names Sarah Mitchell as business owner and saves the draft', async () => {
      await demo.click({ text: 'Continue', near: FIRST_AID, scope: 'main' });
      await demo.at(/\/records\/intake-request\/[0-9a-f-]+\/edit$/, 'Continue opens the wizard');
      await demo.person('Business owner', 'Sarah Mitchell');
      await demo.sheet({
        open: { text: 'Save draft', scope: 'main' },
        fill: async () => {
          await demo.see(/Title.{0,20}Depot first-aid kit checks/, { scope: 'dialog', what: 'the sheet lists the title' });
          await demo.see(/Business owner.{0,20}Sarah Mitchell/, { scope: 'dialog', what: 'the sheet lists Sarah Mitchell as business owner' });
          await demo.see(/Proposed kind.{0,20}Power Platform app/, { scope: 'dialog', what: 'the sheet lists the proposed kind' });
          await demo.see(/Horizon.{0,20}Later/, { scope: 'dialog', what: 'the sheet lists the horizon Later' });
        },
        submit: 'Save draft',
        what: 'Save the draft',
        answerShows: ['The intake request is saved as a draft. It goes nowhere until it is submitted.'],
      });
    });
  });

  step('S-20.3 A tier 1 answer', async ({ demo }) => {
    demo.writes('answer_tier_questions@pages/intake/Wizard#TierAnswersSheet');
    await demo.act('Laura answers the tier questions for a small, low-risk app', async () => {
      await wizardAt(demo, 3);
      for (const answer of ['Reads only, or changes only the person', 'Little', 'The builder or a small team', 'No']) await demo.choose(answer);
      const answer = await demo.sheet({ open: { text: 'Save tier answers', scope: 'main' }, submit: 'Save answers', what: 'Save tier answers', close: false });
      const page = await demo.text('main');
      demo.check(shows(answer.text, 'Suggested tier: Tier 1. Only an accepted tier decision sets the tier.') || shows(page, 'Suggested tier: Tier 1. Only an accepted tier decision sets the tier.') || /Tier 1/.test(answer.text), 'the suggested tier is Tier 1', answer.text);
      await demo.closeSheet();
    });
  });

  step('S-20.4 Submit', async ({ demo }) => {
    demo.writes('submit_record@pages/intake/sheets#SubmitSheet');
    await demo.act('Laura submits the request', async () => {
      await wizardAt(demo, 5);
      await demo.see(/WHO DECIDES NEXT/i);
      await demo.see('The rules in force list no approval for the intake decision at this tier. At the lowest tier the engine accepts the intake on submit, with no approval request beyond a yes from the named business owner');
      await demo.sheet({
        open: { text: 'Submit', scope: 'main' },
        submit: 'Submit',
        confirm: 'Submit',
        what: 'Submit the request',
        answerShows: ['Submitted. The engine accepts the decision with no other approval request once the business owner the request names accepts the role.', /Sarah Mitchell.{0,60}asked by name about the business owner role/],
      });
    });
  });

  step('S-20.5 The owner says yes', async ({ demo }) => {
    demo.writes('answer_approval@components/actions#AnswerSheet');
    await demo.as('sarah');
    if (!(await waitingFor('sarah')).includes(STATEMENT.firstAidIntake)) {
      demo.missing('no intake card waits for Sarah on this store (S-20.4)');
      await demo.open('approvals?view=mine');
      return;
    }
    await demo.openCard(STATEMENT.firstAidIntake);
    await demo.see('You are asked by name.');
    await demo.see('The accept gate is not ready yet. If it is still not ready once every approval is in, the decision stays proposed until it is');
    await demo.act('Sarah accepts the business owner role', async () => {
      await demo.answer('Yes: the depots in my area need the checks, and I will own the app.', { answerShows: ['The decision is now accepted.'] });
      await demo.api(`"${FIRST_AID}" in the register`, async () => {
        demo.check(await hasApp(FIRST_AID), `the register holds "${FIRST_AID}"`);
      });
      await demo.open(`records/business-application/${await appId(FIRST_AID)}`);
      await demo.see('Prioritize and fund');
      await demo.see(/Owners.{0,120}Sarah Mitchell.{0,20}Business owner/, { what: 'Sarah Mitchell is its business owner' });
    });
  });

  step('S-20.6 The platform admin sends a request back', async ({ demo }) => {
    await demo.as('mike');
    if (!(await waitingFor('mike')).includes(SPARE_STATEMENT)) {
      demo.missing(`no intake card of "${SPARE}" waits for Mike on this store (the director submits it)`);
      await demo.open('approvals?view=mine');
      return;
    }
    await demo.openCard(SPARE_STATEMENT);
    await demo.see('Your answer is asked');
    await demo.act(`Mike rejects "${SPARE}" with a reason, which sends it back to Laura`, async () => {
      demo.writes('answer_approval@components/actions#AnswerSheet');
      await demo.answer(SEND_BACK, { answer: 'reject', preview: true, answerShows: [/The decision is now rejected\./, /The engine rejected the decision, and the request goes back to Laura Bennett as a draft\./] });
      await demo.api(`"${SPARE}" is Laura's draft again`, async () => {
        const back = await intakeByTitle('laura', SPARE, 'mine');
        demo.check(back?.status?.meaning === 'draft' && !!back?.sentBack, 'list_intake_requests: the request is a draft again, and sent back', JSON.stringify({ status: back?.status?.meaning, sentBack: !!back?.sentBack }));
      });
    });
  });

  step('S-20.7 The requester revises and submits again', async ({ demo }) => {
    await demo.open('intake?view=mine', 'laura');
    const back = await intakeByTitle('laura', SPARE, 'mine');
    if (!back || back.status?.meaning !== 'draft' || !back.sentBack) {
      demo.missing(`"${SPARE}" is not sent back to Laura on this store (S-20.6)`);
      return;
    }
    await demo.see(new RegExp(`${SPARE}.{0,400}Sent back`), { what: `"${SPARE}" reads Sent back` });
    await demo.see(/Sent back: Mike Donovan rejected DEC-\d+ on .{6,24}\. Change it and submit it again\./, { what: 'the list says who rejected it, and what to do next' });
    await demo.act(`Laura reads why, changes the need of "${SPARE}", saves it and submits it again`, async () => {
      demo.writes('save_intake_draft@pages/intake/Wizard#Wizard', 'submit_record@pages/intake/sheets#SubmitSheet');
      await demo.click({ text: 'Continue', near: SPARE, scope: 'main' });
      await demo.at(/\/records\/intake-request\/[0-9a-f-]+\/edit$/, 'Continue opens the wizard');
      await demo.see('Sent back to its draft', { scope: 'main' });
      await demo.see(SEND_BACK, { scope: 'main', what: 'the alert gives the reason Mike typed' });
      await demo.fill('The need', `${SPARE_NEED} It covers the north and east depots and their van routes, and the stores app keeps the stock.`, 'page');
      await demo.sheet({ open: { text: 'Save draft', scope: 'main' }, submit: 'Save draft', what: 'Save the revised draft', answerShows: ['The intake request is saved as a draft. It goes nowhere until it is submitted.'] });
      await demo.page.locator('nav[aria-label="Steps of the request"] button').nth(4).click();
      await demo.settle();
      await demo.see(/WHO DECIDES NEXT/i);
      await demo.sheet({
        open: { text: 'Submit', scope: 'main' },
        submit: 'Submit',
        confirm: 'Submit',
        what: 'Submit the request again',
        answerShows: ['Submitted. 2 approvals are asked, and 3 people are consulted.'],
      });
      await demo.open(`records/intake-request/${String(back.intakeRequestId).toLowerCase()}`);
      await demo.see(/Intake decision.{0,200}Proposed/, { scope: 'main', what: 'the new intake decision is proposed' });
      await demo.see(/Decisions about this request.{0,400}Rejected/, { scope: 'main', what: 'the rejected decision stays on record' });
      await demo.api('the submit opened a new intake decision', async () => {
        const again = await intakeByTitle('laura', SPARE, 'mine');
        demo.check(again?.status?.meaning !== 'draft' && again?.triageDecision?.status?.meaning === 'proposed' && again?.triageDecision?.decisionId !== back.triageDecision?.decisionId, 'list_intake_requests: submitted, with a new proposed intake decision', JSON.stringify({ status: again?.status?.meaning, decision: again?.triageDecision?.status?.meaning }));
      });
    });
  });
});
