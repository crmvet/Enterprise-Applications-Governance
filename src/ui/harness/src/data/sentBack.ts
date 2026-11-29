// Work sent back by a rejection (wave 5), in plain words, with no React in it. A rejection of the decision a submit
// opened sends an intake or change request back to whoever submitted it as a draft; a configuration draft is discarded
// to be revised as a new draft; a data use, a copy or a draft application stays as it is and reads its last rejection.
// Every fact comes from the reads (sentBack, lastRejection, subjectReturned); the reasons are text approvers typed, shown
// as plain text only.
import type { PrincipalRef, SentBack } from './contracts';
import { fmtDate } from './format';

// "Owen Achterberg", "Owen Achterberg and Hugo Brandvold", or "An approver" when the read names nobody.
export function rejectedByText(people: readonly PrincipalRef[]): string {
  const names = people.map(p => p.displayLabel || p.objectId).filter(Boolean);
  if (!names.length) return 'An approver';
  if (names.length === 1) return names[0];
  return `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}`;
}

// "Owen Achterberg rejected DEC-0123 on 27 Nov 2026."
export function sentBackLine(sb: SentBack): string {
  const what = sb.recordNumber ?? `the ${sb.decisionType.label.toLowerCase()} decision`;
  const on = sb.decidedOn ? ` on ${fmtDate(sb.decidedOn, sb.decidedOn)}` : '';
  return `${rejectedByText(sb.rejectedBy)} rejected ${what}${on}.`;
}

export type SentBackSubject = 'intake-request' | 'change-request' | 'application-draft' | 'data-use' | 'data-mapping';

// What the person does next, by the kind of record: a request is changed and submitted again; a draft application
// proposes its owners again; a use or a copy is decided again with a new proposal.
export function sentBackNext(kind: SentBackSubject): string {
  switch (kind) {
    case 'intake-request':
      return 'The request is a draft again. Change it and submit it again: the submit opens a new decision, and the rejected one stays on record.';
    case 'change-request':
      return 'The change is a draft again. Change it and submit it again: the submit opens a new authorization decision, and the rejected one stays on record.';
    case 'application-draft':
      return 'The application stays a draft. Propose its owners again on the draft: that opens a new ownership decision.';
    case 'data-use':
      return 'The use stays confirmed, and it needs a decision again. Propose a new decision with what changed.';
    case 'data-mapping':
      return 'The copy stays recorded, and it needs a decision again. Propose a new copy decision with what changed.';
  }
}

// The title the alert carries.
export function sentBackTitle(kind: SentBackSubject): string {
  return kind === 'intake-request' || kind === 'change-request' ? 'Sent back to its draft' : 'The last decision was rejected';
}

// A Discard Reason in words. The engine writes the model values withdrawn and rejected (wave 5); drafts discarded by an
// earlier build may hold a typed reason, shown as written; the activator's own reasons read as they are, with their
// hyphens as spaces.
export function discardReasonText(reason: string | null | undefined): string | null {
  const r = reason?.trim();
  if (!r) return null;
  if (r === 'withdrawn') return 'withdrawn by its admin';
  if (r === 'rejected') return 'its change decision was rejected, so it is revised as a new draft';
  if (/^[a-z][a-z0-9-]{0,63}$/.test(r)) return r.replace(/-/g, ' ');
  return r.replace(/[.!?]+$/, '');
}

// The rationale a revision starts from: "Revises CFG-0012." and the discarded draft's own rationale under it, which
// the person can edit.
export function revisionRationale(recordNumber: string | null, rationale: string | null | undefined): string {
  const head = recordNumber ? `Revises ${recordNumber}.` : 'Revises a discarded draft.';
  const body = rationale?.trim();
  return body ? `${head}\n\n${body}` : head;
}

// The decision type a rejection of which sends its subject back: the intake decision for an intake request,
// the change authorization for a change request, and a configuration draft's change decision. The answer sheet says
// that Reject sends the work back only for these.
export function rejectSendsBack(subjectKind: string, decisionTypeKey: string): 'request' | 'change' | 'configuration-draft' | null {
  if (subjectKind === 'intake-request' && decisionTypeKey === 'intake') return 'request';
  if (subjectKind === 'change-request' && decisionTypeKey === 'change-authorization') return 'change';
  if (subjectKind === 'configuration-draft') return 'configuration-draft';
  return null;
}

// The answer sheet's words for Reject: what a rejection that counts does to the work. Undefined for a
// decision whose rejection changes nothing but itself.
export function rejectNoteText(kind: ReturnType<typeof rejectSendsBack>): string | undefined {
  if (kind === 'request') return 'A rejection sends the request back to its requester as a draft, to revise and submit again.';
  if (kind === 'change') return 'A rejection sends the change back to its creator as a draft, to revise and submit again.';
  if (kind === 'configuration-draft') return 'A rejection discards the draft, and its admin can revise it as a new draft.';
  return undefined;
}

// Sent-back items first, the newest rejection first, then the rest in the order given (get_my_queue already orders
// them so; this keeps a page that merges lists right).
export function sentBackFirst<T extends { sentBack?: SentBack | null }>(items: readonly T[]): T[] {
  const back = items.filter(i => !!i.sentBack);
  const rest = items.filter(i => !i.sentBack);
  back.sort((a, b) => (b.sentBack!.decidedOn ?? '').localeCompare(a.sentBack!.decidedOn ?? ''));
  return [...back, ...rest];
}
