// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.References;

namespace Bicep.Core.Artifacts.Resolution;

public readonly record struct ArtifactResolution<TReference>(TReference Reference, ArtifactRedirect? Redirect)
    where TReference : ArtifactReference;
