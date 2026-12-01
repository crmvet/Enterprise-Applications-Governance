// S-10 Configuration admins: change the rules safely (src/docs/demo/scenarios/S-10-configuration.md). S-10.6 is the
// optional Claude Code step: the configuration admin's draft, checked and not stored (validateOnly). S-10.7 checks a
// fourth tier in the draft builder and saves nothing (wave 5: tiers are configuration rows).
import { apiCall, apiData, appId, daysBetween, INSTALL_DAYS_BEFORE, mcpCall, storeAge } from '../lib/api';
import { scenario, type Demo } from '../lib/demo';
import { installOwn } from '../lib/install-own';
import { STATEMENT, waitingFor } from '../lib/story';

async function versionInForce(): Promise<number> {
  const r = await apiCall('yusuf', 'whoami', {});
  return Number(r.body?.configurationSetVersion ?? 0);
}

// The applications whose evidence packs hold the estate's seeded approval answers: Invoice Matching's two, and the
// security reviewer's on the autonomy levels of the two agents.
const APPROVAL_HISTORY = ['Invoice Matching', 'Visit Report Agent', 'Onboarding Buddy Agent'];

// Version 1 is published on the estate's fictional install day, INSTALL_DAYS_BEFORE days before the day the store reads
// as on, and before every approval it judged. Version 1 is read by its number, not as the version in force, so the
// check holds after S-10.4 has put version 2 in force, and the store's age is read from the estate's anchor, so it
// holds on an older store too.
async function versionOneOnTheInstallDay(demo: Demo) {
  await demo.api('version 1 is published on the install day, before the approvals it judged', async () => {
    const listed = await apiData<any>('yusuf', 'list_configuration_changes', { view: 'versions', top: 100 });
    const one = (listed?.versions ?? []).find((v: any) => Number(v.version) === 1);
    const published = String(one?.publishedOn ?? '');
    if (!demo.check(/^\d{4}-\d{2}-\d{2}T/.test(published), 'version 1 has a published moment', JSON.stringify(one ?? null))) return;
    const age = await storeAge();
    if (age.estateDay === null) demo.notCheckable(`version 1 is published ${INSTALL_DAYS_BEFORE} days before the estate day`, `the store's age cannot be read: ${age.why}; version 1 reads published ${published}`);
    else demo.check(daysBetween(published.slice(0, 10), age.estateDay) === INSTALL_DAYS_BEFORE, `version 1 is published ${INSTALL_DAYS_BEFORE} days before the day the store reads as on (${age.estateDay})`, `publishedOn ${published}`);
    const asked: string[] = [];
    for (const name of APPROVAL_HISTORY) {
      const pack = await apiData<any>('bianca', 'get_evidence', { businessApplicationId: await appId(name) });
      for (const d of pack?.decisions ?? []) {
        for (const a of d.approvals ?? []) if (a.configurationSetVersion !== null && a.configurationSetVersion !== undefined && a.requestedOn) asked.push(String(a.requestedOn));
      }
    }
    const oldest = asked.sort((a, b) => Date.parse(a) - Date.parse(b))[0];
    demo.check(!!oldest && Date.parse(published) < Date.parse(oldest), 'version 1 is published before the oldest approval stamped with a version was asked', `publishedOn ${published}; oldest stamped approval asked ${oldest ?? 'none found'} (${APPROVAL_HISTORY.join(', ')})`);
  });
}

