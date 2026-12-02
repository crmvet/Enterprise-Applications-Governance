// The two WCAG 2.2 rules of scripts/a11y-rules.mjs: label in name (SC 2.5.3) and target size (SC 2.5.8). The string
// and box rules run as they are; the parts that read a page run on a small fake page, built below with the same
// fields a browser gives them (computed display, visibility and overflow, and a box per element).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { Box, RuleEnv, RuleNode, RuleStyle, TargetBox } from '../../scripts/a11y-rules.mjs';
import {
  checkLabelInName,
  checkRoot,
  checkTargetSize,
  labelInName,
  pageRulesSource,
  RULE_TITLES,
  targetIssues,
  visibleText,
  words,
} from '../../scripts/a11y-rules.mjs';

// ---------- a fake page ----------

interface FakeNode extends RuleNode {
  css: Partial<RuleStyle>;
  box: Box | null;
  childNodes: FakeNode[];
  parentElement: FakeNode | null;
}

const BLOCKS = ['body', 'div', 'p', 'li', 'ul', 'section', 'nav'];

function text(value: string): FakeNode {
  return {
    nodeType: 3, nodeValue: value, parentElement: null, childNodes: [], css: {}, box: null,
    getAttribute: () => null, hasAttribute: () => false,
  };
}

// An element: its tag, its attributes (with css and box as the computed style and the box), then its children.
type Props = { css?: Partial<RuleStyle>; box?: Box; [attribute: string]: string | Partial<RuleStyle> | Box | undefined };
function h(tag: string, props: Props = {}, ...kids: (FakeNode | string)[]): FakeNode {
  const { css = {}, box, ...attrs } = props as Record<string, unknown>;
  const node: FakeNode = {
    nodeType: 1,
    tagName: tag.toUpperCase(),
    id: (attrs.id as string | undefined) ?? '',
    parentElement: null,
    childNodes: [],
    css: css as Partial<RuleStyle>,
    box: (box as Box | undefined) ?? null,
    getAttribute: name => (name in attrs ? String(attrs[name]) : null),
    hasAttribute: name => name in attrs,
  };
  for (const kid of kids) {
    const child = typeof kid === 'string' ? text(kid) : kid;
    child.parentElement = node;
    node.childNodes.push(child);
  }
  return node;
}

const box = (left: number, top: number, width: number, height: number): Box => ({ left, top, width, height });

function envOf(root: FakeNode): RuleEnv {
  const all = (r: FakeNode): FakeNode[] => r.childNodes.filter(c => c.nodeType === 1).flatMap(c => [c, ...all(c)]);
  const find = (r: FakeNode): FakeNode => (r.parentElement ? find(r.parentElement) : r);
  return {
    style: el => {
      const e = el as FakeNode;
      let visibility = 'visible';
      for (let a: FakeNode | null = e; a; a = a.parentElement) {
        if (a.css.visibility) { visibility = a.css.visibility; break; }
      }
      const display = e.css.display ?? (BLOCKS.includes(String(e.tagName).toLowerCase()) ? 'block' : 'inline');
      return { display, visibility, overflowX: e.css.overflowX ?? 'visible', overflowY: e.css.overflowY ?? 'visible', position: e.css.position ?? 'static' };
    },
    rect: el => (el as FakeNode).box ?? box(0, 0, 100, 30),
    byId: id => [find(root), ...all(find(root))].find(e => e.id === id) ?? null,
    all: r => all(r as FakeNode),
  };
}

function page(...kids: FakeNode[]): { root: FakeNode; env: RuleEnv } {
  const root = h('body', {}, ...kids);
  return { root, env: envOf(root) };
}

// ---------- label in name: the words ----------

test('words: lower case, accents dropped, parts in parentheses removed, anything else a space', () => {
  assert.deepEqual(words('Café, (draft) ÉTÉ'), ['cafe', 'ete']);
  assert.deepEqual(words('Go to S-03, then (a) (b (c)) back'), ['go', 'to', 's', '03', 'then', 'back']);
  assert.deepEqual(words(''), []);
  assert.deepEqual(words(null), []);
});

test('label in name: the menu trigger that shows More is named More pages, not Menu', () => {
  assert.equal(labelInName('More', 'Menu. Current page: Measures'), false);
  assert.equal(labelInName('More', 'More pages. Current page: Measures'), true);
  assert.equal(labelInName('More', 'More pages'), true);
});

