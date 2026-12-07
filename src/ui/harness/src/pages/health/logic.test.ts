// The health board's logic (wave 8, W8-05): the status words, icons and colors and their contrast, the cell names
// against the label in name rule (SC 2.5.3), the threshold line, the verdict sentence, "Fix these first", the order of
// the cards at 390 px, and the map from each fix to a tool whoami can hold and a sheet or page that exists. Fictional
// fixture data (testing/healthFixture.ts).
import assert from 'node:assert/strict';
// The harness has no Node type package (its code runs in the browser); the test runs on Node, from the harness folder.
// @ts-expect-error node:fs has no type declarations here
import fs from 'node:fs';
import { test } from 'node:test';
import catalog from '../../../../../mcp/contracts/tools.json';
import policy from '../../../../../mcp/contracts/tool-policy.seed.json';
import { labelInName } from '../../../scripts/a11y-rules.mjs';
import { appHref, parseAppPath } from '../../app/routes';
import { contrast } from '../../components/charts/geometry';
import type { HealthCell, HealthFixKey, HealthItem, HealthSignal } from '../../data/contracts';
import { WRITE_TOOLS } from '../../data/contracts';
import { health } from '../../theme';
import { HEALTH_PORTFOLIOS, HEALTH_ROWS, HEALTH_SIGNALS, LEAVER_ITEM, REVIEW_ITEM, healthFixture } from '../../testing/healthFixture';
import {
  GONE_TEXT,
  keepGone,
  ageText,
  cardOrder,
  cardSignals,
  cellName,
  cellOf,
  FIX_MAP,
  gridSections,
  linkRoute,
  pendingText,
  reddestLines,
  splitActions,
  STATUS_META,
  statusRank,
  statusWord,
  thresholdLine,
  valueText,
  verdictSentence,
  whoCanText,
} from './logic';

const sig = (key: string) => HEALTH_SIGNALS.find(s => s.key === key) as HealthSignal;
const row = (name: string) => HEALTH_ROWS.find(r => r.name === name)!;

test('every status has a word and an icon of its own shape, never color alone', () => {
  assert.equal(statusWord('green'), 'Green');
  assert.equal(statusWord('yellow'), 'Yellow');
  assert.equal(statusWord('red'), 'Red');
  assert.equal(statusWord('grey'), 'No threshold');
  assert.equal(statusWord('estate-only'), 'Estate only');
  assert.deepEqual(Object.values(STATUS_META).map(m => m.icon), ['CircleCheck', 'TriangleAlert', 'OctagonAlert', 'CircleDashed', 'Minus']);
  assert.equal(new Set(Object.values(STATUS_META).map(m => m.word)).size, 5);
  // Yellow is a pair of its own, never Fluent's warning orange.
  assert.equal(STATUS_META.yellow.fg, '#7a5c00');
  assert.notEqual(STATUS_META.yellow.fg.toLowerCase(), '#bc4b09');
  assert.ok(statusRank('red') < statusRank('yellow') && statusRank('yellow') < statusRank('green'));
});

