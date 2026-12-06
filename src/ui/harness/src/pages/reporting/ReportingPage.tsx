// The Reporting page (wave 8, W8-02-4): is governance working? One read, get_reporting, draws every figure at one
// moment: the portfolio by risk tier and lifecycle stage, owner coverage, documents current and share registered over six
// windows against their target band, the approval flow, AI drafts against person decisions (AI approvals stay 0), the
// flagged deployments by flag type, overdue reviews, and the dependency network as the large visual. Every chart has
// a caption, its numbers as a table, and links to the filtered lists behind each bucket (routes that exist today).
//   /app/reporting                       six windows of 30 days
//   ?window=7|90                         six windows of 7 or 90 days instead
//   ?portfolio=<id>                      every figure narrowed to one portfolio
// Reads: get_reporting (the figures), list_portfolios (the portfolio filter's choices). Fetch, loading and failure as on
// Measures: a failed read puts the page failure in place of the figures.
// Layout at 1280 px, a 12-column grid: four tiles; the network (8 columns) beside applications by tier (4); three trend
// cards; approval flow and AI work (6 and 6); the tier by stage heat grid and the flags (6 and 6); reviews. At 390 px one
// column: the tiles two by two, the network replaced by "Most depended on", the heat grid is its own table, and the
// trend lines keep their six points with the axis labels thinned.
import { useState, type ReactNode } from 'react';
import { measureWindowsLine } from '../admin/logic';
import { PageFailure } from '../admin/parts';
import { FilterSelect } from '../ai-audit/parts';
import { hrefTo } from '../../app/links';
import { navigate } from '../../app/navigation';
import type { RouteOf } from '../../app/routes';
import { DataStamp, EnvelopeNotes, LinkButton, Muted, PageHeader, Panel, SwitchTabs, TextLink, useNarrow } from '../../components/blocks';
import { GroupedBars, LinkBars, StackedBars, type BarSeries } from '../../components/charts/bars';
import { ChartFigure, CountLink, Legend, NumbersTable } from '../../components/charts/figure';
import { ramp } from '../../components/charts/geometry';
import { HeatGrid } from '../../components/charts/heat';
import { DependencyRing } from '../../components/charts/ring';
import { TrendLine } from '../../components/charts/trend';
import { plural, todayInZone } from '../../data/format';
import { useRead } from '../../data/reads';
import { dataOf } from '../../data/toolClient';
import { cn } from '../../lib/utils';
import { chart } from '../../theme';
import {
  aiSentence,
  applicationsName,
  approvalSentence,
  bucketHref,
  cellCount,
  cellLink,
  changeText,
  compositionSentence,
  COVERAGE_KEYS,
  coverageOf,
  coverageSentence,
  dependantsName,
  FALLBACK,
  flagsSentence,
  lastTwo,
  mostDependedOn,
  noAiApprovals,
  normalizeReporting,
  percentText,
  portfolioKey,
  portfolioName,
  REPORT_WINDOW_DAYS,
  reviewsSentence,
  ringPortfolios,
  ringSentence,
  sourceText,
  stagesInUse,
  tierTotal,
  tilesOf,
  windowEnd,
  windowRange,
  estateOnlyGaps,
  type ReportView,
  type ViewCoverage,
} from './logic';

const BASE = '/app/';
const ALL = 'all';

