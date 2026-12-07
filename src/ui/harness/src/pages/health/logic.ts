// The health board's logic with no React in it (wave 8, W8-05), tested in logic.test.ts: the status words, icons and
// colors, the cell's text and accessible name, the threshold line, the verdict sentence, the five lines of "Fix these
// first", the order of the cards at 390 px, and the map from a fix to its tool and the sheet or page that takes it.
import type { FixRequest, Health, HealthAsked, HealthCell, HealthCellStatus, HealthCounts, HealthFixAction, HealthFixKey, HealthItem, HealthRow, HealthSignal, HealthStatus, HealthThresholds } from '../../data/contracts';
import { fmtDayMonth } from '../../data/format';
import { parseAppPath, type AppRoute } from '../../app/routes';
import { health as colors } from '../../theme';

// ---------- status ----------

// Every status has a word and an icon of its own shape, so the status is never color alone (W8-05-13). The icon names
// are lucide-react's; the page maps them to the components.
export const STATUS_META: Record<HealthCellStatus, { word: string; icon: 'CircleCheck' | 'TriangleAlert' | 'OctagonAlert' | 'CircleDashed' | 'Minus'; fg: string; bg: string }> = {
  green: { word: 'Green', icon: 'CircleCheck', ...colors.green },
  yellow: { word: 'Yellow', icon: 'TriangleAlert', ...colors.yellow },
  red: { word: 'Red', icon: 'OctagonAlert', ...colors.red },
  grey: { word: 'No threshold', icon: 'CircleDashed', ...colors.grey },
  'estate-only': { word: 'Estate only', icon: 'Minus', ...colors.grey },
};

export function statusWord(status: HealthCellStatus): string {
  return STATUS_META[status]?.word ?? 'No threshold';
}

// Worst first: red, yellow, green, then the cells with no colour.
const RANK: Record<HealthCellStatus, number> = { red: 0, yellow: 1, green: 2, grey: 3, 'estate-only': 4 };

export function statusRank(status: HealthCellStatus): number {
  return RANK[status] ?? 5;
}

// ---------- values ----------

const num = (n: number) => (Number.isInteger(n) ? String(n) : String(Math.round(n * 10) / 10));

// What a cell shows as its value: "88%" for a percent, the count for a count signal, '' when it holds no value (an
// estate only cell, or a percent with nothing to count).
export function valueText(cell: HealthCell, signal: HealthSignal | undefined): string {
  if (cell.status === 'estate-only') return '';
  if (signal?.unit === 'percent') return cell.value === null ? '' : `${num(cell.value)}%`;
  return String(cell.value ?? cell.count);
}

// A threshold as the line says it: 95% for a percent, 3 for a count.
function bound(n: number, signal: HealthSignal): string {
  return signal.unit === 'percent' ? `${num(n)}%` : num(n);
}

function sourceWords(source: HealthThresholds['greenSource'] | HealthThresholds['redSource']): string {
  if (source === 'health-thresholds') return 'from the health-thresholds setting';
  if (source === 'measure-targets') return 'the measure target, from the measure-targets setting';
  return '';
}

function withSource(text: string, source: HealthThresholds['greenSource']): string {
  const from = sourceWords(source);
  return from ? `${text}, ${from}.` : `${text}.`;
}

// The side panel's threshold line (W8-05-13): where green and red start and where each number comes from. "Red from 1,
// from the health-thresholds setting."
export function thresholdLine(signal: HealthSignal): string {
  const t = signal.thresholds;
  const up = signal.healthyDirection === 'up';
  const parts: string[] = [];
  if (t.green !== null) {
    const at = !up && t.green === 0 ? `Green at ${bound(0, signal)}` : `Green at ${bound(t.green, signal)} or ${up ? 'more' : 'fewer'}`;
    parts.push(withSource(at, t.greenSource));
  }
  else parts.push('No green threshold is configured.');
  if (t.red !== null) parts.push(withSource(`Red ${up ? 'below' : 'from'} ${bound(t.red, signal)}`, t.redSource));
  else parts.push('No red threshold is configured, so this signal is never red.');
  return parts.join(' ');
}

// The words of a change since the window before, as the server gives them, else built from its parts.
export function changeWords(cell: HealthCell): string | null {
  const c = cell.change;
  if (!c) return null;
  if (c.words) return c.words;
  if (c.direction === 'same') return 'no change since the window before';
  return `${c.direction} ${num(c.amount)} ${c.unit === 'points' ? (c.amount === 1 ? 'point' : 'points') : ''} since the window before`.replace(/\s+/g, ' ');
}

