// The run's summary.json: every step played, by project, with its outcome, the checks that failed, the writes it
// skipped, the write tools and side sheets the page performed (sent for real and answered ok), the writes the server
// refused, the engine's answer of each side sheet, the checks it could not make on this store (notCheckable, such as a
// count that moves with the store's age), its screenshot and what the step end accessibility check found; and how
// old the store read before the first step (estateDays, directorDays, from run.json). Several invocations into the
// same run folder (run.mjs plays one project at a time) add to the same file; a step played again in the same project
// replaces its earlier row.
import fs from 'node:fs';
import path from 'node:path';
import type { FullConfig, FullResult, Reporter, Suite, TestCase, TestResult } from '@playwright/test/reporter';
import { env } from './env';
import { a11yStepEndOn, countAccessibility, rowAccessibility } from './a11y-summary.mjs';

interface Row {
  step: string;
  scenario: string;
  title: string;
  project: string;
  status: string;
  seconds: number;
  failures: string[];
  skipped: string[];
  performed: string[];
  // The side sheets the step performed, as tool@site, and the writes the server refused (wave 4b).
  sites: string[];
  refusedWrites: string[];
  answers: string[];
  notes: string[];
  // The checks the step could not make on this store, with the reason (demo.notCheckable): never a failure.
  notCheckable: string[];
  screenshot: string | null;
  // The step end accessibility check (lib/a11y.ts): the hits per rule, the names and targets measured, and up to 10
  // targets per rule; null when the step end was not checked.
  accessibility: { labelInName: number; targetSize: number; names: number; targets: number; issues: string[] } | null;
}

