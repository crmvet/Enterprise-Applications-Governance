// demo-history.gen.mjs
//
// What it is: the generator of the demo estate's six months of fictional history (wave 8, W8-03), seed/demo-history.json.
// The estate (seed/demo-estate.json) tells its story from the estate day; this file adds what an install that had run
// since its install day would hold by then, so the Reporting page's lines have six points:
// - one State Snapshot row (O28) a day, from the day after the install day (the daily check runs at 06:00 UTC, the
//   install was made at 09:00) to the day before the estate day (174 rows), trigger seed,
//   each stamped with configuration version 1 (every day falls after the install, when version 1 was published);
// - backdated events, all at least HISTORY_FLOOR_DAYS (36) days before the estate day, so every "last 30 days" list and
//   count the scenarios read is unchanged: decisions with the approval answers people gave them (a few asked again
//   after a request expired or was answered late), decisions Claude Code drafted for a person (taken forward by that
//   person, or withdrawn), production deployments with their flags, and reviews opened and done;
// - and, inside the newest window (wave 8 review R1-01), the flows that carry on at the same pace: approval answers
//   people gave (with their decisions) and reviews done, between NEWEST_FROM_DAYS (26) and NEWEST_TO_DAYS (10) days
//   before the estate day, on applications outside every scenario's story, so the newest window continues each flow
//   chart's line instead of reading as a collapse beside the director's open asks.
// Every name, ID and URL is fictional: the estate's own people and applications, through the same patterned IDs.
//
// The story, oldest window first (six 30-day windows ending on the estate day, as get_reporting reads them; the newest
// window is whatever the estate's records give live): owner coverage climbs, documents current and share registered
// climb, overdue reviews and overdue approvals fall, AI drafts rise, flagged deployments fall, and AI approvals stay 0.
// AI approvals are never written: get_reporting counts them from the approver's actor kind, so 0 is the engine's answer.
//
// The newest window (wave 8 review R1-01): the estate and the director give it their own asks (43, nearly all still
// open on the estate day) and only 3 answers, 3 decisions by a person and 2 reviews done, against 20 answers and 5 to 10
// reviews done a window in the history, so every flow chart fell at its newest point. The history's answered approvals
// and done reviews go on into it at the trend's pace (NEWEST_ANSWERED, NEWEST_REVIEWS_DONE), and the director's open
// items stay as they are. The answers fall 26 to 10 days before the estate day: inside the newest window on the estate
// day and on a store read up to 3 days late, and outside every "last 7 days" list. They are on the applications the
// history already uses, whose business owners are none of the demo personas, so no persona's queue, team page or
// evidence pack gains a row.
//
// The seam with the live window (critique fix 5 of docs/plan/wave-8-reporting.md): the last snapshots are pinned to the
// live figures the estate gives, read once from a seeded local store into seed/demo-history.anchor.json, so a line never
// jumps at the newest window. A state figure's window W4 sits within PIN_POINTS (6) points of the live value, and the
// earlier windows never go above a later one. AI drafts, which the plan's table would have jumped, are pinned the same
// way (7 live, so the history rises to 6, not 19), and overdue reviews would be raised if the live count were above the
// table's last value (it is 4, so the table's 14 to 5 stand); each is noted where it is set.
//
// Honest to the estate's own dates: People and workplace's owner gaps of Desk Booking (its deputy ended 2026-10-31) and
// Safety Findings Tracker (its business owner ended 2026-09-30) are counted only from those days, so People and
// workplace's owner coverage reads lower now than at the window before. A snapshot is counts only: no names, no people.
//
// How to regenerate: from src/adapters/azure, run
//   node seed/demo-history.gen.mjs
// It needs no packages and reads seed/demo-history.anchor.json and seed/demo-estate.json (for the estate's own rows in
// the earlier windows). The output is the same on every run: fixed IDs, fixed dates and a seeded wobble, no clock.
// The anchor is written once from a store seeded with the estate and the demo director, and no history:
//   node src/demo/kit/demo.mjs local up --no-history --port 5094 --folder <folder>
//   node seed/demo-history.gen.mjs --anchor http://127.0.0.1:5094 [<the demo day, default today>]
// The demo kit seeds this file after the estate's rows ("demo local up", "demo sandbox rebuild"), with the same date
// move (seed/estate-dates.mjs); the seed command writes rows only in the Development and Demo environments.

import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { ESTATE_DAY, INSTALL_DAYS_BEFORE, localDayOf } from './estate-dates.mjs';

const here = dirname(fileURLToPath(import.meta.url));
const anchorPath = join(here, 'demo-history.anchor.json');
const estatePath = join(here, 'demo-estate.json');
const outputPath = join(here, 'demo-history.json');

// No backdated event falls in the last HISTORY_FLOOR_DAYS days before the estate day (W8-03-2): the scenarios' 30-day
// figures stay as they are, with a margin for a store read a few days late.
export const HISTORY_FLOOR_DAYS = 36;
// The newest window's continued answers and done reviews fall between these days before the estate day (R1-01).
export const NEWEST_FROM_DAYS = 26;
export const NEWEST_TO_DAYS = 10;
// A state figure's last earlier window sits this close to the live value.
const PIN_POINTS = 6;
const WINDOWS = 6;
const WINDOW_DAYS = 30;

// ---------------------------------------------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------------------------------------------

