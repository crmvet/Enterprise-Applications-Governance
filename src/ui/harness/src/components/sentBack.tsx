// Work sent back by a rejection (wave 5): the "Sent back" badge and the alert that says who rejected it, why, and what
// to do next. The intake request page, the change request page, a draft application, a data use and a copy share them.
// The reasons are text approvers typed (x-untrusted): React prints them as plain text, never as HTML.
import { Undo2 } from 'lucide-react';
import type { ReactNode } from 'react';
import { recordHref, recordHrefOf } from '../app/links';
import type { SentBack } from '../data/contracts';
import { sentBackLine, sentBackNext, sentBackTitle, type SentBackSubject } from '../data/sentBack';
import { TextLink, ToneBadge } from './blocks';
import { Alert, AlertDescription, AlertTitle } from './ui/alert';

export function SentBackBadge({ sentBack }: { sentBack: SentBack | null | undefined }) {
  if (!sentBack) return null;
  return <ToneBadge tone="warning" icon={<Undo2 aria-hidden />}>Sent back</ToneBadge>;
}

export function SentBackAlert({ sentBack, kind, actions, className }: { sentBack: SentBack | null | undefined; kind: SentBackSubject; actions?: ReactNode; className?: string }) {
  if (!sentBack) return null;
  const href = recordHref(sentBack.recordUrl) ?? recordHrefOf('decision', sentBack.decisionId);
  return (
    <Alert variant="warning" className={className ?? 'mb-4'} role="status">
      <Undo2 aria-hidden />
      <AlertTitle>{sentBackTitle(kind)}</AlertTitle>
      <AlertDescription>
        <div className="flex flex-col gap-2">
          <p className="m-0">{sentBackLine(sentBack)}</p>
          {sentBack.reasons.length > 0 && (
            <ul className="m-0 flex list-none flex-col gap-1 p-0" aria-label="The reasons the approvers gave">
              {sentBack.reasons.map((r, i) => (
                <li key={i} className="border-l-2 border-line-strong pl-2.5 text-sm leading-relaxed whitespace-pre-wrap text-navy [overflow-wrap:anywhere]">{r}</li>
              ))}
            </ul>
          )}
          <p className="m-0">{sentBackNext(kind)}</p>
          <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
            {href && <TextLink href={href}>Open the rejected decision</TextLink>}
            {actions}
          </div>
        </div>
      </AlertDescription>
    </Alert>
  );
}
