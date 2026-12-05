// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.SourceGraph;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

/// <summary>
/// Expands a reference through a file alias, <c>&lt;alias&gt;::&lt;path&gt;</c>, to a path anchored at the alias root.
/// </summary>
/// <remarks>
/// The alias root is relative to the configuration file that declared the alias, not to the referencing file. Used for
/// artifacts and for data files, which then decide what the path must name.
/// </remarks>
public sealed class FileArtifactAliasExpander
{
    private readonly IFileExplorer fileExplorer;

    public FileArtifactAliasExpander(IFileExplorer fileExplorer)
    {
        this.fileExplorer = fileExplorer;
    }

    public ResultWithDiagnosticBuilder<AnchoredPath> TryExpand(FileArtifactAlias alias, ArtifactAddress.AliasQualified address)
    {
        if (address.Body.Length == 0)
        {
            return new(x => x.ArtifactAliasPathMissing(address.Text, alias.Name, versionOnly: false));
        }

        if (!RelativePath.TryCreate(address.Body).IsSuccess(out var path, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        try
        {
            var root = this.fileExplorer.GetFile(alias.DeclaringConfigUri).GetParent().GetDirectory(alias.Path);

            return new(new AnchoredPath(root, path));
        }
        catch (IOException exception)
        {
            return new(x => x.ErrorOccurredReadingFile(exception.Message));
        }
    }
}
