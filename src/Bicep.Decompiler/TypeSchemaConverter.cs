// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Globalization;
using Bicep.Core;
using Bicep.Core.Parsing;
using Bicep.Core.Syntax;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.BicepHelpers;
using Bicep.Decompiler.Exceptions;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler;

internal sealed class TypeSchemaConverter
{
    private readonly Func<string, string?> tryLookupTypeName;
    private readonly Func<Func<string, JToken?>, IEnumerable<SyntaxBase>> processMetadataDescription;
    private readonly Func<Func<string, JToken?>, IEnumerable<SyntaxBase>> processMetadataMiscProperties;
    private readonly Func<IEnumerable<string>, Func<string, JToken?>, Func<(string name, SyntaxBase value), (string name, SyntaxBase value)?>, IEnumerable<SyntaxBase>> processDecoratorsWithTransform;

    public TypeSchemaConverter(
        Func<string, string?> tryLookupTypeName,
        Func<Func<string, JToken?>, IEnumerable<SyntaxBase>> processMetadataDescription,
        Func<Func<string, JToken?>, IEnumerable<SyntaxBase>> processMetadataMiscProperties,
        Func<IEnumerable<string>, Func<string, JToken?>, Func<(string name, SyntaxBase value), (string name, SyntaxBase value)?>, IEnumerable<SyntaxBase>> processDecoratorsWithTransform)
    {
        this.tryLookupTypeName = tryLookupTypeName;
        this.processMetadataDescription = processMetadataDescription;
        this.processMetadataMiscProperties = processMetadataMiscProperties;
        this.processDecoratorsWithTransform = processDecoratorsWithTransform;
    }

    public static string UnescapeJsonPointerSegment(string segment)
        => segment.Replace("~1", "/").Replace("~0", "~");

