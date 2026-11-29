#!/usr/bin/env node
// Local test for the change tool's step samples (samples/itsm-steps). No sign-in, no tenant, no network beyond
// 127.0.0.1.
//
// It starts the record endpoint stub (samples/pipeline-steps/stub/server.mjs), which validates every body against the
// change authorization contract and answers with the response envelope, then runs each sample it can run here: the bash
// sample when bash and curl are on this machine, the PowerShell sample when pwsh (or Windows PowerShell on Windows) is.
// A sample it cannot run is reported as skipped, never as passed. For each, it checks that:
// - the body is the contract's, the idempotency key goes in the body and the header, and the default key is stable;
// - a retry sends the same key and the same bytes, only where a retry may help, and a re-run is answered 200;
// - every failure fails soft: exit 0, one warning, nothing retried that a retry would not help;
// - no stored secret is sent: only the bearer token from ITSM_ACCESS_TOKEN goes out, to the one origin of
//   ITSM_REPORT_URL, no secret in the environment reaches the wire, the token is never printed, and no redirect is
//   followed (a second listener on 127.0.0.1 stands in for another host and must receive nothing).
//
// Usage: node samples/itsm-steps/test/itsm-steps.test.mjs     (from src/; needs "npm ci" in src/tools)
import { test, before, after, beforeEach, afterEach } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { spawn, spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { startStub, STUB } from '../../pipeline-steps/stub/server.mjs';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const SAMPLES = path.resolve(HERE, '..');
const BASH_SCRIPT = path.join(SAMPLES, 'report-authorization.sh');
const PS_SCRIPT = path.join(SAMPLES, 'report-authorization.ps1');

const CHANGE = 'd0000000-0000-4000-8000-000000000007';
const EVIDENCE = 'https://itsm.example.org/change/CHG0042';
const SECRET = 'stub-client-secret-never-sent';
// The user name separator in a URL, kept out of the source text, so a text scanner does not read a test URL as an
// email address.
const AT = String.fromCharCode(64);

function found(command, args) {
  try {
    const r = spawnSync(command, args, { encoding: 'utf8', timeout: 20000, windowsHide: true });
    return r.status === 0;
  } catch {
    return false;
  }
}

// The runners this machine has. Bash needs curl too.
function runners() {
  const list = [];
  if (found('bash', ['-c', 'command -v curl'])) list.push({ name: 'bash', command: 'bash', args: [BASH_SCRIPT] });
  else list.push({ name: 'bash', skip: 'bash with curl is not on this machine' });
  const ps = found('pwsh', ['-NoProfile', '-NonInteractive', '-Command', 'exit 0']) ? 'pwsh'
    : process.platform === 'win32' && found('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', 'exit 0']) ? 'powershell.exe' : null;
  if (ps) list.push({ name: 'powershell', command: ps, args: ['-NoProfile', '-NonInteractive', ...(ps === 'powershell.exe' ? ['-ExecutionPolicy', 'Bypass'] : []), '-File', PS_SCRIPT] });
  else list.push({ name: 'powershell', skip: 'neither pwsh nor Windows PowerShell is on this machine' });
  return list;
}

let stub;
let capture;

// A listener on 127.0.0.1 with its own port that keeps every request whole: method, path, every header and the body.
// As "another host" it must receive nothing; as the endpoint it answers 201 so the no-secret test sees all that goes out.
async function startCapture() {
  const requests = [];
  const server = http.createServer((req, res) => {
    const chunks = [];
    req.on('data', c => chunks.push(c));
    req.on('end', () => {
      requests.push({ method: req.method, url: req.url, headers: req.headers, body: Buffer.concat(chunks).toString('utf8') });
      res.writeHead(201, { 'Content-Type': 'application/json' });
      res.end('{}');
    });
  });
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  return { url: `http://127.0.0.1:${server.address().port}`, requests, close: () => new Promise(resolve => server.close(() => resolve())) };
}

