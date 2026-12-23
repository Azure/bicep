// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;

namespace Bicep.Core.AzureApi;

public sealed class CloudTrustPolicy(BicepEnvironmentSettings settings)
{
    private static readonly ImmutableHashSet<CloudProfileTrustPair> BuiltInTrustedProfiles = CreateBuiltInPairs();

    public bool IsTrusted(IBicepCloudConfiguration cloud) =>
        TryGetIsTrusted(cloud).IsSuccess(out var trusted) && trusted;

    public ResultWithDiagnostic<bool> TryGetIsTrusted(IBicepCloudConfiguration cloud)
    {
        var pair = new CloudProfileTrustPair(
            cloud.ResourceManagerEndpointUri,
            cloud.ActiveDirectoryAuthorityUri);

        if (BuiltInTrustedProfiles.Contains(pair))
        {
            return true;
        }

        return settings.TrustedClouds.IsSuccess(out var profiles, out var diagnostic)
            ? profiles.Contains(pair)
            : new ResultWithDiagnostic<bool>(diagnostic);
    }

    public bool IsAuthorityTrusted(Uri authorityUri) =>
        BuiltInTrustedProfiles.Any(pair => pair.ActiveDirectoryAuthority == authorityUri) ||
        (settings.TrustedClouds.IsSuccess(out var profiles) && profiles.Any(pair => pair.ActiveDirectoryAuthority == authorityUri));

    public void ThrowIfCloudIsUntrusted(IBicepCloudConfiguration cloud)
    {
        if (!IsTrusted(cloud))
        {
            throw new InvalidOperationException($"The selected cloud profile \"{cloud.CurrentProfileName}\" is not trusted. To use a custom cloud, add its endpoint and authority to the {BicepEnvironmentVariables.TrustedClouds} environment variable.");
        }
    }

    public void ThrowIfAuthorityIsUntrusted(Uri authorityUri)
    {
        if (!IsAuthorityTrusted(authorityUri))
        {
            throw new InvalidOperationException($"The cloud authority \"{authorityUri}\" is not trusted. Configure the complete cloud profile through the {BicepEnvironmentVariables.TrustedClouds} environment variable before acquiring credentials.");
        }
    }

    private static ImmutableHashSet<CloudProfileTrustPair> CreateBuiltInPairs()
    {
        var cloud = (CloudConfiguration)BicepConfiguration.BuiltIn.Cloud;
        var pairs = ImmutableHashSet.CreateBuilder<CloudProfileTrustPair>();

        foreach (var profile in cloud.Data.Profiles.Values)
        {
            if (profile.ResourceManagerEndpoint is not { } resourceManagerEndpoint ||
                profile.ActiveDirectoryAuthority is not { } activeDirectoryAuthority)
            {
                throw new InvalidOperationException("A built-in cloud trust pair is incomplete.");
            }

            pairs.Add(new(
                new Uri(resourceManagerEndpoint, UriKind.Absolute),
                new Uri(activeDirectoryAuthority, UriKind.Absolute)));
        }

        return pairs.ToImmutable();
    }
}
