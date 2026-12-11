// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Azure.Deployments.Core.Definitions.Identifiers;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Azure.Deployments.Expression.Extensions;
using Azure.Deployments.Templates.Expressions;
using Bicep.Core;
using Bicep.Core.Artifacts;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.BicepHelpers;
using Bicep.Decompiler.Exceptions;
using Bicep.IO.Abstraction;
using Microsoft.WindowsAzure.ResourceStack.Common.Extensions;
using Microsoft.WindowsAzure.ResourceStack.Common.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler
{
    public class TemplateConverter
    {
        private readonly record struct ResourceEntry(string? SymbolicName, JObject Resource);

        private const string ResourceCopyLoopIndexVar = "i";
        private const string PropertyCopyLoopIndexVar = "j";

        private ISourceFileFactory sourceFileFactory;
        private INamingResolver nameResolver;
        private readonly ActiveSourceFileSet workspace;
        private readonly IOUri bicepFileUri;
        private readonly JObject template;
        private readonly Dictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule;
        private readonly HashSet<string> moduleIdentifiers = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> extensibleResourceIdentifiers = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> azExtensionAliases = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (JObject? TypeSchema, string? Description)> exportedVariablesByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(NameType NameType, string RawName), string> importedSymbolAliases = new();
        private readonly TypeSchemaConverter typeSchemaConverter;
        private readonly DecompileOptions options;
        private bool allowResourceReferences = true;

        private TemplateConverter(ISourceFileFactory sourceFileFactory, ActiveSourceFileSet workspace, IOUri bicepFileUri, JObject template, Dictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule, DecompileOptions options)
        {
            this.sourceFileFactory = sourceFileFactory;
            this.workspace = workspace;
            this.bicepFileUri = bicepFileUri;
            this.template = template;
            this.nameResolver = new UniqueNamingResolver();
            this.jsonTemplateUrisByModule = jsonTemplateUrisByModule;
            this.options = options;
            this.typeSchemaConverter = new TypeSchemaConverter(
                name => TryLookupSymbolName(NameType.Type, name),
                ProcessMetadataDescription,
                ProcessMetadataMiscProperties,
                ProcessDecoratorsWithTransform);
        }

        public static (ProgramSyntax programSyntax, IReadOnlyDictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule) DecompileTemplate(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            JObject templateObject,
            DecompileOptions options)
        {
            var instance = new TemplateConverter(
                sourceFileFactory,
                workspace,
                bicepFileUri,
                templateObject,
                new(),
                options);

            return (instance.Parse(), instance.jsonTemplateUrisByModule);
        }

        public static (ProgramSyntax programSyntax, IReadOnlyDictionary<ModuleDeclarationSyntax, IOUri> jsonTemplateUrisByModule) DecompileTemplate(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            string content,
            DecompileOptions options)
        {
            JObject templateObject = JTokenHelpers.LoadJson(content, JObject.Load, options.IgnoreTrailingInput);
            return DecompileTemplate(sourceFileFactory, workspace, bicepFileUri, templateObject, options);
        }

        public static SyntaxBase? DecompileJsonValue(
            ISourceFileFactory sourceFileFactory,
            ActiveSourceFileSet workspace,
            IOUri bicepFileUri,
            string jsonInput,
            DecompileOptions options)
        {
            JToken jToken = JTokenHelpers.LoadJson(jsonInput, JToken.Load, options.IgnoreTrailingInput);

            var instance = new TemplateConverter(
                sourceFileFactory,
                workspace,
                bicepFileUri,
                new JObject(),
                new(),
                options);

            return instance.ParseJToken(jToken);
        }

        private bool IsExtensibleResource(JObject resource)
        {
            var alias = (TemplateHelpers.GetProperty(resource, "import") ?? TemplateHelpers.GetProperty(resource, "extension"))?.Value.ToString();
            return alias is not null && !azExtensionAliases.Contains(alias);
        }

        private void RegisterNames(IEnumerable<JProperty> parameters, IEnumerable<JProperty> definitions, IEnumerable<ResourceEntry> resources, IEnumerable<(string name, JToken value, bool isCopyVariable)> variables, IEnumerable<JProperty> outputs, IEnumerable<(string @namespace, string name, JObject declaration)> functions)
        {
            // Register names in order: parameters, outputs, definitions, resources, functions, variables to deal with naming clashes.
            // This avoids renaming 'external' template symbolic names (params & outputs) where possible,
            // and prioritizes picking a shorter resource name over a shorter variable name.

            foreach (var parameter in parameters)
            {
                if (nameResolver.TryRequestName(NameType.Parameter, parameter.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for parameter {parameter.Name}", parameter);
                }
            }

            foreach (var output in outputs)
            {
                if (nameResolver.TryRequestName(NameType.Output, output.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for output {output.Name}", output);
                }
            }

            foreach (var definition in definitions)
            {
                if (nameResolver.TryRequestName(NameType.Type, definition.Name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for type {definition.Name}", definition);
                }
            }

            foreach (var (symbolicName, resource) in resources)
            {
                var isExtensible = IsExtensibleResource(resource);
                string typeString;
                string? identifier;
                if (symbolicName is not null)
                {
                    var (parsedType, nameString, _) = TemplateHelpers.ParseSymbolicResource(resource, isExtensible);
                    typeString = parsedType;
                    var nameExpression = nameString is not null ? ExpressionHelpers.ParseExpression(nameString) : null;
                    identifier = nameResolver.TryRequestResourceName(symbolicName, typeString, nameExpression);
                    if (identifier == null)
                    {
                        throw new ConversionFailedException($"Unable to pick unique name for resource {symbolicName}", resource);
                    }
                }
                else
                {
                    var (parsedType, nameString, _) = TemplateHelpers.ParseResource(resource);
                    typeString = parsedType;
                    identifier = nameResolver.TryRequestResourceName(typeString, ExpressionHelpers.ParseExpression(nameString));
                    if (identifier == null)
                    {
                        throw new ConversionFailedException($"Unable to pick unique name for resource {typeString} {nameString}", resource);
                    }
                }

                if (StringComparer.OrdinalIgnoreCase.Equals(typeString, "Microsoft.Resources/deployments"))
                {
                    moduleIdentifiers.Add(identifier);
                }
                else if (isExtensible)
                {
                    extensibleResourceIdentifiers.Add(identifier);
                }
            }

            foreach (var (@namespace, name, function) in functions)
            {
                var functionName = GetBicepFunctionName(@namespace, name);
                if (nameResolver.TryRequestName(NameType.Function, functionName) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for function {name}", function);
                }
            }

            foreach (var (name, value, _) in variables)
            {
                if (nameResolver.TryRequestName(NameType.Variable, name) == null)
                {
                    throw new ConversionFailedException($"Unable to pick unique name for variable {name}", value);
                }
            }
        }

        private LanguageExpression InlineVariablesRecursive(LanguageExpression original)
        {
            if (original is not FunctionExpression functionExpression)
            {
                return original;
            }

            if (functionExpression.Function == "variables" && functionExpression.Parameters.Length == 1 && functionExpression.Parameters[0] is JTokenExpression variableNameExpression)
            {
                var variableVal = template["variables"]?[variableNameExpression.Value.ToString()];

                if (variableVal == null)
                {
                    throw new ArgumentException($"Unable to resolve variable {variableNameExpression.Value}");
                }

                if (variableVal.Type == JTokenType.String && variableVal.ToObject<string>() is string stringValue)
                {
                    var variableExpression = ExpressionHelpers.ParseExpression(stringValue);

                    return InlineVariablesRecursive(variableExpression);
                }
            }

            var inlinedParameters = functionExpression.Parameters.Select(p => InlineVariablesRecursive(p));

            return new FunctionExpression(
                functionExpression.Function,
                [.. inlinedParameters],
                functionExpression.Properties);
        }

        private LanguageExpression InlineVariables(LanguageExpression original)
        {
            var inlined = InlineVariablesRecursive(original);

            return ExpressionHelpers.FlattenStringOperations(inlined);
        }

        private string? TryLookupSymbolName(NameType nameType, string name)
            => importedSymbolAliases.TryGetValue((nameType, name), out var importedAlias)
                ? importedAlias
                : nameResolver.TryLookupName(nameType, name);

        private (string bicepName, LanguageExpression? indexExpression)? TryLookupSymbolicResource(LanguageExpression expression)
        {
            if (!allowResourceReferences)
            {
                return null;
            }

            var flattened = ExpressionHelpers.FlattenStringOperations(expression);

            if (flattened is JTokenExpression { Value.Type: JTokenType.String } stringToken)
            {
                var str = stringToken.Value.ToString();
                if (nameResolver.TryLookupSymbolicName(str) is { } directName)
                {
                    return (directName, null);
                }

                if (str.EndsWith(']') && str.IndexOf('[') is int openBracketIndex and > 0)
                {
                    var symName = str[..openBracketIndex];
                    var indexStr = str[(openBracketIndex + 1)..^1];
                    if (long.TryParse(indexStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var indexVal) &&
                        nameResolver.TryLookupSymbolicName(symName) is { } indexedName)
                    {
                        return (indexedName, new JTokenExpression(indexVal));
                    }
                }
            }
            else if (flattened is FunctionExpression concatExpr &&
                concatExpr.IsNamed("concat") &&
                concatExpr.Parameters.Length == 3 &&
                ExpressionHelpers.TryGetStringValue(concatExpr.Parameters[0]) is { } prefix &&
                prefix.EndsWith('[') &&
                ExpressionHelpers.TryGetStringValue(concatExpr.Parameters[2]) == "]")
            {
                var symName = prefix[..^1];
                if (nameResolver.TryLookupSymbolicName(symName) is { } indexedName)
                {
                    return (indexedName, concatExpr.Parameters[1]);
                }
            }

            return null;
        }

        private SyntaxBase CreateResourceReferenceSyntax(string bicepName, LanguageExpression? indexExpression)
        {
            SyntaxBase syntax = new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(bicepName));
            if (indexExpression is not null)
            {
                syntax = new ArrayAccessSyntax(
                    syntax,
                    SyntaxFactory.LeftSquareToken,
                    null,
                    null,
                    ParseLanguageExpression(indexExpression),
                    SyntaxFactory.RightSquareToken);
            }

            return syntax;
        }

        private string? TryLookupResource(LanguageExpression expression)
        {
            if (!allowResourceReferences)
            {
                return null;
            }

            var normalizedForm = ExpressionHelpers.TryGetResourceNormalizedForm(expression);
            if (normalizedForm is null)
            {
                // try to look it up without the type string, using the expression as-is as the name
                // it's fairly common to refer to another resource by name only
                return nameResolver.TryLookupResourceName(null, expression);
            }

            return nameResolver.TryLookupResourceName(normalizedForm.Value.typeString, normalizedForm.Value.nameExpression);
        }

        private SyntaxBase? TryParseJToken(JToken? value)
            => value is null ? null : ParseJToken(value);

        private SyntaxBase ParseJToken(JToken? value)
            => value switch
            {
                JObject jObject => ParseJObject(jObject),
                JArray jArray => ParseJArray(jArray),
                JValue jValue => ParseJValue(jValue, permitExpressions: true),
                null => throw new ArgumentNullException(nameof(value)),
                _ => throw new ConversionFailedException($"Unrecognized token type {value.Type}", value),
            };

        private SyntaxBase ParseJTokenExpression(JTokenExpression expression)
            => expression.Value switch
            {
                // we don't want to parse expressions inside an expression - e.g. "[concat('[concat()]')]"
                JValue value => ParseJValue(value, permitExpressions: false),
                _ => throw new NotImplementedException($"Unrecognized expression {ExpressionsEngine.SerializeExpression(expression)}"),
            };

        private bool TryReplaceBannedFunction(FunctionExpression expression, [NotNullWhen(true)] out SyntaxBase? syntax)
        {
            if (SyntaxHelpers.TryGetBinaryOperatorReplacement(expression.Function) is TokenType binaryTokenType)
            {
                var binaryOperator = Operators.TokenTypeToBinaryOperator[binaryTokenType];
                switch (binaryOperator)
                {
                    // ARM actually allows >= 2 args for and(), or() and coalesce()
                    case BinaryOperator.LogicalAnd:
                    case BinaryOperator.LogicalOr:
                    case BinaryOperator.Coalesce:
                        if (expression.Parameters.Length < 2)
                        {
                            throw new ArgumentException($"Expected a minimum of 2 parameters for function {expression.Function}");
                        }
                        break;
                    default:
                        if (expression.Parameters.Length != 2)
                        {
                            throw new ArgumentException($"Expected 2 parameters for binary function {expression.Function}");
                        }
                        break;
                }

                if (expression.Properties.Any())
                {
                    throw new ArgumentException($"Expected 0 properties for binary function {expression.Function}");
                }

                var leftParameter = expression.Parameters[0];
                var rightParameter = expression.Parameters[1];
                // if token is = or != check to see if they are insensitive conditions i.e =~ or !~
                if (binaryTokenType is TokenType.Equals || binaryTokenType is TokenType.NotEquals)
                {
                    if (leftParameter is FunctionExpression leftFunctionExpression &&
                        rightParameter is FunctionExpression rightFunctionExpression &&
                        leftFunctionExpression.Function == "toLower" &&
                        rightFunctionExpression.Function == "toLower")
                    {
                        leftParameter = leftFunctionExpression.Parameters[0];
                        rightParameter = rightFunctionExpression.Parameters[0];
                        binaryTokenType = binaryTokenType == TokenType.Equals ? TokenType.EqualsInsensitive : TokenType.NotEqualsInsensitive;
                        binaryOperator = Operators.TokenTypeToBinaryOperator[binaryTokenType];
                    }
                }

                var binaryOperation = new BinaryOperationSyntax(
                    ParseLanguageExpression(leftParameter),
                    SyntaxFactory.CreateToken(binaryTokenType),
                    ParseLanguageExpression(rightParameter));

                foreach (var parameter in expression.Parameters.Skip(2))
                {
                    binaryOperation = new BinaryOperationSyntax(
                        binaryOperation,
                        SyntaxFactory.CreateToken(binaryTokenType),
                        ParseLanguageExpression(parameter));
                }

                syntax = new ParenthesizedExpressionSyntax(
                    SyntaxFactory.LeftParenToken,
                    binaryOperation,
                    SyntaxFactory.RightParenToken);
                return true;
            }

            if (SyntaxHelpers.TryGetEmptyFunctionKeywordReplacement(expression.Function) is TokenType keywordTokenType)
            {
                if (expression.Parameters.Any())
                {
                    throw new ArgumentException($"Expected 0 parameters for function {expression.Function}");
                }

                if (expression.Properties.Any())
                {
                    throw new ArgumentException($"Expected 0 properties for function {expression.Function}");
                }

                syntax = SyntaxFactory.CreateToken(keywordTokenType);
                return true;
            }

            if (expression.IsNamed("not"))
            {
                if (expression.Parameters.Length != 1)
                {
                    throw new ArgumentException($"Expected 1 parameters for unary function {expression.Function}");
                }

                if (expression.Properties.Any())
                {
                    throw new ArgumentException($"Expected 0 properties for unary function {expression.Function}");
                }

                // Check to see if the inner expression is also a function and if it is equals we can
                // simplify the expression from (!(a == b)) to (a != b)
                if (expression.Parameters[0] is FunctionExpression functionExpression)
                {
                    if (functionExpression.IsNamed("equals"))
                    {
                        return TryReplaceBannedFunction(
                            new FunctionExpression("notEquals", functionExpression.Parameters, functionExpression.Properties),
                        out syntax);
                    }

                    if (functionExpression.IsNamed("empty") &&
                        functionExpression.Parameters.Length == 1 &&
                        functionExpression.Parameters[0] is FunctionExpression targetExpr &&
                        IsTargetFullOrEmpty(targetExpr))
                    {
                        syntax = SyntaxFactory.CreateInstanceFunctionCall(
                            SyntaxFactory.CreateIdentifier(ThisNamespaceType.BuiltInName),
                            "exists");
                        return true;
                    }
                }

                syntax = new ParenthesizedExpressionSyntax(
                    SyntaxFactory.LeftParenToken,
                    new UnaryOperationSyntax(
                        SyntaxFactory.ExclamationToken,
                        ParseLanguageExpression(expression.Parameters[0])),
                    SyntaxFactory.RightParenToken);
                return true;
            }

            if (expression.IsNamed("if"))
            {
                if (expression.Parameters.Length != 3)
                {
                    throw new ArgumentException($"Expected 3 parameters for ternary function {expression.Function}");
                }

                if (expression.Properties.Any())
                {
                    throw new ArgumentException($"Expected 0 properties for ternary function {expression.Function}");
                }

                syntax = new ParenthesizedExpressionSyntax(
                    SyntaxFactory.LeftParenToken,
                    new TernaryOperationSyntax(
                        ParseLanguageExpression(expression.Parameters[0]),
                        [],
                        SyntaxFactory.QuestionToken,
                        ParseLanguageExpression(expression.Parameters[1]),
                        [],
                        SyntaxFactory.ColonToken,
                        ParseLanguageExpression(expression.Parameters[2])),
                    SyntaxFactory.RightParenToken);
                return true;
            }

            if (expression.IsNamed("createArray"))
            {
                syntax = SyntaxFactory.CreateArray(expression.Parameters.Select(ParseLanguageExpression));
                return true;
            }

            if (expression.IsNamed("createObject"))
            {
                syntax = SyntaxFactory.CreateObject(expression.Parameters.Select(ParseLanguageExpression).Chunk(2).Select(pair =>
                {
                    if (pair[0] is StringSyntax keyString)
                    {
                        var keyLiteral = keyString.TryGetLiteralValue();
                        if (keyLiteral is not null)
                        {
                            return SyntaxFactory.CreateObjectProperty(keyLiteral, pair[1]);
                        }
                        else
                        {
                            // key is an interpolated string
                            return new ObjectPropertySyntax(pair[0], SyntaxFactory.ColonToken, pair[1]);
                        }
                    }

                    // key is a non-string expression
                    // since ObjectPropertySyntax only accepts IdentifierSyntax or StringSyntax, we need
                    // to wrap it in a string syntax
                    var keySyntax = SyntaxFactory.CreateString(new[] { string.Empty, string.Empty }, pair[0].AsEnumerable());
                    return new ObjectPropertySyntax(keySyntax, SyntaxFactory.ColonToken, pair[1]);
                }));
                return true;
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(expression.Function, "lambda"))
            {
                if (expression.Parameters.Length < 1)
                {
                    throw new ArgumentException($"Expected at least 1 argument for function {expression.Function}");
                }

                var lambdaExpression = expression.Parameters.Last();
                var paramNames = new string[expression.Parameters.Length - 1];
                for (var i = 0; i < expression.Parameters.Length - 1; i++)
                {
                    if (expression.Parameters[i] is not JTokenExpression jtokenParam ||
                        jtokenParam.Value.Type is not JTokenType.String)
                    {
                        throw new ArgumentException($"Argument {i} for {expression.Function} is not a valid identifier");
                    }

                    paramNames[i] = jtokenParam.Value.ToString();
                }

                syntax = SyntaxFactory.CreateLambdaSyntax(paramNames, ParseLanguageExpression(lambdaExpression));
                return true;
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(expression.Function, "lambdaVariables"))
            {
                if (expression.Parameters.Length != 1 ||
                    expression.Parameters[0] is not JTokenExpression jtokenParam ||
                    jtokenParam.Value.Type is not JTokenType.String)
                {
                    throw new ArgumentException($"Expected exactly 1 parameter of type {JTokenType.String} for function {expression.Function}");
                }

                syntax = SyntaxFactory.CreateIdentifier(jtokenParam.Value.ToString());
                return true;
            }

            if (expression.IsNamed("tryGet"))
            {
                if (expression.Parameters.Length < 2)
                {
                    throw new ArgumentException($"Expected at least 2 parameters for function {expression.Function}");
                }

                if (TryParseSafeModuleOutputAccess(expression, out var safeModuleOutputSyntax))
                {
                    syntax = safeModuleOutputSyntax;
                    if (expression.Properties.Length > 0)
                    {
                        syntax = new ParenthesizedExpressionSyntax(SyntaxFactory.LeftParenToken, syntax, SyntaxFactory.RightParenToken);
                    }

                    return true;
                }

                syntax = ParsePropertyAccess(ParseLanguageExpression(expression.Parameters[0]), expression.Parameters[1], safeNavigation: true);
                for (int i = 2; i < expression.Parameters.Length; i++)
                {
                    syntax = ParsePropertyAccess(syntax, expression.Parameters[i], safeNavigation: false, allowWrappedProperties: true);
                }

                if (expression.Properties.Length > 0)
                {
                    syntax = new ParenthesizedExpressionSyntax(SyntaxFactory.LeftParenToken, syntax, SyntaxFactory.RightParenToken);
                }

                return true;
            }

            if (expression.IsNamed("indexFromEnd"))
            {
                if (expression.Parameters.Length != 2)
                {
                    throw new ArgumentException($"Expected exactly 2 parameters for function {expression.Function}");
                }

                syntax = ParsePropertyAccess(ParseLanguageExpression(expression.Parameters[0]), expression.Parameters[1], safeNavigation: false, fromEnd: true);
                return true;
            }

            if (expression.IsNamed("tryIndexFromEnd"))
            {
                if (expression.Parameters.Length < 2)
                {
                    throw new ArgumentException($"Expected at least 2 parameters for function {expression.Function}");
                }

                syntax = ParsePropertyAccess(ParseLanguageExpression(expression.Parameters[0]), expression.Parameters[1], safeNavigation: true, fromEnd: true);
                for (int i = 2; i < expression.Parameters.Length; i++)
                {
                    syntax = ParsePropertyAccess(syntax, expression.Parameters[i], safeNavigation: false, allowWrappedProperties: true);
                }

                if (expression.Properties.Length > 0)
                {
                    syntax = new ParenthesizedExpressionSyntax(SyntaxFactory.LeftParenToken, syntax, SyntaxFactory.RightParenToken);
                }
                return true;
            }

            syntax = null;
            return false;
        }

        private SyntaxBase? TryParseStringExpression(LanguageExpression expression)
        {
            var flattenedExpression = ExpressionHelpers.FlattenStringOperations(expression);
            if (flattenedExpression is JTokenExpression flattenedJTokenExpression)
            {
                return ParseJTokenExpression(flattenedJTokenExpression);
            }

            if (flattenedExpression is not FunctionExpression functionExpression)
            {
                throw new InvalidOperationException($"Expected {nameof(FunctionExpression)}");
            }

            if (!functionExpression.IsNamed("concat"))
            {
                return ParseFunctionExpression(functionExpression);
            }

            // We have a 'concat' - let's simplify it using interpolation!
            var values = new List<string>();
            var expressions = new List<SyntaxBase>();
            for (var i = 0; i < functionExpression.Parameters.Length; i++)
            {
                var isEnd = (i == functionExpression.Parameters.Length - 1);

                // FlattenStringOperations will have already simplified the concat statement to the point where we know there won't be two string literals side-by-side.
                // We can use that knowledge to simplify this logic.

                if (functionExpression.Parameters[i] is JTokenExpression jTokenExpression)
                {
                    values.Add(jTokenExpression.Value.ToString());

                    // if done, exit early
                    if (isEnd)
                    {
                        break;
                    }
                    // otherwise, process the expression in this iteration
                    i++;
                }
                else
                {
                    values.Add("");
                }

                expressions.Add(ParseLanguageExpression(functionExpression.Parameters[i]));
                isEnd = (i == functionExpression.Parameters.Length - 1);

                if (isEnd)
                {
                    // always make sure we end with a string token
                    values.Add("");
                }
            }

            return SyntaxFactory.CreateString(values, expressions);
        }

        private bool CanInterpolate(FunctionExpression function)
        {
            if (function.IsNamed("format"))
            {
                return true;
            }

            if (!function.IsNamed("concat"))
            {
                return false;
            }

            foreach (var parameter in function.Parameters)
            {
                if (parameter is JTokenExpression jTokenExpression && jTokenExpression.Value.Type == JTokenType.String)
                {
                    return true;
                }

                if (parameter is FunctionExpression paramFunction && CanInterpolate(paramFunction))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsTargetFullOrEmpty(FunctionExpression expression)
            => expression.IsNamed("target") &&
                expression.Properties.Length == 0 &&
                (expression.Parameters.Length == 0 ||
                    (expression.Parameters.Length == 1 &&
                        string.Equals(ExpressionHelpers.TryGetStringValue(expression.Parameters[0]), "full", StringComparison.OrdinalIgnoreCase)));

        private SyntaxBase ParseFunctionExpression(FunctionExpression expression)
        {
            SyntaxBase? baseSyntax = null;
            var propertiesToSkip = 0;
            switch (expression.Function.ToLowerInvariant())
            {
                case "parameters":
                    {
                        baseSyntax = ParseParamOrVarFunctionExpression(expression, NameType.Parameter);
                        break;
                    }
                case "variables":
                    {
                        baseSyntax = ParseParamOrVarFunctionExpression(expression, NameType.Variable);
                        break;
                    }
                case "reference":
                    {
                        if (expression.Parameters.Length >= 1 && TryLookupSymbolicResource(expression.Parameters[0]) is { } symbolicRef)
                        {
                            if (moduleIdentifiers.Contains(symbolicRef.bicepName))
                            {
                                if (expression.Properties.Length >= 3 &&
                                    string.Equals(ExpressionHelpers.TryGetStringValue(expression.Properties[0]), "outputs", StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(ExpressionHelpers.TryGetStringValue(expression.Properties[2]), "value", StringComparison.OrdinalIgnoreCase))
                                {
                                    var moduleRef = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
                                    var outputsAccess = new PropertyAccessSyntax(
                                        moduleRef,
                                        SyntaxFactory.DotToken,
                                        null,
                                        SyntaxFactory.CreateIdentifier("outputs"));
                                    baseSyntax = ParsePropertyAccess(outputsAccess, expression.Properties[1]);
                                    propertiesToSkip = 3;
                                }
                            }
                            else if (extensibleResourceIdentifiers.Contains(symbolicRef.bicepName))
                            {
                                baseSyntax = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
                            }
                            else
                            {
                                var isFull = expression.Parameters.Length is 2 or 3 &&
                                    string.Equals(ExpressionHelpers.TryGetStringValue(expression.Parameters[^1]), "full", StringComparison.OrdinalIgnoreCase);

                                if (isFull)
                                {
                                    baseSyntax = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
                                }
                                else if (expression.Parameters.Length is 1 or 2)
                                {
                                    baseSyntax = new PropertyAccessSyntax(
                                        CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression),
                                        SyntaxFactory.DotToken,
                                        null,
                                        SyntaxFactory.CreateIdentifier("properties"));
                                }
                            }
                        }
                        else if (expression.Parameters.Length == 1 && expression.Parameters[0] is FunctionExpression resourceIdExpression && resourceIdExpression.NameEquals("resourceid"))
                        {
                            // reference(resourceId(<...>))
                            // check if it's a reference to a known resource
                            if (TryLookupResource(expression.Parameters[0]) is { } resourceName)
                            {
                                baseSyntax = new PropertyAccessSyntax(
                                    new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resourceName)),
                                    SyntaxFactory.DotToken,
                                    null,
                                    SyntaxFactory.CreateIdentifier("properties"));
                            }
                        }
                        else if (expression.Parameters.Length == 1)
                        {
                            // reference(<name>)
                            // let's try looking the name up directly
                            if (TryLookupResource(expression.Parameters[0]) is { } resourceName)
                            {
                                baseSyntax = new PropertyAccessSyntax(
                                    new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resourceName)),
                                    SyntaxFactory.DotToken,
                                    null,
                                    SyntaxFactory.CreateIdentifier("properties"));
                            }
                        }
                        break;
                    }
                case "references":
                    {
                        if (expression.Parameters.Length >= 1 &&
                            TryLookupSymbolicResource(expression.Parameters[0]) is { indexExpression: null } symbolicRef)
                        {
                            var isFull = expression.Parameters.Length == 2 &&
                                string.Equals(ExpressionHelpers.TryGetStringValue(expression.Parameters[1]), "full", StringComparison.OrdinalIgnoreCase);

                            if (isFull || (expression.Parameters.Length == 1 && extensibleResourceIdentifiers.Contains(symbolicRef.bicepName)))
                            {
                                baseSyntax = new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(symbolicRef.bicepName));
                            }
                            else if (expression.Parameters.Length == 1 && !moduleIdentifiers.Contains(symbolicRef.bicepName))
                            {
                                baseSyntax = SyntaxFactory.CreateFunctionCall(
                                    "map",
                                    new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(symbolicRef.bicepName)),
                                    SyntaxFactory.CreateLambdaSyntax(
                                        ["item"],
                                        new PropertyAccessSyntax(
                                            new VariableAccessSyntax(SyntaxFactory.CreateIdentifier("item")),
                                            SyntaxFactory.DotToken,
                                            null,
                                            SyntaxFactory.CreateIdentifier("properties"))));
                            }
                        }
                        break;
                    }
                case "target":
                    {
                        if (expression.Parameters.Length == 0 ||
                            (expression.Parameters.Length == 1 &&
                                string.Equals(ExpressionHelpers.TryGetStringValue(expression.Parameters[0]), "full", StringComparison.OrdinalIgnoreCase)))
                        {
                            baseSyntax = SyntaxFactory.CreateInstanceFunctionCall(
                                SyntaxFactory.CreateIdentifier(ThisNamespaceType.BuiltInName),
                                "existingResource");
                        }
                        break;
                    }
                case "resourceinfo":
                    {
                        if (expression.Parameters.Length == 1 && TryLookupSymbolicResource(expression.Parameters[0]) is { } symbolicRef)
                        {
                            baseSyntax = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
                        }
                        break;
                    }
                case "listoutputswithsecurevalues":
                    {
                        if (expression.Parameters.Length >= 1 &&
                            TryLookupSymbolicResource(expression.Parameters[0]) is { } symbolicRef &&
                            moduleIdentifiers.Contains(symbolicRef.bicepName))
                        {
                            baseSyntax = new PropertyAccessSyntax(
                                CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression),
                                SyntaxFactory.DotToken,
                                null,
                                SyntaxFactory.CreateIdentifier("outputs"));
                        }
                        break;
                    }
                case "resourceid":
                    {
                        var resourceName = TryLookupResource(expression);

                        if (resourceName != null)
                        {
                            baseSyntax = new PropertyAccessSyntax(
                                new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resourceName)),
                                SyntaxFactory.DotToken,
                                null,
                                SyntaxFactory.CreateIdentifier("id"));
                        }
                        break;
                    }
                case "format":
                    {
                        baseSyntax = TryParseStringExpression(expression);
                        break;
                    }
                case "concat":
                    {
                        if (!CanInterpolate(expression))
                        {
                            // we might be dealing with an array
                            break;
                        }

                        baseSyntax = TryParseStringExpression(expression);
                        break;
                    }
                default:
                    if (TryReplaceBannedFunction(expression, out var replacedBannedSyntax))
                    {
                        baseSyntax = replacedBannedSyntax;
                    }
                    else if (expression.Function.StartsWith(LanguageConstants.ListFunctionPrefix, StringComparison.OrdinalIgnoreCase) &&
                        expression.Parameters.Length >= 1 &&
                        TryLookupSymbolicResource(expression.Parameters[0]) is { } listSymbolicRef &&
                        !moduleIdentifiers.Contains(listSymbolicRef.bicepName))
                    {
                        var targetSyntax = CreateResourceReferenceSyntax(listSymbolicRef.bicepName, listSymbolicRef.indexExpression);
                        var remainingArgs = expression.Parameters.Skip(1).Select(ParseLanguageExpression).ToArray();
                        baseSyntax = SyntaxFactory.CreateInstanceFunctionCall(targetSyntax, expression.Function, remainingArgs);
                    }
                    break;
            }

            if (baseSyntax == null)
            {
                // Try to correct the name - ARM JSON is case-insensitive, but Bicep is sensitive
                var functionName = SyntaxHelpers.CorrectWellKnownFunctionCasing(expression.Function);

                var expressions = expression.Parameters.Select(ParseLanguageExpression).ToArray();

                if (expression.Function.Split('.') is { } funcNameArr &&
                    funcNameArr.Length == 2 &&
                    TryLookupSymbolName(NameType.Function, GetBicepFunctionName(funcNameArr[0], funcNameArr[1])) is { } resolvedUdfName)
                {
                    // This is a reference to a user-defined function
                    return SyntaxFactory.CreateFunctionCall(resolvedUdfName, expressions);
                }

                baseSyntax = SyntaxFactory.CreateFunctionCall(functionName, expressions);
            }

            foreach (var property in expression.Properties.Skip(propertiesToSkip))
            {
                baseSyntax = ParsePropertyAccess(baseSyntax, property);
            }

            return baseSyntax;
        }

        private (string bicepName, LanguageExpression? indexExpression)? TryUnwrapModuleReference(LanguageExpression expression, bool allowSecureOutputs)
        {
            if (expression is FunctionExpression ifExpr &&
                ifExpr.IsNamed("if") &&
                ifExpr.Parameters.Length == 3 &&
                ifExpr.Parameters[2] is FunctionExpression nullExpr &&
                nullExpr.IsNamed("null"))
            {
                expression = ifExpr.Parameters[1];
            }

            if (expression is FunctionExpression funcExpr &&
                funcExpr.Parameters.Length >= 1 &&
                (funcExpr.IsNamed("reference") || (allowSecureOutputs && funcExpr.IsNamed("listOutputsWithSecureValues"))) &&
                TryLookupSymbolicResource(funcExpr.Parameters[0]) is { } symbolicRef &&
                moduleIdentifiers.Contains(symbolicRef.bicepName))
            {
                return symbolicRef;
            }

            return null;
        }

        private bool TryParseSafeModuleOutputAccess(FunctionExpression tryGetExpr, [NotNullWhen(true)] out SyntaxBase? syntax)
        {
            // Pattern 1: tryGet(tryGet(tryGet([if(cond, ]reference('mod')[, null())], 'outputs'), '<outputName>'), 'value', ...)
            if (string.Equals(ExpressionHelpers.TryGetStringValue(tryGetExpr.Parameters[1]), "value", StringComparison.OrdinalIgnoreCase) &&
                tryGetExpr.Parameters[0] is FunctionExpression propTryGet &&
                propTryGet.IsNamed("tryGet") &&
                propTryGet.Parameters.Length == 2 &&
                propTryGet.Parameters[0] is FunctionExpression outputsTryGet &&
                outputsTryGet.IsNamed("tryGet") &&
                outputsTryGet.Parameters.Length == 2 &&
                string.Equals(ExpressionHelpers.TryGetStringValue(outputsTryGet.Parameters[1]), "outputs", StringComparison.OrdinalIgnoreCase) &&
                TryUnwrapModuleReference(outputsTryGet.Parameters[0], allowSecureOutputs: false) is { } modRef)
            {
                var moduleRefSyntax = CreateResourceReferenceSyntax(modRef.bicepName, modRef.indexExpression);
                var outputsAccess = new PropertyAccessSyntax(moduleRefSyntax, SyntaxFactory.DotToken, SyntaxFactory.QuestionToken, SyntaxFactory.CreateIdentifier("outputs"));
                syntax = ParsePropertyAccess(outputsAccess, propTryGet.Parameters[1], safeNavigation: true);
                for (var i = 2; i < tryGetExpr.Parameters.Length; i++)
                {
                    syntax = ParsePropertyAccess(syntax, tryGetExpr.Parameters[i], safeNavigation: false, allowWrappedProperties: true);
                }

                return true;
            }

            // Pattern 2: tryGet(if(cond, listOutputsWithSecureValues('mod', ...), null()), '<outputName>', ...)
            if (tryGetExpr.Parameters[0] is FunctionExpression ifExpr &&
                ifExpr.IsNamed("if") &&
                TryUnwrapModuleReference(ifExpr, allowSecureOutputs: true) is { } secureModRef)
            {
                var moduleRefSyntax = CreateResourceReferenceSyntax(secureModRef.bicepName, secureModRef.indexExpression);
                var outputsAccess = new PropertyAccessSyntax(moduleRefSyntax, SyntaxFactory.DotToken, SyntaxFactory.QuestionToken, SyntaxFactory.CreateIdentifier("outputs"));
                syntax = ParsePropertyAccess(outputsAccess, tryGetExpr.Parameters[1], safeNavigation: true);
                for (var i = 2; i < tryGetExpr.Parameters.Length; i++)
                {
                    syntax = ParsePropertyAccess(syntax, tryGetExpr.Parameters[i], safeNavigation: false, allowWrappedProperties: true);
                }

                return true;
            }

            syntax = null;
            return false;
        }

        private SyntaxBase ParsePropertyAccess(SyntaxBase baseExpression, LanguageExpression propertyExpression, bool safeNavigation = false, bool fromEnd = false, bool allowWrappedProperties = false)
        {
            var property = ParseLanguageExpression(propertyExpression);

            if (allowWrappedProperties &&
                property is ObjectSyntax @object &&
                @object.TryGetPropertyByName("value", StringComparison.OrdinalIgnoreCase) is { } wrappedProperty)
            {
                fromEnd = @object.TryGetPropertyByName("fromEnd", StringComparison.OrdinalIgnoreCase)?.Value is Token { Type: TokenType.TrueKeyword };
                property = wrappedProperty.Value;
            }

            Token? safeAccessMarker = safeNavigation ? SyntaxFactory.QuestionToken : null;
            Token? fromEndMarker = fromEnd ? SyntaxFactory.HatToken : null;

            return TryParseIdentifier(property) is { } propertyName
                ? new PropertyAccessSyntax(baseExpression, SyntaxFactory.DotToken, safeAccessMarker, propertyName)
                : new ArrayAccessSyntax(
                    baseExpression,
                    SyntaxFactory.LeftSquareToken,
                    safeAccessMarker,
                    fromEndMarker,
                    property,
                    SyntaxFactory.RightSquareToken);
        }

        private static IdentifierSyntax? TryParseIdentifier(SyntaxBase expression)
        {
            if ((expression as StringSyntax)?.TryGetLiteralValue() is string propertyName &&
                Lexer.IsValidIdentifier(propertyName))
            {
                return SyntaxFactory.CreateIdentifier(propertyName);
            }

            return null;
        }

        private SyntaxBase ParseParamOrVarFunctionExpression(FunctionExpression expression, NameType nameType)
        {
            Debug.Assert(nameType == NameType.Parameter || nameType == NameType.Variable);

            SyntaxBase? baseSyntax;
            if (expression.Parameters.Length != 1 || !(expression.Parameters[0] is JTokenExpression jTokenExpression) || jTokenExpression.Value.Type != JTokenType.String)
            {
                throw new NotImplementedException($"Unable to process parameter or variable with non-constant name {ExpressionsEngine.SerializeExpression(expression)}");
            }

            var stringVal = jTokenExpression.Value.Value<string>()!;
            var resolved = TryLookupSymbolName(nameType, stringVal);
            if (resolved is null)
            {
                if (options.AllowMissingParamsAndVars)
                {
                    resolved = nameResolver.TryRequestName(nameType, stringVal)
                    ?? throw new ArgumentException($"Unable to pick unique name for missing parameter or variable {stringVal}");
                }
                else
                {
                    throw new ArgumentException(
                        nameType == NameType.Parameter ?
                            $"Unable to find parameter {stringVal}" :
                            $"Unable to find variable {stringVal}");
                }
            }

            baseSyntax = new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resolved));
            return baseSyntax;
        }

        private SyntaxBase ParseLanguageExpression(LanguageExpression expression)
            => expression switch
            {
                JTokenExpression jTokenExpression => ParseJTokenExpression(jTokenExpression),
                FunctionExpression functionExpression => ParseFunctionExpression(functionExpression),
                _ => throw new NotImplementedException($"Unrecognized expression {ExpressionsEngine.SerializeExpression(expression)}"),
            };

        private SyntaxBase ParseString(string value, IJsonLineInfo lineInfo)
        {
            try
            {
                if (ExpressionsEngine.IsLanguageExpression(value))
                {
                    var expression = ExpressionsEngine.ParseLanguageExpression(value);

                    return ParseLanguageExpression(expression);
                }

                return SyntaxFactory.CreateStringLiteral(value);
            }
            catch (Exception exception)
            {
                throw new ConversionFailedException(exception.Message, lineInfo, exception);
            }
        }

        private static ExpressionSyntax ParseIntegerJToken(JValue value)
        {
            return SyntaxFactory.CreatePositiveOrNegativeInteger(value.Value<long>());
        }

        private SyntaxBase ParseJValue(JValue value, bool permitExpressions)
            => value.Type switch
            {
                JTokenType.String or
                JTokenType.Uri or
                JTokenType.Date => permitExpressions ?
                    ParseString(value.ToString(CultureInfo.InvariantCulture), value) :
                    SyntaxFactory.CreateStringLiteral(value.ToString(CultureInfo.InvariantCulture)),
                JTokenType.Float => SyntaxFactory.CreateFunctionCall("json",
                    SyntaxFactory.CreateStringLiteral(value.ToString(CultureInfo.InvariantCulture))),
                JTokenType.Integer => ParseIntegerJToken(value),
                JTokenType.Boolean => value.Value<bool>() ?
                    new BooleanLiteralSyntax(SyntaxFactory.TrueKeywordToken, true) :
                    new BooleanLiteralSyntax(SyntaxFactory.FalseKeywordToken, false),
                JTokenType.Null => new NullLiteralSyntax(SyntaxFactory.NullKeywordToken),
                _ => throw new NotImplementedException($"Unrecognized token type {value.Type}"),
            };

        private ArraySyntax ParseJArray(JArray value)
        {
            var items = new List<SyntaxBase>();

            foreach (var item in value)
            {
                items.Add(ParseJToken(item));
            }

            return SyntaxFactory.CreateArray(items);
        }

        private ObjectSyntax ParseJObject(JObject jObject)
        {
            var properties = new List<ObjectPropertySyntax>();
            foreach (var property in jObject.Properties())
            {
                var key = property.Name;
                var value = property.Value;

                // here we're handling a property copy
                if (key == "copy" && value is JArray)
                {
                    foreach (var entry in value)
                    {
                        if (entry is not JObject copyProperty)
                        {
                            throw new ConversionFailedException($"Expected a copy object", entry);
                        }

                        var name = TemplateHelpers.AssertRequiredProperty(copyProperty, "name", "The copy object is missing a \"name\" property").ToString();
                        var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");
                        var input = TemplateHelpers.AssertRequiredProperty(copyProperty, "input", "The copy object is missing a \"input\" property");

                        var objectVal = ProcessNamedCopySyntax(input, PropertyCopyLoopIndexVar, input => ParseJToken(input), count, name);

                        properties.Add(SyntaxFactory.CreateObjectProperty(name, objectVal));
                    }
                }
                else if (ExpressionsEngine.IsLanguageExpression(key))
                {
                    var keySyntax = ParseString(key, property);
                    if (keySyntax is not StringSyntax)
                    {
                        keySyntax = SyntaxFactory.CreateInterpolatedKey(keySyntax);
                    }

                    var objectProperty = new ObjectPropertySyntax(keySyntax, SyntaxFactory.ColonToken, ParseJToken(value));
                    properties.Add(objectProperty);
                }
                else
                {
                    var objectProperty = SyntaxFactory.CreateObjectProperty(key, ParseJToken(value));
                    properties.Add(objectProperty);
                }
            }

            return SyntaxFactory.CreateObject(properties);
        }

        private IEnumerable<SyntaxBase> ProcessDecoratorsWithTransform(IEnumerable<string> functionNames, Func<string, JToken?> valueLookupFunc, Func<(string name, SyntaxBase value), (string name, SyntaxBase value)?> transformFunc)
        {
            foreach (var functionName in functionNames)
            {
                var expressionValue = valueLookupFunc(functionName);
                if (TryParseJToken(expressionValue) is SyntaxBase expression &&
                    transformFunc((functionName, expression)) is { } transformOutput)
                {
                    var (newFunctionName, newExpression) = transformOutput;

                    yield return SyntaxFactory.CreateDecorator(newFunctionName, newExpression);
                    yield return SyntaxFactory.NewlineToken;
                }
            }
        }

        private IEnumerable<SyntaxBase> ProcessMetadataDescription(Func<string, JToken?> valueLookupFunc)
            => ProcessDecoratorsWithTransform(
                new[] { "metadata" },
                valueLookupFunc,
                input =>
                {
                    var (name, expression) = input;

                    if (expression is ObjectSyntax metadataObject &&
                        metadataObject.TryGetPropertyByName("description") is { } descriptionProperty)
                    {
                        // Replace metadata decorator with description decorator if the metadata object only contains description.
                        return ("description", descriptionProperty.Value);
                    }

                    return null;
                });

        private static bool IsInternalBicepMetadataProperty(string? propertyName)
            => propertyName is not null && propertyName.StartsWith("__bicep_", StringComparison.OrdinalIgnoreCase);

        private IEnumerable<SyntaxBase> ProcessMetadataMiscProperties(Func<string, JToken?> valueLookupFunc)
            => ProcessDecoratorsWithTransform(
                new[] { "metadata" },
                valueLookupFunc,
                input =>
                {
                    var (name, expression) = input;

                    if (expression is ObjectSyntax metadataObject &&
                        metadataObject.Properties.Any(x => !LanguageConstants.IdentifierComparer.Equals(x.TryGetKeyText(), "description") && !IsInternalBicepMetadataProperty(x.TryGetKeyText())))
                    {
                        expression = new ObjectSyntax(
                            metadataObject.OpenBrace,
                            metadataObject.Properties.Where(x => !LanguageConstants.IdentifierComparer.Equals(x.TryGetKeyText(), "description") && !IsInternalBicepMetadataProperty(x.TryGetKeyText())),
                            metadataObject.CloseBrace);

                        // Replace metadata decorator with description decorator if the metadata object only contains description.
                        return ("metadata", expression);
                    }

                    return null;
                });

        private SyntaxBase ParseTypeSchema(JObject schemaObj, bool allowAllowedValuesAsUnion, out List<SyntaxBase> decoratorsAndNewLines)
            => typeSchemaConverter.ParseTypeSchema(schemaObj, allowAllowedValuesAsUnion, out decoratorsAndNewLines);

        private TypeDeclarationSyntax ParseTypeDeclaration(JProperty definition)
        {
            var schemaObj = TemplateHelpers.AssertObject(definition.Value, $"Expected type definition '{definition.Name}' to be an object");
            var typeSyntax = ParseTypeSchema(schemaObj, allowAllowedValuesAsUnion: true, out var decoratorsAndNewLines);
            var identifier = nameResolver.TryLookupName(NameType.Type, definition.Name)
                ?? throw new ConversionFailedException($"Unable to find type {definition.Name}", definition);

            var leadingNodes = decoratorsAndNewLines.Count > 0
                ? SyntaxFactory.NewlineToken.AsEnumerable().Concat(decoratorsAndNewLines)
                : decoratorsAndNewLines;

            return SyntaxFactory.CreateTypeDeclaration(identifier, typeSyntax, leadingNodes);
        }

        private ExtensionDeclarationSyntax ParseExtension(JProperty extensionProp, bool isExtensionsBlock)
        {
            var extObj = TemplateHelpers.AssertObject(extensionProp.Value, $"Expected extension '{extensionProp.Name}' to be an object");
            var providerName = (isExtensionsBlock
                ? TemplateHelpers.GetProperty(extObj, "name")
                : TemplateHelpers.GetProperty(extObj, "provider"))?.Value.ToString();

            var alias = extensionProp.Name;
            string? builtInName = providerName?.ToLowerInvariant() switch
            {
                "azureresourcemanager" => "az",
                "kubernetes" => "kubernetes",
                _ => null,
            };

            SyntaxBase specSyntax;
            SyntaxBase asClause;
            if (builtInName is not null)
            {
                specSyntax = SyntaxFactory.CreateIdentifier(builtInName);
                asClause = string.Equals(alias, builtInName, StringComparison.OrdinalIgnoreCase)
                    ? SyntaxFactory.EmptySkippedTrivia
                    : new AliasAsClauseSyntax(SyntaxFactory.AsKeywordToken, SyntaxFactory.CreateIdentifier(UniqueNamingResolver.EscapeIdentifier(alias, isGenerated: false)));
            }
            else
            {
                specSyntax = SyntaxFactory.CreateIdentifier(UniqueNamingResolver.EscapeIdentifier(alias, isGenerated: false));
                asClause = SyntaxFactory.EmptySkippedTrivia;
            }

            SyntaxBase withClause = SyntaxFactory.EmptySkippedTrivia;
            if (TemplateHelpers.GetProperty(extObj, "config")?.Value is JObject configObj && configObj.Properties().Any())
            {
                var configProps = new List<ObjectPropertySyntax>();
                foreach (var prop in configObj.Properties())
                {
                    var valToken = isExtensionsBlock && prop.Value is JObject valObj && TemplateHelpers.GetProperty(valObj, "defaultValue") is { } defaultValProp
                        ? defaultValProp.Value
                        : prop.Value;
                    configProps.Add(SyntaxFactory.CreateObjectProperty(prop.Name, ParseJToken(valToken)));
                }

                withClause = new ExtensionWithClauseSyntax(SyntaxFactory.WithKeywordToken, SyntaxFactory.CreateObject(configProps));
            }

            var hasTrailingClause = withClause is not SkippedTriviaSyntax || asClause is not SkippedTriviaSyntax;
            if (hasTrailingClause && specSyntax is IdentifierSyntax specId)
            {
                specSyntax = SyntaxFactory.CreateIdentifierWithTrailingSpace(specId.IdentifierName);
            }

            return new ExtensionDeclarationSyntax([], SyntaxFactory.ExtensionKeywordToken, specSyntax, withClause, asClause);
        }

        private MetadataDeclarationSyntax ParseMetadata(JProperty value)
        {
            List<SyntaxBase> leadingNodes = new();
            return new MetadataDeclarationSyntax(
                leadingNodes,
                SyntaxFactory.MetadataKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(value.Name),
                SyntaxFactory.AssignmentToken,
                ParseJToken(value.Value)
                );
        }

        private ParameterDeclarationSyntax ParseParam(JProperty value)
        {
            var paramObj = TemplateHelpers.AssertObject(value.Value, $"Expected parameter '{value.Name}' to be an object");
            var finalTypeSyntax = ParseTypeSchema(paramObj, allowAllowedValuesAsUnion: false, out var decoratorsAndNewLines);

            // If there are decorators, insert a NewLine token at the beginning to make it more readable.
            var leadingNodes = decoratorsAndNewLines.Count > 0
                ? SyntaxFactory.NewlineToken.AsEnumerable().Concat(decoratorsAndNewLines)
                : decoratorsAndNewLines;

            SyntaxBase? defaultValueSyntax;
            var prevAllowResourceReferences = allowResourceReferences;
            try
            {
                allowResourceReferences = false;
                defaultValueSyntax = TryParseJToken(paramObj["defaultValue"]);
            }
            finally
            {
                allowResourceReferences = prevAllowResourceReferences;
            }

            SyntaxBase? modifier = defaultValueSyntax is not null
                ? new ParameterDefaultValueSyntax(SyntaxFactory.AssignmentToken, defaultValueSyntax)
                : null;

            var identifier = nameResolver.TryLookupName(NameType.Parameter, value.Name) ?? throw new ConversionFailedException($"Unable to find parameter {value.Name}", value);

            if (identifier != value.Name)
            {
                leadingNodes = leadingNodes.Prepend(CreateWarningComment("This parameter was renamed during decompilation because its original name could not be used as a Bicep identifier."));
            }

            return new ParameterDeclarationSyntax(
                leadingNodes,
                SyntaxFactory.ParameterKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                finalTypeSyntax,
                modifier);
        }

        private FunctionDeclarationSyntax ParseFunctionDeclaration(string @namespace, string name, JObject body)
        {
            var parameters = TemplateHelpers.AssertRequiredProperty(body, "parameters");
            var output = TemplateHelpers.AssertRequiredProperty(body, "output");

            var parametersArray = TemplateHelpers.AssertArray(parameters);
            var outputObj = TemplateHelpers.AssertObject(output);

            var parameterData = new List<(string Name, SyntaxBase Type)>();
            foreach (var parameter in parametersArray)
            {
                var parameterObj = TemplateHelpers.AssertObject(parameter);
                var parameterName = TemplateHelpers.AssertRequiredProperty(parameterObj, "name");
                var parameterType = ParseTypeSchema(parameterObj, allowAllowedValuesAsUnion: true, out _);

                parameterData.Add((
                    TemplateHelpers.AssertString(parameterName),
                    parameterType));
            }

            var outputType = ParseTypeSchema(outputObj, allowAllowedValuesAsUnion: true, out _);
            var outputBody = PerformScopedAction(
                () => ParseJToken(TemplateHelpers.AssertRequiredProperty(outputObj, "value")),
                [],
                parameterData.Select(x => x.Name));

            var leadingNodes = ProcessMetadataDescription(propName => body[propName]).ToList();
            if (TemplateHelpers.GetNestedProperty(body, "metadata", LanguageConstants.MetadataExportedPropertyName) is JValue { Type: JTokenType.Boolean } exportedVal &&
                exportedVal.Value<bool>())
            {
                leadingNodes.Add(SyntaxFactory.CreateDecorator(LanguageConstants.ExportPropertyName));
                leadingNodes.Add(SyntaxFactory.NewlineToken);
            }

            return SyntaxFactory.CreateFunctionDeclaration(GetBicepFunctionName(@namespace, name), parameterData, outputType, outputBody, leadingNodes);
        }

        private VariableDeclarationSyntax ParseVariable(string name, JToken value, bool isCopyVariable)
        {
            var identifier = nameResolver.TryLookupName(NameType.Variable, name) ?? throw new ConversionFailedException($"Unable to find variable {name}", value);

            SyntaxBase variableValue;
            if (isCopyVariable)
            {
                if (value is not JObject copyProperty)
                {
                    throw new ConversionFailedException($"Expected a copy object", value);
                }

                var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");
                var input = TemplateHelpers.AssertRequiredProperty(copyProperty, "input", "The copy object is missing a \"input\" property");

                variableValue = ProcessNamedCopySyntax(input, ResourceCopyLoopIndexVar, input => ParseJToken(input), count, name);
            }
            else
            {
                variableValue = ParseJToken(value);
            }

            if (exportedVariablesByName.TryGetValue(name, out var exportedVarInfo))
            {
                var leadingNodes = new List<SyntaxBase>();
                if (exportedVarInfo.Description is { } description)
                {
                    leadingNodes.Add(SyntaxFactory.CreateDecorator(LanguageConstants.MetadataDescriptionPropertyName, SyntaxFactory.CreateStringLiteral(description)));
                    leadingNodes.Add(SyntaxFactory.NewlineToken);
                }

                SyntaxBase? typeSyntax = null;
                if (exportedVarInfo.TypeSchema is { } typeSchema)
                {
                    typeSyntax = ParseTypeSchema(typeSchema, allowAllowedValuesAsUnion: true, out var typeDecorators);
                    leadingNodes.AddRange(typeDecorators);
                }

                leadingNodes.Add(SyntaxFactory.CreateDecorator(LanguageConstants.ExportPropertyName));
                leadingNodes.Add(SyntaxFactory.NewlineToken);

                return new VariableDeclarationSyntax(
                    leadingNodes,
                    SyntaxFactory.VariableKeywordToken,
                    SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                    typeSyntax,
                    SyntaxFactory.AssignmentToken,
                    variableValue);
            }

            return SyntaxFactory.CreateVariableDeclaration(identifier, variableValue);
        }

        private (SyntaxBase moduleFilePathStringLiteral, IOUri? jsonTemplateUri) GetModuleFilePath(string templateLink)
        {
            StringSyntax createFakeModulePath(string templateLinkExpression)
                => SyntaxFactory.CreateStringLiteralWithComment("?", $"TODO: replace with correct path to {templateLinkExpression}");

            var templateLinkExpression = InlineVariables(ExpressionHelpers.ParseExpression(templateLink));

            var nestedRelativePath = ExpressionHelpers.TryGetLocalFilePathForTemplateLink(templateLinkExpression);
            if (nestedRelativePath is null)
            {
                // return the original expression so that the author can fix it up rather than failing
                return (createFakeModulePath(templateLink), null);
            }

            try
            {
                var nestedUri = bicepFileUri.Resolve(nestedRelativePath);

                return (SyntaxFactory.CreateStringLiteral(nestedRelativePath), nestedUri);
            }
            catch (IOException)
            {
                // return the original expression so that the author can fix it up rather than failing
                return (createFakeModulePath(templateLink), null);
            }
        }

        /// <summary>
        /// Used to generate the module's templateSpec format from the id parameter.
        /// </summary>
        private SyntaxBase GetModuleFromId(string templateID, JObject resource)
        {
            // eg for modules templateSpec - ts:<subscription-ID>/<resource-group-name>/<Template-spec-name>:<version>
            if (!ResourceGroupLevelResourceId.TryParse(templateID, out var id))
            {
                throw new ConversionFailedException($"Unable to interpret \"{templateID}\" as a valid template spec resource id under property {resource["name"]}.properties.templateLink.id", resource);
            }
            var templateSpec = $"{ArtifactSchemes.TemplateSpecs}:{id.SubscriptionId}/{id.ResourceGroup}/{id.NameHierarchy.First()}:{id.NameHierarchy.Last()}";
            return SyntaxFactory.CreateStringLiteral(templateSpec);
        }

        /// <summary>
        /// Used to generate a for-expression for a copy loop, where the copyIndex does not accept a 'name' parameter.
        /// </summary>
        private ForSyntax ProcessUnnamedCopySyntax<TToken>(TToken input, string indexIdentifier, Func<TToken, SyntaxBase> getSyntaxForInputFunc, JToken count)
            where TToken : JToken
        {
            // Give it a fake name for now - it'll be replaced anyway.
            // This avoids a lot of code duplication to be able to handle the unnamed copy loop.

            return ProcessNamedCopySyntax(input, indexIdentifier, getSyntaxForInputFunc, count, "__BICEP_REPLACE");
        }

        /// <summary>
        /// Used to generate a for-expression for a copy loop, where the copyIndex requires a 'name' parameter.
        /// </summary>
        private ForSyntax ProcessNamedCopySyntax<TToken>(TToken input, string indexIdentifier, Func<TToken, SyntaxBase> getSyntaxForInputFunc, JToken count, string name)
            where TToken : JToken
        {
            return PerformScopedAction(() =>
            {
                // simplify things by converting unnamed -> named copyIndex expressions
                // this avoids the scenario with a nested copy loop referring ambiguously to the outer index with copyIndex()
                input = JTokenHelpers.RewriteExpressions(input, expression =>
                {
                    if (ExpressionHelpers.TryGetNamedFunction(expression, "copyIndex") is { } function)
                    {
                        if (function.Parameters.Length == 0)
                        {
                            // copyIndex() -> copyIndex(<name>)
                            return new FunctionExpression(
                                "copyIndex",
                                new[] { new JTokenExpression(name) },
                                function.Properties);
                        }
                        else if (function.Parameters.Length == 1 && ExpressionHelpers.TryGetStringValue(function.Parameters[0]) == null)
                        {
                            // we've got a non-string param - it must be the index!
                            // copyIndex(<index>) -> copyIndex(<name>, <index>)
                            return new FunctionExpression(
                                "copyIndex",
                                [new JTokenExpression(name), function.Parameters[0]],
                                function.Properties);
                        }
                    }

                    return expression;
                });

                input = JTokenHelpers.RewriteExpressions(input, expression =>
                {
                    if (expression is not FunctionExpression function || !function.IsNamed("copyIndex"))
                    {
                        return expression;
                    }

                    if (function.Parameters.Length == 1 && ExpressionHelpers.TryGetStringValue(function.Parameters[0]) == name)
                    {
                        // copyIndex(<name>) - replace with '<index>'
                        return new FunctionExpression(
                            "variables",
                            new[] { new JTokenExpression(indexIdentifier) },
                            function.Properties);
                    }
                    else if (function.Parameters.Length == 2 && ExpressionHelpers.TryGetStringValue(function.Parameters[0]) == name)
                    {
                        // copyIndex(<name>, <offset>) - replace with '<index> + <offset>'
                        var varExpression = new FunctionExpression(
                            "variables",
                            new[] { new JTokenExpression(indexIdentifier), },
                            []);

                        return new FunctionExpression(
                            "add",
                            [
                                varExpression,
                                function.Parameters[1],
                            ],
                            function.Properties);
                    }

                    return expression;
                });

                return SyntaxFactory.CreateRangedForSyntax(indexIdentifier, ParseJToken(count), getSyntaxForInputFunc(input));
            }, new[] { indexIdentifier }, Array.Empty<string>());
        }

        private (SyntaxBase body, IEnumerable<SyntaxBase> decorators) ProcessResourceCopy(JObject resource, Func<JObject, SyntaxBase> resourceBodyFunc)
        {
            if (TemplateHelpers.GetProperty(resource, LanguageConstants.CopyLoopIdentifier)?.Value is not JObject copyProperty)
            {
                return (resourceBodyFunc(resource), Enumerable.Empty<SyntaxBase>());
            }

            var name = TemplateHelpers.AssertRequiredProperty(copyProperty, "name", "The copy object is missing a \"name\" property").ToString();
            var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");

            var bodySyntax = ProcessNamedCopySyntax(resource, ResourceCopyLoopIndexVar, resource => resourceBodyFunc(resource), count, name);

            var decoratorAndNewLines = new List<SyntaxBase>();

            if (IsSerialMode(TemplateHelpers.GetProperty(copyProperty, "mode")?.Value, resource))
            {
                var batchSize = ParseBatchSize(TemplateHelpers.GetProperty(copyProperty, "batchSize")?.Value, resource);
                decoratorAndNewLines.Add(SyntaxFactory.CreateDecorator("batchSize", batchSize));
                decoratorAndNewLines.Add(SyntaxFactory.NewlineToken);
            }

            return (bodySyntax, decoratorAndNewLines);
        }

        private static ExpressionSyntax ParseBatchSize(JToken? batchSize, JObject resource)
        {
            if (batchSize is null)
            {
                // default batch size is 1
                return SyntaxFactory.CreateIntegerLiteral(1);
            }

            if (batchSize is not JValue value || batchSize.Type != JTokenType.Integer)
            {
                throw new ConversionFailedException("Expected the value of the \"batchSize\" property to be an integer.", resource);
            }

            return ParseIntegerJToken(value);
        }

        private static bool IsSerialMode(JToken? mode, JObject resource)
        {
            const string Serial = "serial";
            const string Parallel = "parallel";

            if (mode is null)
            {
                // default mode is parallel
                return false;
            }

            if (mode.Type != JTokenType.String)
            {
                throw new ConversionFailedException("Expected the value of the \"mode\" property in a property copy object to be a string.", resource);
            }

            var value = mode.ToString();

            if (string.Equals(value, Serial, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(value, Parallel, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            throw new ConversionFailedException($"Expected the value of the \"mode\" property to be either \"{Serial}\" or \"{Parallel}\", but the provided value was \"{value}\".", resource);
        }

        private SyntaxBase ProcessCondition(JObject resource, SyntaxBase body)
        {
            if (body is ForSyntax)
            {
                // condition within the loop has already been processed
                return body;
            }

            JProperty? conditionProperty = TemplateHelpers.GetProperty(resource, "condition");

            if (conditionProperty == null)
            {
                return body;
            }

            SyntaxBase conditionExpression = ParseJToken(conditionProperty.Value);

            if (conditionExpression is not ParenthesizedExpressionSyntax)
            {
                conditionExpression = new ParenthesizedExpressionSyntax(
                    SyntaxFactory.LeftParenToken,
                    conditionExpression,
                    SyntaxFactory.RightParenToken);
            }

            return new IfConditionSyntax(
                SyntaxFactory.IfKeywordToken,
                conditionExpression,
                body);
        }

        private SyntaxBase? ProcessDependsOn(IReadOnlyDictionary<string, string> copyResourceLookup, JObject resource)
        {
            var dependsOnProp = TemplateHelpers.GetProperty(resource, "dependsOn");

            if (dependsOnProp == null)
            {
                return null;
            }

            if (dependsOnProp.Value is not JArray dependsOn)
            {
                throw new ConversionFailedException($"Parsing failed for dependsOn - expected an array", resource);
            }

            var syntaxItems = new List<SyntaxBase>();
            foreach (var entry in dependsOn)
            {
                var entryString = entry.Value<string>();
                if (entryString == null)
                {
                    throw new ConversionFailedException($"Parsing failed for dependsOn - expected a string value", entry);
                }

                var entryExpression = ExpressionHelpers.ParseExpression(entryString);

                SyntaxBase syntaxEntry;
                if (TryLookupSymbolicResource(entryExpression) is { } symbolicRef)
                {
                    syntaxEntry = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
                }
                else if ((TryLookupResource(entryExpression) ?? copyResourceLookup.TryGetValue(entryString)) is { } resourceRef)
                {
                    syntaxEntry = new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resourceRef));
                }
                else
                {
                    // we can't output anything intelligent - convert the expression and move on.
                    syntaxEntry = ParseJToken(entry);
                }


                syntaxItems.Add(syntaxEntry);
            }

            return SyntaxFactory.CreateArray(syntaxItems);
        }

        private SyntaxBase? TryGetSubscriptionOrResourceGroupScope(JObject resource)
        {
            var subscriptionId = TemplateHelpers.GetProperty(resource, "subscriptionId");
            var resourceGroup = TemplateHelpers.GetProperty(resource, "resourceGroup");

            switch (subscriptionId, resourceGroup)
            {
                case (JProperty subId, JProperty rgName):
                    return SyntaxFactory.CreateFunctionCall("resourceGroup", ParseJToken(subId.Value), ParseJToken(rgName.Value));
                case (null, JProperty rgName):
                    return SyntaxFactory.CreateFunctionCall("resourceGroup", ParseJToken(rgName.Value));
                case (JProperty subId, null):
                    return SyntaxFactory.CreateFunctionCall("subscription", ParseJToken(subId.Value));
            }

            return null;
        }

        private SyntaxBase ParseModule(IReadOnlyDictionary<string, string> copyResourceLookup, JObject resource, string? symbolicName, string typeString, string? nameString)
        {
            var expectedProps = new HashSet<string>(new[] {
                "name",
                "type",
                "apiVersion",
                "location",
                "properties",
                "dependsOn",
                "comments",
                "metadata",
            }, StringComparer.OrdinalIgnoreCase);

            var propsToOmit = new HashSet<string>(new[] {
                "condition",
                LanguageConstants.CopyLoopIdentifier,
                "resourceGroup",
                "subscriptionId",
                "metadata",
            }, StringComparer.OrdinalIgnoreCase);

            TemplateHelpers.AssertUnsupportedProperty(resource, "scope", "The 'scope' property is not supported");
            foreach (var prop in resource.Properties())
            {
                if (propsToOmit.Contains(prop.Name))
                {
                    continue;
                }

                if (!expectedProps.Contains(prop.Name))
                {
                    throw new ConversionFailedException($"Unrecognized top-level resource property '{prop.Name}'", prop);
                }
            }

            var identifier = symbolicName is not null
                ? nameResolver.TryLookupSymbolicName(symbolicName) ?? throw new ArgumentException($"Unable to find resource {symbolicName}")
                : nameString is not null
                    ? nameResolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(nameString)) ?? throw new ArgumentException($"Unable to find resource {typeString} {nameString}")
                    : throw new ArgumentException($"Unable to find resource {typeString}");

            var nestedProperties = TemplateHelpers.GetNestedProperty(resource, "properties");
            var nestedTemplate = TemplateHelpers.GetNestedProperty(resource, "properties", "template");
            if (nestedProperties is not null && nestedTemplate is not null)
            {
                if (nestedTemplate is not JObject nestedTemplateObject)
                {
                    throw new ConversionFailedException($"Expected template object for {typeString} {nameString}", nestedTemplate);
                }

                var expressionEvaluationScope = TemplateHelpers.GetNestedProperty(resource, "properties", "expressionEvaluationOptions", "scope")?.ToString();
                var existingParameters = TemplateHelpers.GetNestedProperty(nestedTemplateObject, "parameters");
                var hasNestedParameters = existingParameters is not null && existingParameters.Children().Any();
                var isInnerScope = StringComparer.OrdinalIgnoreCase.Equals(expressionEvaluationScope, "inner") ||
                    (expressionEvaluationScope is null && hasNestedParameters);

                if (!isInnerScope)
                {
                    if (existingParameters is not null && existingParameters.Children().Any())
                    {
                        throw new ConversionFailedException($"Outer-scoped nested templates cannot contain parameters", existingParameters);
                    }

                    var (rewrittenTemplate, parameters) = TemplateHelpers.ConvertNestedTemplateInnerToOuter(nestedTemplateObject);

                    if (TemplateHelpers.GetNestedProperty(rewrittenTemplate, "parameters") is not JObject rewrittenParameters)
                    {
                        rewrittenParameters = new JObject();
                        rewrittenTemplate["parameters"] = rewrittenParameters;
                    }

                    foreach (var parameter in parameters.Keys)
                    {
                        if (TemplateHelpers.GetNestedProperty(template, "parameters", parameter) is { } parentTemplateParam &&
                            parentTemplateParam.DeepClone() is JObject nestedParam)
                        {
                            rewrittenParameters[parameter] = nestedParam;
                            TemplateHelpers.RemoveNestedProperty(nestedParam, "defaultValue");
                        }
                        else
                        {
                            rewrittenParameters[parameter] = new JObject
                            {
                                ["type"] = parameters[parameter].type,
                            };
                        }
                    }

                    nestedTemplateObject = rewrittenTemplate;
                    nestedProperties["template"] = rewrittenTemplate;
                    nestedProperties["parameters"] = new JObject(parameters.Select(x => new JProperty(
                        x.Key,
                        new JObject
                        {
                            ["value"] = ExpressionsEngine.SerializeExpression(x.Value.expression),
                        })));
                }

                // Metadata/description should be first
                var decoratorsAndNewLines = ProcessMetadataDescription(name => resource[name]).ToList();

                var (nestedBody, resourceCopyDecorators) = ProcessResourceCopy(resource, x => ProcessModuleBody(copyResourceLookup, x));
                decoratorsAndNewLines.AddRange(resourceCopyDecorators);
                var nestedValue = ProcessCondition(resource, nestedBody);

                var filePath = $"./nested_{identifier}.bicep";
                var nestedModuleUri = bicepFileUri.Resolve(filePath);

                if (workspace.TryGetSourceFile(nestedModuleUri) is not null)
                {
                    throw new ConversionFailedException($"Unable to generate duplicate module to path ${nestedModuleUri} for {typeString} {nameString}", nestedTemplate);
                }

                var nestedOptions = this.options with { AllowMissingParamsAndVars = this.options.AllowMissingParamsAndVarsInNestedTemplates };
                var nestedConverter = new TemplateConverter(this.sourceFileFactory, workspace, nestedModuleUri, nestedTemplateObject, this.jsonTemplateUrisByModule, nestedOptions);
                var nestedBicepFile = this.sourceFileFactory.CreateBicepFile(nestedModuleUri, nestedConverter.Parse().ToString());
                workspace.UpsertSourceFile(nestedBicepFile);

                return new ModuleDeclarationSyntax(
                    decoratorsAndNewLines,
                    SyntaxFactory.ModuleKeywordToken,
                    SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                    SyntaxFactory.CreateStringLiteral(filePath),
                    SyntaxFactory.AssignmentToken,
                    [],
                    nestedValue);
            }
            else
            {
                var pathProperty = TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink", "uri")
                                ?? TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink", "relativePath");

                var idProperty = TemplateHelpers.GetNestedProperty(resource, "properties", "templateLink", "id");

                // Metadata/description should be first
                var decoratorsAndNewLines = ProcessMetadataDescription(name => resource[name]).ToList();

                var (body, resourceCopyDecorators) = ProcessResourceCopy(resource, x => ProcessModuleBody(copyResourceLookup, x));
                decoratorsAndNewLines.AddRange(resourceCopyDecorators);
                var value = ProcessCondition(resource, body);

                // fetch the module templatespec if the id property set else fetch the module path
                SyntaxBase modulePath;
                IOUri? jsonTemplateUri = null;
                if (pathProperty?.Value<string>() is string templatePathString)
                {
                    (modulePath, jsonTemplateUri) = GetModuleFilePath(templatePathString);
                }
                else if (idProperty?.Value<string>() is string templateSpecIdString)
                {
                    modulePath = GetModuleFromId(templateSpecIdString, resource);
                }
                else
                {
                    throw new ConversionFailedException($"Unable to find \"uri\" or \"relativePath\" or \"id\" properties under {resource["name"]}.properties.templateLink for linked template.", resource);
                }
                var module = new ModuleDeclarationSyntax(
                    decoratorsAndNewLines,
                    SyntaxFactory.ModuleKeywordToken,
                    SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                    modulePath,
                    SyntaxFactory.AssignmentToken,
                    [],
                    value);

                /*
                * We need to save jsonTemplateUri because it may not necessarily end with .json extension.
                * When decompiling the module, jsonTemplateUri will be used to load the JSON template file.
                */
                if (jsonTemplateUri is not null)
                {
                    this.jsonTemplateUrisByModule[module] = jsonTemplateUri;
                }

                return module;
            }
        }

        private JObject ExpectObject(JToken jToken)
        {
            if (jToken is JObject jObject)
            {
                return jObject;
            }
            else if (jToken is JValue jValue && jValue.Type == JTokenType.String && (jValue.Value as string ?? string.Empty).StartsWith('['))
            {
                throw new ConversionFailedException($"Expected to find an object, but found an expression. This is not currently supported by the decompiler.", jValue);
            }

            throw new ConversionFailedException($"Expected to find an object, but found: {jToken}", jToken);
        }

        private ObjectSyntax ProcessModuleBody(IReadOnlyDictionary<string, string> copyResourceLookup, JObject resource)
        {
            var parameters = (resource["properties"]?["parameters"] as JObject)?.Properties() ?? [];
            var paramProperties = new List<ObjectPropertySyntax>();
            foreach (var param in parameters)
            {
                var paramObj = ExpectObject(param.Value);
                if (paramObj["reference"] is { } referenceValue)
                {
                    throw new ConversionFailedException($"Failed to convert parameter \"{param.Name}\": KeyVault secret references are not currently supported by the decompiler.", referenceValue);
                }

                SyntaxBase paramValueSyntax;
                if (TemplateHelpers.GetProperty(paramObj, LanguageConstants.CopyLoopIdentifier)?.Value is JArray copyArray &&
                    copyArray.OfType<JObject>().FirstOrDefault(x => StringComparer.OrdinalIgnoreCase.Equals(TemplateHelpers.GetProperty(x, "name")?.Value.ToString(), "value")) is { } copyEntry)
                {
                    var copyName = TemplateHelpers.AssertRequiredProperty(copyEntry, "name", "The copy object is missing a \"name\" property").ToString();
                    var count = TemplateHelpers.AssertRequiredProperty(copyEntry, "count", "The copy object is missing a \"count\" property");
                    var input = TemplateHelpers.AssertRequiredProperty(copyEntry, "input", "The copy object is missing a \"input\" property");
                    paramValueSyntax = ProcessNamedCopySyntax(input, PropertyCopyLoopIndexVar, input => ParseJToken(input), count, copyName);
                }
                else
                {
                    paramValueSyntax = ParseJToken(paramObj["value"]);
                }

                paramProperties.Add(SyntaxFactory.CreateObjectProperty(param.Name, paramValueSyntax));
            }

            var properties = new List<ObjectPropertySyntax>();
            if (TemplateHelpers.GetProperty(resource, "name") is { } nameProperty)
            {
                properties.Add(SyntaxFactory.CreateObjectProperty("name", ParseJToken(nameProperty.Value)));
            }

            var scope = TryGetSubscriptionOrResourceGroupScope(resource);
            if (scope is not null)
            {
                properties.Add(SyntaxFactory.CreateObjectProperty("scope", scope));
            }

            properties.Add(SyntaxFactory.CreateObjectProperty("params", SyntaxFactory.CreateObject(paramProperties)));

            var dependsOn = ProcessDependsOn(copyResourceLookup, resource);
            if (dependsOn != null)
            {
                properties.Add(SyntaxFactory.CreateObjectProperty("dependsOn", dependsOn));
            }

            return SyntaxFactory.CreateObject(properties);
        }

        private SyntaxBase? TryGetResourceScopeProperty(JObject resource)
        {
            if (TemplateHelpers.GetProperty(resource, "scope") is not JProperty scopeProperty)
            {
                return TryGetSubscriptionOrResourceGroupScope(resource);
            }

            var scopeExpression = ExpressionHelpers.ParseExpression(scopeProperty.Value.ToString());
            if (scopeExpression is JTokenExpression value && string.Equals(value.Value.ToString(), "/", StringComparison.OrdinalIgnoreCase))
            {
                // tenant scope resources can be deployed from any other scope as long as the "scope" property is set to "/"
                // the bicep equivalent is "scope: tenant()"
                return SyntaxFactory.CreateFunctionCall("tenant");
            }

            if (TryLookupSymbolicResource(scopeExpression) is { } symbolicRef)
            {
                return CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
            }

            if (TryLookupResource(scopeExpression) is string resourceName)
            {
                return SyntaxFactory.CreateIdentifier(resourceName);
            }

            if (TryParseStringExpression(scopeExpression) is SyntaxBase parsedSyntax)
            {
                return parsedSyntax;
            }

            throw new ConversionFailedException($"Parsing failed for property value {scopeProperty}", scopeProperty);
        }

        private static JToken? TryEvaluate(IEvaluationContext evalContext, string expression)
        {
            try
            {
                return ExpressionsEngine.ParseLanguageExpression(expression).EvaluateExpression(evalContext);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private SyntaxBase ParseResource(IEvaluationContext evalContext, IReadOnlyDictionary<string, string> copyResourceLookup, ResourceEntry entry)
        {
            var (symbolicName, resource) = entry;
            var isExtensible = IsExtensibleResource(resource);

            // mandatory properties
            var (typeString, nameString, apiVersionString) = symbolicName is not null
                ? TemplateHelpers.ParseSymbolicResource(resource, isExtensible)
                : TemplateHelpers.ParseResource(resource);
            if (apiVersionString is not null && ExpressionsEngine.IsLanguageExpression(apiVersionString))
            {
                // Using variables to define API versions is a common authoring pattern used in JSON.
                // It's not suported in Bicep. Let's try to detect it and fix it where possible.
                apiVersionString = TryEvaluate(evalContext, apiVersionString) switch
                {
                    JValue jValue when jValue.IsTextBasedJTokenType() => jValue.ToString(CultureInfo.InvariantCulture),
                    _ => apiVersionString,
                };
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(typeString, "Microsoft.Resources/deployments"))
            {
                return ParseModule(copyResourceLookup, resource, symbolicName, typeString, nameString);
            }

            Token? existingKeyword = null;
            if (TemplateHelpers.GetProperty(resource, "existing") is { } existingProp)
            {
                if (existingProp.Value.Type != JTokenType.Boolean)
                {
                    throw new ConversionFailedException("Expected the value of the \"existing\" property to be a boolean.", existingProp);
                }

                if (existingProp.Value.Value<bool>())
                {
                    existingKeyword = SyntaxFactory.ExistingKeywordToken;
                }
            }

            // Metadata/description should be first
            var decoratorsAndNewLines = ProcessMetadataDescription(name => resource[name]).ToList();

            if (TemplateHelpers.GetProperty(resource, "@options") is { } optionsProp)
            {
                var optionsObj = TemplateHelpers.AssertObject(optionsProp.Value, "Expected \"@options\" to be an object.");
                foreach (var option in optionsObj.Properties().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var argsArray = TemplateHelpers.AssertArray(option.Value, $"Expected \"@options.{option.Name}\" to be an array.");
                    var argSyntaxes = argsArray.Select(ParseJToken).ToArray();
                    decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(option.Name, argSyntaxes));
                    decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
                }
            }

            if (TemplateHelpers.GetProperty(resource, LanguageConstants.ResourceMethodPropertyName) is { } methodProp)
            {
                var methodValue = TemplateHelpers.AssertString(methodProp.Value, $"Expected \"{LanguageConstants.ResourceMethodPropertyName}\" to be a string.");
                if (string.Equals(methodValue, LanguageConstants.ResourceMethodPatchValue, StringComparison.OrdinalIgnoreCase))
                {
                    decoratorsAndNewLines.Add(SyntaxFactory.CreateDecorator(LanguageConstants.PatchDecoratorName));
                    decoratorsAndNewLines.Add(SyntaxFactory.NewlineToken);
                }
                else
                {
                    throw new ConversionFailedException($"Unsupported resource method '{methodValue}'.", methodProp);
                }
            }

            var (value, resourceCopyDecorators) = ProcessResourceCopy(resource, resource =>
            {
                var body = isExtensible
                    ? ProcessExtensibleResourceBody(copyResourceLookup, resource)
                    : ProcessResourceBody(copyResourceLookup, resource);

                return ProcessCondition(resource, body);
            });

            decoratorsAndNewLines.AddRange(resourceCopyDecorators);

            var identifier = symbolicName is not null
                ? nameResolver.TryLookupSymbolicName(symbolicName) ?? throw new ArgumentException($"Unable to find resource {symbolicName}")
                : nameString is not null
                    ? nameResolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(nameString)) ?? throw new ArgumentException($"Unable to find resource {typeString} {nameString}")
                    : throw new ArgumentException($"Unable to find resource {typeString}");

            var fullTypeString = apiVersionString is not null ? $"{typeString}@{apiVersionString}" : typeString;

            return new ResourceDeclarationSyntax(
                decoratorsAndNewLines,
                SyntaxFactory.ResourceKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                SyntaxFactory.CreateStringLiteral(fullTypeString),
                existingKeyword,
                SyntaxFactory.AssignmentToken,
                [],
                value);
        }

        private ObjectSyntax ProcessExtensibleResourceBody(IReadOnlyDictionary<string, string> copyResourceLookup, JObject resource)
        {
            var topLevelProperties = new List<ObjectPropertySyntax>();
            if (TemplateHelpers.GetProperty(resource, "properties")?.Value is JObject propsObj)
            {
                var parsedProps = ParseJObject(propsObj);
                topLevelProperties.AddRange(parsedProps.Properties);
            }

            var dependsOn = ProcessDependsOn(copyResourceLookup, resource);
            if (dependsOn != null)
            {
                topLevelProperties.Add(SyntaxFactory.CreateObjectProperty("dependsOn", dependsOn));
            }

            return SyntaxFactory.CreateObject(topLevelProperties);
        }

        private ObjectSyntax ProcessResourceBody(IReadOnlyDictionary<string, string> copyResourceLookup, JObject resource)
        {
            var expectedResourceProps = new HashSet<string>(new[]
            {
                "name",
                "type",
                "apiVersion",
                "sku",
                "kind",
                "managedBy",
                "managedByExtended",
                "location",
                "extendedLocation",
                "zones",
                "plan",
                "eTag",
                "tags",
                "scale",
                "identity",
                "properties",
                "dependsOn",
                "comments",
                "scope",
                "metadata",
                "asserts",
            }, StringComparer.OrdinalIgnoreCase);

            var resourcePropsToOmit = new HashSet<string>(new[]
            {
                "condition",
                LanguageConstants.CopyLoopIdentifier,
                "existing",
                "import",
                "extension",
                "@options",
                LanguageConstants.ResourceMethodPropertyName,
                "type",
                "apiVersion",
                "dependsOn",
                "comments",
                "scope",
                "subscriptionId",
                "resourceGroup",
                "metadata",
            }, StringComparer.OrdinalIgnoreCase);

            var topLevelProperties = new List<ObjectPropertySyntax>();
            var scope = TryGetResourceScopeProperty(resource);
            if (scope is not null)
            {
                topLevelProperties.Add(SyntaxFactory.CreateObjectProperty("scope", scope));
            }

            foreach (var prop in resource.Properties())
            {
                if (resourcePropsToOmit.Contains(prop.Name))
                {
                    continue;
                }

                if (!expectedResourceProps.Contains(prop.Name))
                {
                    throw new ConversionFailedException($"Unrecognized top-level resource property '{prop.Name}'", prop);
                }

                var valueSyntax = TryParseJToken(prop.Value);
                if (valueSyntax == null)
                {
                    throw new ConversionFailedException($"Parsing failed for property value {prop.Value}", prop.Value);
                }

                topLevelProperties.Add(SyntaxFactory.CreateObjectProperty(prop.Name, valueSyntax));
            }

            var dependsOn = ProcessDependsOn(copyResourceLookup, resource);
            if (dependsOn != null)
            {
                topLevelProperties.Add(SyntaxFactory.CreateObjectProperty("dependsOn", dependsOn));
            }

            return SyntaxFactory.CreateObject(topLevelProperties);
        }

        private OutputDeclarationSyntax ParseOutput(JProperty value)
        {
            var outputObj = TemplateHelpers.AssertObject(value.Value, $"Expected output '{value.Name}' to be an object");
            var finalTypeSyntax = ParseTypeSchema(outputObj, allowAllowedValuesAsUnion: true, out var decoratorsAndNewLines);

            var identifier = nameResolver.TryLookupName(NameType.Output, value.Name) ?? throw new ConversionFailedException($"Unable to find output {value.Name}", value);

            SyntaxBase valueSyntax;
            var copyVal = outputObj[LanguageConstants.CopyLoopIdentifier];
            if (copyVal is null)
            {
                valueSyntax = ParseJToken(outputObj["value"]);
            }
            else
            {
                if (copyVal is not JObject copyProperty)
                {
                    throw new ConversionFailedException($"Expected a copy object", copyVal);
                }

                var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property").ToString();
                var input = TemplateHelpers.AssertRequiredProperty(copyProperty, "input", "The copy object is missing an \"input\" property");

                valueSyntax = ProcessUnnamedCopySyntax(input, ResourceCopyLoopIndexVar, value => ParseJToken(value), count);
            }

            return new OutputDeclarationSyntax(
                decoratorsAndNewLines,
                SyntaxFactory.OutputKeywordToken,
                SyntaxFactory.CreateIdentifierWithTrailingSpace(identifier),
                finalTypeSyntax,
                SyntaxFactory.AssignmentToken,
                valueSyntax);
        }

        private TargetScopeSyntax? ParseTargetScope(JObject template)
        {
            var schema = TemplateHelpers.AssertRequiredProperty(template, "$schema", "Unable to find a template property named $schema.");
            if (!Uri.TryCreate(schema.ToString(), UriKind.Absolute, out var schemaUri))
            {
                schemaUri = null;
            }

            switch (schemaUri?.AbsolutePath)
            {
                case "/schemas/2019-08-01/tenantDeploymentTemplate.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("tenant"));
                case "/schemas/2019-08-01/managementGroupDeploymentTemplate.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("managementGroup"));
                case "/schemas/2018-05-01/subscriptionDeploymentTemplate.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("subscription"));
                // This is for decompilation of DSC JSON config documents, which
                // is a best-effort attempt and ought to work as long as they
                // stick to ARMv1.
                case "/dsc/schemas/v3/bundled/config/document.json":
                    return new TargetScopeSyntax(
                        SyntaxFactory.TargetScopeKeywordToken,
                        SyntaxFactory.AssignmentToken,
                        SyntaxFactory.CreateStringLiteral("local"));
                case "/schemas/2014-04-01-preview/deploymentTemplate.json":
                case "/schemas/2015-01-01/deploymentTemplate.json":
                case "/schemas/2019-04-01/deploymentTemplate.json":
                    // targetScope not required for rg-level templates as 'resourceGroup' is the default
                    return null;
            }

            throw new ConversionFailedException($"$schema value \"{schema}\" did not match any of the known ARM template deployment schemas.", schema);
        }

        private static SyntaxBase CreateWarningComment(string message)
        {
            var commentTrivia = new SyntaxTrivia(SyntaxTriviaType.SingleLineComment, TextSpan.Nil, $"// WARNING: {message}");
            return SyntaxFactory.GetNewlineToken(leadingTrivia: commentTrivia.AsEnumerable());
        }

        private static void AddSyntaxBlock(IList<SyntaxBase> syntaxes, IEnumerable<SyntaxBase> syntaxesToAdd, bool newLineBetweenItems)
        {
            // force enumeration
            var syntaxesToAddArray = syntaxesToAdd.ToArray();

            for (var i = 0; i < syntaxesToAddArray.Length; i++)
            {
                syntaxes.Add(syntaxesToAddArray[i]);
                if (newLineBetweenItems && i < syntaxesToAddArray.Length - 1)
                {
                    // only add a new line between items, not after the last item
                    syntaxes.Add(SyntaxFactory.NewlineToken);
                }
            }

            if (syntaxesToAddArray.Any())
            {
                // always add a new line after a block
                syntaxes.Add(SyntaxFactory.NewlineToken);
            }
        }

        private static IEnumerable<(string name, JToken value, bool isCopyVariable)> GetVariables(IEnumerable<JProperty> variables)
        {
            var variablesArray = variables.ToArray();
            var nonCopyVariables = variablesArray.Where(x => !StringComparer.OrdinalIgnoreCase.Equals(x.Name, LanguageConstants.CopyLoopIdentifier));
            foreach (var nonCopyVariable in nonCopyVariables)
            {
                yield return (nonCopyVariable.Name, nonCopyVariable.Value, false);
            }

            var copyVariables = variablesArray.FirstOrDefault(x => StringComparer.OrdinalIgnoreCase.Equals(x.Name, LanguageConstants.CopyLoopIdentifier))?.Value as JArray;
            foreach (var copyVariable in copyVariables ?? Enumerable.Empty<JToken>())
            {
                if (copyVariable is not JObject variableObject)
                {
                    throw new ConversionFailedException($"Expected a copy object", copyVariable);
                }

                var name = TemplateHelpers.AssertRequiredProperty(variableObject, "name", "The copy object is missing a \"name\" property").ToString();

                yield return (name, variableObject, true);
            }
        }

        public static IEnumerable<(string @namespace, string name, JObject declaration)> GetFunctions(IEnumerable<JToken> functionsBlock)
        {
            foreach (var ns in functionsBlock)
            {
                var nsObject = TemplateHelpers.AssertObject(ns);
                var nsName = TemplateHelpers.AssertString(TemplateHelpers.AssertRequiredProperty(nsObject, "namespace"));
                var members = TemplateHelpers.AssertRequiredProperty(nsObject, "members");

                var membersObject = TemplateHelpers.AssertObject(members);

                foreach (var property in membersObject.Properties())
                {
                    var functionName = property.Name;
                    var functionObject = TemplateHelpers.AssertObject(property.Value);

                    yield return (nsName, functionName, functionObject);
                }
            }
        }

        private List<CompileTimeImportDeclarationSyntax> RegisterAndBuildCompileTimeImports(IReadOnlyList<ExtractedImportGroup> extractedGroups)
        {
            var importDeclarations = new List<CompileTimeImportDeclarationSyntax>();
            foreach (var group in extractedGroups)
            {
                var importedUri = bicepFileUri.Resolve(group.RelativePath);
                var nestedConverter = new TemplateConverter(this.sourceFileFactory, workspace, importedUri, group.SyntheticTemplate, this.jsonTemplateUrisByModule, this.options);
                var importedBicepFile = this.sourceFileFactory.CreateBicepFile(importedUri, nestedConverter.Parse().ToString());
                workspace.UpsertSourceFile(importedBicepFile);

                var importItems = new List<SyntaxBase>();
                foreach (var (nameType, rawArmKey, exportedName) in group.Symbols)
                {
                    var localAlias = nameResolver.TryRequestName(nameType, exportedName)
                        ?? nameResolver.TryRequestName(nameType, rawArmKey)
                        ?? throw new ConversionFailedException($"Unable to pick unique name for imported symbol '{exportedName}'", template);

                    importedSymbolAliases[(nameType, rawArmKey)] = localAlias;

                    if (importItems.Count > 0)
                    {
                        importItems.Add(SyntaxFactory.CommaToken);
                    }

                    SyntaxBase? asClause = string.Equals(localAlias, exportedName, StringComparison.Ordinal)
                        ? null
                        : new AliasAsClauseSyntax(SyntaxFactory.AsKeywordToken, SyntaxFactory.CreateIdentifier(localAlias));

                    importItems.Add(new ImportedSymbolsListItemSyntax(SyntaxFactory.CreateIdentifier(exportedName), asClause));
                }

                importDeclarations.Add(new CompileTimeImportDeclarationSyntax(
                    [],
                    SyntaxFactory.ImportKeywordToken,
                    new ImportedSymbolsListSyntax(SyntaxFactory.LeftBraceToken, importItems, SyntaxFactory.RightBraceToken),
                    new CompileTimeImportFromClauseSyntax(SyntaxFactory.FromKeywordToken, SyntaxFactory.CreateStringLiteral(group.RelativePath))));
            }

            return importDeclarations;
        }

        private ProgramSyntax Parse()
        {
            var statements = new List<SyntaxBase>();

            var targetScope = ParseTargetScope(template);
            if (targetScope != null)
            {
                statements.Add(targetScope);
            }

            var metadata = (TemplateHelpers.GetProperty(template, "metadata")?.Value as JObject ?? new JObject()).Properties();
            var definitions = (TemplateHelpers.GetProperty(template, "definitions")?.Value as JObject ?? new JObject()).Properties();
            var imports = (TemplateHelpers.GetProperty(template, "imports")?.Value as JObject ?? new JObject()).Properties();
            var extensions = (TemplateHelpers.GetProperty(template, "extensions")?.Value as JObject ?? new JObject()).Properties();
            var parameters = (TemplateHelpers.GetProperty(template, "parameters")?.Value as JObject ?? new JObject()).Properties();
            var variables = (TemplateHelpers.GetProperty(template, "variables")?.Value as JObject ?? new JObject()).Properties();
            var outputs = (TemplateHelpers.GetProperty(template, "outputs")?.Value as JObject ?? new JObject()).Properties();
            var functions = TemplateHelpers.GetProperty(template, "functions")?.Value as JArray ?? new JArray();

            foreach (var imp in imports)
            {
                if (imp.Value is JObject impObj &&
                    string.Equals(TemplateHelpers.GetProperty(impObj, "provider")?.Value.ToString(), "AzureResourceManager", StringComparison.OrdinalIgnoreCase))
                {
                    azExtensionAliases.Add(imp.Name);
                }
            }

            foreach (var ext in extensions)
            {
                if (ext.Value is JObject extObj &&
                    string.Equals(TemplateHelpers.GetProperty(extObj, "name")?.Value.ToString(), "AzureResourceManager", StringComparison.OrdinalIgnoreCase))
                {
                    azExtensionAliases.Add(ext.Name);
                }
            }

            if (TemplateHelpers.GetNestedProperty(template, "metadata", LanguageConstants.TemplateMetadataExportedVariablesName) is JArray exportedVarsArray)
            {
                foreach (var entry in exportedVarsArray.OfType<JObject>())
                {
                    if (TemplateHelpers.GetProperty(entry, "name")?.Value.Value<string>() is { } varName)
                    {
                        var typeSchema = TemplateHelpers.GetProperty(entry, "type")?.Value as JObject;
                        var description = TemplateHelpers.GetProperty(entry, LanguageConstants.MetadataDescriptionPropertyName)?.Value.Value<string>();
                        exportedVariablesByName[varName] = (typeSchema, description);
                    }
                }
            }

            var resourcesToken = TemplateHelpers.GetProperty(template, "resources")?.Value;
            ResourceEntry[] flattenedResources;
            if (resourcesToken is JObject resourcesObject)
            {
                flattenedResources = resourcesObject.Properties()
                    .Select(prop =>
                    {
                        var resourceObj = prop.Value as JObject
                            ?? throw new ConversionFailedException($"Unable to read resource '{prop.Name}'", prop.Value);
                        return new ResourceEntry(prop.Name, resourceObj);
                    })
                    .ToArray();
            }
            else if (resourcesToken is JArray resourcesArray)
            {
                // FlattenAndNormalizeResource has side effects, so use .ToArray() to force single enumeration
                flattenedResources = resourcesArray
                    .SelectMany(TemplateHelpers.FlattenAndNormalizeResource)
                    .Select(resource => new ResourceEntry(null, resource))
                    .ToArray();
            }
            else if (resourcesToken is null)
            {
                flattenedResources = [];
            }
            else
            {
                throw new ConversionFailedException("Expected \"resources\" to be an array or object", resourcesToken);
            }

            var definitionsList = definitions.ToArray();
            var functionsList = GetFunctions(functions).ToArray();
            var variablesList = GetVariables(variables).ToArray();

            var extracted = CompileTimeImportExtractor.Extract(
                template,
                bicepFileUri,
                workspace,
                definitionsList,
                functionsList,
                variablesList,
                GetBicepFunctionName);

            var remainingDefinitions = definitionsList.Where(d => !extracted.ExtractedDefinitions.Contains(d.Name)).ToArray();
            var remainingFunctions = functionsList.Where(f => !extracted.ExtractedFunctions.Contains(GetBicepFunctionName(f.@namespace, f.name))).ToArray();
            var remainingVariables = variablesList.Where(v => !extracted.ExtractedVariables.Contains(v.name)).ToArray();

            RegisterNames(parameters, remainingDefinitions, flattenedResources, remainingVariables, outputs, remainingFunctions);

            var compileTimeImports = RegisterAndBuildCompileTimeImports(extracted.Groups);

            var copyResourceLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (symbolicName, resource) in flattenedResources)
            {
                var loopName = TemplateHelpers.GetNestedProperty(resource, LanguageConstants.CopyLoopIdentifier, "name")?.ToString();
                if (loopName is null)
                {
                    continue;
                }

                string? resourceRef;
                if (symbolicName is not null)
                {
                    resourceRef = nameResolver.TryLookupSymbolicName(symbolicName);
                }
                else
                {
                    var (typeString, nameString, _) = TemplateHelpers.ParseResource(resource);
                    resourceRef = nameResolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(nameString));
                }

                if (resourceRef is not null)
                {
                    copyResourceLookup[loopName] = resourceRef;
                }
            }

            var variablesByName = variablesList.ToOrdinalInsensitiveDictionary(x => x.name, x => x);

            var evalContext = new TemplateExpressionEvaluationHelper
            {
                OnGetVariable = (variableName, _) => variablesByName[variableName].value,
            }.EvaluationContext;

            // We are ignoring _generator metadata since it is generated by bicep build
            AddSyntaxBlock(statements, metadata.Where(x => !x.Name.StartsWith('_')).Select(ParseMetadata), false);
            AddSyntaxBlock(statements, imports.Select(x => ParseExtension(x, isExtensionsBlock: false)), false);
            AddSyntaxBlock(statements, extensions.Select(x => ParseExtension(x, isExtensionsBlock: true)), false);
            AddSyntaxBlock(statements, compileTimeImports, false);
            AddSyntaxBlock(statements, remainingDefinitions.Select(ParseTypeDeclaration), true);
            AddSyntaxBlock(statements, remainingFunctions.Select(x => ParseFunctionDeclaration(x.@namespace, x.name, x.declaration)), true);
            AddSyntaxBlock(statements, parameters.Select(ParseParam), false);
            AddSyntaxBlock(statements, remainingVariables.Select(x => ParseVariable(x.name, x.value, x.isCopyVariable)), false);
            AddSyntaxBlock(statements, flattenedResources.Select(resource => ParseResource(evalContext, copyResourceLookup, resource)), true);
            AddSyntaxBlock(statements, outputs.Select(ParseOutput), false);

            return new ProgramSyntax(
                statements.SelectMany(x => new[] { x, SyntaxFactory.NewlineToken }),
                SyntaxFactory.EndOfFileToken);
        }

        private T PerformScopedAction<T>(Func<T> action, IEnumerable<string> scopeVariables, IEnumerable<string> scopeParameters)
        {
            var prevNameResolver = nameResolver;

            try
            {
                nameResolver = new ScopedNamingResolver(prevNameResolver, scopeVariables, scopeParameters);

                return action();
            }
            finally
            {
                nameResolver = prevNameResolver;
            }
        }

        private static string GetBicepFunctionName(string @namespace, string name)
        {
            if (@namespace == EmitConstants.UserDefinedFunctionsNamespace)
            {
                // although we don't want to encourage decompilation of Bicep-generated templates, it doesn't
                // hurt to special-case Bicep-emitted output, where we use the namespace '__bicep'.
                return name;
            }

            return $"{@namespace}_{name}";
        }
    }
}
