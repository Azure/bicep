// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Catalog.Brm;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.FileSystem;
using Bicep.Core.Semantics;
using Bicep.Core.SourceGraph;
using Bicep.Core.SourceLink;
using Bicep.Core.Syntax;
using Bicep.Core.UnitTests;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Features.Custom.ModuleRestore;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using OmniSharp.Extensions.LanguageServer.Protocol;

namespace Bicep.LangServer.IntegrationTests.Registry
{
    [TestClass]
    public class ModuleRestoreSchedulerTests
    {
        private static readonly MockRepository Repository = new(MockBehavior.Strict);

        [TestMethod]
        public async Task DisposeAfterCreateShouldNotThrow()
        {
            var restorer = Repository.Create<IRemoteArtifactRestorer>();
            await using var scheduler = new ModuleRestoreScheduler(restorer.Object, NullLogger<ModuleRestoreScheduler>.Instance);
            // intentional extra call to dispose()
            await scheduler.DisposeAsync();
        }

        [TestMethod]
        public async Task DisposeAfterStartShouldNotThrow()
        {
            var restorer = Repository.Create<IRemoteArtifactRestorer>();
            await using (var scheduler = new ModuleRestoreScheduler(restorer.Object, NullLogger<ModuleRestoreScheduler>.Instance))
            {
                scheduler.Start();

                // intentional extra call to dispose()
                await scheduler.DisposeAsync();
            }

            await using (var scheduler = new ModuleRestoreScheduler(restorer.Object, NullLogger<ModuleRestoreScheduler>.Instance))
            {
                await Task.Yield();
                await Task.Delay(TimeSpan.FromSeconds(1));

                scheduler.Start();
            }
        }

        [TestMethod]
        public async Task PublicMethodsShouldThrowAfterDispose()
        {
            var restorer = Repository.Create<IRemoteArtifactRestorer>();
            var scheduler = new ModuleRestoreScheduler(restorer.Object, NullLogger<ModuleRestoreScheduler>.Instance);
            await scheduler.DisposeAsync();

            Action startFail = () => scheduler.Start();
            startFail.Should().Throw<ObjectDisposedException>();

            Action requestFail = () => scheduler.RequestModuleRestore(Repository.Create<ICompilationManager>().Object, DocumentUri.From("untitled://one"), []);
            requestFail.Should().Throw<ObjectDisposedException>();
        }

        [TestMethod]
        public async Task RestoreShouldBeScheduledAsRequested()
        {
            var mockRegistry = new MockRegistry();
            var restorer = new RemoteArtifactRestorer([mockRegistry], Mock.Of<IBrmMetadataProvider>());

            var firstUri = DocumentUri.From("foo://one");
            var firstSource = new TaskCompletionSource<bool>();

            var secondUri = DocumentUri.From("foo://two");
            var secondSource = new TaskCompletionSource<bool>();

            var thirdUri = DocumentUri.From("foo://three");
            var thirdSource = new TaskCompletionSource<bool>();

            var compilationManager = Repository.Create<ICompilationManager>();
            compilationManager.Setup(m => m.RefreshCompilation(firstUri, false)).Callback<DocumentUri, bool>((uri, _) => firstSource.SetResult(true));
            compilationManager.Setup(m => m.RefreshCompilation(secondUri, false)).Callback<DocumentUri, bool>((uri, _) => secondSource.SetResult(true));
            compilationManager.Setup(m => m.RefreshCompilation(thirdUri, false)).Callback<DocumentUri, bool>((uri, _) => thirdSource.SetResult(true));

            var firstFileSet = CreateArtifactReferences(mockRegistry, "one", "two");
            var secondFileSet = CreateArtifactReferences(mockRegistry, "three", "four");
            var thirdFileSet = CreateArtifactReferences(mockRegistry, "five", "six");

            await using (var scheduler = new ModuleRestoreScheduler(restorer, NullLogger<ModuleRestoreScheduler>.Instance))
            {
                scheduler.RequestModuleRestore(compilationManager.Object, firstUri, firstFileSet);
                scheduler.RequestModuleRestore(compilationManager.Object, secondUri, secondFileSet);

                // start processing, which will immediately pick up all the items in the queue
                scheduler.Start();

                // wait until both compilation managers are notified
                await IntegrationTestHelper.WithTimeoutAsync(Task.WhenAll(firstSource.Task, secondSource.Task));

                if (mockRegistry.ModuleRestores.TryPop(out var initialRefs))
                {
                    mockRegistry.ModuleRestores.Should().NotBeEmpty();
                    initialRefs.Select(mr => mr.FullyQualifiedReference).Should().BeEquivalentTo("mock:three", "mock:four");
                }
                else
                {
                    throw new AssertFailedException("Scheduler did not perform the expected restores.");
                }

                if (mockRegistry.ModuleRestores.TryPop(out var secondRefs))
                {
                    mockRegistry.ModuleRestores.Should().BeEmpty();
                    secondRefs.Select(mr => mr.FullyQualifiedReference).Should().BeEquivalentTo("mock:one", "mock:two");
                }
                else
                {
                    throw new AssertFailedException("Scheduler did not perform the expected restores.");
                }

                // request more restores
                mockRegistry.ModuleRestores.Should().BeEmpty();
                scheduler.RequestModuleRestore(compilationManager.Object, thirdUri, thirdFileSet);

                // wait for completion
                await IntegrationTestHelper.WithTimeoutAsync(thirdSource.Task);

                if (mockRegistry.ModuleRestores.TryPop(out var followingRefs))
                {
                    mockRegistry.ModuleRestores.Should().BeEmpty();
                    followingRefs.Select(mr => mr.FullyQualifiedReference).Should().BeEquivalentTo("mock:five", "mock:six");
                }
                else
                {
                    throw new AssertFailedException("Scheduler did not perform the expected restores.");
                }
            }
        }

