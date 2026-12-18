// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Diagnostics;
using Bicep.Core.Extensions;
using Bicep.Core.SourceLink;
using Bicep.IO.Abstraction;
using Bicep.LanguageServer.Features.Language.Definition;
using MediatR;
using OmniSharp.Extensions.JsonRpc;

namespace Bicep.LanguageServer.Features.Language.DocumentLink
{
    [Method(BicepExternalSourceRequestHandler.BicepExternalSourceLspMethodName, Direction.ClientToServer)]
    public record BicepExternalSourceParams(
        string Target, // The module reference to display sources for
        string? requestedSourceFile = null // The relative source path of the file in the module to get source for (main.json if null))
    ) : IRequest<BicepExternalSourceResponse>;

    public record BicepExternalSourceResponse(string? Content, string? Error = null);

    /// <summary>
    /// Handles textDocument/bicepExternalSource LSP requests. These are sent by clients that are resolving contents of document URIs using the bicep-extsrc: scheme.
    /// The BicepDefinitionHandler returns such URIs when definitions are inside modules that reside in the local module cache.
    /// </summary>
    public class BicepExternalSourceRequestHandler : IJsonRpcRequestHandler<BicepExternalSourceParams, BicepExternalSourceResponse>
    {
        public const string BicepExternalSourceLspMethodName = "textDocument/bicepExternalSource";

        private readonly IRemoteArtifactRestorer restorer;
        private readonly IRemoteArtifactContextFactory remoteArtifactContextFactory;

        public BicepExternalSourceRequestHandler(
            IRemoteArtifactRestorer restorer,
            IRemoteArtifactContextFactory remoteArtifactContextFactory)
        {
            this.restorer = restorer;
            this.remoteArtifactContextFactory = remoteArtifactContextFactory;
        }

        public Task<BicepExternalSourceResponse> Handle(BicepExternalSourceParams request, CancellationToken cancellationToken)
        {
            // If any of the following paths results in an exception being thrown (and surfaced client-side to the user),
            // it indicates a code defect client or server-side.
            // In normal operation, the user should never see them regardless of how malformed their code is.
            //
            // The target is a stored, fully qualified "br:" reference (see ExternalSourceReference.ToUri), so it is parsed
            // directly: aliases, relative paths and redirects never apply to it.
            var address = ArtifactAddress.Parse(request.Target);
            if (address is ArtifactAddress.Path)
            {
                return Task.FromResult(new BicepExternalSourceResponse(null,
                    $"The specified module reference '{request.Target}' refers to a local module which is not supported by {BicepExternalSourceLspMethodName} requests."));
            }

            if (!ExternalSourceReference.GetOciArtifactContext(this.remoteArtifactContextFactory).IsSuccess(out var context, out var contextError))
            {
                return Task.FromResult(new BicepExternalSourceResponse(null, contextError(DiagnosticBuilder.ForDocumentStart()).Message));
            }

            if (address is not ArtifactAddress.SchemeQualified { Scheme: ArtifactSchemes.Br, Body: var body } ||
                !OciArtifactReference.TryParse(context, ArtifactType.Module, aliasContext: null, ArtifactSchemes.Br, body).IsSuccess(out var ociModuleReference))
            {
                return Task.FromResult(new BicepExternalSourceResponse(null,
                    $"The client specified an invalid module reference '{request.Target}'."));
            }

            var moduleReference = ociModuleReference;

            ModuleArtifact artifact;
            switch (restorer.GetRestoreState(moduleReference))
            {
                case RemoteArtifactRestoreState.Restored { Artifact: ModuleArtifact restored }:
                    artifact = restored;
                    break;
                case RemoteArtifactRestoreState.RestoreFailed failed:
                    return Task.FromResult(new BicepExternalSourceResponse(null, failed.Error(DiagnosticBuilder.ForDocumentStart()).Message));
                default:
                    return Task.FromResult(new BicepExternalSourceResponse(null,
                        $"The module '{moduleReference.FullyQualifiedReference}' has not been restored."));
            }

            var success = artifact.TryGetSources().IsSuccess(out var sourceArchive, out var ex);

            if (request.requestedSourceFile is { })
            {
                if (success)
                {
                    Debug.Assert(sourceArchive is { });
                    var requestedFile = sourceArchive.FindSourceFile(request.requestedSourceFile);
                    return Task.FromResult(new BicepExternalSourceResponse(requestedFile.Contents));
                }
                else if (ex is SourceNotAvailableException)
                {
                    // Fall through
                }
                else
                {
                    Debug.Assert(ex is { });
                    return Task.FromResult(new BicepExternalSourceResponse(null, ex.Message));
                }
            }

            // No sources available, or specifically requesting the compiled main.json (requestedSourceFile=null).
            // Return the compiled JSON (main.json).
            var mainTemplateFile = artifact.EntryPoint;
            if (!mainTemplateFile.TryReadAllText().IsSuccess(out var contents, out var failureBuilder))
            {
                var message = failureBuilder(DiagnosticBuilder.ForDocumentStart()).Message;
                return Task.FromResult(new BicepExternalSourceResponse(null, $"Unable to read file '{mainTemplateFile.Uri}'. {message}"));
            }

            return Task.FromResult(new BicepExternalSourceResponse(contents));
        }

        /// <summary>
        /// Creates a bicep-extsrc: URI for a given module's source file to give to the client to use as a document URI.  (Client will then
        ///   ask for us the source code via a textDocument/externalSource request).
        /// </summary>
        /// <param name="reference">The module reference</param>
        /// <param name="sourceArchive">The source archive for the module, if sources are available</param>
        /// <returns>A bicep-extsrc: URI</returns>
        public static Uri GetRegistryModuleSourceLinkUri(OciArtifactReference reference, SourceArchive? sourceArchive)
        {
            return new ExternalSourceReference(reference, sourceArchive).ToUri();
        }

        public static Uri GetTemplateSpecSourceLinkUri(TemplateSpecArtifactReference reference)
        {
            var uriBuilder = new UriBuilder($"{LangServerConstants.ExternalSourceFileScheme}:{Uri.EscapeDataString(reference.FullyQualifiedReference)}")
            {
                Query = Uri.EscapeDataString(reference.FullyQualifiedReference),
            };

            return uriBuilder.Uri;
        }

    }
}
