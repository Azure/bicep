// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;

namespace Bicep.Core.PrettyPrint.Documents
{
    public class GlueDocument : ContainerDocument
    {
        public GlueDocument(IEnumerable<Document> documents)
            : base([.. documents])
        {
        }
    }
}
