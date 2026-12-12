// The first session read after a quiet spell. A store that pauses when idle (Azure SQL serverless with auto-pause, the
// demo's free offer) takes up to about a minute to resume, longer than one call's 30 seconds. Instead of an error that a
// second try would clear, the shell says the product is starting and asks again a few times.
import type { Answer } from '../data/apiClient';

export interface WakeOptions {
  /** Reads in all, the first included. */
  tries?: number;
  /** The pause between two reads. */
  pauseMs?: number;
  sleep?: (ms: number) => Promise<void>;
  /** False once the page no longer wants the answer (a refresh, or the shell went away). */
  alive?: () => boolean;
  /** Called once, when the first read failed in a way a later read may clear. */
  onWaking?: () => void;
}

// A product that did not answer in time, could not be reached or answered 5xx. A refusal (401, 403) is an answer.
export function isWakingFailure<T>(answer: Answer<T>): boolean {
  return !answer.ok && answer.failure.error.code === 'upstream_unavailable';
}

export async function readWhileWaking<T>(read: () => Promise<Answer<T>>, options: WakeOptions = {}): Promise<{ answer: Answer<T>; waited: boolean }> {
  const tries = Math.max(1, options.tries ?? 4);
  const pauseMs = options.pauseMs ?? 5_000;
  const sleep = options.sleep ?? ((ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms)));
  const alive = options.alive ?? (() => true);
  let answer = await read();
  let waited = false;
  for (let attempt = 1; attempt < tries && isWakingFailure(answer) && alive(); attempt++) {
    if (!waited) {
      waited = true;
      options.onWaking?.();
    }
    await sleep(pauseMs);
    if (!alive()) break;
    answer = await read();
  }
  return { answer, waited };
}
