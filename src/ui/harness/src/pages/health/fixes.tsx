// The fix of one health board item (wave 8, W8-05-10): each action opens the EXISTING sheet that already takes it, over
// the side panel (Radix keeps nested dialogs, and focus returns to the panel), or links to the page where the action
// sits. The engine checks every write as today; the board adds no new way to write. A success reads the page again in
// place (the shell's refresh), so the cell and the panel update together.
import { useState, type ReactElement } from 'react';
import { hrefTo, recordHref } from '../../app/links';
import { TextLink } from '../../components/blocks';
import { Button } from '../../components/ui/button';
import type { DeploymentItem, HealthFixAction, HealthItem } from '../../data/contracts';
import { useLabels } from '../../data/labels';
import { usePagedRead } from '../../data/reads';
import { useSession } from '../../data/session';
import { AskAgainSheet } from '../demo-admin/AskAgain';
import { CorrectionSheet, RunGapCheckSheet } from '../deployments-places/sheets';
import { ConfirmDocumentSheet, LinkDocumentSheet } from '../guide-log-docs/DocumentSheets';
import type { DocRow } from '../guide-log-docs/documents';
import { ProposeOwnerChangeSheet, RecordLeaveSheet } from '../owners-reviews/OwnerSheets';
import { ProposeOutcomeSheet } from '../owners-reviews/ReviewSheets';
import { ProposeExceptionSheet } from '../Records';
import { handedToFromNote } from '../work-approvals/handoff';
import { ReassignSheet } from '../work-approvals/ReassignSheet';

const same = (a: string | null | undefined, b: string | null | undefined) => !!a && !!b && a.toLowerCase() === b.toLowerCase();

// A fix button: its name starts with its visible words, and says which item it acts on (WCAG 2.5.3).
function fixButton(action: HealthFixAction, item: HealthItem, primary: boolean): ReactElement {
  return (
    <Button size="sm" variant={primary ? 'default' : 'outline'} aria-label={`${action.label}: ${item.label}`}>
      {action.label}
    </Button>
  );
}

// The page an action sits on, as an in-app address, or null.
function pageHref(action: HealthFixAction, item: HealthItem): string | null {
  if (action.route) return action.route.startsWith('/') ? action.route : null;
  if (action.key === 'complete-review' && action.args.reviewId) return hrefTo({ page: 'review', id: action.args.reviewId.toLowerCase() });
  if (action.key === 'claim' || action.key === 'dismiss') return hrefTo({ page: 'gap-check', view: 'open' });
  if (action.key === 'record-signal-decision') return hrefTo({ page: 'measures' });
  return recordHref(item.recordUrl);
}

function PageLink({ action, item, onLeave }: { action: HealthFixAction; item: HealthItem; onLeave: () => void }) {
  const href = pageHref(action, item);
  if (!href) return null;
  return <TextLink small href={href} onClick={onLeave} aria-label={`${action.label}: ${item.label}, on its page`}>{action.label}</TextLink>;
}

// The flagged deployment's fixes need the deployment as the Deployments list reads it: the product has no read of one
// deployment by its ID, so the panel looks it up in its application's deployment history (as its record page does).
function DeploymentFixes({ actions, item, onLeave }: { actions: HealthFixAction[]; item: HealthItem; onLeave: () => void }) {
  const first = actions[0];
  const appId = first.args.businessApplicationId ?? item.applicationId;
  const recordId = first.args.deploymentRecordId ?? item.id;
  const has = (items: DeploymentItem[]) => items.some(i => same(i.deploymentRecordId, recordId));
  const read = usePagedRead('get_deployments', appId ? { latestOnly: false, businessApplicationId: appId, top: 100 } : null, d => d.items, { until: has, maxPages: 10 });
  const found = read.status === 'done' ? read.items.find(i => same(i.deploymentRecordId, recordId)) ?? null : null;
  if (!found) {
    // Still reading, or not among the deployments the person can see: the deployment's own page holds both actions.
    return read.status === 'loading'
      ? <span className="text-xs text-navy-3">Reading the deployment</span>
      : <>{actions.map(a => <PageLink key={a.key} action={a} item={item} onLeave={onLeave} />)}</>;
  }
  return (
    <>
      {actions.map((a, i) => a.key === 'correct-deployment'
        ? <CorrectionSheet key={a.key} record={found} trigger={fixButton(a, item, i === 0)} />
        : <ProposeExceptionSheet key={a.key} deployment={found} trigger={fixButton(a, item, i === 0)} />)}
    </>
  );
}

function LinkDocumentFix({ action, item }: { action: HealthFixAction; item: HealthItem }) {
  const [open, setOpen] = useState(false);
  const docTypes = useLabels('document-type');
  const a = action.args;
  const appId = a.businessApplicationId ?? item.applicationId;
  return (
    <>
      <Button size="sm" aria-label={`${action.label}: ${item.label}`} aria-haspopup="dialog" onClick={() => setOpen(true)}>{action.label}</Button>
      <LinkDocumentSheet
        open={open}
        onOpenChange={setOpen}
        target={appId && a.documentTypeKey ? { app: { id: appId, name: a.applicationName ?? item.label }, typeKey: a.documentTypeKey, typeLabel: a.documentTypeLabel ?? a.documentTypeKey } : null}
        docTypes={docTypes}
      />
    </>
  );
}

