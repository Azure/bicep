// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Analyzers.Linter.Rules;
using Bicep.Core.UnitTests.Features;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Diagnostics.LinterRuleTests;

[TestClass]
public class NoRedundantNullChecksRuleTests : LinterRuleTestsBase
{
    private const string NonNullAssertion = "The non-null assertion operator (!) is redundant because the expression can never be null here.";
    private const string SafeAccess = "The safe access operator (.?) is redundant because the accessed value can never be null here.";
    private const string Coalesce = "The null-coalescing operator (??) is redundant because the left operand can never be null here.";

    private static string Comparison(bool result) => $"This null check is redundant because it always evaluates to '{(result ? "true" : "false")}' here.";

    private static readonly FeatureProviderOverrides FlowAnalysis = BicepTestConstants.FeatureOverrides with { ConditionalFlowAnalysisEnabled = true };

    private static void AssertDiagnostics(string bicepText, string[] expectedMessages, bool flowAnalysis = true)
        => AssertLinterRuleDiagnostics(
            NoRedundantNullChecksRule.Code,
            bicepText,
            expectedMessages,
            new(OnCompileErrors.Ignore, IncludePosition.LineNumber, FeatureOverrides: flowAnalysis ? FlowAnalysis : null));

    private static void AssertCodeFix(string fixTitle, string inputFile, string resultFile)
        => AssertCodeFix(NoRedundantNullChecksRule.Code, fixTitle, inputFile, resultFile, featureOverrides: FlowAnalysis);

    [TestMethod]
    public void Flags_redundant_null_handling_of_non_nullable_values()
    {
        AssertDiagnostics("""
            param value string
            param config { required: string, optional: string? }

            output assertion string = value!
            output coalesce string = value ?? 'default'
            output notEqualsNull string = value != null ? value : 'default'
            output equalsNull bool = null == value
            output safeAccess string = config.?required
            output safeIndex string = config[?'required']
            """,
            [
                $"[4] {NonNullAssertion}",
                $"[5] {Coalesce}",
                $"[6] {Comparison(true)}",
                $"[7] {Comparison(false)}",
                $"[8] {SafeAccess}",
                $"[9] {SafeAccess}",
            ]);
    }

    [TestMethod]
    public void Ignores_null_handling_of_values_that_may_be_null()
    {
        AssertDiagnostics("""
            param value string?
            param config { optional: string?, nested: { optional: string? } }
            param untyped object
            param items string[]

            output assertion string = value!
            output coalesce string = value ?? 'default'
            output notEqualsNull string = value != null ? value : 'default'
            output safeAccess string? = config.?optional
            output chained string? = config.?nested.optional
            output untypedCoalesce string = untyped.foo ?? 'default'
            output functionResult string = first(items) ?? 'default'
            output arrayIndex string? = items[?0]
            """,
            []);
    }

    [TestMethod]
    public void Ignores_values_whose_nullability_was_erased_after_a_possibly_null_dereference()
    {
        AssertDiagnostics("""
            param config { value: string }?

            output coalesce string = config.value ?? 'default'
            output comparison bool = config.value != null
            output assertion string = config.value!
            """,
            []);
    }

    [TestMethod]
    public void Ignores_operands_that_rely_on_safe_access_short_circuiting()
    {
        // `config.?nested.value` is emitted as `tryGet(config, 'nested', 'value')`, so it may be null at runtime even though
        // `value` is a required property.
        AssertDiagnostics("""
            param config { nested: { value: string }? }

            output coalesce string = config.?nested.value ?? 'default'
            output comparison bool = config.?nested.value != null
            """,
            []);
    }

    [TestMethod]
    public void Safe_access_is_only_redundant_if_the_rest_of_the_chain_is_non_null()
    {
        AssertDiagnostics("""
            param config { nested: { required: string, optional: string? } }

            output required string = config.?nested.required
            output optional string? = config.?nested.optional
            output safeAfterwards string? = config.?nested.?optional
            """,
            [
                $"[3] {SafeAccess}",
                $"[5] {SafeAccess}",
            ]);
    }

    [TestMethod]
    public void Safe_access_covers_the_same_chained_accesses_as_the_emitted_template()
    {
        // `any()` and `!` don't end an access chain, so `any(config.?nested).other` is emitted as
        // `tryGet(parameters('config'), 'nested', 'other')`. Parentheses do end the chain, so
        // `(config.?nested).other` is emitted as `tryGet(parameters('config'), 'nested').other`.
        AssertDiagnostics("""
            param config { nested: { value: string } }

            output viaAny string = any(config.?nested).other
            output viaParentheses string = (config.?nested).other
            output viaAssertion string = config.?nested!.other
            output viaAssertionToRequired string = config.?nested!.value
            """,
            [
                $"[4] {SafeAccess}",
                $"[6] {SafeAccess}",
            ]);
    }

