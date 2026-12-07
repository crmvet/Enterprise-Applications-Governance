// Asking a named person to fix one health board item (wave 9, W9-04; docs/plan/wave-9.md). The ask is a record of its
// own (Fix Request, FIX-0001): it shows in the asked person's My work and on the board, and closes when they answer,
// when the asker withdraws it, or when the daily check finds the item gone. It never fixes anything: only the item's own
// write tools change it, and the engine checks them as it always does. Both writes are served only to a person.
//   AskFixSheet      ask_for_fix (tool 107): the engine's suggested people (who can fix it, and why not for the others),
//                    a note and a due date. A platform admin, a PMO, the portfolio's accountable person or the team's
//                    lead asks; the board offers it only where get_health gives the item the action.
//   AnswerFixSheet   answer_fix_request (tool 108): "Done" or "Can't fix this" (a note is required) for the person asked,
//                    "Withdraw" for the asker or a platform admin.
import { useEffect, useRef, useState, type ReactElement } from 'react';
import { ActionSheet, Field, useWriteAction } from '../../components/actions';
import { Muted } from '../../components/blocks';
import { PersonChoice } from '../../components/personChoice';
import { Button } from '../../components/ui/button';
import { Input } from '../../components/ui/input';
import { Textarea } from '../../components/ui/textarea';
import type { AnswerFixRequestResult, AskForFixResult, FixAnswerAction, HealthSignalKey } from '../../data/contracts';
import { todayInZone } from '../../data/format';

const NOTE_MAX = 1000;

export interface AskFixItem {
  signal: HealthSignalKey;
  itemEntity: string;
  itemId: string;
  // The item as the board words it for the reader.
  itemLabel: string;
}

export function AskFixSheet(props: { item: AskFixItem; trigger?: ReactElement; onDone?: (result: AskForFixResult) => void }) {
  const [asked, setAsked] = useState<string | null>(null);
  const [note, setNote] = useState('');
  const [dueOn, setDueOn] = useState('');
  const names = useRef(new Map<string, string>());
  const who = asked ? names.current.get(asked) ?? 'the person you picked' : 'the person you pick';
  return (
    <ActionSheet
      tool="ask_for_fix" site="pages/health/FixRequestSheets#AskFixSheet"
      title="Ask someone to fix"
      description="Ask a named person to fix this item. The ask is recorded and shows on the board and in their My work. It changes nothing on the item: the cell keeps its status until the item's own fix is in."
      trigger={props.trigger ?? (
        <Button size="sm" variant="outline" aria-label={`Ask someone to fix: ${props.item.itemLabel}`}>Ask someone to fix</Button>
      )}
      input={() => {
        if (!asked) return { problem: 'Pick the person to ask.', field: 'askedPrincipalId' };
        if (dueOn && dueOn < todayInZone()) return { problem: 'The due date is in the past.', field: 'dueOn' };
        return {
          signal: props.item.signal,
          itemEntity: props.item.itemEntity,
          itemId: props.item.itemId,
          askedPrincipalId: asked,
          ...(note.trim() ? { note: note.trim() } : {}),
          ...(dueOn ? { dueOn } : {}),
        };
      }}
      submitLabel="Ask"
      preview="Check"
      confirm={{
        title: `Ask ${who}?`,
        body: `${who} sees the ask in My work, with your note. The board shows who was asked, and their answer when they give it.`,
        confirmLabel: 'Ask',
      }}
      onDone={data => props.onDone?.(data)}
    >
      <div className="flex flex-col gap-1 rounded-md border border-line bg-background px-3 py-2.5">
        <span className="text-xs font-semibold tracking-[0.04em] text-navy-3 uppercase">The item</span>
        <span className="text-sm font-semibold text-navy [overflow-wrap:anywhere]">{props.item.itemLabel}</span>
      </div>
      <Suggestions item={props.item} value={asked} onChange={setAsked} names={names.current} />
      <Field label="Note" name="note" hint={`What you want, in your words. The person asked reads it. ${NOTE_MAX} characters at most.`}>
        {p => <Textarea {...p} rows={3} maxLength={NOTE_MAX} value={note} onChange={e => setNote(e.target.value)} />}
      </Field>
      <Field label="Due date" name="dueOn" hint="When you hope it is done. Leave it empty for no date.">
        {p => <Input {...p} type="date" min={todayInZone()} value={dueOn} onChange={e => setDueOn(e.target.value)} className="w-[200px]" />}
      </Field>
    </ActionSheet>
  );
}

