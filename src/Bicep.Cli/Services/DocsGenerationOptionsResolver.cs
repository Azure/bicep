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
            ResolveTemplateFile(configuration, settings.Template.File, templateFile),
            ResolveTemplateRoot(configuration, settings.Template.IncludeRoot, templateRoot),
            customValues)
        {
            Examples = settings.Examples,
        };
    }

    private IOUri? ResolveTemplateFile(
        IBicepConfiguration configuration,
        string? configuredPath,
        string? invocationPath)
    {
        if (invocationPath is not null)
        {
            return argumentsResolver.PathToUri(ResolveInvocationPath(invocationPath, OptionNames.TemplateFile));
        }

        return configuredPath is not null
            ? argumentsResolver.PathToUri(ResolveConfiguredPath(configuration, configuredPath, "template.file"))
            : null;
    }

    private IOUri? ResolveTemplateRoot(
        IBicepConfiguration configuration,
        string? configuredPath,
        string? invocationPath)
    {
        string? fullPath;
        if (invocationPath is not null)
        {
            fullPath = ResolveInvocationPath(invocationPath, OptionNames.TemplateRoot);
        }
        else if (configuredPath is not null)
        {
            fullPath = ResolveConfiguredPath(configuration, configuredPath, "template.includeRoot");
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

    private string ResolveConfiguredPath(
        IBicepConfiguration configuration,
        string configuredPath,
        string propertyName)
    {
        if (fileSystem.Path.IsPathRooted(configuredPath))
        {
            return argumentsResolver.GetFullPath(configuredPath);
        }

        if (configuration.ConfigFileUri is not { } configFileUri)
        {
            throw new CommandLineException(
                $"The documentation {propertyName} path \"{configuredPath}\" is relative, but no bicepconfig.json file was resolved.");
        }

        return argumentsResolver.GetFullPath(
            fileSystem.Path.Combine(configFileUri.Resolve(".").GetFilePath(), configuredPath));
    }
}
