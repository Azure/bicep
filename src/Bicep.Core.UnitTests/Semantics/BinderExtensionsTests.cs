// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Semantics;
using Bicep.Core.Syntax;
using Bicep.Core.Syntax.Visitors;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Semantics;

[TestClass]
public class BinderExtensionsTests
{
    [TestMethod]
    public void Ternary_branch_queries_distinguish_branches_from_conditions()
    {
        var compilation = new ServiceBuilder().BuildCompilation("""
            param flag bool
            var result = flag ? (flag ? 'first' : 'second') : 'third'
            """);
        var model = compilation.GetEntrypointSemanticModel();
        var ternaries = SyntaxAggregator.AggregateByType<TernaryOperationSyntax>(
            compilation.SourceFileGrouping.EntryPoint.ProgramSyntax).ToArray();

        model.Binder.IsWithinTernaryBranch(ternaries[0].ConditionExpression).Should().BeFalse();
        model.Binder.IsWithinTernaryBranch(ternaries[0].TrueExpression).Should().BeTrue();
        model.Binder.GetEnclosingTernaryBranches(ternaries[0].ConditionExpression).Should().BeEmpty();
        model.Binder.GetEnclosingTernaryBranches(ternaries[0].TrueExpression).Should()
            .Equal((ternaries[0], ternaries[0].TrueExpression));
        model.Binder.GetEnclosingTernaryBranches(ternaries[0].FalseExpression).Should()
            .Equal((ternaries[0], ternaries[0].FalseExpression));
        model.Binder.GetEnclosingTernaryBranches(ternaries[1].ConditionExpression).Should()
            .Equal((ternaries[0], ternaries[0].TrueExpression));
        model.Binder.GetEnclosingTernaryBranches(ternaries[1].FalseExpression).Should()
            .Equal((ternaries[1], ternaries[1].FalseExpression), (ternaries[0], ternaries[0].TrueExpression));
    }
}
