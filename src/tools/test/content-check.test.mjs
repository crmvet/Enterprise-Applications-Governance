// content-check.test.mjs: the content check's own tests. Each test copies content/ to the system temporary folder,
// drops any file whose first line is the source pointers line (found by that line, never by a name, so the same tests
// run on every copy of src/), plants fictional files and runs the check on the copy.
// No packages. Run from src/: node --test tools/test/content-check.test.mjs (tools/ci.mjs runs it in its "content" check).
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { test } from 'node:test';
import { SRC, isBinary, walk } from '../lib/files.mjs';

const CHECK = path.join(SRC, 'tools', 'content-check.mjs');
const SEED = path.join(SRC, 'config', 'presets', 'balanced', 'guideline.json');
const MARK = '<!-- content-check: source pointers -->';
const CLAIM = 'The product stores every row.';

// A copy of content/ without a source pointers file, removed when the test ends.
function contentCopy(t) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'content-check-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  fs.cpSync(path.join(SRC, 'content'), root, { recursive: true });
  for (const { full, rel } of [...walk(root)]) {
    const buf = fs.readFileSync(full);
    if (!isBinary(rel, buf) && buf.toString('utf8').split(/\r?\n/, 1)[0].trim() === MARK) fs.rmSync(full);
  }
  return root;
}

function plant(root, rel, lines) {
  fs.writeFileSync(path.join(root, ...rel.split('/')), lines.join('\n') + '\n');
}

function runCheck(root, ...flags) {
  const r = spawnSync(process.execPath, [CHECK, '--root', root, '--seed', SEED, ...flags], { encoding: 'utf8' });
  return { code: r.status, out: `${r.stdout}${r.stderr}` };
}

// A fictional source pointers file: the line, a claim the hygiene checks would catch elsewhere, and one anchor row.
function pointersFile(anchor) {
  return [MARK, '# Fictional source pointers', '', CLAIM, '',
    '| Marker | File | Anchor | Change |', '|---|---|---|---|',
    `| WORKING DEFAULT (open design question 1) | \`playbook/README.md\` | \`${anchor}\` | A fictional change |`];
}

test('with --no-sources, a copy without the source pointers file is clean', t => {
  const r = runCheck(contentCopy(t), '--no-sources');
  assert.equal(r.code, 0, r.out);
  assert.match(r.out, /Content check: clean\./);
  assert.match(r.out, /no source pointers file \(--no-sources\), anchors not checked/);
});

test('with --no-sources, a file that starts with the source pointers line fails, and none of its checks is skipped', t => {
  const root = contentCopy(t);
  plant(root, 'notes.md', [MARK, '# Notes', '', CLAIM]);
  const r = runCheck(root, '--no-sources');
  assert.equal(r.code, 1, r.out);
  assert.match(r.out, /notes\.md: carries the line/);
  assert.match(r.out, /notes\.md:4: a present-tense product claim/);
});

test('with --no-sources, the source pointers line on a later line fails too', t => {
  const root = contentCopy(t);
  plant(root, 'notes.md', ['# Notes', '', MARK, '', 'Fictional notes.']);
  const r = runCheck(root, '--no-sources');
  assert.equal(r.code, 1, r.out);
  assert.match(r.out, /notes\.md: carries the line/);
});

test('with --no-sources, prose that quotes the line inside a sentence passes', t => {
  const root = contentCopy(t);
  plant(root, 'notes.md', ['# Notes', '', `A maintainers' copy marks one file with \`${MARK}\` on its first line.`]);
  const r = runCheck(root, '--no-sources');
  assert.equal(r.code, 0, r.out);
});

test('without the flag, the one marked file is skipped by the hygiene checks and its anchor rows are checked', t => {
  const root = contentCopy(t);
  const first = fs.readFileSync(path.join(root, 'playbook', 'README.md'), 'utf8').split(/\r?\n/, 1)[0];
  plant(root, 'notes.md', pointersFile(first));
  let r = runCheck(root);
  assert.equal(r.code, 0, r.out);
  assert.match(r.out, /1 working default anchors/);
  plant(root, 'notes.md', pointersFile('Fictional text that no chapter holds'));
  r = runCheck(root);
  assert.equal(r.code, 1, r.out);
  assert.match(r.out, /anchor text not found/);
});

test('without the flag, two marked files fail', t => {
  const root = contentCopy(t);
  plant(root, 'notes.md', [MARK, '# Notes']);
  plant(root, 'more-notes.md', [MARK, '# More notes']);
  const r = runCheck(root);
  assert.equal(r.code, 1, r.out);
  assert.match(r.out, /more than one file starts with/);
});

test('without the flag, a copy with no marked file fails and names --no-sources', t => {
  const r = runCheck(contentCopy(t));
  assert.equal(r.code, 1, r.out);
  assert.match(r.out, /use --no-sources/);
});