        [TestMethod]
        public async Task FailedRestoreShouldNotStopLaterRestores()
        {
            var failingReferences = CreateArtifactReferences(new MockRegistry(), "failing");
            var succeedingReferences = CreateArtifactReferences(new MockRegistry(), "succeeding");
            var restorer = Repository.Create<IRemoteArtifactRestorer>();
            restorer.Setup(m => m.RestoreAsync(It.Is<IEnumerable<RemoteArtifactReference>>(references => references.SequenceEqual(failingReferences)), RestoreMode.IfMissing)).ThrowsAsync(new InvalidOperationException("Restore failed."));
            restorer.Setup(m => m.RestoreAsync(It.Is<IEnumerable<RemoteArtifactReference>>(references => references.SequenceEqual(succeedingReferences)), RestoreMode.IfMissing)).ReturnsAsync(true);

            var succeedingUri = DocumentUri.From("foo://succeeding");
            var refreshed = new TaskCompletionSource<bool>();
            var compilationManager = Repository.Create<ICompilationManager>();
            compilationManager.Setup(m => m.RefreshCompilation(succeedingUri, false)).Callback(() => refreshed.SetResult(true));

            await using var scheduler = new ModuleRestoreScheduler(restorer.Object, NullLogger<ModuleRestoreScheduler>.Instance);
            scheduler.Start();
            scheduler.RequestModuleRestore(compilationManager.Object, DocumentUri.From("foo://failing"), failingReferences);
            scheduler.RequestModuleRestore(compilationManager.Object, succeedingUri, succeedingReferences);

            await IntegrationTestHelper.WithTimeoutAsync(refreshed.Task);
        }

        private static ImmutableArray<RemoteArtifactReference> CreateArtifactReferences(MockRegistry mockRegistry, params string[] references) => references
            .Select(x => (RemoteArtifactReference)new MockArtifactRef(BicepTestConstants.DummyBicepFile, x))
            .ToImmutableArray();

        private class MockRegistry : IRemoteArtifactRegistry
        {
            public ConcurrentStack<IEnumerable<RemoteArtifactReference>> ModuleRestores { get; } = new();

            public ImmutableArray<string> Schemes { get; } = ["mock"];

            public bool CanHandle(RemoteArtifactReference reference) => reference is MockArtifactRef;

            public Artifact? TryOpen(RemoteArtifactReference _) => null;

            public Task<IDictionary<RemoteArtifactReference, DiagnosticBuilder.DiagnosticBuilderDelegate>> RestoreAsync(IEnumerable<RemoteArtifactReference> references, RestoreMode mode)
            {
                this.ModuleRestores.Push(references);
                return Task.FromResult<IDictionary<RemoteArtifactReference, DiagnosticBuilder.DiagnosticBuilderDelegate>>(new Dictionary<RemoteArtifactReference, DiagnosticBuilder.DiagnosticBuilderDelegate>());
            }
        }

        private class MockArtifactRef : RemoteArtifactReference
        {
            public MockArtifactRef(BicepSourceFile referencingFile, string value)
                : base(TemplateSpecArtifactContext.Create(referencingFile.LoadConfiguration(), BicepTestConstants.EmptyEnvironmentSettings.ArtifactCacheDirectory.Unwrap()), ArtifactType.Module)
            {
                this.Value = value;
            }

            public string Value { get; }

            public override string FullyQualifiedReference => $"mock:{this.Value}";

            public override string UnqualifiedReference => this.Value;
        }

    }
}
