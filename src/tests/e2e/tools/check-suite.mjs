#!/usr/bin/env node
// The suite check: the end-to-end specs match the presenter scripts, without a browser, a server or a package.
// 1. Every scenario of src/demo/kit/scenarios.json has its spec (spec) and its presenter script (script), and every
//    spec in specs/ is one the scenario file names.
// 2. Each spec's scenario() names the scenario's ID and the title scenarios.json gives it.
// 3. Each spec has one step() per step of the presenter script ("### S-03.2 Title"), with the same ID and title, in the
//    same order, and no other step.
// 4. Every step ID appears once in the whole suite.
// 5. No spec throws for a state an earlier step or the demo director makes ("did not run on this store", "(the
//    director submits it)"): such a step calls demo.missing() and returns, so a read-only run skips it.
// 6. savedWords (lib/saved-words.mjs), from which S-20.1 builds "Draft. Last saved ...", gives "today", "1 day ago",
//    "2 days ago" and "3 days ago" for 0 to 3 days, as the web app's intake list writes them. No proof run can show
//    the words for 2 or 3 days: the draft S-20.1 reads is saved on the day the store is made.
// 7. storeAgeOf (lib/store-age.mjs) reads the store's age from the estate's anchor: 0 on a store made today, 3 on one
//    made three days back, below 0 on one made for a later day, and none when the anchor is missing or only its
//    correction is there.
// 8. The step end accessibility check is wired: finish() (lib/demo.ts) runs the rules after the screenshot, lib/a11y.ts
//    sends the web app's own rule module (pageRulesSource('page')) to the page, the global setup runs the collector's
//    self check when the check is on, the reporter counts each step's notes, and run.mjs prints the line.
// 9. The counting of the step end check (lib/a11y-summary.mjs), on fake collector results: the notes a step leaves,
//    the row the reporter reads back, the totals per project, run.mjs's lines, the switch, and how the global setup
//    judges the self check's result.
// 10. The store's ages (lib/store-age.mjs), on a fake store reader: readStoreAges reads the estate's and the director's
//    rows' ages on a store made today and one made 3 days ago, and says why when a read fails or the draft is missing;
//    ageProblems stops a run whose expected age (run.mjs --made-days-ago) either age does not match, and no run that
//    names none; expectedAgeOf takes 0 to 3 only. The global setup reads both ages and stops on ageProblems, the
//    reporter copies them into summary.json, and run.mjs passes --made-days-ago on and prints the ages.
//
// Usage: node tools/check-suite.mjs     Exit code: 0 clean, 1 problems found, 2 setup error.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { savedWords } from '../lib/saved-words.mjs';
import { ageLine, ageProblems, DIRECTOR_DRAFT, ESTATE_ANCHOR, expectedAgeOf, readStoreAges, storeAgeOf } from '../lib/store-age.mjs';
import {
  A11Y_STEP_END_DEFAULT, accessibilityLines, a11yStepEndOn, countAccessibility, MAX_LISTED, rowAccessibility, selfCheckProblems,
  SELF_CHECK_PAGE, stepNotes,
} from '../lib/a11y-summary.mjs';

const E2E = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SRC = path.resolve(E2E, '..', '..');
const SCENARIOS = path.join(SRC, 'demo', 'kit', 'scenarios.json');

let catalog;
try {
  catalog = JSON.parse(fs.readFileSync(SCENARIOS, 'utf8'));
} catch (e) {
  console.error(`Suite check: cannot read ${SCENARIOS}: ${e.message}`);
  process.exit(2);
}

const problems = [];
const seen = new Map();
let steps = 0;
// A string literal in single quotes, with \' inside.
const literal = "'((?:[^'\\\\]|\\\\.)*)'";
const unquote = s => s.replace(/\\(.)/g, '$1');

