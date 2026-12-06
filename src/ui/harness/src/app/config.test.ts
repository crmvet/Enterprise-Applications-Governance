// config.json checks: what the page accepts, and what it refuses before any sign-in or API call.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { loadConfig, offeredPersonas, validateConfig, type PageLocation } from './config';

const deployed: PageLocation = { origin: 'https://product.example.org', hostname: 'product.example.org' };
const local: PageLocation = { origin: 'http://127.0.0.1:4319', hostname: '127.0.0.1' };

const entra = {
  schemaVersion: 1,
  apiBase: '/api',
  auth: {
    mode: 'entra',
    authority: 'https://login.microsoftonline.com/00000000-0000-4000-8000-0000000000aa',
    clientId: '00000000-0000-4000-8000-0000000000ad',
    apiScope: 'api://00000000-0000-4000-8000-0000000000ab/api.access',
  },
};

const development = {
  schemaVersion: 1,
  apiBase: '/api',
  auth: { mode: 'development' },
  development: { personas: [{ name: 'sarah-web', label: 'Sarah Mitchell, business owner' }] },
};

const problemsOf = (raw: unknown, page: PageLocation) => {
  const r = validateConfig(raw, page);
  return r.ok ? [] : r.problems;
};

test('an Entra config with a same-origin API base is accepted and the base becomes absolute', () => {
  const r = validateConfig(entra, deployed);
  assert.equal(r.ok, true);
  if (r.ok) {
    assert.equal(r.config.apiBase, 'https://product.example.org/api');
    assert.equal(r.config.auth.mode, 'entra');
  }
});

test('demo is false when missing, true when set, and anything else is refused', () => {
  const missing = validateConfig(entra, deployed);
  assert.equal(missing.ok && missing.config.demo, false);
  const on = validateConfig({ ...entra, demo: true }, deployed);
  assert.equal(on.ok && on.config.demo, true);
  assert.deepEqual(problemsOf({ ...entra, demo: 'yes' }, deployed), ['demo must be true or false.']);
});

test('a trailing slash on the API base is dropped', () => {
  const r = validateConfig({ ...entra, apiBase: '/api/' }, deployed);
  assert.equal(r.ok && r.config.apiBase, 'https://product.example.org/api');
});

test('a non-https authority is refused', () => {
  const p = problemsOf({ ...entra, auth: { ...entra.auth, authority: 'http://login.microsoftonline.com/x' } }, deployed);
  assert.ok(p.some(x => x.includes('authority')), p.join(' | '));
});

test('a cross-origin API base that is not https is refused', () => {
  const p = problemsOf({ ...entra, apiBase: 'http://api.example.org/api' }, deployed);
  assert.ok(p.some(x => x.includes('apiBase')), p.join(' | '));
});

test('a cross-origin https API base is accepted', () => {
  const r = validateConfig({ ...entra, apiBase: 'https://api.example.org/api' }, deployed);
  assert.equal(r.ok && r.config.apiBase, 'https://api.example.org/api');
});

test('an API base with credentials, a query or a fragment is refused', () => {
  const withCredentials = new URL('https://api.example.org/api');
  withCredentials.username = 'user';
  withCredentials.password = 'pw';
  for (const apiBase of [withCredentials.toString(), '/api?x=1', '/api#x']) {
    assert.ok(problemsOf({ ...entra, apiBase }, deployed).length > 0, apiBase);
  }
});

test('a client ID that is not a GUID, and a scope with spaces, are refused', () => {
  assert.ok(problemsOf({ ...entra, auth: { ...entra.auth, clientId: 'web-app' } }, deployed).some(x => x.includes('clientId')));
  assert.ok(problemsOf({ ...entra, auth: { ...entra.auth, apiScope: 'api.access openid' } }, deployed).some(x => x.includes('apiScope')));
});

test('the development sign-in is accepted on a loopback host', () => {
  const r = validateConfig(development, local);
  assert.equal(r.ok, true);
  if (r.ok) {
    assert.equal(r.config.auth.mode, 'development');
    assert.equal(r.config.apiBase, 'http://127.0.0.1:4319/api');
    assert.equal(r.config.development.personas[0].name, 'sarah-web');
  }
});

