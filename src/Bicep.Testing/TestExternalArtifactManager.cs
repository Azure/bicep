// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Registries;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.RegistryClients.Oci.AzureSdk;
using Bicep.Core.RegistryClients.TemplateSpecs;
using Bicep.Core.SourceGraph;
using Bicep.Core.SourceLink;
using Bicep.IO.InMemory;
using Bicep.Testing.Fakes.ContainerRegistry;
using Bicep.Testing.Fakes.TemplateSpec;
using Bicep.Testing.IO;
using Bicep.Testing.Mocks;

namespace Bicep.Testing
{
    public class TestExternalArtifactManager
    {
        public record RegistryModulePublishArguments(string ModuleArtifactId, string ModuleContent, bool WithSource = false, string? DocumentationUri = null);

        private readonly FakeContainerRegistryClientFactory containerRegistryClientFactory;
        private readonly FakeTemplateSpecClient templateSpecClient;
        private readonly TestCompiler compiler;

        public TestExternalArtifactManager(TestCompiler? compiler = null)
        {
            this.containerRegistryClientFactory = new();
            this.templateSpecClient = new();
            this.compiler = (compiler ?? TestCompiler.ForMockFileSystemCompilation()).ConfigureServices(services => services.AddExternalArtifactManager(this));
        }

        public async Task PublishRegistryModule(string moduleArtifactId, string moduleContent, bool withSource = false, string? documentationUri = null)
        {
            var referenceFactory = this.compiler.GetService<IArtifactReferenceFactory>();
            var ociRegistry = this.compiler.GetService<OciArtifactRegistry>();
            var targetReference = referenceFactory.TryCreateModuleReference(DummyFileHandle.Default.Uri, moduleArtifactId).Unwrap() as OciArtifactReference
                ?? throw new InvalidOperationException($"Module '{moduleArtifactId}' must have an OCI publish target.");
            var compilationResult = await compiler.Compile(moduleContent);

            if (compilationResult.Template is null)
            {
                throw new InvalidOperationException($"Module {moduleArtifactId} has errors.");
            }

            BinaryData? sourceArchiveData = withSource ? SourceArchive.CreateFrom(compilationResult.Compilation.SourceFileGrouping).PackIntoBinaryData() : null;
            await ociRegistry.PublishModule(targetReference, ModuleArtifactPackage.FromTemplate(BinaryData.FromString(compilationResult.Template.ToString()), sourceArchiveData, documentationUri));
        }

        public async Task PublishRegistryModules(IEnumerable<RegistryModulePublishArguments> modules)
        {
            foreach (var module in modules)
            {
                await PublishRegistryModule(module.ModuleArtifactId, module.ModuleContent, module.WithSource, module.DocumentationUri);
            }
        }

        public async Task PublishRegistryModules(params RegistryModulePublishArguments[] modules) => await PublishRegistryModules(modules.AsEnumerable());

        public void UpsertTemplateSpec(string templateSpecId, string templateSpecContent)
        {
            this.templateSpecClient.UpsertTemplateSpec(templateSpecId, new(templateSpecContent));
        }

        public void UpsertTemplateSpec(MockTemplateSpecData templateSpec) => UpsertTemplateSpec(templateSpec.Id, templateSpec.Content);

        public void UpsertTemplateSpecs(IEnumerable<MockTemplateSpecData> templateSpecs)
        {
            foreach (var templateSpec in templateSpecs)
            {
                UpsertTemplateSpec(templateSpec);
            }
        }

        public void UpsertTemplateSpecs(params MockTemplateSpecData[] templateSpecs) => UpsertTemplateSpecs(templateSpecs.AsEnumerable());

        public async Task PublishExtension(MockExtensionData extension)
        {
            var referenceFactory = this.compiler.GetService<IArtifactReferenceFactory>();
            var ociRegistry = this.compiler.GetService<OciArtifactRegistry>();
            var extensionReference = referenceFactory.TryCreateExtensionReference(DummyFileHandle.Default.Uri, extension.ExtensionRepoReference).Unwrap() as OciArtifactReference
                ?? throw new InvalidOperationException($"Extension '{extension.ExtensionRepoReference}' must have an OCI publish target.");
            var extensionPackage = new ExtensionArtifactPackage(extension.TypesTgzData, []);

            await ociRegistry.PublishExtension(extensionReference, extensionPackage);
        }

        public async Task PublishExtensions(IEnumerable<MockExtensionData> extensions)
        {
            foreach (var extension in extensions)
            {
                await PublishExtension(extension);
            }
        }

        public async Task PublishExtensions(params MockExtensionData[] extensions) => await PublishExtensions(extensions.AsEnumerable());

        public void Register(TestServices services)
        {
            services.AddContainerRegistryClientFactory(this.containerRegistryClientFactory);
            services.AddTemplateSpecClientFactory(new FakeTemplateSpecClientFactory(this.templateSpecClient));
        }

        public IContainerRegistryClientFactory ContainerRegistryClientFactory => this.containerRegistryClientFactory;

        public ITemplateSpecClientFactory TemplateSpecClientFactory => new FakeTemplateSpecClientFactory(this.templateSpecClient);
    }
}