export function ReportingPage({ route }: { route: RouteOf<'reporting'> }) {
  const days = route.windowDays ?? 30;
  const portfolio = route.portfolioId;
  const state = useRead('get_reporting', { windowDays: days, ...(portfolio ? { portfolio } : {}) });
  const portfolios = useRead('list_portfolios', { top: 100 });
  const envelope = state.status === 'done' ? state.envelope : undefined;
  const raw = dataOf(state);
  const data = raw && envelope?.ok ? normalizeReporting(raw, envelope.summary) : null;
  const go = (next: Partial<RouteOf<'reporting'>>) => navigate(hrefTo({ page: 'reporting', windowDays: route.windowDays, portfolioId: route.portfolioId, ...next }), true);
  const options = (dataOf(portfolios)?.items ?? []).filter(p => p.isActive).map(p => ({ value: p.portfolioId.toLowerCase(), label: p.path.length > 1 ? p.path.map(x => x.name).join(' / ') : p.name }));
  const windowsLine = data ? measureWindowsLine(data, todayInZone()) : null;

  const header = (
    <PageHeader
      eyebrow="Reporting"
      title="Is governance working?"
      subtitle="The portfolio, its trends and the flow of decisions, counted from the records the product keeps. Every figure opens the records behind it."
      meta={(
        <span className="flex flex-col gap-0.5">
          {windowsLine && <span>{data?.portfolio ? `${windowsLine} Portfolio: ${data.portfolio.name}.` : windowsLine}</span>}
          <span><DataStamp envelope={envelope} /></span>
        </span>
      )}
      actions={(
        <div className="flex flex-wrap items-end gap-3 narrow:w-full">
          <SwitchTabs
            label="Window"
            ariaLabel="Window length"
            value={String(days)}
            onChange={v => go({ windowDays: v === '7' ? 7 : v === '90' ? 90 : undefined })}
            options={REPORT_WINDOW_DAYS.map(d => ({ value: String(d), label: `${d} days` }))}
          />
          <FilterSelect
            label="Portfolio"
            value={portfolio ?? ALL}
            onChange={v => go({ portfolioId: v === ALL ? undefined : v })}
            allLabel="Every portfolio"
            options={portfolio && !options.some(o => o.value === portfolio) ? [{ value: portfolio, label: data?.portfolio?.name ?? 'This portfolio' }, ...options] : options}
          />
        </div>
      )}
    />
  );
  if (envelope && !envelope.ok) return <>{header}<PageFailure failure={envelope} /></>;
  if (!data) return <>{header}<Panel title="The figures" state={state} skeletonRows={8}>{() => null}</Panel></>;

  return (
    <>
      {header}
      <ReportingView data={data} portfolio={portfolio} notes={envelope && envelope.ok && (envelope.couldNotRead.length > 0 || envelope.warnings.length > 0)
        ? <EnvelopeNotes couldNotRead={envelope.couldNotRead} warnings={envelope.warnings} />
        : null}
      />
    </>
  );
}

