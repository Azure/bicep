// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.RegularExpressions;
using Bicep.Core.Configuration;
using Bicep.Core.PrettyPrint;
using Bicep.Core.Samples;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.IntegrationTests.PrettyPrint
{
    [TestClass]
    public partial class PrettyPrinterTests
    {
        public TestContext TestContext { get; set; } = null!;

        [TestMethod]
        [DataRow(40)]
        [DataRow(80)]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public void Print_VariousWidths_OptimizesLayoutAccordingly(int width)
        {
            var dataSet = DataSets.PrettyPrint_LF;
            var options = new FormattingConfiguration(Width: width);

            var output = Print(dataSet.Bicep, options);

            var outputFileName = $"main.pprint.w{width}.bicep";
            var outputFile = FileHelper.SaveResultFile(this.TestContext, Path.Combine(dataSet.Name, outputFileName), output);
            var expected = dataSet.ReadDataSetFile(outputFileName);

            output.Should().EqualWithLineByLineDiffOutput(
                TestContext,
                expected,
                expectedPath: DataSet.GetBaselineUpdatePath(dataSet, outputFileName),
                actualPath: outputFile);

            AssertConsistentOutput(output, options);
        }

        [TestMethod]
        [DynamicData(nameof(GetData), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public void Print_DataSet_ProducesExpectedOutput(DataSet dataSet)
        {
            var output = Print(dataSet.Bicep, FormattingConfiguration.Default);
            var outputFileName = DataSet.TestFileMainFormatted;
            var outputFile = FileHelper.SaveResultFile(this.TestContext, Path.Combine(dataSet.Name, outputFileName), output);

            output.Should().EqualWithLineByLineDiffOutput(
                TestContext,
                dataSet.Formatted,
                expectedPath: DataSet.GetBaselineUpdatePath(dataSet, outputFileName),
                actualPath: outputFile);

            AssertConsistentOutput(output, FormattingConfiguration.Default);
        }

        [TestMethod]
        [DynamicData(nameof(GetData), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public void Print_DataSet_ProducesConsistentNewlines(DataSet dataSet)
        {
            var output = Print(dataSet.Bicep, FormattingConfiguration.Default);

            NewlinePattern().Matches(output)
                .Select(x => x.Value)
                .Distinct()
                .Should()
                .HaveCount(1);
        }

        [TestMethod]
        [BaselineData_Bicepparam.TestData()]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public void Print_ParamDataSet_ProducesExpectedOutput(BaselineData_Bicepparam baselineData)
        {
            var data = baselineData.GetData(TestContext);
            var output = Print(data.Parameters.EmbeddedFile.Contents, FormattingConfiguration.Default, isParamFile: true);

            data.Formatted.WriteToOutputFolder(output);
            data.Formatted.ShouldHaveExpectedValue();

            AssertConsistentParamsOutput(output, FormattingConfiguration.Default);
        }

        [TestMethod]
        [BaselineData_Bicepparam.TestData()]
        [TestCategory(BaselineHelper.BaselineTestCategory)]
        public void Print_ParamDataSet_ProducesConsistentNewlines(BaselineData_Bicepparam baselineData)
        {
            var data = baselineData.GetData(TestContext);
            var output = Print(data.Parameters.EmbeddedFile.Contents, FormattingConfiguration.Default, isParamFile: true);

            NewlinePattern().Matches(output)
                .Select(x => x.Value)
                .Distinct()
                .Should()
                .HaveCount(1);
        }

        private static void AssertConsistentOutput(string formatted, FormattingConfiguration options) =>
            Print(formatted, options).Should().Be(formatted);

        private static void AssertConsistentParamsOutput(string formatted, FormattingConfiguration options) =>
            Print(formatted, options, isParamFile: true).Should().Be(formatted);

        private static string Print(string programText, FormattingConfiguration options, bool isParamFile = false)
        {
            var program = isParamFile
                ? ParserHelper.ParamsParse(programText, out var lexingErrorLookup, out var parsingErrorLookup)
                : ParserHelper.Parse(programText, out lexingErrorLookup, out parsingErrorLookup);

            var context = PrettyPrinterContext.Create(options, lexingErrorLookup, parsingErrorLookup);

            return PrettyPrinter.Print(program, context);
        }

        private static IEnumerable<object[]> GetData() => DataSets.AllDataSets
            .Where(x => !x.Name.Equals(DataSets.PrettyPrint_LF.Name, StringComparison.Ordinal))
            .ToDynamicTestData();

        [GeneratedRegex("\r\n|\r|\n")]
        private static partial Regex NewlinePattern();
    }
}
