using PassMgr.Ble;

namespace PassMgr.Tests;

public class BackgroundBleTimeoutTests
{
    [Fact]
    public void ExpiresAfterFullIntervalIncludingSleep()
    {
        var timeout = new BackgroundBleTimeout();
        timeout.Start(5000);

        Assert.False(timeout.IsExpired(124_999));
        Assert.True(timeout.IsExpired(125_000));
        Assert.True(timeout.IsExpired(300_000));
    }

    [Fact]
    public void CancellationAndNewPauseReplacePreviousDeadline()
    {
        var timeout = new BackgroundBleTimeout();
        timeout.Start(0);
        timeout.Cancel();
        Assert.False(timeout.IsExpired(120_000));

        timeout.Start(100_000);
        Assert.False(timeout.IsExpired(120_000));
        Assert.False(timeout.IsExpired(219_999));
        Assert.True(timeout.IsExpired(220_000));
    }

    [Fact]
    public async Task ResumedWorkerWaitsForPreviousCancellationCleanup()
    {
        var queue = new BleWorkerQueue();
        using var firstSession = new CancellationTokenSource();
        using var secondSession = new CancellationTokenSource();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.RunAsync(async token =>
        {
            firstStarted.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally
            {
                cleanupStarted.SetResult();
                await finishCleanup.Task;
            }
        }, firstSession.Token);

        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        firstSession.Cancel();
        await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second = queue.RunAsync(token =>
        {
            secondStarted.SetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, secondSession.Token);
        Assert.False(secondStarted.Task.IsCompleted);

        finishCleanup.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        secondSession.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    [Fact]
    public async Task CancelledQueuedResumeDoesNotRunOrBlockNextStart()
    {
        var queue = new BleWorkerQueue();
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = queue.RunAsync(_ => finishFirst.Task, CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        var entered = false;
        var skipped = queue.RunAsync(_ =>
        {
            entered = true;
            return Task.CompletedTask;
        }, cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => skipped);
        var next = queue.RunAsync(_ => Task.CompletedTask, CancellationToken.None);
        Assert.False(next.IsCompleted);
        finishFirst.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(3));
        await next.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(entered);
    }
}
