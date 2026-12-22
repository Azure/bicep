// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.IO.Abstractions.TestingHelpers;
using System.Text;
using Bicep.Cli.Helpers.Repl;
using Bicep.Cli.Services;
using Bicep.Core.Parsing;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Cli.UnitTests.Services;

[TestClass]
public class ReplEnvironmentTests
{
    private static ReplEnvironment CreateReplEnvironment(Action<IServiceCollection>? configure = null)
        => ServiceBuilder.Create(x =>
            {
                x.AddSingleton<ReplEnvironment>();
                configure?.Invoke(x);
            })
            .Construct<ReplEnvironment>();

    [TestMethod]
    public void Var_syntax_is_highlighted()
    {
        var replEnvironment = CreateReplEnvironment();
        var output = GetHighlighted(replEnvironment, """
            var test = /*
            foo
            bar
            */
            v
            """);

        AnsiHelper.ReplaceCodes(output).Should().BeEquivalentToIgnoringNewlines("""
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray]> [Reset][Gray]var[Reset] [Blue]test[Reset] = [Green]/*[Reset][MoveCursorToLineStart][MoveCursorRight(2)][MoveCursorRight(13)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset][Green]foo[Reset][MoveCursorToLineStart][MoveCursorRight(3)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset][Green]bar[Reset][MoveCursorToLineStart][MoveCursorRight(3)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset][Green]*/[Reset][MoveCursorToLineStart][MoveCursorRight(2)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset][Blue]v[Reset][MoveCursorToLineStart][MoveCursorRight(1)][ShowCursor]
            """);
    }

    [TestMethod]
    public void Valid_var_syntax_raises_no_diagnostics()
    {
        var replEnvironment = CreateReplEnvironment();
        var result = replEnvironment.EvaluateInput("""
            var test = 'abc'
            """);

        result.AnnotatedDiagnostics.Should().BeEmpty();
        result.Value.Should().BeNull();
    }

    [TestMethod]
    public void Multiple_statements_continue_to_evaluate_only_the_last_statement()
    {
        var replEnvironment = CreateReplEnvironment();
        var result = replEnvironment.EvaluateInput("var first = 1\nvar second = 2");

        result.AnnotatedDiagnostics.Should().BeEmpty();
        replEnvironment.EvaluateInput("second").Value.Should().NotBeNull();
        replEnvironment.EvaluateInput("first").AnnotatedDiagnostics.Should().NotBeEmpty();
    }

    [TestMethod]
    public void Type_syntax_is_highlighted()
    {
        var replEnvironment = CreateReplEnvironment();
        var output = GetHighlighted(replEnvironment, """
            type foo = {
              // This is a comment
              prop: string
            }
            """);

        AnsiHelper.ReplaceCodes(output).Should().BeEquivalentToIgnoringNewlines("""
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray]> [Reset][Gray]type[Reset] [Purple]foo[Reset] = {[MoveCursorToLineStart][MoveCursorRight(2)][MoveCursorRight(12)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset]  [Green]// This is a comment[Reset][MoveCursorToLineStart][MoveCursorRight(22)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset]  prop: string[MoveCursorToLineStart][MoveCursorRight(14)][ShowCursor]
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray][Reset]}[MoveCursorToLineStart][MoveCursorRight(1)][ShowCursor]
            """);
    }

    [TestMethod]
    public void Valid_type_syntax_raises_no_diagnostics()
    {
        var replEnvironment = CreateReplEnvironment();
        var result = replEnvironment.EvaluateInput("""
            type foo = {
              // This is a comment
              prop: string
            }
            """);

        result.AnnotatedDiagnostics.Should().BeEmpty();
        result.Value.Should().BeNull();
    }

    [TestMethod]
    public void Function_syntax_is_highlighted()
    {
        var replEnvironment = CreateReplEnvironment();
        var output = GetHighlighted(replEnvironment, """
            func sayHi(name string) string => 'Hello ${name}!'
            """);

        AnsiHelper.ReplaceCodes(output).Should().BeEquivalentToIgnoringNewlines("""
            [HideCursor][MoveCursorToLineStart][ClearToEndOfScreen][Gray]> [Reset][Gray]func[Reset] [Blue]sayHi[Reset](name [Purple]string[Reset]) [Purple]string[Reset] => [Orange]'Hello [Reset][Reset]${[Reset][Blue]name[Reset][Reset]}[Reset][Orange]!'[Reset][MoveCursorToLineStart][MoveCursorRight(2)][MoveCursorRight(50)][ShowCursor]
            """);
    }

