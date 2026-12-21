// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import assert from 'node:assert/strict';
import test from 'node:test';
import { ADVISORY_MARKER, DOCS_NEEDED, DOCS_NOT_NEEDED, decideMode, verifyOutput } from './docs-labeler.mjs';

const pullRequest = overrides => ({ state: 'open', draft: false, base: { ref: 'main' }, labels: [], ...overrides });
const withLabels = (...names) => pullRequest({ labels: names.map(name => ({ name })) });
const label = (name, item_number = 42) => ({ type: 'add_labels', labels: [name], item_number });
const comment = (item_number = 42) => ({ type: 'add_comment', body: 'Docs may be needed.', item_number });

test('labels open, ready PRs targeting main that have no documentation label', () => {
  assert.equal(decideMode(pullRequest(), []).mode, 'label');
});

test('skips closed, draft, non-main, and dependency PRs', () => {
  for (const pr of [
    pullRequest({ state: 'closed' }),
    pullRequest({ draft: true }),
    pullRequest({ base: { ref: 'release' } }),
    withLabels('dependencies'),
  ]) {
    assert.equal(decideMode(pr, []).mode, 'skip');
  }
});

test('preserves human documentation decisions other than a lone Docs Not Needed', () => {
  for (const labels of [
    [DOCS_NEEDED], ['📘 Docs In Progress'], ['📘 Docs Completed'], [DOCS_NOT_NEEDED, DOCS_NEEDED],
  ]) {
    assert.equal(decideMode(withLabels(...labels), []).mode, 'skip');
  }
});

test('advises once on PRs labeled Docs Not Needed', () => {
  const pr = withLabels(DOCS_NOT_NEEDED);
  const body = `<!-- ${ADVISORY_MARKER} -->\nDocs may be needed.`;
  assert.equal(decideMode(pr, [{ body: 'Looks good', user: { type: 'User' } }]).mode, 'advisory');
  assert.equal(decideMode(pr, [{ body, user: { type: 'Bot' } }]).mode, 'skip');
  assert.equal(decideMode(pr, [{ body, user: { type: 'User' } }]).mode, 'advisory');
});

test('allows no-op output and a single documentation label in label mode', () => {
  assert.deepEqual(verifyOutput({ items: [] }, pullRequest(), 42), []);
  assert.deepEqual(verifyOutput({ items: [{ type: 'noop', message: 'Uncertain' }] }, pullRequest(), 42), []);
  assert.deepEqual(verifyOutput({ items: [label(DOCS_NEEDED)] }, pullRequest(), 42), []);
  assert.deepEqual(verifyOutput({ items: [label(DOCS_NOT_NEEDED)] }, pullRequest(), 42), []);
});

test('allows one advisory comment only while the PR is labeled Docs Not Needed', () => {
  assert.deepEqual(verifyOutput({ items: [comment()] }, withLabels(DOCS_NOT_NEEDED), 42), []);
  assert.match(verifyOutput({ items: [comment()] }, pullRequest(), 42).join(), /Refusing to comment/);
});

test('rejects writes to other PRs, extra writes, and labels outside the allowed set', () => {
  const cases = [
    [[label(DOCS_NEEDED, 7)], /targets #7/],
    [[label(DOCS_NEEDED), label(DOCS_NOT_NEEDED)], /more than one write/],
    [[label(DOCS_NEEDED), comment()], /both a label and a comment/],
    [[label('📘 Docs Completed')], /Unexpected labels/],
    [[{ type: 'add_labels', labels: [DOCS_NEEDED, DOCS_NOT_NEEDED], item_number: 42 }], /Unexpected labels/],
  ];
  for (const [items, expected] of cases) {
    assert.match(verifyOutput({ items }, pullRequest(), 42).join(), expected);
  }
  assert.match(verifyOutput({}, pullRequest(), 42).join(), /no items array/);
});

test('refuses to label when the live PR changed after the agent started', () => {
  for (const pr of [withLabels(DOCS_NOT_NEEDED), pullRequest({ state: 'closed' }), pullRequest({ draft: true })]) {
    assert.match(verifyOutput({ items: [label(DOCS_NEEDED)] }, pr, 42).join(), /Refusing to label/);
  }
});