const PREFIX = '00000000-0000-4000-8000-';
const id = n => PREFIX + String(n).padStart(12, '0');
const DAY_MS = 86400000;
const dayAt = offset => new Date(Date.parse(ESTATE_DAY + 'T00:00:00Z') + offset * DAY_MS).toISOString().slice(0, 10);
const at = (offset, hhmm) => dayAt(offset) + 'T' + hhmm + ':00Z';
const plusMinutes = (moment, n) => new Date(Date.parse(moment) + n * 60000).toISOString().replace('.000Z', 'Z');
const offsetOf = moment => Math.round((Date.parse(moment.slice(0, 10) + 'T00:00:00Z') - Date.parse(ESTATE_DAY + 'T00:00:00Z')) / DAY_MS);
// The window an offset (days from the estate day, 0 or less) falls in, 0 to 5, or -1: get_reporting's plain rule.
const windowOfOffset = offset => (offset > 0 || offset <= -WINDOWS * WINDOW_DAYS ? -1 : WINDOWS - 1 - Math.floor(-offset / WINDOW_DAYS));
const windowOf = moment => windowOfOffset(offsetOf(moment));
// The last day of window i, as an offset: 0 for the newest window.
const windowEnd = i => -(WINDOWS - 1 - i) * WINDOW_DAYS;
const windowStart = i => windowEnd(i) - WINDOW_DAYS + 1;
const INSTALL_OFFSET = -INSTALL_DAYS_BEFORE;

// A seeded generator (mulberry32), so the wobble and the spread of events are the same on every run.
function seeded(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}
const rand = seeded(20261128);
const pick = list => list[Math.floor(rand() * list.length)];
const between = (lo, hi) => lo + Math.floor(rand() * (hi - lo + 1));
const clock = () => String(between(8, 15)).padStart(2, '0') + ':' + pick(['00', '10', '20', '30', '40', '50']);

// ---------------------------------------------------------------------------------------------------------------
// --anchor <base>: read the live figures from a running local store seeded with the estate and the director only
// ---------------------------------------------------------------------------------------------------------------

// day: the day the store reads as on, the demo day "local up" moved the estate to (default: this machine's calendar
// day, as local up takes it). The windows end on it, as the web app's reader day ends them.
async function writeAnchor(base, day) {
  const call = async input => {
    const r = await fetch(new URL('/api/get_reporting', base), { method: 'POST', headers: { 'X-Product-Dev-Identity': 'demo-jason', 'X-Product-Local-Day': day, 'Content-Type': 'application/json' }, body: JSON.stringify(input) });
    const body = await r.json();
    if (!body?.ok) throw new Error('get_reporting answered ' + r.status + ': ' + JSON.stringify(body?.error ?? body));
    return body.data;
  };
  const data = await call({ windowDays: 30 });
  if (data.asOf !== day || data.dayBasis !== 'caller') throw new Error('The windows end on ' + data.asOf + ' (' + data.dayBasis + '), not on ' + day + '.');
  const series = key => data.coverage.series.find(s => s.key === key);
  const live = (key, a, b) => { const p = series(key).points[WINDOWS - 1]; return { [a]: p.numerator, [b]: p.denominator }; };
  if (series('owner-coverage').points.slice(0, WINDOWS - 1).some(p => p.value !== null)) throw new Error('This store already holds snapshots: read the anchor from a store made with "demo local up --no-history".');
  const estate = JSON.parse(readFileSync(estatePath, 'utf8')).rows;
  const portfolios = estate.filter(r => r.entity === 'portfolio');
  const children = p => portfolios.filter(c => c.columns.parentPortfolio === p.id);
  const covered = {};
  for (const p of portfolios) {
    const point = (await call({ windowDays: 30, portfolio: p.id })).coverage.series.find(s => s.key === 'owner-coverage').points[WINDOWS - 1];
    covered[p.id] = { count: point.denominator, gaps: point.denominator - point.numerator };
  }
  const byPortfolio = portfolios.map(p => {
    const own = children(p).reduce((acc, c) => ({ count: acc.count - covered[c.id].count, gaps: acc.gaps - covered[c.id].gaps }), { ...covered[p.id] });
    return { portfolio: p.id, name: p.columns.name, count: own.count, ownerGaps: own.gaps };
  }).sort((a, b) => a.portfolio.localeCompare(b.portfolio));
  const pts = (fig, key) => data[fig].points.map(p => p[key]);
  const anchor = {
    description: 'The live figures of the demo estate (seed/demo-estate.json) and the demo director on the estate day, read once through get_reporting from a local store with no history; seed/demo-history.gen.mjs pins the last snapshots of the demo history to them (W8-03-4, critique fix 5), and the per-window counts tell it what the estate already holds in the earlier windows. Counts only: no names, no people.',
    estateDay: ESTATE_DAY,
    live: {
      registeredApplications: data.coverage.registeredApplications,
      ownerCoverage: live('owner-coverage', 'covered', 'all'),
      documentsCurrent: live('documents-current', 'current', 'all'),
      shareRegistered: live('share-registered', 'registered', 'seen'),
      reviewsOpen: data.reviews.open,
      reviewsOverdue: data.reviews.points[WINDOWS - 1].overdue,
      approvalsOpen: data.approvalFlow.open,
      approvalsOverdue: data.approvalFlow.points[WINDOWS - 1].overdue,
      byTierStage: data.composition.cells.map(c => ({ tier: c.tier?.key ?? null, stage: c.stage?.key ?? null, count: c.count })),
      byPortfolio,
    },
    estateWindows: {
      approvalsAsked: pts('approvalFlow', 'asked'),
      approvalsAnswered: pts('approvalFlow', 'answered'),
      approvalsOnTime: pts('approvalFlow', 'answeredOnTime'),
      aiDrafts: pts('aiWork', 'aiDrafts'),
      aiTakenForward: pts('aiWork', 'takenForwardByPerson'),
      flagged: pts('flags', 'flagged'),
      reviewsOpened: pts('reviews', 'opened'),
      reviewsDone: pts('reviews', 'done'),
    },
  };
  writeFileSync(anchorPath, JSON.stringify(anchor, null, 2) + '\n');
  console.log('Wrote ' + anchorPath + '.');
}

if (process.argv[2] === '--anchor') {
  await writeAnchor(process.argv[3] ?? 'http://127.0.0.1:5094', process.argv[4] ?? localDayOf());
  process.exit(0);
}

