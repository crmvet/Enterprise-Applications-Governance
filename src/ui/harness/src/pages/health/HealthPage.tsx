// The health board (wave 8, W8-05; D-51): is everything green, and where is yellow or red to fix? One read, get_health,
// draws the estate, every portfolio and every support team against the nine signals, each cell judged against the
// thresholds the configuration holds (grey when none is configured). The verdict and "Fix these first" come first in the
// reading order; the grid follows. Every cell opens the side panel with its items, each with its fix: the existing
// sheet that takes it, shown only when the person's roles give them its tool, else who can act.
//   /app/health                   the whole estate
//   ?portfolio=<id>               one portfolio, the portfolios below it and the teams that hold an application in it
//   ?team=<objectId>              wave 9 (W9-05-5): the estate and one team's row, a team lead's landing; a team that
//                                 holds no application shows its row grey, "holds no application"
// Wave 9 also adds, on each item: the second fix of an expiring approval, "Hand to someone else" (W9-03-11); "Ask
// someone to fix" beside the item's own fix for a person who may ask (W9-04-8), and the ask's line in its three states,
// with "Withdraw" for the asker.
// At 1280 px the grid is a table; below 1024 px each row is a card with its yellow and red signals first. Light theme,
// navy text, no animation, nothing reachable only by hover.
import { ChevronDown, ChevronUp, CircleCheck, CircleDashed, Minus, OctagonAlert, TriangleAlert } from 'lucide-react';
import { useEffect, useId, useRef, useState, useSyncExternalStore, type ReactNode } from 'react';
import { PageFailure } from '../admin/parts';
import { FilterSelect } from '../ai-audit/parts';
import { hrefTo, recordHref } from '../../app/links';
import { navigate } from '../../app/navigation';
import type { RouteOf } from '../../app/routes';
import { DataStamp, EnvelopeNotes, Muted, PageHeader, Panel, TextLink } from '../../components/blocks';
import { Button } from '../../components/ui/button';
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '../../components/ui/sheet';
import type { Health, HealthCell, HealthCellStatus, HealthItem, HealthRow, HealthSignal } from '../../data/contracts';
import { fmtDate, plural } from '../../data/format';
import { useRead } from '../../data/reads';
import { useSession } from '../../data/session';
import { dataOf } from '../../data/toolClient';
import { cn } from '../../lib/utils';
import { FixActions } from './fixes';
import { AnswerFixSheet, AskFixSheet } from './FixRequestSheets';
import { Sticky } from '../work-approvals/parts';
import type { HealthAsked, HealthFixAction } from '../../data/contracts';
import {
  GONE_TEXT,
  keepGone,
  ageText,
  cardOrder,
  cardSignals,
  cellName,
  cellOf,
  changeWords,
  gridSections,
  linkRoute,
  askedLine,
  pendingText,
  reddestLines,
  showWhoCan,
  splitActions,
  teamRowCaption,
  STATUS_META,
  statusWord,
  thresholdLine,
  valueText,
  verdictSentence,
  whoCanText,
} from './logic';

const ALL = 'all';
const PAGE_SIZE = 20;
const MEDIUM = '(max-width: 1023px)';

// True below 1024 px, where the grid becomes one card per row.
function useMedium(): boolean {
  return useSyncExternalStore(
    cb => { const m = window.matchMedia(MEDIUM); m.addEventListener('change', cb); return () => m.removeEventListener('change', cb); },
    () => window.matchMedia(MEDIUM).matches,
    () => false,
  );
}

const ICONS = { CircleCheck, TriangleAlert, OctagonAlert, CircleDashed, Minus };

// A status as an icon of its own shape and its word, in the status's color on its soft background.
export function StatusChip({ status, className }: { status: HealthCellStatus; className?: string }) {
  const meta = STATUS_META[status];
  const Icon = ICONS[meta.icon];
  return (
    <span className={cn('inline-flex shrink-0 items-center gap-1 rounded-md px-1.5 py-0.5 text-xs font-semibold', className)} style={{ color: meta.fg, background: meta.bg }}>
      <Icon className="size-3.5" aria-hidden />
      {meta.word}
    </span>
  );
}

