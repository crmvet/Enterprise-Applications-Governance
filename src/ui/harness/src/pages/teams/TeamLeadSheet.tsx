// "Name the team lead" (save_team_lead, tool 110; docs/plan/wave-9.md, W9-05). A platform admin names one person who
// leads a team, or clears the lead. The lead lands on the health board narrowed to their team and may ask for fixes on
// its items; what they may read does not change. The sheet lists the team's members first when the directory can be
// read; anyone else is found by name. The engine checks a platform admin signed in as a person, a group the install
// knows and a lead who can act.
//   TeamLeadFact    the team page's line: "Team lead: Emily Carter", "(can no longer act)", or none named
//   TeamLeadSheet   the sheet itself
import { useState, type ReactElement } from 'react';
import { ActionSheet, Field } from '../../components/actions';
import { Muted } from '../../components/blocks';
import { PersonChoice } from '../../components/personChoice';
import { PersonSearchField } from '../../components/people';
import { Button } from '../../components/ui/button';
import { Textarea } from '../../components/ui/textarea';
import type { PrincipalRef, SaveTeamLeadResult, TeamDetail, TeamLead } from '../../data/contracts';
import { leadText, membersFirst } from './logic';

const OTHER = 'other';
const NOBODY = 'nobody';

export function TeamLeadFact({ lead }: { lead: TeamLead | null | undefined }) {
  return (
    <p className="m-0 text-sm text-navy">
      <span className="font-semibold">Team lead: </span>
      {leadText(lead)}
    </p>
  );
}

export function TeamLeadSheet(props: {
  team: { objectId: string; displayLabel: string };
  members: TeamDetail['members'];
  lead: TeamLead | null | undefined;
  trigger?: ReactElement;
  onDone?: (result: SaveTeamLeadResult) => void;
}) {
  const current = props.lead?.person?.objectId.toLowerCase() ?? null;
  const people = membersFirst(props.members, current);
  const [pick, setPick] = useState<string | null>(null);
  const [other, setOther] = useState<PrincipalRef | null>(null);
  const [reason, setReason] = useState('');
  const name = props.team.displayLabel || 'the team';
  const rows = [
    ...people.map(p => ({ objectId: p.objectId, name: p.name, relation: p.objectId === current ? 'Member, the lead now' : 'Member', enabled: true, whyNot: null })),
    { objectId: OTHER, name: 'Someone else', relation: 'Find them by name', enabled: true, whyNot: null },
    ...(props.lead ? [{ objectId: NOBODY, name: 'Nobody', relation: 'Clear the team lead', enabled: true, whyNot: null }] : []),
  ];
  const chosen = pick === OTHER ? other : null;
  const who = pick === NOBODY ? null : pick === OTHER ? chosen?.displayLabel ?? 'the person you find' : people.find(p => p.objectId === pick)?.name ?? 'the person you pick';
  return (
    <ActionSheet
      tool="save_team_lead" site="pages/teams/TeamLeadSheet#TeamLeadSheet"
      title="Name the team lead"
      description={`One person leads ${name}. The lead lands on the health board narrowed to the team and may ask for fixes on its items. What they may read does not change.`}
      trigger={props.trigger ?? <Button size="sm" variant="outline" aria-label={`Name the team lead: ${name}`}>Name the team lead</Button>}
      input={() => {
        if (!pick) return { problem: 'Pick the person who leads the team, or Nobody to clear it.', field: 'leadObjectId' };
        if (pick === OTHER && !chosen) return { problem: 'Find the person by name.', field: 'leadObjectId' };
        const leadObjectId = pick === NOBODY ? null : pick === OTHER ? chosen!.objectId : pick;
        return { groupObjectId: props.team.objectId, leadObjectId, ...(reason.trim() ? { reason: reason.trim() } : {}) };
      }}
      submitLabel="Save"
      confirm={{
        title: pick === NOBODY ? `Clear the lead of ${name}?` : `${who} leads ${name}?`,
        body: pick === NOBODY
          ? 'Nobody leads the team then. The person who led it lands where their roles send them.'
          : `${who} lands on the team's health board from the next sign-in. The audit trail keeps who named them.`,
        confirmLabel: 'Save',
      }}
      onDone={data => props.onDone?.(data)}
    >
      <TeamLeadFact lead={props.lead} />
      <PersonChoice legend="Who leads the team" name={`lead-${props.team.objectId}`} required rows={rows} value={pick} onChange={setPick} />
      {props.members === null && <Muted>The members cannot be read here: membership is managed in Entra. Find the person by name.</Muted>}
      {pick === OTHER && <PersonSearchField label="The person" name="leadObjectId" required value={other} onChange={setOther} activeOnly />}
      <Field label="Reason" name="reason" hint="Optional. Kept on the audit trail. 500 characters at most.">
        {p => <Textarea {...p} rows={2} maxLength={500} value={reason} onChange={e => setReason(e.target.value)} />}
      </Field>
    </ActionSheet>
  );
}
