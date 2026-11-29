// kit.test.mjs: the demo kit's own tests. Offline: no product server, no WSL, no Azure. The commands that call a
// server run against a small fake server on 127.0.0.1 that answers the way the product does.
// Run from src/: node --test demo/kit/test/kit.test.mjs (tools/ci.mjs runs it as its "kit" check).
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { homedir, tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { UsageError, parseArgs } from '../lib/args.mjs';
import { check, dayFrom, evaluate, matchesWhere, meets, readExtraBinding, readScenarios, resolveInput, storyRequestOf } from '../lib/check.mjs';
import { plain, readPersonas } from '../lib/client.mjs';
import { local, mirrorRules, serverArgs, snapshotOf, wslArgs } from '../lib/local.mjs';
import { SRC, toWslPath } from '../lib/paths.mjs';
import { play, playPlan } from '../lib/play.mjs';
import { refresh } from '../lib/refresh.mjs';
import { AUTHORIZATION_STATES, CHANGE_AUTHORIZATION_PATH, CHANGE_TOOL_IDENTITY, changeNumber, decisionNumber, engineTime } from '../lib/rehearse.mjs';
import { STEPS, buildFiles, parseEnvValues, redact, sandbox, shownPath } from '../lib/sandbox.mjs';
import { estateMove, estateMoveText, writeMovedSeed } from '../lib/estate.mjs';
import { ESTATE_DAY, estateShiftDays, moveDate, moveDates } from '../../../adapters/azure/seed/estate-dates.mjs';

function capture() {
  const lines = [];
  const sink = { write: c => lines.push(String(c)) };
  return { lines, out: { log: l => lines.push(l), error: l => lines.push(l), outStream: sink, errStream: sink }, text: () => lines.join('\n') };
}

// ---- the command line ----

test('options take a value, a value after =, or nothing for a flag', () => {
  const a = parseArgs(['local', 'up', '--port', '5086', '--folder=/root/x', '--native', '--rebuild']);
  assert.deepEqual(a.words, ['local', 'up']);
  assert.equal(a.number('--port', 5080), 5086);
  assert.equal(a.text('--folder'), '/root/x');
  assert.equal(a.flag('--native'), true);
  assert.equal(a.text('--missing', 'fallback'), 'fallback');
  assert.deepEqual(a.passOn(['--native']), ['--port=5086', '--folder=/root/x', '--rebuild']);
  assert.throws(() => parseArgs(['check', '--base']), UsageError);
  assert.throws(() => parseArgs(['local', 'up', '--port', 'x']).number('--port', 1), UsageError);
});

test('a Windows path reads the way WSL mounts it', () => {
  assert.equal(toWslPath('D:\\Github\\repo\\src'), '/mnt/d/Github/repo/src');
  assert.equal(toWslPath('/root/eag-kit'), '/root/eag-kit');
});

test('from Windows, a command runs in WSL without its shell, so an argument with a shell character arrives as given', () => {
  const target = { distro: 'Ubuntu', user: 'root' };
  const key = 'approval-moved|00000000-0000-4000-8000-00000000ab01';
  const command = ['node', '/root/eag-kit/src/demo/kit/demo.mjs', 'local', 'itsm-report', '--key', key, '--note', 'a b; c $HOME `id` "q" \'s\'', ''];
  const a = wslArgs(target, command);
  assert.deepEqual(a.slice(0, 5), ['-d', 'Ubuntu', '-u', 'root', '--exec'], 'the command runs through --exec, never "--" and the shell');
  assert.ok(!a.includes('--'), 'no "--": wsl.exe would hand the line to the shell');
  assert.deepEqual(a.slice(5), command, 'every argument is passed on as its own argument, unchanged');
  assert.equal(a[a.indexOf('--key') + 1], key);
});

test('the copy into WSL keeps the built web app and leaves out build output, packages and stores', () => {
  const rules = mirrorRules();
  assert.ok(rules.indexOf('--include=/ui/harness/dist/app/***') < rules.indexOf('--exclude=dist/'), 'the web app is included before dist/ is left out');
  for (const r of ['--exclude=bin/', '--exclude=obj/', '--exclude=node_modules/', '--exclude=*.db', '--exclude=.azure/', '--exclude=/tests/e2e/runs/']) assert.ok(rules.includes(r), r);
  assert.equal(snapshotOf('/root/eag-kit/data/demo.db'), '/root/eag-kit/data/demo.after-director.db');
});

test('the local server runs in Development on loopback with the demo switches', () => {
  const a = serverArgs({ port: 5086, db: '/tmp/demo.db', webApp: '/tmp/app' });
  for (const s of ['Development', 'http://127.0.0.1:5086', '--Product:DevIdentity:Enabled=true', '--Product:WebApp:Demo=true', '--Product:Directory:Mode=Demo', '--Product:WebApp:RootPath=/tmp/app']) {
    assert.ok(a.includes(s), s);
  }
});

test('printed text carries no ID', () => {
  assert.equal(plain('Decision 00000000-0000-4000-8000-000000000701 waits'), 'Decision <id> waits');
  assert.equal(redact('see https://host.example.org/x and 10.1.2.3'), 'see <url> and <address>');
});

// ---- the scenario file ----

const contracts = JSON.parse(readFileSync(join(SRC, 'mcp', 'contracts', 'tools.json'), 'utf8'));
const toolNames = new Set((contracts.tools ?? contracts).map(t => t.name));
const readOnly = name => {
  const file = join(SRC, 'mcp', 'contracts', 'tools', name + '.output.schema.json');
  return existsSync(file) && (JSON.parse(readFileSync(file, 'utf8'))['x-ai-write-states'] ?? []).includes('read-only');
};

test('every scenario has a unique ID, known personas, and preconditions that only read', () => {
  const file = readScenarios();
  const personas = new Set(readPersonas().map(p => p.name));
  assert.equal(file.personaCount, personas.size, 'personaCount matches the persona file');
  const ids = new Set();
  const lookups = input => (input && typeof input === 'object' ? Object.values(input).flatMap(v => (v?.$lookup ? [v.$lookup, ...lookups(v.$lookup.input)] : lookups(v))) : []);
  for (const s of file.scenarios) {
    assert.match(s.id, /^S-\d{2}$/);
    assert.ok(!ids.has(s.id), 'unique ' + s.id);
    ids.add(s.id);
    for (const p of s.personas) assert.ok(personas.has(p), s.id + ' persona ' + p);
    assert.ok((s.preconditions ?? []).length > 0, s.id + ' has preconditions');
    for (const pre of s.preconditions) {
      if (pre.pending) {
        assert.ok(personas.has(pre.pending), s.id + ': ' + pre.label);
        continue;
      }
      assert.ok(personas.has(pre.as), s.id + ': ' + pre.label + ': persona ' + pre.as);
      for (const tool of [pre.tool, ...lookups(pre.input).map(l => l.tool)]) {
        assert.ok(toolNames.has(tool), s.id + ': ' + pre.label + ': tool ' + tool + ' exists');
        assert.ok(readOnly(tool), s.id + ': ' + pre.label + ': ' + tool + ' only reads');
      }
      if (pre.value !== undefined) assert.ok(pre.expect !== undefined || pre.where !== undefined, s.id + ': ' + pre.label + ': a value check names what it expects');
    }
  }
  assert.ok(ids.size >= 15, 'the fifteen steps of the guided demo, and more');
});

// ---- the precondition language ----

test('matchers: equality ignores case, and contains, in, min, max, exists, some, none and length test', () => {
  assert.ok(meets('Field operations', 'field operations'));
  assert.ok(meets(3, { min: 2, max: 3 }));
  assert.ok(!meets(4, { max: 3 }));
  assert.ok(meets('Authorize the change: Retire the old export flow', { contains: 'old export' }));
  assert.ok(meets('due', { in: ['due', 'overdue'] }));
  assert.ok(meets(null, { exists: false }));
  assert.ok(meets([{ a: 1 }, { a: 2 }], { some: { a: 2 }, length: { equals: 2 } }));
  assert.ok(meets([{ a: 1 }], { none: { a: 2 } }));
  assert.ok(matchesWhere({ decision: { statement: 'Keep it' } }, { 'decision.statement': { contains: 'keep' } }));
  assert.throws(() => meets(1, { near: 1 }), UsageError);
});

test('a precondition counts matching items, reads one value, or reads a pending count', async () => {
  const read = {
    all: async () => [{ name: 'A', n: 1 }, { name: 'B', n: 2 }],
    call: async () => ({ ok: true, data: { ownerGaps: 2, items: [{ portfolioId: 'p1', name: 'Field operations' }] } }),
  };
  const pending = [{ persona: 'kai', approvalsAskedOfThem: 1 }];
  assert.equal((await evaluate({ label: 'x', as: 'owen', tool: 't', where: { n: { min: 2 } } }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', as: 'owen', tool: 't', where: { name: 'C' } }, { read, pending })).ok, false);
  assert.equal((await evaluate({ label: 'x', as: 'owen', tool: 't', count: { equals: 2 } }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', as: 'owen', tool: 't', value: 'data.ownerGaps', expect: 2 }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', pending: 'kai', field: 'approvalsAskedOfThem' }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', pending: 'kai', field: 'approvalsAskedOfThem', expect: { min: 2 } }, { read, pending })).ok, false);
  const looked = await evaluate({
    label: 'x', as: 'owen', tool: 't', value: 'data.ownerGaps', expect: 2,
    input: { portfolioId: { $lookup: { tool: 'list_portfolios', where: { name: 'B' }, pick: 'name' } } },
  }, { read, pending });
  assert.equal(looked.ok, true);
});

test('a {"$day": n} input is the day n days from today (UTC), inside lists and lookups too', async () => {
  const now = Date.parse('2026-11-28T23:30:00-05:00'); // 04:30 UTC on 29 Nov
  assert.equal(dayFrom(0, now), '2026-11-29');
  assert.equal(dayFrom(14, now), '2026-12-13');
  assert.equal(dayFrom(-30, now), '2026-10-30');
  assert.throws(() => dayFrom(1.5, now), UsageError);
  assert.throws(() => dayFrom('7', now), UsageError);
  const seen = [];
  const read = { all: async (persona, tool, input) => { seen.push(input); return [{ portfolioId: 'p1', name: 'B' }]; } };
  const input = await resolveInput(read, 'mateo', { from: { $day: 0 }, to: { $day: 13 }, keys: [{ $day: -1 }], portfolioId: { $lookup: { tool: 'list_portfolios', where: { name: 'B' }, pick: 'portfolioId' } } }, now);
  assert.deepEqual(input, { from: '2026-11-29', to: '2026-12-12', keys: ['2026-11-28'], portfolioId: 'p1' });
  // Inside a $lookup's own input: its $day values, and a $lookup inside it, are resolved before its read is sent
  // (fix round 3 of wave 5).
  seen.length = 0;
  const nested = await resolveInput(read, 'mateo', {
    portfolioId: { $lookup: { tool: 'get_change_schedule', input: { from: { $day: -2 }, to: { $day: 5 }, portfolioId: { $lookup: { tool: 'list_portfolios', where: { name: 'B' }, pick: 'portfolioId' } } }, where: { name: 'B' }, pick: 'portfolioId' } },
  }, now);
  assert.deepEqual(nested, { portfolioId: 'p1' });
  assert.deepEqual(seen.at(-1), { from: '2026-11-27', to: '2026-12-04', portfolioId: 'p1' }, 'the outer lookup reads with its input resolved');
  assert.ok(!JSON.stringify(seen).includes('$day'), 'no $day reaches a read');
});

// ---- a fake product server ----

const PERSONAS = readPersonas();

function fakeServer(handlers) {
  const calls = [];
  const server = createServer((req, res) => {
    let body = '';
    req.on('data', c => { body += c; });
    req.on('end', () => {
      const send = (status, value) => {
        res.writeHead(status, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify(value));
      };
      const who = String(req.headers['x-product-dev-identity'] ?? '').replace(/^demo-/, '');
      if (req.url === '/health/live' || req.url === '/health/ready') return send(200, { status: 'ok' });
      if (req.url === '/app/config.json') return send(200, { demo: true, development: { personas: PERSONAS.map(p => ({ name: 'demo-' + p.name, label: p.label })) }, demoPersonas: [] });
      if (req.url === '/api/me') {
        const p = PERSONAS.find(x => x.name === who);
        return p ? send(200, { actorKind: 'person', objectId: p.objectId, configurationSetVersion: 1, demoPersona: null }) : send(401, {});
      }
      const tool = req.url.replace('/api/', '');
      const input = body ? JSON.parse(body) : {};
      calls.push({ who, tool, input });
      const h = handlers[tool];
      if (!h) return send(200, { ok: true, data: { items: [], totalCount: 0 } });
      const r = h(input, who);
      return r.ok === false ? send(r.status ?? 422, r) : send(200, r);
    });
  });
  return new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve({ server, calls, base: 'http://127.0.0.1:' + server.address().port })));
}

const fresh = { ok: true, data: { withinHours: 48, counts: { expired: 0, expiresSoon: 0 }, needsRefresh: false, items: [], refreshWith: 'demo refresh', renewTool: 'renew_approval_request' } };

test('demo check: GO when every check passes, NO GO with what is missing', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-check-'));
  const scenarioFile = join(dir, 'scenarios.json');
  writeFileSync(scenarioFile, JSON.stringify({
    description: 'test', personaCount: PERSONAS.length,
    scenarios: [
      { id: 'S-01', title: 'Kai answers', personas: ['kai'], useCases: [], screens: [], preconditions: [{ label: 'Kai has the card', as: 'kai', tool: 'list_approvals', input: { view: 'mine' }, where: { 'decision.statement': { contains: 'safety findings' } } }] },
      { id: 'S-02', title: 'Teams', personas: ['owen'], useCases: [], screens: [], preconditions: [{ label: 'the Change board waits', as: 'owen', tool: 'list_teams', where: { name: 'Change board', waitingCount: { min: 1 } } }] },
    ],
    runs: {
      'kai-track': { title: 'Track: Kai', doc: 'tracks.md', steps: ['S-01.1', 'S-01.2'] },
      'board-track': { title: 'Track: the board', doc: 'tracks.md', before: ['S-02.1'], steps: ['S-01.1'] },
    },
  }));
  const { server, base } = await fakeServer({
    get_demo_freshness: () => fresh,
    list_approvals: (input, who) => ({ ok: true, data: { items: who === 'kai' && input.view === 'mine' ? [{ decision: { statement: 'Allow Visit Report Agent to send the open safety findings' } }] : [], totalCount: 0 } }),
    list_teams: () => ({ ok: true, data: { items: [{ name: 'Change board', waitingCount: 0 }], totalCount: 1 } }),
  });
  try {
    const c = capture();
    const code = await check(parseArgs(['check', '--base', base]), c.out, { scenarioFile });
    assert.equal(code, 1, c.text());
    assert.match(c.text(), /S-01 .* GO/);
    assert.match(c.text(), /S-02 is not ready:\n {4}- the Change board waits: found 0/);
    assert.match(c.text(), /NO GO: 1 scenario is not ready/);
    const ok = capture();
    assert.equal(await check(parseArgs(['check', '--base', base, '--scenario', 'S-01']), ok.out, { scenarioFile }), 0, ok.text());
    assert.match(ok.text(), /GO: every check passed/);
    // --track checks only the scenarios the track plays (product review, fix round 2).
    const tracked = capture();
    assert.equal(await check(parseArgs(['check', '--base', base, '--track', 'kai-track']), tracked.out, { scenarioFile }), 0, tracked.text());
    assert.match(tracked.text(), /the scenario is ready/);
    assert.doesNotMatch(tracked.text(), /S-02/);
    // The scenarios of a track's "before" steps are checked too (wave 4b verify round): here S-02, which is not ready.
    const before = capture();
    assert.equal(await check(parseArgs(['check', '--base', base, '--track', 'board-track']), before.out, { scenarioFile }), 1, before.text());
    assert.match(before.text(), /S-02 is not ready/);
    await assert.rejects(check(parseArgs(['check', '--base', base, '--track', 'nobody']), capture().out, { scenarioFile }), /No run or track nobody/);
  } finally {
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

// Wave 4b verify round: the pmo track plays S-03.3 off-screen first ("before"), so its check covers S-03 as well.
test('demo check --track pmo checks S-03, for its "before" step, as well as S-01, S-04, S-09, S-13, S-16 and S-17', async () => {
  const { server, base } = await fakeServer({ get_demo_freshness: () => fresh });
  try {
    const c = capture();
    await check(parseArgs(['check', '--base', base, '--track', 'pmo', '--json']), c.out);
    const checked = JSON.parse(c.lines.join('\n')).scenarios.map(s => s.id).sort();
    assert.deepEqual(checked, ['S-01', 'S-03', 'S-04', 'S-09', 'S-13', 'S-16', 'S-17']);
  } finally {
    server.close();
  }
});

test('demo check: an expired story request is NO GO and names demo refresh', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-check-'));
  const scenarioFile = join(dir, 'scenarios.json');
  writeFileSync(scenarioFile, JSON.stringify({ description: 'test', personaCount: PERSONAS.length, scenarios: [{ id: 'S-01', title: 'x', personas: ['kai'], useCases: [], screens: [], preconditions: [{ label: 'always', pending: 'kai', field: 'queue', expect: { min: 0 } }] }] }));
  const { server, base } = await fakeServer({
    get_demo_freshness: () => ({ ok: true, data: { ...fresh.data, counts: { expired: 1, expiresSoon: 0 }, needsRefresh: true, items: [{ approvalRecordId: 'r1', state: 'expired', hoursLeft: -3, decision: { recordNumber: 'DEC-0201', statement: 'Old one' }, application: null, request: {} }] } }),
  });
  try {
    const c = capture();
    assert.equal(await check(parseArgs(['check', '--base', base]), c.out, { scenarioFile }), 1);
    assert.match(c.text(), /Story requests\s+FAIL\s+1 expired, 0 expire within 48 hours: run "demo refresh"/);
    assert.match(c.text(), /DEC-0201 Old one \(expired\)/);
  } finally {
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

// QA, fix round 1: the scenario whose approval precondition names the expired request's decision is NO GO, with the
// request; one that expires soon leaves its scenario GO, with a warning.
test('demo check: a scenario that stands on an expired story request is NO GO, and one on a request about to expire warns', () => {
  const pre = { label: 'asked', as: 'nadia', tool: 'list_approvals', input: { view: 'mine' }, where: { 'decision.statement': { contains: 'retire the old export' } } };
  const items = [
    { state: 'expires-soon', hoursLeft: 20, decision: { recordNumber: 'DEC-0300', statement: 'Something else' } },
    { state: 'expired', hoursLeft: -3, decision: { recordNumber: 'DEC-0206', statement: 'Authorize the change: Retire the old export flow' } },
  ];
  assert.deepEqual(storyRequestOf(pre, items), { state: 'expired', item: items[1] });
  assert.equal(storyRequestOf({ ...pre, where: { 'decision.statement': 'Something else' } }, items).state, 'soon');
  assert.equal(storyRequestOf({ ...pre, tool: 'list_documents' }, items), null);
  assert.equal(storyRequestOf(pre, []), null);
});

// ---- the install's own bindings (wave 5): the --extra-binding file of the sandbox rebuild ----

// A fictional extra binding: three groups the demo binding does not have, one role group binding that reuses a demo
// group, and a workload grant. Every ID is a patterned placeholder.
function extraBindingFile(dir) {
  const file = join(dir, 'extra-binding.json');
  const binding = (key, roleKey, group) => ({ op: 'upsert', entity: 'role-group-binding', key, values: { label: key, roleKey, entraGroupObjectId: group, bindingMethod: 'entra-app-role-assignment', bindingDetail: 'App role ' + roleKey } });
  writeFileSync(file, JSON.stringify({
    bindingOperations: [
      binding('own-platform-admin-group', 'platform-admin', '00000000-0000-4000-8000-0000000009A1'),
      binding('own-configuration-admin-group', 'configuration-admin', '00000000-0000-4000-8000-0000000009a2'),
      binding('own-auditor-group', 'auditor', '00000000-0000-4000-8000-0000000009a3'),
      binding('own-reader-group', 'reader', '00000000-0000-4000-8000-000000000101'),
    ],
  }));
  return file;
}

test('an --extra-binding file: its own groups, its bindings, the rows it adds and the roles of its own groups', () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-extra-'));
  try {
    const own = readExtraBinding(extraBindingFile(dir));
    assert.deepEqual([...own.groups].sort(), ['00000000-0000-4000-8000-0000000009a1', '00000000-0000-4000-8000-0000000009a2', '00000000-0000-4000-8000-0000000009a3']);
    assert.equal(own.bindings, 4, 'four role group bindings, one of them to a group the demo binds already');
    assert.equal(own.rows, 4, 'four new keys, so four more configuration rows');
    assert.deepEqual(own.roles, ['platform-admin', 'configuration-admin', 'auditor']);
    assert.throws(() => readExtraBinding(join(dir, 'missing.json')), /Cannot read the --extra-binding file/);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('demo check --extra-binding: the binding check names the install\'s own groups, leaves them out, and stays GO', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-check-'));
  const scenarioFile = join(dir, 'scenarios.json');
  const extra = extraBindingFile(dir);
  writeFileSync(scenarioFile, JSON.stringify({
    description: 'test', personaCount: PERSONAS.length,
    scenarios: [{
      id: 'S-11', title: 'Roles', personas: ['owen'], useCases: [], screens: [],
      preconditions: [{ label: 'Every human role is bound to a group that exists', as: 'owen', tool: 'check_role_bindings', input: {}, list: 'data.bindings', page: false, where: { groupExists: false }, count: { equals: 0 }, installOwnGroup: 'group.objectId' }],
    }],
  }));
  const row = (roleKey, objectId, groupExists) => ({ roleKey, group: { objectId, displayLabel: 'Group ' + roleKey }, bindingMethod: 'entra-app-role-assignment', groupExists, lastVerifiedOn: null });
  const { server, base } = await fakeServer({
    get_demo_freshness: () => fresh,
    check_role_bindings: () => ({ ok: true, data: { bindings: [
      row('requester', '00000000-0000-4000-8000-000000000101', true),
      row('platform-admin', '00000000-0000-4000-8000-0000000009a1', false),
      row('configuration-admin', '00000000-0000-4000-8000-0000000009a2', false),
      row('auditor', '00000000-0000-4000-8000-0000000009a3', false),
    ], workloadGrants: [], directAssignments: [], findings: [], auditEntryId: '00000000-0000-4000-8000-000000000001' } }),
  });
  try {
    const without = capture();
    assert.equal(await check(parseArgs(['check', '--base', base]), without.out, { scenarioFile }), 1, without.text());
    assert.match(without.text(), /S-11 is not ready:\n {4}- Every human role is bound to a group that exists: found 3, expected exactly 0/);
    const withFile = capture();
    assert.equal(await check(parseArgs(['check', '--base', base, '--extra-binding', extra]), withFile.out, { scenarioFile }), 0, withFile.text());
    assert.match(withFile.text(), /The install's own bindings \(--extra-binding\): 4 bindings to 3 groups the demo does not have \(platform-admin, configuration-admin, auditor\), and 4 configuration rows\./);
    assert.match(withFile.text(), /GO: every check passed, and the scenario is ready\./);
    const json = capture();
    await check(parseArgs(['check', '--base', base, '--extra-binding', extra, '--json']), json.out, { scenarioFile });
    const result = JSON.parse(json.lines.join('\n'));
    assert.equal(result.installOwn.groups, 3);
    assert.match(result.scenarios[0].checks[0].detail, /^found 0; 3 more are the install's own \(the --extra-binding file\), left out: platform-admin, configuration-admin, auditor$/);
    assert.ok(!json.lines.join('\n').includes('0000000009a1'), 'no group ID of the install is printed');
  } finally {
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

test('S-11\'s binding check in scenarios.json names the group path that marks the install\'s own', () => {
  const s11 = readScenarios().scenarios.find(s => s.id === 'S-11');
  const pre = s11.preconditions.find(p => p.tool === 'check_role_bindings');
  assert.equal(pre.installOwnGroup, 'group.objectId');
});

test('sandbox rebuild --dry-run with --extra-binding: the files step counts the install\'s own, and the check step passes the file on', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const envFile = join(dir, 'env');
  writeFileSync(envFile, 'PRODUCT_DEMO="true"\n');
  try {
    const c = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--env-file', envFile, '--folder', join(dir, 'work'), '--extra-binding', extraBindingFile(dir)]), c.out), 0);
    assert.match(c.text(), /would write 15 roles in 19 bindings \(4 of them the install's own, from the --extra-binding file\), and \d+ rows/);
    assert.match(c.text(), /demo\.mjs check --base http:\/\/127\.0\.0\.1:5099 --timeout 240 --extra-binding <extra-binding-file>/);
    assert.ok(!c.text().includes(dir), 'the file outside the source tree is printed by its role, not its path');
    const plain = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--env-file', envFile, '--folder', join(dir, 'work')]), plain.out), 0);
    assert.doesNotMatch(plain.text(), /--extra-binding|the install's own/);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

// ---- the estate's dates, moved to the demo day (fix round 3 of wave 5) ----

const SEED_DIR = join(SRC, 'adapters', 'azure', 'seed');
const estateRows = () => JSON.parse(readFileSync(join(SEED_DIR, 'demo-estate.json'), 'utf8')).rows;
const isDate = v => typeof v === 'string' && moveDate(v, 1) !== v;

test('a date or a date and time moves by whole days; nothing else changes', () => {
  assert.equal(moveDate('2026-11-22T12:10:00Z', 30), '2026-12-22T12:10:00Z');
  assert.equal(moveDate('2026-12-31', 1), '2027-01-01');
  assert.equal(moveDate('2027-03-01', -1), '2027-02-28');
  assert.equal(moveDate('2026-11-22T12:10:00.250+01:00', -30), '2026-10-23T12:10:00.250+01:00');
  for (const kept of ['parking-rules-7', '2026-02-30', 'Released 2026-11-22', 'DEC-0204', '1.12.1', '']) assert.equal(moveDate(kept, 9), kept);
  assert.deepEqual(moveDates({ on: '2026-11-28', list: ['2026-11-28T09:00Z', 3, null, true], '2026-11-28': 'key kept' }, 2),
    { on: '2026-11-30', list: ['2026-11-30T09:00Z', 3, null, true], '2026-11-28': 'key kept' });
  assert.equal(estateShiftDays('2026-12-22'), 24);
  assert.equal(estateShiftDays(ESTATE_DAY), 0);
  assert.equal(estateShiftDays('2026-11-21'), -7);
  assert.throws(() => estateShiftDays('2026-13-01'));
});

test('local up and sandbox rebuild take the demo day, today by default, or keep the dates with --fixed-dates', () => {
  const now = new Date(2026, 11, 22, 23, 30); // 23:30 on 22 Dec 2026, on the machine's own calendar
  assert.deepEqual(estateMove(parseArgs(['local', 'up']), now), { day: '2026-12-22', days: 24, fixed: false });
  assert.deepEqual(estateMove(parseArgs(['local', 'up', '--demo-day', '2027-01-04']), now), { day: '2027-01-04', days: 37, fixed: false });
  assert.deepEqual(estateMove(parseArgs(['local', 'up', '--fixed-dates']), now), { day: null, days: 0, fixed: true });
  assert.throws(() => estateMove(parseArgs(['local', 'up', '--demo-day', '22/12/2026']), now), UsageError);
  assert.throws(() => estateMove(parseArgs(['local', 'up', '--demo-day', '2026-02-30']), now), UsageError);
  assert.throws(() => estateMove(parseArgs(['local', 'up', '--fixed-dates', '--demo-day', '2027-01-04']), now), UsageError);
  assert.equal(estateMoveText({ day: '2026-12-22', days: 24, fixed: false }), 'Estate dates: moved 24 days later, so on 2026-12-22 the estate reads as on 2026-11-28.');
  assert.match(estateMoveText({ day: '2026-11-28', days: 0, fixed: false }), /as written/);
});

test('a store made on any day reads as on the estate day: the moved seed keeps every age the scenarios name', () => {
  const rows = estateRows();
  const ageOn = (iso, demoDay) => Math.round((Date.parse(iso.slice(0, 10)) - Date.parse(demoDay)) / 86400000);
  const dated = rows.flatMap(r => Object.values(r.columns ?? {}).filter(isDate));
  assert.ok(dated.length > 900, 'the estate has dates to move: ' + dated.length);
  const before = dated.map(v => ageOn(v, ESTATE_DAY));
  for (const demoDay of [ESTATE_DAY, '2026-12-22', '2027-03-01', '2028-07-15']) {
    const moved = moveDates({ rows }, estateShiftDays(demoDay)).rows;
    assert.equal(moved.length, rows.length);
    // S-01.5: invoice-matching 1.12.1 to Finance Prod finished six days before the demo day, inside the 30-day range.
    const artifact = moved.find(r => r.entity === 'artifact-version' && r.columns.artifactName === 'invoice-matching' && r.columns.version === '1.12.1');
    const deployment = moved.find(r => r.entity === 'deployment-record' && r.columns.artifactVersion === artifact.id);
    assert.equal(ageOn(deployment.columns.finishedOn, demoDay), -6, demoDay + ': invoice-matching 1.12.1');
    assert.ok(deployment.columns.isMissingApproval && deployment.columns.isAiOnlyCodeApproval);
    // S-14: the done access check of Identity Directory Sync came due again five days before the demo day.
    const next = moved.filter(r => r.entity === 'review' && r.columns.nextDueOn).map(r => r.columns.nextDueOn);
    assert.deepEqual(next.map(d => ageOn(d, demoDay)), [-5], demoDay + ': the next access check');
    // Every date moved by the same days, so every age is as it is on the estate day.
    const after = moved.flatMap(r => Object.values(r.columns ?? {}).filter(isDate)).map(v => ageOn(v, demoDay));
    assert.deepEqual(after, before, demoDay + ': every age');
  }
});

test('the moved seed is written to the work folder; with no move the kit seeds the files themselves', () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-estate-'));
  try {
    const files = { rows: join(SEED_DIR, 'demo-estate.json'), binding: join(SEED_DIR, 'demo-binding.patch.json') };
    assert.deepEqual(writeMovedSeed(dir, { day: ESTATE_DAY, days: 0, fixed: false }, files), files);
    const out = writeMovedSeed(dir, { day: '2026-12-05', days: 7, fixed: false }, files);
    assert.deepEqual(out, { rows: join(dir, 'seed', 'demo-estate.json'), binding: join(dir, 'seed', 'demo-binding.patch.json') });
    const rows = JSON.parse(readFileSync(out.rows, 'utf8')).rows;
    assert.deepEqual(rows.map(r => r.id), estateRows().map(r => r.id), 'the same rows, in the same order');
    const grant = JSON.parse(readFileSync(out.binding, 'utf8')).bindingOperations.find(o => o.entity === 'workload-grant');
    assert.equal(grant.values.expiresOn, moveDate('2027-06-30', 7), 'a workload grant stays seven months ahead');
    // The sandbox's files step moves the demo files the same way, and keeps the install's own rows as written.
    const extraRows = join(dir, 'extra-rows.json');
    writeFileSync(extraRows, JSON.stringify({ rows: [{ entity: 'review', id: '00000000-0000-4000-8000-00000009f001', columns: { dueOn: '2026-12-01' } }] }));
    const write = { binding: join(dir, 'b.json'), rows: join(dir, 'r.json') };
    buildFiles({ ...files, extraBinding: null, extraRows, days: 7 }, write);
    const world = JSON.parse(readFileSync(write.rows, 'utf8')).rows;
    assert.equal(world.at(-1).columns.dueOn, '2026-12-01', 'the extra row keeps its date');
    assert.deepEqual(world.slice(0, -1), rows, 'the demo rows move as local up moves them');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('no precondition names a calendar date, and no spec sets a fixed moment: each counts from the day the store is made', () => {
  const pre = JSON.stringify(readScenarios().scenarios.map(s => s.preconditions));
  assert.doesNotMatch(pre, /20\d\d-\d\d-\d\d/);
  const specs = join(SRC, 'tests', 'e2e', 'specs');
  for (const f of readdirSync(specs).filter(n => n.endsWith('.spec.ts'))) {
    const code = readFileSync(join(specs, f), 'utf8').split('\n').filter(l => !/^\s*\/\//.test(l)).join('\n');
    assert.doesNotMatch(code, /['`]20\d\d-\d\d-\d\dT/, f + ' sets no fixed moment');
  }
});

test('demo play --extra-binding hands the file to the suite as E2E_EXTRA_BINDING', () => {
  const plan = playPlan({ id: 'S-16', spec: 'specs/S-16-teams-and-committees.spec.ts' }, { base: 'http://127.0.0.1:5086', extraBinding: 'extra.json' });
  assert.match(plan.env.E2E_EXTRA_BINDING, /extra\.json$/);
  assert.equal(playPlan({ id: 'S-16', spec: 'x' }, { base: 'http://127.0.0.1:5086' }).env.E2E_EXTRA_BINDING, undefined);
});

test('demo refresh: asks each expired or soon-expiring request again as the platform admin, and says what it renewed', async () => {
  let renewedIds = [];
  const item = (id, state, hours) => ({ approvalRecordId: id, state, hoursLeft: hours, decision: { recordNumber: 'DEC-0' + id, statement: 'Statement ' + id }, application: { businessApplicationId: 'a', name: 'Crew Roster' }, request: { askedRole: { key: 'change-board', label: 'Change board' }, askedOwnerRole: null, askedPerson: null, isConsultation: false } });
  const { server, calls, base } = await fakeServer({
    get_demo_freshness: () => {
      const items = [item('101', 'expired', -2), item('102', 'expires-soon', 20)].filter(i => !renewedIds.includes(i.approvalRecordId));
      return { ok: true, data: { ...fresh.data, counts: { expired: items.filter(i => i.state === 'expired').length, expiresSoon: items.filter(i => i.state !== 'expired').length }, needsRefresh: items.length > 0, items } };
    },
    renew_approval_request: input => {
      if (!input.validateOnly) renewedIds.push(input.approvalRecordId);
      return { ok: true, data: { approvalRecordId: input.approvalRecordId, renewed: true, request: { askedRole: { key: 'change-board', label: 'Change board' }, expiresOn: '2026-12-05T10:00:00Z', isConsultation: false } } };
    },
  });
  try {
    const dry = capture();
    assert.equal(await refresh(parseArgs(['refresh', '--base', base, '--dry-run']), dry.out), 0, dry.text());
    assert.match(dry.text(), /would ask again\s+DEC-0101 "Statement 101" on Crew Roster: asks the change board until 2026-12-05/);
    assert.deepEqual(renewedIds, []);
    assert.ok(calls.filter(c => c.tool === 'renew_approval_request').every(c => c.input.validateOnly === true && c.who === 'owen'));

    const c = capture();
    assert.equal(await refresh(parseArgs(['refresh', '--base', base, '--no-director']), c.out), 0, c.text());
    assert.deepEqual(renewedIds.sort(), ['101', '102']);
    assert.match(c.text(), /asked again\s+DEC-0101/);
    assert.match(c.text(), /Renewed: 2 asked again, 0 already asked again, 0 not asked again/);
    assert.match(c.text(), /The demo is fresh/);
  } finally {
    server.close();
  }
});

test('demo refresh: a request the engine will not ask again makes the run fail, with the engine\'s words', async () => {
  const { server, base } = await fakeServer({
    get_demo_freshness: () => ({ ok: true, data: { ...fresh.data, counts: { expired: 1, expiresSoon: 0 }, needsRefresh: true, items: [{ approvalRecordId: 'r9', state: 'expired', hoursLeft: -1, decision: { recordNumber: 'DEC-0900', statement: 'Old' }, application: null, request: {} }] } }),
    renew_approval_request: () => ({ ok: false, status: 409, error: { code: 'refused', message: 'Decision DEC-0900 is accepted, so its requests are not asked again.' } }),
  });
  try {
    const c = capture();
    assert.equal(await refresh(parseArgs(['refresh', '--base', base, '--no-director']), c.out), 1);
    assert.match(c.text(), /not asked again\s+DEC-0900 "Old": renew_approval_request: refused \(409\)\. Decision DEC-0900 is accepted/);
  } finally {
    server.close();
  }
});

test('a demo install needs the operator token, and dev mode needs a loopback URL', async () => {
  const c = capture();
  await assert.rejects(refresh(parseArgs(['refresh', '--base', 'https://demo.example.org']), c.out, { env: {} }), /PRODUCT_DEMO_TOKEN/);
  await assert.rejects(refresh(parseArgs(['refresh', '--base', 'https://demo.example.org', '--mode', 'dev']), c.out, { env: {} }), /loopback/);
});

// ---- demo sandbox rebuild: dry run only ----

test('sandbox rebuild --dry-run prints every step and command, with $NAME for each value, and runs and writes nothing', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const folder = join(dir, 'never-created');
  const envFile = join(dir, 'env');
  writeFileSync(envFile, 'AZURE_RESOURCE_GROUP="rg-not-to-print"\nAZURE_SQL_SERVER_NAME="sql-not-to-print"\nPRODUCT_DEMO="true"\n');
  try {
    const c = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--folder', folder, '--env-file', envFile]), c.out), 0);
    const text = c.text();
    for (const [i, step] of STEPS.entries()) assert.match(text, new RegExp('\\n' + (i + 1) + '\\. ' + step + ': '), step);
    assert.match(text, /\$ az sql db delete --resource-group "\$AZURE_RESOURCE_GROUP" --server "\$AZURE_SQL_SERVER_NAME" --name "\$AZURE_SQL_DATABASE_NAME" --yes/);
    assert.match(text, /\$ azd env set PRODUCT_DEMO_PERSONAS true/);
    assert.match(text, /\$ azd provision --no-prompt --no-state/);
    assert.match(text, /\$ azd deploy --no-prompt/);
    assert.match(text, /seed --environment Demo --preset balanced/);
    assert.match(text, /ConnectionStrings__Product="Server=tcp:\$AZURE_SQL_SERVER_FQDN,1433;Database=\$AZURE_SQL_DATABASE_NAME;/);
    assert.match(text, /demo-director\.mjs --base http:\/\/127\.0\.0\.1:5099 --timeout 240/);
    assert.match(text, /demo\.mjs check --base http:\/\/127\.0\.0\.1:5099/);
    assert.match(text, /would write \d+ roles in \d+ bindings, and \d+ rows/);
    assert.match(text, /Dry run done: nothing ran\./);
    assert.ok(!text.includes('rg-not-to-print') && !text.includes('sql-not-to-print'), 'no value of the install is printed');
    assert.ok(!existsSync(folder), 'a dry run writes no file');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

// QA, wave 4b: the files step and the seed command printed the full checkout path on a shared screen.
test('sandbox rebuild --dry-run prints no absolute path, with the default folder or one outside the source tree', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const envFile = join(dir, 'env');
  writeFileSync(envFile, 'PRODUCT_DEMO="true"\n');
  const extraBinding = join(dir, 'extra-binding.json');
  const extraRows = join(dir, 'extra-rows.json');
  writeFileSync(extraBinding, JSON.stringify({ bindingOperations: [] }));
  writeFileSync(extraRows, JSON.stringify({ rows: [] }));
  const absolute = text => {
    assert.doesNotMatch(text, /(^|[\s"'(=])[A-Za-z]:[\\/]/, 'no drive letter');
    assert.ok(!text.includes('/root/'), 'no /root/ path');
    for (const p of [SRC, toWslPath(SRC), dir, tmpdir(), homedir()]) assert.ok(!text.includes(p), 'no ' + p);
  };
  try {
    const inside = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--env-file', envFile]), inside.out), 0);
    assert.match(inside.text(), /write \.azure\/demo-kit\/sandbox-binding\.patch\.json and \.azure\/demo-kit\/sandbox-world\.json from seed\/demo-binding\.patch\.json and seed\/demo-estate\.json/);
    assert.match(inside.text(), /--binding \.azure\/demo-kit\/sandbox-binding\.patch\.json --rows \.azure\/demo-kit\/sandbox-world\.json/);
    absolute(inside.text());
    const outside = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--env-file', envFile, '--folder', join(dir, 'work'), '--extra-binding', extraBinding, '--extra-rows', extraRows]), outside.out), 0);
    assert.match(outside.text(), /write <folder>\/sandbox-binding\.patch\.json and <folder>\/sandbox-world\.json from .* with the bindings of the --extra-binding file, with the rows of the --extra-rows file/);
    assert.match(outside.text(), /--binding <folder>\/sandbox-binding\.patch\.json --rows <folder>\/sandbox-world\.json/);
    absolute(outside.text());
    assert.equal(shownPath(join(SRC, 'adapters', 'azure', 'seed', 'x.json'), 'fallback'), 'seed/x.json');
    assert.equal(shownPath(join(dir, 'x.json'), 'fallback'), 'fallback');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('sandbox rebuild refuses any real run without --yes, and an unknown step', async () => {
  const c = capture();
  await assert.rejects(sandbox(parseArgs(['sandbox', 'rebuild']), c.out), /Pass --yes/);
  await assert.rejects(sandbox(parseArgs(['sandbox', 'rebuild', '--steps', 'seed,director']), c.out), /Pass --yes/);
  await assert.rejects(sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--steps', 'files,nuke']), c.out), /Unknown step "nuke"/);
  assert.deepEqual(parseEnvValues('A="1"\nB=two\n# note\n'), { A: '1', B: 'two' });
});

// Security review, wave 4: an install that is not a demo stops before the first step, whatever --steps says, and no command starts.
test('sandbox rebuild on an install whose PRODUCT_DEMO is not true runs no command, with or without the reset', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const envFile = join(dir, 'env');
  writeFileSync(envFile, 'AZURE_RESOURCE_GROUP="rg-prod"\nAZURE_SQL_SERVER_NAME="sql-prod"\nAZURE_SQL_DATABASE_NAME="db-prod"\nPRODUCT_DEMO="false"\n');
  const started = [];
  const runner = {
    spawnSync: (command, args) => { started.push([command, ...args].join(' ')); return { status: 0, stdout: '', stderr: '' }; },
    spawn: (command, args) => { started.push([command, ...args].join(' ')); throw new Error('no process may start'); },
  };
  try {
    for (const steps of [null, 'reset,provision', 'seed,director']) {
      const c = capture();
      const argv = ['sandbox', 'rebuild', '--yes', '--folder', join(dir, 'work'), '--env-file', envFile, ...(steps ? ['--steps', steps] : [])];
      assert.equal(await sandbox(parseArgs(argv), c.out, runner), 1, steps ?? 'every step');
      assert.match(c.text(), /PRODUCT_DEMO is not true in the azd environment, so this is not a demo install\. The rebuild stops before its first step, and nothing ran\./);
    }
    assert.deepEqual(started, []);
    const dry = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--folder', join(dir, 'work'), '--env-file', envFile]), dry.out, runner), 0);
    assert.match(dry.text(), /0\. demo only: stop unless PRODUCT_DEMO is true[\s\S]*a real run would stop here/);
    assert.deepEqual(started, []);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

// ---- demo play: the end-to-end suite in play mode ----

test('demo play of a run or a track plays its steps in order, one Playwright run per scenario, each with its steps only', async () => {
  const { runGroups, stepGrep } = await import('../lib/play.mjs');
  const file = readScenarios();
  for (const [name, run] of Object.entries(file.runs)) {
    const groups = runGroups(run, file.scenarios);
    assert.deepEqual(groups.flatMap(g => g.steps), run.steps, name);
    for (const g of groups) assert.ok(g.steps.every(s => s.startsWith(g.id + '.')), name);
  }
  const re = new RegExp(stepGrep(['S-09.2', 'S-09.9']));
  assert.ok(re.test('S-09 Demand S-09.9 Propose retirement complete'));
  assert.ok(!re.test('S-09 Demand S-09.10 The archive answer'));
  assert.ok(file.runs['run-15'].steps.includes('S-09.9'), 'the 15-minute run proposes retirement complete before S-09.11 answers it');
});

test('demo play names the suite, the spec, the project and the play-mode variables, and stops while the suite is not installed', async () => {
  const plan = playPlan({ id: 'S-04', spec: 'specs/S-04-business-owner-approvals.spec.ts' }, { base: 'http://127.0.0.1:5086', record: true });
  assert.ok(plan.args.includes('--headed') && plan.args.includes('specs/S-04-business-owner-approvals.spec.ts'));
  assert.ok(plan.args.includes('--project=desktop-1280'));
  assert.equal(plan.env.DEMO_PLAY, '1');
  assert.equal(plan.env.DEMO_CAPTIONS, '1');
  assert.equal(plan.env.DEMO_RECORD, '1');
  assert.equal(plan.env.E2E_BASE_URL, 'http://127.0.0.1:5086');
  assert.equal(plan.env.PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD, '1');
  const phone = playPlan({ id: 'S-04', spec: 'specs/S-04-business-owner-approvals.spec.ts' }, { base: 'http://127.0.0.1:5086', phone: true, readOnly: true });
  assert.ok(phone.args.includes('--project=phone-390'));
  assert.equal(phone.env.E2E_READ_ONLY, '1');
  assert.equal(phone.env.DEMO_RECORD, undefined);
  // Every scenario names its spec, and each spec is in the suite.
  for (const s of readScenarios().scenarios) assert.ok(existsSync(join(SRC, 'tests', 'e2e', s.spec)), `${s.id}: ${s.spec} is in src/tests/e2e`);
  if (!plan.ready) {
    const c = capture();
    assert.equal(await play(parseArgs(['play', 'S-01', '--base', 'http://127.0.0.1:5086']), c.out), 2);
    assert.match(c.text(), /the end-to-end suite is not installed/);
  }
});

// ---- demo local age-request and fail-card: rehearsal and test aids on a local run (wave 4b QA) ----

const sqlite = await (async () => {
  const emit = process.emitWarning;
  process.emitWarning = (w, ...rest) => (/SQLite/i.test(String(w?.message ?? w)) ? undefined : emit.call(process, w, ...rest));
  try {
    return await import('node:sqlite');
  } catch {
    return null;
  } finally {
    process.emitWarning = emit;
  }
})();

const NOW = Date.parse('2026-11-25T12:00:00Z');
const DAY = 24 * 3600 * 1000;
const ID = n => '00000000-0000-4000-8000-' + String(n).padStart(12, '0');

// A store with the two tables the commands touch: a proposed decision with two timed requests, an accepted decision,
// and a proposed decision whose request has no expiry; one outbox row per pending request.
function rehearsalFolder() {
  const dir = mkdtempSync(join(tmpdir(), 'kit-rehearse-'));
  mkdirSync(join(dir, 'data'));
  const file = join(dir, 'data', 'demo.db');
  const db = new sqlite.DatabaseSync(file);
  db.exec('CREATE TABLE "Row" ("Entity" TEXT NOT NULL, "Id" TEXT NOT NULL, "Key" TEXT NULL, "Columns" TEXT NOT NULL, "Version" INTEGER NOT NULL, "UniqueKey" TEXT NULL, "CreatedOn" TEXT NOT NULL, "ModifiedOn" TEXT NOT NULL, PRIMARY KEY ("Entity", "Id")) WITHOUT ROWID');
  db.exec('CREATE TABLE "ApprovalOutbox" ("ApprovalRecordId" TEXT NOT NULL PRIMARY KEY, "DecisionId" TEXT NOT NULL, "EnqueuedOn" TEXT NOT NULL, "State" TEXT NOT NULL, "ClaimId" TEXT NULL, "ClaimedUntil" TEXT NULL, "Attempts" INTEGER NOT NULL, "CardRef" TEXT NULL, "RunnerRunUrl" TEXT NULL, "UpdatedOn" TEXT NOT NULL, "RowVersion" INTEGER NOT NULL) WITHOUT ROWID');
  const row = db.prepare('INSERT INTO "Row" VALUES (?, ?, NULL, ?, 1, NULL, ?, ?)');
  const on = new Date(NOW - DAY).toISOString();
  row.run('decision', ID(4206), JSON.stringify({ recordNumber: 'DEC-0206', statement: 'Authorize the change: Retire the old export flow', statusMeaning: 'proposed' }), on, on);
  row.run('decision', ID(4101), JSON.stringify({ recordNumber: 'DEC-0101', statement: 'Go live for all field regions.', statusMeaning: 'accepted' }), on, on);
  row.run('decision', ID(4219), JSON.stringify({ recordNumber: 'DEC-0219', statement: 'Agree the assist level', statusMeaning: 'proposed' }), on, on);
  const request = (n, decision, extra) => row.run('approval-record', ID(n), JSON.stringify({ decision: ID(decision), outcome: 'approval-pending', outcomeMeaning: 'pending', requestedOn: on, ...extra }), on, on);
  request(5901, 4206, { requiredOwnerRole: 'business-owner', expiresOn: engineTime(new Date(NOW + 4 * DAY)) });
  request(5902, 4206, { requiredRole: 'change-manager', expiresOn: engineTime(new Date(NOW + 4 * DAY)), requestedOn: new Date(NOW).toISOString() });
  request(5903, 4219, { requiredRole: 'security-reviewer' });
  const box = db.prepare('INSERT INTO "ApprovalOutbox" VALUES (?, ?, ?, ?, NULL, NULL, 0, NULL, NULL, ?, 1)');
  for (const [n, d] of [[5901, 4206], [5902, 4206], [5903, 4219]]) box.run(ID(n), ID(d), engineTime(new Date(NOW - DAY)), 'pending', engineTime(new Date(NOW - DAY)));
  db.close();
  return { dir, file };
}

function configServer(config) {
  const server = createServer((req, res) => {
    res.writeHead(req.url === '/app/config.json' ? 200 : 404, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify(req.url === '/app/config.json' ? config : {}));
  });
  return new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve({ server, base: 'http://127.0.0.1:' + server.address().port })));
}

const LOCAL_RUN = { schemaVersion: 1, auth: { mode: 'development' }, demo: true, development: { personas: [] }, demoPersonas: [] };
const DEMO_INSTALL = { schemaVersion: 1, auth: { mode: 'entra' }, demo: true, development: { personas: [] }, demoPersonas: [{ name: 'owen', label: 'Owen Achterberg, platform admin' }] };

function readStore(file) {
  const db = new sqlite.DatabaseSync(file, { readOnly: true });
  try {
    const rows = Object.fromEntries(db.prepare('SELECT "Id", "Columns", "Version" FROM "Row" WHERE "Entity" = \'approval-record\'').all().map(r => [r.Id, { ...JSON.parse(r.Columns), version: r.Version }]));
    const outbox = Object.fromEntries(db.prepare('SELECT * FROM "ApprovalOutbox"').all().map(o => [o.ApprovalRecordId, { ...o }]));
    return { rows, outbox };
  } finally {
    db.close();
  }
}

test('decision numbers and engine times read the way the store keeps them', () => {
  assert.equal(decisionNumber('dec-0206'), 'DEC-0206');
  assert.equal(decisionNumber('206'), 'DEC-0206');
  assert.throws(() => decisionNumber('the old export'), UsageError);
  assert.throws(() => decisionNumber(undefined), UsageError);
  assert.equal(engineTime(new Date('2026-11-27T04:00:00.123Z')), '2026-11-27T04:00:00.1230000Z');
});

test('local age-request moves one pending request into its last 48 hours, and fail-card fails its card, on a local run', { skip: !sqlite && 'needs node:sqlite (Node.js 22.13 or later)' }, async () => {
  const { dir, file } = rehearsalFolder();
  const { server, base } = await configServer(LOCAL_RUN);
  writeFileSync(join(dir, 'state.json'), JSON.stringify({ port: Number(new URL(base).port), pid: 0, base, db: file }));
  const run = (argv, out) => local(parseArgs(['local', ...argv, '--native', '--folder', dir]), out, { now: NOW });
  try {
    const aged = capture();
    assert.equal(await run(['age-request', '--decision', 'DEC-0206'], aged.out), 0, aged.text());
    assert.match(aged.text(), /DEC-0206 "Authorize the change: Retire the old export flow"/);
    assert.match(aged.text(), /The request that asks the owner role business-owner now expires 2026-11-27 04:00 UTC, in 40 hours/);
    assert.match(aged.text(), /DEC-0206 has 2 pending requests; this is the oldest/);
    assert.match(aged.text(), /the audit trail does not show this change/);
    let store = readStore(file);
    assert.equal(store.rows[ID(5901)].expiresOn, '2026-11-27T04:00:00.0000000Z');
    assert.equal(store.rows[ID(5901)].version, 2, 'the row version moves on');
    assert.equal(store.rows[ID(5902)].expiresOn, engineTime(new Date(NOW + 4 * DAY)), 'the other request is left as it is');

    const picked = capture();
    assert.equal(await run(['age-request', '--decision', '206', '--role', 'change-manager', '--hours', '2', '--json'], picked.out), 0, picked.text());
    const result = JSON.parse(picked.text());
    assert.equal(result.approvalRecordId, ID(5902));
    assert.equal(result.expiresOn, '2026-11-25T14:00:00.0000000Z');
    assert.equal(result.serverAnswered, true);
    await assert.rejects(run(['age-request', '--decision', 'DEC-0206', '--hours', '48'], capture().out), /--hours takes a whole number from 1 to 47/);
    await assert.rejects(run(['age-request', '--decision', 'DEC-0101'], capture().out), /DEC-0101 is accepted/);
    await assert.rejects(run(['age-request', '--decision', 'DEC-0219'], capture().out), /have no expiry/);
    await assert.rejects(run(['age-request', '--decision', 'DEC-0999'], capture().out), /no decision DEC-0999/);
    await assert.rejects(run(['age-request', '--decision', 'DEC-0206', '--role', 'auditor'], capture().out), /no pending request that asks auditor/);

    const failed = capture();
    assert.equal(await run(['fail-card', '--decision', 'DEC-0206'], failed.out), 0, failed.text());
    assert.match(failed.text(), /The card of the request that asks the owner role business-owner is failed now, after 3 attempts \(it was pending\)/);
    assert.match(failed.text(), /"Send again"/);
    store = readStore(file);
    assert.equal(store.outbox[ID(5901)].State, 'failed');
    assert.equal(store.outbox[ID(5901)].Attempts, 3);
    assert.equal(store.outbox[ID(5901)].RowVersion, 2);
    assert.equal(store.outbox[ID(5901)].UpdatedOn, '2026-11-25T12:00:00.0000000Z');
    assert.equal(store.outbox[ID(5902)].State, 'pending', 'the other card is left as it is');
    const again = capture();
    assert.equal(await run(['fail-card', '--decision', 'DEC-0206'], again.out), 0);
    assert.match(again.text(), /had failed already\. Nothing changed/);
    assert.equal(readStore(file).outbox[ID(5901)].RowVersion, 2);
  } finally {
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

test('local age-request and fail-card refuse a demo install, a non-loopback base and --mode demo, and change nothing', { skip: !sqlite && 'needs node:sqlite (Node.js 22.13 or later)' }, async () => {
  const { dir, file } = rehearsalFolder();
  const demo = await configServer(DEMO_INSTALL);
  writeFileSync(join(dir, 'state.json'), JSON.stringify({ port: Number(new URL(demo.base).port), pid: 0, base: demo.base, db: file }));
  const run = argv => local(parseArgs(['local', ...argv, '--native', '--folder', dir]), capture().out, { now: NOW });
  const before = readStore(file);
  try {
    for (const verb of ['age-request', 'fail-card']) {
      await assert.rejects(run([verb, '--decision', 'DEC-0206']), /local run only.*is a demo install/);
      await assert.rejects(run([verb, '--decision', 'DEC-0206', '--base', 'https://demo.example.org']), /local run only.*not a local server on a loopback http URL/);
      await assert.rejects(run([verb, '--decision', 'DEC-0206', '--mode', 'demo']), /local run only.*--mode demo/);
      await assert.rejects(run([verb, '--decision', 'DEC-0206', '--base', 'http://127.0.0.1:1']), /is not the server this folder started/);
    }
    assert.deepEqual(readStore(file), before, 'the store is unchanged');
    rmSync(join(dir, 'state.json'));
    await assert.rejects(run(['fail-card', '--decision', 'DEC-0206']), /has no state\.json/);
  } finally {
    demo.server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

// ---- demo local itsm-report: the change tool of the linked portfolio, on a local run (wave 5, S-05.8) ----

// A store with three changes: a submitted change in linked mode with the change tool's number and link, a draft in
// linked mode, and a submitted built-in change.
function linkedFolder() {
  const { dir, file } = rehearsalFolder();
  const db = new sqlite.DatabaseSync(file);
  const row = db.prepare('INSERT INTO "Row" VALUES (?, ?, NULL, ?, 1, NULL, ?, ?)');
  const on = new Date(NOW - DAY).toISOString();
  row.run('change-request', ID(4234), JSON.stringify({ recordNumber: 'CHG-0234', title: 'Contractor Portal sign-in page update', mode: 'linked', statusMeaning: 'submitted', externalChangeNumber: 'CHG0031742', externalChangeUrl: 'https://itsm.example.org/change/CHG0031742' }), on, on);
  row.run('change-request', ID(4243), JSON.stringify({ recordNumber: 'CHG-0243', title: 'Customer Feedback Bot pilot', mode: 'linked', statusMeaning: 'draft', externalChangeNumber: 'CHG0031755', externalChangeUrl: 'https://itsm.example.org/change/CHG0031755' }), on, on);
  row.run('change-request', ID(4206), JSON.stringify({ recordNumber: 'CHG-0206', title: 'Retire the old export flow', mode: 'built-in', statusMeaning: 'submitted' }), on, on);
  db.close();
  return { dir, file };
}

// A local server that answers config.json and the record endpoint's change authorization route, and keeps each report.
function changeToolServer(config, answer) {
  const reports = [];
  const server = createServer((req, res) => {
    let text = '';
    req.on('data', c => { text += c; });
    req.on('end', () => {
      if (req.method === 'GET' && req.url === '/app/config.json') {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify(config));
        return;
      }
      if (req.method === 'POST' && req.url === CHANGE_AUTHORIZATION_PATH) {
        const body = JSON.parse(text);
        reports.push({ identity: req.headers['x-product-dev-identity'], authorization: req.headers.authorization ?? null, body });
        const [status, envelope] = answer(body);
        res.writeHead(status, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify(envelope));
        return;
      }
      res.writeHead(404, { 'Content-Type': 'application/json' });
      res.end('{}');
    });
  });
  return new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve({ server, reports, base: 'http://127.0.0.1:' + server.address().port })));
}

const REPORTED = body => [200, { ok: true, summary: "The change tool's report is recorded. Authorized: reported by the change tool.", data: { created: true, state: body.state, authorization: { authorized: body.state === 'authorized', basis: 'itsm-step' } } }];

test("change numbers: the change's own number, or the change tool's", () => {
  assert.deepEqual(changeNumber('chg-0234'), { recordNumber: 'CHG-0234' });
  assert.deepEqual(changeNumber('234'), { recordNumber: 'CHG-0234' });
  assert.deepEqual(changeNumber('CHG0031742'), { externalChangeNumber: 'CHG0031742' });
  assert.throws(() => changeNumber(''), UsageError);
  assert.deepEqual(AUTHORIZATION_STATES, ['authorized', 'not-authorized', 'cancelled']);
});

test("local itsm-report posts the change tool's report of a linked change as its workload, and reads the store only", { skip: !sqlite && 'needs node:sqlite (Node.js 22.13 or later)' }, async () => {
  const { dir, file } = linkedFolder();
  const { server, reports, base } = await changeToolServer(LOCAL_RUN, REPORTED);
  writeFileSync(join(dir, 'state.json'), JSON.stringify({ port: Number(new URL(base).port), pid: 0, base, db: file }));
  const run = (argv, out) => local(parseArgs(['local', ...argv, '--native', '--folder', dir]), out, { now: NOW });
  const before = readFileSync(file);
  try {
    const said = capture();
    assert.equal(await run(['itsm-report', '--change', 'CHG0031742', '--state', 'authorized'], said.out), 0, said.text());
    assert.match(said.text(), /the change tool reports CHG-0234 "Contractor Portal sign-in page update" \(CHG0031742 in the change tool\) as authorized/);
    assert.match(said.text(), /Authorized: reported by the change tool\./);
    assert.equal(reports.length, 1);
    const [r] = reports;
    assert.equal(r.identity, CHANGE_TOOL_IDENTITY, "the report comes from the change tool's development identity");
    assert.equal(r.authorization, null, 'no token of a person');
    assert.equal(r.body.changeRequestId, ID(4234));
    assert.equal(r.body.state, 'authorized');
    assert.equal(r.body.evidenceUrl, 'https://itsm.example.org/change/CHG0031742', "the change's own link by default");
    assert.equal(r.body.externalChangeNumber, 'CHG0031742');
    assert.equal(r.body.reportedOn, new Date(NOW - 1000).toISOString(), 'a moment before now, never later');
    assert.match(r.body.idempotencyKey, /^demo-itsm-CHG-0234-authorized-/);
    assert.ok(r.body.note);

    const json = capture();
    assert.equal(await run(['itsm-report', '--change', 'CHG-0234', '--state', 'cancelled', '--evidence-url', 'https://itsm.example.org/change/CHG0031742/history', '--key', 'retry-1', '--json'], json.out), 0, json.text());
    const result = JSON.parse(json.text());
    assert.equal(result.ok, true);
    assert.equal(result.state, 'cancelled');
    assert.equal(result.change.externalChangeNumber, 'CHG0031742');
    assert.equal(reports[1].body.idempotencyKey, 'retry-1');
    assert.equal(reports[1].body.evidenceUrl, 'https://itsm.example.org/change/CHG0031742/history');

    await assert.rejects(run(['itsm-report', '--change', 'CHG-0206', '--state', 'authorized'], capture().out), /CHG-0206 "Retire the old export flow" is in built-in mode/);
    await assert.rejects(run(['itsm-report', '--change', 'CHG0031755', '--state', 'authorized'], capture().out), /is a draft/);
    await assert.rejects(run(['itsm-report', '--change', 'CHG-0999', '--state', 'authorized'], capture().out), /no change CHG-0999/);
    await assert.rejects(run(['itsm-report', '--change', 'CHG-0234', '--state', 'approved'], capture().out), /--state is authorized, not-authorized, cancelled/);
    assert.equal(reports.length, 2, 'a refused command posts nothing');
    assert.ok(readFileSync(file).equals(before), 'the store is unchanged: the engine writes the fact, not the kit');
  } finally {
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

test('local itsm-report says what the engine refused, and refuses a demo install and a folder whose server does not answer', { skip: !sqlite && 'needs node:sqlite (Node.js 22.13 or later)' }, async () => {
  const { dir, file } = linkedFolder();
  const refused = await changeToolServer(LOCAL_RUN, () => [422, { ok: false, summary: 'Refused.', error: { code: 'rule_violation', message: 'The report names change CHG0043, and the change records CHG0031742.' } }]);
  const demo = await changeToolServer(DEMO_INSTALL, REPORTED);
  const run = (argv, out = capture().out) => local(parseArgs(['local', ...argv, '--native', '--folder', dir]), out, { now: NOW });
  try {
    writeFileSync(join(dir, 'state.json'), JSON.stringify({ port: Number(new URL(refused.base).port), pid: 0, base: refused.base, db: file }));
    const said = capture();
    assert.equal(await run(['itsm-report', '--change', 'CHG-0234', '--state', 'authorized'], said.out), 1);
    assert.match(said.text(), /Refused \(422, rule_violation\): The report names change CHG0043/);

    writeFileSync(join(dir, 'state.json'), JSON.stringify({ port: Number(new URL(demo.base).port), pid: 0, base: demo.base, db: file }));
    await assert.rejects(run(['itsm-report', '--change', 'CHG-0234', '--state', 'authorized']), /local run only.*is a demo install/);
    await assert.rejects(run(['itsm-report', '--change', 'CHG-0234', '--state', 'authorized', '--mode', 'demo']), /local run only.*--mode demo/);
    assert.equal(demo.reports.length, 0, 'nothing is posted to a demo install');

    writeFileSync(join(dir, 'state.json'), JSON.stringify({ port: 1, pid: 0, base: 'http://127.0.0.1:1', db: file }));
    await assert.rejects(run(['itsm-report', '--change', 'CHG-0234', '--state', 'authorized']), /No server answers at http:\/\/127\.0\.0\.1:1/);
  } finally {
    refused.server.close();
    demo.server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

test('the kit holds no package manifest: the non-browser commands need no packages', () => {
  const kit = join(SRC, 'demo', 'kit');
  assert.ok(!readdirSync(kit).some(f => f === 'package.json' || f === 'node_modules'));
});
