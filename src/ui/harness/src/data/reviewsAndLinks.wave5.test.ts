// Wave 5: a review the configured trigger opened reads "Opened by the rules: <question>: <answer>" on the Reviews list,
// the review page and Application 360; an answer or a submit that opened reviews says so when the engine's
// summary does not; and the evidence pickers offer the Purview Audit record and the Defender finding under Evidence,
// starting on the general evidence link.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import balancedLinkKinds from '../../../../config/presets/balanced/link-kind.json';
import { descriptionToShow, openedText } from '../pages/owners-reviews/model';
import { labelsOf, type ConfigRow } from './configRows';
import type { Envelope, ReviewOpenedBy, WriteToolData } from './contracts';
import { evidenceLinkKinds, startingLinkKind } from './meanings';
import { openedReviewsFact, readEngineAnswer } from './writes';

const DECISION = '00000000-0000-4000-8000-000000004021';
const openedBy: ReviewOpenedBy = {
  words: 'Opened by the rules: Sensitive data: Restricted.',
  decisionId: DECISION,
  recordNumber: 'DEC-0021',
  answers: [{ questionKey: 'sensitivity', question: 'Sensitive data', answerKey: 'restricted', answer: 'Restricted' }],
  recordUrl: `https://product.example.org/app/records/decision/${DECISION}`,
};

test('a review the rules opened says which tier answer opened it; any other review says its trigger', () => {
  assert.equal(openedText({ trigger: 'tier-answer-trigger', openedBy }), 'Opened by the rules: Sensitive data: Restricted');
  // A server before wave 5 sends no openedBy: the trigger in words.
  assert.equal(openedText({ trigger: 'tier-answer-trigger' }), 'Opened by a tier answer');
  assert.equal(openedText({ trigger: 'tier-answer-trigger', openedBy: null }), 'Opened by a tier answer');
  assert.equal(openedText({ trigger: 'request', openedBy: null }), 'Asked for by a person');
  assert.equal(openedText({ trigger: 'cadence' }), 'Opened by its cadence');
  // The words never carry a second period on a line that adds its own.
  assert.ok(!`${openedText({ trigger: 'tier-answer-trigger', openedBy })}.`.endsWith('..'));
});

test('the review page shows the trigger words once: a Description that only repeats them is left out', () => {
  assert.equal(descriptionToShow({ trigger: 'tier-answer-trigger', openedBy, description: 'Opened by the rules: Sensitive data: Restricted.' }), null);
  assert.equal(descriptionToShow({ trigger: 'tier-answer-trigger', openedBy, description: 'Check the new data flows.' }), 'Check the new data flows.');
  assert.equal(descriptionToShow({ trigger: 'request', openedBy: null, description: '  ' }), null);
  assert.equal(descriptionToShow({ trigger: 'tier-answer-trigger', description: 'Opened by the rules: Sensitive data: Restricted.' }), 'Opened by the rules: Sensitive data: Restricted.');
});

function ok<T>(data: T, summary: string): Envelope<T> {
  return { ok: true, summary, data, asOf: '2026-11-27T09:00:00Z', configurationSetVersion: 3, couldNotRead: [], warnings: [], untrustedFields: [], nextSteps: [], correlationId: 'corr-ok' } as Envelope<T>;
}

const accepted = (openedReviewIds: string[] | undefined): WriteToolData['answer_approval'] => ({
  recordId: '00000000-0000-4000-8000-000000009021',
  status: { label: 'Approved', meaning: 'approved' },
  performedBy: { actorKind: 'person', principal: { objectId: '00000000-0000-4000-8000-000000000306', displayLabel: 'Rachel Foster' }, onBehalfOf: null, clientApp: null },
  isAiCreated: false,
  engineStamp: { engineVersion: '0.1.0', engineCheckedOn: '2026-11-27T09:00:00Z' },
  created: false,
  approvalRecordId: '00000000-0000-4000-8000-000000009021',
  decisionId: DECISION,
  answer: 'approve',
  answeredAs: { roleKey: 'architect', ownerRoleKey: null },
  isConsultation: false,
  countsTowardRequirement: true,
  decisionStatus: { label: 'Accepted', meaning: 'accepted' },
  openedApprovalRecordIds: [],
  cancelledApprovalRecordIds: [],
  subjectReturned: null,
  ...(openedReviewIds ? { openedReviewIds } : {}),
} as WriteToolData['answer_approval']);

