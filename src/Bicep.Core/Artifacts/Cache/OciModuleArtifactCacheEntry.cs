// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Artifacts.References;
using Bicep.Core.RegistryClients.Oci;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Cache
{
    public sealed class OciModuleArtifactCacheEntry : OciArtifactCacheEntry
    {
        public OciModuleArtifactCacheEntry(IOciArtifactAddressComponents address, IDirectoryHandle rootCacheDirectory)
            : base(address, rootCacheDirectory)
        {
        }

        public IFileHandle MainTemplateFile => this.GetFile("main.json");

        public IFileHandle SourceTgzFile => this.GetFile("source.tgz");

        protected override IFileHandle ContentFile => this.MainTemplateFile;

        public override ModuleArtifact Open(ArtifactReference reference) => new(reference, this.MainTemplateFile, ModuleTemplateKind.ArmTemplate, this.SourceTgzFile);

        /// <summary>
        /// Writes a pulled module into the cache, unless another compilation already has.
        /// </summary>
        public Task WriteAsync(ModuleArtifactPackage package, OciArtifactPayload payload) => this.WriteAsync(payload, () =>
        {
            WriteCacheFile(this.MainTemplateFile, stream => stream.Write(package.Template.ToMemory().Span));

            if (package.Sources is { } sources)
            {
                WriteCacheFile(this.SourceTgzFile, stream => stream.Write(sources.ToMemory().Span));
            }
        });
    }
}
