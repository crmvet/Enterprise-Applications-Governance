// Before any step: the run's settings make sense, the accessibility collector finds the hits of its test page (when
// the step end check is on), the server answers, a writing run plays one project per store, the server serves the web
// app of this tree, built from its current source, and the store reads the age the run expects, when it names one.
import fs from 'node:fs';
import path from 'node:path';
import type { FullConfig } from '@playwright/test';
import { env, setupProblems, SRC } from './env';
import { a11yOn, collectorSelfCheck } from './a11y';
import { apiAll, appId, day } from './api';
import { ageProblems, DIRECTOR_DRAFT, ESTATE_ANCHOR, readStoreAges } from './store-age.mjs';
// The demo kit's own rules for a built web app, so the kit and the suite judge a build alike: the entry script a built
// index.html names, and a dist older than the harness's source.
import { webAppIsStale, webEntry } from '../../../demo/kit/lib/local.mjs';

// The projects this invocation runs: the --project values, or every project of the config.
function selectedProjects(config: FullConfig): string[] {
  const names: string[] = [];
  const argv = process.argv;
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === '--project' && argv[i + 1]) names.push(argv[i + 1]);
    else if (argv[i].startsWith('--project=')) names.push(argv[i].slice('--project='.length));
  }
  return names.length ? names : config.projects.map(p => p.name);
}

// This tree's built web app.
const TREE_INDEX = path.join(SRC, 'ui', 'harness', 'dist', 'app', 'index.html');
const WAY_OUT = 'or set E2E_WEB_BUILD=any to play another build on purpose';

export interface WebAppCheck {
  // The entry script the server's /app/ names, and the one this tree's dist names (null when there is none).
  entry: string | null;
  treeEntry: string | null;
  matchesTree: boolean;
  // The kit's webAppIsStale(): 'stale' when a source of the web app is newer than its dist, 'missing' with no dist.
  stale: 'stale' | 'missing' | null;
  anyBuild: boolean;
}

// The build check. Vite names the entry script by a hash of the build, so the same entry means the same build. The
// entries also match when the server and the suite read the same stale dist (a server started with --no-web-build, or
// the suite and the server in one WSL mirror), so the setup also asks the kit whether the dist is older than its source.
export async function webAppCheck(): Promise<{ check: WebAppCheck; problems: string[] }> {
  let served = '';
  let readError = '';
  try {
    const r = await fetch(env.base, { signal: AbortSignal.timeout(10000) });
    if (r.ok) served = await r.text();
    else readError = `it answers ${r.status}`;
  } catch (e) {
    readError = `it does not answer: ${(e as Error).message}`;
  }
  let tree = '';
  try {
    tree = fs.readFileSync(TREE_INDEX, 'utf8');
  } catch {
    tree = '';
  }
  const entry = webEntry(served) as string | null;
  const treeEntry = webEntry(tree) as string | null;
  const matchesTree = entry !== null && entry === treeEntry;
  const stale = webAppIsStale() as 'stale' | 'missing' | null;
  const problems: string[] = [];
  if (!matchesTree) {
    // The address only on a loopback run: on a Demo install it is the install's public address, which the run's
    // output never names.
    problems.push(
      `The server serves another build of the web app: ${env.loopback ? env.base : "the server's /app/"} names ${entry ?? `no entry script${readError ? ` (${readError})` : ''}`}, and this tree's `
      + `ui/harness/dist/app/index.html names ${treeEntry ?? 'none (the web app is not built)'}. Build the web app of this tree and serve that build `
      + `(the kit's "demo local up" does), ${WAY_OUT}.`,
    );
  }
  if (stale) {
    problems.push(
      `The web app's dist is ${stale === 'missing' ? 'missing' : 'older than its source'}: build it ("demo local up --rebuild", or "npm run build:app" `
      + `in ui/harness) and serve that build, ${WAY_OUT}.`,
    );
  }
  return { check: { entry, treeEntry, matchesTree, stale, anyBuild: env.anyWebBuild }, problems };
}

export interface StoreAges {
  estateDays: number | null;
  estateDay: string | null;
  directorDays: number | null;
  directorStampedOn: string | null;
  why: string[];
}

// The store's two ages (lib/store-age.mjs): the estate's, from its anchor as Hugo Brandvold reads it, and the director's
// rows', from Lena Okoro's own draft, the rule the kit's "local up --made-days-ago" checks itself by. On any store, so
// run.json and summary.json always say how old the store read (wave 7).
export function readAges(): Promise<StoreAges> {
  return readStoreAges(
    {
      deployments: async () => apiAll<any>('hugo', 'get_deployments', { businessApplicationId: await appId(ESTATE_ANCHOR.applicationName), latestOnly: false }),
      drafts: () => apiAll<any>(DIRECTOR_DRAFT.persona, 'list_intake_requests', { view: DIRECTOR_DRAFT.view }),
    },
    day(0),
  ) as Promise<StoreAges>;
}

