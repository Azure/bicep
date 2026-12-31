// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Core.Samples;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Json;
using Bicep.Decompiler.Exceptions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using static Bicep.Decompiler.IntegrationTests.RoundtripTests;

namespace Bicep.Decompiler.IntegrationTests;

[TestClass]
public class CompilerSampleRoundtripTests
{
    // Use the compiler's actual snapshots, including any emitted for otherwise invalid samples.
    public static IEnumerable<(string name, string snapshot)> Snapshots =>
        from path in typeof(DataSet).Assembly.GetManifestResourceNames()
        where path.StartsWith(DataSet.Prefix, StringComparison.Ordinal)
        let parts = path[DataSet.Prefix.Length..].Split('/')
        where parts.Length == 2 && parts[1] is DataSet.TestFileMainCompiled or DataSet.TestFileMainCompiledWithSymbolicNames
        select (parts[0], parts[1]);

    [TestMethod]
    [DynamicData(nameof(Snapshots))]
    public async Task Compiler_snapshot_roundtrip(string name, string snapshot)
    {
        var data = new DataSet(name);
        var expected = JObject.Parse(data.ReadDataSetFile(snapshot));
        var forcedSymbolic = snapshot == DataSet.TestFileMainCompiledWithSymbolicNames;
        var config = forcedSymbolic ? """{"experimentalFeaturesEnabled":{"symbolicNameCodegen":true}}""" : "{}";

        var rejection = name switch
        {
            nameof(DataSets.Loops_LF) or nameof(DataSets.LoopsIndexed_LF) when !forcedSymbolic => "Unable to pick unique name for resource Microsoft.Resources/deployments",
            nameof(DataSets.Resources_CRLF) when !forcedSymbolic => "Unable to pick unique name for resource Microsoft.Network/virtualNetworks",
            nameof(DataSets.ModulesWithScopes_LF) => "The 'scope' property is not supported",
            nameof(DataSets.Modules_CRLF) => "KeyVault secret references are not currently supported",
            nameof(DataSets.Parameters_CRLF) => "Parameter 'myAny' is missing the required 'type' property",
            nameof(DataSets.PrettyPrint_LF) => "Unable to pick unique name for variable w38__",
            nameof(DataSets.Variables_LF) => "Unable to pick unique name for variable __",
            _ => null,
        };
        if (rejection is not null)
        {
            var exception = await Assert.ThrowsExactlyAsync<ConversionFailedException>(() => Decompile(expected));
            exception.Message.Should().Contain(rejection);
            return;
        }

        var files = await Decompile(expected);
        var result = Recompile(files, config);
        if (name == nameof(DataSets.TestFramework_CRLF))
        {
            // Test declarations are erased before decompilation. Only the empty deployment is recoverable.
            Tokens(data.ReadDataSetFile(DataSet.TestFileMain)).Should().Contain("test");
            files[DataSet.TestFileMain].Should().BeNullOrWhiteSpace();
            result.Should().GenerateATemplate();
            return;
        }
        string[] expectedErrors = name switch
        {
            nameof(DataSets.Dependencies_LF) or nameof(DataSets.ResourcesManagementGroup_CRLF) or
                nameof(DataSets.ResourcesSubscription_CRLF) or nameof(DataSets.ResourcesTenant_CRLF) when !forcedSymbolic => ["BCP034"],
            nameof(DataSets.Extensions_CRLF) => ["BCP204", "BCP264", "BCP206", "BCP104", "BCP062"],
            nameof(DataSets.Loops_LF) or nameof(DataSets.LoopsIndexed_LF) => ["BCP036"],
            nameof(DataSets.ModulesSubscription_LF) when !forcedSymbolic => ["BCP028", "BCP034"],
            nameof(DataSets.NewlineSensitivity_LF) => ["BCP087", "BCP004", "BCP007"],
            nameof(DataSets.Parameters_LF) => ["BCP062", "BCP079", "BCP236", "BCP057", "BCP022"],
            nameof(DataSets.Registry_LF) => forcedSymbolic ? ["BCP190"] : ["BCP034", "BCP190"],
            nameof(DataSets.Resources_CRLF) => ["BCP053", "BCP036"],
            _ => [],
        };
        if (expectedErrors.Length > 0)
        {
            result.Template.Should().BeNull();
            result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).Select(d => d.Code).Distinct()
                .Should().BeEquivalentTo(expectedErrors);
            return;
        }

