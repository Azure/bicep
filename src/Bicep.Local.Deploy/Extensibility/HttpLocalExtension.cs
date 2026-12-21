// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Bicep.IO.Abstraction;
using Bicep.Local.Deploy.Engine;
using Bicep.Local.Rpc;

namespace Bicep.Local.Deploy.Extensibility;

internal sealed class HttpLocalExtension(Process process, HttpClient client, LocalExtensionAuthentication authentication) : IAsyncDisposable
{
    private const string UnauthenticatedPeerReason =
        "The HTTPS peer could not be authenticated. Run the deployment again in case another process took the extension's port. " +
        "If it fails again, the extension was built with an SDK that doesn't support authenticated launches; it must be rebuilt with a current SDK.";

    private int disposed;

    public static async Task<HttpLocalExtension> Start(IOUri binaryUri, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));

        // The port is released before the extension binds it. If another process takes it first, the TLS handshake fails.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var startInfo = new ProcessStartInfo(binaryUri.GetFilePath())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.Environment["BICEP_EXTENSION_LOCAL"] = "true";
        // Local mode relies on the SDK's loopback default; an inherited value could bind elsewhere.
        startInfo.Environment.Remove("EXTENSION_HOST");
        startInfo.Environment["EXTENSION_PORT"] = port.ToString(CultureInfo.InvariantCulture);

        var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => WriteTrace(binaryUri, "stdout", e.Data);
        process.ErrorDataReceived += (_, e) => WriteTrace(binaryUri, "stderr", e.Data);
        LocalExtensionAuthentication? authentication = null;
        HttpClient? client = null;
        var started = false;
        var ready = false;
        try
        {
            authentication = LocalExtensionAuthentication.Create();
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                    LocalExtensionAuthentication.MatchesCertificate(certificate, authentication.ServerCertificate),
            };
            // The deployment's cancellation token bounds operations, as for V1 extensions.
            client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"https://127.0.0.1:{port}/"),
                Timeout = Timeout.InfiniteTimeSpan,
            };
            handler.ClientCertificates.Add(authentication.ClientCertificate);

            started = process.Start();
            if (!started)
            {
                throw new InvalidOperationException("No extension process was started.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using (var input = process.StandardInput.BaseStream)
            {
                await authentication.WriteBootstrapAsync(input, deadline.Token);
            }

            await WaitForReadiness(process, client, deadline.Token);
            ready = true;
            return new(process, client, authentication);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A crashed extension can also surface as a failed handshake or write, so report its exit code first, as V1 does.
            var reason = exception switch
            {
                _ when started && HasExited(process) => $"The extension exited with code {process.ExitCode}.",
                OperationCanceledException => "The startup deadline elapsed.",
                HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => UnauthenticatedPeerReason,
                Win32Exception => "The extension executable could not be launched.",
                _ => "The extension did not become ready.",
            };
            throw new InvalidOperationException($"Failed to start V2 extension {binaryUri}. {reason}", exception);
        }
        finally
        {
            if (!ready)
            {
                await Cleanup(process, started, client, authentication);
            }
        }
    }

    private static void WriteTrace(IOUri binaryUri, string stream, string? data)
    {
        if (!string.IsNullOrEmpty(data))
        {
            Trace.WriteLine($"[{binaryUri}] {stream}: {data}");
        }
    }

    // The process can still be exiting when the connection fails, so give it a moment before deciding it's running.
    private static bool HasExited(Process process) => process.WaitForExit(TimeSpan.FromMilliseconds(500));

    private static async Task WaitForReadiness(Process process, HttpClient client, CancellationToken cancellationToken)
    {
        while (!process.HasExited)
        {
            try
            {
                using var response = await client.GetAsync("ping", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                // Health checks report 503 while the extension warms up; keep waiting, as readiness probes do.
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable)
                {
                    response.EnsureSuccessStatusCode();
                    return;
                }
            }
            catch (HttpRequestException exception)
                when (exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        throw new InvalidOperationException($"The extension exited with code {process.ExitCode}.");
    }

    public async Task<HttpResponseMessage> Call(
        LocalDeploymentEngineHost.ExtensionInfo extension,
        HttpContent content,
        string correlationRequestId,
        CancellationToken cancellationToken)
    {
        var route = (extension.Route, extension.Method) switch
        {
            ("resource", "get") => "resource/get",
            ("resource", "delete") => "resource/delete",
            ("resource", "preview") => "resource/preview",
            ("resource", "createOrUpdate") => "resource/createOrUpdate",
            ("longRunningOperation", "get") => "longRunningOperation/get",
            _ => throw new InvalidOperationException("Unsupported V2 extension operation."),
        };
        var version = Uri.EscapeDataString(extension.ExtensionVersion);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/{version}/{route}") { Content = content };
        request.Headers.Add("x-ms-client-request-id", Guid.NewGuid().ToString());
        request.Headers.Add("x-ms-correlation-request-id", correlationRequestId);
        // The V2 contract requires Referer: the URL of the host that sends the request.
        request.Headers.Referrer = client.BaseAddress;
        try
        {
            var response = await client.SendAsync(request, cancellationToken);
            Trace.WriteLine($"Local V2 extension {route}: HTTP {(int)response.StatusCode}");
            return response;
        }
        finally
        {
            // The deployment engine owns the request content.
            request.Content = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) == 0)
        {
            await Cleanup(process, true, client, authentication);
        }
    }

    private static async Task Cleanup(Process process, bool started, HttpClient? client, LocalExtensionAuthentication? authentication)
    {
        client?.Dispose();
        try
        {
            if (started && !process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    return;
                }

                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(deadline.Token);
            }
        }
        catch (Exception exception) when (exception is Win32Exception or OperationCanceledException or InvalidOperationException)
        {
            // Never let cleanup replace the startup error the user needs to see.
            Trace.TraceWarning($"Unable to stop local V2 extension process: {exception.GetType().Name}");
        }
        finally
        {
            process.Dispose();
            authentication?.Dispose();
        }
    }
}