function ConfirmDocumentFix({ action, item }: { action: HealthFixAction; item: HealthItem }) {
  const a = action.args;
  const row: DocRow = {
    businessApplicationId: a.businessApplicationId ?? item.applicationId ?? '',
    applicationName: a.applicationName ?? '',
    documentType: { key: a.documentTypeKey ?? '', label: a.documentTypeLabel ?? 'Document' },
    state: (a.documentState === 'draft' ? 'draft' : 'stale') as DocRow['state'],
    documentLinkId: a.documentLinkId ?? null,
    url: a.url ?? null,
    owner: null,
    lastCheckedOn: null,
    staleOn: null,
    requirementKey: null,
    requiredFrom: null,
    isAiCreated: false,
    performedBy: null,
    recordUrl: item.recordUrl ?? '',
  };
  // The button is the sheet's own trigger, so focus goes back to it when the sheet closes (the a11y sweep of the final
  // round of wave 8 found focus on the page body after a controlled open).
  return <ConfirmDocumentSheet row={row} trigger={<Button size="sm" variant="outline" aria-label={`${action.label}: ${item.label}`}>{action.label}</Button>} />;
}

// One action the person may take: the sheet that takes it, or the page where it sits.
function FixAction({ action, item, primary, onLeave }: { action: HealthFixAction; item: HealthItem; primary: boolean; onLeave: () => void }) {
  const session = useSession();
  const a = action.args;
  const appId = a.businessApplicationId ?? item.applicationId;
  switch (action.key) {
    case 'assign-holder':
    case 'name-deputy':
    case 'name-successor':
      if (!appId) break;
      return (
        <ProposeOwnerChangeSheet
          application={{ id: appId, name: a.applicationName ?? item.label }}
          mode={a.mode ?? (action.key === 'name-successor' ? 'replace' : 'add')}
          ownerRoleKey={a.ownerRoleKey}
          isDeputy={a.isDeputy ?? action.key === 'name-deputy'}
          ending={a.endingAssignmentId && a.endingPrincipal ? { assignmentId: a.endingAssignmentId, principal: a.endingPrincipal, isDeputy: !!a.isDeputy } : null}
          suggested={a.suggestedPrincipal ?? null}
          me={session.who}
          trigger={fixButton(action, item, primary)}
        />
      );
    case 'confirm-leave':
      if (!a.leavingPrincipal) break;
      return <RecordLeaveSheet person={a.leavingPrincipal} currentLeavesOn={a.leavesOn ?? null} confirm trigger={fixButton(action, item, primary)} />;
    case 'propose-outcome':
      if (!a.reviewId || !a.decisionType) break;
      return (
        <ProposeOutcomeSheet
          review={{ reviewId: a.reviewId, typeLabel: a.reviewTypeLabel ?? 'Review', applicationName: a.applicationName ?? null }}
          decisionType={a.decisionType}
          trigger={fixButton(action, item, primary)}
        />
      );
    case 'ask-again':
      if (!a.approvalRecordId) break;
      return (
        <AskAgainSheet
          approvalRecordId={a.approvalRecordId}
          state={a.renewState === 'early' ? 'expires-soon' : 'expired'}
          asked={a.asked ?? 'the people it asks'}
          expiresOn={a.expiresOn ?? null}
          decision={{ recordNumber: a.decisionNumber ?? null, statement: a.decisionStatement ?? '' }}
          handedTo={handedToFromNote(item.note)}
          trigger={fixButton(action, item, primary)}
        />
      );
    // Wave 9 (W9-03-11): the second fix of an expiring request. The panel shows it only where the item marks it
    // reassignable for the person (splitActions); the engine still checks.
    case 'hand-off':
      if (!a.approvalRecordId) break;
      return (
        <ReassignSheet
          approvalRecordId={a.approvalRecordId}
          asked={a.asked ?? 'the people it asks'}
          expiresOn={a.expiresOn ?? null}
          decision={{ recordNumber: a.decisionNumber ?? null, statement: a.decisionStatement ?? '' }}
          trigger={fixButton(action, item, primary)}
        />
      );
    case 'link-document':
      return <LinkDocumentFix action={action} item={item} />;
    case 'confirm-document':
      if (!a.documentLinkId) break;
      return <ConfirmDocumentFix action={action} item={item} />;
    case 'run-gap-check':
      return <RunGapCheckSheet trigger={fixButton(action, item, primary)} />;
    default:
      break;
  }
  return <PageLink action={action} item={item} onLeave={onLeave} />;
}

// The fix actions of an item the person may take (the caller filters them by whoami's tools). "Ask someone to fix"
// (wave 9) is not among them: the item's panel holds it, so its sheet outlives the action once the ask is made.
export function FixActions({ actions, item, onLeave }: { actions: HealthFixAction[]; item: HealthItem; onLeave: () => void }) {
  const deployment = actions.filter(a => a.key === 'correct-deployment' || a.key === 'propose-exception');
  const rest = actions.filter(a => !deployment.includes(a));
  return (
    <span className="flex flex-wrap items-center gap-2">
      {rest.map((a, i) => <FixAction key={`${a.key}-${i}`} action={a} item={item} primary={i === 0} onLeave={onLeave} />)}
      {deployment.length > 0 && <DeploymentFixes actions={deployment} item={item} onLeave={onLeave} />}
    </span>
  );
}
