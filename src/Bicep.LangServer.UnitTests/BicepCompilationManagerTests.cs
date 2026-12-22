// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Bicep.Core;
using Bicep.Core.Analyzers.Linter;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Configuration;
using Bicep.Core.Extensions;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.FileSystem;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.FileSystem;
using Bicep.IO.InMemory;
using Bicep.LanguageServer;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Extensions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using LocalFileSystem = System.IO.Abstractions.FileSystem;

namespace Bicep.LangServer.UnitTests
{
    [TestClass]
    public class BicepCompilationManagerTests
    {
        private const int BaseVersion = 42;

        private static readonly MockRepository Repository = new(MockBehavior.Strict);

        private static BicepCompilationManager GetTestBicepCompilationManager(Mock<ITextDocumentLanguageServer> document, ActiveSourceFileSet? workspace = null)
        {
            workspace ??= new ActiveSourceFileSet();
            return new BicepCompilationManager(
                BicepCompilationManagerHelper.CreateMockServer(document).Object,
                BicepCompilationManagerHelper.CreateEmptyCompilationProvider(),
                workspace,
                BicepCompilationManagerHelper.CreateMockScheduler().Object,
                BicepTestConstants.SourceFileFactory,
                BicepTestConstants.AuxiliaryFileCache);
        }

        [NotNull]
        public TestContext? TestContext { get; set; }

        [TestMethod]
        public void RefreshCompilation_ShouldReparseDependenciesWhenOrchestrationChanges()
        {
            var mainUri = DocumentUri.From("file:///main.bicep");
            var middleUri = new Uri("file:///middle.bicep").ToIOUri();
            var childUri = new Uri("file:///child/child.bicep").ToIOUri();
            var configUri = new Uri("file:///child/bicepconfig.json").ToIOUri();
            const string mainText = "module middle './middle.bicep' = { name: 'middle' }";
            var fileExplorer = new InMemoryFileExplorer();
            fileExplorer.GetFile(mainUri.ToIOUri()).Write(mainText);
            fileExplorer.GetFile(middleUri).Write("module child './child/child.bicep' = { name: 'child' }");
            fileExplorer.GetFile(childUri).Write("component app 'app.bicepparam' = {}");
            fileExplorer.GetFile(new Uri("file:///child/app.bicepparam").ToIOUri()).Write("using none");
            fileExplorer.GetFile(configUri).Write("{}");

            var document = BicepCompilationManagerHelper.CreateMockDocument(_ => { });
            var services = new ServiceBuilder()
                .WithFileExplorer(fileExplorer)
                .WithRegistration(services => services.AddSingleton<BicepCompilationProvider>())
                .Build();
            var manager = new BicepCompilationManager(
                BicepCompilationManagerHelper.CreateMockServer(document).Object,
                services.Construct<BicepCompilationProvider>(),
                new ActiveSourceFileSet(),
                BicepCompilationManagerHelper.CreateMockScheduler().Object,
                services.Construct<ISourceFileFactory>(),
                services.Construct<IAuxiliaryFileCache>());
            var configurationManager = services.Construct<IBicepConfigurationManager>();

            manager.OpenCompilation(mainUri, BaseVersion, mainText, LanguageConstants.LanguageId);
            var previousMiddleModel = manager.GetCompilation(mainUri)!.Compilation.GetSemanticModel(middleUri);

            foreach (var enabled in new[] { true, false })
            {
                fileExplorer.GetFile(configUri).Write(enabled ? """{"experimentalFeaturesEnabled":{"orchestration":true}}""" : "{}");
                configurationManager.InvalidateFile(configUri);
                manager.RefreshCompilation(mainUri, forceReloadAuxiliaryFiles: false);

                var compilation = manager.GetCompilation(mainUri)!.Compilation;
                var childModel = compilation.GetSemanticModel(childUri).Should().BeOfType<SemanticModel>().Which;
                childModel.GetAllDiagnostics().Should().ContainSingle().Which.Code.Should().Be(enabled ? "BCP471" : "BCP007");
                var middleModel = compilation.GetSemanticModel(middleUri);
                middleModel.Should().NotBeSameAs(previousMiddleModel, "a transitive dependency changed its syntax");
                previousMiddleModel = middleModel;
            }
        }

