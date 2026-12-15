// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core;
using Bicep.Core.Extensions;
using Bicep.LanguageServer.BicepConfig;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Utils;
using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using LspClientCapabilities = OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities.ClientCapabilities;

namespace Bicep.LanguageServer.Features.Language.TextDocumentSync
{
    public class BicepTextDocumentSyncHandler : TextDocumentSyncHandlerBase
    {
        private readonly ICompilationManager compilationManager;
        private readonly IBicepConfigLifecycleManager bicepConfigLifecycleManager;
        private readonly DocumentSelectorFactory documentSelectorFactory;

        public BicepTextDocumentSyncHandler(ICompilationManager compilationManager, IBicepConfigLifecycleManager bicepConfigLifecycleManager, DocumentSelectorFactory documentSelectorFactory)
        {
            this.bicepConfigLifecycleManager = bicepConfigLifecycleManager;
            this.compilationManager = compilationManager;
            this.documentSelectorFactory = documentSelectorFactory;
        }

        public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri)
        {
            if (uri.IsBicepConfigFile())
            {
                return new TextDocumentAttributes(uri, LanguageConstants.JsoncLanguageId);
            }

            if (uri.ToIOUri().HasBicepParamExtension())
            {
                return new TextDocumentAttributes(uri, LanguageConstants.ParamsLanguageId);
            }

            return new TextDocumentAttributes(uri, LanguageConstants.LanguageId);
        }

        public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken token)
        {
            // we have full sync enabled, so apparently first change is the whole document
            var contents = request.ContentChanges.First().Text;

            var documentUri = request.TextDocument.Uri;

            if (documentUri.IsBicepConfigFile())
            {
                bicepConfigLifecycleManager.HandleBicepConfigChangeEvent(documentUri);
            }
            else
            {
                this.compilationManager.UpdateCompilation(documentUri, request.TextDocument.Version, contents);
            }

            return Task.FromResult(Unit.Value);
        }

        public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken cancellationToken)
        {
            var documentUri = request.TextDocument.Uri;

            // If the documentUri corresponds to bicepconfig.json, we'll add an entry to activeBicepConfigCache.
            if (documentUri.IsBicepConfigFile()) //potentially copy this for bicep params
            {
                bicepConfigLifecycleManager.HandleBicepConfigOpenEvent(documentUri);
            }
            else
            {
                this.compilationManager.OpenCompilation(documentUri, request.TextDocument.Version, request.TextDocument.Text, request.TextDocument.LanguageId);
            }

            return Task.FromResult(Unit.Value);
        }

        public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken cancellationToken)
        {
            var documentUri = request.TextDocument.Uri;

            if (documentUri.IsBicepConfigFile())
            {
                bicepConfigLifecycleManager.HandleBicepConfigSaveEvent(documentUri);
            }

            return Task.FromResult(Unit.Value);
        }

        public override Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken cancellationToken)
        {
            var documentUri = request.TextDocument.Uri;

            // If the documentUri corresponds to bicepconfig.json, we'll remove the entry from activeBicepConfigCache.
            if (documentUri.IsBicepConfigFile())
            {
                bicepConfigLifecycleManager.HandleBicepConfigCloseEvent(documentUri);
            }
            else
            {
                this.compilationManager.CloseCompilation(request.TextDocument.Uri);
            }

            return Task.FromResult(Unit.Value);
        }

        protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(TextSynchronizationCapability capability, LspClientCapabilities clientCapabilities) => new()
        {
            Change = TextDocumentSyncKind.Full,
            DocumentSelector = documentSelectorFactory.CreateForAllSupportedLangIds()
        };
    }
}
