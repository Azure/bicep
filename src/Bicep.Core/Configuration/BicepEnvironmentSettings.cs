// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Diagnostics;
using Bicep.Core.Tracing;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Newtonsoft.Json.Linq;

namespace Bicep.Core.Configuration;

public sealed class BicepEnvironmentSettings
{
    private readonly Lazy<Result<IReadOnlyDictionary<string, JToken>, string>> parameterOverrides;

    public BicepEnvironmentSettings(IEnvironment environment)
    {
        // Snapshot all variables together, but only parse JSON if the caller needs it.
        var overrides = environment.GetVariable(BicepEnvironmentVariables.ParametersOverrides);
        this.parameterOverrides = new(() => ParseParameterOverrides(overrides));

        ArtifactCacheDirectory = ParseArtifactCacheDirectory(environment.GetVariable(BicepEnvironmentVariables.ArtifactCacheDir));
        TracingEnabled = bool.TryParse(environment.GetVariable(BicepEnvironmentVariables.TracingEnabled), out var enabled) && enabled;
        TracingVerbosity = Enum.TryParse<TraceVerbosity>(environment.GetVariable(BicepEnvironmentVariables.TracingVerbosity), true, out var verbosity)
            ? verbosity
            : TraceVerbosity.Basic;
    }

    // Null if the variable isn't set.
    public ResultWithDiagnostic<IOUri?> ArtifactCacheDirectory { get; }

    public Result<IReadOnlyDictionary<string, JToken>, string> ParameterOverrides => this.parameterOverrides.Value;

    public bool TracingEnabled { get; }

    public TraceVerbosity TracingVerbosity { get; }

    private static Result<IReadOnlyDictionary<string, JToken>, string> ParseParameterOverrides(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new(ImmutableDictionary<string, JToken>.Empty);
        }

        try
        {
            var overrides = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, JToken>>(value, new Newtonsoft.Json.JsonSerializerSettings
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
            });
            return new(overrides ?? []);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            return new($"The {BicepEnvironmentVariables.ParametersOverrides} environment variable must contain a valid JSON object.");
        }
    }

    private static ResultWithDiagnostic<IOUri?> ParseArtifactCacheDirectory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new((IOUri?)null);
        }

        try
        {
            return IOUri.FromFilePath(value);
        }
        catch (Exception exception) when (exception is IOException or UriFormatException)
        {
            return new(DiagnosticBuilder.ForDocumentStart().InvalidArtifactCacheDirEnvironmentVariable(value));
        }
    }
}
