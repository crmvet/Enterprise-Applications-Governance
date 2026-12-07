// S-16 Teams and committees: who answers, who supports, what waits
// (src/docs/demo/scenarios/S-16-teams-and-committees.md). Wave 9 (W9-05): S-16.7 names Emily Carter, a maker and a
// member of Field Apps Support, the team's lead; S-16.8 shows her landing on the team's health board. The demo seeds
// no lead (W9-05-8), so no count another step reads moves.
import { apiAll, apiData } from '../lib/api';
import { scenario, type Demo } from '../lib/demo';
import { isInstallOwn, ownTeams, teamsText } from '../lib/install-own';
import { decisionStatus, STATEMENT } from '../lib/story';

// The Change board's group, a fictional ID of the demo binding (seed/demo-binding.patch.json).
const CHANGE_BOARD = '00000000-0000-4000-8000-000000000111';
// Field Apps Support, a support team of the demo estate (seed/demo-estate.json); Emily Carter and Marcus Reed are members.
const FIELD_APPS = '00000000-0000-4000-8000-000000001106';

// The lead of Field Apps Support, as get_team reads it for Mike.
async function fieldAppsLead(demo: Demo): Promise<string | null> {
  const team = await demo.api('the lead of Field Apps Support, through get_team', () => apiData<any>('mike', 'get_team', { teamId: FIELD_APPS }));
  return team?.lead?.person?.displayLabel ?? null;
}

async function openTeam(demo: Demo, name: string, tab: string | null = null) {
  await demo.open(tab ? `teams?kind=${tab}` : 'teams');
  await demo.click({ text: name, role: 'link', scope: 'main' });
  await demo.at(/\/teams\/[0-9a-f-]{36}/, `${name} opens its team page`);
}

