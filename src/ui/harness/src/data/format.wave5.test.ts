// Wave 5: a time range or a time in a list line names the zone at its own moment, not today's. This file runs in a
// process of its own (node --test), so the zone it sets does not reach the other tests.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { configureDisplayZone, fmtTimeRangeZoned, fmtTimeZoned, zoneLabel } from './format';

// Node reads its zone again when TZ is set (the typecheck has no Node types, so the process object is typed here).
(globalThis as unknown as { process: { env: Record<string, string | undefined> } }).process.env.TZ = 'America/New_York';

test('a July window read in December names EDT, and a December one EST', () => {
  configureDisplayZone('local', new Date('2026-12-01T12:00:00Z'));
  assert.equal(zoneLabel(), 'EST');
  assert.equal(fmtTimeRangeZoned('2026-07-01T22:00:00Z', '2026-07-02T01:00:00Z'), '18:00 to 21:00 EDT');
  assert.equal(fmtTimeRangeZoned('2026-12-01T22:00:00Z', '2026-12-02T01:00:00Z'), '17:00 to 20:00 EST');
  assert.equal(fmtTimeZoned('2026-07-01T13:30:00Z'), '09:30 EDT');
  assert.equal(fmtTimeZoned('2026-12-01T14:30:00Z'), '09:30 EST');
});

test('a window across the clock change names the zone after each time', () => {
  configureDisplayZone('local', new Date('2026-12-01T12:00:00Z'));
  assert.equal(fmtTimeRangeZoned('2026-11-01T05:00:00Z', '2026-11-01T06:30:00Z'), '01:00 EDT to 01:30 EST');
  assert.equal(fmtTimeRangeZoned('2026-03-08T04:00:00Z', '2026-03-09T13:00:00Z'), '23:00 EST to 9 Mar, 09:00 EDT');
});

test('in UTC display the range still reads UTC', () => {
  configureDisplayZone('utc');
  assert.equal(fmtTimeRangeZoned('2026-07-01T22:00:00Z', '2026-07-02T01:00:00Z'), '22:00 to 2 Jul, 01:00 UTC');
  assert.equal(fmtTimeZoned('2026-07-01T13:30:00Z'), '13:30 UTC');
});
