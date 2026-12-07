// Product rules of the page checks (wave 9, W9-01-5): rules of this product, not WCAG failures. scripts/a11y.mjs runs
// them on every page of scripts/a11y-pages.mjs, and the end-to-end suite at the end of every step (tests/e2e/lib/a11y.ts),
// from this one source, so the sweep and the suite judge a page alike. They are kept apart from scripts/a11y-rules.mjs,
// which holds the WCAG rules.
//
// wide-table: at 1024 px or wider, no table scrolls sideways. A hit is an element with overflow-x auto or scroll that
// holds a <table> and whose scrollWidth is more than 1 px past its clientWidth. WCAG 1.4.10 lets a two-dimensional
// table scroll, so this is never filed as WCAG; it came back from a screenshot (the Portfolios list and the Data
// mapping matrix cut at 1280), and a check where the screens are taken keeps it from coming back.

export const WIDE_TABLE_RULE = 'wide-table';
export const WIDE_TABLE_MIN_WIDTH = 1024;
export const WIDE_TABLE_TITLE = 'A table scrolls sideways at 1024 px or wider (product rule, not a WCAG failure)';

// The tables allowed to scroll sideways, each with its reason: { path: a RegExp source matched against the page's
// path, target: the start of the hit's target, reason }. The first sweep (2026-12-06) found none beyond the two pages
// it fixed, so the list is empty.
export const WIDE_TABLE_ALLOWED = Object.freeze([]);

// Runs in the page: the hits as [{ rule, target, detail }], none below WIDE_TABLE_MIN_WIDTH.
export function wideTableHits(minWidth) {
  const out = [];
  if (window.innerWidth < minWidth) return out;
  const shown = el => {
    for (let e = el; e && e.nodeType === 1; e = e.parentElement) {
      const cs = getComputedStyle(e);
      if (cs.display === 'none' || cs.visibility === 'hidden') return false;
    }
    return el.getClientRects().length > 0;
  };
  const describe = el => {
    const table = el.matches('table') ? el : el.querySelector('table');
    const caption = table && table.querySelector('caption');
    const name = (table && (table.getAttribute('aria-label') || (caption && caption.textContent))) || '';
    return 'table "' + name.trim().replace(/\s+/g, ' ').slice(0, 60) + '"';
  };
  for (const el of document.querySelectorAll('body *')) {
    if (!el.matches('table') && !el.querySelector('table')) continue;
    const cs = getComputedStyle(el);
    if (cs.overflowX !== 'auto' && cs.overflowX !== 'scroll') continue;
    if (!shown(el) || el.scrollWidth <= el.clientWidth + 1) continue;
    out.push({ rule: 'wide-table', target: describe(el), detail: 'product rule, not a WCAG failure: ' + el.scrollWidth + ' px of table in ' + el.clientWidth + ' px at ' + window.innerWidth + ' px wide' });
  }
  return out;
}

// The page source of the check, for Runtime.evaluate or page.evaluate: it evaluates to the hits as JSON.
export function wideTableSource() {
  return `JSON.stringify((${wideTableHits.toString()})(${WIDE_TABLE_MIN_WIDTH}))`;
}

// Whether the allowance list names a hit on the page at this path.
export function allowedWideTable(pathname, target, allowed = WIDE_TABLE_ALLOWED) {
  return allowed.some(a => new RegExp(a.path).test(pathname) && String(target).startsWith(a.target));
}
