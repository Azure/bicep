// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration;

/// <summary>
/// Tells section binders which configuration file declared each value, so that relative paths are resolved against that file
/// and errors name it.
/// </summary>
/// <param name="ConfigFileUri">The leaf configuration file, or null for a configuration that wasn't loaded from a file.</param>
/// <param name="Provenance">Which file of the chain declared each value, or null to attribute every value to <paramref name="ConfigFileUri"/>.</param>
public sealed record ConfigurationBindingContext(IOUri? ConfigFileUri, ConfigurationProvenance? Provenance = null)
{
    public static readonly ConfigurationBindingContext None = new(ConfigFileUri: null);

    /// <summary>
    /// Returns the file that declared the value at <paramref name="path"/> (a path from the configuration root). A value from
    /// the built-in configuration is attributed to <see cref="ConfigFileUri"/>.
    /// </summary>
    public IOUri? GetDeclaringFile(ConfigurationPropertyPath path) => this.Provenance?.GetDeclaringFile(path) ?? this.ConfigFileUri;

    /// <summary>
    /// Checks that the path value <paramref name="path"/> is relative, and returns the file that declared it, which the path is
    /// resolved against.
    /// </summary>
    /// <param name="sectionKey">The section being bound, such as "extensions".</param>
    /// <param name="propertyPath">The property within the section.</param>
    /// <exception cref="ConfigurationException"><paramref name="path"/> is absolute.</exception>
    public IOUri? GetDeclaringFileOfRelativePath(string path, string sectionKey, ConfigurationPropertyPath propertyPath)
    {
        ConfigurationException.ThrowIfAbsolutePath(path, sectionKey, propertyPath);

        return this.GetDeclaringFile(ConfigurationPropertyPath.Create(sectionKey).Append(propertyPath));
    }
}
