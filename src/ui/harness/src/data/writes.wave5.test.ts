// The engine's answer to the wave 5 writes, in words: a rejection that sends the work back (answer_approval
// subjectReturned), a linked change's submit and its attestation (record_change_authorization, tool 103), a draft change
// narrowed with removeAffected, and the approvals a leave, the owner check and the daily check move (P08).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { ApprovalMove, Envelope, WriteToolData } from './contracts';
import { NEVER_MOVES } from './meanings';
import { approvalMoveFacts, deputyFact, readEngineAnswer, retryKeyField, returnedWouldText, writeBody } from './writes';

const LENA = { objectId: '00000000-0000-4000-8000-000000000301', displayLabel: 'Laura Bennett' };
const OWEN = { objectId: '00000000-0000-4000-8000-000000000302', displayLabel: 'Mike Donovan' };
const MATEO = { objectId: '00000000-0000-4000-8000-000000000303', displayLabel: 'Jason Brooks' };
const HUGO = { objectId: '00000000-0000-4000-8000-000000000304', displayLabel: 'Greg Wilson' };

const stamp = (principal: { objectId: string; displayLabel: string }) => ({ actorKind: 'person' as const, principal, onBehalfOf: null, clientApp: { appId: '00000000-0000-4000-8000-0000000000ad', label: 'Web app' } });
const engine = { engineVersion: '0.1.0', engineCheckedOn: '2026-11-27T09:00:00Z' };

function ok<T>(data: T, summary = 'Done.'): Envelope<T> {
  return { ok: true, summary, data, asOf: '2026-11-27T09:00:00Z', configurationSetVersion: 3, couldNotRead: [], warnings: [], untrustedFields: [], nextSteps: [], correlationId: 'corr-ok' } as Envelope<T>;
}

const answer = (over: Partial<WriteToolData['answer_approval']>): WriteToolData['answer_approval'] => ({
  recordId: '00000000-0000-4000-8000-000000009001',
  status: { label: 'Rejected', meaning: 'rejected' },
  performedBy: stamp(OWEN),
  isAiCreated: false,
  engineStamp: engine,
  created: false,
  approvalRecordId: '00000000-0000-4000-8000-000000009001',
  decisionId: '00000000-0000-4000-8000-000000004001',
  answer: 'reject',
  answeredAs: { roleKey: 'platform-admin', ownerRoleKey: null },
  isConsultation: false,
  countsTowardRequirement: true,
  decisionStatus: { label: 'Rejected', meaning: 'rejected' },
  openedApprovalRecordIds: [],
  cancelledApprovalRecordIds: [],
  subjectReturned: null,
  ...over,
});

const returned = {
  returned: true,
  subjectKind: 'intake-request' as const,
  subjectId: '00000000-0000-4000-8000-000000005001',
  label: 'IR-0120: Spare parts returns from field vans',
  status: { label: 'Draft', meaning: 'draft' as const },
  returnedTo: LENA,
  text: 'The request goes back to Laura Bennett as a draft.',
  recordUrl: 'https://product.example.org/app/records/intake-request/00000000-0000-4000-8000-000000005001',
};

test('a rejection that sends the request back is said once: the summary says it after the write', () => {
  const summary = 'Your rejection is recorded and counts. The engine rejected the decision, and the request goes back to Laura Bennett as a draft.';
  const a = readEngineAnswer('answer_approval', ok(answer({ subjectReturned: returned }), summary));
  assert.ok(a.kind === 'ok');
  if (a.kind !== 'ok') return;
  assert.equal(a.summary, summary);
  assert.ok(a.facts.includes('The decision is now rejected.'));
  assert.ok(!a.facts.some(f => f.includes('goes back to Laura Bennett')), 'not said twice');
});

