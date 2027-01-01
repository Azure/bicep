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

function comparison(base, candidate, scale, threshold) {
  if (!Number.isFinite(base) || !Number.isFinite(candidate) || base < 0 || candidate < 0) {
    return 'Unavailable';
  }

  const values = `${(base / scale).toFixed(2)} → ${(candidate / scale).toFixed(2)}`;
  if (base === 0) return values;
  const delta = 100 * (candidate - base) / base;
  const change = `${delta > 0 ? '+' : ''}${delta.toFixed(1)}%`;
  return `${values} (${delta >= threshold ? `**${change}**` : change})`;
}

function cpuTime(benchmark) {
  return benchmark.Metrics?.find(metric => metric.Descriptor.Id === 'CpuTime')?.Value;
}

function variability({ Statistics: stats }) {
  if (!(stats?.Mean > 0) || !Number.isFinite(stats.StandardDeviation)) return 'Unavailable';
  return `${(100 * stats.StandardDeviation / stats.Mean).toFixed(1)}%`;
}

function collections({ Memory: memory }) {
  if (!(memory?.TotalOperations > 0)) return 'Unavailable';
  return [0, 1, 2].map(gen => {
    const count = memory[`Gen${gen}Collections`];
    return Number.isFinite(count) ? Number((count / memory.TotalOperations).toFixed(2)) : 'n/a';
  }).join(' / ');
}

export function performanceReport(directory, releaseTag) {
  const revisions = releaseTag ? `Release ${releaseTag} → main` : 'Base → PR merge';
  const lines = [
    '### Performance',
    '',
    `${revisions}. Bold increases are advisory: 3% or more for allocations, 15% or more for elapsed or CPU time.`,
    '',
    '| Scenario | Median elapsed (ms/op) | Mean CPU (ms/op) | Allocated (MiB/op) |',
    '| --- | ---: | ---: | ---: |',
  ];
  const details = [
    '',
    '<details><summary>Timing variability and garbage collections</summary>',
    '',
    '| Scenario | Elapsed time RSD | GC collections/op (Gen 0 / 1 / 2) |',
    '| --- | ---: | ---: |',
  ];
  for (const [scenario, label] of Object.entries(scenarios)) {
    const base = readBenchmark(`${directory}/base`, scenario);
    const candidate = readBenchmark(`${directory}/candidate`, scenario);
    if (!base?.FullName || base.FullName !== candidate?.FullName) {
      lines.push(`| ${label} | Unavailable | Unavailable | Unavailable |`);
      details.push(`| ${label} | Unavailable | Unavailable |`);
      continue;
    }

    const time = comparison(base.Statistics?.Median, candidate.Statistics?.Median, 1e6, 15);
    const cpu = comparison(cpuTime(base), cpuTime(candidate), 1, 15);
    const memory = comparison(base.Memory?.BytesAllocatedPerOperation, candidate.Memory?.BytesAllocatedPerOperation, 1024 ** 2, 3);
    lines.push(`| ${label} | ${time} | ${cpu} | ${memory} |`);
    details.push(`| ${label} | ${variability(base)} → ${variability(candidate)} | ${collections(base)} → ${collections(candidate)} |`);
  }
  return [...lines, ...details, '', 'RSD is the standard deviation divided by the mean. High values indicate noisy timings.', '', '</details>'].join('\n');
}
