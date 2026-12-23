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
            .SetAutomatic(false, null)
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
    public void ManualChoiceInAutomaticModeSurvivesStrongerSignalUntilDeviceIsLost()
    {
        var settings = DeviceManagerSettings.Empty
            .AddAuthenticatedDevice("A1B2C3D4E5F6", "AA:BB:CC:DD:EE:FF", "Dongiel A")
            .SelectManually("A1B2C3D4E5F6");
        Assert.True(settings.AutomaticSelection);
        Assert.Null(settings.ManualDeviceId);

        var selector = new RssiDeviceSelector();
        selector.MarkAutomaticSwitch(TimeSpan.Zero);
        selector.PreferUntilUnavailable("ACTIVE");
        for (var second = 1; second <= 15; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -80, -45));

        selector.ForgetScan("ACTIVE");
        selector.EndConnection();
        Assert.Equal("CHALLENGER", selector.Choose(null, Devices, TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void NineDbLeadSwitchesAfterThreeSecondsWithoutAnExtraMargin()
    {
        var selector = new RssiDeviceSelector();

        for (var second = 0; second < 3; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -60, -51));
        Assert.Equal("CHALLENGER", Sample(selector, 3, -60, -51));
    }

    [Theory]
    [InlineData(-52)]
    [InlineData(-53)]
    public void ALeadNoGreaterThanTheBonusDoesNotSwitch(int challengerRssi)
    {
        var selector = new RssiDeviceSelector();

        for (var second = 0; second <= 12; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -60, challengerRssi));
    }

    [Fact]
    public void AlternatingSpikesDoNotCausePingPong()
    {
        var selector = new RssiDeviceSelector();
        Assert.Equal("ACTIVE", Sample(selector, 0, -60, -60));

        for (var second = 1; second <= 20; second++)
        {
            var even = second % 2 == 0;
            Assert.Equal("ACTIVE", Sample(selector, second, even ? -66 : -54, even ? -54 : -66));
        }
    }

    [Fact]
    public void BothSourcesMustKeepProvidingFreshSamples()
    {
        var selector = new RssiDeviceSelector();
        Assert.Equal("ACTIVE", Sample(selector, 0, -60, -45));

        for (var second = 1; second <= 3; second++)
        {
            var at = TimeSpan.FromSeconds(second);
            selector.ObserveGatt("ACTIVE", -60, at);
            Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Devices, at));
        }

        Assert.Equal("ACTIVE", Sample(selector, 4, -60, -45));
        Assert.Equal("ACTIVE", Sample(selector, 5, -60, -45));
        Assert.Equal("ACTIVE", Sample(selector, 6, -60, -45));
        Assert.Equal("CHALLENGER", Sample(selector, 7, -60, -45));
    }

    [Fact]
    public void EvaluatingLateDoesNotExtendTheMeasuredLead()
    {
        var selector = new RssiDeviceSelector();
        Assert.Equal("ACTIVE", Sample(selector, 0, -60, -45));
        Assert.Equal("ACTIVE", Sample(selector, 1, -60, -45));

        var at = TimeSpan.FromSeconds(2);
        selector.ObserveGatt("ACTIVE", -60, at);
        selector.ObserveScan("CHALLENGER", -45, at);
        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Devices, TimeSpan.FromSeconds(3)));
        Assert.Equal("CHALLENGER", Sample(selector, 4, -60, -45));
    }

    [Fact]
    public void MissingGattRssiIsNotConnectionLoss()
    {
        var selector = new RssiDeviceSelector();
        Assert.Equal("ACTIVE", Sample(selector, 0, -60, -45));

        var at = TimeSpan.FromSeconds(3);
        selector.ObserveScan("CHALLENGER", -45, at);
        Assert.Equal("ACTIVE", selector.Choose("ACTIVE", Devices, at));

        selector.MarkAutomaticSwitch(at);
        selector.EndConnection();
        Assert.Equal("CHALLENGER", selector.Choose(null, Devices, at));
        Assert.Null(selector.Choose(null, Devices, at.Add(TimeSpan.FromSeconds(6))));
    }

    [Fact]
    public void CooldownDoesNotAllowAnotherAutomaticSwitchBeforeTenSeconds()
    {
        var selector = new RssiDeviceSelector();
        selector.MarkAutomaticSwitch(TimeSpan.Zero);

        for (var second = 1; second < 10; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -60, -45));
        Assert.Equal("CHALLENGER", Sample(selector, 10, -60, -45));
    }

    [Fact]
    public void BlockingSelectionClearsAnyAdvantageAlreadyEarned()
    {
        var selector = new RssiDeviceSelector();
        for (var second = 0; second < 3; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -60, -45));

        selector.ResetAdvantage();

        for (var second = 3; second < 6; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -60, -45));
        Assert.Equal("CHALLENGER", Sample(selector, 6, -60, -45));
    }

    [Fact]
    public void EmaIsIndependentPerDeviceAndGattDoesNotContaminateScanHistory()
    {
        var selector = new RssiDeviceSelector();
        selector.ObserveScan("ACTIVE", -70, TimeSpan.Zero);
        selector.ObserveScan("CHALLENGER", -63, TimeSpan.Zero);
        var at = TimeSpan.FromSeconds(1);
        selector.ObserveScan("ACTIVE", -50, at); // EMA = -64, not -60 (arithmetic mean).
        selector.ObserveGatt("ACTIVE", -35, at);

        Assert.Equal("CHALLENGER", selector.Choose(null, Devices, at));
    }

    [Theory]
    [InlineData(-19)]
    [InlineData(12)]
    public void SameDongleCalibrationRemovesSourceBiasWithoutMaskingMovement(int gattMinusScan)
    {
        var selector = new RssiDeviceSelector();
        selector.ObserveScan("ACTIVE", -55, TimeSpan.Zero);

        for (var second = 1; second <= 12; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -55 + gattMinusScan, -50));

        // A genuine change after calibration must still let the other dongle win.
        var choice = "ACTIVE";
        for (var second = 13; second <= 20 && choice == "ACTIVE"; second++)
            choice = Sample(selector, second, -75 + gattMinusScan, -50);
        Assert.Equal("CHALLENGER", choice);
    }

    [Fact]
    public void SourceDiagnosticPairsOnlyRecentSamplesOfTheSameDongle()
    {
        var logs = new List<string>();
        var selector = new RssiDeviceSelector(logs.Add);
        selector.ObserveScan("ACTIVE", -70, TimeSpan.Zero);
        selector.ObserveScan("CHALLENGER", -45, TimeSpan.FromSeconds(6));
        selector.ObserveGatt("ACTIVE", -55, TimeSpan.FromSeconds(6));
        Assert.Empty(logs);

        selector.ObserveScan("ACTIVE", -65, TimeSpan.FromSeconds(7));
        selector.ObserveGatt("ACTIVE", -55, TimeSpan.FromSeconds(8));
        selector.ObserveGatt("ACTIVE", -56, TimeSpan.FromSeconds(9));
        Assert.Contains("gatt=-55 scan=-65 delta=10 dB gapMs=1000", Assert.Single(logs));
    }

    [Fact]
    public void ReconnectRequiresAdvertisingAfterFailureAndUsesPerDeviceBoundedBackoff()
    {
        var tracker = new BleReconnectTracker();
        var now = DateTimeOffset.UtcNow;
        tracker.MarkLost("A", 100);
        Assert.False(tracker.CanAttempt("A", 100, 101, now));
        Assert.True(tracker.CanAttempt("A", 101, 101, now));
        Assert.True(tracker.CanAttempt("B", 101, 101, now));
        Assert.False(tracker.CanAttempt("B", 101, 5_000_000_102, now));

        Assert.Equal(1, tracker.RecordFailure("A", 200, now));
        Assert.False(tracker.IsFreshAdvertisement("A", 199));
        Assert.False(tracker.CanAttempt("A", 201, 201, now.AddSeconds(4)));
        Assert.True(tracker.CanAttempt("A", 201, 201, now.AddSeconds(5)));
        Assert.True(tracker.CanAttempt("B", 201, 201, now));
        Assert.Equal(2, tracker.RecordFailure("A", 300, now));
        Assert.False(tracker.CanAttempt("A", 301, 301, now.AddSeconds(9)));
        Assert.True(tracker.CanAttempt("A", 301, 301, now.AddSeconds(10)));
        tracker.RecordFailure("A", 400, now);
        tracker.RecordFailure("A", 500, now);
        tracker.RecordFailure("A", 600, now);
        Assert.False(tracker.CanAttempt("A", 601, 601, now.AddSeconds(29)));
        Assert.True(tracker.CanAttempt("A", 601, 601, now.AddSeconds(30)));
        tracker.Reset("A");
        Assert.True(tracker.CanAttempt("A", 601, 601, now));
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

    private static readonly string[] Devices = ["ACTIVE", "CHALLENGER"];

    private static string? Sample(RssiDeviceSelector selector, int second, int activeRssi, int challengerRssi)
    {
        var at = TimeSpan.FromSeconds(second);
        selector.ObserveGatt("ACTIVE", activeRssi, at);
        selector.ObserveScan("CHALLENGER", challengerRssi, at);
        return selector.Choose("ACTIVE", Devices, at);
    }
}
