// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json;
using Bicep.Core.AzureApi;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration;

/// <summary>
/// Loads configuration chains and caches them. Loading runs in steps: locate the leaf file, read each file (parsed files are cached),
/// follow "extends" (<see cref="ConfigurationChainResolver"/>), merge (<see cref="ConfigurationMerger"/>), bind, and check cloud trust.
/// No step throws for bad input; each problem becomes a diagnostic on the file that caused it.
/// </summary>
public class BicepConfigurationManager : IBicepConfigurationManager
{
    /// <param name="Chain">The loaded chain.</param>
    /// <param name="Dependencies">Every file the chain tried to read, including missing ones, so that changing, fixing or creating any of them invalidates the chain.</param>
    private sealed record ChainCacheEntry(IBicepConfigurationChain Chain, ImmutableHashSet<IOUri> Dependencies);

    private static readonly DiagnosticBuilder.DiagnosticBuilderInternal ConfigDiagnosticBuilder = DiagnosticBuilder.ForDocumentStart();

    private readonly ConcurrentDictionary<IDirectoryHandle, ResultWithDiagnostic<IFileHandle?>> configFileLookupCache = new();
    private readonly ConcurrentDictionary<IOUri, ResultWithDiagnostic<ConfigurationFile>> parsedFileCache = new();
    private readonly ConcurrentDictionary<IOUri, ChainCacheEntry> chainCache = new();
    private readonly IFileExplorer fileExplorer;
    private readonly CloudTrustPolicy cloudTrustPolicy;
    private readonly ExplicitConfigurationContext explicitConfigurationContext;

    private readonly ImmutableArray<ConfigurationDiagnostic> environmentDiagnostics;

    public BicepConfigurationManager(
        IFileExplorer fileExplorer,
        CloudTrustPolicy cloudTrustPolicy,
        ExplicitConfigurationContext explicitConfigurationContext,
        BicepEnvironmentSettings environmentSettings)
    {
        this.fileExplorer = fileExplorer;
        this.cloudTrustPolicy = cloudTrustPolicy;
        this.explicitConfigurationContext = explicitConfigurationContext;
        this.environmentDiagnostics = environmentSettings.ArtifactCacheDirectory.IsSuccess(out _, out var diagnostic) ? [] : [new(null, diagnostic)];
    }

    public IBicepConfigurationChain GetConfigurationChain(IOUri sourceFileUri) =>
        this.explicitConfigurationContext.ConfigFileUri is { } explicitConfigFileUri
            ? GetConfigurationChainForConfigFile(this.fileExplorer.GetFile(explicitConfigFileUri))
            : DiscoverConfigurationChain(sourceFileUri);

    private IBicepConfigurationChain DiscoverConfigurationChain(IOUri sourceFileUri)
    {
        if (!sourceFileUri.IsFile)
        {
            return CreateChain(BicepConfiguration.BuiltIn, [], []);
        }

        var sourceDirectory = this.fileExplorer.GetFile(sourceFileUri).GetParent();

        if (!this.configFileLookupCache.GetOrAdd(sourceDirectory, LookupConfigurationFile).IsSuccess(out var configFileHandle, out var lookupDiagnostic))
        {
            return GetFallbackChain([], new(null, lookupDiagnostic), []);
        }

        if (configFileHandle is null)
        {
            return CreateChain(BicepConfiguration.BuiltIn, [], []);
        }

        return GetConfigurationChainForConfigFile(configFileHandle);
    }

    private IBicepConfigurationChain GetConfigurationChainForConfigFile(IFileHandle leafConfigFileHandle) =>
        this.chainCache.GetOrAdd(leafConfigFileHandle.Uri, _ => LoadChain(leafConfigFileHandle)).Chain;

    public bool InvalidateFile(IOUri fileUri)
    {
        var invalidated = false;

        // Clients may report only the folder when a folder is deleted, so the URI also covers everything under it.
        // IsBaseOf compares whole path segments, so "base" covers "base/x.json" but not "base.json".
        foreach (var entry in this.chainCache)
        {
            // Only removes the entry that was checked, not one a concurrent load has just added.
            if (entry.Value.Dependencies.Any(fileUri.IsBaseOf) && this.chainCache.TryRemove(entry))
            {
                invalidated = true;
            }
        }

        // Parsed files are only read through chains, so dropping one doesn't make any returned configuration stale by itself.
        foreach (var parsedFileUri in this.parsedFileCache.Keys)
        {
            if (fileUri.IsBaseOf(parsedFileUri))
            {
                this.parsedFileCache.TryRemove(parsedFileUri, out _);
            }
        }

        // Clients don't reliably report whether a file was created or changed, so any event on a bicepconfig.json resets discovery.
        if (string.Equals(fileUri.GetFileName(), LanguageConstants.BicepConfigurationFileName, StringComparison.OrdinalIgnoreCase))
        {
            this.configFileLookupCache.Clear();
            invalidated = true;
        }
        else
        {
            // A deleted folder can be recreated without its configuration file, so forget what was found under it.
            // This doesn't count as invalidation: if the folder still exists, discovery finds the same files, and
            // chains that read files under the folder were already invalidated above.
            foreach (var directory in this.configFileLookupCache.Keys)
            {
                if (fileUri.IsBaseOf(directory.Uri))
                {
                    this.configFileLookupCache.TryRemove(directory, out _);
                }
            }
        }

        return invalidated;
    }

    public void InvalidateAll()
    {
        this.configFileLookupCache.Clear();
        this.parsedFileCache.Clear();
        this.chainCache.Clear();
    }

