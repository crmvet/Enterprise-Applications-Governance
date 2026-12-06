// A get_health answer for the unit tests (wave 8, W8-05), in the tool's output shape (data/contracts.ts Health).
// Fictional fixture data only, never shipped: the demo estate's six portfolios (Accounts payable under Finance) and
// four support teams, with patterned IDs. People and workplace is red on Natalie Brooks's leave.
import type { Health, HealthCell, HealthCellStatus, HealthItem, HealthRow, HealthSignal, HealthSignalKey } from '../data/contracts';

const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
export const HEALTH_PORTFOLIOS = { field: id(501), finance: id(1200), payable: id(1201), people: id(1202), customer: id(1203), shared: id(1204) };
export const HEALTH_TEAMS = { fieldApps: id(1106), serviceDesk: id(1107), platform: id(1108), financeApps: id(1109) };
export const TRAVEL_REQUESTS = id(1301);

const signal = (key: HealthSignalKey, label: string, unit: 'percent' | 'count', up: boolean, green: number | null, red: number | null, link: string, scope: 'all' | 'estate' = 'all', target = false): HealthSignal => ({
  key,
  label,
  unit,
  healthyDirection: up ? 'up' : 'down',
  scope,
  thresholds: { green, red, greenSource: green === null ? null : target ? 'measure-targets' : 'health-thresholds', redSource: red === null ? null : 'health-thresholds' },
  link,
});

export const HEALTH_SIGNALS: HealthSignal[] = [
  signal('owner-coverage', 'Owner coverage', 'percent', true, 95, 75, '/app/owners?view=gaps', 'all', true),
  signal('deputies', 'Deputies', 'count', false, 0, 3, '/app/owners?view=gaps'),
  signal('reviews-overdue', 'Overdue reviews', 'count', false, 0, 3, '/app/reviews?state=overdue'),
  signal('approvals-expiring', 'Approvals expiring', 'count', false, 0, 2, '/app/approvals?view=open'),
  signal('documents-current', 'Documents current', 'percent', true, 90, 75, '/app/documents?state=stale', 'all', true),
  signal('share-registered', 'Unregistered apps', 'percent', true, 95, 80, '/app/gap-check?view=open', 'estate', true),
  signal('flags-open', 'Flags not followed up', 'count', false, 0, 3, '/app/deployments?view=flagged'),
  signal('owners-leaving', 'Owners leaving', 'count', false, 0, 1, '/app/owners?view=leavers'),
  signal('slide-back-signals', 'Slide-back signals', 'count', false, 0, 3, '/app/measures', 'estate', true),
];

// One row's cells, signal by signal: [value, status], counts read from the value for a count signal.
type Spec = Partial<Record<HealthSignalKey, [number | null, HealthCellStatus]>>;
const DEFAULT: Spec = {
  'owner-coverage': [100, 'green'],
  deputies: [0, 'green'],
  'reviews-overdue': [0, 'green'],
  'approvals-expiring': [0, 'green'],
  'documents-current': [100, 'green'],
  'share-registered': [null, 'estate-only'],
  'flags-open': [0, 'green'],
  'owners-leaving': [0, 'green'],
  'slide-back-signals': [null, 'estate-only'],
};

function cells(row: string, spec: Spec, change?: Partial<Record<HealthSignalKey, number>>): HealthCell[] {
  return HEALTH_SIGNALS.map(s => {
    const [value, status] = spec[s.key] ?? DEFAULT[s.key]!;
    const shift = change?.[s.key];
    return {
      signal: s.key,
      value,
      numerator: null,
      denominator: null,
      count: s.unit === 'count' ? value ?? 0 : 0,
      hidden: 0,
      status,
      statusReason: status === 'estate-only' ? 'This figure belongs to no application, so the estate row holds it.' : `${s.label} on ${row}.`,
      change: shift === undefined ? null : { direction: shift > 0 ? 'up' : shift < 0 ? 'down' : 'same', amount: Math.abs(shift), unit: 'points', better: shift > 0, words: `up ${Math.abs(shift)} points since the window before` },
      link: s.link,
    };
  });
}

const worst = (c: HealthCell[]) => (c.some(x => x.status === 'red') ? 'red' : c.some(x => x.status === 'yellow') ? 'yellow' : c.some(x => x.status === 'green') ? 'green' : 'grey');

function row(rowId: string, kind: HealthRow['kind'], refId: string | null, name: string, spec: Spec, extra: Partial<HealthRow> = {}, change?: Partial<Record<HealthSignalKey, number>>): HealthRow {
  const c = cells(name, spec, change);
  return { id: rowId, kind, refId, name, parentPortfolioId: null, depth: 0, applications: 5, status: worst(c), cells: c, ...extra };
}

const P = HEALTH_PORTFOLIOS;
const T = HEALTH_TEAMS;

