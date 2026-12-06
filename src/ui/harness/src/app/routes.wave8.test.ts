// The wave 8 addresses: the Reporting page, with its window and portfolio, and its place in the menu right after the
// Overview; the health board with its portfolio, and the landing rule of an empty /app/ address (W8-05-12). Fictional
// patterned IDs only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { menuEntries, menuKeyOf, splitMenu } from './menu';
import { appHref, parseAppPath, routeTitle } from './routes';
import { isLandingPath, landingRoute } from './shellLogic';

const BASE = '/app/';
const PORTFOLIO = '00000000-0000-4000-8000-000000000501';

test('the Reporting page has its own address, with a window of 7 or 90 days and a portfolio', () => {
  assert.deepEqual(parseAppPath('/app/reporting', '', BASE), { page: 'reporting' });
  assert.deepEqual(parseAppPath('/app/reporting', `?window=90&portfolio=${PORTFOLIO.toUpperCase()}`, BASE), { page: 'reporting', windowDays: 90, portfolioId: PORTFOLIO });
  assert.deepEqual(parseAppPath('/app/reporting', '?window=7', BASE), { page: 'reporting', windowDays: 7 });
  // 30 is the default, so it is left out; anything else is dropped, as is a portfolio that is not an ID.
  assert.deepEqual(parseAppPath('/app/reporting', '?window=30&portfolio=field-operations', BASE), { page: 'reporting' });
  assert.deepEqual(parseAppPath('/app/reporting', '?window=14', BASE), { page: 'reporting' });
});

test('the Reporting page writes its window and portfolio into its address, and reads them back', () => {
  assert.equal(appHref({ page: 'reporting' }, BASE), '/app/reporting');
  assert.equal(appHref({ page: 'reporting', windowDays: 7 }, BASE), '/app/reporting?window=7');
  const href = appHref({ page: 'reporting', windowDays: 90, portfolioId: PORTFOLIO }, BASE);
  assert.equal(href, `/app/reporting?window=90&portfolio=${PORTFOLIO}`);
  const [path, search] = href.split('?');
  assert.deepEqual(parseAppPath(path, `?${search}`, BASE), { page: 'reporting', windowDays: 90, portfolioId: PORTFOLIO });
  assert.equal(routeTitle({ page: 'reporting' }), 'Reporting');
});

test('Reporting sits right after the Overview, in the bar from 1024 px, for a person who may call get_reporting', () => {
  const all = menuEntries(null);
  const at = all.findIndex(e => e.key === 'overview');
  assert.equal(all[at + 1]?.key, 'reporting');
  assert.equal(all[at + 1]?.label, 'Reporting');
  assert.equal(all[at + 1]?.group, 'home');
  assert.equal(all[at + 1]?.bar, 'wide');
  assert.ok(splitMenu(all, 'wide').bar.some(e => e.key === 'reporting'));
  assert.ok(splitMenu(all, 'medium').more.some(e => e.key === 'reporting'));
  assert.equal(menuEntries(null, { tools: new Set(['get_reporting']) }).some(e => e.key === 'reporting'), true);
  assert.equal(menuEntries(null, { tools: new Set(['get_measures']) }).some(e => e.key === 'reporting'), false);
  assert.equal(menuKeyOf({ page: 'reporting', windowDays: 90 }), 'reporting');
});

test('the health board has its own address, with a portfolio', () => {
  assert.deepEqual(parseAppPath('/app/health', '', BASE), { page: 'health' });
  assert.deepEqual(parseAppPath('/app/health', `?portfolio=${PORTFOLIO.toUpperCase()}`, BASE), { page: 'health', portfolioId: PORTFOLIO });
  assert.deepEqual(parseAppPath('/app/health', '?portfolio=people-and-workplace', BASE), { page: 'health' });
  assert.equal(appHref({ page: 'health' }, BASE), '/app/health');
  assert.equal(appHref({ page: 'health', portfolioId: PORTFOLIO }, BASE), `/app/health?portfolio=${PORTFOLIO}`);
  assert.equal(routeTitle({ page: 'health' }), 'Health');
});

const who = (roles: string[], extra: { tools?: string[]; accountablePortfolioIds?: string[] } = {}) => ({
  productRoles: roles.map(roleKey => ({ roleKey })),
  tools: extra.tools ?? ['whoami', 'get_my_queue', 'get_health'],
  accountablePortfolioIds: extra.accountablePortfolioIds,
});

test('an empty address lands a platform admin, a PMO and an accountable person on Health, and a maker on My work', () => {
  assert.deepEqual(landingRoute(who(['platform-admin'])), { page: 'health' });
  assert.deepEqual(landingRoute(who(['pmo', 'reader'])), { page: 'health' });
  assert.deepEqual(landingRoute(who(['application-owner'], { accountablePortfolioIds: [PORTFOLIO.toUpperCase(), '00000000-0000-4000-8000-000000000502'] })), { page: 'health', portfolioId: PORTFOLIO });
  assert.deepEqual(landingRoute(who(['maker'])), { page: 'work' });
  assert.deepEqual(landingRoute(who(['maker'], { accountablePortfolioIds: [] })), { page: 'work' });
  // A person whose roles do not give them get_health, or whoami not read: My work.
  assert.deepEqual(landingRoute(who(['platform-admin'], { tools: ['whoami'] })), { page: 'work' });
  assert.deepEqual(landingRoute(null), { page: 'work' });
});

test('only the empty address lands; /app/work still opens My work for everyone', () => {
  assert.equal(isLandingPath('/app/', BASE), true);
  assert.equal(isLandingPath('/app', BASE), true);
  assert.equal(isLandingPath('/app/work', BASE), false);
  assert.equal(isLandingPath('/app/health', BASE), false);
  assert.deepEqual(parseAppPath('/app/work', '', BASE), { page: 'work' });
});
