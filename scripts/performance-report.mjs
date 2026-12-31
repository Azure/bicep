// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import { readFileSync } from 'node:fs';

const scenarios = {
  Compilation: 'Compilation diagnostics',
  PrettyPrint: 'Formatting',
  LanguageServer: 'Typing a document',
};

function readBenchmark(directory, scenario) {
  const path = `${directory}/results/Bicep.Tools.Benchmark.${scenario}-report-full-compressed.json`;
  try {
    const benchmarks = JSON.parse(readFileSync(path, 'utf8'))?.Benchmarks;
    if (Array.isArray(benchmarks) && benchmarks.length === 1) return benchmarks[0];
    console.warn(`Expected one benchmark in ${path}`);
  } catch (error) {
    if (error.code !== 'ENOENT' && !(error instanceof SyntaxError)) throw error;
    console.warn(`Missing or invalid benchmark report: ${path}`);
  }
}

function comparison(base, candidate, scale) {
  if (!Number.isFinite(base) || !Number.isFinite(candidate) || base <= 0 || candidate <= 0) {
    return 'Unavailable';
  }

  const delta = 100 * (candidate - base) / base;
  const change = `${delta > 0 ? '+' : ''}${delta.toFixed(1)}%`;
  const values = `${(base / scale).toFixed(2)} → ${(candidate / scale).toFixed(2)}`;
  return `${values} (${delta >= 10 ? `**${change}**` : change})`;
}

export function performanceReport(directory, releaseTag) {
  const revisions = releaseTag ? `Release ${releaseTag} → main` : 'Base → PR merge';
  const lines = [
    '### Performance',
    '',
    `${revisions}. **Increases of 10% or more** are highlighted for investigation, not gated. Short runs on shared runners can be noisy.`,
    '',
    '| Scenario | Median time (ms) | Allocated (MiB/op) |',
    '| --- | ---: | ---: |',
  ];
  for (const [scenario, label] of Object.entries(scenarios)) {
    const base = readBenchmark(`${directory}/base`, scenario);
    const candidate = readBenchmark(`${directory}/candidate`, scenario);
    if (!base?.FullName || base.FullName !== candidate?.FullName) {
      lines.push(`| ${label} | Unavailable | Unavailable |`);
      continue;
    }

    const time = comparison(base.Statistics?.Median, candidate.Statistics?.Median, 1e6);
    const memory = comparison(base.Memory?.BytesAllocatedPerOperation, candidate.Memory?.BytesAllocatedPerOperation, 1024 ** 2);
    lines.push(`| ${label} | ${time} | ${memory} |`);
  }
  return lines.join('\n');
}
