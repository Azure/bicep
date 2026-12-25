// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

// Deterministic guards for .github/workflows/docs-label.md.
//   decide: chooses whether the agent runs (label | advisory | skip) without AI cost.
//   verify: rechecks the agent's requested outputs against the live PR before any write.

import { existsSync } from 'node:fs';
import { appendFile, readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

export const DOCS_NEEDED = '📘 Docs Needed';
export const DOCS_NOT_NEEDED = '📘 Docs Not Needed';
export const DOCS_LABELS = [DOCS_NEEDED, DOCS_NOT_NEEDED, '📘 Docs In Progress', '📘 Docs Completed'];
export const EXEMPT_LABELS = ['dependencies'];
// gh-aw's add_comment handler writes this caller marker; it disables the plain workflow-id marker for comments.
export const ADVISORY_MARKER = '<!-- gh-aw-workflow-call-id: Azure/bicep/docs-label -->';
const BASE_BRANCH = 'main';

const labelNames = pr => (pr.labels ?? []).map(label => (typeof label === 'string' ? label : label.name));

export function decideMode(pr, comments) {
  const labels = labelNames(pr);
  if (pr.state !== 'open') return { mode: 'skip', reason: 'PR is not open.' };
  if (pr.draft) return { mode: 'skip', reason: 'PR is a draft.' };
  if (pr.base?.ref !== BASE_BRANCH) return { mode: 'skip', reason: `PR does not target ${BASE_BRANCH}.` };

  const exempt = labels.find(label => EXEMPT_LABELS.includes(label));
  if (exempt) return { mode: 'skip', reason: `PR has the exempt label '${exempt}'.` };

  const docsLabels = labels.filter(label => DOCS_LABELS.includes(label));
  if (docsLabels.length === 0) return { mode: 'label', reason: 'PR has no documentation label.' };

  if (docsLabels.length === 1 && docsLabels[0] === DOCS_NOT_NEEDED) {
    // Only bot-authored comments count, so a person pasting the marker can't suppress the advisory.
    if (comments.some(comment => comment.user?.type === 'Bot' && comment.body?.includes(ADVISORY_MARKER))) {
      return { mode: 'skip', reason: 'An advisory comment was already posted on this PR.' };
    }
    return { mode: 'advisory', reason: `PR is labeled '${DOCS_NOT_NEEDED}'.` };
  }

  return { mode: 'skip', reason: `PR already has '${docsLabels.join("', '")}'.` };
}

export function verifyOutput(output, pr, prNumber, { comments = [], expectedHeadSha = '' } = {}) {
  const errors = [];
  if (!Array.isArray(output?.items)) return ['Agent output has no items array.'];

  const labelItems = output.items.filter(item => item.type === 'add_labels');
  const commentItems = output.items.filter(item => item.type === 'add_comment');
  if (labelItems.length === 0 && commentItems.length === 0) return errors;

  const targets = item => Number(item.item_number ?? item.pull_request_number ?? item.issue_number);
  for (const item of [...labelItems, ...commentItems]) {
    if (targets(item) !== prNumber) errors.push(`${item.type} targets #${targets(item)}, expected #${prNumber}.`);
  }
  if (labelItems.length > 0 && commentItems.length > 0) errors.push('Agent requested both a label and a comment.');
  if (labelItems.length > 1 || commentItems.length > 1) errors.push('Agent requested more than one write.');

  // decide records the head SHA it saw; refuse when it is missing or the PR moved since then.
  if (!expectedHeadSha) {
    errors.push('No classified head SHA was provided; refusing to write.');
  } else if (pr.head?.sha !== expectedHeadSha) {
    errors.push(`PR head moved from ${expectedHeadSha} to ${pr.head?.sha}; refusing a stale result.`);
  }

  const { mode, reason } = decideMode(pr, comments);
  if (labelItems.length > 0) {
    const labels = labelNames({ labels: labelItems[0].labels });
    if (labels.length !== 1 || ![DOCS_NEEDED, DOCS_NOT_NEEDED].includes(labels[0])) {
      errors.push(`Unexpected labels requested: ${JSON.stringify(labels)}.`);
    }
    if (mode !== 'label') errors.push(`Refusing to label: ${reason}`);
  }
  if (commentItems.length > 0 && mode !== 'advisory') errors.push(`Refusing to comment: ${reason}`);
  return errors;
}

async function github(path) {
  const response = await fetch(`https://api.github.com/repos/${process.env.GITHUB_REPOSITORY}${path}`, {
    headers: {
      Accept: 'application/vnd.github+json',
      Authorization: `Bearer ${process.env.GH_TOKEN}`,
      'X-GitHub-Api-Version': '2022-11-28',
    },
  });
  if (!response.ok) throw new Error(`GET ${path} failed: ${response.status} ${await response.text()}`);
  return response.json();
}

async function listComments(prNumber) {
  const comments = [];
  for (let page = 1; ; page++) {
    const batch = await github(`/issues/${prNumber}/comments?per_page=100&page=${page}`);
    comments.push(...batch);
    if (batch.length < 100) return comments;
  }
}

function parsePrNumber(value) {
  if (!/^[1-9]\d*$/.test(String(value ?? ''))) throw new Error(`Invalid PR number: '${value}'.`);
  return Number(value);
}

async function main(command) {
  const prNumber = parsePrNumber(process.env.PR_NUMBER);
  const pr = await github(`/pulls/${prNumber}`);

  if (command === 'decide') {
    const { mode, reason } = decideMode(pr, await listComments(prNumber));
    console.log(`PR #${prNumber}: mode=${mode} (${reason})`);
    await appendFile(process.env.GITHUB_OUTPUT, `mode=${mode}\nhead_sha=${pr.head.sha}\n`);
    await appendFile(process.env.GITHUB_STEP_SUMMARY, `Docs labeler for PR #${prNumber}: **${mode}**. ${reason}\n`);
    return;
  }

  if (command === 'verify') {
    const outputPath = process.env.GH_AW_AGENT_OUTPUT || '/tmp/gh-aw/agent_output.json';
    const output = existsSync(outputPath) ? JSON.parse(await readFile(outputPath, 'utf8')) : { items: [] };
    const wantsComment = Array.isArray(output?.items) && output.items.some(item => item.type === 'add_comment');
    const comments = wantsComment ? await listComments(prNumber) : [];
    const errors = verifyOutput(output, pr, prNumber, { comments, expectedHeadSha: process.env.EXPECTED_HEAD_SHA });
    if (errors.length > 0) {
      for (const error of errors) console.log(`::error::${error}`);
      process.exitCode = 1;
    } else {
      console.log(`PR #${prNumber}: requested outputs are allowed.`);
    }
    return;
  }

  throw new Error(`Unknown command '${command}'. Expected 'decide' or 'verify'.`);
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) {
  main(process.argv[2]).catch(error => {
    console.log(`::error::${error.message}`);
    process.exitCode = 1;
  });
}