function linkHref(link: string | null | undefined): string | null {
  const route = linkRoute(link);
  return route ? hrefTo(route) : null;
}

export function HealthPage({ route }: { route: RouteOf<'health'> }) {
  const portfolio = route.portfolioId;
  const team = portfolio ? undefined : route.teamId;
  const state = useRead('get_health', portfolio ? { portfolio } : team ? { team } : {});
  const portfolios = useRead('list_portfolios', { top: 100 });
  const envelope = state.status === 'done' ? state.envelope : undefined;
  const data = dataOf(state);
  const go = (next: string | undefined) => navigate(hrefTo({ page: 'health', portfolioId: next }), true);
  const options = (dataOf(portfolios)?.items ?? []).filter(p => p.isActive).map(p => ({ value: p.portfolioId.toLowerCase(), label: p.path.length > 1 ? p.path.map(x => x.name).join(' / ') : p.name }));

  const header = (
    <PageHeader
      eyebrow="Home"
      title="Health"
      subtitle="Each portfolio and support team against nine signals, judged against the thresholds the configuration holds. Every cell opens what needs fixing."
      meta={(
        <span className="flex flex-col gap-0.5">
          {data && <span>{`As of ${fmtDate(data.asOf)}, ${data.dayBasis === 'caller' ? 'your calendar day' : 'a UTC day'}. Flags count the last ${data.windowDays} days.${data.portfolio ? ` Portfolio: ${data.portfolio.name}.` : ''}${data.team ? ` Team: ${data.team.name}.` : ''}`}</span>}
          {team && (
            <span>
              {'The estate and one team. '}
              <TextLink small href={hrefTo({ page: 'health' })}>Show every portfolio and team</TextLink>
            </span>
          )}
          <span><DataStamp envelope={envelope} /></span>
        </span>
      )}
      actions={(
        <FilterSelect
          label="Portfolio"
          value={portfolio ?? ALL}
          onChange={v => go(v === ALL ? undefined : v)}
          allLabel="Every portfolio"
          options={portfolio && !options.some(o => o.value === portfolio) ? [{ value: portfolio, label: data?.portfolio?.name ?? 'This portfolio' }, ...options] : options}
        />
      )}
    />
  );
  if (envelope && !envelope.ok) return <>{header}<PageFailure failure={envelope} /></>;
  if (!data) return <>{header}<Panel title="The health board" state={state} skeletonRows={8}>{() => null}</Panel></>;
  return (
    <>
      {header}
      <HealthView
        data={data}
        portfolio={portfolio}
        team={team}
        notes={envelope && envelope.ok && (envelope.couldNotRead.length > 0 || envelope.warnings.length > 0)
          ? <EnvelopeNotes couldNotRead={envelope.couldNotRead} warnings={envelope.warnings} />
          : null}
      />
    </>
  );
}