export default async function globalSetup(config: FullConfig) {
  const problems = setupProblems();
  const projects = selectedProjects(config);
  // The step end accessibility check (lib/a11y.ts): first its collector on a page with one hit for each rule, so a
  // collector that finds nothing cannot pass the suite.
  if (a11yOn) problems.push(...(await collectorSelfCheck()));
  if (!env.readOnly && projects.length > 1) {
    problems.push(
      `A writing run plays one project per fresh store, and this one selects ${projects.join(' and ')}. `
      + 'Run "node run.mjs", which resets the store between projects (E2E_RESET_COMMAND), pass --project, or set E2E_READ_ONLY=1.',
    );
  }
  let webApp: WebAppCheck | null = null;
  if (!problems.length) {
    try {
      const ready = await fetch(`${env.origin}/health/ready`, { signal: AbortSignal.timeout(10000) });
      if (ready.status !== 200) problems.push(`${env.origin}/health/ready answers ${ready.status}, not 200: is the server ready?`);
      const cfg = (await (await fetch(new URL('config.json', env.base), { signal: AbortSignal.timeout(10000) })).json()) as { auth?: { mode?: string }; demo?: boolean };
      if (env.mode === 'dev' && cfg.auth?.mode !== 'development') problems.push(`config.json says auth mode ${cfg.auth?.mode}: a local run needs the development sign-in (Product:DevIdentity:Enabled=true).`);
      if (!cfg.demo) problems.push('config.json does not say demo: start the server with --Product:WebApp:Demo=true, as "demo local up" does.');
    } catch (e) {
      problems.push(`The server at ${env.origin} does not answer (${(e as Error).message}). Start it first (src/demo/kit: demo local up).`);
    }
  }
  if (!problems.length) {
    // Wave 5 played a web app built before the server it ran beside, and its failures read like product faults.
    const built = await webAppCheck();
    webApp = built.check;
    if (env.anyWebBuild) {
      if (built.problems.length) console.log(`e2e: E2E_WEB_BUILD=any, so the run plays the web app the server serves (${built.check.entry ?? 'no entry script'}) although:\n- ${built.problems.join('\n- ')}`);
    } else {
      problems.push(...built.problems);
    }
  }
  let ages: StoreAges | null = null;
  if (!problems.length) {
    ages = await readAges();
    // A run that names the age it expects stops unless both ages read it: S-20.1 passes at any age, so only this check
    // asserts that the store was made that many days ago (run.mjs --made-days-ago; 0 for a fresh store).
    problems.push(...ageProblems(env.expectedDaysAgo, ages));
  }
  const agesRecord = {
    estateDays: ages?.estateDays ?? null,
    directorDays: ages?.directorDays ?? null,
    expectedDaysAgo: env.expectedDaysAgo,
  };
  if (problems.length) {
    // Recorded for summary.json and run.mjs's closing lines (env.setupStoppedFile); the error below says the same.
    try {
      fs.mkdirSync(env.runDir, { recursive: true });
      fs.writeFileSync(env.setupStoppedFile, `${JSON.stringify({ run: env.runId, projects, problems, webApp, ...agesRecord, stoppedOn: new Date().toISOString() }, null, 2)}\n`);
    } catch {
      // The run folder cannot be written: the error still names every problem.
    }
    throw new Error(`The end-to-end suite cannot start:\n- ${problems.join('\n- ')}`);
  }
  fs.mkdirSync(env.runDir, { recursive: true });
  // This invocation starts, so an earlier stop in the same run folder no longer describes it.
  fs.rmSync(env.setupStoppedFile, { force: true });
  const runFile = path.join(env.runDir, 'run.json');
  const before = fs.existsSync(runFile) ? JSON.parse(fs.readFileSync(runFile, 'utf8')) : null;
  const run = {
    run: env.runId,
    app: env.base.toString(),
    mode: env.mode,
    readOnly: env.readOnly,
    play: env.play,
    startedOn: before?.startedOn ?? new Date().toISOString(),
    projects: [...new Set([...(before?.projects ?? []), ...projects])],
    webApp,
    // Whether this invocation checks each step end for label in name and target size (E2E_A11Y).
    accessibility: a11yOn ? 'on' : 'off',
    // How old the store read before the first step, in the reader's days: the estate (its anchor) and the director's
    // rows (its own draft), and the age the run expected (null when it named none). storeAgeNotes says why an age is
    // null.
    ...agesRecord,
    estateDay: ages?.estateDay ?? null,
    directorStampedOn: ages?.directorStampedOn ?? null,
    storeAgeNotes: ages?.why ?? [],
  };
  fs.writeFileSync(runFile, `${JSON.stringify(run, null, 2)}\n`);
}
