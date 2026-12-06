// estate.mjs: the seed files a new store is made from, with the estate's dates moved to the demo day.
//
// The estate is told from one day (seed/estate-dates.mjs, ESTATE_DAY). "demo local up" and "demo sandbox rebuild" seed
// a copy of seed/demo-estate.json and seed/demo-binding.patch.json whose dates are moved by whole days, so that on the
// demo day the estate reads as it did on that day: the same deployments in the 30-day flagged list, the same change
// windows coming up, the same reviews overdue, whatever day the store is made (fix round 3 of wave 5).
//   --demo-day <YYYY-MM-DD>   the day the demo is given, when the store is made earlier (default: today, the calendar
//                             day of the machine that makes the store)
//   --fixed-dates             seed the files with their dates as written: the story then ages as real days pass
//   --made-days-ago <n>       "local up" only (wave 7): the store is made for the day n days before today, so on
//                             today its estate reads n days old (madeMove)
//   --no-history              seed the estate alone (wave 8)
// The estate's six months of history (seed/demo-history.json, W8-03: daily state snapshots and backdated events) is
// seeded after the estate's rows, in the same rows file, with the same date move, so its snapshots end the day before
// the demo day and its events stay at least 36 days old. A snapshot's key names its day, so the key moves with it.
import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { UsageError } from './args.mjs';
import { ESTATE_DAY, estateShiftDays, localDayOf, moveDate, moveDates } from '../../../adapters/azure/seed/estate-dates.mjs';

export { ESTATE_DAY };

const DAY = /^\d{4}-\d{2}-\d{2}$/;

// The demo day and the days the estate's dates move by: { day, days, fixed }.
export function estateMove(args, now = new Date()) {
  if (args.flag('--fixed-dates')) {
    if (args.has('--demo-day')) throw new UsageError('--fixed-dates keeps the dates as written, so it takes no --demo-day.');
    return { day: null, days: 0, fixed: true };
  }
  const day = args.text('--demo-day', localDayOf(now));
  if (!DAY.test(day)) throw new UsageError('--demo-day takes a day as YYYY-MM-DD.');
  try {
    return { day, days: estateShiftDays(day), fixed: false };
  } catch (e) {
    throw new UsageError('--demo-day: ' + e.message);
  }
}

// The move of a store made n days ago (local up --made-days-ago n): the estate moves to the day n days before today's
// calendar day, as --demo-day <that day> moves it. { day, days, fixed, madeDaysAgo }.
export function madeMove(n, now = new Date()) {
  const day = moveDate(localDayOf(now), -n);
  return { day, days: estateShiftDays(day), fixed: false, madeDaysAgo: n };
}

// One line for the log.
export function estateMoveText(move) {
  if (move.madeDaysAgo) {
    const n = move.madeDaysAgo + (move.madeDaysAgo === 1 ? ' day' : ' days');
    return 'Estate dates: moved so that the estate reads as on ' + move.day + ', ' + n + ' before today (--made-days-ago).';
  }
  if (move.fixed) return 'Estate dates: as written, seen from ' + ESTATE_DAY + ' (--fixed-dates): the story ages as real days pass.';
  if (!move.days) return 'Estate dates: as written; ' + move.day + ' is the day the estate is told from.';
  const n = Math.abs(move.days) + (Math.abs(move.days) === 1 ? ' day' : ' days');
  return 'Estate dates: moved ' + n + (move.days > 0 ? ' later' : ' earlier') + ', so on ' + move.day + ' the estate reads as on ' + ESTATE_DAY + '.';
}

// A JSON file's content with its dates moved.
export function movedJson(file, days) {
  return moveDates(JSON.parse(readFileSync(file, 'utf8')), days);
}

// A State Snapshot's key names its day ("state-snapshot:2026-11-27"): after a move, the key and the Key column name the
// moved day again, as the engine writes them (EngineRuntime.StateSnapshotKey).
export function rekeySnapshots(rows) {
  return rows.map(r => {
    if (r.entity !== 'state-snapshot' || !r.columns?.snapshotDay) return r;
    const key = 'state-snapshot:' + r.columns.snapshotDay;
    return { ...r, key, columns: { ...r.columns, key } };
  });
}

// The rows file the seed writes: the estate's rows, then the history's (when given), both with their dates moved by
// days. The estate file's top level (description, installedOn) is kept.
export function seedWorld({ rows, history = null }, days) {
  const world = movedJson(rows, days);
  if (history) world.rows = [...(world.rows ?? []), ...rekeySnapshots(movedJson(history, days).rows ?? [])];
  return world;
}

// The history file the seed adds, or null with --no-history.
export function historyOf(args, seedFolder) {
  return args.flag('--no-history') ? null : join(seedFolder, 'demo-history.json');
}

// One line for the log.
export function historyText(history) {
  if (!history) return 'History: none (--no-history): the estate alone, so the Reporting page\'s earlier windows stay empty.';
  const n = JSON.parse(readFileSync(history, 'utf8')).rows?.length ?? 0;
  return 'History: six months of fictional history (seed/demo-history.json, ' + n + ' rows), seeded after the estate with the same date move.';
}

// Writes the moved copies of the rows (with the history, when given) and the binding into <folder>/seed and returns
// their paths; with no move and no history, the files themselves.
export function writeMovedSeed(folder, move, { rows, binding, history = null }) {
  if (!move.days && !history) return { rows, binding };
  const dir = join(folder, 'seed');
  mkdirSync(dir, { recursive: true });
  const out = { rows: join(dir, 'demo-estate.json'), binding: join(dir, 'demo-binding.patch.json') };
  writeFileSync(out.rows, JSON.stringify(seedWorld({ rows, history }, move.days), null, 2) + '\n');
  writeFileSync(out.binding, JSON.stringify(movedJson(binding, move.days), null, 2) + '\n');
  return out;
}
