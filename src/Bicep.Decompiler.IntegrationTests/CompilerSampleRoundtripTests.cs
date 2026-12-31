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
            nameof(DataSets.Extensions_CRLF) => "Unrecognized deployment property 'extensionConfigs'",
            nameof(DataSets.Loops_LF) or nameof(DataSets.LoopsIndexed_LF) when !forcedSymbolic => "Ambiguous resource reference",
            nameof(DataSets.Resources_CRLF) when !forcedSymbolic => "Unable to resolve resource scope",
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
        if (name == nameof(DataSets.Registry_LF))
        {
            result.Template.Should().BeNull();
            result.Diagnostics.Where(d => d.Level == DiagnosticLevel.Error).Select(d => d.Code).Distinct()
                .Should().BeEquivalentTo(["BCP190"]);
            return;
        }

        result.Should().GenerateATemplate();
        var actual = result.Template!;
        RemoveGeneratorMetadata(expected);
        RemoveGeneratorMetadata(actual);
        if (name == nameof(DataSets.Modules_CRLF))
        {
            foreach (var module in new[] { "secureModule1", "secureModule2", "secureModuleLooped", "secureModuleCondition" })
            {
                var path = $"resources.{module}.properties.parameters";
                JsonAssert.AreEqual(expected.SelectToken(path, errorWhenNoMatch: true)!, actual.SelectToken(path, errorWhenNoMatch: true)!);
            }
        }
        if (name == nameof(DataSets.Variables_LF))
        {
            foreach (var variable in new[] { "expressionIndexOnAny", "anyIndexOnAny" })
            {
                JsonAssert.AreEqual(expected["variables"]![variable]!, actual["variables"]![variable]!);
            }
        }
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
        nameof(DataSets.IntermediaryVariables_LF) or nameof(DataSets.ModulesWithScopes_LF)
            or nameof(DataSets.ResourcesManagementGroup_CRLF) or nameof(DataSets.ResourcesSubscription_CRLF) when !symbolic => [],
        nameof(DataSets.Loops_LF) or nameof(DataSets.LoopsIndexed_LF) when symbolic => [],
        _ => null,
    };
}
