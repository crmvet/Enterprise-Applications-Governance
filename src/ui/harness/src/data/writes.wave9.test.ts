// The engine's answer to the wave 9 writes, in words (docs/plan/wave-9.md): a hand-off keeps the request's time and
// changes who is asked, never who may answer; an ask for a fix changes nothing on the item; an answer closes the ask;
// a team lead lands on the team's board. Fictional names and patterned IDs only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { Envelope, FixRequest, WriteToolData } from './contracts';
import { readEngineAnswer } from './writes';

const person = {
  actorKind: 'person' as const,
  principal: { objectId: '00000000-0000-4000-8000-000000000212', displayLabel: 'Sarah Mitchell' },
  onBehalfOf: null,
  clientApp: { appId: '00000000-0000-4000-8000-0000000000ad', label: 'Web app' },
};

function ok<T>(data: T, summary: string): Envelope<T> {
  return { ok: true, summary, data, asOf: '2026-12-06T09:00:00Z', configurationSetVersion: 3, couldNotRead: [], warnings: [], untrustedFields: [], nextSteps: [], correlationId: 'corr-ok' } as Envelope<T>;
}

const JASON = { objectId: '00000000-0000-4000-8000-000000000214', displayLabel: 'Jason Brooks' };
const RACHEL = { objectId: '00000000-0000-4000-8000-000000001104', displayLabel: 'Rachel Foster' };

test('a hand-off says the old request stays on record and the new one keeps its time', () => {
  const data: WriteToolData['reassign_approval_request'] = {
    request: {
      approvalRecordId: '00000000-0000-4000-8000-000000007002', askedRole: null, askedOwnerRole: { key: 'business-owner', label: 'Business owner' }, askedPerson: null,
      isConsultation: false, requestedOn: '2026-12-06T09:30:00Z', expiresOn: '2026-12-07T15:30:00Z', handedTo: JASON, handedBy: person.principal, reason: 'On leave from 8 December',
    },
    decision: { decisionId: '00000000-0000-4000-8000-000000004000', recordNumber: 'DEC-0213', statement: 'Go live', decisionType: { key: 'go-live', label: 'Go-live' }, status: { label: 'Proposed', meaning: 'proposed' }, recordUrl: '' },
    canceledRecordId: '00000000-0000-4000-8000-000000007001',
    expiresOn: '2026-12-07T15:30:00Z',
    candidates: null,
    performedBy: person,
    dryRun: false,
  };
  const answer = readEngineAnswer('reassign_approval_request', ok(data, "Decision DEC-0213's request to the business owner is handed to Jason Brooks. It still expires in 30 hours; anyone who holds the role may still answer."));
  assert.equal(answer.kind, 'ok');
  if (answer.kind !== 'ok') return;
  assert.match(answer.summary, /handed to Jason Brooks\. It still expires in 30 hours; anyone who holds the role may still answer\./);
  assert.deepEqual(answer.facts, ['The old request is canceled and stays on record. The new one keeps its time to answer.']);
  const check = readEngineAnswer('reassign_approval_request', ok({ ...data, dryRun: true }, 'A dry run.'), true);
  assert.equal(check.kind === 'ok' && check.facts[0], 'The old request would be canceled and stay on record. The new one would keep its time to answer.');
});

const fix: FixRequest = {
  fixRequestId: '00000000-0000-4000-8000-000000009101', recordNumber: 'FIX-0001', signal: 'reviews-overdue', signalLabel: 'Overdue reviews', itemEntity: 'review', itemId: 'r1',
  itemLabel: "Quote Builder's architecture review", itemUrl: null, application: null, askedPerson: RACHEL, askedBy: JASON, askedOn: '2026-12-06T10:00:00Z', note: 'Can you take this review this week?',
  dueOn: null, state: 'open', closeReason: null, closedOn: null, closedBy: null, closeNote: null, stillOnBoard: true, nextTool: 'complete_review', mayAnswer: false, mayWithdraw: true, recordUrl: '',
};

test('an ask for a fix says it changes nothing on the item', () => {
  const data: WriteToolData['ask_for_fix'] = { fixRequest: fix, item: { signal: 'reviews-overdue', entity: 'review', id: 'r1', label: 'REV-0042', subject: "Quote Builder's architecture review", applicationId: null, fixTool: 'complete_review' }, suggested: null, directoryRead: true, performedBy: person, dryRun: false };
  const answer = readEngineAnswer('ask_for_fix', ok(data, "FIX-0001: Rachel Foster is asked to fix Quote Builder's architecture review."));
  assert.equal(answer.kind === 'ok' && answer.summary, "FIX-0001: Rachel Foster is asked to fix Quote Builder's architecture review.");
  assert.deepEqual(answer.kind === 'ok' && answer.facts, ["The ask changes nothing on the item: the board keeps its status until the item's own fix is in."]);
});

test('an answer closes the ask and changes nothing on the item; a withdrawal frees the item for another ask', () => {
  const declined = readEngineAnswer('answer_fix_request', ok({ fixRequest: { ...fix, state: 'closed', closeReason: 'declined' }, closeReason: 'declined', performedBy: person, dryRun: false } satisfies WriteToolData['answer_fix_request'], "FIX-0001 is closed: you can't fix it. Jason Brooks reads your note on the board."));
  assert.deepEqual(declined.kind === 'ok' && declined.facts, ['Nothing on the item changes.']);
  const withdrawn = readEngineAnswer('answer_fix_request', ok({ fixRequest: { ...fix, state: 'closed', closeReason: 'withdrawn' }, closeReason: 'withdrawn', performedBy: person, dryRun: false } satisfies WriteToolData['answer_fix_request'], 'FIX-0001 is withdrawn.'));
  assert.deepEqual(withdrawn.kind === 'ok' && withdrawn.facts, ['The item can be asked of someone else now.', 'Nothing on the item changes.']);
});

test('naming a team lead says where they land, and that what they read does not change', () => {
  const data: WriteToolData['save_team_lead'] = { team: { objectId: '00000000-0000-4000-8000-000000001106', displayLabel: 'Field Apps Support' }, lead: { person: { objectId: '00000000-0000-4000-8000-000000000211', displayLabel: 'Emily Carter' }, canAct: true }, previousLead: null, changed: true, performedBy: person, dryRun: false };
  const answer = readEngineAnswer('save_team_lead', ok(data, 'Emily Carter leads Field Apps Support.'));
  assert.equal(answer.kind === 'ok' && answer.summary, 'Emily Carter leads Field Apps Support.');
  assert.deepEqual(answer.kind === 'ok' && answer.facts, ["The lead lands on the team's health board. What they may read does not change."]);
  const cleared = readEngineAnswer('save_team_lead', ok({ ...data, lead: null, changed: true }, 'Field Apps Support has no team lead now.'));
  assert.deepEqual(cleared.kind === 'ok' && cleared.facts, []);
});
