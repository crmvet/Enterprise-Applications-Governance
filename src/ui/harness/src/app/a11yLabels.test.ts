// The names of app/a11yLabels.ts against WCAG 2.2 SC 2.5.3 as scripts/a11y-rules.mjs checks it: each holds the words
// its control shows as one unbroken run, and starts with them.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { labelInName, words } from '../../scripts/a11y-rules.mjs';
import { accountLabel, checkedLabel, goThereLabel, menuTriggerLabel, namesPersona, personaSwitchLabel, registryEvidenceLabel, rolesThroughLabel, rowsBehindLabel } from './a11yLabels';

// The name passes the rule and starts with the visible words.
function holds(visible: string, label: string | undefined) {
  assert.ok(label, `a name for "${visible}"`);
  const name = label ?? '';
  assert.equal(labelInName(visible, name), true, `"${visible}" in "${name}"`);
  const shown = words(visible);
  assert.deepEqual(words(name).slice(0, shown.length), shown, `"${name}" starts with "${visible}"`);
}

test('the menu trigger: More on a phone, More or the current page on a wide screen', () => {
  assert.equal(menuTriggerLabel(null), 'More pages');
  assert.equal(menuTriggerLabel('Measures'), 'More pages. Current page: Measures');
  // A phone always shows More.
  holds('More', menuTriggerLabel(null));
  holds('More', menuTriggerLabel('Measures'));
  // A wide screen shows More, or the current page when it is one of the pages behind the trigger.
  assert.equal(labelInName('Measures', menuTriggerLabel('Measures')), true);
});

test('the account button on a phone, with and without initials', () => {
  assert.equal(accountLabel('NF', 'Sarah Mitchell'), 'NF: Sarah Mitchell, signed in. Account and roles');
  holds('NF', accountLabel('NF', 'Sarah Mitchell'));
  // With no initials the button shows an icon only, so there are no visible words to hold.
  assert.equal(accountLabel('', 'sarah-web'), 'sarah-web, signed in. Account and roles');
  assert.equal(labelInName('', accountLabel('', 'sarah-web')), null);
});

test('the persona switch, wide, narrow and when the server did not apply the persona', () => {
  const wide = personaSwitchLabel({ shown: 'Acting as Sarah Mitchell', narrow: false, actingAs: 'Sarah Mitchell, application owner', mismatch: false });
  assert.equal(wide, 'Demo: Acting as Sarah Mitchell. Persona switch.');
  holds('Demo Acting as Sarah Mitchell', wide);

  const narrow = personaSwitchLabel({ shown: 'Sarah', narrow: true, actingAs: 'Sarah Mitchell, application owner', mismatch: false });
  assert.equal(narrow, 'Demo: Sarah. Persona switch, acting as Sarah Mitchell, application owner.');
  holds('Demo Sarah', narrow);

  const mismatch = personaSwitchLabel({ shown: 'Acting as yourself', narrow: false, actingAs: 'yourself', mismatch: true });
  assert.equal(mismatch, 'Demo: Acting as yourself. Persona switch. The server did not apply this persona.');
  holds('Demo Acting as yourself', mismatch);
});

test('a Go there link of the Demo guide: a name only when it switches the persona', () => {
  const name = goThereLabel('Measures', { firstName: 'Jason', person: 'Jason Hughes' });
  assert.equal(name, 'Measures as Jason: switches to Jason Hughes, then opens the page');
  holds('Measures as Jason', name);
  assert.equal(goThereLabel('Measures', null), undefined);
});

test('a Go there label that already names the persona gets no second "as" (W10-05)', () => {
  const name = goThereLabel('The Change board, as Brian', { firstName: 'Brian', person: 'Brian Cooper' });
  assert.equal(name, 'The Change board, as Brian: switches to Brian Cooper, then opens the page');
  holds('The Change board, as Brian', name);
  assert.equal(namesPersona('Health, as Jason', 'Jason'), true);
  assert.equal(namesPersona('My work, as Sarah ', 'sarah'), true);
  assert.equal(namesPersona('Measures', 'Jason'), false);
  assert.equal(namesPersona('Approvals asked of Jason', 'Jason'), false);
});

test('Confirm it is still true names the document and the application after the visible words', () => {
  const name = checkedLabel('Runbook', 'Invoice Matching');
  assert.equal(name, 'Confirm it is still true: the runbook of Invoice Matching');
  holds('Confirm it is still true', name);
});

test('the Roles page link to the owner roles names the role after the sentence it shows', () => {
  const shown = 'Through 2 owner roles: 3 decision rights, 1 approval';
  const name = rolesThroughLabel(shown, 'change manager');
  assert.equal(name, 'Through 2 owner roles: 3 decision rights, 1 approval, for the change manager. Shows the owner roles.');
  holds(shown, name);
});

test('Open the rows behind a measure or a signal, at 1 row and at 2', () => {
  assert.equal(rowsBehindLabel(1, { measure: 'Owner coverage' }), 'Open the 1 row behind Owner coverage');
  assert.equal(rowsBehindLabel(2, { measure: 'Owner coverage' }), 'Open the 2 rows behind Owner coverage');
  assert.equal(rowsBehindLabel(1, { signal: 4 }), 'Open the 1 row behind signal 4');
  assert.equal(rowsBehindLabel(2, { signal: 4 }), 'Open the 2 rows behind signal 4');
  holds('Open the 1 row', rowsBehindLabel(1, { measure: 'Owner coverage' }));
  holds('Open the 2 rows', rowsBehindLabel(2, { measure: 'Owner coverage' }));
  holds('Open the 1 row', rowsBehindLabel(1, { signal: 4 }));
  holds('Open the 2 rows', rowsBehindLabel(2, { signal: 4 }));
});

test("the link to Microsoft's agent registry beside a registry-no-owner flag names the registry and the agent", () => {
  const label = registryEvidenceLabel('Expense Assistant');
  assert.equal(label, "Open the registry: Microsoft's agent registry, for Expense Assistant. Opens in a new tab");
  holds('Open the registry', label);
  // Two agents on one page each get a name of their own.
  assert.notEqual(registryEvidenceLabel('Visit Report Agent'), label);
});
