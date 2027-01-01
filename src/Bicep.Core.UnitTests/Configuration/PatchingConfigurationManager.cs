// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Core.UnitTests.Configuration;

public class PatchingConfigurationManager : IBicepConfigurationManager
{
    private readonly IBicepConfigurationManager inner;
    private readonly Func<BicepConfiguration, BicepConfiguration> patchFunc;

    public PatchingConfigurationManager(IBicepConfigurationManager inner, Func<BicepConfiguration, BicepConfiguration> patchFunc)
    {
        this.inner = inner;
        this.patchFunc = patchFunc;
    }

    public IBicepConfigurationChain GetConfigurationChain(IOUri sourceFileUri)
        => new PatchingChain(inner.GetConfigurationChain(sourceFileUri), patchFunc);

    public bool InvalidateFile(IOUri fileUri) => inner.InvalidateFile(fileUri);
    public void InvalidateAll() => inner.InvalidateAll();

    private sealed class PatchingChain(IBicepConfigurationChain inner, Func<BicepConfiguration, BicepConfiguration> patchFunc) : IBicepConfigurationChain
    {
        public BicepConfiguration GetEffectiveConfiguration() => patchFunc(inner.GetEffectiveConfiguration());
        public ImmutableArray<ConfigurationDiagnostic> Diagnostics => inner.Diagnostics;
        public IEnumerable<KeyValuePair<IOUri, ImmutableArray<IDiagnostic>>> EnumerateDiagnosticsPerFile() => inner.EnumerateDiagnosticsPerFile();
        public int LayerCount => inner.LayerCount;
    }
}