// Strips the terminal colors Playwright puts in error messages.
const plain = (s: string) => s.replace(/\u001b\[[0-9;]*m/g, '');

export default class SummaryReporter implements Reporter {
  private rows: Row[] = [];

  onBegin(_config: FullConfig, _suite: Suite) {}

  onTestEnd(test: TestCase, result: TestResult) {
    const step = test.annotations.find(a => a.type === 'step')?.description ?? test.title.split(' ')[0];
    const project = test.parent.project()?.name ?? '';
    // Annotations added while a step runs: on the result in recent Playwright, on the test in older ones.
    const seen = new Set<string>();
    const notes = [...test.annotations, ...((result as unknown as { annotations?: typeof test.annotations }).annotations ?? [])].filter(a => {
      const k = `${a.type}|${a.description}`;
      if (seen.has(k)) return false;
      seen.add(k);
      return true;
    });
    const shot = notes.filter(a => a.type === 'screenshot').pop()?.description ?? null;
    this.rows.push({
      step,
      scenario: step.split('.')[0],
      title: test.title,
      project,
      status: result.status,
      seconds: Math.round(result.duration / 100) / 10,
      failures: result.errors.map(e => plain(e.message ?? String(e.value ?? '')).split('\n').slice(0, 6).join('\n')),
      skipped: notes.filter(a => a.type === 'skipped write' || a.type === 'skipped').map(a => a.description ?? ''),
      performed: notes.filter(a => a.type === 'performed').flatMap(a => (a.description ?? '').split(', ').filter(Boolean)),
      sites: notes.filter(a => a.type === 'performed site').flatMap(a => (a.description ?? '').split(', ').filter(Boolean)),
      refusedWrites: notes.filter(a => a.type === 'refused write').flatMap(a => (a.description ?? '').split(', ').filter(Boolean)),
      answers: notes.filter(a => a.type === 'answer').map(a => a.description ?? ''),
      notes: notes.filter(a => a.type === 'note').map(a => a.description ?? ''),
      notCheckable: notes.filter(a => a.type === 'not checkable').map(a => a.description ?? ''),
      screenshot: shot,
      accessibility: rowAccessibility(notes),
    });
  }

  onEnd(result: FullResult) {
    fs.mkdirSync(env.runDir, { recursive: true });
    const file = path.join(env.runDir, 'summary.json');
    let before: { steps?: Row[] } = {};
    try {
      before = JSON.parse(fs.readFileSync(file, 'utf8'));
    } catch {
      before = {};
    }
    const played = new Set(this.rows.map(r => `${r.project}|${r.step}`));
    const steps = [...(before.steps ?? []).filter(r => !played.has(`${r.project}|${r.step}`)), ...this.rows];
    const projects = [...new Set(steps.map(r => r.project))];
    const byProject = Object.fromEntries(
      projects.map(p => {
        const rows = steps.filter(r => r.project === p);
        return [p, { passed: rows.filter(r => r.status === 'passed').length, failed: rows.filter(r => r.status === 'failed' || r.status === 'timedOut').length, skipped: rows.filter(r => r.status === 'skipped').length }];
      }),
    );
    // The build check of the global setup (run.json's webApp), so a pass count read from this file also says whether
    // the run played this tree's web app or bypassed the check with E2E_WEB_BUILD=any.
    let webApp: unknown = null;
    // The store's ages the global setup read (run.json): the estate's and the director's rows', in the reader's days,
    // and the age the run expected (null when it named none), so a pass count read from this file says how old the
    // store was (wave 7).
    let ages: { estateDays: number | null; directorDays: number | null; expectedDaysAgo: number | null } | null = null;
    try {
      const run = JSON.parse(fs.readFileSync(path.join(env.runDir, 'run.json'), 'utf8'));
      webApp = run.webApp ?? null;
      ages = { estateDays: run.estateDays ?? null, directorDays: run.directorDays ?? null, expectedDaysAgo: run.expectedDaysAgo ?? null };
    } catch {
      webApp = null;
    }
    // A global setup that stopped this invocation before its first step (env.setupStoppedFile): its projects, its
    // problems and the build check it made, so this file never reads as a run that played and failed nothing.
    let stopped: { projects?: string[]; problems?: string[]; webApp?: unknown; estateDays?: number | null; directorDays?: number | null; expectedDaysAgo?: number | null } | null = null;
    try {
      stopped = JSON.parse(fs.readFileSync(env.setupStoppedFile, 'utf8'));
    } catch {
      stopped = null;
    }
    if (stopped && webApp === null) webApp = stopped.webApp ?? null;
    if (stopped && ages === null) ages = { estateDays: stopped.estateDays ?? null, directorDays: stopped.directorDays ?? null, expectedDaysAgo: stopped.expectedDaysAgo ?? null };
    const summary = {
      run: env.runId,
      app: env.base.toString(),
      mode: env.mode,
      readOnly: env.readOnly,
      webApp,
      estateDays: ages?.estateDays ?? null,
      directorDays: ages?.directorDays ?? null,
      expectedDaysAgo: ages?.expectedDaysAgo ?? null,
      finishedOn: new Date().toISOString(),
      lastStatus: result.status,
      // Each invocation the global setup stopped before its first step, with its problems (run.mjs writes the whole
      // run's list over this one).
      stoppedInSetup: stopped ? [{ projects: stopped.projects ?? [], problems: stopped.problems ?? [], webApp: stopped.webApp ?? null }] : [],
      projects: byProject,
      passed: steps.filter(r => r.status === 'passed').length,
      failed: steps.filter(r => r.status === 'failed' || r.status === 'timedOut').length,
      skippedWrites: steps.reduce((n, r) => n + r.skipped.length, 0),
      // Rows written before this field existed have none.
      notCheckable: steps.reduce((n, r) => n + (r.notCheckable?.length ?? 0), 0),
      failedSteps: steps.filter(r => r.status === 'failed' || r.status === 'timedOut').map(r => `${r.project} ${r.step}`),
      // The step end accessibility check: whether this invocation ran it, the step ends checked, the issues found and the
      // step ends with an issue, in all and per project (lib/a11y-summary.mjs).
      accessibility: countAccessibility(steps, a11yStepEndOn(process.env.E2E_A11Y)),
      steps,
    };
    fs.writeFileSync(file, `${JSON.stringify(summary, null, 2)}\n`);
  }
}