test('each status pair keeps 4.5 to 1 for its text and 3 to 1 for its icon, and the CSS tokens hold the same colors', () => {
  for (const [name, pair] of Object.entries(health)) {
    assert.ok(contrast(pair.fg, pair.bg) >= 4.5, `${name}: ${pair.fg} on ${pair.bg} reads ${contrast(pair.fg, pair.bg).toFixed(2)} to 1`);
    assert.ok(contrast(pair.fg, '#ffffff') >= 3, `${name} icon on white`);
    // Navy text sits on every soft background too (the value in a cell).
    assert.ok(contrast('#0a2a4a', pair.bg) >= 4.5, `navy on ${pair.bg}`);
  }
  const css = fs.readFileSync('src/styles/globals.css', 'utf8');
  assert.match(css, /--caution: #7a5c00;/);
  assert.match(css, /--caution-soft: #fff8db;/);
  assert.match(css, /--success: #107c10;/);
  assert.match(css, /--danger: #b10e1c;/);
});

test('a cell shows its value as the signal counts it, and its name starts with what it shows', () => {
  const estate = row('Estate');
  const coverage = cellOf(estate, 'owner-coverage')!;
  assert.equal(valueText(coverage, sig('owner-coverage')), '88%');
  assert.equal(cellName(coverage, sig('owner-coverage'), estate), '88%, Yellow: Owner coverage, Estate, up 7 points since the window before');
  const reviews = cellOf(row('Customer services'), 'reviews-overdue')!;
  assert.equal(cellName(reviews, sig('reviews-overdue'), row('Customer services')), '2, Yellow: Overdue reviews, Customer services');
  const estateOnly = cellOf(row('Field operations'), 'share-registered')!;
  assert.equal(valueText(estateOnly, sig('share-registered')), '');
  assert.equal(cellName(estateOnly, sig('share-registered'), row('Field operations')), 'Estate only: Unregistered apps, Field operations');
  // Label in name (SC 2.5.3): the visible value and word, in order, are in the name.
  for (const r of HEALTH_ROWS) {
    for (const c of r.cells) {
      const visible = `${valueText(c, sig(c.signal))} ${STATUS_META[c.status].word}`;
      assert.notEqual(labelInName(visible, cellName(c, sig(c.signal), r)), false, `${r.name} ${c.signal}`);
    }
  }
  const red: HealthCell = { ...reviews, value: 2, count: 2, status: 'red' };
  assert.equal(cellName(red, sig('reviews-overdue'), row('Customer services')), '2, Red: Overdue reviews, Customer services');
});

test('the threshold line names both bounds and where each comes from, and says when no red is configured', () => {
  assert.equal(thresholdLine(sig('owners-leaving')), 'Green at 0, from the health-thresholds setting. Red from 1, from the health-thresholds setting.');
  assert.equal(thresholdLine(sig('owner-coverage')), 'Green at 95% or more, the measure target, from the measure-targets setting. Red below 75%, from the health-thresholds setting.');
  const onlyGreen: HealthSignal = { ...sig('documents-current'), thresholds: { green: 90, red: null, greenSource: 'measure-targets', redSource: null } };
  assert.match(thresholdLine(onlyGreen), /No red threshold is configured, so this signal is never red\.$/);
  const none: HealthSignal = { ...sig('deputies'), thresholds: { green: null, red: null, greenSource: null, redSource: null } };
  assert.equal(thresholdLine(none), 'No green threshold is configured. No red threshold is configured, so this signal is never red.');
});

test('the verdict line counts the portfolios and teams by status and words the estate separately', () => {
  const v = healthFixture().verdict;
  assert.equal(verdictSentence(v), 'Estate yellow. Portfolios: 1 green, 4 yellow, 1 red. Teams: 2 green, 2 yellow.');
  assert.equal(verdictSentence({ ...v, sentence: '' }), 'Estate yellow. Portfolios: 1 green, 4 yellow, 1 red. Teams: 2 green, 2 yellow.');
  assert.equal(verdictSentence({ estate: 'grey', portfolios: { green: 0, yellow: 0, red: 0, grey: 2 }, teams: { green: 0, yellow: 0, red: 0, grey: 0 }, sentence: '' }), 'Estate: no threshold is configured. Portfolios: 2 with no threshold.');
});

test('Fix these first keeps the server\'s order, at most five, each with its age and its row', () => {
  const many = { reddest: Array.from({ length: 7 }, (_, i) => ({ ...healthFixture().reddest[0], id: `id-${i}` })) };
  assert.equal(reddestLines(many).length, 5);
  const lines = reddestLines(healthFixture());
  assert.deepEqual(lines.map(l => l.status), ['red', 'yellow']);
  assert.equal(lines[0].label, 'Travel Requests: no business owner since Natalie Brooks left');
  assert.equal(lines[0].age, '29 days');
  assert.equal(lines[0].where, 'People and workplace, owners leaving');
  assert.equal(ageText({ ageDays: 1, ageUnit: 'days' }), '1 day');
  assert.equal(ageText({ ageDays: 5, ageUnit: 'hours' }), '5 hours');
  assert.equal(ageText({ ageDays: null }), '');
});

test('at 390 px the estate comes first, then the portfolios in the tree order, then the teams; red and yellow first in a card', () => {
  const shuffled = [HEALTH_ROWS[8], HEALTH_ROWS[2], HEALTH_ROWS[0], HEALTH_ROWS[3], HEALTH_ROWS[7], HEALTH_ROWS[1]];
  assert.deepEqual(cardOrder(shuffled).map(r => r.name), ['Estate', 'Finance', 'Accounts payable', 'Field operations', 'Service Desk', 'Field Apps Support']);
  assert.deepEqual(cardOrder(HEALTH_ROWS).map(r => r.kind), ['estate', 'portfolio', 'portfolio', 'portfolio', 'portfolio', 'portfolio', 'portfolio', 'team', 'team', 'team', 'team']);
  const people = cardSignals(row('People and workplace'));
  assert.deepEqual(people.shown.map(c => c.status), ['red', 'yellow', 'yellow', 'yellow']);
  assert.equal(people.shown[0].signal, 'owners-leaving');
  assert.equal(people.summary, '3 signals green, 2 estate only');
  assert.equal(cardSignals(row('Platform Team')).shown.length, 0);
  const { main, teams } = gridSections(HEALTH_ROWS);
  assert.equal(main[0].kind, 'estate');
  assert.equal(teams.length, 4);
  assert.equal(row('Accounts payable').depth, 1);
});

test('an item shows the fixes whoami gives the person, names who can act otherwise, and a pending decision instead of a fix', () => {
  const owner = splitActions(LEAVER_ITEM, t => t === 'propose_owner_change');
  assert.equal(owner.mine.length, 1);
  const pmo = splitActions(LEAVER_ITEM, () => false);
  assert.equal(pmo.mine.length, 0);
  assert.match(whoCanText(pmo.others), /^An application owner, an AI lead, a platform admin/);
  assert.equal(pendingText(REVIEW_ITEM), 'DEC-0142, waiting for approval');
  assert.equal(pendingText(LEAVER_ITEM), null);
  const noWords: HealthItem = { ...REVIEW_ITEM, pending: { decisionId: 'x', decisionNumber: 'DEC-0150', words: '' } };
  assert.equal(pendingText(noWords), 'DEC-0150, waiting for approval');
});

test('each fix names a write tool a person can hold under the Tool Policy, and a sheet or a page that exists', () => {
  const tools = new Set((catalog.tools as { name: string }[]).map(t => t.name));
  const rows = (policy as { rows: { toolKey: string; allowedRoleKeys: string[] }[] }).rows;
  const keys: HealthFixKey[] = ['assign-holder', 'name-deputy', 'name-successor', 'confirm-leave', 'propose-outcome', 'complete-review', 'ask-again', 'link-document', 'confirm-document', 'claim', 'dismiss', 'run-gap-check', 'correct-deployment', 'propose-exception', 'record-signal-decision', 'hand-off', 'ask-for-fix'];
  assert.deepEqual(Object.keys(FIX_MAP).sort(), [...keys].sort());
  for (const [key, fix] of Object.entries(FIX_MAP)) {
    assert.ok(tools.has(fix.tool), `${key}: ${fix.tool} is a tool`);
    assert.ok((WRITE_TOOLS as readonly string[]).includes(fix.tool), `${key}: ${fix.tool} is a write tool the action sheet knows`);
    assert.ok((rows.find(r => r.toolKey === fix.tool)?.allowedRoleKeys.length ?? 0) > 0, `${key}: some role may call ${fix.tool}`);
    assert.ok(fix.sheet || fix.page, key);
    if (fix.sheet) {
      const source = fs.readFileSync(`src/pages/${fix.sheet.module}`, 'utf8');
      assert.match(source, new RegExp(`export function ${fix.sheet.name}\\b`), `${key}: ${fix.sheet.module} exports ${fix.sheet.name}`);
    }
    // The review's page is a record page (/app/records/review/<id>); the others are list pages.
    if (fix.page && fix.page !== 'review') assert.notEqual(parseAppPath(`/app/${fix.page}`, '', '/app/').page, 'not-found', `${key}: ${fix.page}`);
  }
  // The page a fix links to is a page of the routes.
  assert.equal(appHref({ page: 'review', id: '00000000-0000-4000-8000-000000005310' }, '/app/'), '/app/records/review/00000000-0000-4000-8000-000000005310');
});

test('the links the server gives open pages of the routes, and an unknown one gives no link', () => {
  for (const s of HEALTH_SIGNALS) assert.notEqual(linkRoute(s.link), null, s.link);
  assert.deepEqual(linkRoute('/app/reviews?state=overdue'), { page: 'reviews', state: 'overdue' });
  assert.equal(linkRoute('/app/no-such-page'), null);
  assert.equal(linkRoute('https://example.org/app/owners'), null);
  assert.equal(linkRoute(null), null);
  assert.equal(healthFixture().portfolio, null);
  assert.ok(HEALTH_PORTFOLIOS.people);
});

// Wave 8 review, round 2: an item a fix took off the list stays in the open panel, after those listed now, so the
// sheet's follow-up inside its fix is not unmounted by the re-read.
test('an item the re-read no longer lists is kept, after the items listed now', () => {
  const a = { id: 'a' }, b = { id: 'b' }, c = { id: 'c' };
  assert.deepEqual(keepGone([a, b], [b, c]).map(i => i.id), ['b', 'c', 'a']);
  assert.deepEqual(keepGone([], [a]).map(i => i.id), ['a']);
  assert.deepEqual(keepGone([a], []).map(i => i.id), ['a']);
  assert.match(GONE_TEXT, /^No longer on this list/);
});