    public SyntaxBase ParseTypeSchema(JObject schemaObj, bool allowAllowedValuesAsUnion, out List<SyntaxBase> decoratorsAndNewLines)
    {
        // Metadata/description should be first
        decoratorsAndNewLines = processMetadataDescription(name => schemaObj[name]).ToList();
        decoratorsAndNewLines.AddRange(processMetadataMiscProperties(name => schemaObj[name]));

        if (TemplateHelpers.GetNestedProperty(schemaObj, "metadata", LanguageConstants.MetadataExportedPropertyName) is JValue { Type: JTokenType.Boolean } exportedVal &&
            exportedVal.Value<bool>())
        {
            decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.ExportPropertyName));
            decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
        }

        var hasComplexTypeConstruct =
            TemplateHelpers.HasProperty(schemaObj, "$ref") ||
            TemplateHelpers.HasProperty(schemaObj, "properties") ||
            TemplateHelpers.HasProperty(schemaObj, "items") ||
            TemplateHelpers.HasProperty(schemaObj, "prefixItems") ||
            TemplateHelpers.HasProperty(schemaObj, "discriminator") ||
            TemplateHelpers.GetProperty(schemaObj, "additionalProperties")?.Value is JObject;

        var useAllowedDecorator = !allowAllowedValuesAsUnion &&
            !hasComplexTypeConstruct &&
            TemplateHelpers.HasProperty(schemaObj, "type") &&
            TemplateHelpers.HasProperty(schemaObj, "allowedValues");

        string[] constraintDecorators = useAllowedDecorator
            ? ["minValue", "maxValue", "minLength", "maxLength", "allowedValues"]
            : ["minValue", "maxValue", "minLength", "maxLength"];

        decoratorsAndNewLines.AddRange(
            processDecoratorsWithTransform(
                constraintDecorators,
                name => schemaObj[name],
                input =>
                {
                    var (name, expression) = input;
                    if (name == "allowedValues")
                    {
                        name = LanguageConstants.ParameterAllowedPropertyName;
                    }

                    return (name, expression);
                }));

        if (TemplateHelpers.GetProperty(schemaObj, "additionalProperties")?.Value is JValue { Type: JTokenType.Boolean } addlPropsBool &&
            !addlPropsBool.Value<bool>())
        {
            decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.ParameterSealedPropertyName));
            decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
        }

        SyntaxBase typeSyntax;
        var typeProp = TemplateHelpers.GetProperty(schemaObj, "type")?.Value?.Value<string>();

        if (TryParseResourceDerivedType(schemaObj) is { } resourceDerivedTypeSyntax)
        {
            typeSyntax = resourceDerivedTypeSyntax;
        }
        else if (TemplateHelpers.GetProperty(schemaObj, "$ref")?.Value?.Value<string>() is { } refString)
        {
            typeSyntax = ParseTypeRef(refString, schemaObj);
        }
        else if (TemplateHelpers.GetProperty(schemaObj, "discriminator")?.Value is JObject discriminatorObj)
        {
            var propertyName = TemplateHelpers.AssertString(TemplateHelpers.AssertRequiredProperty(discriminatorObj, "propertyName"));
            var mappingObj = TemplateHelpers.AssertObject(TemplateHelpers.AssertRequiredProperty(discriminatorObj, "mapping"));

            decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.TypeDiscriminatorDecoratorName, SyntaxFactory.CreateStringLiteral(propertyName)));
            decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);

            var unionMembers = mappingObj.Properties()
                .Select(p => ParseTypeSchema(TemplateHelpers.AssertObject(p.Value), allowAllowedValuesAsUnion: true, out _))
                .ToArray();
            typeSyntax = CreateUnionType(unionMembers);
        }
        else if (!useAllowedDecorator && TemplateHelpers.GetProperty(schemaObj, "allowedValues")?.Value is JArray allowedValuesArray)
        {
            if (string.Equals(typeProp, "array", StringComparison.OrdinalIgnoreCase))
            {
                typeSyntax = allowedValuesArray.Count > 0 && allowedValuesArray.All(x => x is JArray)
                    ? CreateUnionType(allowedValuesArray.Select(ParseLiteralType))
                    : CreateArrayType(CreateUnionType(allowedValuesArray.Select(ParseLiteralType)));
            }
            else
            {
                typeSyntax = CreateUnionType(allowedValuesArray.Select(ParseLiteralType));
            }
        }
        else if (TemplateHelpers.GetProperty(schemaObj, "prefixItems")?.Value is JArray prefixItemsArray)
        {
            var children = new List<SyntaxBase> { SyntaxFactory.NewlineToken };
            foreach (var item in prefixItemsArray)
            {
                var itemType = ParseTypeSchema(TemplateHelpers.AssertObject(item), allowAllowedValuesAsUnion: true, out var itemDecorators);
                children.Add(new TupleTypeItemSyntax(itemDecorators, itemType));
                children.Add(SyntaxFactory.NewlineToken);
            }

            typeSyntax = new TupleTypeSyntax(SyntaxFactory.LeftSquareToken, children, SyntaxFactory.RightSquareToken);
        }
        else if (TemplateHelpers.GetProperty(schemaObj, "items")?.Value is JObject itemsObj)
        {
            var itemType = ParseTypeSchema(itemsObj, allowAllowedValuesAsUnion: true, out _);
            typeSyntax = CreateArrayType(itemType);
        }
        else if (TemplateHelpers.GetProperty(schemaObj, "properties")?.Value is JObject ||
            TemplateHelpers.GetProperty(schemaObj, "additionalProperties")?.Value is JObject)
        {
            var children = new List<SyntaxBase> { SyntaxFactory.NewlineToken };
            if (TemplateHelpers.GetProperty(schemaObj, "properties")?.Value is JObject propsObj)
            {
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

            typeSyntax = new ObjectTypeSyntax(SyntaxFactory.LeftBraceToken, children, SyntaxFactory.RightBraceToken);
        }
        else if (typeProp is not null)
        {
            switch (typeProp.ToLowerInvariant())
            {
                case "securestring":
                    typeSyntax = new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("string"));
                    decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.ParameterSecurePropertyName));
                    decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
                    break;
                case "secureobject":
                    typeSyntax = new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("object"));
                    decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.ParameterSecurePropertyName));
                    decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
                    break;
                case "__bicep_replace":
                    var fixupToken = SyntaxHelpers.CreatePlaceholderToken(TokenType.Identifier, "TODO: fill in correct type");
                    typeSyntax = new TypeVariableAccessSyntax(new(fixupToken));
                    break;
                default:
                    var primitiveTypeName = typeProp.ToLowerInvariant();
                    typeSyntax = tryLookupTypeName(primitiveTypeName) is not null
                        ? new TypePropertyAccessSyntax(
                            new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("sys")),
                            SyntaxFactory.DotToken,
                            SyntaxFactory.CreateIdentifier(primitiveTypeName))
                        : new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier(primitiveTypeName));
                    break;
            }
        }
        else
        {
            typeSyntax = new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("any"));
        }

        if (TemplateHelpers.GetProperty(schemaObj, "nullable")?.Value is JValue { Type: JTokenType.Boolean } nullableVal)
        {
            var baseType = typeSyntax is UnionTypeSyntax
                ? new ParenthesizedTypeSyntax(SyntaxFactory.LeftParenToken, typeSyntax, SyntaxFactory.RightParenToken)
                : typeSyntax;

            typeSyntax = nullableVal.Value<bool>()
                ? new NullableTypeSyntax(baseType, SyntaxFactory.QuestionToken)
                : new NonNullableTypeSyntax(baseType, SyntaxFactory.ExclamationToken);
        }

        return typeSyntax;
    }

    private static SyntaxBase CreateArrayType(SyntaxBase elementType)
    {
        if (elementType is UnionTypeSyntax or NullableTypeSyntax or NonNullableTypeSyntax)
        {
            elementType = new ParenthesizedTypeSyntax(SyntaxFactory.LeftParenToken, elementType, SyntaxFactory.RightParenToken);
        }

        return new ArrayTypeSyntax(new ArrayTypeMemberSyntax(elementType), SyntaxFactory.LeftSquareToken, SyntaxFactory.RightSquareToken);
    }

    private static SyntaxBase CreateUnionType(IEnumerable<SyntaxBase> members)
    {
        var memberArray = members.ToArray();
        if (memberArray.Length == 0)
        {
            return new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier("any"));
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
            JValue { Type: JTokenType.Integer } i => i.Value<long>() >= 0
                ? new IntegerTypeLiteralSyntax(SyntaxFactory.CreateFreeformToken(TokenType.Integer, i.Value<long>().ToString(CultureInfo.InvariantCulture)), (ulong)i.Value<long>())
                : new UnaryTypeOperationSyntax(
                    SyntaxFactory.MinusToken,
                    new IntegerTypeLiteralSyntax(SyntaxFactory.CreateFreeformToken(TokenType.Integer, (-i.Value<long>()).ToString(CultureInfo.InvariantCulture)), (ulong)(-i.Value<long>()))),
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

    private static SyntaxBase? TryParseResourceDerivedType(JObject schemaObj)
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

        SyntaxBase current = new ParameterizedTypeInstantiationSyntax(
            SyntaxFactory.CreateIdentifier(isOutput ? LanguageConstants.TypeNameResourceOutput : LanguageConstants.TypeNameResourceInput),
            SyntaxFactory.LessThanToken,
            [new ParameterizedTypeArgumentSyntax(SyntaxFactory.CreateStringLiteral(resourceTypeString))],
            SyntaxFactory.GreaterThanToken);

        if (!string.IsNullOrEmpty(pointerPart))
        {
            var segments = pointerPart.Split('/').Select(UnescapeJsonPointerSegment).ToArray();
            return TryApplyTypePointerSegments(current, segments, 0);
        }

        return current;
    }

    private SyntaxBase ParseTypeRef(string refString, JToken sourceToken)
    {
        const string definitionsPrefix = "#/definitions/";
        if (!refString.StartsWith(definitionsPrefix, StringComparison.Ordinal))
        {
            throw new ConversionFailedException($"Unsupported type $ref '{refString}'", sourceToken);
        }

        var segments = refString[definitionsPrefix.Length..].Split('/').Select(UnescapeJsonPointerSegment).ToArray();
        if (segments.Length == 0 || string.IsNullOrEmpty(segments[0]))
        {
            throw new ConversionFailedException($"Invalid type $ref '{refString}'", sourceToken);
        }

        var rootName = tryLookupTypeName(segments[0])
            ?? throw new ConversionFailedException($"Unable to find type definition '{segments[0]}'", sourceToken);

        SyntaxBase current = new TypeVariableAccessSyntax(SyntaxFactory.CreateIdentifier(rootName));

        return TryApplyTypePointerSegments(current, segments, 1)
            ?? throw new ConversionFailedException($"Unsupported type $ref path in '{refString}'", sourceToken);
    }
}
