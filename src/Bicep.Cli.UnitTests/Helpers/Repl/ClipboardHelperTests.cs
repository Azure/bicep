// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Bicep.Cli.Helpers.Repl;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TextCopy;

namespace Bicep.Cli.UnitTests.Helpers.Repl;

[TestClass]
public class ClipboardHelperTests
{
    [TestMethod]
    public async Task ClipboardHelper_reads_and_writes_when_underlying_clipboard_succeeds()
    {
        string? stored = null;
        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetText(It.IsAny<string>()))
            .Callback<string>(value => stored = value);
        inner.Setup(x => x.SetTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((value, _) => stored = value)
            .Returns(Task.CompletedTask);
        inner.Setup(x => x.GetText())
            .Returns(() => stored);
        inner.Setup(x => x.GetTextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => stored);

        var clipboard = new ClipboardHelper(inner.Object);

        clipboard.TrySetText("hello").Should().BeTrue();
        clipboard.TryGetText(out var syncText).Should().BeTrue();
        syncText.Should().Be("hello");

        (await clipboard.TrySetTextAsync("var x = '💪'")).Should().BeTrue();
        var (success, asyncText) = await clipboard.TryGetTextAsync();
        success.Should().BeTrue();
        asyncText.Should().Be("var x = '💪'");
    }

    [TestMethod]
    public async Task ClipboardHelper_reports_failure_without_throwing_when_underlying_clipboard_throws()
    {
        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetText(It.IsAny<string>()))
            .Throws(new InvalidOperationException("Could not execute process"));
        inner.Setup(x => x.SetTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Could not execute process"));
        inner.Setup(x => x.GetText())
            .Throws(new InvalidOperationException("No display"));
        inner.Setup(x => x.GetTextAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("No display"));

        var clipboard = new ClipboardHelper(inner.Object);

        clipboard.TrySetText("hello").Should().BeFalse();
        (await clipboard.TrySetTextAsync("hello")).Should().BeFalse();

        clipboard.TryGetText(out var syncText).Should().BeFalse();
        syncText.Should().BeNull();

        var (success, asyncText) = await clipboard.TryGetTextAsync();
        success.Should().BeFalse();
        asyncText.Should().BeNull();
    }

    [TestMethod]
    public async Task ClipboardHelper_propagates_genuine_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetTextAsync(It.IsAny<string>(), cts.Token))
            .ThrowsAsync(new OperationCanceledException(cts.Token));
        inner.Setup(x => x.GetTextAsync(cts.Token))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var clipboard = new ClipboardHelper(inner.Object);

        await FluentActions.Invoking(() => clipboard.TrySetTextAsync("hello", cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Invoking(() => clipboard.TryGetTextAsync(cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }
}
