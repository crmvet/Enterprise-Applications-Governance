// kit.test.mjs: the demo kit's own tests. Offline: no product server, no WSL, no Azure. The commands that call a
// server run against a small fake server on 127.0.0.1 that answers the way the product does.
// Run from src/: node --test demo/kit/test/kit.test.mjs (tools/ci.mjs runs it as its "kit" check).
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, rmSync, utimesSync, writeFileSync } from 'node:fs';
import { homedir, tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { MADE_DAYS_AGO_MAX, UsageError, madeDaysAgo, parseArgs } from '../lib/args.mjs';
import { ANCHOR_PERSONA, check, dayFrom, evaluate, matchesWhere, meets, readExtraBinding, readScenarios, resolveInput, storyRequestOf } from '../lib/check.mjs';
import { createClient, plain, readPersonas } from '../lib/client.mjs';
import { local, madeAgeCheck, madeFields, madeStoreRefusal, makeAged, mirrorRules, sameWebBuild, seedArgs, serverArgs, snapshotOf, webAppIsStale, webEntry, writeState, wslArgs } from '../lib/local.mjs';
import { SRC, toWslPath } from '../lib/paths.mjs';
import { play, playPlan } from '../lib/play.mjs';
import { refresh, stateServes } from '../lib/refresh.mjs';
import { AUTHORIZATION_STATES, CHANGE_AUTHORIZATION_PATH, CHANGE_TOOL_IDENTITY, changeNumber, decisionNumber, engineTime } from '../lib/rehearse.mjs';
import { STEPS, buildFiles, commandLine, parseEnvValues, plan, redact, sandbox, shownLines, shownPath } from '../lib/sandbox.mjs';
import { estateMove, estateMoveText, historyOf, madeMove, rekeySnapshots, seedWorld, writeMovedSeed } from '../lib/estate.mjs';
import { CONFIGURATION_REVIEW_DAYS_AFTER, DIRECTOR_DRAFT, ESTATE_ANCHOR, ESTATE_DAY, INSTALL_DAYS_BEFORE, configurationReviewLate, configurationReviewNote, daysBetween, directorDraftAgeOf, estateDayFromAnchor, estateShiftDays, isEstateAnchor, localDayOf, moveDate, moveDates, shiftedNow } from '../../../adapters/azure/seed/estate-dates.mjs';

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
  const pending = [{ persona: 'kevin', approvalsAskedOfThem: 1 }];
  assert.equal((await evaluate({ label: 'x', as: 'mike', tool: 't', where: { n: { min: 2 } } }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', as: 'mike', tool: 't', where: { name: 'C' } }, { read, pending })).ok, false);
  assert.equal((await evaluate({ label: 'x', as: 'mike', tool: 't', count: { equals: 2 } }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', as: 'mike', tool: 't', value: 'data.ownerGaps', expect: 2 }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', pending: 'kevin', field: 'approvalsAskedOfThem' }, { read, pending })).ok, true);
  assert.equal((await evaluate({ label: 'x', pending: 'kevin', field: 'approvalsAskedOfThem', expect: { min: 2 } }, { read, pending })).ok, false);
  const looked = await evaluate({
    label: 'x', as: 'mike', tool: 't', value: 'data.ownerGaps', expect: 2,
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
  const input = await resolveInput(read, 'jason', { from: { $day: 0 }, to: { $day: 13 }, keys: [{ $day: -1 }], portfolioId: { $lookup: { tool: 'list_portfolios', where: { name: 'B' }, pick: 'portfolioId' } } }, now);
  assert.deepEqual(input, { from: '2026-11-29', to: '2026-12-12', keys: ['2026-11-28'], portfolioId: 'p1' });
  // Inside a $lookup's own input: its $day values, and a $lookup inside it, are resolved before its read is sent
  // (fix round 3 of wave 5).
  seen.length = 0;
  const nested = await resolveInput(read, 'jason', {
    portfolioId: { $lookup: { tool: 'get_change_schedule', input: { from: { $day: -2 }, to: { $day: 5 }, portfolioId: { $lookup: { tool: 'list_portfolios', where: { name: 'B' }, pick: 'portfolioId' } } }, where: { name: 'B' }, pick: 'portfolioId' } },
  }, now);
  assert.deepEqual(nested, { portfolioId: 'p1' });
  assert.deepEqual(seen.at(-1), { from: '2026-11-27', to: '2026-12-04', portfolioId: 'p1' }, 'the outer lookup reads with its input resolved');
  assert.ok(!JSON.stringify(seen).includes('$day'), 'no $day reaches a read');
});

// ---- a fake product server ----

const PERSONAS = readPersonas();

// The estate's anchor as get_deployments answers it, for a store that reads as on estateDay: Invoice Matching 1.12.1 to
// Finance Prod finished six days before it. A correction of it and another deployment are listed too.
function anchorReply(estateDay) {
  const record = (version, finished, extra = {}) => ({ applicationName: 'Invoice Matching', artifactName: 'invoice-matching', artifactVersion: version, targetLabel: 'Finance Prod', finishedOn: finished, correctsRecordId: null, ...extra });
  return { ok: true, data: { items: [
    record('1.12.0', moveDate(estateDay, -14) + 'T16:05:00Z'),
    record('1.12.1', moveDate(estateDay, -2) + 'T09:00:00Z', { correctsRecordId: '00000000-0000-4000-8000-000000004599' }),
    record('1.12.1', moveDate(estateDay, -6) + 'T12:10:00.0000000Z'),
  ], counts: {}, totalCount: 3 } };
}

// Every check() test's server answers the anchor of a store made today, so its GO line has no Estate day warning.
function fakeServer(handlers) {
  handlers = { get_deployments: () => anchorReply(localDayOf()), ...handlers };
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
      { id: 'S-01', title: 'Kevin answers', personas: ['kevin'], useCases: [], screens: [], preconditions: [{ label: 'Kevin has the card', as: 'kevin', tool: 'list_approvals', input: { view: 'mine' }, where: { 'decision.statement': { contains: 'safety findings' } } }] },
      { id: 'S-02', title: 'Teams', personas: ['mike'], useCases: [], screens: [], preconditions: [{ label: 'the Change board waits', as: 'mike', tool: 'list_teams', where: { name: 'Change board', waitingCount: { min: 1 } } }] },
    ],
    runs: {
      'kevin-track': { title: 'Track: Kevin', doc: 'tracks.md', steps: ['S-01.1', 'S-01.2'] },
      'board-track': { title: 'Track: the board', doc: 'tracks.md', before: ['S-02.1'], steps: ['S-01.1'] },
    },
  }));
  const { server, base } = await fakeServer({
    get_demo_freshness: () => fresh,
    list_approvals: (input, who) => ({ ok: true, data: { items: who === 'kevin' && input.view === 'mine' ? [{ decision: { statement: 'Allow Visit Report Agent to send the open safety findings' } }] : [], totalCount: 0 } }),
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
    assert.equal(await check(parseArgs(['check', '--base', base, '--track', 'kevin-track']), tracked.out, { scenarioFile }), 0, tracked.text());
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
  writeFileSync(scenarioFile, JSON.stringify({ description: 'test', personaCount: PERSONAS.length, scenarios: [{ id: 'S-01', title: 'x', personas: ['kevin'], useCases: [], screens: [], preconditions: [{ label: 'always', pending: 'kevin', field: 'queue', expect: { min: 0 } }] }] }));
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
  const pre = { label: 'asked', as: 'sarah', tool: 'list_approvals', input: { view: 'mine' }, where: { 'decision.statement': { contains: 'retire the old export' } } };
  const items = [
    { state: 'expires-soon', hoursLeft: 20, decision: { recordNumber: 'DEC-0300', statement: 'Something else' } },
    { state: 'expired', hoursLeft: -3, decision: { recordNumber: 'DEC-0206', statement: 'Authorize the change: Retire the old export flow' } },
  ];
  assert.deepEqual(storyRequestOf(pre, items), { state: 'expired', item: items[1] });
  assert.equal(storyRequestOf({ ...pre, where: { 'decision.statement': 'Something else' } }, items).state, 'soon');
  assert.equal(storyRequestOf({ ...pre, tool: 'list_documents' }, items), null);
  assert.equal(storyRequestOf(pre, []), null);
});

// ---- the estate day (wave 6): the day the store reads as on, read from the estate's anchor ----

