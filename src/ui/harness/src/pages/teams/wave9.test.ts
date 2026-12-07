// The team lead on the team page (wave 9, W9-05-7): the fact's words, and the people "Name the team lead" lists first.
// Fictional names and patterned IDs only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { leadText, membersFirst } from './logic';

const EMILY = { objectId: '00000000-0000-4000-8000-000000000211', displayLabel: 'Emily Carter' };

test('the fact names the lead, says when they can no longer act, and says when none is named', () => {
  assert.equal(leadText({ person: EMILY, canAct: true }), 'Emily Carter');
  assert.equal(leadText({ person: EMILY, canAct: false }), 'Emily Carter (can no longer act)');
  assert.equal(leadText(null), 'None named');
  assert.equal(leadText(undefined), 'None named');
  assert.equal(leadText({ person: null, canAct: false }), 'None named');
});

test('the sheet lists the members who are people, the lead now first, then by name', () => {
  const members = [
    { objectId: '00000000-0000-4000-8000-000000001115', displayLabel: 'Marcus Reed', principalKind: 'user' },
    { objectId: '00000000-0000-4000-8000-000000000999', displayLabel: 'Nested group', principalKind: 'group' },
    { objectId: EMILY.objectId.toUpperCase(), displayLabel: 'Emily Carter', principalKind: 'user' },
  ];
  assert.deepEqual(membersFirst(members, null).map(m => m.name), ['Emily Carter', 'Marcus Reed']);
  assert.deepEqual(membersFirst(members, '00000000-0000-4000-8000-000000001115').map(m => m.name), ['Marcus Reed', 'Emily Carter']);
  assert.deepEqual(membersFirst(null, null), []);
});
