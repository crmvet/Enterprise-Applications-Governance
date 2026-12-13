// The silent token request names the silent sign-in page as its redirect URI, so a renewal in a hidden frame loads the
// page the host lets the web app frame (blank.html), never the web app's own page.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { AccountInfo } from '@azure/msal-browser';
import { silentRequest } from './silentRequest';

const account = { homeAccountId: 'h', environment: 'login.microsoftonline.com', tenantId: 't', username: 'u', localAccountId: 'l' } as AccountInfo;

test('a silent request renews in a frame of the silent sign-in page', () => {
  const request = silentRequest(['api://api/api.access'], account, 'https://governance.example/app/blank.html');
  assert.deepEqual(request, { scopes: ['api://api/api.access'], account, redirectUri: 'https://governance.example/app/blank.html' });
});

test('without a silent sign-in page the request names no redirect URI', () => {
  assert.deepEqual(silentRequest(['api://api/api.access'], account), { scopes: ['api://api/api.access'], account });
});
