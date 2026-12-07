// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions;
using Bicep.Cli.Arguments;
using Bicep.Cli.Constants;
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
        IReadOnlyDictionary<string, string> customValues,
        string? templateFile = null,
        string? templateRoot = null)
    {
        var settings = configuration.Documentation.Data;

        return new(
            ResolveTemplateFile(settings.Template.File, settings.Template.FileDeclaringConfigUri, templateFile),
            ResolveTemplateRoot(settings.Template.IncludeRoot, settings.Template.IncludeRootDeclaringConfigUri, templateRoot),
            customValues)
        {
            Examples = settings.Examples,
        };
    }

    private IOUri? ResolveTemplateFile(
        string? configuredPath,
        IOUri? declaringConfigUri,
        string? invocationPath)
    {
        if (invocationPath is not null)
        {
            return argumentsResolver.PathToUri(ResolveInvocationPath(invocationPath, OptionNames.TemplateFile));
        }

        return configuredPath is not null
            ? argumentsResolver.PathToUri(ResolveConfiguredPath(configuredPath, declaringConfigUri, "template.file"))
            : null;
    }

    private IOUri? ResolveTemplateRoot(
        string? configuredPath,
        IOUri? declaringConfigUri,
        string? invocationPath)
    {
        string? fullPath;
        if (invocationPath is not null)
        {
            fullPath = ResolveInvocationPath(invocationPath, OptionNames.TemplateRoot);
        }
        else if (configuredPath is not null)
        {
            fullPath = ResolveConfiguredPath(configuredPath, declaringConfigUri, "template.includeRoot");
        }
        else
        {
            return null;
        }

        if (!fileSystem.Directory.Exists(fullPath))
        {
            throw new CommandLineException($"The template include root directory \"{fullPath}\" does not exist.");
        }

        return argumentsResolver
            .PathToUri(fileSystem.Path.Combine(fullPath, ".bicep-docs-root"))
            .Resolve(".");
    }

    private string ResolveInvocationPath(string invocationPath, string optionName)
    {
        if (string.IsNullOrWhiteSpace(invocationPath))
        {
            throw new CommandLineException($"The {optionName} parameter expects a nonempty path.");
        }

        return argumentsResolver.GetFullPath(invocationPath);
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
