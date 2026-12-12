// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Redirects;

public sealed record ArtifactRedirect(string SourceText, string MatchedKey, IOUri DeclaringConfigUri, IOUri TargetUri);
