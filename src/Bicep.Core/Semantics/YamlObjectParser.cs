// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Text;
using Newtonsoft.Json.Linq;
using SharpYaml;
using SharpYaml.Events;
using SharpYaml.Serialization;

namespace Bicep.Core.Semantics;

public class YamlObjectParser : ObjectParser
{
    // SharpYaml counts copied nodes, not the length of their scalar values.
    private const int MaxCopiedScalarCharacters = 1024 * 1024;

    private static readonly YamlSerializerOptions SerializerOptions = new()
    {
        MaxAliasExpansion = 65_536,
        MaxDepth = 64,
        ReferenceHandling = YamlReferenceHandling.None,
    };

    protected override ResultWithDiagnostic<JToken> ExtractTokenFromObject(string fileContent, IPositionable positionable)
    {
        try
        {
            if (ValidateAliasExpansion(fileContent, allowMultipleDocuments: false) is { } diagnostic)
            {
                return new(diagnostic(DiagnosticBuilder.ForPosition(positionable)));
            }

            var deserialized = YamlSerializer.Deserialize<object>(fileContent, SerializerOptions);

            return deserialized is { } ? new(JToken.FromObject(deserialized)) : new(UnparsableYaml());
        }
        catch (Exception exception) when (exception is YamlException or ArgumentException)
        {
            return new(UnparsableYaml());
        }

        Diagnostic UnparsableYaml() => DiagnosticBuilder.ForPosition(positionable).UnparsableYamlType();
    }

    public static DiagnosticBuilder.DiagnosticBuilderDelegate? ValidateAliasExpansion(string fileContent, bool allowMultipleDocuments)
    {
        // YamlReader expands aliases and skips document boundaries. Count the original text and documents first.
        var parser = Parser.CreateParser(new StringReader(fileContent), SerializerOptions.MaxDepth);
        long remainingCharacters = MaxCopiedScalarCharacters;
        var hasAliases = false;
        var documentCount = 0;

        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case DocumentStart when !allowMultipleDocuments && ++documentCount > 1:
                    return builder => builder.MultiDocumentYamlNotSupported();
                case Scalar scalar:
                    remainingCharacters += scalar.Value.Length;
                    break;
                case AnchorAlias:
                    hasAliases = true;
                    break;
            }
        }

        if (hasAliases)
        {
            var reader = YamlReader.Create(fileContent, SerializerOptions);
            while (reader.Read())
            {
                remainingCharacters -= reader.ScalarValueSpan.Length;
                if (remainingCharacters < 0)
                {
                    return builder => builder.YamlAliasExpansionLimitExceeded();
                }
            }
        }

        return null;
    }
}