// The figures, drawn from one answer. Exported for the page's own checks and a design preview.
export function ReportingView({ data, portfolio, notes }: { data: ReportView; portfolio?: string; notes?: ReactNode }) {
  const narrow = useNarrow();
  const tiles = tilesOf(data);
  const owner = coverageOf(data, 'owner-coverage');
  const href = (link: string | null | undefined, fallback: Parameters<typeof bucketHref>[1]) => bucketHref(link, fallback, BASE);
  return (
    <>
      <div className="mb-4 grid grid-cols-4 gap-3 medium:grid-cols-2 narrow:gap-2.5" role="group" aria-label="Key figures">
        <ReportTile
          href={href(data.composition.link, FALLBACK.composition(undefined, undefined, portfolio))}
          label="Registered applications"
          value={data.composition.total.toLocaleString('en-GB')}
          caption={data.portfolio ? `In ${data.portfolio.name}` : `Across ${plural(data.dependencies.portfolios.length, 'portfolio', 'portfolios')}`}
        />
        <ReportTile
          href={href(owner?.link, FALLBACK.coverage('owner-coverage', portfolio))}
          label="Owner coverage now"
          value={percentText(tiles.ownerCoverage)}
          caption={tiles.ownerCoverageChange ?? 'No earlier window to compare yet'}
        />
        <ReportTile
          href={href(data.approvalFlow.answeredLink, FALLBACK.approvals('answered', portfolio))}
          label="Decisions on time"
          value={percentText(tiles.onTime)}
          caption={tiles.onTimeOf && tiles.onTimeOf.answered > 0 ? `${tiles.onTimeOf.onTime} of ${plural(tiles.onTimeOf.answered, 'request', 'requests')} answered on time, newest window` : 'No request answered in the newest window'}
        />
        <ReportTile
          href={href(data.aiWork.link, FALLBACK.aiWork(portfolio))}
          label="AI approvals"
          value={String(tiles.aiApprovals)}
          caption={tiles.aiApprovals === 0 ? 'AI drafts, people decide' : 'Approval records with an AI approver'}
          attention={tiles.aiApprovals > 0}
        />
      </div>
      {(data.summary || data.hiddenIntakes > 0 || notes) && (
        <div className="mb-4 flex flex-col gap-1.5">
          {data.summary && <p className="m-0 text-sm text-navy-2">{data.summary}</p>}
          {data.hiddenIntakes > 0 && <Muted>{`${plural(data.hiddenIntakes, 'intake request is', 'intake requests are')} hidden by your access and left out of these counts.`}</Muted>}
          {notes}
        </div>
      )}

      <div className="mb-4 grid grid-cols-12 items-start gap-4 narrow:gap-3">
        <Panel title={narrow ? 'Most depended on' : 'Dependency network'} id="network" className="col-span-8 medium:col-span-12" subtitle={narrow
          ? 'The applications the most others depend on. Each opens its dependency map.'
          : 'Applications on arcs by portfolio. A line runs from an application to one it depends on, in the color of the portfolio depended on. Choose a portfolio to light its links; a dot opens the application’s map.'}
        >
          <NetworkFigure data={data} narrow={narrow} />
        </Panel>
        <Panel title="Applications by tier" id="by-tier" className="col-span-4 medium:col-span-12" subtitle="Registered applications by risk tier, stacked by lifecycle stage.">
          <CompositionFigure data={data} portfolio={portfolio} />
        </Panel>
      </div>

      <section aria-labelledby="trends-title" className="mb-4 flex flex-col gap-3">
        <h2 id="trends-title" className="m-0 text-base font-semibold text-navy">Coverage over time</h2>
        <div className="grid grid-cols-3 gap-4 medium:grid-cols-2 narrow:grid-cols-1 narrow:gap-3">
          {COVERAGE_KEYS.map(k => coverageOf(data, k)).filter((c): c is ViewCoverage => !!c).map(c => (
            <TrendCard key={c.key} coverage={c} data={data} narrow={narrow} portfolio={portfolio} />
          ))}
        </div>
      </section>

      <div className="mb-4 grid grid-cols-2 items-start gap-4 medium:grid-cols-1 narrow:gap-3">
        <Panel title="Approval flow" id="approval-flow" subtitle="Requests asked and answered in each window, and those still open past their expiry at its end.">
          <ApprovalFigure data={data} narrow={narrow} portfolio={portfolio} />
        </Panel>
        <Panel title="AI work" id="ai-work" subtitle="AI drafts against decisions by a person, in each window.">
          <AiFigure data={data} narrow={narrow} portfolio={portfolio} />
        </Panel>
      </div>

      <div className="mb-4 grid grid-cols-2 items-start gap-4 medium:grid-cols-1 narrow:gap-3">
        <Panel title="Tier by stage" id="tier-stage" subtitle="Registered applications in each risk tier and lifecycle stage. A count opens those applications.">
          <HeatFigure data={data} portfolio={portfolio} />
        </Panel>
        <Panel title="Flagged deployments" id="flags" count={data.flags.total} subtitle="Deployments in the newest window with a flag, by flag type. One deployment can carry more than one flag.">
          <FlagsFigure data={data} />
        </Panel>
      </div>

      <Panel title="Reviews" id="reviews" className="mb-4" subtitle="Reviews opened and done in each window, and those overdue at its end.">
        <ReviewsFigure data={data} narrow={narrow} portfolio={portfolio} />
      </Panel>
    </>
  );
}

// ---------- tiles ----------

