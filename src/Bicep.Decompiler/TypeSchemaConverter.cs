// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Bicep.Core;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.Syntax;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.BicepHelpers;
using Bicep.Decompiler.Exceptions;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler;

internal sealed class TypeSchemaConverter
{
    private static readonly HashSet<string> KnownTypeSchemaProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "type",
        "$ref",
        "nullable",
        "properties",
        "additionalProperties",
        "items",
        "prefixItems",
        "allowedValues",
        "discriminator",
        "minValue",
        "maxValue",
        "minLength",
        "maxLength",
        "metadata",
        "comments",
    };

    private readonly Func<string, (string? WildcardAlias, string TypeName)?> tryLookupType;
    private readonly Func<string, bool> isSymbolShadowed;
    private readonly Func<JToken?, SyntaxBase?> tryParseJToken;

    public TypeSchemaConverter(
        Func<string, (string? WildcardAlias, string TypeName)?> tryLookupType,
        Func<string, bool> isSymbolShadowed,
        Func<JToken?, SyntaxBase?> tryParseJToken)
    {
        this.tryLookupType = tryLookupType;
        this.isSymbolShadowed = isSymbolShadowed;
        this.tryParseJToken = tryParseJToken;
    }

    public DecoratorSyntax CreateDecorator(string name, params SyntaxBase[] arguments)
        => isSymbolShadowed(name)
            ? new DecoratorSyntax(SyntaxFactory.AtToken, SyntaxFactory.CreateInstanceFunctionCall(SyntaxFactory.CreateVariableAccess("sys"), name, arguments))
            : SyntaxFactory.CreateDecorator(name, arguments);

    public IEnumerable<SyntaxBase> ProcessMetadataDescription(JObject parent)
        => ProcessDecoratorsWithTransform(
            ["metadata"],
            parent,
            input => input.value is ObjectSyntax metadataObject &&
                metadataObject.TryGetPropertyByName("description") is { } descriptionProperty
                ? ("description", descriptionProperty.Value)
                : null);

    public SyntaxBase ParseTypeSchema(
        JObject schemaObj,
        bool allowAllowedValuesAsUnion,
        out List<SyntaxBase> decoratorsAndNewLines,
        IReadOnlySet<string>? additionalAllowedProperties = null)
    {
        foreach (var prop in schemaObj.Properties())
        {
            if (!KnownTypeSchemaProperties.Contains(prop.Name) &&
                additionalAllowedProperties?.Contains(prop.Name) != true)
            {
                throw new ConversionFailedException($"Unrecognized type schema property '{prop.Name}'.", prop);
            }
        }

        string? typeProp = null;
        if (TemplateHelpers.GetProperty(schemaObj, "type") is { } typeProperty)
        {
            typeProp = TemplateHelpers.AssertString(typeProperty.Value, "Expected \"type\" to be a string.");
        }

        var useAllowedDecorator = ShouldUseAllowedDecorator(schemaObj, allowAllowedValuesAsUnion);
        decoratorsAndNewLines = ExtractTypeDecorators(schemaObj, typeProp, useAllowedDecorator);

        bool? nullableBool = null;
        if (TemplateHelpers.GetProperty(schemaObj, "nullable") is { } nullableProp)
        {
            if (nullableProp.Value is not JValue { Type: JTokenType.Boolean } nullableVal)
            {
                throw new ConversionFailedException("Expected \"nullable\" to be a boolean.", nullableProp);
            }

            nullableBool = nullableVal.Value<bool>();
        }

        var isNullable = nullableBool == true;
        var typeSyntax = ParseCoreTypeSyntax(schemaObj, typeProp, useAllowedDecorator, isNullable, decoratorsAndNewLines);

        if (nullableBool == true)
        {
            var baseType = typeSyntax is UnionTypeSyntax
                ? new ParenthesizedTypeSyntax(SyntaxFactory.LeftParenToken, typeSyntax, SyntaxFactory.RightParenToken)
                : typeSyntax;

            typeSyntax = new NullableTypeSyntax(baseType, SyntaxFactory.QuestionToken);
        }
        else if (nullableBool == false &&
            (TemplateHelpers.HasProperty(schemaObj, "$ref") || TryGetResourceDerivedTypeInfo(schemaObj) is not null))
        {
            var baseType = typeSyntax is UnionTypeSyntax
                ? new ParenthesizedTypeSyntax(SyntaxFactory.LeftParenToken, typeSyntax, SyntaxFactory.RightParenToken)
                : typeSyntax;

            typeSyntax = new NonNullableTypeSyntax(baseType, SyntaxFactory.ExclamationToken);
        }

        return typeSyntax;
    }

    private static bool ShouldUseAllowedDecorator(JObject schemaObj, bool allowAllowedValuesAsUnion)
    {
        if (allowAllowedValuesAsUnion ||
            !TemplateHelpers.HasProperty(schemaObj, "type") ||
            !TemplateHelpers.HasProperty(schemaObj, "allowedValues"))
        {
            return false;
        }

        return !TemplateHelpers.HasProperty(schemaObj, "$ref") &&
            !TemplateHelpers.HasProperty(schemaObj, "properties") &&
            !TemplateHelpers.HasProperty(schemaObj, "items") &&
            !TemplateHelpers.HasProperty(schemaObj, "prefixItems") &&
            !TemplateHelpers.HasProperty(schemaObj, "discriminator") &&
            TemplateHelpers.GetProperty(schemaObj, "additionalProperties")?.Value is not JObject;
    }

    private List<SyntaxBase> ExtractTypeDecorators(JObject schemaObj, string? typeProp, bool useAllowedDecorator)
    {
        // Metadata/description should be first
        var decoratorsAndNewLines = ProcessMetadataDescription(schemaObj).ToList();
        decoratorsAndNewLines.AddRange(ProcessMetadataMiscProperties(schemaObj));

        if (TemplateHelpers.GetNestedProperty(schemaObj, "metadata", LanguageConstants.MetadataExportedPropertyName) is JValue { Type: JTokenType.Boolean } exportedVal &&
            exportedVal.Value<bool>())
        {
            decoratorsAndNewLines.Add(CreateDecorator(LanguageConstants.ExportPropertyName));
            decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
        }

        string[] constraintDecorators = useAllowedDecorator
            ? ["minValue", "maxValue", "minLength", "maxLength", "allowedValues"]
            : ["minValue", "maxValue", "minLength", "maxLength"];

        decoratorsAndNewLines.AddRange(
            ProcessDecoratorsWithTransform(
                constraintDecorators,
                schemaObj,
                input => (input.name == "allowedValues" ? LanguageConstants.ParameterAllowedPropertyName : input.name, input.value)));

        if (TemplateHelpers.GetProperty(schemaObj, "additionalProperties") is { } addlPropsProp)
        {
            if (addlPropsProp.Value is JValue { Type: JTokenType.Boolean } addlPropsBool)
            {
                if (!addlPropsBool.Value<bool>())
                {
                    decoratorsAndNewLines.Add(CreateDecorator(LanguageConstants.ParameterSealedPropertyName));
                    decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
                }
            }
            else if (addlPropsProp.Value is not JObject)
            {
                throw new ConversionFailedException("Expected \"additionalProperties\" to be a boolean or object.", addlPropsProp);
            }
        }

        if (string.Equals(typeProp, "securestring", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(typeProp, "secureobject", StringComparison.OrdinalIgnoreCase))
        {
            decoratorsAndNewLines.Add(CreateDecorator(LanguageConstants.ParameterSecurePropertyName));
            decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
        }

        return decoratorsAndNewLines;
    }

    private SyntaxBase ParseCoreTypeSyntax(JObject schemaObj, string? typeProp, bool useAllowedDecorator, bool isNullable, List<SyntaxBase> decoratorsAndNewLines)
    {
        if (TryParseResourceDerivedType(schemaObj) is { } resourceDerivedTypeSyntax)
        {
            return resourceDerivedTypeSyntax;
        }

        if (TemplateHelpers.GetProperty(schemaObj, "$ref") is { } refProperty)
        {
            var refString = TemplateHelpers.AssertString(refProperty.Value, "Expected \"$ref\" to be a string.");
            return ParseTypeRef(refString, schemaObj);
        }

        if (TemplateHelpers.GetProperty(schemaObj, "discriminator") is { } discriminatorProp)
        {
            var discriminatorObj = TemplateHelpers.AssertObject(discriminatorProp.Value, "Expected \"discriminator\" to be an object.");
            var propertyName = TemplateHelpers.AssertString(TemplateHelpers.AssertRequiredProperty(discriminatorObj, "propertyName"));
            var mappingObj = TemplateHelpers.AssertObject(TemplateHelpers.AssertRequiredProperty(discriminatorObj, "mapping"));

            var unionMembers = new List<SyntaxBase>();
            var seenDerivedDiscriminators = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mappingProp in mappingObj.Properties())
            {
                var memberObj = TemplateHelpers.AssertObject(mappingProp.Value);
                if (TryGetResourceDerivedTypeInfo(memberObj) is { } derivedInfo &&
                    derivedInfo.Segments.Length >= 3 &&
                    derivedInfo.Segments[^3] == "discriminator" &&
                    derivedInfo.Segments[^2] == "mapping")
                {
                    var parentSegments = derivedInfo.Segments[..^3];
                    var key = $"{(derivedInfo.IsOutput ? "out" : "in")}:{derivedInfo.ResourceTypeString}#{string.Join('/', parentSegments)}";
                    if (seenDerivedDiscriminators.Add(key))
                    {
                        var parentSyntax = TryBuildResourceDerivedTypeSyntax(derivedInfo.ResourceTypeString, derivedInfo.IsOutput, parentSegments)
                            ?? throw new ConversionFailedException($"Unsupported resource-derived discriminator pointer on member '{mappingProp.Name}'.", memberObj);
                        unionMembers.Add(parentSyntax);
                    }

                    continue;
                }

                var memberType = ParseTypeSchema(memberObj, allowAllowedValuesAsUnion: true, out var memberDecorators);
                if (memberDecorators.Count > 0)
                {
                    throw new ConversionFailedException($"Type decorators are not supported on discriminated union member '{mappingProp.Name}'.", memberObj);
                }

                unionMembers.Add(memberType);
            }

            if (unionMembers.Count > 1 || seenDerivedDiscriminators.Count == 0)
            {
                decoratorsAndNewLines.Add(CreateDecorator(LanguageConstants.TypeDiscriminatorDecoratorName, SyntaxFactory.CreateStringLiteral(propertyName)));
                decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
            }

            return CreateUnionType(unionMembers, mappingObj);
        }

        if (!useAllowedDecorator && TemplateHelpers.GetProperty(schemaObj, "allowedValues") is { } allowedValuesProp)
        {
            var allowedValuesArray = TemplateHelpers.AssertArray(allowedValuesProp.Value, "Expected \"allowedValues\" to be an array.");
            if (string.Equals(typeProp, "array", StringComparison.OrdinalIgnoreCase))
            {
                return allowedValuesArray.Count > 0 && allowedValuesArray.All(x => x is JArray)
                    ? CreateUnionType(allowedValuesArray.Select(ParseLiteralType), allowedValuesArray)
                    : CreateArrayType(CreateUnionType(allowedValuesArray.Select(ParseLiteralType), allowedValuesArray));
            }

            // Older Bicep builds included `null` inside `allowedValues` when `nullable: true` was set;
            // skip it so we emit `('a' | 'b')?` rather than `('a' | 'b' | null)?`.
            var literalValues = isNullable
                ? allowedValuesArray.Where(x => x.Type != JTokenType.Null)
                : allowedValuesArray;
            return CreateUnionType(literalValues.Select(ParseLiteralType), allowedValuesArray);
        }

        if (TemplateHelpers.GetProperty(schemaObj, "prefixItems") is { } prefixItemsProp)
        {
            var tupleItemsProp = TemplateHelpers.GetProperty(schemaObj, "items");
            if (tupleItemsProp?.Value is not JValue { Type: JTokenType.Boolean } itemsBool || itemsBool.Value<bool>())
            {
                throw new ConversionFailedException("Tuple schemas with \"prefixItems\" require \"items\": false.", tupleItemsProp ?? prefixItemsProp);
            }

            var prefixItemsArray = TemplateHelpers.AssertArray(prefixItemsProp.Value, "Expected \"prefixItems\" to be an array.");
            var children = new List<SyntaxBase> { SyntaxFactory.NewlineToken };
            foreach (var item in prefixItemsArray)
            {
                var itemType = ParseTypeSchema(TemplateHelpers.AssertObject(item), allowAllowedValuesAsUnion: true, out var itemDecorators);
                children.Add(new TupleTypeItemSyntax(itemDecorators, itemType));
                children.Add(SyntaxFactory.NewlineToken);
            }

            return new TupleTypeSyntax(SyntaxFactory.LeftSquareToken, children, SyntaxFactory.RightSquareToken);
        }

        if (TemplateHelpers.GetProperty(schemaObj, "items") is { } itemsProp)
        {
            var itemsObj = TemplateHelpers.AssertObject(itemsProp.Value, "Expected \"items\" to be an object.");
            var itemType = ParseTypeSchema(itemsObj, allowAllowedValuesAsUnion: true, out var itemDecorators);
            if (itemDecorators.Count > 0)
            {
                throw new ConversionFailedException("Type decorators are not supported on array item types.", itemsObj);
            }

            return CreateArrayType(itemType);
        }

        if (TemplateHelpers.GetProperty(schemaObj, "properties") is not null ||
            TemplateHelpers.GetProperty(schemaObj, "additionalProperties")?.Value is JObject)
        {
            var children = new List<SyntaxBase> { SyntaxFactory.NewlineToken };
            if (TemplateHelpers.GetProperty(schemaObj, "properties") is { } propsProp)
            {
                var propsObj = TemplateHelpers.AssertObject(propsProp.Value, "Expected \"properties\" to be an object.");
                foreach (var prop in propsObj.Properties())
                {
                    var propType = ParseTypeSchema(TemplateHelpers.AssertObject(prop.Value), allowAllowedValuesAsUnion: true, out var propDecorators);
                    children.Add(new ObjectTypePropertySyntax(propDecorators, SyntaxFactory.CreateObjectPropertyKey(prop.Name), SyntaxFactory.ColonToken, propType));
                    children.Add(SyntaxFactory.NewlineToken);
                }
            }

            if (TemplateHelpers.GetProperty(schemaObj, "additionalProperties")?.Value is JObject addlPropsObj)
            {
                var addlType = ParseTypeSchema(addlPropsObj, allowAllowedValuesAsUnion: true, out var addlDecorators);
                children.Add(new ObjectTypeAdditionalPropertiesSyntax(addlDecorators, SyntaxFactory.AsteriskToken, SyntaxFactory.ColonToken, addlType));
                children.Add(SyntaxFactory.NewlineToken);
            }

            return new ObjectTypeSyntax(SyntaxFactory.LeftBraceToken, children, SyntaxFactory.RightBraceToken);
        }

        if (typeProp is not null)
        {
            switch (typeProp.ToLowerInvariant())
            {
                case "securestring":
                    return CreatePrimitiveTypeSyntax("string");
                case "secureobject":
                    return CreatePrimitiveTypeSyntax("object");
                case "__bicep_replace":
                    var fixupToken = SyntaxHelpers.CreatePlaceholderToken(TokenType.Identifier, "TODO: fill in correct type");
                    return new TypeVariableAccessSyntax(new(fixupToken));
                default:
                    return CreatePrimitiveTypeSyntax(typeProp.ToLowerInvariant());
            }
        }

        return new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("any"));
    }

    private SyntaxBase CreatePrimitiveTypeSyntax(string primitiveTypeName)
        => isSymbolShadowed(primitiveTypeName)
            ? new TypePropertyAccessSyntax(
                new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("sys")),
                SyntaxFactory.DotToken,
                SyntaxFactory.CreateIdentifier(primitiveTypeName))
            : new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier(primitiveTypeName));

    private static bool IsInternalBicepMetadataProperty(string? propertyName)
        => propertyName is not null && propertyName.StartsWith("__bicep_", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<SyntaxBase> ProcessDecoratorsWithTransform(
        IEnumerable<string> functionNames,
        JObject parent,
        Func<(string name, SyntaxBase value), (string name, SyntaxBase value)?> transformFunc)
    {
        foreach (var functionName in functionNames)
        {
            var expressionValue = TemplateHelpers.GetProperty(parent, functionName)?.Value;
            if (tryParseJToken(expressionValue) is SyntaxBase expression &&
                transformFunc((functionName, expression)) is { } transformOutput)
            {
                var (newFunctionName, newExpression) = transformOutput;

                yield return CreateDecorator(newFunctionName, newExpression);
                yield return SyntaxFactory.NewlineToken;
            }
        }
    }

    private IEnumerable<SyntaxBase> ProcessMetadataMiscProperties(JObject parent)
        => ProcessDecoratorsWithTransform(
            ["metadata"],
            parent,
            input =>
            {
                if (input.value is ObjectSyntax metadataObject)
                {
                    var properties = metadataObject.Properties.Where(x =>
                        !LanguageConstants.IdentifierComparer.Equals(x.TryGetKeyText(), "description") && !IsInternalBicepMetadataProperty(x.TryGetKeyText())).ToArray();
                    if (properties.Length == 0 && metadataObject.Properties.Any())
                    {
                        return null;
                    }
                    return ("metadata", properties.Length > 1
                        ? SyntaxFactory.CreateObject(properties)
                        : new ObjectSyntax(metadataObject.OpenBrace, properties, metadataObject.CloseBrace));
                }

                return null;
            });

    private static SyntaxBase CreateArrayType(SyntaxBase elementType)
    {
        if (elementType is UnionTypeSyntax or NullableTypeSyntax or NonNullableTypeSyntax)
        {
            elementType = new ParenthesizedTypeSyntax(SyntaxFactory.LeftParenToken, elementType, SyntaxFactory.RightParenToken);
        }

        return new ArrayTypeSyntax(new ArrayTypeMemberSyntax(elementType), SyntaxFactory.LeftSquareToken, SyntaxFactory.RightSquareToken);
    }

    private static SyntaxBase CreateUnionType(IEnumerable<SyntaxBase> members, JToken sourceToken)
    {
        var memberArray = members.ToArray();
        if (memberArray.Length == 0)
        {
            throw new ConversionFailedException("Expected at least one union type member.", sourceToken);
        }

        if (memberArray.Length == 1)
        {
            return memberArray[0];
        }

        var children = new List<SyntaxBase>();
        for (var i = 0; i < memberArray.Length; i++)
        {
            if (i > 0)
            {
                children.Add(SyntaxFactory.PipeToken);
            }

            children.Add(new UnionTypeMemberSyntax(memberArray[i]));
        }

        return new UnionTypeSyntax(children);
    }

    private static SyntaxBase ParseLiteralType(JToken token)
        => token switch
        {
            JValue { Type: JTokenType.String } s => new StringTypeLiteralSyntax(
                [SyntaxFactory.CreateStringLiteralToken(s.ToString(CultureInfo.InvariantCulture))],
                [],
                [s.ToString(CultureInfo.InvariantCulture)]),
            JValue { Type: JTokenType.Integer } i => i.Value<long>() switch
            {
                >= 0 and var pos => new IntegerTypeLiteralSyntax(
                    SyntaxFactory.CreateFreeformToken(TokenType.Integer, pos.ToString(CultureInfo.InvariantCulture)),
                    (ulong)pos),
                var neg => new UnaryTypeOperationSyntax(
                    SyntaxFactory.MinusToken,
                    new IntegerTypeLiteralSyntax(
                        SyntaxFactory.CreateFreeformToken(TokenType.Integer, unchecked((ulong)-neg).ToString(CultureInfo.InvariantCulture)),
                        unchecked((ulong)-neg))),
            },
            JValue { Type: JTokenType.Boolean } b => new BooleanTypeLiteralSyntax(b.Value<bool>() ? SyntaxFactory.TrueKeywordToken : SyntaxFactory.FalseKeywordToken, b.Value<bool>()),
            JValue { Type: JTokenType.Null } => new NullTypeLiteralSyntax(SyntaxFactory.NullKeywordToken),
            JArray arr => new TupleTypeSyntax(
                SyntaxFactory.LeftSquareToken,
                arr.Select(item => (SyntaxBase)new TupleTypeItemSyntax([], ParseLiteralType(item)))
                    .SelectMany(item => new[] { SyntaxFactory.NewlineToken, item })
                    .Append(SyntaxFactory.NewlineToken),
                SyntaxFactory.RightSquareToken),
            JObject obj => new ObjectTypeSyntax(
                SyntaxFactory.LeftBraceToken,
                obj.Properties()
                    .Select(prop => (SyntaxBase)new ObjectTypePropertySyntax([], SyntaxFactory.CreateObjectPropertyKey(prop.Name), SyntaxFactory.ColonToken, ParseLiteralType(prop.Value)))
                    .SelectMany(prop => new[] { SyntaxFactory.NewlineToken, prop })
                    .Append(SyntaxFactory.NewlineToken),
                SyntaxFactory.RightBraceToken),
            _ => throw new ConversionFailedException($"Unrecognized literal type token {token.Type}", token),
        };

    private static SyntaxBase? TryApplyTypePointerSegments(SyntaxBase current, IReadOnlyList<string> segments, int startIndex)
    {
        var i = startIndex;
        while (i < segments.Count)
        {
            switch (segments[i])
            {
                case "properties" when i + 1 < segments.Count:
                    var propName = segments[i + 1];
                    current = Lexer.IsValidIdentifier(propName)
                        ? new TypePropertyAccessSyntax(current, SyntaxFactory.DotToken, SyntaxFactory.CreateIdentifier(propName))
                        : new TypeArrayAccessSyntax(current, SyntaxFactory.LeftSquareToken, SyntaxFactory.CreateStringLiteral(propName), SyntaxFactory.RightSquareToken);
                    i += 2;
                    break;
                case "items":
                    current = new TypeItemsAccessSyntax(current, SyntaxFactory.LeftSquareToken, SyntaxFactory.AsteriskToken, SyntaxFactory.RightSquareToken);
                    i += 1;
                    break;
                case "prefixItems" when i + 1 < segments.Count && ulong.TryParse(segments[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index):
                    current = new TypeArrayAccessSyntax(current, SyntaxFactory.LeftSquareToken, SyntaxFactory.CreateIntegerLiteral(index), SyntaxFactory.RightSquareToken);
                    i += 2;
                    break;
                case "additionalProperties":
                    current = new TypeAdditionalPropertiesAccessSyntax(current, SyntaxFactory.DotToken, SyntaxFactory.AsteriskToken);
                    i += 1;
                    break;
                default:
                    return null;
            }
        }

        return current;
    }

    private static (string ResourceTypeString, bool IsOutput, string[] Segments)? TryGetResourceDerivedTypeInfo(JObject schemaObj)
    {
        var derivedMeta = TemplateHelpers.GetNestedProperty(schemaObj, "metadata", LanguageConstants.MetadataResourceDerivedTypePropertyName);
        if (derivedMeta is null)
        {
            return null;
        }

        string? source;
        var isOutput = false;
        if (derivedMeta is JObject metaObj)
        {
            source = TemplateHelpers.GetProperty(metaObj, LanguageConstants.MetadataResourceDerivedTypePointerPropertyName)?.Value.Value<string>();
            isOutput = TemplateHelpers.GetProperty(metaObj, LanguageConstants.MetadataResourceDerivedTypeOutputFlagName)?.Value is JValue { Type: JTokenType.Boolean } outVal &&
                outVal.Value<bool>();
        }
        else if (derivedMeta is JValue { Type: JTokenType.String } metaStr)
        {
            source = metaStr.Value<string>();
        }
        else
        {
            return null;
        }

        if (string.IsNullOrEmpty(source))
        {
            return null;
        }

        var hashIndex = source.IndexOf('#');
        var resourceTypeString = hashIndex >= 0 ? source[..hashIndex] : source;
        var pointerPart = hashIndex >= 0 ? source[(hashIndex + 1)..] : null;
        var segments = !string.IsNullOrEmpty(pointerPart)
            ? pointerPart.Split('/').Select(StringExtensions.Rfc6901Decode).ToArray()
            : [];

        return (resourceTypeString, isOutput, segments);
    }

    private static SyntaxBase? TryBuildResourceDerivedTypeSyntax(string resourceTypeString, bool isOutput, IReadOnlyList<string> segments)
    {
        SyntaxBase current = new ParameterizedTypeInstantiationSyntax(
            SyntaxFactory.CreateIdentifier(isOutput ? LanguageConstants.TypeNameResourceOutput : LanguageConstants.TypeNameResourceInput),
            SyntaxFactory.LessThanToken,
            [new ParameterizedTypeArgumentSyntax(SyntaxFactory.CreateStringLiteral(resourceTypeString))],
            SyntaxFactory.GreaterThanToken);

        return segments.Count > 0
            ? TryApplyTypePointerSegments(current, segments, 0)
            : current;
    }

    private static SyntaxBase? TryParseResourceDerivedType(JObject schemaObj)
        => TryGetResourceDerivedTypeInfo(schemaObj) is { } info
            ? TryBuildResourceDerivedTypeSyntax(info.ResourceTypeString, info.IsOutput, info.Segments)
            : null;

    private SyntaxBase ParseTypeRef(string refString, JToken sourceToken)
    {
        const string definitionsPrefix = "#/definitions/";
        if (!refString.StartsWith(definitionsPrefix, StringComparison.Ordinal))
        {
            throw new ConversionFailedException($"Unsupported type $ref '{refString}'", sourceToken);
        }

        var segments = refString[definitionsPrefix.Length..].Split('/').Select(StringExtensions.Rfc6901Decode).ToArray();
        if (segments.Length == 0 || string.IsNullOrEmpty(segments[0]))
        {
            throw new ConversionFailedException($"Invalid type $ref '{refString}'", sourceToken);
        }

        var resolvedType = tryLookupType(segments[0])
            ?? throw new ConversionFailedException($"Unable to find type definition '{segments[0]}'", sourceToken);

        SyntaxBase current = resolvedType.WildcardAlias is { } wildcardAlias
            ? new TypePropertyAccessSyntax(
                new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier(wildcardAlias)),
                SyntaxFactory.DotToken,
                SyntaxFactory.CreateIdentifier(resolvedType.TypeName))
            : new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier(resolvedType.TypeName));

        return TryApplyTypePointerSegments(current, segments, 1)
            ?? throw new ConversionFailedException($"Unsupported type $ref path in '{refString}'", sourceToken);
    }
}
