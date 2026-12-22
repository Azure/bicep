// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Diagnostics;

namespace Bicep.Core.Configuration;

/// <summary>
/// The <c>artifacts</c> configuration section.
/// </summary>
public interface IBicepArtifactsConfiguration
{
    /// <summary>
    /// True if a configuration file sets the <c>artifacts</c> property.
    /// </summary>
    bool IsDeclared { get; }

    /// <summary>
    /// Returns the artifact alias named <paramref name="aliasName"/>: an entry of <c>artifacts.aliases</c>, or a predefined alias.
    /// Fails if the alias doesn't exist or its definition is invalid.
    /// </summary>
    ResultWithDiagnosticBuilder<ArtifactAlias> TryGetAlias(string aliasName);

    /// <summary>
    /// Invalid keys are left out and recorded in <see cref="ArtifactRedirectTable.Errors"/>, so the other entries still apply.
    /// An invalid target is only reported when its key is selected.
    /// </summary>
    ArtifactRedirectTable GetRedirects();
}