// A tile that opens the records behind its figure. Its name is its visible words, in their order (SC 2.5.3).
function ReportTile({ href, label, value, caption, attention }: { href: string; label: string; value: string; caption: string; attention?: boolean }) {
  return (
    <a
      href={href}
      className={cn(
        'relative flex min-w-0 flex-col gap-0.5 overflow-hidden rounded-xl border bg-card py-3.5 pr-4 pl-[18px] text-card-foreground no-underline shadow-xs transition-colors',
        'hover:border-line-strong hover:bg-[#fafafa] focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring',
        attention && 'before:absolute before:inset-y-0 before:left-0 before:w-1 before:bg-gold',
      )}
    >
      <span className="text-sm font-semibold text-navy-2">{label}</span>
      <span className="text-[32px] leading-10 font-semibold text-navy tabular-nums narrow:text-[28px] narrow:leading-9">{value}</span>
      <span className="text-xs leading-4 text-navy-3">{caption}</span>
    </a>
  );
}

// ---------- the dependency network ----------

function NetworkFigure({ data, narrow }: { data: ReportView; narrow: boolean }) {
  const [showRing, setShowRing] = useState(false);
  const apps = data.dependencies.applications;
  const mapHref = (a: ReportView['dependencies']['applications'][number]) => bucketHref(a.link, { page: 'map', id: a.id }, BASE);
  const sorted = [...apps].sort((a, b) => b.dependants - a.dependants || a.name.localeCompare(b.name));
  const numbers = (
    <NumbersTable
      caption="The applications of the dependency network"
      columns={['Application', 'Portfolio', 'Dependants', 'Depends on']}
      rows={sorted.map(a => ({
        key: a.id,
        cells: [<TextLink key="a" small href={mapHref(a)}>{a.name}</TextLink>, portfolioName(data, a.portfolioId), a.dependants, a.dependencies],
      }))}
    />
  );
  if (!apps.length) return <Muted>No application is registered yet, so there is no network to draw.</Muted>;
  const ring = (
    <DependencyRing
      ariaLabel={ringSentence(data)}
      keyLabel="Portfolios: choose one to light its links"
      portfolios={ringPortfolios(data)}
      apps={apps.map(a => ({ id: a.id, name: a.name, portfolio: portfolioKey(a.portfolioId), dependants: a.dependants, href: mapHref(a), label: dependantsName(a) }))}
      links={data.dependencies.links}
    />
  );
  if (narrow) {
    const top = mostDependedOn(apps, 10);
    const max = Math.max(1, ...top.map(a => a.dependants));
    return (
      <ChartFigure title="Most depended on" caption={ringSentence(data)} numbers={numbers} footer={(
        <div className="flex flex-col gap-2">
          <LinkButton small className="self-start text-sm" aria-expanded={showRing} onClick={() => setShowRing(s => !s)}>
            {showRing ? 'Hide the whole network' : 'Show the whole network'}
          </LinkButton>
          {showRing && ring}
        </div>
      )}>
        {top.length === 0 ? <Muted>No application depends on another yet.</Muted> : (
          <ol className="m-0 flex list-none flex-col gap-1.5 p-0" aria-label="Most depended on">
            {top.map(a => (
              <li key={a.id} className="grid grid-cols-[minmax(0,1fr)_minmax(0,40%)] items-center gap-2">
                <TextLink small href={mapHref(a)} className="text-sm [overflow-wrap:anywhere]">{a.name}</TextLink>
                <span className="flex items-center gap-1.5">
                  <span className="h-3 rounded-r" style={{ width: `${Math.max(6, (a.dependants / max) * 80)}%`, backgroundColor: chart.blue }} aria-hidden />
                  <span className="text-sm font-semibold text-navy tabular-nums">{a.dependants}</span>
                  <span className="sr-only">{a.dependants === 1 ? 'dependant' : 'dependants'}</span>
                </span>
              </li>
            ))}
          </ol>
        )}
      </ChartFigure>
    );
  }
  return (
    <ChartFigure title="Dependency network" caption={`${ringSentence(data)} A larger dot has more dependants; a hollow dot has none.`} numbers={numbers}>
      {ring}
    </ChartFigure>
  );
}

// ---------- composition ----------

