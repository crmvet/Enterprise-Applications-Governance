// Handing an approval request to another holder (wave 9, W9-03): the request line, the words a holder and the person it
// is handed to read, when the page offers the action, the sheet's candidate list, the reason check, and the Ask again
// sentence on a handed-off request. A hand-off changes who is asked, never who may answer. Fictional names only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { ApprovalHandoff, ReassignCandidate } from '../../data/contracts';
import { askAgainEndsHandoff, candidateRows, handedToFromNote, handedToText, handedToYouText, handoffLine, mayHandOff, reasonProblem } from './handoff';

const SARAH = { objectId: '00000000-0000-4000-8000-000000000212', displayLabel: 'Sarah Mitchell' };
const JASON = { objectId: '00000000-0000-4000-8000-000000000214', displayLabel: 'Jason Brooks' };
const GREG = { objectId: '00000000-0000-4000-8000-000000001117', displayLabel: 'Greg Wilson' };
const handoff: ApprovalHandoff = {
  reassignedFrom: '00000000-0000-4000-8000-000000007001',
  handedTo: JASON,
  handedBy: SARAH,
  handedOn: '2026-12-06T09:30:00Z',
  reason: 'On leave from 8 December',
};
const day = () => '6 Dec';

test('the decision page\'s request line names who it was handed to, by whom and on which day', () => {
  assert.equal(handoffLine(handoff, day), 'Handed to Jason Brooks by Sarah Mitchell on 6 Dec');
  assert.equal(handoffLine({ ...handoff, handedBy: null, handedOn: null }, day), 'Handed to Jason Brooks');
  assert.equal(handoffLine(null, day), null);
  assert.equal(handedToText(handoff), 'Handed to Jason Brooks');
});

test('My work tells the person it was handed to who handed it and why, and nobody else', () => {
  assert.equal(handedToYouText(handoff, JASON.objectId.toUpperCase()), 'Handed to you by Sarah Mitchell: On leave from 8 December.');
  assert.equal(handedToYouText({ ...handoff, reason: 'Back on Monday.' }, JASON.objectId), 'Handed to you by Sarah Mitchell: Back on Monday.');
  assert.equal(handedToYouText(handoff, SARAH.objectId), null);
  assert.equal(handedToYouText(null, JASON.objectId), null);
});

test('the page offers the hand-off only to a person whose roles give the tool, on a pending request the read marks reassignable', () => {
  const person = { isPerson: true, can: (t: string) => t === 'reassign_approval_request' };
  const pending = { reassignable: true, outcome: { meaning: 'pending' } };
  assert.equal(mayHandOff(person, pending), true);
  assert.equal(mayHandOff(person, { ...pending, reassignable: false }), false);
  assert.equal(mayHandOff(person, { outcome: { meaning: 'pending' } }), false);
  assert.equal(mayHandOff(person, { ...pending, outcome: { meaning: 'approved' } }), false);
  // An AI client is never offered it, and neither is a person without the tool.
  assert.equal(mayHandOff({ ...person, isPerson: false }, pending), false);
  assert.equal(mayHandOff({ isPerson: true, can: () => false }, pending), false);
});

test('the candidate list puts who may answer first and greys the others with the engine\'s reason', () => {
  const candidates: ReassignCandidate[] = [
    { person: GREG, holds: 'holder', mayAnswer: false, whyNot: 'Greg Wilson can no longer act.' },
    { person: JASON, holds: 'deputy', mayAnswer: true, whyNot: null },
    { person: null, holds: 'holder', mayAnswer: true, whyNot: null },
    { person: SARAH, holds: 'holder', mayAnswer: false, whyNot: null },
  ];
  const rows = candidateRows(candidates);
  assert.deepEqual(rows.map(r => [r.name, r.holds, r.mayAnswer]), [['Jason Brooks', 'Deputy', true], ['Greg Wilson', 'Holds the role', false], ['Sarah Mitchell', 'Holds the role', false]]);
  assert.equal(rows[0].whyNot, null);
  assert.equal(rows[1].whyNot, 'Greg Wilson can no longer act.');
  assert.equal(rows[2].whyNot, 'The engine would not take their answer now.');
  assert.equal(rows[0].objectId, JASON.objectId.toLowerCase());
  assert.deepEqual(candidateRows(null), []);
});

test('the reason takes 10 to 500 characters, as the engine does', () => {
  assert.match(reasonProblem('Away') ?? '', /at least 10 characters/);
  assert.equal(reasonProblem('On leave from 8 December'), null);
  assert.match(reasonProblem('x'.repeat(501)) ?? '', /500 characters/);
});

test('Ask again on a handed-off request says it asks as the rules ask and the hand-off ends', () => {
  assert.equal(askAgainEndsHandoff('the business owner', 'Jason Brooks'), 'Ask again asks the business owner role again, as the rules ask. The hand-off to Jason Brooks ends.');
  assert.equal(askAgainEndsHandoff('the change manager role', 'Greg Wilson'), 'Ask again asks the change manager role again, as the rules ask. The hand-off to Greg Wilson ends.');
  assert.equal(askAgainEndsHandoff('the business owner', null), null);
  assert.equal(handedToFromNote('handed to Jason Brooks on 6 Dec; still expires in 30 hours'), 'Jason Brooks');
  assert.equal(handedToFromNote('expires in 30 hours'), null);
});