// ---------------------------------------------------------------------------------------------------------------
// The anchor and the estate
// ---------------------------------------------------------------------------------------------------------------

const anchor = JSON.parse(readFileSync(anchorPath, 'utf8'));
if (anchor.estateDay !== ESTATE_DAY) throw new Error('The anchor was read on ' + anchor.estateDay + ', and the estate day is ' + ESTATE_DAY + '. Read it again.');
const L = anchor.live;
const E = anchor.estateWindows;
const estate = JSON.parse(readFileSync(estatePath, 'utf8')).rows;
const byName = name => {
  const app = estate.find(r => r.entity === 'business-application' && r.columns.name === name);
  if (!app) throw new Error('No application named ' + name + ' in the estate.');
  return app.id;
};
const portfolioId = name => estate.find(r => r.entity === 'portfolio' && r.columns.name === name).id;
const person = n => id(n); // an Entra object ID of the estate's fictional people (principal-reference entraObjectId)

// ---------------------------------------------------------------------------------------------------------------
// 1. The story numbers per window (W0 to W4; the newest window is live), from the plan's table (W8-03-4), pinned
// ---------------------------------------------------------------------------------------------------------------

// A percent series: the plan's numbers, the last pinned within PIN_POINTS of live and none above a later one; as counts
// of the denominator.
function percentCounts(plan, liveNumerator, denominator) {
  const livePct = (100 * liveNumerator) / denominator;
  const counts = plan.map(p => Math.round((p * denominator) / 100));
  counts[4] = Math.min(Math.max(counts[4], Math.ceil(((livePct - PIN_POINTS) * denominator) / 100)), liveNumerator);
  for (let i = 3; i >= 0; i--) counts[i] = Math.min(counts[i], counts[i + 1]);
  return counts;
}

const OWNER = percentCounts([52, 60, 68, 75, 81], L.ownerCoverage.covered, L.ownerCoverage.all);
const DOCS = percentCounts([55, 62, 70, 76, 80], L.documentsCurrent.current, L.documentsCurrent.all);
const SHARE = percentCounts([61, 68, 74, 80, 85], L.shareRegistered.registered, L.shareRegistered.seen);
// Overdue reviews at each window's end: the plan's 14, 12, 9, 7, 5. Were the estate's live count above the last, the line
// would jump up at the newest window, against the story; then the same drops are raised so the last sits one above live.
const REVIEWS_PLAN = [14, 12, 9, 7, 5];
const REVIEWS_OVERDUE = REVIEWS_PLAN.map(v => v + Math.max(0, L.reviewsOverdue + 1 - REVIEWS_PLAN[4]));
const APPROVALS_OVERDUE = [6, 5, 4, 3, 2];
const APPROVALS_ASKED = [9, 12, 15, 18, 21];
const APPROVALS_ANSWERED = [7, 11, 14, 18, 20];
// AI drafts and those a person took forward. The plan's 2/1 to 19/16 would end far above the estate's live window
// (7 drafts) and fall at the newest window, against "AI drafts rise"; the line rises to one below live instead.
const AI_DRAFTS = [1, 2, 3, 4, 6];
const AI_FORWARD = [1, 1, 2, 3, 5];
const FLAGGED = [7, 6, 5, 4, 3];
// Production deployments that were not flagged, so the flagged share falls as well as the count.
const CLEAN = [4, 5, 5, 6, 6];
// Reviews opened per window (each done some days later, all before the floor, except the last NEWEST_REVIEWS_DONE of
// window 4, done in the newest window).
const REVIEWS_OPENED = [3, 4, 5, 6, 5];
// The newest window (R1-01): answers by people, so answered approvals and decisions by a person continue the line (with
// the estate's own 3, about 22 after 20), one of them a rejection; and reviews done (with the estate's own 2, 5).
const NEWEST_ANSWERED = 22;
const NEWEST_REJECTED = 1;
const NEWEST_REVIEWS_DONE = 3;
const ADD_NEWEST_ANSWERED = NEWEST_ANSWERED - (E.approvalsAnswered[WINDOWS - 1] ?? 0);
// Supplier Onboarding is in S-05's and S-22's story, so the newest window's decisions leave it out.
const NEWEST_APPS = ['crewShift', 'fleet', 'training', 'purchase', 'cards'];

// What the history adds per window: the story number less what the estate's own rows already hold there.
const minus = (story, estateCounts, what) => story.map((v, i) => {
  const n = v - (estateCounts[i] ?? 0);
  if (n < 0) throw new Error(what + ': the estate already holds ' + estateCounts[i] + ' in window ' + i + ', more than the story\'s ' + v + '.');
  return n;
});
const ADD_ASKED = minus(APPROVALS_ASKED, E.approvalsAsked, 'approvals asked');
const ADD_ANSWERED = minus(APPROVALS_ANSWERED, E.approvalsAnswered, 'approvals answered');
const ADD_DRAFTS = minus(AI_DRAFTS, E.aiDrafts, 'AI drafts');
const ADD_FORWARD = minus(AI_FORWARD, E.aiTakenForward, 'AI drafts taken forward');
const ADD_FLAGGED = minus(FLAGGED, E.flagged, 'flagged deployments');

// ---------------------------------------------------------------------------------------------------------------
// 2. The fictional cast: applications, their business owners (who answer), and who proposes (the makers)
// ---------------------------------------------------------------------------------------------------------------

