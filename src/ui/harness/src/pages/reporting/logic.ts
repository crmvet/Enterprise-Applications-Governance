// The Reporting page's logic (wave 8, W8-02): the read's answer turned into the view the charts draw, the tiles, the
// links of each bucket, the names and sentences the charts carry, and the 390 px "Most depended on" list. Pure functions
// only, so logic.test.ts checks them without a browser.
import { appHref, parseAppPath, type AppRoute } from '../../app/routes';
import type {
  Reporting,
  ReportingApprovalPoint,
  ReportingFlagKey,
  ReportingReviewPoint,
  ReportingSource,
  ReportingWindow,
} from '../../data/contracts';
import { fmtDayMonth, plural } from '../../data/format';

export const REPORT_WINDOW_DAYS = [7, 30, 90] as const;
export type ReportWindowDays = (typeof REPORT_WINDOW_DAYS)[number];

export function reportWindowDaysOf(value: string | number | undefined | null): ReportWindowDays {
  const n = Number(value);
  return n === 7 || n === 90 ? n : 30;
}

// The coverage figures, in the order the page draws them.
export const COVERAGE_KEYS = ['owner-coverage', 'documents-current', 'share-registered'] as const;

// ---------- the view the charts draw ----------

export interface ViewCoverage {
  key: string;
  label: string;
  scope: 'estate' | 'portfolio';
  target: number | null;
  targetBand: { low: number; high: number } | null;
  points: { index: number; value: number | null; numerator: number | null; denominator: number | null; source: ReportingSource }[];
  link: string | null;
}

export interface ViewAiWindow {
  index: number;
  aiDrafts: number;
  takenForward: number;
  personDecisions: number;
  aiApprovals: number;
  aiCallsRefused: number;
}

export interface ViewApp {
  id: string;
  name: string;
  portfolioId: string | null;
  dependants: number;
  dependencies: number;
  link: string | null;
}

export interface ReportView {
  asOf: string;
  dayBasis: 'caller' | 'utc';
  windowDays: number;
  windows: ReportingWindow[];
  portfolio: { portfolioId: string; name: string } | null;
  hiddenIntakes: number;
  summary: string;
  composition: {
    tiers: { key: string; label: string }[];
    stages: { key: string; label: string }[];
    cells: { tier: string; stage: string; count: number; link: string | null }[];
    byTier: { tier: string; count: number; link: string | null }[];
    byStage: { stage: string; count: number; link: string | null }[];
    total: number;
    link: string | null;
  };
  coverage: ViewCoverage[];
  approvalFlow: { windows: ReportingApprovalPoint[]; answeredLink: string | null; openLink: string | null };
  aiWork: { windows: ViewAiWindow[]; aiApprovalsTotal: number; link: string | null };
  flags: { types: { key: string; label: string; count: number; series: { index: number; count: number }[]; link: string | null }[]; total: number; link: string | null };
  reviews: { windows: ReportingReviewPoint[]; link: string | null };
  dependencies: {
    portfolios: { portfolioId: string | null; name: string }[];
    applications: ViewApp[];
    links: { from: string; to: string }[];
    betweenPortfolios: { from: string | null; to: string | null; count: number }[];
  };
}

// ---------- the answer, made safe ----------

const arr = <T,>(v: T[] | null | undefined): T[] => (Array.isArray(v) ? v : []);
const num = (v: unknown): number => (typeof v === 'number' && Number.isFinite(v) ? v : 0);
const numOrNull = (v: unknown): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : null);
const str = (v: unknown): string | null => (typeof v === 'string' && v ? v : null);

// A tier or stage with no value yet (an application not yet tiered) gets a key of its own.
export const NONE_KEY = 'none';
const keyOf = (k: { key: string } | null | undefined) => k?.key ?? NONE_KEY;

