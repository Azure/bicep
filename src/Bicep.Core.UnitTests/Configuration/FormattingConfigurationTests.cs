// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Configuration
{
    [TestClass]
    public class FormattingConfigurationTests
    {
        [TestMethod]
        [DataRow(-10, 0)]
        [DataRow(-1, 0)]
        [DataRow(20, 20)]
        [DataRow(1001, 1000)]
        [DataRow(3000, 1000)]
        public void Create_VariousIndentSizes_NormalizesSizes(int indentSize, int expectedIndentSize)
        {
            var options = new FormattingConfiguration(IndentSize: indentSize);

            options.IndentSize.Should().Be(expectedIndentSize);

            options = options with { IndentSize = indentSize };

            options.IndentSize.Should().Be(expectedIndentSize);
        }

        [TestMethod]
        [DataRow(-10, 0)]
        [DataRow(-1, 0)]
        [DataRow(0, 0)]
        [DataRow(20, 20)]
        [DataRow(100, 100)]
        public void Create_VariousWidths_NormalizesWidths(int width, int expectedWidth)
        {
            var options = new FormattingConfiguration(Width: width);

            options.Width.Should().Be(expectedWidth);

            options = options with { Width = width };

            options.Width.Should().Be(expectedWidth);
        }
    }
}