test('demo check: Estate day is ok on a store made today, WARN with the rebuild hint on an older one, WARN when the anchor cannot be read', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-check-'));
  const scenarioFile = join(dir, 'scenarios.json');
  writeFileSync(scenarioFile, JSON.stringify({ description: 'test', personaCount: PERSONAS.length, scenarios: [{ id: 'S-01', title: 'x', personas: ['kevin'], useCases: [], screens: [], preconditions: [{ label: 'always', pending: 'kevin', field: 'queue', expect: { min: 0 } }] }] }));
  const now = new Date(2026, 11, 3, 23, 30); // 23:30 on 3 Dec 2026, on the machine's own calendar
  const today = '2026-12-03';
  let answer = () => anchorReply(today);
  const { server, calls, base } = await fakeServer({ get_demo_freshness: () => fresh, get_deployments: () => answer() });
  const run = async (json = false) => {
    const c = capture();
    const code = await check(parseArgs(['check', '--base', base, ...(json ? ['--json'] : [])]), c.out, { scenarioFile, now });
    return { code, text: c.text(), result: json ? JSON.parse(c.text()) : null };
  };
  try {
    // A store made today: finishedOn today minus 6.
    let r = await run();
    assert.equal(r.code, 0, r.text);
    assert.match(r.text, /Estate day\s+ok\s+the store reads as on today, 2026-12-03/);
    assert.match(r.text, /GO: every check passed/);
    const read = calls.filter(x => x.tool === 'get_deployments');
    assert.ok(read.length >= 1 && read.every(x => x.who === ANCHOR_PERSONA && x.input.latestOnly === false), 'read as the change manager, the whole history');

    // A store made three days before: finishedOn today minus 9. Still GO: an older store demos.
    answer = () => anchorReply(moveDate(today, -3));
    r = await run();
    assert.equal(r.code, 0, r.text);
    assert.match(r.text, /Estate day\s+WARN\s+the store reads as on 2026-11-30, 3 days before today: S-01's overdue and stale counts differ from the script/);
    assert.match(r.text, /Estate day: Make the store again for the demo: "demo local up" \(a local run\) or "demo sandbox rebuild" \(a demo install\), with --demo-day <the demo day> when it is made before that day\./);
    assert.match(r.text, /GO, with a warning: every check passed \(see WARN above\)/);
    const older = (await run(true)).result.checks.estateDay;
    assert.deepEqual([older.ok, older.warn, older.estateDay, older.days, older.today], [true, true, '2026-11-30', 3, today]);
    assert.equal(older.configurationReviewLate, false, 'three days old: the configuration review is still two days ahead');

    // A store a week old (wave 8, W8-03-1): the 180-day configuration review fell due 5 days after the estate day, so it
    // is late; still GO, with the rebuild named.
    answer = () => anchorReply(moveDate(today, -7));
    r = await run();
    assert.equal(r.code, 0, r.text);
    assert.match(r.text, /Estate day\s+WARN\s+the store reads as on 2026-11-26, 7 days before today: S-01's overdue and stale counts differ from the script, and the configuration revi/);
    assert.match(r.text, /Estate day: The 180-day configuration review is 2 days late on this store \(version 1 was published 182 days ago\): the Admin page shows it late and the configuration-not-kept signal fires\./);
    assert.match(r.text, /Estate day: Make the store again for the demo/);
    assert.equal((await run(true)).result.checks.estateDay.configurationReviewLate, true);

    // A store made for a later demo day reads ahead of today.
    answer = () => anchorReply(moveDate(today, 2));
    r = await run();
    assert.equal(r.code, 0, r.text);
    assert.match(r.text, /Estate day\s+WARN\s+the store reads as on 2026-12-05, 2 days after today: it was made for a later demo day/);
    assert.match(r.text, /Estate day: S-01's overdue and stale counts match the script on 2026-12-05, the day the store was made for\./);

    // No anchor, and a refused read: WARN, never FAIL.
    answer = () => ({ ok: true, data: { items: [], counts: {}, totalCount: 0 } });
    r = await run();
    assert.equal(r.code, 0, r.text);
    assert.match(r.text, /Estate day\s+WARN\s+the store's estate day cannot be read, so S-01's overdue and stale counts may differ from the script/);
    assert.match(r.text, /Estate day: The estate's anchor, the deployment of Invoice Matching 1\.12\.1 to Finance Prod, was not found \(no such deployment record\)\./);
    assert.match(r.text, /Estate day: Make the store again for the demo/);
    answer = () => ({ ok: false, status: 403, error: { code: 'forbidden', message: 'Not allowed.' } });
    r = await run();
    assert.equal(r.code, 0, r.text);
    assert.match(r.text, /Estate day\s+WARN/);
    assert.match(r.text, /was not found \(get_deployments: forbidden \(403\)\. Not allowed\.\)/);
    assert.equal((await run(true)).result.checks.estateDay.estateDay, null);
  } finally {
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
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
      id: 'S-11', title: 'Roles', personas: ['mike'], useCases: [], screens: [],
      preconditions: [{ label: 'Every human role is bound to a group that exists', as: 'mike', tool: 'check_role_bindings', input: {}, list: 'data.bindings', page: false, where: { groupExists: false }, count: { equals: 0 }, installOwnGroup: 'group.objectId' }],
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

test('a store\'s age: the days between two days across a month end and a year end, and the estate day from the anchor', () => {
  assert.equal(daysBetween('2026-11-28', '2026-12-03'), 5, 'across a month end');
  assert.equal(daysBetween('2026-12-30', '2027-01-02'), 3, 'across a year end');
  assert.equal(daysBetween('2027-01-02', '2026-12-30'), -3, 'negative when the second day is earlier');
  assert.equal(daysBetween('2028-02-28', '2028-03-01'), 2, 'a leap day counts');
  assert.equal(daysBetween(ESTATE_DAY, ESTATE_DAY), 0);
  assert.throws(() => daysBetween('2026-02-30', '2026-03-01'), /calendar day/);
  assert.throws(() => daysBetween('2026-11-28T00:00Z', '2026-11-29'), /Not a day/);
  // The date part of finishedOn is taken as written, plus six days; the engine's seven-digit fraction too.
  assert.equal(estateDayFromAnchor('2026-11-22T12:10:00Z'), ESTATE_DAY);
  assert.equal(estateDayFromAnchor('2026-12-26T23:59:00.0000000Z'), '2027-01-01');
  assert.equal(estateDayFromAnchor('2026-11-22'), ESTATE_DAY);
  for (const no of [null, undefined, '', 'yesterday', '2026-02-30T10:00Z', 42]) assert.equal(estateDayFromAnchor(no), null, String(no));
  assert.equal(ESTATE_ANCHOR.daysBeforeEstateDay, 6);
  const anchor = { applicationName: 'Invoice Matching', artifactVersion: '1.12.1', targetLabel: 'Finance Prod', correctsRecordId: null };
  assert.ok(isEstateAnchor(anchor));
  assert.ok(!isEstateAnchor({ ...anchor, correctsRecordId: '00000000-0000-4000-8000-000000004599' }), 'a correction is not the anchor');
  assert.ok(!isEstateAnchor({ ...anchor, artifactVersion: '1.12.0' }));
  assert.ok(!isEstateAnchor(null));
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
    // The store's age (wave 6): the anchor's finishedOn tells the day the store reads as on.
    assert.equal(estateDayFromAnchor(deployment.columns.finishedOn), demoDay, demoDay + ': the estate day read from the anchor');
    const target = moved.find(r => r.id === deployment.columns.deploymentTarget);
    const app = moved.find(r => r.id === deployment.columns.businessApplication);
    assert.ok(isEstateAnchor({ applicationName: app.columns.name, artifactVersion: artifact.columns.version, targetLabel: target.columns.labelAsSeen, correctsRecordId: null }), demoDay + ': the anchor as get_deployments names it');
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

// ---- the install day, the measure history and the change tool's row (the seed of wave 6) ----

const BALANCED = join(SRC, 'config', 'presets', 'balanced');
const presetRows = name => JSON.parse(readFileSync(join(BALANCED, name + '.json'), 'utf8')).rows;
const estateFile = () => JSON.parse(readFileSync(join(SEED_DIR, 'demo-estate.json'), 'utf8'));
const demoBinding = () => JSON.parse(readFileSync(join(SEED_DIR, 'demo-binding.patch.json'), 'utf8'));
// The estate as written, and moved to two other demo days as local up and sandbox rebuild move it.
const DEMO_DAYS = [ESTATE_DAY, '2026-12-22', '2027-03-01'];
const estateOn = day => moveDates(estateFile(), estateShiftDays(day));
const PRIYA_ID = '00000000-0000-4000-8000-000000000211';
// The day a row of the evidence pack's seven entities is dated by when it is final or a fact; null while in flight.
const FINAL_DAY = {
  decision: c => (['accepted', 'rejected'].includes(c.statusMeaning) ? c.decidedOn : null),
  'approval-record': c => c.respondedOn ?? null,
  'deployment-record': c => c.finishedOn,
  'change-request': c => (['completed', 'rejected', 'withdrawn'].includes(c.statusMeaning) ? c.createdOn : null),
  review: c => (['done', 'cancelled'].includes(c.statusMeaning) ? c.doneOn ?? null : null),
  'document-link': c => c.lastUpdatedOn ?? null,
  'delivery-link': c => c.linkedOn,
};
const beforeDay = (value, installedOn) => (value.length === 10 ? value < installedOn.slice(0, 10) : Date.parse(value) < Date.parse(installedOn));
// The day an AI draft was drafted, as get_measures and get_ai_activity read it with no audit entry.
const draftedDay = c => c.createdOn ?? c.engineCheckedOn;
// MeasureWindows.IndexOf in the MCP core (wave 7): six windows of 30 days, index 5 ending on end, the reader's own
// calendar day when the server accepts it, else the UTC day. An event keeps its UTC day (the date part of the moment as
// written). A day after the later of end and the UTC day of now (utcToday), or before the oldest window, falls in none.
// A day after end but not after utcToday falls in the newest window: west of UTC in the evening the UTC day is already
// tomorrow, and a deployment of the last hours would otherwise drop out of every window. East of UTC the bound is end
// itself, so a moment dated on the reader's own day counts. When end is utcToday this is the plain rule. The test
// "windowOf and the server's IndexOf agree" pins both the cases and the server's lines.
const windowOf = (moment, end, utcToday = end) => {
  const day = moment.slice(0, 10);
  const last = utcToday > end ? utcToday : end;
  const age = daysBetween(day, end);
  if (day > last || age >= 180) return -1;
  return age < 0 ? 5 : 5 - Math.floor(age / 30);
};

// Wave 8 (W8-03-1): the install moved from 119 to 175 days before the estate day, so six 30-day windows of demo history
// fit after it, and the 180-day configuration review now falls 5 days after the estate day instead of 61.
test('installedOn is 175 days before the estate day and moves with it, and the configuration review falls 5 days after the estate day', () => {
  assert.equal(INSTALL_DAYS_BEFORE, 175);
  assert.equal(estateFile().installedOn, '2026-06-06T09:00:00Z', 'as written, and so with --fixed-dates');
  const reviewDays = presetRows('setting').find(s => s.key === 'configuration-review-days').value;
  for (const day of DEMO_DAYS) {
    const { installedOn } = estateOn(day);
    assert.match(installedOn, /^\d{4}-\d{2}-\d{2}T09:00:00Z$/, day);
    assert.equal(daysBetween(installedOn.slice(0, 10), day), INSTALL_DAYS_BEFORE, day + ': the install day');
    // Version 1 is published at installedOn, so the next configuration review is installedOn plus Balanced's days.
    const review = moveDate(installedOn.slice(0, 10), reviewDays);
    assert.equal(daysBetween(day, review), CONFIGURATION_REVIEW_DAYS_AFTER, day + ': the configuration review on ' + review + ' is 5 days after the demo day');
  }
  assert.equal(CONFIGURATION_REVIEW_DAYS_AFTER, 5);
  assert.equal(reviewDays, INSTALL_DAYS_BEFORE + CONFIGURATION_REVIEW_DAYS_AFTER, 'the constant of the kit is the configuration-review-days of Balanced');
  // Late once the store reads more than 5 days old: the Admin page compares the due day with today, and signal 5 fires
  // at an age above 180 days.
  assert.deepEqual([0, 3, 4, 5, 6, 30].map(configurationReviewLate), [false, false, false, false, true, true]);
  assert.equal(configurationReviewLate(null), false);
  assert.equal(configurationReviewNote(3), '');
  assert.match(configurationReviewNote(4), /falls due tomorrow/);
  assert.match(configurationReviewNote(5), /falls due today/);
  assert.match(configurationReviewNote(6), /is 1 day late on this store \(version 1 was published 181 days ago\)/);
  // local up's moved copy and the sandbox's files step keep it 175 days before the demo day.
  const dir = mkdtempSync(join(tmpdir(), 'kit-install-'));
  try {
    const files = { rows: join(SEED_DIR, 'demo-estate.json'), binding: join(SEED_DIR, 'demo-binding.patch.json') };
    const out = writeMovedSeed(dir, { day: '2026-12-05', days: 7, fixed: false }, files);
    assert.equal(JSON.parse(readFileSync(out.rows, 'utf8')).installedOn, '2026-06-13T09:00:00Z');
    const write = { binding: join(dir, 'b.json'), rows: join(dir, 'r.json') };
    buildFiles({ ...files, extraBinding: null, extraRows: null, days: 7 }, write);
    assert.equal(JSON.parse(readFileSync(write.rows, 'utf8')).installedOn, '2026-06-13T09:00:00Z');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('every final or fact row the evidence pack shows is stamped from installedOn on and unstamped before it, every open row keeps version 1, and Invoice Matching keeps the stamps S-15.3 names', () => {
  for (const day of DEMO_DAYS) {
    const { installedOn, rows } = estateOn(day);
    let unstamped = 0;
    for (const r of rows) {
      const dated = FINAL_DAY[r.entity]?.(r.columns);
      if (dated) {
        const before = beforeDay(dated, installedOn);
        assert.equal(r.columns.configurationSetVersion, before ? undefined : 1, day + ': ' + r.entity + ' ' + r.id + ' dated ' + dated);
        if (before) unstamped++;
      } else {
        assert.equal(r.columns.configurationSetVersion, 1, day + ': ' + r.entity + ' ' + r.id + ' is open or undated and keeps version 1');
      }
    }
    // Wave 8 (W8-03-1): the install moved 56 days earlier, so rows dated from June to July 2026 are after it now and
    // carry version 1; 21 rows stay from before it (was about forty).
    assert.ok(unstamped >= 15, day + ': about twenty rows are history from before the install: ' + unstamped);
    const decision = n => rows.find(r => r.entity === 'decision' && r.columns.recordNumber === n);
    // The accepted data-use decisions before the install are judged under version 1 by the engine, and read unstamped.
    const dataUses = rows.filter(r => r.entity === 'decision' && r.columns.decisionType === 'data-use' && r.columns.statusMeaning === 'accepted' && !r.columns.configurationSetVersion);
    // Wave 8 (W8-03-1): DEC-0160, decided on 2026-07-01, is after the install on 2026-06-06 now, so it is stamped (was 13).
    assert.equal(dataUses.length, 12, day + ': DEC-0191 to DEC-0193 and DEC-0195 to DEC-0203');
    assert.equal(decision('DEC-0160').columns.configurationSetVersion, 1, day + ': decided after the install');
    assert.equal(decision('DEC-0194').columns.configurationSetVersion, 1, day + ': decided after the install');
    // S-15.3: Invoice Matching's deployments of 14 and 22 November, DEC-0129 and its two answers, and CHG-0203 keep
    // their stamp; its 2025 decisions read "No version stamp (seeded data)".
    const im = rows.find(r => r.entity === 'business-application' && r.columns.name === 'Invoice Matching').id;
    const deployments = rows.filter(r => r.entity === 'deployment-record' && r.columns.businessApplication === im);
    assert.equal(deployments.length, 2);
    for (const r of deployments) assert.equal(r.columns.configurationSetVersion, 1, day + ': ' + r.columns.finishedOn);
    const dec129 = decision('DEC-0129');
    assert.equal(dec129.columns.configurationSetVersion, 1);
    const answers = rows.filter(r => r.entity === 'approval-record' && r.columns.decision === dec129.id);
    assert.equal(answers.length, 2);
    for (const r of answers) assert.equal(r.columns.configurationSetVersion, 1);
    assert.equal(rows.find(r => r.entity === 'change-request' && r.columns.recordNumber === 'CHG-0203').columns.configurationSetVersion, 1);
    for (const n of ['DEC-0111', 'DEC-0196']) assert.equal(decision(n).columns.configurationSetVersion, undefined, day + ': ' + n);
  }
});

test('the measure history: AI drafts a person took forward and answered approvals, all after the install, as the Balanced rules ask them', () => {
  const rules = new Map(presetRows('approval-rule').map(r => [r.key, r]));
  for (const day of DEMO_DAYS) {
    const { installedOn, rows } = estateOn(day);
    const byId = new Map(rows.map(r => [r.id, r]));
    const drafts = rows.filter(r => r.columns.isAiCreated);
    assert.equal(drafts.length, 6, day + ': six seeded AI drafts');
    for (const { entity, id, columns: c } of drafts) {
      assert.equal(entity, 'decision', id);
      assert.equal(c.statusMeaning, 'accepted', c.recordNumber);
      assert.equal(c.draftedByClientApp, 'Claude Code', c.recordNumber);
      assert.equal(c.performedByActorKind, 'person', c.recordNumber + ' is taken forward by a person');
      assert.equal(c.performedByPrincipal, c.draftedForPrincipal, c.recordNumber + ' is taken forward by the person it was drafted for');
      assert.notEqual(c.draftedForPrincipal, PRIYA_ID, c.recordNumber + ' is not drafted for Emily Carter');
      assert.equal(byId.get(c.subjectApplication)?.columns.usesAi, true, c.recordNumber + ' is on an application that uses AI');
      assert.ok(draftedDay(c) >= installedOn && draftedDay(c) <= c.decidedOn, c.recordNumber + ' is drafted after the install and before it was decided');
    }
    const records = rows.filter(r => r.entity === 'approval-record');
    assert.ok(records.length >= 8, day + ': ' + records.length + ' approval records');
    for (const { id, columns: a } of records) {
      const d = byId.get(a.decision).columns;
      const rule = rules.get(a.approvalRule);
      assert.ok(rule, id + ' names the Balanced rule ' + a.approvalRule);
      assert.equal(rule.decisionTypeKey, d.decisionType, id + ': the rule is for its decision\'s type');
      assert.equal(a.isConsultation, Boolean(rule.isConsultation), id);
      if (a.outcomeMeaning === 'approved' || a.outcomeMeaning === 'rejected') {
        assert.equal(a.approverActorMeaning, 'person', id + ' is a person\'s answer');
        assert.equal(a.approverPrincipalKind, 'user', id);
      }
      assert.ok(a.requestedOn >= installedOn, id + ' is asked after the install');
      if (d.isAiCreated) assert.ok(a.requestedOn >= draftedDay(d), id + ' is asked on or after its decision was drafted');
      assert.ok(a.requestedOn < a.respondedOn, id + ' is asked before it is answered');
      assert.ok(a.respondedOn <= d.decidedOn, id + ' is answered on or before its decision was decided');
      // Expires On is what the engine writes: Requested On plus the rule's Timeout Days, and none without one.
      assert.equal(a.expiresOn, rule.timeoutDays ? moveDate(a.requestedOn, rule.timeoutDays) : undefined, id + ' expires as its rule says');
      // An answer given at or after Expires On is kept and never counts (OP-03).
      const late = a.expiresOn !== undefined && a.respondedOn >= a.expiresOn;
      assert.equal(a.countsTowardRequirement, a.outcomeMeaning === 'approved' && !late, id + ' counts as OP-03 counts it');
    }
  }
});

test('Measures on the estate day, and on a store made 3 days ago: values in earlier windows, a baseline older than the newest window, and one late answer that keeps the baseline above 0 and below the target', () => {
  const rules = new Map(presetRows('approval-rule').map(r => [r.key, r]));
  const separation = presetRows('separation-rule').filter(r => r.ruleKind === 'approver-differs' && r.mustDifferFrom === 'proposer' && r.enforcement === 'refuse');
  const target = demoBinding().draftOperations.find(o => o.entity === 'setting' && o.key === 'measure-targets').values.value['decisions-on-time'];
  assert.equal(target, 90);
  // Each demo day read on that day, and a store made 3 days ago (demo local up --made-days-ago 3) read 3 days later.
  const cases = [
    ...DEMO_DAYS.map(day => ({ day, end: day })),
    ...DEMO_DAYS.map(day => ({ day: moveDate(day, -3), end: day })),
  ];
  for (const { day, end } of cases) {
    const { rows } = estateOn(day);
    const byId = new Map(rows.map(r => [r.id, r]));
    // The windows end on the reader's day (end). Every seeded row is dated on or before the estate day, so the newest
    // window's fold of a later UTC day never applies here; one model with the server keeps the two equal for rows a
    // person writes live in a US evening.
    const windowIn = moment => windowOf(moment, end);
    if (day !== end) {
      // The store's age and the windows read the same days: the anchor reads 3 days old as the store-age rule reads
      // it, and its finishedOn sits 6 + 3 days before the end of the newest window.
      const artifact = rows.find(r => r.entity === 'artifact-version' && r.columns.artifactName === 'invoice-matching' && r.columns.version === '1.12.1');
      const anchor = rows.find(r => r.entity === 'deployment-record' && r.columns.artifactVersion === artifact.id);
      assert.equal(daysBetween(estateDayFromAnchor(anchor.columns.finishedOn), end), 3, day + ': the store reads 3 days old on ' + end);
      assert.equal(daysBetween(anchor.columns.finishedOn.slice(0, 10), end), ESTATE_ANCHOR.daysBeforeEstateDay + 3);
      assert.equal(windowIn(anchor.columns.finishedOn), 5, day + ': the anchor is in the newest window');
    }
    const label = day === end ? day : day + ' read on ' + end;
    // MeasureTools.DecisionsOnTime: answered requests that are not consultations, by the day of the answer; on time
    // when answered on or before the day asked plus the rule's Timeout Days, else on or before Expires On.
    const onTime = Array.from({ length: 6 }, () => ({ on: 0, late: 0 }));
    for (const { columns: a } of rows.filter(r => r.entity === 'approval-record' && !r.columns.isConsultation && ['approved', 'rejected'].includes(r.columns.outcomeMeaning))) {
      const at = windowIn(a.respondedOn);
      if (at < 0) continue;
      const timeout = rules.get(a.approvalRule).timeoutDays;
      const due = timeout ? moveDate(a.requestedOn.slice(0, 10), timeout) : a.expiresOn?.slice(0, 10);
      if (!due || a.respondedOn.slice(0, 10) <= due) onTime[at].on++;
      else onTime[at].late++;
    }
    // MeasureTools.AiWorkAccepted: AI drafts taken forward, by the day each was drafted.
    const accepted = Array(6).fill(0);
    for (const { columns: c } of rows.filter(r => r.columns.isAiCreated && r.columns.performedByActorKind === 'person')) {
      const at = windowIn(draftedDay(c));
      if (at >= 0) accepted[at]++;
    }
    const valued = list => list.map((v, i) => (v ? i : -1)).filter(i => i >= 0);
    const timely = valued(onTime.map(w => w.on + w.late));
    const ai = valued(accepted);
    assert.ok(ai.length >= 3, label + ': AI work accepted has values in windows ' + ai);
    assert.ok(timely.length >= 2, label + ': decisions on time has values in windows ' + timely);
    assert.ok(Math.min(...ai) < Math.max(...ai) && Math.min(...timely) < Math.max(...timely), label + ': each baseline is older than the newest window with a value');
    const baseline = onTime[Math.min(...timely)];
    assert.equal(baseline.late, 1, label + ': the baseline window holds exactly one late answer');
    assert.ok(baseline.on >= 1, label + ': and at least one on time');
    const percent = (100 * baseline.on) / (baseline.on + baseline.late);
    assert.ok(percent > 0 && percent < target, label + ': the baseline ' + percent.toFixed(1) + '% is above 0 and below the ' + target + '% target');
    // No answer comes from its decision's proposer where a Balanced separation rule refuses it.
    for (const { id, columns: a } of rows.filter(r => r.entity === 'approval-record')) {
      const d = byId.get(a.decision).columns;
      const tier = byId.get(d.subjectApplication)?.columns.tier;
      const proposer = d.draftedForPrincipal ?? d.createdByPrincipal;
      for (const rule of separation) {
        const applies = (!rule.tierKey || rule.tierKey === tier) && (!rule.decisionTypeKey || rule.decisionTypeKey === d.decisionType);
        assert.ok(!(applies && proposer && proposer === a.approver), id + ' is answered by its proposer against ' + rule.key);
      }
    }
  }
});

test('windowOf and the server\'s IndexOf agree, for a moment whose UTC day is one after the local day too', () => {
  // A US evening: the clock reads 2026-12-02T01:30Z and the reader's day is 2026-12-01 (MeasureWindowDayTests).
  const end = '2026-12-01';
  const utc = '2026-12-02';
  assert.equal(windowOf('2026-12-02T01:00:00Z', end, utc), 5, 'a deployment of the last hours counts in the newest window');
  assert.equal(windowOf('2026-12-01T22:00:00Z', end, utc), 5);
  assert.equal(windowOf('2026-12-03T00:00:00Z', end, utc), -1, 'a day after the UTC day of now counts in none');
  assert.equal(windowOf('2026-12-02T01:00:00Z', utc), 5, 'with no day the windows end on the UTC day');
  // The window bounds read from the end day: 30 days each, the oldest from end minus 179.
  assert.equal(windowOf('2026-11-02', end, utc), 5, 'the newest window\'s first day');
  assert.equal(windowOf('2026-11-01', end, utc), 4);
  assert.equal(windowOf(moveDate(end, -179), end, utc), 0, 'the oldest window\'s first day');
  assert.equal(windowOf(moveDate(end, -180), end, utc), -1, 'before the oldest window');
  // East of UTC: the clock reads 2026-12-02T20:00Z and the reader's day is 2026-12-03. The bound is the end day.
  assert.equal(windowOf('2026-12-03T06:00:00Z', '2026-12-03', '2026-12-02'), 5, 'a moment dated on the reader\'s own day counts');
  assert.equal(windowOf('2026-12-04T00:00:00Z', '2026-12-03', '2026-12-02'), -1);
  // When the two days agree, the fold changes nothing: a later day counts in none, as before wave 7.
  assert.equal(windowOf('2026-12-02T01:00:00Z', end), -1, 'the reader\'s day is the UTC day: a later day counts in none');
  assert.equal(windowOf('2026-12-01T23:59:00Z', end), 5);
  // The server's own lines, so a change there fails here until the kit's model takes it too.
  const server = readFileSync(join(SRC, 'mcp', 'Product.Mcp.Core', 'Backend', 'InProcess', 'Tools', 'MeasureTools.cs'), 'utf8');
  const indexOf = server.slice(server.indexOf('public int IndexOf('), server.indexOf('public int AgeOf('));
  assert.match(indexOf, /DateTime last = End > _utcToday \? End : _utcToday;/, 'the bound is the later of the end and the UTC day');
  assert.match(indexOf, /if \(day > last \|\| day < From\(0\)\)\s*\{\s*return -1;/, 'after the bound or before the oldest window: none');
  assert.match(indexOf, /if \(day > End\)\s*\{\s*return Count - 1;/, 'after the end: the newest window');
  assert.match(indexOf, /return Count - 1 - \(int\)\(\(End - day\)\.TotalDays \/ Days\);/, 'else the plain rule');
  assert.match(server, /new MeasureWindows\(end, s\.Now\.Date, windowDays, count\)/, 'the windows end on the reader\'s day, bounded by the UTC day of now');
});

test('no seeded decision number is new: the highest is still DEC-0203, so the director keeps DEC-0204 and later', () => {
  const numbers = estateFile().rows.filter(r => r.entity === 'decision').map(r => r.columns.recordNumber).sort();
  assert.equal(numbers.at(-1), 'DEC-0203');
  assert.equal(new Set(numbers).size, numbers.length);
});

test('every workload grant of the demo binding has a Principal Reference in the estate, a service principal with a fictional label', () => {
  const grants = demoBinding().bindingOperations.filter(o => o.entity === 'workload-grant');
  assert.ok(grants.length >= 3, grants.length + ' workload grants');
  for (const day of DEMO_DAYS) {
    const { rows } = estateOn(day);
    for (const g of grants) {
      const p = rows.find(r => r.entity === 'principal-reference' && r.columns.entraObjectId.toLowerCase() === g.values.principalObjectId.toLowerCase());
      assert.ok(p, day + ': the ' + g.key + ' grant names ' + g.values.principalObjectId + ', which has no Principal Reference');
      assert.equal(p.columns.principalKind, 'service-principal', g.key);
      assert.match(p.columns.entraObjectId, /^00000000-0000-4000-8000-[0-9]{12}$/, g.key + ' has a fictional object ID');
      assert.match(p.columns.displayLabel, /^[A-Z][A-Za-z ]+$/, g.key + ' has a label in plain words');
      assert.doesNotMatch(p.columns.displayLabel, /unknown|servicenow|jira|remedy|cherwell|zendesk|freshservice/i, g.key + ' names no vendor');
    }
    const tool = grants.find(g => g.key === 'change-tool');
    assert.equal(rows.find(r => r.columns.entraObjectId === tool.values.principalObjectId).columns.displayLabel, 'Customer services change tool');
  }
});

// The owners the demo's inventory lists (wave 7): the gap check of S-22.15 compares each with the register's owners of
// the component's application. Send inspection reminders lists a person who is none of Inspection Scheduler's owners and
// whom no step or director owner change names there, so the run finds it differs in every run; the calendar connector
// lists Desk Booking's business owner, and no step or director owner change touches Desk Booking, so it agrees.
test('the demo inventory\'s listed owners: one differs from Inspection Scheduler\'s owners in every run, one is Desk Booking\'s business owner', () => {
  const inventory = JSON.parse(readFileSync(join(SEED_DIR, 'demo-inventory.json'), 'utf8'));
  // The owners Microsoft's agent registry lists (wave 11) are the next test's.
  const registryItems = new Set(inventory.items.filter(i => i.componentKindKey === 'microsoft-365-agent').map(i => i.externalId));
  const listed = Object.fromEntries(Object.entries(inventory.listedOwners).filter(([key]) => !registryItems.has(key)));
  assert.deepEqual(Object.keys(listed).sort(), ['flow-2b91d0', 'flow-6d02b8']);
  const rows = estateRows();
  const people = rows.filter(r => r.entity === 'principal-reference');
  const personOf = id => people.find(p => p.columns.entraObjectId.toLowerCase() === id.toLowerCase());
  const componentOf = key => rows.find(r => r.entity === 'technical-component' && r.columns.externalId === key);
  const appName = id => rows.find(r => r.entity === 'business-application' && r.id === id).columns.name;
  const ownersOf = app => rows.filter(r => r.entity === 'owner-assignment' && r.columns.businessApplication === app && !r.columns.endOn);
  for (const [key, id] of Object.entries(listed)) {
    assert.match(id, /^00000000-0000-4000-8000-[0-9]{12}$/, key + ' lists a fictional object ID');
    const component = componentOf(key);
    assert.ok(component, key + ' is a registered component');
    assert.equal(component.columns.componentKind, 'cloud-flow', key);
    assert.equal(component.columns.linkKind, 'power-platform-resource', key);
    const person = personOf(id);
    assert.ok(person, key + ' lists a person of the demo directory');
    assert.equal(person.columns.principalKind, 'user', key);
    assert.equal(person.columns.directoryState, 'enabled', key);
  }

  const reminders = componentOf('flow-2b91d0');
  const desk = componentOf('flow-6d02b8');
  assert.equal(appName(reminders.columns.businessApplication), 'Inspection Scheduler');
  assert.equal(appName(desk.columns.businessApplication), 'Desk Booking');
  const outsider = personOf(listed['flow-2b91d0']);
  assert.ok(!ownersOf(reminders.columns.businessApplication).some(o => o.columns.principal.toLowerCase() === listed['flow-2b91d0'].toLowerCase()), 'the listed owner of Send inspection reminders is none of Inspection Scheduler\'s owners');
  const deskOwner = ownersOf(desk.columns.businessApplication).find(o => o.columns.principal.toLowerCase() === listed['flow-6d02b8'].toLowerCase());
  assert.ok(deskOwner, 'the listed owner of the calendar connector is one of Desk Booking\'s owners');
  assert.deepEqual([deskOwner.columns.ownerRole, deskOwner.columns.isDeputy, personOf(listed['flow-6d02b8']).columns.displayLabel], ['business-owner', false, 'Karen Webb']);

  // No step's owner write names the outsider on Inspection Scheduler or touches Desk Booking at all.
  const specs = join(SRC, 'tests', 'e2e', 'specs');
  const ownerSteps = [];
  for (const f of readdirSync(specs).filter(n => n.endsWith('.spec.ts'))) {
    const steps = readFileSync(join(specs, f), 'utf8').split(/\n\s*step\(/).filter(s => /propose_owner_change|record_owner_leave|demo\.person\(/.test(s));
    ownerSteps.push(...steps.map(s => s.slice(1, 8)));
    for (const s of steps) {
      const name = s.slice(0, 60).split('\n')[0];
      assert.ok(!s.includes(outsider.columns.displayLabel), f + ', ' + name + ': an owner write names ' + outsider.columns.displayLabel);
      assert.ok(!s.includes('Desk Booking'), f + ', ' + name + ': an owner write names Desk Booking');
    }
  }
  assert.ok(ownerSteps.includes('S-04.10') && ownerSteps.length >= 8, 'the owner write steps are found: ' + ownerSteps.join(', '));

  // The director's owner changes name neither application, and never the outsider as a successor.
  const director = readFileSync(join(SEED_DIR, 'demo-director.mjs'), 'utf8').split('\n').filter(l => /successor: '/.test(l));
  assert.ok(director.length >= 2, director.length + ' director owner changes');
  const personas = readPersonas().filter(p => p.objectId.toLowerCase() === listed['flow-2b91d0'].toLowerCase()).map(p => p.name);
  for (const line of director) {
    assert.doesNotMatch(line, /Inspection Scheduler|Desk Booking/, line.trim());
    for (const name of personas) assert.ok(!line.includes("successor: '" + name + "'"), line.trim());
  }
});

// Microsoft's agent registry in the demo (wave 11, C-104; S-08.7). The demo's inventory serves the registry's agents: the
// registered Microsoft 365 agent of Expense Assistant, by its package ID, for which it lists no owner, so the director's
// registry run flags it and opens its flagged-agent decision; and one package that names Visit Report Agent's
// registered Entra agent identity, which it matches, listing Visit Report Agent's business owner, so it agrees. No
// director decision and no step's proposal is a flagged-agent decision on Expense Assistant, so the run opens the one.
test("the demo's agent registry: Expense Assistant has no owner listed, and Visit Report Agent's identity matches its package", () => {
  const inventory = JSON.parse(readFileSync(join(SEED_DIR, 'demo-inventory.json'), 'utf8'));
  const rows = estateRows();
  const appNamed = name => rows.find(r => r.entity === 'business-application' && r.columns.name === name);
  const component = key => rows.find(r => r.entity === 'technical-component' && r.columns.externalId === key);

  const expense = component('pkg-expense-assistant');
  assert.ok(expense, 'Expense Assistant holds its registry agent');
  assert.deepEqual([expense.columns.componentKind, expense.columns.businessApplication], ['microsoft-365-agent', appNamed('Expense Assistant').id]);
  assert.match(expense.columns.url, /^https:\/\/[a-z.]+\.example\.org\//);
  assert.ok(!('pkg-expense-assistant' in inventory.listedOwners), 'the registry lists no owner for Expense Assistant');

  const registry = inventory.items.filter(i => i.componentKindKey === 'microsoft-365-agent');
  assert.deepEqual(registry.map(i => i.externalId), ['pkg-visit-report']);
  const identity = component(registry[0].agentIdentityId);
  assert.ok(identity, 'the package names a registered Entra agent identity');
  assert.deepEqual([identity.columns.componentKind, identity.columns.businessApplication], ['entra-agent-identity', appNamed('Visit Report Agent').id]);
  assert.ok(!component('pkg-visit-report'), 'no component holds the package ID, so the identity decides the match');
  const owner = rows.find(r => r.entity === 'owner-assignment' && r.columns.businessApplication === identity.columns.businessApplication
    && r.columns.ownerRole === 'business-owner' && !r.columns.isDeputy && !r.columns.endOn);
  assert.equal(owner.columns.principal.toLowerCase(), inventory.listedOwners['pkg-visit-report'].toLowerCase());

  const director = readFileSync(join(SEED_DIR, 'demo-director.mjs'), 'utf8');
  assert.doesNotMatch(director, /type: 'flagged-agent', app: 'Expense Assistant'/);
  assert.match(director, /registryGapCheckStep\(REGISTRY_CHECK\);\s*\n\s*await gapCheckStep\(GAP_CHECK\);/, 'the registry run comes just before the Power Platform run, which stays the latest');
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
    assert.ok(calls.filter(c => c.tool === 'renew_approval_request').every(c => c.input.validateOnly === true && c.who === 'mike'));

    const c = capture();
    assert.equal(await refresh(parseArgs(['refresh', '--base', base, '--no-director']), c.out, { localState: () => null }), 0, c.text());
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
    assert.equal(await refresh(parseArgs(['refresh', '--base', base, '--no-director']), c.out, { localState: () => null }), 1);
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
    // Wave 8 (W8-01-4): the sandbox runs its daily check, and so takes its State Snapshot, at 06:00 UTC.
    assert.match(text, /\$ azd env set PRODUCT_DUE_STATE_REFRESH_HOUR_UTC 6/);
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

// ---- demo sandbox rebuild: what it shows of a run, and the web app it deploys (wave 6) ----

const AZURE_DIR = join(SRC, 'adapters', 'azure');
const NOT_TO_PRINT = {
  AZURE_RESOURCE_GROUP: 'rg-not-to-print', AZURE_SQL_SERVER_NAME: 'sql-not-to-print', AZURE_SQL_SERVER_FQDN: 'sql-not-to-print.database.windows.net',
  AZURE_SQL_DATABASE_NAME: 'db-not-to-print', AZURE_ENV_NAME: 'env-not-to-print', PRODUCT_DEMO: 'true',
};
const envText = values => Object.entries(values).map(([k, v]) => k + '="' + v + '"').join('\n') + '\n';
const SRC_FORWARD = SRC.replace(/\\/g, '/');

// The tail of a real provision, with every name of the install made up.
const PROVISION_TAIL = [
  'Subscription: Sub-not-to-print (00000000-0000-4000-8000-0000000000f1)',
  'Location: West Europe',
  '',
  '  (✓) Done: Resource group: rg-not-to-print (1.4s)',
  '  (✓) Done: Function App: func-not-to-print (52.1s)',
  'Applying 0010_change_authorization.sql',
  'Schema version 10',
  '\u001b[32mSUCCESS\u001b[0m: Your application was provisioned in Azure in 3 minutes 12 seconds.',
  'You can view the resources created under the resource group rg-not-to-print in Azure Portal:',
  'https://portal.azure.com/#@/resource/subscriptions/00000000-0000-4000-8000-0000000000f1/resourceGroups/rg-not-to-print/overview',
].join('\r\n');
const SEEDED_LINE = 'Seeded azuresql:sql-not-to-print.database.windows.net/db-not-to-print: working-set version 1 (abc), 913 rows.';

test('shownLines leaves out azd\'s lines that name the install, rewrites the seed\'s store line and replaces every azd value', () => {
  const values = { ...NOT_TO_PRINT, AZURE_LOCATION: 'westeurope', SQL_CLIENT_IP_ADDRESS: '203.0.113.7', PRODUCT_DIRECTORY_READS: 'Off', PRODUCT_MAX: '10' };
  const text = [PROVISION_TAIL, SEEDED_LINE, 'The web app is built in ' + SRC_FORWARD + '/ui/harness/dist/app.', '  - Endpoint: https://func-not-to-print.azurewebsites.net/'].join('\n');
  const lines = shownLines(text, values);
  const shown = lines.join('\n');
  assert.doesNotMatch(shown, /not-to-print/i, shown);
  assert.doesNotMatch(shown, /SUCCESS|resource group|Subscription:|Location:|Endpoint:|Done:/i);
  assert.ok(lines.includes('Schema version 10'));
  assert.ok(lines.includes('Applying 0010_change_authorization.sql'));
  assert.ok(lines.includes('Seeded the install\'s database: working-set version 1 (abc), 913 rows.'), 'the version, hash and row count stay');
  assert.ok(lines.includes('The web app is built in src/ui/harness/dist/app.'), 'no checkout path');
  assert.ok(!shown.includes(SRC) && !shown.includes(SRC_FORWARD));
  // A value in a line that is kept prints as $NAME, ignoring case; short values, true, false and numbers are left alone.
  assert.deepEqual(shownLines('copied to RG-NOT-TO-PRINT and env-not-to-print, Off by default, 10 tries, true', values), ['copied to $AZURE_RESOURCE_GROUP and $AZURE_ENV_NAME, Off by default, 10 tries, true']);
  // A failure's tail keeps every line, so its error stays readable, with the values replaced, the names Bicep derives as
  // <resource> and the rest redacted.
  const failure = [
    'SUCCESS: Your application was provisioned in Azure in 3 minutes.',
    'ERROR: deployment of func-abc12def345gh failed: the storage account stabc12def345gh in rg-not-to-print is not ready.',
    'Standardization of the 13 settings stays as written.',
    'Retry at https://portal.azure.com/x from 203.0.113.7.',
  ].join('\n');
  const tail = shownLines(failure, values, { filter: false });
  assert.equal(tail.length, 4, 'nothing is left out of a failure');
  assert.equal(tail[1], 'ERROR: deployment of <resource> failed: the storage account <resource> in $AZURE_RESOURCE_GROUP is not ready.');
  assert.equal(tail[2], 'Standardization of the 13 settings stays as written.', 'no English word is taken for a storage account');
  assert.equal(tail[3], 'Retry at <url> from $SQL_CLIENT_IP_ADDRESS.');
  // Without the values (a dry run), the patterns and the token rule still hold.
  assert.deepEqual(shownLines('  (✓) Done: Key vault: kv-abc12def345gh\nUsing plan-abc12def345gh and id-directory-abc12def345gh'), ['Using <resource> and <resource>']);
});

test('a failure\'s tail names no subscription, account, home folder, all-letter storage name or short environment name', () => {
  const values = { ...NOT_TO_PRINT, AZURE_ENV_NAME: 'sbx', AZURE_SUBSCRIPTION_ID: '00000000-0000-4000-8000-0000000000f1' };
  const home = homedir();
  const failure = [
    'Subscription: Sub-not-to-print (00000000-0000-4000-8000-0000000000f1)',
    '  Location: West Europe',
    // The address is built at run time, so no literal address is in the source (the scrub gate refuses one).
    "ERROR: (AuthorizationFailed) The client '" + ['operator', 'example.org'].join('@') + "' with object id '00000000-0000-4000-8000-0000000000a2' does not have authorization.",
    'npm error A complete log of this run can be found in: ' + join(home, '.npm', '_logs', 'debug-0.log'),
    'npm error at ' + home.replace(/\\/g, '/') + '/.nuget/packages/x',
    'ERROR: the storage account stabcdefghijklm is not ready; func-abcdefghijklm failed',
    'ERROR: the storage account stmnopqrstuvwxy is not ready.',
    'Deployment Id: /subscriptions/00000000-0000-4000-8000-0000000000f1/providers/Microsoft.Resources/deployments/sbx-1732960000',
    'Standardization of the 13 settings, the sbx2 tag, a device and react@18.3.1 stay as written.',
  ].join('\n');
  const tail = shownLines(failure, values, { filter: false });
  const shown = tail.join('\n');
  assert.equal(tail.length, 9, 'nothing is left out of a failure');
  assert.equal(tail[0], 'Subscription: <subscription>');
  assert.equal(tail[1], '  Location: <location>');
  assert.match(tail[2], /The client '<account>' with object id '<id>'/);
  assert.equal(tail[3], 'npm error A complete log of this run can be found in: ' + join('~', '.npm', '_logs', 'debug-0.log'));
  assert.equal(tail[4], 'npm error at ~/.nuget/packages/x');
  assert.equal(tail[5], 'ERROR: the storage account <resource> is not ready; <resource> failed', 'the token another derived name gives away');
  assert.equal(tail[6], 'ERROR: the storage account <resource> is not ready.', 'a line that names a storage account');
  assert.match(tail[7], /deployments\/\$AZURE_ENV_NAME-1732960000$/, 'a short environment name as a whole word');
  assert.equal(tail[8], 'Standardization of the 13 settings, the sbx2 tag, a device and react@18.3.1 stay as written.');
  for (const leak of ['not-to-print', 'West Europe', 'operator@', 'abcdefghijklm', 'mnopqrstuvwxy', '/sbx-']) assert.ok(!shown.includes(leak), leak);
  assert.ok(!shown.toLowerCase().includes(home.toLowerCase()) && !shown.toLowerCase().includes(home.replace(/\\/g, '/').toLowerCase()), 'no home folder');
});

test('the printed commands name no azd environment: its folder prints as <env>, and a value as $NAME', () => {
  const extraBinding = join(AZURE_DIR, '.azure', 'env-not-to-print', 'extra-binding.json'); // only computed; no file is written
  const p = plan({ folder: join(AZURE_DIR, '.azure', 'demo-kit'), port: 5099, timeout: 240, binding: join(SEED_DIR, 'demo-binding.patch.json'), rows: join(SEED_DIR, 'demo-estate.json'), extraBinding, extraRows: null, platform: 'linux' });
  const checkCommand = p.check.actions.find(a => a.kind === 'command');
  for (const values of [null, { ...NOT_TO_PRINT }]) {
    const line = commandLine(checkCommand, values);
    assert.match(line, /demo\.mjs check --base http:\/\/127\.0\.0\.1:5099 --timeout 240 --extra-binding \.azure\/<env>\/extra-binding\.json$/, line);
    assert.ok(!line.includes('env-not-to-print'), values ? 'with values read' : 'in a dry run');
  }
  assert.equal(checkCommand.args.at(-1).path, '.azure/env-not-to-print/extra-binding.json', 'the command still runs with the real path');
  assert.equal(commandLine({ kind: 'command', command: 'azd', args: ['env', 'select', 'env-not-to-print'], cwd: AZURE_DIR }, NOT_TO_PRINT), '    $ azd env select $AZURE_ENV_NAME');
  assert.equal(shownPath(join(AZURE_DIR, '.azure', 'demo-kit', 'deploy.log'), 'x'), '.azure/demo-kit/deploy.log', 'the kit\'s own folder keeps its name');
  assert.equal(shownPath(join(AZURE_DIR, '.azure', 'env-not-to-print', '.env'), 'x'), '.azure/<env>/.env');
});

test('sandbox rebuild --yes --steps provision,seed with a fake runner prints no value of the install, and keeps the raw output in the step logs', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const envFile = join(dir, 'env');
  writeFileSync(envFile, envText(NOT_TO_PRINT));
  const folder = join(dir, 'work');
  const ran = [];
  const runner = {
    spawnSync: (command, args, options) => {
      ran.push({ command, args, env: options.env });
      const line = [command, ...args].join(' ');
      if (line.startsWith('azd provision')) return { status: 0, stdout: PROVISION_TAIL, stderr: '' };
      if (line.startsWith('dotnet build')) return { status: 0, stdout: '  Product.Azure.Server -> ' + join(SRC, 'adapters', 'azure', 'Product.Azure.Server', 'bin', 'Release', 'net10.0', 'Product.Azure.Server.dll') + '\n', stderr: '' };
      if (args.includes('seed')) return { status: 0, stdout: 'Store schema version 10.\n' + SEEDED_LINE + '\n', stderr: '' };
      return { status: 0, stdout: '', stderr: '' };
    },
    spawn: () => { throw new Error('no process may start'); },
  };
  try {
    const c = capture();
    assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--yes', '--steps', 'provision,seed', '--folder', folder, '--env-file', envFile, '--client-ip', '203.0.113.7']), c.out, runner), 0, c.text());
    const text = c.text();
    for (const v of [...Object.values(NOT_TO_PRINT).filter(v => v !== 'true'), '203.0.113.7', 'Sub-not-to-print', 'func-not-to-print', SRC, SRC_FORWARD, dir]) assert.ok(!text.includes(v), 'not printed: ' + v + '\n' + text);
    assert.match(text, /\$ azd env set SQL_CLIENT_IP_ADDRESS "<this machine>"/);
    assert.match(text, /Schema version 10/);
    assert.match(text, /Seeded the install's database: working-set version 1 \(abc\), 913 rows\./);
    assert.match(text, /azd: done; the full output is in <folder>\/provision\.log/);
    assert.match(text, /dotnet: done; the full output is in <folder>\/seed\.log/);
    // Each command ran with the values themselves.
    assert.deepEqual(ran.find(r => r.args.includes('SQL_CLIENT_IP_ADDRESS')).args, ['env', 'set', 'SQL_CLIENT_IP_ADDRESS', '203.0.113.7']);
    assert.match(ran.find(r => r.args.includes('seed')).env.ConnectionStrings__Product, /Server=tcp:sql-not-to-print\.database\.windows\.net,1433;Database=db-not-to-print;/);
    // The step logs keep the raw output, for the operator.
    const log = readFileSync(join(folder, 'provision.log'), 'utf8');
    for (const v of ['rg-not-to-print', 'Sub-not-to-print', 'func-not-to-print']) assert.ok(log.includes(v), 'kept in provision.log: ' + v);
    assert.ok(readFileSync(join(folder, 'seed.log'), 'utf8').includes(SEEDED_LINE));
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('sandbox rebuild --dry-run: the deploy step builds the web app before azd deploy, and the local server serves this tree\'s web app', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const envFile = join(dir, 'env');
  writeFileSync(envFile, 'PRODUCT_DEMO="true"\n');
  try {
    for (const [platform, build] of [['linux', '$ sh ./infra/hooks/build-web-app.sh'], ['darwin', '$ sh ./infra/hooks/build-web-app.sh'], ['win32', '$ pwsh -NoProfile -File ./infra/hooks/build-web-app.ps1']]) {
      const c = capture();
      assert.equal(await sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--env-file', envFile]), c.out, undefined, { platform }), 0);
      const text = c.text();
      const step = text.slice(text.indexOf('\n4. deploy: '), text.indexOf('\n5. seed: '));
      assert.ok(step.includes(build), platform + ': ' + step);
      assert.ok(step.indexOf(build) < step.indexOf('$ azd deploy --no-prompt'), platform + ': the build comes first');
      assert.match(step, /azd deploy does not run the project's prepackage hook/);
      assert.match(step, /deploy \(then azd applies the migrations again, the template's post-deploy hook\)/, platform + ': the deploy migrates after the code');
      assert.match(step, /and \/app\/ \(the web app of this build\)/);
      assert.match(text, /dotnet Product\.Azure\.Server\/bin\/Release\/net10\.0\/Product\.Azure\.Server\.dll --environment Development .* --Product:WebApp:RootPath=\.\.\/\.\.\/ui\/harness\/dist\/app {3}\(in the background/);
      assert.ok(!text.includes(SRC) && !text.includes(SRC_FORWARD), 'no absolute path');
    }
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('webEntry and sameWebBuild: the same entry script, another one, and an index.html with none', () => {
  const page = entry => '<!doctype html><html><head><script type="module" crossorigin src="/app/assets/' + entry + '"></script><link rel="stylesheet" href="/app/assets/index-BwWeyfLx.css"></head></html>';
  assert.equal(webEntry(page('index-Bz5vE5Rp.js')), '/app/assets/index-Bz5vE5Rp.js');
  assert.equal(webEntry('<html>Not found</html>'), null);
  assert.equal(webEntry(null), null);
  assert.ok(sameWebBuild(page('index-Bz5vE5Rp.js'), page('index-Bz5vE5Rp.js')));
  assert.ok(!sameWebBuild(page('index-R6rLuBH9.js'), page('index-Bz5vE5Rp.js')), 'another build');
  assert.ok(!sameWebBuild('<html></html>', '<html></html>'), 'two pages with no entry are not the same build');
  assert.ok(!sameWebBuild(page('index-Bz5vE5Rp.js'), ''));
});

test('sandbox rebuild --steps deploy: builds the web app, deploys, and fails when the install serves another build after its retries', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-sandbox-'));
  const page = entry => '<!doctype html><html><head><script type="module" crossorigin src="/app/assets/' + entry + '"></script></head></html>';
  const webIndex = join(dir, 'index.html'); // this tree's build, as a temporary file: the real dist is never read
  writeFileSync(webIndex, page('index-AAAA1111.js'));
  let served = page('index-BBBB2222.js');
  let asks = 0;
  const server = createServer((req, res) => {
    if (req.url === '/health/ready') return res.writeHead(200).end('{}');
    if (req.url === '/app/config.json') {
      res.writeHead(200, { 'Content-Type': 'application/json' });
      return res.end(JSON.stringify({ demo: true, demoPersonas: PERSONAS.map(p => ({ name: p.name, label: p.label })) }));
    }
    if (req.url === '/app/') {
      asks++;
      res.writeHead(200, { 'Content-Type': 'text/html' });
      return res.end(served);
    }
    res.writeHead(404).end('{}');
  });
  await new Promise(r => server.listen(0, '127.0.0.1', r));
  const base = 'http://127.0.0.1:' + server.address().port;
  const envFile = join(dir, 'env');
  writeFileSync(envFile, envText({ ...NOT_TO_PRINT, PRODUCT_PUBLIC_BASE_URL: base }));
  const readMask = () => { const m = process.umask(0o022); process.umask(m); return m; };
  // A stricter mask than 022 while the kit runs, so the test sees the kit set its own and put this one back.
  const before = process.platform === 'win32' ? null : process.umask(0o077);
  const ran = [];
  const runner = {
    spawnSync: (command, args) => {
      ran.push({ line: [command, ...args].join(' '), mask: process.platform === 'win32' ? null : readMask() });
      return { status: 0, stdout: command === 'sh' ? 'added 412 packages\nvite v7 building for production...\nThe web app is built in ' + SRC + '/ui/harness/dist/app.\n' : 'Deploying service api\n  (✓) Done: Deploying service api\n  - Endpoint: ' + base + '/\nSUCCESS: Your application was deployed to Azure in 23 seconds.', stderr: '' };
    },
    spawn: () => { throw new Error('no process may start'); },
  };
  const waits = [];
  const options = { platform: 'linux', webIndex, webWait: { every: 5, upTo: 15, wait: async ms => { waits.push(ms); } } };
  const argv = ['sandbox', 'rebuild', '--yes', '--steps', 'deploy', '--folder', join(dir, 'work'), '--env-file', envFile];
  try {
    const failed = capture();
    assert.equal(await sandbox(parseArgs(argv), failed.out, runner, options), 1, failed.text());
    assert.deepEqual(ran.map(r => r.line), ['sh ./infra/hooks/build-web-app.sh', 'azd deploy --no-prompt'], 'the build, then the deploy');
    assert.equal(asks, 4, 'asked at 0, 5, 10 and 15');
    assert.deepEqual(waits, [5, 5, 5]);
    assert.match(failed.text(), /\/app\/: another build \(index-BBBB2222\.js, this build index-AAAA1111\.js\); asking again/);
    assert.match(failed.text(), /demo: The install serves another build of the web app: \/app\/ names index-BBBB2222\.js, and this build index-AAAA1111\.js\./);
    assert.match(failed.text(), /The web app is built in src\/ui\/harness\/dist\/app\./);
    assert.match(failed.text(), /sh: done; the full output is in <folder>\/deploy\.log/);
    assert.ok(!failed.text().includes(base) && !failed.text().includes(SRC), 'no address and no checkout path');
    if (before !== null) {
      assert.deepEqual(ran.map(r => r.mask), [0o022, 0o022], 'the build and the deploy run with umask 022');
      assert.equal(readMask(), 0o077, 'the mask the kit found is put back');
      // One note before each command that carries the mask; only azd's names azd's own files.
      const notes = failed.text().split('\n').filter(l => l.includes('note: this command runs with umask 022 in place of the shell\'s 077'));
      assert.deepEqual(notes.map(l => l.trim()), [
        'note: this command runs with umask 022 in place of the shell\'s 077, so the files it writes can be read by group and others',
        'note: this command runs with umask 022 in place of the shell\'s 077, so the files it writes, azd\'s own among them, can be read by group and others',
      ]);
    }

    served = page('index-AAAA1111.js');
    ran.length = 0;
    asks = 0;
    const passed = capture();
    assert.equal(await sandbox(parseArgs(argv), passed.out, runner, options), 0, passed.text());
    assert.equal(asks, 1);
    assert.match(passed.text(), /ready 200; config\.json: demo true, \d+ of \d+ personas/);
    assert.match(passed.text(), /\/app\/: the web app of this build \(index-AAAA1111\.js\)/);
    assert.match(passed.text(), /azd: done; the full output is in <folder>\/deploy\.log/);
    assert.doesNotMatch(passed.text(), /SUCCESS|Endpoint/);

    // This tree's web app not built: the step says so and how to build it.
    rmSync(webIndex);
    const unbuilt = capture();
    assert.equal(await sandbox(parseArgs(argv), unbuilt.out, runner, options), 1);
    assert.match(unbuilt.text(), /This tree's web app is not built \(its dist\/app\/index\.html\)/);
  } finally {
    if (before !== null) process.umask(before);
    server.close();
    rmSync(dir, { recursive: true, force: true });
  }
});

test('webAppIsStale: a dist older than its source is stale, a newer one is not, and no dist is missing', () => {
  const harness = mkdtempSync(join(tmpdir(), 'kit-harness-'));
  try {
    mkdirSync(join(harness, 'src'), { recursive: true });
    writeFileSync(join(harness, 'src', 'main.tsx'), 'export {};\n');
    assert.equal(webAppIsStale(harness), 'missing');
    mkdirSync(join(harness, 'dist', 'app'), { recursive: true });
    const index = join(harness, 'dist', 'app', 'index.html');
    writeFileSync(index, '<html></html>');
    const t = Date.now() / 1000;
    utimesSync(join(harness, 'src', 'main.tsx'), t, t);
    utimesSync(index, t - 3600, t - 3600);
    assert.equal(webAppIsStale(harness), 'stale');
    utimesSync(index, t + 60, t + 60);
    assert.equal(webAppIsStale(harness), null);
    // The default is still this tree's own harness.
    assert.ok([null, 'stale', 'missing'].includes(webAppIsStale()));
  } finally {
    rmSync(harness, { recursive: true, force: true });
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
const DEMO_INSTALL = { schemaVersion: 1, auth: { mode: 'entra' }, demo: true, development: { personas: [] }, demoPersonas: [{ name: 'mike', label: 'Mike Donovan, platform admin' }] };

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

// ---- a store made days ago (wave 7: local up --made-days-ago, the director's --days-back) ----

test('--made-days-ago takes 1 to 3, refuses 0, 4 and a demo install, and refuses --demo-day, --fixed-dates, --keep-store and --no-director beside it', async () => {
  assert.equal(MADE_DAYS_AGO_MAX, 3);
  assert.equal(madeDaysAgo(parseArgs(['local', 'up'])), 0, 'not given: a store made today');
  for (const n of [1, 2, 3]) assert.equal(madeDaysAgo(parseArgs(['local', 'up', '--made-days-ago', String(n)])), n);
  for (const no of ['0', '4', '-1', '2.5', 'three', '30']) {
    assert.throws(() => madeDaysAgo(parseArgs(['local', 'up', '--made-days-ago=' + no])), /from 1 to 3: at 4 the director's five-day approval requests have under a day left/, no);
  }
  for (const [other, extra] of [['--demo-day', '2026-12-01'], ['--fixed-dates'], ['--keep-store'], ['--no-director']]) {
    const argv = ['local', 'up', '--made-days-ago', '3', other, ...(extra ? [extra] : [])];
    assert.throws(() => madeDaysAgo(parseArgs(argv)), new RegExp('--made-days-ago: .*takes no ' + other), other);
    // local() checks it before anything runs, natively and before it drives WSL.
    await assert.rejects(local(parseArgs([...argv, '--native', '--folder', join(tmpdir(), 'kit-never-made')]), capture().out), UsageError, other);
  }
  await assert.rejects(local(parseArgs(['local', 'up', '--made-days-ago', '4']), capture().out), /from 1 to 3/);
  await assert.rejects(local(parseArgs(['local', 'reset', '--made-days-ago', '3', '--native']), capture().out), /an option of "demo local up" only/);
  // A demo install's server keeps the real clock: the sandbox rebuild refuses it before any step, even a dry run.
  const started = [];
  const runner = { spawnSync: (...a) => { started.push(a); return { status: 0 }; }, spawn: (...a) => { started.push(a); throw new Error('no process may start'); } };
  await assert.rejects(sandbox(parseArgs(['sandbox', 'rebuild', '--dry-run', '--made-days-ago', '3']), capture().out, runner), /local run only/);
  assert.deepEqual(started, []);
});

test('a store made 3 days ago: the estate moves to the day 3 days before today, the seed is validated on it, and the server clock goes back on the first start only', () => {
  const now = new Date(2026, 11, 2, 12, 0); // noon on 2 Dec 2026, on the machine's own calendar
  const move = madeMove(3, now);
  assert.deepEqual(move, { day: '2026-11-29', days: 1, fixed: false, madeDaysAgo: 3 });
  assert.equal(estateMoveText(move), 'Estate dates: moved so that the estate reads as on 2026-11-29, 3 days before today (--made-days-ago).');
  assert.equal(madeMove(1, new Date(2027, 0, 1, 9, 0)).day, '2026-12-31', 'across a year end');
  // The moved estate's anchor reads the made day, so on today the store reads 3 days old.
  const moved = moveDates({ rows: estateRows() }, move.days).rows;
  const artifact = moved.find(r => r.entity === 'artifact-version' && r.columns.artifactName === 'invoice-matching' && r.columns.version === '1.12.1');
  const anchor = moved.find(r => r.entity === 'deployment-record' && r.columns.artifactVersion === artifact.id);
  assert.equal(estateDayFromAnchor(anchor.columns.finishedOn), '2026-11-29');
  assert.equal(daysBetween(estateDayFromAnchor(anchor.columns.finishedOn), localDayOf(now)), 3);

  const seed = seedArgs({ db: '/tmp/demo.db', binding: '/tmp/b.json', rows: '/tmp/r.json', validatedOn: move.day });
  assert.equal(seed[seed.indexOf('--validated-on') + 1], '2026-11-29', 'the seed validates the configuration on the made day');
  assert.ok(seed.includes('seed') && seed.includes('--Product:Store:Sqlite:ConnectionString=Data Source=/tmp/demo.db'));
  assert.ok(!seedArgs({ db: '/tmp/demo.db', binding: '/tmp/b.json', rows: '/tmp/r.json' }).includes('--validated-on'), 'a store made today keeps the seed\'s own day');

  assert.ok(serverArgs({ port: 5084, db: '/tmp/demo.db', webApp: '/tmp/app', daysBack: 3 }).includes('--Product:DevClock:DaysBack=3'));
  for (const daysBack of [0, undefined]) {
    assert.ok(!serverArgs({ port: 5084, db: '/tmp/demo.db', webApp: '/tmp/app', daysBack }).some(a => a.includes('DevClock')), 'the real clock: no DevClock argument');
  }
});

test('the director\'s --days-back: its now and its local day header go back that many days, in dev mode only', async () => {
  const at = new Date(2026, 11, 2, 12, 0).getTime();
  assert.equal(localDayOf(shiftedNow(3, at)), moveDate(localDayOf(new Date(at)), -3));
  assert.equal(shiftedNow(0, at).getTime(), at);
  assert.equal(at - shiftedNow(3, at).getTime(), 3 * 86400000, 'whole days of 24 hours, as the server\'s development clock');

  const director = join(SEED_DIR, 'demo-director.mjs');
  const runDirector = (argv, base = 'http://127.0.0.1:1') => new Promise(resolvePromise => {
    const child = spawn(process.execPath, [director, '--base', base, '--timeout', '5', ...argv], { stdio: ['ignore', 'pipe', 'pipe'] });
    let err = '';
    child.stderr.on('data', c => { err += c; });
    child.stdout.on('data', () => {});
    child.on('close', code => resolvePromise({ code, err }));
  });
  for (const bad of ['31', '-1', 'x']) {
    const r = await runDirector(['--days-back', bad]);
    assert.equal(r.code, 2, bad);
    assert.match(r.err, /--days-back takes a whole number of days from 0 to 30/);
  }
  const demo = await runDirector(['--mode', 'demo', '--days-back', '1'], 'https://demo.example.org');
  assert.equal(demo.code, 2);
  assert.match(demo.err, /--days-back works only in dev mode/);

  // Against a fake server that knows no persona: the director's first call carries the local day 3 days back.
  const days = [];
  const server = createServer((req, res) => {
    days.push(req.headers['x-product-local-day']);
    res.writeHead(401, { 'Content-Type': 'application/json' });
    res.end('{}');
  });
  await new Promise(r => server.listen(0, '127.0.0.1', r));
  try {
    const before = localDayOf(shiftedNow(3));
    const r = await runDirector(['--days-back', '3'], 'http://127.0.0.1:' + server.address().port);
    const after = localDayOf(shiftedNow(3));
    assert.notEqual(r.code, 0, 'a server that knows no persona stops the director');
    assert.ok(days.length > 0, 'the director called the server');
    assert.ok([before, after].includes(days[0]), 'X-Product-Local-Day is ' + days[0] + ', the day 3 days back is ' + before);
    assert.equal(daysBetween(days[0], localDayOf()), 3);
  } finally {
    server.close();
  }
});

test('the age check passes only when the estate\'s anchor and the director\'s own draft both read N days old', async () => {
  const now = new Date(2026, 11, 2, 12, 0);
  const made = '2026-11-29';
  const stamp = day => new Date(Number(day.slice(0, 4)), Number(day.slice(5, 7)) - 1, Number(day.slice(8, 10)), 10, 30).toISOString();
  const draft = day => ({ title: DIRECTOR_DRAFT.title, status: { meaning: 'draft' }, performedBy: { stampedOn: stamp(day) } });
  const fake = ({ anchorDay = made, items = [draft(made)], failDraft = false } = {}) => ({
    calls: [],
    async all(persona, tool, input) {
      this.calls.push({ persona, tool, input });
      if (tool === 'get_deployments') return anchorReply(anchorDay).data.items;
      if (failDraft) throw new Error('list_intake_requests: refused (403)');
      return items;
    },
  });
  const ok = fake();
  const good = await madeAgeCheck(ok, 3, now);
  assert.deepEqual({ ok: good.ok, estateDays: good.estateDays, directorDays: good.directorDays }, { ok: true, estateDays: 3, directorDays: 3 });
  assert.match(good.lines[0], /the estate reads 3 days old, the director's draft "Depot first-aid kit checks" 3 days old; both should read 3 days/);
  assert.deepEqual(ok.calls.map(c => [c.persona, c.tool]), [[ANCHOR_PERSONA, 'get_deployments'], ['laura', 'list_intake_requests']]);
  assert.deepEqual(ok.calls[1].input, { view: 'mine' });

  for (const [what, client, estateDays, directorDays] of [
    ['an estate made today', fake({ anchorDay: '2026-12-02' }), 0, 3],
    ['director rows made today', fake({ items: [draft('2026-12-02')] }), 3, 0],
    ['director rows one day off', fake({ items: [draft('2026-11-30')] }), 3, 2],
    ['no draft', fake({ items: [] }), 3, null],
    ['a draft with no stamp', fake({ items: [{ title: DIRECTOR_DRAFT.title, performedBy: {} }] }), 3, null],
    ['a draft that cannot be read', fake({ failDraft: true }), 3, null],
  ]) {
    const r = await madeAgeCheck(client, 3, now);
    assert.equal(r.ok, false, what);
    assert.equal(r.estateDays, estateDays, what);
    assert.equal(r.directorDays, directorDays, what);
  }
  assert.deepEqual(directorDraftAgeOf([draft(made)], '2026-12-02').days, 3);
  assert.equal(directorDraftAgeOf([], '2026-12-02').days, null);
});

// A fake server, director, copy and age check for makeAged and reset: each start writes state.json as the real one does.
function fakeDeps(folder, { directorCode = 0, age = { ok: true, lines: ['Age: ok'] }, startFails = false } = {}) {
  const log = [];
  let nextPid = 4100;
  return {
    log,
    startServer: async ({ port, base, db, readyWithin, daysBack = 0, keep = {} }) => {
      log.push('start daysBack=' + daysBack);
      if (startFails) return null;
      const pid = nextPid++;
      writeState(folder, { port, pid, base, db, readyWithin, startedOn: '2026-12-02T12:00:00Z', daysBack, ...madeFields(keep) });
      return pid;
    },
    stopServer: async pid => { log.push('stop ' + pid); },
    runDirector: async directorArgs => { log.push('director ' + directorArgs.join(' ')); return directorCode; },
    copyStore: (from, to) => { log.push('copy ' + (to === snapshotOf(from) ? 'snapshot' : to)); },
    ageCheck: async (base, n) => { log.push('age ' + n); return age; },
    exit: code => { log.push('exit ' + code); },
  };
}

test('makeAged: server 3 days back, director --days-back 3, age check, copy, then the real clock; state.json keeps the made fields', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-made-'));
  const read = () => JSON.parse(readFileSync(join(dir, 'state.json'), 'utf8'));
  const handlers = ['SIGINT', 'SIGTERM', 'SIGHUP'].map(s => process.listenerCount(s));
  const options = { port: 5084, folder: dir, db: join(dir, 'data', 'demo.db'), base: 'http://127.0.0.1:5084', readyWithin: 60, made: 3, madeOn: '2026-11-29', directorArgs: ['--base', 'http://127.0.0.1:5084', '--timeout', '180'] };
  try {
    const good = fakeDeps(dir);
    const c = capture();
    assert.equal(await makeAged({ ...options, out: c.out }, good), 0, c.text());
    assert.deepEqual(good.log, ['start daysBack=3', 'director --base http://127.0.0.1:5084 --timeout 180 --days-back 3', 'age 3', 'stop 4100', 'copy snapshot', 'start daysBack=0']);
    assert.deepEqual({ ...read(), startedOn: null }, { port: 5084, pid: 4101, base: options.base, db: options.db, readyWithin: 60, startedOn: null, daysBack: 0, madeDaysAgo: 3, madeOn: '2026-11-29', makeComplete: true });

    // A director failure stops the shifted server, saves no copy and leaves the make incomplete.
    for (const [what, deps, last] of [
      ['a director failure', fakeDeps(dir, { directorCode: 1 }), 'director --base http://127.0.0.1:5084 --timeout 180 --days-back 3'],
      ['a failed age check', fakeDeps(dir, { age: { ok: false, lines: ['Age: the estate reads 0 days old'] } }), 'age 3'],
    ]) {
      rmSync(join(dir, 'state.json'), { force: true });
      const out = capture();
      assert.equal(await makeAged({ ...options, out: out.out }, deps), 1, what);
      assert.deepEqual(deps.log.slice(-2), [last, 'stop 4100'], what + ': the shifted server is stopped');
      assert.ok(!deps.log.includes('copy snapshot'), what + ': no copy');
      assert.equal(deps.log.filter(l => l.startsWith('start')).length, 1, what + ': no restart on the real clock');
      const state = read();
      assert.deepEqual([state.madeDaysAgo, state.madeOn, state.makeComplete, state.daysBack], [3, '2026-11-29', false, 3], what);
      assert.match(out.text(), /The make did not finish: run "demo local up --made-days-ago 3 --folder /, what);
    }

    // An error inside the make stops the shifted server too.
    const thrown = fakeDeps(dir);
    thrown.ageCheck = async () => { throw new Error('connection reset'); };
    await assert.rejects(makeAged({ ...options, out: capture().out }, thrown), /connection reset/);
    assert.equal(thrown.log.at(-1), 'stop 4100');
    assert.equal(read().makeComplete, false);

    // A start that fails stops nothing (startServer already stopped it) and saves nothing.
    const noStart = fakeDeps(dir, { startFails: true });
    assert.equal(await makeAged({ ...options, out: capture().out }, noStart), 1);
    assert.deepEqual(noStart.log, ['start daysBack=3']);

    // A signal while the server on the shifted clock is still getting ready stops it: startServer names its PID as
    // soon as it is spawned.
    const waiting = fakeDeps(dir);
    let ready;
    waiting.startServer = async ({ daysBack = 0, onSpawn }) => {
      waiting.log.push('start daysBack=' + daysBack);
      onSpawn?.(4200);
      return new Promise(resolve => { ready = resolve; });
    };
    const signalled = capture();
    const before = process.listeners('SIGINT');
    const making = makeAged({ ...options, out: signalled.out }, waiting);
    await new Promise(resolve => setImmediate(resolve));
    // The kit's own handler, called as the signal would call it (emitting SIGINT would reach the test runner's too).
    const onSigint = process.listeners('SIGINT').find(l => !before.includes(l));
    assert.ok(onSigint, 'makeAged listens for SIGINT while the server starts');
    onSigint('SIGINT');
    await new Promise(resolve => setImmediate(resolve));
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(waiting.log, ['start daysBack=3', 'stop 4200', 'exit 130'], signalled.text());
    assert.match(signalled.text(), /stopped the server on the clock 3 days back \(PID 4200\)/);
    assert.equal(read().makeComplete, false);
    ready(null);
    assert.equal(await making, 1);
    assert.deepEqual(waiting.log, ['start daysBack=3', 'stop 4200', 'exit 130'], 'nothing is stopped twice');
    assert.deepEqual(['SIGINT', 'SIGTERM', 'SIGHUP'].map(s => process.listenerCount(s)), handlers, 'no signal handler is left behind');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('reset keeps a store made days ago as made and refuses an incomplete make; refresh refuses both on the same port', async () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-made-reset-'));
  try {
    const db = join(dir, 'data', 'demo.db');
    mkdirSync(join(dir, 'data'), { recursive: true });
    writeFileSync(db, 'store');
    writeFileSync(snapshotOf(db), 'after the director');
    const base = 'http://127.0.0.1:5084';
    const aged = { port: 5084, pid: 0, base, db, readyWithin: 60, startedOn: '2026-12-02T12:00:00Z', daysBack: 0, madeDaysAgo: 3, madeOn: '2026-11-29', makeComplete: true };
    const reset = deps => local(parseArgs(['local', 'reset', '--native', '--folder', dir]), capture().out, { deps });

    writeState(dir, aged);
    const deps = fakeDeps(dir);
    assert.equal(await reset(deps), 0);
    assert.deepEqual(deps.log, ['start daysBack=0']);
    const after = JSON.parse(readFileSync(join(dir, 'state.json'), 'utf8'));
    assert.deepEqual([after.madeDaysAgo, after.madeOn, after.makeComplete, after.daysBack], [3, '2026-11-29', true, 0], 'the made fields survive the reset');
    assert.equal(readFileSync(db, 'utf8'), 'after the director');

    writeState(dir, { ...aged, makeComplete: false });
    const refused = fakeDeps(dir);
    assert.equal(await reset(refused), 1);
    assert.deepEqual(refused.log, [], 'nothing is started or stopped');
    assert.match(madeStoreRefusal({ ...aged, makeComplete: false }, 'reset', dir), /the make did not finish .* Run "demo local up --made-days-ago 3 --folder .*" again\./);
    assert.equal(madeStoreRefusal(aged, 'reset', dir), null, 'reset puts back a finished make');
    assert.equal(madeStoreRefusal({ ...aged, madeDaysAgo: undefined }, 'refresh', dir), null, 'a store made today');

    const args = argv => parseArgs(['refresh', '--base', base, '--native', '--folder', dir, ...argv]);
    await assert.rejects(refresh(args([]), capture().out, { localState: () => aged }), /made 3 days old on purpose .* no longer read 3 days old/);
    await assert.rejects(refresh(args([]), capture().out, { localState: () => ({ ...aged, makeComplete: false }) }), /the make did not finish/);
    assert.ok(stateServes(aged, new URL('http://localhost:5084/')), 'the same port on loopback');
    assert.ok(!stateServes(aged, new URL('http://127.0.0.1:5080/')), 'another port: another folder\'s server');
    assert.ok(!stateServes(null, new URL(base)));
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('the kit holds no package manifest: the non-browser commands need no packages', () => {
  const kit = join(SRC, 'demo', 'kit');
  assert.ok(!readdirSync(kit).some(f => f === 'package.json' || f === 'node_modules'));
});

// ---- the demo history (wave 8, W8-03): seed/demo-history.json ----

const spawnSyncNode = args => spawnSync(process.execPath, args, { encoding: 'utf8' });
const historyFile = () => JSON.parse(readFileSync(join(SEED_DIR, 'demo-history.json'), 'utf8'));
const HISTORY_FLOOR = 36;
// The newest window's band (wave 8 review R1-01): the answers and done reviews that carry the flows on into the newest
// window fall 26 to 10 days before the estate day (NEWEST_FROM_DAYS, NEWEST_TO_DAYS of seed/demo-history.gen.mjs).
const NEWEST_BAND = { from: 26, to: 10 };

test('the history: 174 daily snapshots from the day after the install to the day before the estate day, every event at least 36 days old or in the newest window band, and after the install', () => {
  const { rows } = historyFile();
  const snapshots = rows.filter(r => r.entity === 'state-snapshot');
  assert.equal(snapshots.length, 174);
  assert.equal(snapshots[0].columns.snapshotDay, moveDate(ESTATE_DAY, -INSTALL_DAYS_BEFORE + 1));
  assert.equal(snapshots.at(-1).columns.snapshotDay, moveDate(ESTATE_DAY, -1));
  assert.equal(new Set(snapshots.map(s => s.columns.snapshotDay)).size, 174, 'one a day');
  for (const { key, columns: c } of snapshots) {
    assert.equal(key, 'state-snapshot:' + c.snapshotDay);
    assert.equal(c.key, key);
    assert.deepEqual([c.trigger, c.configurationVersion, c.figuresVersion], ['seed', 1, 1], c.snapshotDay);
    assert.ok(c.ownerCoverage.covered <= c.ownerCoverage.all && c.documentsCurrent.current <= c.documentsCurrent.all && c.shareRegistered.registered <= c.shareRegistered.seen, c.snapshotDay);
    assert.equal(c.byPortfolio.reduce((a, p) => a + p.count, 0), c.ownerCoverage.all, c.snapshotDay + ': byPortfolio covers every application');
    assert.equal(c.byPortfolio.reduce((a, p) => a + p.ownerGaps, 0), c.ownerCoverage.all - c.ownerCoverage.covered, c.snapshotDay + ': its owner gaps are the estate\'s');
    assert.ok(c.reviewsOverdue <= c.reviewsOpen && c.approvalsOverdue <= c.approvalsOpen, c.snapshotDay);
  }
  const moments = { decision: c => [c.createdOn, c.decidedOn, c.engineCheckedOn], 'approval-record': c => [c.requestedOn, c.respondedOn], 'deployment-record': c => [c.startedOn, c.finishedOn], review: c => [c.createdOn, c.doneOn] };
  const installDay = moveDate(ESTATE_DAY, -INSTALL_DAYS_BEFORE);
  for (const { entity, id, columns: c } of rows.filter(r => moments[r.entity])) {
    for (const m of moments[entity](c).filter(Boolean)) {
      const age = daysBetween(m.slice(0, 10), ESTATE_DAY);
      // Changed in the wave 8 review (R1-01): an answer or a done review may fall in the newest window's band, so the
      // newest window continues each flow chart's line; everything else stays at least 36 days old.
      const banded = age >= NEWEST_BAND.to && age <= NEWEST_BAND.from && (entity === 'decision' || entity === 'approval-record' || (entity === 'review' && m === c.doneOn));
      assert.ok(age >= HISTORY_FLOOR || banded, entity + ' ' + id + ': ' + m + ' is ' + age + ' days before the estate day');
      assert.ok(m.slice(0, 10) > installDay, entity + ' ' + id + ': ' + m + ' is after the install');
    }
    assert.equal(c.configurationSetVersion, 1, entity + ' ' + id + ' is stamped: every history row falls after the install');
  }
});

test('the history adds nothing open to the live picture: every review is done, every request answered or expired and asked again, every decision decided or withdrawn, no AI answer', () => {
  const { rows } = historyFile();
  const of = e => rows.filter(r => r.entity === e).map(r => ({ id: r.id, ...r.columns }));
  for (const r of of('review')) assert.equal(r.statusMeaning, 'done', r.id);
  const records = of('approval-record');
  for (const r of records) {
    assert.ok(['approved', 'rejected', 'expired'].includes(r.outcomeMeaning), r.id + ' ' + r.outcomeMeaning);
    if (r.outcomeMeaning === 'expired') {
      assert.ok(records.some(n => n.decision === r.decision && n.requestedOn > r.requestedOn && n.outcomeMeaning === 'approved'), r.id + ' was asked again and answered');
    } else {
      assert.deepEqual([r.approverActorMeaning, r.approverPrincipalKind], ['person', 'user'], r.id + ' is a person\'s answer');
    }
  }
  for (const d of of('decision')) assert.ok(['accepted', 'rejected', 'withdrawn'].includes(d.statusMeaning), d.id);
  for (const d of of('deployment-record')) assert.equal(d.isAiOnlyCodeApproval, false, d.id);
  // Record numbers below the estate's DEC-0101, so the engine's next number after the highest stays DEC-0204.
  const numbers = of('decision').map(d => d.recordNumber).sort();
  assert.equal(new Set(numbers).size, numbers.length);
  assert.ok(numbers.at(-1) < 'DEC-0101', numbers.at(-1));
  const estateIds = new Set(estateRows().map(r => r.id));
  assert.ok(rows.every(r => !estateIds.has(r.id)), 'no history row reuses an estate ID');
  // Its people answer as business owners of the applications, none of them a demo persona.
  const personaIds = new Set(PERSONAS.map(p => p.objectId));
  assert.ok(records.every(r => !personaIds.has(r.approver ?? '') && !personaIds.has(r.askedPrincipal)), 'no persona answers a history request');
});

test('the history tells the story: owner coverage, documents current and share registered climb, overdue reviews and approvals fall, AI drafts rise', () => {
  const { rows } = historyFile();
  const anchor = JSON.parse(readFileSync(join(SEED_DIR, 'demo-history.anchor.json'), 'utf8')).live;
  const at = i => rows.find(r => r.entity === 'state-snapshot' && r.columns.snapshotDay === moveDate(ESTATE_DAY, -30 * (5 - i))).columns;
  const series = f => [0, 1, 2, 3, 4].map(i => f(at(i)));
  const up = list => list.every((v, i) => i === 0 || v >= list[i - 1]);
  const down = list => list.every((v, i) => i === 0 || v <= list[i - 1]);
  const owner = series(c => c.ownerCoverage.covered / c.ownerCoverage.all);
  assert.ok(up([...owner, anchor.ownerCoverage.covered / anchor.ownerCoverage.all]), 'owner coverage climbs: ' + owner);
  assert.ok(up([...series(c => c.documentsCurrent.current), anchor.documentsCurrent.current]), 'documents current climbs');
  assert.ok(up([...series(c => c.shareRegistered.registered), anchor.shareRegistered.registered]), 'share registered climbs');
  assert.ok(down([...series(c => c.reviewsOverdue), anchor.reviewsOverdue]), 'overdue reviews fall');
  assert.ok(down([...series(c => c.approvalsOverdue), anchor.approvalsOverdue]), 'overdue approvals fall');
  // The seam: the last earlier window sits within 6 points of the live value.
  const pct = (a, b) => (100 * a) / b;
  assert.ok(pct(anchor.ownerCoverage.covered, anchor.ownerCoverage.all) - 100 * owner[4] <= 6, 'owner coverage meets the live window');
  const drafts = [0, 1, 2, 3, 4].map(i => rows.filter(r => r.entity === 'decision' && r.columns.isAiCreated && daysBetween(r.columns.createdOn.slice(0, 10), ESTATE_DAY) >= 30 * (5 - i) && daysBetween(r.columns.createdOn.slice(0, 10), ESTATE_DAY) < 30 * (6 - i)).length);
  assert.ok(drafts.every(n => n >= 1), 'AI drafts in every earlier window: ' + drafts);
});

test('local up and the sandbox\'s files step seed the history after the estate, moved by the same days, its snapshot keys naming the moved day; --no-history leaves it out', () => {
  const dir = mkdtempSync(join(tmpdir(), 'kit-history-'));
  try {
    const files = { rows: join(SEED_DIR, 'demo-estate.json'), binding: join(SEED_DIR, 'demo-binding.patch.json'), history: join(SEED_DIR, 'demo-history.json') };
    assert.equal(historyOf(parseArgs(['local', 'up']), SEED_DIR), files.history);
    assert.equal(historyOf(parseArgs(['local', 'up', '--no-history']), SEED_DIR), null);
    const estate = estateRows();
    const history = historyFile().rows;
    // With no move the history still needs a file of its own: the estate and the history in one rows file.
    const same = writeMovedSeed(dir, { day: ESTATE_DAY, days: 0, fixed: false }, files);
    assert.deepEqual(JSON.parse(readFileSync(same.rows, 'utf8')).rows.map(r => r.id), [...estate, ...history].map(r => r.id));
    const out = writeMovedSeed(dir, { day: '2026-12-05', days: 7, fixed: false }, files);
    const world = JSON.parse(readFileSync(out.rows, 'utf8'));
    assert.equal(world.installedOn, '2026-06-13T09:00:00Z');
    assert.equal(world.rows.length, estate.length + history.length);
    const snapshots = world.rows.filter(r => r.entity === 'state-snapshot');
    assert.equal(snapshots.at(-1).columns.snapshotDay, '2026-12-04', 'the last snapshot is the day before the demo day');
    assert.ok(snapshots.every(s => s.key === 'state-snapshot:' + s.columns.snapshotDay && s.columns.key === s.key), 'every key names its moved day');
    const write = { binding: join(dir, 'b.json'), rows: join(dir, 'r.json') };
    buildFiles({ ...files, extraBinding: null, extraRows: null, days: 7 }, write);
    assert.deepEqual(JSON.parse(readFileSync(write.rows, 'utf8')).rows, world.rows, 'the sandbox seeds what local up seeds');
    assert.equal(buildFiles({ ...files, history: null, extraBinding: null, extraRows: null, days: 7 }, null).rows, estate.length, '--no-history');
    assert.deepEqual(seedWorld({ rows: files.rows }, 0).rows.map(r => r.id), estate.map(r => r.id));
    assert.deepEqual(rekeySnapshots([{ entity: 'review', id: 'x', columns: {} }]), [{ entity: 'review', id: 'x', columns: {} }]);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('the history generator writes the same file on every run', () => {
  const file = join(SEED_DIR, 'demo-history.json');
  // Line endings are compared as LF: a Windows checkout turns the committed LF into CRLF (public CI, wave 8).
  const lf = (text) => text.split('\r\n').join('\n');
  const before = lf(readFileSync(file, 'utf8'));
  const run = spawnSyncNode([join(SEED_DIR, 'demo-history.gen.mjs')]);
  assert.equal(run.status, 0, run.stderr);
  assert.equal(lf(readFileSync(file, 'utf8')), before);
});

// Wave 8 review R1-01: the newest window continues each flow chart's line. With the estate's own rows (the anchor's
// estateWindows), answered approvals and decisions by a person go on at the trend's pace instead of falling to 3, and
// reviews done go on as well; the history's newest rows are answers by business owners who are no persona, on
// applications outside every scenario's story (never Supplier Onboarding, which S-05 and S-22 read), and nothing in them
// is open.
test('the history continues the flows into the newest window: answered approvals and reviews done at the trend\'s pace, on no scenario\'s applications', () => {
  const { rows } = historyFile();
  const E = JSON.parse(readFileSync(join(SEED_DIR, 'demo-history.anchor.json'), 'utf8')).estateWindows;
  const windowAt = m => { const age = daysBetween(m.slice(0, 10), ESTATE_DAY); return age < 0 || age >= 180 ? -1 : 5 - Math.floor(age / 30); };
  const per = (entity, moment, keep) => {
    const n = Array(6).fill(0);
    for (const { columns: c } of rows.filter(r => r.entity === entity && keep(r.columns))) { const w = windowAt(moment(c)); if (w >= 0) n[w]++; }
    return n;
  };
  const answered = per('approval-record', c => c.respondedOn, c => ['approved', 'rejected'].includes(c.outcomeMeaning)).map((v, i) => v + (E.approvalsAnswered[i] ?? 0));
  const done = per('review', c => c.doneOn, c => c.statusMeaning === 'done').map((v, i) => v + (E.reviewsDone[i] ?? 0));
  assert.ok(answered[5] >= answered[4], 'answered approvals continue at the newest window: ' + answered);
  assert.ok(answered.every((v, i) => i === 0 || v >= answered[i - 1]), 'answered approvals rise window by window: ' + answered);
  assert.ok(done[5] >= 4, 'reviews done continue at the newest window: ' + done);
  const supplier = estateRows().find(r => r.entity === 'business-application' && r.columns.name === 'Supplier Onboarding').id;
  const newest = rows.filter(r => r.entity === 'decision' && windowAt(r.columns.createdOn) === 5);
  assert.ok(newest.length >= 15, newest.length + ' decisions in the newest window');
  for (const { id, columns: d } of newest) {
    assert.notEqual(d.subjectApplication, supplier, id + ' is not on Supplier Onboarding');
    assert.ok(!d.isAiCreated, id + ' is no AI draft: the newest AI drafts stay the estate\'s own');
    const age = daysBetween(d.createdOn.slice(0, 10), ESTATE_DAY);
    assert.ok(age >= NEWEST_BAND.to && age <= NEWEST_BAND.from, id + ' falls ' + age + ' days before the estate day');
  }
});

// ---- the health board on the demo estate (wave 8, W8-05-15 and W8-05-16) ----

// The board's signals the kit can count from the estate's rows, moved to each demo day, by the rules HealthTools.cs counts
// them with: owner coverage and deputies (OwnerGapsOf over the Balanced owner roles and owner-assigned gate
// requirements), overdue reviews (due before the reader's day), approvals expiring (pending, Expires On within the
// engine's 48 hours or past), open flags (production deployments of the newest 30 days with a flag, not corrected, and no
// accepted decision about them) and owners leaving (a holder Entra reports disabled or deleted). Documents current is the
// engine's documentation evaluation (EvaluateDocumentationCompleteness), which the kit does not repeat: its status per row
// is pinned here as HealthDemoTests prints it. Every row is counted as the platform admin reads it, on the estate alone
// (no history: W8-05-16 proves the history adds nothing to the board), as HealthDemoTests reads it.
const HEALTH_GRID = {
  'Customer services': { 'owner-coverage': 88.9, deputies: 0, 'reviews-overdue': 2, 'approvals-expiring': 0, 'flags-open': 0, 'owners-leaving': 0, documents: 'yellow' },
  'Field operations': { 'owner-coverage': 86.7, deputies: 1, 'reviews-overdue': 1, 'approvals-expiring': 0, 'flags-open': 2, 'owners-leaving': 0, documents: 'yellow' },
  Finance: { 'owner-coverage': 90, deputies: 0, 'reviews-overdue': 0, 'approvals-expiring': 0, 'flags-open': 2, 'owners-leaving': 0, documents: 'yellow' },
  'Accounts payable': { 'owner-coverage': 80, deputies: 0, 'reviews-overdue': 0, 'approvals-expiring': 0, 'flags-open': 2, 'owners-leaving': 0, documents: 'red' },
  'People and workplace': { 'owner-coverage': 77.8, deputies: 2, 'reviews-overdue': 1, 'approvals-expiring': 0, 'flags-open': 0, 'owners-leaving': 1, documents: 'yellow' },
  'Shared platforms': { 'owner-coverage': 100, deputies: 0, 'reviews-overdue': 0, 'approvals-expiring': 0, 'flags-open': 0, 'owners-leaving': 0, documents: 'green' },
  'Field Apps Support': { 'owner-coverage': 50, deputies: 1, 'reviews-overdue': 0, 'approvals-expiring': 0, 'flags-open': 1, 'owners-leaving': 0, documents: 'yellow' },
  'Finance Apps Support': { 'owner-coverage': 100, deputies: 0, 'reviews-overdue': 0, 'approvals-expiring': 0, 'flags-open': 0, 'owners-leaving': 0, documents: 'green' },
  'Platform Team': { 'owner-coverage': 100, deputies: 0, 'reviews-overdue': 0, 'approvals-expiring': 0, 'flags-open': 0, 'owners-leaving': 0, documents: 'yellow' },
  'Service Desk': { 'owner-coverage': 100, deputies: 0, 'reviews-overdue': 1, 'approvals-expiring': 0, 'flags-open': 0, 'owners-leaving': 0, documents: 'yellow' },
};
const HEALTH_TEAMS = ['Field Apps Support', 'Finance Apps Support', 'Platform Team', 'Service Desk'];

function healthBoardOn(day) {
  const { rows } = estateOn(day);
  const of = e => rows.filter(r => r.entity === e);
  const apps = of('business-application').filter(a => a.columns.statusMeaning === 'registered');
  const portfolios = of('portfolio').filter(p => p.columns.isActive !== false);
  const principal = new Map(of('principal-reference').map(p => [p.columns.entraObjectId.toLowerCase(), p.columns]));
  const current = a => (a.columns.subjectKind ?? 'business-application') === 'business-application' && a.columns.startOn <= day && (!a.columns.endOn || a.columns.endOn >= day);
  const owners = new Map();
  for (const a of of('owner-assignment').filter(current)) owners.set(a.columns.businessApplication, [...(owners.get(a.columns.businessApplication) ?? []), a.columns]);
  const ownerRoles = presetRows('owner-role');
  const gates = presetRows('gate-requirement').filter(g => g.requirementKind === 'owner-assigned');
  const stateOf = (list, role) => { const h = list.find(o => o.ownerRole === role && !o.isDeputy); return h ? principal.get(h.principal.toLowerCase())?.directoryState ?? null : null; };
  // OwnerGapsOf: the listed gaps (a required holder missing, or a holder with no deputy where the role requires one),
  // then a disabled or deleted holder of a role with no listed gap.
  const gaps = [];
  for (const app of apps) {
    const list = owners.get(app.id) ?? [];
    const required = new Set(gates.filter(g => (!g.tierKey || g.tierKey === app.columns.tier) && (!g.applicationKindKey || g.applicationKindKey === app.columns.applicationKind)).map(g => g.requiredOwnerRoleKey));
    const listed = [];
    for (const role of [...ownerRoles].sort((a, b) => a.key.localeCompare(b.key))) {
      const held = list.some(o => o.ownerRole === role.key && !o.isDeputy);
      const deputy = list.some(o => o.ownerRole === role.key && o.isDeputy);
      if (!held && required.has(role.key)) listed.push({ role: role.key, missing: 'holder' });
      else if (held && !deputy && role.requiresDeputy === true) listed.push({ role: role.key, missing: 'deputy' });
    }
    for (const g of listed) gaps.push({ app: app.id, ...g, state: stateOf(list, g.role) });
    for (const role of [...new Set(list.filter(o => !o.isDeputy).map(o => o.ownerRole))]) {
      const state = stateOf(list, role);
      if ((state === 'disabled' || state === 'deleted') && !listed.some(l => l.role === role)) gaps.push({ app: app.id, role, missing: 'holder', state });
    }
  }
  const production = new Set(presetRows('target-stage').filter(t => t.isProduction).map(t => t.key));
  const targets = new Set(of('deployment-target').filter(t => production.has(t.columns.targetStage)).map(t => t.id));
  const corrected = new Set(of('deployment-record').map(d => d.columns.correctsRecord).filter(Boolean));
  const accepted = new Set(of('decision').filter(d => d.columns.subjectKind === 'deployment-record' && d.columns.statusMeaning === 'accepted').map(d => d.columns.subjectDeploymentRecord));
  const flags = of('deployment-record').filter(d => !d.columns.correctsRecord && targets.has(d.columns.deploymentTarget) && !corrected.has(d.id) && !accepted.has(d.id)
    && (d.columns.isOutsideWindow || d.columns.isOtherPath || d.columns.isMissingApproval || d.columns.isAiOnlyCodeApproval)
    && daysBetween(d.columns.finishedOn.slice(0, 10), day) >= 0 && daysBetween(d.columns.finishedOn.slice(0, 10), day) < 30);
  const decisionOpen = new Set(of('decision').filter(d => d.columns.statusMeaning === 'proposed').map(d => d.id));
  const expiring = of('approval-record').filter(a => a.columns.outcomeMeaning === 'pending' && decisionOpen.has(a.columns.decision) && a.columns.expiresOn && daysBetween(day, a.columns.expiresOn.slice(0, 10)) <= 2);
  const overdue = of('review').filter(r => r.columns.statusMeaning === 'due' && r.columns.dueOn < day);
  // The rows: each portfolio with the portfolios below it, and each support team (a group holding a current support or
  // technical owner role) with the applications it holds.
  const byId = new Map(portfolios.map(p => [p.id, p]));
  const pathOf = app => { const path = []; for (let p = byId.get(app.columns.portfolio); p && !path.includes(p.id); p = byId.get(p.columns.parentPortfolio)) path.push(p.id); return path; };
  const rowsOf = [
    { name: 'Estate', kind: 'estate', depth: 0, apps: new Set(apps.map(a => a.id)) },
    ...portfolios.map(p => ({ name: p.columns.name, kind: 'portfolio', depth: p.columns.parentPortfolio ? 1 : 0, apps: new Set(apps.filter(a => pathOf(a).includes(p.id)).map(a => a.id)) })),
  ];
  const teams = new Map();
  for (const list of owners.values()) {
    for (const o of list.filter(x => !x.isDeputy && ['support-owner', 'technical-owner'].includes(x.ownerRole))) {
      const who = principal.get(o.principal.toLowerCase());
      if (who?.principalKind === 'group') teams.set(who.displayLabel, new Set([...(teams.get(who.displayLabel) ?? []), o.businessApplication]));
    }
  }
  for (const [name, set] of teams) rowsOf.push({ name, kind: 'team', depth: 0, apps: set });
  const count = (list, set) => list.filter(x => set.has(x)).length;
  return rowsOf.map(r => {
    const inRow = id => r.apps.has(id);
    const gapApps = new Set(gaps.filter(g => inRow(g.app)).map(g => g.app));
    const registered = apps.filter(a => inRow(a.id)).length;
    const leaving = new Set(gaps.filter(g => inRow(g.app) && (g.state === 'disabled' || g.state === 'deleted')).map(g => g.app + '|' + g.role));
    return {
      ...r,
      'owner-coverage': Math.round((1000 * (registered - gapApps.size)) / registered) / 10,
      deputies: gaps.filter(g => inRow(g.app) && g.missing === 'deputy').length,
      'reviews-overdue': overdue.filter(x => inRow(x.columns.businessApplication)).length,
      'approvals-expiring': count(expiring.map(a => rows.find(d => d.id === a.columns.decision)?.columns.subjectApplication), r.apps),
      'flags-open': flags.filter(x => inRow(x.columns.businessApplication)).length,
      'owners-leaving': leaving.size,
      apps: r.apps.size,
    };
  });
}

// The status of a value against the demo binding's thresholds, as HealthTools.Judge words it: green from the setting or
// the measure target, red from the setting; a count signal on the estate row against the threshold times the top-level
// rows (W8-05-18, wave 8 review R1-06).
function healthJudge(key, value, scale = 1) {
  const draft = demoBinding().draftOperations;
  const health = draft.find(o => o.entity === 'setting' && o.key === 'health-thresholds').values.value[key] ?? {};
  const targets = draft.find(o => o.entity === 'setting' && o.key === 'measure-targets').values.value;
  const up = key === 'owner-coverage' || key === 'documents-current' || key === 'share-registered';
  const green = health.green ?? targets[key] ?? null;
  const red = health.red ?? null;
  const g = green === null ? null : green * (up ? 1 : scale);
  const r = red === null ? null : red * (up ? 1 : scale);
  if (g === null && r === null) return 'grey';
  if (g !== null && (up ? value >= g : value <= g)) return 'green';
  if (r !== null && (up ? value < r : value >= r)) return 'red';
  return 'yellow';
}

const healthDemoSentence = () => /"(Estate [a-z]+\. Portfolios: [^"]+)"/.exec(readFileSync(join(SRC, 'adapters', 'azure', 'tests', 'Product.Azure.Tests', 'HealthDemoTests.cs'), 'utf8'))?.[1];

test('the health board on each demo day: the estate\'s rows give the grid HealthDemoTests pins, and its verdict sentence', () => {
  const pinned = healthDemoSentence();
  assert.ok(pinned, 'HealthDemoTests pins a verdict sentence');
  const SIGNALS = ['owner-coverage', 'deputies', 'reviews-overdue', 'approvals-expiring', 'flags-open', 'owners-leaving'];
  for (const day of DEMO_DAYS) {
    const counted = healthBoardOn(day);
    const estateRow = counted.find(r => r.kind === 'estate');
    const board = counted.filter(r => r.kind !== 'estate');
    assert.deepEqual(board.map(r => r.name).sort(), Object.keys(HEALTH_GRID).sort(), day + ': the rows');
    for (const row of board) {
      const want = HEALTH_GRID[row.name];
      for (const key of SIGNALS) assert.equal(row[key], want[key], day + ': ' + row.name + ' ' + key);
    }
    // Each row's status: the worst of its cells (W8-05-8), share registered and the slide-back signals being estate only.
    const order = ['red', 'yellow', 'green'];
    const statusOf = row => [...SIGNALS.map(k => healthJudge(k, row[k])), HEALTH_GRID[row.name].documents].filter(st => order.includes(st)).sort((a, b) => order.indexOf(a) - order.indexOf(b))[0] ?? 'grey';
    const counts = kind => {
      const n = { green: 0, yellow: 0, red: 0 };
      for (const row of board.filter(r => r.kind === kind)) n[statusOf(row)]++;
      return order.slice().reverse().filter(k => n[k]).map(k => n[k] + ' ' + k).join(', ');
    };
    // The estate row (W8-05-18): owner coverage on its own value, each count on the estate's total against the threshold
    // times the top-level portfolios; documents current and the slide-back signals as the engine counts them (yellow).
    const top = board.filter(r => r.kind === 'portfolio' && r.depth === 0);
    const estate = [
      healthJudge('owner-coverage', estateRow['owner-coverage']),
      ...SIGNALS.slice(1).map(k => healthJudge(k, estateRow[k], top.length)),
      'yellow', 'yellow',
    ].sort((a, b) => order.indexOf(a) - order.indexOf(b))[0];
    const sentence = 'Estate ' + estate + '. Portfolios: ' + counts('portfolio') + '. Teams: ' + counts('team') + '.';
    assert.equal(sentence, pinned, day);
  }
  assert.deepEqual(Object.keys(HEALTH_GRID).filter(n => HEALTH_TEAMS.includes(n)), HEALTH_TEAMS);
});

// W8-05-16 (critique fix 10): the six months of history add nothing to today's board. No backdated review is due, no
// request waits, no deployment lands in the newest 30 days, and the history holds no owner, document, principal or
// application row, so every cell of the board reads the estate's own rows (wave 8 review R1-01: the newest window's
// answers and done reviews are closed, so this still holds).
test('the history adds nothing to the health board: nothing due, nothing waiting, no flag in the newest window, no owner or document row', () => {
  const { rows } = historyFile();
  for (const r of rows.filter(x => x.entity === 'review')) assert.equal(r.columns.statusMeaning, 'done', r.id);
  for (const r of rows.filter(x => x.entity === 'approval-record')) assert.notEqual(r.columns.outcomeMeaning, 'pending', r.id);
  for (const r of rows.filter(x => x.entity === 'decision')) assert.notEqual(r.columns.statusMeaning, 'proposed', r.id);
  for (const r of rows.filter(x => x.entity === 'deployment-record')) assert.ok(daysBetween(r.columns.finishedOn.slice(0, 10), ESTATE_DAY) >= 30, r.id + ' finished before the newest window');
  const kinds = new Set(rows.map(r => r.entity));
  for (const e of ['owner-assignment', 'document-link', 'principal-reference', 'business-application', 'portfolio', 'gap-check-run', 'claim']) assert.ok(!kinds.has(e), 'the history holds no ' + e + ' row');
});

test('demo refresh warns when the configuration review is late on the store, and keeps the requests\' exit code', async () => {
  const today = localDayOf();
  const { server, base } = await fakeServer({ get_demo_freshness: () => fresh, get_deployments: () => anchorReply(moveDate(today, -8)) });
  try {
    const c = capture();
    assert.equal(await refresh(parseArgs(['refresh', '--base', base, '--no-director']), c.out, { localState: () => null }), 0, c.text());
    assert.match(c.text(), /Warning: The 180-day configuration review is 3 days late on this store .*A refresh asks the requests again; it cannot move that review\./);
  } finally {
    server.close();
  }
});

// ---- wave 9 (docs/plan/wave-9.md, section 12): the new steps of S-16 and S-25 ----

test('the wave 9 steps: S-16 plays Emily Carter, S-25 asks Sarah Mitchell (not an architect), and each new step has a precondition that reads its estate', () => {
  const file = readScenarios();
  const byId = id => file.scenarios.find(s => s.id === id);
  const s16 = byId('S-16');
  const s25 = byId('S-25');
  assert.ok(s16.personas.includes('emily'), 'S-16.8: Emily Carter lands on her team board');
  assert.ok(s25.personas.includes('sarah'), 'S-25.10: Sarah Mitchell, the business owner, answers the ask');
  assert.ok(!s25.personas.includes('rachel'), 'S-25.9: an architect is not asked to fix the access check of a business owner (S9-04)');
  const team = '00000000-0000-4000-8000-000000001106';
  const member = s16.preconditions.find(p => p.tool === 'get_team' && p.input?.teamId === team);
  assert.ok(member, 'S-16.7: a precondition reads Field Apps Support');
  assert.ok(matchesWhere({ members: [{ displayLabel: 'Emily Carter' }, { displayLabel: 'Marcus Reed' }], lead: null }, member.where), 'Emily Carter is a member and nobody leads the team');
  assert.ok(!matchesWhere({ members: [{ displayLabel: 'Emily Carter' }], lead: { person: { displayLabel: 'Emily Carter' }, canAct: true } }, member.where), 'a store where the lead is named already is not ready');
  const board = s16.preconditions.find(p => p.tool === 'get_health' && p.input?.team === team);
  assert.equal(board?.value, 'data.team.holdsApplications', 'S-16.8: the team holds applications');
  assert.ok(s16.screens.includes('/app/health?team=' + team));
  const review = s25.preconditions.find(p => p.tool === 'get_health' && p.as === 'jason' && /S-25\.9/.test(p.label));
  assert.ok(review, 'S-25.9: a precondition reads the overdue reviews as Jason');
  assert.ok(matchesWhere({ name: 'Customer services', cells: [{ signal: 'reviews-overdue', count: 1 }] }, review.where), 'one overdue review in Customer services is enough');
  assert.ok(!matchesWhere({ name: 'Customer services', cells: [{ signal: 'reviews-overdue', count: 0 }] }, review.where), 'none is not ready');
});
