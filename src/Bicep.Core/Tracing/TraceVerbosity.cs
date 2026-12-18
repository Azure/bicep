// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.Tracing
{
    /// <remarks>
    /// The enum values must be in order of increasing verbosity, as they're used to determine the level of detail in tracing output.
    /// </remarks>
    public enum TraceVerbosity
    {
        Basic = 0,
        Full = 1,
    }
}