// get_reporting's answer (data/contracts.ts Reporting, the tool's strict output schema) as the view the charts draw:
// every series oldest first, a value the read left out drawn as empty (null, never 0), the tiers and stages in the
// order byTier and byStage give (tier rank, lifecycle order), and the portfolios of the network in the order its
// applications come (by portfolio name). summary is the envelope's sentence of what moved most. A missing part keeps
// the rest of the page drawing instead of failing it as a whole.
export function normalizeReporting(raw: Partial<Reporting> | null | undefined, summary = ''): ReportView {
  const r = raw ?? {};
  const byIndex = <T extends { index: number }>(xs: T[] | null | undefined) => [...arr(xs)].sort((a, b) => a.index - b.index);
  const comp = r.composition;
  const cells = arr(comp?.cells);
  const tiers: { key: string; label: string }[] = [];
  const stages: { key: string; label: string }[] = [];
  const add = (list: { key: string; label: string }[], k: { key: string; label: string } | null | undefined, none: string) => {
    const key = keyOf(k);
    if (!list.some(x => x.key === key)) list.push({ key, label: k?.label ?? none });
  };
  for (const t of arr(comp?.byTier)) add(tiers, t.tier, 'No tier yet');
  for (const c of cells) add(tiers, c.tier, 'No tier yet');
  for (const s of arr(comp?.byStage)) add(stages, s.stage, 'No stage yet');
  for (const c of cells) add(stages, c.stage, 'No stage yet');
  const apps = arr(r.dependencies?.applications);
  const portfolios: { portfolioId: string | null; name: string }[] = [];
  for (const a of apps) {
    const id = a.portfolio?.portfolioId ?? null;
    if (id && !portfolios.some(p => p.portfolioId === id)) portfolios.push({ portfolioId: id, name: a.portfolio?.name ?? 'A portfolio' });
  }
  const flagPoints = byIndex(r.flags?.points);
  const newestFlags = flagPoints[flagPoints.length - 1];
  const newestFlagged = newestFlags ? num(newestFlags.flagged) : 0;
  return {
    asOf: r.asOf ?? '',
    dayBasis: r.dayBasis === 'caller' ? 'caller' : 'utc',
    windowDays: num(r.windowDays) || 30,
    windows: byIndex(r.windows),
    portfolio: r.portfolio ?? null,
    hiddenIntakes: num(r.hiddenIntakes),
    summary,
    composition: {
      tiers,
      stages,
      cells: cells.map(c => ({ tier: keyOf(c.tier), stage: keyOf(c.stage), count: num(c.count), link: str(c.link) })),
      byTier: arr(comp?.byTier).map(t => ({ tier: keyOf(t.tier), count: num(t.count), link: str(t.link) })),
      byStage: arr(comp?.byStage).map(s => ({ stage: keyOf(s.stage), count: num(s.count), link: str(s.link) })),
      total: num(comp?.total),
      link: str(comp?.link),
    },
    coverage: arr(r.coverage?.series).map(c => ({
      key: c.key,
      label: c.label,
      scope: c.scope === 'portfolio' ? 'portfolio' : 'estate',
      target: numOrNull(c.target),
      targetBand: c.targetBand ? { low: num(c.targetBand.from), high: num(c.targetBand.to) } : null,
      points: byIndex(c.points).map(p => ({
        index: p.index,
        value: numOrNull(p.value),
        numerator: numOrNull(p.numerator),
        denominator: numOrNull(p.denominator),
        source: p.source === 'records' || p.source === 'snapshot' ? p.source : null,
      })),
      link: str(c.link),
    })),
    approvalFlow: {
      windows: byIndex(r.approvalFlow?.points).map(p => ({ ...p, overdue: numOrNull(p.overdue), overdueSource: p.overdueSource ?? null })),
      answeredLink: str(r.approvalFlow?.answeredLink),
      openLink: str(r.approvalFlow?.openLink),
    },
    aiWork: {
      windows: byIndex(r.aiWork?.points).map(p => ({
        index: p.index,
        aiDrafts: num(p.aiDrafts),
        takenForward: num(p.takenForwardByPerson),
        personDecisions: num(p.decidedByPerson),
        aiApprovals: num(p.aiApprovals),
        aiCallsRefused: num(p.aiCallsRefused),
      })),
      aiApprovalsTotal: num(r.aiWork?.aiApprovalsTotal),
      link: str(r.aiWork?.link),
    },
    flags: {
      types: arr(r.flags?.newest).map(f => ({
        key: f.flag.key,
        label: f.flag.label,
        count: num(f.count),
        series: flagPoints.map(p => ({ index: p.index, count: num(p[f.flag.key as ReportingFlagKey]) })),
        link: str(f.link),
      })),
      total: newestFlagged,
      link: str(r.flags?.link),
    },
    reviews: {
      windows: byIndex(r.reviews?.points).map(p => ({ ...p, overdue: numOrNull(p.overdue), overdueSource: p.overdueSource ?? null })),
      link: str(r.reviews?.link),
    },
    dependencies: {
      portfolios,
      applications: apps.map(a => ({ id: a.id, name: a.name, portfolioId: a.portfolio?.portfolioId ?? null, dependants: num(a.dependants), dependencies: num(a.dependencies), link: str(a.link) })),
      links: arr(r.dependencies?.links).map(l => ({ from: l.from, to: l.to })),
      betweenPortfolios: arr(r.dependencies?.betweenPortfolios).map(b => ({ from: b.fromPortfolio ?? null, to: b.toPortfolio ?? null, count: num(b.count) })),
    },
  };
}