before(async () => {
  stub = await startStub();
  capture = await startCapture();
});

after(async () => {
  await stub?.close();
  await capture?.close();
});

beforeEach(() => {
  stub.reset();
  capture.requests.length = 0;
});

afterEach(() => {
  assert.deepEqual(stub.state.faults, [], 'the stub built an answer that breaks the response schema');
});

// This machine's environment without any ITSM_ setting, then the given settings plus two secrets the step must never
// send. undefined removes a setting.
function environment(vars) {
  const env = {};
  for (const [k, v] of Object.entries(process.env)) if (!k.startsWith('ITSM_') && !/SECRET/i.test(k)) env[k] = v;
  env.AZURE_CLIENT_SECRET = SECRET;
  env.ITSM_CLIENT_SECRET = SECRET;
  for (const [k, v] of Object.entries(vars)) {
    if (v === undefined) delete env[k];
    else env[k] = v;
  }
  return env;
}

function settings(overrides = {}) {
  return {
    ITSM_REPORT_URL: `${stub.url}/api/change-authorizations`,
    ITSM_ACCESS_TOKEN: STUB.accessToken,
    ITSM_CHANGE_REQUEST_ID: CHANGE,
    ITSM_STATE: 'Authorized',
    ITSM_EVIDENCE_URL: EVIDENCE,
    ITSM_CHANGE_NUMBER: 'CHG0042',
    ITSM_REPORTED_ON: '2026-11-27T08:50:00Z',
    ITSM_NOTE: 'Authorized by the change board in the change tool. "Quoted", with a back\\slash.',
    ITSM_MAX_ATTEMPTS: '3',
    ...overrides,
  };
}

function run(runner, vars) {
  return new Promise((resolve, reject) => {
    const child = spawn(runner.command, runner.args, { env: environment(vars), windowsHide: true });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', d => { stdout += d; });
    child.stderr.on('data', d => { stderr += d; });
    child.on('error', reject);
    child.on('close', code => resolve({ code, stdout, stderr }));
  });
}

function calls() {
  return stub.state.received.filter(r => r.operation === 'authorization');
}

