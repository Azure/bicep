// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.IO.Abstraction;

namespace Bicep.Core.SourceGraph;

/// <summary>
/// A relative path anchored at the directory it's relative to. The caller decides whether it names a file or a directory.
/// </summary>
/// <param name="Path">The path relative to <paramref name="Directory"/>, or <c>null</c> for the directory itself.</param>
public sealed record AnchoredPath(IDirectoryHandle Directory, RelativePath? Path)
{
    public ResultWithDiagnosticBuilder<IFileHandle> TryGetFile() => this.Path is { } path
        ? this.Directory.TryGetRelativeFile(path)
        : new(x => x.FoundDirectoryInsteadOfFile(this.Directory.Uri.ToString()));

    public IDirectoryHandle GetDirectory() => this.Path is { } path ? this.Directory.GetDirectory(path) : this.Directory;
}