test('an answer says once whether it counts: the summary says it after the write, the facts say it on a check (fix round 3 of wave 5)', () => {
  const summary = 'Your rejection is recorded and counts. The engine rejected the decision, and the request goes back to Laura Bennett as a draft.';
  const a = readEngineAnswer('answer_approval', ok(answer({ subjectReturned: returned }), summary));
  assert.ok(a.kind === 'ok');
  if (a.kind !== 'ok') return;
  assert.ok(!a.facts.some(f => /counts? toward the approval/.test(f)), 'the summary already says it counts');
  const advice = readEngineAnswer('answer_approval', ok(answer({ isConsultation: true, countsTowardRequirement: false, decisionStatus: { label: 'Proposed', meaning: 'proposed' } }), 'Your approval is recorded as a consultation answer. It is shown as a recommendation and never counts.'));
  assert.ok(advice.kind === 'ok' && !advice.facts.some(f => /advice|counts? toward/.test(f)), 'the consultation summary already says it never counts');
  // A summary that does not say it, and a check, keep the line.
  const plain = readEngineAnswer('answer_approval', ok(answer({}), 'Done.'));
  assert.ok(plain.kind === 'ok' && plain.facts.includes('Your answer counts toward the approval.'));
  const check = readEngineAnswer('answer_approval', ok(answer({}), 'Your rejection would be recorded, and the engine would reject the decision. Nothing was written (validateOnly).'), true);
  assert.ok(check.kind === 'ok' && check.facts.includes('Your answer would count toward the approval.'));
});

test('a summary without the return sentence gets it as a fact; a check says what would happen', () => {
  const a = readEngineAnswer('answer_approval', ok(answer({ subjectReturned: returned }), 'Your rejection is recorded and counts.'));
  assert.ok(a.kind === 'ok' && a.facts.includes('The request goes back to Laura Bennett as a draft.'));
  const check = readEngineAnswer('answer_approval', ok(answer({ subjectReturned: returned })), true);
  assert.ok(check.kind === 'ok' && check.facts.includes('The request would go back to Laura Bennett as a draft.'));
  assert.equal(returnedWouldText({ returned: true, subjectKind: 'configuration-draft', returnedTo: { displayLabel: 'Ryan Sullivan' } }), 'The configuration draft would be discarded, and Ryan Sullivan could revise it as a new draft.');
  assert.equal(returnedWouldText({ returned: false, subjectKind: null, returnedTo: null }), null);
});

const submit = (over: Partial<WriteToolData['submit_record']>): WriteToolData['submit_record'] => ({
  recordId: '00000000-0000-4000-8000-000000006001',
  status: { label: 'Submitted', meaning: 'submitted' },
  performedBy: stamp(LENA),
  isAiCreated: false,
  engineStamp: engine,
  created: false,
  subjectKind: 'change-request',
  subjectId: '00000000-0000-4000-8000-000000006001',
  decisionId: null,
  approvalsRequested: [],
  standardChangeApplied: null,
  engineAccepted: null,
  ...over,
});

test('a linked change asks nobody here, and the answer says it once', () => {
  const summary = 'Submitted. Nobody is asked here: the change tool authorizes this change.';
  const a = readEngineAnswer('submit_record', ok(submit({}), summary));
  assert.ok(a.kind === 'ok' && a.summary === summary);
  if (a.kind !== 'ok') return;
  assert.ok(!a.facts.includes('Submitted. No approval request was opened.'));
  const check = readEngineAnswer('submit_record', ok(submit({}), 'Would be submitted. Nobody would be asked here: the change tool authorizes this change. Nothing was stored (validateOnly).'), true);
  assert.ok(check.kind === 'ok' && check.facts[0].startsWith('Nobody would be asked here: the change tool authorizes this change.'));
  // A built-in submit that opened nothing still says so.
  const plain = readEngineAnswer('submit_record', ok(submit({}), 'Submitted. 0 approvals are asked.'));
  assert.ok(plain.kind === 'ok' && plain.facts.includes('Submitted. No approval request was opened.'));
});

test('a draft change narrowed with removeAffected says how many came off', () => {
  const data: WriteToolData['save_change_request_draft'] = {
    recordId: '00000000-0000-4000-8000-000000006002',
    status: { label: 'Draft', meaning: 'draft' },
    performedBy: stamp(LENA),
    isAiCreated: false,
    engineStamp: engine,
    created: false,
    mode: 'built-in',
    affectedApplicationIds: [],
    removedAffectedApplicationIds: ['00000000-0000-4000-8000-000000000a01', '00000000-0000-4000-8000-000000000a02'],
    requirementsPreview: { tierKey: 'tier-2', targetStageKey: null, requiresAuthorization: true, gateLevel: null, approvals: [] },
  };
  const a = readEngineAnswer('save_change_request_draft', ok(data));
  assert.ok(a.kind === 'ok' && a.facts.includes('2 applications were taken off the affected list.'));
  const check = readEngineAnswer('save_change_request_draft', ok(data), true);
  assert.ok(check.kind === 'ok' && check.facts.includes('2 applications would be taken off the affected list.'));
});

