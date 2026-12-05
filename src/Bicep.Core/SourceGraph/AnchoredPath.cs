// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.IO.Abstraction;

namespace Bicep.Core.SourceGraph;

/// <summary>
/// A relative path anchored at the directory it's relative to. The caller decides whether it names a file or a directory.
/// </summary>
public sealed record AnchoredPath(IDirectoryHandle Directory, RelativePath Path)
{
    public ResultWithDiagnosticBuilder<IFileHandle> TryGetFile() => this.Directory.TryGetRelativeFile(this.Path);

    public IDirectoryHandle GetDirectory() => this.Directory.GetDirectory(this.Path);
}