scenario('S-16', 'Teams and committees: who answers, who supports, what waits', step => {
  step('S-16.1 Every team the product knows', async ({ demo }) => {
    await demo.open('teams', 'mike');
    // The install's own groups (E2E_EXTRA_BINDING) are teams too: the counts add them, and the note says how many.
    const own = await ownTeams();
    if (own.all) demo.note(`The install's own groups add ${teamsText(own)}.`);
    await demo.count('All', 19 + own.all);
    await demo.count('Committees', 9 + own.committee);
    await demo.count('Support teams', 4 + own.supportTeam);
    await demo.count('Role groups', 6 + own.roleGroup);
    await demo.see("The members are the demo's fictional people in each group: the personas and the estate's other people. A real install reads them live from Entra and never stores them.");
    await demo.see('Change board');
    await demo.see('Architects');
    await demo.see('Security reviewers');
    await demo.see(/Service Desk.{0,400}6 applications,? 7 owner roles held/, { what: 'Service Desk holds 7 owner roles on 6 applications' });
    await demo.see(/Service Desk.{0,600}1 gap/, { what: 'Service Desk has 1 gap' });
    await demo.api('the committees work waits on', async () => {
      const committees = (await apiAll<any>('mike', 'list_teams', { kind: 'committee' })).filter(t => !isInstallOwn(t.teamId));
      const waiting = committees.filter(t => (t.waitingCount ?? 0) > 0).map(t => t.team?.displayLabel);
      // After S-10 the Configuration admins have nothing waiting (Chris accepted their change); played alone, 8.
      const expected = waiting.includes('Configuration admins') ? 8 : 7;
      demo.check(committees.length === 9 && waiting.length === expected && !waiting.includes('Data governance leads'), `work waits on ${expected} of the 9 committees, not the Data governance leads`, JSON.stringify(waiting));
    });
  });

  step('S-16.2 A committee and what waits on it', async ({ demo }) => {
    await demo.as('mike');
    await openTeam(demo, 'Change board', 'committee');
    await demo.see('Committee');
    await demo.see('A committee that holds 1 product role and answers 1 decision type.');
    for (const member of ['Frank Miller', 'Megan Ward', 'Marcus Reed', 'Brian Cooper']) await demo.see(new RegExp(`Members.{0,400}${member}`), { what: `${member} is a member` });
    await demo.see(/Exception.{0,200}Through the Change board role/, { what: 'it answers exceptions through the Change board role' });
    await demo.see('Approves');
    await demo.see('Accountable');
    if ((await decisionStatus('mike', STATEMENT.deskBooking)) === 'proposed') {
      await demo.see(new RegExp(`Waiting now.{0,2000}${STATEMENT.deskBooking.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}`), { what: 'the Desk Booking exception waits on the Change board' });
      await demo.see('Answer on the decision page');
    }
    await demo.see('What its members own');
  });

  step('S-16.3 A support team and its gaps', async ({ demo }) => {
    await demo.open('teams', 'mike');
    await demo.click({ text: 'Support teams', prefix: true, role: 'tab', scope: 'main' });
    await demo.click({ text: 'Service Desk', role: 'link', scope: 'main' });
    await demo.at(/\/teams\/[0-9a-f-]{36}/, 'Service Desk opens its team page');
    await demo.see('Support team');
    await demo.see('A support team that holds owner roles on 6 applications.');
    await demo.see(/Members.{0,300}Allison Kelly/, { what: 'Allison Kelly is a member' });
    await demo.see(/Members.{0,200}Greg Wilson/, { what: 'Greg Wilson is a member' });
    await demo.see(/Members.{0,300}Tyler Grant/, { what: 'Tyler Grant is a member' });
    await demo.count('Applications and owner roles', 6);
    await demo.see(/Inspection Scheduler.{0,200}Support owner \(deputy\)/, { what: 'Inspection Scheduler: support owner (deputy)' });
    await demo.see('1 gap');
    await demo.see(/Owner gaps.{0,400}Inspection Scheduler.{0,200}Business owner: no deputy/, { what: 'the gap: Inspection Scheduler has no deputy business owner' });
    await demo.see('Propose on Owners');
  });

  step('S-16.4 The committee member answers', async ({ demo }) => {
    demo.writes('answer_approval@components/actions#AnswerSheet');
    // Marcus Reed, a change board member who did not propose it, answers (wave 4b product review).
    await demo.as('marcus');
    if ((await decisionStatus('marcus', STATEMENT.deskBooking)) !== 'proposed') {
      demo.missing('the Desk Booking exception is not waiting on the Change board on this store (the director)');
      await demo.open(`teams/${CHANGE_BOARD}`);
      return;
    }
    await openTeam(demo, 'Change board');
    await demo.click({ text: 'Answer on the decision page', scope: 'main' });
    await demo.at(/\/records\/decision\//, 'the answer link opens the decision page');
    await demo.see(/You are asked as Change board\. Expires in/, { what: 'Marcus is asked as the Change board' });
    await demo.notSee('You proposed this decision', { what: 'Marcus did not propose it, so the page does not say he did' });
    await demo.act('Marcus, a member of the Change board, approves the exception Brian proposed', async () => {
      await demo.answer('The connector only reads calendars, and the vendor can put the old version back in minutes.', {
        answerShows: ['The engine accepted the decision.'],
      });
      await demo.decisionIs('accepted', 'the engine accepts the exception');
    });
  });

  step('S-16.5 The answer shows on the team', async ({ demo }) => {
    await demo.open(`teams/${CHANGE_BOARD}`, 'brian');
    await demo.see('Change board');
    if ((await decisionStatus('brian', STATEMENT.deskBooking)) === 'accepted') {
      await demo.see(/Nothing waits on (the team as a whole|this team or its members) now\./, { what: 'nothing waits on the Change board itself' });
      await demo.count('Recent answers', 1);
      await demo.see(/Desk Booking.{0,300}Approved.{0,200}Marcus Reed|Desk Booking.{0,300}Marcus Reed.{0,200}Approved/, { what: 'the Desk Booking exception, approved by Marcus Reed' });
    }
  });

  step('S-16.6 The owners of the data', async ({ demo }) => {
    await demo.as('mike');
    await openTeam(demo, 'Data owners', 'role-group');
    await demo.see('As the named data owner of their own data domains, not through the team');
    // Its role card says the same (fix round 2: it said "Answers no decision" beside "Decisions it answers 4").
    await demo.see('Answers as named owners');
    await demo.notSee('Answers no decision');
    // Kevin answered his data-use card in S-07, so the requests asked of the members by name are Diane Lewis's by now.
    await demo.see(/asked of its members by name/i, { what: 'the requests asked of its members by name are listed' });
    await demo.see(/Asked of (Diane Lewis|Kevin Shaw|Paul Jenkins)/, { what: 'a request asked of a data owner by name' });
    await demo.see('What its members own');
    await demo.see('Field operations / Safety findings');
    await demo.open('people/00000000-0000-4000-8000-000000001119');
    await demo.see('Data domains');
    await demo.see(/Data it owns.{0,400}Field operations \/ Safety findings/, { what: "Kevin's page lists the domain he owns" });
  });

  step('S-16.7 Name the team lead', async ({ demo }) => {
    await demo.as('mike');
    await openTeam(demo, 'Field Apps Support', 'support-team');
    await demo.see(/Members.{0,400}Emily Carter/, { what: 'Emily Carter is a member of Field Apps Support' });
    await demo.see(/Team lead: (None named|Emily Carter)/, { scope: 'main', what: 'the page says who leads the team' });
    await demo.act('Mike names Emily Carter, a member, the lead of Field Apps Support', async () => {
      demo.writes('save_team_lead@pages/teams/TeamLeadSheet#TeamLeadSheet');
      await demo.sheet({
        open: { text: 'Name the team lead', scope: 'main' },
        fill: async () => {
          await demo.see('Who leads the team', { scope: 'dialog' });
          // The members come first, each a person of the team.
          await demo.see(/Who leads the team.{0,40}Emily Carter.{0,20}Member/, { scope: 'dialog', what: 'the sheet lists Emily Carter as a member' });
          await demo.choose('Emily Carter', 'dialog');
          await demo.fill('Reason', "Emily runs the team's weekly triage.", 'dialog');
        },
        submit: 'Save',
        confirm: 'Save',
        what: 'Name the team lead',
        answerShows: ['Emily Carter leads Field Apps Support.'],
      });
    });
    if (demo.readOnly) return;
    await demo.see('Team lead: Emily Carter', { scope: 'main', what: 'the fact "Team lead: Emily Carter"' });
    const lead = await fieldAppsLead(demo);
    demo.check(lead === 'Emily Carter', 'get_team: Emily Carter leads Field Apps Support', String(lead));
  });

  step("S-16.8 The team lead lands on the team's board", async ({ demo }) => {
    await demo.as('emily');
    if ((await fieldAppsLead(demo)) !== 'Emily Carter') {
      demo.missing('Emily Carter does not lead Field Apps Support on this store (S-16.7)');
      await demo.open(`health?team=${FIELD_APPS}`);
      return;
    }
    // The empty address: the landing rule sends a team lead to their first team's board.
    await demo.open('');
    await demo.at(new RegExp(`/health[?]team=${FIELD_APPS}$`), "the empty address opens Emily's team board");
    const board = await demo.api('the team board, through get_health', () => apiData<any>('emily', 'get_health', { team: FIELD_APPS }));
    const rows: any[] = board?.rows ?? [];
    demo.check(rows.length === 2 && rows[0]?.kind === 'estate' && rows[1]?.kind === 'team' && rows[1]?.name === 'Field Apps Support', 'the board holds the estate row and the row Field Apps Support, no other team or portfolio row', JSON.stringify(rows.map(r => r.name)));
    demo.check(board?.team?.name === 'Field Apps Support', 'get_health names the team the board is narrowed to', JSON.stringify(board?.team ?? null));
    const sentence = String(board?.verdict?.sentence ?? '');
    if (sentence) await demo.see(sentence, { what: 'the verdict line counts the one team' });
    await demo.see('Team: Field Apps Support.', { scope: 'main', what: 'the header names the team' });
    await demo.see('Field Apps Support', { scope: 'main', what: 'the board shows the row Field Apps Support' });
    const status = String(rows[1]?.status ?? '');
    demo.check(/^(green|yellow|red|grey)$/.test(status), 'the team row has its status as get_health counts it', status);
    const reddest: any[] = board?.reddest ?? [];
    demo.check(reddest.every(i => i.rowName === 'Field Apps Support'), '"Fix these first" lists only the team\'s items', JSON.stringify(reddest.map(i => i.rowName)));
    await demo.see('Fix these first');
  });
});
