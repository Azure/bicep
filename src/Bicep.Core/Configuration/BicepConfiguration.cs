// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Bicep.Core.Configuration.LegacyModuleAliasMocks;
using Bicep.Core.Diagnostics;
using Bicep.Core.Json;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration
{
    /// <summary>
    /// Concrete implementation of <see cref="IBicepConfiguration"/>.
    /// Holds the fully merged effective configuration for a source file,
    /// constructed from section interfaces to support inheritance and testability.
    /// </summary>
    public class BicepConfiguration : IBicepConfiguration
    {
        public const string CloudKey = "cloud";

        public const string ModuleAliasesKey = "moduleAliases";

        public const string ModuleAliasesMockKey = "moduleAliasesMock";

        public const string ArtifactsKey = "artifacts";

        public const string ExtensionsKey = "extensions";

        public const string ImplicitExtensionsKey = "implicitExtensions";

        public const string AnalyzersKey = "analyzers";

        public const string CacheRootDirectoryKey = "cacheRootDirectory";

        public const string ExperimentalFeaturesWarningKey = "experimentalFeaturesWarning";

        public const string ExperimentalFeaturesEnabledKey = "experimentalFeaturesEnabled";

        public const string FormattingKey = "formatting";

        public const string DocumentationKey = "documentation";

        public const string CompilerKey = "bicep";

        public const string BuiltInConfigurationResourceName = "Bicep.Core.Configuration.bicepconfig.json";

        public static IBicepConfiguration BuiltIn => BuiltInLazy.Value;

        private static readonly Lazy<IBicepConfiguration> BuiltInLazy =
            new(() => Bind(BuiltInConfigurationElement));

        internal static readonly JsonElement BuiltInConfigurationElement = GetBuiltInConfigurationElement();

        private static JsonElement GetBuiltInConfigurationElement()
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BuiltInConfigurationResourceName);
            if (stream is null)
            {
                throw new InvalidOperationException("Could not get manifest resource stream for built-in configuration.");
            }

            return JsonElementFactory.CreateElementFromStream(stream);
        }

        public BicepConfiguration(
            IBicepCloudConfiguration cloud,
            IBicepModuleAliasesConfiguration moduleAliases,
            IBicepModuleAliasesMockConfiguration moduleAliasesMock,
            IBicepArtifactsConfiguration artifacts,
            IBicepExtensionsConfiguration extensions,
            IBicepImplicitExtensionsConfiguration implicitExtensions,
            IBicepAnalyzersConfiguration analyzers,
            IBicepFormattingConfiguration formatting,
            IBicepDocumentationConfiguration documentation,
            IBicepCompilerConfiguration compiler,
            ExperimentalFeaturesEnabled experimentalFeaturesEnabled,
            string? cacheRootDirectory,
            bool experimentalFeaturesWarning,
            IOUri? configFileUri,
            IEnumerable<IDiagnostic>? diagnostics)
        {
            Cloud = cloud;
            ModuleAliases = moduleAliases;
            ModuleAliasesMock = moduleAliasesMock;
            Artifacts = artifacts;
            Extensions = extensions;
            ImplicitExtensions = implicitExtensions;
            Analyzers = analyzers;
            Formatting = formatting;
            Documentation = documentation;
            Compiler = compiler;
            ExperimentalFeaturesEnabled = experimentalFeaturesEnabled;
            CacheRootDirectory = ExpandCacheRootDirectory(cacheRootDirectory);
            ExperimentalFeaturesWarning = experimentalFeaturesWarning;
            ConfigFileUri = configFileUri;
            Diagnostics = diagnostics?.ToImmutableArray() ?? [];
        }

        /// <summary>
        /// Binds a JSON element representing a fully merged Bicep configuration into a
        /// <see cref="BicepConfiguration"/> instance.
        /// </summary>
        /// <param name="configFileUri">The leaf configuration file, or null for a configuration that wasn't loaded from a file.</param>
        /// <param name="provenance">
        ///   Which file declared each value. Relative paths are resolved against, and errors name, the file that declared them.
        ///   If null, every value is attributed to <paramref name="configFileUri"/>.
        /// </param>
        public static BicepConfiguration Bind(JsonElement element, IOUri? configFileUri = null, ConfigurationProvenance? provenance = null)
        {
            var context = new ConfigurationBindingContext(configFileUri, provenance);

            var cloud = BindSection(element, CloudKey, CloudConfiguration.Bind);
            var moduleAliases = BindSection(element, ModuleAliasesKey, x => ModuleAliasesConfiguration.Bind(x, context));
            var moduleAliasesMock = element.TryGetProperty(ModuleAliasesMockKey, out _)
                ? BindSection(element, ModuleAliasesMockKey, x => ModuleAliasesMockConfiguration.Bind(x, context))
                : ModuleAliasesMockConfiguration.Bind(JsonElementFactory.CreateElement(new ModuleAliasesMock()), context);
            // Never fails: invalid aliases are reported when they're used.
            var artifacts = element.TryGetProperty(ArtifactsKey, out var artifactsElement)
                ? ArtifactsConfiguration.Bind(artifactsElement, context)
                : ArtifactsConfiguration.CreateUndeclared(context);
            var analyzers = BindSection(element, AnalyzersKey, x => x.ValueKind == JsonValueKind.Object
                ? new AnalyzersConfiguration(x)
                : throw new ConfigurationException($"The \"{AnalyzersKey}\" property has an invalid value."));
            var cacheRootDirectory = element.TryGetProperty(CacheRootDirectoryKey, out _)
                ? BindSection(element, CacheRootDirectoryKey, x => x.GetString())
                : null;
            var experimentalFeaturesWarning = element.TryGetProperty(ExperimentalFeaturesWarningKey, out _) &&
                BindSection(element, ExperimentalFeaturesWarningKey, x => x.GetBoolean());
            var experimentalFeaturesEnabled = BindSection(element, ExperimentalFeaturesEnabledKey, ExperimentalFeaturesEnabled.Bind);
            var formatting = BindSection(element, FormattingKey, FormattingConfiguration.Bind);
            var documentation = element.TryGetProperty(DocumentationKey, out _)
                ? BindSection(element, DocumentationKey, x => DocumentationConfiguration.Bind(x, context))
                : new DocumentationConfiguration(new());
            var compiler = element.TryGetProperty(CompilerKey, out _)
                ? BindSection(element, CompilerKey, x => CompilerConfiguration.Bind(x, context))
                : new CompilerConfiguration(new(), null);

            var extensions = BindSection(element, ExtensionsKey, x => ExtensionsConfiguration.Bind(x, context));
            var implicitExtensions = BindSection(element, ImplicitExtensionsKey, ImplicitExtensionsConfiguration.Bind);

            return new BicepConfiguration(
                cloud: cloud,
                moduleAliases: moduleAliases,
                moduleAliasesMock: moduleAliasesMock,
                artifacts: artifacts,
                extensions: extensions,
                implicitExtensions: implicitExtensions,
                analyzers: analyzers,
                formatting: formatting,
                documentation: documentation,
                compiler: compiler,
                experimentalFeaturesEnabled: experimentalFeaturesEnabled,
                cacheRootDirectory: cacheRootDirectory,
                experimentalFeaturesWarning: experimentalFeaturesWarning,
                configFileUri: configFileUri,
                diagnostics: null);
        }

        /// <summary>
        /// Binds the <paramref name="key"/> property of <paramref name="element"/>. A value of the wrong shape becomes a
        /// <see cref="ConfigurationException"/> that names the property, instead of a JSON exception about .NET types.
        /// Every <see cref="ConfigurationException"/> thrown carries the path of the failing property from the configuration root.
        /// </summary>
        private static T BindSection<T>(JsonElement element, string key, Func<JsonElement, T> bind)
        {
            try
            {
                return bind(element.GetProperty(key));
            }
            catch (ConfigurationException exception)
            {
                throw new ConfigurationException(exception.Message, ConfigurationPropertyPath.Create(key).Append(exception.PropertyPath));
            }
            catch (JsonException exception)
            {
                // Deserialization errors carry the failing path within the section, e.g. "$.version" or "$['my.name']".
                var innerPath = exception.Path?.TrimStart('$').TrimStart('.') ?? "";
                var displayPath = innerPath.Length == 0 ? key : innerPath[0] == '[' ? key + innerPath : $"{key}.{innerPath}";

                throw new ConfigurationException(
                    $"The \"{displayPath}\" property has an invalid value.",
                    ConfigurationPropertyPath.Create(key).Append(ConfigurationPropertyPath.FromJsonPath(exception.Path)));
            }
            catch (InvalidOperationException)
            {
                throw new ConfigurationException($"The \"{key}\" property has an invalid value.", ConfigurationPropertyPath.Create(key));
            }
        }

        public IBicepCloudConfiguration Cloud { get; }

        public IBicepModuleAliasesConfiguration ModuleAliases { get; }

        public IBicepModuleAliasesMockConfiguration ModuleAliasesMock { get; }

        public IBicepArtifactsConfiguration Artifacts { get; }

        public IBicepExtensionsConfiguration Extensions { get; }

        public IBicepImplicitExtensionsConfiguration ImplicitExtensions { get; }

        public IBicepAnalyzersConfiguration Analyzers { get; }

        public IBicepFormattingConfiguration Formatting { get; }

        public IBicepDocumentationConfiguration Documentation { get; }

        public IBicepCompilerConfiguration Compiler { get; }

        public ExperimentalFeaturesEnabled ExperimentalFeaturesEnabled { get; }

        public string? CacheRootDirectory { get; }

        public bool ExperimentalFeaturesWarning { get; }

        public IOUri? ConfigFileUri { get; }

        public bool IsBuiltIn => ConfigFileUri is null;

        public ImmutableArray<IDiagnostic> Diagnostics { get; }

        public IEnumerable<IDiagnostic> GetDiagnostics() => Diagnostics;

        /// <summary>
        /// Expands a leading '~' in the cache root directory path to the user's home directory.
        /// </summary>
        private static string? ExpandCacheRootDirectory(string? cacheRootDirectory)
        {
            if (string.IsNullOrEmpty(cacheRootDirectory) || cacheRootDirectory[0] != '~')
            {
                return cacheRootDirectory;
            }

            var homeDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (cacheRootDirectory.Length == 1)
            {
                return homeDirectory;
            }

            if (cacheRootDirectory[1] is '/' or '\\')
            {
                return $"{homeDirectory}{cacheRootDirectory[1..]}";
            }

            return cacheRootDirectory;
        }
    }
}