export const HEALTH_ROWS: HealthRow[] = [
  row('estate', 'estate', null, 'Estate', {
    'owner-coverage': [88, 'yellow'], 'reviews-overdue': [3, 'yellow'], 'flags-open': [4, 'yellow'], 'owners-leaving': [1, 'red'],
    'share-registered': [85, 'yellow'], 'slide-back-signals': [2, 'yellow'], 'documents-current': [86, 'yellow'],
  }, { applications: 30 }, { 'owner-coverage': 7 }),
  row(`portfolio:${P.field}`, 'portfolio', P.field, 'Field operations', { 'owner-coverage': [83, 'yellow'], 'flags-open': [2, 'yellow'] }, {}, { 'owner-coverage': 5 }),
  row(`portfolio:${P.finance}`, 'portfolio', P.finance, 'Finance', { 'owner-coverage': [90, 'yellow'], 'flags-open': [2, 'yellow'] }),
  row(`portfolio:${P.payable}`, 'portfolio', P.payable, 'Accounts payable', { 'owner-coverage': [80, 'yellow'], 'flags-open': [2, 'yellow'] }, { parentPortfolioId: P.finance, depth: 1 }),
  row(`portfolio:${P.people}`, 'portfolio', P.people, 'People and workplace', { 'owner-coverage': [78, 'yellow'], 'owners-leaving': [1, 'red'], 'reviews-overdue': [1, 'yellow'], deputies: [1, 'yellow'] }),
  row(`portfolio:${P.customer}`, 'portfolio', P.customer, 'Customer services', { 'reviews-overdue': [2, 'yellow'], 'owner-coverage': [92, 'yellow'] }),
  row(`portfolio:${P.shared}`, 'portfolio', P.shared, 'Shared platforms', {}),
  row(`team:${T.fieldApps}`, 'team', T.fieldApps, 'Field Apps Support', { 'flags-open': [1, 'yellow'] }),
  row(`team:${T.serviceDesk}`, 'team', T.serviceDesk, 'Service Desk', { 'reviews-overdue': [1, 'yellow'] }),
  row(`team:${T.platform}`, 'team', T.platform, 'Platform Team', {}),
  row(`team:${T.financeApps}`, 'team', T.financeApps, 'Finance Apps Support', {}),
];

export const LEAVER_ITEM: HealthItem = {
  entity: 'business-application',
  id: TRAVEL_REQUESTS,
  label: 'Travel Requests: no business owner since Natalie Brooks left',
  note: 'Natalie Brooks is disabled in Entra and left on 2026-10-30.',
  ageDays: 29,
  ageUnit: 'days',
  recordUrl: `https://product.example.org/app/records/business-application/${TRAVEL_REQUESTS}`,
  applicationId: TRAVEL_REQUESTS,
  pending: null,
  fix: {
    actions: [{
      key: 'name-successor',
      tool: 'propose_owner_change',
      label: 'Name the successor',
      route: null,
      whoCan: 'An application owner, an AI lead, a platform admin, a data owner or a data governance lead can propose this.',
      args: {
        businessApplicationId: TRAVEL_REQUESTS,
        applicationName: 'Travel Requests',
        ownerRoleKey: 'business-owner',
        isDeputy: false,
        mode: 'replace',
        endingAssignmentId: id(1401),
        endingPrincipal: { objectId: id(1112), displayLabel: 'Natalie Brooks', principalKind: 'user' },
        suggestedPrincipal: null,
      },
    }],
  },
};

export const REVIEW_ITEM: HealthItem = {
  entity: 'review',
  id: id(5310),
  label: 'REV-0031 Access check, Travel Requests',
  note: 'due 2026-11-02',
  ageDays: 26,
  ageUnit: 'days',
  recordUrl: `https://product.example.org/app/records/review/${id(5310)}`,
  applicationId: TRAVEL_REQUESTS,
  pending: { decisionId: id(4100), decisionNumber: 'DEC-0142', words: 'DEC-0142, waiting for approval' },
  fix: { actions: [{ key: 'propose-outcome', tool: 'save_decision_proposal', label: 'Propose the outcome', route: null, whoCan: 'A reviewer of this type can propose this.', args: { reviewId: id(5310), reviewTypeLabel: 'Access check', applicationName: 'Travel Requests', decisionType: { key: 'review-outcome', label: 'Review outcome' } } }] },
};

export const healthFixture = (): Health => ({
  asOf: '2026-11-28',
  dayBasis: 'caller',
  windowDays: 30,
  configurationVersion: 1,
  portfolio: null,
  scopeNotes: ['Owners leaving counts holders Entra reports disabled or deleted; a leave date is shown only to a platform admin.'],
  signals: HEALTH_SIGNALS,
  rows: HEALTH_ROWS,
  verdict: {
    estate: 'yellow',
    portfolios: { green: 1, yellow: 4, red: 1, grey: 0 },
    teams: { green: 2, yellow: 2, red: 0, grey: 0 },
    sentence: 'Estate yellow. Portfolios: 1 green, 4 yellow, 1 red. Teams: 2 green, 2 yellow.',
  },
  reddest: [
    { ...LEAVER_ITEM, row: `portfolio:${P.people}`, rowName: 'People and workplace', signal: 'owners-leaving', signalLabel: 'Owners leaving', status: 'red' },
    { ...REVIEW_ITEM, row: `portfolio:${P.people}`, rowName: 'People and workplace', signal: 'reviews-overdue', signalLabel: 'Overdue reviews', status: 'yellow' },
  ],
  items: null,
});