const move = (over: Partial<ApprovalMove>): ApprovalMove => ({
  approvalRecordId: '00000000-0000-4000-8000-000000007001',
  decisionId: '00000000-0000-4000-8000-000000004002',
  recordNumber: 'DEC-0210',
  statement: 'Field Knowledge MCP Server goes live',
  requirementKey: 'go-live-tier-3',
  moved: true,
  cannotAnswer: [HUGO],
  askedNow: [MATEO],
  newApprovalRecordIds: ['00000000-0000-4000-8000-000000007002'],
  recordUrl: 'https://product.example.org/app/records/decision/00000000-0000-4000-8000-000000004002',
  ...over,
});

test('the approvals a move judged: each with who is asked now, and never the leave date or the cause', () => {
  const facts = approvalMoveFacts([move({})], [move({ approvalRecordId: '00000000-0000-4000-8000-000000007003', recordNumber: 'DEC-0211', statement: 'Visitor log retention', moved: false, askedNow: [], newApprovalRecordIds: [] })], false);
  assert.deepEqual(facts, [
    '1 open approval moved to someone who can answer it.',
    'Nothing is approved by this: the people asked now still decide.',
    'DEC-0210: Field Knowledge MCP Server goes live. Asked now of Jason Brooks.',
    '1 approval stays open, because nobody else can answer it now.',
    'Propose a successor: the successor answers once their ownership decision is accepted.',
    'DEC-0211: Visitor log retention. Nobody can answer it now.',
  ]);
  for (const f of facts) assert.ok(!/leave|left|disabled|deleted|20\d\d/i.test(f), f);
  const check = approvalMoveFacts([move({})], [], true);
  assert.equal(check[0], '1 open approval would move to someone who can answer it.');
  assert.equal(check[2], 'DEC-0210: Field Knowledge MCP Server goes live. It would be asked of Jason Brooks.');
});

const leave = (over: Partial<WriteToolData['record_owner_leave']>): WriteToolData['record_owner_leave'] => ({
  recordId: '00000000-0000-4000-8000-000000008001',
  status: null,
  performedBy: stamp(OWEN),
  isAiCreated: false,
  engineStamp: engine,
  created: false,
  affected: [{ businessApplicationId: '00000000-0000-4000-8000-000000000b01', ownerRoleKey: 'business-owner', hasDeputy: true }],
  ownerCheckReviewIds: [],
  pendingApprovals: 1,
  leaveConfirmed: true,
  approvalsMoveOn: null,
  movedApprovals: [],
  notMovedApprovals: [],
  ...over,
});

test('a statement that ends with a full stop keeps one full stop in a moved line', () => {
  const facts = approvalMoveFacts([move({ statement: 'Go live with the read-only tools for the field service desk.' })], [move({ moved: false, askedNow: [], statement: 'Keep the visitor log.' })], false);
  assert.ok(facts.includes('DEC-0210: Go live with the read-only tools for the field service desk. Asked now of Jason Brooks.'), facts.join(' | '));
  assert.ok(facts.includes('DEC-0210: Keep the visitor log. Nobody can answer it now.'), facts.join(' | '));
  const check = approvalMoveFacts([move({ statement: 'Go live.' })], [], true);
  assert.ok(check.includes('DEC-0210: Go live. It would be asked of Jason Brooks.'), check.join(' | '));
  for (const f of [...facts, ...check]) assert.ok(!f.includes('..'), f);
});