// The board, drawn from one answer. Exported for a design preview.
export function HealthView({ data, portfolio, team, notes }: { data: Health; portfolio?: string; team?: string; notes?: ReactNode }) {
  const medium = useMedium();
  const [open, setOpen] = useState<{ rowId: string; signal: string } | null>(null);
  const opener = useRef<HTMLElement | null>(null);
  const sentence = verdictSentence(data.verdict);
  // After a fix the page reads get_health again in place; a verdict that changed is announced once.
  const [announce, setAnnounce] = useState('');
  const seen = useRef(sentence);
  useEffect(() => {
    if (seen.current !== sentence) {
      seen.current = sentence;
      setAnnounce(sentence);
    }
  }, [sentence]);

  const openCell = (row: HealthRow, cell: HealthCell, el: HTMLElement) => {
    opener.current = el;
    setOpen({ rowId: row.id, signal: cell.signal });
  };
  const signals = new Map(data.signals.map(s => [s.key, s]));
  const row = open ? data.rows.find(r => r.id === open.rowId) ?? null : null;
  const cell = row && open ? cellOf(row, open.signal) ?? null : null;
  const signal = open ? signals.get(open.signal as HealthSignal['key']) ?? null : null;

  return (
    <>
      <div role="status" className="sr-only">{announce}</div>
      <p className="m-0 mb-4 flex flex-wrap items-center gap-x-3 gap-y-1.5 text-[20px] leading-7 font-semibold text-navy">
        <StatusChip status={data.verdict.estate} className="text-sm" />
        <span>{sentence}</span>
      </p>
      {(data.scopeNotes.length > 0 || notes) && (
        <div className="mb-4 flex flex-col gap-1">
          {data.scopeNotes.map(n => <Muted key={n}>{n}</Muted>)}
          {notes}
        </div>
      )}
      <FixFirst data={data} />
      {medium
        ? <HealthCards data={data} signals={signals} onOpen={openCell} />
        : <HealthGrid data={data} signals={signals} onOpen={openCell} />}
      <SidePanel
        data={data}
        portfolio={portfolio}
        team={team}
        row={row}
        cell={cell}
        signal={signal}
        onClose={() => setOpen(null)}
        opener={opener}
      />
    </>
  );
}

// ---------- Fix these first ----------

function FixFirst({ data }: { data: Health }) {
  const lines = reddestLines(data);
  return (
    <section aria-labelledby="fix-first-title" className="mb-5 flex flex-col gap-2">
      <h2 id="fix-first-title" className="m-0 text-base font-semibold text-navy">Fix these first</h2>
      {lines.length === 0
        ? <Muted>Nothing is yellow or red: there is nothing to fix first.</Muted>
        : (
          <ol className="m-0 flex list-none flex-col gap-2 p-0">
            {lines.map(item => (
              <li key={`${item.row}|${item.signal}|${item.id}`} className="flex flex-col gap-1.5 rounded-lg border border-line bg-card px-4 py-3 shadow-xs">
                <span className="flex flex-wrap items-center gap-x-2 gap-y-1">
                  <StatusChip status={item.status} />
                  <ItemLabel item={item} onLeave={() => {}} />
                </span>
                <span className="text-xs text-navy-3">{[item.age ? `Age: ${item.age}` : '', item.where].filter(Boolean).join('. ')}</span>
                <ItemFix item={item} onLeave={() => {}} />
              </li>
            ))}
          </ol>
        )}
    </section>
  );
}

// An item's label, as a link to its record when it has one.
function ItemLabel({ item, onLeave }: { item: HealthItem; onLeave: () => void }) {
  const href = recordHref(item.recordUrl);
  return href
    ? <TextLink small href={href} onClick={onLeave} className="font-semibold [overflow-wrap:anywhere]">{item.label}</TextLink>
    : <span className="text-sm font-semibold text-navy [overflow-wrap:anywhere]">{item.label}</span>;
}

