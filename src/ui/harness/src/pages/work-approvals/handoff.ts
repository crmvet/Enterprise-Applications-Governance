// Wave 9 (W9-03): handing a pending approval request to another holder of the same role, the parts with no React in
// them (tested in handoff.test.ts). A hand-off changes who is asked, never who may answer: any holder of the role may
// still answer, and the engine checks the new person with the same answer check the answer runs. The page offers the
// action only where get_decision or list_approvals says the caller may (reassignable, never true for an AI client), and
// only to a person whose Tool Policy row gives them reassign_approval_request; the engine checks again on the write.
//   handoffLine(handoff)          "Handed to Jason Brooks by Sarah Mitchell on 6 Dec"
//   handedToText(handoff)         "Handed to Jason Brooks", for a holder who still sees the request
//   mayHandOff(session, record)   whether the page offers "Hand to someone else"
//   candidateRows(candidates)     the sheet's list: who may answer first, then the others greyed with the reason
//   reasonProblem(text)           the page's own check of the typed reason (10 to 500 characters)
//   askAgainEndsHandoff(...)      the Ask again sheet's sentence on a handed-off request (W9-03-13)
import type { ApprovalHandoff, PrincipalRef, ReassignCandidate } from '../../data/contracts';
import { fmtDayMonth } from '../../data/format';

export const REASSIGN_TOOL = 'reassign_approval_request';
export const REASON_MIN = 10;
export const REASON_MAX = 500;

const nameOf = (p: PrincipalRef | null | undefined, fallback: string) => p?.displayLabel || p?.objectId || fallback;

// The decision page's request line (W9-03-8): who it was handed to, by whom and on which day.
export function handoffLine(h: ApprovalHandoff | null | undefined, day: (iso: string) => string = fmtDayMonth): string | null {
  if (!h) return null;
  const to = nameOf(h.handedTo, 'another holder');
  const by = h.handedBy ? ` by ${nameOf(h.handedBy, 'a person')}` : '';
  const on = h.handedOn ? ` on ${day(h.handedOn)}` : '';
  return `Handed to ${to}${by}${on}`;
}

// What a holder who still sees the request (any holder of the role may answer) reads on Approvals.
export function handedToText(h: ApprovalHandoff | null | undefined): string | null {
  return h ? `Handed to ${nameOf(h.handedTo, 'another holder')}` : null;
}

// Whether the page offers the hand-off: a person on the web app, whose roles give them the tool, on a pending request the
// read marks reassignable for them. The engine still checks who may hand it off and to whom.
export function mayHandOff(
  session: { isPerson: boolean; can(tool: string): boolean },
  record: { reassignable?: boolean; outcome: { meaning: string } },
): boolean {
  return session.isPerson && session.can(REASSIGN_TOOL) && record.reassignable === true && record.outcome.meaning === 'pending';
}

export interface CandidateRow {
  objectId: string;
  name: string;
  // "Holds the role" or "Deputy".
  holds: string;
  mayAnswer: boolean;
  // Why they may not answer, in the engine's words; null when they may.
  whyNot: string | null;
}

// The dry run's candidate list in the order the sheet shows it: the people who may answer first, by name, then the
// others, by name, each with the engine's reason. A candidate without a person reference is left out.
export function candidateRows(candidates: readonly ReassignCandidate[] | null | undefined): CandidateRow[] {
  return (candidates ?? [])
    .filter(c => !!c.person?.objectId)
    .map(c => ({
      objectId: c.person!.objectId.toLowerCase(),
      name: nameOf(c.person, c.person!.objectId),
      holds: c.holds === 'deputy' ? 'Deputy' : 'Holds the role',
      mayAnswer: c.mayAnswer,
      whyNot: c.mayAnswer ? null : c.whyNot || 'The engine would not take their answer now.',
    }))
    .sort((a, b) => Number(b.mayAnswer) - Number(a.mayAnswer) || a.name.localeCompare(b.name));
}

// The page's own check of the reason before anything is sent; the engine checks the same.
export function reasonProblem(text: string): string | null {
  const t = text.trim();
  if (t.length < REASON_MIN) return `Say why in at least ${REASON_MIN} characters: the person it is handed to reads it.`;
  if (t.length > REASON_MAX) return `Keep the reason to ${REASON_MAX} characters.`;
  return null;
}

// W9-03-13: Ask again on a handed-off request asks as the rules ask, so the hand-off ends. asked is who the request asks
// in words ("the business owner"); role adds the word "role" for a role or owner role request.
export function askAgainEndsHandoff(asked: string, handedTo: string | null | undefined, role = true): string | null {
  if (!handedTo) return null;
  return `Ask again asks ${asked}${role && !/ role$/.test(asked) ? ' role' : ''} again, as the rules ask. The hand-off to ${handedTo} ends.`;
}

// The person a board item's note says the request was handed to ("handed to Jason Brooks on 6 Dec; still expires in 30
// hours"), or null: the board's ask-again action carries no hand-off of its own.
export function handedToFromNote(note: string | null | undefined): string | null {
  const m = /^handed to (.+?) on /.exec(note ?? '');
  return m ? m[1] : null;
}

// My work's line on a request handed to the signed-in person (W9-03-8): "Handed to you by Sarah Mitchell: On leave from 8
// December." Null when the request was not handed to them.
export function handedToYouText(h: ApprovalHandoff | null | undefined, me: string | null): string | null {
  if (!h || !me || h.handedTo?.objectId.toLowerCase() !== me.toLowerCase()) return null;
  const by = nameOf(h.handedBy, 'another person');
  const reason = (h.reason ?? '').trim();
  if (!reason) return `Handed to you by ${by}.`;
  return `Handed to you by ${by}: ${/[.!?]$/.test(reason) ? reason : `${reason}.`}`;
}
