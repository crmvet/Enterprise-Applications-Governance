// The Reporting page's logic (wave 8, W8-02): the answer made safe, the bucket links, the tiles, the composition
// counts, the "Most depended on" list, the chart sentences, and the names of the chart links against the label in name
// rule (SC 2.5.3). Fictional fixture data (testing/reportingFixture.ts).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { labelInName } from '../../../scripts/a11y-rules.mjs';
import type { Reporting } from '../../data/contracts';
import { FIXTURE_APPS, FIXTURE_PORTFOLIOS, FIXTURE_SUMMARY, reportingFixture } from '../../testing/reportingFixture';
import {
  aiSentence,
  applicationsName,
  approvalSentence,
  bucketHref,
  bucketRoute,
  cellCount,
  changeText,
  compositionSentence,
  coverageOf,
  coverageSentence,
  dependantsName,
  estateOnlyGaps,
  NONE_KEY,
  FALLBACK,
  flagsSentence,
  lastTwo,
  mostDependedOn,
  noAiApprovals,
  normalizeReporting,
  percentOf,
  percentText,
  portfolioName,
  reportWindowDaysOf,
  ringPortfolios,
  ringSentence,
  sourceText,
  stagesInUse,
  tierTotal,
  tilesOf,
} from './logic';

const data = () => normalizeReporting(reportingFixture());

test('the window choice is 7, 30 or 90 days, 30 for anything else', () => {
  assert.deepEqual([7, '90', 30, '14', undefined, null, 'x'].map(reportWindowDaysOf), [7, 90, 30, 30, 30, 30, 30]);
});

test('a missing part of the answer reads as empty, so the page still draws the rest', () => {
  const d = normalizeReporting({ asOf: '2026-12-05', windows: [{ index: 1, from: '2026-11-06', to: '2026-12-05' }, { index: 0, from: '2026-10-07', to: '2026-11-05' }] } as Partial<Reporting>);
  assert.deepEqual(d.windows.map(w => w.index), [0, 1]);
  assert.equal(d.windowDays, 30);
  assert.equal(d.dayBasis, 'utc');
  assert.deepEqual(d.composition.cells, []);
  assert.equal(d.composition.total, 0);
  assert.deepEqual(d.coverage, []);
  assert.deepEqual(d.flags.types, []);
  assert.deepEqual(d.dependencies.applications, []);
  assert.equal(normalizeReporting(null).summary, '');
});

test('the answer keeps its numbers and puts every series oldest first', () => {
  const raw = reportingFixture();
  raw.approvalFlow.points.reverse();
  raw.coverage.series[0].points.reverse();
  const d = normalizeReporting(raw);
  assert.deepEqual(d.approvalFlow.windows.map(w => w.index), [0, 1, 2, 3, 4, 5]);
  assert.deepEqual(d.coverage[0].points.map(p => p.value), [52, 60, 68, 75, 81, 88]);
});

test('a bucket opens the route the read gives when it is a page of this web app, else the route built from its keys', () => {
  const fallback = FALLBACK.composition('tier-1', 'build');
  assert.deepEqual(bucketRoute('/app/applications?tier=tier-2&stage=test', fallback), { page: 'applications', filter: { tierKeys: ['tier-2'], lifecycleStageKeys: ['test'] } });
  assert.equal(bucketHref('https://eag.example.test/app/deployments?view=flagged&flag=missing-approval', FALLBACK.flag()), '/app/deployments?view=flagged&flag=missing-approval');
  assert.equal(bucketHref(null, fallback), '/app/applications?stage=build&tier=tier-1');
  assert.equal(bucketHref('/app/no-such-page', fallback), '/app/applications?stage=build&tier=tier-1');
  assert.equal(bucketHref('javascript:alert(1)', fallback), '/app/applications?stage=build&tier=tier-1');
  assert.equal(bucketHref('/elsewhere/applications', fallback), '/app/applications?stage=build&tier=tier-1');
});

