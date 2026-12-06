// The chart math of the Reporting page (wave 8, W8-02-3): scales, ticks, stacks, line paths, the heat grid's color
// ramp and the dependency ring's layout. Pure functions only, no React and no DOM, so charts.test.ts checks every
// number a chart draws. No chart library: the shapes are simple enough to draw by hand, and the package rules keep the
// page bundle to reviewed packages.

// ---------- scales ----------

// A linear scale from a domain to a range. A domain of zero width maps everything to the range's start.
export function scaleLinear(d0: number, d1: number, r0: number, r1: number): (v: number) => number {
  const span = d1 - d0;
  return v => (span === 0 ? r0 : r0 + ((v - d0) / span) * (r1 - r0));
}

// The smallest "nice" number at or above max: 1, 2, 2.5 or 5 times a power of ten. At least 1, so an empty series
// still has an axis.
export function niceMax(max: number): number {
  if (!Number.isFinite(max) || max <= 1) return 1;
  const power = Math.pow(10, Math.floor(Math.log10(max)));
  for (const step of [1, 2, 2.5, 5, 10]) {
    const nice = step * power;
    if (nice >= max - 1e-9) return nice;
  }
  return 10 * power;
}

// The axis ticks from 0 to a nice max, about count steps, whole numbers only for counts.
export function ticks(max: number, count = 4): number[] {
  const top = niceMax(max);
  let step = top / count;
  if (top <= count) step = 1;
  else if (!Number.isInteger(step)) step = top / (top % 5 === 0 ? 5 : 2);
  const out: number[] = [];
  for (let v = 0; v <= top + 1e-9; v += step) out.push(Math.round(v * 100) / 100);
  return out;
}

// ---------- stacks ----------

export interface StackPart {
  key: string;
  value: number;
  start: number;
  end: number;
}

// One stacked bar: each part starts where the one before ended. Parts of 0 stay in the list with no width.
export function stack(parts: { key: string; value: number }[]): StackPart[] {
  let at = 0;
  return parts.map(p => {
    const v = Math.max(0, p.value);
    const part = { key: p.key, value: v, start: at, end: at + v };
    at += v;
    return part;
  });
}

// ---------- lines ----------

// An SVG path through the points, left to right. A point with no value breaks the line, so a window with no snapshot
// shows as a gap, never as a line drawn through a value nobody counted.
export function linePath(points: { x: number; y: number | null }[]): string {
  let d = '';
  let pen = false;
  for (const p of points) {
    if (p.y === null || !Number.isFinite(p.y)) {
      pen = false;
      continue;
    }
    d += `${pen ? 'L' : 'M'}${round(p.x)} ${round(p.y)}`;
    pen = true;
  }
  return d;
}

// The x labels to keep when they do not all fit: the first and the last always, then every k-th from the first, where
// k is the smallest step that keeps labelWidth between two labels. Indexes into the series.
export function thinLabels(count: number, width: number, labelWidth: number): number[] {
  if (count <= 0) return [];
  if (count === 1) return [0];
  const slot = width / count;
  const step = Math.max(1, Math.ceil(labelWidth / Math.max(1, slot)));
  const keep = new Set<number>([0, count - 1]);
  for (let i = 0; i < count; i += step) keep.add(i);
  // A label kept for its step that sits too close to the last one gives way to it.
  const sorted = [...keep].sort((a, b) => a - b);
  return sorted.filter((i, n) => i === count - 1 || n === 0 || (count - 1 - i) * slot >= labelWidth);
}

// ---------- groups of bars ----------

