// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Decompiler.Rewriters;
using Bicep.Testing;
using Bicep.Testing.Assertions;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.IntegrationTests.ArmHelpers
{
    [TestClass]
    public class StringInterpolationSimplifierRewriterTests
    {
        [TestMethod]
        public void Only_interpolation_of_a_single_string_is_removed()
        {
            var bicepFile = """
                param text string
                param number int
                param optionalText string?
                param anything object
                output result object = {
                  text: '${text}'
                  nested: [toLower('${'${text}'}')]
                  number: '${number}'
                  optionalText: '${optionalText}'
                  anything: '${anything.value}'
                  prefix: 'a${text}'
                  two: '${text}${text}'
                  '${text}': '${text}'
                  '${toLower('${text}')}': number
                }
                """;

            var compilation = TestCompiler.ForInMemoryCompilation().CompileWithoutRestore(bicepFile).Compilation;
            var rewriter = new StringInterpolationSimplifierRewriter(compilation.GetEntrypointSemanticModel());

            var newProgramSyntax = rewriter.Rewrite(compilation.SourceFileGrouping.EntryPoint.ProgramSyntax);
            TestPrinter.Print(newProgramSyntax).Should().BeValidBicepTextIgnoringNewlines(
                """
                param text string
                param number int
                param optionalText string?
                param anything object
                output result object = {
                  text: text
                  nested: [toLower(text)]
                  number: '${number}'
                  optionalText: '${optionalText}'
                  anything: '${anything.value}'
                  prefix: 'a${text}'
                  two: '${text}${text}'
                  '${text}': text
                  '${toLower(text)}': number
                }

                """);
        }
    }
}