test('the deputies fact names the owner roles it counts, so it reads alone after the moved approvals', () => {
  assert.equal(deputyFact(4, 0), 'Each of the 4 owner roles has a deputy.');
  assert.equal(deputyFact(7, 1), '1 of the 7 owner roles has no deputy.');
  assert.equal(deputyFact(7, 3), '3 of the 7 owner roles have no deputy.');
  assert.equal(deputyFact(3, 3), 'None of the 3 owner roles has a deputy.');
  assert.equal(deputyFact(1, 0), 'The owner role has a deputy.');
  assert.equal(deputyFact(1, 1), 'The owner role has no deputy.');
  const four = Array.from({ length: 4 }, (_, i) => ({ businessApplicationId: `00000000-0000-4000-8000-000000000b0${i}`, ownerRoleKey: 'business-owner', hasDeputy: true }));
  const summary = 'The leave on 2026-11-27 is recorded. 4 owner roles are affected; a successor needs an accepted ownership decision. 4 open approvals moved to someone who can answer them.';
  const answer = readEngineAnswer('record_owner_leave', ok(leave({ affected: four, movedApprovals: [move({})] }), summary));
  assert.ok(answer.kind === 'ok' && answer.facts.includes('Each of the 4 owner roles has a deputy.'));
  assert.ok(answer.kind === 'ok' && !answer.facts.some(f => f === 'Each has a deputy.' || /of them/.test(f)));
});

test('a leave says whether it counts, when its approvals move, and what moved', () => {
  // After the write the engine's summary says the leave is reported, not confirmed, so the page says it only on a check.
  const reported = readEngineAnswer('record_owner_leave', ok(leave({ leaveConfirmed: false }), 'The leave on 2026-11-27 is recorded, as reported. The leave is reported, not confirmed: nothing moves until Greg Wilson or a platform admin confirms it.'));
  assert.ok(reported.kind === 'ok' && !reported.facts.some(f => /not confirmed/.test(f)), reported.kind === 'ok' ? reported.facts.join(' | ') : '');
  const reportedCheck = readEngineAnswer('record_owner_leave', ok(leave({ leaveConfirmed: false })), true);
  assert.ok(reportedCheck.kind === 'ok' && reportedCheck.facts.some(f => f.startsWith('The leave would be reported, not confirmed.')));
  const ahead = readEngineAnswer('record_owner_leave', ok(leave({ approvalsMoveOn: '2026-12-15' })), true);
  assert.ok(ahead.kind === 'ok' && ahead.facts.some(f => f.startsWith('Open approvals that wait only on this person would move on ')));
  // What never moves is said with the day (P08 step 3): a consent and a product role request, and a request nobody
  // else can answer.
  assert.ok(ahead.kind === 'ok' && ahead.facts.some(f => f.startsWith('Open approvals that wait only on this person would move on ') && f.endsWith(` ${NEVER_MOVES}`)));
  // After the write the engine's summary counts the moved requests, so the count is not said twice; each request is.
  const summary = 'The leave on 2026-11-27 is recorded. 1 owner role is affected; a successor needs an accepted ownership decision. 1 open approval moved to someone who can answer it.';
  const today = readEngineAnswer('record_owner_leave', ok(leave({ movedApprovals: [move({})] }), summary));
  assert.ok(today.kind === 'ok');
  if (today.kind !== 'ok') return;
  assert.ok(!today.facts.includes('1 open approval moved to someone who can answer it.'));
  assert.ok(today.facts.includes('DEC-0210: Field Knowledge MCP Server goes live. Asked now of Jason Brooks.'));
  // With no move listed, the count of requests that name the person stays.
  const none = readEngineAnswer('record_owner_leave', ok(leave({ leaveConfirmed: false })));
  assert.ok(none.kind === 'ok' && none.facts.includes('1 pending approval asks this person by name.'));
});

test("an AI client's owner check says what would move; a person's run says what moved", () => {
  const base: WriteToolData['run_owner_check'] = {
    recordId: '00000000-0000-4000-8000-000000008101',
    status: null,
    performedBy: stamp(OWEN),
    isAiCreated: false,
    engineStamp: engine,
    created: true,
    gapCheckRunId: '00000000-0000-4000-8000-000000008101',
    principalsChecked: 12,
    findings: [],
    more: false,
    movedApprovals: [move({})],
    notMovedApprovals: [],
    approvalsMoved: false,
  };
  const ai = readEngineAnswer('run_owner_check', ok(base, '12 owners checked, 0 findings.'));
  assert.ok(ai.kind === 'ok' && ai.facts.includes('1 open approval would move to someone who can answer it.'));
  const person = readEngineAnswer('run_owner_check', ok({ ...base, approvalsMoved: true }, '12 owners checked, 0 findings.'));
  assert.ok(person.kind === 'ok' && person.facts.includes('1 open approval moved to someone who can answer it.'));
});

