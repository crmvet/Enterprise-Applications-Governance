// "Hand to someone else" (reassign_approval_request, tool 106; docs/plan/wave-9.md, W9-03). A person the request asks,
// the decision's proposer or a platform admin hands a pending request to another holder of the same role who may
// answer it. It changes who is asked, never who may answer: any holder of the role may still answer, and the request
// keeps its Expires On. The sheet opens with the engine's dry run, which lists the role's holders and deputies; a holder
// the engine would refuse shows greyed with the engine's reason. The reason is typed (10 to 500 characters), shown to
// the person and kept. No AI client can hand a request off: the tool is served on the person entry only, and the page
// offers it only where the read marks the request reassignable for the signed-in person.
//   HandOffAction   the decision page's hook under a request (pages/Decision.tsx RecordRow): the hand-off line and the button
//   HandOffLine     the request line words, for Approvals
//   HandOffHost     holds one sheet for a list (Approvals, My work): a hand-off cancels the request, the list reads again
//                   and the row's ID changes, so a sheet inside the row would vanish with the engine's answer
//   HandOffButton   the row's button: opens the host's sheet, or a sheet of its own outside a host
//   ReassignSheet   the sheet itself, which the decision page and the health board use directly
import { UserRoundPlus } from 'lucide-react';
import { createContext, useContext, useEffect, useRef, useState, type ReactElement, type ReactNode } from 'react';
import { ActionSheet, Field, useWriteAction } from '../../components/actions';
import { Muted } from '../../components/blocks';
import { PersonChoice } from '../../components/personChoice';
import { Button } from '../../components/ui/button';
import { Textarea } from '../../components/ui/textarea';
import type { ApprovalHandoff, ReassignApprovalRequestResult } from '../../data/contracts';
import { fmtDateTime } from '../../data/format';
import { useSession } from '../../data/session';
import { candidateRows, handoffLine, mayHandOff, REASON_MAX, reasonProblem } from './handoff';
import { Sticky } from './parts';

// The line under a handed-off request: "Handed to Jason Brooks by Sarah Mitchell on 6 Dec", with the reason.
export function HandOffLine({ handoff }: { handoff: ApprovalHandoff | null | undefined }) {
  const line = handoffLine(handoff);
  if (!line) return null;
  return (
    <span className="text-xs text-navy">
      {`${line}.`}
      {handoff?.reason && <span className="text-navy-2">{` "${handoff.reason}"`}</span>}
      <span className="text-navy-3"> Anyone who holds the role may still answer.</span>
    </span>
  );
}

// The decision page's hook: the hand-off line, and the button where the read says the person may hand it off.
export function HandOffAction(props: {
  record: { approvalRecordId: string; outcome: { meaning: string }; reassignable?: boolean; handoff?: ApprovalHandoff | null; expiresOn: string | null };
  asked: string;
  decision: { recordNumber: string | null; statement: string };
}) {
  const session = useSession();
  const offer = mayHandOff(session, props.record);
  return (
    <>
      {props.record.outcome.meaning === 'pending' && <HandOffLine handoff={props.record.handoff} />}
      <Sticky show={offer}>
        <span className="mt-1 flex flex-wrap items-center gap-2">
          <ReassignSheet approvalRecordId={props.record.approvalRecordId} asked={props.asked} expiresOn={props.record.expiresOn} decision={props.decision} />
        </span>
      </Sticky>
    </>
  );
}

export interface HandOffRequest {
  approvalRecordId: string;
  // Who the request asks, in words ("the business owner").
  asked: string;
  expiresOn: string | null;
  decision: { recordNumber: string | null; statement: string };
}

const HandOffContext = createContext<((request: HandOffRequest, from: HTMLElement | null) => void) | null>(null);

// One hand-off sheet for every row of a list, mounted outside the rows, so it keeps the engine's answer after the list
// reads again. When it closes, the focus goes back to the button that opened it, or to the page when the row is gone.
export function HandOffHost({ children }: { children: ReactNode }) {
  const [request, setRequest] = useState<HandOffRequest | null>(null);
  const [open, setOpen] = useState(false);
  const from = useRef<HTMLElement | null>(null);
  const openFor = (r: HandOffRequest, el: HTMLElement | null) => {
    from.current = el;
    setRequest(r);
    setOpen(true);
  };
  const onOpenChange = (next: boolean) => {
    setOpen(next);
    if (next) return;
    window.setTimeout(() => {
      const el = from.current;
      if (el && el.isConnected) el.focus();
      else document.getElementById('main')?.focus();
    }, 0);
  };
  return (
    <HandOffContext.Provider value={openFor}>
      {children}
      {request && <ReassignSheet key={request.approvalRecordId} {...request} open={open} onOpenChange={onOpenChange} />}
    </HandOffContext.Provider>
  );
}

