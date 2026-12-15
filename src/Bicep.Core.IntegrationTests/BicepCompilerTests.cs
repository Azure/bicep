// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Analyzers.Interfaces;
using Bicep.Core.Analyzers.Linter.Rules;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.SourceGraph;
using Bicep.Core.UnitTests.Mock;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Bicep.Testing;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace Bicep.Core.UnitTests;

[TestClass]
public class BicepCompilerTests : TestBase
{
    [TestMethod]
    public async Task Compilation_waits_for_analyzer_preparation()
    {
        var preparationCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var analyzer = StrictMock.Of<IBicepAnalyzer>();
        analyzer.Setup(x => x.PrepareAsync(It.IsAny<SourceFileGrouping>())).Returns(preparationCompletion.Task);
        var compiler = TestCompiler.ForInMemoryCompilation()
            .ConfigureServices(services => services.ReplaceSingleton<IBicepAnalyzer>(analyzer.Object));

        var compilation = compiler.Compile("param foo string");
        try
        {
            compilation.IsCompleted.Should().BeFalse();
        }
        finally
        {
            preparationCompletion.SetResult();
            await compilation.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [TestMethod]
    public async Task Module_free_compilation_does_not_wait_for_public_module_metadata()
    {
        var metadataCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadataProvider = StrictMock.Of<IBrmMetadataProvider>();
        metadataProvider.Setup(x => x.TryAwaitCache(false)).Returns(metadataCompletion.Task);
        var compiler = TestCompiler.ForInMemoryCompilation()
            .ConfigureServices(services => services.ReplaceSingleton<IBrmMetadataProvider>(metadataProvider.Object));

        var compilation = compiler.Compile("param foo string");
        try
        {
            compilation.IsCompleted.Should().BeTrue();
            metadataProvider.Verify(x => x.TryAwaitCache(It.IsAny<bool>()), Times.Never);
        }
        finally
        {
            metadataCompletion.SetResult();
            await compilation.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [TestMethod]
    [DataRow("mcr.microsoft.com", DiagnosticLevel.Error, true, true)]
    [DataRow("mcr.microsoft.com", DiagnosticLevel.Off, true, false)]
    [DataRow("mcr.microsoft.com", DiagnosticLevel.Error, false, false)]
    [DataRow("private.example.com", DiagnosticLevel.Error, true, false)]
    public async Task Cached_modules_wait_for_metadata_only_when_the_public_version_rule_needs_it(
        string registry, DiagnosticLevel level, bool linterEnabled, bool shouldWait)
    {
        var metadataCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var metadataProvider = StrictMock.Of<IBrmMetadataProvider>();
        metadataProvider.Setup(x => x.TryAwaitCache(false)).Returns(metadataCompletion.Task);
        var configuration = TestConfigurationBuilder.Create()
            .WithAnalyzer(UseRecentModuleVersionsRule.Code, level)
            .Build();
        configuration = TestConfigurationBuilder.Create(configuration)
            .WithAnalyzersConfiguration(((AnalyzersConfiguration)configuration.Analyzers).SetValue("core.enabled", linterEnabled))
            .Build();
        var compiler = CreateCompilerWithCachedModule(metadataProvider.Object, configuration);

        var compilation = compiler.Compile($$"""
            module cached 'br:{{registry}}/bicep/avm/res/test/module:1.0.0' = {
              name: 'cached'
            }
            """);
        try
        {
            compilation.IsCompleted.Should().Be(!shouldWait);
            metadataProvider.Verify(x => x.TryAwaitCache(false), shouldWait ? Times.Once : Times.Never);
        }
        finally
        {
            metadataCompletion.SetResult();
            await compilation.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [TestMethod]
    public async Task Cached_module_compilation_tolerates_metadata_download_failure()
    {
        var metadataProvider = StrictMock.Of<IBrmMetadataProvider>();
        metadataProvider.Setup(x => x.TryAwaitCache(false))
            .ThrowsAsync(new InvalidOperationException("Download failed."));
        var configuration = TestConfigurationBuilder.Create()
            .WithAnalyzer(UseRecentModuleVersionsRule.Code, DiagnosticLevel.Error)
            .Build();
        var compiler = CreateCompilerWithCachedModule(metadataProvider.Object, configuration);

        await compiler.Compile("""
            module cached 'br:mcr.microsoft.com/bicep/avm/res/test/module:1.0.0' = {
              name: 'cached'
            }
            """);

        metadataProvider.Verify(x => x.TryAwaitCache(false), Times.Once);
    }

    private static TestCompiler CreateCompilerWithCachedModule(IBrmMetadataProvider metadataProvider, IBicepConfiguration configuration)
    {
        var moduleFile = new InMemoryFileExplorer().GetFile(IOUri.FromFilePath("/cached.json"));
        moduleFile.WriteAllText("""
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "contentVersion": "1.0.0.0",
              "resources": []
            }
            """);
        var registry = StrictMock.Of<IRemoteArtifactRegistry>();
        registry.Setup(x => x.CanHandle(It.IsAny<RemoteArtifactReference>())).Returns(true);
        registry.Setup(x => x.TryOpen(It.IsAny<RemoteArtifactReference>()))
            .Returns((RemoteArtifactReference reference) => new ModuleArtifact(reference, moduleFile, ModuleTemplateKind.ArmTemplate));
        var restorer = new RemoteArtifactRestorer([registry.Object], metadataProvider);

        return TestCompiler.ForInMemoryCompilation()
            .WithConfiguration(configuration)
            .ConfigureServices(services => services
                .ReplaceSingleton<IBrmMetadataProvider>(metadataProvider)
                .ReplaceSingleton<IRemoteArtifactRestorer>(restorer));
    }

    [TestMethod]
    public async Task BicepCompiler_can_be_constructed()
    {
        var fileExplorer = new InMemoryFileExplorer();
        var bicepUri = IOUri.FromFilePath("/main.bicep");
        fileExplorer.GetFile(bicepUri).WriteAllText("""
        param foo string
        output foo string = foo
        """);

        var compiler = BicepCompiler.Create(s => s.AddSingleton<IFileExplorer>(fileExplorer));
        var result = await compiler.CompileBicepFile(bicepUri);

        result.Template.Should().Contain("[parameters('foo')]");
    }
}
