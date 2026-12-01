// The store's age: the day its seeded estate reads as on, and how many days before today that is. A plain module, so the
// suite's offline check (tools/check-suite.mjs) can check it without a browser or a server; lib/api.ts (storeAge) reads
// the records and calls it.
//
// The estate's anchor is one seeded deployment record that no step writes: Invoice Matching 1.12.1 to Finance Prod,
// not a correction. The demo kit moves it with the estate, six days before the estate day, whatever day the store is
// made for, and the kit's "Estate day" check (demo check) reads the same row by the same rule. The rule and the date
// arithmetic live in the kit's seed/estate-dates.mjs; the kit never imports the suite.
import { ESTATE_ANCHOR, daysBetween, estateDayFromAnchor, isEstateAnchor } from '../../../adapters/azure/seed/estate-dates.mjs';

export { ESTATE_ANCHOR };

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
