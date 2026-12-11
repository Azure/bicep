// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Exceptions;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration
{
    public class ConfigurationException : BicepException
    {
        public ConfigurationException(string message, ConfigurationPropertyPath propertyPath = default)
            : base(message)
        {
            PropertyPath = propertyPath;
        }

        /// <summary>
        /// The path of the property that caused the error, relative to the element being bound
        /// (for example ["version"] within the "bicep" section), or <see cref="ConfigurationPropertyPath.Root"/> if the element itself is invalid.
        /// </summary>
        public ConfigurationPropertyPath PropertyPath { get; }

        /// <summary>
        /// Throws if <paramref name="path"/> is absolute on any platform. Paths in a configuration file must be relative to the
        /// file that declares them, so that the configuration works wherever it's checked out.
        /// </summary>
        /// <param name="sectionKey">The section being bound, such as "extensions".</param>
        /// <param name="propertyPath">The property within the section.</param>
        public static void ThrowIfAbsolutePath(string path, string sectionKey, ConfigurationPropertyPath propertyPath)
        {
            if (FilePathFacts.IsAbsoluteOnAnyPlatform(path))
            {
                throw new ConfigurationException(
                    $"The \"{sectionKey}.{propertyPath}\" property must be a path relative to the Bicep configuration file, but \"{path}\" is absolute.",
                    propertyPath);
            }
        }
    }
}