// The fix of an item: the pending decision in place of the fix (a proposed fix is not a fix yet), the actions the
// person's roles allow, and who can take the others.
// The fix actions stay mounted, hidden, once the item turns pending: the re-read after a proposal marks the item pending
// while the sheet's own follow-up ("Send it for approval now?") is still open, and unmounting the actions would close
// that follow-up, leaving the decision proposed and nobody asked (wave 8 review, round 1, found by S-25.3).
// Wave 9: "Ask someone to fix" (W9-04-8) and the ask's "Withdraw" stay mounted, hidden, once the re-read takes them away
// (an open ask removes the action; a withdrawn ask removes the line), so their sheet keeps the engine's answer.
function ItemFix({ item, onLeave }: { item: HealthItem; onLeave: () => void }) {
  const session = useSession();
  const pending = pendingText(item);
  const href = item.pending ? hrefTo({ page: 'decision', id: item.pending.decisionId.toLowerCase() }) : null;
  const { mine, others } = item.fix && item.fix.actions.length > 0
    ? splitActions(item, tool => session.can(tool as Parameters<typeof session.can>[0]))
    : { mine: [], others: [] };
  const own = mine.filter(a => a.key !== 'ask-for-fix');
  const ask = mine.find(a => a.key === 'ask-for-fix') ?? null;
  const lastAsk = useLast(ask);
  const asked = item.asked ?? null;
  const withdrawable = !!asked && asked.state === 'open' && asked.mayWithdraw && session.isPerson && session.can('answer_fix_request');
  const lastAsked = useLast(withdrawable ? asked : null);
  return (
    <span className="flex flex-col gap-1">
      {pending && (
        <span className="flex flex-wrap items-center gap-2 text-sm text-navy-2">
          <TriangleAlert className="size-4 shrink-0" style={{ color: STATUS_META.yellow.fg }} aria-hidden />
          {href ? <TextLink small href={href} onClick={onLeave}>{pending}</TextLink> : <span>{pending}</span>}
        </span>
      )}
      <AskedLine asked={asked} />
      {!pending && mine.length === 0 && others.length === 0 && <Muted>No fix action in the product for this item.</Muted>}
      {own.length > 0 && <span hidden={!!pending}><FixActions actions={own} item={item} onLeave={onLeave} /></span>}
      {/* The ask is not a fix: it stays offered while a proposed fix waits for approval. */}
      {(lastAsk || lastAsked) && (
        <span className="flex flex-wrap items-center gap-2">
          {lastAsk && <Sticky show={!!ask}><AskFixButton action={lastAsk} item={item} /></Sticky>}
          {lastAsked && <Sticky show={withdrawable}><WithdrawButton asked={lastAsked} item={item} /></Sticky>}
        </span>
      )}
      {!pending && showWhoCan(mine, others) && <Muted>{whoCanText(others)}</Muted>}
    </span>
  );
}

// The last value that was not null, so a sheet opened from an action survives the action leaving the item.
function useLast<T>(value: T | null): T | null {
  const [last, setLast] = useState<T | null>(value);
  if (value !== null && value !== last) setLast(value);
  return value ?? last;
}

// The ask's line: who was asked, by whom and when; or their answer. The cell's status never changes for it.
function AskedLine({ asked }: { asked: HealthAsked | null }) {
  const line = askedLine(asked);
  if (!line || !asked) return null;
  return <span className={cn('text-xs', asked.state === 'open' ? 'text-navy' : 'font-medium text-navy')}>{line}</span>;
}

function AskFixButton({ action, item }: { action: HealthFixAction; item: HealthItem }) {
  const a = action.args;
  if (!a.signal || !a.itemEntity || !a.itemId) return null;
  return (
    <AskFixSheet
      item={{ signal: a.signal, itemEntity: a.itemEntity, itemId: a.itemId, itemLabel: a.itemLabel ?? item.label }}
      trigger={<Button size="sm" variant="outline" aria-label={`${action.label}: ${item.label}`}>{action.label}</Button>}
    />
  );
}

function WithdrawButton({ asked, item }: { asked: HealthAsked; item: HealthItem }) {
  return (
    <AnswerFixSheet
      action="withdraw"
      fixRequest={{ fixRequestId: asked.fixRequestId, recordNumber: asked.recordNumber, subject: item.label, askedBy: asked.askedBy?.displayLabel ?? null, askedPerson: asked.askedPerson?.displayLabel ?? null }}
      trigger={<Button size="sm" variant="ghost" aria-label={`Withdraw: ${asked.recordNumber ?? 'the ask'}, ${item.label}`}>Withdraw</Button>}
    />
  );
}

