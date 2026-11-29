// Writes the two fixture presets with four and two tiers (document 21, B21-12) from Balanced's source rows:
//   fixtures/presets/fixture-four-tiers  (overlay on Balanced: Tier 4 at rank 4 with every row tier 3 has)
//   fixtures/presets/fixture-two-tiers   (full preset that extends Balanced: tier 3 retired, its rows moved to tier 2)
// Run from src/: node fixtures/tier-presets.gen.mjs. The files are checked in; run it again when Balanced's tier rows change.
// Fictional data only: neither preset ships.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const src = path.dirname(here);
const balanced = path.join(src, 'config', 'presets', 'balanced');
const out = path.join(here, 'presets');

function read(file) {
  return JSON.parse(fs.readFileSync(path.join(balanced, file), 'utf8'));
}

const tierScoped = ['approval-rule', 'decision-right', 'documentation-requirement', 'gate-requirement', 'gate-policy', 'review-cadence', 'separation-rule'];
const rowsOf = {};
for (const entity of tierScoped) rowsOf[entity] = read(entity + '.json').rows;
const questions = read('tier-question.json').rows;
const vocabulary = read('vocabulary-mapping.json').rows;

function relabel(value, from, to) {
  if (typeof value !== 'string') return value;
  return value
    .split('Tier ' + from).join('Tier ' + to)
    .split('tier ' + from).join('tier ' + to)
    .split('tier-' + from).join('tier-' + to);
}

function valuesOf(row, from, to, tierKey) {
  const values = {};
  for (const [k, v] of Object.entries(row)) {
    if (k === 'key' || k === '$comment') continue;
    if (k === 'tierKey') values[k] = tierKey;
    else if (k === 'label' || k === 'description') values[k] = relabel(v, from, to);
    else values[k] = v;
  }
  return values;
}

function write(folder, preset, patch) {
  const dir = path.join(out, folder);
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, 'preset.json'), JSON.stringify(preset, null, 2) + '\n');
  fs.writeFileSync(path.join(dir, 'patch.json'), JSON.stringify(patch, null, 2) + '\n');
}

// ---- four tiers ----
const four = [];
four.push({
  op: 'upsert',
  entity: 'tier',
  key: 'tier-4',
  values: {
    label: 'Tier 4',
    rank: 4,
    description: 'Fixture tier: runs a regulated or safety-critical process, or holds special category data at scale.',
  },
});
for (const entity of tierScoped) {
  for (const row of rowsOf[entity]) {
    if (row.isActive === false) continue;
    if (row.tierKey === 'tier-3') {
      const key = row.key.includes('tier-3') ? row.key.split('tier-3').join('tier-4') : row.key + '-tier-4';
      four.push({ op: 'upsert', entity, key, values: valuesOf(row, '3', '4', 'tier-4') });
    } else if (row.tierKey === '*') {
      // A wildcard row expanded before the overlay applies, so tier 4 needs its own row of the same values.
      four.push({ op: 'upsert', entity, key: row.key + '-tier-4', values: valuesOf(row, '3', '4', 'tier-4') });
    }
  }
}
four.push({
  op: 'upsert',
  entity: 'tier-answer-option',
  key: 'data-change/critical-system',
  values: {
    label: 'Critical system',
    answerText: 'Changes data in a system that runs a regulated or safety-critical process',
    impliedTierKey: 'tier-4',
    triggers: { reviewTypeKeys: ['architecture', 'security-review'] },
  },
});
four.push({
  op: 'upsert',
  entity: 'tier-answer-option',
  key: 'sensitivity/special-category',
  values: {
    label: 'Special category',
    answerText: 'Special category or regulated personal data at scale',
    impliedTierKey: 'tier-4',
    triggers: { reviewTypeKeys: ['architecture'] },
  },
});

