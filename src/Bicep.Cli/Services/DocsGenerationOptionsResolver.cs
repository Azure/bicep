// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions;
using Bicep.Cli.Arguments;
using Bicep.Core.Configuration;
using Bicep.Core.Documentation;
using Bicep.IO.Abstraction;

namespace Bicep.Cli.Services;

public class DocsGenerationOptionsResolver(
    InputOutputArgumentsResolver argumentsResolver,
    IFileSystem fileSystem)
{
    public BicepDocumentationGenerationOptions Resolve(
        IBicepConfiguration configuration,
        IReadOnlyDictionary<string, string> customValues)
    {
        var settings = configuration.Documentation.Data;

        return new(
            ResolveTemplateFile(settings.Template.File, settings.Template.FileDeclaringConfigUri),
            ResolveTemplateRoot(settings.Template.IncludeRoot, settings.Template.IncludeRootDeclaringConfigUri),
            customValues)
        {
            Examples = settings.Examples,
        };
    }

    private IOUri? ResolveTemplateFile(
        string? configuredPath,
        IOUri? declaringConfigUri) =>
        configuredPath is not null
            ? argumentsResolver.PathToUri(ResolveConfiguredPath(configuredPath, declaringConfigUri, "template.file"))
            : null;

    private IOUri? ResolveTemplateRoot(
        string? configuredPath,
        IOUri? declaringConfigUri)
    {
        if (configuredPath is null)
        {
            return null;
        }

        var fullPath = ResolveConfiguredPath(configuredPath, declaringConfigUri, "template.includeRoot");

        if (!fileSystem.Directory.Exists(fullPath))
        {
            throw new CommandLineException($"The template include root directory \"{fullPath}\" does not exist.");
        }

        return argumentsResolver
            .PathToUri(fileSystem.Path.Combine(fullPath, ".bicep-docs-root"))
            .Resolve(".");
    }

    /// <summary>
    /// Resolves a path against the configuration file that declared it. Binding rejects absolute paths.
    /// </summary>
    private string ResolveConfiguredPath(
        string configuredPath,
        IOUri? declaringConfigUri,
        string propertyName)
    {
        if (declaringConfigUri is null)
        {
            throw new CommandLineException(
                $"The documentation {propertyName} path \"{configuredPath}\" is relative, but no bicepconfig.json file was resolved.");
        }

        return argumentsResolver.GetFullPath(
            fileSystem.Path.Combine(declaringConfigUri.Resolve(".").GetFilePath(), configuredPath));
    }
}
