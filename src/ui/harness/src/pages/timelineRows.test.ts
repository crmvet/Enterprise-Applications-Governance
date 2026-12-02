// The timeline chart's rows: windows and markers close in time go on rows of their own, so no two targets overlap
// (WCAG 2.2 SC 2.5.8).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { markerSpan, packRows, rowCount, windowSpan } from './timelineRows';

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