test('label in name: the visible words are one unbroken run, so an extra word inside them fails', () => {
  assert.equal(labelInName('Open the 1 row', 'Open the 1 rows behind Owner coverage'), false);
  assert.equal(labelInName('Open the 1 row', 'Open the 1 row behind Owner coverage'), true);
  assert.equal(labelInName('S-03', 'Go to S-03, the change request'), true);
  assert.equal(labelInName('Demo Acting as Nadia', 'Demo persona switch. Acting as Nadia'), false);
  assert.equal(labelInName('Demo Acting as Nadia', 'Demo: Acting as Nadia. Persona switch'), true);
  // The words in another order are not the run.
  assert.equal(labelInName('rows behind', 'behind the rows'), false);
});

test('label in name: words in parentheses do not count, and fewer than 2 letters or digits gives no answer', () => {
  assert.equal(labelInName('NF', 'Signed in as Nadia Ferreira (NF). Account and roles'), false);
  assert.equal(labelInName('NF', 'NF: Nadia Ferreira, signed in. Account and roles'), true);
  assert.equal(labelInName('X', 'Close'), null);
  assert.equal(labelInName('', 'Close'), null);
  assert.equal(labelInName('(NF)', 'Account'), null);
  assert.equal(labelInName('→', 'Next'), null);
});

// ---------- label in name: reading the page ----------

test('visible text: hidden and clipped text is left out, aria-hidden text counts, an element that is not phrasing adds a space', () => {
  const button = h('button', { 'aria-label': 'x' },
    h('span', { 'aria-hidden': 'true' }, 'Demo'),
    h('div', { css: { display: 'block' } }, 'Acting'),
    h('span', { css: { visibility: 'hidden' } }, 'Store'),
    h('span', { box: box(0, 0, 1, 1) }, ', signed in'),
    h('span', { css: { display: 'none' } }, 'Gone'),
    ' as Nadia');
  const { env } = page(button);
  assert.equal(visibleText(button, env), 'Demo Acting as Nadia');
});

test('visible text: a phrasing element adds no space, even laid out as a flex item, so the Go there link needs one in its text', () => {
  // The Demo guide's Go there link as wave 7 first had it: the label, then the persona in a span that the link's flex
  // layout makes a block, with no space between them in the source.
  const name = 'Overview as Mateo: switches to Mateo Brandt, then opens the page';
  const joined = h('a', { href: '/x', 'aria-label': name, css: { display: 'inline-flex' } },
    'Overview', h('span', { css: { display: 'block' } }, 'as Mateo'), h('svg', { 'aria-hidden': 'true', css: { display: 'block' } }));
  const spaced = h('a', { href: '/y', 'aria-label': name, css: { display: 'inline-flex' } },
    'Overview', ' ', h('span', { css: { display: 'block' } }, 'as Mateo'), h('svg', { 'aria-hidden': 'true', css: { display: 'block' } }));
  const { root, env } = page(joined, spaced);
  assert.equal(visibleText(joined, env), 'Overviewas Mateo');
  assert.equal(visibleText(spaced, env), 'Overview as Mateo');
  const result = checkLabelInName(root, env);
  assert.equal(result.checked, 2);
  assert.deepEqual(result.issues.map(i => i.detail), [`shows "Overviewas Mateo" but is named "${name}"`]);

  // The dependency map's box: its lines are spans in a flex column, so they need spaces between them too.
  const box = (...kids: (FakeNode | string)[]) => h('a', { href: '/m', 'aria-label': 'Asset Register. Data read by. Tier 3, Live. Opens its 360.', css: { display: 'flex' } }, ...kids);
  const line = (t: string) => h('span', { css: { display: 'block' } }, t);
  const map = page(box(line('Asset Register'), line('Data read by'), line('Tier 3, Live')), box(line('Asset Register'), ' ', line('Data read by'), ' ', line('Tier 3, Live')));
  const boxes = checkLabelInName(map.root, map.env);
  assert.equal(boxes.checked, 2);
  assert.equal(boxes.issues.length, 1);
  assert.match(boxes.issues[0].detail, /^shows "Asset RegisterData read byTier 3, Live"/);
});

test('visible text: the tab text pattern (a hidden bold copy over the text) reads once', () => {
  const tab = h('button', { 'aria-label': 'More pages' },
    h('span', { css: { display: 'grid' } }, h('span', {}, 'More'), h('span', { 'aria-hidden': 'true', css: { visibility: 'hidden' } }, 'More')));
  const { root, env } = page(tab);
  assert.equal(visibleText(tab, env), 'More');
  assert.deepEqual(checkLabelInName(root, env), { issues: [], checked: 1 });
});

