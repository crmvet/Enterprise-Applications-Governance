// The Reporting page's chart math (wave 8, W8-02-3): scales, ticks, stacks, line paths with gaps, label thinning,
// grouped bars, the color ramps and their contrast, and the dependency ring's layout and its 24 px target rule.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { chart } from '../../theme';
import {
  arcPath,
  chordPath,
  contrast,
  cycle,
  dotRadius,
  groupedBars,
  heatFill,
  labelAt,
  linePath,
  mix,
  niceMax,
  ramp,
  ringLayout,
  boxesClear,
  scaleLinear,
  stack,
  textOn,
  thinLabels,
  ticks,
} from './geometry';

test('a linear scale maps the domain onto the range, and a domain of no width maps to the start', () => {
  const y = scaleLinear(0, 100, 150, 10);
  assert.equal(y(0), 150);
  assert.equal(y(100), 10);
  assert.equal(y(50), 80);
  assert.equal(scaleLinear(5, 5, 0, 100)(7), 0);
});

test('the axis top is a nice number at or above the largest value, never below 1', () => {
  assert.deepEqual([0, 1, 3, 7, 10, 11, 24, 25, 26, 99, 140].map(niceMax), [1, 1, 5, 10, 10, 20, 25, 25, 50, 100, 200]);
  assert.equal(niceMax(Number.NaN), 1);
});

test('ticks run from 0 to the nice top in whole steps for counts', () => {
  assert.deepEqual(ticks(1), [0, 1]);
  assert.deepEqual(ticks(3), [0, 1, 2, 3, 4, 5]);
  assert.deepEqual(ticks(7), [0, 2, 4, 6, 8, 10]);
  assert.deepEqual(ticks(24), [0, 5, 10, 15, 20, 25]);
  assert.deepEqual(ticks(100), [0, 25, 50, 75, 100]);
  for (const t of ticks(37)) assert.ok(Number.isInteger(t));
});

test('a stack starts each part where the one before ended, and a negative or empty part has no width', () => {
  assert.deepEqual(stack([{ key: 'a', value: 2 }, { key: 'b', value: 0 }, { key: 'c', value: 3 }, { key: 'd', value: -1 }]), [
    { key: 'a', value: 2, start: 0, end: 2 },
    { key: 'b', value: 0, start: 2, end: 2 },
    { key: 'c', value: 3, start: 2, end: 5 },
    { key: 'd', value: 0, start: 5, end: 5 },
  ]);
});

test('a line breaks where a window has no value, so it never crosses a value nobody counted', () => {
  assert.equal(linePath([{ x: 0, y: 10 }, { x: 10, y: 20 }, { x: 20, y: null }, { x: 30, y: 5 }, { x: 40, y: 6 }]), 'M0 10L10 20M30 5L40 6');
  assert.equal(linePath([{ x: 0, y: null }, { x: 1, y: null }]), '');
  assert.equal(linePath([{ x: 1.23456, y: 2.34567 }]), 'M1.23 2.35');
});

test('axis labels thin out when they do not fit, keeping the first and the last', () => {
  assert.deepEqual(thinLabels(6, 600, 44), [0, 1, 2, 3, 4, 5]);
  assert.deepEqual(thinLabels(6, 200, 44), [0, 2, 5]);
  assert.deepEqual(thinLabels(6, 120, 44), [0, 5]);
  assert.deepEqual(thinLabels(1, 10, 44), [0]);
  assert.deepEqual(thinLabels(0, 100, 44), []);
});

test('grouped bars fill each slot with the bars centered and a gap between slots', () => {
  const g = groupedBars(6, 4, 600, { slotGap: 12, barGap: 2 });
  assert.equal(g.slotWidth, 100);
  assert.equal(g.barWidth, (88 - 6) / 4);
  assert.equal(g.barX(0, 0), 6);
  assert.equal(g.barX(1, 0), 106);
  assert.ok(g.barX(0, 3) + g.barWidth <= 100);
  assert.equal(groupedBars(6, 4, 30, { minBar: 2 }).barWidth, 2);
});

test('every chart series color keeps 3 to 1 on the white card (WCAG 1.4.11)', () => {
  for (const c of [chart.navy, chart.blue, chart.teal, chart.amber, chart.slate, ...chart.portfolios]) {
    assert.ok(contrast(c, '#ffffff') >= 3, `${c} reads ${contrast(c, '#ffffff').toFixed(2)} to 1`);
  }
  assert.equal(chart.navy, '#0a2a4a');
  assert.equal(chart.blue, '#0071dc');
});

test('the stage ramp runs teal to blue to navy in order, and every step keeps 3 to 1 on white', () => {
  const colors = ramp(5, [chart.teal, chart.blue, chart.navy]);
  assert.equal(colors.length, 5);
  assert.equal(colors[0], chart.teal);
  assert.equal(colors[2], chart.blue);
  assert.equal(colors[4], chart.navy);
  for (const n of [1, 2, 3, 7, 11]) for (const c of ramp(n, [chart.teal, chart.blue, chart.navy])) assert.ok(contrast(c, '#ffffff') >= 3, c);
  assert.deepEqual(ramp(0, [chart.teal]), []);
  assert.deepEqual(ramp(2, [chart.teal]), [chart.teal, chart.teal]);
});