test('the fallbacks use the filters the lists honour today', () => {
  const P = FIXTURE_PORTFOLIOS.field;
  assert.equal(bucketHref(null, FALLBACK.coverage('owner-coverage', P)), `/app/owners?view=gaps&portfolio=${P}`);
  assert.equal(bucketHref(null, FALLBACK.coverage('documents-current')), '/app/documents?state=stale');
  assert.equal(bucketHref(null, FALLBACK.coverage('share-registered')), '/app/gap-check?view=open');
  assert.equal(bucketHref(null, FALLBACK.approvals('answered')), '/app/approvals?view=answered');
  assert.equal(bucketHref(null, FALLBACK.aiWork()), '/app/ai-activity');
  assert.equal(bucketHref(null, FALLBACK.flag('outside-window')), '/app/deployments?view=flagged&flag=outside-window');
  assert.equal(bucketHref(null, FALLBACK.flag('not-a-flag')), '/app/deployments?view=flagged');
  assert.equal(bucketHref(null, FALLBACK.reviews()), '/app/reviews?state=overdue');
  assert.equal(bucketHref(null, FALLBACK.map(FIXTURE_APPS[0])), `/app/records/business-application/${FIXTURE_APPS[0]}/map`);
});

test('the tiles: registered applications, owner coverage now with its change, decisions on time, AI approvals', () => {
  const t = tilesOf(data());
  assert.equal(t.registered, 12);
  assert.equal(t.ownerCoverage, 88);
  assert.equal(t.ownerCoverageChange, 'Up 7 points since the window before');
  assert.equal(t.onTime, 95);
  assert.deepEqual(t.onTimeOf, { onTime: 19, answered: 20 });
  assert.equal(t.aiApprovals, 0);
  assert.equal(t.aiDrafts, 71);
});

test('the change since the window before skips a window with no value, and says so in points', () => {
  assert.deepEqual(lastTwo(coverageOf(data(), 'documents-current')), { now: 83, before: 80 });
  const c = { ...coverageOf(data(), 'owner-coverage')! };
  c.points = c.points.map((p, i) => (i === 4 ? { ...p, value: null } : p));
  assert.deepEqual(lastTwo(c), { now: 88, before: 75 });
  assert.equal(changeText(80, 82), 'Down 2 points since the window before');
  assert.equal(changeText(80, 79), 'Up 1 point since the window before');
  assert.equal(changeText(80, 80), 'Same as the window before');
  assert.equal(changeText(null, 80), null);
  assert.equal(percentOf(19, 20), 95);
  assert.equal(percentOf(0, 0), null);
  assert.equal(percentText(null), 'No value');
  assert.equal(percentText(87.6), '88%');
});

test('each point names its source: a daily snapshot, the records now, or no snapshot', () => {
  assert.equal(sourceText('snapshot'), 'daily snapshot of the window’s last day');
  assert.equal(sourceText('records'), 'the records as they stand now');
  assert.equal(sourceText(null), 'no snapshot');
});

test('the composition draws only the stages in use, in lifecycle order, and keeps every tier', () => {
  const d = data();
  assert.deepEqual(stagesInUse(d).map(s => s.key), ['build', 'test', 'operate', 'retire']);
  assert.equal(cellCount(d, 'tier-2', 'build'), 2);
  assert.equal(cellCount(d, 'tier-3', 'idea'), 0);
  assert.deepEqual(d.composition.tiers.map(t => tierTotal(d, t.key)), [4, 5, 3]);
  const noTotals = normalizeReporting({ ...reportingFixture(), composition: { ...reportingFixture().composition, byTier: [] } });
  assert.deepEqual(noTotals.composition.tiers.map(t => tierTotal(noTotals, t.key)), [4, 5, 3]);
});