test('the label in name check names the control and what it shows, and reads aria-labelledby first', () => {
  const { root, env } = page(
    h('button', { 'aria-label': 'Menu. Current page: Measures' }, 'More'),
    h('a', { href: '/x', 'aria-labelledby': 'l1' }, 'Open'),
    h('span', { id: 'l1' }, 'Open the record'),
    h('button', {}, 'Save'),
  );
  const result = checkLabelInName(root, env);
  assert.equal(result.checked, 2);
  assert.equal(result.issues.length, 1);
  assert.equal(result.issues[0].rule, 'label-in-name');
  assert.match(result.issues[0].target, /^button "Menu\. Current page: Measures"$/);
  assert.equal(result.issues[0].detail, 'shows "More" but is named "Menu. Current page: Measures"');
});

test('label in name leaves out switch, checkbox and radio roles, controls inside aria-hidden or inert, and an a with no href', () => {
  const { root, env } = page(
    h('button', { role: 'switch', 'aria-label': 'Dark mode' }, 'On'),
    h('button', { role: 'checkbox', 'aria-label': 'Select row' }, 'Invoice Matching'),
    h('div', { role: 'radio', 'aria-label': 'Weekly' }, 'Every week'),
    h('div', { 'aria-hidden': 'true' }, h('button', { 'aria-label': 'Close' }, 'Dismiss')),
    h('div', { inert: '' }, h('button', { 'aria-label': 'Close' }, 'Dismiss')),
    h('a', { 'aria-label': 'Close' }, 'Dismiss'),
    h('div', { role: 'tab', 'aria-label': 'Overview tab' }, 'Summary'),
  );
  const result = checkLabelInName(root, env);
  assert.equal(result.checked, 1);
  assert.equal(result.issues.length, 1);
  assert.match(result.issues[0].target, /role=tab/);
});

// ---------- target size: boxes ----------

const t = (name: string, b: Box, inline = false, within: number[] = []): TargetBox => ({ target: name, box: b, inline, within });

test('target size: 24 by 24 is enough, 23.9 is undersized and then needs its spacing', () => {
  assert.deepEqual(targetIssues([t('a', box(0, 0, 24, 24)), t('b', box(24, 0, 24, 24))]), []);
  const issues = targetIssues([t('a', box(0, 0, 23.9, 24)), t('b', box(23.9, 0, 24, 24))]);
  assert.equal(issues.length, 1);
  assert.equal(issues[0].rule, 'target-size');
  assert.equal(issues[0].target, 'a');
  // 11.95 px, under the 12 the circle needs; the report rounds it to one decimal.
  assert.match(issues[0].detail, /^23\.9 by 24 px, 12 px from its centre to b$/);
  // An undersized target with nothing near it passes.
  assert.deepEqual(targetIssues([t('a', box(0, 0, 10, 10))]), []);
});

test('target size: 11.9 px from the centre to another box fails and 12 passes', () => {
  assert.equal(targetIssues([t('a', box(0, 0, 20, 20)), t('b', box(21.9, 0, 30, 30))]).length, 1);
  assert.deepEqual(targetIssues([t('a', box(0, 0, 20, 20)), t('b', box(22, 0, 30, 30))]), []);
});

test('target size: two undersized centres 23.9 px apart fail, 24 pass', () => {
  const near = targetIssues([t('a', box(0, 0, 10, 10)), t('b', box(23.9, 0, 10, 10))]);
  assert.deepEqual(near.map(i => i.target), ['a', 'b']);
  assert.match(near[0].detail, /centre 23\.9 px from the centre of the undersized b/);
  assert.deepEqual(targetIssues([t('a', box(0, 0, 10, 10)), t('b', box(24, 0, 10, 10))]), []);
});

test('target size: an inline target is exempt, and a target is not compared with the target that holds it', () => {
  assert.deepEqual(targetIssues([t('a', box(0, 0, 40, 16), true), t('b', box(0, 18, 40, 16), true)]), []);
  assert.deepEqual(targetIssues([t('outer', box(0, 0, 200, 40)), t('inner', box(4, 4, 16, 16), false, [0])]), []);
});

