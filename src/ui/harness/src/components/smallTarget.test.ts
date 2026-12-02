// A link or link button that stands alone is a pointer target of at least 24 px (WCAG 2.2 SC 2.5.8): with small, it is
// an inline-flex box at least 24 px tall whose text sits in one inner span, so a record number that keepIdsIn wraps
// stays in the same line of text. scripts/a11y.mjs measures a small link in Chrome (its harness target).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { isValidElement, type ReactElement, type ReactNode } from 'react';
import { LinkButton, smallTargetClass, TextLink } from './blocks';

type Props = { className?: string; children?: ReactNode };
const propsOf = (node: ReactNode): Props => {
  assert.ok(isValidElement(node));
  return (node as ReactElement<Props>).props;
};
const classesOf = (node: ReactNode) => (propsOf(node).className ?? '').split(' ');

// The text of a tree of elements, and the record numbers kept in a span that does not wrap.
function textOf(node: ReactNode): string {
  if (typeof node === 'string' || typeof node === 'number') return String(node);
  if (Array.isArray(node)) return node.map(textOf).join('');
  if (isValidElement(node)) return textOf(propsOf(node).children);
  return '';
}

test('a small TextLink is a 24 px inline-flex box, its text and record number in one inner span', () => {
  const link = TextLink({ small: true, href: '#/decisions', className: 'text-xs', children: 'Open DEC-0101' });
  for (const c of ['inline-flex', 'min-h-6', 'items-center', 'text-xs']) assert.ok(classesOf(link).includes(c), c);
  const inner = propsOf(link).children;
  assert.ok(isValidElement(inner) && inner.type === 'span', 'one inner span');
  assert.equal(textOf(inner), 'Open DEC-0101');
  const parts = propsOf(inner).children as ReactNode[];
  assert.ok(Array.isArray(parts));
  assert.equal(parts[0], 'Open ');
  assert.ok(classesOf(parts[1]).includes('whitespace-nowrap'));
});

test('a small LinkButton keeps text-xs over its own text size, and its text in one inner span', () => {
  const button = LinkButton({ small: true, className: 'text-xs', children: 'Evidence of CR-0042' });
  const classes = classesOf(button);
  for (const c of ['inline-flex', 'min-h-6', 'items-center', 'text-xs']) assert.ok(classes.includes(c), c);
  assert.ok(!classes.includes('text-[length:inherit]'), 'text-xs wins over the inherited size');
  const inner = propsOf(button).children;
  assert.ok(isValidElement(inner) && inner.type === 'span', 'one inner span');
  assert.equal(textOf(inner), 'Evidence of CR-0042');
});

test('without small, a link keeps its text as it was, for a link inside a sentence', () => {
  const link = TextLink({ href: '#/decisions', children: 'DEC-0101' });
  assert.ok(!classesOf(link).includes('min-h-6'));
  assert.equal(textOf(link), 'DEC-0101');
  assert.ok(!isValidElement(propsOf(link).children) || propsOf(propsOf(link).children).className === 'whitespace-nowrap');
});

test('a chip that is a link is 24 px tall, and 24 px wide when it shows a number alone', () => {
  assert.equal(smallTargetClass(), 'min-h-6');
  assert.equal(smallTargetClass(true), 'min-h-6 min-w-6');
});
