// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Bicep.Core.UnitTests;
using Bicep.Core.UnitTests.Utils;
using Bicep.IO.Abstraction;
using Bicep.Local.Deploy.Extensibility;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Local.Deploy.IntegrationTests;

[TestClass]
public class HttpLocalExtensionTests : TestBase
{
    private const string FixtureName = "Bicep.Local.Deploy.TestExtension";

    [TestMethod]
    public async Task Start_should_reject_an_extension_presenting_an_unexpected_certificate_and_stop_it()
    {
        var executable = CopyFixture("wrong-certificate");

        try
        {
            var start = () => HttpLocalExtension.Start(IOUri.FromFilePath(executable), TestContext.CancellationTokenSource.Token);

            await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*The HTTPS peer could not be authenticated.*");
            var processId = await WaitForProcessId(executable, TestContext.CancellationTokenSource.Token);
            IsRunning(processId).Should().BeFalse();
        }
        finally
        {
            DeleteFixtureKey(executable);
        }
    }

    [TestMethod]
    public async Task Start_should_serve_v2_routes_over_mutual_tls_and_stop_the_extension_on_dispose()
    {
        var executable = CopyFixture("extension");
        var directory = Path.GetDirectoryName(executable)!;
        var token = TestContext.CancellationTokenSource.Token;
        var extension = await HttpLocalExtension.Start(IOUri.FromFilePath(executable), token);
        int processId;
        try
        {
            processId = await WaitForProcessId(executable, token);
            using var createContent = new StringContent("""{"type":"request","apiVersion":"v1","properties":{"uri":"https://example.invalid"}}""");
            using var create = await extension.Call(new("http", "1.0.0+local", "createOrUpdate", "resource"), createContent, "correlation", token);
            using var pollContent = new StringContent("""{"operationId":"fixture"}""");
            using var poll = await extension.Call(new("http", "1.0.0+local", "get", "longRunningOperation"), pollContent, "correlation", token);
            using var unsupportedContent = new StringContent("{}");
            var unsupported = () => extension.Call(new("http", "1.0.0+local", "list", "resource"), unsupportedContent, "correlation", token);

            create.StatusCode.Should().Be(HttpStatusCode.Accepted);
            poll.StatusCode.Should().Be(HttpStatusCode.OK);
            await unsupported.Should().ThrowAsync<InvalidOperationException>().WithMessage("Unsupported V2 extension operation.");
        }
        finally
        {
            await extension.DisposeAsync();
        }

        IsRunning(processId).Should().BeFalse();
        var requests = await File.ReadAllLinesAsync(Path.Combine(directory, "requests"), token);
        requests.Should().Contain("GET /ping x-ms-client-request-id=False x-ms-correlation-request-id=False");
        requests.Should().Contain("POST /1.0.0%2Blocal/resource/createOrUpdate x-ms-client-request-id=True x-ms-correlation-request-id=True");
        requests.Should().Contain("POST /1.0.0%2Blocal/longRunningOperation/get x-ms-client-request-id=True x-ms-correlation-request-id=True");
    }

    [TestMethod]
    public async Task Start_should_report_an_extension_that_exits_during_startup()
    {
        var executable = CopyFixture("exit");

        var start = () => HttpLocalExtension.Start(IOUri.FromFilePath(executable), TestContext.CancellationTokenSource.Token);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*The extension exited with code 3.");
    }

    [TestMethod]
    public async Task Start_should_wait_while_the_extension_reports_it_is_warming_up()
    {
        var executable = CopyFixture("warming-up");
        var directory = Path.GetDirectoryName(executable)!;
        var token = TestContext.CancellationTokenSource.Token;

        var extension = await HttpLocalExtension.Start(IOUri.FromFilePath(executable), token);
        await extension.DisposeAsync();

        var requests = await File.ReadAllLinesAsync(Path.Combine(directory, "requests"), token);
        requests.Count(line => line.StartsWith("GET /ping", StringComparison.Ordinal)).Should().Be(3);
    }

    [TestMethod]
    public async Task Start_should_stop_an_extension_that_never_becomes_ready_when_canceled()
    {
        var executable = CopyFixture("never-ready");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationTokenSource.Token);
        var processId = 0;

        var start = async () =>
        {
            var launch = HttpLocalExtension.Start(IOUri.FromFilePath(executable), cancellation.Token);
            processId = await WaitForProcessId(executable, TestContext.CancellationTokenSource.Token);
            await cancellation.CancelAsync();
            await using var extension = await launch;
        };

        await start.Should().ThrowAsync<OperationCanceledException>();
        processId.Should().NotBe(0);
        IsRunning(processId).Should().BeFalse();
    }

    private string CopyFixture(string mode)
    {
        var directory = Directory.CreateDirectory(FileHelper.GetUniqueTestOutputPath(TestContext)).FullName;
        var executableName = OperatingSystem.IsWindows() ? $"{FixtureName}.exe" : FixtureName;
        foreach (var file in new[] { executableName, $"{FixtureName}.dll", $"{FixtureName}.runtimeconfig.json", $"{FixtureName}.deps.json" })
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(directory, file));
        }

        File.WriteAllText(Path.Combine(directory, "mode"), mode);
        return Path.Combine(directory, executableName);
    }

    private static async Task<int> WaitForProcessId(string executable, CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetDirectoryName(executable)!, "pid");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        while (!File.Exists(path))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
        }

        var processId = await File.ReadAllTextAsync(path, deadline.Token);
        return int.Parse(processId, CultureInfo.InvariantCulture);
    }

    private static void DeleteFixtureKey(string executable)
    {
        var path = Path.Combine(Path.GetDirectoryName(executable)!, "keyname");
        if (OperatingSystem.IsWindows() && File.Exists(path))
        {
            using var key = CngKey.Open(File.ReadAllText(path));
            key.Delete();
        }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
