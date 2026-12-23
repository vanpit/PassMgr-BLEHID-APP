using System.Text.Json;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class TextTransferTests
{
    [Theory]
    [InlineData("completed")]
    [InlineData("cancelled")]
    [InlineData("failed")]
    [InlineData("apply-failed")]
    public async Task TemporaryIntervalIsRestoredAfterEveryOutcome(string outcome)
    {
        var interval = 50;
        var changes = new List<int>();
        async Task Transfer() => await TextTransfer.WithTemporaryIntervalAsync(true,
            () =>
            {
                interval = 5;
                changes.Add(interval);
                return outcome == "apply-failed"
                    ? Task.FromException(new InvalidOperationException("config"))
                    : Task.CompletedTask;
            },
            () => outcome switch
            {
                "cancelled" => Task.FromCanceled(new CancellationToken(true)),
                "failed" => Task.FromException(new InvalidOperationException("send")),
                _ => Task.CompletedTask
            },
            () =>
            {
                interval = 50;
                changes.Add(interval);
                return Task.CompletedTask;
            });
        if (outcome == "cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(Transfer);
        else if (outcome is "failed" or "apply-failed")
            await Assert.ThrowsAsync<InvalidOperationException>(Transfer);
        else await Transfer();
        Assert.Equal(50, interval);
        Assert.Equal(new[] { 5, 50 }, changes);
    }

    private static IReadOnlyList<TextTransferChunk> Prepare(string text, int maxText = 256,
        int maxActions = 32, int maxBytes = 480, int extension = 1) =>
        TextTransfer.Prepare(text, extension, maxText, maxActions, maxBytes, true, true);

    private static string Reconstruct(IEnumerable<TextTransferChunk> chunks) =>
        string.Concat(chunks.SelectMany(c => c.Steps).Select(s =>
            s.Type == QuickActionStepType.Text ? s.Text : s.Key == "TAB" ? "\t" : "\n"));

    [Theory]
    [InlineData(4, 1)]
    [InlineData(256, 1)]
    [InlineData(2220, 9)]
    public void MaxBatchesBase64WithinBleLimitsWithoutChangingContents(int length, int expectedChunks)
    {
        var payload = Convert.ToBase64String(Enumerable.Range(0, length / 4 * 3)
            .Select(i => (byte)i).ToArray());
        var capabilities = new TextTransferCapabilities(4, 256, 32, 480,
            new HashSet<string> { "ENTER" }, new HashSet<string>(), false, 5000)
        {
            MaxKeysPerChunk = 256
        };
        var parsed = TextTransfer.AppendEnter(TextShortcutParser.Parse(payload, false), payload.Length);
        var chunks = TextTransfer.Prepare(parsed, capabilities);
        Assert.Equal(expectedChunks + 1, chunks.Count);
        Assert.Equal(payload, Reconstruct(chunks.Take(expectedChunks)));
        Assert.Equal("ENTER", Assert.Single(chunks[^1].Steps).Key);
        Assert.All(chunks, chunk => Assert.InRange(
            Protocol.TextCommand(uint.MaxValue, chunk.Steps, capabilities.Extension).Length, 1, 480));
    }

    [Theory]
    [InlineData(7, 1)]
    [InlineData(20, 1)]
    [InlineData(600, 30)]
    public void SingleLinesPreserveTextAcrossChunkBoundaries(int length, int count)
    {
        var text = new string('x', length);
        var chunks = Prepare(text);
        Assert.Equal(count, chunks.Count);
        Assert.Equal(text, Reconstruct(chunks));
        Assert.Equal(length, chunks.Sum(c => c.SourceLength));
    }

    [Theory]
    [InlineData(6, 1)]
    [InlineData(7, 1)]
    [InlineData(8, 2)]
    public void RespectsAdvertisedTextFieldBoundary(int length, int count)
    {
        var text = new string('a', length);
        var chunks = Prepare(text, maxText: 7);
        Assert.Equal(count, chunks.Count);
        Assert.Equal(text, Reconstruct(chunks));
    }

    [Fact]
    public void AllPrintableAsciiIsPreserved()
    {
        var text = new string(Enumerable.Range(32, 95).Select(i => (char)i).ToArray());
        Assert.Equal(text, Reconstruct(Prepare(text)));
    }

    [Theory]
    [InlineData("  a\r\n\r\nb\r c\n", "  a\n\nb\n c\n")]
    [InlineData("\r\n\r\n", "\n\n")]
    [InlineData("a\rb\nc\r\nd", "a\nb\nc\nd")]
    [InlineData("a\n", "a\n")]
    [InlineData("a", "a")]
    public void NewlinesBecomeExactlyOneEnter(string text, string expected)
    {
        var chunks = Prepare(text);
        Assert.Equal(expected, Reconstruct(chunks));
        Assert.Equal(text.Length, chunks.Sum(c => c.SourceLength));
    }

    [Theory]
    [InlineData("\ttext")]
    [InlineData("a\tb")]
    [InlineData("text\t")]
    [InlineData("\t\talpha\t\tbeta\t\t")]
    [InlineData("\t\n\t\r\n\t")]
    public void TabsRemainInOrderAndCountAsActions(string text)
    {
        var chunks = Prepare(text, maxActions: 2);
        Assert.Equal(text.Replace("\r\n", "\n"), Reconstruct(chunks));
        Assert.Equal(text.Count(c => c == '\t'),
            chunks.SelectMany(c => c.Steps).Count(s => s.Key == "TAB"));
        Assert.Equal(text.Length, chunks.Sum(c => c.SourceLength));
        Assert.All(chunks, chunk => Assert.InRange(chunk.Steps.Count, 1, 2));
    }

    [Fact]
    public void RejectsTabsWhenDongleDoesNotSupportThem()
    {
        Assert.Throws<ArgumentException>(() => TextTransfer.Prepare("a\tb", 2, 256, 32, 480, true, false));
    }

    [Fact]
    public void RespectsLimitsIncludingEscapedSerializedBytesAndLegacyFields()
    {
        var text = new string('"', 35) + "\n\n" + new string('\\', 40);
        foreach (var extension in new[] { 0, 1, 2 })
        {
            var chunks = Prepare(text, 7, 2, 100, extension);
            Assert.Equal(text, Reconstruct(chunks));
            foreach (var chunk in chunks)
            {
                Assert.InRange(chunk.Steps.Count, 1, 2);
                Assert.All(chunk.Steps.Where(s => s.Type == QuickActionStepType.Text),
                    s => Assert.InRange(s.Text.Length, 1, 7));
                var bytes = Protocol.TextCommand(uint.MaxValue, chunk.Steps, extension);
                Assert.InRange(bytes.Length, 1, 100);
                using var json = JsonDocument.Parse(bytes);
                if (chunk.Steps.Any(s => s.Type == QuickActionStepType.Text))
                    Assert.True(json.RootElement.TryGetProperty(extension == 0 ? "password" : "customtext", out _));
            }
        }
    }

    [Fact]
    public void RejectsAllUnsupportedCharactersBeforeProducingChunks()
    {
        var error = Assert.Throws<ArgumentException>(() => Prepare("ok\u0001漢😀"));
        Assert.Contains("U+0001 (poz. 3)", error.Message);
        Assert.Contains("„漢” U+6F22 (poz. 4)", error.Message);
        Assert.Contains("„😀” U+1F600 (poz. 5)", error.Message);
    }

    [Fact]
    public async Task CancellationPreventsSendingNextChunkAndReportsOnlyCompleted()
    {
        var chunks = Prepare(new string('a', 50));
        using var cts = new CancellationTokenSource();
        var reports = new List<int>();
        var calls = 0;
        var progress = new InlineProgress<int>(reports.Add);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TextTransfer.SendAsync(chunks, chunk =>
        {
            calls++;
            cts.Cancel();
            return Task.CompletedTask;
        }, progress, cts.Token));
        Assert.Equal(1, calls);
        Assert.Equal(new[] { 20 }, reports);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AppendedEnterIsSeparateAndNotSentAfterCancellationOrError(bool cancel)
    {
        const string text = "short text";
        var parsed = TextTransfer.AppendEnter(TextShortcutParser.Parse(text, true), text.Length);
        var keys = new HashSet<string> { "ENTER", "TAB" };
        var capabilities = new TextTransferCapabilities(1, 256, 32, 480, keys, new HashSet<string>(), false, 5000);
        var chunks = TextTransfer.Prepare(parsed, capabilities);
        Assert.Equal(2, chunks.Count);
        Assert.Equal("ENTER", Assert.Single(chunks[1].Steps).Key);
        Assert.Equal(0, chunks[1].SourceLength);
        using var cts = new CancellationTokenSource();
        var calls = 0;
        var send = TextTransfer.SendAsync(chunks, _ =>
        {
            calls++;
            if (cancel) cts.Cancel();
            else throw new InvalidOperationException("connection failed");
            return Task.CompletedTask;
        }, new InlineProgress<int>(_ => { }), cts.Token);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => send);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AppendedEnterWaitsForFinalAcknowledgement()
    {
        var parsed = TextTransfer.AppendEnter(TextShortcutParser.Parse(new string('x', 45), true), 45);
        var capabilities = new TextTransferCapabilities(1, 256, 32, 480,
            new HashSet<string> { "ENTER" }, new HashSet<string>(), false, 5000);
        var chunks = TextTransfer.Prepare(parsed, capabilities);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var send = TextTransfer.SendAsync(chunks, _ =>
        {
            calls++;
            return calls == chunks.Count ? completion.Task : Task.CompletedTask;
        }, new InlineProgress<int>(_ => { }), CancellationToken.None);
        Assert.Equal(chunks.Count, calls);
        Assert.False(send.IsCompleted);
        completion.SetResult();
        await send;
        Assert.Equal(1, chunks.SelectMany(c => c.Steps).Count(s => s.Key == "ENTER"));
    }

    [Fact]
    public async Task MissingReplyTimesOutWithoutSendingNextChunk()
    {
        var chunks = Prepare(new string('a', 50));
        var calls = 0;
        var reports = new List<int>();
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = await Assert.ThrowsAsync<TimeoutException>(() => TextTransfer.SendAsync(chunks, async _ =>
        {
            calls++;
            await TextTransfer.WaitForReplyAsync(reply.Task, null, TimeSpan.FromMilliseconds(100), CancellationToken.None);
        }, new InlineProgress<int>(reports.Add), CancellationToken.None));
        Assert.Contains("Brak odpowiedzi dongla", error.Message);
        Assert.Equal(1, calls);
        Assert.Empty(reports);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopWaitsForReplyWithinOriginalDeadline(bool supportsCancel)
    {
        using var cts = new CancellationTokenSource();
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelCalls = 0;
        Func<CancellationToken, Task>? cancel = supportsCancel ? _ =>
        {
            cancelCalls++;
            return Task.CompletedTask;
        } : null;
        var wait = TextTransfer.WaitForReplyAsync(reply.Task, cancel, TimeSpan.FromMilliseconds(150), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAsync<TimeoutException>(() => wait);
        Assert.Equal(supportsCancel ? 1 : 0, cancelCalls);
    }

    [Fact]
    public async Task StopCancelIsBoundedByReplyDeadline()
    {
        using var cts = new CancellationTokenSource();
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = TextTransfer.WaitForReplyAsync(reply.Task,
            token => Task.Delay(Timeout.InfiniteTimeSpan, token), TimeSpan.FromMilliseconds(100), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAsync<TimeoutException>(() => wait);
    }

    [Fact]
    public async Task CompletedReplyDoesNotTriggerCancelAfterwards()
    {
        using var cts = new CancellationTokenSource();
        var cancelCalls = 0;
        var result = await TextTransfer.WaitForReplyAsync(Task.FromResult("completed"), _ =>
        {
            cancelCalls++;
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(5), cts.Token);
        cts.Cancel();
        Assert.Equal("completed", result);
        Assert.Equal(0, cancelCalls);
    }

    [Fact]
    public async Task StopSendsCancelAndReturnsDongleReply()
    {
        using var cts = new CancellationTokenSource();
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = TextTransfer.WaitForReplyAsync(reply.Task, _ =>
        {
            reply.SetResult("cancelled");
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(5), cts.Token);
        cts.Cancel();
        Assert.Equal("cancelled", await wait);
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
