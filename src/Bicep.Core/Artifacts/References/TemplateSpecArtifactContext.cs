// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.References;

/// <summary>
/// The settings used to reach a Template Spec.
/// </summary>
public sealed record TemplateSpecArtifactContext(CloudConfiguration Cloud, IDirectoryHandle CacheRootDirectory)
    : RemoteArtifactContext(Cloud, CacheRootDirectory)
{
    public static TemplateSpecArtifactContext Create(BicepConfiguration configuration, IDirectoryHandle cacheRootDirectory) =>
        new(configuration.Cloud, cacheRootDirectory);
}
