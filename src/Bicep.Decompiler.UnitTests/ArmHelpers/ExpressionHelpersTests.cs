// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Expression.Configuration;
using Azure.Deployments.Expression.Expressions;
using Azure.Deployments.Expression.Serializers;
using Bicep.Decompiler.ArmHelpers;
using Bicep.Testing.Assertions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests.ArmHelpers
{
    [TestClass]
    public class ExpressionHelpersTests
    {
        private static readonly ExpressionSerializer ExpressionSerializer = new(new ExpressionSerializerSettings
        {
            IncludeOuterSquareBrackets = true,

            // this setting will ensure that we emit strings instead of a string literal expressions
            SingleStringHandling = ExpressionSerializerSingleStringHandling.SerializeAsString
        });

        [TestMethod]
        [DataRow("[concat('abc', concat('def'), 'ghi')]", "abcdefghi")]
        [DataRow("[format('{0}/{1}/{2}', 'abc', concat('def'), 'ghi')]", "abc/def/ghi")]
        [DataRow("[format('{2}/{0}/{1}', 'abc', concat('def'), 'ghi')]", "ghi/abc/def")]
        [DataRow("[concat('abc', parameters('def'), 'ghi')]", "[concat('abc', parameters('def'), 'ghi')]")]
        [DataRow("[format('{0}/{1}/{2}', 'abc', concat('def', 'ghi'), parameters('jkl'))]", "[concat('abc/defghi/', parameters('jkl'))]")]
        [DataRow("[format('{0 }-{0}', parameters('abc'))]", "[concat(parameters('abc'), '-', parameters('abc'))]")]
        [DataRow("[format('{0:}-{0,0}', parameters('abc'))]", "[concat(parameters('abc'), '-', parameters('abc'))]")]
        [DataRow("[format('{{{0}}} {{1}}', parameters('abc'))]", "[concat('{', parameters('abc'), '} {1}')]")]
        [DataRow("[format('a {{b}}')]", "a {b}")]
        [DataRow("[format('{0}', concat('', ''))]", "")]
        [DataRow("[concat('abc', format('{0:D3}', parameters('def')), 'ghi')]", "[concat('abc', format('{0:D3}', parameters('def')), 'ghi')]")]
        [DataRow("[format('{0}-{1}', 'abc', format('{0:D3}', parameters('def')))]", "[concat('abc-', format('{0:D3}', parameters('def')))]")]
        public void FlattenStringOperations_flattens_expressions_correctly(string input, string expectedOutput)
        {
            var inputExpression = ExpressionHelpers.ParseExpression(input);
            var outputExpression = ExpressionHelpers.FlattenStringOperations(inputExpression);
            var output = ExpressionSerializer.SerializeExpression(outputExpression);

            output.Should().Be(expectedOutput);
        }

        [TestMethod]
        [DataRow("[format('{0:N0}', parameters('abc'))]")]
        [DataRow("[format('{0,5}', parameters('abc'))]")]
        [DataRow("[format('{0,-5:D3}|', parameters('abc'))]")]
        [DataRow("[format('{0}, {1}. Formatted number: {2:N0}', 'abc', 'def', parameters('ghi'))]")]
        [DataRow("[format('{0:N2} {{x}} {1}', 1, parameters('abc'))]")]
        [DataRow("[format('{0} {1}', parameters('abc'))]")]
        [DataRow("[format('{0', parameters('abc'))]")]
        [DataRow("[format('', parameters('abc'))]")]
        [DataRow("[format('abc', parameters('def'))]")]
        [DataRow("[format('{0:}', 'abc', div(1, 0))]")]
        [DataRow("[format('{1} {0}', 'abc', 'def', parameters('ghi'))]")]
        [DataRow("[format(parameters('abc'), parameters('def'))]")]
        public void FlattenStringOperations_keeps_format_strings_which_cannot_be_interpolated(string input)
        {
            var inputExpression = ExpressionHelpers.ParseExpression(input);
            var outputExpression = ExpressionHelpers.FlattenStringOperations(inputExpression);
            var output = ExpressionSerializer.SerializeExpression(outputExpression);

            output.Should().Be(input);
        }

        [TestMethod]
        public void NormalizeNameExpression_visits_nested_expressions_once()
        {
            // visiting the arguments twice on every level would take 2^50 visits
            var nested = "parameters('abc')";
            for (var i = 0; i < 50; i++)
            {
                nested = $"length(format('{{0}}', {nested}))";
            }

            var inputExpression = ExpressionHelpers.ParseExpression($"[format('id{{0}}', {nested})]");
            var outputExpression = ExpressionHelpers.NormalizeNameExpression(inputExpression);
            var output = ExpressionSerializer.SerializeExpression(outputExpression);

            output.Should().Be($"[concat('id', {nested})]");
        }

        [TestMethod]
        [DataRow("[resourceId('Microsoft.Sql/servers', variables('dbServerName'))]", "Microsoft.Sql/servers", "[variables('dbServerName')]")]
        [DataRow("[resourceId('Microsoft.Sql/servers/databases', variables('dbServerName'), variables('dbName'))]", "Microsoft.Sql/servers/databases", "[concat(variables('dbServerName'), '/', variables('dbName'))]")]
        [DataRow("[concat('Microsoft.Sql/servers/', variables('dbServerName'), '/databases/', variables('dbName'))]", "Microsoft.Sql/servers/databases", "[concat(variables('dbServerName'), '/', variables('dbName'))]")]
        [DataRow("[concat('Microsoft.Sql/servers', '/', variables('dbServerName'), '/', 'databases', '/', variables('dbName'))]", "Microsoft.Sql/servers/databases", "[concat(variables('dbServerName'), '/', variables('dbName'))]")]
        [DataRow("[concat('Microsoft.Sql/servers/', variables('dbServerName'))]", "Microsoft.Sql/servers", "[variables('dbServerName')]")]
        [DataRow("[concat('Microsoft.Sql/servers/', variables('dbServerName'), '-', variables('suffix'))]", "Microsoft.Sql/servers", "[concat(variables('dbServerName'), '-', variables('suffix'))]")]
        [DataRow("[concat('Microsoft.Sql/servers/', variables('dbServerName'), '/databases/', variables('dbName'), '-', variables('suffix'))]", "Microsoft.Sql/servers/databases", "[concat(variables('dbServerName'), '/', concat(variables('dbName'), '-', variables('suffix')))]")]
        [DataRow("[resourceId('Microsoft.Compute/virtualMachines/extensions', 'BE0', 'BE0Setup')]", "Microsoft.Compute/virtualMachines/extensions", "[concat('BE0', '/', 'BE0Setup')]")]
        [DataRow("[format('{1}/{0 }', variables('dbServerName'), 'Microsoft.Sql/servers')]", "Microsoft.Sql/servers", "[variables('dbServerName')]")]
        public void TryGetResourceNormalizedForm_returns_normalized_resource_expression(string input, string expectedTypeString, string expectedNameExpression)
        {
            var inputExpression = ExpressionHelpers.ParseExpression(input);
            var normalizedForm = ExpressionHelpers.TryGetResourceNormalizedForm(inputExpression);

            normalizedForm.Should().NotBeNull();
            var (typeString, nameExpression) = (normalizedForm!.Value);
            var nameExpressionString = ExpressionSerializer.SerializeExpression(nameExpression);

            typeString.Should().Be(expectedTypeString);
            nameExpressionString.Should().Be(expectedNameExpression);
        }

        [TestMethod]
        [DataRow("[concat('Microsoft.Network/networkSecurityGroups/', concat('nsg', variables('subnet0Name')))]")]
        [DataRow("[resourceId(parameters('vnetResourceGroupName'), 'Microsoft.Network/virtualNetworks', parameters('vnetResourceName'))]")]
        [DataRow("[variables('hostingPlanName')]")]
        public void TryGetResourceNormalizedForm_fails_to_normalize_more_unusual_expressions(string input)
        {
            var inputExpression = ExpressionHelpers.ParseExpression(input);
            var normalizedForm = ExpressionHelpers.TryGetResourceNormalizedForm(inputExpression);

            normalizedForm.Should().BeNull();
        }

        [TestMethod]
        [DataRow("[uri('test.com', 'path/to/file.json')]", "path/to/file.json")]
        [DataRow("[uri('test.com', 'path/to/file.json', parameters('sasUri'))]", "path/to/file.json")]
        [DataRow("[concat(uri('test.com', 'path/to/file.json'), parameters('sasUri'))]", "path/to/file.json")]
        [DataRow("[concat(parameters('myUri'), '/path/to/file.json')]", "path/to/file.json")]
        [DataRow("./artifacts/linkedTemplate.json", "artifacts/linkedTemplate.json")]
        [DataRow("/artifacts/linkedTemplate.json", "artifacts/linkedTemplate.json")]
        [DataRow("artifacts/linkedTemplate.json", "artifacts/linkedTemplate.json")]
        public void TryGetLocalFilePathForTemplateLink_finds_path_for_specific_expression_formats(string input, string expectedOutput)
        {
            var inputExpression = ExpressionHelpers.ParseExpression(input);
            var output = ExpressionHelpers.TryGetLocalFilePathForTemplateLink(inputExpression);

            output.Should().Be(expectedOutput);
        }

        [TestMethod]
        [DataRow("[parameters('location')]")]
        [DataRow("[variables('networkSettings').subnet.dse]")]
        public void TryGetLocalFilePathForTemplateLink_fails_to_find_path_for_undecidable_expression(string input)
        {
            var inputExpression = ExpressionHelpers.ParseExpression(input);
            var output = ExpressionHelpers.TryGetLocalFilePathForTemplateLink(inputExpression);

            output.Should().BeNull();
        }

        [TestMethod]
        [DataRow("{\"val\": \"[replaceMe()]\"}", "{\"val\": \"[replaced()]\"}")]
        [DataRow("{\"val\": [\"[replaceMe()]\"]}", "{\"val\": [\"[replaced()]\"]}")]
        [DataRow("{\"val\": [\"[nested(replaceMe())]\"]}", "{\"val\": [\"[nested(replaced())]\"]}")]
        [DataRow("{\"[replaceMe()]\": \"val\"}", "{\"[replaced()]\": \"val\"}")]
        [DataRow("\"[replaceMe()]\"", "\"[replaced()]\"")]
        public void RewriteExpressions_replaces_expressions(string jsonInput, string expectedJsonOutput)
        {
            var input = JToken.Parse(jsonInput);
            var output = JTokenHelpers.RewriteExpressions(input, expression =>
            {
                if (expression is FunctionExpression function && function.Function == "replaceMe")
                {
                    return new FunctionExpression("replaced", [], []);
                }

                return expression;
            });

            output.Should().DeepEqual(JToken.Parse(expectedJsonOutput));
        }

        [TestMethod]
        [DataRow("{\"val\": \"[visitMe()]\"}")]
        [DataRow("{\"val\": [\"[visitMe()]\"]}")]
        [DataRow("{\"val\": [\"[nested(visitMe())]\"]}")]
        [DataRow("{\"[visitMe()]\": \"val\"}")]
        [DataRow("\"[visitMe()]\"")]
        public void VisitExpressions_visits_expressions(string jsonInput)
        {
            var input = JToken.Parse(jsonInput);

            var visited = false;
            JTokenHelpers.VisitExpressions(input, expression =>
            {
                if (expression is FunctionExpression function && function.Function == "visitMe")
                {
                    visited = true;
                }
            });

            visited.Should().BeTrue();
        }
    }
}
