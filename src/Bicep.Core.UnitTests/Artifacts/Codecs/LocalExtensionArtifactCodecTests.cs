// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Formats.Tar;
using System.IO.Compression;
using Bicep.Core.Artifacts.Codecs;
using Bicep.Core.Artifacts.Packages;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bicep.Core.UnitTests.Artifacts.Codecs
{
    [TestClass]
    public class LocalExtensionArtifactCodecTests
    {
        [TestMethod]
        public async Task Decode_EncodedV2Package_ReturnsV2BinariesSeparately()
        {
            var architecture = SupportedArchitectures.All[0];
            var package = new ExtensionArtifactPackage(BinaryData.FromString("types"), [new(architecture, BinaryData.FromString("binary"))])
            {
                BinaryLayerVersion = ExtensionBinaryLayerVersion.V2,
            };

            var encoded = await LocalExtensionArtifactCodec.Encode(package);
            var decoded = LocalExtensionArtifactCodec.Decode(encoded);

            decoded.Types.ToString().Should().Be("types");
            decoded.Binaries.Should().BeEmpty("older Bicep versions must not treat a V2 binary as a gRPC binary");
            decoded.V2Binaries.Select(binary => (binary.Architecture, binary.Data.ToString())).Should().Equal((architecture, "binary"));
        }

        [TestMethod]
        public void Decode_ArchiveWithV1AndV2Binaries_ReturnsBoth()
        {
            var archive = CreateArchive(("types.tgz", "types"), ("linux-x64.bin", "v1"), ("win-x64.v2.bin", "v2"));

            var decoded = LocalExtensionArtifactCodec.Decode(archive);

            decoded.Binaries.Select(binary => (binary.Architecture.Name, binary.Data.ToString())).Should().Equal(("linux-x64", "v1"));
            decoded.V2Binaries.Select(binary => (binary.Architecture.Name, binary.Data.ToString())).Should().Equal(("win-x64", "v2"));
        }

        [TestMethod]
        [DataRow("win-x64.v2.bin", true)]
        [DataRow("future-arch.v2.bin", false)]
        [DataRow("win-x64.bin", false)]
        public void GetV2Architectures_MatchesOnlyEntriesThatDecodeReturns(string entryName, bool expected)
        {
            var archive = CreateArchive(("types.tgz", "types"), (entryName, "binary"));

            var architectures = LocalExtensionArtifactCodec.GetV2Architectures(archive.ToStream());

            string[] expectedArchitectures = expected ? ["win-x64"] : [];
            architectures.Should().BeEquivalentTo(expectedArchitectures);
            LocalExtensionArtifactCodec.Decode(archive).V2Binaries.Select(binary => binary.Architecture.Name).Should().BeEquivalentTo(architectures);
        }

        private static BinaryData CreateArchive(params (string Name, string Contents)[] entries)
        {
            using var stream = new MemoryStream();
            using (var gzip = new GZipStream(stream, CompressionMode.Compress, leaveOpen: true))
            using (var writer = new TarWriter(gzip))
            {
                foreach (var (name, contents) in entries)
                {
                    writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = BinaryData.FromString(contents).ToStream() });
                }
            }

            return BinaryData.FromBytes(stream.ToArray());
        }

        [TestMethod]
        public void Read_NonArchiveContent_ThrowsInvalidDataException()
        {
            var binaryData = BinaryData.FromString("this is not a valid tgz archive");

            Action fail = () => LocalExtensionArtifactCodec.Decode(binaryData);

            // The tiered exception handling in LocalModuleRegistry.RestoreArtifacts relies on
            // non-archive content surfacing as InvalidDataException (see https://github.com/Azure/bicep/issues/19165).
            fail.Should().Throw<InvalidDataException>();
        }

        [TestMethod]
        public void Read_ArchiveMissingTypesEntry_ThrowsDescriptiveError()
        {
            var binaryData = BuildGzippedTar(("not-types.txt", BinaryData.FromString("hello")));

            Action fail = () => LocalExtensionArtifactCodec.Decode(binaryData);

            fail.Should().Throw<InvalidOperationException>()
                .WithMessage("The extension package does not contain a 'types.tgz' entry.");
        }

        private static BinaryData BuildGzippedTar(params (string ArchivePath, BinaryData Data)[] entries)
        {
            using var stream = new MemoryStream();

            using (var gzStream = new GZipStream(stream, CompressionMode.Compress, leaveOpen: true))
            {
                using var tarWriter = new TarWriter(gzStream, leaveOpen: true);

                foreach (var (archivePath, data) in entries)
                {
                    tarWriter.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, archivePath)
                    {
                        DataStream = data.ToStream(),
                    });
                }
            }

            stream.Seek(0, SeekOrigin.Begin);

            return BinaryData.FromStream(stream);
        }
    }
}
