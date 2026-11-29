// The install's own bindings (wave 5): a demo install may bind its own real groups as well, through the
// --extra-binding file of "demo sandbox rebuild". The suite takes the same file (run.mjs --extra-binding, or
// E2E_EXTRA_BINDING) and counts the demo's rows: a step whose page counts bindings, rules or teams adds what the file
// adds, and says so in a note. Without the file nothing changes.
import fs from 'node:fs';
import path from 'node:path';
import { apiAll } from './api';
import { env, SRC } from './env';

interface BindingOperation {
  op?: string;
  entity?: string;
  key?: string;
  values?: { entraGroupObjectId?: string; roleKey?: string };
}

function operations(file: string): BindingOperation[] {
  return JSON.parse(fs.readFileSync(file, 'utf8')).bindingOperations ?? [];
}

// The groups the file binds that the demo binding does not (lower case), and the configuration rows it adds: an upsert
// of a key the demo binding does not have. The same reading as the kit's (src/demo/kit/lib/check.mjs, readExtraBinding).
export const installOwn = (() => {
  if (!env.extraBinding) return { groups: new Set<string>(), rows: 0 };
  const demo = operations(path.join(SRC, 'adapters', 'azure', 'seed', 'demo-binding.patch.json'));
  const extra = operations(env.extraBinding);
  const group = (o: BindingOperation) => String(o.values?.entraGroupObjectId ?? '').toLowerCase();
  const demoGroups = new Set(demo.filter(o => o.entity === 'role-group-binding').map(group).filter(Boolean));
  const demoKeys = new Set(demo.map(o => `${o.entity}/${o.key}`));
  const groups = new Set(extra.filter(o => o.entity === 'role-group-binding').map(group).filter(g => g && !demoGroups.has(g)));
  const rows = new Set(extra.filter(o => (o.op ?? 'upsert') === 'upsert' && !demoKeys.has(`${o.entity}/${o.key}`)).map(o => `${o.entity}/${o.key}`)).size;
  return { groups, rows };
})();

// True when the group is one of the install's own.
export const isInstallOwn = (groupId: unknown) => installOwn.groups.has(String(groupId ?? '').toLowerCase());

export interface TeamCounts {
  all: number;
  committee: number;
  supportTeam: number;
  roleGroup: number;
}

// The teams the install's own groups add, by kind, as list_teams counts them: a team of two kinds counts in both.
export async function ownTeams(): Promise<TeamCounts> {
  const counts: TeamCounts = { all: 0, committee: 0, supportTeam: 0, roleGroup: 0 };
  if (!installOwn.groups.size) return counts;
  const teams = await apiAll<any>('owen', 'list_teams', {});
  for (const t of teams.filter(x => isInstallOwn(x.teamId))) {
    const kinds: string[] = t.kinds ?? [];
    counts.all++;
    if (kinds.includes('committee')) counts.committee++;
    if (kinds.includes('support-team')) counts.supportTeam++;
    if (kinds.includes('role-group')) counts.roleGroup++;
  }
  return counts;
}

// "3 teams: 2 committees, 0 support teams and 1 role group", for a note.
export function teamsText(c: TeamCounts): string {
  const n = (k: number, one: string, many: string) => `${k} ${k === 1 ? one : many}`;
  return `${n(c.all, 'team', 'teams')}: ${n(c.committee, 'committee', 'committees')}, ${n(c.supportTeam, 'support team', 'support teams')} and ${n(c.roleGroup, 'role group', 'role groups')}`;
}
