// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
using Bicep.Core.PrettyPrint;
using Bicep.LanguageServer.Compilation;
using Bicep.LanguageServer.Extensions;
using Bicep.LanguageServer.Features.Language.DocumentSymbol;
using Bicep.LanguageServer.Utils;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using LspClientCapabilities = OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities.ClientCapabilities;

namespace Bicep.LanguageServer.Features.Language.DocumentFormatting
{
    public class BicepDocumentFormattingHandler(
        ILogger<BicepDocumentSymbolHandler> logger,
        ICompilationManager compilationManager,
        DocumentSelectorFactory documentSelectorFactory) : DocumentFormattingHandlerBase
    {
        public override Task<TextEditContainer?> Handle(DocumentFormattingParams request, CancellationToken cancellationToken)
        {
            CompilationContext? context = compilationManager.GetCompilation(request.TextDocument.Uri);

            if (context == null)
            {
                // we have not yet compiled this document, which shouldn't really happen
                logger.LogError("Document formatting request arrived before file {Uri} could be compiled.", request.TextDocument.Uri);

                return Task.FromResult<TextEditContainer?>(null);
            }

            var printerContext = PrettyPrinterContext.From(context.Compilation.GetEntrypointSemanticModel());
            var output = PrettyPrinter.Print(context.ProgramSyntax, printerContext);

            return Task.FromResult<TextEditContainer?>(new TextEditContainer(new TextEdit
            {
                Range = context.ProgramSyntax.Span.ToRange(context.LineStarts),
                NewText = output,
            }));
        }

        protected override DocumentFormattingRegistrationOptions CreateRegistrationOptions(DocumentFormattingCapability capability, LspClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = documentSelectorFactory.CreateForBicepAndParams()
        };
    }
}
