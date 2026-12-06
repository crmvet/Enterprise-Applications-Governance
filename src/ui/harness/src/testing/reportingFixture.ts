// A get_reporting answer for the unit tests (wave 8), in the tool's real output shape (data/contracts.ts Reporting,
// src/mcp/contracts/tools/get_reporting.output.schema.json). Fictional fixture data only, never shipped: four
// portfolios, twelve applications with patterned IDs, six windows of 30 days ending 5 Dec 2026.
import type { Reporting, ReportingFlagKey } from '../data/contracts';

const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
export const FIXTURE_PORTFOLIOS = { field: id(501), finance: id(502), people: id(503), sales: id(504) };
export const FIXTURE_APPS = Array.from({ length: 12 }, (_, i) => id(511 + i));
export const FIXTURE_SUMMARY = 'Moved most since the window before: owner coverage up 7 points; overdue reviews from 5 to 3.';

const windows = [
  { index: 0, from: '2026-06-10', to: '2026-07-09' },
  { index: 1, from: '2026-07-10', to: '2026-08-08' },
  { index: 2, from: '2026-08-09', to: '2026-09-07' },
  { index: 3, from: '2026-09-08', to: '2026-10-07' },
  { index: 4, from: '2026-10-08', to: '2026-11-06' },
  { index: 5, from: '2026-11-07', to: '2026-12-05' },
];

const points = (values: (number | null)[]) =>
  values.map((value, index) => ({
    index,
    value,
    numerator: null,
    denominator: null,
    source: value === null ? null : index === values.length - 1 ? ('records' as const) : ('snapshot' as const),
  }));

const T = { 'tier-1': { key: 'tier-1', label: 'Tier 1' }, 'tier-2': { key: 'tier-2', label: 'Tier 2' }, 'tier-3': { key: 'tier-3', label: 'Tier 3' } };
const S = { build: { key: 'build', label: 'Build' }, test: { key: 'test', label: 'Test' }, operate: { key: 'operate', label: 'Operate' }, retire: { key: 'retire', label: 'Retire' } };
const cell = (tier: keyof typeof T, stage: keyof typeof S, count: number) => ({
  bucket: `${tier}/${stage}`,
  tier: T[tier],
  stage: S[stage],
  count,
  link: `/app/applications?tier=${tier}&stage=${stage}`,
});

const P = FIXTURE_PORTFOLIOS;
const PORTFOLIO = {
  [P.field]: { portfolioId: P.field, name: 'Field operations' },
  [P.finance]: { portfolioId: P.finance, name: 'Finance' },
  [P.people]: { portfolioId: P.people, name: 'People' },
  [P.sales]: { portfolioId: P.sales, name: 'Sales' },
};
const app = (n: number, name: string, portfolioId: string | null, dependants: number, dependencies: number) => ({
  id: FIXTURE_APPS[n],
  name,
  portfolio: portfolioId ? PORTFOLIO[portfolioId] : null,
  dependants,
  dependencies,
  bucket: FIXTURE_APPS[n],
  link: `/app/records/business-application/${FIXTURE_APPS[n]}/map`,
});
const link = (from: number, to: number, key: string, label: string) => ({ from: FIXTURE_APPS[from], to: FIXTURE_APPS[to], type: { key, label } });

const FLAGS: { key: ReportingFlagKey; label: string; series: number[] }[] = [
  { key: 'missing-approval', label: 'Missing approval', series: [3, 2, 2, 1, 1, 1] },
  { key: 'outside-window', label: 'Outside the window', series: [2, 2, 1, 1, 1, 2] },
  { key: 'other-path', label: 'Came another way', series: [2, 1, 1, 1, 1, 0] },
  { key: 'ai-only-code-approval', label: 'AI-only code approval', series: [0, 1, 1, 1, 0, 0] },
];
const FLAGGED = [7, 6, 5, 4, 3, 3];

