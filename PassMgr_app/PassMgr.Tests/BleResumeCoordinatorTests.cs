using PassMgr.Ble;

namespace PassMgr.Tests;

public class BleResumeCoordinatorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReturnAfter130SecondsRestartsAfterEitherTimeoutOrdering(bool timerFired)
    {
        var timeout = new BackgroundBleTimeout();
        var starts = 0;
        var stops = 0;
        var running = false;
        var coordinator = new BleResumeCoordinator(_ => { if (!running) { running = true; starts++; } },
            _ => { running = false; stops++; });
        coordinator.Reconcile(true, false, true, true, "initial");
        running = false; // Suspension cancels the foreground worker, retaining the connection.
        timeout.Start(0);

        if (timerFired && timeout.IsExpired(120_000))
        {
            stops++;
            timeout.Cancel();
        }
        var expiredOnResume = timeout.IsExpired(130_000);
        timeout.Cancel();
        if (expiredOnResume) stops++;
        coordinator.Reconcile(true, false, true, true, "resume");
        coordinator.Reconcile(true, false, true, true, "focus");

        Assert.True(running);
        Assert.Equal(2, starts);
        Assert.Equal(1, stops);
    }

    [Fact]
    public void LockedDeviceAndVaultResumeOnlyWhenAllConditionsAreMet()
    {
        var running = false;
        var starts = 0;
        var coordinator = new BleResumeCoordinator(_ => { running = true; starts++; }, _ => running = false);

        Assert.Equal(BleResumeResult.DeviceLocked, coordinator.Reconcile(true, true, true, true, "resume"));
        Assert.False(running);
        Assert.Equal(BleResumeResult.Started, coordinator.Reconcile(true, false, true, true, "user present"));
        Assert.True(running);
        Assert.Equal(BleResumeResult.VaultLocked, coordinator.Reconcile(true, false, false, true, "vault locked"));
        Assert.False(running);
        Assert.Equal(BleResumeResult.Inactive, coordinator.Reconcile(false, false, true, true, "background unlock"));
        Assert.False(running);
        Assert.Equal(BleResumeResult.MissingPermissions, coordinator.Reconcile(true, false, true, false, "resume"));
        Assert.False(running);
        Assert.Equal(BleResumeResult.Started, coordinator.Reconcile(true, false, true, true, "permission granted"));
        Assert.Equal(2, starts);
        Assert.True(running);
    }
}
