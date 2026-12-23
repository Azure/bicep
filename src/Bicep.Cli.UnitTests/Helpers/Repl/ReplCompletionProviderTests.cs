// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Cli.Helpers.Repl;
using Bicep.Cli.Services;
using Bicep.Core.UnitTests;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Cli.UnitTests.Helpers.Repl;

[TestClass]
public class ReplCompletionProviderTests
{
    private static ReplEnvironment CreateSession(params string[] inputs)
    {
        var environment = ServiceBuilder.Create(x => x.AddSingleton<ReplEnvironment>()).Construct<ReplEnvironment>();
        foreach (var input in inputs)
        {
            environment.EvaluateInput(input).AnnotatedDiagnostics.Should().BeEmpty();
        }

        return environment;
    }

    private static ReplEnvironment CreateSampleSession() => CreateSession(
        "type personType = {\n  name: string\n  address: { city: string }?\n}",
        "var person = {\n  name: 'Alice'\n  nested: { value: 1 }\n  'not-an-identifier': 2\n}",
        "var people = [person]",
        "func personName(p personType) string => p.name");

    [TestMethod]
    // Expressions
    [DataRow("perso", "person,personName")]
    [DataRow("var x = perso", "person,personName")]
    [DataRow("concat(perso", "person,personName")]
    [DataRow("var x = {\n  a: [\n    perso", "person,personName")]
    [DataRow("true ? perso", "person,personName")]
    [DataRow("'${perso", "person,personName")]
    [DataRow("$'''${perso", "person,personName")]
    [DataRow("'${person.name} and ${perso", "person,personName")]
    [DataRow("PERSO", "person,personName")]
    [DataRow("parseC", "parseCidr")]
    [DataRow("var x = tru", "true")]
    // Locals
    [DataRow("map(people, item => ite", "item,items")]
    [DataRow("map(people, item => item.", "name,nested")]
    [DataRow("func f(first string) string => fir", "first")]
    // Members
    [DataRow("person.", "name,nested")]
    [DataRow("person.nested.", "value")]
    [DataRow("person.?ne", "nested")]
    [DataRow("people[0].na", "name")]
    [DataRow("func f(p personType) string => p.address.", "city")]
    [DataRow("sys.parseC", "parseCidr")]
    [DataRow("sys.obje", "objectKeys")]
    // Types
    [DataRow("type x = perso", "personType")]
    [DataRow("var x perso", "personType")]
    [DataRow("func f(p perso", "personType")]
    [DataRow("func f(p string) stri", "string")]
    [DataRow("type x = personType.na", "name")]
    // Statement keywords and console commands
    [DataRow("fun", "func")]
    [DataRow("var x = fun", "")]
    [DataRow("exi", "exit")]
    [DataRow("var x = exi", "")]
    public void GetCompletions_suggests_names_expected_at_the_cursor(string input, string expected)
    {
        CreateSampleSession().GetCompletions(input).Candidates.Should().Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    [TestMethod]
    [DataRow("'perso")]
    [DataRow("'''\nperso")]
    [DataRow("'''${perso")]
    [DataRow("// perso")]
    [DataRow("/* perso")]
    [DataRow("var perso")]
    [DataRow("var x = { perso")]
    [DataRow("person perso")]
    [DataRow("person ")]
    [DataRow("12")]
    [DataRow("unknown.")]
    [DataRow("var x = personType.")]
    public void GetCompletions_suggests_nothing_where_no_name_is_expected(string input)
    {
        CreateSampleSession().GetCompletions(input).Candidates.Should().BeEmpty();
    }

    [TestMethod]
    [DataRow("var fooOne = foo", "fooTwo")]
    [DataRow("var FooOne = foo", "fooTwo")]
    [DataRow("var fooOne = fooOne.", "")]
    public void GetCompletions_excludes_the_declaration_being_replaced(string input, string expected)
    {
        CreateSession("var fooOne = { name: 1 }", "var fooTwo = 2").GetCompletions(input).Candidates.Should().Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    [TestMethod]
    public void GetCompletions_excludes_properties_that_need_brackets()
    {
        CreateSession("var flags = { 'true': 1, 'null': 2, other: 3 }").GetCompletions("flags.").Candidates.Should().Equal("other");
    }

    [TestMethod]
    [DataRow("var x = petType.")]
    [DataRow("type x = petType.")]
    public void GetCompletions_excludes_members_of_union_types(string input)
    {
        CreateSession("type petType = { kind: 'dog', name: 'Spot' } | { kind: 'cat', name: 'Kitty' }").GetCompletions(input).Candidates.Should().BeEmpty();
    }

    [TestMethod]
    public void GetCompletions_suggests_members_of_nullable_types()
    {
        CreateSession("type nullableType = { name: string }?").GetCompletions("type x = nullableType.").Candidates.Should().Equal("name");
    }

    [TestMethod]
    public void GetCompletions_excludes_functions_hidden_by_a_declaration()
    {
        var environment = CreateSession("type length = string");

        environment.GetCompletions("var n = leng").Candidates.Should().BeEmpty();
        environment.GetCompletions("var n = sys.leng").Candidates.Should().Equal("length");
    }

    [TestMethod]
    public void GetCompletions_does_not_change_the_session()
    {
        var environment = CreateSession("var foo = 1");

        environment.GetCompletions("var bar = fo");

        environment.GetCompletions("ba").Candidates.Should().NotContain("bar");
        environment.TryGetHistory(backwards: true).Should().Be("var foo = 1");
    }
}
