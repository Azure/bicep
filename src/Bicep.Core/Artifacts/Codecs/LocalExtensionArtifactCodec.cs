// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Formats.Tar;
using System.IO.Compression;
using Bicep.Core.Artifacts.Packages;
using Bicep.Core.Extensions;

namespace Bicep.Core.Artifacts.Codecs;

/// <summary>
/// Converts an extension package to and from a local extension file: a gzipped tar with <c>types.tgz</c>, one
/// <c>&lt;architecture&gt;.bin</c> entry per V1 (gRPC) binary and one <c>&lt;architecture&gt;.v2.bin</c> entry per V2 (HTTP) binary.
/// Older Bicep versions ignore the V2 entries and see a types-only package.
/// </summary>
public static class LocalExtensionArtifactCodec
{
    public static async Task<BinaryData> Encode(ExtensionArtifactPackage package)
    {
        ExtensionArtifactPackage.ThrowIfDecodedV2Binaries(package);

        var v1Binaries = package.BinaryLayerVersion == ExtensionBinaryLayerVersion.V1 ? package.Binaries : [];
        var v2Binaries = package.BinaryLayerVersion == ExtensionBinaryLayerVersion.V2 ? package.Binaries : [];

        using var stream = new MemoryStream();

        using (var gzStream = new GZipStream(stream, CompressionMode.Compress, leaveOpen: true))
        {
            using var tarWriter = new TarWriter(gzStream, leaveOpen: true);

            await AddFileToTar(tarWriter, "types.tgz", package.Types);

            foreach (var binary in v1Binaries)
            {
                await AddFileToTar(tarWriter, $"{binary.Architecture.Name}.bin", binary.Data);
            }

            foreach (var binary in v2Binaries)
            {
                await AddFileToTar(tarWriter, $"{binary.Architecture.Name}.v2.bin", binary.Data);
            }
        }

        stream.Seek(0, SeekOrigin.Begin);

        return await BinaryData.FromStreamAsync(stream);
    }

    public static ExtensionArtifactPackage Decode(BinaryData binaryData)
    {
        using var gzipStream = new GZipStream(binaryData.ToStream(), CompressionMode.Decompress);
        using var tarReader = new TarReader(gzipStream);

        var dataDict = new Dictionary<string, BinaryData>();

        while (tarReader.GetNextEntry() is { } entry)
        {
            var stream = entry.DataStream ?? throw new InvalidOperationException($"Stream for {entry.Name} is null.");
            dataDict[entry.Name] = BinaryData.FromStream(stream);
        }

        var binaries = new List<ExtensionBinary>();
        var v2Binaries = new List<ExtensionBinary>();
        foreach (var architecture in SupportedArchitectures.All)
        {
            if (dataDict.TryGetValue($"{architecture.Name}.bin") is { } binary)
            {
                binaries.Add(new(architecture, binary));
            }

            if (dataDict.TryGetValue($"{architecture.Name}.v2.bin") is { } v2Binary)
            {
                v2Binaries.Add(new(architecture, v2Binary));
            }
        }

        if (!dataDict.TryGetValue("types.tgz", out var types))
        {
            throw new InvalidOperationException("The extension package does not contain a 'types.tgz' entry.");
        }

        return new(
            Types: types,
            Binaries: [.. binaries])
        {
            V2Binaries = [.. v2Binaries],
        };
    }

    /// <summary>
    /// Lists the architectures of the V2 binaries that <see cref="Decode"/> would return, without reading the binaries.
    /// </summary>
    public static IReadOnlySet<string> GetV2Architectures(Stream archive)
    {
        using var gzipStream = new GZipStream(archive, CompressionMode.Decompress);
        using var tarReader = new TarReader(gzipStream);

        var architectures = new HashSet<string>();
        while (tarReader.GetNextEntry() is { } entry)
        {
            if (SupportedArchitectures.All.FirstOrDefault(architecture => entry.Name == $"{architecture.Name}.v2.bin") is { } match)
            {
                architectures.Add(match.Name);
            }
        }

        return architectures;
    }

    private static async Task AddFileToTar(TarWriter tarWriter, string archivePath, BinaryData binaryData)
    {
        var tarEntry = new PaxTarEntry(TarEntryType.RegularFile, archivePath)
        {
            DataStream = binaryData.ToStream(),
        };

        await tarWriter.WriteEntryAsync(tarEntry);
    }
}
