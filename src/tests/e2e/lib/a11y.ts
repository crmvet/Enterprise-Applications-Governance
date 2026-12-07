// The accessibility check at the end of each step: WCAG 2.2 SC 2.5.3 (label in name) and SC 2.5.8 (target size) over
// the whole document, after the step's screenshot. The rules are the web app's own module,
// ui/harness/scripts/a11y-rules.mjs, sent to the page as it is (pageRulesSource), so the sweep of scripts/a11y.mjs and
// the suite judge a page alike. A hit is a soft check on the step, one per rule, naming up to 10 targets; the step's
// counts go to summary.json (lib/a11y-summary.mjs, the parts that need no browser).
//
// The check is on unless E2E_A11Y=0 turns it off (A11Y_STEP_END_DEFAULT), since the web app's sweep fixed every hit
// it found. When it is on, the global setup first runs the collector on a test page with one hit for each rule and
// stops the run unless both come back (collectorSelfCheck).
import { chromium, type Page } from '@playwright/test';
import { pageRulesSource } from '../../../ui/harness/scripts/a11y-rules.mjs';
import type { RuleResult } from '../../../ui/harness/scripts/a11y-rules.mjs';
import { allowedWideTable, wideTableSource, WIDE_TABLE_TITLE, type ProductIssue } from '../../../ui/harness/scripts/a11y-product.mjs';
import { a11yStepEndOn, issueGroups, SELF_CHECK_PAGE, selfCheckProblems, stepNotes } from './a11y-summary.mjs';
import { env } from './env';

export { issueGroups, stepNotes };

// Whether this run checks each step end (E2E_A11Y, then the default).
export const a11yOn: boolean = a11yStepEndOn(process.env.E2E_A11Y);

// The page's own source of both rules, made once.
const PAGE_RULES = pageRulesSource('page');

// Both rules over the page as it is now.
export async function collect(page: Page): Promise<RuleResult> {
  return (await page.evaluate(PAGE_RULES)) as RuleResult;
}

// The product rule wide-table (wave 9, W9-01-5): at 1024 px or wider no table scrolls sideways, from the same page
// source as scripts/a11y.mjs (ui/harness/scripts/a11y-product.mjs), less the hits its allowance list names. Not a WCAG
// failure: the step's check says so in its title. Below 1024 px the page source finds nothing.
export { WIDE_TABLE_TITLE };
export async function wideTables(page: Page): Promise<ProductIssue[]> {
  const hits = JSON.parse((await page.evaluate(wideTableSource())) as string) as ProductIssue[];
  const where = await page.evaluate(() => location.pathname + location.hash);
  return hits.filter(h => !allowedWideTable(where, h.target));
}

// The global setup's check of the collector: a fresh headless Chrome, a page made with setContent that holds one hit
// for each rule, and both hits must come back. Returns the problems, none when the collector works.
export async function collectorSelfCheck(): Promise<string[]> {
  const lead = 'The accessibility check at each step end (E2E_A11Y) cannot be trusted';
  let browser;
  try {
    browser = await chromium.launch({ headless: true, ...(env.chrome ? { executablePath: env.chrome } : { channel: 'chrome' }) });
  } catch (e) {
    return [`${lead}: its self check could not start Chrome (${(e as Error).message.split('\n')[0]}). Set E2E_CHROME, or E2E_A11Y=0.`];
  }
  try {
    const page = await browser.newPage({ viewport: { width: 400, height: 300 } });
    await page.setContent(SELF_CHECK_PAGE);
    const result = await collect(page).catch((e: Error) => ({ error: e.message.split('\n')[0] }));
    const problems = selfCheckProblems(result) as string[];
    return problems.length ? [`${lead}: on its self check page ${problems.join('; ')}.`] : [];
  } finally {
    await browser.close().catch(() => {});
  }
}