// A cell button's accessible name (W8-05-13): it starts with the visible text, the value and the status word (label
// in name, WCAG 2.5.3), then the signal and the row, then the direction where the snapshot holds it. "2, Red: Overdue
// reviews, Customer services".
export function cellName(cell: HealthCell, signal: HealthSignal | undefined, row: Pick<HealthRow, 'name'>): string {
  const value = valueText(cell, signal);
  const head = value ? `${value}, ${statusWord(cell.status)}` : statusWord(cell.status);
  const change = changeWords(cell);
  return `${head}: ${signal?.label ?? cell.signal}, ${row.name}${change ? `, ${change}` : ''}`;
}

// The age of an item in words: "29 days", "1 day", "5 hours"; '' when the store holds no start date for it.
export function ageText(item: Pick<HealthItem, 'ageDays' | 'ageUnit'>): string {
  if (item.ageDays === null || item.ageDays === undefined) return '';
  const n = item.ageDays;
  if (item.ageUnit === 'hours') return `${n} ${n === 1 ? 'hour' : 'hours'}`;
  return `${n} ${n === 1 ? 'day' : 'days'}`;
}

// ---------- the verdict ----------

function counts(c: HealthCounts): string {
  const parts = ([['green', c.green], ['yellow', c.yellow], ['red', c.red]] as const).filter(([, n]) => n > 0).map(([w, n]) => `${n} ${w}`);
  if (c.grey > 0) parts.push(`${c.grey} with no threshold`);
  return parts.join(', ');
}

// The verdict line: "Estate yellow. Portfolios: 1 green, 4 yellow, 1 red. Teams: 2 green, 2 yellow." The server's own
// sentence when it sends one; this builds the same words from the counts otherwise.
export function verdictSentence(verdict: Health['verdict']): string {
  if (verdict.sentence) return verdict.sentence;
  const estate = verdict.estate === 'grey' ? 'Estate: no threshold is configured.' : `Estate ${verdict.estate}.`;
  const portfolios = counts(verdict.portfolios);
  const teams = counts(verdict.teams);
  return [estate, portfolios && `Portfolios: ${portfolios}.`, teams && `Teams: ${teams}.`].filter(Boolean).join(' ');
}

// ---------- Fix these first ----------

// The five items that most need a person, as the server ranks them (W8-05-9: red first, then how long it has been
// wrong, then the tier, then the ID), at most five, each with the words its line shows.
export function reddestLines(data: Pick<Health, 'reddest'>): Array<Health['reddest'][number] & { age: string; where: string }> {
  return data.reddest.slice(0, 5).map(item => ({
    ...item,
    age: ageText(item),
    where: `${item.rowName}, ${item.signalLabel.toLowerCase()}`,
  }));
}

// ---------- the grid and the cards ----------

// The rows of the grid, split: the estate and the portfolios (the No portfolio row among them) first, then the teams
// under their own row header.
export function gridSections(rows: HealthRow[]): { main: HealthRow[]; teams: HealthRow[] } {
  return { main: rows.filter(r => r.kind !== 'team'), teams: rows.filter(r => r.kind === 'team') };
}

// The cards at 390 px (W8-05-13): the estate first, then the portfolios in the tree's order, then the teams.
export function cardOrder(rows: HealthRow[]): HealthRow[] {
  const group = (r: HealthRow) => (r.kind === 'estate' ? 0 : r.kind === 'team' ? 2 : 1);
  return rows.map((r, i) => ({ r, i })).sort((a, b) => group(a.r) - group(b.r) || a.i - b.i).map(x => x.r);
}

// One card's signals: red then yellow shown, the rest behind a disclosure whose summary counts them ("7 signals green").
export function cardSignals(row: HealthRow): { shown: HealthCell[]; folded: HealthCell[]; summary: string } {
  const shown = row.cells.filter(c => c.status === 'red' || c.status === 'yellow').sort((a, b) => statusRank(a.status) - statusRank(b.status));
  const folded = row.cells.filter(c => c.status !== 'red' && c.status !== 'yellow').sort((a, b) => statusRank(a.status) - statusRank(b.status));
  const green = folded.filter(c => c.status === 'green').length;
  const grey = folded.filter(c => c.status === 'grey').length;
  const estate = folded.filter(c => c.status === 'estate-only').length;
  const parts = [green ? `${green} ${green === 1 ? 'signal' : 'signals'} green` : '', grey ? `${grey} with no threshold` : '', estate ? `${estate} estate only` : ''].filter(Boolean);
  return { shown, folded, summary: parts.join(', ') };
}