// Whether a coverage series has earlier windows with no value because the daily snapshot counts the whole estate and
// the page is narrowed to one portfolio.
export function estateOnlyGaps(c: ViewCoverage, view: ReportView): boolean {
  return !!view.portfolio && c.scope === 'estate' && c.points.slice(0, -1).some(p => p.value === null);
}

// ---------- links ----------

// The route behind a bucket: the link the read gives when it is a page of this web app (a path such as
// "/app/applications?tier=tier-1&stage=build", or a full URL whose path is one), else the fallback the page builds from
// the same keys. A link to anything else is never followed.
export function bucketRoute(link: string | null | undefined, fallback: AppRoute, base = '/app/'): AppRoute {
  if (typeof link === 'string' && link) {
    let url: URL | null = null;
    try {
      url = new URL(link, 'http://localhost');
    } catch {
      url = null;
    }
    if (url && (url.protocol === 'http:' || url.protocol === 'https:')) {
      const route = parseAppPath(url.pathname, url.search, base);
      if (route.page !== 'not-found') return route;
    }
  }
  return fallback;
}

export function bucketHref(link: string | null | undefined, fallback: AppRoute, base = '/app/'): string {
  return appHref(bucketRoute(link, fallback, base), base);
}

// The fallbacks, from routes that exist today (W8-02-1).
export const FALLBACK = {
  composition: (tier?: string, stage?: string, portfolio?: string): AppRoute => ({
    page: 'applications',
    filter: { ...(tier ? { tierKeys: [tier] } : {}), ...(stage ? { lifecycleStageKeys: [stage] } : {}), ...(portfolio ? { portfolioIds: [portfolio] } : {}) },
  }),
  coverage: (key: string, portfolio?: string): AppRoute =>
    key === 'documents-current' ? { page: 'documents', state: 'stale', ...(portfolio ? { portfolioId: portfolio } : {}) }
      : key === 'share-registered' ? { page: 'gap-check', view: 'open' }
        : { page: 'owners', view: 'gaps', ...(portfolio ? { portfolioId: portfolio } : {}) },
  approvals: (view: 'answered' | 'open', portfolio?: string): AppRoute => ({ page: 'approvals', view, ...(portfolio ? { portfolioId: portfolio } : {}) }),
  aiWork: (portfolio?: string): AppRoute => ({ page: 'ai-activity', ...(portfolio ? { portfolioId: portfolio } : {}) }),
  flag: (key?: string): AppRoute => ({ page: 'deployments', view: 'flagged', ...(isFlagKey(key) ? { flagKeys: [key] } : {}) }),
  reviews: (portfolio?: string): AppRoute => ({ page: 'reviews', state: 'overdue', ...(portfolio ? { portfolioId: portfolio } : {}) }),
  map: (id: string): AppRoute => ({ page: 'map', id }),
};

const FLAG_KEYS = ['outside-window', 'other-path', 'missing-approval', 'ai-only-code-approval'] as const;
function isFlagKey(key: string | undefined): key is (typeof FLAG_KEYS)[number] {
  return !!key && (FLAG_KEYS as readonly string[]).includes(key);
}

// ---------- numbers in words ----------

export function percentText(value: number | null): string {
  return value === null ? 'No value' : `${Math.round(value)}%`;
}

export function percentOf(part: number, whole: number): number | null {
  return whole > 0 ? Math.round((part / whole) * 100) : null;
}

// The change since the window before, in points: "Up 6 points since the window before".
export function changeText(now: number | null, before: number | null): string | null {
  if (now === null || before === null) return null;
  const d = Math.round(now - before);
  if (d === 0) return 'Same as the window before';
  return `${d > 0 ? 'Up' : 'Down'} ${plural(Math.abs(d), 'point', 'points')} since the window before`;
}

