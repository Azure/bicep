// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Text;

namespace Bicep.Core.Artifacts.Redirects;

// Span is the reference's path string, or the start of the file for an implicit extension.
public sealed record RedirectedReference(TextSpan Span, ArtifactRedirect Redirect);
