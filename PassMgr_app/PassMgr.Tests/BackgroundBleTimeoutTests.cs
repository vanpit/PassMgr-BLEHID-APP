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
}
