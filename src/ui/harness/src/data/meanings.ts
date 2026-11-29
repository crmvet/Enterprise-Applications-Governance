// How an engine meaning shows on screen.
//
// WORKING DEFAULT (open design question 1): the pages pick a tone and an icon from the fixed engine meaning,
// never from the label. The label a person reads always comes from configuration (the status row's label).
// If that question is answered no, this table is the one place the pages would change.
import type { Labels } from './configRows';
import type { DeploymentFlags, LifecycleMeaning, StatusMeaning } from './contracts';

export type Tone = 'success' | 'warning' | 'danger' | 'brand' | 'informative' | 'subtle';

export const toneOfMeaning: Record<StatusMeaning, Tone> = {
  // records (intake, change request)
  draft: 'informative',
  submitted: 'brand',
  'in-progress': 'brand',
  completed: 'success',
  rejected: 'danger',
  withdrawn: 'subtle',
  cancelled: 'subtle',
  // decisions
  proposed: 'warning',
  accepted: 'success',
  superseded: 'subtle',
  // registration
  registered: 'brand',
  archived: 'subtle',
  // approvals
  pending: 'warning',
  approved: 'success',
  expired: 'danger',
  'recommendation-only': 'informative',
  // documents
  current: 'success',
  stale: 'warning',
  missing: 'danger',
  // claims
  open: 'warning',
  claimed: 'success',
  dismissed: 'subtle',
  // deployments
  succeeded: 'success',
  'partly-succeeded': 'warning',
  failed: 'danger',
  'not-deployed': 'informative',
  // reviews
  due: 'warning',
  done: 'success',
  // configuration drafts
  activated: 'success',
  discarded: 'subtle',
};

// Lifecycle meanings carry no configured label of their own in the tool output, so the fixed engine words show.
export const lifecycleText: Record<LifecycleMeaning, string> = {
  'pre-live': 'Pre-live',
  live: 'Live',
  retired: 'Retired',
};

export const lifecycleTone: Record<LifecycleMeaning, Tone> = {
  'pre-live': 'brand',
  live: 'success',
  retired: 'subtle',
};

// The four engine flags on a deployment record, in the order the pages list them.
// WORKING DEFAULT (open design question 7): an AI-only code approval never counts as authorization,
// and the shipped gate default flags it. The page shows it as a flag like the other three.
export const flagText: Record<keyof DeploymentFlags, string> = {
  missingApproval: 'Missing approval',
  otherPath: 'Came another way',
  outsideWindow: 'Outside window',
  aiOnlyCodeApproval: 'AI-only code approval',
};

export const flagHelp: Record<keyof DeploymentFlags, string> = {
  missingApproval: 'No authorization where the gate policy expects one.',
  otherPath: 'The route is not an allowed route of the target\'s change path.',
  outsideWindow: 'Finished outside the linked change\'s window.',
  aiOnlyCodeApproval: 'The only code approval came from an AI. It never counts as authorization.',
};

export function activeFlags(flags: DeploymentFlags): (keyof DeploymentFlags)[] {
  return (Object.keys(flagText) as (keyof DeploymentFlags)[]).filter(k => flags[k]);
}

// The link kinds a person never picks (wave 5): itsm-authorization holds a linked change's authorization fact, and only
// the change authorization step writes it (the change tool's step, or a person's attestation on the change page through
// its own sheet). The evidence pickers leave it out, so a plain evidence link never reads as an authorization.
export const STEP_ONLY_LINK_KINDS: ReadonlySet<string> = new Set(['itsm-authorization']);

export function isPickableLinkKind(key: string): boolean {
  return !STEP_ONLY_LINK_KINDS.has(key);
}

// The evidence link kinds a person picks from, in configured order: under Balanced the evidence link, the Purview Audit
// record and the Defender finding (wave 5). The change authorization kind is never among them.
export function evidenceLinkKinds(kinds: Pick<Labels, 'keys' | 'field'>): string[] {
  return kinds.keys().filter(k => kinds.field<string>(k, 'linkCategory') === 'evidence' && isPickableLinkKind(k));
}

// The kind an evidence sheet starts on: the only one there is, else the one kind with no URL pattern, which takes any
// https address (the evidence link under Balanced). A kind with a pattern, such as a Defender finding, is the person's
// choice: get_configuration lists rows by key, so the first kind in the list is not the general one (wave 5). Null
// when no kind is clear, and the person chooses.
export function startingLinkKind(keys: readonly string[], kinds: Pick<Labels, 'field'>): string | null {
  if (keys.length === 1) return keys[0];
  const open = keys.filter(k => !kinds.field<string>(k, 'urlPattern'));
  return open.length === 1 ? open[0] : null;
}

// What never moves when a person can no longer act (P08 step 3), in the words of the engine's record_owner_leave
// answer (NeverMoveWords): a consent and a product role request are never asked of anyone else, and a request nobody
// else can answer stays open. The Owners page, the person page, the leave sheet and the leave check say it.
export const NEVER_MOVES = 'A consent and a product role request never move, and a request nobody else can answer stays open.';
