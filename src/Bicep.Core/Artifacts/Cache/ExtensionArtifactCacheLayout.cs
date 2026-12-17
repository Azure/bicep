// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Codecs;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Extensions;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Cache;

/// <summary>
/// The layout of an extension in its cache entry, shared by OCI and local extension entries: <c>types.tgz</c> and, if the
/// extension has a binary for this machine, <c>extension.bin</c>. An extension with a V2 (HTTP) binary for this machine
/// also gets <c>extension.v2.&lt;architecture&gt;.bin</c>.
/// </summary>
public sealed class ExtensionArtifactCacheLayout
{
    private readonly IDirectoryHandle directory;

    public ExtensionArtifactCacheLayout(IDirectoryHandle directory)
    {
        this.directory = directory;
        this.TypesTgzFile = directory.GetFile("types.tgz");
        this.BinaryFile = directory.GetFile("extension.bin");
    }

    public IFileHandle TypesTgzFile { get; }

    public IFileHandle BinaryFile { get; }

    private IFileHandle GetV2BinaryFile(SupportedArchitecture architecture) => this.directory.GetFile($"extension.v2.{architecture.Name}.bin");

    /// <summary>
    /// Writes the extension's types, and this machine's binaries if the extension has binaries.
    /// </summary>
    /// <param name="reference">The extension's reference, for error messages.</param>
    /// <exception cref="InvalidOperationException">
    /// The extension has V1 binaries but neither a V1 nor a V2 binary for this machine's OS and architecture.
    /// </exception>
    public void Write(ExtensionArtifactPackage package, ArtifactReference reference)
    {
        var architecture = SupportedArchitectures.TryGetCurrent();
        var v2Binary = architecture is null ? null : package.V2Binaries.FirstOrDefault(x => x.Architecture.Name == architecture.Name);

        // Pick the binary before writing anything, so that an unsupported machine leaves no extension files behind.
        if (SelectBinary(package, reference, architecture, hasV2Binary: v2Binary is not null) is { } binary)
        {
            this.BinaryFile.Write(binary.Data);
            this.BinaryFile.MakeExecutable();
        }

        if (v2Binary is not null && architecture is not null)
        {
            var file = this.GetV2BinaryFile(architecture);
            file.Write(v2Binary.Data);
            file.MakeExecutable();
        }

        // types.tgz is written last: a local extension's entry is complete once it exists.
        this.TypesTgzFile.Write(package.Types);
    }

    /// <param name="reference">The reference the extension was restored or loaded from.</param>
    /// <param name="getV2Architectures">The architectures the extension has V2 binaries for, read from its source.</param>
    /// <param name="refreshInstruction">How the user refreshes the entry.</param>
    public ExtensionArtifact Open(ArtifactReference reference, Func<IReadOnlySet<string>> getV2Architectures, string refreshInstruction) =>
        new(
            reference,
            this.TypesTgzFile,
            new(() => this.BinaryFile.Exists() ? this.BinaryFile : null),
            new(() => this.FindV2Binary(reference, getV2Architectures, refreshInstruction)));

    private ExtensionV2Binary? FindV2Binary(ArtifactReference reference, Func<IReadOnlySet<string>> getV2Architectures, string refreshInstruction)
    {
        var architecture = SupportedArchitectures.TryGetCurrent();
        if (architecture is not null)
        {
            var file = this.GetV2BinaryFile(architecture);
            if (file.Exists())
            {
                return new(file, null);
            }
        }

        // A V1 binary for this machine runs as before, without reading the extension's source.
        if (this.BinaryFile.Exists())
        {
            return null;
        }

        var v2Architectures = getV2Architectures();
        if (v2Architectures.Count == 0)
        {
            return null;
        }

        var extension = reference.FullyQualifiedReference;
        if (architecture is null)
        {
            return Error(
                ExtensionBinaryError.UnsupportedPlatformCode,
                $"Failed to determine the system OS or architecture to execute extension \"{extension}\".");
        }

        return v2Architectures.Contains(architecture.Name)
            ? Error(
                ExtensionBinaryError.NotCachedCode,
                $"The local deploy binary of extension \"{extension}\" for architecture {architecture.Name} is not in the cache. {refreshInstruction}")
            : Error(
                ExtensionBinaryError.UnsupportedPlatformCode,
                $"The extension \"{extension}\" does not support architecture {architecture.Name}.");
    }

    private static ExtensionV2Binary Error(string code, string message) => new(null, new(code, message));

    private static ExtensionBinary? SelectBinary(
        ExtensionArtifactPackage package,
        ArtifactReference reference,
        SupportedArchitecture? architecture,
        bool hasV2Binary)
    {
        if (!package.Binaries.Any())
        {
            return null;
        }

        if (architecture is null)
        {
            throw new InvalidOperationException($"Failed to determine the system OS or architecture to execute extension \"{reference.FullyQualifiedReference}\".");
        }

        if (package.Binaries.FirstOrDefault(x => x.Architecture.Name == architecture.Name) is { } binary)
        {
            return binary;
        }

        return hasV2Binary
            ? null
            : throw new InvalidOperationException($"The extension \"{reference.FullyQualifiedReference}\" does not support architecture {architecture.Name}.");
    }
}
