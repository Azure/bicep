// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using BenchmarkDotNet.Analysers;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Engines;
using BenchmarkDotNet.Exporters;
using BenchmarkDotNet.Loggers;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Validators;
using Bicep.Tools.Benchmark;

[assembly: Config(typeof(CpuTimeConfig))]

namespace Bicep.Tools.Benchmark;

public class CpuTimeConfig : ManualConfig
{
    public CpuTimeConfig()
    {
        AddDiagnoser(new CpuTimeDiagnoser());
    }
}

public class CpuTimeDiagnoser : IDiagnoser
{
    private TimeSpan? start;
    private TimeSpan? elapsed;

    public IEnumerable<string> Ids => ["CpuTime"];
    public IEnumerable<IExporter> Exporters => [];
    public IEnumerable<IAnalyser> Analysers => [];
    public RunMode GetRunMode(BenchmarkCase benchmarkCase) => RunMode.NoOverhead;
    public IEnumerable<ValidationError> Validate(ValidationParameters validationParameters) => [];

    public void DisplayResults(ILogger logger)
    {
    }

    public void Handle(HostSignal signal, DiagnoserActionParameters parameters)
    {
        if (signal == HostSignal.BeforeActualRun)
        {
            elapsed = null;
            start = parameters.Process.TotalProcessorTime;
        }
        else if (signal == HostSignal.AfterActualRun)
        {
            elapsed = parameters.Process.TotalProcessorTime - start;
        }
    }

    public IEnumerable<Metric> ProcessResults(DiagnoserResults results)
    {
        // TotalOperations also includes warmups and pilot iterations outside the CPU sample.
        var operations = results.Measurements
            .Where(m => m.IterationMode == IterationMode.Workload && m.IterationStage == IterationStage.Actual)
            .Sum(m => m.Operations);
        if (elapsed is { } cpu && operations > 0)
        {
            yield return new Metric(new Descriptor(), cpu.TotalMilliseconds / operations);
        }
    }

    private class Descriptor : IMetricDescriptor
    {
        public string Id => "CpuTime";
        public string DisplayName => "CPU/op";
        public string Legend => "Process CPU time per operation during measured iterations";
        public string NumberFormat => "N2";
        public UnitType UnitType => UnitType.Dimensionless;
        public string Unit => "ms";
        public bool TheGreaterTheBetter => false;
        public int PriorityInCategory => 0;
        public bool GetIsAvailable(Metric metric) => true;
    }
}
