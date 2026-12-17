using PassMgr.Ble;

namespace PassMgr.Tests;

public class DeviceSelectionTests
{
    [Fact]
    public void SettingsRoundTripAndMigrateOnlyOneBondedLegacyDevice()
    {
        var empty = DeviceManagerSettings.Parse(null);
        var migrated = RssiDeviceSelector.MigrateSingleBondedDevice(empty, "A1B2C3D4E5F6", "AA:BB:CC:DD:EE:FF", true);
        var parsed = DeviceManagerSettings.Parse(migrated.Serialize());

        Assert.Single(parsed.Devices);
        Assert.Equal("A1B2C3D4E5F6", parsed.Devices[0].DeviceId);
        Assert.Equal("Dongiel PassMgr", parsed.Devices[0].Name);
        Assert.Empty(RssiDeviceSelector.MigrateSingleBondedDevice(empty, "A1B2C3D4E5F6", "AA:BB:CC:DD:EE:FF", false).Devices);
        Assert.Single(RssiDeviceSelector.MigrateSingleBondedDevice(parsed, "001122334455", "11:22:33:44:55:66", true).Devices);
    }

    [Fact]
    public void AddRenameRemoveAndManualSelectionPersistWithoutPairingSecrets()
    {
        var settings = DeviceManagerSettings.Empty
            .AddAuthenticatedDevice("A1B2C3D4E5F6", "AA:BB:CC:DD:EE:FF", "Dongiel A")
            .AddAuthenticatedDevice("001122334455", "11:22:33:44:55:66", "Dongiel B")
            .Rename("A1B2C3D4E5F6", "Biurko")
            .SelectManually("A1B2C3D4E5F6");
        var restored = DeviceManagerSettings.Parse(settings.Serialize());

        Assert.False(restored.AutomaticSelection);
        Assert.Equal("A1B2C3D4E5F6", restored.ManualDeviceId);
        Assert.Equal("Biurko", restored.Devices[0].Name);
        Assert.DoesNotContain("key", restored.Serialize(), StringComparison.OrdinalIgnoreCase);

        var afterRemoval = restored.Remove("A1B2C3D4E5F6");
        Assert.Single(afterRemoval.Devices);
        Assert.True(afterRemoval.AutomaticSelection);
        Assert.Null(afterRemoval.ManualDeviceId);
        Assert.Throws<InvalidOperationException>(() => settings.AddAuthenticatedDevice(
            "A1B2C3D4E5F6", "AA:BB:CC:DD:EE:FF", "duplikat"));
    }

    [Fact]
    public void StrongerDeviceMustHoldTenDbmAdvantageForThreeSeconds()
    {
        var selector = new RssiDeviceSelector();
        var start = DateTimeOffset.UtcNow;

        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Signals(-60, -49, start), start));
        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Signals(-60, -49, start.AddSeconds(1)), start.AddSeconds(1)));
        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Signals(-60, -49, start.AddSeconds(2)), start.AddSeconds(2)));
        Assert.Equal("CHALLENGER", selector.Choose("ACTIVE", Signals(-60, -49, start.AddSeconds(3)), start.AddSeconds(3)));
    }

    [Fact]
    public void SignalAverageAndTenSecondAvailabilityBoundaryAreApplied()
    {
        var selector = new RssiDeviceSelector();
        var now = DateTimeOffset.UtcNow;
        var signals = new[]
        {
            new HidDeviceSignal("A", -70, now.AddSeconds(-2)),
            new HidDeviceSignal("A", -50, now),
            new HidDeviceSignal("B", -55, now.AddSeconds(-11))
        };

        Assert.Equal(-60, selector.AverageRssi("A", signals, now));
        Assert.Equal("A", selector.Choose(null, signals, now));
        Assert.Null(selector.AverageRssi("B", signals, now));
    }

    [Fact]
    public void AdvantageBelowTenDbmDoesNotSwitch()
    {
        var selector = new RssiDeviceSelector();
        var now = DateTimeOffset.UtcNow;

        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Signals(-60, -51, now), now));
        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Signals(-60, -51, now.AddSeconds(4)), now.AddSeconds(4)));
    }

    [Fact]
    public void LosingActiveConnectionSelectsStrongestFreshSavedDeviceWithoutHysteresis()
    {
        var selector = new RssiDeviceSelector();
        var now = DateTimeOffset.UtcNow;
        var signals = new[]
        {
            new HidDeviceSignal("A", -72, now),
            new HidDeviceSignal("B", -48, now)
        };

        Assert.Equal("B", selector.Choose(null, signals, now));
        Assert.Null(selector.Choose(null, Array.Empty<HidDeviceSignal>(), now));
    }

    [Fact]
    public void DeviceStatusShowsRangeAndOnlyEnablesSelectionForAvailableInactiveDevices()
    {
        var available = new HidDeviceStatus("A", "Dongiel A", -55, true, false);
        var active = new HidDeviceStatus("B", "Dongiel B", -60, true, true);
        var unavailable = new HidDeviceStatus("C", "Dongiel C", null, false, false);

        Assert.Equal("-55 dBm", available.RssiDisplay);
        Assert.True(available.CanSelect);
        Assert.False(active.CanSelect);
        Assert.Equal("Poza zasięgiem", unavailable.RssiDisplay);
        Assert.False(unavailable.CanSelect);
    }

    private static HidDeviceSignal[] Signals(int activeRssi, int challengerRssi, DateTimeOffset time) =>
        new[]
        {
            new HidDeviceSignal("ACTIVE", activeRssi, time),
            new HidDeviceSignal("CHALLENGER", challengerRssi, time)
        };
}
