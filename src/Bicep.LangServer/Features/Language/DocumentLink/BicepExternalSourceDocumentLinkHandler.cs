// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Reactive;
using Azure.Deployments.Core.Diagnostics;
using Bicep.Core.Artifacts;
using Bicep.Core.Artifacts.References;
using Bicep.Core.Artifacts.Resolution;
using Bicep.Core.Artifacts.Restore;
using Bicep.Core.Diagnostics;
using Bicep.Core.SourceLink;
using Bicep.Core.Utils;
using Bicep.LanguageServer.Extensions;
using OmniSharp.Extensions.JsonRpc.Server.Messages;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Window;
using static Bicep.Core.Diagnostics.DiagnosticBuilder;
using LspClientCapabilities = OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities.ClientCapabilities;
using LspDocumentLink = OmniSharp.Extensions.LanguageServer.Protocol.Models.DocumentLink;

namespace Bicep.LanguageServer.Features.Language.DocumentLink
{
#nullable disable // The generated code is not yet nullable-aware, this disables #nullable for the generated code to fix that

    public partial record ExternalSourceDocumentLinkData : IHandlerIdentity
    {
        public string TargetArtifactId { get; init; }
        // A link to the main.json file in the outer module's source.tgz file, in case we can't get to the nested module's source
        public string CompiledJsonLink { get; init; }

        public ExternalSourceDocumentLinkData(string targetArtifactId, string compiledJsonLink)
        {
            TargetArtifactId = targetArtifactId;
            this.CompiledJsonLink = compiledJsonLink;
        }
    }

#nullable restore

    /// <summary>
    /// This handles the case where the document is a source file from an external module, and we've been asked to return nested links within it (to files local to that module or to other external modules)
    /// </summary>
    public class BicepExternalSourceDocumentLinkHandler(IRemoteArtifactRestorer restorer, ILanguageServerFacade Server, IRemoteArtifactContextFactory remoteArtifactContextFactory)
        : DocumentLinkHandlerBase<ExternalSourceDocumentLinkData>
    {
        protected override Task<DocumentLinkContainer<ExternalSourceDocumentLinkData>> HandleParams(DocumentLinkParams request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var links = GetDocumentLinks(restorer, remoteArtifactContextFactory, request, cancellationToken);
            return Task.FromResult(new DocumentLinkContainer<ExternalSourceDocumentLinkData>(links));
        }

        protected override async Task<DocumentLink<ExternalSourceDocumentLinkData>> HandleResolve(DocumentLink<ExternalSourceDocumentLinkData> request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return await ResolveDocumentLink(request, restorer, remoteArtifactContextFactory, Server);
        }

        protected override DocumentLinkRegistrationOptions CreateRegistrationOptions(DocumentLinkCapability capability, LspClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = TextDocumentSelector.ForScheme(LangServerConstants.ExternalSourceFileScheme),
            ResolveProvider = true,
        };

        public static IEnumerable<DocumentLink<ExternalSourceDocumentLinkData>> GetDocumentLinks(IRemoteArtifactRestorer restorer, IRemoteArtifactContextFactory remoteArtifactContextFactory, DocumentLinkParams request, CancellationToken cancellationToken)
        {
            var currentDocument = request.TextDocument;
            if (currentDocument.Uri.Scheme == LangServerConstants.ExternalSourceFileScheme)
            {
                ExternalSourceReference? currentDocumentReference;
                try
                {
                    currentDocumentReference = new ExternalSourceReference(currentDocument.Uri);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"There was an error retrieving source code for this module: {ex.Message}");
                    yield break;
                }


                var currentDocumentRelativeFile = currentDocumentReference.RequestedFile;
                if (currentDocumentRelativeFile is { })
                {
                    if (!currentDocumentReference.ToArtifactReference(ExternalSourceReference.GetOciArtifactContext(remoteArtifactContextFactory)).IsSuccess(out var currentDocumentReferenceValue, out var message))
                    {
                        Trace.WriteLine(message);
                        yield break;
                    }

                    if (restorer.GetRestoreState(currentDocumentReferenceValue) is not RemoteArtifactRestoreState.Restored { Artifact: ModuleArtifact currentDocumentArtifact })
                    {
                        Trace.WriteLine($"The module '{currentDocumentReferenceValue.FullyQualifiedReference}' has not been restored.");
                        yield break;
                    }

                    if (!currentDocumentArtifact.TryGetSources().IsSuccess(out var currentDocumentSourceArchive, out var ex))
                    {
                        Trace.WriteLine(ex.Message);
                        yield break;
                    }

                    foreach (var nestedLink in currentDocumentSourceArchive.FindDocumentLinks(currentDocumentRelativeFile))
                    {
                        var targetFileInfo = currentDocumentSourceArchive.FindSourceFile(nestedLink.Target);
                        var linkToRawCompiledJson = new ExternalSourceReference(request.TextDocument.Uri)
                            .WithRequestForSourceFile(targetFileInfo.Metadata.Path).ToUri().ToString();

                        // Does this nested link have a pointer to its artifact so we can try restoring it and get the source?
                        if (targetFileInfo.Metadata.ArtifactAddress?.ArtifactId is { } sourceId)
                        {
                            // Yes, it's an external module with source.  We won't set the target now - we'll wait until the user clicks on it to resolve it, to give us a chance to restore the module.
                            yield return new DocumentLink<ExternalSourceDocumentLinkData>()
                            {
                                Range = nestedLink.Range.ToRange(),
                                Data = new ExternalSourceDocumentLinkData(sourceId, linkToRawCompiledJson)
                            };
                        }
                        else
                        {
                            yield return new LspDocumentLink()
                            {
                                // This is a link to a file that we don't have source for, so we'll just display the main.json file
                                Range = nestedLink.Range.ToRange(),
                                Target = linkToRawCompiledJson
                            };
                        }
                    }
                }
            }
        }

