// Reading child configuration rows as get_configuration returns them. The server answers a parent row (a value list,
// a decision type) without its children: each child is a row of its own entity, keyed "<parent>/<child>":
//   list-value          "change-result/succeeded"    (C07 under C06 value-list)
//   decision-outcome    "exception/accept"           (C19 under C18 decision-type)
// These helpers are pure, so the tests can feed them rows in the server's shape.
import type { ConfigurationRows } from './contracts';
import { humanizeKey } from './format';

export type ConfigRow = ConfigurationRows['rows'][number];

export interface KeyedChoice {
  key: string;
  label: string;
}

// ---------- labels and configured order ----------

// Configured labels and order for the rows of one entity (useLabels in ./labels.ts reads the rows).
export interface Labels {
  label(key: string | null | undefined): string;
  field<T = unknown>(key: string, name: string): T | undefined;
  rank(key: string | null | undefined): number;
  // The configured keys in configured order (active rows only). Empty when the read failed or is still loading.
  keys(): string[];
  // True when the configuration returned a row with this key.
  has(key: string | null | undefined): boolean;
}

// The labels and order of one entity's rows as get_configuration returns them. Configured order is a numeric rank field
// where the entity has one (rank for tiers and target stages, stageRank for lifecycle stages), else the order the rows
// came in. Tiers are rows: their number is configuration, with any key, ordered by rank alone (wave 5, D-06). A key the rows do
// not hold ranks last and reads in plain words.
export function labelsOf(list: readonly ConfigRow[]): Labels {
  const rows = new Map(list.map(r => [r.key, r]));
  const rankOf = (r: ConfigRow, i: number) => {
    const rank = typeof r.fields.rank === 'number' ? r.fields.rank : r.fields.stageRank;
    return typeof rank === 'number' ? rank : i;
  };
  const sorted = list.map((r, i) => ({ r, at: rankOf(r, i), i })).sort((a, b) => a.at - b.at || a.i - b.i).map(x => x.r);
  const order = sorted.map(r => r.key);
  const active = sorted.filter(r => r.isActive).map(r => r.key);
  return {
    label: key => (key ? rows.get(key)?.label ?? humanizeKey(key) : 'Not set'),
    field: <T,>(key: string, name: string) => rows.get(key)?.fields[name] as T | undefined,
    rank: key => {
      const i = key ? order.indexOf(key) : -1;
      return i < 0 ? Number.MAX_SAFE_INTEGER : i;
    },
    keys: () => active,
    has: key => !!key && rows.has(key),
  };
}

// Items keyed by a configured row (bars, facets, counts by tier or stage) in configured order, the items with no key
// last. Items of the same rank keep the order they came in.
export function inConfiguredOrder<T extends { key: string | null }>(items: readonly T[], labels: Pick<Labels, 'rank'>): T[] {
  return [...items].sort((a, b) => (a.key === null ? 1 : 0) - (b.key === null ? 1 : 0) || labels.rank(a.key) - labels.rank(b.key));
}

// The active child rows under one parent key, in configured order: a numeric sortOrder field where the rows carry one,
// else the order the server returned them in (key order).
export function childRows(rows: readonly ConfigRow[], parentKey: string): KeyedChoice[] {
  const prefix = `${parentKey}/`;
  return rows
    .map((r, i) => ({ r, i }))
    .filter(({ r }) => r.isActive && r.key.startsWith(prefix) && r.key.length > prefix.length)
    .map(({ r, i }) => ({ key: r.key.slice(prefix.length), label: r.label, at: typeof r.fields?.sortOrder === 'number' ? r.fields.sortOrder : Number.MAX_SAFE_INTEGER, i }))
    .sort((a, b) => a.at - b.at || a.i - b.i)
    .map(({ key, label }) => ({ key, label }));
}

// The outcomes a decision type allows: the decision-outcome rows under the type. A type row that still carries its own
// outcomes list (an older shape) is read when no child rows came back.
export function outcomesOf(outcomeRows: readonly ConfigRow[], typeRow: ConfigRow | undefined, typeKey: string): KeyedChoice[] {
  const fromRows = childRows(outcomeRows, typeKey);
  if (fromRows.length) return fromRows;
  const listed = typeRow?.fields?.outcomes;
  if (!Array.isArray(listed)) return [];
  return listed.flatMap(o => (o && typeof o === 'object' && typeof (o as { key?: unknown }).key === 'string'
    ? [{ key: (o as { key: string }).key, label: typeof (o as { label?: unknown }).label === 'string' ? (o as { label: string }).label : (o as { key: string }).key }]
    : []));
}
