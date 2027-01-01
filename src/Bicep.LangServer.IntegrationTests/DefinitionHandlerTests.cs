// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using Bicep.Core;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Navigation;
using Bicep.Core.Parsing;
using Bicep.Core.Samples;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.Text;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.FileSystem;
using Bicep.Core.UnitTests.Mock.Artifacts.Catalog.Brm;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using Bicep.IO.InMemory;
using Bicep.LangServer.IntegrationTests.Extensions;
using Bicep.LangServer.IntegrationTests.Helpers;
using Bicep.LanguageServer.Extensions;
using Bicep.LanguageServer.Features.Custom.ModuleRestore;
using Bicep.LanguageServer.Utils;
using Bicep.Testing.IO;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace Bicep.LangServer.IntegrationTests
{
    [TestClass]
    public class DefinitionHandlerTests
    {
        [NotNull]
        public TestContext? TestContext { get; set; }

        private static readonly SharedLanguageHelperManager DefaultServer = new();

        [ClassInitialize]
        public static void ClassInitialize(TestContext testContext)
        {
            DefaultServer.Initialize(async () => await MultiFileLanguageServerHelper.StartLanguageServer(testContext));
        }

        [ClassCleanup]
        public static async Task ClassCleanup()
        {
            await DefaultServer.DisposeAsync();
        }

        [TestMethod]
        [DynamicData(nameof(GetData), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        public async Task GoToDefinitionRequestOnValidSymbolReferenceShouldReturnLocationOfDeclaredSymbol(DataSet dataSet)
        {
            var (compilation, _, fileUri) = await dataSet.SetupPrerequisitesAndCreateCompilation(TestContext);
            var uri = DocumentUri.From(fileUri);
            var helper = await DefaultServer.GetAsync();
            await helper.OpenFileOnceAsync(TestContext, dataSet.Bicep, uri);

            var symbolTable = compilation.ReconstructSymbolTable();
            var lineStarts = compilation.SourceFileGrouping.EntryPoint.LineStarts;

            // filter out symbols that don't have locations as well as locals with invalid identifiers
            // (locals are special because their full span is the same as the identifier span,
            // which makes it impossible to go to definition on a local with invalid identifiers)
            var declaredSymbolBindings = symbolTable
                .Where(pair => pair.Value is DeclaredSymbol && (pair.Value is not LocalVariableSymbol local || local.NameSource.IsValid))
                .Select(pair => new KeyValuePair<SyntaxBase, DeclaredSymbol>(pair.Key, (DeclaredSymbol)pair.Value));

            foreach (var (syntax, symbol) in declaredSymbolBindings)
            {
                var response = await helper.Client.RequestDefinition(new DefinitionParams
                {
                    TextDocument = new TextDocumentIdentifier(uri),
                    Position = IntegrationTestHelper.GetPosition(lineStarts, syntax)
                });

                var link = ValidateDefinitionResponse(response!);

                if (symbol is not ImportedSymbol and not WildcardImportSymbol)
                {
                    // document should match the requested document
                    link.TargetUri.Should().Be(uri);

                    // target range should be the whole span of the symbol
                    link.TargetRange.Should().Be(symbol.DeclaringSyntax.Span.ToRange(lineStarts));

                    // selection range should be the span of the identifier of the symbol
                    link.TargetSelectionRange.Should().Be(symbol.NameSource.Span.ToRange(lineStarts));
                }

                if (syntax is ParameterDeclarationSyntax parameterSyntax)
                {
                    // we only underline the key of the param declaration syntax
                    link.OriginSelectionRange.Should().Be(parameterSyntax.Name.ToRange(lineStarts));
                }
                else if (syntax is ITopLevelNamedDeclarationSyntax namedSyntax)
                {
                    // Instead of underlining everything, we only underline the resource name
                    link.OriginSelectionRange.Should().Be(namedSyntax.Name.ToRange(lineStarts));
                }
                else
                {
                    // origin selection range should be the span of the syntax node that references the symbol
                    link.OriginSelectionRange.Should().Be(syntax.ToRange(lineStarts));
                }
            }
        }

        [TestMethod]
        [DynamicData(nameof(GetData), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        public async Task GoToDefinitionRequestOnUnsupportedOrInvalidSyntaxNodeShouldReturnEmptyResponse(DataSet dataSet)
        {
            var uri = DocumentUri.From($"/{dataSet.Name}");

            //using var helper = await LanguageServerHelper.StartServerWithTextAsync(this.TestContext, dataSet.Bicep, uri);
            var helper = await DefaultServer.GetAsync();
            await helper.OpenFileOnceAsync(TestContext, dataSet.Bicep, uri);

            var (compilation, _, _) = await dataSet.SetupPrerequisitesAndCreateCompilation(TestContext);
            var symbolTable = compilation.ReconstructSymbolTable();
            var lineStarts = compilation.SourceFileGrouping.EntryPoint.LineStarts;

            var undeclaredSymbolBindings = symbolTable.Where(pair => pair.Value is not DeclaredSymbol and not PropertySymbol);

            foreach (var (syntax, _) in undeclaredSymbolBindings)
            {
                var response = await helper.Client.RequestDefinition(new DefinitionParams
                {
                    TextDocument = new TextDocumentIdentifier(uri),
                    Position = IntegrationTestHelper.GetPosition(lineStarts, syntax)
                });

                using (new AssertionScope().WithVisualCursor(compilation.SourceFileGrouping.EntryPoint, syntax.Span))
                {
                    // go to definition on a symbol that isn't declared by the user (like error or function symbol)
                    // should produce an empty response
                    response.Should().BeEmpty();
                }
            }
        }

        [TestMethod]
        [DynamicData(nameof(GetData), DynamicDataDisplayNameDeclaringType = typeof(DataSet), DynamicDataDisplayName = nameof(DataSet.GetDisplayName))]
        public async Task GoToDefinitionOnUnboundSyntaxNodeShouldReturnEmptyResponse(DataSet dataSet)
        {
            // local function
            bool IsUnboundNode(IDictionary<SyntaxBase, Symbol> dictionary, SyntaxBase syntax) => dictionary.ContainsKey(syntax) == false && !(syntax is Token);

            var (compilation, _, fileUri) = await dataSet.SetupPrerequisitesAndCreateCompilation(TestContext);
            var uri = DocumentUri.From(fileUri);

            var helper = await DefaultServer.GetAsync();
            await helper.OpenFileOnceAsync(TestContext, dataSet.Bicep, uri);

            var symbolTable = compilation.ReconstructSymbolTable();
            var lineStarts = compilation.SourceFileGrouping.EntryPoint.LineStarts;

            var unboundNodes = SyntaxAggregator.Aggregate(
                source: compilation.SourceFileGrouping.EntryPoint.ProgramSyntax,
                seed: new List<SyntaxBase>(),
                function: (accumulated, syntax) =>
                {
                    if (IsUnboundNode(symbolTable, syntax) && !(syntax is ProgramSyntax))
                    {
                        // only collect unbound nodes non-program nodes
                        accumulated.Add(syntax);
                    }

                    return accumulated;
                },
                resultSelector: accumulated => accumulated,
                // visit children only if current node is not bound
                continuationFunction: (accumulated, syntax) => IsUnboundNode(symbolTable, syntax));

            for (int i = 0; i < unboundNodes.Count(); i++)
            {
                var syntax = unboundNodes[i];
                if (ValidUnboundNode(unboundNodes, i))
                {
                    continue;
                }
                var response = await helper.Client.RequestDefinition(new DefinitionParams
                {
                    TextDocument = new TextDocumentIdentifier(uri),
                    Position = IntegrationTestHelper.GetPosition(lineStarts, syntax)
                });

                // go to definition on a syntax node that isn't bound to a symbol should produce an empty response
                response.Should().BeEmpty();
            }
        }

        [TestMethod]
        public async Task Goto_definition_follows_local_type_properties()
        {
            var text = """
                type Person = {
                  name: Name
                }
                type Name = {
                  value: string
                }
                param person Person = {
                  na|me: { val|ue: 'Alice' }
                }
                output result string = person.na|me.val|ue
                """;

            await RunDefinitionScenarioTest(TestContext, text, '|', results => results.Should().SatisfyRespectively(
                x => CheckPropertyDefinition(x, 1, 4),
                x => CheckPropertyDefinition(x, 4, 5),
                x => CheckPropertyDefinition(x, 1, 4),
                x => CheckPropertyDefinition(x, 4, 5)));
        }

        [TestMethod]
        public async Task Goto_definition_does_not_apply_output_type_to_function_arguments()
        {
            var text = """
                type Person = {
                  name: string
                }
                output person Person = union({ na|me: 'Alice' }, {})
                """;

            await RunDefinitionScenarioTest(TestContext, text, '|', results => results.Should().ContainSingle().Which.Should().BeEmpty());
        }

        [TestMethod]
        public async Task Goto_definition_follows_recursive_properties_but_stops_at_circular_aliases()
        {
            var text = """
                type Node = {
                  name: string
                  child: Node?
                }
                param root Node
                output leaf string = root.child!.child!.na|me

                type A = B
                type B = A
                param invalid A = { na|me: 'Alice' }
                """;

            await RunDefinitionScenarioTest(TestContext, text, '|', results => results.Should().SatisfyRespectively(
                x => CheckPropertyDefinition(x, 1, 4),
                x => x.Should().BeEmpty()));
        }

        [TestMethod]
        public async Task Goto_definition_selects_the_discriminated_variant_for_object_keys()
        {
            var text = """
                type Cat = {
                  kind: 'cat'
                  name: string
                }
                type Dog = {
                  kind: 'dog'
                  name: string
                }
                @discriminator('kind')
                type Pet = Cat | Dog
                param pets Pet[] = [
                  { kind: 'dog', na^me: 'Fido' }
                  { ki^nd: 'cat', na^me: 'Milo' }
                ]
                """;

            await RunDefinitionScenarioTest(TestContext, text, '^', results => results.Should().SatisfyRespectively(
                x => CheckPropertyDefinition(x, 6, 4),
                x => CheckPropertyDefinition(x, 1, 4),
                x => CheckPropertyDefinition(x, 2, 4)));
        }

        [TestMethod]
        public async Task Goto_definition_follows_properties_shared_by_union_variants()
        {
            var text = """
                type CatOwner = { name: string }
                type DogOwner = { name: string }
                @discriminator('kind')
                type Pet = { kind: 'cat', owner: CatOwner } | { kind: 'dog', owner: DogOwner }
                param pet Pet
                output name string = pet.owner.na^me
                """;

            await RunDefinitionScenarioTest(TestContext, text, '^', results => results.Should().ContainSingle().Which
                .Select(link => link.LocationLink!.TargetSelectionRange.Start.Line).Should().BeEquivalentTo([0, 1]));
        }

        [TestMethod]
        public async Task Goto_definition_returns_all_matching_properties_for_unknown_variant()
        {
            var text = """
                @discriminator('kind')
                type Pet = {
                  kind: 'cat'
                  name: string
                } | {
                  kind: 'dog'
                  name: string
                }
                param pet Pet
                output name string = pet.na^me
                output kind string = pet.ki^nd
                """;

            await RunDefinitionScenarioTest(TestContext, text, '^', results => results.Should().SatisfyRespectively(
                x => x.Select(link => link.LocationLink!.TargetSelectionRange.Start.Line).Should().BeEquivalentTo([3, 6]),
                x => x.Select(link => link.LocationLink!.TargetSelectionRange.Start.Line).Should().BeEquivalentTo([2, 5])));
        }

        [TestMethod]
        public async Task Goto_definition_follows_nullable_array_item_types()
        {
            var text = """
                type Person = {
                  name: string
                }
                type People = Person[]?
                param people People
                output first string = people![0].na|me
                output others People = [
                  { na|me: 'Alice' }
                ]
                """;

            await RunDefinitionScenarioTest(TestContext, text, '|', results => results.Should().SatisfyRespectively(
                x => CheckPropertyDefinition(x, 1, 4),
                x => CheckPropertyDefinition(x, 1, 4)));
        }

        [TestMethod]
        [DataRow("param p Person!\noutput o string = p.na~me", 1)]
        [DataRow("param p Person\noutput o string = p['name'].val~ue", 4)]
        [DataRow("param p Person\noutput o object = p['na~me']", 1)]
        [DataRow("param p Person = {\n  'na~me': { value: '' }\n}", 1)]
        [DataRow("param v Person.na~me", 1)]
        [DataRow("param v Person.name\noutput o string = v.val~ue", 4)]
        [DataRow("param d { *: Person }\noutput o object = d.foo.na~me", 1)]
        [DataRow("param d {\n  *: Person\n}\noutput o object = d.fo~o", 7)]
        [DataRow("param c bool\nparam p Person = c ? { name: { value: '' } } : { na~me: { value: '' } }", 1)]
        [DataRow("output o Person[] = [for i in range(0, 2): { na~me: { value: '' } }]", 1)]
        [DataRow("param ps (Person?)[] = [{ na~me: { value: '' } }]", 1)]
        [DataRow("param ps Person[]\noutput o array = [for p in ps: p.na~me]", 1)]
        [DataRow("param ps Person[]\noutput o array = [for (p, i) in ps: p.name.val~ue]", 4)]
        [DataRow("param ps Person[]\noutput o array = [for (p, i) in ps: i.na~me]")]
        [DataRow("param gs { members: Person[] }[]\noutput o array = [for g in gs: map(g.members, m => g.members[0].na~me)]", 1)]
        [DataRow("type T = [Name, Person]\nparam v T[1]\noutput o object = v.na~me", 1)]
        [DataRow("type D = { *: Person }\nparam v D.*\noutput o object = v.na~me", 1)]
        [DataRow("type L = Person[]\nparam v L[*]\noutput o object = v.na~me", 1)]
        [DataRow("param t [Name, Person]\noutput o object = t[1].na~me", 1)]
        [DataRow("param t [Name, Person]\noutput o object = t[^1].na~me", 1)]
        [DataRow("param t [Name, Person] = [{ value: '' }, { na~me: { value: '' } }]", 1)]
        [DataRow("param ps Person[]\noutput o array = map(ps, p => p.na~me)", 1)]
        [DataRow("param ps Person[]\noutput o array = map(filter(ps, p => true), p => p.na~me)", 1)]
        [DataRow("param p Person\nvar v = p\noutput o object = v.na~me", 1)]
        [DataRow("param p Person\nvar v = { a: p }\noutput o object = v.a.na~me", 1)]
        [DataRow("func f() Person => { name: { value: '' } }\noutput o object = f().na~me", 1)]
        [DataRow("func f(p Person) string => p.name.value\noutput o string = f({ na~me: { value: '' } })", 1)]
        [DataRow("var v Person = { na~me: { value: '' } }", 1)]
        [DataRow("func f(p Person) string => p.name.val~ue", 4)]
        [DataRow("func f() Person => { na~me: { value: '' } }", 1)]
        [DataRow("@metadata({ na~me: '' })\nparam p Person")]
        public async Task Goto_definition_finds_type_properties_from_any_typed_position(string usage, params int[] expectedLines)
        {
            var text = """
                type Person = {
                  name: Name
                }
                type Name = {
                  value: string
                }

                """ + usage;

            await RunDefinitionScenarioTest(TestContext, text, '~', results => results.Should().ContainSingle().Which
                .Select(link => link.LocationLink!.TargetSelectionRange.Start.Line).Should().Equal(expectedLines));
        }

        [TestMethod]
        [DataRow("module m 'mod.bicep' = { params: { config: { name: '' } } }\noutput o string = m.outputs.identity.princ|ipalId", 1)]
        [DataRow("module m 'mod.bicep' = { params: { config: { name: '' } } }\noutput o string? = m.outputs.identity.?resou|rceId", 2)]
        [DataRow("module m 'mod.bicep' = [for i in range(0, 2): { params: { config: { name: '' } } }]\noutput o string = m[0].outputs.identity.princ|ipalId", 1)]
        [DataRow("module m 'mod.bicep' = { params: { config: { na|me: '' } } }", 5)]
        [DataRow("module m 'mod.bicep' = if (true) { params: { config: { na|me: '' } } }", 5)]
        [DataRow("module m 'mod.bicep' = [for i in range(0, 2): { params: { config: { na|me: '' } } }]", 5)]
        public async Task Goto_definition_follows_type_properties_of_module_params_and_outputs(string text, int expectedLine)
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);
            await helper.OpenFile("/mod.bicep", """
                type Identity = {
                  principalId: string
                  resourceId: string?
                }
                param config {
                  name: string
                }
                output identity Identity = { principalId: config.name }
                """);
            var (contents, cursors) = ParserHelper.GetFileWithCursors(text);

            var link = await (await helper.OpenFile("/main.bicep", contents)).GotoDefinition(cursors[0]);

            link.TargetUri.Path.Should().Be("/mod.bicep");
            link.TargetSelectionRange.Start.Line.Should().Be(expectedLine);
        }

        [TestMethod]
        public async Task Goto_definition_handles_long_chains_of_index_accesses()
        {
            var text = $$"""
                type Node = {
                  child: Node?
                }
                param node Node
                output o object = node{{string.Concat(Enumerable.Repeat("['child']!", 40))}}.chi|ld!
                """;

            await RunDefinitionScenarioTest(TestContext, text, '|', results => CheckPropertyDefinition(results.Should().ContainSingle().Which, 1, 5));
        }

        [TestMethod]
        public async Task Goto_definition_follows_type_properties_from_parameters_file()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);
            await helper.OpenFile("/main.bicep", """
                param person {
                  name: string
                }
                """);
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                using 'main.bicep'
                param person = { na|me: 'Alice' }
                """);

            var link = await (await helper.OpenFile("/main.bicepparam", contents)).GotoDefinition(cursors[0]);

            link.TargetUri.Path.Should().Be("/main.bicep");
            link.TargetSelectionRange.Start.Line.Should().Be(1);
        }

        [TestMethod]
        [DataRow("param pet Pet? = { kind: 'dog', na^me: '' }")]
        [DataRow("output pet Pet? = { kind: 'dog', na^me: '' }")]
        public async Task Goto_definition_selects_the_discriminated_variant_for_nullable_unions(string usage)
        {
            var text = """
                @discriminator('kind')
                type Pet = {
                  kind: 'cat'
                  name: string
                } | {
                  kind: 'dog'
                  name: string
                }

                """ + usage;

            await RunDefinitionScenarioTest(TestContext, text, '^', results => CheckPropertyDefinition(results.Should().ContainSingle().Which, 6, 4));
        }

        private static void CheckPropertyDefinition(LocationOrLocationLinks results, int line, int length)
        {
            var link = results.Should().ContainSingle().Which.LocationLink!;
            link.TargetUri.Path.Should().EndWith("main.bicep");
            link.TargetSelectionRange.Should().Be(new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(line, 2, line, 2 + length));
        }

        [TestMethod]
        public async Task GoToDefinitionOnInvalidModuleShouldNotThrow()
        {
            var text = @"
module appPlanDeploy 'fake:fa|ke' = {
  name: 'planDeploy'
  scope: rg
  params: {
    namePrefix: 'hello'
  }
}

module appPlanDeploy2 'wrong|.bicep' = {
  name: 'planDeploy'
  scope: rg
  params: {
    namePrefix: 'hello'
  }
}
";
            await RunDefinitionScenarioTest(TestContext, text, '|', results => results.Should().SatisfyRespectively(
                x => x.Should().BeEmpty(),
                x => x.Should().BeEmpty()));
        }

        [TestMethod]
        [DataRow("loadTextContent")]
        [DataRow("loadFileAsBase64")]
        [DataRow("loadJsonContent")]
        public async Task GoToDefinition_onLoadFunctionArgument_shouldNotThrow(string functionCall)
        {
            var text = $"var file = {functionCall}('file.j|son')";
            var files = new[] { ("file.json", "{\"test\":1235}") };
            await RunDefinitionScenarioTestWithFiles(TestContext, text, '|',
                results => results.Should().SatisfyRespectively(
                    x => x.Should().NotBeEmpty().And.Subject.ElementAt(0).LocationLink!.TargetUri.Path.Should().EndWith("file.json")),
            files);
        }

        [TestMethod]
        public async Task Goto_definition_works_with_using_statement()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursor) = ParserHelper.GetFileWithSingleCursor(@"
using 'main.bi|cep'
");
            var (bicepContents, bicepCursors) = ParserHelper.GetFileWithCursors(@"||
var foo = 'foo'
");

            await helper.OpenFile("/main.bicep", bicepContents);
            var file = await helper.OpenFile("/main.bicepparam", contents);

            var response = await file.GotoDefinition(cursor);

            var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(bicepContents), bicepCursors[0], bicepCursors[1]);
            response.TargetUri.Path.Should().Be("/main.bicep");
            response.TargetRange.Should().Be(expectedRange);
        }

        [TestMethod]
        public async Task Goto_definition_works_with_param_assignment_statements()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursor) = ParserHelper.GetFileWithSingleCursor(@"
using 'main.bicep'

param f|oo = 'foo'
");
            var (bicepContents, bicepCursors) = ParserHelper.GetFileWithCursors(@"
@description('foo param')
param |foo| string
");
            await helper.OpenFile("/main.bicep", bicepContents);
            var file = await helper.OpenFile("/main.bicepparam", contents);

            var response = await file.GotoDefinition(cursor);

            var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(bicepContents), bicepCursors[0], bicepCursors[1]);
            response.TargetUri.Path.Should().Be("/main.bicep");
            response.TargetRange.Should().Be(expectedRange);
        }

        [TestMethod]
        public async Task Goto_definition_works_with_import_statement()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursor) = ParserHelper.GetFileWithSingleCursor("""
                import * as mod from 'mod.bi|cep'
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors("""
                ||@export()
                type foo = string
                """);

            await helper.OpenFile("/mod.bicep", moduleContents);
            var file = await helper.OpenFile("/main.bicep", contents);

            var response = await file.GotoDefinition(cursor);

            var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
            response.TargetUri.Path.Should().Be("/mod.bicep");
            response.TargetRange.Should().Be(expectedRange);
        }

        [TestMethod]
        public async Task Goto_definition_works_with_wildcard_import_statements()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import *| |a|s| |m|o|d from 'mod.bicep'
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors("""
                ||@export()
                type foo = string
                """);

            await helper.OpenFile("/mod.bicep", moduleContents);
            var file = await helper.OpenFile("/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/mod.bicep");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_wildcard_import_references()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import * as mod from 'mod.bicep'

                param foo m|o|d.foo
                """);
            var (_, targetRangeCursors) = ParserHelper.GetFileWithCursors("""
                import |* as mod| from 'mod.bicep'

                param foo mod.foo
                """);

            var file = await helper.OpenFile("/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(contents), targetRangeCursors[0], targetRangeCursors[1]);
                response.TargetUri.Path.Should().Be("/main.bicep");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        [DataRow("{ Person as P }", "P")]
        [DataRow("* as types", "types.Person")]
        public async Task Goto_definition_follows_imported_type_properties(string import, string type)
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);
            var (source, target) = ParserHelper.GetFileWithCursors("""
                type Name = {
                  |value|: string
                }
                @export()
                type Person = { name: Name }
                """);
            var (contents, cursors) = ParserHelper.GetFileWithCursors($$"""
                import {{import}} from './types.bicep'
                param person {{type}} = {
                  name: { val|ue: 'Alice' }
                }
                output result string = person.name.val|ue
                """);

            await helper.OpenFile("/types.bicep", source);
            var file = await helper.OpenFile("/main.bicep", contents);
            foreach (var cursor in cursors)
            {
                var link = await file.GotoDefinition(cursor);
                link.TargetUri.Path.Should().Be("/types.bicep");
                link.TargetSelectionRange.Should().Be(PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(source), target[0], target[1]));
            }
        }

        [TestMethod]
        public async Task Goto_definition_follows_imported_types_in_registry_source()
        {
            const string reference = "br:mockregistry.io/test/types:v1";
            var (source, target) = ParserHelper.GetFileWithCursors("""
                @export()
                type |Person| = {
                  name: string
                }
                """);
            var factory = await RegistryHelper.CreateMockRegistryClientWithPublishedModulesAsync(
                BicepTestConstants.FileSystem, [new(reference, source, WithSource: true)]);
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services =>
            {
                services.WithArtifactCache(FileHelper.GetCacheRootDirectory(TestContext))
                    .WithContainerRegistryClientFactory(factory)
                    .AddSingleton<IModuleRestoreScheduler, ModuleRestoreScheduler>();
                services.AddHttpClient<IBrmIndexHttpClient, MockBrmIndexHttpClient>();
            });
            var (contents, cursors) = ParserHelper.GetFileWithCursors($$"""
                import { Person } from '{{reference}}'
                param person Per|son
                """);
            var uri = new Uri("file:///main.bicep");
            var file = await new ServerRequestHelper(TestContext, server).OpenFile(uri, contents);
            await server.WaitForDiagnostics(uri);

            var declaration = await file.GotoDefinition(cursors[0]);
            declaration.TargetUri.Scheme.Should().Be("bicep-extsrc");
            declaration.TargetSelectionRange.Should().Be(PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(source), target[0], target[1]));
        }

        [TestMethod]
        public async Task Goto_definition_works_with_wildcard_import_property_references()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import * as mod from 'mod.bicep'

                param foo mod.f|o|o
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors("""
                @export()
                type bar = int

                @export()
                type |foo| = string
                """);

            await helper.OpenFile("/mod.bicep", moduleContents);
            var file = await helper.OpenFile("/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/mod.bicep");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_cherrypick_import_statements_and_references()
        {
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext);
            var helper = new ServerRequestHelper(TestContext, server);

            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import {f|o|o| |a|s| |f|i|z|z} from 'mod.bicep'

                param foo f|i|z|z
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors("""
                @export()
                type bar = int

                @export()
                type |foo| = string
                """);

            await helper.OpenFile("/mod.bicep", moduleContents);
            var file = await helper.OpenFile("/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/mod.bicep");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_wildcard_arm_import_property_references()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import * as mod from 'mod.json'

                param foo mod.f|o|o
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "languageVersion": "2.0",
                    "definitions": {
                        "foo": {||
                            "metadata": {
                                "{{LanguageConstants.MetadataExportedPropertyName}}": true
                            },
                            "type": "array",
                            "items": {
                                "$ref": "#/definitions/bar"
                            }
                        },
                        "bar": {
                            "type": "string"
                        }
                    },
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services
                .WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_cherrypick_arm_type_import_statements_and_references()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import {f|o|o| |a|s| |f|i|z|z} from 'mod.json'

                param foo f|i|z|z
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "languageVersion": "2.0",
                    "definitions": {
                        "foo": {||
                            "metadata": {
                                "{{LanguageConstants.MetadataExportedPropertyName}}": true
                            },
                            "type": "array",
                            "items": {
                                "$ref": "#/definitions/bar"
                            }
                        },
                        "bar": {
                            "type": "string"
                        }
                    },
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services.WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_cherrypick_arm_variable_import_statements_and_references()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import {f|o|o| |a|s| |f|i|z|z} from 'mod.json'

                var foo = f|i|z|z
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "metadata": {
                        "{{LanguageConstants.TemplateMetadataExportedVariablesName}}": [
                            {
                                "name": "foo"
                            }
                        ]
                    },
                    "variables": {
                        "foo": "foo"||
                    },
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services.WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_cherrypick_arm_copy_variable_import_statements_and_references()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import {f|o|o| |a|s| |f|i|z|z} from 'mod.json'

                var foo = f|i|z|z
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "metadata": {
                        "{{LanguageConstants.TemplateMetadataExportedVariablesName}}": [
                            {
                                "name": "foo"
                            }
                        ]
                    },
                    "variables": {
                        "copy": [
                            {||
                                "name": "foo",
                                "count": 1,
                                "input": "foo"
                            }
                        ]
                    },
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services.WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_wildcard_property_references_for_arm_copy_variables()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import * as mod from 'mod.json'

                var foo = mod.f|o|o
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "metadata": {
                        "{{LanguageConstants.TemplateMetadataExportedVariablesName}}": [
                            {
                                "name": "foo"
                            }
                        ]
                    },
                    "variables": {
                        "copy": [
                            {||
                                "name": "foo",
                                "count": 1,
                                "input": "foo"
                            }
                        ]
                    },
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services.WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_cherrypick_arm_function_import_statements_and_references()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import {f|o|o| |a|s| |f|i|z|z} from 'mod.json'

                var foo = f|i|z|z()
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "functions": [
                        {
                            "namespace": "{{EmitConstants.UserDefinedFunctionsNamespace}}",
                            "members": {
                                "foo": {||
                                    "parameters": [],
                                    "output": {
                                        "type": "string",
                                        "value": "foo"
                                    },
                                    "metadata": {
                                        "{{LanguageConstants.MetadataExportedPropertyName}}": true
                                    }
                                }
                            }
                        }
                    ],
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services.WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        [TestMethod]
        public async Task Goto_definition_works_with_arm_wildcard_instance_function_invocation()
        {
            var (contents, cursors) = ParserHelper.GetFileWithCursors("""
                import * as mod from 'mod.json'

                var foo = mod.f|o|o()
                """);
            var (moduleContents, moduleCursors) = ParserHelper.GetFileWithCursors($$"""
                {
                    "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                    "contentVersion": "1.0.0.0",
                    "functions": [
                        {
                            "namespace": "{{EmitConstants.UserDefinedFunctionsNamespace}}",
                            "members": {
                                "foo": {||
                                    "parameters": [],
                                    "output": {
                                        "type": "string",
                                        "value": "foo"
                                    },
                                    "metadata": {
                                        "{{LanguageConstants.MetadataExportedPropertyName}}": true
                                    }
                                }
                            }
                        }
                    ],
                    "resources": {}
                }
                """);

            var fileSet = InMemoryTestFileSet.Create(("mod.json", moduleContents));
            using var server = await MultiFileLanguageServerHelper.StartLanguageServer(TestContext, services => services.WithFileExplorer(fileSet.FileExplorer));
            var helper = new ServerRequestHelper(TestContext, server);

            var file = await helper.OpenFile("/path/to/main.bicep", contents);

            foreach (var cursor in cursors)
            {
                var response = await file.GotoDefinition(cursor);

                var expectedRange = PositionHelper.GetRange(TextCoordinateConverter.GetLineStarts(moduleContents), moduleCursors[0], moduleCursors[1]);
                response.TargetUri.Path.Should().Be("/path/to/mod.json");
                response.TargetRange.Should().Be(expectedRange);
            }
        }

        private static async Task RunDefinitionScenarioTest(TestContext testContext, string fileWithCursors, char cursor, Action<List<LocationOrLocationLinks>> assertAction)
        {
            var (file, cursors) = ParserHelper.GetFileWithCursors(fileWithCursors, cursor);
            var bicepFile = new LanguageClientFile($"{testContext.TestName}/{Guid.NewGuid():D}/path/to/main.bicep", file);

            var helper = await DefaultServer.GetAsync();
            await helper.OpenFileOnceAsync(testContext, file, bicepFile.Uri);

            var results = await RequestDefinitions(helper.Client, bicepFile, cursors);

            assertAction(results);
        }

        private static async Task RunDefinitionScenarioTestWithFiles(
            TestContext testContext,
            string fileWithCursors,
            char cursor,
            Action<List<LocationOrLocationLinks>> assertAction,
            IEnumerable<(string fileName, string fileBody)> additionalFiles)
        {
            var (file, cursors) = ParserHelper.GetFileWithCursors(fileWithCursors, cursor);
            var bicepFile = new LanguageClientFile($"{testContext.TestName}/path/to/main.bicep", file);

            var server = new SharedLanguageHelperManager();
            var fileResolver = new InMemoryFileResolver(additionalFiles.ToDictionary(x => new Uri($"file:///{testContext.TestName}/path/to/{x.fileName}"), x => x.fileBody));
            var fileExplorer = new FileSystemFileExplorer(fileResolver.MockFileSystem);
            server.Initialize(async () => await MultiFileLanguageServerHelper.StartLanguageServer(testContext, services => services.WithFileExplorer(fileExplorer)));

            var helper = await server.GetAsync();
            await helper.OpenFileOnceAsync(testContext, file, bicepFile.Uri);
            var results = await RequestDefinitions(helper.Client, bicepFile, cursors);

            assertAction(results);

            await server.DisposeAsync();
        }

        private static async Task<List<LocationOrLocationLinks>> RequestDefinitions(ILanguageClient client, LanguageClientFile bicepFile, IEnumerable<int> cursors)
        {
            var results = new List<LocationOrLocationLinks>();
            foreach (var cursor in cursors)
            {
                var result = await IntegrationTestHelper.WithTimeoutAsync(client.RequestDefinition(new DefinitionParams()
                {
                    TextDocument = bicepFile.Uri,
                    Position = bicepFile.GetPosition(cursor),
                }).AsTask());

                results.Add(result!);
            }

            return results;
        }

        private bool ValidUnboundNode(List<SyntaxBase> accumulated, int index)
        {
            // Module path
            if (index > 1 &&
                accumulated[index] is StringSyntax &&
                accumulated[index - 1] is IdentifierSyntax &&
                accumulated[index - 2] is ModuleDeclarationSyntax)
            {
                return true;
            }

            // import path
            if (index > 1 &&
                accumulated[index] is StringSyntax &&
                accumulated[index - 1] is CompileTimeImportFromClauseSyntax
            )
            {
                return true;
            }

            return false;
        }

        private static LocationLink ValidateDefinitionResponse(LocationOrLocationLinks response)
        {
            // go to def should produce single result in all cases
            response.Should().HaveCount(1);
            var single = response.Single();

            single.IsLocation.Should().BeFalse();
            single.IsLocationLink.Should().BeTrue();

            single.Location.Should().BeNull();
            single.LocationLink.Should().NotBeNull();

            return single.LocationLink!;
        }

        private static IEnumerable<object[]> GetData()
        {
            return DataSets.NonStressDataSets.ToDynamicTestData();
        }
    }
}
