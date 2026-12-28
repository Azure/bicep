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

        [TestMethod]
        public void TryRequestResourceName_assigns_unique_names_when_truncated_names_collide()
        {
            var resolver = new UniqueNamingResolver();
            var prefix = new string('a', 230);
            var assigned = Enumerable.Range(0, 3)
                .Select(i => resolver.TryRequestResourceName("Microsoft.Storage/storageAccounts", new JTokenExpression($"{prefix}{i}")))
                .ToArray();

            assigned.Should().OnlyHaveUniqueItems().And.NotContainNulls();
            resolver.TryRequestResourceName("Microsoft.Storage/storageAccounts", new JTokenExpression($"{prefix}2")).Should().BeNull();
        }

        [TestMethod]
        // a format specifier formats an integer, but not a string, so these are the names 'id7' and 'id007'
        [DataRow("[format('id{0:D3}', format('{0}', parameters('n')))]", "[format('id{0:D3}', parameters('n'))]")]
        [DataRow("[format('id{0:D3}', concat(parameters('n')))]", "[format('id{0:D3}', parameters('n'))]")]
        [DataRow("[format('{1}{0:D3}', format('{0}', parameters('n')), 'id')]", "[format('{1}{0:D3}', parameters('n'), 'id')]")]
        [DataRow("[format('id{0:D3}', if(true(), format('{0}', parameters('n')), ''))]", "[format('id{0:D3}', if(true(), parameters('n'), ''))]")]
        [DataRow("[format('{{{0:D3}', format('{0}', parameters('n')))]", "[format('{{{0:D3}', parameters('n'))]")]
        public void TryLookupResourceName_does_not_find_a_resource_with_another_name(string name, string otherName)
        {
            var resolver = new UniqueNamingResolver();
            const string typeString = "Microsoft.Storage/storageAccounts";

            var assigned = resolver.TryRequestResourceName(typeString, ExpressionHelpers.ParseExpression(name));
            resolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(otherName)).Should().BeNull();

            var otherAssigned = resolver.TryRequestResourceName(typeString, ExpressionHelpers.ParseExpression(otherName));
            otherAssigned.Should().NotBeNull().And.NotBe(assigned);
            resolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(name)).Should().Be(assigned);
            resolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(otherName)).Should().Be(otherAssigned);
        }

        [TestMethod]
        [DataRow("[format('id{0}', format('{0}', parameters('n')))]", "[format('id{0}', parameters('n'))]")]
        [DataRow("[format('{0}', parameters('name'))]", "[parameters('name')]")]
        [DataRow("[format('id{0}', toLower(format('{0}', parameters('name'))))]", "[concat('id', toLower(parameters('name')))]")]
        [DataRow("[format('{0}-{1:D3}', format('{0}', parameters('name')), parameters('n'))]", "[format('{0}-{1:D3}', parameters('name'), parameters('n'))]")]
        [DataRow("[format('id{0:D3}', format('a{0}', format('{0}', parameters('n'))))]", "[format('id{0:D3}', concat('a', parameters('n')))]")]
        [DataRow("[format('id{0:D3}', format('{0}', format('{0:D2}', parameters('n'))))]", "[format('id{0:D3}', format('{0:D2}', parameters('n')))]")]
        [DataRow("[format('{{0:D3}}{0}-{1:D3}', format('{0}', parameters('name')), parameters('n'))]", "[format('{{0:D3}}{0}-{1:D3}', parameters('name'), parameters('n'))]")]
        public void TryLookupResourceName_finds_a_resource_if_its_name_is_written_in_another_way(string name, string sameName)
        {
            var resolver = new UniqueNamingResolver();
            const string typeString = "Microsoft.Storage/storageAccounts";

            var assigned = resolver.TryRequestResourceName(typeString, ExpressionHelpers.ParseExpression(name));
            assigned.Should().NotBeNull();
            resolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(sameName)).Should().Be(assigned);
        }
    }
}
