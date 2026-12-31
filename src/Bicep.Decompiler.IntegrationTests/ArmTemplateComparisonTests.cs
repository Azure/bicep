// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using static Bicep.Decompiler.IntegrationTests.ArmTemplateComparison;

namespace Bicep.Decompiler.IntegrationTests;

[TestClass]
public class ArmTemplateComparisonTests
{
    [TestMethod]
    public void Classic_collection_dependencies_follow_the_declaration_not_the_spelling()
    {
        var original = JObject.Parse("""
            { "resources": [
              { "copy": { "name": "first", "count": 3 } },
              { "copy": { "name": "second", "count": 3 } },
              { "dependsOn": ["first"], "properties": { "label": "first" } }
            ] }
            """);
        var renamed = (JObject)original.DeepClone();
        renamed["resources"]![0]!["copy"]!["name"] = "renamed";
        renamed["resources"]![2]!["dependsOn"]![0] = "renamed";
        Differences(Lower(original), Lower(renamed)).Should().BeEmpty();
        renamed["resources"]![2]!["dependsOn"]![0] = "second";
        Differences(Lower(original), Lower(renamed)).Should().Equal("/resources/2/dependsOn/0");
        renamed["resources"]![2]!["dependsOn"]![0] = "[parameters('target')]";
        Assert.ThrowsExactly<InvalidOperationException>(() => Lower(renamed));
    }

    [TestMethod]
    public void Imported_names_preserve_schema_and_variable_bindings_without_rewriting_data()
    {
        var original = JObject.Parse("""
            {
              "definitions": { "_1.item": { "type": "string", "metadata": { "__bicep_imported_from!": { "sourceTemplate": "file" } } } },
              "parameters": { "p": { "$ref": "#/definitions/_1.item" } },
              "variables": { "_1.x": 3, "v": "[variables('_1.x')]", "data": { "$ref": "#/definitions/_1.item" } }
            }
            """);
        var renamed = (JObject)original.DeepClone();
        renamed["definitions"] = JObject.Parse(original["definitions"]!.ToString().Replace("_1.item", "_2.item"));
        renamed["parameters"]!["p"]!["$ref"] = "#/definitions/_2.item";
        renamed["variables"] = JObject.Parse(original["variables"]!.ToString().Replace("_1.x", "_1_x"));
        Differences(Lower(original), Lower(renamed)).Should().BeEmpty();
        renamed["parameters"]!["p"]!["$ref"] = "#/definitions/other";
        renamed["variables"]!["v"] = "[variables('other')]";
        Differences(Lower(original), Lower(renamed)).Should().BeEquivalentTo("/parameters/p/$ref", "/variables/v");
        renamed["variables"]!["_3.x"] = 42;
        Assert.ThrowsExactly<InvalidOperationException>(() => Lower(renamed));
    }

    [TestMethod]
    [DataRow("copyIndex('items')", true)]
    [DataRow("copyIndex('other')", false)]
    [DataRow("copyIndex('items', 1)", false)]
    public void Named_indices_require_their_own_loop_and_bound(string index, bool equivalent)
    {
        var original = JObject.Parse("""
            { "variables": { "data": [1, 2], "copy": [
              { "name": "items", "count": "[length(variables('data'))]", "input": "[copyIndex('items')]" }
            ] } }
            """);
        var rewritten = (JObject)original.DeepClone();
        rewritten["variables"]!["copy"]![0]!["input"] = $"[range(0, length(variables('data')))[{index}]]";
        Differences(Lower(original), Lower(rewritten)).Any().Should().Be(!equivalent);
        rewritten["variables"]!["copy"]![0]!["count"] = 3;
        Differences(Lower(original), Lower(rewritten)).Should().Contain("/variables/copy/0/input");
    }

    [TestMethod]
    public void Unbounded_array_lengths_retain_range_validation()
    {
        var before = JObject.Parse("""{ "variables": { "n": "[length(parameters('items'))]" } }""");
        var after = JObject.Parse("""{ "variables": { "n": "[length(range(0, length(parameters('items'))))]" } }""");
        Differences(Lower(before), Lower(after)).Should().Equal("/variables/n");
    }

    [TestMethod]
    public void Computed_copy_is_never_a_directive_and_empty_data_is_not_an_optional_section()
    {
        var before = JObject.Parse("""
            { "metadata": {}, "variables": { "data": { "[string('copy')]": [], "metadata": {} } } }
            """);
        var after = JObject.Parse("""
            { "variables": { "data": { "[format('{0}', string('copy'))]": [], "metadata": {} } } }
            """);
        Differences(Lower(before), Lower(after)).Should().BeEmpty();
        after["variables"]!["data"] = JObject.Parse("""{ "copy": [] }""");
        Differences(Lower(before), Lower(after)).Should().BeEquivalentTo(
            "/variables/data/[string('copy')]", "/variables/data/copy", "/variables/data/metadata");
    }

