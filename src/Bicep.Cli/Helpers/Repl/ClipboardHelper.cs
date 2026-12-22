// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using TextCopy;

namespace Bicep.Cli.Helpers.Repl;

/// <summary>
/// Wraps <see cref="IClipboard"/> so OS clipboard failures (such as a missing Linux/WSL clipboard utility,
/// a headless session with no display, or a helper timeout) report <see langword="false"/> rather than
/// crashing the interactive console.
/// </summary>
/// <param name="clipboard">The underlying clipboard.</param>
/// <param name="verifyWrites">
/// Whether to read the text back after writing it. Needed on macOS, where TextCopy ignores the result of the
/// native write, so a failed write is otherwise indistinguishable from a successful one.
/// </param>
public sealed class ClipboardHelper(IClipboard clipboard, bool verifyWrites)
{
    public async Task<bool> TrySetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        try
        {
            await clipboard.SetTextAsync(text, cancellationToken);

            return !verifyWrites ||
                string.Equals(await clipboard.GetTextAsync(cancellationToken), text, StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