    [TestMethod]
    public void Valid_function_syntax_raises_no_diagnostics()
    {
        var replEnvironment = CreateReplEnvironment();
        var result = replEnvironment.EvaluateInput("""
            func sayHi(name string) string => 'Hello ${name}!'
            """);

        result.AnnotatedDiagnostics.Should().BeEmpty();
        result.Value.Should().BeNull();
    }

    [TestMethod]
    public void Expression_evaluation_succeeds()
    {
        var outputs = EvaluateInputs([
            """
            type PersonType = {
              name: string
              age: int
            }
            """,
            """
            func sayHi(person PersonType) string => 'Hello ${person.name}, you are ${person.age} years old!'
            """,
            """
            var alice = {
              name: 'Alice'
              age: 30
            }
            """,
            """
            [ sayHi(alice), sayHi({ name: 'Bob', age: 25 }) ]
            """
        ]);

        outputs.Should().SatisfyRespectively(
            x => x.Should().BeEmpty(),
            x => x.Should().BeEmpty(),
            x => x.Should().BeEmpty(),
            x => x.Should().BeEquivalentToIgnoringNewlines("""
                [
                  [Orange]'Hello Alice, you are 30 years old!'[Reset]
                  [Orange]'Hello Bob, you are 25 years old!'[Reset]
                ]

                """));
    }

    [TestMethod]
    [DataRow("""
        getRoleAssignmentName({
          scope: '/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/myRg'
          principalId: '22222222-2222-2222-2222-222222222222'
          roleDefinitionId: '/providers/Microsoft.Authorization/roleDefinitions/33333333-3333-3333-3333-333333333333'
        })
        """, "eec47c62-a9a9-54dd-b8d8-f9e2839fab35")]
    [DataRow("subscriptionResourceId('00000000-0000-0000-0000-000000000001', 'Microsoft.Authorization/roleDefinitions', 'reader')",
        "/subscriptions/00000000-0000-0000-0000-000000000001/providers/Microsoft.Authorization/roleDefinitions/reader")]
    [DataRow("az.resourceId('00000000-0000-0000-0000-000000000001', 'my-rg', 'Microsoft.Storage/storageAccounts', 'storage')",
        "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/my-rg/providers/Microsoft.Storage/storageAccounts/storage")]
    [DataRow("tenantResourceId('Microsoft.Management/managementGroups', 'my-mg')",
        "/providers/Microsoft.Management/managementGroups/my-mg")]
    [DataRow("managementGroupResourceId('my-mg', 'Microsoft.Authorization/policyDefinitions', 'policy')",
        "/providers/Microsoft.Management/managementGroups/my-mg/providers/Microsoft.Authorization/policyDefinitions/policy")]
    [DataRow("extensionResourceId('/subscriptions/00000000-0000-0000-0000-000000000001', 'Microsoft.Authorization/roleAssignments', 'assignment')",
        "/subscriptions/00000000-0000-0000-0000-000000000001/providers/Microsoft.Authorization/roleAssignments/assignment")]
    public void Pure_az_namespace_functions_succeed(string input, string expected)
    {
        var outputs = EvaluateInputs([input]);

        outputs.Should().ContainSingle()
            .Which.Should().BeEquivalentToIgnoringNewlines($"[Orange]'{expected}'[Reset]\n");
    }

    [TestMethod]
    [DataRow("subscriptionResourceId('Microsoft.Authorization/roleDefinitions', 'reader')")]
    [DataRow("managementGroupResourceId('Microsoft.Authorization/policyDefinitions', 'policy')")]
    public void Non_pure_az_namespace_functions_error(string input)
    {
        var replEnvironment = CreateReplEnvironment();
        var result = replEnvironment.EvaluateInput(input);

        result.Value.Should().BeNull();
        result.AnnotatedDiagnostics.Should().NotBeEmpty();
        replEnvironment.EvaluateInput("1 + 1").AnnotatedDiagnostics.Should().BeEmpty();
    }

