// The store's age: the day its seeded estate reads as on, and how many days before today that is. A plain module, so the
// suite's offline check (tools/check-suite.mjs) can check it without a browser or a server; lib/api.ts (storeAge) reads
// the records and calls it.
//
// The estate's anchor is one seeded deployment record that no step writes: Invoice Matching 1.12.1 to Finance Prod,
// not a correction. The demo kit moves it with the estate, six days before the estate day, whatever day the store is
// made for, and the kit's "Estate day" check (demo check) reads the same row by the same rule. The rule and the date
// arithmetic live in the kit's seed/estate-dates.mjs; the kit never imports the suite.
//
// A store made days ago (wave 7, "demo local up --made-days-ago N"): the director's own rows read N days old too. The
// global setup reads both ages before the first step (readStoreAges), records them in run.json and summary.json as
// estateDays and directorDays, and, when the run names the age it expects (run.mjs --made-days-ago, E2E_MADE_DAYS_AGO),
// stops unless both read it (ageProblems). The director's age is read from its own draft by the kit's rule
// (directorDraftAgeOf), the stamp S-20.1's "Last saved" line counts from.
//
// The configuration review (wave 8, W8-03-1): the install is 175 days before the estate day, so the 180-day
// configuration review falls 5 days after it. On a store that reads more than 5 days old it is late: the Admin page
// names it and the configuration-not-kept signal fires (Measures, the health board), which the scenarios do not expect.
// readStoreAges records it (configurationReviewLate) and ageLine names it, by the kit's rule (configurationReviewLate in
// seed/estate-dates.mjs). A run the kit makes (--made-days-ago up to 3) never reaches it.
import { DIRECTOR_DRAFT, ESTATE_ANCHOR, configurationReviewLate, configurationReviewNote, daysBetween, directorDraftAgeOf, estateDayFromAnchor, isEstateAnchor } from '../../../adapters/azure/seed/estate-dates.mjs';
import { MADE_DAYS_AGO_MAX } from '../../../demo/kit/lib/args.mjs';

export { DIRECTOR_DRAFT, ESTATE_ANCHOR };

// The anchor in words, for a reason the summary shows.
export const ANCHOR_NAME = `${ESTATE_ANCHOR.applicationName} ${ESTATE_ANCHOR.artifactVersion} to ${ESTATE_ANCHOR.targetLabel}`;

// records: the items get_deployments returns with latestOnly false; today: the run's calendar day, YYYY-MM-DD.
// Answers { estateDay, days, why }: days is 0 on a store that reads as on today, above 0 on an older store and below 0
// on a store made for a later demo day. Nulls, with why, when the anchor is missing or its finishedOn is not a date.
export function storeAgeOf(records, today) {
  const found = (records ?? []).find(r => isEstateAnchor(r));
  const estateDay = estateDayFromAnchor(found?.finishedOn);
  if (!estateDay) {
    return {
      estateDay: null,
      days: null,
      why: `the estate's anchor, the deployment of ${ANCHOR_NAME}, is ${found ? 'there, but its finishedOn is not a date' : 'not on this store'}`,
    };
  }
  return { estateDay, days: daysBetween(estateDay, today), why: '' };
}

// The age a run expects (run.mjs --made-days-ago, E2E_MADE_DAYS_AGO): null when it names none, else a whole number
// from 0 (a fresh store) to the kit's top for "local up --made-days-ago". { days, problem }: problem names a value the
// suite does not take.
export function expectedAgeOf(text) {
  const raw = String(text ?? '').trim();
  if (!raw) return { days: null, problem: null };
  const n = Number(raw);
  if (!/^\d+$/.test(raw) || n > MADE_DAYS_AGO_MAX) {
    return { days: null, problem: `E2E_MADE_DAYS_AGO (run.mjs --made-days-ago) takes a whole number of days from 0 (a fresh store) to ${MADE_DAYS_AGO_MAX}, as "demo local up --made-days-ago" makes them; it is ${JSON.stringify(raw)}` };
  }
  return { days: n, problem: null };
}

// Both ages of the store, through a reader of its rows: read.deployments() gives the items of get_deployments
// (latestOnly false) for the anchor's application, read.drafts() the items of list_intake_requests (view mine) as the
// director's draft's persona. today: the run's calendar day. A read that throws leaves its age null, with why.
// Answers { estateDays, estateDay, directorDays, directorStampedOn, why: [] }.
export async function readStoreAges(read, today) {
  const why = [];
  let estate = { estateDay: null, days: null, why: '' };
  try {
    estate = storeAgeOf(await read.deployments(), today);
  } catch (e) {
    estate = { estateDay: null, days: null, why: `the estate's anchor, the deployment of ${ANCHOR_NAME}, could not be read (${firstLine(e)})` };
  }
  if (estate.days === null) why.push(estate.why);
  let director = { days: null, stampedOn: null, why: '' };
  try {
    director = directorDraftAgeOf(await read.drafts(), today);
  } catch (e) {
    director = { days: null, stampedOn: null, why: `the director's draft "${DIRECTOR_DRAFT.title}" could not be read (${firstLine(e)})` };
  }
  if (director.days === null) why.push(director.why);
  return { estateDays: estate.days, estateDay: estate.estateDay, directorDays: director.days, directorStampedOn: director.stampedOn, configurationReviewLate: configurationReviewLate(estate.days), why };
}

// What stops a run that expects an age: either age not read, or not the one expected. Empty when the run expects none.
export function ageProblems(expected, ages) {
  if (expected === null || expected === undefined) return [];
  const problems = [];
  const words = d => (d === null || d === undefined ? 'cannot be read' : `reads ${d} ${d === 1 ? 'day' : 'days'} old`);
  const store = expected === 0 ? 'a fresh store (--made-days-ago 0)' : `a store made ${expected} ${expected === 1 ? 'day' : 'days'} ago (--made-days-ago ${expected})`;
  if (ages.estateDays !== expected) problems.push(`The run expects ${store}, and the estate ${words(ages.estateDays)}${ages.estateDays === null ? `: ${ages.why.find(w => w.startsWith("the estate's")) ?? ''}` : ''}.`);
  if (ages.directorDays !== expected) problems.push(`The run expects ${store}, and the director's draft "${DIRECTOR_DRAFT.title}" ${words(ages.directorDays)}${ages.directorDays === null ? `: ${ages.why.find(w => w.startsWith("the director's")) ?? ''}` : ''}.`);
  return problems;
}

// The closing line of run.mjs: both ages, and the age the run expected when it named one.
export function ageLine(summary) {
  const words = d => (d === null || d === undefined ? 'unknown' : `${d} ${d === 1 ? 'day' : 'days'}`);
  const expected = summary?.expectedDaysAgo;
  const review = configurationReviewLate(summary?.estateDays) ? `. ${configurationReviewNote(summary.estateDays)}` : '';
  return `Store age: the estate reads ${words(summary?.estateDays)} old, the director's draft ${words(summary?.directorDays)} old${expected === null || expected === undefined ? '' : ` (expected ${words(expected)})`}${review}`;
}

const firstLine = e => String(e?.message ?? e).split('\n')[0];
