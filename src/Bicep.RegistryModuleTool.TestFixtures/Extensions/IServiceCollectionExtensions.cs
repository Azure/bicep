// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO.Abstractions;
using Bicep.Core;
using Bicep.RegistryModuleTool.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Bicep.RegistryModuleTool.TestFixtures.Extensions
{
    public static class IServiceCollectionExtensions
    {
        public static IServiceCollection AddBicepCompilerWithFileSystem(this IServiceCollection serviceCollection, IFileSystem fileSystem) => serviceCollection
            .AddSingleton(BicepVersionInfo.Current with { AssemblyFileVersion = "dev" })
            .AddSingleton(fileSystem)
            .AddBicepCore();
    }
}
