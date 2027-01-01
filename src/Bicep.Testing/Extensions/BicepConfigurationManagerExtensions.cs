// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.IO.Abstraction;

namespace Bicep.Testing.Extensions;

public static class BicepConfigurationManagerExtensions
{
    /// <summary>Wraps this configuration in an <see cref="IBicepConfigurationManager"/> that always returns it.</summary>
    public static IBicepConfigurationManager WithStaticConfiguration(this BicepConfiguration configuration)
        => new ConstantBicepConfigurationManager(configuration);

    private sealed class ConstantBicepConfigurationManager : IBicepConfigurationManager
    {
        private readonly BicepConfiguration configuration;

        internal ConstantBicepConfigurationManager(BicepConfiguration configuration)
        {
            this.configuration = configuration;
        }

        public IBicepConfigurationChain GetConfigurationChain(IOUri sourceFileUri) => new ConstantChain(this.configuration);
        public bool InvalidateFile(IOUri fileUri) => false;
        public void InvalidateAll() { }
    }

    private sealed class ConstantChain(BicepConfiguration configuration) : IBicepConfigurationChain
    {
        public BicepConfiguration GetEffectiveConfiguration() => configuration;
        public ImmutableArray<ConfigurationDiagnostic> Diagnostics => [];
        public IEnumerable<KeyValuePair<IOUri, ImmutableArray<IDiagnostic>>> EnumerateDiagnosticsPerFile() => [];
        public int LayerCount => 1;
    }
}