    [TestMethod]
    public void Only_inner_deployments_use_the_child_variable_context()
    {
        var before = JObject.Parse("""
            { "variables": { "items": [1] }, "resources": [{
              "type": "Microsoft.Resources/deployments",
              "properties": {
                "expressionEvaluationOptions": { "scope": "inner" },
                "template": { "variables": { "items": ["a"] }, "outputs": {
                  "x": { "type": "array", "copy": { "count": 1, "input": "[concat(variables('items')[copyIndex()], '-suffix')]" } }
                } }
              }
            }] }
            """);
        var after = (JObject)before.DeepClone();
        after["resources"]![0]!["properties"]!["template"]!["outputs"]!["x"]!["copy"]!["input"] = "[format('{0}-suffix', variables('items')[copyIndex()])]";
        Differences(Lower(before), Lower(after)).Should().BeEmpty();
        foreach (var template in new[] { before, after })
        {
            template["resources"]![0]!["properties"]!["expressionEvaluationOptions"]!["scope"] = "outer";
        }
        Differences(Lower(before), Lower(after)).Should().Equal("/resources/0/properties/template/outputs/x/copy/input");
    }

    [TestMethod]
    public void Flattening_changes_only_bound_symbols_in_the_current_template()
    {
        var original = JObject.Parse("""
            {
              "resources": {
                "p::child": { "copy": { "name": "p::child", "count": 2 }, "name": "p::child" },
                "other": { "dependsOn": ["p::child"], "properties": { "data": "p::child" } },
                "nested": { "type": "Microsoft.Resources/deployments", "properties": {
                  "expressionEvaluationOptions": { "scope": "inner" },
                  "template": { "resources": { "p::child": { "name": "nested" } }, "outputs": { "x": { "value": "[reference('p::child')]" } } }
                } }
              },
              "outputs": { "items": { "value": "[references('p::child', 'Full')]" } }
            }
            """);
        var flattened = JObject.Parse("""
            {
              "resources": {
                "p_child": { "copy": { "name": "p_child", "count": 2 }, "name": "p::child" },
                "other": { "dependsOn": ["p_child"], "properties": { "data": "p::child" } },
                "nested": { "type": "Microsoft.Resources/deployments", "properties": {
                  "expressionEvaluationOptions": { "scope": "inner" },
                  "template": { "resources": { "p::child": { "name": "nested" } }, "outputs": { "x": { "value": "[reference('p::child')]" } } }
                } }
              },
              "outputs": { "items": { "value": "[references('p_child', 'Full')]" } }
            }
            """);
        Differences(Lower(original), Lower(flattened)).Should().BeEmpty();
        flattened["outputs"]!["items"]!["value"] = "[references('other', 'Full')]";
        flattened["resources"]!["other"]!["properties"]!["data"] = "p_child";
        Differences(Lower(original), Lower(flattened)).Should().BeEquivalentTo("/outputs/items/value", "/resources/other/properties/data");
    }

