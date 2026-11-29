// Wave 5: a leave counts once the leaving person or a platform admin records or confirms it; a leave anyone else
// reports reads "reported, not confirmed" and moves nothing.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { OwnerAssignmentItem } from '../../data/contracts';
import { NEVER_MOVES } from '../../data/meanings';
import { canConfirmLeave, groupByPerson, leaveBegunShown, leaveHasBegun, leaveMoveText, personLeaveNote, roleApprovalsCaption, type WhoAmI } from './model';

const HUGO = '00000000-0000-4000-8000-000000000304';
const who = (objectId: string, roles: string[], actorKind: WhoAmI['actorKind'] = 'person'): WhoAmI => ({
  principal: { objectId, displayLabel: 'Someone', principalKind: 'user' },
  productRoles: roles.map(roleKey => ({ roleKey, label: roleKey })),
  actorKind,
  tools: ['record_owner_leave'],
});

test('the leaving person or a platform admin confirms a leave, as a person; an AI client never does', () => {
  assert.equal(canConfirmLeave(who(HUGO, []), HUGO), true);
  assert.equal(canConfirmLeave(who('00000000-0000-4000-8000-000000000302', ['platform-admin']), HUGO), true);
  assert.equal(canConfirmLeave(who('00000000-0000-4000-8000-000000000303', ['business-owner']), HUGO), false);
  assert.equal(canConfirmLeave(who(HUGO, [], 'ai-client-for-person'), HUGO), false);
  assert.equal(canConfirmLeave(null, HUGO), false);
});

test('what a leave does to the open approvals that wait only on the person', () => {
  const today = '2026-11-27';
  assert.match(leaveMoveText({ leavesOn: '2026-12-15', leaveConfirmed: false }, today) ?? '', /^The leave is reported, not confirmed: nothing moves/);
  assert.match(leaveMoveText({ leavesOn: '2026-12-15', leaveConfirmed: true }, today) ?? '', /^Open approvals that wait only on them move on /);
  assert.match(leaveMoveText({ leavesOn: today, leaveConfirmed: true }, today) ?? '', /^The leave has begun/);
  assert.match(leaveMoveText({ leavesOn: null, directoryState: 'disabled' }, today) ?? '', /^The account is off/);
  assert.equal(leaveMoveText({ leavesOn: null }, today), null);
  // Every line that says what moves also says what never moves (P08 step 3).
  for (const holder of [{ leavesOn: '2026-12-15', leaveConfirmed: true }, { leavesOn: today, leaveConfirmed: true }, { leavesOn: null, directoryState: 'disabled' as const }]) {
    assert.ok((leaveMoveText(holder, today) ?? '').includes(NEVER_MOVES), JSON.stringify(holder));
  }
});

test('the people view keeps whether a leave is confirmed', () => {
  const item = {
    ownerAssignmentId: 'a1', ownerRoleKey: 'business-owner', label: 'Business owner', principal: { objectId: HUGO, displayLabel: 'Hugo Brandvold' },
    isDeputy: false, deputyFor: null, startOn: null, endOn: null, ownershipDecisionId: null,
    businessApplicationId: 'app-1', applicationName: 'Field Knowledge MCP Server', state: 'current',
    holder: { directoryState: 'enabled', directoryStateOn: null, leavesOn: '2026-12-15', leaveConfirmed: false },
    pendingApprovalCount: 1, recordUrl: 'https://product.example.org/app/records/business-application/app-1',
  } satisfies OwnerAssignmentItem;
  const [person] = groupByPerson([item]);
  assert.equal(person.leaveConfirmed, false);
  assert.equal(groupByPerson([{ ...item, holder: { ...item.holder, leaveConfirmed: undefined } }])[0].leaveConfirmed, null);
});

test("the person page says what a leave does to the approvals, in the leavers list's words, and never that they do not move", () => {
  const them = personLeaveNote(false);
  assert.ok(them.startsWith('From the leave date, open approvals that wait only on them are asked again of the deputy or another holder who can answer.'), them);
  assert.ok(them.includes('A leave someone else reports counts once the person or a platform admin confirms it.'), them);
  assert.ok(!/do not move|yet\./.test(them), them);
  assert.ok(personLeaveNote(true).includes('wait only on you') && personLeaveNote(true).includes('once you or a platform admin confirm it'));
  assert.ok(them.includes(NEVER_MOVES) && personLeaveNote(true).includes(NEVER_MOVES), them);
  for (const text of [them, personLeaveNote(true)]) assert.ok(!/20\d\d|disabled|deleted/.test(text), text);
});

test('the approvals figure caption changes once the leave has begun', () => {
  const today = '2026-11-27';
  assert.equal(roleApprovalsCaption(false, leaveHasBegun({ leavesOn: '2026-11-27', leaveConfirmed: true }, today)), 'Pending, asking their roles');
  assert.equal(roleApprovalsCaption(true, leaveHasBegun({ leavesOn: '2026-11-20', leaveConfirmed: null }, today)), 'Pending, asking your roles');
  assert.equal(roleApprovalsCaption(false, leaveHasBegun({ leavesOn: '2026-12-15', leaveConfirmed: true }, today)), 'Pending, would move if they leave');
  assert.equal(roleApprovalsCaption(false, leaveHasBegun({ leavesOn: '2026-11-27', leaveConfirmed: false }, today)), 'Pending, would move if they leave');
  assert.equal(roleApprovalsCaption(false, leaveHasBegun({ leavesOn: null, directoryState: 'disabled' }, today)), 'Pending, asking their roles');
  assert.equal(roleApprovalsCaption(true, leaveHasBegun(null, today)), 'Pending, would move if you leave');
});

test('a role not shown the leave date reads a caption and a note that hold either way (wave 5 verify round)', () => {
  const today = '2026-11-28';
  // What the server sends a PMO about a holder whose confirmed leave began today: no date, no confirmation.
  const hidden = { leavesOn: null, leaveConfirmed: null, directoryState: 'enabled' as const };
  assert.equal(leaveBegunShown(hidden, today, false), null);
  assert.equal(roleApprovalsCaption(false, leaveBegunShown(hidden, today, false)), 'Pending, asking their roles');
  // The same holder as the person or a platform admin sees them.
  assert.equal(leaveBegunShown({ leavesOn: today, leaveConfirmed: true, directoryState: 'enabled' }, today, true), true);
  assert.equal(leaveBegunShown(hidden, today, true), false);
  assert.equal(roleApprovalsCaption(false, leaveBegunShown(hidden, today, true)), 'Pending, would move if they leave');
  // An account that is off is shown to every reader.
  assert.equal(leaveBegunShown({ leavesOn: null, leaveConfirmed: null, directoryState: 'disabled' }, today, false), true);
  const note = personLeaveNote(false, false);
  assert.ok(note.startsWith('A leave date is shown only to the person and to platform admins. From the leave date, open approvals that wait only on them'), note);
  assert.ok(!/20\d\d|disabled|deleted|has begun/.test(note), note);
  assert.ok(personLeaveNote(false).startsWith('From the leave date'));
});
