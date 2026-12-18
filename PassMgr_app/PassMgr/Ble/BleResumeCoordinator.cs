using System;

namespace PassMgr.Ble;

public enum BleResumeResult { Inactive, DeviceLocked, VaultLocked, MissingPermissions, Started }

public sealed class BleResumeCoordinator(Action<string> start, Action<string> stop)
{
    public BleResumeResult Reconcile(bool active, bool deviceLocked, bool vaultUnlocked,
        bool permissionsGranted, string reason)
    {
        if (!active) return BleResumeResult.Inactive;
        if (deviceLocked)
        {
            stop($"{reason}: device locked");
            return BleResumeResult.DeviceLocked;
        }
        if (!vaultUnlocked)
        {
            stop($"{reason}: vault locked");
            return BleResumeResult.VaultLocked;
        }
        if (!permissionsGranted)
        {
            stop($"{reason}: missing permissions");
            return BleResumeResult.MissingPermissions;
        }

        start(reason);
        return BleResumeResult.Started;
    }
}
