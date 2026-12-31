// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Redirects;

namespace Bicep.Core.SourceGraph;

public readonly record struct AuxiliaryFileLoadResult(AuxiliaryFile File, ArtifactRedirect? Redirect);