// ---------- the cells ----------

function CellButton({ row, cell, signal, onOpen, layout }: { row: HealthRow; cell: HealthCell; signal: HealthSignal | undefined; onOpen: (row: HealthRow, cell: HealthCell, el: HTMLElement) => void; layout: 'grid' | 'list' }) {
  const meta = STATUS_META[cell.status];
  const Icon = ICONS[meta.icon];
  const reason = useId();
  const value = valueText(cell, signal);
  const change = changeWords(cell);
  const Chevron = cell.change?.direction === 'up' ? ChevronUp : cell.change?.direction === 'down' ? ChevronDown : null;
  return (
    <button
      type="button"
      aria-label={cellName(cell, signal, row)}
      aria-describedby={reason}
      aria-haspopup="dialog"
      onClick={e => onOpen(row, cell, e.currentTarget)}
      className={cn(
        'flex min-h-6 min-w-6 cursor-pointer rounded-md border border-transparent text-navy focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring hover:border-line-strong',
        layout === 'grid' ? 'w-full flex-col items-center gap-0.5 px-1 py-1.5' : 'w-full items-center gap-2 px-2.5 py-2 text-left',
      )}
      style={{ background: meta.bg }}
    >
      {layout === 'grid'
        ? (
          <>
            <span className="flex items-center gap-1">
              <Icon className="size-4 shrink-0" style={{ color: meta.fg }} aria-hidden />
              {value && <span className="text-sm font-semibold">{value}</span>}
              {Chevron && <Chevron className="size-3.5 text-navy-2" aria-hidden />}
            </span>
            {' '}
            <span className="text-xs font-semibold" style={{ color: meta.fg }}>{meta.word}</span>
          </>
        )
        : (
          <>
            <Icon className="size-4 shrink-0" style={{ color: meta.fg }} aria-hidden />
            {value && <span className="text-sm font-semibold">{value}</span>}
            {value && ' '}
            <span className="text-xs font-semibold" style={{ color: meta.fg }}>{meta.word}</span>
            {' '}
            <span className="min-w-0 flex-1 text-sm text-navy-2">{signal?.label ?? cell.signal}</span>
            {Chevron && <Chevron className="size-3.5 shrink-0 text-navy-2" aria-hidden />}
          </>
        )}
      <span id={reason} className="sr-only">{cell.statusReason}{change ? ` ${change[0].toUpperCase()}${change.slice(1)}.` : ''}</span>
    </button>
  );
}

// ---------- the grid, at 1280 px ----------

function HealthGrid({ data, signals, onOpen }: { data: Health; signals: Map<string, HealthSignal>; onOpen: (row: HealthRow, cell: HealthCell, el: HTMLElement) => void }) {
  const { main, teams } = gridSections(data.rows);
  const rowLine = (row: HealthRow) => (
    <tr key={row.id} className="border-t border-line">
      <th scope="row" className="sticky left-0 z-[1] w-[220px] bg-card px-3 py-1.5 text-left align-middle text-sm font-semibold text-navy">
        <span className="flex flex-col" style={{ paddingLeft: `${row.depth * 16}px` }}>
          <span className="[overflow-wrap:anywhere]">{row.name}</span>
          <span className="text-xs font-normal text-navy-3">{teamRowCaption(row, data.team) ?? plural(row.applications, 'application', 'applications')}</span>
        </span>
      </th>
      {data.signals.map(s => {
        const cell = cellOf(row, s.key);
        return (
          <td key={s.key} className="w-[104px] px-1 py-1 align-middle">
            {cell ? <CellButton row={row} cell={cell} signal={signals.get(s.key)} onOpen={onOpen} layout="grid" /> : null}
          </td>
        );
      })}
    </tr>
  );
  return (
    <section aria-labelledby="board-title" className="flex flex-col gap-2">
      <h2 id="board-title" className="m-0 text-base font-semibold text-navy">The board</h2>
      <div className="overflow-x-auto rounded-lg border border-line bg-card shadow-sm">
        <table className="w-full table-fixed border-collapse">
          <caption className="sr-only">The estate, each portfolio and each support team against the nine signals. Each cell opens its items.</caption>
          <colgroup>
            <col className="w-[220px]" />
            {data.signals.map(s => <col key={s.key} className="w-[104px]" />)}
          </colgroup>
          <thead>
            <tr>
              <th scope="col" className="sticky left-0 z-[1] bg-card px-3 py-2 text-left text-xs font-semibold text-navy-2">Row</th>
              {data.signals.map(s => (
                <th key={s.key} scope="col" className="px-1 py-2 text-center align-bottom text-xs font-semibold text-navy-2">{s.label}</th>
              ))}
            </tr>
          </thead>
          <tbody>{main.map(rowLine)}</tbody>
          {teams.length > 0 && (
            <tbody>
              <tr className="border-t border-line-strong bg-[#fafafa]">
                <th scope="rowgroup" colSpan={data.signals.length + 1} className="px-3 py-1.5 text-left text-xs font-semibold tracking-[0.04em] text-navy-3 uppercase">Teams</th>
              </tr>
              {teams.map(rowLine)}
            </tbody>
          )}
        </table>
      </div>
    </section>
  );
}