test('an acceptance that opened reviews: the engine summary names them, else the sheet says how many', () => {
  const ids = ['00000000-0000-4000-8000-000000009101'];
  assert.equal(openedReviewsFact(ids, 'Approved. The decision is accepted.'), 'The rules opened 1 review: the tier answers name it.');
  assert.equal(openedReviewsFact([...ids, '00000000-0000-4000-8000-000000009102'], ''), 'The rules opened 2 reviews: the tier answers name them.');
  assert.equal(openedReviewsFact(ids, 'Approved. The rules opened the architecture review of Field Visit Planner: the tier answers name it.'), null);
  assert.equal(openedReviewsFact([], 'Approved.'), null);
  assert.equal(openedReviewsFact(undefined, 'Approved.'), null);

  const named = readEngineAnswer('answer_approval', ok(accepted(ids), 'Approved. The decision is accepted. The rules opened the architecture review of Field Visit Planner: the tier answers name it.'));
  assert.equal(named.kind === 'ok' && named.facts.some(f => /rules opened/.test(f)), false);
  const counted = readEngineAnswer('answer_approval', ok(accepted(ids), 'Approved. The decision is accepted.'));
  assert.equal(counted.kind === 'ok' && counted.facts.includes('The rules opened 1 review: the tier answers name it.'), true);
  // A server before wave 5 sends no openedReviewIds: nothing is said.
  const older = readEngineAnswer('answer_approval', ok(accepted(undefined), 'Approved. The decision is accepted.'));
  assert.equal(older.kind === 'ok' && older.facts.some(f => /rules opened/.test(f)), false);
});

// Balanced's link kinds as get_configuration returns them: in key order.
const linkKindRows: ConfigRow[] = balancedLinkKinds.rows
  .map(r => ({ entity: 'link-kind', key: r.key, label: r.label, isActive: true, origin: 'shipped' as const, fields: { ...r } as Record<string, unknown> }))
  .sort((a, b) => (a.key < b.key ? -1 : 1));

test('the evidence pickers list the Purview Audit record and the Defender finding under Evidence, never the change tool authorization', () => {
  const kinds = labelsOf(linkKindRows);
  const evidence = evidenceLinkKinds(kinds);
  assert.deepEqual([...evidence].sort(), ['defender-finding', 'evidence-url', 'purview-audit-record']);
  assert.equal(kinds.label('purview-audit-record'), 'Purview Audit record');
  assert.equal(kinds.label('defender-finding'), 'Defender finding');
  assert.equal(evidence.includes('itsm-authorization'), false);
  // Each new kind keeps a wrong link out with its own pattern.
  assert.match(kinds.field<string>('defender-finding', 'urlPattern') ?? '', /security/);
  assert.match(kinds.field<string>('purview-audit-record', 'urlPattern') ?? '', /purview/);
});

test('an evidence sheet starts on the general evidence link, not on the first kind by key', () => {
  const kinds = labelsOf(linkKindRows);
  const evidence = evidenceLinkKinds(kinds);
  // Rows come in key order, so a Defender finding is listed first; a sheet with no picker must not send it.
  assert.equal(evidence[0], 'defender-finding');
  assert.equal(startingLinkKind(evidence, kinds), 'evidence-url');
  assert.equal(startingLinkKind(['defender-finding'], kinds), 'defender-finding');
  assert.equal(startingLinkKind(['defender-finding', 'purview-audit-record'], kinds), null);
  assert.equal(startingLinkKind([], kinds), null);
});
