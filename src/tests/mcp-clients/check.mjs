// check.mjs: the second MCP client check (README.md next to it). The official MCP TypeScript SDK client talks to a local
// product server over Streamable HTTP, as Claude Code does on a local run. It runs what the C# SDK test
// (adapters/azure/tests/Product.Azure.Tests/McpEndpointTests.cs) runs, the handshake, the tool list, whoami, a read and
// a resource read, and two calls that test does not make: it saves a draft and is refused a made-up approve tool.
//
// The check starts the server itself: the Release build of Product.Azure.Server in Development, a fresh SQLite store in
// a temporary folder, the demo seed through the server's own seed command, a free loopback port, and the development
// identity header "emily" (Claude Code acting for Emily Carter, a fictional demo persona). No sign-in, no tenant, no
// network beyond 127.0.0.1. The store and the folder are deleted at the end.
//
// It runs twice: once with the protocol version the SDK asks for by default, and once asking for 2025-06-18. Each run:
// initialize; tools/list as an AI client (answer_approval and record_change_authorization absent); whoami (actor kind
// ai-client-for-person); find_applications; save_intake_draft (stamped as an AI draft); a refused call (a made-up
// approve tool answers not found); resources/list and resources/read of configuration://in-force. Every structured
// content of a tool that has an output schema validates against that schema (JSON Schema 2020-12).
//
// Usage, from src/tests/mcp-clients after "npm ci --ignore-scripts": node --test check.mjs
//   MCP_CLIENTS_SERVER         the server DLL (default: the Release build under adapters/azure/Product.Azure.Server)
//   MCP_CLIENTS_CONFIGURATION  the build configuration of the default DLL (default Release)
// tools/ci.mjs runs it as its "mcp-clients" check, after the Azure adapter's build.
import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, rmSync } from 'node:fs';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, before, test } from 'node:test';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StreamableHTTPClientTransport } from '@modelcontextprotocol/sdk/client/streamableHttp.js';
import { LATEST_PROTOCOL_VERSION, SUPPORTED_PROTOCOL_VERSIONS } from '@modelcontextprotocol/sdk/types.js';
import { Ajv2020 } from 'ajv/dist/2020.js';
import addFormatsModule from 'ajv-formats';

const addFormats = addFormatsModule.default ?? addFormatsModule;
const HERE = dirname(fileURLToPath(import.meta.url));
const SRC = resolve(HERE, '..', '..');
const AZURE = join(SRC, 'adapters', 'azure');
const SERVER_PROJECT = join(AZURE, 'Product.Azure.Server');
const CONFIGURATION = process.env.MCP_CLIENTS_CONFIGURATION || 'Release';
const SERVER_DLL = process.env.MCP_CLIENTS_SERVER || join(SERVER_PROJECT, 'bin', CONFIGURATION, 'net10.0', 'Product.Azure.Server.dll');
const SEED = join(AZURE, 'seed');

// The development identity of Claude Code acting for Emily Carter (appsettings.Development.json, DevIdentity).
const IDENTITY = { 'X-Product-Dev-Identity': 'emily' };
const PINNED = '2025-06-18';
const READY_SECONDS = 180;

