// useLabels' loaded (wave 9, W9-02): false while the read is out, true after an ok or a failed answer. The web tests run
// with no renderer, so the hook's state comes from labelsRead, which it calls.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { labelsRead } from './labels';

test('a labels read is not loaded while it is out, and loaded after an ok or a failed answer', () => {
  assert.deepEqual(labelsRead({ status: 'loading' }), { loaded: false, failed: false });
  const ok = { status: 'done', envelope: { ok: true, data: { rows: [] } } } as unknown as Parameters<typeof labelsRead>[0];
  assert.deepEqual(labelsRead(ok), { loaded: true, failed: false });
  const failed = { status: 'done', envelope: { ok: false, error: { code: 'internal', message: 'down' } } } as unknown as Parameters<typeof labelsRead>[0];
  assert.deepEqual(labelsRead(failed), { loaded: true, failed: true });
});
