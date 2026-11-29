// Work sent back by a rejection (wave 5), in words: who rejected it, what to do next, a Discard Reason, the rationale a
// revision starts from, which decisions send their subject back, and the order of sent-back drafts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { SentBack } from './contracts';
import { isPickableLinkKind } from './meanings';
import { discardReasonText, rejectedByText, rejectNoteText, rejectSendsBack, revisionRationale, sentBackFirst, sentBackLine, sentBackNext } from './sentBack';

const OWEN = { objectId: '00000000-0000-4000-8000-000000000302', displayLabel: 'Owen Achterberg' };
const HUGO = { objectId: '00000000-0000-4000-8000-000000000304', displayLabel: 'Hugo Brandvold' };

const sentBack = (over: Partial<SentBack> = {}): SentBack => ({
  decisionId: '00000000-0000-4000-8000-000000004001',
  recordNumber: 'DEC-0230',
  decisionType: { key: 'intake', label: 'Intake' },
  decidedOn: '2026-11-27T10:00:00Z',
  rejectedBy: [OWEN],
  reasons: ['Say which depots and van routes it covers.'],
  recordUrl: 'https://product.example.org/app/records/decision/00000000-0000-4000-8000-000000004001',
  ...over,
});

test('who rejected it, and when', () => {
  assert.match(sentBackLine(sentBack()), /^Owen Achterberg rejected DEC-0230 on .+2026\.$/);
  assert.equal(sentBackLine(sentBack({ rejectedBy: [], recordNumber: null, decidedOn: null })), 'An approver rejected the intake decision.');
  assert.equal(rejectedByText([OWEN, HUGO]), 'Owen Achterberg and Hugo Brandvold');
});

test('what to do next, by the kind of record', () => {
  assert.match(sentBackNext('intake-request'), /^The request is a draft again\. Change it and submit it again/);
  assert.match(sentBackNext('change-request'), /^The change is a draft again\./);
  assert.match(sentBackNext('application-draft'), /Propose its owners again/);
  assert.match(sentBackNext('data-use'), /stays confirmed, and it needs a decision again/);
});

test('a Discard Reason reads in words: the model values, a typed reason of an earlier build, an activator key', () => {
  assert.equal(discardReasonText('rejected'), 'its change decision was rejected, so it is revised as a new draft');
  assert.equal(discardReasonText('withdrawn'), 'withdrawn by its admin');
  assert.equal(discardReasonText('Not needed after the new quarter.'), 'Not needed after the new quarter');
  assert.equal(discardReasonText('base-moved'), 'base moved');
  assert.equal(discardReasonText(null), null);
  assert.equal(discardReasonText('  '), null);
});

test('a revision starts from "Revises CFG-0012." and the discarded draft\'s rationale', () => {
  assert.equal(revisionRationale('CFG-0012', 'Add the desk bookings import.'), 'Revises CFG-0012.\n\nAdd the desk bookings import.');
  assert.equal(revisionRationale('CFG-0012', null), 'Revises CFG-0012.');
  assert.equal(revisionRationale(null, ''), 'Revises a discarded draft.');
});

test('only the decision a submit opened sends its subject back, and the answer sheet says so only then', () => {
  assert.equal(rejectSendsBack('intake-request', 'intake'), 'request');
  assert.equal(rejectSendsBack('intake-request', 'priority'), null);
  assert.equal(rejectSendsBack('change-request', 'change-authorization'), 'change');
  assert.equal(rejectSendsBack('configuration-draft', 'gate-policy-change'), 'configuration-draft');
  assert.equal(rejectSendsBack('business-application', 'go-live'), null);
  assert.match(rejectNoteText('request') ?? '', /sends the request back to its requester as a draft/);
  assert.equal(rejectNoteText(null), undefined);
});

test('sent-back items come first, the newest rejection first, the rest in the order given', () => {
  type Item = { id: string; sentBack?: SentBack | null };
  const a: Item = { id: 'a', sentBack: null };
  const b: Item = { id: 'b', sentBack: sentBack({ decidedOn: '2026-11-20T10:00:00Z' }) };
  const c: Item = { id: 'c' };
  const d: Item = { id: 'd', sentBack: sentBack({ decidedOn: '2026-11-27T10:00:00Z' }) };
  assert.deepEqual(sentBackFirst([a, b, c, d]).map(i => i.id), ['d', 'b', 'a', 'c']);
});

test('the change authorization link kind is never offered in an evidence picker', () => {
  assert.equal(isPickableLinkKind('itsm-authorization'), false);
  assert.equal(isPickableLinkKind('evidence-url'), true);
  assert.equal(isPickableLinkKind('defender-finding'), true);
});
