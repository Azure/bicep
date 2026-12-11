// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.TypeSystem;

[TestClass]
public class FlowAnalyzerTests
{
    private static ServiceBuilder Services => new ServiceBuilder()
        .WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { ConditionalFlowAnalysisEnabled = true });

    [TestMethod]
    public void Disabled_feature_has_no_analyzer_and_does_not_narrow()
    {
        var compilation = new ServiceBuilder()
            .WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { ConditionalFlowAnalysisEnabled = false })
            .BuildCompilation("""
                param flag bool
                param input string?
                var result = flag && input != null ? input : ''
                """);
        var model = compilation.GetEntrypointSemanticModel();
        var ternary = SyntaxAggregator.AggregateByType<TernaryOperationSyntax>(model.SourceFile.ProgramSyntax).Single();

        model.FlowAnalyzer.Should().BeNull();
        model.GetTypeInfo(ternary.TrueExpression).Name.Should().Be("null | string");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Facts_are_location_based_and_do_not_leak_between_branches(bool reverse)
    {
        var uri = new Uri("file:///main.bicep");
        var compilation = Services.BuildCompilation(new Dictionary<Uri, string>
        {
            [uri] = """
                param flag bool
                param input string?
                var result = flag ? (input != null ? input : input) : input
                """,
        }, uri);
        var model = compilation.GetEntrypointSemanticModel();
        var analyzer = model.FlowAnalyzer!;
        var root = compilation.SourceFileGrouping.EntryPoint.ProgramSyntax;
        var references = SyntaxAggregator.AggregateByType<VariableAccessSyntax>(root)
            .Where(x => x.Name.IdentifierName == "input").ToArray();
        var condition = SyntaxAggregator.AggregateByType<TernaryOperationSyntax>(root).First().ConditionExpression;

        foreach (var reference in reverse ? references.Reverse() : references)
        {
            analyzer.GetFlowState(reference);
        }

        references.Select(x => IsNonNull(model, x)).Should().Equal(false, true, false, false);
        references.Select(x => analyzer.TryGetKnownValue(condition, x)).Should().Equal(true, true, true, false);
        analyzer.GetFlowState(root).Should().Be(FlowState.Empty);
    }

    [TestMethod]
    [DataRow("input != null")]
    [DataRow("!empty(input)")]
    public void Facts_use_bound_symbols_not_identifier_names_or_aliases(string guard)
    {
        var uri = new Uri("file:///main.bicep");
        var compilation = Services.BuildCompilation(new Dictionary<Uri, string>
        {
            [uri] = $$"""
                param input string?
                param others (string?)[]
                var alias = input
                var result = {{guard}} ? {
                  direct: input
                  alias: alias
                  shadowed: map(others, input => input)
                } : {}
                """,
        }, uri);
        var model = compilation.GetEntrypointSemanticModel();
        var analyzer = model.FlowAnalyzer!;
        var properties = SyntaxAggregator.AggregateByType<ObjectPropertySyntax>(
            compilation.SourceFileGrouping.EntryPoint.ProgramSyntax).ToArray();

        IsNonNull(model, (VariableAccessSyntax)properties[0].Value).Should().BeTrue();
        IsNonNull(model, (VariableAccessSyntax)properties[1].Value).Should().BeFalse();
        var lambda = SyntaxAggregator.AggregateByType<LambdaSyntax>(properties[2]).Single();
        IsNonNull(model, (VariableAccessSyntax)lambda.Body).Should().BeFalse();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Property_paths_match_bound_roots_and_exact_segments_without_leaking_facts(bool reverse)
    {
        var uri = new Uri("file:///main.bicep");
        var compilation = Services.BuildCompilation(new Dictionary<Uri, string>
        {
            [uri] = """
                param config { value: object?, Value: object?, nested: { value: object? }, 'nested.value': object? }
                var alias = config
                var result = config.value != null ? {
                  direct: config['value']
                  parenthesized: (config).value
                  alias: alias.value
                  differentCase: config.Value
                  nested: config.nested.value
                  shadowed: map([config], config => config.value)
                  contradictory: config.value == null ? config.value : config.value
                  dottedKey: config.nested.value != null ? config['nested.value'] : {}
                } : { otherBranch: config.value }
                """,
        }, uri);
        var model = compilation.GetEntrypointSemanticModel();
        var analyzer = model.FlowAnalyzer!;
        var properties = SyntaxAggregator.AggregateByType<ObjectPropertySyntax>(
            compilation.SourceFileGrouping.EntryPoint.ProgramSyntax).ToArray();

        foreach (var property in reverse ? properties.Reverse() : properties)
        {
            analyzer.GetFlowState(property.Value);
        }

        IsNonNull(model, properties[0].Value).Should().BeTrue();
        IsNonNull(model, properties[1].Value).Should().BeTrue();
        IsNonNull(model, properties[2].Value).Should().BeFalse();
        IsNonNull(model, properties[3].Value).Should().BeFalse();
        IsNonNull(model, properties[4].Value).Should().BeFalse();
        var lambda = SyntaxAggregator.AggregateByType<LambdaSyntax>(properties[5]).Single();
        IsNonNull(model, lambda.Body).Should().BeFalse();
        var ternary = (TernaryOperationSyntax)properties[6].Value;
        IsNonNull(model, ternary.TrueExpression).Should().BeFalse();
        IsNonNull(model, ternary.FalseExpression).Should().BeTrue();
        var dottedKey = (TernaryOperationSyntax)properties[7].Value;
        IsNonNull(model, dottedKey.TrueExpression).Should().BeFalse();
        IsNonNull(model, properties[8].Value).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("enabled == true", "enabled != false")]
    [DataRow("enabled == false", "enabled != true")]
    public void Nullable_boolean_comparisons_preserve_unknown_values(string condition, string guard)
    {
        var compilation = Services.BuildCompilation($$"""
            param enabled bool?
            var result = {{guard}} ? ({{condition}} ? 'yes' : 'no') : 'other'
            """);
        var model = compilation.GetEntrypointSemanticModel();
        var analyzer = model.FlowAnalyzer!;
        var ternaries = SyntaxAggregator.AggregateByType<TernaryOperationSyntax>(
            compilation.SourceFileGrouping.EntryPoint.ProgramSyntax).ToArray();

        analyzer.TryGetKnownValue(ternaries[1].ConditionExpression, ternaries[1]).Should().BeNull();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Empty_facts_match_bound_paths_without_leaking_or_assuming_the_converse(bool reverse)
    {
        var compilation = Services.BuildCompilation("""
            param config { value: object? }?
            var alias = config
            var result = !empty(config.?value) ? {
              parent: config
              direct: config['value']
              alias: alias
              stillNonNull: empty(config.value) ? config.value : config.value
              knownCheck: config.value != null
            } : config
            """);
        var model = compilation.GetEntrypointSemanticModel();
        var analyzer = model.FlowAnalyzer!;
        var ternaries = SyntaxAggregator.AggregateByType<TernaryOperationSyntax>(model.SourceFile.ProgramSyntax).ToArray();
        var properties = SyntaxAggregator.AggregateByType<ObjectPropertySyntax>(model.SourceFile.ProgramSyntax).ToArray();

        foreach (var property in reverse ? properties.Reverse() : properties)
        {
            analyzer.GetFlowState(property.Value);
        }

        IsNonNull(model, properties[0].Value).Should().BeTrue();
        IsNonNull(model, properties[1].Value).Should().BeTrue();
        IsNonNull(model, properties[2].Value).Should().BeFalse();
        IsNonNull(model, ternaries[1].TrueExpression).Should().BeTrue();
        IsNonNull(model, ternaries[1].FalseExpression).Should().BeTrue();
        analyzer.TryGetKnownValue(properties[4].Value, properties[4].Value).Should().BeTrue();
        analyzer.TryGetKnownValue(ternaries[1].ConditionExpression, ternaries[1]).Should().BeFalse();
        IsNonNull(model, ternaries[0].FalseExpression).Should().BeFalse();
    }

    private static bool IsNonNull(SemanticModel model, SyntaxBase syntax)
        => model.GetTypeInfo(syntax) is var type && type is not NullType && !TypeHelper.IsNullable(type);
}
