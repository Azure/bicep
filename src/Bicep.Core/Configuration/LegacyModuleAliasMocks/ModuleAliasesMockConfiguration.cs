// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.IO.Abstraction;
using static Bicep.Core.Diagnostics.DiagnosticBuilder;

namespace Bicep.Core.Configuration.LegacyModuleAliasMocks
{
    public record ModuleAliasesMock
    {
        [JsonPropertyName("br")]
        public ImmutableSortedDictionary<string, OciArtifactModuleAliasMock> OciArtifactModuleAliasesMock { get; init; } = ImmutableSortedDictionary<string, OciArtifactModuleAliasMock>.Empty;
    }

    public record OciArtifactModuleAliasMock
    {
        public string? MapToFilePath { get; init; }

        /// <summary>
        /// The configuration file that declared this alias's <see cref="MapToFilePath"/>, which a relative path is resolved against.
        /// Null for a configuration that wasn't loaded from a file.
        /// </summary>
        [JsonIgnore]
        public IOUri? DeclaringConfigUri { get; init; }

        public override string ToString() => $"{MapToFilePath}";
    }

    public partial class ModuleAliasesMockConfiguration : ConfigurationSection<ModuleAliasesMock>, IBicepModuleAliasesMockConfiguration
    {
        private readonly IOUri? configFileUri;

        private ModuleAliasesMockConfiguration(ModuleAliasesMock data, IOUri? configFileUri)
            : base(data)
        {
            this.configFileUri = configFileUri;
        }

        public static ModuleAliasesMockConfiguration Bind(JsonElement element, ConfigurationBindingContext context)
        {
            var data = element.ToNonNullObject<ModuleAliasesMock>();

            var aliases = ImmutableSortedDictionary.CreateBuilder<string, OciArtifactModuleAliasMock>();
            foreach (var (aliasName, alias) in data.OciArtifactModuleAliasesMock)
            {
                var propertyPath = ConfigurationPropertyPath.Create("br", aliasName, "mapToFilePath");
                var declaringConfigUri = alias.MapToFilePath is { } mapToFilePath
                    ? context.GetDeclaringFileOfRelativePath(mapToFilePath, BicepConfiguration.ModuleAliasesMockKey, propertyPath)
                    // Used to name the file that declared the alias in errors.
                    : context.GetDeclaringFile(ConfigurationPropertyPath.Create(BicepConfiguration.ModuleAliasesMockKey).Append(propertyPath));

                aliases[aliasName] = alias with { DeclaringConfigUri = declaringConfigUri };
            }

            return new(data with { OciArtifactModuleAliasesMock = aliases.ToImmutable() }, context.ConfigFileUri);
        }

        public ImmutableSortedDictionary<string, OciArtifactModuleAliasMock> GetOciArtifactModuleAliasesMock()
        {
            return this.Data.OciArtifactModuleAliasesMock;
        }

        public ResultWithDiagnosticBuilder<OciArtifactModuleAliasMock> TryGetOciArtifactModuleAliasMock(string aliasName)
        {
            if (!ValidateAliasName(aliasName, out var errorBuilder))
            {
                return new(errorBuilder);
            }

            if (!this.Data.OciArtifactModuleAliasesMock.TryGetValue(aliasName, out var alias))
            {
                // Names the leaf configuration file, because that's where the alias would be added.
                return new(x => x.OciArtifactModuleAliasNameDoesNotExistInConfiguration(aliasName, configFileUri));
            }

            if (alias.MapToFilePath is null)
            {
                return new(x => x.InvalidOciArtifactModuleAliasRegistryNullOrUndefined(aliasName, alias.DeclaringConfigUri));
            }

            return new(alias);
        }

        private static bool ValidateAliasName(string aliasName, [NotNullWhen(false)] out DiagnosticBuilderDelegate? errorBuilder)
        {
            // To ensure consistency with module alias, we're referring to the same regex for validating alias names
            if (!ModuleAliasesConfiguration.ModuleAliasNameRegex().IsMatch(aliasName))
            {
                errorBuilder = x => x.InvalidModuleAliasName(aliasName);
                return false;
            }

            errorBuilder = null;
            return true;
        }
    }
}
