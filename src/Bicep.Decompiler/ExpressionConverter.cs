// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Bicep.Core;
using Bicep.Core.Extensions;
using Bicep.Core.Parsing;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.Syntax;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Decompiler.BicepHelpers;
using Bicep.Decompiler.Exceptions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler;

internal sealed class ExpressionConverter(TemplateConversionContext context, bool isOutput = false, IEnumerable<string>? dependencies = null)
{
    public SyntaxBase? TryParseJToken(JToken? value)
        => value is null ? null : ParseJToken(value);

    public SyntaxBase ParseJToken(JToken? value)
        => value switch
        {
            JObject jObject => ParseJObject(jObject),
            JArray jArray => ParseJArray(jArray),
            JValue jValue => ParseJValue(jValue, permitExpressions: true),
            null => throw new ArgumentNullException(nameof(value)),
            _ => throw new ConversionFailedException($"Unrecognized token type {value.Type}", value),
        };

    public static ExpressionSyntax ParseIntegerJToken(JValue value)
        => SyntaxFactory.CreatePositiveOrNegativeInteger(value.Value<long>());

    public SyntaxBase CreateResourceReferenceSyntax(string bicepName, LanguageExpression? indexExpression)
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

    public SyntaxBase? TryParseStringExpression(LanguageExpression expression)
    {
        // Bicep cannot contain an array or object literal inside an interpolation, even in a nested call.
        if (ContainsCollectionLiteral(expression))
        {
            return null;
        }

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
            var syntax = ParseFunctionExpression(functionExpression);

            // Flattening simplifies format('{0}', x) to x, which isn't always a string, so convert it to a string again.
            // StringInterpolationSimplifierRewriter removes the conversion if x is known to be a string.
            var returnsString = expression is FunctionExpression original && (original.IsNamed("concat") || original.IsNamed("format"));
            return returnsString && !functionExpression.IsNamed("format")
                ? SyntaxFactory.CreateString(["", ""], [syntax])
                : syntax;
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

    private static bool ContainsCollectionLiteral(LanguageExpression expression)
        => expression is FunctionExpression function &&
            (function.IsNamed("createArray") || function.IsNamed("createObject") ||
                function.Parameters.Any(ContainsCollectionLiteral) || function.Properties.Any(ContainsCollectionLiteral));

    public SyntaxBase ParseLanguageExpression(LanguageExpression expression)
        => expression switch
        {
            JTokenExpression jTokenExpression => ParseJTokenExpression(jTokenExpression),
            FunctionExpression functionExpression => ParseFunctionExpression(functionExpression),
            _ => throw new NotImplementedException($"Unrecognized expression {ExpressionsEngine.SerializeExpression(expression)}"),
        };

    public ObjectSyntax ParseJObject(JObject jObject)
    {
        var properties = new List<ObjectPropertySyntax>();
        foreach (var property in jObject.Properties())
        {
            var key = property.Name;
            var value = property.Value;

            // here we're handling a property copy
            if (StringComparer.OrdinalIgnoreCase.Equals(key, LanguageConstants.CopyLoopIdentifier) && value is JArray)
            {
                foreach (var entry in value)
                {
                    if (entry is not JObject copyProperty)
                    {
                        throw new ConversionFailedException($"Expected a copy object", entry);
                    }

                    TemplateHelpers.ValidateProperties(copyProperty, "property copy", "name", "count", "input");
                    var name = TemplateHelpers.AssertRequiredProperty(copyProperty, "name", "The copy object is missing a \"name\" property").ToString();
                    var count = TemplateHelpers.AssertRequiredProperty(copyProperty, "count", "The copy object is missing a \"count\" property");
                    var input = TemplateHelpers.AssertRequiredProperty(copyProperty, "input", "The copy object is missing a \"input\" property");

                    var objectVal = ProcessPropertyCopySyntax(input, count, name);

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

    private SyntaxBase ProcessPropertyCopySyntax(JToken input, JToken count, string name)
    {
        var useForExpression = context.AllowPropertyLoops;
        var indexIdentifier = context.GetCopyLoopIndexName(TemplateConversionContext.PropertyCopyLoopIndexVar, input);
        var forSyntax = ProcessCopySyntax(
            input,
            indexIdentifier,
            input => context.WithoutPropertyLoops(() => ParseJToken(input)),
            count,
            name);

        if (useForExpression)
        {
            return forSyntax;
        }

        return CreateSysFunctionCall(
            "map",
            forSyntax.Expression,
            SyntaxFactory.CreateLambdaSyntax([indexIdentifier], forSyntax.Body));
    }

    private SyntaxBase CreateSysFunctionCall(string functionName, params SyntaxBase[] arguments)
        => CreateBuiltInCall(SystemNamespaceType.BuiltInName, functionName, arguments);

    public SyntaxBase CreateAzFunctionCall(string functionName, params SyntaxBase[] arguments)
        => CreateBuiltInCall(AzNamespaceType.BuiltInName, functionName, arguments);

    private SyntaxBase CreateBuiltInCall(string namespaceName, string functionName, SyntaxBase[] arguments)
        => context.IsSymbolShadowed(functionName)
            ? SyntaxFactory.CreateInstanceFunctionCall(SyntaxFactory.CreateIdentifier(namespaceName), functionName, arguments)
            : SyntaxFactory.CreateFunctionCall(functionName, arguments);

    public ForSyntax ProcessCopySyntax<TToken>(TToken input, string indexIdentifier, Func<TToken, SyntaxBase> getSyntaxForInputFunc, JToken count, string? name = null)
        where TToken : JToken
    {
        return context.PerformScopedAction(() =>
        {
            input = JTokenHelpers.RewriteExpressions(input, (token, expression) =>
            {
                if (expression is not FunctionExpression function || !function.IsNamed("copyIndex"))
                {
                    return expression;
                }

                var args = function.Parameters.AsSpan();
                if (args.Length > 0 && ExpressionHelpers.TryGetStringValue(args[0]) is { } loopName)
                {
                    // A nested property copy shadows a same-named resource loop only inside its input.
                    if (loopName != name || token.Ancestors().OfType<JProperty>().Any(p =>
                        StringComparer.OrdinalIgnoreCase.Equals(p.Name, "input") &&
                        p.Parent is JObject { Parent: JArray { Parent: JProperty copy } } entry &&
                        StringComparer.OrdinalIgnoreCase.Equals(copy.Name, "copy") &&
                        TemplateHelpers.GetProperty(entry, "name")?.Value.ToString() == loopName))
                    {
                        return expression;
                    }
                    args = args[1..];
                }
                if (args.Length == 0)
                {
                    return new FunctionExpression("variables", [new JTokenExpression(indexIdentifier)], function.Properties);
                }
                if (args.Length == 1)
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
                            args[0],
                        ],
                        function.Properties);
                }

                return expression;
            });

            var range = CreateSysFunctionCall("range", SyntaxFactory.CreatePositiveOrNegativeInteger(0), ParseJToken(count));
            return SyntaxFactory.CreateForSyntax(indexIdentifier, range, getSyntaxForInputFunc(input));
        }, [indexIdentifier], []);
    }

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

            var leftParameter = expression.Parameters[0];
            var rightParameter = expression.Parameters[1];
            // if token is = or != check to see if they are insensitive conditions i.e =~ or !~
            if (binaryTokenType is TokenType.Equals || binaryTokenType is TokenType.NotEquals)
            {
                if (leftParameter is FunctionExpression { Parameters: [var left], Properties.Length: 0 } leftFunction &&
                    rightParameter is FunctionExpression { Parameters: [var right], Properties.Length: 0 } rightFunction &&
                    leftFunction.IsNamed("toLower") && rightFunction.IsNamed("toLower"))
                {
                    leftParameter = left;
                    rightParameter = right;
                    binaryTokenType = binaryTokenType == TokenType.Equals ? TokenType.EqualsInsensitive : TokenType.NotEqualsInsensitive;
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
                    targetExpr.Properties.Length == 0 &&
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

    private static bool CanInterpolate(FunctionExpression function)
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
            (expression.Parameters.Length == 0 ||
                (expression.Parameters.Length == 1 &&
                    string.Equals(ExpressionHelpers.TryGetStringValue(expression.Parameters[0]), "full", StringComparison.OrdinalIgnoreCase)));

    private SyntaxBase ParseFunctionExpression(FunctionExpression expression)
    {
        if (TryParseResourceAccessChain(expression) is { } chainSyntax)
        {
            return chainSyntax;
        }

        SyntaxBase? baseSyntax = null;
        switch (expression.Function.ToLowerInvariant())
        {
            case "parameters":
                baseSyntax = ParseParamOrVarFunctionExpression(expression, NameType.Parameter);
                break;
            case "variables":
                baseSyntax = ParseParamOrVarFunctionExpression(expression, NameType.Variable);
                break;
            case "reference":
                if (expression.Parameters.Length >= 1 && context.TryLookupSymbolicResource(expression.Parameters[0]) is { } symbolicRef)
                {
                    if (!context.ModuleIdentifiers.Contains(symbolicRef.bicepName))
                    {
                        baseSyntax = CreateSymbolicReferenceSyntax(expression, symbolicRef, safePropertiesAccess: false);
                    }
                }
                else if (expression.Parameters.Length == 1 &&
                    context.TryLookupResource(expression.Parameters[0], isReference: true) is { } resourceName &&
                    !context.ModuleIdentifiers.Contains(resourceName))
                {
                    baseSyntax = new PropertyAccessSyntax(
                        SyntaxFactory.CreateVariableAccess(resourceName),
                        SyntaxFactory.DotToken,
                        null,
                        SyntaxFactory.CreateIdentifier("properties"));
                }
                break;
            case "references":
                if (expression.Parameters.Length >= 1 &&
                    context.TryLookupSymbolicResource(expression.Parameters[0]) is { indexExpression: null } refsSymbolicRef)
                {
                    var isFull = expression.Parameters.Length == 2 &&
                        string.Equals(ExpressionHelpers.TryGetStringValue(expression.Parameters[1]), "full", StringComparison.OrdinalIgnoreCase);

                    if (isFull || (expression.Parameters.Length == 1 && context.ExtensibleResourceIdentifiers.Contains(refsSymbolicRef.bicepName)))
                    {
                        baseSyntax = new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(refsSymbolicRef.bicepName));
                    }
                    else if (expression.Parameters.Length == 1 && !context.ModuleIdentifiers.Contains(refsSymbolicRef.bicepName))
                    {
                        baseSyntax = CreateSysFunctionCall(
                            "map",
                            new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(refsSymbolicRef.bicepName)),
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
            case "target":
                if (IsTargetFullOrEmpty(expression))
                {
                    baseSyntax = SyntaxFactory.CreateInstanceFunctionCall(
                        SyntaxFactory.CreateIdentifier(ThisNamespaceType.BuiltInName),
                        "existingResource");
                }
                break;
            case "resourceinfo":
                if (expression.Parameters.Length == 1 && context.TryLookupSymbolicResource(expression.Parameters[0]) is { } infoSymbolicRef)
                {
                    baseSyntax = CreateResourceReferenceSyntax(infoSymbolicRef.bicepName, infoSymbolicRef.indexExpression);
                }
                break;
            case "resourceid":
                if (context.TryLookupResource(expression) is { } idResourceName && !context.ModuleIdentifiers.Contains(idResourceName) &&
                    PreservesDeploymentOrder(idResourceName))
                {
                    baseSyntax = new PropertyAccessSyntax(
                        SyntaxFactory.CreateVariableAccess(idResourceName),
                        SyntaxFactory.DotToken,
                        null,
                        SyntaxFactory.CreateIdentifier("id"));
                }
                break;
            case "format":
                if (ExpressionHelpers.TryConvertFormatToConcat(expression) is { } concatExpression)
                {
                    baseSyntax = TryParseStringExpression(concatExpression);
                }
                break;
            case "concat":
                if (CanInterpolate(expression))
                {
                    baseSyntax = TryParseStringExpression(expression);
                    if (baseSyntax is null)
                    {
                        // ARM permits mixed arguments, but Bicep's string concat overload needs any() for arrays.
                        var args = expression.Parameters.Select(ParseLanguageExpression)
                            .Select(arg => arg is ArraySyntax or ObjectSyntax ? CreateSysFunctionCall("any", arg) : arg);
                        baseSyntax = CreateSysFunctionCall("concat", [.. args]);
                    }
                }
                break;
            default:
                if (TryReplaceBannedFunction(expression, out var replacedBannedSyntax))
                {
                    baseSyntax = replacedBannedSyntax;
                }
                else if (expression.Function.StartsWith(LanguageConstants.ListFunctionPrefix, StringComparison.OrdinalIgnoreCase) &&
                    expression.Parameters.Length >= 1 &&
                    context.TryLookupSymbolicResource(expression.Parameters[0]) is { } listSymbolicRef &&
                    !context.ModuleIdentifiers.Contains(listSymbolicRef.bicepName))
                {
                    var targetSyntax = CreateResourceReferenceSyntax(listSymbolicRef.bicepName, listSymbolicRef.indexExpression);
                    var remainingArgs = expression.Parameters.Skip(1).Select(ParseLanguageExpression).ToArray();
                    baseSyntax = SyntaxFactory.CreateInstanceFunctionCall(targetSyntax, expression.Function, remainingArgs);
                }
                break;
        }

        if (baseSyntax == null)
        {
            var expressions = expression.Parameters.Select(ParseLanguageExpression).ToArray();

            if (expression.Function.Split('.') is { } funcNameArr &&
                funcNameArr.Length == 2 &&
                context.TryLookupSymbol(NameType.Function, TemplateConversionContext.GetBicepFunctionName(funcNameArr[0], funcNameArr[1])) is { } resolvedUdf)
            {
                // This is a reference to a user-defined function
                baseSyntax = resolvedUdf.WildcardAlias is { } wildcardAlias
                    ? SyntaxFactory.CreateInstanceFunctionCall(SyntaxFactory.CreateVariableAccess(wildcardAlias), resolvedUdf.SymbolName, expressions)
                    : SyntaxFactory.CreateFunctionCall(resolvedUdf.SymbolName, expressions);
            }
            else
            {
                baseSyntax = SyntaxHelpers.TryGetBuiltInFunction(expression.Function) is { } function
                    ? CreateBuiltInCall(function.Namespace, function.Name, expressions)
                    : SyntaxFactory.CreateFunctionCall(expression.Function, expressions);
            }
        }

        // ARM erases the any() required to index the string returned by toLower().
        if (expression.Properties.Length > 0 && expression.IsNamed("toLower"))
        {
            baseSyntax = CreateSysFunctionCall("any", baseSyntax);
        }
        foreach (var property in expression.Properties)
        {
            baseSyntax = ParsePropertyAccess(baseSyntax, property);
        }

        return baseSyntax;
    }

    private readonly record struct AccessSegment(LanguageExpression Key, bool IsSafe, bool AllowWrapped);

    private static (LanguageExpression Root, List<AccessSegment> Segments) FlattenAccessChain(LanguageExpression expression)
    {
        var segments = new List<AccessSegment>();
        var root = expression;

        void Unwrap(LanguageExpression current)
        {
            if (current is FunctionExpression fn)
            {
                if (fn.IsNamed("tryGet") && fn.Parameters.Length >= 2)
                {
                    Unwrap(fn.Parameters[0]);
                    segments.Add(new(fn.Parameters[1], IsSafe: true, AllowWrapped: false));
                    for (var i = 2; i < fn.Parameters.Length; i++)
                    {
                        segments.Add(new(fn.Parameters[i], IsSafe: false, AllowWrapped: true));
                    }
                }
                else if (fn.Properties.Length > 0)
                {
                    Unwrap(new FunctionExpression(fn.Function, fn.Parameters, []));
                }
                else
                {
                    root = current;
                    return;
                }

                foreach (var prop in fn.Properties)
                {
                    segments.Add(new(prop, IsSafe: false, AllowWrapped: false));
                }

                return;
            }

            root = current;
        }

        Unwrap(expression);
        return (root, segments);
    }

    private SyntaxBase? CreateSymbolicReferenceSyntax(FunctionExpression referenceExpr, (string bicepName, LanguageExpression? indexExpression) symbolicRef, bool safePropertiesAccess)
    {
        if (HasExplicitApiVersion(referenceExpr) &&
            (context.Resources.GetValueOrDefault(symbolicRef.bicepName)?.ApiVersion is not { } version ||
             ExpressionHelpers.TryGetStringValue(referenceExpr.Parameters[1]) != version))
        {
            return null;
        }

        if (context.ExtensibleResourceIdentifiers.Contains(symbolicRef.bicepName))
        {
            return CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
        }

        var isFull = referenceExpr.Parameters.Length is 2 or 3 &&
            string.Equals(ExpressionHelpers.TryGetStringValue(referenceExpr.Parameters[^1]), "full", StringComparison.OrdinalIgnoreCase);

        if (isFull)
        {
            return CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
        }

        if (referenceExpr.Parameters.Length is 1 or 2)
        {
            return new PropertyAccessSyntax(
                CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression),
                SyntaxFactory.DotToken,
                safePropertiesAccess ? SyntaxFactory.QuestionToken : null,
                SyntaxFactory.CreateIdentifier("properties"));
        }

        return null;
    }

    private static bool HasExplicitApiVersion(FunctionExpression reference) =>
        reference.Parameters.Length >= 2 && !(reference.Parameters.Length == 2 &&
            StringComparer.OrdinalIgnoreCase.Equals(ExpressionHelpers.TryGetStringValue(reference.Parameters[1]), "full"));

    private bool PreservesDeploymentOrder(string identifier) =>
        isOutput || dependencies?.Contains(identifier) == true;

    private (string bicepName, LanguageExpression? indexExpression)? TryLookupAccessTarget(FunctionExpression root)
    {
        if (root.Parameters.Length == 0)
        {
            return null;
        }

        if (context.TryLookupSymbolicResource(root.Parameters[0]) is { } symbolic)
        {
            return context.ModuleIdentifiers.Contains(symbolic.bicepName) && root.IsNamed("reference") && HasExplicitApiVersion(root)
                ? null : symbolic;
        }

        // Classic module outputs use reference(deploymentId, apiVersion).outputs.<name>.value.
        if (root.IsNamed("reference") && root.Parameters is [FunctionExpression id, var version] &&
            (id.IsNamed("resourceId") || id.IsNamed("extensionResourceId")) &&
            context.TryLookupResource(id) is { } module && context.ModuleIdentifiers.Contains(module) &&
            context.Resources.GetValueOrDefault(module)?.ApiVersion is { } declaredVersion &&
            ExpressionHelpers.TryGetStringValue(version) == declaredVersion && PreservesDeploymentOrder(module))
        {
            return (module, null);
        }

        return null;
    }

    private SyntaxBase? TryParseResourceAccessChain(FunctionExpression expression)
    {
        if (!expression.IsNamed("tryGet") &&
            !expression.IsNamed("listOutputsWithSecureValues") &&
            expression.Properties.Length == 0)
        {
            return null;
        }

        var (root, segments) = FlattenAccessChain(expression);
        LanguageExpression? guardCondition = null;
        if (segments.Count > 0 &&
            segments[0].IsSafe &&
            root is FunctionExpression ifExpr &&
            ifExpr.IsNamed("if") &&
            ifExpr.Parameters.Length == 3 &&
            ifExpr.Parameters[2] is FunctionExpression nullExpr &&
            nullExpr.IsNamed("null"))
        {
            guardCondition = ifExpr.Parameters[0];
            root = ifExpr.Parameters[1];
        }

        if (root is not FunctionExpression rootFunc || TryLookupAccessTarget(rootFunc) is not { } symbolicRef)
        {
            return null;
        }

        if (guardCondition is not null &&
            (!context.ResourceConditions.TryGetValue(symbolicRef.bicepName, out var resourceCondition) ||
                !StringComparer.Ordinal.Equals(
                    ExpressionsEngine.SerializeExpression(guardCondition),
                    ExpressionsEngine.SerializeExpression(resourceCondition))))
        {
            return null;
        }

        SyntaxBase? syntax = null;
        var nextSegment = 0;
        var isModule = context.ModuleIdentifiers.Contains(symbolicRef.bicepName);

        if (isModule && rootFunc.IsNamed("reference"))
        {
            if (segments.Count >= 3 &&
                string.Equals(ExpressionHelpers.TryGetStringValue(segments[0].Key), "outputs", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ExpressionHelpers.TryGetStringValue(segments[2].Key), "value", StringComparison.OrdinalIgnoreCase))
            {
                var moduleRef = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
                var outputsAccess = new PropertyAccessSyntax(
                    moduleRef,
                    SyntaxFactory.DotToken,
                    (guardCondition is not null || segments[0].IsSafe) ? SyntaxFactory.QuestionToken : null,
                    SyntaxFactory.CreateIdentifier("outputs"));
                syntax = ParsePropertyAccess(outputsAccess, segments[1].Key, safeNavigation: segments[1].IsSafe, allowWrappedProperties: segments[1].AllowWrapped);
                nextSegment = 3;
            }
        }
        else if (isModule && rootFunc.IsNamed("listOutputsWithSecureValues"))
        {
            var moduleRef = CreateResourceReferenceSyntax(symbolicRef.bicepName, symbolicRef.indexExpression);
            syntax = new PropertyAccessSyntax(
                moduleRef,
                SyntaxFactory.DotToken,
                guardCondition is not null ? SyntaxFactory.QuestionToken : null,
                SyntaxFactory.CreateIdentifier("outputs"));
        }
        else if (!isModule && guardCondition is not null && rootFunc.IsNamed("reference"))
        {
            syntax = CreateSymbolicReferenceSyntax(rootFunc, symbolicRef, safePropertiesAccess: true);
        }

        if (syntax is null)
        {
            return null;
        }

        for (var i = nextSegment; i < segments.Count; i++)
        {
            syntax = ParsePropertyAccess(syntax, segments[i].Key, safeNavigation: segments[i].IsSafe, allowWrappedProperties: segments[i].AllowWrapped);
        }

        return syntax;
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

        // ARM erases any() on both the receiver and the index.
        if (baseExpression is Token { Type: TokenType.TrueKeyword or TokenType.FalseKeyword or TokenType.NullKeyword } ||
            baseExpression is ObjectSyntax obj && !obj.Properties.Any())
        {
            baseExpression = CreateSysFunctionCall("any", baseExpression);
        }
        if (property is Token { Type: TokenType.TrueKeyword or TokenType.FalseKeyword or TokenType.NullKeyword })
        {
            property = CreateSysFunctionCall("any", property);
        }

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

        if (expression.Parameters.Length != 1 || expression.Parameters[0] is not JTokenExpression { Value: JValue { Value: string stringVal } })
        {
            throw new NotImplementedException($"Unable to process parameter or variable with non-constant name {ExpressionsEngine.SerializeExpression(expression)}");
        }

        var resolved = context.TryLookupSymbol(nameType, stringVal);
        if (resolved is null)
        {
            if (context.Options.AllowMissingParamsAndVars)
            {
                var requested = context.NameResolver.TryRequestName(nameType, stringVal)
                    ?? throw new ArgumentException($"Unable to pick unique name for missing parameter or variable {stringVal}");
                resolved = (null, requested);
            }
            else
            {
                throw new ArgumentException(
                    nameType == NameType.Parameter ?
                        $"Unable to find parameter {stringVal}" :
                        $"Unable to find variable {stringVal}");
            }
        }

        return resolved.Value.WildcardAlias is { } wildcardAlias
            ? new PropertyAccessSyntax(
                SyntaxFactory.CreateVariableAccess(wildcardAlias),
                SyntaxFactory.DotToken,
                null,
                SyntaxFactory.CreateIdentifier(resolved.Value.SymbolName))
            : new VariableAccessSyntax(SyntaxFactory.CreateIdentifier(resolved.Value.SymbolName));
    }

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

    private SyntaxBase ParseJValue(JValue value, bool permitExpressions)
        => value.Type switch
        {
            JTokenType.String or
            JTokenType.Uri or
            JTokenType.Date => permitExpressions ?
                ParseString(value.ToString(CultureInfo.InvariantCulture), value) :
                SyntaxFactory.CreateStringLiteral(value.ToString(CultureInfo.InvariantCulture)),
            JTokenType.Float => CreateSysFunctionCall("json",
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
}
