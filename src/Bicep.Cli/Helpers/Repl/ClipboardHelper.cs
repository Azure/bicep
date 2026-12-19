// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using TextCopy;

namespace Bicep.Cli.Helpers.Repl;

/// <summary>
/// Wraps <see cref="IClipboard"/> so OS clipboard failures (such as a missing Linux/WSL clipboard utility,
/// a headless session with no display, or a helper timeout) report <see langword="false"/> rather than
/// crashing the interactive console.
/// </summary>
public sealed class ClipboardHelper(IClipboard clipboard)
{
    public ClipboardHelper()
        : this(new Clipboard())
    {
    }

    public bool TrySetText(string text)
    {
        try
        {
            clipboard.SetText(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> TrySetTextAsync(string text, CancellationToken cancellationToken = default)
    {
        try
        {
            await clipboard.SetTextAsync(text, cancellationToken);
            return true;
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

    public bool TryGetText(out string? text)
    {
        try
        {
            text = clipboard.GetText();
            return true;
        }
        catch
        {
            text = null;
            return false;
        }
    }

    public async Task<(bool Success, string? Text)> TryGetTextAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return (true, await clipboard.GetTextAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (false, null);
        }
    }
}
