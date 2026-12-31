# Running Benchmarks

## Performance

The [Performance workflow](../../.github/workflows/performance.yml) benchmarks compilation diagnostics, formatting, and language-server typing on the same runner. The job summary compares median elapsed time and allocations per operation:

- On pushes to `main`, it compares the latest stable GitHub release with the pushed commit and names the release tag in the summary.
- On PRs, it compares the base commit with the PR merge. For same-repository PRs other than Dependabot runs, a separate job also updates one PR comment.

Increases of 10% or more are advisory, not validation failures. Check the linked run for missing measurements. Confirm suspected regressions with longer local runs, especially when a PR changes the sample datasets or benchmarks themselves.

To reproduce one side of the comparison from the repository root:
```sh
dotnet run -c Release --project src/Bicep.Tools.Benchmark -p:TestingPlatformCommandLineArguments= -- --filter '*.Compilation.*' '*.PrettyPrint.*' '*.LanguageServer.*' --job Short --buildTimeout 600 --exporters json
```

## Compilation

Run the "Compilation" benchmark suite, and collect profiler data:
```sh
dotnet run --configuration Release --project src/Bicep.Tools.Benchmark -- --filter *Compilation* --profiler EP
```