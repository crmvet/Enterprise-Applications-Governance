// Wave 5: four and two risk tiers. The web app reads tiers as configuration rows and orders them by rank, never
// by key or by a count of three. These tests run the fixture presets' four tiers and two tiers through the code the
// register facets, the Overview bars, the intake wizard's tier hint and the Application 360 tier sheet use.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { tierOutcome, buildTierProposal, isProblem } from '../pages/app360/logic';
import { bucketsOf, tierFromAnswers } from '../pages/intake/logic';
import { tierQuestions, tierRows } from '../testing/tierFixtures';
import { inConfiguredOrder, labelsOf, type ConfigRow } from './configRows';

const APP = '10000000-0000-4000-8000-000000000001';
const answer = (questionKey: string, answerKey: string) => ({ [questionKey]: answerKey });

test('four tiers: the labels read tier 4 after tier 3, by rank, and the tier sheet offers all four', () => {
  const tiers = labelsOf(tierRows('four'));
  assert.deepEqual(tiers.keys(), ['tier-1', 'tier-2', 'tier-3', 'tier-4']);
  assert.equal(tiers.label('tier-4'), 'Tier 4');
  assert.ok(tiers.rank('tier-3') < tiers.rank('tier-4'));
  assert.equal(tiers.rank('no-such-tier'), Number.MAX_SAFE_INTEGER);
});

test('two tiers: a retired tier 3 is no longer offered, and its label still reads for old records', () => {
  const tiers = labelsOf(tierRows('two'));
  assert.deepEqual(tiers.keys(), ['tier-1', 'tier-2']);
  assert.equal(tiers.label('tier-3'), 'Tier 3');
  assert.equal(tiers.has('tier-3'), true);
});

test('a tier keyed with any word follows its rank, not its key', () => {
  const critical: ConfigRow = { entity: 'tier', key: 'critical', label: 'Critical', isActive: true, origin: 'local', fields: { label: 'Critical', rank: 4 } };
  // get_configuration returns rows in key order: "critical" comes first.
  const tiers = labelsOf([critical, ...tierRows('balanced')]);
  assert.deepEqual(tiers.keys(), ['tier-1', 'tier-2', 'tier-3', 'critical']);
});

test('the register facets and the Overview bars list four tiers in rank order, with no tier last', () => {
  const tiers = labelsOf(tierRows('four'));
  // The summary's buckets in any order: the page sorts them.
  const buckets = [
    { key: null, label: 'No tier yet', count: 2 },
    { key: 'tier-4', label: 'Tier 4', count: 1 },
    { key: 'tier-2', label: 'Tier 2', count: 9 },
    { key: 'tier-1', label: 'Tier 1', count: 12 },
    { key: 'tier-3', label: 'Tier 3', count: 6 },
  ];
  assert.deepEqual(inConfiguredOrder(buckets, tiers).map(b => b.key), ['tier-1', 'tier-2', 'tier-3', 'tier-4', null]);
  assert.deepEqual(inConfiguredOrder(buckets.filter(b => b.key !== 'tier-3' && b.key !== 'tier-4'), labelsOf(tierRows('two'))).map(b => b.key), ['tier-1', 'tier-2', null]);
  // The demand page's counts by suggested tier use the same rank.
  const items = [{ t: 'tier-4' }, { t: 'tier-1' }, { t: 'tier-4' }, { t: 'tier-3' }];
  const counted = bucketsOf(items, i => ({ key: i.t, label: tiers.label(i.t) }), k => tiers.rank(k));
  assert.deepEqual(counted.map(b => [b.key, b.count]), [['tier-1', 1], ['tier-3', 1], ['tier-4', 2]]);
});

test('the intake wizard: an answer that implies tier 4 wins, and every answer at tier 4 is decisive', () => {
  const questions = tierQuestions('four');
  const tiers = labelsOf(tierRows('four'));
  const known = new Set(tiers.keys());
  const rank = (key: string) => (known.has(key) ? tiers.rank(key) : -1);
  const critical = tierFromAnswers(questions, { ...answer('data-change', 'critical-system'), ...answer('sensitivity', 'restricted') }, rank);
  assert.deepEqual(critical.tier, { key: 'tier-4', label: 'Tier 4' });
  assert.deepEqual(critical.decisive, ['data-change']);
  const both = tierFromAnswers(questions, { ...answer('data-change', 'critical-system'), ...answer('sensitivity', 'special-category') }, rank);
  assert.deepEqual(both.decisive, ['data-change', 'sensitivity']);
  const three = tierFromAnswers(questions, answer('sensitivity', 'restricted'), rank);
  assert.equal(three.tier?.key, 'tier-3');
});

test('the intake wizard with two tiers: the answers that pointed to tier 3 point to tier 2', () => {
  const questions = tierQuestions('two');
  const tiers = labelsOf(tierRows('two'));
  const rank = (key: string) => tiers.rank(key);
  assert.ok(questions.every(q => q.answers.every(a => a.impliedTier.key !== 'tier-3')));
  assert.equal(tierFromAnswers(questions, answer('sensitivity', 'restricted'), rank).tier?.key, 'tier-2');
});

test('the Application 360 tier sheet raises to tier 4 and lowers from it, by rank', () => {
  const tiers = labelsOf(tierRows('four'));
  const rank = (key: string) => tiers.rank(key);
  assert.equal(tierOutcome('tier-4', 'tier-3', rank), 'raise');
  assert.equal(tierOutcome('tier-2', 'tier-4', rank), 'lower');
  assert.equal(tierOutcome('tier-4', 'tier-4', rank), 'confirm');
  const raised = buildTierProposal({
    applicationId: APP,
    tierKey: 'tier-4',
    baseTierKey: 'tier-3',
    computedTierKey: 'tier-3',
    outcomeKeys: ['confirm', 'raise', 'lower'],
    statement: 'Set the tier to Tier 4.',
    context: 'It now runs a regulated process.',
    reason: 'The answers changed.',
    rank,
  });
  assert.ok(!isProblem(raised));
  if (!isProblem(raised)) {
    assert.equal(raised.proposedOutcomeKey, 'raise');
    assert.equal(raised.tierKey, 'tier-4');
  }
});