        [TestMethod]
        [DataRow(".arm")]
        [DataRow(".json")]
        [DataRow(".jsonc")]
        public void UpsertCompilation_NotInWorspaceArmTemplateFile_ShouldNotUpsert(string fileExtension)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var server = BicepCompilationManagerHelper.CreateMockServer(document);
            var uri = DocumentUri.File(this.TestContext.TestName + fileExtension);
            var workspace = new ActiveSourceFileSet();
            var manager = BicepCompilationManagerHelper.CreateCompilationManager(uri, string.Empty);

            // first get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            // upsert the compilation
            manager.UpdateCompilation(uri, null, "hello");

            // second get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            var file = workspace.TryGetSourceFile(uri.ToIOUri());

            // The workspace should remain empty.
            file.Should().BeNull();

            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Never);
        }

        [TestMethod]
        [DataRow(".arm")]
        [DataRow(".json")]
        [DataRow(".jsonc")]
        public void UpsertCompilation_InWorspaceArmTemplateFile_ShouldRefreshWorkspace(string fileExtension)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var uri = DocumentUri.File(this.TestContext.TestName + fileExtension);

            var originalFile = BicepTestConstants.SourceFileFactory.CreateArmTemplateFile(uri.ToIOUri(), "{}");
            var workspace = new ActiveSourceFileSet();
            workspace.UpsertSourceFile(originalFile);

            var manager = GetTestBicepCompilationManager(document, workspace);

            // first get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            // upsert the compilation
            manager.UpdateCompilation(uri, null, "hello");

            // second get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            var updatedFile = workspace.TryGetSourceFile(uri.ToIOUri());

            // The workspace should be refreshed.
            updatedFile.Should().NotBeNull();
            updatedFile!.FileHandle.Uri.Should().Be(originalFile.FileHandle.Uri);
            updatedFile.Should().NotBeSameAs(originalFile);

            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Never);
        }

        [TestMethod]
        [DataRow(LanguageConstants.LanguageId)]
        [DataRow(LanguageConstants.ParamsLanguageId)]
        public void UpsertCompilation_BicepFile_ShouldUpsertSuccessfully(string languageId)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var manager = GetTestBicepCompilationManager(document);
            var uri = CreateUri(languageId);

            // first get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            // upsert the compilation
            manager.OpenCompilation(uri, BaseVersion, "hello", languageId);
            var upserted = manager.GetCompilation(uri);

            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // there should have been 1 diagnostic
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(BaseVersion);
            receivedParams.Diagnostics.Should().NotBeNullOrEmpty();
            receivedParams.Diagnostics.Count().Should().Be(string.Equals(languageId, LanguageConstants.ParamsLanguageId, StringComparison.Ordinal) ? 2 : 1);

            // reset tracked calls
            document.Invocations.Clear();

            // get again
            var actual = manager.GetCompilation(uri);
            actual.Should().NotBeNull();

            // should be the same object
            actual.Should().BeSameAs(upserted);

            // get should not have pushed diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Never);
        }

        [TestMethod]
        [DataRow(LanguageConstants.LanguageId)]
        [DataRow(LanguageConstants.ParamsLanguageId)]
        public void CloseAfterUpsert_ShouldClearDiagnostics(string languageId)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var uri = CreateUri(languageId);
            var manager = GetTestBicepCompilationManager(document);

            // first get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            // upsert the compilation
            manager.OpenCompilation(uri, BaseVersion, "hello", languageId);

            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // there should have been 1 diagnostic
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(BaseVersion);
            receivedParams.Diagnostics.Should().NotBeNullOrEmpty();
            receivedParams.Diagnostics.Count().Should().Be(string.Equals(languageId, LanguageConstants.ParamsLanguageId, StringComparison.Ordinal) ? 2 : 1);

            // reset tracked calls
            document.Invocations.Clear();

            // get again
            var actual = manager.GetCompilation(uri);
            actual.Should().NotBeNull();

            // get should not have pushed diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Never);

            // 2nd get should be the same
            manager.GetCompilation(uri).Should().BeSameAs(actual);

            // get should not have pushed diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Never);

            // close compilation
            manager.CloseCompilation(uri);

            // close should have cleared diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // expect zero diagnostics and 0 version
            receivedParams.Should().NotBeNull();
            receivedParams.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(0);
            receivedParams.Diagnostics.Should().BeEmpty();

            // reset call counts
            document.Invocations.Clear();

            // get again
            manager.GetCompilation(uri).Should().BeNull();

            // get should not have pushed diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Never);
        }

        [TestMethod]
        [DataRow(LanguageConstants.LanguageId)]
        [DataRow(LanguageConstants.ParamsLanguageId)]
        public void UpsertCompilation_ShouldUpdateDiagnostics(string languageId)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var uri = CreateUri(languageId);
            var manager = GetTestBicepCompilationManager(document);

            // first get should not return anything
            manager.GetCompilation(uri).Should().BeNull();

            // upsert the compilation
            manager.OpenCompilation(uri, BaseVersion, "hello", languageId);
            var firstUpserted = manager.GetCompilation(uri);

            // should have pushed out diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // there should have been 1 diagnostic
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(BaseVersion);
            receivedParams.Diagnostics.Should().NotBeNullOrEmpty();
            receivedParams.Diagnostics.Count().Should().Be(string.Equals(languageId, LanguageConstants.ParamsLanguageId, StringComparison.Ordinal) ? 2 : 1);

            // reset tracked calls
            document.Invocations.Clear();

            // get again
            var firstActual = manager.GetCompilation(uri);
            firstActual.Should().NotBeNull();

            // should be same as first upserted
            firstActual.Should().BeSameAs(firstUpserted);

            // upsert second one
            const int newVersion = BaseVersion + 1;
            manager.UpdateCompilation(uri, newVersion, "hello\r\nthere\r\n");
            var secondUpserted = manager.GetCompilation(uri);

            secondUpserted.Should().NotBeNull();
            secondUpserted.Should().NotBeSameAs(firstUpserted);

            // should have pushed out new diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // reset invocations
            document.Invocations.Clear();

            // there should have been 2 diagnostics
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(newVersion);
            receivedParams.Diagnostics.Should().NotBeNullOrEmpty();
            receivedParams.Diagnostics.Count().Should().Be(string.Equals(languageId, LanguageConstants.ParamsLanguageId, StringComparison.Ordinal) ? 3 : 2);

            // get latest
            var secondActual = manager.GetCompilation(uri);
            secondActual.Should().BeSameAs(secondUpserted);
        }

        [TestMethod]
        public void GetNonExistentCompilation_ShouldNotThrow()
        {
            var server = Repository.Create<ILanguageServerFacade>();

            var manager = new BicepCompilationManager(
                server.Object,
                BicepCompilationManagerHelper.CreateEmptyCompilationProvider(),
                new ActiveSourceFileSet(),
                BicepCompilationManagerHelper.CreateMockScheduler().Object,
                BicepTestConstants.SourceFileFactory,
                BicepTestConstants.AuxiliaryFileCache);

            var uri = DocumentUri.File($"{TestContext.TestName}.bicep");

            manager.GetCompilation(uri).Should().BeNull();
        }

        [TestMethod]
        public void CloseNonExistentCompilation_ShouldClearDiagnostics()
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var manager = GetTestBicepCompilationManager(document);
            var uri = DocumentUri.File($"{TestContext.TestName}.bicep");

            manager.CloseCompilation(uri);

            // close should have cleared diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // expect zero diagnostics and 0 version
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(0);
            receivedParams.Diagnostics.Should().BeEmpty();

            // reset call counts
            document.Invocations.Clear();
        }

        [TestMethod]
        [DataRow(LanguageConstants.LanguageId)]
        [DataRow(LanguageConstants.ParamsLanguageId)]
        public void FatalException_ShouldProduceCorrectDiagnosticsAndClearThemWhenFileIsClosed(string languageId)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var server = BicepCompilationManagerHelper.CreateMockServer(document);

            var provider = Repository.Create<ICompilationProvider>();
            const string expectedMessage = "Internal bicep exception.";
            provider.Setup(
                m => m.Create(
                    It.IsAny<IActiveSourceFileLookup>(),
                    It.IsAny<DocumentUri>(),
                    It.IsAny<ImmutableDictionary<ISourceFile, ISemanticModel>>()))
                    .Throws(new InvalidOperationException(expectedMessage));

            var uri = CreateUri(languageId);

            var manager = new BicepCompilationManager(
                server.Object,
                provider.Object,
                new ActiveSourceFileSet(),
                BicepCompilationManagerHelper.CreateMockScheduler().Object,
                BicepTestConstants.SourceFileFactory,
                BicepTestConstants.AuxiliaryFileCache);

            // upsert should fail because of the mock fatal exception
            manager.OpenCompilation(uri, BaseVersion, "fake", languageId);
            manager.GetCompilation(uri).Should().BeNull();

            // diagnostics should have been published once
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(BaseVersion);
            receivedParams.Diagnostics.Should().HaveCount(1);

            var fatalDiagnostic = receivedParams.Diagnostics.Single();

            fatalDiagnostic.Message.Should().Be(expectedMessage);
            fatalDiagnostic.Severity.Should().Be(DiagnosticSeverity.Error);

            // reset counts
            document.Invocations.Clear();

            // close the compilation (even if it wasn't opened successfully)
            manager.CloseCompilation(uri);

            // diagnostics should have been published once
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            // 0 diagnostics expected
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(0);
            receivedParams.Diagnostics.Should().BeEmpty();
        }

        [TestMethod]
        [DataRow(LanguageConstants.LanguageId)]
        [DataRow(LanguageConstants.ParamsLanguageId)]
        public void NormalUpsertAfterFatalException_ShouldReplaceDiagnostics(string languageId)
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var server = BicepCompilationManagerHelper.CreateMockServer(document);

            var provider = Repository.Create<ICompilationProvider>();
            const string expectedMessage = "Internal bicep exception.";

            const int version = 74;
            var uri = CreateUri(languageId);

            // start by failing
            bool failUpsert = true;
            provider
                .Setup(m => m.Create(
                    It.IsAny<IActiveSourceFileLookup>(),
                    It.IsAny<DocumentUri>(),
                    It.IsAny<ImmutableDictionary<ISourceFile, ISemanticModel>>()))
                .Returns<IActiveSourceFileLookup, DocumentUri, ImmutableDictionary<ISourceFile, ISemanticModel>>((grouping, documentUri, modelLookup) => failUpsert
                    ? throw new InvalidOperationException(expectedMessage)
                    : BicepCompilationManagerHelper.CreateEmptyCompilationProvider().Create(grouping, documentUri, modelLookup));

            var workspace = new ActiveSourceFileSet();

            var manager = new BicepCompilationManager(
                server.Object,
                provider.Object,
                workspace,
                BicepCompilationManagerHelper.CreateMockScheduler().Object,
                BicepTestConstants.SourceFileFactory,
                BicepTestConstants.AuxiliaryFileCache);

            // upsert should fail because of the mock fatal exception
            manager.OpenCompilation(uri, version, "fake", languageId);
            manager.GetCompilation(uri).Should().BeNull();

            // diagnostics should have been published once
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(version);
            receivedParams.Diagnostics.Should().HaveCount(1);

            var fatalDiagnostic = receivedParams.Diagnostics.Single();

            fatalDiagnostic.Message.Should().Be(expectedMessage);
            fatalDiagnostic.Severity.Should().Be(DiagnosticSeverity.Error);

            // reset counts
            document.Invocations.Clear();

            // allow success
            failUpsert = false;

            // upsert should succeed because we allowed it
            manager.UpdateCompilation(uri, version, "fake\nfake\nfake\n");
            var upserted = manager.GetCompilation(uri);
            upserted.Should().NotBeNull();

            // new diagnostics should have been published once
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);

            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(uri);
            receivedParams.Version.Should().Be(version);
            receivedParams.Diagnostics.Should().HaveCount(string.Equals(languageId, LanguageConstants.ParamsLanguageId, StringComparison.Ordinal) ? 4 : 3);

            // none of the messages should be our fatal message
            receivedParams.Diagnostics
                .Select(diag => diag.Message)
                .All(message => string.Equals(message, expectedMessage) == false)
                .Should().BeTrue();
        }


        [TestMethod]
        public void SemanticModels_should_only_be_reloaded_on_sourcefile_or_dependent_sourcefile_changes()
        {
            var uris = (
                main: new Uri("file:///main.bicep"),
                moduleA: new Uri("file:///moduleA.bicep"),
                moduleB: new Uri("file:///moduleB.bicep"),
                moduleC: new Uri("file:///moduleC.bicep")
            );

            var fileDict = new Dictionary<Uri, string>
            {
                [uris.main] = @"
module moduleA './moduleA.bicep' = {
  name: 'moduleA'
}
module moduleC './moduleC.bicep' = {
  name: 'moduleC'
}
",
                [uris.moduleA] = @"
module moduleB './moduleB.bicep' = {
  name: 'moduleB'
}
",
                [uris.moduleB] = @"
",
                [uris.moduleC] = @"
",
            };

            var fileExplorer = new InMemoryFileExplorer();

            foreach (var (uri, content) in fileDict)
            {
                fileExplorer.GetFile(uri.ToIOUri()).Write(content);
            }

            var diagsReceived = new List<PublishDiagnosticsParams>();
            var document = BicepCompilationManagerHelper.CreateMockDocument(p => diagsReceived.Add(p));
            var server = BicepCompilationManagerHelper.CreateMockServer(document);

            var services = new ServiceBuilder()
                .WithFileExplorer(fileExplorer)
                .Build();

            var compilationProvider = new BicepCompilationProvider(
                BicepTestConstants.EmptyEnvironment,
                TestTypeHelper.CreateEmptyNamespaceProvider(),
                fileExplorer,
                services.Construct<ArtifactDependencyResolver>(),
                services.Construct<IRemoteArtifactRestorer>(),
                BicepTestConstants.LinterAnalyzer,
                BicepTestConstants.SourceFileFactory,
                CompilerVersionCheckOptions.Default);

            var compilationManager = new BicepCompilationManager(
                server.Object,
                compilationProvider,
                new ActiveSourceFileSet(),
                BicepCompilationManagerHelper.CreateMockScheduler().Object,
                BicepTestConstants.SourceFileFactory,
                BicepTestConstants.AuxiliaryFileCache);

            diagsReceived.Should().BeEmpty();

            IReadOnlyDictionary<Uri, Compilation> GetCompilations() => new Dictionary<Uri, Compilation>
            {
                [uris.main] = compilationManager!.GetCompilation(uris.main)!.Compilation,
                [uris.moduleA] = compilationManager.GetCompilation(uris.moduleA)!.Compilation,
                [uris.moduleB] = compilationManager.GetCompilation(uris.moduleB)!.Compilation,
                [uris.moduleC] = compilationManager.GetCompilation(uris.moduleC)!.Compilation,
            };

            void EnsureSemanticModelsAndSourceFilesDeduplicated()
            {
                var allCompilations = GetCompilations();
                var distinctSourceFiles = allCompilations.Values.SelectMany(x => x.SourceFileGrouping.SourceFiles).Distinct(ReferenceEqualityComparer.Instance);
                var distinctSemanticModels = allCompilations.Values.SelectMany(x => x.SourceFileGrouping.SourceFiles.Select(y => x.GetSemanticModel(y))).Distinct(ReferenceEqualityComparer.Instance);

                distinctSourceFiles.Should().HaveCount(4);
                distinctSemanticModels.Should().HaveCount(4);
            }

            // open the main file
            {
                compilationManager.OpenCompilation(uris.main, 1, fileDict[uris.main], "bicep");

                diagsReceived.Should().SatisfyRespectively(
                    x => x.Uri.ToUriEncoded().Should().Be(uris.main)
                );
                diagsReceived.Clear();
            }

            // open all files
            {
                compilationManager.OpenCompilation(uris.moduleA, 1, fileDict[uris.moduleA], "bicep");
                compilationManager.OpenCompilation(uris.moduleB, 1, fileDict[uris.moduleB], "bicep");
                compilationManager.OpenCompilation(uris.moduleC, 1, fileDict[uris.moduleC], "bicep");
                diagsReceived.Clear();

                EnsureSemanticModelsAndSourceFilesDeduplicated();
            }

            // upserting moduleA should only retrigger necessary recompilations
            {
                compilationManager.OpenCompilation(uris.moduleA, 2, fileDict[uris.moduleA], "bicep");

                diagsReceived.Should().SatisfyRespectively(
                    x => x.Uri.ToUriEncoded().Should().Be(uris.moduleA),
                    x => x.Uri.ToUriEncoded().Should().Be(uris.main)
                );
                diagsReceived.Clear();

                var compilations = GetCompilations();
                var moduleBSource = compilations[uris.moduleB].SourceFileGrouping.EntryPoint;
                var moduleBModel = compilations[uris.moduleB].GetSemanticModel(moduleBSource);

                compilations[uris.main].GetSemanticModel(moduleBSource).Should().BeSameAs(moduleBModel);
                compilations[uris.moduleA].GetSemanticModel(moduleBSource).Should().BeSameAs(moduleBModel);

                EnsureSemanticModelsAndSourceFilesDeduplicated();
            }

            // upserting moduleC should only retrigger necessary recompilations
            {
                compilationManager.OpenCompilation(uris.moduleC, 2, fileDict[uris.moduleC], "bicep");

                diagsReceived.Should().SatisfyRespectively(
                    x => x.Uri.ToUriEncoded().Should().Be(uris.moduleC),
                    x => x.Uri.ToUriEncoded().Should().Be(uris.main)
                );
                diagsReceived.Clear();

                EnsureSemanticModelsAndSourceFilesDeduplicated();
            }

            // upserting main should only retrigger necessary recompilations
            {
                compilationManager.OpenCompilation(uris.main, 3, fileDict[uris.main], "bicep");

                diagsReceived.Should().SatisfyRespectively(
                    x => x.Uri.ToUriEncoded().Should().Be(uris.main)
                );
                diagsReceived.Clear();

                EnsureSemanticModelsAndSourceFilesDeduplicated();
            }
        }

        [TestMethod]
        public void Updates_to_untitled_file_should_match_selected_language()
        {
            PublishDiagnosticsParams? receivedParams = null;

            var document = BicepCompilationManagerHelper.CreateMockDocument(p => receivedParams = p);
            var bicepFileUri = DocumentUri.File("untitled-1");
            var paramsFileUri = DocumentUri.File("untitled-2");
            var manager = GetTestBicepCompilationManager(document);

            // first gets should not return anything
            manager.GetCompilation(bicepFileUri).Should().BeNull();

            manager.GetCompilation(paramsFileUri).Should().BeNull();

            // open the untitled bicep file
            manager.OpenCompilation(bicepFileUri, BaseVersion, string.Empty, LanguageConstants.LanguageId);

            // should have received diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(bicepFileUri);
            receivedParams.Version.Should().Be(BaseVersion);
            receivedParams.Diagnostics.Should().BeEmpty();
            document.Invocations.Clear();

            // info should now be available for the file
            manager.GetCompilation(bicepFileUri).Should().NotBeNull();

            // open the untitled params file
            manager.OpenCompilation(paramsFileUri, BaseVersion, string.Empty, LanguageConstants.ParamsLanguageId);

            // info should now be available for the file
            manager.GetCompilation(paramsFileUri).Should().NotBeNull();

            // should have received diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(paramsFileUri);
            receivedParams.Version.Should().Be(BaseVersion);

            // just a "using" declaration diagnostic
            receivedParams.Diagnostics.Should().HaveCount(1);
            document.Invocations.Clear();

            // update the params file
            manager.UpdateCompilation(paramsFileUri, BaseVersion + 1, "param foo = 42");

            // should have received diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(paramsFileUri);
            receivedParams.Version.Should().Be(BaseVersion + 1);

            // just a "using" declaration diagnostic
            receivedParams.Diagnostics.Should().HaveCount(1);
            document.Invocations.Clear();

            // update the params file
            manager.UpdateCompilation(bicepFileUri, BaseVersion + 2, "param foo int\nparam bar string\n");

            // should have received diagnostics
            document.Verify(m => m.SendNotification(It.IsAny<PublishDiagnosticsParams>()), Times.Once);
            receivedParams.Should().NotBeNull();
            receivedParams!.Uri.Should().Be(bicepFileUri);
            receivedParams.Version.Should().Be(BaseVersion + 2);

            // just two "unused param" diagnostics
            receivedParams.Diagnostics.Should().HaveCount(2);
            document.Invocations.Clear();

            // close first file
            manager.CloseCompilation(bicepFileUri);

            manager.GetCompilation(bicepFileUri).Should().BeNull();

            // close second file
            manager.CloseCompilation(paramsFileUri);

            manager.GetCompilation(paramsFileUri).Should().BeNull();
        }

        private DocumentUri CreateUri(string languageId) => DocumentUri.File(this.TestContext.TestName + (languageId switch
        {
            LanguageConstants.LanguageId => LanguageConstants.LanguageFileExtension,
            LanguageConstants.ParamsLanguageId => LanguageConstants.ParamsFileExtension,
            _ => LanguageConstants.LanguageFileExtension
        }));
    }
}
