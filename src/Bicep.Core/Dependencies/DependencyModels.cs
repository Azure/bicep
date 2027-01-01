// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;

namespace Bicep.Core.Dependencies;

// Stable machine-readable error codes emitted in `errors[]` by `bicep dependency outdated` and `update`.
public static class DependencyErrorCodes
{
    public const string InvalidInput = "invalid-input";
    public const string ConfigReadFailed = "config-read-failed";
    public const string FileReadFailed = "file-read-failed";
    public const string FileWriteFailed = "file-write-failed";
    public const string BicepVersionInvalid = "bicep-version-invalid";
    public const string CompilerReleaseLookupFailed = "compiler-release-lookup-failed";
    public const string RegistryAuthFailed = "registry-auth-failed";
    public const string RegistryLookupFailed = "registry-lookup-failed";
    public const string AmbiguousDependency = "ambiguous-dependency";
    public const string TargetVersionNotFound = "target-version-not-found";
    public const string NonComparableTag = "non-comparable-tag";
    public const string NonExactCompilerPin = "non-exact-compiler-pin";
    public const string NoMatchingOccurrences = "no-matching-occurrences";
}

// Machine-readable reasons explaining why an occurrence has status=unsupported and cannot be auto-updated.
public static class DependencyUnsupportedReasons
{
    public const string NonComparableTag = "non-comparable-tag";
    public const string TemplateSpec = "template-spec";
    public const string DigestReference = "digest-reference";
    public const string VersionRange = "version-range";
    public const string ReferenceKindNotSupported = "reference-kind-not-supported";
}

// Per-occurrence check outcomes serialized on each DependencyOccurrence.
public static class DependencyOccurrenceStatus
{
    public const string Checked = "checked";
    public const string Unsupported = "unsupported";
    public const string Error = "error";
}

// Top-level dependency category values (`dependencies[].kind`) distinguishing OCI/TS artifacts from CLI pins.
public static class DependencyKind
{
    public const string Artifact = "artifact";
    public const string Compiler = "compiler";
}

// Artifact subtype values (`dependencies[].type`) for entries whose Kind is Artifact.
public static class ArtifactDependencyType
{
    public const string Module = "module";
    public const string Extension = "extension";
}

// Workspace-relative path and 1-based line/column pointing to a dependency reference or error.
public sealed record DependencyLocation(string File, int Line, int Column);

// Structured error emitted in `errors[]` for partial or fatal failures across discovery and update.
public sealed record DependencyError(string Code, string Message, DependencyLocation? Location = null);

// A single published artifact version (and optional publish timestamp) returned by IArtifactVersionProvider.
public sealed record ArtifactVersionInfo(string Version, DateTimeOffset? PublishedAt = null);

// Result of querying an OCI registry for an artifact's versions, carrying a structured Error instead of throwing.
public sealed record ArtifactVersionLookupResult(
    ImmutableArray<ArtifactVersionInfo> Versions,
    DependencyError? Error = null);

// A single published Bicep CLI release (and optional publish timestamp) returned by ICliReleaseProvider.
public sealed record CliReleaseInfo(string Version, DateTimeOffset? PublishedAt = null);

// Result of querying the Bicep CLI release feed, carrying a structured Error instead of throwing.
public sealed record CliReleaseLookupResult(
    ImmutableArray<CliReleaseInfo> Releases,
    DependencyError? Error = null);

public sealed record CliReleaseExistenceResult(bool Exists, DependencyError? Error = null);