// Operating applications outside every scenario's own story, whose business owner is one of the estate's people (not a
// demo persona), so no persona's queue, team page or evidence pack the scenarios count gains a row.
const APPS = {
  crewShift: { id: byName('Crew Shift Mobile'), name: 'Crew Shift Mobile', owner: person(215), maker: person(1102), target: id(522), deployer: person(1102), versions: { before: '1.3.', after: '1.4.', split: '2026-09-22' }, kind: 'managed-solution' },
  fleet: { id: byName('Fleet Maintenance Log'), name: 'Fleet Maintenance Log', owner: person(215), maker: person(1102), target: id(522), deployer: person(1102), versions: { before: '2.1.' }, kind: 'managed-solution' },
  training: { id: byName('Training Records'), name: 'Training Records', owner: person(1112), maker: person(1113), target: id(1405), deployer: person(1113), versions: { before: '2.2.' }, kind: 'managed-solution' },
  purchase: { id: byName('Purchase Approvals'), name: 'Purchase Approvals', owner: person(1110), maker: person(1103), target: id(1402), deployer: person(1103), versions: { before: '3.1.' }, kind: 'managed-solution' },
  cards: { id: byName('Card Transactions Feed'), name: 'Card Transactions Feed', owner: person(1108), maker: person(1103) },
  supplier: { id: byName('Supplier Onboarding'), name: 'Supplier Onboarding', owner: person(1108), maker: person(1103) },
};
const DECISION_APPS = ['crewShift', 'fleet', 'training', 'purchase', 'cards', 'supplier'];
const DEPLOY_APPS = ['crewShift', 'fleet', 'training', 'purchase'];
const REVIEW_APPS = ['crewShift', 'fleet', 'training', 'purchase', 'cards', 'supplier'];
// Balanced's rules for the two decision types: the business owner answers (approval-rule.json).
const RULES = {
  'go-live': { rule: 'go-live-owner', timeout: 5, outcome: 'go', reject: 'no-go' },
  acceptance: { rule: 'acceptance-approval', timeout: 10, outcome: 'accept', reject: 'reject' },
};

// ---------------------------------------------------------------------------------------------------------------
// 3. The rows
// ---------------------------------------------------------------------------------------------------------------

const rows = [];
const add = (entity, rowId, columns, key) => rows.push({ entity, id: rowId, ...(key ? { key } : {}), columns: { ...columns, configurationSetVersion: 1 } });
const clean = columns => Object.fromEntries(Object.entries(columns).filter(([, v]) => v !== undefined && v !== null));

// IDs: snapshots 7000+, decisions 7200+, approval records 7300+, artifact versions 7400+, deployments 7500+,
// reviews 7600+. Decision numbers DEC-0037 to DEC-0100: below the estate's DEC-0101, so the engine's next number after
// the highest stays DEC-0204 for the director.
let nextDecision = 7200;
let nextApproval = 7300;
let nextArtifact = 7400;
let nextDeployment = 7500;
let nextReview = 7600;
let nextRun = 9100;

// The days an event of window i may fall on: after the install, before the floor, and inside the window; in the newest
// window, between NEWEST_FROM_DAYS and NEWEST_TO_DAYS before the estate day (R1-01).
const eventDays = i => (i === WINDOWS - 1
  ? { lo: -NEWEST_FROM_DAYS, hi: -NEWEST_TO_DAYS }
  : { lo: Math.max(windowStart(i), INSTALL_OFFSET + 1), hi: Math.min(windowEnd(i), -HISTORY_FLOOR_DAYS) });

// ---- 3a. Decisions and their approval answers ----

const decisions = [];
let appTurn = 0;
const versionOf = { crewShift: 0, fleet: 0, training: 0, purchase: 0, cards: 0, supplier: 0 };
// A release number for a decision's statement, below the versions the estate holds (Crew Shift Mobile 1.4.0 went out on
// 2026-09-22, so its later releases are 1.4.x).
function releaseOf(key, day) {
  versionOf[key]++;
  const base = { crewShift: day > '2026-09-22' ? '1.4' : '1.3', fleet: '2.1', training: '2.2', purchase: '3.1', cards: '4.0', supplier: '0.9' }[key];
  return base + '.' + versionOf[key];
}

