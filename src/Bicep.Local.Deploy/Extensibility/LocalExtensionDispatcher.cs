// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.IO;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading;
using Azure.Deployments.Core.Definitions;
using Azure.Deployments.Engine.ExtensibilityV2.Contract.Models;
using Azure.Deployments.Engine.Instrumentation;
using Azure.Deployments.Engine.Workers;
using Azure.Deployments.Extensibility.Core.V2.Json;
using Azure.Deployments.Extensibility.Core.V2.Models;
using Bicep.Core.Artifacts;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.IO.Abstraction;
using Bicep.Local.Deploy.Azure;
using Bicep.Local.Deploy.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.WindowsAzure.ResourceStack.Common.Json;
using IAsyncDisposable = System.IAsyncDisposable;


namespace Bicep.Local.Deploy.Extensibility;

public class LocalExtensionDispatcher : IAsyncDisposable
{
    private record ExtensionKey(
        string Name,
        string Version);

    private Dictionary<ExtensionKey, ILocalExtension> RegisteredExtensions = new();
    private readonly Dictionary<ExtensionKey, HttpLocalExtension> registeredV2Extensions = new();
    private readonly Dictionary<ExtensionKey, ExtensionBinaryError> unavailableV2Extensions = new();
    private readonly string correlationRequestId = Guid.NewGuid().ToString();
    private readonly ILocalExtensionFactory localExtensionFactory;
    private readonly WorkerJobDispatcherClient jobDispatcher;
    private readonly LocalDeploymentEngine localDeploymentEngine;

    public LocalExtensionDispatcher(
        IBicepConfigurationManager configurationManager,
        ILocalExtensionFactory localExtensionFactory,
        IArmDeploymentProvider armDeploymentProvider)
    {
        var services = new ServiceCollection()
            .RegisterLocalDeployServices(this)
            .BuildServiceProvider();

        this.localExtensionFactory = localExtensionFactory;
        this.localDeploymentEngine = services.GetRequiredService<LocalDeploymentEngine>();
        this.jobDispatcher = services.GetRequiredService<WorkerJobDispatcherClient>();
        // Built in extension for handling nested deployments
        RegisteredExtensions[new("LocalNested", "0.0.0")] = new NestedDeploymentExtension(armDeploymentProvider, localDeploymentEngine, configurationManager);
    }

    public async Task<HttpResponseMessage> CallExtensibilityHost(
        LocalDeploymentEngineHost.ExtensionInfo extensionInfo,
        HttpContent content,
        CancellationToken cancellationToken)
    {
        var key = new ExtensionKey(extensionInfo.ExtensionName, extensionInfo.ExtensionVersion);
        var response = registeredV2Extensions.TryGetValue(key, out var v2)
            ? await v2.Call(extensionInfo, content, correlationRequestId, cancellationToken)
            : unavailableV2Extensions.TryGetValue(key, out var error)
                ? await GetHttpResponseMessageAsync(new(null, new(new(error.Code, error.Message))), cancellationToken)
                : await CallExtension(extensionInfo.Method, RegisteredExtensions[key], content, cancellationToken);

        // DeploymentEngine performs header validation and expects these two to always be set.
        response.Headers.Remove("Location");
        response.Headers.Remove("Version");
        response.Headers.Add("Location", "local");
        response.Headers.Add("Version", extensionInfo.ExtensionVersion);

        return response;
    }