function handOffLabel(r: HandOffRequest): string {
  const name = r.decision.recordNumber ? `decision ${r.decision.recordNumber}` : r.decision.statement ? `"${r.decision.statement}"` : 'the decision';
  return `Hand to someone else: ${r.asked}, on ${name}`;
}

// The button on a row: opens the list's one sheet (HandOffHost), or a sheet of its own where no host holds one.
export function HandOffButton({ request }: { request: HandOffRequest }) {
  const openFor = useContext(HandOffContext);
  if (!openFor) return <ReassignSheet {...request} />;
  return (
    <Button size="sm" variant="outline" aria-haspopup="dialog" aria-label={handOffLabel(request)} onClick={e => openFor(request, e.currentTarget)}>
      <UserRoundPlus aria-hidden />
      Hand to someone else
    </Button>
  );
}

export function ReassignSheet(props: HandOffRequest & {
  trigger?: ReactElement;
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  onDone?: (result: ReassignApprovalRequestResult) => void;
}) {
  const [to, setTo] = useState<string | null>(null);
  const [reason, setReason] = useState('');
  const names = useRef(new Map<string, string>());
  const when = props.expiresOn ? fmtDateTime(props.expiresOn) : null;
  const toName = to ? names.current.get(to) ?? 'the person you picked' : 'the person you pick';
  return (
    <ActionSheet
      tool="reassign_approval_request" site="pages/work-approvals/ReassignSheet#ReassignSheet"
      title="Hand to someone else"
      description={`Hand the request to ${props.asked} to another holder who may answer it. It changes who is asked, never who may answer: anyone who holds the role may still answer${when ? `, until ${when}` : ''}.`}
      open={props.open}
      onOpenChange={props.onOpenChange}
      trigger={props.open !== undefined ? undefined : props.trigger ?? (
        <Button size="sm" variant="outline" aria-label={handOffLabel(props)}>
          <UserRoundPlus aria-hidden />
          Hand to someone else
        </Button>
      )}
      input={() => {
        if (!to) return { problem: 'Pick the person to hand it to.', field: 'toPrincipalId' };
        const problem = reasonProblem(reason);
        if (problem) return { problem, field: 'reason' };
        return { approvalRecordId: props.approvalRecordId, toPrincipalId: to, reason: reason.trim() };
      }}
      submitLabel="Hand it off"
      preview="Check"
      confirm={{
        title: 'Hand it off?',
        body: `The open request is canceled and a new one asks ${toName}, with the same time to answer. They read your reason. Anyone who holds the role may still answer, on the decision page.`,
        confirmLabel: 'Hand it off',
      }}
      onDone={data => props.onDone?.(data)}
    >
      <div className="flex flex-col gap-1 rounded-md border border-line bg-background px-3 py-2.5">
        <span className="text-xs font-semibold tracking-[0.04em] text-navy-3 uppercase">{props.decision.recordNumber ? `Decision ${props.decision.recordNumber}` : 'The decision'}</span>
        <span className="text-sm font-semibold text-navy [overflow-wrap:anywhere]">{props.decision.statement || 'A decision without a statement'}</span>
      </div>
      <Candidates approvalRecordId={props.approvalRecordId} value={to} onChange={setTo} names={names.current} />
      <Field label="Reason" name="reason" required hint={`Shown to the person you hand it to, and kept on the request. ${REASON_MAX} characters at most.`}>
        {p => <Textarea {...p} rows={3} maxLength={REASON_MAX} value={reason} onChange={e => setReason(e.target.value)} />}
      </Field>
    </ActionSheet>
  );
}

// The engine's dry run with no person: who it may be handed to. Read once when the sheet opens; nothing is written.
function Candidates({ approvalRecordId, value, onChange, names }: { approvalRecordId: string; value: string | null; onChange: (id: string) => void; names: Map<string, string> }) {
  const list = useWriteAction('reassign_approval_request', { refresh: false });
  const { run } = list;
  useEffect(() => { void run({ approvalRecordId }, { preview: true }); }, [approvalRecordId, run]);
  if (!list.envelope) return <Muted>Reading who may answer it</Muted>;
  if (!list.envelope.ok) {
    return <p className="m-0 text-sm text-navy-2" role="alert">{`The engine would not hand it off: ${list.envelope.error.message}`}</p>;
  }
  const rows = candidateRows(list.envelope.data.candidates);
  for (const r of rows) names.set(r.objectId, r.name);
  if (!rows.length) return <p className="m-0 text-sm text-navy-2">Nobody else holds the role it asks, so there is nobody to hand it to.</p>;
  return (
    <PersonChoice
      legend="Hand it to"
      name={`reassign-${approvalRecordId}`}
      required
      rows={rows.map(r => ({ objectId: r.objectId, name: r.name, relation: r.holds, enabled: r.mayAnswer, whyNot: r.whyNot }))}
      value={value}
      onChange={onChange}
      hint="The engine runs the answer check as each person now. Someone it would refuse is greyed, with the reason."
    />
  );
}