scenario('S-10', 'Configuration admins: change the rules safely', step => {
  step('S-10.1 The rules in force', async ({ demo }) => {
    await demo.open('configuration', 'yusuf');
    const version = await versionInForce();
    await demo.see(`Version ${version} is in force since`);
    await demo.count('Version in force', version);
    if (version === 1) {
      await demo.count('Open drafts', 1);
      // The install's own bindings (E2E_EXTRA_BINDING) are rules in force too.
      if (installOwn.rows) demo.note(`The install's own bindings add ${installOwn.rows} rules in force.`);
      await demo.count('Rules in force', 700 + installOwn.rows);
      await demo.see('Configuration rows of 43 kinds');
    }
    await demo.count('Health findings', 0);
    await demo.see(/Data taxonomy/i);
    await demo.count('Data classification', 4);
    await demo.count('Data domain level', 3);
    await demo.count('Data domain', 25);
    await demo.count('Data platform', 20);
    await demo.see('Gate levels for a normal change');
    await versionOneOnTheInstallDay(demo);
  });

  step('S-10.2 The draft', async ({ demo }) => {
    await demo.open('configuration?view=drafts', 'yusuf');
    if ((await versionInForce()) === 1) {
      await demo.count('Open drafts', 1);
      await demo.see(/Configuration draft CFG-0001.{0,40}Submitted/, { what: 'Configuration draft CFG-0001 is submitted' });
    }
    await demo.see('The AI use rule of Workplace / Visitor log changes from not set to never.');
    await demo.see('Instructed by Yusuf Brennan');
    await demo.see('From version 1');
    await demo.see('1 row change');
    await demo.notSee(/`[a-z-]+`/, { what: 'the draft names rows in plain words, not raw keys in backticks' });
  });

  step('S-10.3 What the change touches', async ({ demo }) => {
    await demo.open('configuration?view=drafts', 'yusuf');
    await demo.click({ text: 'Configuration draft', prefix: true, role: 'link', scope: 'main' });
    await demo.at(/\/records\/configuration-draft\//, 'the draft opens its record');
    await demo.see(/Data domain.{0,40}Visitor log.{0,40}AI use rule.{0,40}Not set.{0,20}becomes.{0,20}Never/i, { what: 'what it changes: the AI use rule of Visitor log, not set becomes never' });
    await demo.see('The rules check passed');
    await demo.see('A second configuration admin answers on the decision page.');
    await demo.see('No gate level moves');
    await demo.see(/DATA USES.{0,200}DU-0030:? ?Visitor Sign-In Kiosk/i, { what: 'the data use it touches: DU-0030, Visitor Sign-In Kiosk' });
    await demo.see(/Workplace \/ Visitor log.{0,100}Stays needs a decision/, { what: 'the kiosk use stays "needs a decision"' });
  });

  step('S-10.4 Another person accepts it', async ({ demo }) => {
    demo.writes('answer_approval@components/actions#AnswerSheet');
    await demo.as('jonah');
    if (!(await waitingFor('jonah')).includes(STATEMENT.configChange)) {
      demo.missing('no configuration card waits for Jonah on this store: is version 2 in force already? (S-10.2)');
      await demo.open('approvals?view=mine');
      return;
    }
    await demo.openCard(STATEMENT.configChange);
    await demo.see(/WHAT CHANGES/i);
    await demo.see('Version 1 becomes version 2 once accepted.');
    await demo.see(/WHAT THE RULES REQUIRE/i);
    await demo.see('Configuration admin. The first answer counts.');
    await demo.see(/CONSULTATIONS.{0,200}Hugo Brandvold.{0,300}Consulted, advice only/i, { what: 'Hugo Brandvold, data owner of Workplace, is consulted by name' });
    // The draft list names the change in plain words (S-10.2); the decision page's subject should too.
    await demo.notSee(/What it decides about.{0,80}`[a-z-]+`/, { what: 'the decision page names the configuration draft in plain words, not a raw key in backticks' });
    await demo.see(/What it decides about.{0,80}The AI use rule of Workplace \/ Visitor log changes from not set to never/i, { what: 'the decision page names the change in plain words' });
    await demo.act('Jonah, the second configuration admin, accepts the change', async () => {
      await demo.answer('Visitor names must not reach AI tools. The kiosk use is checked again.', {
        answerShows: ['The engine accepted the decision.', '1 request that is no longer needed was canceled.'],
      });
      await demo.decisionIs('accepted', 'the engine accepts the configuration change');
    });
  });

  step('S-10.5 Version 2 is in force', async ({ demo }) => {
    await demo.open('configuration?view=versions', 'jonah');
    if ((await versionInForce()) !== 2) {
      if (!demo.readOnly) demo.check(false, 'version 2 is in force after S-10.4');
      return;
    }
    await demo.see('Version 2 is in force since');
    await demo.see(/Version 2.{0,40}In force/, { what: 'Version 2, In force' });
    await demo.see('Accepted by Jonah Pereira');
    await demo.see('Instructed by Yusuf Brennan');
    await demo.see(/fingerprint/i);
    await demo.see('Configuration version 2.');
  });

  step('S-10.6 Optional: Claude Code proposes a standard change model', async ({ demo }) => {
    await demo.mcpRead('Claude Code drafts a standard change model for the configuration admin, checked and not stored', async () => {
      const version = await versionInForce();
      const r = await mcpCall('propose_configuration_change', {
        baseVersionNumber: version,
        proposalRationale: 'A monthly content refresh is routine, tested and small: it should fit a standard change model.',
        operations: [{
          op: 'upsert',
          entity: 'standard-change-model',
          key: 'monthly-content-refresh',
          values: {
            label: 'Monthly content refresh',
            description: 'A tested content update to one application at tier 1 or 2, in a window of two hours or less.',
            changeTypeKey: 'standard',
            tierKey: 'tier-2',
            conditions: [{ conditionKind: 'max-affected-applications', value: 1 }, { conditionKind: 'max-window-minutes', value: 120 }],
          },
        }],
        validateOnly: true,
      }, 'yusuf');
      demo.check(r.ok && String(r.summary).includes('The change is valid. Nothing was stored (validateOnly).'), 'propose_configuration_change: valid, nothing stored', String(r.summary ?? JSON.stringify(r.error)));
      const diff = JSON.stringify(r.data?.diffSummary ?? r.data ?? {});
      demo.check(/standard-change-model/.test(diff) && /monthly-content-refresh/.test(diff) && /added/.test(diff), 'the diff adds standard-change-model monthly-content-refresh', diff.slice(0, 400));
      demo.check(r.data?.isAiCreated === true, 'the draft is marked AI-made', JSON.stringify(r.data?.isAiCreated));
      demo.check(r.data?.performedBy?.principal?.displayLabel === 'Yusuf Brennan', 'the draft is stamped for Yusuf Brennan, not an unknown principal', JSON.stringify(r.data?.performedBy ?? null));
      demo.check(JSON.stringify(r.data ?? {}).includes('Submit the draft. A person accepts the decision on its decision page. Nothing changes until then.'), 'the activation says a person accepts it on its decision page', JSON.stringify(r.data?.activation ?? null));
    });
    await demo.open('configuration?view=drafts', 'yusuf');
  });

  step('S-10.7 Tiers are rows: check a fourth tier', async ({ demo }) => {
    // A check, never a save: the builder's own "Check the change" runs every rule with validateOnly, and Cancel closes
    // the sheet, so it plays on read-only runs too (wave 5).
    const openDrafts = async () => (await apiData<any>('yusuf', 'list_configuration_changes', { view: 'drafts', top: 50 })).drafts?.length ?? 0;
    const before = await openDrafts();
    await demo.open('configuration?entity=tier', 'yusuf');
    await demo.see(/Tier 3/, { scope: 'main', what: 'the Tier rows in force' });
    await demo.click({ text: 'Add a row', scope: 'main' });
    await demo.waitSheet();
    await demo.fill('Why the change is wanted', 'A fourth tier for the systems the whole group depends on.', 'dialog');
    await demo.fill('Label', 'Tier 4', 'dialog');
    await demo.fill('Rank', '4', 'dialog');
    await demo.click({ text: 'Add to the draft', scope: 'dialog' });
    await demo.click({ text: 'Check the change', scope: 'dialog' });
    // The check can be slow on a remote store. The web app itself stops waiting at 30 seconds and says it did not
    // answer, so the step waits 35 seconds for either answer, and a longer wait could not help.
    const answered = await demo.see(/The rules check (found|passed)|did not answer within/, { scope: 'dialog', timeout: 35_000, what: 'the check answers in the sheet' });
    if (!answered || /did not answer within/.test(answered[0])) {
      if (answered) demo.check(false, "the check answered within the web app's 30 seconds", await demo.text('dialog'));
      await demo.closeSheet();
      return;
    }
    // The section heading is written in capitals ("WHAT TIER 4 STILL NEEDS").
    await demo.see(/What Tier 4 still needs/i, { scope: 'dialog', what: 'the check says what Tier 4 still needs' });
    await demo.see('Gate policies: 9 combinations of change type and target stage have none. The draft cannot be accepted until each one is covered.', { scope: 'dialog' });
    await demo.see(/Review cadences: Access check, Benefit review, Owner check, Tier check\./, { scope: 'dialog', what: 'the review cadences a fourth tier lacks' });
    await demo.see('Approval rules: Tier 3 has 8.', { scope: 'dialog' });
    await demo.see('Tiers are rows with a rank, so the number of tiers is configuration.', { scope: 'dialog' });
    await demo.see("The engine's check. Nothing was saved yet.", { scope: 'dialog' });
    await demo.click({ text: 'Cancel', scope: 'dialog' });
    await demo.closeSheet();
    // Cancel saved nothing: no new draft, and the rules in force still hold three tiers.
    await demo.notSee('Tier 4', { scope: 'main', what: 'the Tier rows in force have no Tier 4' });
    const tiers = (await apiData<any>('yusuf', 'get_configuration', { entity: 'tier' })).rows ?? [];
    demo.check(tiers.length === 3, 'the rules in force still hold 3 tiers', JSON.stringify(tiers.map((t: any) => t.key)));
    demo.check((await openDrafts()) === before, 'Cancel saved nothing: no new configuration draft', `before ${before}, after ${await openDrafts()}`);
  });
});