    private async Task<HttpResponseMessage> CallExtension(
        string method,
        ILocalExtension extensionHost,
        HttpContent content,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "createOrUpdate":
                {
                    var resourceSpecification = await GetResourceSpecificationAsync(await content.ReadAsStreamAsync(cancellationToken), cancellationToken);
                    var extensionResponse = await extensionHost.CreateOrUpdate(resourceSpecification, cancellationToken);

                    return await GetHttpResponseMessageAsync(extensionResponse, cancellationToken);
                }
            case "delete":
                {
                    var resourceReference = await GetResourceReferenceAsync(await content.ReadAsStreamAsync(cancellationToken), cancellationToken);
                    var extensionResponse = await extensionHost.Delete(resourceReference, cancellationToken);

                    return await GetHttpResponseMessageAsync(extensionResponse, cancellationToken);
                }
            case "get":
                {
                    var resourceReference = await GetResourceReferenceAsync(await content.ReadAsStreamAsync(cancellationToken), cancellationToken);
                    var extensionResponse = await extensionHost.Get(resourceReference, cancellationToken);

                    return await GetHttpResponseMessageAsync(extensionResponse, cancellationToken);
                }
            case "preview":
                {
                    var resourceSpecification = await GetResourceSpecificationAsync(await content.ReadAsStreamAsync(cancellationToken), cancellationToken);
                    var extensionResponse = await extensionHost.Preview(resourceSpecification, cancellationToken);

                    return await GetHttpResponseMessageAsync(extensionResponse, cancellationToken);
                }
            default:
                throw new NotImplementedException($"Unsupported method {method}");
        }
    }

    private async Task<ResourceSpecification> GetResourceSpecificationAsync(Stream stream, CancellationToken cancellationToken)
        => await DeserializeAsync(
                    stream,
                    JsonDefaults.SerializerContext.ResourceSpecification,
                    $"Deserializing '{nameof(ResourceSpecification)}' failed. Please ensure the request body contains a valid JSON object.",
                    cancellationToken);

    private async Task<ResourceReference> GetResourceReferenceAsync(Stream stream, CancellationToken cancellationToken)
        => await DeserializeAsync(
                    stream,
                    JsonDefaults.SerializerContext.ResourceReference,
                    $"Deserializing '{nameof(ResourceReference)}' failed. Please ensure the request body contains a valid JSON object.",
                    cancellationToken);

    private async Task<TEntity> DeserializeAsync<TEntity>(Stream stream, JsonTypeInfo<TEntity> typeInfo, string errorMessage, CancellationToken cancellationToken)
        => await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken) ?? throw new ArgumentNullException(errorMessage);

    private async Task<HttpResponseMessage> GetHttpResponseMessageAsync(LocalExtensionOperationResponse extensionResponse, CancellationToken cancellationToken)
    {
        if (extensionResponse.Resource is { } && extensionResponse.ErrorData is { })
        {
            throw new ArgumentException($"Setting '{nameof(LocalExtensionOperationResponse.ErrorData)}' and '{nameof(LocalExtensionOperationResponse.Resource)}' is not valid. Please make sure to set one of these properties.");
        }

        if (extensionResponse.Resource is not { } && extensionResponse.ErrorData is not { })
        {
            throw new ArgumentException($"'{nameof(LocalExtensionOperationResponse.ErrorData)}' and '{nameof(LocalExtensionOperationResponse.Resource)}' cannot be both empty. Please make sure to set one of these properties.");
        }

        var memoryStream = new MemoryStream();
        if (extensionResponse.ErrorData is { })
        {
            await JsonSerializer.SerializeAsync(memoryStream, extensionResponse.ErrorData, JsonDefaults.SerializerContext.ErrorData, cancellationToken);
            memoryStream.Position = 0;
            var streamContent = new StreamContent(memoryStream);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
            {
                Content = streamContent
            };
        }
        else if (extensionResponse.Resource is { })
        {
            await JsonSerializer.SerializeAsync(memoryStream, extensionResponse.Resource, JsonDefaults.SerializerContext.Resource, cancellationToken);
            memoryStream.Position = 0;
            var streamContent = new StreamContent(memoryStream);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = streamContent
            };
        }

        throw new UnreachableException($"Should not reach here, either '{nameof(LocalExtensionOperationResponse.ErrorData)}' or '{nameof(LocalExtensionOperationResponse.Resource)}' should have been set.");
    }

    private IEnumerable<(ExtensionKey key, ExtensionArtifact artifact)> GetExtensionArtifacts(Compilation compilation)
    {
        var namespaceTypes = compilation.GetAllBicepModels()
            .Select(x => x.Root.NamespaceResolver)
            .SelectMany(x => x.GetNamespaceNames().Select(x.TryGetNamespace))
            .WhereNotNull();

        foreach (var namespaceType in namespaceTypes)
        {
            if (namespaceType.ExtensionArtifact is { } artifact)
            {
                yield return (new(namespaceType.Settings.TemplateExtensionName, namespaceType.Settings.TemplateExtensionVersion), artifact);
            }
        }
    }

    public async Task InitializeExtensions(Compilation compilation, CancellationToken cancellationToken = default)
    {
        var artifacts = GetExtensionArtifacts(compilation).ToArray();
        var v2Keys = artifacts.Where(x => x.artifact.V2Binary is not null).Select(x => x.key).ToHashSet();

        // Every artifact of an identity that involves V2 must select the same executable or the same error, so nothing starts on a conflict.
        var v2Selections = new List<(ExtensionKey Key, ExtensionV2Binary Selection)>();
        foreach (var group in artifacts.Where(x => v2Keys.Contains(x.key)).DistinctBy(x => x.artifact.Types.Uri).GroupBy(x => x.key))
        {
            var selections = group.Select(x => x.artifact.V2Binary ?? new(x.artifact.Binary, null)).ToArray();

            // A stale cache entry can't be compared with the others; its remedy resolves the identity either way.
            if (selections.FirstOrDefault(x => x.Error?.Code == ExtensionBinaryError.NotCachedCode) is { } stale)
            {
                v2Selections.Add((group.Key, stale));
                continue;
            }

            if (selections.Any(x => x.File is { } file && !IsV2(group, file)) ||
                selections.Skip(1).Any(x => !IsSameSelection(selections[0], x)))
            {
                throw new InvalidOperationException($"Conflicting local extension artifacts for '{group.Key.Name}@{group.Key.Version}'.");
            }

            v2Selections.Add((group.Key, selections[0]));
        }

        foreach (var (key, selection) in v2Selections)
        {
            if (selection.Error is { } error)
            {
                unavailableV2Extensions.Add(key, error);
            }
            else if (selection.File is { } binary)
            {
                registeredV2Extensions.Add(key, await HttpLocalExtension.Start(binary.Uri, cancellationToken));
            }
        }

        var startedBinaries = new HashSet<IOUri>();
        foreach (var (key, artifact) in artifacts)
        {
            if (!v2Keys.Contains(key) && artifact.Binary is { } binary && startedBinaries.Add(binary.Uri))
            {
                RegisteredExtensions[key] = await localExtensionFactory.Start(binary.Uri, cancellationToken);
            }
        }
    }

    // A V1 binary selected for an identity that also has V2 artifacts is a conflict, not a fallback.
    private static bool IsV2(IEnumerable<(ExtensionKey key, ExtensionArtifact artifact)> group, IFileHandle file) =>
        group.Any(x => x.artifact.V2Binary?.File is { } v2 && v2.Uri.Equals(file.Uri));

    private static bool IsSameSelection(ExtensionV2Binary first, ExtensionV2Binary other)
    {
        if (first.Error is not null || other.Error is not null)
        {
            // Messages name the reference, which differs between a tag and a digest of the same artifact.
            return first.Error?.Code == other.Error?.Code;
        }

        if (first.File is not { } firstFile || other.File is not { } otherFile)
        {
            return first.File is null && other.File is null;
        }

        if (firstFile.Uri.Equals(otherFile.Uri))
        {
            return true;
        }

        // The same artifact referenced by tag and by digest is cached in two places.
        using var firstStream = firstFile.OpenRead();
        using var otherStream = otherFile.OpenRead();
        return SHA256.HashData(firstStream).AsSpan().SequenceEqual(SHA256.HashData(otherStream));
    }

    public async Task<LocalDeploymentResult> Deploy(string templateString, string parametersString, Action<LocalDeploymentResult> onUpdate, CancellationToken cancellationToken)
    {
        var name = Guid.NewGuid().ToString();
        await localDeploymentEngine.StartDeployment(name, templateString, parametersString, cancellationToken);

        var result = await localDeploymentEngine.CheckDeployment(name);
        while (result.Deployment.Properties.ProvisioningState?.IsTerminal() != true)
        {
            await Task.Delay(50, cancellationToken);
            result = await localDeploymentEngine.CheckDeployment(name);
            onUpdate(result);
        }

        return result;
    }

    public async ValueTask DisposeAsync()
    {
        var extensions = RegisteredExtensions.Values.Cast<IAsyncDisposable>().Concat(registeredV2Extensions.Values);
        await Task.WhenAll(extensions.Select(async extension =>
        {
            try
            {
                await extension.DisposeAsync();
            }
            catch
            {
                // TODO: handle errors shutting down processes gracefully
            }
        }));
        jobDispatcher.Dispose();
    }
}