        result.Should().GenerateATemplate();
        var actual = result.Template!;
        RemoveGeneratorMetadata(expected);
        RemoveGeneratorMetadata(actual);
        if (UnresolvedPaths(name, forcedSymbolic) is { } differences)
        {
            var left = ArmTemplateComparison.Lower(expected);
            var right = ArmTemplateComparison.Lower((JObject)actual);
            ArmTemplateComparison.Differences(left, right).Should().BeEquivalentTo(differences);
            return;
        }

        JsonAssert.AreEqual(expected, actual);
        if (name is nameof(DataSets.Empty) or nameof(DataSets.LargeTemplate_Stress_LF) or
            nameof(DataSets.VariablesManagementGroup_LF) or nameof(DataSets.VariablesSubscription_LF) or
            nameof(DataSets.VariablesTenant_LF) || (forcedSymbolic && name == nameof(DataSets.AKS_LF)))
        {
            files.Should().ContainSingle();
            Tokens(files[DataSet.TestFileMain]).Should().Equal(Tokens(data.Bicep));
        }
    }

    // These are unresolved, not equivalent. Require review when a path appears or disappears.
    private static string[]? UnresolvedPaths(string name, bool symbolic) => name switch
    {
        nameof(DataSets.Dependencies_LF) => [
            $"/resources/{(symbolic ? "resE" : "4")}/dependsOn/0", $"/resources/{(symbolic ? "resE" : "4")}/dependsOn/1",
        ],
        nameof(DataSets.Modules_CRLF) when symbolic => [
            "/resources/modC/properties/template/resources", "/resources/modC/properties/template/languageVersion",
            "/resources/modCWithCondition/properties/template/resources", "/resources/modCWithCondition/properties/template/languageVersion",
        ],
        nameof(DataSets.Resources_CRLF) when symbolic => [
            "/resources/nested/apiVersion", "/resources/nested/properties/template/resources", "/resources/nested/properties/template/languageVersion",
            "/resources/nested/properties/expressionEvaluationOptions",
            "/resources/p2_res2child/dependsOn/0", "/resources/p2_res2child/dependsOn/1",
        ],
        nameof(DataSets.TypeDeclarations_LF) => ["/definitions/discriminatedUnion6/nullable"],
        nameof(DataSets.LoadFunctions_CRLF) or nameof(DataSets.MultilineStrings_LF) or nameof(DataSets.NewlineSensitivity_LF)
            or nameof(DataSets.PrettyPrint_LF) or nameof(DataSets.Unicode_LF) or nameof(DataSets.Imports_LF)
            or nameof(DataSets.ModulesSubscription_LF) or nameof(DataSets.Modules_CRLF) or nameof(DataSets.ValidDeployTimeUsages_LF)
            or nameof(DataSets.Variables_LF) or nameof(DataSets.NestedResources_LF) or nameof(DataSets.ResourcesTenant_CRLF) => [],
        nameof(DataSets.ModulesWithScopes_LF)
            or nameof(DataSets.ResourcesManagementGroup_CRLF) or nameof(DataSets.ResourcesSubscription_CRLF) when !symbolic => [],
        nameof(DataSets.Loops_LF) or nameof(DataSets.LoopsIndexed_LF) when symbolic => [],
        nameof(DataSets.IntermediaryVariables_LF) or nameof(DataSets.Lambdas_LF) or nameof(DataSets.Outputs_CRLF) => [],
        _ => null,
    };
}
