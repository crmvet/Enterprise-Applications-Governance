// One fix request (/app/records/fix-request/<id>; wave 9, W9-04-7): who asked whom to fix which board item, the note and
// the due date, and how it ended. Reads list_fix_requests with fixRequestId; the item's label is computed for the reader
// by the board's own builder, so it is missing when the board no longer lists the item or hides it from them. Writes,
// each where the read allows it: "Done" and "Can't fix this" for the person asked, "Withdraw" for the asker or a
// platform admin (answer_fix_request). The ask never changes the item; its own fix does.
import type { ReactNode } from 'react';
import { recordHref } from '../../app/links';
import { DataStamp, Muted, PageHeader, Panel, TextLink, ToneBadge } from '../../components/blocks';
import type { FixRequest } from '../../data/contracts';
import { fmtDate, fmtDateTime } from '../../data/format';
import { useRead } from '../../data/reads';
import { useSession } from '../../data/session';
import { dataOf } from '../../data/toolClient';
import { Sticky } from '../work-approvals/parts';
import { AnswerFixSheet } from './FixRequestSheets';
import { fixStateText, NOT_ON_BOARD_TEXT } from './logic';

export function FixRequestRecord({ fixRequestId }: { fixRequestId: string }) {
  const state = useRead('list_fix_requests', { fixRequestId });
  const data = dataOf(state);
  const r = data?.items.find(i => i.fixRequestId.toLowerCase() === fixRequestId.toLowerCase()) ?? null;
  const envelope = state.status === 'done' ? state.envelope : undefined;
  if (!r) {
    return (
      <>
        <PageHeader eyebrow="Fix request" title={state.status === 'loading' ? 'Reading the fix request' : 'Fix request not found'} />
        <Panel title="The fix request" state={state} skeletonRows={3}>
          {() => <p className="m-0 text-sm text-navy-2">No fix request has this ID, or you may not read it.</p>}
        </Panel>
      </>
    );
  }
  return <FixRequestView r={r} envelope={envelope} />;
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex flex-col gap-0.5">
      <dt className="text-xs font-semibold tracking-[0.04em] text-navy-3 uppercase">{label}</dt>
      <dd className="m-0 text-sm text-navy [overflow-wrap:anywhere]">{children}</dd>
    </div>
  );
}

function FixRequestView({ r, envelope }: { r: FixRequest; envelope: Parameters<typeof DataStamp>[0]['envelope'] }) {
  const session = useSession();
  const open = r.state === 'open';
  const subject = r.itemLabel ?? 'An item the board no longer lists';
  const item = recordHref(r.itemUrl);
  const answer = open && r.mayAnswer && session.isPerson && session.can('answer_fix_request');
  const withdraw = open && r.mayWithdraw && session.isPerson && session.can('answer_fix_request');
  const facts = { fixRequestId: r.fixRequestId, recordNumber: r.recordNumber, subject, askedBy: r.askedBy?.displayLabel ?? null, askedPerson: r.askedPerson?.displayLabel ?? null };
  return (
    <>
      <PageHeader
        eyebrow={r.recordNumber ? `Fix request ${r.recordNumber}` : 'Fix request'}
        title={subject}
        status={<ToneBadge tone={open ? 'informative' : r.closeReason === 'declined' ? 'warning' : 'success'}>{fixStateText(r)}</ToneBadge>}
        subtitle={`${r.askedBy?.displayLabel ?? 'A person'} asked ${r.askedPerson?.displayLabel ?? 'a person'} to fix this item on the health board. The ask changes nothing on the item: its own fix does.`}
        meta={<DataStamp envelope={envelope} />}
        actions={(
          <>
            <Sticky show={answer}>
              <AnswerFixSheet action="done" fixRequest={facts} />
              <AnswerFixSheet action="declined" fixRequest={facts} />
            </Sticky>
            <Sticky show={withdraw}><AnswerFixSheet action="withdraw" fixRequest={facts} /></Sticky>
          </>
        )}
      />
      <Panel title="The ask">
        <dl className="m-0 grid grid-cols-2 gap-x-6 gap-y-3 narrow:grid-cols-1">
          <Fact label="The item">{item ? <TextLink small href={item}>{subject}</TextLink> : subject}</Fact>
          <Fact label="Signal">{r.signalLabel}</Fact>
          {r.application && <Fact label="Application">{r.application.name}</Fact>}
          <Fact label="Asked of">{r.askedPerson?.displayLabel ?? 'Not known'}</Fact>
          <Fact label="Asked by">{`${r.askedBy?.displayLabel ?? 'Not known'}${r.askedOn ? `, ${fmtDateTime(r.askedOn)}` : ''}`}</Fact>
          <Fact label="Hoped for by">{r.dueOn ? fmtDate(r.dueOn) : 'No date'}</Fact>
          <Fact label="Note">{r.note ?? 'No note'}</Fact>
          {!open && <Fact label="Closed">{`${fixStateText(r)}${r.closedBy ? `, by ${r.closedBy.displayLabel}` : ''}${r.closedOn ? `, ${fmtDateTime(r.closedOn)}` : ''}`}</Fact>}
          {!open && r.closeNote && <Fact label="Answer">{r.closeNote}</Fact>}
        </dl>
        {open && r.stillOnBoard === false && <Muted>{NOT_ON_BOARD_TEXT}</Muted>}
        {open && r.stillOnBoard !== false && r.nextTool && <Muted>The item's own fix is in the product; the ask closes when the person asked answers, or at the daily check once the board no longer lists the item.</Muted>}
      </Panel>
    </>
  );
}
