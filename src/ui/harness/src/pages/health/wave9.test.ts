// The health board's wave 9 logic (docs/plan/wave-9.md): the second fix of an expiring approval, "Hand to someone else",
// shown only where the item marks it reassignable (W9-03-11); "Ask someone to fix" beside the item's own fix, never in
// place of it (W9-04-8); the ask's line in its three states; a fix request's state in words; and the team view's
// caption for a team that holds no application (W9-05-5). Fictional names and patterned IDs only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { HealthAsked, HealthFixAction, HealthItem } from '../../data/contracts';
import { askedLine, fixStateText, NOT_ON_BOARD_TEXT, showWhoCan, splitActions, teamRowCaption, whoCanText } from './logic';

const day = (iso: string) => (iso.startsWith('2026-12-06') ? '6 Dec' : iso.startsWith('2026-12-07') ? '7 Dec' : iso);
const person = (objectId: string, displayLabel: string) => ({ objectId, displayLabel });
const RACHEL = person('00000000-0000-4000-8000-000000001104', 'Rachel Foster');
const JASON = person('00000000-0000-4000-8000-000000000214', 'Jason Brooks');

const action = (key: HealthFixAction['key'], tool: string, args: HealthFixAction['args'] = {}, whoCan = ''): HealthFixAction => ({ key, tool, label: key, route: null, whoCan, args });

const approvalItem = (reassignable: boolean): HealthItem => ({
  entity: 'approval-record',
  id: '00000000-0000-4000-8000-000000007001',
  label: 'DEC-0213: request to the business owner',
  note: 'expires in 30 hours',
  ageDays: 2,
  recordUrl: null,
  applicationId: null,
  pending: null,
  asked: null,
  fix: {
    actions: [
      action('ask-again', 'renew_approval_request', { approvalRecordId: '00000000-0000-4000-8000-000000007001' }, 'The proposer or a platform admin asks again.'),
      action('hand-off', 'reassign_approval_request', { approvalRecordId: '00000000-0000-4000-8000-000000007001', reassignable }, 'A person the request asks, its proposer or a platform admin hands it off.'),
    ],
  },
});

test('the hand-off is the person\'s only where whoami gives the tool and the item marks it reassignable', () => {
  const all = () => true;
  assert.deepEqual(splitActions(approvalItem(true), all).mine.map(a => a.key), ['ask-again', 'hand-off']);
  const refused = splitActions(approvalItem(false), all);
  assert.deepEqual(refused.mine.map(a => a.key), ['ask-again']);
  assert.deepEqual(refused.others.map(a => a.key), ['hand-off']);
  // The panel names who can hand it off, even beside the fix the person may take.
  assert.equal(showWhoCan(refused.mine, refused.others), true);
  assert.equal(whoCanText(refused.others), 'A person the request asks, its proposer or a platform admin hands it off.');
  // No tool: neither shows, and both say who can.
  const none = splitActions(approvalItem(true), () => false);
  assert.equal(none.mine.length, 0);
  assert.equal(showWhoCan(none.mine, none.others), true);
});

test('an ask for a fix sits beside the item\'s own fix and never hides who can fix it', () => {
  const review: HealthItem = {
    ...approvalItem(false),
    entity: 'review',
    fix: { actions: [action('complete-review', 'complete_review', {}, 'An architect completes the review.'), action('ask-for-fix', 'ask_for_fix', { signal: 'reviews-overdue', itemEntity: 'review', itemId: 'r1' })] },
  };
  const pmo = splitActions(review, t => t === 'ask_for_fix');
  assert.deepEqual(pmo.mine.map(a => a.key), ['ask-for-fix']);
  // A PMO may ask but not fix: the panel still says who can fix it.
  assert.equal(showWhoCan(pmo.mine, pmo.others), true);
  const architect = splitActions(review, () => true);
  assert.equal(showWhoCan(architect.mine, architect.others), false);
});

const asked = (state: HealthAsked['state'], extra: Partial<HealthAsked> = {}): HealthAsked => ({
  fixRequestId: '00000000-0000-4000-8000-000000009101',
  recordNumber: 'FIX-0001',
  askedPerson: RACHEL,
  askedBy: JASON,
  askedOn: '2026-12-06T10:00:00Z',
  closedOn: null,
  state,
  closeNote: null,
  mayWithdraw: false,
  ...extra,
});

test('the ask\'s line in its three states', () => {
  assert.equal(askedLine(null), null);
  assert.equal(askedLine(asked('open'), day), 'Asked of Rachel Foster by Jason Brooks on 6 Dec');
  assert.equal(askedLine(asked('declined', { closeNote: "Marcus Reed leads Quote Builder's design; ask him." }), day), "Rachel Foster declined: Marcus Reed leads Quote Builder's design; ask him.");
  assert.equal(askedLine(asked('declined'), day), 'Rachel Foster declined.');
  assert.equal(askedLine(asked('done', { closedOn: '2026-12-07T08:00:00Z' }), day), 'Rachel Foster marked it done on 7 Dec; the board still lists it.');
});

test('a fix request\'s state reads in words, and the not-on-board sentence offers to close it', () => {
  assert.equal(fixStateText({ state: 'open', closeReason: null }), 'Open');
  assert.equal(fixStateText({ state: 'closed', closeReason: 'done' }), 'Done');
  assert.equal(fixStateText({ state: 'closed', closeReason: 'declined' }), 'Declined');
  assert.equal(fixStateText({ state: 'closed', closeReason: 'withdrawn' }), 'Withdrawn');
  assert.equal(fixStateText({ state: 'closed', closeReason: 'cleared' }), 'Closed: the board no longer lists it');
  assert.equal(fixStateText({ state: 'closed', closeReason: 'handed-off' }), 'Closed: the request was handed to someone else');
  assert.equal(NOT_ON_BOARD_TEXT, 'The board no longer lists it. It closes at the next daily check, or close it now.');
});

test('the team view captions a team that holds no application, and nothing else', () => {
  const team = { objectId: '00000000-0000-4000-8000-000000001106', name: 'Field Apps Support', holdsApplications: false };
  assert.equal(teamRowCaption({ kind: 'team', applications: 0 }, team), 'holds no application');
  assert.equal(teamRowCaption({ kind: 'team', applications: 0 }, { ...team, holdsApplications: true }), null);
  assert.equal(teamRowCaption({ kind: 'team', applications: 3 }, team), null);
  assert.equal(teamRowCaption({ kind: 'estate', applications: 0 }, team), null);
  assert.equal(teamRowCaption({ kind: 'team', applications: 0 }, null), null);
});
