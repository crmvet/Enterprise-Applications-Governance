// The wave 9 addresses (docs/plan/wave-9.md): the health board narrowed to one team (?team=, W9-05-5), the landing of a
// team lead (W9-05-4: platform admin or PMO, then accountable person, then team lead, then My work), and a fix request's
// record link (W9-04-7). Fictional patterned IDs only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { appHref, parseAppPath, recordPath } from './routes';
import { landingRoute, myWorkCount } from './shellLogic';

const BASE = '/app/';
const TEAM = '00000000-0000-4000-8000-000000001106';
const PORTFOLIO = '00000000-0000-4000-8000-000000000501';
const FIX = '00000000-0000-4000-8000-000000009101';

test('the health board takes a team, one filter at a time', () => {
  assert.deepEqual(parseAppPath('/app/health', `?team=${TEAM.toUpperCase()}`, BASE), { page: 'health', teamId: TEAM });
  assert.deepEqual(parseAppPath('/app/health', '?team=field-apps-support', BASE), { page: 'health' });
  // A portfolio wins when an address carries both.
  assert.deepEqual(parseAppPath('/app/health', `?portfolio=${PORTFOLIO}&team=${TEAM}`, BASE), { page: 'health', portfolioId: PORTFOLIO });
  assert.equal(appHref({ page: 'health', teamId: TEAM }, BASE), `/app/health?team=${TEAM}`);
  assert.equal(appHref({ page: 'health', portfolioId: PORTFOLIO, teamId: TEAM }, BASE), `/app/health?portfolio=${PORTFOLIO}`);
});

const who = (roles: string[], extra: { tools?: string[]; accountablePortfolioIds?: string[]; ledTeamIds?: string[] } = {}) => ({
  productRoles: roles.map(roleKey => ({ roleKey })),
  tools: extra.tools ?? ['whoami', 'get_my_queue', 'get_health'],
  accountablePortfolioIds: extra.accountablePortfolioIds,
  ledTeamIds: extra.ledTeamIds,
});

test('the landing: platform admin or PMO, then accountable person, then team lead, then My work', () => {
  assert.deepEqual(landingRoute(who(['platform-admin'], { ledTeamIds: [TEAM] })), { page: 'health' });
  assert.deepEqual(landingRoute(who(['pmo'], { ledTeamIds: [TEAM] })), { page: 'health' });
  assert.deepEqual(landingRoute(who(['application-owner'], { accountablePortfolioIds: [PORTFOLIO] })), { page: 'health', portfolioId: PORTFOLIO });
  assert.deepEqual(landingRoute(who(['maker'], { ledTeamIds: [TEAM.toUpperCase(), '00000000-0000-4000-8000-000000001121'] })), { page: 'health', teamId: TEAM });
  assert.deepEqual(landingRoute(who(['maker'], { ledTeamIds: [] })), { page: 'work' });
  assert.deepEqual(landingRoute(who(['maker'])), { page: 'work' });
  // Both accountable and a lead: the wider view, the portfolio, wins.
  assert.deepEqual(landingRoute(who(['application-owner'], { accountablePortfolioIds: [PORTFOLIO], ledTeamIds: [TEAM] })), { page: 'health', portfolioId: PORTFOLIO });
  // A lead whose roles do not give them get_health lands on My work.
  assert.deepEqual(landingRoute(who(['maker'], { tools: ['whoami'], ledTeamIds: [TEAM] })), { page: 'work' });
});

test('a fix request\'s record link opens the record page, which draws the fix request', () => {
  assert.deepEqual(parseAppPath(`/app/records/fix-request/${FIX.toUpperCase()}`, '', BASE), { page: 'record', entity: 'fix-request', id: FIX });
  assert.equal(recordPath(`https://product.example.org/app/records/fix-request/${FIX}`, BASE), `/app/records/fix-request/${FIX}`);
});

test('the My work tab counts the asks for a fix My work lists', () => {
  const ask = { kind: 'fix-request' as const, subjectKind: 'fix-request', subjectId: FIX, title: 'Jason Brooks asks you to fix: a review', businessApplicationId: null, dueOn: null, status: null, why: 'Can you take this review this week?', recordUrl: '', nextTool: 'complete_review', isAiCreated: false, performedBy: null };
  assert.deepEqual(myWorkCount(1, [ask], false), { count: 2, more: false });
});