// ---------- the cards, below 1024 px ----------

function HealthCards({ data, signals, onOpen }: { data: Health; signals: Map<string, HealthSignal>; onOpen: (row: HealthRow, cell: HealthCell, el: HTMLElement) => void }) {
  const rows = cardOrder(data.rows);
  const firstTeam = rows.findIndex(r => r.kind === 'team');
  return (
    <section aria-labelledby="board-title" className="flex flex-col gap-3">
      <h2 id="board-title" className="m-0 text-base font-semibold text-navy">The board</h2>
      {rows.map((row, i) => {
        const { shown, folded, summary } = cardSignals(row);
        return (
          <div key={row.id} className="contents">
            {i === firstTeam && <h3 className="m-0 mt-1 text-xs font-semibold tracking-[0.04em] text-navy-3 uppercase">Teams</h3>}
            <article aria-labelledby={`card-${i}`} className="flex flex-col gap-2 rounded-lg border border-line bg-card px-4 py-3 shadow-xs" style={{ marginLeft: `${row.depth * 16}px` }}>
              <header className="flex flex-wrap items-center justify-between gap-2">
                <h3 id={`card-${i}`} className="m-0 text-sm font-semibold text-navy [overflow-wrap:anywhere]">{row.name}</h3>
                <StatusChip status={row.status} />
              </header>
              {teamRowCaption(row, data.team) && <Muted>{teamRowCaption(row, data.team)}</Muted>}
              {shown.length > 0 && (
                <ul className="m-0 flex list-none flex-col gap-1.5 p-0">
                  {shown.map(c => <li key={c.signal}><CellButton row={row} cell={c} signal={signals.get(c.signal)} onOpen={onOpen} layout="list" /></li>)}
                </ul>
              )}
              {folded.length > 0 && <FoldedSignals row={row} folded={folded} summary={summary} signals={signals} onOpen={onOpen} />}
            </article>
          </div>
        );
      })}
    </section>
  );
}

// The green cells of a card behind a disclosure. The cells are drawn only while it is open, so a closed disclosure leaves
// no button in the page (a closed <details> keeps its content laid out under the next card, and a pointer check reads
// those boxes as overlapping targets).
function FoldedSignals({ row, folded, summary, signals, onOpen }: { row: HealthRow; folded: HealthCell[]; summary: string; signals: Map<string, HealthSignal>; onOpen: (row: HealthRow, cell: HealthCell, el: HTMLElement) => void }) {
  const [open, setOpen] = useState(false);
  return (
    <details className="group" open={open} onToggle={e => setOpen((e.currentTarget as HTMLDetailsElement).open)}>
      <summary className="flex min-h-6 cursor-pointer items-center text-sm font-medium text-primary">{summary}</summary>
      {open && (
        <ul className="m-0 mt-1.5 flex list-none flex-col gap-1.5 p-0">
          {folded.map(c => <li key={c.signal}><CellButton row={row} cell={c} signal={signals.get(c.signal)} onOpen={onOpen} layout="list" /></li>)}
        </ul>
      )}
    </details>
  );
}