export function cellOf(row: HealthRow, key: string): HealthCell | undefined {
  return row.cells.find(c => c.signal === key);
}

// ---------- the fixes ----------

// Each fix of W8-05-10: the write tool the engine checks, and where the panel opens it: an existing sheet (its module
// and export, under src/pages/), or the page where the action sits. complete_review opens on the review's page, where
// the sheet reads the accepted outcome it needs; a claim's buttons sit on the Gap check page, which exports no sheet.
export const FIX_MAP: Record<HealthFixKey, { tool: string; sheet?: { module: string; name: string }; page?: string }> = {
  'assign-holder': { tool: 'propose_owner_change', sheet: { module: 'owners-reviews/OwnerSheets.tsx', name: 'ProposeOwnerChangeSheet' } },
  'name-deputy': { tool: 'propose_owner_change', sheet: { module: 'owners-reviews/OwnerSheets.tsx', name: 'ProposeOwnerChangeSheet' } },
  'name-successor': { tool: 'propose_owner_change', sheet: { module: 'owners-reviews/OwnerSheets.tsx', name: 'ProposeOwnerChangeSheet' } },
  'confirm-leave': { tool: 'record_owner_leave', sheet: { module: 'owners-reviews/OwnerSheets.tsx', name: 'RecordLeaveSheet' } },
  'propose-outcome': { tool: 'save_decision_proposal', sheet: { module: 'owners-reviews/ReviewSheets.tsx', name: 'ProposeOutcomeSheet' } },
  'complete-review': { tool: 'complete_review', page: 'review' },
  'ask-again': { tool: 'renew_approval_request', sheet: { module: 'demo-admin/AskAgain.tsx', name: 'AskAgainSheet' } },
  'link-document': { tool: 'record_document_link', sheet: { module: 'guide-log-docs/DocumentSheets.tsx', name: 'LinkDocumentSheet' } },
  'confirm-document': { tool: 'confirm_document_checked', sheet: { module: 'guide-log-docs/DocumentSheets.tsx', name: 'ConfirmDocumentSheet' } },
  claim: { tool: 'claim_resource', page: 'gap-check' },
  dismiss: { tool: 'dismiss_claim', page: 'gap-check' },
  'run-gap-check': { tool: 'run_gap_check', sheet: { module: 'deployments-places/sheets.tsx', name: 'RunGapCheckSheet' } },
  'correct-deployment': { tool: 'record_deployment_correction', sheet: { module: 'deployments-places/sheets.tsx', name: 'CorrectionSheet' } },
  'propose-exception': { tool: 'save_decision_proposal', sheet: { module: 'Records.tsx', name: 'ProposeExceptionSheet' } },
  'record-signal-decision': { tool: 'save_decision_proposal', page: 'measures' },
  // Wave 9: the second fix of an expiring approval (W9-03-11), and the ask beside every item's own fix (W9-04-8).
  'hand-off': { tool: 'reassign_approval_request', sheet: { module: 'work-approvals/ReassignSheet.tsx', name: 'ReassignSheet' } },
  'ask-for-fix': { tool: 'ask_for_fix', sheet: { module: 'health/FixRequestSheets.tsx', name: 'AskFixSheet' } },
};

// The actions of an item the person may take now: the Tool Policy gives them the tool (whoami's tools, the menu's
// rule). The others are named by who can take them instead (W8-05-10, critique fix 9).
// Wave 9: a hand-off is the person's only where the item also says the engine would take it from them (reassignable,
// W9-03-11); otherwise it is named by who can, like any fix the person's roles do not give them.
export function splitActions(item: HealthItem, can: (tool: string) => boolean): { mine: HealthFixAction[]; others: HealthFixAction[] } {
  const actions = item.fix?.actions ?? [];
  const mayTake = (a: HealthFixAction) => can(a.tool) && (a.key !== 'hand-off' || a.args.reassignable === true);
  return { mine: actions.filter(mayTake), others: actions.filter(a => !mayTake(a)) };
}

// The sentence for a fix the person cannot take: the server's whoCan, the same for each action, said once.
export function whoCanText(others: HealthFixAction[]): string {
  return [...new Set(others.map(a => a.whoCan).filter(Boolean))].join(' ');
}

