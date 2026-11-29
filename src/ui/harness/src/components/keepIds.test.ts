// Record numbers and step IDs never break at their hyphen, wave 5: the text splits into plain parts and ID parts,
// and the ID parts render in a span that does not wrap.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { keepIds, splitIds } from './keepIds';

const ids = (text: string) => splitIds(text).filter(p => p.id).map(p => p.text);

test('record numbers and step IDs are parts of their own', () => {
  assert.deepEqual(ids('Approval request on DEC-0206: Authorize the change'), ['DEC-0206']);
  assert.deepEqual(ids('the 15-minute story (S-01 to S-16) and the deep-dive scenarios (S-17 to S-23)'), ['S-01', 'S-16', 'S-17', 'S-23']);
  assert.deepEqual(ids('S-23.14 asks again; IR-0112 and CR-0042 wait'), ['S-23.14', 'IR-0112', 'CR-0042']);
  // A point that ends a sentence stays outside the ID.
  assert.deepEqual(ids('Played in S-02.'), ['S-02']);
});

test('dates, words with a hyphen and lowercase keys are left as they are', () => {
  assert.deepEqual(ids('Due 2026-11-27, a 15-minute story, the deep-dive, change-request, Field Ops Prod (Production)'), []);
  assert.deepEqual(splitIds('No ID here'), [{ text: 'No ID here', id: false }]);
  assert.deepEqual(splitIds(''), [{ text: '', id: false }]);
});

test('the parts put back together give the same text', () => {
  for (const text of ['DEC-0206', 'Open DEC-0206 now', 'S-17 to S-23.', 'Nothing']) {
    assert.equal(splitIds(text).map(p => p.text).join(''), text);
  }
});

test('text with no ID comes back as the same string', () => {
  assert.equal(keepIds('No ID here'), 'No ID here');
  assert.ok(Array.isArray(keepIds('About DEC-0206')));
});
