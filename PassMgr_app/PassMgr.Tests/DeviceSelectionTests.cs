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
        selector.BeginInitialScan(TimeSpan.FromSeconds(15));
        selector.ObserveScan("CHALLENGER", -45, TimeSpan.FromSeconds(16));
        Assert.Equal("CHALLENGER", selector.ChooseInitial(Devices, TimeSpan.FromSeconds(16.5)));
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
            Assert.Equal("ACTIVE", selector.ChooseConnected("ACTIVE", Devices, at));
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
        Assert.Equal("ACTIVE", selector.ChooseConnected("ACTIVE", Devices, TimeSpan.FromSeconds(3)));
        Assert.Equal("CHALLENGER", Sample(selector, 4, -60, -45));
    }

    [Fact]
    public void MissingGattRssiIsNotConnectionLoss()
    {
        var selector = new RssiDeviceSelector();
        Assert.Equal("ACTIVE", Sample(selector, 0, -60, -45));

        var at = TimeSpan.FromSeconds(3);
        selector.ObserveScan("CHALLENGER", -45, at);
        Assert.Equal("ACTIVE", selector.ChooseConnected("ACTIVE", Devices, at));

        selector.MarkAutomaticSwitch(at);
        selector.EndConnection();
        selector.BeginInitialScan(at);
        selector.ObserveScan("CHALLENGER", -45, at);
        Assert.Null(selector.ChooseInitial(Devices, at.Add(TimeSpan.FromSeconds(6))));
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
    public void InitialChoiceWaitsForNearerDongleAndUsesOnlyMeanOfCurrentScans()
    {
        var logs = new List<string>();
        var selector = new RssiDeviceSelector(logs.Add);
        selector.PreferUntilUnavailable("ACTIVE");
        selector.ObserveScan("ACTIVE", -20, TimeSpan.Zero); // Last session, outside the collection window.
        selector.ObserveGatt("ACTIVE", -25, TimeSpan.Zero);
        selector.BeginInitialScan(TimeSpan.FromSeconds(1));
        selector.ObserveScan("ACTIVE", -75, TimeSpan.FromSeconds(1.1));
        Assert.Null(selector.ChooseInitial(Devices, TimeSpan.FromSeconds(2)));

        selector.ObserveScan("CHALLENGER", -45, TimeSpan.FromSeconds(2.1));
        selector.ObserveScan("CHALLENGER", -49, TimeSpan.FromSeconds(2.2));
        selector.ObserveScan("ACTIVE", -39, TimeSpan.FromSeconds(2.3)); // One spike is not enough.
        Assert.Equal("CHALLENGER", selector.ChooseInitial(Devices, TimeSpan.FromSeconds(2.5)));
        Assert.Contains(logs, log => log.Contains("candidate=ACTIVE meanRssi=-57.0 samples=2"));
        Assert.Contains(logs, log => log.Contains("candidate=CHALLENGER meanRssi=-47.0 samples=2"));
    }

    [Fact]
    public void InitialCorrectionUsesCalibratedLeadDespiteCooldownThenReturnsToNormal()
    {
        var logs = new List<string>();
        var selector = new RssiDeviceSelector(logs.Add);
        selector.MarkAutomaticSwitch(TimeSpan.Zero);
        selector.ObserveScan("ACTIVE", -65, TimeSpan.Zero);
        selector.BeginStabilization(TimeSpan.Zero);

        for (var second = 0; second < 4; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -80, -60));
        Assert.Equal("CHALLENGER", Sample(selector, 4, -80, -60));
        Assert.Contains(logs, log => log.Contains("decision=initial-correction-confirmed") &&
            log.Contains("offsetDb=15.0 bonusDb=3") && log.Contains("heldMs=2000"));

        selector.MarkAutomaticSwitch(TimeSpan.FromSeconds(4));
        selector.EndConnection();
        for (var second = 5; second < 14; second++)
        {
            var at = TimeSpan.FromSeconds(second);
            selector.ObserveGatt("CHALLENGER", -60, at);
            selector.ObserveScan("ACTIVE", -40, at);
            Assert.Equal("CHALLENGER", selector.ChooseConnected("CHALLENGER", Devices, at));
        }
    }

    [Fact]
    public void InitialCorrectionRequiresComparableFreshPairs()
    {
        var selector = new RssiDeviceSelector();
        selector.BeginStabilization(TimeSpan.Zero);
        for (var second = 0; second < 5; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -80, -50)); // No scan reference for ACTIVE.

        selector.EndConnection();
        selector.ObserveScan("ACTIVE", -65, TimeSpan.FromSeconds(5));
        selector.BeginStabilization(TimeSpan.FromSeconds(5));
        for (var second = 5; second < 10; second++)
        {
            var at = TimeSpan.FromSeconds(second);
            selector.ObserveGatt("ACTIVE", -80, at);
            if (second <= 7) selector.ObserveScan("CHALLENGER", -60, at);
            Assert.Equal("ACTIVE", selector.ChooseConnected("ACTIVE", Devices, at));
        }
        // The lead would have been sufficient with +3 dB, but not after the five-second window.
        for (var second = 10; second < 16; second++)
            Assert.Equal("ACTIVE", Sample(selector, second, -80, -60));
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
        return selector.ChooseConnected("ACTIVE", Devices, at);
    }
}