// The x and width of each bar in a group of bars per slot: slots across the width, each holding `bars` bars with a
// gap between slots. Never narrower than minBar.
export function groupedBars(slots: number, bars: number, width: number, opts: { slotGap?: number; barGap?: number; minBar?: number } = {}): { slotX: (i: number) => number; slotWidth: number; barX: (slot: number, bar: number) => number; barWidth: number } {
  const slotGap = opts.slotGap ?? 12;
  const barGap = opts.barGap ?? 2;
  const slotWidth = slots > 0 ? width / slots : width;
  const inner = Math.max(0, slotWidth - slotGap);
  const barWidth = Math.max(opts.minBar ?? 2, bars > 0 ? (inner - barGap * (bars - 1)) / bars : inner);
  const used = barWidth * bars + barGap * Math.max(0, bars - 1);
  const slotX = (i: number) => i * slotWidth;
  const barX = (slot: number, bar: number) => slotX(slot) + (slotWidth - used) / 2 + bar * (barWidth + barGap);
  return { slotX, slotWidth, barX, barWidth };
}

// ---------- color ----------

function channels(hex: string): [number, number, number] {
  const h = hex.replace('#', '');
  return [0, 2, 4].map(i => parseInt(h.slice(i, i + 2), 16)) as [number, number, number];
}

function toHex(c: number[]): string {
  return `#${c.map(v => Math.round(Math.max(0, Math.min(255, v))).toString(16).padStart(2, '0')).join('')}`;
}

// The color part way (t, 0 to 1) from one color to another.
export function mix(from: string, to: string, t: number): string {
  const a = channels(from);
  const b = channels(to);
  const k = Math.max(0, Math.min(1, t));
  return toHex(a.map((v, i) => v + (b[i] - v) * k));
}

