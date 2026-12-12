// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Highlighting;
using Bicep.Core.UnitTests.Utils;
using Bicep.Testing;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Highlighting;

[TestClass]
public class SemanticTokenVisitorTests
{
    [TestMethod]
    public void Build_WithOrchestrationSyntax_HighlightsDeclarations()
    {
        const string text = """
            targetScope = 'orchestrator'
            configuration settings = {}
            group apps = {
              stack app 'app.bicepparam' = {}
            }
            rule rollout 'stages' = {}
            """;
        var result = CompilationHelper.Compile(
            new ServiceBuilder().WithFeatureOverrides(BicepTestConstants.FeatureOverrides with { OrchestrationEnabled = true }),
            text);
        var tokens = SemanticTokenVisitor.Build(result.Compilation.GetEntrypointSemanticModel());

        tokens.Where(token => token.TokenType == SemanticTokenType.Keyword)
            .Select(token => text.Substring(token.Positionable.Span.Position, token.Positionable.Span.Length))
            .Should().Contain(["stack", "group", "rule", "configuration"]);
        tokens.Where(token => token.TokenType == SemanticTokenType.Variable)
            .Select(token => text.Substring(token.Positionable.Span.Position, token.Positionable.Span.Length))
            .Should().Contain(["app", "apps", "rollout", "settings"]);
    }

    [TestMethod]
    public void Build_WithEscapeSequences_ExcludesEscapesFromStringTokens()
    {
        var bicepText = @"var foo = 'a\\b\'c\${d\n\r\t\u{1F600}z'";
        var result = TestCompiler.ForInMemoryCompilation().CompileWithoutRestore(bicepText);

        var stringTokenTexts = SemanticTokenVisitor.Build(result.Compilation.GetEntrypointSemanticModel())
            .Where(token => token.TokenType == SemanticTokenType.String)
            .Select(token => bicepText.Substring(token.Positionable.Span.Position, token.Positionable.Span.Length));

        stringTokenTexts.Should().Equal("'a", "b", "c", "d", "z'");
    }
}
