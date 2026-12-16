// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;

namespace Bicep.Core.PrettyPrint.Documents
{
    public sealed class GroupDocument : ContainerDocument
    {
        public GroupDocument(IEnumerable<Document> documents)
            : base([.. documents])
        {
        }
    }
}
