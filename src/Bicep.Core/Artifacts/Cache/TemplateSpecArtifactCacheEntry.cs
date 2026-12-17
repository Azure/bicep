// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Artifacts.References;
using Bicep.IO.Abstraction;

namespace Bicep.Core.Artifacts.Cache
{
    /// <summary>
    /// The cache entry of a Template Spec: <c>ts/&lt;subscription&gt;/&lt;resource group&gt;/&lt;name&gt;/&lt;version&gt;/</c> under
    /// the cache root, in lower case.
    /// </summary>
    public class TemplateSpecArtifactCacheEntry : ArtifactCacheEntry
    {
        public TemplateSpecArtifactCacheEntry(string subscriptionId, string resourceGroupName, string templateSpecName, string version, IDirectoryHandle rootCacheDirectory)
            : base(rootCacheDirectory.GetDirectory($"{ArtifactSchemes.TemplateSpecs}/{subscriptionId}/{resourceGroupName}/{templateSpecName}/{version}".ToLowerInvariant()), rootCacheDirectory)
        {
        }

        public IFileHandle MainTemplateSpecFile => this.GetFile("main.json");

        public override bool IsComplete => IsCacheFilePresent(this.MainTemplateSpecFile);

        public override ModuleArtifact Open(ArtifactReference reference) => new(reference, this.MainTemplateSpecFile, ModuleTemplateKind.TemplateSpec);

        /// <summary>
        /// Writes a downloaded Template Spec into the cache, unless another compilation already has.
        /// </summary>
        public Task WriteAsync(string templateSpecContent) => this.WriteAsync(() => WriteCacheFile(this.MainTemplateSpecFile, stream =>
        {
            using var writer = new StreamWriter(stream, leaveOpen: true);
            writer.Write(templateSpecContent);
        }));
    }
}