        public static async Task<DocumentLink<ExternalSourceDocumentLinkData>> ResolveDocumentLink(
            DocumentLink<ExternalSourceDocumentLinkData> request,
            IRemoteArtifactRestorer restorer,
            IRemoteArtifactContextFactory remoteArtifactContextFactory,
            ILanguageServerFacade server)
        {
            Trace.WriteLine($"{nameof(BicepExternalSourceDocumentLinkHandler)}: Resolving external source document link: {request.Data.TargetArtifactId}");

            var data = request.Data;

            if (!ExternalSourceReference.GetOciArtifactContext(remoteArtifactContextFactory)
                .Transform(context => OciArtifactReference.TryParse(context, ArtifactType.Module, null, ArtifactSchemes.Br, data.TargetArtifactId))
                .IsSuccess(out var targetArtifactReference, out var error))
            {
                server.Window.ShowWarning($"Unable to parse the module source ID '{data.TargetArtifactId}': {error(DiagnosticBuilder.ForDocumentStart()).Message}");
                return GetAlternateLink();
            }

            var restoreState = restorer.GetRestoreState(targetArtifactReference);
            Trace.WriteLine($"Restore state: {restoreState.GetType().Name}");
            if (restoreState is RemoteArtifactRestoreState.NotRestored)
            {
                // We haven't tried restoring this module yet. Let's try it now.
                Trace.WriteLine($"Attempting to restore module {targetArtifactReference.FullyQualifiedReference}");
                await restorer.RestoreAsync(new[] { targetArtifactReference }, RestoreMode.IfMissing);

                restoreState = restorer.GetRestoreState(targetArtifactReference);
                Trace.WriteLine($"New restore state: {restoreState.GetType().Name}");

                if (restoreState is not RemoteArtifactRestoreState.Restored)
                {
                    DiagnosticBuilder.DiagnosticBuilderDelegate restoreError = restoreState is RemoteArtifactRestoreState.RestoreFailed failed
                        ? failed.Error
                        : x => x.ArtifactRequiresRestore(targetArtifactReference.FullyQualifiedReference);
                    var restoreMessage = restoreError(DiagnosticBuilder.ForDocumentStart()).Message;
                    server.Window.ShowWarning($"Unable to restore module {targetArtifactReference.FullyQualifiedReference}: {restoreMessage}");
                    return GetAlternateLink();
                }
            }
            else if (restoreState is RemoteArtifactRestoreState.RestoreFailed)
            {
                server.Window.ShowWarning("Restore previously failed. Force module restore or restart to try again.");
                return GetAlternateLink();
            }

            // If we get here, the module *should* have sources available (since we are going through delayed resolution), so show a message if we can't for some reason
            if (restoreState is not RemoteArtifactRestoreState.Restored { Artifact: ModuleArtifact targetArtifact })
            {
                server.Window.ShowWarning($"Unable to retrieve source code for module {targetArtifactReference.FullyQualifiedReference}. The module has not been restored.");
                return GetAlternateLink();
            }

            if (!targetArtifact.TryGetSources().IsSuccess(out var sourceArchive, out var ex))
            {
                server.Window.ShowWarning($"Unable to retrieve source code for module {targetArtifactReference.FullyQualifiedReference}. {ex.Message}");
                return GetAlternateLink();
            }

            return request with
            {
                Target = new ExternalSourceReference(targetArtifactReference, sourceArchive).ToUri().ToString()
            };

            DocumentLink<ExternalSourceDocumentLinkData> GetAlternateLink() => request with
            {
                Target = data.CompiledJsonLink
            };
        }
    }
}
