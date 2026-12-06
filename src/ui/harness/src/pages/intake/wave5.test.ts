// Wave 5: a rejected intake request goes back to its requester's draft. The record's progress says it was sent
// back, "Declined" is said only for an accepted decline, and the approver who rejected never reads as the requester.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { intakeDecisionText, intakeProgress, isRequesterOf } from './logic';

const LENA = '00000000-0000-4000-8000-000000000301';
const OWEN = '00000000-0000-4000-8000-000000000302';
const states = (steps: ReturnType<typeof intakeProgress>) => steps.map(s => `${s.label}:${s.state}${s.note ? `:${s.note}` : ''}`);

test('a draft whose intake decision was rejected is sent back, not declined', () => {
  assert.deepEqual(states(intakeProgress('draft', { meaning: 'rejected', label: 'Rejected' }, null)), [
    'Draft:current:Sent back', 'Submitted:todo', 'Intake decision:todo:The last one was rejected', 'Outcome:todo',
  ]);
});

test('"Declined" only for an accepted decline, or a request whose own status is rejected', () => {
  assert.equal(states(intakeProgress('completed', { meaning: 'accepted', label: 'Accepted' }, 'Decline', 'decline')).at(-1), 'Outcome:done:Declined');
  assert.equal(states(intakeProgress('submitted', { meaning: 'accepted', label: 'Accepted' }, 'Accept', 'accept')).at(-1), 'Outcome:done:Accept');
  assert.equal(states(intakeProgress('submitted', { meaning: 'rejected', label: 'Rejected' }, null)).at(-1), 'Outcome:done:Rejected');
  assert.equal(states(intakeProgress('rejected', { meaning: 'rejected', label: 'Rejected' }, null)).at(-1), 'Outcome:done:Declined');
});

test('the intake decision panel words', () => {
  assert.match(intakeDecisionText('rejected', null, true) ?? '', /^Rejected\. The request went back to its requester as a draft/);
  assert.equal(intakeDecisionText('rejected', null, false), 'Rejected. The reason is on the decision.');
  assert.match(intakeDecisionText('accepted', 'decline', false) ?? '', /^Declined\./);
  assert.equal(intakeDecisionText('accepted', 'accept', false), null);
  assert.equal(intakeDecisionText('proposed', null, false), null);
});

test("the engine's stamp after a return names the approver as On Behalf Of; the approver is not the requester", () => {
  const returned = {
    requester: { objectId: LENA, displayLabel: 'Laura Bennett' },
    performedBy: {
      actorKind: 'engine' as const,
      principal: { objectId: '00000000-0000-4000-8000-0000000000e0', displayLabel: 'The engine' },
      onBehalfOf: { objectId: OWEN, displayLabel: 'Mike Donovan' },
      clientAppLabel: 'Web app',
      stampedOn: '2026-11-27T10:00:00Z',
    },
  };
  assert.equal(isRequesterOf(returned, LENA), true);
  assert.equal(isRequesterOf(returned, OWEN), false);
  // The person an AI client drafted it for stays the requester through the drafted by pair.
  const drafted = { requester: null, performedBy: { ...returned.performedBy, draftedBy: { clientAppLabel: 'Claude Code', forPrincipal: { objectId: LENA, displayLabel: 'Laura Bennett' } } } };
  assert.equal(isRequesterOf(drafted, LENA), true);
  assert.equal(isRequesterOf(drafted, OWEN), false);
});