write('fixture-four-tiers', {
  $comment: 'Fictional overlay for fixtures and tests only. Never shipped (the number of tiers is the client\'s choice). Written by fixtures/tier-presets.gen.mjs from Balanced\'s tier 3 rows.',
  schemaVersion: '1.0',
  presetKey: 'fixture-four-tiers',
  label: 'Fixture four tiers',
  description: 'Adds Tier 4 at rank 4 to Balanced, with every row tier 3 has: approval rules, decision rights, documentation and gate requirements, gate policies, review cadences and the separation rule, and two answers that imply it.',
  presetKind: 'overlay',
  extends: null,
  conflictsWith: [],
  areas: ['taxonomy', 'rules', 'gates'],
  productRelease: '0.1.0',
  contentVersion: '1.0.0',
  setupNotes: [],
}, {
  $comment: [
    'Overlays apply after the full preset\'s wildcards expand, so each wildcard row with tierKey * has its own tier 4 row here.',
    'Every row is a copy of a tier 3 row of Balanced with tier 4 in its key, label and tierKey.',
  ],
  schemaVersion: '1.0',
  manifest: { kind: 'patch', presetKey: 'fixture-four-tiers', presetKind: 'overlay', extends: null, conflictsWith: [] },
  operations: four,
});

// ---- two tiers ----
const two = [];
two.push({ op: 'retire', entity: 'tier', key: 'tier-3' });
two.push({
  op: 'upsert',
  entity: 'tier',
  key: 'tier-2',
  values: { description: 'The top tier of this fixture: shared data, internal or restricted data, a whole organization, or an agent that acts.' },
});
for (const q of questions) {
  for (const option of q.answerOptions || []) {
    if (option.impliedTierKey === 'tier-3') {
      two.push({ op: 'upsert', entity: 'tier-answer-option', key: q.key + '/' + option.key, values: { impliedTierKey: 'tier-2' } });
    }
  }
}
function sameBut(a, b) {
  const skip = new Set(['key', 'label', 'description', 'tierKey', '$comment']);
  const keys = new Set([...Object.keys(a), ...Object.keys(b)].filter(k => !skip.has(k)));
  for (const k of keys) if (JSON.stringify(a[k]) !== JSON.stringify(b[k])) return false;
  return true;
}
for (const entity of tierScoped) {
  for (const row of rowsOf[entity]) {
    if (row.isActive === false || row.tierKey !== 'tier-3') continue;
    const twinKey = row.key.split('tier-3').join('tier-2');
    const twin = twinKey !== row.key ? rowsOf[entity].find(r => r.key === twinKey && r.tierKey === 'tier-2') : null;
    if (twin) {
      if (!sameBut(row, twin)) {
        // Tier 2 takes the stricter tier 3 values.
        const values = valuesOf(row, '3', '2', 'tier-2');
        delete values.label;
        delete values.description;
        two.push({ op: 'upsert', entity, key: twin.key, values });
      }
      two.push({ op: 'retire', entity, key: row.key });
    } else {
      two.push({ op: 'upsert', entity, key: row.key, values: { label: relabel(row.label, '3', '2'), tierKey: 'tier-2', ...(row.description ? { description: relabel(row.description, '3', '2') } : {}) } });
    }
  }
}
for (const mapping of vocabulary) {
  if (mapping.sourceEntity === 'tier' && mapping.sourceKey === 'tier-3') two.push({ op: 'retire', entity: 'vocabulary-mapping', key: mapping.key });
}

write('fixture-two-tiers', {
  $comment: 'Fictional full preset for fixtures and tests only. Never shipped (the number of tiers is the client\'s choice). Written by fixtures/tier-presets.gen.mjs from Balanced\'s tier 3 rows.',
  schemaVersion: '1.0',
  presetKey: 'fixture-two-tiers',
  label: 'Fixture two tiers',
  description: 'Balanced with two tiers: tier 3 is retired, and its rows move to tier 2, which keeps the stricter value where both tiers had a row.',
  presetKind: 'full',
  extends: 'balanced',
  conflictsWith: [],
  areas: ['taxonomy', 'rules', 'gates'],
  productRelease: '0.1.0',
  contentVersion: '1.0.0',
  setupNotes: [],
}, {
  $comment: [
    'Applied to Balanced\'s source rows before wildcards expand, so the wildcard rows cover the two tiers left.',
    'A tier 3 row with a tier 2 twin is retired, and the twin takes its values; any other tier 3 row moves to tier 2.',
  ],
  schemaVersion: '1.0',
  manifest: { kind: 'patch', presetKey: 'fixture-two-tiers', presetKind: 'full', extends: 'balanced', conflictsWith: [] },
  operations: two,
});

console.log('four tiers: ' + four.length + ' operations; two tiers: ' + two.length + ' operations');