test('the development sign-in is refused on any other host', () => {
  const p = problemsOf(development, deployed);
  assert.ok(p.some(x => x.includes('loopback')), p.join(' | '));
  assert.ok(problemsOf(development, { origin: 'http://10.0.0.5:4319', hostname: '10.0.0.5' }).length > 0);
});

test('the development sign-in needs a persona, and persona names are checked', () => {
  assert.ok(problemsOf({ ...development, development: { personas: [] } }, local).length > 0);
  assert.ok(problemsOf({ ...development, development: { personas: [{ name: 'bad name<>', label: 'x' }] } }, local).length > 0);
});

test('an unknown schema version, an unknown mode and a non-object are refused', () => {
  assert.ok(problemsOf({ ...entra, schemaVersion: 2 }, deployed).length > 0);
  assert.ok(problemsOf({ ...entra, auth: { mode: 'anonymous' } }, deployed).length > 0);
  assert.ok(problemsOf([], deployed).length > 0);
  assert.ok(problemsOf(null, deployed).length > 0);
});

test('loadConfig reads without the cache and reports a missing file', async () => {
  let init: RequestInit | undefined;
  const ok = await loadConfig((async (_url: RequestInfo | URL, i?: RequestInit) => {
    init = i;
    return new Response(JSON.stringify(entra), { status: 200 });
  }) as typeof fetch, '/app/config.json', deployed);
  assert.equal(ok.ok, true);
  assert.equal(init?.cache, 'no-store');

  const missing = await loadConfig((async () => new Response('', { status: 404 })) as typeof fetch, '/app/config.json', deployed);
  assert.equal(missing.ok, false);
});

test('demo personas are empty when missing, and read by name and label when the host lists them', () => {
  const missing = validateConfig(entra, deployed);
  assert.deepEqual(missing.ok && missing.config.demoPersonas, []);
  const empty = validateConfig({ ...entra, demo: true, demoPersonas: [] }, deployed);
  assert.deepEqual(empty.ok && empty.config.demoPersonas, []);
  const listed = validateConfig({
    ...entra,
    demo: true,
    demoPersonas: [
      { name: 'laura', label: 'Laura Bennett, requester' },
      { name: 'sarah', label: 'Sarah Mitchell, application owner', objectId: 'ignored' },
    ],
  }, deployed);
  assert.equal(listed.ok, true);
  if (listed.ok) {
    assert.deepEqual(listed.config.demoPersonas, [
      { name: 'laura', label: 'Laura Bennett, requester' },
      { name: 'sarah', label: 'Sarah Mitchell, application owner' },
    ]);
  }
});

test('demo personas that are not a list, have a bad name, no label or a duplicate name are refused', () => {
  assert.deepEqual(problemsOf({ ...entra, demoPersonas: 'sarah' }, deployed), ['demoPersonas must be a list.']);
  for (const demoPersonas of [
    [{ name: 'bad name<>', label: 'x' }],
    [{ name: 'sarah', label: '' }],
    [{ name: 'sarah', label: 'Sarah' }, { name: 'SARAH', label: 'Sarah again' }],
    ['sarah'],
  ]) {
    assert.ok(problemsOf({ ...entra, demoPersonas }, deployed).some(x => x.includes('demo persona')), JSON.stringify(demoPersonas));
  }
});

// Fix round 1 (product review): the sign-in page offers the sixteen demo personas; the harness logins only with ?all=1, and the
// one signed in now stays in the account menu.
test('the development sign-in offers the demo personas, and harness logins only with ?all=1', () => {
  const personas = [
    { name: 'demo-laura', label: 'Laura Bennett, requester' },
    { name: 'sarah-web', label: 'Sarah Mitchell, business owner (harness login)', harness: true },
  ];
  assert.deepEqual(offeredPersonas(personas, '').map(p => p.name), ['demo-laura']);
  assert.deepEqual(offeredPersonas(personas, '?all=1').map(p => p.name), ['demo-laura', 'sarah-web']);
  assert.deepEqual(offeredPersonas(personas, '', 'sarah-web').map(p => p.name), ['demo-laura', 'sarah-web']);
  const parsed = validateConfig({ schemaVersion: 1, apiBase: '/api', auth: { mode: 'development' }, development: { personas } }, local);
  assert.equal(parsed.ok, true);
  if (parsed.ok) assert.equal(parsed.config.development.personas[1].harness, true);
});
