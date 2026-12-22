// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Cache;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.FileSystem;
using Bicep.Core.Samples;
using Bicep.Core.SourceGraph;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Assertions;
using Bicep.Core.UnitTests.Features;
using Bicep.Core.UnitTests.Utils;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;
using Bicep.Testing;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bicep.Core.Samples.DataSet;

// default t\o showing bicep source
namespace Bicep.Core.IntegrationTests
{
    [TestClass]
    public class RegistryTests
    {
        private static ServiceBuilder Services => new();

        [NotNull]
        public TestContext? TestContext { get; set; }

        [TestMethod]
        public async Task InvalidRootCachePathShouldProduceReasonableErrors()
        {
            var dataSet = DataSets.Registry_LF;

            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);

            var fileUri = PathHelper.FilePathToFileUrl(Path.Combine(outputDirectory, DataSet.TestFileMain));

            var badCacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();

            badCacheDirectory.GetFile("file.txt").EnsureExists();
            badCacheDirectory = badCacheDirectory.GetDirectory("file.txt");

            // cache root points to a file
            var featureOverrides = BicepTestConstants.FeatureOverrides with
            {
                RegistryEnabled = true,
            };

            var artifactManager = new TestExternalArtifactManager(TestCompiler.ForMockFileSystemCompilation().WithFeatureOverrides<FeatureProviderOverrides, OverriddenFeatureProviderFactory>(featureOverrides));
            await dataSet.PublishAllDataSetArtifacts(artifactManager, publishSource: true);

            var services = Services
                .WithArtifactCache(badCacheDirectory)
                .WithFeatureOverrides(featureOverrides)
                .WithTestArtifactManager(artifactManager)
                .Build();

            var compiler = services.GetCompiler();
            var compilation = await compiler.CreateCompilation(fileUri.ToIOUri());