// The stage colors, in lifecycle order: teal to blue to navy, each at least 3 to 1 on white, with a white edge between
// segments and the legend in the same order.
function stageColors(keys: string[]): Record<string, string> {
  const colors = ramp(keys.length, [chart.teal, chart.blue, chart.navy]);
  return Object.fromEntries(keys.map((k, i) => [k, colors[i]]));
}

function CompositionFigure({ data, portfolio }: { data: ReportView; portfolio?: string }) {
  const stages = stagesInUse(data);
  const colors = stageColors(stages.map(s => s.key));
  const tierHref = (tier: string) => bucketHref(data.composition.byTier.find(t => t.tier === tier)?.link, FALLBACK.composition(tier, undefined, portfolio), BASE);
  const cellHref = (tier: string, stage: string) => bucketHref(cellLink(data, tier, stage), FALLBACK.composition(tier, stage, portfolio), BASE);
  if (!data.composition.total) return <Muted>No application is registered yet.</Muted>;
  return (
    <ChartFigure
      title="Applications by tier"
      caption={compositionSentence(data)}
      legend={<Legend label="Lifecycle stages" items={stages.map(s => ({ key: s.key, label: s.label, color: colors[s.key] }))} />}
      numbers={(
        <NumbersTable
          caption="Registered applications by tier and stage"
          columns={['Tier', ...stages.map(s => s.label), 'Total']}
          rows={data.composition.tiers.map(t => ({
            key: t.key,
            cells: [
              t.label,
              ...stages.map(s => {
                const n = cellCount(data, t.key, s.key);
                return <CountLink key={s.key} count={n} href={n > 0 ? cellHref(t.key, s.key) : null} name={applicationsName(n, t.label, s.label)} />;
              }),
              <CountLink key="total" count={tierTotal(data, t.key)} href={tierHref(t.key)} name={applicationsName(tierTotal(data, t.key), t.label)} />,
            ],
          }))}
        />
      )}
    >
      <StackedBars
        ariaLabel={compositionSentence(data)}
        colors={colors}
        rows={data.composition.tiers.map(t => ({
          key: t.key,
          label: t.label,
          href: tierHref(t.key),
          hrefName: `${t.label}: ${plural(tierTotal(data, t.key), 'application', 'applications')}`,
          parts: stages.map(s => {
            const n = cellCount(data, t.key, s.key);
            return { key: s.key, value: n, href: n > 0 ? cellHref(t.key, s.key) : null, name: applicationsName(n, t.label, s.label), tip: `${t.label}, ${s.label}: ${n}` };
          }),
        }))}
      />
    </ChartFigure>
  );
}

// ---------- coverage trends ----------

const COVERAGE_LINK_TEXT: Record<string, string> = {
  'owner-coverage': 'Open the owner gaps',
  'documents-current': 'Open the stale documents',
  'share-registered': 'Open the gap check findings',
};

