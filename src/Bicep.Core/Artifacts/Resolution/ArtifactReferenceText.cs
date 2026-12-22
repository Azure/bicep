// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Features;
using Bicep.Core.SourceGraph;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

public readonly record struct ArtifactReferenceText(string AsWritten)
{
    private (IOUri ConfigUri, string Prefix, string Path)? ConfiguredPath { get; init; }

    public static ResultWithDiagnosticBuilder<ArtifactReferenceText> TryFromConfiguredExtension(ExtensionConfigEntry entry, IFeatureProvider features)
    {
        switch (ArtifactAddress.Parse(entry.Value))
        {
            case ArtifactAddress.Path:
                return new(FromPath("", entry.Value));
            case ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.File, Body: var path } when features.ArtifactAliasesAndRedirectsEnabled:
                if (!RelativePath.TryCreate(path).IsSuccess(out _, out var error))
                {
                    return new(error);
                }

                return new(FromPath($"{ArtifactSchemes.File}:", path));
            default:
                return new(new ArtifactReferenceText(entry.Value));
        }

        ArtifactReferenceText FromPath(string prefix, string path) => new(entry.Value)
        {
            ConfiguredPath = entry.DeclaringConfigUri is { } configUri ? (configUri, prefix, path) : null,
        };
    }

    // Only rebase configured paths for loading. Redirects match the original spelling.
    public string GetTextForResolution(IOUri referencingUri) => this.ConfiguredPath is (var configUri, var prefix, var path)
        ? prefix + configUri.Resolve(path).GetPathRelativeTo(referencingUri)
        : this.AsWritten;
}