test('Most depended on lists the applications with the most dependants, then by name, and only those with any', () => {
  const top = mostDependedOn(data().dependencies.applications, 10);
  assert.deepEqual(top.map(a => `${a.name} ${a.dependants}`), [
    'Ledger Bridge 4',
    'Inspection Scheduler 3',
    'Customer Directory 2',
    'Crew Roster 1',
    'Invoice Matching 1',
    'Leave Planner 1',
  ]);
  assert.equal(mostDependedOn(data().dependencies.applications, 2).length, 2);
});

test('the ring adds "No portfolio yet" for an application without a portfolio, and names portfolios', () => {
  const d = data();
  assert.deepEqual(ringPortfolios(d).map(p => p.name), ['Field operations', 'Finance', 'People', 'Sales', 'No portfolio yet']);
  assert.equal(portfolioName(d, FIXTURE_PORTFOLIOS.finance.toUpperCase()), 'Finance');
  assert.equal(portfolioName(d, null), 'No portfolio yet');
  const withAll = normalizeReporting({ ...reportingFixture(), dependencies: { ...reportingFixture().dependencies, applications: reportingFixture().dependencies.applications.slice(0, 11) } });
  assert.equal(ringPortfolios(withAll).length, 4);
});

test('each chart states its figure in one sentence', () => {
  const d = data();
  assert.equal(coverageSentence(coverageOf(d, 'owner-coverage')!, d), 'Owner coverage over 6 windows of 30 days: from 52% to 88%. Target 95%.');
  assert.equal(coverageSentence(coverageOf(d, 'documents-current')!, d), 'Documents current over 6 windows of 30 days: from 62% to 83%. No target set.');
  assert.equal(compositionSentence(d), '12 registered applications by risk tier, stacked by lifecycle stage: Tier 1 4, Tier 2 5, Tier 3 3.');
  assert.equal(approvalSentence(d.approvalFlow.windows), 'Approval requests per window. Newest window: 24 asked, 20 answered, 19 on time, 1 overdue at its end.');
  assert.equal(aiSentence(d.aiWork.windows), 'AI drafts against decisions by a person, per window. Newest window: 22 AI drafts, 20 person decisions. AI approvals in every window: 0.');
  assert.equal(flagsSentence(d), 'Flagged deployments by flag type in the newest window: Missing approval 1, Outside the window 2, Came another way 0, AI-only code approval 0.');
  assert.equal(ringSentence(d), 'Dependency network: 12 applications in 5 portfolios, 12 dependencies. Most depended on: Ledger Bridge, with 4 dependants.');
  assert.equal(approvalSentence([]), 'Approval flow: no window yet.');
});

test('AI approvals are said to be none only when every window counts 0', () => {
  const d = data();
  assert.equal(noAiApprovals(d.aiWork.windows), true);
  const one = d.aiWork.windows.map((w, i) => (i === 2 ? { ...w, aiApprovals: 1 } : w));
  assert.equal(noAiApprovals(one), false);
  assert.equal(tilesOf({ ...d, aiWork: { ...d.aiWork, windows: one } }).aiApprovals, 1);
});

test('chart link names start with the words the link shows (SC 2.5.3)', () => {
  // A heat grid cell or a stacked segment shows its count.
  assert.notEqual(labelInName('4', applicationsName(4, 'Build', 'Tier 2')), false);
  assert.equal(labelInName('12', applicationsName(12, 'Tier 2')), true);
  // A tier label in the stacked bars.
  assert.equal(labelInName('Tier 1', `Tier 1: ${4} applications`), true);
  // A flag bar shows its label, then its count.
  assert.equal(labelInName('Missing approval 1', 'Missing approval 1: 1 flagged deployment in the newest window. Opens them'), true);
  // A dot shows no words, so its name is free; it starts with the application's name all the same.
  const app = data().dependencies.applications.find(a => a.name === 'Inspection Scheduler')!;
  assert.ok(dependantsName(app).startsWith(`${app.name}:`));
  assert.equal(dependantsName(app), 'Inspection Scheduler: 3 applications depend on it, it depends on 2. Opens its dependency map');
});

