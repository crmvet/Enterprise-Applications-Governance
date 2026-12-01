// estate-dates.mjs
//
// What it is: the day the demo estate is told from, and the move of its dates to the day a store is made. The estate
// (seed/demo-estate.json) is written with fixed dates, seen from ESTATE_DAY. The product reads with the real clock, so
// a store seeded with those dates on a later day showed an older story: a deployment left the 30-day flagged list, a
// change window moved into the past, and a review came due, and every count the scenarios name moved with it (fix round
// 3 of wave 5). The demo kit therefore seeds a copy of the rows, and of the demo binding, whose dates are moved by
// whole days, so that on the day the store is made the estate reads as it did on ESTATE_DAY. The demo director's own
// dates already count from the day it runs. The files in seed/ keep their fixed dates: the generator writes the same
// output on every run, and the tests that read the files read them as written.
//
// A value is moved when the whole string is a date (YYYY-MM-DD) or a date and time (YYYY-MM-DDThh:mm, with optional
// seconds, fraction and zone). Only the date part changes, by whole calendar days, so a time and its zone stay as
// written. Names, numbers, keys and running text are never changed, even when they hold a date in words.
//
// The day a store reads as on: a store's seeded estate moves with the day it is made, so a store made days before it
// is read reads that many days old. The estate's anchor, one seeded deployment record that no step writes, finished
// a fixed number of days before the estate day, so the day it finished tells the day the store reads as on
// (estateDayFromAnchor). The demo kit's "Estate day" check and the end-to-end suite read the same row.
//
// The install day: the fictional install was made INSTALL_DAYS_BEFORE (119) days before the estate day. The estate's
// rows file names it at its top level (installedOn, a date and time that moves with every other date), and the seed
// command publishes version 1 of the configuration then. History from before it carries no configuration version stamp,
// because no version judged it. 119 days is the first day of the third 30-day measure window on the estate day, so the
// measure history fits after the install, and the 180-day configuration review falls 61 days after the estate day.
//
// Usage: import { ESTATE_DAY, estateShiftDays, moveDates } from './estate-dates.mjs', and for a store's age
// { daysBetween, estateDayFromAnchor, isEstateAnchor, localDayOf }. Every name in the estate is fictional.

// The day the estate is told from: the day its figures were counted for the demo scenarios and the end-to-end suite.
export const ESTATE_DAY = '2026-11-28';

// The days from the install day to the estate day (installedOn in seed/demo-estate.json).
export const INSTALL_DAYS_BEFORE = 119;

// The estate's anchor: invoice-matching 1.12.1 deployed to Finance Prod, the record S-01.5 flags, which finished six
// days before the estate day. A correction of it would carry correctsRecordId, so the anchor is the record without one.
export const ESTATE_ANCHOR = Object.freeze({
  applicationName: 'Invoice Matching',
  artifactName: 'invoice-matching',
  artifactVersion: '1.12.1',
  targetLabel: 'Finance Prod',
  daysBeforeEstateDay: 6,
});

const DATE_ONLY = /^(\d{4})-(\d{2})-(\d{2})$/;
const DATE_TIME = /^(\d{4})-(\d{2})-(\d{2})(T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:\d{2})?)$/;
const DAY_MS = 86400000;

// A calendar day (YYYY-MM-DD) as its UTC midnight in milliseconds. Throws for anything else.
function dayTime(text) {
  const m = DATE_ONLY.exec(String(text));
  if (!m) throw new Error('Not a day (YYYY-MM-DD): ' + JSON.stringify(text));
  const t = Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
  if (new Date(t).toISOString().slice(0, 10) !== text) throw new Error('Not a calendar day: ' + JSON.stringify(text));
  return t;
}

// The calendar day of the machine that makes the store, as YYYY-MM-DD: the day the web app counts from and the day the
// demo director sends as X-Product-Local-Day, so the estate's ages match the pages at any hour.
export function localDayOf(when = new Date()) {
  const d = new Date(when);
  const two = n => String(n).padStart(2, '0');
  return d.getFullYear() + '-' + two(d.getMonth() + 1) + '-' + two(d.getDate());
}

// The whole days from the estate's day to the day the store is made. dayOf is YYYY-MM-DD, or a Date or a time in
// milliseconds whose local calendar day is taken.
export function estateShiftDays(dayOf = new Date(), estateDay = ESTATE_DAY) {
  const day = typeof dayOf === 'string' ? dayOf : localDayOf(dayOf);
  return daysBetween(estateDay, day);
}

// The whole days from day a to day b (both YYYY-MM-DD): positive when b is later, negative when it is earlier. A store
// whose estate reads as on a reads b minus a days old on day b. Throws for a value that is not a calendar day.
export function daysBetween(a, b) {
  return Math.round((dayTime(b) - dayTime(a)) / DAY_MS);
}

// True for the anchor among the items get_deployments returns (latestOnly false): Invoice Matching's 1.12.1 to Finance
// Prod, not a correction.
export function isEstateAnchor(record) {
  return record?.applicationName === ESTATE_ANCHOR.applicationName && record?.artifactVersion === ESTATE_ANCHOR.artifactVersion
    && record?.targetLabel === ESTATE_ANCHOR.targetLabel && !record?.correctsRecordId;
}

// The day a store reads as on, from its anchor's finishedOn (a date, or a date and time whose date part is taken as
// written, as moveDate moves it): the date part plus the anchor's six days. Null when the value is not a date.
export function estateDayFromAnchor(finishedOn) {
  const text = String(finishedOn ?? '');
  const m = DATE_TIME.exec(text) ?? DATE_ONLY.exec(text);
  if (!m) return null;
  const day = text.slice(0, 10);
  try {
    return new Date(dayTime(day) + ESTATE_ANCHOR.daysBeforeEstateDay * DAY_MS).toISOString().slice(0, 10);
  } catch {
    return null;
  }
}

// One string moved by days, or the string as it was when it is not a date or a date and time.
export function moveDate(text, days) {
  if (typeof text !== 'string' || !days) return text;
  const m = DATE_TIME.exec(text) ?? DATE_ONLY.exec(text);
  if (!m) return text;
  const t = Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
  if (Number.isNaN(t) || new Date(t).toISOString().slice(0, 10) !== text.slice(0, 10)) return text;
  return new Date(t + days * DAY_MS).toISOString().slice(0, 10) + (m[4] ?? '');
}

// A copy of a JSON value with every date and date-and-time string moved by days. Keys are never changed.
export function moveDates(value, days) {
  if (!days) return value;
  if (Array.isArray(value)) return value.map(v => moveDates(v, days));
  if (value && typeof value === 'object') {
    const out = {};
    for (const [k, v] of Object.entries(value)) out[k] = moveDates(v, days);
    return out;
  }
  return moveDate(value, days);
}
