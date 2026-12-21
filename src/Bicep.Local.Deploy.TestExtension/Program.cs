// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

// V2 extension used by the local launcher tests. It consumes the launch bootstrap, records its process ID next to
// the executable, then behaves according to the adjacent "mode" file.
var directory = Path.GetDirectoryName(Environment.ProcessPath) ?? throw new InvalidOperationException("The process path is unknown.");
var modeText = await File.ReadAllTextAsync(Path.Combine(directory, "mode"));
var mode = modeText.Trim();

byte[] serverBytes, clientBytes, keyName;
using (var input = Console.OpenStandardInput())
{
    var header = new byte[16];
    await input.ReadExactlyAsync(header);
    serverBytes = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4))];
    clientBytes = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8))];
    keyName = new byte[BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(12))];
    await input.ReadExactlyAsync(serverBytes);
    await input.ReadExactlyAsync(clientBytes);
    await input.ReadExactlyAsync(keyName);
}

var pendingProcessIdPath = Path.Combine(directory, "pid.tmp");
await File.WriteAllTextAsync(pendingProcessIdPath, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
File.Move(pendingProcessIdPath, Path.Combine(directory, "pid"));

switch (mode)
{
    case "never-ready":
        await Task.Delay(Timeout.Infinite);
        break;
    case "exit":
        return 3;
    case "wrong-certificate":
        using (var unexpected = CreateUnexpectedCertificate(directory))
        {
            await Serve(unexpected, clientCertificate: null, directory);
        }

        break;
    case "extension":
    case "warming-up":
        using (var server = LoadLaunchCertificate(serverBytes, keyName))
        {
            await Serve(server, clientBytes, directory, unavailablePings: mode == "warming-up" ? 2 : 0);
        }

        break;
    default:
        throw new InvalidOperationException($"Unknown mode '{mode}'.");
}

return 0;

static async Task Serve(X509Certificate2 certificate, byte[]? clientCertificate, string directory, int unavailablePings = 0)
{
    var portText = Environment.GetEnvironmentVariable("EXTENSION_PORT") ?? throw new InvalidOperationException("EXTENSION_PORT is not set.");
    var port = int.Parse(portText, CultureInfo.InvariantCulture);
    var extension = new FixtureExtension(directory, unavailablePings);
    var listener = new TcpListener(IPAddress.Loopback, port);
    listener.Start();
    while (true)
    {
        var client = await listener.AcceptTcpClientAsync();
        _ = Task.Run(() => extension.HandleConnection(client, certificate, clientCertificate));
    }
}

static X509Certificate2 LoadLaunchCertificate(byte[] serverBytes, byte[] keyName)
{
    if (keyName.Length == 0)
    {
        var flags = OperatingSystem.IsLinux() ? X509KeyStorageFlags.EphemeralKeySet : X509KeyStorageFlags.DefaultKeySet;
        return X509CertificateLoader.LoadPkcs12(serverBytes, null, flags);
    }

    if (!OperatingSystem.IsWindows())
    {
        throw new InvalidOperationException("A key name is only sent on Windows.");
    }

    using var key = CngKey.Open(Encoding.UTF8.GetString(keyName));
    using var algorithm = new ECDsaCng(key);
    using var certificate = X509CertificateLoader.LoadCertificate(serverBytes);
    return certificate.CopyWithPrivateKey(algorithm);
}

static X509Certificate2 CreateUnexpectedCertificate(string directory)
{
    if (OperatingSystem.IsWindows())
    {
        // Schannel needs a persisted key, and the launcher kills this process before it could delete one,
        // so the test deletes the named key recorded here.
        var name = $"Bicep-TestExtension-{Guid.NewGuid():N}";
        using var cngKey = CngKey.Create(CngAlgorithm.ECDsaP256, name);
        File.WriteAllText(Path.Combine(directory, "keyname"), name);
        using var windowsKey = new ECDsaCng(cngKey);
        return CreateSelfSigned(windowsKey);
    }

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    return CreateSelfSigned(key);
}

static X509Certificate2 CreateSelfSigned(ECDsa key)
{
    var request = new CertificateRequest("CN=Unexpected Extension", key, HashAlgorithmName.SHA256);
    return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
}

// Answers /ping with 503 for the first unavailablePings requests, like an extension whose health checks are warming up.
internal sealed class FixtureExtension(string directory, int unavailablePings)
{
    private readonly Lock gate = new();
    private JsonObject? specification;
    private int polls;
    private int pings;

    public async Task HandleConnection(TcpClient client, X509Certificate2 certificate, byte[]? clientCertificate)
    {
        using (client)
        using (var tls = new SslStream(client.GetStream()))
        {
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    ClientCertificateRequired = clientCertificate is not null,
                    RemoteCertificateValidationCallback = (_, presented, _, _) =>
                        clientCertificate is null || (presented is not null && presented.GetRawCertData().AsSpan().SequenceEqual(clientCertificate)),
                });

                while (await ReadRequest(tls) is { } request)
                {
                    var (status, body) = this.Handle(request);
                    var payload = Encoding.UTF8.GetBytes(body);
                    var reason = status switch { 200 => "OK", 202 => "Accepted", 503 => "Service Unavailable", _ => "Not Found" };
                    var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\n\r\n";
                    await tls.WriteAsync(Encoding.ASCII.GetBytes(head));
                    await tls.WriteAsync(payload);
                }
            }
            catch (Exception exception) when (exception is AuthenticationException or IOException)
            {
            }
            catch (Exception exception)
            {
                // Record fixture defects so a failing test shows the cause instead of a dropped connection.
                lock (this.gate)
                {
                    File.AppendAllText(Path.Combine(directory, "errors"), $"{exception}\n");
                }
            }
        }
    }

    private (int Status, string Body) Handle((string Method, string Path, Dictionary<string, string> Headers, string Body) request)
    {
        lock (this.gate)
        {
            var headers = string.Join(' ', new[] { "x-ms-client-request-id", "x-ms-correlation-request-id" }
                .Select(name => $"{name}={request.Headers.ContainsKey(name)}"));
            File.AppendAllText(Path.Combine(directory, "requests"), $"{request.Method} {request.Path} {headers}\n");

            if (request.Method == "GET" && request.Path == "/ping")
            {
                return ++this.pings > unavailablePings ? (200, "") : (503, "");
            }

            if (request.Method != "POST")
            {
                return (404, "{}");
            }

            if (request.Path.EndsWith("/resource/createOrUpdate", StringComparison.Ordinal))
            {
                this.specification = JsonNode.Parse(request.Body)?.AsObject();
                return (202, """{"status":"Running","retryAfterSeconds":1,"operationHandle":{"operationId":"fixture"}}""");
            }

            if (request.Path.EndsWith("/longRunningOperation/get", StringComparison.Ordinal))
            {
                return ++this.polls < 2
                    ? (200, """{"status":"Running","retryAfterSeconds":1,"operationHandle":{"operationId":"fixture"}}""")
                    : (200, """{"status":"Succeeded"}""");
            }

            if (request.Path.EndsWith("/resource/get", StringComparison.Ordinal) && this.specification is { } spec)
            {
                var properties = spec["properties"]?.DeepClone().AsObject() ?? [];
                properties["body"] = "fixture body";
                return (200, new JsonObject
                {
                    ["type"] = spec["type"]?.DeepClone(),
                    ["apiVersion"] = spec["apiVersion"]?.DeepClone(),
                    ["identifiers"] = new JsonObject(),
                    ["properties"] = properties,
                }.ToJsonString());
            }

            return (404, "{}");
        }
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Headers, string Body)?> ReadRequest(Stream stream)
    {
        var head = new List<byte>();
        var buffer = new byte[1];
        while (head.Count < 4 || head[^4] != '\r' || head[^3] != '\n' || head[^2] != '\r' || head[^1] != '\n')
        {
            if (await stream.ReadAsync(buffer) == 0)
            {
                return null;
            }

            head.Add(buffer[0]);
        }

        var lines = Encoding.ASCII.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var requestLine = lines[0].Split(' ');
        var headers = lines.Skip(1)
            .Select(line => line.Split(':', 2))
            .ToDictionary(parts => parts[0].Trim().ToLowerInvariant(), parts => parts[1].Trim());
        var body = new MemoryStream();
        if (headers.TryGetValue("transfer-encoding", out var encoding) && encoding.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            while (true)
            {
                var sizeLine = await ReadLine(stream);
                var size = int.Parse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (size == 0)
                {
                    break;
                }

                var chunk = new byte[size];
                await stream.ReadExactlyAsync(chunk);
                body.Write(chunk);
                await ReadLine(stream);
            }

            await ReadLine(stream);
        }
        else if (headers.TryGetValue("content-length", out var length))
        {
            var content = new byte[int.Parse(length, CultureInfo.InvariantCulture)];
            await stream.ReadExactlyAsync(content);
            body.Write(content);
        }

        return (requestLine[0], requestLine[1], headers, Encoding.UTF8.GetString(body.ToArray()));
    }

    private static async Task<string> ReadLine(Stream stream)
    {
        var line = new List<byte>();
        var buffer = new byte[1];
        while (line.Count < 2 || line[^2] != '\r' || line[^1] != '\n')
        {
            await stream.ReadExactlyAsync(buffer);
            line.Add(buffer[0]);
        }

        return Encoding.ASCII.GetString([.. line]).TrimEnd();
    }
}
