// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Artifacts.Codecs;

namespace Bicep.Core.Artifacts.Packages;

public record ExtensionBinary(SupportedArchitecture Architecture, BinaryData Data);

/// <summary>
/// An extension's types and its binaries, one per architecture. An extension with binaries supports local deployment.
/// </summary>
/// <remarks>
/// <see cref="Binaries"/> implement the protocol named by <see cref="BinaryLayerVersion"/>. Decoding returns V1 (gRPC)
/// binaries in <see cref="Binaries"/> and V2 (HTTP) binaries in <see cref="V2Binaries"/>, because one artifact may carry both.
/// Encoding writes only <see cref="Binaries"/>.
/// </remarks>
public sealed record ExtensionArtifactPackage(BinaryData Types, ImmutableArray<ExtensionBinary> Binaries)
{
    public ExtensionBinaryLayerVersion BinaryLayerVersion { get; init; } = ExtensionBinaryLayerVersion.V1;

    public ImmutableArray<ExtensionBinary> V2Binaries { get; init; } = [];
}