test('target size: a 24 px target that another target overlaps fails unless a strip of 24 px stays clear', () => {
  // The timeline's change windows on three days in a row: each link is 24 px wide, but a day is about 20 px, so they
  // overlap and a pointer reaches about 20 px of the middle one.
  const windows = [t('11 Dec', box(100, 0, 24, 24)), t('12 Dec', box(120, 0, 24, 24)), t('13 Dec', box(140, 0, 24, 24))];
  const issues = targetIssues(windows);
  assert.deepEqual(issues.map(i => i.target), ['11 Dec', '12 Dec', '13 Dec']);
  assert.match(issues[0].detail, /^24 by 24 px, overlapped by 12 Dec, which leaves 20 px of it clear$/);
  // A wide window that another overlaps only at its end keeps a clear strip of 24 px or more.
  assert.deepEqual(targetIssues([t('wide', box(0, 0, 80, 24)), t('next', box(70, 0, 24, 24))]).map(i => i.target), ['next']);
  // A shared border of 1 px is not an overlap, and neither is a control laid whole over a larger one.
  assert.deepEqual(targetIssues([t('left', box(0, 0, 24, 24)), t('right', box(23, 0, 24, 24))]), []);
  assert.deepEqual(targetIssues([t('card', box(0, 0, 300, 80)), t('button on it', box(250, 20, 40, 32))]), []);
  // Targets in different layers (a sticky bar over the page) are not checked for overlap.
  const bar = { ...t('bar link', box(0, 0, 100, 40)), layer: 0 };
  assert.deepEqual(targetIssues([bar, t('page link under the bar', box(50, 20, 100, 40))]), []);
});

test('target size: the old Demo guide Coverage buttons and Evidence pack link fail, the new ones pass', () => {
  // Coverage: 28.8 by 20 px buttons in wrapped rows 2 px apart.
  const oldCoverage = [0, 1, 2, 3].map(i => t(`UC-0${i}`, box((i % 2) * 30.8, Math.floor(i / 2) * 22, 28.8, 20)));
  assert.ok(targetIssues(oldCoverage).length > 0);
  // Now 24 px chips (min-h-6, min-w-6) with 4 px between the rows.
  const newCoverage = [0, 1, 2, 3].map(i => t(`UC-0${i}`, box((i % 2) * 32.8, Math.floor(i / 2) * 28, 28.8, 24)));
  assert.deepEqual(targetIssues(newCoverage), []);
  // Evidence pack: 16 px tall links stacked in a column with no gap; now 24 px tall.
  const oldPack = [t('Open the record', box(0, 0, 110, 16)), t('Evidence pack', box(0, 16, 96, 16)), t('Timeline', box(0, 32, 64, 16))];
  assert.deepEqual(targetIssues(oldPack).map(i => i.target), ['Open the record', 'Evidence pack', 'Timeline']);
  const newPack = [t('Open the record', box(0, 0, 110, 24)), t('Evidence pack', box(0, 24, 96, 24)), t('Timeline', box(0, 48, 64, 24))];
  assert.deepEqual(targetIssues(newPack), []);
});

// ---------- target size: reading the page ----------

const small = (href: string, b: Box, display = 'inline') => h('a', { href, box: b, css: { display } }, href);

test('target size: a small link in a sentence is inline; with text only in a nested block it is not', () => {
  const sentence = page(h('p', {}, 'Read the ', small('policy', box(60, 0, 40, 16)), ' and the ', small('guide', box(60, 17, 40, 16)), ' first.'));
  assert.deepEqual(checkTargetSize(sentence.root, sentence.env), { issues: [], checked: 2 });

  const nested = page(h('div', {}, small('policy', box(0, 0, 40, 16)), small('guide', box(0, 17, 40, 16)), h('div', {}, 'Words in a block of their own')));
  assert.equal(checkTargetSize(nested.root, nested.env).issues.length, 2);

  // Punctuation alone between two links is not a sentence.
  const list = page(h('p', {}, small('policy', box(0, 0, 40, 16)), ', ', small('guide', box(0, 17, 40, 16))));
  assert.equal(checkTargetSize(list.root, list.env).issues.length, 2);

  // A flex item is a block, so a link laid out as one is not inline even beside words.
  const flex = page(h('p', {}, 'Read the ', small('policy', box(60, 0, 40, 16), 'block'), small('guide', box(60, 17, 40, 16), 'block')));
  assert.equal(checkTargetSize(flex.root, flex.env).issues.length, 2);
});