            var diagnostics = compilation.GetAllDiagnosticsByBicepFile();
            diagnostics.Should().HaveCount(2);
            var expectedErrorMessage = "Unable to restore the artifact with reference \"{0}\": Unable to create the local artifact directory \"";
            diagnostics[compilation.SourceFileGrouping.EntryPoint].ExcludingLinterDiagnostics().Should().SatisfyRespectively(
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:mock-registry-one.invalid/demo/plan:v2"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:mock-registry-one.invalid/demo/plan:v2"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:mock-registry-two.invalid/demo/site:v3"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:mock-registry-two.invalid/demo/site:v3"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "ts:00000000-0000-0000-0000-000000000000/test-rg/storage-spec:1.0"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "ts:00000000-0000-0000-0000-000000000000/test-rg/storage-spec:1.0"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "ts:11111111-1111-1111-1111-111111111111/prod-rg/vnet-spec:v2"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP062");
                    x.Message.Should().Be("The referenced declaration with name \"siteDeploy\" is not valid.");
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:port.invalid:5000/passthrough/port:v1"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:ipv4.invalid/passthrough/ipv4:v1"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:ipv4-port.invalid:5000/passthrough/ipv4port:v1"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:ipv6.invalid/passthrough/ipv6:v1"));
                },
                x =>
                {
                    x.Level.Should().Be(DiagnosticLevel.Error);
                    x.Code.Should().Be("BCP192");
                    x.Message.Should().StartWith(string.Format(expectedErrorMessage, "br:ipv6-port.invalid:5000/passthrough/ipv6port:v1"));
                });
        }

        [TestMethod]
        [DoNotParallelize()]
        public async Task ModuleRestoreContentionShouldProduceConsistentState()
        {
            var dataSet = DataSets.Registry_LF;

            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);
            var features = new FeatureProviderOverrides();

            var artifactManager = new TestExternalArtifactManager(TestCompiler.ForMockFileSystemCompilation().WithFeatureOverrides<FeatureProviderOverrides, OverriddenFeatureProviderFactory>(features));
            await dataSet.PublishAllDataSetArtifacts(artifactManager, publishSource: true);

            var services = Services
                .WithArtifactCache(TestContext)
                .WithFeatureOverrides(features)
                .WithTestArtifactManager(artifactManager)
                .Build();

            var restorer = services.Construct<IRemoteArtifactRestorer>();
            var referenceFactory = services.Construct<IArtifactReferenceFactory>();
            var dummyFile = CreateDummyReferencingFile(services);
            var moduleReferences = dataSet.RegistryModules.Values
                .OrderBy(m => m.Metadata.Target)
                .Select(m => TryGetModuleReference(referenceFactory, dummyFile, m.Metadata.Target).Unwrap())
                .ToImmutableList();

            moduleReferences.Should().HaveCount(7);

            // initially the cache should be empty.
            foreach (var moduleReference in moduleReferences)
            {
                restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.NotRestored>();
            }

            const int ConcurrentTasks = 10;
            var tasks = new List<Task<bool>>();
            for (int i = 0; i < ConcurrentTasks; i++)
            {
                tasks.Add(Task.Run(() => restorer.RestoreAsync(moduleReferences, RestoreMode.IfMissing)));
            }

            var result = await Task.WhenAll(tasks);
            result.Should().HaveCount(ConcurrentTasks);

            // modules should now be in the cache
            foreach (var moduleReference in moduleReferences)
            {
                var restoreState = restorer.GetRestoreState(moduleReference);
                var error = (restoreState as RemoteArtifactRestoreState.RestoreFailed)?.Error(DiagnosticBuilder.ForDocumentStart());

                restoreState.Should().BeOfType<RemoteArtifactRestoreState.Restored>($"code: {error?.Code}, message: {error?.Message}");
            }
        }

        [TestMethod]
        [DynamicData(nameof(GetModuleInfoData))]
        public async Task ModuleRestoreWithStuckFileLockShouldFailAfterTimeout(IEnumerable<ExternalModuleInfo> moduleInfos, int moduleCount, bool publishSource)
        {
            var dataSet = DataSets.Registry_LF;

            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);

            var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();
            var features = new FeatureProviderOverrides();

            var artifactManager = new TestExternalArtifactManager(TestCompiler.ForMockFileSystemCompilation().WithFeatureOverrides<FeatureProviderOverrides, OverriddenFeatureProviderFactory>(features));
            await dataSet.PublishAllDataSetArtifacts(artifactManager, publishSource: true);

            var services = Services
                .WithArtifactCache(cacheDirectory)
                .WithFeatureOverrides(features)
                .WithTestArtifactManager(artifactManager)
                .Build();

            var restorer = services.Construct<IRemoteArtifactRestorer>();
            var referenceFactory = services.Construct<IArtifactReferenceFactory>();
            var dummyFile = CreateDummyReferencingFile(services);

            var moduleReferences = moduleInfos
                .OrderBy(m => m.Metadata.Target)
                .Select(m => TryGetModuleReference(referenceFactory, dummyFile, m.Metadata.Target).IsSuccess(out var @ref) ? @ref : throw new AssertFailedException($"Invalid module target '{m.Metadata.Target}'."))
                .ToImmutableList();

            moduleReferences.Should().HaveCount(moduleCount);

            // initially the cache should be empty
            foreach (var moduleReference in moduleReferences)
            {
                restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.NotRestored>();
            }

            var moduleFile = GetEntryPoint(services, moduleReferences[0]);

            var moduleDirectory = moduleFile.GetParent().EnsureExists();
            var lockFile = moduleDirectory.GetFile("lock");

            var @lock = lockFile.TryLock();
            @lock.Should().NotBeNull();

            // let's try to restore a module while holding a lock
            using (@lock)
            {
                (await restorer.RestoreAsync(moduleReferences, RestoreMode.IfMissing)).Should().BeTrue();
            }

            // the first module should have failed due to a timeout
            var failureBuilder = restorer.GetRestoreState(moduleReferences[0]).Should().BeOfType<RemoteArtifactRestoreState.RestoreFailed>().Subject.Error;
            using (new AssertionScope())
            {
                failureBuilder!.Should().HaveCode("BCP192");
                failureBuilder!.Should().HaveMessageStartWith($"Unable to restore the artifact with reference \"{moduleReferences[0].FullyQualifiedReference}\": Exceeded the timeout of \"00:00:30\" to acquire the lock on file \"");
            }

            // all other modules should have succeeded
            foreach (var moduleReference in moduleReferences.Skip(1))
            {
                restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.Restored>();
            }
        }

        [TestMethod]
        [DynamicData(nameof(GetModuleInfoData))]
        public async Task ForceModuleRestoreWithStuckFileLockShouldFailAfterTimeout(IEnumerable<ExternalModuleInfo> moduleInfos, int moduleCount, bool publishSource)
        {
            var dataSet = DataSets.Registry_LF;

            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);
            var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();
            var features = new FeatureProviderOverrides();

            var artifactManager = new TestExternalArtifactManager(TestCompiler.ForMockFileSystemCompilation().WithFeatureOverrides<FeatureProviderOverrides, OverriddenFeatureProviderFactory>(features));
            await dataSet.PublishAllDataSetArtifacts(artifactManager, publishSource: true);

            var services = Services
                .WithArtifactCache(cacheDirectory)
                .WithFeatureOverrides(features)
                .WithTestArtifactManager(artifactManager)
                .Build();

            var restorer = services.Construct<IRemoteArtifactRestorer>();
            var referenceFactory = services.Construct<IArtifactReferenceFactory>();
            var dummyFile = CreateDummyReferencingFile(services);

            var moduleReferences = moduleInfos
                .OrderBy(m => m.Metadata.Target)
                .Select(m => TryGetModuleReference(referenceFactory, dummyFile, m.Metadata.Target).IsSuccess(out var @ref) ? @ref : throw new AssertFailedException($"Invalid module target '{m.Metadata.Target}'."))
                .ToImmutableList();

            moduleReferences.Should().HaveCount(moduleCount);

            // initially the cache should be empty
            foreach (var moduleReference in moduleReferences)
            {
                restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.NotRestored>();
            }

            var moduleFile = GetEntryPoint(services, moduleReferences[0]);

            var moduleDirectory = moduleFile.GetParent().EnsureExists();
            var lockFile = moduleDirectory.GetFile("lock");

            var @lock = lockFile.TryLock();
            @lock.Should().NotBeNull();

            // let's try to restore a module while holding a lock
            using (@lock)
            {
                (await restorer.RestoreAsync(moduleReferences, RestoreMode.Force)).Should().BeTrue();
            }

            // REF: FileLockTests.cs/FileLockShouldNotThrowIfLockFileIsDeleted()
            // Delete will succeed on Linux and Mac due to advisory nature of locks there
            using (new AssertionScope())
            {
#if WINDOWS_BUILD
                var failureBuilder = restorer.GetRestoreState(moduleReferences[0]).Should().BeOfType<RemoteArtifactRestoreState.RestoreFailed>().Subject.Error;

                failureBuilder!.Should().HaveCode("BCP233");
                failureBuilder!.Should().HaveMessageStartWith($"Unable to delete the module with reference \"{moduleReferences[0].FullyQualifiedReference}\" from cache: Exceeded the timeout of \"00:00:30\" for the lock on file \"{lockFile.Uri}\" to be released.");
#else
                restorer.GetRestoreState(moduleReferences[0]).Should().BeOfType<RemoteArtifactRestoreState.Restored>();
#endif

                // all other modules should have succeeded
                foreach (var moduleReference in moduleReferences.Skip(1))
                {
                    restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.Restored>();
                }
            }

        }

        [TestMethod]
        [DynamicData(nameof(GetModuleInfoData))]
        public async Task ForceModuleRestoreShouldRestoreAllModules(IEnumerable<ExternalModuleInfo> moduleInfos, int moduleCount, bool publishSource)
        {
            var dataSet = DataSets.Registry_LF;

            var outputDirectory = dataSet.SaveFilesToTestDirectory(TestContext);

            var cacheDirectory = FileHelper.GetCacheRootDirectory(TestContext).EnsureExists();
            var features = new FeatureProviderOverrides();

            var artifactManager = new TestExternalArtifactManager(TestCompiler.ForMockFileSystemCompilation().WithFeatureOverrides<FeatureProviderOverrides, OverriddenFeatureProviderFactory>(features));
            await dataSet.PublishAllDataSetArtifacts(artifactManager, publishSource: true);

            var services = Services
                .WithArtifactCache(cacheDirectory)
                .WithTestArtifactManager(artifactManager)
                .Build();

            var restorer = services.Construct<IRemoteArtifactRestorer>();
            var referenceFactory = services.Construct<IArtifactReferenceFactory>();
            var dummyFile = CreateDummyReferencingFile(services);

            var moduleReferences = moduleInfos
                .OrderBy(m => m.Metadata.Target)
                .Select(m => TryGetModuleReference(referenceFactory, dummyFile, m.Metadata.Target).IsSuccess(out var @ref) ? @ref : throw new AssertFailedException($"Invalid module target '{m.Metadata.Target}'."))
                .ToImmutableList();

            moduleReferences.Should().HaveCount(moduleCount);

            // initially the cache should be empty
            foreach (var moduleReference in moduleReferences)
            {
                restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.NotRestored>();
            }

            GetEntryPoint(services, moduleReferences[0]).GetParent().EnsureExists();

            (await restorer.RestoreAsync(moduleReferences, RestoreMode.Force)).Should().BeTrue();

            // all other modules should have succeeded
            foreach (var moduleReference in moduleReferences)
            {
                restorer.GetRestoreState(moduleReference).Should().BeOfType<RemoteArtifactRestoreState.Restored>();
            }
        }

        public static IEnumerable<object[]> GetModuleInfoData()
        {
            yield return new object[] { DataSets.Registry_LF.RegistryModules.Values, 7, false /* publishSource */ };
            yield return new object[] { DataSets.Registry_LF.RegistryModules.Values, 7, true };
            yield return new object[] { DataSets.Registry_LF.TemplateSpecs.Values, 2, false };
            yield return new object[] { DataSets.Registry_LF.TemplateSpecs.Values, 2, true };
        }

        private static BicepFile CreateDummyReferencingFile(IDependencyHelper dependencyHelper)
        {
            var sourceFileFactory = dependencyHelper.Construct<ISourceFileFactory>();

            return sourceFileFactory.CreateBicepFile(DummyFileHandle.Default, "");
        }

        private static IFileHandle GetEntryPoint(IDependencyHelper dependencyHelper, RemoteArtifactReference reference) =>
            // The entry point's path, whether or not the artifact is restored yet.
            reference switch
            {
                OciArtifactReference oci => new OciModuleArtifactCacheEntry(oci.AddressComponents, oci.Context.CacheRootDirectory).MainTemplateFile,
                TemplateSpecArtifactReference templateSpec => new TemplateSpecArtifactCacheEntry(templateSpec.SubscriptionId, templateSpec.ResourceGroupName, templateSpec.TemplateSpecName, templateSpec.Version, templateSpec.Context.CacheRootDirectory).MainTemplateSpecFile,
                _ => throw new InvalidOperationException($"Unexpected reference type '{reference.GetType().Name}'."),
            };

        private static ResultWithDiagnosticBuilder<RemoteArtifactReference> TryGetModuleReference(IArtifactReferenceFactory referenceFactory, BicepSourceFile referencingFile, string reference) =>
            referenceFactory.TryCreateModuleReference(referencingFile.FileHandle.Uri, reference).Transform(x => (RemoteArtifactReference)x);
    }
}
