// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.LegacyModuleAliasMocks;

/// <summary>
/// Redirects <c>br/&lt;alias&gt;:</c> module references whose alias is configured in <c>moduleAliasesMock</c> to local files.
/// </summary>
/// <remarks>
/// All <c>moduleAliasesMock</c> behavior is isolated here so the feature can be deleted without touching shared code
/// (an architecture test enforces this). To delete it, remove:
/// <list type="bullet">
///   <item>the <c>LegacyModuleAliasMocks</c> folders in product code and tests;</item>
///   <item>the rule registration in <see cref="RedirectingArtifactResolver"/>;</item>
///   <item>the call in the CLI <c>publish</c> command, which keeps rejecting mocked aliases as publish targets;</item>
///   <item>the <c>ModuleAliasesMock</c> configuration property and its bind/<c>With</c>/<c>WriteTo</c> code;</item>
///   <item>the <c>moduleAliasesMock</c> placeholder in the built-in <c>bicepconfig.json</c> and in the schema;</item>
///   <item>diagnostic methods that become unused (their BCP codes stay reserved).</item>
/// </list>
/// </remarks>
public sealed class ModuleAliasMockRule : ArtifactRedirectRule
{
    private readonly IFileExplorer fileExplorer;
    private readonly IBicepConfigurationManager configurationManager;

    public ModuleAliasMockRule(IFileExplorer fileExplorer, IBicepConfigurationManager configurationManager)
    {
        this.fileExplorer = fileExplorer;
        this.configurationManager = configurationManager;
    }

    /// <summary>
    /// Redirects a <c>br/&lt;alias&gt;:</c> reference through <c>moduleAliasesMock</c>.
    /// Returns <c>null</c> if no mock is configured for the alias, in which case the reference is resolved normally.
    /// </summary>
    public override ResultWithDiagnosticBuilder<ArtifactReference>? TryRedirect(IOUri referencingUri, ArtifactType artifactType, ArtifactAddress address)
    {
        if (address is not ArtifactAddress.SchemeAndAliasQualified { Scheme: ArtifactSchemes.Br, Alias: var aliasName, Body: var unqualifiedReference })
        {
            return null;
        }

        var configuration = this.configurationManager.GetEffectiveConfiguration(referencingUri);
        if (!configuration.ModuleAliasesMock.TryGetOciArtifactModuleAliasMock(aliasName).IsSuccess(out var mockAlias, out _))
        {
            return null;
        }

        if (artifactType != ArtifactType.Module)
        {
            return new(x => x.OciArtifactModuleAliasMapToFilePathOnlySupportsModules(aliasName));
        }

        if (mockAlias.DeclaringConfigUri is not { } declaringConfigUri)
        {
            return new(x => x.ConfigurationFileNotFound("OciModuleAliasesMock"));
        }

        if (mockAlias.MapToFilePath is not { } mapToFilePath)
        {
            return new(x => x.InvalidOciArtifactModuleAliasRegistryNullOrUndefined(aliasName, declaringConfigUri));
        }

        // A relative mapToFilePath is resolved against the file that declared it, which may be a base configuration.
        if (!TryCreateReference(mapToFilePath, declaringConfigUri, unqualifiedReference, this.fileExplorer, aliasName).IsSuccess(out var mockedReference, out var failureBuilder))
        {
            return new(failureBuilder);
        }

        return new(mockedReference);
    }

    /// <summary>
    /// Extracts the module path from an unqualified reference by removing any tag or digest suffix.
    /// </summary>
    public static string ExtractModulePath(string unqualifiedReference)
    {
        var digestIndex = unqualifiedReference.IndexOf('@');
        if (digestIndex >= 0)
        {
            return unqualifiedReference[..digestIndex];
        }

        var tagIndex = unqualifiedReference.LastIndexOf(':');
        if (tagIndex >= 0)
        {
            return unqualifiedReference[..tagIndex];
        }

        return unqualifiedReference;
    }

    /// <summary>
    /// Creates a reference to <c>&lt;mapToFilePath&gt;/&lt;module path&gt;.bicep</c>, where <paramref name="mapToFilePath"/>
    /// (relative; binding rejects absolute paths) is resolved against <paramref name="configFileUri"/>.
    /// </summary>
    public static ResultWithDiagnosticBuilder<LocalArtifactReference> TryCreateReference(
        string mapToFilePath,
        IOUri configFileUri,
        string unqualifiedReference,
        IFileExplorer fileExplorer,
        string? aliasName = null)
    {
        var modulePath = ExtractModulePath(unqualifiedReference);

        if (string.IsNullOrEmpty(modulePath))
        {
            return new(x => x.ModulePathHasNotBeenSpecified());
        }

        foreach (var segment in modulePath.Split('/'))
        {
            if (!OciArtifactReferenceFacts.IsOciNamespaceSegment(segment))
            {
                return new(x => x.InvalidOciArtifactReferenceInvalidPathSegment(aliasName, unqualifiedReference, segment));
            }
        }

        // Ensure the mapToFilePath path ends with '/' so it's treated as a directory.
        var directoryPath = mapToFilePath.EndsWith('/') || mapToFilePath.EndsWith('\\')
             ? mapToFilePath
             : mapToFilePath + "/";

        var baseUri = configFileUri.Resolve(directoryPath);
        var moduleFileUri = baseUri.Resolve(modulePath + ".bicep");

        // Diagnostics show the module path as an OCI reference without a registry, tag or digest.
        return new(new LocalArtifactReference(ArtifactType.Module, fileExplorer.GetFile(moduleFileUri), $"{ArtifactSchemes.Br}:{modulePath}"));
    }
}
