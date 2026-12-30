// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Runtime.InteropServices;
using Bicep.Core.Dependencies;
using Bicep.Core.UnitTests.Utils;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RichardSzalay.MockHttp;

namespace Bicep.Core.UnitTests.Dependencies;

[TestClass]
public class CdnCliReleaseProviderTests
{
    private const string DownloadUrl = "https://downloads.bicep.azure.com/v0.28.1/bicep-linux-x64";

    [TestMethod]
    public async Task ListReleasesAsync_ParsesAndOrdersReleasesAscending_IgnoringDraftsAndNonSemVer()
    {
        var payload = """
            [
              { "tag_name": "v0.33.93", "published_at": "2025-02-20T00:00:00Z", "draft": false },
              { "tag_name": "v0.34.0-draft", "published_at": "2025-03-01T00:00:00Z", "draft": true },
              { "tag_name": "nightly", "published_at": "2025-03-02T00:00:00Z", "draft": false },
              { "tag_name": "v0.33.1", "published_at": "2025-01-15T00:00:00Z", "draft": false },
              { "tag_name": "v0.34.44", "draft": false }
            ]
            """;

        using var http = new MockHttpMessageHandler();
        http.Expect(HttpMethod.Get, CdnCliReleaseProvider.ReleasesUrl).Respond("application/json", payload);
        using var httpClient = http.ToHttpClient();
        var provider = new CdnCliReleaseProvider(httpClient, TestEnvironment.Default);

        var result = await provider.ListReleasesAsync(CancellationToken.None);

        result.Error.Should().BeNull();
        result.Releases.Select(r => r.Version).Should().Equal("0.33.1", "0.33.93", "0.34.44");
        result.Releases[0].PublishedAt.Should().Be(DateTimeOffset.Parse("2025-01-15T00:00:00Z"));
        result.Releases[1].PublishedAt.Should().Be(DateTimeOffset.Parse("2025-02-20T00:00:00Z"));
        result.Releases[2].PublishedAt.Should().BeNull();
    }

    [TestMethod]
    public async Task ListReleasesAsync_HttpFailure_ReturnsCompilerReleaseLookupFailed()
    {
        using var http = new MockHttpMessageHandler();
        http.Expect(HttpMethod.Get, CdnCliReleaseProvider.ReleasesUrl).Respond(HttpStatusCode.ServiceUnavailable);
        using var httpClient = http.ToHttpClient();
        var provider = new CdnCliReleaseProvider(httpClient, TestEnvironment.Default);

        var result = await provider.ListReleasesAsync(CancellationToken.None);

        http.VerifyNoOutstandingExpectation();
        result.Releases.Should().BeEmpty();
        result.Error.Should().NotBeNull();
        result.Error!.Code.Should().Be(DependencyErrorCodes.CompilerReleaseLookupFailed);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.OK, true)]
    [DataRow(HttpStatusCode.NotFound, false)]
    public async Task ReleaseExistsAsync_SendsHeadRequestToDownloadUrl(HttpStatusCode status, bool exists)
    {
        using var http = new MockHttpMessageHandler();
        http.Expect(HttpMethod.Head, DownloadUrl).Respond(status);
        using var client = http.ToHttpClient();
        var provider = new CdnCliReleaseProvider(client, TestEnvironment.Default.WithPlatform(OSPlatform.Linux, Architecture.X64));

        var result = await provider.ReleaseExistsAsync("0.28.1", CancellationToken.None);

        http.VerifyNoOutstandingExpectation();
        result.Should().Be(new CliReleaseExistenceResult(exists));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    [DataRow(HttpStatusCode.TooManyRequests)]
    public async Task ReleaseExistsAsync_HttpFailure_ReturnsLookupError(HttpStatusCode status)
    {
        using var http = new MockHttpMessageHandler();
        http.Expect(HttpMethod.Head, DownloadUrl).Respond(status);
        using var client = http.ToHttpClient();
        var provider = new CdnCliReleaseProvider(client, TestEnvironment.Default.WithPlatform(OSPlatform.Linux, Architecture.X64));

        var result = await provider.ReleaseExistsAsync("0.28.1", CancellationToken.None);

        (result.Error?.Code).Should().Be(DependencyErrorCodes.CompilerReleaseLookupFailed);
        result.Error!.Message.Should().Contain(((int)status).ToString());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReleaseExistsAsync_TransportFailureOrTimeout_ReturnsLookupError(bool timeout)
    {
        Exception failure = timeout ? new TaskCanceledException("Timed out") : new HttpRequestException("Connection failed");
        using var http = new MockHttpMessageHandler();
        http.Expect(HttpMethod.Head, DownloadUrl).Throw(failure);
        using var client = http.ToHttpClient();
        var provider = new CdnCliReleaseProvider(client, TestEnvironment.Default.WithPlatform(OSPlatform.Linux, Architecture.X64));

        var result = await provider.ReleaseExistsAsync("0.28.1", CancellationToken.None);

        (result.Error?.Code).Should().Be(DependencyErrorCodes.CompilerReleaseLookupFailed);
        result.Error!.Message.Should().Contain(failure.Message);
    }

    [TestMethod]
    public async Task ReleaseExistsAsync_CallerCancellation_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = new MockHttpMessageHandler();
        http.Expect(HttpMethod.Head, DownloadUrl).Respond(_ =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(cancellation.Token);
        });
        using var client = http.ToHttpClient();
        var provider = new CdnCliReleaseProvider(client, TestEnvironment.Default.WithPlatform(OSPlatform.Linux, Architecture.X64));

        await FluentActions.Awaiting(() => provider.ReleaseExistsAsync("0.28.1", cancellation.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        http.VerifyNoOutstandingExpectation();
    }

    [TestMethod]
    public async Task ReleaseExistsAsync_UnsupportedPlatform_ReturnsLookupError()
    {
        using var client = new HttpClient(new MockHttpMessageHandler());
        var provider = new CdnCliReleaseProvider(client, TestEnvironment.Default.WithPlatform(OSPlatform.Linux, Architecture.X86));

        var result = await provider.ReleaseExistsAsync("0.28.1", CancellationToken.None);

        (result.Error?.Code).Should().Be(DependencyErrorCodes.CompilerReleaseLookupFailed);
    }
}
