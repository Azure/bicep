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
/// extension has a binary for this machine, <c>extension.bin</c>. An extension with V2 (HTTP) binaries also gets
/// <c>extension.v2.platforms</c>, listing the architectures it supports, and <c>extension.v2.&lt;architecture&gt;.bin</c>
/// for this machine.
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

    private IFileHandle V2PlatformsFile => this.directory.GetFile("extension.v2.platforms");

    private IFileHandle GetV2BinaryFile(SupportedArchitecture architecture) => this.directory.GetFile($"extension.v2.{architecture.Name}.bin");

    /// <summary>
    /// Writes the extension's types, and this machine's binaries if the extension has binaries.
    /// </summary>
    /// <param name="reference">The extension's reference, for error messages.</param>
    /// <exception cref="InvalidOperationException">The extension has V1 binaries but neither a V1 nor a V2 binary for this machine's OS and architecture.</exception>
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

        if (!package.V2Binaries.IsEmpty)
        {
            if (v2Binary is not null && architecture is not null)
            {
                var file = this.GetV2BinaryFile(architecture);
                file.Write(v2Binary.Data);
                file.MakeExecutable();
            }

            this.V2PlatformsFile.WriteAllText(string.Join('\n', package.V2Binaries.Select(x => x.Architecture.Name)));
        }

        // types.tgz is written last: a local extension's entry is complete once it exists.
        this.TypesTgzFile.Write(package.Types);
    }

    /// <param name="reference">The reference the extension was restored or loaded from.</param>
    /// <param name="hasUncachedV2Binaries">Whether the extension has V2 binaries that an older Bicep version left out of the entry.</param>
    /// <param name="refreshInstruction">How the user refreshes the entry.</param>
    public ExtensionArtifact Open(ArtifactReference reference, Func<bool> hasUncachedV2Binaries, string refreshInstruction) =>
        new(
            reference,
            this.TypesTgzFile,
            new(() => this.BinaryFile.Exists() ? this.BinaryFile : null),
            new(() => this.FindV2Binary(reference, hasUncachedV2Binaries, refreshInstruction)));

    private ExtensionV2Binary? FindV2Binary(ArtifactReference reference, Func<bool> hasUncachedV2Binaries, string refreshInstruction)
    {
        if (!this.V2PlatformsFile.Exists())
        {
            // Older Bicep versions ignore V2 binaries. Only check for them when there is nothing else to run.
            return !this.BinaryFile.Exists() && hasUncachedV2Binaries()
                ? new(null, new(ExtensionBinaryError.NotCachedCode, $"The extension \"{reference.FullyQualifiedReference}\" was cached by an older version of Bicep without its local deploy binary. {refreshInstruction}"))
                : null;
        }

        if (SupportedArchitectures.TryGetCurrent() is not { } architecture)
        {
            return new(null, new(ExtensionBinaryError.UnsupportedPlatformCode, $"Failed to determine the system OS or architecture to execute extension \"{reference.FullyQualifiedReference}\"."));
        }

        var file = this.GetV2BinaryFile(architecture);
        if (file.Exists())
        {
            return new(file, null);
        }

        if (this.V2PlatformsFile.ReadAllText().Split('\n').Contains(architecture.Name))
        {
            // The entry was written on another machine that shares this cache.
            return new(null, new(ExtensionBinaryError.NotCachedCode, $"The local deploy binary of extension \"{reference.FullyQualifiedReference}\" for architecture {architecture.Name} is missing from the cache. {refreshInstruction}"));
        }

        // A V1 binary for this machine is still usable.
        return this.BinaryFile.Exists()
            ? null
            : new(null, new(ExtensionBinaryError.UnsupportedPlatformCode, $"The extension \"{reference.FullyQualifiedReference}\" does not support architecture {architecture.Name}."));
    }

    private static ExtensionBinary? SelectBinary(ExtensionArtifactPackage package, ArtifactReference reference, SupportedArchitecture? architecture, bool hasV2Binary)
    {
        if (!package.Binaries.Any())
        {
            return null;
        }

        if (architecture is null)
        {
            throw new InvalidOperationException($"Failed to determine the system OS or architecture to execute extension \"{reference.FullyQualifiedReference}\".");
        }

        return package.Binaries.FirstOrDefault(x => x.Architecture.Name == architecture.Name) ??
            (hasV2Binary ? null : throw new InvalidOperationException($"The extension \"{reference.FullyQualifiedReference}\" does not support architecture {architecture.Name}."));
    }
}