// The relative luminance and contrast ratio of WCAG 2.2.
export function luminance(hex: string): number {
  const [r, g, b] = channels(hex).map(v => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

export function contrast(a: string, b: string): number {
  const x = luminance(a);
  const y = luminance(b);
  return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05);
}

// The heat grid's fill for a count: none for 0, then darker with the share of the largest count, never lighter than
// a quarter of the way so a 1 still shows. The ramp runs in two halves, light (light to lightEnd, navy text) and dark
// (darkStart to dark, white text), and skips the middle, where neither navy nor white text reaches 4.5 to 1.
export function heatFill(count: number, max: number, ramp: { light: string; lightEnd: string; darkStart: string; dark: string }): string | null {
  if (count <= 0 || max <= 0) return null;
  const s = 0.25 + 0.75 * Math.min(1, count / max);
  const half = 0.625;
  return s < half ? mix(ramp.light, ramp.lightEnd, (s - 0.25) / (half - 0.25)) : mix(ramp.darkStart, ramp.dark, (s - half) / (1 - half));
}

// The text color on a fill: navy or white, whichever reads better.
export function textOn(fill: string, navy: string, white = '#ffffff'): string {
  return contrast(navy, fill) >= contrast(white, fill) ? navy : white;
}

// n colors along a path of stops, evenly spaced, first stop to last: an ordered series (lifecycle stages) reads in order
// by its hue and lightness, and its legend keeps the same order.
export function ramp(n: number, stops: readonly string[]): string[] {
  if (n <= 0 || !stops.length) return [];
  if (n === 1 || stops.length === 1) return Array.from({ length: n }, () => stops[0]);
  return Array.from({ length: n }, (_, i) => {
    const t = (i / (n - 1)) * (stops.length - 1);
    const k = Math.min(stops.length - 2, Math.floor(t));
    return mix(stops[k], stops[k + 1], t - k);
  });
}

// A palette entry by position, starting again past its end.
export function cycle<T>(colors: readonly T[], i: number): T {
  return colors[((i % colors.length) + colors.length) % colors.length];
}

// ---------- the dependency ring ----------

export interface RingGroup {
  key: string;
  items: string[];
}

export interface RingNode {
  id: string;
  group: string;
  angle: number;
  x: number;
  y: number;
}

export interface RingArc {
  key: string;
  start: number;
  end: number;
  mid: number;
}

export interface RingLayout {
  nodes: RingNode[];
  arcs: RingArc[];
  // The distance along the ring between two neighbours in one group: a dot is a pointer target only when this is at
  // least 24 px (WCAG 2.5.8), so dots never overlap one another's hit area.
  spacing: number;
}

// Applications as dots on arcs, one arc per portfolio, around a circle. Angles start at the top and run clockwise;
// each group gets a share of the circle by its size, with a gap of `gap` radians between groups. A group of one
// item sits in the middle of its arc.
export function ringLayout(groups: RingGroup[], cx: number, cy: number, r: number, gap = 0.08): RingLayout {
  const used = groups.filter(g => g.items.length > 0);
  const total = used.reduce((n, g) => n + g.items.length, 0);
  const nodes: RingNode[] = [];
  const arcs: RingArc[] = [];
  if (total === 0) return { nodes, arcs, spacing: 0 };
  const gaps = used.length > 1 ? used.length * gap : 0;
  const per = (2 * Math.PI - gaps) / total;
  let at = -Math.PI / 2 + (used.length > 1 ? gap / 2 : 0);
  for (const g of used) {
    const start = at;
    const span = per * g.items.length;
    g.items.forEach((id, i) => {
      const angle = start + per * (i + 0.5);
      nodes.push({ id, group: g.key, angle, x: round(cx + r * Math.cos(angle)), y: round(cy + r * Math.sin(angle)) });
    });
    arcs.push({ key: g.key, start, end: start + span, mid: start + span / 2 });
    at = start + span + (used.length > 1 ? gap : 0);
  }
  return { nodes, arcs, spacing: round(per * r) };
}

// True when the square target of each point (size by size, centered on it) clears its neighbours' on the ring, the
// way SC 2.5.8 measures a target's box: two neighbours clear when they are at least size apart on one axis. The ring's
// neighbours are the next point in order, and the last point's is the first.
export function boxesClear(nodes: readonly { x: number; y: number }[], size: number): boolean {
  if (nodes.length < 2) return true;
  return nodes.every((n, i) => {
    const m = nodes[(i + 1) % nodes.length];
    return Math.max(Math.abs(n.x - m.x), Math.abs(n.y - m.y)) >= size;
  });
}

// A curved link between two points of the ring: a quadratic curve pulled toward the center, more for points far apart,
// so links between distant applications cross the middle and links between neighbours stay near the rim.
export function chordPath(a: { x: number; y: number }, b: { x: number; y: number }, cx: number, cy: number, pull = 0.75): string {
  const mx = (a.x + b.x) / 2;
  const my = (a.y + b.y) / 2;
  const qx = mx + (cx - mx) * pull;
  const qy = my + (cy - my) * pull;
  return `M${round(a.x)} ${round(a.y)}Q${round(qx)} ${round(qy)} ${round(b.x)} ${round(b.y)}`;
}

// An SVG arc along the ring from one angle to another, for a portfolio's band.
export function arcPath(cx: number, cy: number, r: number, start: number, end: number): string {
  const sx = cx + r * Math.cos(start);
  const sy = cy + r * Math.sin(start);
  const ex = cx + r * Math.cos(end);
  const ey = cy + r * Math.sin(end);
  const large = end - start > Math.PI ? 1 : 0;
  if (end - start < 1e-6) return `M${round(sx)} ${round(sy)}`;
  return `M${round(sx)} ${round(sy)}A${round(r)} ${round(r)} 0 ${large} 1 ${round(ex)} ${round(ey)}`;
}

// Where a portfolio's name sits outside the ring, and which way its text runs from there.
export function labelAt(cx: number, cy: number, r: number, angle: number): { x: number; y: number; anchor: 'start' | 'middle' | 'end' } {
  const x = cx + r * Math.cos(angle);
  const y = cy + r * Math.sin(angle);
  const c = Math.cos(angle);
  return { x: round(x), y: round(y), anchor: c > 0.25 ? 'start' : c < -0.25 ? 'end' : 'middle' };
}

// A dot's radius by how many applications depend on it: 4 px for none, growing with the square root, at most 10 px.
export function dotRadius(dependants: number): number {
  return round(Math.min(10, 4 + Math.sqrt(Math.max(0, dependants)) * 2));
}

function round(v: number): number {
  return Math.round(v * 100) / 100;
}
