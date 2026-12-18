// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Bicep.Core.Configuration;

public static class BicepEnvironmentVariables
{
    public const string ArtifactCacheDir = "BICEP_ARTIFACT_CACHE_DIR";

    public const string ParametersOverrides = "BICEP_PARAMETERS_OVERRIDES";

    public const string TracingEnabled = "BICEP_TRACING_ENABLED";

    public const string TracingVerbosity = "BICEP_TRACING_VERBOSITY";

    public const string TrustedClouds = "BICEP_TRUSTED_CLOUDS";

    public const string TrustedRegistries = "BICEP_TRUSTED_REGISTRIES";
}
