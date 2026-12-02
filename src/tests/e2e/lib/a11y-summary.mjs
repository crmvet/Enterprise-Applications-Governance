// The accessibility check at the end of each step (lib/a11y.ts), the parts that need no browser: the switch, the notes
// a step leaves, how the reporter counts them, the lines run.mjs prints, the test page of the collector's self check and
// how the global setup judges it. A plain module, so the suite's offline check (tools/check-suite.mjs) checks it without
// a browser or a server.
//
// The two rules (WCAG 2.2 SC 2.5.3 label in name, SC 2.5.8 target size) are the web app's own module,
// ui/harness/scripts/a11y-rules.mjs, which scripts/a11y.mjs runs too: one rule set for the sweep and the suite.
import { RULE_TITLES } from '../../../ui/harness/scripts/a11y-rules.mjs';

export { RULE_TITLES };

// Whether the step end check runs when E2E_A11Y is not set. On since the web app's sweep fixed every hit it found (wave
// 7); E2E_A11Y=0 turns it off for one run.
export const A11Y_STEP_END_DEFAULT = true;

// E2E_A11Y: 1, true, yes or on turns the check on; 0, false, no or off turns it off; anything else keeps the default.
export function a11yStepEndOn(value) {
  const v = String(value ?? '').trim().toLowerCase();
  if (['1', 'true', 'yes', 'on'].includes(v)) return true;
  if (['0', 'false', 'no', 'off'].includes(v)) return false;
  return A11Y_STEP_END_DEFAULT;
}

// The words run.mjs and the README use for the check.
export const A11Y_LINE_HEAD = 'Accessibility (label in name, target size)';

// The annotations a step leaves: one 'accessibility' note with the counts (JSON), and one 'accessibility issue' note
// per target found, up to MAX_LISTED per rule.
export const A11Y_NOTE = 'accessibility';
export const A11Y_ISSUE_NOTE = 'accessibility issue';
export const MAX_LISTED = 10;

// The counts of one step end, from the collector's result ({ issues: [{ rule, target, detail }], checked: { names,
// targets } }).
export function stepCounts(result) {
  const issues = Array.isArray(result?.issues) ? result.issues : [];
  return {
    labelInName: issues.filter(i => i.rule === 'label-in-name').length,
    targetSize: issues.filter(i => i.rule === 'target-size').length,
    names: Number(result?.checked?.names ?? 0) || 0,
    targets: Number(result?.checked?.targets ?? 0) || 0,
  };
}

// One line per target found, grouped by rule, at most MAX_LISTED per rule: { rule, title, count, lines }.
export function issueGroups(result) {
  const issues = Array.isArray(result?.issues) ? result.issues : [];
  return Object.keys(RULE_TITLES)
    .map(rule => {
      const hits = issues.filter(i => i.rule === rule);
      return { rule, title: RULE_TITLES[rule], count: hits.length, lines: hits.slice(0, MAX_LISTED).map(i => `${i.target}: ${i.detail}`) };
    })
    .filter(g => g.count > 0);
}

// The notes of one step end, as Playwright annotations.
export function stepNotes(result) {
  const notes = [{ type: A11Y_NOTE, description: JSON.stringify(stepCounts(result)) }];
  for (const g of issueGroups(result)) for (const line of g.lines) notes.push({ type: A11Y_ISSUE_NOTE, description: `${g.title}: ${line}` });
  return notes;
}

// A step's row in summary.json, from its annotations: null when the step end was not checked.
export function rowAccessibility(notes) {
  const counts = (notes ?? []).filter(a => a.type === A11Y_NOTE).pop();
  if (!counts) return null;
  let c;
  try {
    c = JSON.parse(counts.description ?? '');
  } catch {
    return null;
  }
  const n = v => (Number.isFinite(v) && v >= 0 ? v : 0);
  return {
    labelInName: n(c?.labelInName),
    targetSize: n(c?.targetSize),
    names: n(c?.names),
    targets: n(c?.targets),
    issues: (notes ?? []).filter(a => a.type === A11Y_ISSUE_NOTE).map(a => a.description ?? ''),
  };
}

// The totals of summary.json: the step ends checked, the issues found and the step ends with an issue, in all and per
// project. Rows written before the check existed, or by a run with the check off, count as not checked.
export function countAccessibility(steps, on) {
  const total = () => ({ stepEnds: 0, withIssues: 0, issues: 0, labelInName: 0, targetSize: 0 });
  const all = total();
  const byProject = {};
  for (const r of steps ?? []) {
    const a = r?.accessibility;
    if (!a) continue;
    const p = (byProject[r.project] ??= total());
    const issues = a.labelInName + a.targetSize;
    for (const t of [all, p]) {
      t.stepEnds++;
      t.issues += issues;
      t.labelInName += a.labelInName;
      t.targetSize += a.targetSize;
      if (issues) t.withIssues++;
    }
  }
  return { stepEndCheck: on ? 'on' : 'off', ...all, byProject };
}

const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;

// The lines run.mjs prints under the counts: one per project played with the check, or one that says it was off.
export function accessibilityLines(accessibility, projects) {
  const a = accessibility ?? { stepEndCheck: 'off', stepEnds: 0, byProject: {} };
  const names = (projects ?? []).filter(p => a.byProject?.[p]?.stepEnds);
  if (!names.length) {
    return [a.stepEndCheck === 'on'
      ? `${A11Y_LINE_HEAD}: no step end checked`
      : `${A11Y_LINE_HEAD}: not checked, the step end check is off (E2E_A11Y=1 turns it on)`];
  }
  return names.map(p => {
    const c = a.byProject[p];
    const where = c.withIssues ? ` (${c.labelInName} label in name, ${c.targetSize} target size, at ${plural(c.withIssues, 'step end', 'step ends')})` : '';
    return `${p}: ${A11Y_LINE_HEAD}: ${plural(c.issues, 'issue', 'issues')} at ${plural(c.stepEnds, 'step end', 'step ends')}${where}`;
  });
}

// The collector's self check: a page with one button that shows "Save" and is named "Store", and one 16 by 16 px link
// 2 px beside it. Both rules must find their hit, so a collector that returns nothing cannot pass the suite.
export const SELF_CHECK_PAGE = [
  '<!doctype html><html lang="en"><head><title>Self check</title></head>',
  '<body style="margin:40px;font:16px sans-serif">',
  '<div style="display:flex;gap:2px;align-items:flex-start">',
  '<button type="button" aria-label="Store" style="width:96px;height:40px">Save</button>',
  '<a href="#next" style="display:block;width:16px;height:16px;background:#1f3a5f"></a>',
  '</div></body></html>',
].join('');

// What is wrong with the self check's result: none when it holds the label in name hit on the button and the target
// size hit on the link.
export function selfCheckProblems(result) {
  if (!result || !Array.isArray(result.issues) || !result.checked) return [`the collector gave no result it could read (${JSON.stringify(result ?? null)?.slice(0, 200)})`];
  const problems = [];
  const name = result.issues.find(i => i.rule === 'label-in-name' && /Save/.test(i.detail ?? '') && /Store/.test(i.detail ?? ''));
  const size = result.issues.find(i => i.rule === 'target-size' && /^a\b/.test(i.target ?? ''));
  if (!name) problems.push('no label in name hit for the button that shows "Save" and is named "Store"');
  if (!size) problems.push('no target size hit for the 16 by 16 px link');
  return problems;
}
