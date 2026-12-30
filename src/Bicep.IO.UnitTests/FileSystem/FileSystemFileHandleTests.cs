// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using FluentAssertions;

namespace Bicep.IO.UnitTests.FileSystem
{
    [TestClass]
    public class FileSystemFileHandleTests
    {
        [TestMethod]
        public void Exists_FileDoesNotExist_ReturnsFalse()
        {
            // Arrange.
            var fileSystem = new MockFileSystem();
            var fileHandle = CreateFileSystemFileHandle(fileSystem, "/file");

            // Act & Assert.
            fileHandle.Exists().Should().BeFalse();
        }

        [TestMethod]
        public void Exists_FileExists_ReturnsTrue()
        {
            // Arrange.
            var fileSystem = new MockFileSystem();
            fileSystem.AddFile("/file", new MockFileData("content"));
            var fileHandle = CreateFileSystemFileHandle(fileSystem, "/file");

            // Act & Assert.
            fileHandle.Exists().Should().BeTrue();
        }

        [TestMethod]
        public void GetParent_ByDefault_ReturnsParentDirectory()
        {
            // Arrange.
            var fileSystem = new MockFileSystem();
            var fileHandle = CreateFileSystemFileHandle(fileSystem, "/dir/file");

            // Act.
            var parentDirectory = fileHandle.GetParent();

            // Assert.
            parentDirectory.Uri.GetFilePath().Should().Be(fileSystem.Path.GetFullPath("/dir/"));
        }

        [TestMethod]
        public void OpenWrite_ParentDirectoriesDoNotExist_CreatesParentDirectories()
        {
            // Arrange.
            var fileSystem = new MockFileSystem();
            var fileHandle = CreateFileSystemFileHandle(fileSystem, "/dir/subdir/file.txt");

            // Act.
            using (var stream = fileHandle.OpenWrite())
            {
                var content = Encoding.UTF8.GetBytes("Hello, World!");
                stream.Write(content, 0, content.Length);
            }

            // Assert.
            fileSystem.Directory.Exists("/dir/subdir").Should().BeTrue();
            fileSystem.File.Exists("/dir/subdir/file.txt").Should().BeTrue();
            fileSystem.File.ReadAllText("/dir/subdir/file.txt").Should().Be("Hello, World!");
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ReplaceContentsAsync_InterruptedWrite_PreservesOriginalAndRemovesTemporaryFile(bool cancel)
        {
            var directory = Directory.CreateTempSubdirectory();
            var path = Path.Combine(directory.FullName, "main.bicep");
            try
            {
                File.WriteAllText(path, "original");
                var handle = new FileSystemFileHandle(new System.IO.Abstractions.FileSystem(), IOUri.FromFilePath(path));
                using var cancellation = new CancellationTokenSource();
                Func<Task> replace = () => handle.ReplaceContentsAsync(async (stream, token) =>
                {
                    await stream.WriteAsync("partial"u8.ToArray(), token);
                    if (!cancel)
                    {
                        throw new IOException("Write failed.");
                    }

                    cancellation.Cancel();
                }, cancellation.Token);

                if (cancel)
                {
                    await replace.Should().ThrowAsync<OperationCanceledException>();
                }
                else
                {
                    await replace.Should().ThrowAsync<IOException>().WithMessage("Write failed.");
                }

                File.ReadAllText(path).Should().Be("original");
                Directory.GetFiles(directory.FullName).Should().Equal(path);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ReplaceContentsAsync_SymbolicLink_PreservesLinkAndTargetPermissions()
        {
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var path = Path.Combine(directory.FullName, "main.bicep");
                var link = Path.Combine(directory.FullName, "link.bicep");
                File.WriteAllText(path, "original");
                const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, mode);
                }

                try
                {
                    File.CreateSymbolicLink(link, "main.bicep");
                }
                catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
                {
                    Assert.Inconclusive("Creating symbolic links requires Developer Mode or elevated privileges on Windows.");
                }

                var handle = new FileSystemFileHandle(new System.IO.Abstractions.FileSystem(), IOUri.FromFilePath(link));

                await handle.ReplaceContentsAsync((stream, token) => stream.WriteAsync("updated"u8.ToArray(), token).AsTask());

                new FileInfo(link).LinkTarget.Should().Be("main.bicep");
                File.ReadAllText(path).Should().Be("updated");
                if (!OperatingSystem.IsWindows())
                {
                    File.GetUnixFileMode(path).Should().Be(mode);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static FileSystemFileHandle CreateFileSystemFileHandle(MockFileSystem fileSystem, string path)
        {
            path = fileSystem.Path.GetFullPath(path);

            return new FileSystemFileHandle(fileSystem, IOUri.FromFilePath(path));
        }
    }
}
