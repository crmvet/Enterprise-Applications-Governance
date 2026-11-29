// Tier rows for the unit tests, built from the shipped Balanced preset and the fixture presets under fixtures/presets
// (wave 5): fixture-four-tiers adds Tier 4 at rank 4 with two answers that imply it, and fixture-two-tiers
// retires tier 3 and moves its answers to tier 2. Tiers are configuration rows; these let the tests run four and two.
// Fictional fixture data only, never shipped.
import balancedTiers from '../../../../config/presets/balanced/tier.json';
import balancedQuestions from '../../../../config/presets/balanced/tier-question.json';
import fourTiersPatch from '../../../../fixtures/presets/fixture-four-tiers/patch.json';
import twoTiersPatch from '../../../../fixtures/presets/fixture-two-tiers/patch.json';
import type { ConfigRow } from '../data/configRows';
import type { TierQuestion } from '../data/contracts';

export type TierSet = 'balanced' | 'four' | 'two';

interface Operation {
  op: string;
  entity: string;
  key: string;
  values?: Record<string, unknown>;
}

interface Answer {
  key: string;
  label: string;
  answerText?: string;
  impliedTierKey?: string;
  isActive: boolean;
}

const patchOf = (set: TierSet): Operation[] =>
  set === 'four' ? (fourTiersPatch.operations as Operation[]) : set === 'two' ? (twoTiersPatch.operations as Operation[]) : [];

// The tier rows in get_configuration's shape, in key order as the server returns them: retired rows stay, inactive.
export function tierRows(set: TierSet): ConfigRow[] {
  const rows = new Map<string, ConfigRow>();
  for (const t of balancedTiers.rows) {
    rows.set(t.key, { entity: 'tier', key: t.key, label: t.label, isActive: true, origin: 'shipped', fields: { label: t.label, rank: t.rank, description: t.description } });
  }
  for (const o of patchOf(set).filter(x => x.entity === 'tier')) {
    const was = rows.get(o.key);
    if (o.op === 'retire') {
      if (was) rows.set(o.key, { ...was, isActive: false });
      continue;
    }
    const fields = { ...(was?.fields ?? {}), ...(o.values ?? {}) };
    const label = typeof fields.label === 'string' ? fields.label : was?.label ?? o.key;
    rows.set(o.key, { entity: 'tier', key: o.key, label, isActive: true, origin: 'local', fields });
  }
  return [...rows.values()].sort((a, b) => (a.key < b.key ? -1 : a.key > b.key ? 1 : 0));
}

// The tier questions in get_tier_questions' shape, with the answers each set leaves in force.
export function tierQuestions(set: TierSet): TierQuestion[] {
  const tiers = new Map(tierRows(set).map(t => [t.key, t]));
  const ops = patchOf(set).filter(x => x.entity === 'tier-answer-option');
  return balancedQuestions.rows.map(q => {
    const answers: Answer[] = q.answerOptions.map(a => ({ key: a.key, label: a.label, answerText: a.answerText, impliedTierKey: a.impliedTierKey, isActive: true }));
    for (const o of ops) {
      const [questionKey, answerKey] = o.key.split('/');
      if (questionKey !== q.key) continue;
      const at = answers.findIndex(a => a.key === answerKey);
      if (o.op === 'retire') {
        if (at >= 0) answers[at] = { ...answers[at], isActive: false };
        continue;
      }
      const values = o.values ?? {};
      const merged: Answer = {
        ...(at >= 0 ? answers[at] : { key: answerKey, label: answerKey, isActive: true }),
        ...(typeof values.label === 'string' ? { label: values.label } : {}),
        ...(typeof values.answerText === 'string' ? { answerText: values.answerText } : {}),
        ...(typeof values.impliedTierKey === 'string' ? { impliedTierKey: values.impliedTierKey } : {}),
      };
      if (at >= 0) answers[at] = merged;
      else answers.push(merged);
    }
    return {
      questionKey: q.key,
      text: q.questionText,
      helpText: q.helpText ?? null,
      answers: answers.filter(a => a.isActive && a.impliedTierKey && tiers.get(a.impliedTierKey)?.isActive).map(a => ({
        answerKey: a.key,
        text: a.answerText ?? a.label,
        impliedTier: { key: a.impliedTierKey as string, label: tiers.get(a.impliedTierKey as string)?.label ?? (a.impliedTierKey as string) },
      })),
    };
  });
}
