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
    public class OnlyIfNotExistsDecoratorTests
    {
        [TestMethod]
        public void OnlyIfNotExistsDecorator_ValidScenario()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @onlyIfNotExists()
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");

            var onlyIfNotExistsJObject = new JArray { };

            using (new AssertionScope())
            {
                result.Should().NotHaveAnyDiagnostics();

                result.Template.Should().NotBeNull()
                    .And.HaveValueAtPath("$.resources['sqlServer'].@options.onlyIfNotExists", onlyIfNotExistsJObject);
                result.Template.Should().NotBeNull()
                    .And.HaveValueAtPath("$.languageVersion", "2.0");
            }
        }

        [TestMethod]
        public void OnlyIfNotExistsAndRetryOnDecorator_ValidScenario()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @onlyIfNotExists()
            @retryOn(['ResourceNotFound', 'ServerError'], 1)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");

            var onlyIfNotExistsJObject = new JArray { };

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
                    .And.HaveValueAtPath("$.resources['sqlServer'].@options.onlyIfNotExists", onlyIfNotExistsJObject);
                result.Template.Should().NotBeNull()
                    .And.HaveValueAtPath("$.resources['sqlServer'].@options.retryOn", retryOnJObject);
            }
        }

        [TestMethod]
        public void OnlyIfNotExistsDecorator_WithModuleDeclaration_ShouldFail()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore(
                ("main.bicep", @"
                    @onlyIfNotExists()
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
                    ("BCP128", DiagnosticLevel.Error, "Function \"onlyIfNotExists\" cannot be used as a module decorator.")
                });
                result.Template.Should().BeNull();
            }
        }

        [TestMethod]
        public void OnlyIfNotExistsDecorator_ExpectedResourceDeclaration()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @onlyIfNotExists()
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
        public void OnlyIfNotExistsDecoratorWithCollections_ValidScenario()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @onlyIfNotExists()
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = [for i in range(1, 2):{
                name: 'sql-server-name${i}'
                location: 'polandcentral'
            }]
            ");

            var onlyIfNotExistsJObject = new JArray { };

            using (new AssertionScope())
            {
                result.Should().NotHaveAnyDiagnostics();

                result.Template.Should().NotBeNull()
                    .And.HaveValueAtPath("$.resources['sqlServer'].@options.onlyIfNotExists", onlyIfNotExistsJObject);
            }
        }

        [TestMethod]
        public void OnlyIfNotExistsDecorator_Arguments_ShouldFail()
        {
            var result = TestCompiler.ForInMemoryCompilation()
                .WithConfiguration(TestConfigurations.BuiltInWithAllAnalyzersDisabled)
                .CompileWithoutRestore( @"
            @onlyIfNotExists(1)
            resource sqlServer 'Microsoft.Sql/servers@2021-11-01' = {
                name: 'sql-server-name'
                location: 'polandcentral'
            }
            ");
            using (new AssertionScope())
            {
                result.Template.Should().NotHaveValue();
                result.Should().HaveDiagnostics(new[] {
                    ("BCP071", DiagnosticLevel.Error, "Expected 0 arguments, but got 1."),
                });
            }
        }
    }
}

