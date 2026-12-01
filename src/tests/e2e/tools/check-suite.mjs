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
//
// Usage: node tools/check-suite.mjs     Exit code: 0 clean, 1 problems found, 2 setup error.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { savedWords } from '../lib/saved-words.mjs';
import { ESTATE_ANCHOR, storeAgeOf } from '../lib/store-age.mjs';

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

const count = (catalog.scenarios ?? []).length;
if (!problems.length) {
  console.log(`Suite check: clean. ${count} specs, ${steps} steps; every presenter step has its test, in order; no spec throws for a missing state; savedWords gives the web app's words for 0 to 3 days; storeAgeOf reads ${AGES.length} stores right.`);
  process.exit(0);
}
console.log(`Suite check: ${problems.length} problem(s).`);
for (const p of problems) console.log(`  ${p}`);
process.exit(1);
