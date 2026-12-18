// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using Bicep.Core.Artifacts.Redirects;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.Features;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.InMemory;

namespace Bicep.Core.SourceGraph
{
    public abstract class BicepSourceFile : ISourceFile
    {
        private readonly IBicepConfigurationManager configurationManager;
        private readonly IFeatureProviderFactory featureProviderFactory;
        private readonly IAuxiliaryFileCache auxiliaryFileCache;
        private readonly ArtifactReferenceResolver referenceResolver;
        private readonly LocalPathResolver localPathResolver;
        private readonly ConcurrentBag<IOUri> referencedAuxiliaryFileUris;

        protected BicepSourceFile(
            IFileHandle fileHandle,
            ImmutableArray<int> lineStarts,
            ProgramSyntax programSyntax,
            IBicepConfigurationManager configurationManager,
            IFeatureProviderFactory featureProviderFactory,
            IAuxiliaryFileCache auxiliaryFileCache,
            ArtifactReferenceResolver referenceResolver,
            LocalPathResolver localPathResolver,
            IDiagnosticLookup lexingErrorLookup,
            IDiagnosticLookup parsingErrorLookup)
        {
            this.FileHandle = fileHandle;
            this.LineStarts = lineStarts;
            this.ProgramSyntax = programSyntax;
            this.Hierarchy = SyntaxHierarchy.Build(ProgramSyntax);
            this.configurationManager = configurationManager;
            this.featureProviderFactory = featureProviderFactory;
            this.auxiliaryFileCache = auxiliaryFileCache;
            this.referenceResolver = referenceResolver;
            this.localPathResolver = localPathResolver;
            this.referencedAuxiliaryFileUris = [];
            this.LexingErrorLookup = lexingErrorLookup;
            this.ParsingErrorLookup = parsingErrorLookup;
            this.DisabledDiagnosticsCache = new DisabledDiagnosticsCache(ProgramSyntax, lineStarts);
        }

        protected BicepSourceFile(BicepSourceFile original)
        {
            this.FileHandle = original.FileHandle;
            this.LineStarts = original.LineStarts;
            this.ProgramSyntax = original.ProgramSyntax;
            this.Hierarchy = original.Hierarchy;
            this.configurationManager = original.configurationManager;
            this.featureProviderFactory = original.featureProviderFactory;
            this.auxiliaryFileCache = original.auxiliaryFileCache;
            this.referenceResolver = original.referenceResolver;
            this.localPathResolver = original.localPathResolver;
            this.referencedAuxiliaryFileUris = [.. original.referencedAuxiliaryFileUris];
            this.LexingErrorLookup = original.LexingErrorLookup;
            this.ParsingErrorLookup = original.ParsingErrorLookup;
            this.DisabledDiagnosticsCache = original.DisabledDiagnosticsCache;
        }

        public IFileHandle FileHandle { get; }

        public ImmutableArray<int> LineStarts { get; }

        public ProgramSyntax ProgramSyntax { get; }

        public string Text => ProgramSyntax.ToString();

        public abstract BicepSourceFileKind FileKind { get; }

        public ISyntaxHierarchy Hierarchy { get; }

        public IBicepConfiguration LoadConfiguration() => this.configurationManager.GetEffectiveConfiguration(this.FileHandle.Uri);

        public IFeatureProvider LoadFeatures() => this.featureProviderFactory.GetFeatureProvider(this.FileHandle.Uri);

        public IDiagnosticLookup LexingErrorLookup { get; }

        public IDiagnosticLookup ParsingErrorLookup { get; }

        public DisabledDiagnosticsCache DisabledDiagnosticsCache { get; }

        public abstract BicepSourceFile ShallowClone();

        /// <summary>
        /// Loads the file named by the path argument of a load function, such as <c>loadTextContent()</c>: a relative path,
        /// or (with the <c>artifactAliasesAndRedirects</c> experimental feature) a <c>file:</c> path or a file alias.
        /// </summary>
        public ResultWithDiagnosticBuilder<AuxiliaryFile> TryLoadAuxiliaryFile(string referenceText)
        {
            if (this.FileHandle is DummyFileHandle)
            {
                // This is only invoked when building SnippetCache. The error is swallowed.
                return new(x => x.ErrorOccurredReadingFile("Cannot load auxiliary file from dummy file handle"));
            }

            return this.referenceResolver
                .TryResolveAuxiliaryFile(this.FileHandle.Uri, referenceText)
                .Transform(resolution => this.TryReadAuxiliaryFile(resolution.Reference.File));
        }

        public ArtifactRedirect? TryGetAuxiliaryFileRedirect(string referenceText) =>
            this.FileHandle is not DummyFileHandle &&
            this.referenceResolver.TryResolveAuxiliaryFile(this.FileHandle.Uri, referenceText).IsSuccess(out var resolution)
                ? resolution.Redirect
                : null;

        private ResultWithDiagnosticBuilder<AuxiliaryFile> TryReadAuxiliaryFile(IFileHandle fileHandle)
        {
            this.referencedAuxiliaryFileUris.Add(fileHandle.Uri);

            return this.auxiliaryFileCache.GetOrAdd(fileHandle.Uri, () => fileHandle
                .TryReadBinaryData()
                .Transform(data => new AuxiliaryFile(fileHandle.Uri, data)));
        }

        /// <summary>
        /// Lists the files in the directory named by the path argument of <c>loadDirectoryFileInfo()</c>. The path is resolved
        /// the same way as in <see cref="TryLoadAuxiliaryFile"/>, but it's never redirected: a redirect key that matches it is an
        /// error, rather than being silently ignored.
        /// </summary>
        public ResultWithDiagnosticBuilder<IEnumerable<IOUri>> TryListFilesInAuxiliaryDirectory(string referenceText, string searchPattern = "")
        {
            if (this.FileHandle is DummyFileHandle)
            {
                // This is only invoked when building SnippetCache. The error is swallowed.
                return new(x => x.ErrorOccurredReadingFile("Cannot load auxiliary file from dummy file handle"));
            }

            // Resolving first reports a registry reference (BCP466) rather than a key that matches it.
            if (!this.localPathResolver.TryResolveAuxiliaryPath(this.FileHandle.Uri, referenceText).IsSuccess(out var path, out var failureBuilder))
            {
                return new(failureBuilder);
            }

            if (this.referenceResolver.MatchesRedirect(this.FileHandle.Uri, referenceText))
            {
                return new(x => x.RedirectNotSupportedForDirectory(referenceText));
            }

            var directoryHandle = path.GetDirectory();
            if (!directoryHandle.Exists())
            {
                if (path.Path is { } relativePath && path.Directory.GetFile(relativePath).Exists())
                {
                    return new(x => x.FoundFileInsteadOfDirectory(referenceText));
                }

                return new(x => x.DirectoryDoesNotExist(referenceText));
            }

            try
            {
                var handles = directoryHandle.EnumerateFiles(searchPattern);
                return new(handles.Select(x => x.Uri));
            }
            catch (Exception ex)
            {
                return new(x => x.ErrorOccuredBrowsingDirectory(ex.Message));
            }
        }


        public FrozenSet<IOUri> GetReferencedAuxiliaryFileUris() => this.referencedAuxiliaryFileUris.ToFrozenSet();

        public bool IsReferencingAuxiliaryFile(IOUri uri) => this.referencedAuxiliaryFileUris.Contains(uri);
    }
}