test('the heat grid has no fill for 0, darkens with the count, and its count text reads 4.5 to 1 on every fill', () => {
  assert.equal(heatFill(0, 9, chart.heat), null);
  assert.equal(heatFill(9, 9, chart.heat), chart.navy);
  // Darker with every count: the contrast against white only grows.
  let before = 1;
  for (let n = 1; n <= 9; n++) {
    const now = contrast(heatFill(n, 9, chart.heat) as string, '#ffffff');
    assert.ok(now > before, `count ${n}`);
    before = now;
  }
  for (let n = 1; n <= 40; n++) {
    const fill = heatFill(n, 40, chart.heat) as string;
    const text = textOn(fill, chart.navy);
    assert.ok(contrast(text, fill) >= 4.5, `${text} on ${fill}: ${contrast(text, fill).toFixed(2)}`);
  }
  // The 0 cells: slate on the light grey.
  assert.ok(contrast(chart.slate, '#f5f5f5') >= 4.5);
});

test('mixing two colors goes part way, clamped at both ends', () => {
  assert.equal(mix('#000000', '#ffffff', 0.5), '#808080');
  assert.equal(mix('#000000', '#ffffff', -1), '#000000');
  assert.equal(mix('#000000', '#ffffff', 2), '#ffffff');
  assert.equal(cycle(['a', 'b', 'c'], 4), 'b');
  assert.equal(cycle(['a', 'b', 'c'], -1), 'c');
});

test('the ring gives each portfolio an arc by its size, starts at the top, and leaves out an empty portfolio', () => {
  const layout = ringLayout([{ key: 'p1', items: ['a', 'b', 'c'] }, { key: 'empty', items: [] }, { key: 'p2', items: ['d'] }], 100, 100, 50, 0.1);
  assert.equal(layout.arcs.length, 2);
  assert.deepEqual(layout.nodes.map(n => n.id), ['a', 'b', 'c', 'd']);
  const per = (2 * Math.PI - 0.2) / 4;
  assert.ok(Math.abs(layout.arcs[0].end - layout.arcs[0].start - per * 3) < 1e-9);
  assert.ok(Math.abs(layout.arcs[1].end - layout.arcs[1].start - per) < 1e-9);
  assert.ok(Math.abs(layout.arcs[0].start - (-Math.PI / 2 + 0.05)) < 1e-9);
  // Every dot sits on the circle.
  for (const n of layout.nodes) assert.ok(Math.abs(Math.hypot(n.x - 100, n.y - 100) - 50) < 0.05);
  assert.equal(layout.spacing, Math.round(per * 50 * 100) / 100);
});

test('dots are pointer targets only when they sit 24 px apart: 30 applications on a 210 px ring do, 120 do not', () => {
  const groups = (n: number) => [{ key: 'p', items: Array.from({ length: n }, (_, i) => `a${i}`) }];
  assert.ok(ringLayout(groups(30), 0, 0, 210).spacing >= 24);
  assert.ok(ringLayout(groups(120), 0, 0, 210).spacing < 24);
  assert.deepEqual(ringLayout([], 0, 0, 100), { nodes: [], arcs: [], spacing: 0 });
});

test('a link curves toward the center, an arc follows the ring, and portfolio names face away from it', () => {
  assert.equal(chordPath({ x: 0, y: 100 }, { x: 200, y: 100 }, 100, 100, 0.5), 'M0 100Q100 100 200 100');
  assert.equal(chordPath({ x: 100, y: 0 }, { x: 200, y: 100 }, 100, 100, 1), 'M100 0Q100 100 200 100');
  assert.match(arcPath(0, 0, 10, 0, Math.PI / 2), /^M10 0A10 10 0 0 1 0 10$/);
  assert.match(arcPath(0, 0, 10, 0, Math.PI * 1.5), / 0 1 1 /);
  assert.equal(labelAt(0, 0, 10, 0).anchor, 'start');
  assert.equal(labelAt(0, 0, 10, Math.PI).anchor, 'end');
  assert.equal(labelAt(0, 0, 10, -Math.PI / 2).anchor, 'middle');
  assert.deepEqual([0, 1, 4, 9, 100].map(dotRadius), [4, 6, 8, 10, 10]);
});

// Wave 8 review, round 2: a dot's 24 px box must clear its neighbours' on both axes, not only along the ring.
test('ring dots are links only when their 24 px boxes clear their neighbours', () => {
  assert.equal(boxesClear([{ x: 0, y: 0 }, { x: 24, y: 0 }], 24), true);
  assert.equal(boxesClear([{ x: 0, y: 0 }, { x: 20, y: 20 }], 24), false);
  assert.equal(boxesClear([{ x: 0, y: 0 }, { x: 17, y: 30 }], 24), true);
  assert.equal(boxesClear([{ x: 0, y: 0 }], 24), true);
  const crowded = ringLayout([{ key: 'a', items: Array.from({ length: 40 }, (_, i) => `a${i}`) }], 0, 0, 190);
  assert.equal(boxesClear(crowded.nodes, 24), false);
});

// A chart link's name is its aria-label, and an SVG title inside the link would count as text the name leaves out
// (axe-core's label-content-name-mismatch, final round of wave 8). Every chart keeps its tips outside its links.
test('no chart link holds an SVG title', async () => {
  // Node's own fs, read at run time (the web app's typecheck has no Node types).
  const fsModule = 'node:fs';
  const { readFileSync, readdirSync } = (await import(fsModule)) as { readFileSync(path: string, encoding: string): string; readdirSync(path: string): string[] };
  const dir = 'src/components/charts';
  const bad: string[] = [];
  for (const file of readdirSync(dir).filter(f => f.endsWith('.tsx'))) {
    const text = readFileSync(`${dir}/${file}`, 'utf8');
    for (const link of text.matchAll(/<a\s[^>]*>([\s\S]*?)<\/a>/g)) if (/<title>/.test(link[1])) bad.push(file);
  }
  assert.deepEqual(bad, []);
});