// The engine's dry run with no person: the people who can fix the item, and why not for the others. Read once when the
// sheet opens; nothing is written.
function Suggestions({ item, value, onChange, names }: { item: AskFixItem; value: string | null; onChange: (id: string) => void; names: Map<string, string> }) {
  const list = useWriteAction('ask_for_fix', { refresh: false });
  const { run } = list;
  useEffect(() => { void run({ signal: item.signal, itemEntity: item.itemEntity, itemId: item.itemId }, { preview: true }); }, [item.signal, item.itemEntity, item.itemId, run]);
  if (!list.envelope) return <Muted>Reading who can fix it</Muted>;
  if (!list.envelope.ok) return <p className="m-0 text-sm text-navy-2" role="alert">{`The engine would not take an ask on this item: ${list.envelope.error.message}`}</p>;
  const data = list.envelope.data;
  const rows = (data.suggested ?? [])
    .filter(s => !!s.person?.objectId)
    .map(s => ({ objectId: s.person!.objectId.toLowerCase(), name: s.person!.displayLabel || s.person!.objectId, relation: s.relation ? s.relation[0].toUpperCase() + s.relation.slice(1) : '', enabled: s.canBeAsked, whyNot: s.canBeAsked ? null : s.whyNot || 'They cannot be asked to fix it.' }))
    .sort((a, b) => Number(b.enabled) - Number(a.enabled) || a.name.localeCompare(b.name));
  for (const r of rows) names.set(r.objectId, r.name);
  return (
    <>
      {rows.length
        ? <PersonChoice legend="Ask" name={`ask-${item.itemId}`} required rows={rows} value={value} onChange={onChange} hint="The engine checks that the person can act, can read the item and can fix it. Someone it would refuse is greyed, with the reason." />
        : <p className="m-0 text-sm text-navy-2">The engine suggests nobody who can fix this item.</p>}
      {!data.directoryRead && <Muted>This install does not read the directory, so only the application's owners and the portfolio's accountable people are suggested.</Muted>}
    </>
  );
}

const ANSWER: Record<FixAnswerAction, { button: string; title: string; submit: string }> = {
  done: { button: 'Done', title: 'Mark it done', submit: 'Mark it done' },
  declined: { button: "Can't fix this", title: "Can't fix this", submit: 'Send' },
  withdraw: { button: 'Withdraw', title: 'Withdraw the ask', submit: 'Withdraw' },
};

export function AnswerFixSheet(props: {
  fixRequest: { fixRequestId: string; recordNumber: string | null; subject: string; askedBy?: string | null; askedPerson?: string | null };
  action: FixAnswerAction;
  trigger?: ReactElement;
  onDone?: (result: AnswerFixRequestResult) => void;
}) {
  const [note, setNote] = useState('');
  const words = ANSWER[props.action];
  const asker = props.fixRequest.askedBy || 'The person who asked';
  const number = props.fixRequest.recordNumber ?? 'The ask';
  const description = props.action === 'done'
    ? `Say that you fixed it. ${number} closes, and ${asker} sees your answer on the board. The board keeps the item until its own fix is in.`
    : props.action === 'declined'
      ? `Say who can fix it, or why it cannot be fixed. ${number} closes, and ${asker} reads your note on the board.`
      : `${number} closes, and ${props.fixRequest.askedPerson || 'the person asked'} no longer sees it in My work. The item can then be asked of someone else.`;
  return (
    <ActionSheet
      tool="answer_fix_request" site="pages/health/FixRequestSheets#AnswerFixSheet"
      title={words.title}
      description={description}
      trigger={props.trigger ?? (
        <Button size="sm" variant={props.action === 'done' ? 'default' : 'outline'} aria-label={`${words.button}: ${props.fixRequest.subject}`}>{words.button}</Button>
      )}
      input={() => {
        if (props.action === 'declined' && !note.trim()) return { problem: 'Say who can fix it, or why it cannot be fixed.', field: 'note' };
        return { fixRequestId: props.fixRequest.fixRequestId, action: props.action, ...(note.trim() ? { note: note.trim() } : {}) };
      }}
      submitLabel={words.submit}
      submitTone={props.action === 'withdraw' ? 'destructive' : 'default'}
      confirm={props.action === 'withdraw' ? { title: 'Withdraw the ask?', body: 'It stays on record as withdrawn.', confirmLabel: 'Withdraw', tone: 'destructive' } : undefined}
      onDone={data => props.onDone?.(data)}
    >
      <div className="flex flex-col gap-1 rounded-md border border-line bg-background px-3 py-2.5">
        <span className="text-xs font-semibold tracking-[0.04em] text-navy-3 uppercase">{number}</span>
        <span className="text-sm font-semibold text-navy [overflow-wrap:anywhere]">{props.fixRequest.subject}</span>
      </div>
      <Field label="Note" name="note" required={props.action === 'declined'} hint={props.action === 'declined' ? `${asker} reads it on the board. ${NOTE_MAX} characters at most.` : `Optional. ${NOTE_MAX} characters at most.`}>
        {p => <Textarea {...p} rows={3} maxLength={NOTE_MAX} value={note} onChange={e => setNote(e.target.value)} />}
      </Field>
    </ActionSheet>
  );
}