function decision(i, shape, ai, apps = DECISION_APPS) {
  const key = apps[appTurn++ % apps.length];
  const app = APPS[key];
  // Supplier Onboarding is not live yet (change and release), so its decisions are acceptances.
  const type = key === 'supplier' || appTurn % 3 === 0 ? 'acceptance' : 'go-live';
  const r = RULES[type];
  const { lo, hi } = eventDays(i);
  // The whole sequence fits inside the window: asked early enough for an expiry and a second request.
  const room = shape === 'answered' ? 4 : r.timeout + 5;
  const start = between(lo, Math.max(lo, hi - room));
  const createdOn = at(start, clock());
  const release = releaseOf(key, createdOn.slice(0, 10));
  const statement = type === 'go-live'
    ? 'Go live with ' + app.name + ' ' + release + ' for every site.'
    : app.name + ' ' + release + ' works as agreed in test and is ready for release.';
  const reason = type === 'go-live'
    ? pick(['The pilot sites used it for two weeks with no open defects.', 'Support has the runbook, and the rollback was tried in test.', 'The users signed off the test cases, and training is done.'])
    : pick(['The test cases passed, and the users checked the changed screens.', 'Every agreed change works in test, and the numbers reconcile.', 'The owner tried the main tasks in test and found nothing open.']);
  const decisionId = id(nextDecision++);
  const records = [];
  let asked = plusMinutes(createdOn, between(30, 240));
  const request = (requestedOn, answer) => {
    const expiresOn = plusMinutes(requestedOn, r.timeout * 1440);
    const recordId = id(nextApproval);
    const run = nextRun++;
    nextApproval++;
    const base = {
      decision: decisionId, approvalRule: r.rule, requiredOwnerRole: 'business-owner', askedPrincipal: app.owner, isConsultation: false,
      requestedOn, expiresOn,
    };
    if (answer === 'expired') {
      records.push({ id: recordId, columns: { ...base, outcome: 'approval-expired', outcomeMeaning: 'expired', countsTowardRequirement: false } });
      return expiresOn;
    }
    const respondedOn = answer === 'late' ? plusMinutes(expiresOn, between(300, 1300)) : plusMinutes(requestedOn, between(90, Math.min(r.timeout, 3) * 1440));
    const outcome = answer === 'rejected' ? 'rejected' : 'approved';
    records.push({ id: recordId, columns: {
      ...base, approver: app.owner, approverActorKind: 'person', approverActorMeaning: 'person', approverPrincipalKind: 'user',
      outcome: 'approval-' + outcome, outcomeMeaning: outcome, countsTowardRequirement: outcome === 'approved' && answer !== 'late', approverHoldsRequiredRole: true,
      typedReason: answer === 'rejected' ? 'Not yet: the users found an open defect in test. Ask again once it is fixed.' : undefined,
      respondedOn, channel: pick(['teams', 'outlook']), flowRunUrl: 'https://runner.example.org/runs/approvals/' + run,
    } });
    return respondedOn;
  };
  let decidedOn;
  if (shape === 'answered' || shape === 'rejected') {
    decidedOn = request(asked, shape === 'rejected' ? 'rejected' : 'on-time');
  } else {
    // Expired: nobody answered in time, so it was asked again the next day. Late: the answer came after Expires On and
    // does not count (OP-03), so it was asked again.
    const first = request(asked, shape);
    decidedOn = request(plusMinutes(first, between(600, 1400)), 'on-time');
  }
  const rejected = shape === 'rejected';
  add('decision', decisionId, clean({
    recordNumber: null, decisionType: type, subjectKind: 'business-application', subjectApplication: app.id, statement, reason,
    outcome: rejected ? r.reject : r.outcome, status: rejected ? 'decision-rejected' : 'decision-accepted', statusMeaning: rejected ? 'rejected' : 'accepted',
    decider: app.owner, decidedOn, engineCheckedOn: decidedOn, createdOn,
    createdByPrincipal: ai ? undefined : app.maker,
    isAiCreated: ai ? true : undefined, draftedByClientApp: ai ? 'Claude Code' : undefined, draftedForPrincipal: ai ? app.maker : undefined,
    performedByActorKind: 'person', performedByPrincipal: app.maker,
  }));
  for (const rec of records) add('approval-record', rec.id, clean(rec.columns));
  decisions.push({ window: i, decisionId, ai, shape });
}

// Withdrawn: Claude Code drafted it for the maker, who withdrew it instead of taking it forward. No approval asked.
function withdrawnDraft(i) {
  const key = DECISION_APPS[appTurn++ % DECISION_APPS.length];
  const app = APPS[key];
  const { lo, hi } = eventDays(i);
  const createdOn = at(between(lo, hi - 2), clock());
  const withdrawnOn = plusMinutes(createdOn, between(600, 2800));
  add('decision', id(nextDecision++), clean({
    recordNumber: null, decisionType: 'acceptance', subjectKind: 'business-application', subjectApplication: app.id,
    statement: app.name + ' ' + releaseOf(key, createdOn.slice(0, 10)) + ' works as agreed in test and is ready for release.',
    reason: 'Drafted from the test run; the tests it named were not the agreed ones.',
    status: 'decision-withdrawn', statusMeaning: 'withdrawn', createdOn, engineCheckedOn: withdrawnOn,
    isAiCreated: true, draftedByClientApp: 'Claude Code', draftedForPrincipal: app.maker,
    performedByActorKind: 'person', performedByPrincipal: app.maker,
  }));
  decisions.push({ window: i, ai: true, shape: 'withdrawn' });
}

// Per window: answered on time (A), expired then asked again (B), answered late then asked again (C). Asked =
// A + 2B + 2C and answered = A + B + 2C, so B = asked - answered and A = answered - B - 2C.
const LATE = [1, 1, 1, 1, 0];
const REJECTED = [0, 1, 0, 1, 0];
for (let i = 0; i < WINDOWS - 1; i++) {
  const b = ADD_ASKED[i] - ADD_ANSWERED[i];
  const c = LATE[i];
  const a = ADD_ANSWERED[i] - b - 2 * c;
  if (b < 0 || a < 0) throw new Error('Window ' + i + ': ' + ADD_ASKED[i] + ' asked and ' + ADD_ANSWERED[i] + ' answered cannot be told with ' + c + ' late answers.');
  if (ADD_FORWARD[i] > a + b + c) throw new Error('Window ' + i + ': more AI drafts taken forward than decisions.');
  const shapes = [...Array(b).fill('expired'), ...Array(c).fill('late'), ...Array(REJECTED[i]).fill('rejected'), ...Array(a - REJECTED[i]).fill('answered')];
  // The drafts a person took forward are the first decisions answered on time; the rest of the drafts were withdrawn.
  let forward = ADD_FORWARD[i];
  for (const shape of shapes) {
    const ai = forward > 0 && shape === 'answered';
    if (ai) forward--;
    decision(i, shape, ai);
  }
  if (forward > 0) throw new Error('Window ' + i + ': not enough decisions for the AI drafts taken forward.');
  for (let n = 0; n < ADD_DRAFTS[i] - ADD_FORWARD[i]; n++) withdrawnDraft(i);
}


// ---- 3b. Production deployments, flagged and not ----

