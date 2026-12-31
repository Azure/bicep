// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Diagnostics;
using Bicep.Core.Navigation;
using Bicep.Core.Syntax;
using Bicep.Core.Utils;

namespace Bicep.Core.SourceGraph;

/// <summary>
/// Extracts the artifact reference text from a <c>module</c>, <c>import</c>, <c>using</c>, <c>extends</c>, <c>test</c>
/// or <c>extension</c> declaration, including the <c>extensions</c> configuration lookup for <c>extension &lt;name&gt;</c>.
/// </summary>
public static class ArtifactReferenceExtractor
{
    public static ResultWithDiagnosticBuilder<ArtifactReferenceText> TryExtract(BicepSourceFile referencingFile, IArtifactReferenceSyntax artifactReferenceSyntax)
    {
        if (artifactReferenceSyntax is ExtensionDeclarationSyntax extensionSyntax)
        {
            return TryGetExtensionReferenceText(referencingFile, extensionSyntax);
        }

        return SyntaxHelper.TryGetForeignTemplatePath(artifactReferenceSyntax, GetPathNotSpecifiedErrorBuilder(artifactReferenceSyntax))
            .Transform(path => new ArtifactReferenceText(path));
    }

    private static DiagnosticBuilder.DiagnosticBuilderDelegate GetPathNotSpecifiedErrorBuilder(IArtifactReferenceSyntax artifactReferenceSyntax) => artifactReferenceSyntax switch
    {
        UsingDeclarationSyntax => x => x.UsingPathHasNotBeenSpecified(),
        ExtendsDeclarationSyntax => x => x.ExtendsPathHasNotBeenSpecified(),
        CompileTimeImportDeclarationSyntax => x => x.PathHasNotBeenSpecified(),
        ModuleDeclarationSyntax => x => x.ModulePathHasNotBeenSpecified(),
        TestDeclarationSyntax => x => x.PathHasNotBeenSpecified(),
        _ => throw new NotImplementedException($"Unexpected artifact reference syntax type '{artifactReferenceSyntax.GetType().Name}'."),
    };

    private static ResultWithDiagnosticBuilder<ArtifactReferenceText> TryGetExtensionReferenceText(BicepSourceFile referencingFile, ExtensionDeclarationSyntax extensionSyntax)
    {
        switch (extensionSyntax.SpecificationString)
        {
            case StringSyntax inlinedSpec:
                if (inlinedSpec.TryGetLiteralValue() is not string pathValue)
                {
                    return new(x => x.ExtensionSpecificationInterpolationUnsupported());
                }

                return new(new ArtifactReferenceText(pathValue));
            case IdentifierSyntax configSpec:
                var config = referencingFile.LoadConfiguration();
                if (!config.Extensions.TryGetExtensionSource(configSpec.IdentifierName).IsSuccess(out var extensionEntry, out var error))
                {
                    return new(error);
                }

                return ArtifactReferenceText.TryFromConfiguredExtension(extensionEntry, referencingFile.LoadFeatures());
            default:
                return new(x => x.ExpectedExtensionSpecification());
        }
    }
}
