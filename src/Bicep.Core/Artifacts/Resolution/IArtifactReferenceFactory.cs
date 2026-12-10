// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.References;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Resolution;

/// <summary>
/// Creates the reference that artifact reference text names. It never reads the artifact's content.
/// </summary>
public interface IArtifactReferenceFactory
{
    ResultWithDiagnosticBuilder<ArtifactReference> TryCreateModuleReference(IOUri referencingUri, string referenceText);

    ResultWithDiagnosticBuilder<ArtifactReference> TryCreateExtensionReference(IOUri referencingUri, string referenceText);

    ResultWithDiagnosticBuilder<LocalArtifactReference> TryCreateAuxiliaryFileReference(IOUri referencingUri, string referenceText);
}
