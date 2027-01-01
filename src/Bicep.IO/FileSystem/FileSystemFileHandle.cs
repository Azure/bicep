// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Abstractions;
using System.Linq;
using System.Reflection.Metadata;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Bicep.IO.Abstraction;

namespace Bicep.IO.FileSystem
{
    public sealed class FileSystemFileHandle : FileSystemIOHandle, IFileHandle
    {
        public FileSystemFileHandle(IFileSystem fileSystem, IOUri uri)
            : base(fileSystem, EnsureNoTrailingSlash(uri))
        {
        }

        public override bool Exists() => this.FileSystem.File.Exists(this.FilePath);

        public IFileHandle EnsureExists()
        {
            this.GetParent().EnsureExists();

            using (this.FileSystem.File.Open(this.FilePath, FileMode.Append, FileAccess.Write))
            {
            }

            return this;
        }

        public Stream OpenRead() => this.FileSystem.File.OpenRead(this.FilePath);

        public Stream OpenWrite()
        {
            this.GetParent().EnsureExists();

            return this.FileSystem.FileStream.New(this.FilePath, FileMode.Create, FileAccess.Write, FileShare.None);
        }

        public async Task ReplaceContentsAsync(Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = this.FileSystem.File;
            var destination = file.ResolveLinkTarget(this.FilePath, returnFinalTarget: true)?.FullName ?? this.FilePath;
            // A rename on Unix only requires directory permissions. Check write access without truncating the file.
            using (file.Open(destination, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
            }

            var directory = this.FileSystem.Path.GetDirectoryName(destination) ?? throw new IOException($"No parent directory for '{destination}'.");
            var tempPath = this.FileSystem.Path.Combine(directory, this.FileSystem.Path.GetRandomFileName());
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            var stream = this.FileSystem.FileStream.New(tempPath, options);
            try
            {
                await using (stream)
                {
                    await write(stream, cancellationToken);
                }

                if (!OperatingSystem.IsWindows())
                {
                    file.SetUnixFileMode(tempPath, file.GetUnixFileMode(destination));
                }

                cancellationToken.ThrowIfCancellationRequested();
                file.Replace(tempPath, destination, null);
            }
            catch
            {
                file.Delete(tempPath);
                throw;
            }
        }

        public string ReadAllText() => this.FileSystem.File.ReadAllText(this.FilePath);

        public Task<string> ReadAllTextAsync(CancellationToken cancellationToken = default) =>
            this.FileSystem.File.ReadAllTextAsync(this.FilePath, cancellationToken);

        public void WriteAllText(string text)
        {
            this.GetParent().EnsureExists();
            this.FileSystem.File.WriteAllText(this.FilePath, text);
        }

        public async Task WriteAllTextAsync(string text, CancellationToken cancellationToken = default)
        {
            this.GetParent().EnsureExists();

            await this.FileSystem.File.WriteAllTextAsync(this.FilePath, text, cancellationToken);
        }

        public void Delete() => this.FileSystem.File.Delete(this.FilePath);

        public void MakeExecutable()
        {
            if (!OperatingSystem.IsWindows())
            {
                this.FileSystem.File.SetUnixFileMode(this.FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public IDirectoryHandle GetParent()
        {
            var parentUri = this.Uri.Resolve(".");

            return new FileSystemDirectoryHandle(this.FileSystem, parentUri);
        }

        public IFileLock? TryLock() => FileSystemStreamLock.TryCreate(this.FileSystem, this.FilePath);

        private static IOUri EnsureNoTrailingSlash(IOUri uri)
        {
            if (uri.Path.EndsWith('/'))
            {
                throw new IOException($"File path '{uri}' must not end with a slash.");
            }

            return uri;
        }
    }
}
