// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.ComponentModel;
using Bicep.Core.Analyzers.Linter.ApiVersions;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.TypeSystem.Providers.Az;
using Bicep.Core.TypeSystem.Providers.Extensibility;
using Bicep.McpServer.Core.Extensions;
using Bicep.McpServer.Core.ResourceProperties;
using Bicep.McpServer.Core.ResourceProperties.Entities;
using Bicep.McpServer.Core.ResourceProperties.Helpers;
using ModelContextProtocol.Server;

namespace Bicep.McpServer.Core;

[McpServerToolType]
public sealed class BicepTools(
    AzResourceTypeLoader azResourceTypeLoader,
    IBrmIndexHttpClient brmIndexHttpClient,
    ResourceVisitor resourceVisitor,
    ExtensionTypeLoaderProvider extensionTypeLoaderProvider)
{
    public record ResourceTypeListResult(
        [Description("Array of resource types with API versions (e.g., Microsoft.KeyVault/vaults@2024-11-01 or Microsoft.Graph/applications@v1.0)")]
        ImmutableArray<string> ResourceTypes);

    public record ResourceTypeSchemaResult(
        [Description("JSON schema definition for the resource type including all properties, nested types, and constraints")]
        string Schema);

    public record BestPracticesResult(
        [Description("Markdown document containing comprehensive Bicep best practices and coding standards")]
        string Content);

    public record AvmModuleMetadata(
        [Description("The module path (e.g., avm/res/storage/storage-account)")]
        string ModulePath,
        [Description("Human-readable description of the module")]
        string? Description,
        [Description("Available versions of the module")]
        ImmutableArray<string> Versions,
        [Description("Documentation URI for detailed usage instructions")]
        string? DocumentationUri);

    public record AvmMetadataResult(
        [Description("List of Azure Verified Module metadata entries")]
        ImmutableArray<AvmModuleMetadata> Modules);

    public record ExtensionInfo(
        [Description("Extension name (e.g., MicrosoftGraph)")]
        string Name,
        [Description("Human-readable description of the extension")]
        string Description,
        [Description("OCI artifact reference path (e.g., br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0)")]
        string OciReference,
        [Description("Available versions (tags) of the extension. Empty if tag discovery failed — check the Error field.")]
        ImmutableArray<string> AvailableTags,
        [Description("Error message if tag discovery failed, or null on success")]
        string? Error = null);

    public record WellKnownExtensionsResult(
        [Description("List of well-known Bicep extensions with their available versions. This is not an exhaustive list; other extensions may exist.")]
        ImmutableArray<ExtensionInfo> Extensions);

    private static Lazy<BinaryData> BestPracticesMarkdownLazy { get; } = new(() =>
        BinaryData.FromStream(
            typeof(BicepTools).Assembly.GetManifestResourceStream("Files/bestpractices.md") ??
            throw new InvalidOperationException("Could not find embedded resource 'Files/bestpractices.md'")));

    [McpServerTool(Title = "List available Azure resource types", Destructive = false, Idempotent = true, OpenWorld = false, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Lists Azure resource types and their API versions in Bicep's bundled type catalog for a specific Azure resource provider namespace.
    Use this tool to:
    - Discover resource types in the bundled catalog for a provider (e.g., Microsoft.Storage)
    - Find API versions included in the bundled catalog
    - Explore the bundled resource type catalog for a given provider
    Data is not queried live from Azure and does not establish availability in a particular cloud, region, or subscription.
    Example provider namespaces: Microsoft.Compute, Microsoft.Storage, Microsoft.Network, Microsoft.Web, Microsoft.KeyVault
    """)]
    public ResourceTypeListResult ListAzureResourceTypes(
        [Description("The resource provider (or namespace) of the Azure resource; e.g. Microsoft.KeyVault")] string providerNamespace)
    {
        var azResourceTypes = azResourceTypeLoader
            .GetAvailableTypes()
            .Where(type => type.TypeSegments[0].Equals(providerNamespace, StringComparison.OrdinalIgnoreCase));

        return new([.. azResourceTypes.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    [McpServerTool(Title = "Get Azure resource type schema", Destructive = false, Idempotent = true, OpenWorld = false, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Retrieves the complete JSON schema definition for a specific Azure resource type and API version, including all properties, nested types, and constraints.
    Use this tool to:
    - Understand what properties are available on an Azure resource
    - Learn about required vs optional properties, their types, and allowed values
    - Discover nested resource types and their schemas
    - Find available resource functions and their signatures
    - Generate accurate Bicep code with proper property names and types
    The returned JSON schema includes resource type definitions, nested complex types, resource function signatures (like list* operations), and property constraints.
    Data comes from Bicep's bundled Azure resource type catalog, not a live Azure API query.
    Specify the resource type (e.g., Microsoft.KeyVault/vaults). Omit apiVersion or pass null to select the newest API version by date, including preview versions; stable versions win same-date ties.
    Set includePreview to false to select only the newest stable version, with no preview fallback. An explicit API version (e.g., 2024-11-01 or 2024-12-01-preview) pins the schema and overrides includePreview.
    Preview includes other prerelease versions recognized by Bicep. Unknown resource types return an error. Unsupported API versions or unavailable selections return an error listing all valid API version options for the resource type.
    The schema title includes the selected resource type and API version, even when read-only properties are excluded.
    """)]
    public ResourceTypeSchemaResult GetAzureResourceTypeSchema(
        [Description("The resource type of the Azure resource; e.g. Microsoft.KeyVault/vaults")] string resourceType,
        [Description("The explicit API version of the resource type; e.g. 2024-11-01 or 2024-12-01-preview. Omit or pass null for the newest version by date in Bicep's bundled catalog, subject to includePreview, with stable preferred on the same date. An explicit version overrides includePreview. Errors list valid options.")] string? apiVersion = null,
        [Description("When true, omits description fields from the schema to reduce payload size. Default: false")] bool excludeDescriptions = false,
        [Description("When true, omits read-only properties from the schema to reduce payload size. Default: false")] bool excludeReadOnlyProperties = false,
        [Description("When apiVersion is omitted or null, includes preview and other Bicep-recognized prerelease versions in automatic selection. Set to false for the newest stable version only; returns an error if none exists. Ignored for explicit API versions. Default: true")] bool includePreview = true)
    {
        apiVersion = ResolveApiVersion(resourceType, apiVersion, includePreview);
        TypesDefinitionResult typesDefinition = resourceVisitor.LoadSingleResourceType(resourceType, apiVersion, excludeReadOnlyProperties);
        var options = new JsonSchemaWriterOptions(excludeDescriptions);

        return new ResourceTypeSchemaResult(JsonSchemaWriter.Write(typesDefinition, options));
    }

    [McpServerTool(Title = "List extension resource types", Destructive = false, Idempotent = true, OpenWorld = true, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Lists all available resource types and their API versions for a Bicep extension.
    Use this tool to:
    - Discover what resource types are available in an extension (e.g., Microsoft Graph)
    - Find the API versions for extension resources
    The extensionReference must be a canonical OCI artifact reference in the format "br:<registry>/<repository>:<tag>"
    (e.g., "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0").
    Only supported well-known extensions are accepted; arbitrary extension references are not supported.
    Use list_well_known_extensions to discover available extensions and their versions.
    """)]
    public async Task<ResourceTypeListResult> ListExtensionResourceTypes(
        [Description("The OCI artifact reference for the extension; e.g. br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0")] string extensionReference)
    {
        var (Extension, Tag) = WellKnownExtension.TryParseExtensionReference(extensionReference)
            ?? throw new ArgumentException($"Invalid or unsupported extension reference '{extensionReference}'. Use list_well_known_extensions to discover available extensions.");

        var typeLoader = await extensionTypeLoaderProvider.GetTypeLoaderAsync(Extension, Tag);
        var loader = new ExtensionResourceTypeLoader(typeLoader);

        return new([.. loader.GetAvailableTypes().Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    [McpServerTool(Title = "Get extension resource type schema", Destructive = false, Idempotent = true, OpenWorld = true, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Retrieves the complete JSON schema definition for a specific extension resource type and API version, including all properties, nested types, and constraints.
    Use this tool to:
    - Understand what properties are available on an extension resource
    - Learn about required vs optional properties, their types, and allowed values
    - Generate accurate Bicep code with proper property names and types
    The extensionReference must be a canonical OCI artifact reference in the format "br:<registry>/<repository>:<tag>"
    (e.g., "br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0").
    Only supported well-known extensions are accepted; arbitrary extension references are not supported.
    Use list_well_known_extensions to discover available extensions and their versions.
    Specify the resource type (e.g., Microsoft.Graph/applications) and API version (e.g., v1.0 or beta).
    """)]
    public async Task<ResourceTypeSchemaResult> GetExtensionResourceTypeSchema(
        [Description("The OCI artifact reference for the extension; e.g. br:mcr.microsoft.com/bicep/extensions/microsoftgraph/v1.0:1.0.0")] string extensionReference,
        [Description("The resource type; e.g. Microsoft.Graph/applications")] string resourceType,
        [Description("The API version of the resource type; e.g. v1.0 or beta")] string apiVersion,
        [Description("When true, omits description fields from the schema to reduce payload size. Default: false")] bool excludeDescriptions = false,
        [Description("When true, omits read-only properties from the schema to reduce payload size. Default: false")] bool excludeReadOnlyProperties = false)
    {
        var (Extension, Tag) = WellKnownExtension.TryParseExtensionReference(extensionReference)
            ?? throw new ArgumentException($"Invalid or unsupported extension reference '{extensionReference}'. Use list_well_known_extensions to discover available extensions.");

        var typeLoader = await extensionTypeLoaderProvider.GetTypeLoaderAsync(Extension, Tag);
        TypesDefinitionResult typesDefinition = resourceVisitor.LoadSingleResourceType(typeLoader, resourceType, apiVersion, excludeReadOnlyProperties);
        var options = new JsonSchemaWriterOptions(excludeDescriptions);

        return new ResourceTypeSchemaResult(JsonSchemaWriter.Write(typesDefinition, options));
    }

    [McpServerTool(Title = "Get Bicep best-practices", Destructive = false, Idempotent = true, OpenWorld = false, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Retrieves up-to-date best practices and coding standards for authoring Bicep templates.
    Use this tool when:
    - Generating new Bicep code to ensure it follows current best practices
    - Reviewing or modifying existing Bicep code for quality improvements
    - Learning recommended patterns for common scenarios
    - Understanding security, maintainability, and reliability guidelines
    Covers module and parameter usage, repository compatibility and verification, resource and child-resource declarations, user-defined and resource-derived types, secret handling, null-handling syntax, extensions, and formatting.
    The practices are maintained by the Bicep team and reflect current recommended approaches.
    """)]
    public BestPracticesResult GetBicepBestPractices() => new(BestPracticesMarkdownLazy.Value.ToString());

    [McpServerTool(Title = "List Azure Verified Modules (AVM)", Destructive = false, Idempotent = true, OpenWorld = true, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Lists metadata for all Azure Verified Modules (AVM) - Microsoft's official, pre-built, tested, and maintained Bicep modules for common Azure resource patterns.
    Use this tool to:
    - Discover reusable, production-ready Bicep modules for common scenarios
    - Find officially supported modules instead of writing resources from scratch
    - Check available versions and documentation for AVM modules
    - Accelerate Bicep development by leveraging tested, best-practice implementations
    Azure Verified Modules provide:
    - Pre-configured resource deployments following Microsoft best practices
    - Built-in security, reliability, and compliance features
    - Regular updates and maintenance by Microsoft
    - Comprehensive documentation and examples
    Use these modules in your Bicep files to reduce code and improve quality.
    """)]
    public async Task<AvmMetadataResult> ListAvmMetadata()
    {
        var metadata = await brmIndexHttpClient.GetModuleIndexAsync();

        var modules = metadata.Select(entry => new AvmModuleMetadata(
            entry.ModulePath,
            entry.GetDescription(),
            [.. entry.Versions],
            entry.GetDocumentationUri())).ToImmutableArray();

        return new AvmMetadataResult(modules);
    }

    [McpServerTool(Title = "List well-known Bicep extensions", Destructive = false, Idempotent = true, OpenWorld = true, ReadOnly = true, UseStructuredContent = true)]
    [Description("""
    Lists well-known Bicep extensions (e.g., Microsoft Graph) with their available versions.
    This is not an exhaustive list of all possible extensions; other extensions may exist beyond what is listed here.
    Use this tool to:
    - Discover available Bicep extensions beyond Azure (az) resources
    - Find available versions for Microsoft Graph and other extensions
    - Get extension OCI references and version tags to use with list_extension_resource_types and get_extension_resource_type_schema
    Extensions provide resource types for non-Azure providers like Microsoft Graph.
    Combine the returned ociReference and an available tag (e.g., "<ociReference>:<tag>") when calling list_extension_resource_types or get_extension_resource_type_schema.
    """)]
    public async Task<WellKnownExtensionsResult> ListWellKnownExtensions()
    {
        var extensions = new List<ExtensionInfo>();

        foreach (var extension in WellKnownExtension.All)
        {
            try
            {
                var tags = await extensionTypeLoaderProvider.GetAvailableTagsAsync(extension);
                extensions.Add(new ExtensionInfo(extension.Name, extension.Description, extension.OciReference, [.. tags]));
            }
            catch (Exception ex)
            {
                extensions.Add(new ExtensionInfo(extension.Name, extension.Description, extension.OciReference, [], ex.Message));
            }
        }

        return new WellKnownExtensionsResult([.. extensions]);
    }

    private string ResolveApiVersion(string resourceType, string? apiVersion, bool includePreview)
    {
        var resourceTypes = azResourceTypeLoader.GetAvailableTypes()
            .Where(type => type.FormatType().Equals(resourceType, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (resourceTypes.Length == 0)
        {
            throw new InvalidDataException($"Resource type {resourceType} not found in Bicep's bundled Azure resource type catalog.");
        }

        if (apiVersion is not null && resourceTypes.Any(type => string.Equals(type.ApiVersion, apiVersion, StringComparison.OrdinalIgnoreCase)))
        {
            return apiVersion;
        }

        var versions = new List<(string ApiVersion, AzureResourceApiVersion? ParsedVersion)>();
        foreach (var type in resourceTypes)
        {
            if (type.ApiVersion is { } version)
            {
                versions.Add((version, AzureResourceApiVersion.TryParse(version, out var parsedVersion) ? parsedVersion : null));
            }
        }

        var orderedVersions = versions
            .OrderByDescending(version => version.ParsedVersion?.Date)
            .ThenByDescending(version => version.ParsedVersion?.IsStable)
            .ThenBy(version => version.ParsedVersion?.Suffix, StringComparer.Ordinal)
            .ThenBy(version => version.ApiVersion, StringComparer.Ordinal)
            .ToArray();

        if (apiVersion is null)
        {
            var selectedVersion = orderedVersions.FirstOrDefault(version =>
                version.ParsedVersion is { } parsedVersion && (includePreview || parsedVersion.IsStable)).ApiVersion;
            if (selectedVersion is not null)
            {
                return selectedVersion;
            }
        }

        var validOptions = new List<string>();
        if (orderedVersions.Any(version => version.ParsedVersion is not null))
        {
            validOptions.Add("apiVersion = null with includePreview = true (latest)");
        }
        if (orderedVersions.Any(version => version.ParsedVersion is { IsStable: true }))
        {
            validOptions.Add("apiVersion = null with includePreview = false (latest stable)");
        }
        validOptions.AddRange(orderedVersions.Select(version => version.ApiVersion)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(version => $"apiVersion = \"{version}\""));

        var error = apiVersion is null
            ? includePreview
                ? $"No supported API versions found for resource type {resourceType} in Bicep's bundled Azure resource type catalog."
                : $"No stable API versions found for resource type {resourceType} in Bicep's bundled Azure resource type catalog."
            : $"Resource type {resourceType} with API version {apiVersion} not found.";
        throw new InvalidDataException($"{error} Valid options: {(validOptions.Count > 0 ? string.Join(", ", validOptions) : "none")}.");
    }
}