    /// <param name="configFileUris">The files that were read before loading stopped, so their diagnostics can be published (or cleared).</param>
    private IBicepConfigurationChain GetFallbackChain(ImmutableArray<IOUri> configFileUris, ConfigurationDiagnostic cause, ImmutableArray<ConfigurationDiagnostic> warnings) =>
        CreateChain(BicepConfiguration.BuiltIn, configFileUris, [cause with { CausedFallback = true }, .. warnings]);

    private IBicepConfigurationChain CreateChain(BicepConfiguration configuration, ImmutableArray<IOUri> configFileUris, ImmutableArray<ConfigurationDiagnostic> diagnostics) =>
        new BicepConfigurationChain(configuration, configFileUris, [.. diagnostics, .. this.environmentDiagnostics]);

    private ChainCacheEntry LoadChain(IFileHandle leafFileHandle)
    {
        var dependencies = new List<IOUri>();
        IBicepConfigurationChain chain;

        try
        {
            chain = LoadChain(leafFileHandle.Uri, dependencies);
        }
        catch (Exception exception)
        {
            // Bad user input is reported by the steps that load the chain; anything that escapes is a Bicep bug, but it must not crash the caller.
            chain = GetFallbackChain([leafFileHandle.Uri], new(leafFileHandle.Uri, ConfigDiagnosticBuilder.UnloadableBicepConfigFile(leafFileHandle.Uri, exception.Message)), []);
        }

        return new(chain, [.. dependencies]);
    }

    private IBicepConfigurationChain LoadChain(IOUri leafUri, List<IOUri> dependencies)
    {
        var resolution = ConfigurationChainResolver.Resolve(leafUri, uri =>
        {
            dependencies.Add(uri);
            return TryReadFile(uri);
        });

        var fileUris = resolution.Files.Select(file => file.Uri).ToImmutableArray();

        // Warnings that don't change the configuration are reported however loading ends.
        var warnings = GetSettingWarnings(resolution.Files);
        if (resolution.Error is { } chainError)
        {
            return GetFallbackChain(fileUris, chainError, warnings);
        }

        var merged = ConfigurationMerger.Merge(BicepConfiguration.BuiltInConfigurationElement, resolution.Files);

        BicepConfiguration configuration;
        try
        {
            configuration = BicepConfiguration.Bind(merged.Root, leafUri, merged.Provenance);
        }
        catch (ConfigurationException exception)
        {
            var declaringFileUri = merged.Provenance.GetDeclaringFile(exception.PropertyPath) ?? leafUri;

            return GetFallbackChain(fileUris, new(declaringFileUri, ConfigDiagnosticBuilder.InvalidBicepConfigFile(declaringFileUri, exception.Message), exception.PropertyPath), warnings);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return GetFallbackChain(fileUris, new(leafUri, ConfigDiagnosticBuilder.InvalidBicepConfigFile(leafUri, exception.Message)), warnings);
        }

        if (!cloudTrustPolicy.TryGetIsTrusted(configuration.Cloud).IsSuccess(out var isTrusted, out var trustPolicyDiagnostic))
        {
            return GetFallbackChain(fileUris, new(null, trustPolicyDiagnostic), warnings);
        }

        if (!isTrusted)
        {
            var profileName = configuration.Cloud.CurrentProfileName;
            var selectingFileUri =
                merged.Provenance.GetDeclaringFile(ConfigurationPropertyPath.Create(BicepConfiguration.CloudKey, "currentProfile")) ??
                merged.Provenance.GetDeclaringFile(ConfigurationPropertyPath.Create(BicepConfiguration.CloudKey, "profiles", profileName)) ??
                leafUri;

            return GetFallbackChain(fileUris, new(selectingFileUri, ConfigDiagnosticBuilder.UntrustedCloudProfile(selectingFileUri, profileName)), warnings);
        }

        return CreateChain(configuration, fileUris, warnings);
    }

    private static ImmutableArray<ConfigurationDiagnostic> GetSettingWarnings(ImmutableArray<ConfigurationFile> files)
    {
        // Report every declaring file, including inherited settings.
        var warnings = ImmutableArray.CreateBuilder<ConfigurationDiagnostic>();

        foreach (var file in files)
        {
            if (file.Root.TryGetProperty("cacheRootDirectory", out _))
            {
                warnings.Add(new(file.Uri, ConfigDiagnosticBuilder.RemovedBicepConfigSetting(
                    "cacheRootDirectory",
                    file.Uri,
                    $"Set the {BicepEnvironmentVariables.ArtifactCacheDir} environment variable instead.")));
            }
        }

        return warnings.ToImmutable();
    }

    private ResultWithDiagnostic<ConfigurationFile>? TryReadFile(IOUri fileUri)
    {
        var fileHandle = this.fileExplorer.GetFile(fileUri);

        if (!fileHandle.Exists())
        {
            return null;
        }

        // A base file shared by several chains is read once.
        return this.parsedFileCache.GetOrAdd(fileUri, _ => ConfigurationFileReader.Read(fileHandle));
    }

    private ResultWithDiagnostic<IFileHandle?> LookupConfigurationFile(IDirectoryHandle? directoryToLookup)
    {
        try
        {
            while (directoryToLookup is not null)
            {
                var configFileHandle = directoryToLookup.GetFile(LanguageConstants.BicepConfigurationFileName);

                if (configFileHandle.Exists())
                {
                    return new(configFileHandle);
                }

                directoryToLookup = directoryToLookup.GetParent();
            }
        }
        catch (IOException exception)
        {
            return new(ConfigDiagnosticBuilder.PotentialConfigDirectoryCouldNotBeScanned(directoryToLookup?.Uri, exception.Message));
        }

        return new((IFileHandle?)null);
    }
}