// Whether the panel says who can take the fixes the person cannot: when none of the item's own fixes is theirs (an ask
// for a fix is not a fix), and always for a hand-off they may not make (W9-03-11: "names who can when the caller
// cannot").
export function showWhoCan(mine: HealthFixAction[], others: HealthFixAction[]): boolean {
  if (!others.length) return false;
  return !mine.some(a => a.key !== 'ask-for-fix') || others.some(a => a.key === 'hand-off');
}

// ---------- asks for a fix (wave 9, W9-04-8) ----------

// The line an item shows for its ask, in its three states: "Asked of Rachel Foster by Jason Brooks on 6 Dec", "Rachel
// Foster declined: <note>", "Rachel Foster marked it done on 7 Dec; the board still lists it." The cell's status does not
// change. Null when nobody was asked.
export function askedLine(asked: HealthAsked | null | undefined, day: (iso: string) => string = fmtDayMonth): string | null {
  if (!asked) return null;
  const person = asked.askedPerson?.displayLabel || 'The person asked';
  if (asked.state === 'declined') return `${person} declined${asked.closeNote ? `: ${asked.closeNote}` : '.'}`;
  if (asked.state === 'done') return `${person} marked it done${asked.closedOn ? ` on ${day(asked.closedOn)}` : ''}; the board still lists it.`;
  const by = asked.askedBy?.displayLabel ? ` by ${asked.askedBy.displayLabel}` : '';
  const on = asked.askedOn ? ` on ${day(asked.askedOn)}` : '';
  return `Asked of ${person}${by}${on}`;
}

// A fix request's state in words, for its record page and My work: "Open", "Done", "Declined", "Withdrawn", "Closed: the
// board no longer lists it", "Closed: the request was handed to someone else".
export function fixStateText(r: Pick<FixRequest, 'state' | 'closeReason'>): string {
  if (r.state === 'open') return 'Open';
  switch (r.closeReason) {
    case 'done': return 'Done';
    case 'declined': return 'Declined';
    case 'withdrawn': return 'Withdrawn';
    case 'cleared': return 'Closed: the board no longer lists it';
    case 'handed-off': return 'Closed: the request was handed to someone else';
    default: return 'Closed';
  }
}

// The sentence My work and the record page show when the board no longer lists the item an open ask is about.
export const NOT_ON_BOARD_TEXT = 'The board no longer lists it. It closes at the next daily check, or close it now.';

// ---------- the team view (wave 9, W9-05-5) ----------

// The words under a team row's name: "holds no application" for the team the board is narrowed to when it holds none
// (its row is grey); null otherwise, and the row says how many applications it holds.
export function teamRowCaption(row: Pick<HealthRow, 'kind' | 'applications'>, team: Health['team']): string | null {
  if (row.kind !== 'team' || !team || row.applications > 0) return null;
  return team.holdsApplications ? null : 'holds no application';
}

// The pending line in place of a fix (critique fix 13): "DEC-0142, waiting for approval".
export function pendingText(item: HealthItem): string | null {
  if (!item.pending) return null;
  return item.pending.words || `${item.pending.decisionNumber ?? 'A decision'}, waiting for approval`;
}

// The status word of a row, for its chip and its card heading.
export function rowStatusWord(status: HealthStatus): string {
  return statusWord(status);
}

// The route of a link the server gives (a web app path such as /app/owners?view=gaps), or null when the routes do not
// know it: the page then shows no link rather than one to a page not found.
export function linkRoute(link: string | null | undefined, base = '/app/'): AppRoute | null {
  if (!link || !link.startsWith('/')) return null;
  const [path, search = ''] = link.split('?');
  const route = parseAppPath(path, search ? `?${search}` : '', base);
  return route.page === 'not-found' ? null : route;
}

// ---------- items a fix took off the list (wave 8 review, round 2) ----------

// What an item reads once the board no longer lists it, while the panel that showed it is open: the re-read after a
// write found it gone (a confirmed leave whose successor is now proposed leaves the Owners leaving count).
export const GONE_TEXT = 'No longer on this list: the board read the store again after the change.';

// The items a panel page has shown since it opened: those listed now, in the read's order, then those listed before and
// not now, so their fix (and the sheet open in it) stays mounted until the panel closes.
export function keepGone<T extends { id: string }>(shown: readonly T[], now: readonly T[]): T[] {
  const ids = new Set(now.map(i => i.id));
  return [...now, ...shown.filter(i => !ids.has(i.id))];
}
