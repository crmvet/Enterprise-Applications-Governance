// "Attest the authorization" (wave 5, linked change mode): a person who holds an attester role for a linked change
// records what the change tool says about it, with the link to the change tool's record (record_change_authorization,
// tool 103). The tool is served only on the person entry, never to an AI client: AI never attests. The page shows the
// sheet only when the change's read says the person may attest it now (authorization.linked.canAttest); the engine
// checks the attester role again and refuses anyone else (change.attester-not-in-role). No workflow runs: the change's
// authorization reads from the facts stored on it, and a recorded number alone never counts.
import { useState, type ReactElement } from 'react';
import type { AuthorizationState, ChangeRequestDetail } from '../../data/contracts';
import { ActionSheet, Field } from '../../components/actions';
import { Muted } from '../../components/blocks';
import { Input } from '../../components/ui/input';
import { Textarea } from '../../components/ui/textarea';
import { attestInput, ATTEST_STATE_TEXT } from './logic';
import { SelectField, useSheet } from './parts';

export function AttestAuthorizationSheet(props: { detail: ChangeRequestDetail; trigger: ReactElement; show?: boolean }) {
  const change = props.detail.change;
  const [state, setState] = useState<AuthorizationState>('authorized');
  const [url, setUrl] = useState(change.externalChangeUrl ?? '');
  const [note, setNote] = useState('');
  const reset = () => { setState('authorized'); setUrl(change.externalChangeUrl ?? ''); setNote(''); };
  const sheet = useSheet(reset);
  const roles = props.detail.authorization.linked?.attesterRoles ?? [];
  if (props.show === false && !sheet.open) return null;
  return (
    <ActionSheet
      tool="record_change_authorization" site="pages/changes-records/AttestSheet#AttestAuthorizationSheet"
      title={`Attest the authorization: ${change.title}`}
      description="You record what the change tool says about this change, signed in as yourself, with the link to its record there. The product stores it as a fact and runs no approval of its own. A recorded number alone never counts."
      trigger={props.show === false ? undefined : props.trigger}
      open={sheet.open}
      onOpenChange={sheet.onOpenChange}
      input={() => attestInput({ changeRequestId: change.changeRequestId, externalChangeNumber: change.externalChangeNumber, state, url, note })}
      submitLabel="Attest"
      preview
      confirm={{
        title: `Attest that the change is ${ATTEST_STATE_TEXT[state].toLowerCase()}?`,
        body: (
          <p className="m-0">
            The fact is recorded under your name and is never edited: a later fact replaces it. A deployment recorded from
            now on takes its missing-approval flag from it.
          </p>
        ),
        confirmLabel: 'Attest',
      }}
    >
      <div className="flex flex-col gap-1 rounded-md border border-line bg-background px-3 py-2.5 text-sm text-navy">
        <span>
          Change tool number: <span className="font-semibold">{change.externalChangeNumber ?? 'Not recorded'}</span>
        </span>
        {roles.length > 0 && <Muted>{`Who may attest it: ${roles.map(r => r.label).join(', ')}.`}</Muted>}
      </div>
      <SelectField
        label="What the change tool says"
        name="state"
        value={state}
        onChange={v => setState(v as AuthorizationState)}
        choices={(Object.keys(ATTEST_STATE_TEXT) as AuthorizationState[]).map(k => ({ value: k, label: ATTEST_STATE_TEXT[k] }))}
        required
      />
      <Field label="Link to the change tool's record" name="evidenceUrl" required hint="The full https address of the change, or of the record that shows its authorization. A fact counts only with an https link.">
        {p => <Input {...p} type="url" inputMode="url" value={url} onChange={e => setUrl(e.target.value)} placeholder="https://" maxLength={2000} />}
      </Field>
      <Field label="Note" name="note" hint="Optional, such as who authorized it in the change tool. Stored with the fact.">
        {p => <Textarea {...p} rows={3} maxLength={2000} value={note} onChange={e => setNote(e.target.value)} />}
      </Field>
    </ActionSheet>
  );
}
