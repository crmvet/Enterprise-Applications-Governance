// The web app types every tool from wave 4 on (tools 95 to 110), read or write as tools.json says (access), and the
// action sheet knows the write tools. A new tool numbered after 110 fails here until the web app types it.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import catalog from '../../../../mcp/contracts/tools.json';
import { WRITE_TOOLS, type ToolName } from './contracts';
import { retryKeyField } from './writes';

// "satisfies" refuses a name the web app does not type (ToolData).
const LATE = {
  list_teams: 'read',
  get_team: 'read',
  list_data_uses: 'read',
  list_data_mappings: 'read',
  import_data_taxonomy: 'write',
  renew_approval_request: 'write',
  retry_approval_card: 'write',
  get_demo_freshness: 'read',
  // Wave 5: tool 103, served only to a person in the web app.
  record_change_authorization: 'write',
  // Wave 8: tool 104, the Reporting page's one read.
  get_reporting: 'read',
  // Wave 8: tool 105, the health board's one read (W8-05-1).
  get_health: 'read',
  // Wave 9: tools 106 to 110 (W9-03 to W9-05). The four writes are served only to a person.
  reassign_approval_request: 'write',
  ask_for_fix: 'write',
  answer_fix_request: 'write',
  list_fix_requests: 'read',
  save_team_lead: 'write',
} as const satisfies Partial<Record<ToolName, 'read' | 'write'>>;

const tools: { number: number; name: string; access: string; entries?: string[] }[] = catalog.tools;

test('every tool from 95 on is typed by the web app, with the kind tools.json gives it', () => {
  const late = tools.filter(t => t.number >= 95).map(t => t.name).sort();
  assert.deepEqual(late, Object.keys(LATE).sort());
  for (const [name, kind] of Object.entries(LATE)) {
    assert.equal(tools.find(t => t.name === name)?.access, kind, name);
  }
});

test('the action sheet knows each write tool from 95 on, and no read tool', () => {
  for (const [name, kind] of Object.entries(LATE)) {
    assert.equal((WRITE_TOOLS as readonly string[]).includes(name), kind === 'write', name);
  }
});

test('record_change_authorization is served on the person entry only, and the sheet sends its idempotencyKey', () => {
  const tool = tools.find(t => t.name === 'record_change_authorization');
  assert.deepEqual(tool?.entries, ['person']);
  assert.equal(retryKeyField('record_change_authorization'), 'idempotencyKey');
});

test('the four wave 9 writes are served on the person entry only', () => {
  for (const name of ['reassign_approval_request', 'ask_for_fix', 'answer_fix_request', 'save_team_lead']) {
    assert.deepEqual(tools.find(t => t.name === name)?.entries, ['person'], name);
    assert.equal(retryKeyField(name as 'ask_for_fix'), 'clientRequestId', name);
  }
});
