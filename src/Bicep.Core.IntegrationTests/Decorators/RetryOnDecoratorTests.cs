// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Diagnostics;
using Bicep.Testing;
using Bicep.Testing.Assertions.Json;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.IntegrationTests.Decorators
{
    [TestClass]
    public class RetryOnDecoratorTests
    {
        [TestMethod]
        public void RetryOnDecorator_InvalidErrorMessageItemType()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound', 1010])
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");

            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();

                result.Should().HaveDiagnostics(new[] {
                    ("BCP033", DiagnosticLevel.Error, "Expected a value of type \"string\" but the provided value is of type \"'ResourceNotFound' | 1010\".")
                });
            }
        }

        [TestMethod]
        public void RetryOnDecorator_ValidScenario()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound', 'ServerError'], 1)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");

            var retryOnJObject = new JArray
            {
                new JArray("ResourceNotFound", "ServerError"),
                1
            };

            using (new AssertionScope())
            {
                result.Should().NotHaveAnyDiagnostics();
                result.Template.Should().NotBeNull().And.HaveValueAtPath("$.languageVersion", "2.0");
                result.Template.Should().NotBeNull()
                    .And.HaveValueAtPath("$.resources['sqlServer'].@options.retryOn", retryOnJObject);
            }
        }

        [TestMethod]
        public void RetryOnDecorator_ExpectedResourceDeclaration()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'])
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP149", DiagnosticLevel.Error, "Expected a resource declaration after the decorator."),
                });
            }
        }

        [TestMethod]
        public void RetryOnDecorator_WithModuleDeclaration_ShouldFail()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore(
                ("main.bicep", @"
                    @retryOn(['ResourceNotFound'])
                    module myModule 'module.bicep' = {
                      name: 'moduleb'
                      params: {
                        inputa: 'foo'
                        inputb: 'bar'
                      }
                    }
                    "),
                ("module.bicep", @"
                    param inputa string
                    param inputb string
                    "));

            using (new AssertionScope())
            {
                result.Should().HaveDiagnostics(new[] {
                    ("BCP128", DiagnosticLevel.Error, "Function \"retryOn\" cannot be used as a module decorator.")
                });
                result.Template.Should().BeNull();
            }
        }

        [TestMethod]
        public void RetryOnDecorator_WithRetryCountOptionalParameter_ExpectedResourceDeclaration()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], 5)
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP149", DiagnosticLevel.Error, "Expected a resource declaration after the decorator."),
                });
            }
        }

        [TestMethod]
        public void RetryOnDecorator_InvalidRetryCount()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], 0)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP328", DiagnosticLevel.Error, "The provided value (which will always be less than or equal to 0) is too small to assign to a target for which the minimum allowable value is 1.")
                });
            }
        }

        [TestMethod]
        public void RetryOnDecorator_NegativeRetryCount()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], -5)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP328", DiagnosticLevel.Error, "The provided value (which will always be less than or equal to -5) is too small to assign to a target for which the minimum allowable value is 1."),
                });
            }
        }

        [TestMethod]
        public void RetryOnDecorator_NonIntegerRetryCountValue()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], 'randomString')
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP070", DiagnosticLevel.Error, "Argument of type \"'randomString'\" is not assignable to parameter of type \"int\"."),
                });
            }
        }


        [TestMethod]
        public void RetryOnDecoratorWithCollections_ValidScenario()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound', 'ServerError'], 1)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = [for i in range(1, 2):{
                name: 'sql-server-name${i}'
                location: 'polandcentral'
            }]
            ");

            var retryOnJObject = new JArray
            {
                new JArray("ResourceNotFound", "ServerError"),
                1
            };

            using (new AssertionScope())
            {
                result.Should().NotHaveAnyDiagnostics();
                result.Template.Should().NotBeNull().And.HaveValueAtPath("$.languageVersion", "2.0");
                result.Template.Should().NotBeNull()
                    .And.HaveValueAtPath("$.resources['sqlServer'].@options.retryOn", retryOnJObject);
            }
        }

        [TestMethod]
        public void RetryOnDecoratorWithCollection_InvalidErrorMessageItemType()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound', 1010])
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = [for i in range(1, 2):{
                name: 'sql-server-name${i}'
                location: 'polandcentral'
            }]
            ");

            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();

                result.Should().HaveDiagnostics(new[] {
                    ("BCP033", DiagnosticLevel.Error, "Expected a value of type \"string\" but the provided value is of type \"'ResourceNotFound' | 1010\".")
                });
            }
        }

        [TestMethod]
        public void RetryOnDecoratorWithCollection_InvalidRetryCount()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], 0)
             resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = [for i in range(1, 2):{
                name: 'sql-server-name${i}'
                location: 'polandcentral'
            }]
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP328", DiagnosticLevel.Error, "The provided value (which will always be less than or equal to 0) is too small to assign to a target for which the minimum allowable value is 1.")
                });
            }
        }

        [TestMethod]
        public void RetryOnDecoratorWithCollection_NegativeRetryCount()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], -5)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = [for i in range(1, 2):{
                name: 'sql-server-name${i}'
                location: 'polandcentral'
            }]
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP328", DiagnosticLevel.Error, "The provided value (which will always be less than or equal to -5) is too small to assign to a target for which the minimum allowable value is 1."),
                });
            }
        }

        [TestMethod]
        public void RetryOnDecoratorWithCollections_NonIntegerRetryCountValue()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @retryOn(['ResourceNotFound'], 'randomString')
             resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = [for i in range(1, 2):{
                name: 'sql-server-name${i}'
                location: 'polandcentral'
            }]
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP070", DiagnosticLevel.Error, "Argument of type \"'randomString'\" is not assignable to parameter of type \"int\"."),
                });
            }
        }
    }
}