export const SOURCE_TEXT: Record<'snapshot' | 'records' | 'none', string> = {
  snapshot: 'daily snapshot of the window’s last day',
  records: 'the records as they stand now',
  none: 'no snapshot',
};

export function sourceText(source: ReportingSource): string {
  return SOURCE_TEXT[source ?? 'none'];
}

export function windowRange(w: ReportingWindow | undefined, index: number): string {
  return w ? `${fmtDayMonth(w.from)} to ${fmtDayMonth(w.to)}` : `Window ${index + 1}`;
}

export function windowEnd(w: ReportingWindow | undefined, index: number): string {
  return w ? fmtDayMonth(w.to) : `W${index + 1}`;
}

// ---------- tiles ----------

export interface Tiles {
  registered: number;
  ownerCoverage: number | null;
  ownerCoverageChange: string | null;
  onTime: number | null;
  onTimeOf: { onTime: number; answered: number } | null;
  aiApprovals: number;
  aiDrafts: number;
}

const newest = <T,>(xs: T[]): T | undefined => xs[xs.length - 1];

export function coverageOf(data: ReportView, key: string): ViewCoverage | undefined {
  return data.coverage.find(c => c.key === key);
}

// The newest value and the one in the window before it (the latest earlier window with a value).
export function lastTwo(c: ViewCoverage | undefined): { now: number | null; before: number | null } {
  const points = c?.points ?? [];
  const now = newest(points)?.value ?? null;
  const before = [...points.slice(0, -1)].reverse().find(p => p.value !== null)?.value ?? null;
  return { now, before };
}

export function tilesOf(data: ReportView): Tiles {
  const owner = lastTwo(coverageOf(data, 'owner-coverage'));
  const flow = newest(data.approvalFlow.windows);
  return {
    registered: data.composition.total,
    ownerCoverage: owner.now,
    ownerCoverageChange: changeText(owner.now, owner.before),
    onTime: flow ? percentOf(flow.answeredOnTime, flow.answered) : null,
    onTimeOf: flow ? { onTime: flow.answeredOnTime, answered: flow.answered } : null,
    aiApprovals: Math.max(data.aiWork.aiApprovalsTotal, data.aiWork.windows.reduce((n, w) => n + num(w.aiApprovals), 0)),
    aiDrafts: data.aiWork.windows.reduce((n, w) => n + num(w.aiDrafts), 0),
  };
}

// ---------- composition ----------

// The stages that hold at least one application, in lifecycle order (the order the read gives), so the stacked bars
// and the heat grid never draw empty stages; every tier stays, even with none.
export function stagesInUse(data: ReportView): { key: string; label: string }[] {
  const used = new Set(data.composition.cells.filter(c => c.count > 0).map(c => c.stage));
  return data.composition.stages.filter(s => used.has(s.key));
}

export function cellCount(data: ReportView, tier: string, stage: string): number {
  return data.composition.cells.filter(c => c.tier === tier && c.stage === stage).reduce((n, c) => n + c.count, 0);
}

export function cellLink(data: ReportView, tier: string, stage: string): string | null {
  return data.composition.cells.find(c => c.tier === tier && c.stage === stage)?.link ?? null;
}

export function tierTotal(data: ReportView, tier: string): number {
  const given = data.composition.byTier.find(t => t.tier === tier);
  return given ? num(given.count) : data.composition.cells.filter(c => c.tier === tier).reduce((n, c) => n + c.count, 0);
}

// "4 applications: Tier 2, Build". Starts with the count a cell or a bar shows (SC 2.5.3).
export function applicationsName(count: number, ...where: string[]): string {
  return `${plural(count, 'application', 'applications')}: ${where.filter(Boolean).join(', ')}`;
}

// ---------- the dependency network ----------

// The applications with the most dependants, most first, then by name; only those something depends on.
export function mostDependedOn(apps: ViewApp[], n = 10): ViewApp[] {
  return [...apps].filter(a => a.dependants > 0).sort((a, b) => b.dependants - a.dependants || a.name.localeCompare(b.name)).slice(0, n);
}

// A portfolio key for the ring: the portfolio ID, or "none" for applications with no portfolio yet.
export const NO_PORTFOLIO = 'none';
export const portfolioKey = (id: string | null | undefined) => (id ? id.toLowerCase() : NO_PORTFOLIO);