test('target size: a nested target is checked against its neighbours but not against the target that holds it', () => {
  const { root, env } = page(h('div', { role: 'button', tabindex: '0', box: box(0, 0, 200, 40), css: { display: 'block' } },
    small('one', box(4, 4, 16, 16), 'inline-flex'), small('two', box(22, 4, 16, 16), 'inline-flex')));
  const result = checkTargetSize(root, env);
  assert.equal(result.checked, 3);
  assert.deepEqual(result.issues.map(i => i.target), ['a "one"', 'a "two"']);
});

test('target size: aria-hidden, inert, disabled, focus guard and caption bar targets are left out, and a role needs a tabindex', () => {
  const { root, env } = page(
    small('one', box(0, 0, 16, 16), 'block'),
    h('div', { 'aria-hidden': 'true' }, small('two', box(0, 17, 16, 16), 'block')),
    h('div', { inert: '' }, small('three', box(17, 0, 16, 16), 'block')),
    h('button', { disabled: '', box: box(17, 17, 16, 16) }, 'x'),
    h('span', { 'data-radix-focus-guard': '', tabindex: '0', role: 'button', box: box(0, 34, 16, 16) }),
    h('div', { id: 'e2e-caption' }, small('four', box(34, 0, 16, 16), 'block')),
    h('div', { role: 'option', box: box(34, 17, 16, 16) }, 'No tabindex'),
  );
  assert.deepEqual(checkTargetSize(root, env), { issues: [], checked: 1 });
});

test('target size: a target outside a clipping container\'s visible box is skipped; one below the viewport is checked', () => {
  const scroller = h('div', { box: box(0, 0, 300, 100), css: { display: 'block', overflowY: 'auto' } },
    small('one', box(0, 400, 16, 16), 'block'), small('two', box(0, 417, 16, 16), 'block'));
  const clipped = page(scroller);
  assert.deepEqual(checkTargetSize(clipped.root, clipped.env), { issues: [], checked: 0 });

  const below = page(h('div', {}, small('one', box(0, 4000, 16, 16), 'block'), small('two', box(0, 4017, 16, 16), 'block')));
  const result = checkTargetSize(below.root, below.env);
  assert.equal(result.checked, 2);
  assert.equal(result.issues.length, 2);
});

test('target size: a sticky or fixed box makes a layer of its own on the page', () => {
  const { root, env } = page(
    h('div', { css: { display: 'block', position: 'sticky' }, box: box(0, 0, 400, 48) }, small('bar', box(0, 8, 100, 32), 'block')),
    h('div', {}, small('under', box(40, 20, 30, 32), 'block'), small('beside', box(50, 20, 30, 32), 'block')),
  );
  const result = checkTargetSize(root, env);
  assert.equal(result.checked, 3);
  // "under" and "beside" share the page's layer and overlap; "bar" is in the sticky box's layer.
  assert.deepEqual(result.issues.map(i => i.target), ['a "under"', 'a "beside"']);
});

test('both rules together over a root, with the titles the reports use', () => {
  const { root, env } = page(
    h('button', { 'aria-label': 'Store', box: box(0, 0, 80, 32), css: { display: 'inline-flex' } }, 'Save'),
    h('div', {}, small('tiny', box(0, 40, 16, 16), 'block'), small('next', box(0, 57, 16, 16), 'block')),
  );
  const result = checkRoot(root, env);
  assert.deepEqual(result.checked, { names: 1, targets: 3 });
  assert.deepEqual(result.issues.map(i => i.rule), ['label-in-name', 'target-size', 'target-size']);
  assert.equal(RULE_TITLES['label-in-name'], 'WCAG 2.5.3 label in name');
  assert.equal(RULE_TITLES['target-size'], 'WCAG 2.5.8 target size');
});

test('the page source compiles for a page and a sheet, uses nothing from outside itself, and refuses another scope', () => {
  for (const scope of ['page', 'sheet'] as const) {
    const source = pageRulesSource(scope);
    assert.ok(source.endsWith(`.runInPage("${scope}")`));
    assert.equal(typeof new Function(`return ${source};`), 'function');
    // The function rebuilt from its source text works on its own: its rules answer as the module's do.
    const rules = new Function(`return ${source.replace(/\.runInPage\("(page|sheet)"\)$/, '')};`)() as { labelInName: typeof labelInName };
    assert.equal(rules.labelInName('More', 'Menu'), false);
  }
  assert.throws(() => pageRulesSource('document' as 'page'), /page or sheet/);
});
