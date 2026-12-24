using Avalonia.Headless;
using Avalonia.Threading;
using PassMgr.Ble;
using PassMgr.Vault;
using PassMgr.ViewModels;
using PassMgr.Views;

namespace PassMgr.Tests;

[Collection("Pinned scheme gestures")]
public class DeviceManagementViewModelTests
{
    [Fact]
    public async Task SystemBackDismissesOnlyTheTopDeviceDialogAndDoesNotInterruptSaving()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(GestureTestApp));
        await session.Dispatch(async () =>
        {
            using var vault = NewVault();
            var writeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ble = new FakeBle
            {
                WriteGate = writeGate.Task,
                Bonds = [new BondedBleDevice("1:AA:BB", "AA:BB:CC:DD:EE:FF", null, true)]
            };
            var vm = new MainViewModel(vault, ble, null) { DeviceManagerOpen = true };
            var view = new MainView { DataContext = vm };
            var handleBack = App.TryHandleBack!;

            var dongle = Assert.Single(ble.Devices, device => device.DeviceId == "A");
            vm.BeginRenameHidDevice(dongle);
            Assert.True(handleBack());
            Assert.False(vm.EditingDeviceName);
            vm.PrepareHidDeviceDelete(dongle);
            Assert.True(handleBack());
            Assert.False(vm.ConfirmingDeviceDelete);
            Assert.True(vm.DeviceManagerOpen);

            await OpenSettings(vm, ble, "A");
            vm.PrepareBondedDeviceDelete(Assert.Single(vm.BondedDevices));
            Assert.True(handleBack());
            Assert.False(vm.BondDeleteConfirming);
            Assert.Null(ble.RemovedBondId);
            await vm.OpenDiagnosticsAsync();
            Assert.True(vm.DiagnosticsOpen);
            Assert.True(handleBack());
            Assert.False(vm.DiagnosticsOpen);
            Assert.True(vm.DeviceSettingsOpen);

            vm.UsbVidText = "1234";
            var save = vm.SaveDeviceSettingsCommand.ExecuteAsync(null);
            Assert.True(vm.DeviceSettingsSaving);
            Assert.True(handleBack());
            Assert.True(vm.DeviceSettingsOpen);
            writeGate.SetResult();
            await save;

            Assert.True(handleBack());
            Assert.False(vm.DeviceSettingsOpen);
            Assert.True(vm.DeviceManagerOpen);
            Assert.True(handleBack());
            Assert.False(vm.DeviceManagerOpen);
            Assert.False(handleBack());
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task DiscoveryUpdatesKeepTheSameRowAndPairingCanStartDuringScan()
    {
        using var vault = NewVault();
        var scanGate = new TaskCompletionSource();
        var pairGate = new TaskCompletionSource();
        var ble = new FakeBle { ScanGate = scanGate.Task, PairGate = pairGate.Task };
        var vm = new MainViewModel(vault, ble, null) { DeviceManagerOpen = true };
        var scan = vm.ScanForHidDevicesCommand.ExecuteAsync(null);

        var candidate = new HidDeviceCandidate("00:00:00:00:00:01", "PassMgr", -70, DateTimeOffset.UtcNow);
        ble.SetCandidates(candidate);
        Dispatcher.UIThread.RunJobs();
        var row = Assert.Single(vm.DiscoveredHidDevices);
        Assert.True(vm.DeviceScanRunning);
        Assert.True(row.CanPair);

        ble.SetCandidates(candidate with { Rssi = -47 });
        Dispatcher.UIThread.RunJobs();
        Assert.Same(row, Assert.Single(vm.DiscoveredHidDevices));
        Assert.Equal(-47, row.Candidate.Rssi);

        var pairing = vm.AddHidDeviceAsync(row.Candidate);
        await vm.AddHidDeviceAsync(row.Candidate);
        Assert.Equal("Parowanie…", row.PairButtonText);
        Assert.False(row.CanPair);
        Assert.False(vm.CanChangeSelectionMode);
        Assert.Equal(new[] { candidate.BluetoothAddress }, ble.PairAttempts);

        ble.SetCandidates();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(row, Assert.Single(vm.DiscoveredHidDevices));
        pairGate.SetResult();
        await pairing;
        scanGate.SetResult();
        await scan;
        Assert.Empty(vm.DiscoveredHidDevices);
        Assert.True(vm.CanChangeSelectionMode);
        Assert.Equal("Urządzenie dodane pomyślnie", vm.Result);
    }

    [Fact]
    public async Task PairingErrorIsVisibleAndTheSameRowCanBeRetried()
    {
        using var vault = NewVault();
        var ble = new FakeBle { PairGate = Task.FromException(new TimeoutException("Upłynął czas parowania.")) };
        ble.SetCandidates(new HidDeviceCandidate("00:00:00:00:00:01", "PassMgr", -60, DateTimeOffset.UtcNow));
        var vm = new MainViewModel(vault, ble, null) { DeviceManagerOpen = true };
        var row = Assert.Single(vm.DiscoveredHidDevices);

        await vm.AddHidDeviceAsync(row.Candidate);

        Assert.True(vm.ResultIsError);
        Assert.Contains("Upłynął czas parowania.", vm.Result);
        Assert.Same(row, Assert.Single(vm.DiscoveredHidDevices));
        Assert.True(row.CanPair);
        Assert.Equal("Paruj", row.PairButtonText);
        ble.PairGate = Task.CompletedTask;
        await vm.AddHidDeviceAsync(row.Candidate);
        Assert.Equal(2, ble.PairAttempts.Count);
        Assert.True(vm.ResultIsSuccess);
    }

    [Fact]
    public async Task DiagnosticsReadOnlyOnOpenAndRefreshAndStopWhenClosed()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null);
        await OpenSettings(vm, ble, "A");
        await vm.OpenDiagnosticsAsync();
        Assert.True(vm.DiagnosticsOpen);
        Assert.Equal(Enumerable.Range(0, 8), ble.DiagnosticRequests);
        Assert.Contains("Sekcja 7", vm.DiagnosticsReport);
        await vm.RefreshDiagnosticsAsync();
        Assert.Equal(16, ble.DiagnosticRequests.Count);
        vm.CloseDiagnostics();
        await vm.RefreshDiagnosticsAsync();
        Assert.Equal(16, ble.DiagnosticRequests.Count);
        Assert.Empty(ble.WriteAttempts);
    }

    [Fact]
    public async Task CancellingSettingsDiscardsDraftWithoutSendingWrites()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null) { DeviceManagerOpen = true };
        await OpenSettings(vm, ble, "A");

        vm.UsbVidText = "1234";
        vm.BootloaderLocked = true;
        vm.CloseDeviceSettings();

        Assert.False(vm.DeviceSettingsOpen);
        Assert.Empty(ble.WriteAttempts);
        Assert.Equal((ushort)0x303A, ble.Settings["A"].UsbVid);
    }

    [Fact]
    public async Task SettingsCannotBeOpenedForAnotherDongleAndDoNotInitiateConnection()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null);
        var disconnectedDongle = ble.Devices.Single(device => device.DeviceId == "B");

        await vm.OpenHidDeviceSettingsAsync(disconnectedDongle);

        Assert.False(vm.DeviceSettingsOpen);
        Assert.Equal("A", ble.ActiveDeviceId);
        Assert.Equal(0, ble.SettingsReadCount);
    }

    [Fact]
    public async Task SettingsCommandRejectsAStaleStatusAfterConnectionDrops()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null);
        var previouslyReadyDongle = Assert.Single(ble.Devices, device => device.DeviceId == "A");
        ble.SetConnection("A", ready: false);

        await vm.OpenHidDeviceSettingsAsync(previouslyReadyDongle);

        Assert.False(vm.DeviceSettingsOpen);
        Assert.Equal(0, ble.SettingsReadCount);
    }

    [Fact]
    public void SettingsAvailabilityTracksConnectionAndAuthenticationChanges()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        var vm = new MainViewModel(vault, ble, null);

        Assert.True(vm.HidDevices.Single(device => device.Status.DeviceId == "A").Status.CanOpenDeviceSettings);
        ble.SetConnection("B", ready: false);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.HidDevices.Single(device => device.Status.DeviceId == "B").Status.CanOpenDeviceSettings);
        ble.SetConnection("B", ready: true);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.HidDevices.Single(device => device.Status.DeviceId == "A").Status.CanOpenDeviceSettings);
        Assert.True(vm.HidDevices.Single(device => device.Status.DeviceId == "B").Status.CanOpenDeviceSettings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectionUsesStableRowAndDoesNotChangeSelectionMode(bool automatic)
    {
        using var vault = NewVault();
        var ble = new FakeBle { AutomaticSelection = automatic };
        var vm = new MainViewModel(vault, ble, null);
        var row = vm.HidDevices.Single(device => device.Status.DeviceId == "B");
        ble.SetConnection("A", ready: true);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(row, vm.HidDevices.Single(device => device.Status.DeviceId == "B"));

        await vm.SelectHidDeviceAsync(row.Status);

        Assert.Equal("B", ble.ActiveDeviceId);
        Assert.Equal("B", vm.ActiveDeviceName);
        Assert.True(row.Status.Active);
        Assert.False(vm.HidDevices.Single(device => device.Status.DeviceId == "A").Status.Active);
        Assert.Equal(automatic, vm.AutomaticSelection);
        Assert.Equal(automatic, ble.AutomaticSelection);
    }

    [Theory]
    [InlineData("\"firmwareVersion\":\"0.2.0\",\"cdcProtocolVersion\":\"1.7\",", "FW 0.2.0 · Proto 1.0 · Ext 1.4 · CDC 1.7")]
    [InlineData("", "FW — · Proto 1.0 · Ext 1.4 · CDC —")]
    public async Task CardDisplaysReportedCdcVersionAndHandlesLegacyFirmware(string fields, string expected)
    {
        var macros = await Protocol.ReadMacroCapabilitiesAsync(4, _ => Task.FromResult(
            "{" + fields + """
            "ok":true,"code":"macroCapabilities","supportedKeyRanges":[],"supportedModifiers":[]}
            """));
        using var vault = NewVault();
        var ble = new FakeBle
        {
            Versions = new DongleProtocolVersions("1.0", "1.4")
            {
                FirmwareVersion = macros.FirmwareVersion,
                CdcProtocolVersion = macros.CdcProtocolVersion
            }
        };
        var vm = new MainViewModel(vault, ble, null);

        Assert.Equal(expected, vm.HidDevices.First().Status.SavedVersionsDisplay);
    }

    [Fact]
    public async Task PartialWriteFailureRefreshesDongleAndRetrySendsOnlyRemainingChanges()
    {
        using var vault = NewVault();
        var ble = new FakeBle { FailNextGroup = "pairing" };
        var vm = new MainViewModel(vault, ble, null);
        await OpenSettings(vm, ble, "A");
        vm.UsbVidText = "1234";
        vm.PairingLocked = true;

        await vm.SaveDeviceSettingsCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "usb", "pairing" }, ble.WriteAttempts.Select(change => change.Group));
        Assert.Equal("1234", vm.UsbVidText);
        Assert.True(vm.HasDeviceSettingsChanges);
        Assert.True(vm.CanSaveDeviceSettings);
        Assert.Contains("możesz ponowić", vm.DeviceSettingsMessage);

        await vm.SaveDeviceSettingsCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "usb", "pairing", "pairing" }, ble.WriteAttempts.Select(change => change.Group));
        Assert.Equal((ushort)0x1234, ble.Settings["A"].UsbVid);
        Assert.True(ble.Settings["A"].PairingLocked);
        Assert.False(vm.CanSaveDeviceSettings);
    }

    [Fact]
    public async Task RepeatedSavePressWhileAwaitingAcknowledgmentDoesNotDuplicateWrites()
    {
        using var vault = NewVault();
        var writeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ble = new FakeBle { WriteGate = writeGate.Task };
        var vm = new MainViewModel(vault, ble, null);
        await OpenSettings(vm, ble, "A");
        vm.UsbVidText = "1234";

        var firstSave = vm.SaveDeviceSettingsCommand.ExecuteAsync(null);
        Assert.True(vm.DeviceSettingsSaving);
        await vm.SaveDeviceSettingsCommand.ExecuteAsync(null);
        Assert.Single(ble.WriteAttempts);

        writeGate.SetResult();
        await firstSave;
        Assert.Single(ble.WriteAttempts);
    }

    [Fact]
    public async Task SettingsRemainScopedToTheSelectedDongle()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        ble.Settings["B"] = new DeviceSettingsSnapshot(0x1234, 0x5678, false, true, true, false);
        var vm = new MainViewModel(vault, ble, null);

        await OpenSettings(vm, ble, "A");
        Assert.Equal("303A", vm.UsbVidText);
        vm.CloseDeviceSettings();
        ble.SetConnection("B", ready: true);
        await OpenSettings(vm, ble, "B");

        Assert.Equal("1234", vm.UsbVidText);
        Assert.Equal("5678", vm.UsbPidText);
        Assert.True(vm.BootloaderLocked);
        Assert.True(vm.PairingLocked);
    }

    [Fact]
    public async Task DiagnosticSettingIsReadSavedAndUnavailableOnOlderFirmware()
    {
        using var vault = NewVault();
        var ble = new FakeBle();
        ble.Settings["A"] = ble.Settings["A"] with { CdcDiagnosticsEnabled = true, FirmwareVersion = "0.1.0" };
        var vm = new MainViewModel(vault, ble, null);
        await OpenSettings(vm, ble, "A");
        Assert.True(vm.CanEditCdcDiagnostics);
        Assert.True(vm.CdcDiagnosticsEnabled);
        Assert.Equal("Wersja firmware: 0.1.0", vm.SettingsFirmwareVersion);
        vm.CdcDiagnosticsEnabled = false;
        await vm.SaveDeviceSettingsCommand.ExecuteAsync(null);
        Assert.False(ble.Settings["A"].CdcDiagnosticsEnabled);
        Assert.False(vm.HasDeviceSettingsChanges);
        await vm.OpenDiagnosticsAsync();
        Assert.Contains("Wersja firmware: 0.1.0", vm.DiagnosticsReport);
        vm.CloseDeviceSettings();
        ble.SetConnection("B", ready: true);
        await OpenSettings(vm, ble, "B");
        Assert.False(vm.CanEditCdcDiagnostics);
        Assert.True(vm.CdcDiagnosticsUnavailable);
        Assert.Equal("Wersja firmware: niedostępna", vm.SettingsFirmwareVersion);
    }

    [Fact]
    public async Task RemovingInactiveBondUsesBondIdAndRefreshesTheList()
    {
        using var vault = NewVault();
        var ble = new FakeBle
        {
            Bonds = new[]
            {
                new BondedBleDevice("1:AA:BB", "AA:BB:CC:DD:EE:FF", "Phone", false)
            }
        };
        var vm = new MainViewModel(vault, ble, null);
        await OpenSettings(vm, ble, "A");
        vm.PrepareBondedDeviceDelete(Assert.Single(vm.BondedDevices));

        await vm.ConfirmBondedDeviceDeleteAsync();

        Assert.Equal("1:AA:BB", ble.RemovedBondId);
        Assert.False(ble.RemovedBondWasCurrent);
        Assert.Empty(vm.BondedDevices);
        Assert.Contains("odświeżona", vm.DeviceSettingsMessage);
    }

    [Fact]
    public async Task RemovingCurrentBondWarnsAboutUnsavedSettingsAndPairingLockThenReturnsToDongleList()
    {
        using var vault = NewVault();
        var ble = new FakeBle
        {
            Settings = { ["A"] = new DeviceSettingsSnapshot(0x303A, 0x1001, true, true, true, false) },
            Bonds = new[]
            {
                new BondedBleDevice("1:AA:BB", "AA:BB:CC:DD:EE:FF", null, true)
            }
        };
        var vm = new MainViewModel(vault, ble, null) { DeviceManagerOpen = true };
        await OpenSettings(vm, ble, "A");
        vm.UsbVidText = "1234";
        var bond = Assert.Single(vm.BondedDevices);
        vm.PrepareBondedDeviceDelete(bond);

        Assert.Contains("przerwie połączenie", vm.BondDeleteConfirmationText);
        Assert.Contains("Blokada parowania", vm.BondDeleteConfirmationText);
        Assert.Contains("Niezapisane zmiany", vm.BondDeleteConfirmationText);

        await vm.ConfirmBondedDeviceDeleteAsync();

        Assert.Equal("1:AA:BB", ble.RemovedBondId);
        Assert.True(ble.RemovedBondWasCurrent);
        Assert.False(vm.DeviceSettingsOpen);
        Assert.True(vm.DeviceManagerOpen);
        Assert.Contains("Nie można potwierdzić", vm.Result);
        Assert.Empty(ble.WriteAttempts);
    }

    private static VaultStore NewVault() =>
        new(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".kdbx"));

    private static async Task OpenSettings(MainViewModel vm, FakeBle ble, string deviceId)
    {
        await vm.OpenHidDeviceSettingsAsync(Assert.Single(ble.Devices, d => d.DeviceId == deviceId));
        Assert.True(vm.DeviceSettingsOpen);
        Assert.False(vm.DeviceSettingsLoading);
    }

    private sealed class FakeBle : IBleService
    {
        private readonly Dictionary<string, DeviceSettingsSnapshot> _settings =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["A"] = new DeviceSettingsSnapshot(0x303A, 0x1001, true, false, true, false),
                ["B"] = new DeviceSettingsSnapshot(0x1111, 0x2222, true, false, true, false)
            };

        public event Action<string, bool>? StateChanged;
        public string Status => "Gotowy";
        public bool IsConnected => IsReady;
        public bool IsReady { get; private set; } = true;
        public string ActiveDeviceId { get; private set; } = "A";
        public string ActiveDeviceName => ActiveDeviceId;
        public bool AutomaticSelection { get; set; } = true;
        public DongleProtocolVersions Versions { get; init; } = new("1.0", "1.4");
        public IReadOnlyList<HidDeviceStatus> Devices => new[]
        {
            CreateDeviceStatus("A", "Dongle A"),
            CreateDeviceStatus("B", "Dongle B")
        };
        public Dictionary<string, DeviceSettingsSnapshot> Settings => _settings;
        public IReadOnlyList<BondedBleDevice> Bonds { get; set; } = Array.Empty<BondedBleDevice>();
        public List<DeviceSettingsWrite> WriteAttempts { get; } = new();
        public string? FailNextGroup { get; set; }
        public Task? WriteGate { get; set; }
        public string? RemovedBondId { get; private set; }
        public bool RemovedBondWasCurrent { get; private set; }
        public int SettingsReadCount { get; private set; }
        public List<int> DiagnosticRequests { get; } = new();
        public event Action? DevicesChanged;
        public IReadOnlyList<HidDeviceCandidate> DiscoveredDevices { get; private set; } = Array.Empty<HidDeviceCandidate>();
        public Task? ScanGate { get; init; }
        public Task? PairGate { get; set; }
        public List<string> PairAttempts { get; } = new();

        public void SetCandidates(params HidDeviceCandidate[] candidates)
        {
            DiscoveredDevices = candidates;
            DevicesChanged?.Invoke();
        }

        public Task ScanForDevicesAsync() => ScanGate ?? Task.CompletedTask;

        public Task AddDeviceAsync(string bluetoothAddress)
        {
            PairAttempts.Add(bluetoothAddress);
            return PairGate ?? Task.CompletedTask;
        }

        public int GetProtocolExtensionMinor(string deviceId) => 4;

        public Task<string> ReadCdcDiagnosticsSectionAsync(string deviceId, int section, CancellationToken cancellationToken)
        {
            DiagnosticRequests.Add(section);
            return Task.FromResult($"{{\"v\":1,\"ok\":true,\"code\":\"cdcDiagnostics\",\"section\":{section},\"sections\":8}}");
        }

        private HidDeviceStatus CreateDeviceStatus(string deviceId, string name)
        {
            var active = string.Equals(ActiveDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
            return new HidDeviceStatus(deviceId, name, -50, true, active)
            {
                Authenticated = active && IsReady,
                ProtocolVersions = Versions
            };
        }

        public void SetConnection(string deviceId, bool ready)
        {
            ActiveDeviceId = deviceId;
            IsReady = ready;
            StateChanged?.Invoke(Status, ready);
            DevicesChanged?.Invoke();
        }

        public void SetAutomaticSelection(bool enabled) => AutomaticSelection = enabled;

        public Task SelectDeviceAsync(string deviceId)
        {
            SetConnection(deviceId, ready: true);
            return Task.CompletedTask;
        }

        public Task<DeviceSettingsSnapshot> ReadDeviceSettingsAsync(
            string deviceId, CancellationToken cancellationToken = default)
        {
            SettingsReadCount++;
            return Task.FromResult(_settings[deviceId]);
        }

        public Task<IReadOnlyList<BondedBleDevice>> ReadBondedDevicesAsync(
            string deviceId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Bonds);

        public async Task<DeviceSettingsWriteResult> SetDeviceSettingsAsync(
            string deviceId, DeviceSettingsWrite change, CancellationToken cancellationToken = default)
        {
            WriteAttempts.Add(change);
            if (WriteGate is not null) await WriteGate;
            if (FailNextGroup == change.Group)
            {
                FailNextGroup = null;
                throw new InvalidOperationException("simulated write failure");
            }

            var current = _settings[deviceId];
            var vid = change.Values.TryGetValue("usbVid", out var usbVid) ? (ushort)(int)usbVid : current.UsbVid;
            var pid = change.Values.TryGetValue("usbPid", out var usbPid) ? (ushort)(int)usbPid : current.UsbPid;
            var remoteBootloader = change.Values.TryGetValue("remoteBootloaderEnabled", out var enabled)
                ? (bool)enabled : current.RemoteBootloaderEnabled;
            var pairingLocked = change.Values.TryGetValue("pairingLocked", out var locked)
                ? (bool)locked : current.PairingLocked;
            _settings[deviceId] = current with
            {
                UsbVid = vid,
                UsbPid = pid,
                RemoteBootloaderEnabled = remoteBootloader,
                PairingLocked = pairingLocked,
                CdcDiagnosticsEnabled = change.Values.TryGetValue("cdcDiagnosticsEnabled", out var diagnostics)
                    ? (bool)diagnostics : current.CdcDiagnosticsEnabled,
                RestartRequired = current.RestartRequired || change.Group == "usb"
            };
            return new DeviceSettingsWriteResult(_settings[deviceId].RestartRequired);
        }

        public Task<BondRemovalResult> RemoveBondedDeviceAsync(
            string deviceId, string bondId, bool current, CancellationToken cancellationToken = default)
        {
            RemovedBondId = bondId;
            RemovedBondWasCurrent = current;
            if (current)
            {
                IsReady = false;
                StateChanged?.Invoke("Rozłączono", false);
                return Task.FromResult(new BondRemovalResult(false, 0, true));
            }

            Bonds = Bonds.Where(bond => bond.BondId != bondId).ToArray();
            return Task.FromResult(new BondRemovalResult(true, 1, false));
        }

        public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) =>
            Task.FromResult("");
        public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps) => null;
        public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) => Task.FromResult("");
        public Task CancelTypingAsync() => Task.CompletedTask;
    }
}
