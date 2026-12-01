// The words the intake list writes for a draft's age, "Draft. Last saved <words>.", as the web app writes them
// (ui/harness/src/pages/intake/ListPage.tsx): "today", "1 day ago", or "N days ago". A plain module, so the suite's
// offline check (tools/check-suite.mjs) can check it without a browser, and S-20.1 builds its expected line from it.

// The words for a draft saved n whole days before today (n is 0 or more).
export function savedWords(n) {
  if (n === 0) return 'today';
  if (n === 1) return '1 day ago';
  return `${n} days ago`;
}