function TrendCard({ coverage: c, data, narrow, portfolio }: { coverage: ViewCoverage; data: ReportView; narrow: boolean; portfolio?: string }) {
  const { now, before } = lastTwo(c);
  const change = changeText(now, before);
  const band = c.targetBand ?? (c.target !== null ? { low: c.target, high: 100 } : null);
  const headingId = `trend-${c.key}`;
  const link = bucketHref(c.link, FALLBACK.coverage(c.key, portfolio), BASE);
  return (
    <section aria-labelledby={headingId} className="flex min-w-0 flex-col gap-2 rounded-xl border bg-card px-5 pt-4 pb-4 shadow-xs narrow:rounded-lg narrow:px-3.5 narrow:pt-3.5 narrow:pb-3">
      <h3 id={headingId} className="m-0 text-base leading-6 font-semibold text-navy">{c.label}</h3>
      <div className="flex flex-wrap items-baseline gap-x-2.5 gap-y-1">
        <span className="text-[28px] leading-9 font-semibold text-navy tabular-nums">{percentText(now)}</span>
        {change && <span className="text-sm text-navy-2">{change}</span>}
      </div>
      <ChartFigure
        title={c.label}
        caption={`${coverageSentence(c, data)} Earlier windows read the daily snapshot of the window’s last day; the newest reads the records now.${estateOnlyGaps(c, data) ? " The daily snapshot counts the whole estate, so earlier windows hold no value for one portfolio." : ""}`}
        legend={<Legend label={`${c.label} key`} items={[
          { key: 'snapshot', label: 'Daily snapshot', color: chart.blue, mark: 'hollow' },
          { key: 'records', label: 'Records now', color: chart.blue, mark: 'dot' },
          ...(c.target !== null ? [{ key: 'target', label: 'Target', color: chart.teal, mark: 'dash' as const }] : []),
        ]} />}
        numbers={(
          <NumbersTable
            caption={`${c.label}, by window`}
            columns={['Window', 'Value', 'Count', 'Source']}
            rows={c.points.map(p => ({
              key: String(p.index),
              cells: [
                windowRange(data.windows.find(w => w.index === p.index), p.index),
                percentText(p.value),
                p.numerator !== null && p.denominator !== null ? `${p.numerator} of ${p.denominator}` : '',
                sourceText(p.source),
              ],
            }))}
          />
        )}
        footer={<TextLink small href={link} className="self-start text-sm">{COVERAGE_LINK_TEXT[c.key] ?? 'Open the records'}</TextLink>}
      >
        <TrendLine
          compact={narrow}
          ariaLabel={coverageSentence(c, data)}
          band={band}
          target={c.target}
          points={c.points.map(p => {
            const w = data.windows.find(x => x.index === p.index);
            return {
              key: String(p.index),
              label: windowEnd(w, p.index),
              value: p.value,
              source: p.source,
              tip: `${windowRange(w, p.index)}: ${percentText(p.value)}, ${sourceText(p.source)}`,
            };
          })}
        />
      </ChartFigure>
    </section>
  );
}

// ---------- approval flow ----------

const FLOW_SERIES: BarSeries[] = [
  { key: 'asked', label: 'Asked', color: chart.navy, kind: 'bar' },
  { key: 'answered', label: 'Answered', color: chart.blue, kind: 'bar' },
  { key: 'on-time', label: 'Answered on time', color: chart.teal, kind: 'bar' },
  { key: 'overdue', label: 'Overdue at the window’s end', color: chart.amber, kind: 'hatch' },
];

function ApprovalFigure({ data, narrow, portfolio }: { data: ReportView; narrow: boolean; portfolio?: string }) {
  const ws = data.approvalFlow.windows;
  const win = (i: number) => data.windows.find(w => w.index === i);
  return (
    <ChartFigure
      title="Approval flow"
      caption={approvalSentence(ws)}
      legend={<Legend label="Approval flow key" items={FLOW_SERIES.map(s => ({ key: s.key, label: s.label, color: s.color, mark: s.kind === 'hatch' ? 'hatch' : 'bar' }))} />}
      numbers={(
        <NumbersTable
          caption="Approval flow, by window"
          columns={['Window', 'Asked', 'Answered', 'On time', 'Overdue at its end']}
          rows={ws.map(w => ({ key: String(w.index), cells: [windowRange(win(w.index), w.index), w.asked, w.answered, w.answeredOnTime, w.overdue === null ? 'No snapshot' : w.overdue] }))}
        />
      )}
      footer={(
        <span className="flex flex-wrap gap-x-4">
          <TextLink small className="text-sm" href={bucketHref(data.approvalFlow.answeredLink, FALLBACK.approvals('answered', portfolio), BASE)}>Open the answered requests</TextLink>
          <TextLink small className="text-sm" href={bucketHref(data.approvalFlow.openLink, FALLBACK.approvals('open', portfolio), BASE)}>Open the open requests</TextLink>
        </span>
      )}
    >
      <GroupedBars
        compact={narrow}
        ariaLabel={approvalSentence(ws)}
        series={FLOW_SERIES}
        slots={ws.map(w => ({
          key: String(w.index),
          label: windowEnd(win(w.index), w.index),
          values: [w.asked, w.answered, w.answeredOnTime, w.overdue],
          tip: `${windowRange(win(w.index), w.index)}: ${w.asked} asked, ${w.answered} answered, ${w.answeredOnTime} on time, ${w.overdue === null ? 'no snapshot of overdue' : `${w.overdue} overdue`}`,
        }))}
      />
    </ChartFigure>
  );
}