    [TestMethod]
    [DataRow("""{"p::child": {}, "p_child": {}}""")]
    [DataRow("""{"p::child": {}, "other": {"properties": {"x": "[reference(parameters('target'))]"}}}""")]
    [DataRow("""{"p::child": {}, "other": {"dependsOn": ["[parameters('target')]"]}}""")]
    public void Ambiguous_resource_renames_are_not_assumed_equivalent(string resources)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => Lower(new JObject { ["resources"] = JObject.Parse(resources) }));
    }

    [TestMethod]
    public void Indexed_symbol_renames_preserve_reference_and_dependency_indices()
    {
        var original = JObject.Parse("""
            { "resources": {
              "p::items": { "copy": { "name": "p::items", "count": 3 } },
              "r": {
                "dependsOn": ["[format('p::items[{0}]', parameters('i'))]"],
                "properties": { "x": "[reference(format('p::items[{0}]', parameters('i'))).name]" }
              }
            } }
            """);
        var flattened = JObject.Parse(original.ToString().Replace("p::items", "p_items"));
        Differences(Lower(original), Lower(flattened)).Should().BeEmpty();
        flattened["resources"]!["r"]!["dependsOn"]![0] = "[format('p_items[{0}]', parameters('j'))]";
        Differences(Lower(original), Lower(flattened)).Should().Equal("/resources/r/dependsOn/0");
    }

    [TestMethod]
    public void Only_resource_dependencies_are_sets_and_indices_remain_significant()
    {
        var original = JObject.Parse("""
            { "resources": { "r": {
              "dependsOn": ["other", "[format('items[{0}]', copyIndex())]", "other"],
              "properties": { "dependsOn": ["a", "a"] }
            } } }
            """);
        var reordered = JObject.Parse("""
            { "resources": { "r": {
              "dependsOn": ["[format('items[{0}]', copyIndex())]", "other"],
              "properties": { "dependsOn": ["a", "a"] }
            } } }
            """);
        Differences(Lower(original), Lower(reordered)).Should().BeEmpty();
        reordered["resources"]!["r"]!["dependsOn"]![0] = "[format('items[{0}]', copyIndex(1))]";
        reordered["resources"]!["r"]!["properties"]!["dependsOn"]![1]!.Remove();
        Differences(Lower(original), Lower(reordered)).Should().BeEquivalentTo("/resources/r/dependsOn/0", "/resources/r/properties/dependsOn/1");
    }

    [TestMethod]
    [DataRow("concat('prefix-', copyIndex())", "format('prefix-{0}', copyIndex())", true)]
    [DataRow("concat('{x}', copyIndex())", "format('{{x}}{0}', copyIndex())", true)]
    [DataRow("format('{0}{1}', 'a', parameters('p'))", "format('a{0}', parameters('p'))", true)]
    [DataRow("concat('prefix-', copyIndex())", "format('prefix-{0:D2}', copyIndex())", false)]
    [DataRow("format('{1}{0}', 'a', parameters('p'))", "format('a{0}', parameters('p'))", false)]
    [DataRow("concat(parameters('a'), parameters('b'))", "format('{0}{1}', parameters('a'), parameters('b'))", false)]
    [DataRow("concat(createArray(1), createArray(2))", "format('{0}{1}', createArray(1), createArray(2))", false)]
    public void Interpolation_preserves_types_argument_order_and_format_specifiers(string before, string after, bool equivalent)
    {
        static JObject Template(string text) => new() { ["variables"] = new JObject { ["x"] = $"[{text}]" } };
        Differences(Lower(Template(before)), Lower(Template(after))).Any().Should().Be(!equivalent);
    }

    [TestMethod]
    public void Generated_variable_renames_preserve_the_binding_not_just_the_value_shape()
    {
        var original = JObject.Parse("""
            { "variables": { "$fxv#0": "a", "$fxv#1": "b", "x": "[variables('$fxv#0')]" } }
            """);
        var renamed = JObject.Parse("""
            { "variables": { "_fxv_0": "a", "_fxv_1": "b", "x": "[variables('_fxv_0')]" } }
            """);
        Differences(Lower(original), Lower(renamed)).Should().BeEmpty();
        renamed["variables"]!["x"] = "[variables('_fxv_1')]";
        Differences(Lower(original), Lower(renamed)).Should().Equal("/variables/x");
    }

    [TestMethod]
    public void Generated_variable_renames_require_static_references()
    {
        var original = JObject.Parse("""
            { "variables": { "$fxv#0": "a", "x": "[variables(parameters('key'))]" } }
            """);
        Assert.ThrowsExactly<InvalidOperationException>(() => Lower(original));
    }

    [TestMethod]
    [DataRow("range(0, length(range(0, parameters('n'))))[copyIndex()]", true)]
    [DataRow("range(1, length(range(0, parameters('n'))))[copyIndex()]", false)]
    [DataRow("range(0, length(range(0, parameters('n'))))[copyIndex(1)]", false)]
    [DataRow("range(0, length(range(0, parameters('n'))))[copyIndex('other')]", false)]
    [DataRow("range(0, length(range(0, parameters('m'))))[copyIndex()]", false)]
    [DataRow("range(0, parameters('n'))[copyIndex()]", false)]
    public void Index_simplification_requires_the_matching_range_and_loop(string expression, bool equivalent)
    {
        var original = JObject.Parse("""
            { "resources": { "r": {
                "copy": { "name": "r", "count": "[length(range(0, parameters('n')))]" },
                "name": "[format('item-{0}', copyIndex())]"
            } } }
            """);
        var actual = (JObject)original.DeepClone();
        actual["resources"]!["r"]!["name"] = $"[format('item-{{0}}', {expression})]";
        string[] expected = equivalent ? [] : ["/resources/r/name"];
        Differences(Lower(original), Lower(actual)).Should().Equal(expected);
    }

    [TestMethod]
    public void Lowering_preserves_expression_escaping_types_conditions_and_contracts()
    {
        var original = JObject.Parse("""
            {
              "variables": { "literal": "[concat('[', 'utcNow()]')]", "number": "[length('abc')]", "n": "[length(range(0, parameters('n')))]" },
              "resources": [{ "condition": "[true()]", "properties": { "a/b": null } }],
              "definitions": { "example": { "nullable": false } }
            }
            """);
        var actual = JObject.Parse("""
            {
              "variables": { "literal": "[utcNow()]", "number": "3", "n": "[parameters('n')]" },
              "resources": [{ "properties": {} }],
              "definitions": { "example": {} }
            }
            """);
        Differences(Lower(original), Lower(actual)).Should().BeEquivalentTo(
            "/variables/literal", "/variables/number", "/variables/n", "/resources/0/condition",
            "/resources/0/properties/a~1b", "/definitions/example/nullable");
    }
}