    [TestMethod]
    public void Flags_parenthesized_null_comparisons()
    {
        AssertDiagnostics("""
            param value string

            output result bool = value != (null)
            """,
            [
                $"[3] {Comparison(true)}",
            ]);
    }

    [TestMethod]
    public void Only_runs_when_conditional_flow_analysis_is_enabled()
    {
        var bicepText = """
            param value string?
            param config { value: { name: string }? }

            output assertion string = value != null ? value! : ''
            output coalesce string = value != null ? value ?? 'default' : ''
            output nestedCheck string = value != null ? (value != null ? 'a' : 'b') : ''
            output nullCheck int = value == null ? (value == null ? 1 : 2) : 3
            output safeAccess string = config.?value != null ? config.value.?name : ''
            """;

        AssertDiagnostics(bicepText, [], flowAnalysis: false);
        AssertDiagnostics(bicepText,
            [
                $"[4] {NonNullAssertion}",
                $"[5] {Coalesce}",
                $"[6] {Comparison(true)}",
                $"[7] {Comparison(true)}",
                $"[8] {SafeAccess}",
            ]);
    }

    [TestMethod]
    public void Non_null_assertions_on_resources_are_only_redundant_if_the_resource_is_deployed()
    {
        var bicepText = """
            param deploy bool

            resource always 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
              name: 'always'
            }

            resource conditional 'Microsoft.Storage/storageAccounts@2023-05-01' existing = if (deploy) {
              name: 'conditional'
            }

            resource collection 'Microsoft.Storage/storageAccounts@2023-05-01' existing = [for i in range(0, 2): {
              name: 'collection${i}'
            }]

            @nullIfNotFound()
            resource maybe 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
              name: 'maybe'
            }

            output alwaysId string = always!.id
            output alwaysProperties object = always.?properties
            output conditionalId string = conditional!.id
            output guardedId string = deploy ? conditional!.id : ''
            output collectionId string = collection[0]!.id
            output maybeId string = maybe!.id
            """;

        AssertDiagnostics(bicepText,
            [
                $"[20] {NonNullAssertion}",
                $"[21] {SafeAccess}",
                $"[23] {NonNullAssertion}",
            ]);
    }

    [TestMethod]
    public void Codefix_removes_non_null_assertion() => AssertCodeFix(
        "Remove the non-null assertion operator (!)",
        """
        param config { value: string }
        output result string = con|fig!.value
        """,
        """
        param config { value: string }
        output result string = config.value
        """);

    [TestMethod]
    public void Codefix_removes_safe_access() => AssertCodeFix(
        "Remove the safe access operator (?)",
        """
        param config { value: string, 'other-value': string }
        output result string = '${con|fig.?value}${config[?'other-value']}'
        """,
        """
        param config { value: string, 'other-value': string }
        output result string = '${config.value}${config[?'other-value']}'
        """);

    [TestMethod]
    public void Codefix_removes_safe_index_access() => AssertCodeFix(
        "Remove the safe access operator (?)",
        """
        param config { 'other-value': string }
        output result string = con|fig[?'other-value']
        """,
        """
        param config { 'other-value': string }
        output result string = config['other-value']
        """);

    [TestMethod]
    public void Codefix_removes_null_coalescing_operator() => AssertCodeFix(
        "Remove the null-coalescing operator (??)",
        """
        param value string
        output result string = toUpper(val|ue ?? 'default')
        """,
        """
        param value string
        output result string = toUpper(value)
        """);

    [TestMethod]
    public void Codefix_replaces_ternary_with_the_branch_that_is_always_taken() => AssertCodeFix(
        "Simplify the conditional expression",
        """
        param value string
        output result string = (val|ue == null) ? 'default' : value
        """,
        """
        param value string
        output result string = value
        """);

    [TestMethod]
    public void Codefix_replaces_nested_ternary_with_the_branch_that_is_always_taken() => AssertCodeFix(
        "Simplify the conditional expression",
        """
        param value string?
        output result string = value != null ? (val|ue != null ? value : 'unreachable') : 'default'
        """,
        """
        param value string?
        output result string = value != null ? (value) : 'default'
        """);
}
