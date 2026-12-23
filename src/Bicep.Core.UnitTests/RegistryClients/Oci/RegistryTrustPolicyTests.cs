// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Core.Configuration;
using Bicep.Core.RegistryClients.Oci;
using Bicep.Testing;
using Bicep.Testing.Fakes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.RegistryClients.Oci
{
    [TestClass]
    public class RegistryTrustPolicyTests
    {
        [TestMethod]
        [DataRow("example.azurecr.io")]
        [DataRow("example.azurecr.cn")]
        [DataRow("example.azurecr.us")]
        [DataRow("EXAMPLE.azurecr.io:443")]
        public void CanUseAzureCredentials_TrustedAcrHost_ReturnsTrue(string host)
        {
            BicepTestConstants.BuiltInRegistryTrustPolicy.CanUseAzureCredentials(host).Should().BeTrue();
        }

        [TestMethod]
        [DataRow("example.azurecr.de")]
        [DataRow("example.azurecr.gov")]
        [DataRow("ghcr.io")]
        [DataRow("localhost:5000")]
        [DataRow("docker.io")]
        [DataRow("mcr.microsoft.com")]
        [DataRow("mcr.azure.cn")]
        [DataRow("example.azurecr.io.attacker.example")]
        public void CanUseAzureCredentials_UntrustedOrNonAcrHost_ReturnsFalse(string host)
        {
            BicepTestConstants.BuiltInRegistryTrustPolicy.CanUseAzureCredentials(host).Should().BeFalse();
        }

        [TestMethod]
        [DataRow("example.azurecr.de")]
        [DataRow("example.azurecr.gov")]
        [DataRow("registry.contoso.io")]
        public void CanUseAzureCredentials_AdditionalTrustedHost_ReturnsFalse(string host)
        {
            using var services = new ServiceCollection()
                .AddSingleton(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedRegistries, "example.azurecr.de; example.azurecr.gov; *.contoso.io")))
                .AddBicepCore()
                .BuildServiceProvider();
            var policy = services.GetRequiredService<RegistryTrustPolicy>();

            policy.IsRegistryTrusted(host).Should().BeTrue();
            policy.CanUseAzureCredentials(host).Should().BeFalse();
        }

        [TestMethod]
        public void IsRegistryTrusted_RegisteredPolicy_CombinesBuiltInAndConfiguredHosts()
        {
            using var services = new ServiceCollection()
                .AddSingleton(FakeEnvironment.Default.WithVariables((BicepEnvironmentVariables.TrustedRegistries, "a.example.com; *.contoso.io")))
                .AddBicepCore()
                .BuildServiceProvider();
            var policy = services.GetRequiredService<RegistryTrustPolicy>();

            policy.IsRegistryTrusted("mcr.microsoft.com").Should().BeTrue();
            policy.IsRegistryTrusted("a.example.com").Should().BeTrue();
            policy.IsRegistryTrusted("b.contoso.io").Should().BeTrue();
            policy.IsRegistryTrusted("b.example.com").Should().BeFalse();
        }

        [TestMethod]
        [DataRow("contoso.azurecr.io")]
        [DataRow("CONTOSO.azurecr.io")]          // case-insensitive
        [DataRow("a.b.azurecr.io")]              // deeper subdomain
        public void IsRegistryTrusted_AzureContainerRegistry_ReturnsTrue(string hostname)
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeTrue();
        }

        [TestMethod]
        [DataRow("azurecr.io")]                  // no subdomain — wildcard requires at least one label
        [DataRow("notazurecr.io")]
        [DataRow("evil-azurecr.io")]             // suffix must start with a dot
        public void IsRegistryTrusted_AzureContainerRegistryRoot_ReturnsFalse(string hostname)
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeFalse();
        }

        [TestMethod]
        [DataRow("contoso.azurecr.cn")]
        [DataRow("contoso.azurecr.us")]
        public void IsRegistryTrusted_AzureContainerRegistrySovereign_ReturnsTrue(string hostname)
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeTrue();
        }

        [TestMethod]
        [DataRow("mcr.microsoft.com")]
        [DataRow("MCR.MICROSOFT.COM")]           // case-insensitive
        [DataRow("mcr.azure.cn")]
        [DataRow("ghcr.io")]
        public void IsRegistryTrusted_BuiltInExactMatch_ReturnsTrue(string hostname)
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeTrue();
        }

        [TestMethod]
        [DataRow("evil.com")]
        [DataRow("docker.io")]
        [DataRow("mycompany.registry.example.com")]
        [DataRow("localhost")]
        [DataRow("localhost:5000")]
        [DataRow("192.168.1.1")]
        [DataRow("192.168.1.1:5000")]
        public void IsRegistryTrusted_UnknownRegistry_ReturnsFalse(string hostname)
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeFalse();
        }

        [TestMethod]
        [DataRow("https://contoso.azurecr.io")]
        [DataRow("oci://contoso.azurecr.io")]
        [DataRow("user@contoso.azurecr.io")]
        [DataRow("contoso.azurecr.io/mymodule")]
        public void IsRegistryTrusted_UrlOrPathForm_ReturnsFalse(string hostname)
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeFalse();
        }

        [TestMethod]
        [DataRow("[::1]")]
        [DataRow("[::1]:5000")]
        [DataRow("[2001:db8::1]")]
        public void IsRegistryTrusted_IPv6_ReturnsFalse(string hostname)
        {
            // IPv6 addresses are not in the built-in trusted list
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted(hostname).Should().BeFalse();
        }

        [TestMethod]
        public void IsRegistryTrusted_MalformedIPv6_ReturnsFalse()
        {
            var config = BicepTestConstants.BuiltInRegistryTrustPolicy;
            config.IsRegistryTrusted("[::1").Should().BeFalse();
        }

        [TestMethod]
        [DataRow("contoso.example.com")]
        [DataRow("CONTOSO.EXAMPLE.COM")]           // case-insensitive
        public void IsRegistryTrusted_UserSuppliedExactMatch_ReturnsTrue(string hostname)
        {
            var config = TestServices.CreateRegistryTrustPolicy("contoso.example.com");
            config.IsRegistryTrusted(hostname).Should().BeTrue();
        }

        [TestMethod]
        [DataRow("harbor.contoso.io")]
        [DataRow("a.b.contoso.io")]
        public void IsRegistryTrusted_UserSuppliedWildcard_ReturnsTrue(string hostname)
        {
            var config = TestServices.CreateRegistryTrustPolicy("*.contoso.io");
            config.IsRegistryTrusted(hostname).Should().BeTrue();
        }

        [TestMethod]
        [DataRow("evil.com")]
        [DataRow("contoso.io")]                    // wildcard requires a subdomain label
        public void IsRegistryTrusted_UserSuppliedList_DoesNotTrustOtherHosts(string hostname)
        {
            var config = TestServices.CreateRegistryTrustPolicy("*.contoso.io");
            config.IsRegistryTrusted(hostname).Should().BeFalse();
        }
    }
}
