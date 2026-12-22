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
    public async Task TrySetTextAsync_writes_text_without_reading_it_back_by_default()
    {
        // The strict mock throws on GetTextAsync, which would be reported as a failure.
        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetTextAsync("var x = '💪'", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var clipboard = new ClipboardHelper(inner.Object, verifyWrites: false);

        (await clipboard.TrySetTextAsync("var x = '💪'")).Should().BeTrue();
        inner.VerifyAll();
    }

    [TestMethod]
    public async Task TrySetTextAsync_reports_failure_without_throwing_when_underlying_clipboard_throws()
    {
        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetTextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Could not execute process"));

        var clipboard = new ClipboardHelper(inner.Object, verifyWrites: false);

        (await clipboard.TrySetTextAsync("hello")).Should().BeFalse();
    }

    [TestMethod]
    [DataRow("hello", true)]
    [DataRow("previous contents", false)]
    [DataRow(null, false)]
    public async Task TrySetTextAsync_with_verification_succeeds_only_when_clipboard_contains_written_text(string? textAfterWrite, bool expected)
    {
        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetTextAsync("hello", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        inner.Setup(x => x.GetTextAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(textAfterWrite);

        var clipboard = new ClipboardHelper(inner.Object, verifyWrites: true);

        (await clipboard.TrySetTextAsync("hello")).Should().Be(expected);
    }

    [TestMethod]
    public async Task TrySetTextAsync_propagates_genuine_cancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var inner = new Mock<IClipboard>(MockBehavior.Strict);
        inner.Setup(x => x.SetTextAsync(It.IsAny<string>(), cts.Token))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var clipboard = new ClipboardHelper(inner.Object, verifyWrites: false);

        await FluentActions.Invoking(() => clipboard.TrySetTextAsync("hello", cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }
}