const FLAG_TURN = [
  { isOtherPath: true, route: 'person-in-app' },
  { isMissingApproval: true, route: 'pipeline-step' },
  { isOutsideWindow: true, route: 'pipeline-step' },
  { isOtherPath: true, isMissingApproval: true, route: 'person-in-app' },
];
let flagTurn = 0;
let deployTurn = 0;
const deployCount = { crewShift: 0, fleet: 0, training: 0, purchase: 0 };
const deploymentPlan = [];
for (let i = 0; i < WINDOWS - 1; i++) {
  const { lo, hi } = eventDays(i);
  const n = ADD_FLAGGED[i] + CLEAN[i];
  const slots = Array.from({ length: n }, (_, k) => ({ flagged: k < ADD_FLAGGED[i] }));
  for (const slot of slots) deploymentPlan.push({ ...slot, offset: between(lo, hi), app: DEPLOY_APPS[deployTurn++ % DEPLOY_APPS.length] });
}
deploymentPlan.sort((a, b) => a.offset - b.offset);
for (const d of deploymentPlan) {
  const app = APPS[d.app];
  deployCount[d.app]++;
  const split = app.versions.split && dayAt(d.offset) > app.versions.split;
  const version = (split ? app.versions.after : app.versions.before) + deployCount[d.app];
  const artifactId = id(nextArtifact++);
  const recordId = id(nextDeployment++);
  add('artifact-version', artifactId, { businessApplication: app.id, artifactKind: app.kind, artifactName: app.name + ' solution', version });
  const flags = d.flagged ? FLAG_TURN[flagTurn++ % FLAG_TURN.length] : { route: 'pipeline-step' };
  const startedOn = at(d.offset, clock());
  const runSlug = app.name.toLowerCase().replace(/[^a-z0-9]+/g, '-');
  add('deployment-record', recordId, clean({
    businessApplication: app.id, artifactVersion: artifactId, deploymentTarget: app.target, deploymentRoute: flags.route,
    runUrl: flags.route === 'pipeline-step' ? 'https://pipelines.example.org/history/' + runSlug + '/runs/' + (nextRun++) : undefined,
    startedOn, finishedOn: plusMinutes(startedOn, between(6, 25)), result: 'deployment-succeeded', resultMeaning: 'succeeded',
    deployedBy: app.deployer, gateLevelApplied: d.flagged ? 'flag' : 'advise',
    isOutsideWindow: Boolean(flags.isOutsideWindow), isOtherPath: Boolean(flags.isOtherPath), isMissingApproval: Boolean(flags.isMissingApproval), isAiOnlyCodeApproval: false,
    idempotencyKey: 'history/' + recordId,
  }));
}

// ---- 3c. Reviews opened and done (all done, before the floor or in the newest window, so none is open or overdue today) ----

const REVIEW_TYPES = ['access-check', 'owner-check', 'tier-check', 'benefit'];
let reviewTurn = 0;
for (let i = 0; i < WINDOWS - 1; i++) {
  const { lo, hi } = eventDays(i);
  for (let n = 0; n < REVIEW_OPENED_OF(i); n++) {
    const app = APPS[REVIEW_APPS[reviewTurn % REVIEW_APPS.length]];
    const type = REVIEW_TYPES[reviewTurn % REVIEW_TYPES.length];
    reviewTurn++;
    const opened = between(lo, hi);
    const due = opened + between(14, 30);
    // The last NEWEST_REVIEWS_DONE of window 4 are done in the newest window (R1-01), so its done reviews continue.
    const newest = i === WINDOWS - 2 && n >= REVIEW_OPENED_OF(i) - NEWEST_REVIEWS_DONE;
    const done = newest ? between(-NEWEST_FROM_DAYS, -NEWEST_TO_DAYS) : Math.min(opened + between(3, 24), -HISTORY_FLOOR_DAYS);
    add('review', id(nextReview++), {
      businessApplication: app.id, reviewType: type, status: 'review-done', statusMeaning: 'done', trigger: 'cadence',
      createdOn: at(opened, '06:00'), dueOn: dayAt(due), doneOn: dayAt(Math.max(done, opened)), reviewer: app.owner,
    });
  }
}
function REVIEW_OPENED_OF(i) { return REVIEWS_OPENED[i]; }

// ---- 3d. The newest window's answers (R1-01), drawn after every earlier event so the earlier rows stay as they were ----

// Answered on time by the business owner, one rejected; no AI draft among them, so the AI
// drafts stay the estate's own.
if (ADD_NEWEST_ANSWERED < 0) throw new Error('The estate already gives ' + E.approvalsAnswered[WINDOWS - 1] + ' answers in the newest window, more than ' + NEWEST_ANSWERED + '.');
for (let n = 0; n < ADD_NEWEST_ANSWERED; n++) decision(WINDOWS - 1, n < NEWEST_REJECTED ? 'rejected' : 'answered', false, NEWEST_APPS);

// Record numbers in date order, so the oldest history decision has the lowest number.
const decisionRows = rows.filter(r => r.entity === 'decision').sort((a, b) => a.columns.createdOn.localeCompare(b.columns.createdOn) || a.id.localeCompare(b.id));
const FIRST_NUMBER = 100 - decisionRows.length + 1;
decisionRows.forEach((r, n) => { r.columns = { recordNumber: 'DEC-' + String(FIRST_NUMBER + n).padStart(4, '0'), ...Object.fromEntries(Object.entries(r.columns).filter(([k]) => k !== 'recordNumber')) }; });

// ---- 3e. The daily State Snapshots, from the install day to the day before the estate day ----

// The owner gaps of each portfolio on a day: the gaps the estate has today that had already started (Safety Findings
// Tracker's from 2026-09-30, Desk Booking's from 2026-10-31), plus the gaps closed since, spread over the portfolios
// by how many applications each has.
const P = L.byPortfolio;
const liveGaps = Object.fromEntries(P.map(p => [p.portfolio, p.ownerGaps]));
const GAP_STARTS = [
  { portfolio: portfolioId('Field operations'), from: '2026-09-30' },
  { portfolio: portfolioId('People and workplace'), from: '2026-10-31' },
];
const gapsStarted = offset => {
  const base = { ...liveGaps };
  for (const g of GAP_STARTS) if (dayAt(offset) < g.from) base[g.portfolio] = Math.max(0, base[g.portfolio] - 1);
  return base;
};
// The window before the newest one: its closed gaps sit in these portfolios, so their owner coverage reads up since.
const LAST_CLOSED = [portfolioId('Field operations'), portfolioId('Customer services'), portfolioId('Finance')];

