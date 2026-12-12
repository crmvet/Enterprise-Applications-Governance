// The first session read after the store paused: ask again while the product starts, never on a refusal.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { failureOf, type Answer } from '../data/apiClient';
import { isWakingFailure, readWhileWaking } from './sessionWake';

const ok: Answer<string> = { ok: true, value: 'me' };
const timedOut: Answer<string> = { ok: false, failure: failureOf('upstream_unavailable', 'The product did not answer within 30 seconds.') };
const refused: Answer<string> = { ok: false, failure: failureOf('not_authorized', 'No role.') };
const noSleep = () => Promise.resolve();

function reader(answers: Answer<string>[]) {
  let calls = 0;
  return { read: () => Promise.resolve(answers[Math.min(calls++, answers.length - 1)]!), calls: () => calls };
}

test('only a product that did not answer counts as waking', () => {
  assert.equal(isWakingFailure(timedOut), true);
  assert.equal(isWakingFailure(refused), false);
  assert.equal(isWakingFailure(ok), false);
});

test('a first answer is taken as it is, and nothing says the product is starting', async () => {
  const r = reader([ok]);
  let waking = 0;
  const result = await readWhileWaking(r.read, { sleep: noSleep, onWaking: () => waking++ });
  assert.deepEqual(result, { answer: ok, waited: false });
  assert.equal(r.calls(), 1);
  assert.equal(waking, 0);
});

test('a timeout is asked again until the product answers, and the page hears once that it is starting', async () => {
  const r = reader([timedOut, timedOut, ok]);
  let waking = 0;
  const pauses: number[] = [];
  const result = await readWhileWaking(r.read, { pauseMs: 5_000, sleep: ms => { pauses.push(ms); return Promise.resolve(); }, onWaking: () => waking++ });
  assert.deepEqual(result, { answer: ok, waited: true });
  assert.equal(r.calls(), 3);
  assert.equal(waking, 1);
  assert.deepEqual(pauses, [5_000, 5_000]);
});

test('the reads stop at the limit and the last failure is shown', async () => {
  const r = reader([timedOut]);
  const result = await readWhileWaking(r.read, { tries: 4, sleep: noSleep });
  assert.equal(result.waited, true);
  assert.equal(result.answer, timedOut);
  assert.equal(r.calls(), 4);
});

test('a refusal is never asked again', async () => {
  const r = reader([refused, ok]);
  const result = await readWhileWaking(r.read, { sleep: noSleep });
  assert.deepEqual(result, { answer: refused, waited: false });
  assert.equal(r.calls(), 1);
});

test('a page that no longer wants the answer stops the reads', async () => {
  const r = reader([timedOut, ok]);
  let live = true;
  const result = await readWhileWaking(r.read, { sleep: () => { live = false; return Promise.resolve(); }, alive: () => live });
  assert.equal(result.answer, timedOut);
  assert.equal(r.calls(), 1);
});
