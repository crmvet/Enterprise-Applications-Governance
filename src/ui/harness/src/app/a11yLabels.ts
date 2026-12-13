// The accessible names of controls whose name says more than their visible words (WCAG 2.2 SC 2.5.3, Label in Name).
// Every name here starts with the words the control shows, as one unbroken run, and then names the row or the page it
// belongs to, so two controls with the same words on one page still have names of their own. A control whose visible
// words say it all gets no name of its own: the builder returns undefined and the control keeps its content as its
// name. Pure functions only; a11yLabels.test.ts checks each against the rule in scripts/a11y-rules.mjs.
import { plural } from '../data/format';

// The trigger of the pages that are not in the bar. On a phone it always shows "More"; on a wide screen it shows
// "More", or the current page when that page is one of them. Both read "More pages" first.
export function menuTriggerLabel(currentPage: string | null): string {
  return currentPage ? `More pages. Current page: ${currentPage}` : 'More pages';
}

// The account button on a phone, which shows only the initials (or an icon when the name gives none).
export function accountLabel(initials: string, name: string): string {
  return initials ? `${initials}: ${name}, signed in. Account and roles` : `${name}, signed in. Account and roles`;
}

// The demo persona switch. It shows "Demo" and then its words: "Acting as <name>" on a wide screen, the first name on
// a phone, where the name adds the persona it acts as. When the server did not apply the persona, the name says so.
export function personaSwitchLabel(props: { shown: string; narrow: boolean; actingAs: string; mismatch: boolean }): string {
  const acting = props.narrow ? `, acting as ${props.actingAs}` : '';
  const mismatch = props.mismatch ? ' The server did not apply this persona.' : '';
  return `Demo: ${props.shown}. Persona switch${acting}.${mismatch}`;
}

// A Go there link of the Demo guide. When it switches the persona first, it shows "<label> as <first name>" and its
// name says what it does; otherwise its label says it all.
export function goThereLabel(label: string, switchTo: { firstName: string; person: string } | null): string | undefined {
  if (!switchTo) return undefined;
  const shown = namesPersona(label, switchTo.firstName) ? label : `${label} as ${switchTo.firstName}`;
  return `${shown}: switches to ${switchTo.person}, then opens the page`;
}

// True when a Go there label already ends with the persona, as in "The Change board, as Brian", so the link adds no
// second "as Brian" (W10-05: the guide showed "The Change board, as Brian as Brian").
export function namesPersona(label: string, firstName: string): boolean {
  return label.trimEnd().toLowerCase().endsWith(` as ${firstName.toLowerCase()}`);
}

// "Confirm it is still true" on a document row: the name names the document and the application, so two on one page
// each say which document they confirm.
export function checkedLabel(typeLabel: string, applicationName: string): string {
  return `Confirm it is still true: the ${typeLabel.toLowerCase()} of ${applicationName}`;
}

// The Roles page's link to a role's owner roles. It shows the sentence ("Through 2 owner roles: 3 decision rights, 1
// approval"); the name adds the role and where the link goes. The role reads as it does inside a sentence.
export function rolesThroughLabel(shown: string, role: string): string {
  return `${shown}, for the ${role}. Shows the owner roles.`;
}

// "Open the 2 rows" on a measure card or a signal row: the name adds the measure or the signal.
export function rowsBehindLabel(rowCount: number, behind: { measure: string } | { signal: number }): string {
  const rows = `Open the ${plural(rowCount, 'row', 'rows')}`;
  return 'measure' in behind ? `${rows} behind ${behind.measure}` : `${rows} behind signal ${behind.signal}`;
}

// "Open the registry" beside an agent's registry-no-owner flag (wave 11): the link to Microsoft's evidence, the agent in
// Microsoft's agent registry. The name adds the registry and the agent, so each agent's link has a name of its own, and
// says the link opens in a new tab, as the link's icon says when the link has no name of its own.
export function registryEvidenceLabel(agentName: string): string {
  return `Open the registry: Microsoft's agent registry, for ${agentName}. Opens in a new tab`;
}
