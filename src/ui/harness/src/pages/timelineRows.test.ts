// The timeline chart's rows: windows and markers close in time go on rows of their own, so no two targets overlap
// (WCAG 2.2 SC 2.5.8).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { labelsOf } from '../data/configRows';
import { humanizeKey } from '../data/format';
import { laneGroups, markerSpan, packRows, rowCount, windowSpan, type TimelineLane } from './timelineRows';

test('three one-day windows in a row on a narrow axis take two rows, and no two on a row overlap', () => {
  // A 60-day range on 1,200 px: a day is 20 px, so each window's link is 24 px and the next one starts 20 px on.
  const days = 60;
  const width = 1200;
  const spans = [10, 11, 12].map(day => windowSpan((day / days) * 100, ((day + 1) / days) * 100, width));
  assert.deepEqual(spans.map(s => s.right - s.left), [24, 24, 24]);
  const rows = packRows(spans);
  assert.deepEqual(rows, [0, 1, 0]);
  assert.equal(rowCount(rows), 2);
  for (let i = 0; i < spans.length; i++) {
    for (let j = i + 1; j < spans.length; j++) {
      if (rows[i] === rows[j]) assert.ok(spans[i].right <= spans[j].left, `${i} and ${j} overlap on row ${rows[i]}`);
    }
  }
});

test('windows far apart share one row, a lane with nothing keeps one row, and a window may start where another ends', () => {
  assert.deepEqual(packRows([windowSpan(10, 20, 1000), windowSpan(40, 50, 1000)]), [0, 0]);
  assert.equal(rowCount([]), 1);
  assert.deepEqual(packRows([{ left: 0, right: 24 }, { left: 24, right: 48 }]), [0, 0]);
  // A long window wider than 24 px keeps its own width.
  assert.deepEqual(windowSpan(10, 20, 1000), { left: 100, right: 200 });
});

test('deployment markers are 24 px circles; two at the same time go on two rows', () => {
  assert.deepEqual(markerSpan(50, 1000), { left: 488, right: 512 });
  assert.deepEqual(packRows([markerSpan(50, 1000), markerSpan(50.5, 1000), markerSpan(60, 1000)]), [0, 1, 0]);
});

// ---------- lane groups (wave 9, W9-02) ----------

const stageRows = [
  { entity: 'target-stage', key: 'development', label: 'Development', isActive: true, fields: { rank: 1 } },
  { entity: 'target-stage', key: 'production', label: 'Production', isActive: true, fields: { rank: 3 } },
  { entity: 'target-stage', key: 'test', label: 'Test', isActive: true, fields: { rank: 2 } },
] as unknown as Parameters<typeof labelsOf>[0];

const lane = (key: string, label: string, stageKey: string | null): TimelineLane => ({ key, label, stageKey });
const lanes = [
  lane('t1', 'Customer Prod', 'production'),
  lane('t2', 'Customer Test', 'test'),
  lane('t3', 'Field Ops Prod', 'production'),
  lane('none', 'No target yet', null),
  lane('t4', 'Sandbox', 'development'),
];

// The grouping before wave 9, kept here to document the fault: the lanes sorted by rank then label, and a heading
// pushed each time the stage label changed, keyed by that label.
function legacyGroups(list: TimelineLane[], stages: ReturnType<typeof labelsOf>): string[] {
  const sorted = [...list].sort((a, b) =>
    (a.key === 'none' ? 1 : 0) - (b.key === 'none' ? 1 : 0) || stages.rank(a.stageKey) - stages.rank(b.stageKey) || a.label.localeCompare(b.label));
  const keys: string[] = [];
  let last: string | undefined;
  for (const l of sorted) {
    const group = l.key === 'none' ? 'No target yet' : stages.label(l.stageKey);
    if (group !== last) keys.push(`g-${group}`);
    last = group;
  }
  return keys;
}

test('the old grouping, with no labels read yet, gives the heading Production twice, so two children share a key', () => {
  const keys = legacyGroups([lane('t1', 'Customer Prod', 'production'), lane('t2', 'Customer Test', 'test'), lane('t3', 'Field Ops Prod', 'production')], labelsOf([]));
  assert.deepEqual(keys, ['g-Production', 'g-Test', 'g-Production']);
  assert.notEqual(new Set(keys).size, keys.length);
});

test('laneGroups with no labels read gives one group per stage key, in key order, the no-target group last', () => {
  const groups = laneGroups(lanes, labelsOf([]));
  assert.deepEqual(groups.map(g => g.key), ['development', 'production', 'test', 'none']);
  assert.deepEqual(groups.map(g => g.label), [humanizeKey('development'), humanizeKey('production'), humanizeKey('test'), 'No target yet']);
  assert.deepEqual(groups[1].lanes.map(l => l.key), ['t1', 't3']);
});

test('laneGroups with labels follows the configured order and sorts each group by lane label', () => {
  const groups = laneGroups([...lanes].reverse(), labelsOf(stageRows));
  assert.deepEqual(groups.map(g => g.key), ['development', 'test', 'production', 'none']);
  assert.deepEqual(groups.map(g => g.label), ['Development', 'Test', 'Production', 'No target yet']);
  assert.deepEqual(groups[2].lanes.map(l => l.label), ['Customer Prod', 'Field Ops Prod']);
});

test('two stages with the same label give two groups with keys of their own', () => {
  const rows = [
    { entity: 'target-stage', key: 'prod-eu', label: 'Production', isActive: true, fields: { rank: 3 } },
    { entity: 'target-stage', key: 'prod-us', label: 'Production', isActive: true, fields: { rank: 4 } },
  ] as unknown as Parameters<typeof labelsOf>[0];
  const groups = laneGroups([lane('a', 'EU Prod', 'prod-eu'), lane('b', 'US Prod', 'prod-us'), lane('c', 'EU Prod 2', 'prod-eu')], labelsOf(rows));
  assert.deepEqual(groups.map(g => g.key), ['prod-eu', 'prod-us']);
  assert.deepEqual(groups.map(g => g.label), ['Production', 'Production']);
  assert.equal(new Set(groups.map(g => g.key)).size, 2);
});

test('the no-target group comes last, after the lanes with no stage, and no group is empty', () => {
  const groups = laneGroups([lane('none', 'No target yet', null), lane('x', 'Loose target', null), lane('t1', 'Customer Prod', 'production')], labelsOf(stageRows));
  assert.deepEqual(groups.map(g => g.key), ['production', 'no-stage', 'none']);
  assert.ok(groups.every(g => g.lanes.length > 0));
  assert.deepEqual(laneGroups([], labelsOf(stageRows)), []);
});
