// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.TypeSystem.Providers.Extensibility;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Configuration;

public record ExtensionConfigEntry
{
    public bool BuiltIn => this.Value == "builtin:";

    public string Value { get; }

    /// <summary>
    /// The configuration file that declared this entry, which a local path is resolved against. Null for a configuration that
    /// wasn't loaded from a file.
    /// </summary>
    public IOUri? DeclaringConfigUri { get; }

    public ExtensionConfigEntry(string value, IOUri? declaringConfigUri = null)
    {
        Value = value;
        DeclaringConfigUri = declaringConfigUri;
    }

    public override string ToString()
        => Value;
}

public partial class ExtensionsConfiguration : ConfigurationSection<ImmutableDictionary<string, ExtensionConfigEntry>>, IBicepExtensionsConfiguration
{
    private ExtensionsConfiguration(ImmutableDictionary<string, ExtensionConfigEntry> data) : base(data) { }

    public static ExtensionsConfiguration Bind(JsonElement element, ConfigurationBindingContext? context = null)
    {
        context ??= ConfigurationBindingContext.None;

        var entries = ImmutableDictionary.CreateBuilder<string, ExtensionConfigEntry>();
        foreach (var (name, value) in element.ToNonNullObject<ImmutableDictionary<string, string>>())
        {
            // Every value is checked, because a local path can't be told apart from a reference until it's used.
            entries[name] = new ExtensionConfigEntry(
                value,
                context.GetDeclaringFileOfRelativePath(value, BicepConfiguration.ExtensionsKey, ConfigurationPropertyPath.Create(name)));
        }

        return new(entries.ToImmutable());
    }

    public ResultWithDiagnosticBuilder<ExtensionConfigEntry> TryGetExtensionSource(string extensionName)
    {
        if (!this.Data.TryGetValue(extensionName, out var extensionConfigEntry))
        {
            if (LanguageConstants.IdentifierComparer.Equals(extensionName, MicrosoftGraphExtensionFacts.builtInExtensionName))
            {
                return new(x => x.MicrosoftGraphBuiltinRetired(null));
            }

            return new(x => x.UnrecognizedExtension(extensionName));
        }
        return new(extensionConfigEntry);
    }

    public override void WriteTo(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        foreach (var (key, value) in this.Data)
        {
            writer.WritePropertyName(key);
            writer.WriteStringValue(value.ToString());
        }
        writer.WriteEndObject();
    }

    public bool IsSysOrBuiltIn(string extensionName)
        => extensionName == SystemNamespaceType.BuiltInName || this.Data.TryGetValue(extensionName)?.BuiltIn == true;

    public IEnumerable<string> ExtensionAliases => this.Data.Keys;
}
