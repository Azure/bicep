// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core;
using Bicep.Core.Syntax;
using Bicep.Core.TypeSystem;
using Bicep.Core.TypeSystem.Types;
using Bicep.LanguageServer.Features.Language.Completion.Snippets;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.LangServer.UnitTests.Snippets;

[TestClass]
public class RequiredPropertiesSyntaxBuilderTests
{
    [TestMethod]
    public void Build_WithCyclicObjectType_TerminatesWithEmptyObject()
    {
        ObjectType? cyclicType = null;
        cyclicType = new ObjectType(
            "Node",
            TypeSymbolValidationFlags.Default,
            [
                new NamedTypeProperty("name", LanguageConstants.String, TypePropertyFlags.Required),
                new NamedTypeProperty("next", new DeferredTypeReference(() => cyclicType!), TypePropertyFlags.Required),
            ],
            null);

        var result = RequiredPropertiesSyntaxBuilder.Build(
            cyclicType,
            (_, _) => SyntaxFactory.CreateStringLiteral(""));

        result.Properties.Should().HaveCount(2);
        result.TryGetPropertyByName("name")!.Value.ToString().Should().Be("''");
        result.TryGetPropertyByName("next")!.Value.Should().BeOfType<ObjectSyntax>().Subject.Properties.Should().BeEmpty();
    }

    [TestMethod]
    public void Build_WithSharedNonCyclicObjectType_ExpandsAllSiblings()
    {
        var leafType = new ObjectType(
            "Leaf",
            TypeSymbolValidationFlags.Default,
            [new NamedTypeProperty("id", LanguageConstants.String, TypePropertyFlags.Required)],
            null);

        var parentType = new ObjectType(
            "Parent",
            TypeSymbolValidationFlags.Default,
            [
                new NamedTypeProperty("first", leafType, TypePropertyFlags.Required),
                new NamedTypeProperty("second", leafType, TypePropertyFlags.Required),
            ],
            null);

        var result = RequiredPropertiesSyntaxBuilder.Build(
            parentType,
            (_, _) => SyntaxFactory.CreateStringLiteral(""));

        var firstObj = result.TryGetPropertyByName("first")!.Value.Should().BeOfType<ObjectSyntax>().Subject;
        var secondObj = result.TryGetPropertyByName("second")!.Value.Should().BeOfType<ObjectSyntax>().Subject;
        firstObj.TryGetPropertyByName("id")!.Value.ToString().Should().Be("''");
        secondObj.TryGetPropertyByName("id")!.Value.ToString().Should().Be("''");
    }
}