for (const runner of runners()) {
  const t = (name, body) => test(`${runner.name}: ${name}`, runner.skip ? { skip: runner.skip } : {}, body);

  t('reports the change tool\'s state, and the body is the contract\'s', async () => {
    const r = await run(runner, settings({ ITSM_IDEMPOTENCY_KEY: 'chg0042-authorized-1' }));
    assert.equal(r.code, 0, r.stderr);
    assert.match(r.stdout, /itsm-step: recorded: the change tool's report on change d0000000-0000-4000-8000-000000000007 is a new fact \(authorized\)\./);
    assert.equal(r.stderr.trim(), '');
    const [call] = calls();
    assert.equal(calls().length, 1);
    assert.equal(call.status, 201);
    assert.equal(call.path, '/api/change-authorizations');
    assert.equal(call.headers.authorization, 'Bearer ***');
    assert.equal(call.headers['idempotency-key'], 'chg0042-authorized-1');
    assert.match(call.headers['content-type'], /^application\/json/);
    assert.deepEqual(call.body, {
      idempotencyKey: 'chg0042-authorized-1',
      changeRequestId: CHANGE,
      state: 'authorized',
      evidenceUrl: EVIDENCE,
      externalChangeNumber: 'CHG0042',
      reportedOn: '2026-11-27T08:50:00Z',
      note: 'Authorized by the change board in the change tool. "Quoted", with a back\\slash.',
    });
  });

  t('the default key is stable for one state change, and a re-run is answered 200 with nothing new', async () => {
    const vars = settings({ ITSM_STATE: 'Canceled', ITSM_NOTE: undefined });
    const first = await run(runner, vars);
    assert.equal(first.code, 0, first.stderr);
    assert.match(first.stdout, /recorded: .* is a new fact \(cancelled\)\./);
    const again = await run(runner, vars);
    assert.equal(again.code, 0, again.stderr);
    assert.match(again.stdout, /already recorded: this key was reported before, and nothing new was written\./);
    assert.deepEqual(calls().map(c => c.status), [201, 200]);
    assert.equal(calls()[0].body.idempotencyKey, 'itsm-CHG0042-cancelled-20261127T085000Z');
    assert.deepEqual(calls()[1].body, calls()[0].body);
  });

  t('a retry sends the same key and the same bytes, after 503 and after 429 with Retry-After', async () => {
    stub.failNext(503, { code: 'upstream_unavailable' });
    stub.failNext(429, { retryAfterSeconds: 1 });
    const r = await run(runner, settings({ ITSM_IDEMPOTENCY_KEY: 'chg0042-authorized-2' }));
    assert.equal(r.code, 0, r.stderr);
    assert.match(r.stdout, /recorded:/);
    assert.deepEqual(calls().map(c => c.status), [503, 429, 201]);
    assert.ok(calls().every(c => c.headers['idempotency-key'] === 'chg0042-authorized-2'));
    assert.deepEqual(calls()[2].body.idempotencyKey, 'chg0042-authorized-2');
  });

  t('refusals fail soft and are not retried', async () => {
    const cases = [
      { name: 'not signed in', vars: { ITSM_ACCESS_TOKEN: 'not-the-stub-token' }, status: 401, words: /answered 401 not_signed_in\. A retry would not help\./ },
      { name: 'rule', force: () => stub.failNext(422, { code: 'rule_violation' }), status: 422, words: /answered 422 rule_violation\. A retry would not help\./ },
      { name: 'forbidden', force: () => stub.failNext(403, { code: 'not_authorized' }), status: 403, words: /answered 403 not_authorized\./ },
      { name: 'configuration', force: () => stub.failNext(503, { code: 'configuration_unavailable' }), status: 503, words: /503 configuration_unavailable\. An admin fixes the configuration first; the step does not retry\./ },
      { name: 'invalid body', vars: { ITSM_CHANGE_REQUEST_ID: 'not-a-guid' }, status: 400, words: /answered 400 validation\./ },
    ];
    for (const c of cases) {
      stub.reset();
      c.force?.();
      const r = await run(runner, settings({ ITSM_IDEMPOTENCY_KEY: `chg0042-${c.status}`, ...c.vars }));
      assert.equal(r.code, 0, `${c.name}: ${r.stderr}`);
      assert.match(r.stderr, c.words, c.name);
      assert.match(r.stderr, /The change tool goes on; the product records nothing for this report\./, c.name);
      assert.deepEqual(calls().map(x => x.status), [c.status], c.name);
    }

    // The same key with another body: a conflict, which shows a key that is not unique enough.
    stub.reset();
    assert.equal((await run(runner, settings({ ITSM_IDEMPOTENCY_KEY: 'chg0042-conflict' }))).code, 0);
    const conflict = await run(runner, settings({ ITSM_IDEMPOTENCY_KEY: 'chg0042-conflict', ITSM_STATE: 'not-authorized' }));
    assert.equal(conflict.code, 0);
    assert.match(conflict.stderr, /answered 409 conflict\. A retry would not help\./);
    assert.deepEqual(calls().map(x => x.status), [201, 409]);
  });

  t('no endpoint fails soft after its attempts', async () => {
    const closed = http.createServer();
    await new Promise(resolve => closed.listen(0, '127.0.0.1', resolve));
    const port = closed.address().port;
    await new Promise(resolve => closed.close(() => resolve()));
    const r = await run(runner, settings({ ITSM_REPORT_URL: `http://127.0.0.1:${port}/api/change-authorizations`, ITSM_MAX_ATTEMPTS: '2', ITSM_TIMEOUT_SECONDS: '5' }));
    assert.equal(r.code, 0, r.stderr);
    assert.match(r.stderr, /the call did not reach the product .* after 2 attempt\(s\)\./);
  });

  t('settings it cannot use fail soft and send nothing', async () => {
    const cases = [
      [{ ITSM_ACCESS_TOKEN: undefined }, /ITSM_ACCESS_TOKEN is not set/],
      [{ ITSM_REPORT_URL: undefined }, /ITSM_REPORT_URL is not set/],
      [{ ITSM_CHANGE_NUMBER: undefined }, /ITSM_CHANGE_NUMBER is not set/],
      [{ ITSM_REPORT_URL: 'http://record.example.org/api/change-authorizations' }, /must be https\. Plain http goes only to this machine/],
      [{ ITSM_REPORT_URL: `https://step${AT}record.example.org/api/change-authorizations` }, /carries a user name/],
      [{ ITSM_REPORT_URL: 'https://record.example.org/api/change-authorizations?code=abc' }, /carries a key in its query/],
      [{ ITSM_EVIDENCE_URL: 'http://itsm.example.org/change/CHG0042' }, /ITSM_EVIDENCE_URL must be an https link/],
      [{ ITSM_STATE: 'scheduled' }, /ITSM_STATE is authorized, not-authorized or cancelled/],
      [{ ITSM_REPORTED_ON: 'yesterday' }, /ITSM_REPORTED_ON is a UTC date and time/],
      [{ ITSM_MAX_ATTEMPTS: '9' }, /ITSM_MAX_ATTEMPTS is 1 to 5/],
    ];
    for (const [vars, words] of cases) {
      const r = await run(runner, settings(vars));
      assert.equal(r.code, 0, `${JSON.stringify(vars)}: ${r.stderr}`);
      assert.match(r.stderr, words, JSON.stringify(vars));
    }
    assert.equal(calls().length, 0);
    assert.equal(capture.requests.length, 0);
  });

  t('no stored secret is sent, only the bearer token goes out, and the token is never printed', async () => {
    const r = await run(runner, settings({ ITSM_REPORT_URL: `${capture.url}/api/change-authorizations`, ITSM_IDEMPOTENCY_KEY: 'chg0042-authorized-3' }));
    assert.equal(r.code, 0, r.stderr);
    assert.equal(capture.requests.length, 1);
    const [request] = capture.requests;
    assert.equal(request.method, 'POST');
    assert.equal(request.url, '/api/change-authorizations');
    assert.equal(request.headers.authorization, `Bearer ${STUB.accessToken}`);
    const wire = JSON.stringify(request.headers) + request.body;
    assert.ok(!wire.includes(SECRET), 'a secret from the environment reached the wire');
    assert.ok(!/client_secret|client_assertion/i.test(wire));
    assert.ok(!(r.stdout + r.stderr).includes(STUB.accessToken), 'the token was printed');
    assert.equal(stub.state.tokenRequests.length, 0);
    assert.equal(stub.state.oidcRequests.length, 0);
    const source = fs.readFileSync(runner.name === 'bash' ? BASH_SCRIPT : PS_SCRIPT, 'utf8');
    assert.ok(!/client_secret|CLIENT_SECRET/.test(source), 'the sample reads a client secret');
  });

  t('a redirect is not followed, so another host gets neither the token nor the body', async () => {
    for (const status of [301, 307, 308]) {
      stub.reset();
      capture.requests.length = 0;
      stub.redirectNext(`${capture.url}/api/change-authorizations`, { status });
      const r = await run(runner, settings({ ITSM_IDEMPOTENCY_KEY: `chg0042-redirect-${status}` }));
      assert.equal(r.code, 0, r.stderr);
      assert.match(r.stderr, new RegExp(`answered ${status} and points to '${capture.url.replace(/\./g, '\\.')}/api/change-authorizations'\\. The step follows no redirect`));
      assert.equal(calls().length, 1);
      assert.equal(capture.requests.length, 0);
    }
  });
}
