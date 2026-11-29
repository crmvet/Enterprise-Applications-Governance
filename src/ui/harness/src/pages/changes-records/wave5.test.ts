// Wave 5: a sent-back change is narrowed with removeAffected and revised only by its creator; a
// linked change is attested on its page and says so on the list.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { ScheduledChange } from '../../data/contracts';
import { attestInput, buildChangeDraft, emptyChangeForm, isChangeCreator, isProblem, linkedAuthorizationText, removedAffected } from './logic';

const APP = '00000000-0000-4000-8000-000000000c01';
const DEP1 = '00000000-0000-4000-8000-000000000c02';
const DEP2 = '00000000-0000-4000-8000-000000000c03';
const PRIYA = '00000000-0000-4000-8000-000000000305';
const HUGO = '00000000-0000-4000-8000-000000000304';

test('an application unticked on an existing draft goes in removeAffected, never one still kept or the change\'s own', () => {
  const form = { ...emptyChangeForm(), title: 'Fleet table refresh', changeTypeKey: 'normal', description: 'Refresh the fleet table.', affected: [{ businessApplicationId: DEP1, impactRoleKey: 'depends-on-change' }] };
  const input = buildChangeDraft(form, APP, 'change-1', [DEP1, DEP2, APP]);
  assert.ok(!isProblem(input));
  if (isProblem(input)) return;
  assert.deepEqual(input.removeAffected, [DEP2]);
  assert.deepEqual(input.affected, [{ businessApplicationId: DEP1, impactRoleKey: 'depends-on-change' }]);
  // A new change has no list to take anything off.
  const fresh = buildChangeDraft(form, APP, undefined, [DEP2]);
  assert.ok(!isProblem(fresh) && fresh.removeAffected === undefined);
  assert.deepEqual(removedAffected([DEP2, DEP2.toUpperCase()], [], APP), [DEP2]);
});

test('only the creator, or the person an AI client drafted it for, revises a sent-back change', () => {
  const engineStamp = {
    actorKind: 'engine' as const,
    principal: { objectId: '00000000-0000-4000-8000-0000000000e0', displayLabel: 'The engine' },
    onBehalfOf: { objectId: HUGO, displayLabel: 'Hugo Brandvold' },
    clientAppLabel: 'Web app',
    stampedOn: '2026-11-27T10:00:00Z',
    draftedBy: { clientAppLabel: 'Claude Code', forPrincipal: { objectId: PRIYA, displayLabel: 'Priya Castell' } },
  };
  const change = { createdBy: { objectId: '00000000-0000-4000-8000-0000000000c9' }, performedBy: engineStamp };
  assert.equal(isChangeCreator(change, PRIYA), true);
  assert.equal(isChangeCreator(change, HUGO), false);
  assert.equal(isChangeCreator({ createdBy: { objectId: PRIYA }, performedBy: null }, PRIYA), true);
  // An AI client's own stamp still names the person it acted for.
  const ai = { createdBy: { objectId: '00000000-0000-4000-8000-0000000000c9' }, performedBy: { ...engineStamp, actorKind: 'ai-client-for-person' as const, onBehalfOf: { objectId: PRIYA, displayLabel: 'Priya Castell' }, draftedBy: null } };
  assert.equal(isChangeCreator(ai, PRIYA), true);
});

test('the attestation sends the change\'s own number, an https link and the state', () => {
  const input = attestInput({ changeRequestId: 'c', externalChangeNumber: 'CHG0042', state: 'authorized', url: ' https://itsm.example.org/change/CHG0042 ', note: ' By the board. ' });
  assert.deepEqual(input, { changeRequestId: 'c', state: 'authorized', evidenceUrl: 'https://itsm.example.org/change/CHG0042', externalChangeNumber: 'CHG0042', note: 'By the board.' });
  const refused = attestInput({ changeRequestId: 'c', externalChangeNumber: null, state: 'authorized', url: 'http://itsm.example.org/x', note: '' });
  assert.ok(isProblem(refused) && refused.field === 'evidenceUrl');
});

test('a linked change says how it stands on the list; a built-in change gets no linked words', () => {
  const base = { mode: 'linked' as const, authorized: false, linkedSource: 'none' as const, status: { label: 'Submitted', meaning: 'submitted' as const } } satisfies Pick<ScheduledChange, 'mode' | 'authorized' | 'linkedSource' | 'status'>;
  assert.equal(linkedAuthorizationText(base), 'Not authorized yet');
  assert.equal(linkedAuthorizationText({ ...base, authorized: true, linkedSource: 'itsm-step' }), 'Authorized: reported by the change tool');
  assert.equal(linkedAuthorizationText({ ...base, authorized: true, linkedSource: 'attestation' }), 'Authorized: attested');
  assert.equal(linkedAuthorizationText({ ...base, mode: 'built-in' }), null);
});
