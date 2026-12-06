// Two WCAG 2.2 rules as one module, written from the WCAG 2.2 understanding documents and the ACT rule for visible
// label in accessible name (2ee8b8). No package. scripts/a11y.mjs (Chrome over the DevTools protocol) and the
// end-to-end suite (page.evaluate) both run them in the page through pageRulesSource(scope), and the web unit tests
// (src/app/a11yRules.test.ts) run the same functions on a small fake page.
//
//   label-in-name, SC 2.5.3 (level A): a control that takes its name from its content and has a name of its own
//     (aria-label or aria-labelledby) must hold the words it shows as one unbroken run of words in that name.
//   target-size, SC 2.5.8 (level AA): a pointer target is at least 24 by 24 CSS px and no other target overlaps it, or
//     a circle of 24 px centered on it touches no other target and no other undersized target's circle, or it sits
//     inline in a sentence.
//
// The rules are pure where they can be: labelInName compares two strings, targetIssues compares boxes. The parts that
// read a page take an env (style, rect, byId, all), so the unit tests pass a fake page and the browser passes its own.
// Everything lives inside makeRules, which uses nothing from outside itself, so pageRulesSource can send its source
// text to the page as it is.

export function makeRules() {
  'use strict';
  // Roles that take their name from their content (SC 2.5.3 applies to them).
  const CONTENT_ROLES = ['button', 'link', 'tab', 'menuitem', 'option', 'treeitem', 'gridcell'];
  // Roles whose content may be a value, not a label; left out of SC 2.5.3.
  const VALUE_ROLES = ['switch', 'checkbox', 'radio', 'menuitemcheckbox', 'menuitemradio'];
  // Widget roles a pointer can use; with a tabindex they are targets of SC 2.5.8.
  const WIDGET_ROLES = [
    'button', 'link', 'checkbox', 'radio', 'switch', 'tab', 'menuitem', 'menuitemcheckbox', 'menuitemradio', 'option',
    'slider', 'spinbutton', 'combobox', 'textbox', 'searchbox', 'treeitem', 'gridcell', 'scrollbar',
  ];
  const MIN = 24;
  const RADIUS = MIN / 2;
  const SKIPPED_TAGS = ['script', 'style', 'noscript', 'template', 'title'];
  const CLIPS = ['auto', 'scroll', 'hidden', 'clip'];
  const INLINE = ['inline', 'contents'];
  // HTML's phrasing content: elements that sit inside a run of text. Their text joins the text beside them as the source
  // has it, with no space added, whatever their computed display.
  const PHRASING = [
    'a', 'abbr', 'area', 'audio', 'b', 'bdi', 'bdo', 'br', 'button', 'canvas', 'cite', 'code', 'data', 'datalist', 'del',
    'dfn', 'em', 'embed', 'i', 'iframe', 'img', 'input', 'ins', 'kbd', 'label', 'link', 'map', 'mark', 'math', 'meta',
    'meter', 'noscript', 'object', 'output', 'picture', 'progress', 'q', 'ruby', 's', 'samp', 'script', 'select', 'slot',
    'small', 'span', 'strong', 'sub', 'sup', 'svg', 'template', 'textarea', 'time', 'u', 'var', 'video', 'wbr',
  ];
  const FIXED = ['fixed', 'sticky'];

  // ---------- words ----------

  // The words of a text as the rule compares them: lower case, NFKD with the marks dropped (so "é" reads "e"), any
  // part in parentheses removed, and anything that is not a letter or a digit a space.
  function words(text) {
    let t = String(text == null ? '' : text).toLowerCase().normalize('NFKD').replace(/\p{M}+/gu, '');
    for (let before = ''; before !== t;) {
      before = t;
      t = t.replace(/\([^()]*\)/g, ' ');
    }
    return t.replace(/[^\p{L}\p{N}]+/gu, ' ').trim().split(' ').filter(Boolean);
  }

  // Whether the visible words appear in the name as one unbroken run of words. Null when the visible text holds fewer
  // than 2 letters or digits, so there is nothing to compare (an icon, a single letter).
  function labelInName(visible, name) {
    const shown = words(visible);
    if ([...shown.join('')].length < 2) return null;
    const named = words(name);
    for (let i = 0; i + shown.length <= named.length; i++) {
      if (shown.every((w, k) => named[i + k] === w)) return true;
    }
    return false;
  }

  // ---------- boxes ----------

  const centreOf = b => ({ x: b.left + b.width / 2, y: b.top + b.height / 2 });
  const undersized = b => b.width < MIN || b.height < MIN;
  const distanceToBox = (p, b) => {
    const dx = Math.max(b.left - p.x, 0, p.x - (b.left + b.width));
    const dy = Math.max(b.top - p.y, 0, p.y - (b.top + b.height));
    return Math.hypot(dx, dy);
  };
  const round1 = n => Math.round(n * 10) / 10;

  // Whether two boxes overlap by more than 1 px each way (a shared border of 1 px is not an overlap), and whether one
  // holds the other whole.
  const overlaps = (a, b) => Math.min(a.left + a.width, b.left + b.width) - Math.max(a.left, b.left) > 1
    && Math.min(a.top + a.height, b.top + b.height) - Math.max(a.top, b.top) > 1;
  const holds = (a, b) => a.left <= b.left && a.top <= b.top && a.left + a.width >= b.left + b.width && a.top + a.height >= b.top + b.height;
  // How far a target reaches past a box that overlaps it: the widest strip of the target, on any side, that the box
  // leaves clear.
  const clearOf = (t, o) => Math.max(o.left - t.left, t.left + t.width - (o.left + o.width), o.top - t.top, t.top + t.height - (o.top + o.height));

  // SC 2.5.8 over a list of targets: { target (words for the report), box { left, top, width, height }, inline (the
  // inline exception holds), within (indexes of the targets that contain this one), layer (the fixed or sticky box the
  // target moves with, -1 for the page) }. A target of 24 by 24 px or more that is not inline fails when another target
  // in its layer overlaps it and leaves no strip of it 24 px wide clear, since a pointer reaches only that strip (two
  // change windows drawn over each other). A box that holds the other whole is not such an overlap: it is the pattern
  // of a control laid over a larger one, which sits on top. An undersized target that is not inline fails when the
  // distance from its centre to another target's box is under 12 px, or its centre is under 24 px from the centre of
  // another undersized target. A target and a target that contains it are not compared: one sits inside the other, so
  // there is no spacing between them to measure. Targets in different layers are not checked for overlap: a sticky bar
  // passes over the page as it scrolls. Returns { rule, target, detail } per fail.
  function targetIssues(targets) {
    const issues = [];
    const related = (i, j) => (targets[i].within || []).includes(j) || (targets[j].within || []).includes(i);
    const layerOf = t => (t.layer == null ? -1 : t.layer);
    targets.forEach((t, i) => {
      if (t.inline) return;
      if (!undersized(t.box)) {
        let covered = null;
        targets.forEach((o, j) => {
          if (covered || j === i || related(i, j) || layerOf(o) !== layerOf(t)) return;
          if (!overlaps(t.box, o.box) || holds(t.box, o.box) || holds(o.box, t.box)) return;
          const clear = clearOf(t.box, o.box);
          if (clear < MIN) covered = { by: o.target, clear };
        });
        if (covered) {
          issues.push({ rule: 'target-size', target: t.target, detail: round1(t.box.width) + ' by ' + round1(t.box.height) + ' px, overlapped by ' + covered.by + ', which leaves ' + round1(Math.max(0, covered.clear)) + ' px of it clear' });
        }
        return;
      }
      const c = centreOf(t.box);
      let worst = null;
      targets.forEach((o, j) => {
        if (j === i || related(i, j)) return;
        const toBox = distanceToBox(c, o.box);
        if (toBox < RADIUS && (!worst || toBox < worst.gap)) worst = { gap: toBox, text: round1(toBox) + ' px from its centre to ' + o.target };
        if (undersized(o.box)) {
          const apart = Math.hypot(c.x - centreOf(o.box).x, c.y - centreOf(o.box).y);
          if (apart < MIN && (!worst || apart - RADIUS < worst.gap)) worst = { gap: apart - RADIUS, text: 'its centre ' + round1(apart) + ' px from the centre of the undersized ' + o.target };
        }
      });
      if (worst) {
        issues.push({ rule: 'target-size', target: t.target, detail: round1(t.box.width) + ' by ' + round1(t.box.height) + ' px, ' + worst.text });
      }
    });
    return issues;
  }

  // ---------- reading a page ----------

  const isElement = n => !!n && n.nodeType === 1;
  const tagOf = el => String(el.tagName || '').toLowerCase();
  const attr = (el, name) => {
    const v = el.getAttribute(name);
    return v == null ? '' : String(v);
  };
  const explicitRole = el => attr(el, 'role').trim().split(/\s+/)[0].toLowerCase();
  function roleOf(el) {
    const role = explicitRole(el);
    if (role) return role;
    const tag = tagOf(el);
    if (tag === 'button') return 'button';
    if ((tag === 'a' || tag === 'area') && el.hasAttribute('href')) return 'link';
    if (tag === 'option') return 'option';
    return '';
  }

  // Inside aria-hidden or inert, or the end-to-end suite's caption bar (it is aria-hidden as well).
  function hiddenFromAll(el) {
    for (let e = el; isElement(e); e = e.parentElement) {
      if (attr(e, 'aria-hidden') === 'true' || e.hasAttribute('inert') || e.id === 'e2e-caption') return true;
    }
    return false;
  }
  function displayed(el, env) {
    for (let e = el; isElement(e); e = e.parentElement) if (env.style(e).display === 'none') return false;
    return true;
  }
  const visibleStyle = s => s.visibility !== 'hidden' && s.visibility !== 'collapse';

  // Every text inside an element, shown or not (for a name that aria-labelledby takes from other elements).
  function allText(el) {
    let out = '';
    for (const child of el.childNodes || []) {
      if (child.nodeType === 3) out += child.nodeValue || '';
      else if (isElement(child) && !SKIPPED_TAGS.includes(tagOf(child))) out += allText(child);
    }
    return out;
  }

  // The text an element shows: every shown text node inside it, aria-hidden text included, but not text in a part that
  // is not displayed, has visibility hidden, or is clipped to 1 px or less (the visually hidden pattern). A part that is
  // not phrasing content (a div, a p, a li) adds a space on each side. A phrasing element (a span, a b, an a) adds
  // none, even when the page lays it out as a block or a flex item: "Overview<span>as Jason</span>" reads
  // "Overviewas Jason", as a name computed from the source does, so the words need a space in the source.
  function visibleText(el, env) {
    const parts = [];
    const walk = node => {
      for (const child of node.childNodes || []) {
        if (child.nodeType === 3) {
          if (visibleStyle(env.style(node))) parts.push(child.nodeValue || '');
          continue;
        }
        if (!isElement(child) || SKIPPED_TAGS.includes(tagOf(child))) continue;
        const s = env.style(child);
        if (s.display === 'none') continue;
        if (s.display !== 'contents') {
          const r = env.rect(child);
          if (r.width <= 1 || r.height <= 1) continue;
        }
        const block = !PHRASING.includes(tagOf(child));
        if (block) parts.push(' ');
        walk(child);
        if (block) parts.push(' ');
      }
    };
    walk(el);
    return parts.join('').replace(/\s+/g, ' ').trim();
  }

  // The name an element has of its own: the text of the elements aria-labelledby names, or else its aria-label.
  function ownName(el, env) {
    const ids = attr(el, 'aria-labelledby').split(/\s+/).filter(Boolean);
    const by = ids.map(id => env.byId(id)).filter(isElement).map(allText).join(' ').replace(/\s+/g, ' ').trim();
    return by || attr(el, 'aria-label').replace(/\s+/g, ' ').trim();
  }

  function describe(el, env) {
    let s = tagOf(el);
    if (el.id) s += '#' + el.id;
    const role = explicitRole(el);
    if (role) s += '[role=' + role + ']';
    const text = (attr(el, 'aria-label') || visibleText(el, env) || allText(el)).replace(/\s+/g, ' ').trim().slice(0, 60);
    return text ? s + ' "' + text + '"' : s;
  }

  const elementsOf = (root, env) => [...env.all(root)].filter(isElement);

  // SC 2.5.3 over the elements under root. Returns { issues, checked }: checked counts the controls compared.
  function checkLabelInName(root, env) {
    const issues = [];
    let checked = 0;
    for (const el of elementsOf(root, env)) {
      const role = roleOf(el);
      if (!CONTENT_ROLES.includes(role) || VALUE_ROLES.includes(explicitRole(el))) continue;
      if (!attr(el, 'aria-label').trim() && !attr(el, 'aria-labelledby').trim()) continue;
      if (hiddenFromAll(el) || !displayed(el, env)) continue;
      const visible = visibleText(el, env);
      const name = ownName(el, env);
      const ok = labelInName(visible, name);
      if (ok === null) continue;
      checked++;
      if (!ok) issues.push({ rule: 'label-in-name', target: describe(el, env), detail: 'shows "' + visible.slice(0, 80) + '" but is named "' + name.slice(0, 120) + '"' });
    }
    return { issues, checked };
  }

  function isTarget(el, env) {
    const tag = tagOf(el);
    if (el.hasAttribute('data-radix-focus-guard')) return false;
    if (el.hasAttribute('disabled') || attr(el, 'aria-disabled') === 'true') return false;
    const role = explicitRole(el);
    const native = (tag === 'a' && el.hasAttribute('href')) || tag === 'button' || tag === 'summary' || tag === 'select'
      || tag === 'textarea' || (tag === 'input' && attr(el, 'type').toLowerCase() !== 'hidden');
    if (!native && !(WIDGET_ROLES.includes(role) && el.hasAttribute('tabindex'))) return false;
    if (hiddenFromAll(el) || !displayed(el, env) || !visibleStyle(env.style(el))) return false;
    const r = env.rect(el);
    return r.width > 0 && r.height > 0;
  }

  // Outside the visible box of a scroll container that clips (overflow auto, scroll, hidden or clip). The document's
  // root scroller (html and body) is not such a container, so a target below the fold is still checked.
  function clippedAway(el, env) {
    const b = env.rect(el);
    for (let a = el.parentElement; isElement(a); a = a.parentElement) {
      const tag = tagOf(a);
      if (tag === 'body' || tag === 'html') break;
      const s = env.style(a);
      if (!CLIPS.includes(s.overflowX) && !CLIPS.includes(s.overflowY)) continue;
      const c = env.rect(a);
      if (b.left + b.width <= c.left || b.left >= c.left + c.width || b.top + b.height <= c.top || b.top >= c.top + c.height) return true;
    }
    return false;
  }

  // The inline exception: the target is laid out inline (its computed display starts with "inline"; a flex or grid
  // item is a block) and the inline content of its nearest block ancestor holds words outside any target. Text in a
  // nested block does not count, and neither does punctuation alone between two links.
  function inSentence(el, env, targetSet) {
    if (!String(env.style(el).display || '').startsWith('inline')) return false;
    let block = el.parentElement;
    while (isElement(block) && INLINE.includes(env.style(block).display)) block = block.parentElement;
    if (!isElement(block)) return false;
    const hasWords = node => {
      for (const child of node.childNodes || []) {
        if (child.nodeType === 3) {
          if (/[\p{L}\p{N}]/u.test(child.nodeValue || '') && visibleStyle(env.style(node))) return true;
          continue;
        }
        if (!isElement(child) || targetSet.has(child) || SKIPPED_TAGS.includes(tagOf(child))) continue;
        const display = env.style(child).display;
        if (!INLINE.includes(display)) continue;
        if (hasWords(child)) return true;
      }
      return false;
    };
    return hasWords(block);
  }

  // The nearest box, the element itself included, whose computed position is fixed or sticky: the target moves with it
  // when the page scrolls. Null for the page itself.
  function fixedBoxOf(el, env) {
    for (let e = el; isElement(e); e = e.parentElement) if (FIXED.includes(env.style(e).position)) return e;
    return null;
  }

  // SC 2.5.8 over the targets under root. Returns { issues, checked }: checked counts the targets measured.
  function checkTargetSize(root, env) {
    const els = elementsOf(root, env).filter(el => isTarget(el, env) && !clippedAway(el, env));
    const index = new Map(els.map((el, i) => [el, i]));
    const targetSet = new Set(els);
    const layers = [];
    const targets = els.map(el => {
      const r = env.rect(el);
      const within = [];
      for (let a = el.parentElement; isElement(a); a = a.parentElement) if (index.has(a)) within.push(index.get(a));
      const fixed = fixedBoxOf(el, env);
      if (fixed && !layers.includes(fixed)) layers.push(fixed);
      const layer = fixed ? layers.indexOf(fixed) : -1;
      return { target: describe(el, env), box: { left: r.left, top: r.top, width: r.width, height: r.height }, inline: inSentence(el, env, targetSet), within, layer };
    });
    return { issues: targetIssues(targets), checked: targets.length };
  }

  // Both rules over root.
  function checkRoot(root, env) {
    const names = checkLabelInName(root, env);
    const sizes = checkTargetSize(root, env);
    return { issues: [...names.issues, ...sizes.issues], checked: { names: names.checked, targets: sizes.checked } };
  }

  // In the browser: 'page' checks the whole document, 'sheet' the open sheet (the element marked data-a11y-scope).
  function runInPage(scope) {
    const root = scope === 'sheet' ? document.querySelector('[data-a11y-scope]') : document.body;
    if (!root) return { issues: [], checked: { names: 0, targets: 0 }, missing: true };
    const env = {
      style: e => getComputedStyle(e),
      rect: e => e.getBoundingClientRect(),
      byId: id => document.getElementById(id),
      all: r => r.querySelectorAll('*'),
    };
    return checkRoot(root, env);
  }

  return { words, labelInName, targetIssues, visibleText, checkLabelInName, checkTargetSize, checkRoot, runInPage };
}

export const { words, labelInName, targetIssues, visibleText, checkLabelInName, checkTargetSize, checkRoot } = makeRules();

// The report's title of each rule.
export const RULE_TITLES = Object.freeze({
  'label-in-name': 'WCAG 2.5.3 label in name',
  'target-size': 'WCAG 2.5.8 target size',
});

// An expression that runs both rules in the page and evaluates to { issues: [{ rule, target, detail }], checked: {
// names, targets } } (missing: true when the scope is 'sheet' and no sheet is open).
export function pageRulesSource(scope) {
  if (scope !== 'page' && scope !== 'sheet') throw new Error('pageRulesSource: the scope is page or sheet');
  return '(' + makeRules.toString() + ')().runInPage(' + JSON.stringify(scope) + ')';
}
