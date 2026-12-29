// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bicep.Core.UnitTests.Utils;
using Bicep.McpServer.Core;
using Bicep.McpServer.UnitTests.Helpers;
using FluentAssertions;

namespace Bicep.McpServer.UnitTests;

[TestClass]
public class BicepReplToolsTests
{
    [NotNull]
    public TestContext? TestContext { get; set; }

    private static readonly BicepReplTools tools = new();

    [TestMethod]
    [DataRow("'st${toUpper('abc')}'", "\"stABC\"")]
    [DataRow("1 + 2", "3")]
    [DataRow("null", "null")]
    [DataRow("{ a: [true, null], b: 'x' }", """{"a":[true,null],"b":"x"}""")]
    [DataRow("cidrSubnet('10.0.0.0/16', 24, 1)", "\"10.0.1.0/24\"")]
    [DataRow("""
        map([1, 2], i => {
          value: i // comment
        })
        """, """[{"value":1},{"value":2}]""")]
    public void EvaluateBicep_returns_json_value(string expression, string expected)
    {
        var result = tools.EvaluateBicep(expression);

        result.Diagnostics.Should().BeEmpty();
        result.Success.Should().BeTrue();
        JsonSerializer.Serialize(result.Value, JsonSerializerOptions.Web).Should().Be(expected);
    }

    [TestMethod]
    public void EvaluateBicep_uses_declarations_without_retaining_them()
    {
        var result = tools.EvaluateBicep("""
            // The environments to deploy
            type env = 'dev' | 'prod'
            /* leading */ var environments = [
              'dev'
              'prod'
            ] // trailing

            @description('Builds a name')
            func getName(env env) string => 'storage${env}'

            [for env in environments: getName(env)]
            """);

        result.Diagnostics.Should().BeEmpty();
        result.Value?.GetRawText().Should().Be("""["storagedev","storageprod"]""");

        var secondResult = tools.EvaluateBicep("environments");
        secondResult.Success.Should().BeFalse();
        secondResult.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("BCP057");
    }

    [TestMethod]
    [DataRow("toUpper(123)", "BCP070", 3)]
    [DataRow("resourceGroup().location", "BCP057", 3)]
    [DataRow("1 +", "BCP009", 3)]
    [DataRow("int('abc')", "BCP338", 3)]
    [DataRow("{\n  a: 1\n  b: missing\n}", "BCP057", 5)]
    public void EvaluateBicep_returns_expression_errors(string expression, string expectedCode, int expectedLine)
    {
        var result = tools.EvaluateBicep($"var unrelated = 1\n\n/* comment */ {expression}");

        result.Success.Should().BeFalse();
        result.Value.Should().BeNull();
        result.Diagnostics.Select(x => (x.Code, x.Level, x.Line)).Should().Equal((expectedCode, "Error", expectedLine));
    }

    [TestMethod]
    public void EvaluateBicep_stops_at_first_declaration_with_errors()
    {
        var result = tools.EvaluateBicep("var a = 1\nvar b = missing\nvar c = alsoMissing\nc");

        result.Success.Should().BeFalse();
        result.Diagnostics.Select(x => (x.Code, x.Line)).Should().Equal(("BCP057", 2));
    }

    [TestMethod]
    public void EvaluateBicep_cannot_read_files()
    {
        var filePath = FileHelper.SaveResultFile(TestContext, "secret.txt", "secret content");

        var relativePath = Path.GetRelativePath("/console", filePath).Replace('\\', '/');

        var result = tools.EvaluateBicep($"loadTextContent('{relativePath}')");

        result.Success.Should().BeFalse();
        result.Value.Should().BeNull();
        result.Diagnostics.Should().ContainSingle().Which.Message.Should().EndWith("does not exist.");
    }

    [TestMethod]
    public void EvaluateBicep_returns_each_warning_once_with_the_value()
    {
        var result = tools.EvaluateBicep("""
            func getObject(exists bool) { a: string }? => exists ? { a: 'x' } : null
            var a = getObject(true).a
            var unrelated = 1
            getObject(true).a
            """);

        result.Success.Should().BeTrue();
        result.Value?.GetRawText().Should().Be("\"x\"");
        result.Diagnostics.Select(x => (x.Code, x.Level, x.Line)).Should().Equal(
            ("BCP318", "Warning", 2),
            ("BCP318", "Warning", 4));
    }

    [TestMethod]
    [DataRow("", "The code must contain at least one *")]
    [DataRow("// comment\n", "The code must contain at least one *")]
    [DataRow("1\nvar foo = 1", "Unexpected expression on line 1.*")]
    [DataRow("var foo = 1\n1\n2", "Unexpected expression on line 2.*")]
    [DataRow("param foo string\nfoo", "Unexpected expression on line 1.*")]
    public void EvaluateBicep_rejects_empty_code_and_expressions_before_the_end(string code, string expectedMessage)
    {
        FluentActions.Invoking(() => tools.EvaluateBicep(code))
            .Should().Throw<ArgumentException>().WithMessage(expectedMessage);
    }

    [TestMethod]
    [DataRow("var name = 'contoso'\n{ name: name, length: length(name) }", """{"success":true,"diagnostics":[],"value":{"name":"contoso","length":7}}""")]
    [DataRow("null", """{"success":true,"diagnostics":[],"value":null}""")]
    [DataRow("var name = 'contoso'", """{"success":true,"diagnostics":[]}""")]
    [DataRow("var name = missing", """{"success":false,"diagnostics":[{"code":"BCP057","level":"Error","message":"The name \"missing\" does not exist in the current context.","line":1}]}""")]
    public async Task Evaluate_bicep_only_includes_value_when_an_expression_was_evaluated(string code, string expected)
    {
        await using var helper = await McpServerHelper.StartServer(TestContext);

        var result = await helper.Client.CallToolAsync("evaluate_bicep", new Dictionary<string, object?> { ["code"] = code });

        result.IsError.Should().NotBe(true);
        JsonSerializer.Serialize(result.StructuredContent, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Should().Be(expected);
    }
}