const quiet = { ...process.env, DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1', DOTNET_SKIP_FIRST_TIME_EXPERIENCE: '1' };
const sleep = ms => new Promise(r => setTimeout(r, ms));

let folder = null;
let server = null;
let serverLog = '';
let base = null;

// A port nothing listens on now, on loopback.
function freePort() {
  return new Promise((resolvePort, reject) => {
    const probe = createServer();
    probe.once('error', reject);
    probe.listen(0, '127.0.0.1', () => {
      const { port } = probe.address();
      probe.close(() => resolvePort(port));
    });
  });
}

const storeArgs = db => ['--Product:Store:Provider=sqlite', '--Product:Store:Sqlite:ConnectionString=Data Source=' + db];
const tail = (text, lines = 40) => String(text).split(/\r?\n/).slice(-lines).join('\n');

before(async () => {
  assert.ok(existsSync(SERVER_DLL), 'The server is not built: ' + SERVER_DLL + '. Build it first with "dotnet build Product.Azure.sln -c ' + CONFIGURATION + '" in src/adapters/azure (tools/ci.mjs does it in its azure check).');
  folder = mkdtempSync(join(tmpdir(), 'mcp-clients-'));
  const db = join(folder, 'store.db');
  const seed = spawnSync('dotnet', [SERVER_DLL, 'seed', '--environment', 'Development', '--preset', 'balanced',
    '--binding', join(SEED, 'demo-binding.patch.json'), '--rows', join(SEED, 'demo-estate.json'), ...storeArgs(db)],
  { cwd: SERVER_PROJECT, env: quiet, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
  assert.equal(seed.status, 0, 'The seed command failed:\n' + tail((seed.stdout ?? '') + (seed.stderr ?? '') + (seed.error?.message ?? '')));
  const port = await freePort();
  base = new URL('http://127.0.0.1:' + port);
  server = spawn('dotnet', [SERVER_DLL, '--environment', 'Development', '--urls', base.origin,
    '--Product:DevIdentity:Enabled=true', '--Product:Directory:Mode=Demo', ...storeArgs(db)],
  { cwd: SERVER_PROJECT, env: quiet, stdio: ['ignore', 'pipe', 'pipe'] });
  server.stdout.on('data', c => { serverLog += c; });
  server.stderr.on('data', c => { serverLog += c; });
  for (let waited = 0; waited < READY_SECONDS; waited++) {
    if (server.exitCode !== null) break;
    try {
      if ((await fetch(new URL('/health/ready', base), { signal: AbortSignal.timeout(2000) })).status === 200) return;
    } catch {
      // not yet
    }
    await sleep(1000);
  }
  assert.fail('The server did not get ready within ' + READY_SECONDS + ' seconds. The end of its log:\n' + tail(serverLog));
});

after(async () => {
  if (server && server.exitCode === null) {
    const exited = new Promise(r => server.once('exit', r));
    server.kill();
    await Promise.race([exited, sleep(15000)]);
    if (server.exitCode === null) server.kill('SIGKILL');
  }
  if (folder) {
    // SQLite may hold the file a moment after the process ends on Windows.
    for (let i = 0; i < 10; i++) {
      try {
        rmSync(folder, { recursive: true, force: true });
        break;
      } catch {
        await sleep(500);
      }
    }
  }
});

// The SDK's client always asks for its newest protocol version. To ask for another, the initialize request is changed
// on its way out; the client then checks the server's answer and sends the version it got in each request, as usual.
function askFor(transport, version) {
  const send = transport.send.bind(transport);
  transport.send = (message, options) => send(message?.method === 'initialize' ? { ...message, params: { ...message.params, protocolVersion: version } } : message, options);
  return transport;
}

async function connect(version) {
  const transport = new StreamableHTTPClientTransport(new URL('/mcp', base), { requestInit: { headers: IDENTITY } });
  const client = new Client({ name: 'product-mcp-clients-check', version: '0.1.0' }, { capabilities: {} });
  await client.connect(version ? askFor(transport, version) : transport);
  return { client, transport };
}

// Every tool of tools/list, through every page.
async function listAllTools(client) {
  const tools = [];
  let cursor;
  do {
    const page = await client.listTools(cursor ? { cursor } : {});
    tools.push(...page.tools);
    cursor = page.nextCursor;
  } while (cursor);
  return tools;
}

// The structured content of a call meets the tool's output schema, read as JSON Schema 2020-12 (the contracts' draft).
function validates(tool, content) {
  assert.ok(tool?.outputSchema, (tool?.name ?? 'the tool') + ' has an output schema');
  const ajv = new Ajv2020({ strict: false, allErrors: true });
  addFormats(ajv);
  const valid = ajv.compile(tool.outputSchema);
  assert.ok(valid(content), tool.name + ': the structured content meets its output schema: ' + ajv.errorsText(valid.errors, { separator: '; ' }).slice(0, 1500));
}

for (const version of [null, PINNED]) {
  const label = version ? 'asking for ' + version : 'with the SDK\'s default protocol (' + LATEST_PROTOCOL_VERSION + ')';
  test('the official TypeScript SDK client ' + label + ': handshake, tools, calls, refusal and resources', async t => {
    const { client, transport } = await connect(version);
    try {
      // The handshake: the server answers a version the SDK supports. Asked for one it supports, it answers that one;
      // asked for a newer one, it answers its own, as the MCP specification says.
      const negotiated = transport.protocolVersion;
      t.diagnostic('asked for ' + (version ?? LATEST_PROTOCOL_VERSION) + ', the server answered ' + negotiated);
      assert.ok(SUPPORTED_PROTOCOL_VERSIONS.includes(negotiated), 'the negotiated version ' + negotiated + ' is one the SDK supports');
      if (version) assert.equal(negotiated, version, 'the server answers the version the client asked for');
      assert.equal(client.getServerVersion()?.name, 'product-mcp');
      assert.ok(client.getServerCapabilities()?.tools, 'the server offers tools');
      assert.ok(client.getServerCapabilities()?.resources, 'the server offers resources');

      // tools/list as an AI client: no tool that approves, and neither answer_approval nor record_change_authorization,
      // each served only to a person in the web app (the change tool's step uses the record endpoint, not MCP).
      const tools = await listAllTools(client);
      const names = tools.map(t => t.name);
      const byName = new Map(tools.map(t => [t.name, t]));
      for (const name of ['whoami', 'find_applications', 'save_intake_draft', 'get_health']) assert.ok(names.includes(name), name + ' is listed');
      for (const name of ['answer_approval', 'record_change_authorization']) assert.ok(!names.includes(name), name + ' is not listed for an AI client');
      assert.deepEqual(names.filter(n => /^(approve|accept|reject|authorize|activate)_/.test(n)), [], 'no listed tool approves, accepts, rejects, authorizes or activates');
      for (const t of tools) assert.ok(t.inputSchema && t.outputSchema, t.name + ' carries its input and output schemas');

      // whoami: Claude Code acting for Emily Carter.
      const who = await client.callTool({ name: 'whoami', arguments: {} });
      assert.notEqual(who.isError, true, JSON.stringify(who.structuredContent));
      assert.equal(who.structuredContent?.ok, true);
      assert.equal(who.structuredContent.data.actorKind, 'ai-client-for-person');
      validates(byName.get('whoami'), who.structuredContent);

      // find_applications: a read of the register.
      const found = await client.callTool({ name: 'find_applications', arguments: { text: 'inspection' } });
      assert.equal(found.structuredContent?.ok, true, JSON.stringify(found.structuredContent?.error ?? null));
      assert.ok(found.structuredContent.data.items.some(a => a.name === 'Inspection Scheduler'), 'Inspection Scheduler is found');
      validates(byName.get('find_applications'), found.structuredContent);

      // get_health (wave 8, W8-05): the health board's read, which an AI client may make too.
      const health = await client.callTool({ name: 'get_health', arguments: {} });
      assert.equal(health.structuredContent?.ok, true, JSON.stringify(health.structuredContent?.error ?? null));
      assert.equal(health.structuredContent.data.rows[0].kind, 'estate');
      validates(byName.get('get_health'), health.structuredContent);

      // save_intake_draft: a write an AI client may make, stamped as its draft for the person.
      const saved = await client.callTool({
        name: 'save_intake_draft',
        arguments: {
          title: 'Depot ladder inspections (' + (version ?? 'default') + ')',
          need: 'Depot leads check the ladders on paper each month. They want a short form on their phones.',
          proposedKindKey: 'power-platform-app', usesAi: false, horizonKey: 'next',
          clientRequestId: 'mcp-clients-check-' + (version ?? 'default'),
        },
      });
      assert.equal(saved.structuredContent?.ok, true, JSON.stringify(saved.structuredContent?.error ?? null));
      const draft = saved.structuredContent.data;
      assert.equal(draft.status?.meaning, 'draft');
      assert.equal(draft.isAiCreated, true, 'the row is stamped as an AI draft');
      assert.equal(draft.performedBy?.actorKind, 'ai-client-for-person');
      assert.ok(draft.performedBy?.onBehalfOf, 'it names the person the AI client acted for');
      validates(byName.get('save_intake_draft'), saved.structuredContent);

      // A refused call: there is no tool that approves, so a made-up one answers not found, as a tool error.
      const refused = await client.callTool({ name: 'approve_decision', arguments: { decisionId: '00000000-0000-4000-8000-000000000000' } });
      assert.equal(refused.isError, true, 'the made-up approve tool answers a tool error');
      assert.equal(refused.structuredContent?.ok, false);
      assert.equal(refused.structuredContent?.error?.code, 'not_found');

      // Resources: the configuration in force is listed and reads as JSON.
      const resources = (await client.listResources()).resources;
      assert.ok(resources.some(r => r.uri === 'configuration://in-force'), 'configuration://in-force is listed');
      const read = await client.readResource({ uri: 'configuration://in-force' });
      assert.ok(read.contents.length > 0, 'the resource has contents');
      assert.equal(read.contents[0].uri, 'configuration://in-force');
      assert.equal(typeof read.contents[0].text, 'string', 'the contents are text');
      assert.doesNotThrow(() => JSON.parse(read.contents[0].text), 'the text is JSON');
    } finally {
      await client.close();
    }
  });
}
