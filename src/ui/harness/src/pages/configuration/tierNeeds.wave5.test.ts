// Wave 5 (S-10.7): "Check the change" on a draft that adds Tier 4 alone lists what the new tier still needs, from
// the engine's own check: the gate policies it lacks (rule errors V23), the review cadences (cadence.coverage) and the
// tier-scoped rows a lower tier has (tier.rows-missing). The engine's messages below follow the engine's check of
// Balanced with a fourth tier added alone (MCP FlowTests.ATierAddedAloneSaysWhatItStillNeedsAndStoresNothing).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { ConfigurationDiffEntry } from '../../data/contracts';
import { issueText, ruleCheckTitle, tierNeeds, tierNeedsLines, type CheckIssue } from './logic';

const diff: ConfigurationDiffEntry[] = [{ entity: 'tier', key: 'tier-4', op: 'added', before: null, after: { label: 'Tier 4', rank: 4 } }];

const v23 = (changeType: string, stage: string): CheckIssue => ({
  ruleKey: 'V23',
  message: `no gate policy for tier \`tier-4\`, change type \`${changeType}\`, target stage \`${stage}\`. Add a row or a wildcard row that covers it.`,
});
const errors: CheckIssue[] = ['normal', 'standard', 'emergency'].flatMap(c => ['development', 'test', 'production'].map(s => v23(c, s)));

const cadence = (type: string): CheckIssue => ({
  code: 'cadence.coverage',
  ref: type,
  message: `Review Type \`${type}\` has a cadence at tier \`tier-1\`, \`tier-2\`, \`tier-3\` but not at tier \`tier-4\`, so applications at that tier are never reviewed. Add a cadence for each active tier, or a wildcard row.`,
});

const rowsMissing: CheckIssue = {
  code: 'tier.rows-missing',
  ref: 'tier-4',
  message: 'Tier 4 has none of these rows of its own, which a lower tier has: approval rules (tier `tier-3` has 8), decision rights (tier `tier-3` has 4), documentation requirements (tier `tier-3` has 3), gate requirements (tier `tier-3` has 6), separation rules (tier `tier-3` has 1), tier answers that imply it (tier `tier-3` has 5). Add the rows the tier needs (a copy of the lower tier\'s rows is a start), and an answer that implies it, or retire the tier. Gate policies (V23) and review cadences (V29) are checked on their own.',
};

const warnings: CheckIssue[] = [cadence('access-check'), cadence('benefit'), cadence('owner-check'), cadence('tier-check'), rowsMissing, { code: 'request.validate-only', message: 'Nothing was stored.' }];

test('a fourth tier added alone: nine gate policies, four cadences and six kinds of rows it still needs', () => {
  const [needs, ...rest] = tierNeeds(diff, errors, warnings);
  assert.equal(rest.length, 0);
  assert.equal(needs.tierKey, 'tier-4');
  assert.equal(needs.gatePolicies, 9);
  assert.deepEqual(needs.reviewTypeKeys, ['access-check', 'benefit', 'owner-check', 'tier-check']);
  assert.deepEqual(needs.rows.map(r => r.kind), ['approval rules', 'decision rights', 'documentation requirements', 'gate requirements', 'separation rules', 'tier answers that imply it']);
  assert.ok(needs.rows.every(r => r.lowerTierKey === 'tier-3'));
  assert.deepEqual(needs.rows.map(r => r.count), [8, 4, 3, 6, 1, 5]);
});

test('what a fourth tier still needs, in words with labels', () => {
  const [needs] = tierNeeds(diff, errors, warnings);
  const labels: Record<string, string> = { 'tier|tier-3': 'Tier 3', 'review-type|access-check': 'Access check', 'review-type|benefit': 'Benefit review', 'review-type|owner-check': 'Owner check', 'review-type|tier-check': 'Tier check' };
  const lines = tierNeedsLines(needs, (entity, key) => labels[`${entity}|${key}`] ?? key);
  assert.equal(lines[0], 'Gate policies: 9 combinations of change type and target stage have none. The draft cannot be accepted until each one is covered.');
  assert.equal(lines[1], 'Review cadences: Access check, Benefit review, Owner check, Tier check. Without one, applications at this tier are never reviewed on a cadence.');
  assert.equal(lines[2], 'Approval rules: Tier 3 has 8.');
  assert.equal(lines[7], 'Tier answers that imply it: Tier 3 has 5.');
  assert.equal(lines.length, 8);
  for (const line of lines) assert.doesNotMatch(line, /`|tier-\d/);
});

test('a draft that adds a tier with its rows needs nothing more; a check of other rows names no tier', () => {
  assert.deepEqual(tierNeeds(diff, [], [{ code: 'request.validate-only', message: 'Nothing was stored.' }]), []);
  assert.deepEqual(tierNeeds([{ entity: 'setting', key: 'review-request-due-days', op: 'updated', before: { value: 14 }, after: { value: 10 } }], [], []), []);
  // A cadence warning about another tier is not this tier's.
  const other = { ...cadence('benefit'), message: 'Review Type `benefit` has a cadence at tier `tier-1` but not at tier `tier-2`, `tier-3`, so applications at those tiers are never reviewed. Add a cadence for each active tier, or a wildcard row.' };
  assert.deepEqual(tierNeeds(diff, [], [other]), []);
  // A tier already in force that a lower tier outgrew is named by its warning, with no added row.
  assert.deepEqual(tierNeeds([], [], [{ ...rowsMissing, ref: 'tier-2', message: rowsMissing.message.replace('Tier `tier-4`', 'Tier `tier-2`').replace(/tier `tier-3`/g, 'tier `tier-1`') }]).map(n => n.tierKey), ['tier-2']);
});

test('the rules check counts its problems and warnings and reads each line without its code', () => {
  assert.equal(ruleCheckTitle(9, 5), 'The rules check found 9 problems and 5 warnings');
  assert.equal(ruleCheckTitle(1, 0), 'The rules check found 1 problem');
  assert.equal(ruleCheckTitle(0, 1), 'The rules check found 1 problem and 1 warning');
  const labels: Record<string, string> = { 'tier-4': 'Tier 4', 'tier-3': 'Tier 3', emergency: 'Emergency', development: 'Development' };
  const labelOf = (k: string) => labels[k] ?? null;
  assert.equal(
    issueText('V23: no gate policy for tier `tier-4`, change type `emergency`, target stage `development`. Add a row or a wildcard row that covers it.', labelOf),
    'no gate policy for tier "Tier 4", change type "Emergency", target stage "Development". Add a row or a wildcard row that covers it.',
  );
  assert.ok(issueText('tier.rows-missing: Tier 4 has none of these rows of its own, which a lower tier has: approval rules (tier `tier-3` has 8).', labelOf).startsWith('Tier 4 has none'));
  assert.ok(!/^V\d\d:|^[a-z-]+\.[a-z-]+:/.test(issueText('V29: Review Type `benefit` has no cadence.', labelOf)));
});
