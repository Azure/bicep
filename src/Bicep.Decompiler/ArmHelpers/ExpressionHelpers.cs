// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using System.Text.RegularExpressions;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Bicep.Core.Extensions;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.ArmHelpers
{

    public static class ExpressionHelpers
    {
        // Matches the parts of a format string which string interpolation can represent: text, escaped braces, and holes which only insert an argument.
        // string.Format ignores spaces after the index, an alignment of 0 and an empty format specifier, so '{0 }', '{0,0}' and '{0:}' are the same as '{0}'.
        private static readonly Regex FormatStringSegmentRegex = new(@"\G(?:[^{}]+|{{|}}|{(?<index>[0-9]+) *(?:, *-?0+ *)?:?})", RegexOptions.Compiled);

        public static LanguageExpression ParseExpression(string value)
        {
            if (ExpressionsEngine.IsLanguageExpression(value))
            {
                return ExpressionsEngine.ParseLanguageExpression(value);
            }

            return new JTokenExpression(value);
        }

        public static FunctionExpression Concat(params LanguageExpression[] expressions)
            => new("concat", expressions, []);

        private static IEnumerable<LanguageExpression> CombineConcatArguments(IEnumerable<LanguageExpression> arguments)
        {
            var current = "";
            foreach (var argument in arguments)
            {
                var stringVal = (argument as JTokenExpression)?.Value.Value<string>();
                if (stringVal != null)
                {
                    current += stringVal;

                    // don't return the string yet - there may be another string to join
                    continue;
                }

                if (current.Length > 0)
                {
                    yield return new JTokenExpression(current);
                    current = "";
                }

                yield return argument;
            }

            if (current.Length > 0)
            {
                yield return new JTokenExpression(current);
            }
        }

        /// <summary>
        /// Converts a 'format' function call to a 'concat' function call, which the decompiler writes as string interpolation.
        /// Returns null if the 'format' function call must be kept: if a hole has a non-zero alignment, a format specifier or no matching argument,
        /// if the format string isn't a literal, is empty or isn't valid, or if there are no holes and the conversion would remove a function call from the arguments.
        /// </summary>
        public static FunctionExpression? TryConvertFormatToConcat(FunctionExpression expression)
        {
            if (!expression.NameEquals("format") ||
                expression.Parameters.FirstOrDefault() is not JTokenExpression { Value: var formatToken } ||
                formatToken.Value<string>() is not { Length: > 0 } formatString)
            {
                return null;
            }

            var concatExpressions = new List<LanguageExpression>();
            var hasHoles = false;
            var nextStart = 0;
            foreach (Match match in FormatStringSegmentRegex.Matches(formatString))
            {
                nextStart = match.Index + match.Length;

                if (!match.Groups["index"].Success)
                {
                    // the deployment engine uses string.Format, which replaces '{{' and '}}' with '{' and '}'
                    concatExpressions.Add(new JTokenExpression(match.Value is "{{" or "}}" ? match.Value[..1] : match.Value));
                }
                else if (int.TryParse(match.Groups["index"].Value, out var index) && index < expression.Parameters.Length - 1)
                {
                    // replace the hole with the appropriately-numbered expression
                    concatExpressions.Add(expression.Parameters[index + 1]);
                    hasHoles = true;
                }
                else
                {
                    return null;
                }
            }

            if (nextStart != formatString.Length ||
                (!hasHoles && expression.Parameters.Skip(1).Any(x => x is FunctionExpression)))
            {
                return null;
            }

            return Concat([.. concatExpressions]);
        }

        public static LanguageExpression FlattenStringOperations(LanguageExpression original)
        {
            if (original is not FunctionExpression functionExpression)
            {
                return original;
            }

            // convert a 'format' to a 'concat' function
            if (functionExpression.NameEquals("format"))
            {
                if (TryConvertFormatToConcat(functionExpression) is not { } concatExpression)
                {
                    // the 'format' function can't be converted, so keep it
                    return functionExpression;
                }

                // overwrite the original expression
                functionExpression = concatExpression;
            }

            // flatten nested 'concat' functions
            if (functionExpression.NameEquals("concat"))
            {
                var concatExpressions = new List<LanguageExpression>();
                foreach (var parameter in functionExpression.Parameters)
                {
                    // recurse
                    var flattenedParameter = FlattenStringOperations(parameter);

                    if (flattenedParameter is FunctionExpression childFunction && childFunction.NameEquals("concat"))
                    {
                        // concat directly inside a concat - break it out
                        concatExpressions.AddRange(childFunction.Parameters);
                        continue;
                    }

                    concatExpressions.Add(flattenedParameter);
                }

                // overwrite the original expression
                functionExpression = Concat(CombineConcatArguments(concatExpressions).ToArray());
            }

            // CombineConcatArguments removes empty strings, so a concat without entries is an empty string
            if (functionExpression.NameEquals("concat") && functionExpression.Parameters.Length == 0)
            {
                return new JTokenExpression("");
            }

            // just return the inner portion if there's only one concat entry
            if (functionExpression.NameEquals("concat") && functionExpression.Parameters.Length == 1)
            {
                return functionExpression.Parameters[0];
            }

            return functionExpression;
        }

        /// <summary>
        /// Flattens the string operations in a resource name, including nested ones, so that different ways to write the same name can be compared.
        /// </summary>
        public static LanguageExpression NormalizeNameExpression(LanguageExpression nameExpression)
            => NormalizeNameExpression(nameExpression, keepStringConversion: false);

        private static LanguageExpression NormalizeNameExpression(LanguageExpression expression, bool keepStringConversion)
        {
            if (expression is not FunctionExpression function)
            {
                return expression;
            }

            var returnsString = function.IsNamed("format") || function.IsNamed("concat");

            var flattened = FlattenStringOperations(new FunctionExpression(
                function.Function,
                [.. function.Parameters.Select((x, i) => NormalizeNameExpression(x, returnsString ? HasFormatSpecifier(function, i - 1) : keepStringConversion))],
                [.. function.Properties.Select(x => NormalizeNameExpression(x, keepStringConversion: false))]));

            // Flattening simplifies format('{0}', x) to x, which isn't always a string.
            // Keep the conversion if a format specifier uses the result: '{0:D3}' changes an integer, but not a string, so the names are different.
            return keepStringConversion && returnsString && flattened is FunctionExpression result && !result.IsNamed("format") && !result.IsNamed("concat")
                ? new FunctionExpression("format", [new JTokenExpression("{0}"), result], [])
                : flattened;
        }

        private static bool HasFormatSpecifier(FunctionExpression expression, int argumentIndex)
            => argumentIndex >= 0 &&
                expression.IsNamed("format") &&
                (expression.Parameters[0] is not JTokenExpression { Value: var formatString } ||
                    Regex.IsMatch(formatString.ToString(), $"(?<!{{)(?:{{{{)*{{0*{argumentIndex} *(?:,[^:}}]*)?:[^}}]"));

        private static LanguageExpression FormatNameExpression(IEnumerable<LanguageExpression> nameSegments)
        {
            var pathSegments = nameSegments
                .Select(FlattenStringOperations)
                .SelectMany((expression, i) => i == 0 ? new[] { expression } : [new JTokenExpression("/"), expression])
                .ToArray();

            return pathSegments.Length > 1 ? Concat(pathSegments) : pathSegments.First();
        }

        public static (string typeString, LanguageExpression nameExpression)? TryGetResourceNormalizedForm(LanguageExpression expression)
        {
            expression = FlattenStringOperations(expression);

            if (expression is not FunctionExpression functionExpression)
            {
                // could be a string literal (e.g. "My.RP/typeA/nameA"). May as well try and parse it with the below logic.
                functionExpression = Concat(expression);
            }

            if (functionExpression.NameEquals("concat"))
            {
                // this is a heuristic but appears to be quite common - e.g. to format a resourceId using concat('My.Rp/type', parameters(name)) rather than resourceId().
                // It doesn't really hurt to see if we can find a match for it.

                var segments = functionExpression.Parameters
                    .SelectMany(x => x is JTokenExpression jTokenExpression ? jTokenExpression.Value.ToString().Split('/').Where(y => y != "").Select(y => new JTokenExpression(y)) : x.AsEnumerable())
                    .ToArray();

                if (segments.Length < 3 || segments.Length % 2 != 1)
                {
                    return null;
                }

                var types = segments.Take(1).Concat(segments.Skip(1).Where((x, i) => i % 2 == 0));
                var names = segments.Skip(1).Where((x, i) => i % 2 == 1);

                var typeBuilder = new StringBuilder();
                foreach (var type in types)
                {
                    if (typeBuilder.Length > 0)
                    {
                        typeBuilder.Append("/");
                    }

                    if (type is not JTokenExpression jTokenType)
                    {
                        return null;
                    }

                    typeBuilder.Append(jTokenType.Value.Value<string>());
                }

                var typeParam = new JTokenExpression(typeBuilder.ToString());

                functionExpression = new FunctionExpression(
                    "resourceId",
                    typeParam.AsEnumerable().Concat(names).ToArray(),
                    []);
            }

            if (!functionExpression.NameEquals("resourceId") ||
                functionExpression.Parameters.Length < 2)
            {
                return null;
            }

            var typeString = (functionExpression.Parameters[0] as JTokenExpression)?.Value.Value<string>();
            if (typeString == null)
            {
                return null;
            }

            var nameExpression = FormatNameExpression(functionExpression.Parameters.Skip(1));

            return (typeString, nameExpression);
        }

        public static string? TryGetLocalFilePathForTemplateLink(LanguageExpression templateLinkExpression)
        {
            LanguageExpression? relativePath = null;
            if (templateLinkExpression is FunctionExpression uriExpression && uriExpression.Function == "uri")
            {
                // it's common to format references to files using the uri function. the second param is the relative path (which should match the file system path)
                relativePath = uriExpression.Parameters[1];
            }
            else if (templateLinkExpression is FunctionExpression concatExpression && concatExpression.Function == "concat")
            {
                if (concatExpression.Parameters[0] is FunctionExpression concatUriExpression && concatUriExpression.Function == "uri")
                {
                    // or sometimes the other way around - uri expression inside a concat
                    relativePath = concatUriExpression.Parameters[1];
                }
                else if (concatExpression.Parameters[0] is FunctionExpression concatParametersExpression && concatParametersExpression.Function == "parameters" && concatExpression.Parameters.Length == 2)
                {
                    // URI prefix in a parameter
                    relativePath = concatExpression.Parameters[1];
                }
            }
            else if (templateLinkExpression is JTokenExpression templateLinkJtoken)
            {
                relativePath = templateLinkJtoken;
            }

            if (relativePath is not JTokenExpression jTokenExpression)
            {
                // return the original expression so that the author can fix it up rather than failing
                return null;
            }

            var output = jTokenExpression.Value.ToString();
            if (output.IndexOf("./") == 0)
            {
                output = output.Substring(2);
            }

            return output.Trim('/');
        }

        public static string? TryGetStringValue(LanguageExpression expression)
        {
            if (expression is not JTokenExpression jTokenExpression)
            {
                return null;
            }

            if (jTokenExpression.Value.Type != JTokenType.String)
            {
                return null;
            }

            return jTokenExpression.Value.ToString();
        }

        public static FunctionExpression? TryGetNamedFunction(LanguageExpression expression, string name)
        {
            if (expression is not FunctionExpression function)
            {
                return null;
            }

            if (!StringComparer.OrdinalIgnoreCase.Equals(function.Function, name))
            {
                return null;
            }

            return function;
        }

        public static bool IsNamed(this FunctionExpression expression, string functionName)
            => StringComparer.OrdinalIgnoreCase.Equals(expression.Function, functionName);
    }
}