    [TestMethod]
    public void Long_expressions_over_terminal_width_are_printed_correctly()
    {
        var outputs = EvaluateInputs([
            """
            join(map(sort(filter(range(1, 50), x => x % 3 == 0 && x % 5 != 0), (a, b) => b < a), x => '${x}:${padLeft(string(x * x), 4, '0')}'), '|')
            """
        ]);

        outputs.Should().ContainSingle()
            .Which.Should().BeEquivalentToIgnoringNewlines("""
                [Orange]'48:2304|42:1764|39:1521|36:1296|33:1089|27:0729|24:0576|21:0441|18:0324|12:0144|9:0081|6:0036|3:0009'[Reset]

                """);
    }

    [TestMethod]
    public void Expression_evaluation_succeeds_issue_18316()
    {
        // https://github.com/Azure/bicep/issues/18316
        var outputs = EvaluateInputs([
            """
            var varMockedEntraGroupIds = [
              {
                uniqueName: 'Reader-Group'
                roleToAssign: 'Reader'
                groupId: '11111111-1111-1111-1111-111111111111'
              }
              {
                uniqueName: 'Contributor-Group'
                roleToAssign: 'Contributor'
                groupId: '22222222-2222-2222-2222-222222222222'
              }
              {
                uniqueName: 'DevOps-Group'
                groupId: '33333333-3333-3333-3333-333333333333'
              }
            ]
            """,
            """
            var outRoleAssignments object[] = union(map(
              filter(varMockedEntraGroupIds, item => !contains(item.uniqueName, 'DevOps')),
              group => {
                principalId: group.groupId
                definition: group.roleToAssign
                relativeScope: ''
                principalType: 'Group'
              }
            ),[
              {
                principalId: '22222222-2222-2222-2222-222222222222'
                definition: 'Reader'
                relativeScope: ''
                principalType: 'ServicePrincipal'
              }
            ])
            """,
            """
            outRoleAssignments
            """
        ]);

        outputs.Should().SatisfyRespectively(
            x => x.Should().BeEmpty(),
            x => x.Should().BeEquivalentToIgnoringNewlines("""
                    [DarkYellow]definition[Reset]: [Blue]group[Reset][Reset].[Reset][DarkYellow]roleToAssign[Reset]
                                      [DarkYellow]~~~~~~~~~~~~ The property "roleToAssign" does not exist in the resource or type definition, although it might still be valid. If this is a resource type definition inaccuracy, report it using https://aka.ms/bicep-type-issues.[Reset]

                """),
            x => x.Should().BeEquivalentToIgnoringNewlines("""
                [
                  {
                    [DarkYellow]principalId[Reset]: [Orange]'11111111-1111-1111-1111-111111111111'[Reset]
                    [DarkYellow]definition[Reset]: [Orange]'Reader'[Reset]
                    [DarkYellow]relativeScope[Reset]: [Orange]''[Reset]
                    [DarkYellow]principalType[Reset]: [Orange]'Group'[Reset]
                  }
                  {
                    [DarkYellow]principalId[Reset]: [Orange]'22222222-2222-2222-2222-222222222222'[Reset]
                    [DarkYellow]definition[Reset]: [Orange]'Contributor'[Reset]
                    [DarkYellow]relativeScope[Reset]: [Orange]''[Reset]
                    [DarkYellow]principalType[Reset]: [Orange]'Group'[Reset]
                  }
                  {
                    [DarkYellow]principalId[Reset]: [Orange]'22222222-2222-2222-2222-222222222222'[Reset]
                    [DarkYellow]definition[Reset]: [Orange]'Reader'[Reset]
                    [DarkYellow]relativeScope[Reset]: [Orange]''[Reset]
                    [DarkYellow]principalType[Reset]: [Orange]'ServicePrincipal'[Reset]
                  }
                ]

                """));
    }

    private static string GetHighlighted(ReplEnvironment replEnvironment, string input)
    {
        var lines = StringUtils.SplitOnNewLine(input).ToArray();

        var output = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var prevLines = string.Concat(lines.Take(i).Select(x => x + "\n"));
            var runes = lines[i].Select(x => new Rune(x)).ToArray();

            var prefix = i == 0 ? "> " : "";
            output.Add(replEnvironment.HighlightInputLine(prefix, prevLines, runes, runes.Length, printPrevLines: false));
        }

