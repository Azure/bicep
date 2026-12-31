// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bicep.Core.UnitTests.Utils;
using Bicep.McpServer.Core;
using Bicep.McpServer.UnitTests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace Bicep.McpServer.UnitTests;

[TestClass]
public class BicepConsoleToolsTests
{
    [NotNull]
    public TestContext? TestContext { get; set; }

    private static readonly BicepConsoleTools tools = new ServiceCollection()
        .AddBicepMcpServer().Services
        .BuildServiceProvider()
        .GetRequiredService<BicepConsoleTools>();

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
    public void EvaluateBicepConsole_returns_json_value(string expression, string expected)
    {
        var result = tools.EvaluateBicepConsole(expression);

        result.Diagnostics.Should().BeEmpty();
        result.Success.Should().BeTrue();
        JsonSerializer.Serialize(result.Value, JsonSerializerOptions.Web).Should().Be(expected);
    }

    [TestMethod]
    public void EvaluateBicepConsole_uses_declarations_without_retaining_them()
    {
        var result = tools.EvaluateBicepConsole("""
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

        var secondResult = tools.EvaluateBicepConsole("environments");
        secondResult.Success.Should().BeFalse();
        secondResult.Diagnostics.Should().ContainSingle().Which.Code.Should().Be("BCP057");
    }

    [TestMethod]
    [DataRow("toUpper(123)", "BCP070", "123")]
    [DataRow("resourceGroup().location", "BCP057", "resourceGroup")]
    [DataRow("1 +", "BCP009", "")]
    [DataRow("int('abc')", "BCP338", "int('abc')")]
    [DataRow("{\n  a: 1\n  b: missing\n}", "BCP057", "missing")]
    public void EvaluateBicepConsole_returns_expression_errors(string expression, string expectedCode, string expectedText)
    {
        var code = $"var unrelated = 1\n\n/* comment */ {expression}";

        var result = tools.EvaluateBicepConsole(code);

        result.Success.Should().BeFalse();
        result.Value.Should().BeNull();
        result.Diagnostics.Select(x => (x.Code, x.Level, code.Substring(x.Position, x.Length))).Should().Equal((expectedCode, "Error", expectedText));
        result.Diagnostics.Single().FileUri.AbsolutePath.Should().EndWith("/session.biceprepl");
    }

    [TestMethod]
    public void EvaluateBicepConsole_stops_at_first_declaration_with_errors()
    {
        var code = "var a = 1\nvar b = missing\nvar c = alsoMissing\nc";

        var result = tools.EvaluateBicepConsole(code);

        result.Success.Should().BeFalse();
        result.Diagnostics.Select(x => (x.Code, x.Position, x.Length)).Should().Equal(("BCP057", code.IndexOf("missing"), "missing".Length));
    }

    [TestMethod]
    public void EvaluateBicepConsole_loads_files_relative_to_the_current_directory()
    {
        var filePath = FileHelper.SaveResultFile(TestContext, "data.json", """{ "name": "contoso" }""");
        var relativePath = Path.GetRelativePath(Environment.CurrentDirectory, filePath).Replace('\\', '/');

        var result = tools.EvaluateBicepConsole($"loadJsonContent('{relativePath}').name");

        result.Diagnostics.Should().BeEmpty();
        result.Value?.GetString().Should().Be("contoso");
    }

    [TestMethod]
    public void EvaluateBicepConsole_returns_declaration_warnings_once_with_the_value()
    {
        var code = """
            func getObject(exists bool) { a: string }? => exists ? { a: 'x' } : null
            var a = getObject(true).a
            var unrelated = 1
            getObject(true).a
            """;

        var result = tools.EvaluateBicepConsole(code);

        result.Success.Should().BeTrue();
        result.Value?.GetRawText().Should().Be("\"x\"");
        result.Diagnostics.Select(x => (x.Code, x.Level, x.Position)).Should().Equal(
            ("BCP318", "Warning", code.IndexOf("getObject(true).a") + "getObject(true)".Length));
    }

    [TestMethod]
    [DataRow("", "The code must contain at least one *")]
    [DataRow("// comment\n", "The code must contain at least one *")]
    [DataRow("1\nvar foo = 1", "Unexpected expression on line 1.*")]
    [DataRow("var foo = 1\n1\n2", "Unexpected expression on line 2.*")]
    [DataRow("param foo string\nfoo", "Unexpected expression on line 1.*")]
    public void EvaluateBicepConsole_rejects_empty_code_and_expressions_before_the_end(string code, string expectedMessage)
    {
        FluentActions.Invoking(() => tools.EvaluateBicepConsole(code))
            .Should().Throw<ArgumentException>().WithMessage(expectedMessage);
    }

    [TestMethod]
    [DataRow("var name = 'contoso'\n{ name: name, length: length(name) }", """{"success":true,"diagnostics":[],"value":{"name":"contoso","length":7}}""")]
    [DataRow("null", """{"success":true,"diagnostics":[],"value":null}""")]
    [DataRow("var name = 'contoso'", """{"success":true,"diagnostics":[]}""")]
    public async Task Evaluate_bicep_console_only_includes_value_when_an_expression_was_evaluated(string code, string expected)
    {
        await using var helper = await McpServerHelper.StartServer(TestContext);

        var result = await helper.Client.CallToolAsync("evaluate_bicep_console", new Dictionary<string, object?> { ["code"] = code });

        result.IsError.Should().NotBe(true);
        JsonSerializer.Serialize(result.StructuredContent, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).Should().Be(expected);
    }

    [TestMethod]
    public async Task Evaluate_bicep_console_omits_value_when_evaluation_fails()
    {
        await using var helper = await McpServerHelper.StartServer(TestContext);

        var result = await helper.Client.CallToolAsync("evaluate_bicep_console", new Dictionary<string, object?> { ["code"] = "missing" });

        result.IsError.Should().NotBe(true);
        var content = JsonSerializer.SerializeToElement(result.StructuredContent);
        content.GetProperty("success").GetBoolean().Should().BeFalse();
        content.TryGetProperty("value", out _).Should().BeFalse();
        content.GetProperty("diagnostics")[0].GetProperty("code").GetString().Should().Be("BCP057");
    }
}
