// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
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

        // These functions fail if an argument has the wrong type, so if both format('{0}', x) and x are valid below them, they are the same.
        private static readonly ImmutableHashSet<string> StringFunctions = ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "guid", "replace", "substring", "toLower", "toUpper", "uniqueString");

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
        /// if the format string isn't a literal, is empty or isn't valid, or if the conversion would remove a function call from the arguments.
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
            var usedArguments = new HashSet<int>();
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
                    usedArguments.Add(index);
                }
                else
                {
                    return null;
                }
            }

            if (nextStart != formatString.Length ||
                expression.Parameters.Skip(1).Where((x, i) => x is FunctionExpression && !usedArguments.Contains(i)).Any())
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
            => NormalizeNameExpressionCore(nameExpression).AsText;

        // AsText: the expression is only used as text, so format('{0}', x) and x are the same
        // AsValue: the expression is used by a function which can tell them apart
        // Both are returned together, so that every nested expression is only visited once.
        private static (LanguageExpression AsText, LanguageExpression AsValue) NormalizeNameExpressionCore(LanguageExpression expression)
        {
            if (expression is not FunctionExpression function)
            {
                return (expression, expression);
            }

            var parameters = function.Parameters.Select(NormalizeNameExpressionCore).ToArray();
            var properties = function.Properties.Select(x => NormalizeNameExpressionCore(x).AsValue).ToArray();
            var withTextParameters = new FunctionExpression(function.Function, [.. parameters.Select(x => x.AsText)], properties);
            var withValueParameters = new FunctionExpression(function.Function, [.. parameters.Select(x => x.AsValue)], properties);

            // A 'format' function which can't be converted can have a format specifier, which changes an integer, but not a string.
            if (function.Properties.Length > 0 ||
                !(function.NameEquals("concat") || TryConvertFormatToConcat(function) is not null))
            {
                if (StringFunctions.Contains(function.Function))
                {
                    return (withTextParameters, withTextParameters);
                }

                // an 'if' function returns one of its arguments as it is
                return (function.NameEquals("if") ? withTextParameters : withValueParameters, withValueParameters);
            }

            // Other functions can tell format('{0}', x) from x, and format('{0}{1}', x, y) from concat(x, y), because x and y can be integers or arrays.
            // Below them, only flatten an expression if the result is always a string.
            var flattened = FlattenStringOperations(withTextParameters);
            var isAlwaysString = flattened is not FunctionExpression result ||
                result.NameEquals("format") ||
                (result.NameEquals("concat") && result.Parameters.Any(x => x is JTokenExpression));

            return (flattened, isAlwaysString ? flattened : withValueParameters);
        }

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

                // text without a '/' between two expressions isn't a type, so concat(parameters('a'), '-', parameters('b')) is a single segment
                var parameters = functionExpression.Parameters.ToList();
                if (parameters.Count > 2 && TryGetStringValue(parameters[0]) is { } prefix &&
                    prefix.EndsWith('/') && prefix.Count(c => c == '/') == 2 &&
                    parameters.Skip(1).All(p => TryGetStringValue(p)?.Contains('/') != true))
                {
                    return (prefix.TrimEnd('/'), Concat([.. parameters.Skip(1)]));
                }
                for (var i = 2; i < parameters.Count - 1;)
                {
                    if (TryGetStringValue(parameters[i])?.Contains('/') == false)
                    {
                        parameters[i - 1] = Concat([.. parameters.GetRange(i - 1, 3)]);
                        parameters.RemoveRange(i, 2);
                    }
                    else
                    {
                        i++;
                    }
                }

                var segments = parameters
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

            var nameSegments = functionExpression.Parameters[1..];
            var nameExpression = nameSegments.Length == 1 ? nameSegments[0]
                : TryCollapseSplitNameSegments(typeString, nameSegments) ?? FormatNameExpression(nameSegments);

            return (typeString, nameExpression);
        }

        private static LanguageExpression? TryCollapseSplitNameSegments(string type, LanguageExpression[] segments)
        {
            // The compiler expands a full child name into split(name, '/')[0], ..., split(name, '/')[n].
            if (type.TrimEnd('/').Count(c => c == '/') != segments.Length ||
                segments[0] is not FunctionExpression { Parameters: [var fullName, _] })
            {
                return null;
            }

            var serialized = ExpressionsEngine.SerializeExpression(fullName);
            foreach (var (i, segment) in segments.Index())
            {
                if (segment is not FunctionExpression
                    { Parameters: [var name, var separator], Properties: [JTokenExpression { Value.Type: JTokenType.Integer } index] } split ||
                    !split.IsNamed("split") || TryGetStringValue(separator) != "/" || index.Value.Value<long>() != i ||
                    ExpressionsEngine.SerializeExpression(name) != serialized)
                {
                    return null;
                }
            }
            return fullName;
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
