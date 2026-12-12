// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core;

public static class BicepVersionInfoExtensions
{
    private static readonly BicepVersionInfo DevelopmentVersion = BicepVersionInfo.Current with { AssemblyFileVersion = "dev" };

    extension(BicepVersionInfo)
    {
        public static BicepVersionInfo Development => DevelopmentVersion;
    }
}