function portfolioGaps(offset, totalGaps) {
  const base = gapsStarted(offset);
  let extra = totalGaps - Object.values(base).reduce((a, b) => a + b, 0);
  const gaps = { ...base };
  if (extra <= 0) return gaps;
  if (offset > windowEnd(3)) {
    for (const p of LAST_CLOSED) if (extra > 0) { gaps[p]++; extra--; }
  }
  // The rest by largest remainder over each portfolio's covered applications.
  const room = P.map(p => ({ p: p.portfolio, room: p.count - gaps[p.portfolio] }));
  const all = room.reduce((a, r) => a + r.room, 0);
  const share = room.map(r => ({ ...r, exact: (extra * r.room) / all }));
  share.forEach(s => { s.n = Math.min(s.room, Math.floor(s.exact)); });
  let left = extra - share.reduce((a, s) => a + s.n, 0);
  for (const s of [...share].sort((a, b) => (b.exact - b.n) - (a.exact - a.n) || a.p.localeCompare(b.p))) {
    if (left <= 0) break;
    if (s.n < s.room) { s.n++; left--; }
  }
  for (const s of share) gaps[s.p] += s.n;
  return gaps;
}

// A value on a day: the window-end values hit exactly, a straight line between them, and a small seeded wobble on the
// days between, never within 3 days of a window's last day, so a store read up to 3 days late (demo local up
// --made-days-ago) reads the story's numbers too. start: the value on the install day; live: on the estate day.
const ENDS = [0, 1, 2, 3, 4].map(windowEnd);
function curve(offset, values, start, live, wobble) {
  const points = [[INSTALL_OFFSET, start], ...ENDS.map((o, i) => [o, values[i]]), [0, live]];
  let k = 0;
  while (k < points.length - 2 && offset > points[k + 1][0]) k++;
  const [o0, v0] = points[k];
  const [o1, v1] = points[k + 1];
  const exact = v0 + ((v1 - v0) * (offset - o0)) / (o1 - o0);
  const onEnd = ENDS.some(o => Math.abs(offset - o) <= 3);
  return Math.round(exact) + (onEnd || offset === INSTALL_OFFSET ? 0 : wobble);
}

const wobbleRand = seeded(175);
const ownerAll = L.ownerCoverage.all;
const liveCovered = L.ownerCoverage.covered;
// The first is the day after the install: the daily check runs at 06:00 UTC and the install was made at 09:00.
for (let offset = INSTALL_OFFSET + 1; offset <= -1; offset++) {
  const w = () => { const x = wobbleRand(); return x < 0.12 ? -1 : x > 0.88 ? 1 : 0; };
  const day = dayAt(offset);
  const coveredOnCurve = Math.min(ownerAll, Math.max(0, curve(offset, OWNER, OWNER[0] - 2, liveCovered, w())));
  const docs = Math.min(L.documentsCurrent.all, Math.max(0, curve(offset, DOCS, DOCS[0] - 2, L.documentsCurrent.current, w())));
  const share = Math.min(L.shareRegistered.seen, Math.max(0, curve(offset, SHARE, SHARE[0] - 1, L.shareRegistered.registered, w())));
  const overdueReviews = Math.max(0, curve(offset, REVIEWS_OVERDUE, REVIEWS_OVERDUE[0] + 1, L.reviewsOverdue, w()));
  const overdueApprovals = Math.max(0, curve(offset, APPROVALS_OVERDUE, APPROVALS_OVERDUE[0], Math.min(1, APPROVALS_OVERDUE[4]), 0));
  const openReviews = Math.max(overdueReviews, curve(offset, [34, 33, 32, 31, 30], 35, Math.min(L.reviewsOpen, 30), w()));
  const openApprovals = Math.max(overdueApprovals, curve(offset, [14, 13, 12, 11, 10], 9, 10, w()));
  // A gap that had started stays a gap, so the covered count is what the portfolios' gaps leave.
  const gaps = portfolioGaps(offset, ownerAll - coveredOnCurve);
  const covered = ownerAll - Object.values(gaps).reduce((a, g) => a + g, 0);
  add('state-snapshot', id(7000 + offset - INSTALL_OFFSET - 1), {
    key: 'state-snapshot:' + day,
    snapshotDay: day,
    takenOn: day + 'T06:00:00Z',
    trigger: 'seed',
    configurationVersion: 1,
    figuresVersion: 1,
    registeredApplications: L.registeredApplications,
    ownerCoverage: { covered, all: ownerAll },
    documentsCurrent: { current: docs, all: L.documentsCurrent.all },
    // The share of the latest gap check run on the day; the history keeps no run rows of its own, so it names none.
    shareRegistered: { registered: share, seen: L.shareRegistered.seen, gapCheckRun: null },
    reviewsOpen: openReviews,
    reviewsOverdue: overdueReviews,
    approvalsOpen: openApprovals,
    approvalsOverdue: overdueApprovals,
    aiDraftsWaiting: offset < windowEnd(2) ? 2 : 1,
    byTierStage: L.byTierStage,
    byPortfolio: P.map(p => ({ portfolio: p.portfolio, count: p.count, ownerGaps: gaps[p.portfolio] })),
  }, 'state-snapshot:' + day);
}
// The snapshot rows lose configurationSetVersion: a snapshot carries configurationVersion (O28), not the stamp.
for (const r of rows) if (r.entity === 'state-snapshot') delete r.columns.configurationSetVersion;

// ---------------------------------------------------------------------------------------------------------------
// 4. Checks, the file and a summary
// ---------------------------------------------------------------------------------------------------------------

