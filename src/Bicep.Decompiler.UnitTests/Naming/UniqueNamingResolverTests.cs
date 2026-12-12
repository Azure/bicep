// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Azure.Deployments.Expression.Expressions;
using Bicep.Decompiler.ArmHelpers;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Decompiler.UnitTests.Naming
{
    [TestClass]
    public class UniqueNamingResolverTests
    {
        [TestMethod]
        [DataRow("testName", "test")]
        [DataRow("testRename", "testRename")]
        [DataRow("testName2", "test2")]
        [DataRow("Name", "Name")]
        [DataRow("Name2", "Name2")]
        [DataRow("AName2", "A2")]
        public void RequestResourceName_truncates_when_ending_with_Name(string input, string expectedOutput)
        {
            var resolver = new UniqueNamingResolver();
            var output = resolver.TryRequestResourceName(input, ExpressionHelpers.ParseExpression(input));

            output.Should().NotBeNull();
            output.Should().Be(expectedOutput);
        }

        [TestMethod]
        public void TryRequestResourceName_truncates_overly_long_generated_identifiers()
        {
            var resolver = new UniqueNamingResolver();
            var longName = new string('a', 300);
            var assigned = resolver.TryRequestResourceName("Microsoft.Storage/storageAccounts", new JTokenExpression(longName));
            assigned.Should().NotBeNull();
            assigned!.Length.Should().BeLessThanOrEqualTo(255);
        }

        [TestMethod]
        public void TryRequestResourceName_symbolic_fallback_truncates_overly_long_qualified_name()
        {
            var resolver = new UniqueNamingResolver();
            var longPrefix = new string('b', 230);
            resolver.TryRequestResourceName($"{longPrefix}::x", "Microsoft.Storage/storageAccounts", null).Should().NotBeNull();
            // Distinct symbolic name that escapes to the same identifier, forcing `${typeString}_{symbolicName}` fallback
            var assigned = resolver.TryRequestResourceName($"{longPrefix}_x", "Microsoft.Storage/storageAccounts", null);
            assigned.Should().NotBeNull();
            assigned!.Length.Should().BeLessThanOrEqualTo(255);
            assigned.Should().StartWith("Microsoft_Storage_storageAccounts_");
        }
    }
}
