// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.References;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts;

/// <summary>
/// Why local deploy can't run an extension's V2 (HTTP) binary on this machine.
/// </summary>
/// <param name="Code">A stable error code that local deploy reports when the extension is used.</param>
public sealed record ExtensionBinaryError(string Code, string Message)
{
    public const string UnsupportedPlatformCode = "UnsupportedExtensionPlatform";

    public const string NotCachedCode = "ExtensionBinaryNotCached";
}

/// <summary>
/// An extension's V2 (HTTP) binary for this machine, or the reason it can't be run.
/// </summary>
public sealed record ExtensionV2Binary(IFileHandle? File, ExtensionBinaryError? Error);

/// <summary>
/// An extension as the compiler and local deploy use it: its types, and the binary local deploy runs if it has one for
/// this machine.
/// </summary>
public sealed class ExtensionArtifact : Artifact
{
    private readonly Lazy<IFileHandle?> lazyBinary;
    private readonly Lazy<ExtensionV2Binary?> lazyV2Binary;

    /// <param name="binary">This machine's binary, if the extension has one. It is only looked up when local deploy asks for it.</param>
    /// <param name="v2Binary">
    /// This machine's V2 binary or the reason it can't be run, or <see langword="null"/> if local deploy should use the
    /// V1 binary or the extension has no V2 binaries. It is only looked up when local deploy asks for it.
    /// </param>
    public ExtensionArtifact(ArtifactReference reference, IFileHandle types, Lazy<IFileHandle?> binary, Lazy<ExtensionV2Binary?>? v2Binary = null)
        : base(reference)
    {
        this.Types = types;
        this.lazyBinary = binary;
        this.lazyV2Binary = v2Binary ?? new(() => null);
    }

    public IFileHandle Types { get; }

    /// <summary>
    /// This machine's V1 (gRPC) binary, if the extension has one.
    /// </summary>
    public IFileHandle? Binary => this.lazyBinary.Value;

    /// <summary>
    /// This machine's V2 (HTTP) binary or the reason it can't be run, or <see langword="null"/> if local deploy should
    /// use the V1 binary or the extension has no V2 binaries.
    /// </summary>
    public ExtensionV2Binary? V2Binary => this.lazyV2Binary.Value;
}