const EVENT_MOMENTS = {
  decision: c => [c.createdOn, c.decidedOn, c.engineCheckedOn],
  'approval-record': c => [c.requestedOn, c.respondedOn, c.outcomeMeaning === 'expired' ? null : undefined],
  'deployment-record': c => [c.startedOn, c.finishedOn],
  review: c => [c.createdOn, c.doneOn],
};
// Every moment falls after the install day and before the floor, or inside the newest window's band (R1-01).
const inNewestBand = o => o >= -NEWEST_FROM_DAYS && o <= -NEWEST_TO_DAYS;
for (const r of rows) {
  for (const m of (EVENT_MOMENTS[r.entity]?.(r.columns) ?? []).filter(Boolean)) {
    const o = offsetOf(m);
    if (o <= INSTALL_OFFSET || (o > -HISTORY_FLOOR_DAYS && !inNewestBand(o))) throw new Error(r.entity + ' ' + r.id + ' has ' + m + ', outside the install day, the ' + HISTORY_FLOOR_DAYS + '-day floor and the newest window\'s band.');
  }
}
const snapshots = rows.filter(r => r.entity === 'state-snapshot');
if (snapshots.length !== INSTALL_DAYS_BEFORE - 1) throw new Error('Expected ' + (INSTALL_DAYS_BEFORE - 1) + ' snapshots, wrote ' + snapshots.length + '.');

const ordered = [
  ...rows.filter(r => r.entity === 'state-snapshot'),
  ...rows.filter(r => r.entity !== 'state-snapshot'),
];
writeFileSync(outputPath, JSON.stringify({
  description: 'Six months of fictional history for the demo estate (wave 8, W8-03), generated by seed/demo-history.gen.mjs (node seed/demo-history.gen.mjs from src/adapters/azure) and seeded after seed/demo-estate.json by the demo kit. One State Snapshot a day from the install day, ' + INSTALL_DAYS_BEFORE + ' days before the estate day ' + ESTATE_DAY + ', to the day before it, and backdated events, all at least ' + HISTORY_FLOOR_DAYS + ' days before the estate day: decisions with the approval answers people gave them, decisions Claude Code drafted for a person, production deployments with their flags, and reviews opened and done; and, ' + NEWEST_FROM_DAYS + ' to ' + NEWEST_TO_DAYS + ' days before the estate day, the approval answers and done reviews that carry those flows on into the newest window. The last snapshots are pinned to the live figures (seed/demo-history.anchor.json). The dates move with the estate (seed/estate-dates.mjs). Every ID is a patterned placeholder and every name and URL is fictional.',
  rows: ordered,
}, null, 2) + '\n');

const perWindow = (entity, moment, filter = () => true) => {
  const n = Array(WINDOWS).fill(0);
  for (const r of rows.filter(x => x.entity === entity && filter(x.columns))) { const m = moment(r.columns); if (m && windowOf(m) >= 0) n[windowOf(m)]++; }
  return n;
};
const snapAt = i => snapshots.find(s => s.columns.snapshotDay === dayAt(windowEnd(i))).columns;
const pct = (a, b) => Math.round((1000 * a) / b) / 10;
console.log('Wrote ' + outputPath + ' with ' + rows.length + ' rows: ' + JSON.stringify(rows.reduce((acc, r) => ({ ...acc, [r.entity]: (acc[r.entity] ?? 0) + 1 }), {})) + '.');
console.log('Snapshots ' + snapshots[0].columns.snapshotDay + ' to ' + snapshots.at(-1).columns.snapshotDay + '. Windows W0 to W4 end ' + ENDS.map(dayAt).join(', ') + '.');
console.log('Owner coverage % W0..W4: ' + [0, 1, 2, 3, 4].map(i => pct(snapAt(i).ownerCoverage.covered, ownerAll)).join(', ') + '; live ' + pct(liveCovered, ownerAll));
console.log('Documents current %: ' + [0, 1, 2, 3, 4].map(i => pct(snapAt(i).documentsCurrent.current, L.documentsCurrent.all)).join(', ') + '; live ' + pct(L.documentsCurrent.current, L.documentsCurrent.all));
console.log('Share registered %: ' + [0, 1, 2, 3, 4].map(i => pct(snapAt(i).shareRegistered.registered, L.shareRegistered.seen)).join(', ') + '; live ' + pct(L.shareRegistered.registered, L.shareRegistered.seen));
console.log('Reviews overdue: ' + [0, 1, 2, 3, 4].map(i => snapAt(i).reviewsOverdue).join(', ') + '; live ' + L.reviewsOverdue + '. Approvals overdue: ' + [0, 1, 2, 3, 4].map(i => snapAt(i).approvalsOverdue).join(', ') + '; live ' + L.approvalsOverdue);
const asked = perWindow('approval-record', c => c.requestedOn).map((v, i) => v + (E.approvalsAsked[i] ?? 0));
const answered = perWindow('approval-record', c => c.respondedOn, c => ['approved', 'rejected'].includes(c.outcomeMeaning)).map((v, i) => v + (E.approvalsAnswered[i] ?? 0));
const drafts = perWindow('decision', c => c.createdOn, c => c.isAiCreated).map((v, i) => v + (E.aiDrafts[i] ?? 0));
const flagged = perWindow('deployment-record', c => c.finishedOn, c => c.isOtherPath || c.isMissingApproval || c.isOutsideWindow).map((v, i) => v + (E.flagged[i] ?? 0));
const reviewsDone = perWindow('review', c => c.doneOn, c => c.statusMeaning === 'done').map((v, i) => v + (E.reviewsDone[i] ?? 0));
console.log('With the estate, W0..W5: approvals asked ' + asked.join(', ') + ', answered ' + answered.join(', ') + '; AI drafts ' + drafts.join(', ') + '; flagged ' + flagged.join(', ') + '; reviews done ' + reviewsDone.join(', ') + '.');
console.log('Portfolio owner gaps at W4 (' + dayAt(windowEnd(4)) + ') and live: ' + P.map(p => p.name + ' ' + snapAt(4).byPortfolio.find(b => b.portfolio === p.portfolio).ownerGaps + '/' + p.ownerGaps).join(', ') + '.');