export function ringPortfolios(data: ReportView): { key: string; name: string }[] {
  const listed = data.dependencies.portfolios.map(p => ({ key: portfolioKey(p.portfolioId), name: p.name }));
  const seen = new Set(listed.map(p => p.key));
  const missing = data.dependencies.applications.some(a => !seen.has(portfolioKey(a.portfolioId)));
  return missing ? [...listed, { key: NO_PORTFOLIO, name: 'No portfolio yet' }] : listed;
}

export function portfolioName(data: ReportView, id: string | null): string {
  if (!id) return 'No portfolio yet';
  return data.dependencies.portfolios.find(p => portfolioKey(p.portfolioId) === portfolioKey(id))?.name ?? 'A portfolio';
}

export function dependantsName(app: ViewApp): string {
  return `${app.name}: ${plural(app.dependants, 'application depends', 'applications depend')} on it, it depends on ${app.dependencies}. Opens its dependency map`;
}

// ---------- chart sentences (each chart's one-sentence name) ----------

export function windowsWords(data: ReportView): string {
  return `${plural(data.windows.length, 'window', 'windows')} of ${data.windowDays} days`;
}

export function coverageSentence(c: ViewCoverage, data: ReportView): string {
  const values = c.points.map(p => p.value).filter((v): v is number => v !== null);
  const first = c.points.find(p => p.value !== null)?.value ?? null;
  const last = lastTwo(c).now;
  const target = c.target !== null ? ` Target ${c.target}%.` : ' No target set.';
  if (!values.length) return `${c.label} over ${windowsWords(data)}: no value yet.${target}`;
  return `${c.label} over ${windowsWords(data)}: from ${percentText(first)} to ${percentText(last)}.${target}`;
}

export function compositionSentence(data: ReportView): string {
  const parts = data.composition.tiers.map(t => `${t.label} ${tierTotal(data, t.key)}`);
  return `${plural(data.composition.total, 'registered application', 'registered applications')} by risk tier, stacked by lifecycle stage: ${parts.join(', ')}.`;
}

export function approvalSentence(ws: ReportingApprovalPoint[]): string {
  const n = newest(ws);
  if (!n) return 'Approval flow: no window yet.';
  const overdue = n.overdue === null ? 'no overdue count' : `${n.overdue} overdue at its end`;
  return `Approval requests per window. Newest window: ${n.asked} asked, ${n.answered} answered, ${n.answeredOnTime} on time, ${overdue}.`;
}

export function aiSentence(ws: ViewAiWindow[]): string {
  const n = newest(ws);
  const approvals = ws.reduce((k, w) => k + w.aiApprovals, 0);
  if (!n) return 'AI work: no window yet.';
  return `AI drafts against decisions by a person, per window. Newest window: ${n.aiDrafts} AI drafts, ${n.personDecisions} person decisions. AI approvals in every window: ${approvals}.`;
}

export function flagsSentence(data: ReportView): string {
  const parts = data.flags.types.map(t => `${t.label} ${t.count}`);
  return `Flagged deployments by flag type in the newest window: ${parts.length ? parts.join(', ') : 'none'}.`;
}

export function reviewsSentence(ws: ReportingReviewPoint[]): string {
  const n = newest(ws);
  if (!n) return 'Reviews: no window yet.';
  return `Reviews per window. Newest window: ${n.opened} opened, ${n.done} done, ${n.overdue === null ? 'no overdue count' : `${n.overdue} overdue at its end`}.`;
}

export function ringSentence(data: ReportView): string {
  const top = mostDependedOn(data.dependencies.applications, 1)[0];
  const most = top ? ` Most depended on: ${top.name}, with ${plural(top.dependants, 'dependant', 'dependants')}.` : '';
  return `Dependency network: ${plural(data.dependencies.applications.length, 'application', 'applications')} in ${plural(ringPortfolios(data).length, 'portfolio', 'portfolios')}, ${plural(data.dependencies.links.length, 'dependency', 'dependencies')}.${most}`;
}

// Whether every AI approval count is 0, which is what the write guard makes true; the page says so only when the
// numbers say so.
export function noAiApprovals(ws: ViewAiWindow[]): boolean {
  return ws.every(w => w.aiApprovals === 0);
}