        return string.Join('\n', output);
    }

    [DataRow("""
    var varMockedEntraGroupIds = [
      {
        uniqueName: 'Reader-Group'
        roleToAssign: 'Reader'
        groupId: '11111111-1111-1111-1111-111111111111'
      }
      {
        uniqueName: 'Contributor-Group'
        roleToAssign: 'Contributor'
        groupId: '22222222-2222-2222-2222-222222222222'
      }
      {
        uniqueName: 'DevOps-Group'
        groupId: '33333333-3333-3333-3333-333333333333'
      }
    ]
    """)]
    [DataRow("""
    var outRoleAssignments object[] = union(map(
      filter(varMockedEntraGroupIds, item => !contains(item.uniqueName, 'DevOps')),
      group => {
        principalId: group.groupId
        definition: group.roleToAssign
        relativeScope: ''
        principalType: 'Group'
      }
    ),[
      {
        principalId: '22222222-2222-2222-2222-222222222222'
        definition: 'Reader'
        relativeScope: ''
        principalType: 'ServicePrincipal'
      }
    ])
    """)]
    [DataRow("""
    var multilineString = '''
    Line 1
    Line 2
    Line 3
    '''
    """)]
    [DataRow("""
    var singleLineString = '${true} or ${false}?'
    """)]
    [DataRow("var foo = {\n")]
    [DataRow("""
    var test = {
      abc: 'def' // boo
    }
    """)]
    [TestMethod]
    public void ShouldSubmitBuffer_terminates_at_expected_point(string text)
    {
        EnsureSingleInput(text);
    }

    [TestMethod]
    public void ShouldSubmitBuffer_treats_whitespace_only_line_as_blank()
    {
        var bufferState = ReplEnvironment.GetBufferState("var foo = {\n  \n", "  ");

        bufferState.ShouldSubmit.Should().BeTrue();
        bufferState.IsTypeDeclaration.Should().BeFalse();
    }

    [TestMethod]
    public void HighlightInputLine_highlights_selection_with_multiline_prefix_and_supplementary_runes()
    {
        var replEnvironment = CreateReplEnvironment();
        var prevLines = "var x = [\n";
        var lineRunes = "  '💪a']".EnumerateRunes().ToArray();

        // Select 💪a (rune indices 3..5 -> UTF-16 length 3 inside the string literal)
        var output = replEnvironment.HighlightInputLine(
            prefix: "",
            prevLines: prevLines,
            lineBuffer: lineRunes,
            cursorOffset: 3,
            printPrevLines: false,
            selection: new SelectionSpan(3, 2));

        AnsiHelper.ReplaceCodes(output).Should().Be(string.Concat(
            "[HideCursor]",
            "[MoveCursorToLineStart]",
            "[ClearToEndOfScreen]",
            "[Gray][Reset]  [Orange]'[Inverse]💪a[ResetInverse]'[Reset]]",
            "[MoveCursorToLineStart]",
            "[MoveCursorRight(3)]",
            "[ShowCursor]"));
    }

    [TestMethod]
    public void LoadFunctions_succeed()
    {
        var mockFileSystem = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            ["/testDir/vnet/vNetSubnet.jsonc"] = new MockFileData("""
        {
          "name": "mySubnet",
          "version": 1.4 // test float handling
        }
        """),
            ["/testDir/config/app1.txt"] = new MockFileData("test content 1"),
            ["/testDir/config/app2.txt"] = new MockFileData("test content 2"),
            ["/testDir/test.yaml"] = new MockFileData("""
        description: "Allows SSH traffic"
        protocol: "Tcp"
        """)
        });

        mockFileSystem.Directory.SetCurrentDirectory("/testDir");

        var outputs = EvaluateInputs([
            "loadJsonContent('./vnet/vNetSubnet.jsonc')",
        "loadTextContent('./config/app1.txt')",
        "loadYamlContent('./test.yaml')",
        "loadDirectoryFileInfo('./config/', '*.txt')"
        ], services =>
        {
            services.WithFileSystem(mockFileSystem);
        });

        outputs.Should().SatisfyRespectively(
            x => x.Should().BeEquivalentToIgnoringNewlines("""
          {
            [DarkYellow]name[Reset]: [Orange]'mySubnet'[Reset]
            [DarkYellow]version[Reset]: [Orange]'1.4'[Reset]
          }

          """),
            x => x.Should().BeEquivalentToIgnoringNewlines("""
          [Orange]'test content 1'[Reset]

          """),

            x => x.Should().BeEquivalentToIgnoringNewlines("""
          {
            [DarkYellow]description[Reset]: [Orange]'Allows SSH traffic'[Reset]
            [DarkYellow]protocol[Reset]: [Orange]'Tcp'[Reset]
          }

          """),

            x => x.Should().BeEquivalentToIgnoringNewlines("""
          [
            {
              [DarkYellow]relativePath[Reset]: [Orange]'config/app1.txt'[Reset]
              [DarkYellow]baseName[Reset]: [Orange]'app1.txt'[Reset]
              [DarkYellow]extension[Reset]: [Orange]'.txt'[Reset]
            }
            {
              [DarkYellow]relativePath[Reset]: [Orange]'config/app2.txt'[Reset]
              [DarkYellow]baseName[Reset]: [Orange]'app2.txt'[Reset]
              [DarkYellow]extension[Reset]: [Orange]'.txt'[Reset]
            }
          ]

          """));
    }

    [TestMethod]
    public void EvaluateAndGetOutput_InvalidConfigurationInParentDirectory_ReportsConfigurationError()
    {
        var mockFileSystem = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            ["/repo/bicepconfig.json"] = new MockFileData("{ \"analyzers\": "),
            ["/repo/src/data.txt"] = new MockFileData("data"),
        });
        mockFileSystem.Directory.SetCurrentDirectory("/repo/src");

        var outputs = EvaluateInputs(["1 + 1"], services => services.WithFileSystem(mockFileSystem));

        // Configuration is discovered from the current directory up, and its error is shown instead of an empty output.
        outputs.Single().Should().Match("*[Red]^ Failed to parse the contents of the Bicep configuration file \"*bicepconfig.json\" as valid JSON: *");
    }
    [TestMethod]
    public void EvaluateAndGetOutput_FileAliasInCurrentDirectoryConfiguration_LoadsFileRelativeToConfiguration()
    {
        var mockFileSystem = new MockFileSystem(new Dictionary<string, MockFileData>
        {
            ["/repo/bicepconfig.json"] = new MockFileData("""
                {
                  "experimentalFeaturesEnabled": { "artifactAliasesAndRedirects": true },
                  "artifacts": { "aliases": { "data": { "type": "file", "path": "./data" } } }
                }
                """),
            ["/repo/data/greeting.txt"] = new MockFileData("hello"),
            ["/repo/src/local.txt"] = new MockFileData("local"),
        });
        mockFileSystem.Directory.SetCurrentDirectory("/repo/src");

        var outputs = EvaluateInputs(["loadTextContent('data::greeting.txt')", "loadTextContent('file:local.txt')"], services => services.WithFileSystem(mockFileSystem));

        outputs.Should().SatisfyRespectively(
            x => x.Should().BeEquivalentToIgnoringNewlines("""
                [Orange]'hello'[Reset]

                """),
            x => x.Should().BeEquivalentToIgnoringNewlines("""
                [Orange]'local'[Reset]

                """));
    }
    private static void EnsureSingleInput(string text)
    {
        var input = text.NormalizeNewlines().Split('\n');
        for (var i = 0; i < input.Length; i++)
        {
            var isLastLine = i == input.Length - 1;
            // The console command always submits with a newline
            var partialText = string.Join("\n", input.Take(i + 1)) + "\n";
            ReplEnvironment.ShouldSubmitBuffer(partialText, input[i]).Should().Be(isLastLine);
        }
    }

    private static ImmutableArray<string> EvaluateInputs(IEnumerable<string> input, Action<IServiceCollection>? configure = null)
    {
        var replEnvironment = CreateReplEnvironment(configure);
        var outputs = new List<string>();
        foreach (var inputBlock in input)
        {
            EnsureSingleInput(inputBlock);
            var output = replEnvironment.EvaluateAndGetOutput(inputBlock);
            outputs.Add(AnsiHelper.ReplaceCodes(output));
        }

        return [.. outputs];
    }
}