test('the real answer becomes the view: tiers and stages in byTier and byStage order, bands, flags from the points, summary', () => {
  const d = normalizeReporting(reportingFixture(), FIXTURE_SUMMARY);
  assert.equal(d.summary, FIXTURE_SUMMARY);
  assert.deepEqual(d.composition.tiers, [{ key: 'tier-1', label: 'Tier 1' }, { key: 'tier-2', label: 'Tier 2' }, { key: 'tier-3', label: 'Tier 3' }]);
  assert.deepEqual(d.composition.stages.map(s => s.key), ['build', 'test', 'operate', 'retire']);
  assert.deepEqual(coverageOf(d, 'owner-coverage')!.targetBand, { low: 95, high: 100 });
  assert.equal(coverageOf(d, 'documents-current')!.targetBand, null);
  const missing = d.flags.types.find(t => t.key === 'missing-approval')!;
  assert.deepEqual(missing.series.map(p => p.count), [3, 2, 2, 1, 1, 1]);
  assert.equal(missing.link, '/app/deployments?view=flagged&flag=missing-approval');
  assert.equal(d.flags.total, 3);
  assert.deepEqual(d.aiWork.windows[5], { index: 5, aiDrafts: 22, takenForward: 18, personDecisions: 20, aiApprovals: 0, aiCallsRefused: 0 });
  assert.deepEqual(d.dependencies.portfolios.map(p => p.name), ['Field operations', 'Finance', 'People', 'Sales']);
  assert.equal(d.dependencies.applications.find(a => a.name === 'Loose Spreadsheet Tool')!.portfolioId, null);
  assert.deepEqual(d.dependencies.betweenPortfolios[0], { from: FIXTURE_PORTFOLIOS.field, to: FIXTURE_PORTFOLIOS.field, count: 3 });
});

test('a point with no source stays empty, never 0, and its source stays null', () => {
  const p = coverageOf(data(), 'documents-current')!.points[0];
  assert.equal(p.value, null);
  assert.equal(p.source, null);
  const raw = reportingFixture();
  raw.approvalFlow.points[0] = { ...raw.approvalFlow.points[0], overdue: null, overdueSource: null };
  raw.reviews.points[1] = { ...raw.reviews.points[1], overdue: null, overdueSource: null };
  const d = normalizeReporting(raw);
  assert.equal(d.approvalFlow.windows[0].overdue, null);
  assert.equal(d.reviews.windows[1].overdue, null);
});

test('an application with no tier or stage yet gets a row of its own', () => {
  const raw = reportingFixture();
  raw.composition.cells.push({ bucket: 'none/none', tier: null, stage: null, count: 1, link: '/app/applications' });
  raw.composition.byTier.push({ tier: null, count: 1, link: '/app/applications' });
  const d = normalizeReporting(raw);
  assert.deepEqual(d.composition.tiers[3], { key: NONE_KEY, label: 'No tier yet' });
  assert.deepEqual(d.composition.stages[4], { key: NONE_KEY, label: 'No stage yet' });
  assert.equal(cellCount(d, NONE_KEY, NONE_KEY), 1);
});

test('under a portfolio, earlier windows of an estate-only figure are said to hold no value for one portfolio', () => {
  const raw = reportingFixture();
  raw.portfolio = { portfolioId: FIXTURE_PORTFOLIOS.field, name: 'Field operations' };
  const docs = raw.coverage.series[1];
  docs.points = docs.points.map((p, i) => (i < 5 ? { ...p, value: null, source: null } : p));
  const d = normalizeReporting(raw);
  assert.equal(estateOnlyGaps(coverageOf(d, 'documents-current')!, d), true);
  assert.equal(estateOnlyGaps(coverageOf(d, 'owner-coverage')!, d), false);
  assert.equal(estateOnlyGaps(coverageOf(data(), 'documents-current')!, data()), false);
});