test('the daily check counts the moved approvals and the records it sent back', () => {
  const counts = { reviewsOpened: 0, reviewsOverdue: 0, documentsStale: 0, decisionsRefreshed: 0, approvalsExpired: 0, approvalsCancelled: 1, approvalsOpened: 1, reminders: 0, escalations: 0, flagNotices: 0, failed: 0 };
  const data: WriteToolData['run_due_state_refresh'] = {
    trigger: 'person',
    dryRun: false,
    counts,
    reviewsOpened: [],
    documentsStale: [],
    approvals: { decisions: 1, expiredRecordIds: [], cancelledRecordIds: ['a'], openedRecordIds: ['b'], moved: [{ approvalRecordId: 'b', movedFrom: 'a', decisionId: 'd', recordUrl: 'https://product.example.org/app/records/decision/d' }] },
    notices: [],
    subjectsReturned: [{ decisionId: 'd2', entity: 'intake-request', rowId: 'r', label: 'IR-0099', recordUrl: 'https://product.example.org/app/records/intake-request/r' }],
    failed: [],
    more: false,
  };
  const a = readEngineAnswer('run_due_state_refresh', ok(data, 'Nothing was due.'));
  assert.ok(a.kind === 'ok');
  if (a.kind !== 'ok') return;
  assert.ok(a.facts.includes('Nothing else was due.'));
  assert.ok(a.facts.includes('1 open approval moved to someone who can answer it.'));
  assert.ok(a.facts.includes('1 record left submitted under a rejected decision went back to its draft.'));
});

test('the attestation takes its retry key in idempotencyKey, and a check sends a fresh one', () => {
  assert.equal(retryKeyField('record_change_authorization'), 'idempotencyKey');
  const input = { changeRequestId: 'c', state: 'authorized', evidenceUrl: 'https://itsm.example.org/change/CHG0042' };
  const sent = writeBody('record_change_authorization', input, false, () => 'key-1');
  assert.equal(sent.idempotencyKey, 'key-1');
  assert.equal(sent.clientRequestId, undefined);
  const checked = writeBody('record_change_authorization', input, true, () => 'key-1', () => 'fresh');
  assert.equal(checked.validateOnly, true);
  assert.equal(checked.idempotencyKey, 'fresh');
});

test('the attestation says whether the change counts as authorized now', () => {
  const data: WriteToolData['record_change_authorization'] = {
    recordId: '00000000-0000-4000-8000-000000009101',
    status: null,
    performedBy: stamp(HUGO),
    isAiCreated: false,
    engineStamp: engine,
    created: true,
    evidenceLinkId: '00000000-0000-4000-8000-000000009101',
    changeRequestId: '00000000-0000-4000-8000-000000006003',
    sourceKind: 'attestation',
    state: 'authorized',
    reportedOn: '2026-11-27T09:00:00Z',
    authorization: { authorized: true, basis: 'attestation', decidingFactId: '00000000-0000-4000-8000-000000009101' },
  };
  const a = readEngineAnswer('record_change_authorization', ok(data, 'The attestation is recorded. Authorized: attested by Greg Wilson.'));
  assert.ok(a.kind === 'ok');
  if (a.kind !== 'ok') return;
  assert.equal(a.facts[0], 'The change counts as authorized now.');
  assert.ok(a.facts[1].startsWith('A deployment recorded from now on takes its missing-approval flag from this.'));
  const retry = readEngineAnswer('record_change_authorization', ok({ ...data, created: false }));
  assert.ok(retry.kind === 'ok' && retry.facts[0] === 'This attestation was recorded already, so nothing new was written.');
  const refused = readEngineAnswer('record_change_authorization', { ok: false, correlationId: 'c', error: { code: 'not_authorized', message: 'Only a holder of an attester role attests this change.', ruleKey: 'change.attester-not-in-role' } });
  assert.ok(refused.kind === 'refused' && refused.ruleKey === 'change.attester-not-in-role');
});
