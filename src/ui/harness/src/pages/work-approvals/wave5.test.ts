// Wave 5: requests that move when an owner can no longer answer (P08), and drafts sent back first in My work.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { QueueItem } from '../../data/contracts';
import { askedPeopleText, cancelReasonText, cannotActOf, groupQueue, MOVE_LINE, moveMark, queueWhy } from './logic';

const MATEO = { objectId: '00000000-0000-4000-8000-000000000303', displayLabel: 'Jason Brooks' };
const LENA = { objectId: '00000000-0000-4000-8000-000000000301', displayLabel: 'Laura Bennett' };

test('a request that moved, one asked again in its place, and one nobody can answer', () => {
  const pending = { meaning: 'pending' };
  assert.equal(moveMark({ outcome: { meaning: 'cancelled' }, movedTo: ['n'] }), 'moved');
  assert.equal(moveMark({ outcome: pending, movedFrom: 'o' }), 'asked-again');
  assert.equal(moveMark({ outcome: pending, nobodyCanAnswer: true }), 'nobody');
  assert.equal(moveMark({ outcome: { meaning: 'approved' }, nobodyCanAnswer: true }), null);
  assert.equal(moveMark({ outcome: pending }), null);
  assert.equal(MOVE_LINE.nobody, 'Nobody can answer this request now. Propose a successor.');
  // The leave date and the cause stay private (B24-14): only "can no longer answer".
  for (const line of Object.values(MOVE_LINE)) assert.ok(!/leave|left|disabled|deleted|20\d\d/i.test(line), line);
});

test('a moved request was canceled because nobody it asked could answer it', () => {
  const moved = { approvalRecordId: 'o', askedOwnerRole: { key: 'business-owner', label: 'Business owner' }, askedPrincipal: null, requestedOn: '2026-11-20T09:00:00Z', isConsultation: false, movedTo: ['n'] };
  assert.equal(cancelReasonText(moved, 'proposed', [moved]), 'nobody it asked could answer it any more, so it was asked again of someone who can');
});

test('who an owner-role request asked, as the engine recorded it', () => {
  assert.equal(askedPeopleText({ askedPrincipal: null, askedPeople: [MATEO] }), 'Asked of Jason Brooks');
  assert.equal(askedPeopleText({ askedPrincipal: null, askedPeople: [MATEO, LENA] }), 'Asked of Jason Brooks and Laura Bennett');
  assert.equal(askedPeopleText({ askedPrincipal: LENA, askedPeople: [LENA] }), null);
  assert.equal(askedPeopleText({ askedPrincipal: null }), null);
});

test("a leaver's refusal is the engine's own", () => {
  assert.equal(cannotActOf({ code: 'approval.answer-cannot-act' }), true);
  assert.equal(cannotActOf({ code: 'approval.separation' }), false);
  assert.equal(cannotActOf(null), false);
});

test('a draft a rejection sent back comes first among the drafts', () => {
  const draft = (id: string, sentBack: QueueItem['sentBack']): QueueItem => ({
    kind: 'draft', subjectKind: 'intake-request', subjectId: id, title: id, businessApplicationId: null, dueOn: null, status: null,
    why: 'Not submitted yet.', recordUrl: `https://product.example.org/app/records/intake-request/${id}`, nextTool: 'submit_record', isAiCreated: false, performedBy: null, sentBack,
  });
  const back = { decisionId: 'd', recordNumber: 'DEC-0230', decisionType: { key: 'intake', label: 'Intake' }, decidedOn: '2026-11-27T10:00:00Z', rejectedBy: [], reasons: [], recordUrl: 'https://product.example.org/app/records/decision/d' };
  const groups = groupQueue([draft('a', null), draft('b', back), draft('c', null)]);
  assert.deepEqual(groups.drafts.map(d => d.subjectId), ['b', 'a', 'c']);
  // The sent-back line names the day of the rejection, as the Intake list does (fix round 3 of wave 5).
  const mike = { objectId: '00000000-0000-4000-8000-000000000302', displayLabel: 'Mike Donovan' };
  assert.equal(queueWhy(draft('b', { ...back, recordNumber: 'DEC-0204', decidedOn: '2026-11-28T10:00:00Z', rejectedBy: [mike] })), 'Sent back: Mike Donovan rejected DEC-0204 on 28 Nov 2026. Change it and submit it again.');
  assert.equal(queueWhy(draft('a', null)), 'Not submitted yet.');
});
