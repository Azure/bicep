# Running Benchmarks

## Performance

The [Performance workflow](../../.github/workflows/performance.yml) benchmarks compilation diagnostics, formatting, and language-server typing on the same runner:

- On pushes to `main`, it compares the latest stable GitHub release with the pushed commit and names the release tag in the summary.
- On PRs, it compares the base commit with the PR merge. For same-repository PRs other than Dependabot runs, a separate job also updates one PR comment.

The report highlights increases of at least **3% in allocated bytes** or **15% in median elapsed time or mean CPU time** per operation. These are advisory, not validation failures. Process CPU time sums work across threads during measured iterations, excluding warmup and time spent descheduled. It can exceed elapsed time. The workflow uses the same CPU diagnoser for both revisions, including older releases.

Expand the details to see elapsed time relative standard deviation (standard deviation divided by mean) and Gen 0/1/2 garbage collections per operation. High variability makes small timing differences less reliable. Check the linked run for missing measurements and confirm suspected regressions with longer local runs, especially when a PR changes the sample datasets or benchmarks themselves.

To reproduce one side of the comparison from the repository root:
```sh
dotnet run -c Release --project src/Bicep.Tools.Benchmark -p:TestingPlatformCommandLineArguments= -- --filter '*.Compilation.*' '*.PrettyPrint.*' '*.LanguageServer.*' --job Short --buildTimeout 600 --exporters json
```

## Compilation

Run the "Compilation" benchmark suite, and collect profiler data:
```sh
dotnet run --configuration Release --project src/Bicep.Tools.Benchmark -- --filter *Compilation* --profiler EP
```