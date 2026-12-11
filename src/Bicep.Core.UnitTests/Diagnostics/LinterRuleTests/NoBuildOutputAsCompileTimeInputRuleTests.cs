// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Analyzers.Linter.Rules;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Diagnostics.LinterRuleTests;

[TestClass]
public class NoBuildOutputAsCompileTimeInputRuleTests : LinterRuleTestsBase
{
    private const string Json = """{ "billingDept": "1234" }""";

    [DataRow("var consts = loadJsonContent('main.json')")]
    [DataRow("var consts = loadJsonContent('./main.json')")]
    [DataRow("var consts = loadJsonContent('main.json', '$.billingDept')")]
    [DataRow("var consts = loadTextContent('main.json')")]
    [DataRow("var consts = loadFileAsBase64('main.json')")]
    [DataRow("var consts = loadYamlContent('main.json')")]
    [DataRow("var consts = loadJsonContent('sub/../main.json')")]
    [DataRow("var consts = sys.loadJsonContent('main.json')")]
    [DataRow("var path = 'main.json'\nvar consts = loadJsonContent(path)")]
    [TestMethod]
    public void AnalyzeInternal_LoadsOwnBuildOutput_ReportsDiagnostic(string text)
        => CompileAndTest(text, 1);

    [DataRow("var consts = loadJsonContent('other.json')")]
    [DataRow("var consts = loadJsonContent('sub/main.json')")]
    [DataRow("var consts = loadYamlContent('main.yaml')")]
    [DataRow("var consts = loadTextContent('main.bicep')")]
    [DataRow("var name = 'other'\nvar consts = loadJsonContent('${name}.json')")]
    [TestMethod]
    public void AnalyzeInternal_LoadsOtherFile_ReportsNoDiagnostic(string text)
        => CompileAndTest(text, 0);

    [TestMethod]
    public void AnalyzeInternal_LoadsMissingDefaultOutput_ReportsNoDiagnostic()
    {
        // The compiler reports the missing file; this rule should stay quiet about it.
        var options = new Options(OnCompileErrors: OnCompileErrors.Ignore, AdditionalFiles: [("other.json", Json)]);
        AssertLinterRuleDiagnostics(NoBuildOutputAsCompileTimeInputRule.Code, "var consts = loadJsonContent('main.json')", 0, options);
    }

    private static void CompileAndTest(string text, int expectedCount)
    {
        var options = new Options(AdditionalFiles:
        [
            ("main.json", Json),
            ("other.json", Json),
            ("main.yaml", "billingDept: '1234'"),
            ("sub/main.json", Json),
        ]);
        AssertLinterRuleDiagnostics(NoBuildOutputAsCompileTimeInputRule.Code, text, expectedCount, options);
    }
}
