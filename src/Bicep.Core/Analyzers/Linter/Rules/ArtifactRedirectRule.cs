// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Semantics;

namespace Bicep.Core.Analyzers.Linter.Rules;

public sealed class ArtifactRedirectRule : LinterRuleBase
{
    public new const string Code = "artifact-redirect";

    public ArtifactRedirectRule() : base(
        code: Code,
        description: CoreResources.ArtifactRedirectRule_Description,
        LinterRuleCategory.Security)
    { }

    public override string FormatMessage(params object[] values) =>
        string.Format(CoreResources.ArtifactRedirectRule_MessageFormat, values);

    public override IEnumerable<IDiagnostic> AnalyzeInternal(SemanticModel model, DiagnosticLevel diagnosticLevel)
    {
        if (!model.Features.ArtifactAliasesAndRedirectsEnabled)
        {
            return [];
        }

        var fileUri = model.SourceFile.FileHandle.Uri;

        // Reported on every redirected reference, so that each can be suppressed on its own.
        return model.RedirectedReferences.Select(x => CreateDiagnosticForSpan(
                diagnosticLevel,
                x.Span,
                x.Redirect.SourceText,
                x.Redirect.TargetUri.GetPathRelativeTo(fileUri),
                x.Redirect.MatchedKey,
                x.Redirect.DeclaringConfigUri.GetPathRelativeTo(fileUri)));
    }
}
