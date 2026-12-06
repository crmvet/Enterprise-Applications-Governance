// The top bar shows no data label on a demo install (D-51, claim C-014): the marks are the same with the demo flag on
// or off, and only the development sign-in mark of a local run shows. TopBarMarks holds no state, so the test calls it
// and reads the elements it returns, without a renderer (react-dom's server renderer keeps Node's test process alive).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { isValidElement, type ReactNode } from 'react';
import { TopBarMarks } from './TopBarMarks';

// The text of the elements, and how many elements carry it.
function walk(node: ReactNode, out: { text: string[]; elements: number }) {
  if (node === null || node === undefined || typeof node === 'boolean') return out;
  if (typeof node === 'string' || typeof node === 'number') {
    out.text.push(String(node));
    return out;
  }
  if (Array.isArray(node)) {
    for (const child of node) walk(child, out);
    return out;
  }
  if (isValidElement(node)) {
    const props = node.props as { children?: ReactNode };
    if (typeof node.type !== 'symbol') out.elements += 1;
    walk(props.children, out);
  }
  return out;
}

function marks(demo: boolean, development: boolean, narrow: boolean, personas: boolean) {
  const found = walk(TopBarMarks({ demo, development, narrow, personas }), { text: [], elements: 0 });
  return { text: found.text.join(' '), elements: found.elements };
}

test('a demo install shows no data label in the top bar', () => {
  for (const narrow of [false, true]) {
    for (const personas of [false, true]) {
      // A deployed demo install signs in with Entra, so no development mark: the top bar shows no mark at all.
      assert.deepEqual(marks(true, false, narrow, personas), { text: '', elements: 0 });
      // The demo flag changes nothing beside the development mark of a local run either.
      assert.deepEqual(marks(true, true, narrow, personas), marks(false, true, narrow, personas));
      assert.doesNotMatch(marks(true, true, narrow, personas).text, /demo|sample|fictional data/i);
    }
  }
});

test('only a local run shows the development sign-in mark', () => {
  assert.deepEqual(marks(false, true, false, false), { text: 'Development sign-in, fictional persona', elements: 1 });
  assert.deepEqual(marks(false, true, true, false), { text: 'Development sign-in', elements: 1 });
  assert.deepEqual(marks(false, false, false, false), { text: '', elements: 0 });
});