// ---------- the side panel ----------

function SidePanel({ data, portfolio, team, row, cell, signal, onClose, opener }: {
  data: Health;
  portfolio?: string;
  team?: string;
  row: HealthRow | null;
  cell: HealthCell | null;
  signal: HealthSignal | null;
  onClose: () => void;
  opener: { current: HTMLElement | null };
}) {
  const open = !!row && !!cell && !!signal;
  const full = cell ? linkHref(cell.link) : null;
  const value = cell && signal ? valueText(cell, signal) : '';
  const change = cell ? changeWords(cell) : null;
  return (
    <Sheet open={open} onOpenChange={next => { if (!next) onClose(); }}>
      <SheetContent
        side="right"
        className="w-full gap-0 overflow-y-auto p-0 text-navy data-[state=closed]:animate-none! data-[state=open]:animate-none! sm:max-w-[480px]"
        onCloseAutoFocus={e => {
          // The panel has no trigger of its own: focus goes back to the cell that opened it.
          e.preventDefault();
          const el = opener.current;
          if (el && el.isConnected) el.focus();
        }}
      >
        {open && (
          <>
            <SheetHeader className="border-b border-line px-5 pt-5 pb-4 pr-12">
              <SheetTitle className="text-lg text-navy">{`${row.name}: ${signal.label.toLowerCase()}`}</SheetTitle>
              <SheetDescription className="text-sm text-navy-2">{cell.statusReason}</SheetDescription>
            </SheetHeader>
            <div className="flex flex-col gap-4 px-5 py-4">
              <div className="flex flex-col gap-1.5 rounded-md border border-line bg-background px-3 py-2.5">
                <span className="flex flex-wrap items-center gap-2">
                  <StatusChip status={cell.status} />
                  {value && <span className="text-base font-semibold">{value}</span>}
                  {cell.hidden > 0 && <Muted>{`${plural(cell.hidden, 'item is', 'items are')} hidden by your access and counted only.`}</Muted>}
                </span>
                <span className="text-sm text-navy-2">{cell.status === 'estate-only' ? 'This figure belongs to no application: the estate row holds it.' : thresholdLine(signal)}</span>
                {change && <span className="text-sm text-navy-2">{`${change[0].toUpperCase()}${change.slice(1)}.`}</span>}
              </div>
              <PanelItems key={`${row.id}|${cell.signal}`} portfolio={portfolio} team={team} rowId={row.id} cell={cell} statusWord={statusWord(cell.status)} onLeave={onClose} />
              {full && <TextLink small href={full} onClick={onClose} className="self-start">{`The full list: ${signal.label.toLowerCase()}`}</TextLink>}
              <Muted>{`Counted ${fmtDate(data.asOf)}.`}</Muted>
            </div>
          </>
        )}
      </SheetContent>
    </Sheet>
  );
}