// ---------- AI work ----------

const AI_SERIES: BarSeries[] = [
  { key: 'drafts', label: 'AI drafts', color: chart.teal, kind: 'bar' },
  { key: 'decisions', label: 'Decisions by a person', color: chart.navy, kind: 'bar' },
  { key: 'approvals', label: 'AI approvals', color: chart.amber, kind: 'line' },
];

function AiFigure({ data, narrow, portfolio }: { data: ReportView; narrow: boolean; portfolio?: string }) {
  const ws = data.aiWork.windows;
  const zero = noAiApprovals(ws) && data.aiWork.aiApprovalsTotal === 0;
  const win = (i: number) => data.windows.find(w => w.index === i);
  return (
    <ChartFigure
      title="AI work"
      caption={zero
        ? `${aiSentence(ws)} AI approvals count approval records with an AI approver; the product refuses them, so the line stays at 0.`
        : `${aiSentence(ws)} AI approvals count approval records with an AI approver.`}
      legend={<Legend label="AI work key" items={AI_SERIES.map(s => ({ key: s.key, label: s.label, color: s.color, mark: s.kind === 'line' ? 'dash' : 'bar' }))} />}
      numbers={(
        <NumbersTable
          caption="AI work, by window"
          columns={['Window', 'AI drafts', 'Taken forward by a person', 'Decisions by a person', 'AI approvals', 'AI calls refused']}
          rows={ws.map(w => ({ key: String(w.index), cells: [windowRange(win(w.index), w.index), w.aiDrafts, w.takenForward, w.personDecisions, w.aiApprovals, w.aiCallsRefused] }))}
        />
      )}
      footer={<TextLink small className="self-start text-sm" href={bucketHref(data.aiWork.link, FALLBACK.aiWork(portfolio), BASE)}>Open AI activity</TextLink>}
    >
      <GroupedBars
        compact={narrow}
        ariaLabel={aiSentence(ws)}
        series={AI_SERIES}
        lineNote={zero ? 'AI approvals: 0' : undefined}
        slots={ws.map(w => ({
          key: String(w.index),
          label: windowEnd(win(w.index), w.index),
          values: [w.aiDrafts, w.personDecisions, w.aiApprovals],
          tip: `${windowRange(win(w.index), w.index)}: ${w.aiDrafts} AI drafts, ${w.personDecisions} person decisions, ${w.aiApprovals} AI approvals`,
        }))}
      />
    </ChartFigure>
  );
}

// ---------- tier by stage ----------

function HeatFigure({ data, portfolio }: { data: ReportView; portfolio?: string }) {
  const stages = stagesInUse(data);
  const rows = stages.length ? stages : data.composition.stages;
  if (!data.composition.total) return <Muted>No application is registered yet.</Muted>;
  return (
    <figure className="m-0 flex min-w-0 flex-col gap-2" aria-labelledby="tier-stage-caption">
      <HeatGrid
        caption="Registered applications by lifecycle stage and risk tier"
        corner="Stage"
        rows={rows}
        columns={data.composition.tiers}
        cell={(stage, tier) => {
          const n = cellCount(data, tier, stage);
          const t = data.composition.tiers.find(x => x.key === tier)?.label ?? tier;
          const s = rows.find(x => x.key === stage)?.label ?? stage;
          return { count: n, href: n > 0 ? bucketHref(cellLink(data, tier, stage), FALLBACK.composition(tier, stage, portfolio), BASE) : null, name: applicationsName(n, s, t) };
        }}
      />
      <figcaption id="tier-stage-caption" className="text-xs leading-4 text-navy-3">
        {`${compositionSentence(data)} A darker cell holds more applications; stages with none are left out.`}
      </figcaption>
    </figure>
  );
}