const named = new Set();
for (const s of catalog.scenarios ?? []) {
  if (!s.spec) {
    problems.push(`${s.id}: scenarios.json names no spec`);
    continue;
  }
  named.add(path.basename(s.spec));
  const specFile = path.join(E2E, s.spec);
  const scriptFile = path.join(SRC, String(s.script ?? '').replace(/^src\//, ''));
  if (!fs.existsSync(specFile)) {
    problems.push(`${s.id}: no spec ${s.spec}`);
    continue;
  }
  if (!s.script || !fs.existsSync(scriptFile)) {
    problems.push(`${s.id}: no presenter script ${s.script}`);
    continue;
  }
  if (path.basename(s.spec, '.spec.ts') !== path.basename(scriptFile, '.md')) problems.push(`${s.id}: the spec ${path.basename(s.spec)} is not named after the script ${path.basename(scriptFile)}`);
  const spec = fs.readFileSync(specFile, 'utf8');
  const script = fs.readFileSync(scriptFile, 'utf8');

  const head = new RegExp(`scenario\\(${literal},\\s*${literal}`).exec(spec);
  if (!head) problems.push(`${s.spec}: no scenario('${s.id}', ...) call`);
  else {
    if (unquote(head[1]) !== s.id) problems.push(`${s.spec}: scenario('${unquote(head[1])}'), expected '${s.id}'`);
    if (unquote(head[2]) !== s.title) problems.push(`${s.spec}: the scenario title "${unquote(head[2])}" is not the catalog's "${s.title}"`);
  }

  const want = [...script.matchAll(/^### (S-\d\d\.\d+) (.+?)\s*$/gm)].map(m => ({ id: m[1], title: m[2] }));
  // step('S-03.2 Title', async ({ demo }) => ...) or step("S-03.2 Title with an apostrophe", ...): the ID, a space, the title.
  const have = [...spec.matchAll(new RegExp(`step\\((?:${literal}|"((?:[^"\\\\]|\\\\.)*)"),\\s*async`, 'g'))].map(m => {
    const full = unquote(m[1] ?? m[2]);
    const space = full.indexOf(' ');
    return { id: space < 0 ? full : full.slice(0, space), title: space < 0 ? '' : full.slice(space + 1) };
  });
  if (!want.length) problems.push(`${s.script}: no "### ${s.id}.N" step headings`);
  const n = Math.max(want.length, have.length);
  for (let i = 0; i < n; i++) {
    const w = want[i];
    const h = have[i];
    if (!h) problems.push(`${s.spec}: no test for ${w.id} "${w.title}"`);
    else if (!w) problems.push(`${s.spec}: ${h.id} is not a step of the presenter script`);
    else if (w.id !== h.id) problems.push(`${s.spec}: test ${i + 1} is ${h.id}, the script's step ${i + 1} is ${w.id}`);
    else if (w.title !== h.title) problems.push(`${s.spec}: ${h.id} is titled "${h.title}", the script says "${w.title}"`);
  }
  for (const h of have) {
    if (seen.has(h.id)) problems.push(`${h.id} is a test in both ${seen.get(h.id)} and ${s.spec}`);
    seen.set(h.id, s.spec);
  }
  steps += want.length;
}
for (const f of fs.readdirSync(path.join(E2E, 'specs'))) {
  if (f.endsWith('.spec.ts') && !named.has(f)) problems.push(`specs/${f} is not named in scenarios.json`);
}

// 5. A state an earlier step or the director makes is missing: demo.missing(), never a thrown error.
const RAW_THROW = /throw new Error\([^;]*?(did not run on this store|\(the director submits it\))/g;
for (const f of fs.readdirSync(path.join(E2E, 'specs')).filter(f => f.endsWith('.spec.ts')).sort()) {
  const text = fs.readFileSync(path.join(E2E, 'specs', f), 'utf8');
  for (const m of text.matchAll(RAW_THROW)) {
    const line = text.slice(0, m.index).split('\n').length;
    problems.push(`specs/${f}:${line}: a thrown error says "${m[1]}": call demo.missing() and return instead`);
  }
}

// 6. The draft's age in words, as the web app's intake list writes them.
const SAVED = ['today', '1 day ago', '2 days ago', '3 days ago'];
SAVED.forEach((want, n) => {
  if (savedWords(n) !== want) problems.push(`lib/saved-words.mjs: savedWords(${n}) gives "${savedWords(n)}", expected "${want}"`);
});
const LIST_PAGE = path.join(SRC, 'ui', 'harness', 'src', 'pages', 'intake', 'ListPage.tsx');
let listPage = '';
try {
  listPage = fs.readFileSync(LIST_PAGE, 'utf8');
} catch {
  listPage = '';
}
if (!/Last saved \$\{[^\n]*'today'[^\n]*'1 day ago'[^\n]*\$\{\w+\} days ago/.test(listPage)) {
  problems.push(`${path.relative(SRC, LIST_PAGE).split(path.sep).join('/')} no longer writes "Last saved today", "1 day ago" or "N days ago" as lib/saved-words.mjs does: bring the two together`);
}

// 7. The store's age from the anchor, on records shaped as get_deployments returns them (fictional IDs).
const anchorOn = finishedOn => ({ applicationName: ESTATE_ANCHOR.applicationName, artifactVersion: ESTATE_ANCHOR.artifactVersion, targetLabel: ESTATE_ANCHOR.targetLabel, finishedOn, correctsRecordId: null });
const other = { applicationName: ESTATE_ANCHOR.applicationName, artifactVersion: '1.12.0', targetLabel: ESTATE_ANCHOR.targetLabel, finishedOn: '2026-10-01T09:00:00Z', correctsRecordId: null };
const correction = { ...anchorOn('2026-11-20T09:00:00Z'), correctsRecordId: '00000000-0000-4000-8000-00000000ffff' };
const AGES = [
  ['a store made today (the engine\'s seven-digit fraction)', [other, anchorOn('2026-11-25T09:30:00.1234567Z')], '2026-12-01', '2026-12-01', 0],
  ['a store made three days back, across a month end', [anchorOn('2026-11-22T09:30:00Z'), other], '2026-12-01', '2026-11-28', 3],
  ['a store made three days back, across a year end', [anchorOn('2026-12-28')], '2027-01-06', '2027-01-03', 3],
  ['a store made for a later demo day', [anchorOn('2026-11-28T09:30:00Z')], '2026-12-01', '2026-12-04', -3],
  ['a store with only a correction of the anchor', [correction, other], '2026-12-01', null, null],
  ['a store without the anchor', [], '2026-12-01', null, null],
];
for (const [what, records, today, wantDay, wantDays] of AGES) {
  const got = storeAgeOf(records, today);
  if (got.estateDay !== wantDay || got.days !== wantDays) problems.push(`lib/store-age.mjs: ${what}: storeAgeOf gives ${JSON.stringify(got)}, expected estate day ${wantDay} and ${wantDays} days`);
  if (wantDay === null && !got.why) problems.push(`lib/store-age.mjs: ${what}: storeAgeOf gives no reason`);
}

// 8. The step end accessibility check is wired.
const readLib = name => {
  try {
    return fs.readFileSync(path.join(E2E, name), 'utf8');
  } catch {
    return '';
  }
};
const demoTs = readLib('lib/demo.ts').replace(/\r\n/g, '\n');
const bodyOf = head => new RegExp(`\\n  ${head} \\{\\n([\\s\\S]*?)\\n  \\}\\n`).exec(demoTs)?.[1] ?? '';
const finishBody = bodyOf('async finish\\(\\)');
const shotAt = finishBody.indexOf('await this.shot()');
const a11yAt = finishBody.indexOf('await this.accessibility()');
if (!finishBody) problems.push('lib/demo.ts: no finish() found');
else if (a11yAt < 0) problems.push('lib/demo.ts: finish() does not call this.accessibility(), the step end accessibility check');
else if (shotAt < 0 || a11yAt < shotAt) problems.push('lib/demo.ts: finish() calls this.accessibility() before the step screenshot (this.shot()); it runs after it');
const a11yBody = bodyOf('private async accessibility\\(\\)');
if (!/if \(!a11yOn\) return;/.test(a11yBody) || !/collect\(this\.page\)/.test(a11yBody) || !/stepNotes\(result\)/.test(a11yBody) || !/this\.check\(false, g\.title/.test(a11yBody)) {
  problems.push('lib/demo.ts: accessibility() must run collect(this.page) when the check is on, record stepNotes(result) and make one failed check per rule with a hit');
}
const a11yTs = readLib('lib/a11y.ts');
if (!/import \{ pageRulesSource \} from '\.\.\/\.\.\/\.\.\/ui\/harness\/scripts\/a11y-rules\.mjs'/.test(a11yTs) || !/pageRulesSource\('page'\)/.test(a11yTs)) {
  problems.push("lib/a11y.ts: the collector must run the web app's rule module, pageRulesSource('page') from ui/harness/scripts/a11y-rules.mjs");
}
if (!/page\.setContent\(SELF_CHECK_PAGE\)/.test(a11yTs) || !/selfCheckProblems\(/.test(a11yTs)) {
  problems.push('lib/a11y.ts: collectorSelfCheck() must run the collector on SELF_CHECK_PAGE and judge it with selfCheckProblems()');
}
if (!/if \(a11yOn\) problems\.push\(\.\.\.\(await collectorSelfCheck\(\)\)\);/.test(readLib('lib/global-setup.ts'))) {
  problems.push('lib/global-setup.ts: the setup must run collectorSelfCheck() when the check is on and stop on its problems');
}
const reporterTs = readLib('lib/summary-reporter.ts');
if (!/accessibility: rowAccessibility\(notes\)/.test(reporterTs) || !/accessibility: countAccessibility\(steps,/.test(reporterTs)) {
  problems.push('lib/summary-reporter.ts: each row must read rowAccessibility(notes) and the summary countAccessibility(steps, ...)');
}
if (!/accessibilityLines\(summary\.accessibility, played\)/.test(readLib('run.mjs'))) {
  problems.push('run.mjs: the closing lines must print accessibilityLines(summary.accessibility, played)');
}

// 9. The counting of the step end check, on fake collector results (fictional targets).
const a11yProblem = what => problems.push(`lib/a11y-summary.mjs: ${what}`);
const fakeResult = (names, sizes) => ({
  issues: [
    ...Array.from({ length: names }, (_, i) => ({ rule: 'label-in-name', target: `button "Save ${i}"`, detail: `shows "Save ${i}" but is named "Store ${i}"` })),
    ...Array.from({ length: sizes }, (_, i) => ({ rule: 'target-size', target: `a "Go ${i}"`, detail: '16 by 16 px, 3 px from its centre to button "Save"' })),
  ],
  checked: { names: 40, targets: 120 },
});
const asRow = (project, result) => ({ project, accessibility: result === null ? null : rowAccessibility(stepNotes(result)) });
const clean = rowAccessibility(stepNotes(fakeResult(0, 0)));
if (JSON.stringify(clean) !== JSON.stringify({ labelInName: 0, targetSize: 0, names: 40, targets: 120, issues: [] })) a11yProblem(`a clean step end reads back as ${JSON.stringify(clean)}`);
const many = rowAccessibility(stepNotes(fakeResult(12, 2)));
if (many?.labelInName !== 12 || many?.targetSize !== 2 || many?.issues.length !== MAX_LISTED + 2) {
  a11yProblem(`12 label in name and 2 target size hits read back as ${JSON.stringify(many && { ...many, issues: many.issues.length })}, expected 12, 2 and ${MAX_LISTED + 2} listed`);
} else if (!many.issues[0].startsWith('WCAG 2.5.3 label in name: button "Save 0"') || !many.issues[MAX_LISTED].startsWith('WCAG 2.5.8 target size: a "Go 0"')) {
  a11yProblem(`the listed targets do not name their rule first: ${many.issues[0]} / ${many.issues[MAX_LISTED]}`);
}
if (rowAccessibility([{ type: 'note', description: 'x' }]) !== null) a11yProblem('a step without the check does not read as null');
const fakeSteps = [
  asRow('desktop-1280', fakeResult(0, 0)), asRow('desktop-1280', fakeResult(2, 1)), asRow('desktop-1280', null),
  asRow('phone-390', fakeResult(0, 0)), asRow('phone-390', fakeResult(0, 0)), { project: 'phone-390' },
];
const totals = countAccessibility(fakeSteps, true);
const wantTotals = {
  stepEndCheck: 'on', stepEnds: 4, withIssues: 1, issues: 3, labelInName: 2, targetSize: 1,
  byProject: {
    'desktop-1280': { stepEnds: 2, withIssues: 1, issues: 3, labelInName: 2, targetSize: 1 },
    'phone-390': { stepEnds: 2, withIssues: 0, issues: 0, labelInName: 0, targetSize: 0 },
  },
};
if (JSON.stringify(totals) !== JSON.stringify(wantTotals)) a11yProblem(`countAccessibility gives ${JSON.stringify(totals)}, expected ${JSON.stringify(wantTotals)}`);
const lines = accessibilityLines(totals, ['desktop-1280', 'phone-390']);
const wantLines = [
  'desktop-1280: Accessibility (label in name, target size): 3 issues at 2 step ends (2 label in name, 1 target size, at 1 step end)',
  'phone-390: Accessibility (label in name, target size): 0 issues at 2 step ends',
];
if (JSON.stringify(lines) !== JSON.stringify(wantLines)) a11yProblem(`accessibilityLines gives ${JSON.stringify(lines)}`);
const offLines = accessibilityLines(countAccessibility([{ project: 'desktop-1280', accessibility: null }], false), ['desktop-1280']);
if (offLines.length !== 1 || !/not checked, the step end check is off/.test(offLines[0])) a11yProblem(`with the check off accessibilityLines gives ${JSON.stringify(offLines)}`);
for (const [value, on] of [['1', true], ['on', true], ['0', false], ['off', false], ['', A11Y_STEP_END_DEFAULT], [undefined, A11Y_STEP_END_DEFAULT]]) {
  if (a11yStepEndOn(value) !== on) a11yProblem(`a11yStepEndOn(${JSON.stringify(value)}) gives ${a11yStepEndOn(value)}, expected ${on}`);
}
if (!/aria-label="Store"[^>]*>Save<\/button>/.test(SELF_CHECK_PAGE) || !/width:16px;height:16px/.test(SELF_CHECK_PAGE)) {
  a11yProblem('SELF_CHECK_PAGE no longer holds the button that shows "Save" named "Store" and the 16 by 16 px link');
}
const selfHit = {
  issues: [
    { rule: 'label-in-name', target: 'button "Store"', detail: 'shows "Save" but is named "Store"' },
    { rule: 'target-size', target: 'a', detail: '16 by 16 px, 2 px from its centre to button "Store"' },
  ],
  checked: { names: 1, targets: 2 },
};
if (selfCheckProblems(selfHit).length) a11yProblem(`the self check fails a result with both hits: ${selfCheckProblems(selfHit).join('; ')}`);
for (const [what, result] of [
  ['an empty result', { issues: [], checked: { names: 0, targets: 0 } }],
  ['the label in name hit alone', { ...selfHit, issues: [selfHit.issues[0]] }],
  ['the target size hit alone', { ...selfHit, issues: [selfHit.issues[1]] }],
  ['no result', undefined],
]) {
  if (!selfCheckProblems(result).length) a11yProblem(`the self check passes ${what}`);
}

// 10. The store's ages, on a fake store reader (fictional rows). A stamp at local noon reads as its own local day.
const ageProblem = what => problems.push(`lib/store-age.mjs: ${what}`);
const noonOf = (d, back) => {
  const [y, m, dd] = d.split('-').map(Number);
  return new Date(y, m - 1, dd - back, 12).toISOString();
};
const fakeStore = (today, estateBack, draftBack, o = {}) => ({
  deployments: async () => {
    if (o.deploymentsThrow) throw new Error('get_deployments answered 503 unavailable');
    const finished = new Date(Date.parse(`${today}T09:30:00Z`) - (estateBack + ESTATE_ANCHOR.daysBeforeEstateDay) * 86400000).toISOString();
    return [anchorOn(finished), other];
  },
  drafts: async () => (o.noDraft ? [] : [{ title: 'Another draft', performedBy: { stampedOn: noonOf(today, 0) } }, { title: DIRECTOR_DRAFT.title, performedBy: { stampedOn: noonOf(today, draftBack) } }]),
});
const TODAY = '2026-12-02';
const READS = [
  ['a store made today', fakeStore(TODAY, 0, 0), 0, 0, 0],
  ['a store made 3 days ago', fakeStore(TODAY, 3, 3), 3, 3, 0],
  ["a store whose estate was moved 3 days back but whose director ran today (--demo-day)", fakeStore(TODAY, 3, 0), 3, 0, 0],
  ['a store whose anchor cannot be read', fakeStore(TODAY, 3, 3, { deploymentsThrow: true }), null, 3, 1],
  ["a store without the director's draft", fakeStore(TODAY, 0, 0, { noDraft: true }), 0, null, 1],
];
const read = {};
for (const [what, reader, estate, director, whys] of READS) {
  const got = await readStoreAges(reader, TODAY);
  read[what] = got;
  if (got.estateDays !== estate || got.directorDays !== director || got.why.length !== whys) {
    ageProblem(`${what}: readStoreAges gives ${JSON.stringify(got)}, expected estate ${estate}, director ${director} and ${whys} reasons`);
  }
}
const fresh = read['a store made today'];
const aged = read['a store made 3 days ago'];
const mixed = read["a store whose estate was moved 3 days back but whose director ran today (--demo-day)"];
for (const [what, expected, ages, want] of [
  ['no expected age on an aged store', null, aged, 0],
  ['--made-days-ago 3 on a store made 3 days ago', 3, aged, 0],
  ['--made-days-ago 0 on a fresh store', 0, fresh, 0],
  ['--made-days-ago 3 on a fresh store', 3, fresh, 2],
  ['--made-days-ago 0 on a store made 3 days ago', 0, aged, 2],
  ['--made-days-ago 3 on a store whose director ran today', 3, mixed, 1],
  ["--made-days-ago 3 on a store whose anchor cannot be read", 3, read['a store whose anchor cannot be read'], 1],
]) {
  const got = ageProblems(expected, ages);
  if (got.length !== want) ageProblem(`ageProblems, ${what}: ${got.length} problems (${got.join(' ')}), expected ${want}`);
}
const mixedProblem = ageProblems(3, mixed)[0] ?? '';
if (!mixedProblem.includes(`"${DIRECTOR_DRAFT.title}" reads 0 days old`) || !mixedProblem.includes('--made-days-ago 3')) ageProblem(`ageProblems does not name the draft and its age: ${mixedProblem}`);
for (const [text, days, bad] of [['', null, false], [undefined, null, false], ['0', 0, false], ['3', 3, false], ['4', null, true], ['-1', null, true], ['1.5', null, true], ['three', null, true]]) {
  const got = expectedAgeOf(text);
  if (got.days !== days || Boolean(got.problem) !== bad) ageProblem(`expectedAgeOf(${JSON.stringify(text)}) gives ${JSON.stringify(got)}`);
}
const wantAgeLine = "Store age: the estate reads 3 days old, the director's draft 3 days old (expected 3 days)";
if (ageLine({ estateDays: 3, directorDays: 3, expectedDaysAgo: 3 }) !== wantAgeLine) ageProblem(`ageLine gives "${ageLine({ estateDays: 3, directorDays: 3, expectedDaysAgo: 3 })}"`);
if (ageLine({ estateDays: 0, directorDays: null, expectedDaysAgo: null }) !== "Store age: the estate reads 0 days old, the director's draft unknown old") ageProblem(`ageLine with no expected age gives "${ageLine({ estateDays: 0, directorDays: null, expectedDaysAgo: null })}"`);
// Wave 8 (W8-03-1): on a store more than 5 days old the 180-day configuration review is late, and the line says so.
if (!/Store age: the estate reads 6 days old, .*The 180-day configuration review is 1 day late on this store/.test(ageLine({ estateDays: 6, directorDays: 6, expectedDaysAgo: null }))) ageProblem(`ageLine on a store 6 days old does not name the late configuration review: "${ageLine({ estateDays: 6, directorDays: 6, expectedDaysAgo: null })}"`);
const setupTs = readLib('lib/global-setup.ts');
if (!/ages = await readAges\(\);/.test(setupTs) || !/problems\.push\(\.\.\.ageProblems\(env\.expectedDaysAgo, ages\)\);/.test(setupTs) || !/\.\.\.agesRecord,/.test(setupTs)) {
  problems.push('lib/global-setup.ts: the setup must read both ages (readAges), stop on ageProblems(env.expectedDaysAgo, ages) and record them in run.json');
}
if (!/estateDays: ages\?\.estateDays \?\? null,/.test(reporterTs) || !/directorDays: ages\?\.directorDays \?\? null,/.test(reporterTs)) {
  problems.push("lib/summary-reporter.ts: summary.json must copy run.json's estateDays and directorDays");
}
const runMjs = readLib('run.mjs');
if (!/E2E_MADE_DAYS_AGO: madeDaysAgo/.test(runMjs) || !/ageLine\(summary\)/.test(runMjs)) problems.push('run.mjs: --made-days-ago must reach the global setup as E2E_MADE_DAYS_AGO, and the closing lines print ageLine(summary)');

const count = (catalog.scenarios ?? []).length;
if (!problems.length) {
  console.log(`Suite check: clean. ${count} specs, ${steps} steps; every presenter step has its test, in order; no spec throws for a missing state; savedWords gives the web app's words for 0 to 3 days; storeAgeOf reads ${AGES.length} stores right; the step end accessibility check is wired and counts right (${A11Y_STEP_END_DEFAULT ? 'on' : 'off'} by default); the store's ages read right on ${READS.length} fake stores and stop a run that expects another age.`);
  process.exit(0);
}
console.log(`Suite check: ${problems.length} problem(s).`);
for (const p of problems) console.log(`  ${p}`);
process.exit(1);
