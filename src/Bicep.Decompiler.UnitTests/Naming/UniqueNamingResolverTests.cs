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
        [DataRow(true)]
        [DataRow(false)]
        public void Generated_suffixes_are_reserved_in_either_registration_order(bool parameterFirst)
        {
            var resolver = new UniqueNamingResolver();
            resolver.TryRequestName(NameType.Parameter, "vault0").Should().Be("vault0");
            if (parameterFirst)
            {
                resolver.TryRequestName(NameType.Parameter, "vault0_resource").Should().Be("vault0_resource");
            }
            var vault = resolver.TryRequestResourceName("vault0", "Microsoft.KeyVault/vaults", null);
            if (!parameterFirst)
            {
                resolver.TryRequestName(NameType.Parameter, "vault0_resource").Should().NotBeNull();
            }

            var parameter = resolver.TryLookupName(NameType.Parameter, "vault0_resource");
            parameter.Should().NotBeNull().And.NotBe(vault);
            resolver.TryLookupSymbolicName("vault0").Should().Be(vault);
            resolver.IsResourceIdentifier(vault!).Should().BeTrue();
            resolver.TryRequestName(NameType.Output, vault!).Should().Be(vault);
        }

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
        // punctuation is part of a name
        [DataRow("[concat('a-', parameters('name'))]", "[concat('a_', parameters('name'))]")]
        [DataRow("[format('id{0,5}x', parameters('n'))]", "[format('id{0,-5}x', parameters('n'))]")]
        [DataRow("[format('id{0:D3}', add(parameters('n'), 1))]", "[format('id{0:D3}', add(parameters('n'), -1))]")]
        [DataRow("[format('id{0:D3}', '7')]", "[format('id{0:D3}', 7)]")]
        // other functions can tell an integer or an array from its text
        [DataRow("[format('id{0:D3}', concat(length(format('{0}', parameters('items')))))]", "[format('id{0:D3}', concat(length(parameters('items'))))]")]
        [DataRow("[format('id{0}', length(format('{0}', parameters('items'))))]", "[format('id{0}', length(parameters('items')))]")]
        [DataRow("[format('id{0}', length(format('{0}', parameters('items'))))]", "[format('id{0}', length(concat(parameters('items'))))]")]
        [DataRow("[format('id{0}', length(format('{0}{1}', parameters('a'), parameters('b'))))]", "[format('id{0}', length(concat(parameters('a'), parameters('b'))))]")]
        [DataRow("[format('id{0}', length(concat(format('{0}', parameters('a')), format('{0}', parameters('b')))))]", "[format('id{0}', length(concat(parameters('a'), parameters('b'))))]")]
        [DataRow("[format('id{0}', equals(format('{0}', parameters('n')), '7'))]", "[format('id{0}', equals(parameters('n'), '7'))]")]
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
        [DataRow("[concat('id', uniqueString(format('{0}{1}', parameters('name'), parameters('n'))))]", "[concat('id', uniqueString(concat(parameters('name'), parameters('n'))))]")]
        [DataRow("[concat('id', if(parameters('b'), format('{0}{1}', parameters('name'), parameters('n')), ''))]", "[concat('id', if(parameters('b'), concat(parameters('name'), parameters('n')), ''))]")]
        [DataRow("[concat('id', length(format('{0}-{1}', parameters('name'), parameters('n'))))]", "[concat('id', length(concat(parameters('name'), '-', parameters('n'))))]")]
        [DataRow("[format('id{0:D3}', format('a{0}', format('{0}', parameters('n'))))]", "[format('id{0:D3}', concat('a', parameters('n')))]")]
        [DataRow("[format('id{0:D3}', format('{0}', format('{0:D2}', parameters('n'))))]", "[format('id{0:D3}', format('{0:D2}', parameters('n')))]")]
        public void TryLookupResourceName_finds_a_resource_if_its_name_is_written_in_another_way(string name, string sameName)
        {
            var resolver = new UniqueNamingResolver();
            const string typeString = "Microsoft.Storage/storageAccounts";

            var assigned = resolver.TryRequestResourceName(typeString, ExpressionHelpers.ParseExpression(name));
            assigned.Should().NotBeNull();
            resolver.TryLookupResourceName(typeString, ExpressionHelpers.ParseExpression(sameName)).Should().Be(assigned);
        }

        [TestMethod]
        [DataRow("[concat(parameters('parent'), '/child')]", "child", true)]
        [DataRow("[concat(parameters('parent'), '/', parameters('child'))]", "[parameters('child')]", true)]
        [DataRow("[format('id{0,5}x', parameters('n'))]", "[format('id{0,5}x', parameters('n'))]", true)]
        [DataRow("[format('id{0,5}x', parameters('n'))]", "[format('id{0,-5}x', parameters('n'))]", false)]
        [DataRow("parent/child", "child", true)]
        [DataRow("child", "child", true)]
        [DataRow("[parameters('child')]", "[parameters('child')]", true)]
        [DataRow("a-b", "a_b", false)]
        [DataRow("[concat(parameters('parent'), '/grandchild')]", "child", false)]
        [DataRow("grandchild", "child", false)]
        [DataRow("my_child", "child", false)]
        [DataRow("[concat(parameters('parent'), '/my-child')]", "child", false)]
        [DataRow("[concat('my-', parameters('child'))]", "[parameters('child')]", false)]
        [DataRow("[toLower(parameters('child'))]", "[parameters('child')]", false)]
        public void TryLookupResourceName_without_a_type_compares_the_end_of_the_name(string name, string otherName, bool isMatch)
        {
            var resolver = new UniqueNamingResolver();

            var assigned = resolver.TryRequestResourceName("Microsoft.Storage/storageAccounts", ExpressionHelpers.ParseExpression(name));
            assigned.Should().NotBeNull();
            resolver.TryLookupResourceName(null, ExpressionHelpers.ParseExpression(otherName)).Should().Be(isMatch ? assigned : null);
        }
    }
}
