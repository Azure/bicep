# Running Benchmarks

## PR performance

The [PR workflow](../../.github/workflows/performance.yml) runs compilation diagnostics, formatting, and language-server typing on the base commit and PR merge on the same runner. The [reporting workflow](../../.github/workflows/performance-comment.yml) updates one PR comment with median elapsed time and allocations per operation. It runs from the default branch, so comments start once that workflow is on `main`.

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