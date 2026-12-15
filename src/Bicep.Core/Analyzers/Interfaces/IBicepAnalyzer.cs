// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;

namespace Bicep.Core.Analyzers.Interfaces
{
    public interface IBicepAnalyzer
    {
        IEnumerable<IBicepAnalyzerRule> GetRuleSet();
        Task PrepareAsync(SourceFileGrouping sourceFileGrouping);
        IEnumerable<IDiagnostic> Analyze(SemanticModel model);
    }
}
