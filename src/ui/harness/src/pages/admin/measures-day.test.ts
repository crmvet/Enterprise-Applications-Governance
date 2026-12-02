// The Measures page's line on the windows (measureWindowsLine): it says "today" only when the newest window ends on
// the reader's own today, and it names a UTC day as UTC. The last case sets the process zone to New York and reads
// the day the web app sends at 01:30 UTC on 2 Dec, which is still 1 Dec there. The zone and the display zone are
// process-wide, so that case puts both back when it ends.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { Measures } from '../../data/contracts';
import { configureDisplayZone, todayInZone } from '../../data/format';
import { measureWindowsLine } from './logic';

// The typecheck has no Node types, so the process object is typed here. Node reads its zone again when TZ is set.
const env = (globalThis as unknown as { process: { env: Record<string, string | undefined> } }).process.env;

// Six windows of 30 days, the newest ending on the given day.
function measures(end: string, dayBasis: Measures['dayBasis']): Pick<Measures, 'windowDays' | 'windows' | 'dayBasis'> {
  const endMs = Date.parse(`${end}T00:00:00Z`);
  const day = (offset: number) => new Date(endMs - offset * 86_400_000).toISOString().slice(0, 10);
  const windows = [0, 1, 2, 3, 4, 5].map(index => ({ index, from: day((5 - index) * 30 + 29), to: day((5 - index) * 30) }));
  return { windowDays: 30, windows, dayBasis };
}

test('on the caller basis ending today, the line says today and the date', () => {
  assert.equal(
    measureWindowsLine(measures('2026-12-01', 'caller'), '2026-12-01'),
    'Six windows of 30 days, the newest ending today, 1 Dec 2026.',
  );
});

test('on the caller basis ending on another day, the line gives the date and never says today', () => {
  const line = measureWindowsLine(measures('2026-12-01', 'caller'), '2026-12-02');
  assert.equal(line, 'Six windows of 30 days, the newest ending 1 Dec 2026.');
  assert.doesNotMatch(line ?? '', /today/);
});

test('on the UTC basis, the line names the UTC day as UTC, even when it is the reader\'s today', () => {
  const expected = 'Six windows of 30 days in UTC days, the newest ending 2 Dec 2026 (UTC).';
  assert.equal(measureWindowsLine(measures('2026-12-02', 'utc'), '2026-12-01'), expected);
  assert.equal(measureWindowsLine(measures('2026-12-02', 'utc'), '2026-12-02'), expected);
});

test('an answer that does not say its basis reads as UTC, and an answer with no window gives no line', () => {
  const { windowDays, windows } = measures('2026-12-02', 'utc');
  assert.equal(measureWindowsLine({ windowDays, windows }, '2026-12-02'), 'Six windows of 30 days in UTC days, the newest ending 2 Dec 2026 (UTC).');
  assert.equal(measureWindowsLine({ windowDays: 30, windows: [], dayBasis: 'caller' }, '2026-12-02'), null);
});

test('the newest window is the one with the highest index, in any order, and one window reads as one', () => {
  const data = measures('2026-12-01', 'caller');
  assert.equal(
    measureWindowsLine({ ...data, windows: [...data.windows].reverse() }, '2026-12-01'),
    'Six windows of 30 days, the newest ending today, 1 Dec 2026.',
  );
  assert.equal(
    measureWindowsLine({ ...data, windowDays: 7, windows: [{ index: 0, from: '2026-11-25', to: '2026-12-01' }] }, '2026-12-01'),
    'One window of 7 days, ending today, 1 Dec 2026.',
  );
});

test('in New York at 01:30 UTC on 2 Dec, the web app\'s today is 1 Dec, and the line says today, 1 Dec', () => {
  const oldTz = env.TZ;
  try {
    env.TZ = 'America/New_York';
    configureDisplayZone('local');
    const today = todayInZone(new Date('2026-12-02T01:30:00Z'));
    assert.equal(today, '2026-12-01');
    assert.equal(measureWindowsLine(measures('2026-12-01', 'caller'), today), 'Six windows of 30 days, the newest ending today, 1 Dec 2026.');
  } finally {
    if (oldTz === undefined) delete env.TZ;
    else env.TZ = oldTz;
    configureDisplayZone('utc');
  }
  assert.equal(todayInZone(new Date('2026-12-02T01:30:00Z')), '2026-12-02');
});