// The items of one cell, 20 at a time: each page is its own read of get_health with the cell's row and signal, so a
// write that succeeds reads every shown page again in place.
function PanelItems({ portfolio, team, rowId, cell, statusWord: word, onLeave }: { portfolio?: string; team?: string; rowId: string; cell: HealthCell; statusWord: string; onLeave: () => void }) {
  const [tokens, setTokens] = useState<(string | undefined)[]>([undefined]);
  const [lastToken, setLastToken] = useState<string | null>(null);
  return (
    <section aria-label="What needs fixing" className="flex flex-col gap-2">
      <h3 className="m-0 text-sm font-semibold text-navy">What needs fixing</h3>
      {tokens.map((t, i) => (
        <PanelPage
          key={t ?? 'first'}
          portfolio={portfolio}
          team={team}
          rowId={rowId}
          cell={cell}
          word={word}
          skipToken={t}
          onLeave={onLeave}
          onNext={i === tokens.length - 1 ? setLastToken : undefined}
        />
      ))}
      {lastToken && (
        <Button size="sm" variant="outline" className="self-start" onClick={() => { setTokens(ts => [...ts, lastToken]); setLastToken(null); }}>
          Show more
        </Button>
      )}
    </section>
  );
}

function PanelPage({ portfolio, team, rowId, cell, word, skipToken, onLeave, onNext }: {
  portfolio?: string;
  team?: string;
  rowId: string;
  cell: HealthCell;
  word: string;
  skipToken: string | undefined;
  onLeave: () => void;
  onNext?: (token: string | null) => void;
}) {
  const state = useRead('get_health', { ...(portfolio ? { portfolio } : team ? { team } : {}), row: rowId, signal: cell.signal, top: PAGE_SIZE, ...(skipToken ? { skipToken } : {}) });
  const data = dataOf(state);
  const items = data?.items ?? null;
  const next = items?.skipToken ?? null;
  // The items this page showed since the panel opened, so an item a fix took off the list (a confirmed leave whose
  // successor is now proposed) stays, marked, with its fix mounted: the sheet's "Send it for approval now?" follow-up
  // lives in it (wave 8 review, round 2: S-25.4 lost the follow-up when the re-read dropped the item).
  const [shown, setShown] = useState<HealthItem[]>([]);
  useEffect(() => { if (items) setShown(prev => keepGone(prev, items.items)); }, [items]);
  useEffect(() => { onNext?.(next); }, [next, onNext]);
  if (state.status === 'loading' && shown.length === 0) return <div role="status" aria-label="Loading the items" className="text-sm text-navy-3">Reading the items</div>;
  if (state.status !== 'loading' && !state.envelope.ok) return <Muted>{`The items cannot be read: ${state.envelope.error.message}`}</Muted>;
  const now = items?.items ?? (state.status === 'loading' ? shown : []);
  const gone = shown.filter(g => !now.some(i => i.id === g.id));
  if (now.length === 0 && gone.length === 0) {
    return skipToken ? null : <Muted>{cell.status === 'green' ? `Nothing to fix: this cell is ${word.toLowerCase()}.` : 'Nothing to list for this cell.'}</Muted>;
  }
  return (
    <>
      {!skipToken && items?.note && <Muted>{items.note}</Muted>}
      {!skipToken && items && <Muted>{`${plural(items.totalCount, 'item', 'items')}.`}</Muted>}
      <ul className="m-0 flex list-none flex-col gap-2 p-0">
        {[...now, ...gone].map(item => {
          // One shape for an item listed now and one the re-read dropped, so its fix (and a sheet open in it) is the same
          // element in both and is never mounted again.
          const isGone = !now.some(i => i.id === item.id);
          return (
            <li key={item.id} className={cn('flex flex-col gap-1.5 rounded-md border border-line px-3 py-2.5', isGone ? 'border-dashed bg-background' : 'bg-card')}>
              {isGone ? <span className="text-sm text-navy-2">{item.label}</span> : <ItemLabel item={item} onLeave={onLeave} />}
              {isGone ? <Muted>{GONE_TEXT}</Muted> : (item.note || ageText(item)) ? <span className="text-xs text-navy-3">{[item.note, ageText(item) ? `Age: ${ageText(item)}` : ''].filter(Boolean).join('. ')}</span> : null}
              <span hidden={isGone}><ItemFix item={item} onLeave={onLeave} /></span>
            </li>
          );
        })}
      </ul>
    </>
  );
}
