// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Immutable;
using Bicep.Core.AzureApi;
using Bicep.Core.Configuration;
using Bicep.Core.Json;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.AzureApi;

[TestClass]
public class CloudTrustPolicyRegistrationTests
{
    private const string CustomCloudTrustJson = """
        [{
            "resourceManagerEndpoint": "https://management.example.invalid",
            "activeDirectoryAuthority": "https://login.example.invalid"
        }]
        """;

    [TestMethod]
    public void TrustPolicyIsBuiltFromTheTrustedCloudsEnvironmentVariable()
    {
        var policy = BuildPolicy((BicepEnvironmentVariables.TrustedClouds, CustomCloudTrustJson));

        policy.IsTrusted(CreateCustomCloud("https://management.example.invalid", "https://login.example.invalid")).Should().BeTrue();
        policy.IsTrusted(CreateCustomCloud("https://management.example.invalid", "https://login.other.invalid")).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("BICEP_TRUSTED_CLOUD")]
    [DataRow("BICEP_TRUSTED_CLOUDS_")]
    [DataRow("bicep_trusted_clouds")]
    public void MisspelledEnvironmentVariableGrantsNoTrust(string variableName)
    {
        var policy = BuildPolicy((variableName, CustomCloudTrustJson));

        policy.IsTrusted(CreateCustomCloud("https://management.example.invalid", "https://login.example.invalid")).Should().BeFalse();
        policy.IsTrusted((CloudConfiguration)BicepConfiguration.BuiltIn.Cloud).Should().BeTrue();
    }

    [TestMethod]
    public void UnsetEnvironmentVariableGrantsNoAdditionalTrust()
    {
        var policy = BuildPolicy();

        policy.IsTrusted(CreateCustomCloud("https://management.example.invalid", "https://login.example.invalid")).Should().BeFalse();
        policy.IsTrusted((CloudConfiguration)BicepConfiguration.BuiltIn.Cloud).Should().BeTrue();
    }

    [TestMethod]
    public void IsTrusted_InvalidEnvironmentVariable_OnlyTrustsBuiltInClouds()
    {
        var policy = BuildPolicy((BicepEnvironmentVariables.TrustedClouds, "{ not json"));

        policy.IsTrusted((CloudConfiguration)BicepConfiguration.BuiltIn.Cloud).Should().BeTrue();
        policy.IsTrusted(CreateCustomCloud("https://management.example.invalid", "https://login.example.invalid")).Should().BeFalse();
    }

    private static CloudTrustPolicy BuildPolicy(params (string key, string? value)[] variables)
        => new ServiceBuilder()
            .WithRegistration(services => services.WithEnvironmentVariables(variables))
            .Build()
            .Construct<CloudTrustPolicy>();

    private static CloudConfiguration CreateCustomCloud(string resourceManagerEndpoint, string activeDirectoryAuthority)
    {
        var element = JsonElementFactory.CreateElement(new Cloud
        {
            CurrentProfileName = "Custom",
            Profiles = new Dictionary<string, CloudProfile>
            {
                ["Custom"] = new(resourceManagerEndpoint, activeDirectoryAuthority),
            }.ToImmutableSortedDictionary(),
            CredentialPrecedence = [CredentialType.AzureCLI],
        });

        return CloudConfiguration.Bind(element);
    }
}