export function reportingFixture(): Reporting {
  return {
    asOf: '2026-12-05',
    dayBasis: 'caller',
    windowDays: 30,
    windows: windows.map(w => ({ ...w })),
    portfolio: null,
    hiddenIntakes: 0,
    composition: {
      total: 12,
      cells: [
        cell('tier-1', 'build', 1),
        cell('tier-1', 'operate', 3),
        cell('tier-2', 'build', 2),
        cell('tier-2', 'test', 1),
        cell('tier-2', 'operate', 2),
        cell('tier-3', 'operate', 2),
        cell('tier-3', 'retire', 1),
      ],
      byTier: [
        { tier: T['tier-1'], count: 4, link: '/app/applications?tier=tier-1' },
        { tier: T['tier-2'], count: 5, link: '/app/applications?tier=tier-2' },
        { tier: T['tier-3'], count: 3, link: '/app/applications?tier=tier-3' },
      ],
      byStage: [
        { stage: S.build, count: 3, link: '/app/applications?stage=build' },
        { stage: S.test, count: 1, link: '/app/applications?stage=test' },
        { stage: S.operate, count: 7, link: '/app/applications?stage=operate' },
        { stage: S.retire, count: 1, link: '/app/applications?stage=retire' },
      ],
      link: '/app/applications',
    },
    coverage: {
      series: [
        { key: 'owner-coverage', label: 'Owner coverage', unit: 'percent', healthyDirection: 'up', scope: 'estate', target: 95, targetSource: 'configuration', targetBand: { from: 95, to: 100 }, points: points([52, 60, 68, 75, 81, 88]), bucket: 'owner-coverage', link: '/app/owners?view=gaps' },
        { key: 'documents-current', label: 'Documents current', unit: 'percent', healthyDirection: 'up', scope: 'estate', target: null, targetSource: 'not-set', targetBand: null, points: points([null, 62, 70, 76, 80, 83]), bucket: 'documents-current', link: '/app/documents?state=stale' },
        { key: 'share-registered', label: 'Share registered', unit: 'percent', healthyDirection: 'up', scope: 'estate', target: 90, targetSource: 'configuration', targetBand: { from: 90, to: 100 }, points: points([61, 68, 74, 80, 85, 87]), bucket: 'share-registered', link: '/app/gap-check?view=open' },
      ],
      registeredApplications: 12,
    },
    approvalFlow: {
      points: [
        { index: 0, asked: 9, answered: 7, answeredOnTime: 5, overdue: 6, overdueSource: 'snapshot' },
        { index: 1, asked: 12, answered: 11, answeredOnTime: 9, overdue: 5, overdueSource: 'snapshot' },
        { index: 2, asked: 15, answered: 14, answeredOnTime: 12, overdue: 4, overdueSource: 'snapshot' },
        { index: 3, asked: 18, answered: 18, answeredOnTime: 16, overdue: 3, overdueSource: 'snapshot' },
        { index: 4, asked: 21, answered: 20, answeredOnTime: 18, overdue: 2, overdueSource: 'snapshot' },
        { index: 5, asked: 24, answered: 20, answeredOnTime: 19, overdue: 1, overdueSource: 'records' },
      ],
      open: 5,
      answeredLink: '/app/approvals?view=answered',
      openLink: '/app/approvals?view=open',
    },
    aiWork: {
      points: [
        { index: 0, aiDrafts: 2, takenForwardByPerson: 1, decidedByPerson: 7, aiApprovals: 0, aiCallsRefused: 0 },
        { index: 1, aiDrafts: 5, takenForwardByPerson: 4, decidedByPerson: 11, aiApprovals: 0, aiCallsRefused: 1 },
        { index: 2, aiDrafts: 9, takenForwardByPerson: 7, decidedByPerson: 14, aiApprovals: 0, aiCallsRefused: 0 },
        { index: 3, aiDrafts: 14, takenForwardByPerson: 12, decidedByPerson: 18, aiApprovals: 0, aiCallsRefused: 2 },
        { index: 4, aiDrafts: 19, takenForwardByPerson: 16, decidedByPerson: 20, aiApprovals: 0, aiCallsRefused: 1 },
        { index: 5, aiDrafts: 22, takenForwardByPerson: 18, decidedByPerson: 20, aiApprovals: 0, aiCallsRefused: 0 },
      ],
      aiApprovalsTotal: 0,
      refusedCallsScope: 'estate',
      link: '/app/ai-activity',
    },
    flags: {
      newest: FLAGS.map(f => ({ flag: { key: f.key, label: f.label }, count: f.series[5], bucket: f.key, link: `/app/deployments?view=flagged&flag=${f.key}` })),
      points: windows.map(w => ({
        index: w.index,
        flagged: FLAGGED[w.index],
        'missing-approval': FLAGS[0].series[w.index],
        'outside-window': FLAGS[1].series[w.index],
        'other-path': FLAGS[2].series[w.index],
        'ai-only-code-approval': FLAGS[3].series[w.index],
      })),
      link: '/app/deployments?view=flagged',
    },
    reviews: {
      points: [
        { index: 0, overdue: 14, overdueSource: 'snapshot', opened: 6, done: 3 },
        { index: 1, overdue: 12, overdueSource: 'snapshot', opened: 5, done: 7 },
        { index: 2, overdue: 9, overdueSource: 'snapshot', opened: 4, done: 7 },
        { index: 3, overdue: 7, overdueSource: 'snapshot', opened: 5, done: 7 },
        { index: 4, overdue: 5, overdueSource: 'snapshot', opened: 4, done: 6 },
        { index: 5, overdue: 3, overdueSource: 'records', opened: 3, done: 5 },
      ],
      open: 6,
      link: '/app/reviews?state=overdue',
    },
    dependencies: {
      // By portfolio name, then name; the application with no portfolio comes last here.
      applications: [
        app(1, 'Crew Roster', P.field, 1, 2),
        app(0, 'Inspection Scheduler', P.field, 3, 2),
        app(2, 'Site Photos', P.field, 0, 1),
        app(5, 'Expense Claims', P.finance, 0, 2),
        app(4, 'Invoice Matching', P.finance, 1, 1),
        app(3, 'Ledger Bridge', P.finance, 4, 0),
        app(6, 'Leave Planner', P.people, 1, 0),
        app(7, 'Onboarding Checklist', P.people, 0, 1),
        app(10, 'Customer Directory', P.sales, 2, 0),
        app(8, 'Quote Builder', P.sales, 0, 2),
        app(9, 'Rebate Tracker', P.sales, 0, 1),
        app(11, 'Loose Spreadsheet Tool', null, 0, 0),
      ],
      links: [
        link(2, 0, 'reads-data', 'Reads data'),
        link(1, 0, 'calls', 'Calls'),
        link(7, 0, 'calls', 'Calls'),
        link(0, 3, 'reads-data', 'Reads data'),
        link(4, 3, 'reads-data', 'Reads data'),
        link(5, 3, 'calls', 'Calls'),
        link(8, 3, 'calls', 'Calls'),
        link(5, 4, 'calls', 'Calls'),
        link(0, 1, 'calls', 'Calls'),
        link(1, 6, 'reads-data', 'Reads data'),
        link(8, 10, 'reads-data', 'Reads data'),
        link(9, 10, 'reads-data', 'Reads data'),
      ],
      betweenPortfolios: [
        { fromPortfolio: P.field, toPortfolio: P.field, count: 3 },
        { fromPortfolio: P.field, toPortfolio: P.finance, count: 1 },
        { fromPortfolio: P.field, toPortfolio: P.people, count: 1 },
        { fromPortfolio: P.finance, toPortfolio: P.finance, count: 3 },
        { fromPortfolio: P.people, toPortfolio: P.field, count: 1 },
        { fromPortfolio: P.sales, toPortfolio: P.finance, count: 1 },
        { fromPortfolio: P.sales, toPortfolio: P.sales, count: 2 },
      ],
      link: '/app/applications',
    },
    rows: null,
  };
}
