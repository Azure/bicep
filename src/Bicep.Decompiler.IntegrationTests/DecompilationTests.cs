// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Bicep.Core;
using Bicep.Core.FileSystem;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Baselines;
using Bicep.Core.UnitTests.Utils;
using Bicep.Core.Utils;
using Bicep.Decompiler;
using Bicep.Decompiler.Exceptions;
using Bicep.IO.Abstraction;
using Bicep.Testing;
using Bicep.Testing.Assertions.Json;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Decompiler.IntegrationTests
{
    [TestClass]
    public class DecompilationTests
    {
        [NotNull]
        public TestContext? TestContext { get; set; }

        private TestDecompiler CreateDecompilerWithEmptyAzResourceTypes() => new TestDecompiler().ConfigureServices(services => services.AddAzureResourceTypes([]));

        private static void VerifyDecompiledBaselines(BaselineFolder baselineFolder, IOUri entryUri, System.Collections.Immutable.ImmutableDictionary<IOUri, string> filesToSave)
        {
            var compilation = new ServiceBuilder().BuildCompilation(filesToSave, entryUri);
            var diagnosticsByBicepFile = compilation.GetAllDiagnosticsByBicepFile();

            using (new AssertionScope())
            {
                foreach (var (bicepFile, diagnostics) in diagnosticsByBicepFile)
                {
                    var baselineFile = baselineFolder.GetFileOrEnsureCheckedIn(bicepFile.FileHandle.Uri);
                    var bicepOutput = filesToSave[bicepFile.FileHandle.Uri];

                    var sourceTextWithDiags = OutputHelper.AddDiagsToSourceText(bicepOutput, "\n", diagnostics, diag => OutputHelper.GetDiagLoggingString(bicepOutput, baselineFolder.OutputFolderPath, diag));

                    baselineFile.WriteToOutputFolder(sourceTextWithDiags);
                    baselineFile.ShouldHaveExpectedValue();
                }
            }
        }

        [TestMethod]
        [EmbeddedFilesTestData(@"Files/Working/.*\.json")]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public async Task Decompiler_generates_expected_bicep_files_with_diagnostics(EmbeddedFile embeddedJson)
        {
            var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, embeddedJson);
            var jsonFile = baselineFolder.EntryFile;

            var jsonUri = IOUri.FromFilePath(jsonFile.OutputFilePath);
            var (bicepUri, filesToSave) = await new TestDecompiler().Decompile(jsonUri.WithExtension(LanguageConstants.LanguageFileExtension), jsonFile.EmbeddedFile.Contents);

            VerifyDecompiledBaselines(baselineFolder, bicepUri, filesToSave);
        }

        [TestMethod]
        [EmbeddedFilesTestData(@"Files/Roundtrip_SymbolicNames/[^/]+/input/main\.bicep")]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public async Task Decompiler_roundtrips_symbolic_name_bicep_files_with_diagnostics(EmbeddedFile embeddedBicep)
        {
            var inputFolder = BaselineFolder.BuildOutputFolder(TestContext, embeddedBicep);
            var outputEntryEmbedded = new EmbeddedFile(
                embeddedBicep.Assembly,
                embeddedBicep.StreamPath.Replace("/input/main.bicep", "/output/main.bicep", StringComparison.Ordinal));
            var outputFolder = BaselineFolder.BuildOutputFolder(TestContext, outputEntryEmbedded);

            var bicepConfigContents = ReadResourceFile("Files/Roundtrip_SymbolicNames/bicepconfig.json");
            var inputFiles = inputFolder.Files
                .Select(kvp => (kvp.Key, kvp.Value.EmbeddedFile.Contents))
                .Append(("bicepconfig.json", bicepConfigContents))
                .ToArray();

            var compileResult = CompilationHelper.Compile(new ServiceBuilder(), inputFiles);

            compileResult.Template.Should().NotBeNull("input Bicep file should compile cleanly without errors");
            compileResult.Template!["languageVersion"]?.ToString().Should().Be("2.0");

            var decompiledEntryUri = IOUri.FromFilePath(Path.Combine(outputFolder.OutputFolderPath, "main.bicep"));
            var (bicepUri, filesToSave) = await new TestDecompiler().Decompile(decompiledEntryUri, compileResult.Template.ToString());

            ApplyExpectedTransformations(embeddedBicep.StreamPath, compileResult.Template);
            RoundtripTests.VerifyRecompilation(
                compileResult.Template,
                filesToSave.ToDictionary(x => Path.GetRelativePath(outputFolder.OutputFolderPath, x.Key.GetFilePath()), x => x.Value),
                bicepConfigContents);

            VerifyDecompiledBaselines(outputFolder, bicepUri, filesToSave);
        }

        private static void ApplyExpectedTransformations(string path, JToken template)
        {
            switch (path)
            {
                case "Files/Roundtrip_SymbolicNames/json-imports/input/main.bicep":
                    // Extracted imports are always Bicep files.
                    foreach (var source in template.SelectTokens("$..sourceTemplate").ToArray())
                    {
                        source.Value<string>().Should().Be("shared.json");
                        source.Replace("shared.bicep");
                    }
                    break;
                case "Files/Roundtrip_SymbolicNames/loops-and-conditions/input/main.bicep":
                    // The indexed parent becomes a full name with a literal suffix.
                    var name = template["resources"]!["blobServices"]!["name"]!;
                    name.Value<string>().Should().Be("[format('{0}/{1}', parameters('storageNames')[copyIndex()], 'default')]");
                    name.Replace("[format('{0}/default', parameters('storageNames')[copyIndex()])]");
                    break;
                case "Files/Roundtrip_SymbolicNames/nested-resources/input/main.bicep":
                    // Flattening nested resources changes both their symbolic names and references.
                    var resources = (JObject)template["resources"]!;
                    foreach (var symbol in new[] { "sa::blobService", "sa::blobService::container" })
                    {
                        var property = resources.Property(symbol)!;
                        property.Replace(new JProperty(symbol.Replace("::", "_", StringComparison.Ordinal), property.Value));
                    }
                    var dependency = resources["sa_blobService_container"]!["dependsOn"]![0]!;
                    dependency.Value<string>().Should().Be("sa::blobService");
                    dependency.Replace("sa_blobService");
                    var reference = template["outputs"]!["blobDeleteRetention"]!["value"]!;
                    reference.Value<string>().Should().Be("[reference('sa::blobService').deleteRetentionPolicy.enabled]");
                    reference.Replace("[reference('sa_blobService').deleteRetentionPolicy.enabled]");
                    break;
            }
        }

        [TestMethod]
        [EmbeddedFilesTestData(@"Files/Parameters/.*\.json")]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public void Decompiler_generates_expected_bicepparam_files_with_diagnostics(EmbeddedFile embeddedJson)
        {
            var baselineFolder = BaselineFolder.BuildOutputFolder(TestContext, embeddedJson);
            var jsonFile = baselineFolder.EntryFile;

            var jsonUri = IOUri.FromFilePath(jsonFile.OutputFilePath);

            var (entryPointUri, filesToSave) = new TestDecompiler().DecompileParameters(jsonFile.EmbeddedFile.Contents, jsonUri.WithExtension(LanguageConstants.ParamsFileExtension), null);

            var baselineFile = baselineFolder.GetFileOrEnsureCheckedIn(entryPointUri);
            baselineFile.WriteToOutputFolder(filesToSave[entryPointUri]);
            baselineFile.ShouldHaveExpectedValue();
        }

        [TestMethod]
        public void Decompiler_roundtrips_fractional_values_in_parameter_objects()
        {
            const string input = """
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": {
                    "settings": {
                      "value": {
                        "ratio": 0.25,
                        "offsets": [-1.5, 0.0, 2147483648, null, "0.25"]
                      }
                    }
                  }
                }
                """;
            const string template = """
                param settings object
                output result object = settings
                """;
            var paramsUri = IOUri.FromFilePath(Path.Combine(TestContext!.TestRunDirectory!, "parameters.bicepparam"));
            var templateUri = IOUri.FromFilePath(Path.Combine(TestContext.TestRunDirectory!, "main.bicep"));
            var (entryPointUri, filesToSave) = new TestDecompiler().DecompileParameters(input, paramsUri, templateUri);

            var result = CompilationHelper.CompileParams(("parameters.bicepparam", filesToSave[entryPointUri]), ("main.bicep", template));

            result.Should().NotHaveAnyDiagnostics();
            result.Parameters.Should().DeepEqual(JToken.Parse(input));
        }

        private static string ReadResourceFile(string resourcePath)
        {
            var manifestStream = typeof(DecompilationTests).Assembly.GetManifestResourceStream(resourcePath)!;
            return new StreamReader(manifestStream).ReadToEnd();
        }

        [TestMethod]
        [DataRow("Files/NonWorking/unknownprops.json", "[15:29]: Unrecognized top-level resource property 'madeUpProperty'")]
        [DataRow("Files/NonWorking/invalid-schema.json", "[2:98]: $schema value \"https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#\" did not match any of the known ARM template deployment schemas.")]
        [DataRow("Files/NonWorking/keyvault-secret-reference.json", "[25:38]: Failed to convert parameter \"mySecret\": KeyVault secret references are not currently supported by the decompiler.")]
        [DataRow("Files/NonWorking/parameter-value-as-expression.json", "[39:46]: Expected to find an object, but found an expression. This is not currently supported by the decompiler.")]
        [DataRow("Files/NonWorking/parameter-value-as-string.json", "[14:43]: Expected to find an object, but found: This is incorrect")]
        public async Task Decompiler_raises_errors_for_unsupported_features(string resourcePath, string expectedMessage)
        {
            Func<Task> onDecompile = async () =>
            {
                var jsonContent = ReadResourceFile(resourcePath);
                await CreateDecompilerWithEmptyAzResourceTypes().Decompile(new IOUri("file", "", "/unused.bicep"), jsonContent);
            };

            await onDecompile.Should().ThrowAsync<ConversionFailedException>().WithMessage(expectedMessage);
        }

        [TestMethod]
        [DataRow("{}")]
        [DataRow("""{"type": null}""")]
        [DataRow("""{"value": "string"}""")]
        [DataRow("""{"value": null}""")]
        public async Task Decompiler_reports_actionable_error_for_missing_parameter_type(string parameter)
        {
            var template = $$"""
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": {
                    "name": {{parameter}}
                  },
                  "resources": []
                }
                """;
            const string expectedMessage = "[5:11]: Parameter 'name' is missing the required 'type' property. ARM template parameters must declare a type, for example \"type\": \"string\".";

            Func<Task> onDecompile = async () =>
                await CreateDecompilerWithEmptyAzResourceTypes().Decompile(new IOUri("file", "", "/unused.bicep"), template);

            await onDecompile.Should().ThrowAsync<ConversionFailedException>().WithMessage(expectedMessage);
        }

        [TestMethod]
        [DataRow("\r\n", "\\r\\n")]
        [DataRow("\n", "\\n")]
        public async Task Decompiler_handles_strings_with_newlines(string newline, string escapedNewline)
        {
            var template = @"{
    ""$schema"": ""https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#"",
    ""contentVersion"": ""1.0.0.0"",
    ""parameters"": {},
    ""variables"": {
        ""multilineString"": ""multi
        line
        string""
    },
    ""resources"": [],
    ""outputs"": {}
}";

            // replace newlines with the style passed in
            template = string.Join(newline, Regex.Split(template, "\r?\n"));

            var fileUri = new IOUri("file", "", "/path/to/main.bicep");
            var (entryPointUri, filesToSave) = await CreateDecompilerWithEmptyAzResourceTypes().Decompile(fileUri, template);

            // this behavior is actually controlled by newtonsoft's deserializer, but we should assert it anyway to avoid regressions.
            filesToSave[entryPointUri].Should().Contain($"var multilineString = 'multi{escapedNewline}        line{escapedNewline}        string'");
        }

        [TestMethod]
        [DataRow("and(variables('a'), variables('b'))", "boolean", "(a && b)")]
        [DataRow("and(variables('a'), variables('b'), variables('c'))", "boolean", "(a && b && c)")]
        [DataRow("or(variables('a'), variables('b'))", "boolean", "(a || b)")]
        [DataRow("or(variables('a'), variables('b'), variables('c'))", "boolean", "(a || b || c)")]
        [DataRow("add(variables('a'), variables('b'))", "int", "(a + b)")]
        [DataRow("sub(variables('a'), variables('b'))", "int", "(a - b)")]
        [DataRow("mul(variables('a'), variables('b'))", "int", "(a * b)")]
        [DataRow("div(variables('a'), variables('b'))", "int", "(a / b)")]
        [DataRow("mod(variables('a'), variables('b'))", "int", "(a % b)")]
        [DataRow("less(variables('a'), variables('b'))", "boolean", "(a < b)")]
        [DataRow("lessOrEquals(variables('a'), variables('b'))", "boolean", "(a <= b)")]
        [DataRow("greater(variables('a'), variables('b'))", "boolean", "(a > b)")]
        [DataRow("greaterOrEquals(variables('a'), variables('b'))", "boolean", "(a >= b)")]
        [DataRow("equals(variables('a'), variables('b'))", "boolean", "(a == b)")]
        [DataRow("equals(toLower(variables('a')),toLower(variables('b')))", "boolean", "(a =~ b)")]
        [DataRow("not(equals(variables('a'),variables('b')))", "boolean", "(a != b)")]
        [DataRow("not(equals(toLower(variables('a')),toLower(variables('b'))))", "boolean", "(a !~ b)")]
        [DataRow("createArray(1, 2, 3)", "array", "[\n  1\n  2\n  3\n]")]
        [DataRow("createObject('key', 'value')", "object", "{\n  key: 'value'\n}")]
        [DataRow("tryGet(parameters('z'), 'y')", "int", "z.?y")]
        [DataRow("tryGet(parameters('z'), 'y', 'x', 'w')", "int", "z.?y.x.w")]
        [DataRow("tryGet(tryGet(parameters('z'), 'y', 'x'), 'w', 'v')", "int", "z.?y.x.?w.v")]
        [DataRow("tryGet(parameters('z'), 'y', 'x', 'w').v", "int", "(z.?y.x.w).v")]
        [DataRow("tryIndexFromEnd(parameters('z').array, 3, 'foo')", "int", "z.array[?^3].foo")]
        [DataRow("tryIndexFromEnd(parameters('z').array, 3, createObject('value', 2, 'fromEnd', true()))", "int", "z.array[?^3][^2]")]
        [DataRow("tryIndexFromEnd(parameters('z').array, 3, createObject('value', 2))", "int", "z.array[?^3][2]")]
        [DataRow("tryIndexFromEnd(parameters('z').array, 3, createObject('value', 2)).foo", "int", "(z.array[?^3][2]).foo")]
        [DataRow("indexFromEnd(parameters('z').array, 3)", "int", "z.array[^3]")]
        public async Task Decompiler_handles_banned_function_replacement(string expression, string type, string expectedValue)
        {
            var template = @"{
    ""$schema"": ""https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#"",
    ""contentVersion"": ""1.0.0.0"",
    ""parameters"": {
        ""z"": {""type"":""object""}
    },
    ""variables"": {
        ""a"": true,
        ""b"": false,
        ""c"": true
    },
    ""resources"": [],
    ""outputs"": {
        ""calculated"": {
            ""type"": """ + type + @""",
            ""value"": ""[" + expression + @"]""
        }
    }
}";

            var fileUri = new IOUri("file", "", "/path/to/main.bicep");
            var (entryPointUri, filesToSave) = await CreateDecompilerWithEmptyAzResourceTypes().Decompile(fileUri, template);

            filesToSave[entryPointUri].Should().Contain($"output calculated {type} = {expectedValue}");
        }

        [TestMethod]
        [DataRow("format('{0:D3}', variables('n'))", "format('{0:D3}', n)", "007")]
        [DataRow("format('{0,3}|{0,-3}|', variables('n'))", "format('{0,3}|{0,-3}|', n)", "  7|7  |")]
        [DataRow("format('{0 }/{1:}/{0,0}', variables('n'), variables('s'))", "'${n}/${s}/${n}'", "7/x/7")]
        [DataRow("format('{{0}} {0}', variables('n'))", "'{0} ${n}'", "{0} 7")]
        [DataRow("format('abc', variables('n'))", "format('abc', n)", "abc")]
        [DataRow("format('{0:D3}-{0}', variables('n'))", "format('{0:D3}-{0}', n)", "007-7")]
        // a nested format() or concat() returns a string, and a format specifier doesn't change a string
        [DataRow("format('{0:D3}-{0}', format('{0}', variables('n')))", "format('{0:D3}-{0}', '${n}')", "7-7")]
        [DataRow("format('{0:D3}-{0}', concat(format('{0}', variables('n'))))", "format('{0:D3}-{0}', '${n}')", "7-7")]
        [DataRow("format('{0:D3}-{0}', if(true(), format('{0}', variables('n')), 'a'))", "format('{0:D3}-{0}', (true ? '${n}' : 'a'))", "7-7")]
        [DataRow("format('{0:D3}-{0}', format('{0}', ''))", "format('{0:D3}-{0}', '')", "-")]
        [DataRow("format('{0:D3}-{0}', concat('a', variables('s')))", "format('{0:D3}-{0}', 'a${s}')", "ax-ax")]
        // a format string which is a single hole also returns a string, so it can only be removed if the argument is a string
        [DataRow("format('{0}-{0:D3}', variables('formatted'))", "format('{0}-{0:D3}', formatted)", "7-7")]
        [DataRow("string(length(format('{0:}', variables('n'))))", "string(length('${n}'))", "1")]
        [DataRow("format('{0}', variables('n'))", "'${n}'", "7")]
        [DataRow("format('{0}', variables('s'))", "s", "x")]
        public async Task Decompiler_preserves_the_value_of_format_expressions(string expression, string expectedSyntax, string expectedValue)
        {
            var template = @"{
    ""$schema"": ""https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#"",
    ""contentVersion"": ""1.0.0.0"",
    ""variables"": {
        ""n"": 7,
        ""s"": ""x"",
        ""formatted"": ""[format('{0}', variables('n'))]""
    },
    ""resources"": [],
    ""outputs"": {
        ""calculated"": {
            ""type"": ""string"",
            ""value"": ""[" + expression + @"]""
        }
    }
}";

            var fileUri = new IOUri("file", "", "/path/to/main.bicep");
            var (entryPointUri, filesToSave) = await CreateDecompilerWithEmptyAzResourceTypes().Decompile(fileUri, template);
            filesToSave[entryPointUri].Should().Contain($"output calculated string = {expectedSyntax}");

            var result = CompilationHelper.Compile(filesToSave[entryPointUri]);
            foreach (var templateToEvaluate in new[] { JToken.Parse(template), result.Template })
            {
                TemplateEvaluator.Evaluate(templateToEvaluate).ToJToken().Should().HaveValueAtPath("$.outputs.calculated.value", expectedValue);
            }
        }

        [TestMethod]
        // a format specifier changes an integer, but not a string
        [DataRow("format('id{0:D3}', format('{0}', parameters('n')))", "id7", "format('id{0:D3}', parameters('n'))", "id007")]
        // names can differ only in punctuation
        [DataRow("format('id{0,5}x', parameters('n'))", "id    7x", "format('id{0,-5}x', parameters('n'))", "id7    x")]
        [DataRow("concat('id-', parameters('n'))", "id-7", "concat('id_', parameters('n'))", "id_7")]
        // the length of a string is the number of characters, and the length of an array is the number of items
        [DataRow("format('id{0:D3}', concat(length(format('{0}', parameters('items')))))", "id9", "format('id{0:D3}', concat(length(parameters('items'))))", "id2")]
        [DataRow("format('id{0:D3}', length(format('{0}', parameters('items'))))", "id009", "format('id{0:D3}', length(parameters('items')))", "id002")]
        [DataRow("format('id{0:D3}', length(format('{0}{1}', parameters('items'), parameters('items'))))", "id018", "format('id{0:D3}', length(concat(parameters('items'), parameters('items'))))", "id004")]
        public async Task Decompiler_keeps_references_to_resources_with_similar_formatted_names_apart(string firstName, string firstResult, string secondName, string secondResult)
        {
            var template = JObject.Parse($$"""
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": {
                    "n": {
                      "type": "int",
                      "defaultValue": 7
                    },
                    "items": {
                      "type": "array",
                      "defaultValue": [ "a", "b" ]
                    }
                  },
                  "resources": [
                    {
                      "type": "Microsoft.Foo/foos",
                      "apiVersion": "2020-01-01",
                      "name": "[{{firstName}}]"
                    },
                    {
                      "type": "Microsoft.Foo/foos",
                      "apiVersion": "2020-01-01",
                      "name": "[{{secondName}}]"
                    }
                  ],
                  "outputs": {
                    "firstId": {
                      "type": "string",
                      "value": "[resourceId('Microsoft.Foo/foos', {{firstName}})]"
                    },
                    "secondId": {
                      "type": "string",
                      "value": "[resourceId('Microsoft.Foo/foos', {{secondName}})]"
                    }
                  }
                }
                """);

            await VerifyReferences(template);

            // if only one of the resources is in the template, the ID of the other one must not become a reference to it
            foreach (var index in new[] { 0, 1 })
            {
                var templateWithOneResource = (JObject)template.DeepClone();
                templateWithOneResource["resources"]![index]!.Remove();
                await VerifyReferences(templateWithOneResource);
            }

            async Task VerifyReferences(JObject template)
            {
                var fileUri = new IOUri("file", "", "/path/to/main.bicep");
                var (entryPointUri, filesToSave) = await CreateDecompilerWithEmptyAzResourceTypes().Decompile(fileUri, template.ToString());

                var result = CompilationHelper.Compile(filesToSave[entryPointUri]);
                result.Should().NotHaveAnyCompilationBlockingDiagnostics();
                foreach (var templateToEvaluate in new[] { template, result.Template })
                {
                    var evaluated = TemplateEvaluator.Evaluate(templateToEvaluate).ToJToken();
                    evaluated.SelectToken("$.outputs.firstId.value")!.ToString().Should().EndWith($"/Microsoft.Foo/foos/{firstResult}");
                    evaluated.SelectToken("$.outputs.secondId.value")!.ToString().Should().EndWith($"/Microsoft.Foo/foos/{secondResult}");
                }
            }
        }

        [TestMethod]
        public async Task Decompiler_should_not_interpret_numbers_with_locale_settings()
        {
            // https://github.com/Azure/bicep/issues/7615
            const string template = @"{
    ""$schema"": ""https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#"",
    ""contentVersion"": ""1.0.0.0"",
    ""parameters"": {},
    ""variables"": {
        ""cpu"": 0.25
    },
    ""resources"": [],
    ""outputs"": {}
}";

            var fileUri = new IOUri("file", "", "/path/to/main.bicep");
            var currentCulture = Thread.CurrentThread.CurrentCulture;

            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("fi-FI");
                var (entryPointUri, filesToSave) = await CreateDecompilerWithEmptyAzResourceTypes().Decompile(fileUri, template);

                filesToSave[entryPointUri].Should().Contain($"var cpu = json('0.25')");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = currentCulture;
            }
        }
    }
}