// ---------- flags ----------

function FlagsFigure({ data }: { data: ReportView }) {
  const types = data.flags.types;
  const flagHref = (t: (typeof types)[number]) => bucketHref(t.link, FALLBACK.flag(t.key), BASE);
  return (
    <ChartFigure
      title="Flagged deployments"
      caption={flagsSentence(data)}
      numbers={(
        <NumbersTable
          caption="Flagged deployments by flag type and window"
          columns={['Flag', ...data.windows.map(w => windowEnd(w, w.index))]}
          rows={types.map(t => ({
            key: t.key,
            cells: [t.label, ...data.windows.map(w => {
              const n = t.series.find(s => s.index === w.index)?.count ?? 0;
              return w.index === data.windows[data.windows.length - 1]?.index
                ? <CountLink key={w.index} count={n} href={n > 0 ? flagHref(t) : null} name={`${plural(n, 'deployment', 'deployments')} flagged ${t.label.toLowerCase()}, newest window. Opens them`} />
                : n;
            })],
          }))}
        />
      )}
      footer={<TextLink small className="self-start text-sm" href={bucketHref(data.flags.link, FALLBACK.flag(), BASE)}>Open every flagged deployment</TextLink>}
    >
      {types.length === 0 ? <Muted>No flag type is configured.</Muted> : (
        <LinkBars
          ariaLabel={flagsSentence(data)}
          color={chart.amber}
          hatched
          items={types.map(t => ({
            key: t.key,
            label: t.label,
            value: t.count,
            href: t.count > 0 ? flagHref(t) : null,
            name: `${t.label} ${t.count}: ${plural(t.count, 'flagged deployment', 'flagged deployments')} in the newest window. Opens them`,
          }))}
        />
      )}
    </ChartFigure>
  );
}

// ---------- reviews ----------

const REVIEW_SERIES: BarSeries[] = [
  { key: 'opened', label: 'Opened', color: chart.blue, kind: 'bar' },
  { key: 'done', label: 'Done', color: chart.teal, kind: 'bar' },
  { key: 'overdue', label: 'Overdue at the window’s end', color: chart.amber, kind: 'hatch' },
];

function ReviewsFigure({ data, narrow, portfolio }: { data: ReportView; narrow: boolean; portfolio?: string }) {
  const ws = data.reviews.windows;
  const win = (i: number) => data.windows.find(w => w.index === i);
  return (
    <ChartFigure
      title="Reviews"
      caption={reviewsSentence(ws)}
      legend={<Legend label="Reviews key" items={REVIEW_SERIES.map(s => ({ key: s.key, label: s.label, color: s.color, mark: s.kind === 'hatch' ? 'hatch' : 'bar' }))} />}
      numbers={(
        <NumbersTable
          caption="Reviews, by window"
          columns={['Window', 'Opened', 'Done', 'Overdue at its end']}
          rows={ws.map(w => ({ key: String(w.index), cells: [windowRange(win(w.index), w.index), w.opened, w.done, w.overdue === null ? 'No snapshot' : w.overdue] }))}
        />
      )}
      footer={<TextLink small className="self-start text-sm" href={bucketHref(data.reviews.link, FALLBACK.reviews(portfolio), BASE)}>Open the overdue reviews</TextLink>}
    >
      <GroupedBars
        compact={narrow}
        ariaLabel={reviewsSentence(ws)}
        series={REVIEW_SERIES}
        slots={ws.map(w => ({
          key: String(w.index),
          label: windowEnd(win(w.index), w.index),
          values: [w.opened, w.done, w.overdue],
          tip: `${windowRange(win(w.index), w.index)}: ${w.opened} opened, ${w.done} done, ${w.overdue === null ? 'no snapshot of overdue' : `${w.overdue} overdue`}`,
        }))}
      />
    </ChartFigure>
  );
}
