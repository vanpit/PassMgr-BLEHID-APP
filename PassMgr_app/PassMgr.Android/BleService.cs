using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.OS;
using Android.Provider;
using PassMgr.Ble;
using Java.Util;

namespace PassMgr.Android;

internal sealed class BleService : Java.Lang.Object, IBleService
{
    private const string SelectionLogTag = "PassMgr.BLE.Selection";
    private static readonly UUID ServiceId = UUID.FromString("31d584b1-6409-42fb-8a37-c08bbc5dc9f4")!;
    private static readonly UUID CommandId = UUID.FromString("31d584b2-6409-42fb-8a37-c08bbc5dc9f4")!;
    private static readonly UUID EventsId = UUID.FromString("31d584b3-6409-42fb-8a37-c08bbc5dc9f4")!;
    private static readonly UUID CccdId = UUID.FromString("00002902-0000-1000-8000-00805f9b34fb")!;
    private readonly Context _context;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private readonly SemaphoreSlim _connectionCycle = new(1, 1);
    private readonly BleWorkerQueue _workerQueue = new();
    private readonly List<HidDeviceSignal> _signals = new();
    private readonly RssiDeviceSelector _selector = new(message =>
        global::Android.Util.Log.Info(SelectionLogTag, message));

    private readonly BleReconnectTracker _reconnect = new();
    private readonly Dictionary<string, long> _advertisements = new(StringComparer.OrdinalIgnoreCase);
    private BluetoothLeScanner? _scanner;
    private ScanCallbacks? _scanCallbacks;
    private DeviceManagerSettings _deviceSettings;
    private IReadOnlyList<HidDeviceCandidate> _discoveredDevices = Array.Empty<HidDeviceCandidate>();
    private CancellationTokenSource? _run;
    private int _workerSessionId;
    private BluetoothGatt? _gatt;
    private BluetoothGattCharacteristic? _command;
    private GattCallbacks? _callbacks;
    private int _mtu = 23;
    private uint _nextId;
    private bool _sending;
    private bool _ready;
    private string _activeDeviceId = "";
    private DongleProtocolVersions? _protocolVersions;
    private readonly Dictionary<string, DongleProtocolVersions> _knownProtocolVersions =
        new(StringComparer.OrdinalIgnoreCase);
    private int? _activeRssi;
    private string? _requestedBluetoothAddress;
    private bool _automaticHandoffPending;
    private string? _suppressedReconnectDeviceId;
    private (string DeviceId, string Address)? _pinnedDevice;
    private TaskCompletionSource<bool>? _pendingAdd;
    private bool _addingDevice;
    private CancellationTokenSource? _connectionPreemption;
    private bool _awaitingAndroidBond;
    private TaskCompletionSource<bool>? _pairingResume;
    private bool _switchRequested;
    private string? _recoveryError;
    private readonly Dictionary<uint, TaskCompletionSource<string>> _pendingReplies = new();
    private uint _activeTypeId;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _protocolExtensionMinor;
    private int _maxCommandBytes = 480;
    private int _maxAssembledCommandBytes = 480;
    private int _maxSequenceActions = QuickActionRules.MaximumSteps;
    private int _maxDelayMs = 5000;
    private int _maxCustomTextBytes = QuickActionRules.MaximumTextBytes;
    private bool _supportsFragmentation;
    private bool _supportsShortcuts;
    private bool _supportsInlineText;
    private HashSet<string> _supportedKeys = new(StringComparer.Ordinal);
    private HashSet<string> _supportedModifiers = new(StringComparer.Ordinal);
    private HashSet<string> _operations = new(StringComparer.Ordinal);
    private HashSet<string> _fragmentationOperations = new(StringComparer.Ordinal);
    private int _maxInlineTextBytes = QuickActionRules.MaximumTextBytes;
    private int _maxPasswordBytes = 256;
    private int _keyIntervalMs = 50;
    private KeyIntervalCapabilities _keyIntervalCapabilities = KeyIntervalCapabilities.Legacy;
    private bool _supportsUsbRx;
    private RxCapabilities? _rxCapabilities;

    private ISharedPreferences TextPreferences =>
        _context.GetSharedPreferences("passmgr_text", FileCreationMode.Private)
        ?? throw new InvalidOperationException("Ustawienia wysyłania tekstu są niedostępne.");

    private ISharedPreferences GlobalTypingPreferences =>
        _context.GetSharedPreferences("passmgr_ble_typing", FileCreationMode.Private)
        ?? throw new InvalidOperationException("Globalne ustawienia wpisywania są niedostępne.");

    private void SavePendingInterval(string deviceId, int? interval)
    {
        var editor = TextPreferences.Edit() ?? throw new InvalidOperationException("Nie można zapisać ustawień.");
        var key = "restore_" + deviceId.ToUpperInvariant();
        if (interval is int value) editor.PutInt(key, value);
        else editor.Remove(key);
        if (!editor.Commit()) throw new InvalidOperationException("Nie można zapisać ustawień przywracania opóźnienia.");
    }

    public event Action<string, bool>? StateChanged;
    public event Action<RxEvent>? RxEventReceived;
    public event Action? DevicesChanged;
    public event Action<string>? DeviceOperationChanged;
    public string Status { get; private set; } = "Przygotowywanie Bluetooth...";
    public bool SupportsUsbRx { get { lock (_sync) return _supportsUsbRx; } }
    public bool IsConnected { get; private set; }
    public bool IsReady { get { lock (_sync) return _ready; } }
    public KeyIntervalCapabilities KeyIntervalCapabilities { get { lock (_sync) return _keyIntervalCapabilities; } }
    public string ActiveDeviceId { get { lock (_sync) return _activeDeviceId; } }
    public string ActiveDeviceName
    {
        get
        {
            lock (_sync)
                return _deviceSettings.Devices.FirstOrDefault(device =>
                    string.Equals(device.DeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))?.Name
                    ?? "Brak aktywnego dongla";
        }
    }
    public int? ActiveRssi
    {
        get
        {
            lock (_sync)
                return _ready ? _activeRssi ?? _selector.AverageRssi(
                    _activeDeviceId, _signals, DateTimeOffset.UtcNow) : null;
        }
    }
    public bool AutomaticSelection { get { lock (_sync) return _deviceSettings.AutomaticSelection; } }
    public int GlobalTypingDelay
    {
        get
        {
            var value = GlobalTypingPreferences.GetInt("global_key_interval_ms", 30);
            return value is >= 10 and <= 100 && value % 5 == 0 ? value : 30;
        }
    }
    public string? ManualDeviceId { get { lock (_sync) return _deviceSettings.ManualDeviceId; } }
    public int InRangeDeviceCount
    {
        get
        {
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                var ids = _signals.Where(signal =>
                        now - signal.ObservedAt <= TimeSpan.FromSeconds(RssiDeviceSelector.UnavailableAfterSeconds))
                    .Select(signal => signal.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (_ready && _activeDeviceId.Length > 0) ids.Add(_activeDeviceId);
                return ids.Count;
            }
        }
    }
    public IReadOnlyList<HidDeviceStatus> Devices
    {
        get
        {
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                return _deviceSettings.Devices.Select(device =>
                {
                    var lastSignal = _signals.Where(signal =>
                            string.Equals(signal.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(signal => signal.ObservedAt).FirstOrDefault();
                    var rssi = _selector.AverageRssi(device.DeviceId, _signals, now) ??
                        (lastSignal is not null &&
                         now - lastSignal.ObservedAt <= TimeSpan.FromSeconds(RssiDeviceSelector.UnavailableAfterSeconds)
                            ? lastSignal.Rssi : null);
                    var active = _ready && string.Equals(device.DeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase);
                    return new HidDeviceStatus(device.DeviceId, device.Name, active && _activeRssi is not null
                        ? _activeRssi : rssi, active || rssi is not null, active)
                    {
                        Authenticated = active,
                        ProtocolVersions = _knownProtocolVersions.GetValueOrDefault(device.DeviceId),
                        LastKnownVersions = device.LastKnownVersions
                    };
                }).ToArray();
            }
        }
    }
    public int GetProtocolExtensionMinor(string deviceId)
    {
        lock (_sync)
            return _knownProtocolVersions.TryGetValue(deviceId, out var versions)
                ? Protocol.ReadExtensionMinor(versions.ExtensionVersion)
                : 0;
    }
    public IReadOnlyList<HidDeviceCandidate> DiscoveredDevices
    {
        get
        {
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                return _discoveredDevices.Where(candidate =>
                    now - candidate.LastSeen <= TimeSpan.FromSeconds(RssiDeviceSelector.UnavailableAfterSeconds)).ToArray();
            }
        }
    }

    public BleService(Context context)
    {
        _context = context;
        if (TextPreferences.Contains("interval_ms"))
        {
            var editor = TextPreferences.Edit() ?? throw new InvalidOperationException("Nie można usunąć ustawienia opóźnienia.");
            editor.Remove("interval_ms");
            editor.Apply();
        }
        var preferences = context.GetSharedPreferences("passmgr_hid_devices", FileCreationMode.Private);
        _deviceSettings = DeviceManagerSettings.Parse(preferences?.GetString("configuration", null));
    }
    public void SetStatus(string status, bool connected = false)
    {
        lock (_sync)
        {
            Status = status;
            IsConnected = connected;
            _ready = connected;
            if (!connected) _protocolVersions = null;
        }
        StateChanged?.Invoke(status, connected);
        DevicesChanged?.Invoke();
    }

    private void SaveSettingsLocked()
    {
        var preferences = _context.GetSharedPreferences("passmgr_hid_devices", FileCreationMode.Private);
        var editor = preferences?.Edit() ?? throw new InvalidOperationException("Nie można zapisać ustawień urządzeń HID.");
        editor.PutString("configuration", _deviceSettings.Serialize());
        editor.Apply();
    }

    public async Task ScanForDevicesAsync()
    {
        CancellationToken token;
        lock (_sync)
            token = _run?.Token ?? throw new InvalidOperationException("Otwórz aplikację na pierwszym planie, aby skanować BLE.");
        lock (_sync) _discoveredDevices = Array.Empty<HidDeviceCandidate>();
        DevicesChanged?.Invoke();
        await ScanForDevicesInternalAsync(TimeSpan.FromSeconds(6), token);
        DevicesChanged?.Invoke();
    }

    private static TimeSpan SelectionTime(long nanos) => TimeSpan.FromTicks(nanos / 100);
    private static TimeSpan SelectionNow() => SelectionTime(global::Android.OS.SystemClock.ElapsedRealtimeNanos());

    private void RecordScanResult(ScanCallbacks callback, ScanResult? result)
    {
        if (result?.Device is not { } device) return;
        var address = device.Address;
        if (string.IsNullOrWhiteSpace(address)) return;
        var now = DateTimeOffset.UtcNow;
        var advertisedName = result.ScanRecord?.DeviceName;
        if (string.IsNullOrWhiteSpace(advertisedName)) advertisedName = $"PassMgr • {address[^Math.Min(5, address.Length)..]}";
        lock (_sync)
        {
            if (!ReferenceEquals(_scanCallbacks, callback) ||
                !_reconnect.IsFreshAdvertisement(address, result.TimestampNanos)) return;
            if (_advertisements.TryGetValue(address, out var previous) && result.TimestampNanos <= previous) return;
            _advertisements[address] = result.TimestampNanos;
            _signals.RemoveAll(signal => now - signal.ObservedAt > TimeSpan.FromSeconds(10));
            var saved = _deviceSettings.Devices.FirstOrDefault(item =>
                string.Equals(item.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase));
            if (saved is not null)
            {
                _signals.RemoveAll(signal =>
                    string.Equals(signal.DeviceId, saved.DeviceId, StringComparison.OrdinalIgnoreCase) &&
                    now - signal.ObservedAt > TimeSpan.FromSeconds(RssiDeviceSelector.AverageWindowSeconds));
                _signals.Add(new HidDeviceSignal(saved.DeviceId, result.Rssi, now));
                if (result.TimestampNanos > 0)
                    _selector.ObserveScan(saved.DeviceId, result.Rssi, SelectionTime(result.TimestampNanos));
            }
            else
            {
                var candidates = _discoveredDevices.Where(candidate =>
                    now - candidate.LastSeen <= TimeSpan.FromSeconds(RssiDeviceSelector.UnavailableAfterSeconds) &&
                    !string.Equals(candidate.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase)).ToList();
                candidates.Add(new HidDeviceCandidate(address, advertisedName, result.Rssi, now));
                _discoveredDevices = candidates.OrderByDescending(candidate => candidate.Rssi).ToArray();
            }
        }
        DevicesChanged?.Invoke();
    }

    public bool HasPinnedDevice
    {
        get { lock (_sync) return _pinnedDevice is not null; }
    }

    public bool TryPinActiveDevice(string deviceId)
    {
        lock (_sync)
        {
            if (_pinnedDevice is not null || _switchRequested || _addingDevice || _pendingAdd is not null ||
                !_ready || _callbacks?.Disconnected.Task.IsCompleted != false ||
                _gatt?.Device?.Address is not { } address ||
                !string.Equals(deviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(deviceId, _suppressedReconnectDeviceId, StringComparison.OrdinalIgnoreCase))
                return false;
            _pinnedDevice = (deviceId, address);
            _selector.ResetAdvantage();
            global::Android.Util.Log.Info(SelectionLogTag, "Automatic switching blocked by AI Shell.");
            return true;
        }
    }

    public void UnpinActiveDevice()
    {
        lock (_sync)
        {
            if (_pinnedDevice is null) return;
            _pinnedDevice = null;
            if (!_ready || _deviceSettings.AutomaticSelection ||
                string.Equals(_activeDeviceId, _deviceSettings.ManualDeviceId, StringComparison.OrdinalIgnoreCase))
                return;
            _requestedBluetoothAddress = _deviceSettings.Devices.FirstOrDefault(device =>
                string.Equals(device.DeviceId, _deviceSettings.ManualDeviceId, StringComparison.OrdinalIgnoreCase))
                ?.BluetoothAddress;
            RequestConnectionChangeLocked();
        }
    }

    private void EnsureDeviceSelectionUnlocked()
    {
        if (_pinnedDevice is not null)
            throw new InvalidOperationException("Zamknij AI Shell przed zmianą aktywnego dongla.");
    }

    private void EnsureNotPairingLocked()
    {
        if (_addingDevice || _pendingAdd is not null)
            throw new InvalidOperationException("Poczekaj na zakończenie dodawania dongla.");
    }

    private void RequestConnectionChangeLocked()
    {
        _switchRequested = true;
        if (!_sending)
        {
            _ready = false;
            _keyIntervalCapabilities = KeyIntervalCapabilities.Legacy;
            _protocolVersions = null;
            IsConnected = false;
            Status = "Przełączanie aktywnego dongla...";
            _callbacks?.Disconnected.TrySetResult(true);
        }
    }

    public async Task AddDeviceAsync(string bluetoothAddress)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
            throw new ArgumentException("Nieprawidłowy adres urządzenia.", nameof(bluetoothAddress));
        PairingLog("request: manual pairing");
        CancellationToken token = default;
        TaskCompletionSource<bool>? completion = null;
        var reserved = false;
        var cycleAcquired = false;
        try
        {
            lock (_sync)
            {
                EnsureDeviceSelectionUnlocked();
                EnsureNotPairingLocked();
                if (_sending)
                    throw new InvalidOperationException("Trwa wysyłanie do dongla. Poczekaj na jego zakończenie i spróbuj ponownie.");
                token = _run?.Token ?? throw new InvalidOperationException("Otwórz aplikację na pierwszym planie, aby dodać urządzenie.");
                if (!_discoveredDevices.Any(candidate =>
                        string.Equals(candidate.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase) &&
                        DateTimeOffset.UtcNow - candidate.LastSeen <=
                        TimeSpan.FromSeconds(RssiDeviceSelector.UnavailableAfterSeconds)))
                    throw new InvalidOperationException("Dongiel nie jest już widoczny. Wyszukaj go ponownie i spróbuj jeszcze raz.");
                _addingDevice = reserved = true;
                _requestedBluetoothAddress = null;
                _automaticHandoffPending = false;
                _selector.ResetAdvantage();
                RequestConnectionChangeLocked();
                _connectionPreemption?.Cancel();
            }

            PairingLog("reserved: automatic selection suspended; waiting for GATT slot");
            StateChanged?.Invoke(Status, IsConnected);
            await _connectionCycle.WaitAsync(token);
            cycleAcquired = true;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_gatt is not null) CloseConnection();
            }

            if (_context.PackageManager?.HasSystemFeature("android.hardware.bluetooth_le") != true)
                throw new InvalidOperationException("Telefon nie obsługuje BLE.");
            var manager = (BluetoothManager?)_context.GetSystemService(Context.BluetoothService);
            var adapter = manager?.Adapter ?? throw new InvalidOperationException("Bluetooth jest niedostępny.");
            if (!adapter.IsEnabled) throw new InvalidOperationException("Włącz Bluetooth w telefonie.");
            var device = adapter.GetRemoteDevice(bluetoothAddress)
                ?? throw new InvalidOperationException("Nie znaleziono wybranego urządzenia.");

            bool needsBond;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                needsBond = _awaitingAndroidBond = device.BondState != Bond.Bonded;
            }
            if (needsBond)
                await WaitForBondAsync(device, token);
            else
                PairingLog("bond: already bonded; skipping CreateBond");

            var resumeDeadline = Stopwatch.StartNew();
            while (true)
            {
                Task? resume;
                lock (_sync)
                {
                    token.ThrowIfCancellationRequested();
                    resume = _pairingResume?.Task;
                    if (resume is null)
                    {
                        _awaitingAndroidBond = false;
                        completion = _pendingAdd = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _requestedBluetoothAddress = bluetoothAddress;
                        _reconnect.Reset(bluetoothAddress);
                        _switchRequested = false;
                        _addingDevice = false;
                        break;
                    }
                }
                var remaining = TimeSpan.FromSeconds(30) - resumeDeadline.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException("Wróć do aplikacji po potwierdzeniu parowania i spróbuj ponownie.");
                try { await resume.WaitAsync(remaining, token); }
                catch (TimeoutException)
                {
                    throw new TimeoutException("Wróć do aplikacji po potwierdzeniu parowania i spróbuj ponownie.");
                }
            }

            ReportDeviceOperation("Nawiązywanie połączenia…");
            cycleAcquired = false;
            _connectionCycle.Release();
            try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(120), token); }
            catch (TimeoutException)
            {
                throw new TimeoutException("Android sparował dongiel, ale nie udało się potwierdzić połączenia PassMgr. Sprawdź zasięg i spróbuj ponownie.");
            }
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                if (completion?.Task.IsCompletedSuccessfully == true) return;
                if (reserved && _run is not null && _run.Token == token)
                {
                    _awaitingAndroidBond = false;
                    _addingDevice = false;
                    if (_pairingResume is not null)
                    {
                        Suspend("pairing stopped while activity paused");
                    }
                    else if (completion is not null && _pendingAdd == completion)
                    {
                        _pendingAdd = null;
                        _requestedBluetoothAddress = null;
                        RequestConnectionChangeLocked();
                        _connectionPreemption?.Cancel();
                    }
                    else if (completion is null) _switchRequested = false;
                }
            }
            global::Android.Util.Log.Warn("PassMgr.Pairing", $"failed: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally
        {
            if (cycleAcquired) _connectionCycle.Release();
            if (reserved)
            {
                PairingLog("released: normal selection may resume on the foreground");
                DevicesChanged?.Invoke();
            }
        }
    }

    private async Task WaitForBondAsync(BluetoothDevice device, CancellationToken token)
    {
        var receiver = new BondStateReceiver(device.Address!);
        var filter = new IntentFilter(BluetoothDevice.ActionBondStateChanged);
        const string pairingHint = "Włącz tryb parowania na donglu i sprawdź, czy nie pokazuje „PAIRING LOCKED”.";
        var registered = false;
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                // Bluetooth broadcasts may come from the privileged Bluetooth process, not the system UID.
                _context.RegisterReceiver(receiver, filter, ReceiverFlags.Exported);
            else
                _context.RegisterReceiver(receiver, filter);
            registered = true;

            var state = device.BondState;
            if (state == Bond.Bonded)
            {
                PairingLog("bond: already bonded before CreateBond");
                return;
            }
            PairingLog($"bond: initial state={state}");
            var sawBonding = state == Bond.Bonding;
            if (state == Bond.None)
            {
                token.ThrowIfCancellationRequested();
                ReportDeviceOperation("Włącz tryb parowania na donglu i potwierdź kod w Androidzie.");
                var started = device.CreateBond();
                PairingLog($"bond: CreateBond={started}; state={device.BondState}");
                if (!started && device.BondState == Bond.None)
                {
                    var startTimer = Stopwatch.StartNew();
                    while (startTimer.Elapsed < TimeSpan.FromSeconds(3) && device.BondState == Bond.None &&
                           !receiver.HasSeenBonding)
                        await receiver.WaitForChangeAsync(TimeSpan.FromMilliseconds(250), token);
                    if (device.BondState == Bond.None && !receiver.HasSeenBonding)
                        throw new InvalidOperationException("Android nie rozpoczął parowania Bluetooth. " + pairingHint);
                }
            }

            var bondTimer = Stopwatch.StartNew();
            Bond? lastReported = state == Bond.Bonding ? Bond.Bonding : null;
            if (lastReported == Bond.Bonding)
                ReportDeviceOperation("Parowanie w toku…");
            while (bondTimer.Elapsed < TimeSpan.FromSeconds(90))
            {
                token.ThrowIfCancellationRequested();
                state = device.BondState;
                sawBonding |= receiver.HasSeenBonding;
                if (state == Bond.Bonded)
                {
                    PairingLog("bond: Bonded");
                    return;
                }
                if (state == Bond.Bonding)
                {
                    sawBonding = true;
                    if (lastReported != state)
                    {
                        ReportDeviceOperation("Parowanie w toku…");
                        lastReported = state;
                    }
                }
                else if (state == Bond.None && sawBonding)
                {
                    throw new InvalidOperationException("Parowanie Bluetooth anulowano lub odrzucono. " + pairingHint);
                }
                await receiver.WaitForChangeAsync(TimeSpan.FromMilliseconds(400), token);
            }
            throw new TimeoutException("Przekroczono czas oczekiwania na parowanie Bluetooth. " + pairingHint);
        }
        finally
        {
            if (registered)
            {
                try { _context.UnregisterReceiver(receiver); }
                catch (Java.Lang.IllegalArgumentException ex)
                {
                    global::Android.Util.Log.Warn("PassMgr.Pairing", $"bond: receiver cleanup: {ex.Message}");
                }
            }
            receiver.DisposeSignal();
            receiver.Dispose();
        }
    }

    private void ReportDeviceOperation(string status)
    {
        PairingLog(status);
        DeviceOperationChanged?.Invoke(status);
    }

    private static void PairingLog(string message) => global::Android.Util.Log.Info("PassMgr.Pairing", message);

    public void RenameDevice(string deviceId, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 40)
            throw new ArgumentException("Nazwa musi zawierać od 1 do 40 znaków.", nameof(name));
        lock (_sync)
        {
            _deviceSettings = _deviceSettings.Rename(deviceId, name);
            SaveSettingsLocked();
        }
        StateChanged?.Invoke(Status, IsConnected);
        DevicesChanged?.Invoke();
    }

    public void RemoveDevice(string deviceId)
    {
        lock (_sync)
        {
            EnsureDeviceSelectionUnlocked();
            EnsureNotPairingLocked();
            var removed = _deviceSettings.Devices.FirstOrDefault(item =>
                string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Nie znaleziono zapamiętanego urządzenia.");
            _deviceSettings = _deviceSettings.Remove(deviceId);
            _signals.RemoveAll(signal => string.Equals(signal.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            _selector.ForgetScan(deviceId);
            SaveSettingsLocked();
            var activeDeviceRemoved = string.Equals(_activeDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
            _knownProtocolVersions.Remove(deviceId);
            var requestedDeviceRemoved = string.Equals(_requestedBluetoothAddress, removed.BluetoothAddress,
                StringComparison.OrdinalIgnoreCase);
            if (requestedDeviceRemoved) _requestedBluetoothAddress = null;
            if (activeDeviceRemoved)
                RequestConnectionChangeLocked();
            else if (requestedDeviceRemoved && _ready)
                _switchRequested = false;
            else if (requestedDeviceRemoved)
            {
                RequestConnectionChangeLocked();
            }
        }
        StateChanged?.Invoke(Status, IsConnected);
        DevicesChanged?.Invoke();
    }

    public Task SelectDeviceAsync(string deviceId)
    {
        lock (_sync)
        {
            EnsureDeviceSelectionUnlocked();
            EnsureNotPairingLocked();
            var device = _deviceSettings.Devices.FirstOrDefault(item =>
                string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Nie znaleziono zapamiętanego urządzenia.");
            _deviceSettings = _deviceSettings.SelectManually(device.DeviceId);
            _selector.PreferUntilUnavailable(_deviceSettings.AutomaticSelection ? device.DeviceId : null);
            global::Android.Util.Log.Info(SelectionLogTag, $"decision=manual-selection active={_activeDeviceId} target={device.DeviceId}");
            if (string.Equals(_suppressedReconnectDeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
                _suppressedReconnectDeviceId = null;
            SaveSettingsLocked();
            if (!_ready || _switchRequested ||
                !string.Equals(_activeDeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                _requestedBluetoothAddress = device.BluetoothAddress;
                RequestConnectionChangeLocked();
            }
        }
        StateChanged?.Invoke(Status, IsConnected);
        DevicesChanged?.Invoke();
        return Task.CompletedTask;
    }

    public async Task SetGlobalTypingDelayAsync(int intervalMs)
    {
        if (intervalMs is < 10 or > 100 || intervalMs % 5 != 0)
            throw new ArgumentOutOfRangeException(nameof(intervalMs));
        var editor = GlobalTypingPreferences.Edit()
            ?? throw new InvalidOperationException("Nie można zapisać globalnego opóźnienia wpisywania.");
        editor.PutInt("global_key_interval_ms", intervalMs);
        if (!editor.Commit()) throw new InvalidOperationException("Nie można zapisać globalnego opóźnienia wpisywania.");

        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        lock (_sync)
        {
            if (!_ready || _gatt is null || _command is null || _callbacks is null)
                return;
            gatt = _gatt;
            command = _command;
            callback = _callbacks;
        }
        await SetTypingIntervalAsync(gatt, command, callback, intervalMs);
    }

    public void SetAutomaticSelection(bool enabled)
    {
        lock (_sync)
        {
            if (_deviceSettings.AutomaticSelection == enabled) return;
            _deviceSettings = _deviceSettings.SetAutomatic(enabled,
                _pinnedDevice?.DeviceId ?? (string.IsNullOrEmpty(_activeDeviceId) ? null : _activeDeviceId));
            _selector.PreferUntilUnavailable(null);
            SaveSettingsLocked();
            if (_pinnedDevice is null && !_addingDevice && _pendingAdd is null)
            {
                if (enabled)
                {
                    _requestedBluetoothAddress = null;
                    if (_ready && _deviceSettings.Devices.Any(device =>
                            string.Equals(device.DeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase)))
                        _switchRequested = false;
                }
                else if (!string.IsNullOrEmpty(_deviceSettings.ManualDeviceId) &&
                    !string.Equals(_deviceSettings.ManualDeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
                {
                    _requestedBluetoothAddress = _deviceSettings.Devices.First(device =>
                        string.Equals(device.DeviceId, _deviceSettings.ManualDeviceId, StringComparison.OrdinalIgnoreCase))
                        .BluetoothAddress;
                    RequestConnectionChangeLocked();
                }
                else if (_ready)
                {
                    _requestedBluetoothAddress = null;
                    _switchRequested = false;
                }
            }
        }
        StateChanged?.Invoke(Status, IsConnected);
        DevicesChanged?.Invoke();
    }

    public void OpenBluetoothSettings()
    {
        var intent = new Intent(Settings.ActionBluetoothSettings);
        intent.AddFlags(ActivityFlags.NewTask);
        _context.StartActivity(intent);
    }

    public void Start(string reason)
    {
        lock (_sync)
        {
            if (_pairingResume is { } resume)
            {
                _pairingResume = null;
                resume.TrySetResult(true);
                PairingLog("lifecycle: activity resumed during pairing");
            }
            if (_run is not null)
            {
                global::Android.Util.Log.Info("PassMgr.BLE", $"Start skipped: worker already running; reason={reason}.");
                return;
            }
            _run = new CancellationTokenSource();
            if (!_ready || _gatt is null || _callbacks?.Disconnected.Task.IsCompleted != false)
                SetStatus("Wznawianie automatycznego połączenia BLE.");
            var sessionId = ++_workerSessionId;
            global::Android.Util.Log.Info("PassMgr.BLE", $"Foreground worker {sessionId} start; reason={reason}; retained={_ready}.");
            _ = RunWorkerAsync(_run, sessionId);
        }
    }

    public void Stop(string reason)
    {
        lock (_sync)
        {
            global::Android.Util.Log.Info("PassMgr.BLE", $"Stop; reason={reason}; worker={_run is not null}; retained={_ready}.");
            _run?.Cancel();
            _run = null;
            var adding = _addingDevice || _pendingAdd is not null;
            _pendingAdd?.TrySetException(new System.OperationCanceledException("Dodawanie urządzenia przerwano."));
            _pendingAdd = null;
            _addingDevice = false;
            _awaitingAndroidBond = false;
            _pairingResume = null;
            if (adding)
            {
                _requestedBluetoothAddress = null;
                _switchRequested = false;
            }
            StopScanLocked();
            CloseConnection();
            SetStatus("Połączenie zatrzymane — wróć do aplikacji.");
        }
    }

    public void Suspend(string reason)
    {
        lock (_sync)
        {
            if (_awaitingAndroidBond)
            {
                // The system PIN dialog can pause this activity. Keep only the bounded bond wait
                // alive; the pairing operation holds the connection cycle until we resume.
                _pairingResume ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                StopScanLocked();
                PairingLog("lifecycle: paused during Android bond; scan and GATT wait for resume");
                return;
            }
            _run?.Cancel();
            _run = null;
            var adding = _addingDevice || _pendingAdd is not null || _pairingResume is not null;
            _pendingAdd?.TrySetException(new System.OperationCanceledException("Dodawanie urządzenia przerwano."));
            _pendingAdd = null;
            _addingDevice = false;
            _pairingResume = null;
            if (adding)
            {
                _requestedBluetoothAddress = null;
                _switchRequested = false;
            }
            StopScanLocked();
            if (!_ready || _callbacks?.Disconnected.Task.IsCompleted != false)
                CloseConnection();
            global::Android.Util.Log.Info("PassMgr.BLE", $"Foreground suspended; reason={reason}; retained={_ready}.");
        }
    }

    private void CloseConnection()
    {
        _selector.EndConnection();
        FailPendingRepliesLocked(new InvalidOperationException("Połączenie przerwane; wynik operacji może być nieznany."));
        _command = null;
        _ready = false;
        _keyIntervalCapabilities = KeyIntervalCapabilities.Legacy;
        _protocolVersions = null;
        IsConnected = false;
        var callbacks = _callbacks;
        var gatt = _gatt;
        callbacks?.Disconnected.TrySetResult(true);
        _callbacks = null;
        _gatt = null;
        if (gatt is not null && callbacks is not null && !callbacks.Connected.Task.IsCompleted)
            callbacks.ClosePendingConnection(gatt);
        else if (gatt is not null)
        {
            gatt.Disconnect();
            gatt.Close();
        }
    }

    private async Task RunWorkerAsync(CancellationTokenSource session, int sessionId)
    {
        var token = session.Token;
        try
        {
            await _workerQueue.RunAsync(RunAsync, token);
        }
        catch (System.OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("PassMgr.BLE", $"Foreground worker stopped unexpectedly: {ex.GetType().Name}.");
            SetWorkerStatus(token, "Błąd obsługi BLE. Wróć do aplikacji, aby ponowić połączenie.");
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_run, session)) _run = null;
                session.Dispose();
            }
            global::Android.Util.Log.Info("PassMgr.BLE", $"Foreground worker {sessionId} stopped.");
        }
    }

    private void SetWorkerStatus(CancellationToken token, string status, bool connected = false)
    {
        lock (_sync)
        {
            if (token.IsCancellationRequested || _run is null || _run.Token != token) return;
            SetStatus(status, connected);
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _connectionCycle.WaitAsync(token);
                try
                {
                    using var cycle = CancellationTokenSource.CreateLinkedTokenSource(token);
                    lock (_sync)
                    {
                        if (!_addingDevice) _connectionPreemption = cycle;
                        else cycle.Cancel();
                    }
                    try
                    {
                        if (!cycle.IsCancellationRequested)
                            await RunConnectionCycleAsync(token, cycle.Token);
                    }
                    finally
                    {
                        lock (_sync) _connectionPreemption = null;
                    }
                }
                finally { _connectionCycle.Release(); }
            }
            catch (System.OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("PassMgr.BLE", $"Foreground worker failed: {ex.GetType().Name}.");
                SetWorkerStatus(token, "Błąd obsługi BLE. Ponawianie połączenia.");
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
    }

    private async Task RunConnectionCycleAsync(CancellationToken token, CancellationToken connectionToken)
    {
        string? attemptAddress = null;
        var stage = "resolve target";
        try
        {
            BluetoothGatt? retainedGatt;
            GattCallbacks? retainedCallbacks;
            lock (_sync)
            {
                connectionToken.ThrowIfCancellationRequested();
                retainedGatt = _ready && _callbacks?.Disconnected.Task.IsCompleted == false ? _gatt : null;
                retainedCallbacks = retainedGatt is not null ? _callbacks : null;
                if (retainedGatt is null && _gatt is not null) CloseConnection();
                if (_pendingAdd is not null) attemptAddress = _requestedBluetoothAddress;
            }
            if (retainedGatt is not null && retainedCallbacks is not null)
            {
                attemptAddress = retainedGatt.Device?.Address;
                await MonitorConnectionAsync(retainedGatt, retainedCallbacks, connectionToken);
                throw retainedCallbacks.DisconnectionError ?? new InvalidOperationException("Połączenie z donglem zakończone.");
            }
            var manager = (BluetoothManager?)_context.GetSystemService(Context.BluetoothService);
            var adapter = manager?.Adapter;
            if (adapter is null || !adapter.IsEnabled)
                throw new InvalidOperationException("Włącz Bluetooth w telefonie.");
            bool pendingAddBeforeScan;
            bool collectInitialScan;
            lock (_sync)
            {
                pendingAddBeforeScan = _pendingAdd is not null;
                collectInitialScan = _deviceSettings.AutomaticSelection && _pinnedDevice is null &&
                    (_requestedBluetoothAddress is null || !CanAttemptConnection(_requestedBluetoothAddress));
            }
            if (!pendingAddBeforeScan)
                await ScanForDevicesInternalAsync(collectInitialScan
                    ? RssiDeviceSelector.InitialScanDuration : TimeSpan.FromSeconds(2), connectionToken, collectInitialScan);
            lock (_sync)
                if (_addingDevice) return;
            var address = ResolveTargetAddress(adapter, collectInitialScan, out var initialAutomaticSelection);
            if (address is null)
            {
                string? recoveryError;
                lock (_sync) recoveryError = _recoveryError;
                SetWorkerStatus(token, recoveryError ?? (_deviceSettings.Devices.Count == 0
                    ? "Wyszukaj lub dodaj urządzenie"
                    : "Skanowanie zapamiętanych dongli w zasięgu..."));
                await Task.Delay(TimeSpan.FromSeconds(1), connectionToken);
                return;
            }

            attemptAddress = address;
            stage = "check Android bond";
            var device = adapter.GetRemoteDevice(address)
                ?? throw new InvalidOperationException("Nie znaleziono zapamiętanego urządzenia Bluetooth.");
            if (device.BondState != Bond.Bonded)
                throw new InvalidOperationException("Wybrany dongiel nie jest sparowany z Androidem. Dodaj go ponownie z menedżera urządzeń.");
            var addingThisDevice = IsPendingAddAddress(address);
            if (addingThisDevice) ReportDeviceOperation("Nawiązywanie połączenia…");
            else SetWorkerStatus(token, "Łączenie i uwierzytelnianie dongla...");
            var callbacks = new GattCallbacks(this);
            BluetoothGatt gatt;
            stage = "ConnectGatt";
            lock (_sync)
            {
                connectionToken.ThrowIfCancellationRequested();
                if (_switchRequested && _requestedBluetoothAddress is not null &&
                    !string.Equals(_requestedBluetoothAddress, address, StringComparison.OrdinalIgnoreCase))
                    return;
                if (_pinnedDevice is { } pinned &&
                    !string.Equals(pinned.Address, address, StringComparison.OrdinalIgnoreCase))
                    return;
                _switchRequested = false;
                _callbacks = callbacks;
                if (addingThisDevice) PairingLog("gatt: ConnectGatt (LE)");
                gatt = device.ConnectGatt(_context, false, callbacks, BluetoothTransports.Le)
                    ?? throw new InvalidOperationException("Nie udało się utworzyć połączenia GATT.");
                callbacks.Gatt = gatt;
                _gatt = gatt;
            }
            await callbacks.Connected.Task.WaitAsync(TimeSpan.FromSeconds(20), connectionToken);
            if (addingThisDevice) ReportDeviceOperation("Weryfikacja urządzenia…");
            stage = "discover PassMgr service";
            if (addingThisDevice) PairingLog("gatt: connected; discovering services");
            if (!gatt.DiscoverServices()) throw new InvalidOperationException("Nie udało się wykryć usług GATT.");
            await callbacks.Services.Task.WaitAsync(TimeSpan.FromSeconds(15), connectionToken);
            var service = gatt.GetService(ServiceId) ?? throw new InvalidOperationException("Brak usługi PassMgr.");
            var command = service.GetCharacteristic(CommandId) ?? throw new InvalidOperationException("Brak charakterystyki poleceń.");
            var events = service.GetCharacteristic(EventsId) ?? throw new InvalidOperationException("Brak charakterystyki zdarzeń.");

            _mtu = 23;
            stage = "negotiate MTU";
            if (gatt.RequestMtu(517))
                _mtu = await callbacks.Mtu.Task.WaitAsync(TimeSpan.FromSeconds(15), connectionToken);
            if (addingThisDevice) PairingLog($"gatt: negotiated MTU={_mtu}");
            if (_mtu < 483)
                throw new InvalidOperationException($"Dongiel uzgodnił zbyt małe MTU ({_mtu}; wymagane 483).");
            stage = "subscribe to notifications";
            if (!gatt.SetCharacteristicNotification(events, true))
                throw new InvalidOperationException("Nie udało się włączyć powiadomień BLE.");
            var descriptor = events.GetDescriptor(CccdId) ?? throw new InvalidOperationException("Brak deskryptora powiadomień.");
            var enable = BluetoothGattDescriptor.EnableNotificationValue!.ToArray();
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                if (gatt.WriteDescriptor(descriptor, enable) != (int)CurrentBluetoothStatusCodes.Success)
                    throw new InvalidOperationException("Nie udało się zapisać subskrypcji BLE.");
            }
            else
            {
                descriptor.SetValue(enable);
                if (!gatt.WriteDescriptor(descriptor)) throw new InvalidOperationException("Nie udało się zapisać subskrypcji BLE.");
            }
            await callbacks.Descriptor.Task.WaitAsync(TimeSpan.FromSeconds(15), connectionToken);
            lock (_sync) { connectionToken.ThrowIfCancellationRequested(); _command = command; }
            stage = "read PassMgr info and negotiate capabilities";
            if (addingThisDevice) PairingLog("gatt: notifications enabled; verifying PassMgr protocol");
            var (deviceId, protocolVersions) = await ReadInfoAsync(gatt, command, callbacks, connectionToken);
            stage = "validate and save dongle";
            bool anotherSelectionRequested;
            lock (_sync)
            {
                connectionToken.ThrowIfCancellationRequested();
                if (_switchRequested && !_sending &&
                    !string.Equals(_requestedBluetoothAddress, address, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Wybór urządzenia zmienił się podczas uwierzytelniania.");
                if (!ReferenceEquals(_callbacks, callbacks) || callbacks.Disconnected.Task.IsCompleted)
                    throw callbacks.DisconnectionError ?? new InvalidOperationException("Połączenie z donglem zakończone.");
                if (_pinnedDevice is { } pinned &&
                    !string.Equals(pinned.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Dongiel nie odpowiada urządzeniu przypisanemu do AI Shell.");
                var stabilize = initialAutomaticSelection && !_automaticHandoffPending &&
                    _deviceSettings.AutomaticSelection && !_switchRequested &&
                    _requestedBluetoothAddress is null && _pinnedDevice is null;
                var activeName = RegisterAuthenticatedConnection(deviceId, address, adapter, protocolVersions);
                // A failed handoff can fall back to scanning; its replacement is
                // still part of the handoff, not a second startup correction.
                _automaticHandoffPending = false;
                if (stabilize) _selector.BeginStabilization(SelectionNow());
                _knownProtocolVersions[deviceId] = protocolVersions;
                anotherSelectionRequested = _switchRequested && !_sending;
                if (!anotherSelectionRequested)
                {
                    _protocolVersions = protocolVersions;
                    SetWorkerStatus(token, $"Połączono z {activeName}. Skieruj fokus na właściwe okno komputera.", true);
                }
            }
            lock (_sync)
            {
                _reconnect.Reset(address);
                _recoveryError = null;
            }
            if (addingThisDevice) PairingLog("completed: verified and saved");
            if (anotherSelectionRequested)
            {
                SetWorkerStatus(token, "Przełączanie aktywnego dongla...");
                await MonitorConnectionAsync(gatt, callbacks, connectionToken);
                throw callbacks.DisconnectionError ?? new InvalidOperationException("Połączenie z donglem zakończone.");
            }
            await MonitorConnectionAsync(gatt, callbacks, connectionToken);
            throw callbacks.DisconnectionError ?? new InvalidOperationException("Połączenie z donglem zakończone.");
        }
        catch (System.OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            bool deliberateSwitch;
            bool addingDevice;
            bool pendingAdd;
            bool retryPendingAdd;
            var failureCount = 0;
            TaskCompletionSource<bool>? failedAdd = null;
            lock (_sync)
            {
                if (token.IsCancellationRequested) return;
                deliberateSwitch = _switchRequested && !_sending;
                addingDevice = _addingDevice;
                pendingAdd = _pendingAdd is not null && !_pendingAdd.Task.IsCompleted &&
                    attemptAddress is not null &&
                    string.Equals(_requestedBluetoothAddress, attemptAddress, StringComparison.OrdinalIgnoreCase);
                retryPendingAdd = pendingAdd && IsTransientPairingConnectionFailure(ex);
                if (!deliberateSwitch && !addingDevice && !pendingAdd && !string.IsNullOrEmpty(_activeDeviceId))
                    _signals.RemoveAll(signal => string.Equals(signal.DeviceId, _activeDeviceId,
                        StringComparison.OrdinalIgnoreCase));
                if (deliberateSwitch) _switchRequested = false;
                if (!deliberateSwitch && !addingDevice && !pendingAdd)
                {
                    _requestedBluetoothAddress = null;
                    if (attemptAddress is not null)
                    {
                        InvalidateAdvertisementLocked(attemptAddress);
                        failureCount = _reconnect.RecordFailure(attemptAddress,
                            global::Android.OS.SystemClock.ElapsedRealtimeNanos(), DateTimeOffset.UtcNow);
                        if (failureCount >= 3 || !IsTransientPairingConnectionFailure(ex))
                            _recoveryError = $"{ex.Message} Ponowne łączenie trwa.";
                    }
                }
                if (pendingAdd && !retryPendingAdd)
                {
                    failedAdd = _pendingAdd;
                    _pendingAdd = null;
                    _requestedBluetoothAddress = null;
                }
                CloseConnection();
            }
            if (pendingAdd)
                global::Android.Util.Log.Warn("PassMgr.Pairing",
                    $"gatt: stage={stage}; error={ex.GetType().Name}: {ex.Message}; retry={retryPendingAdd}");
            failedAdd?.TrySetException(ex);
            var logMessage =
                $"{DateTimeOffset.UtcNow:O} GATT attempt {ex.GetType().Name}: {ex.Message}; retryable add={retryPendingAdd}.";
            if (addingDevice || deliberateSwitch)
                global::Android.Util.Log.Info("PassMgr.BLE", logMessage);
            else
                global::Android.Util.Log.Warn("PassMgr.BLE", logMessage);
            if (addingDevice || connectionToken.IsCancellationRequested)
                return;
            if (deliberateSwitch)
                await Task.Delay(TimeSpan.FromMilliseconds(250), token);
            else if (retryPendingAdd)
            {
                ReportDeviceOperation("Nawiązywanie połączenia…");
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            else
            {
                SetWorkerStatus(token, failureCount is > 0 and < 3 && IsTransientPairingConnectionFailure(ex)
                    ? "Ponowne łączenie…"
                    : $"{ex.Message} Ponowienie po krótkiej przerwie.");
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
    }

    private static bool IsTransientPairingConnectionFailure(Exception exception) =>
        exception is TimeoutException ||
        exception.Message.StartsWith("Błąd GATT:", StringComparison.Ordinal) ||
        exception.Message.StartsWith("Połączenie BLE przerwane:", StringComparison.Ordinal) ||
        exception.Message.StartsWith("Nie udało się utworzyć połączenia GATT", StringComparison.Ordinal) ||
        exception.Message.StartsWith("Nie udało się wykryć usług GATT", StringComparison.Ordinal) ||
        exception.Message.StartsWith("Nie udało się uzgodnić MTU:", StringComparison.Ordinal) ||
        exception.Message.StartsWith("Nie udało się włączyć powiadomień BLE", StringComparison.Ordinal) ||
        exception.Message.StartsWith("Nie udało się zapisać subskrypcji BLE", StringComparison.Ordinal);

    private bool IsPendingAddAddress(string address)
    {
        lock (_sync) return _pendingAdd is not null &&
            string.Equals(_requestedBluetoothAddress, address, StringComparison.OrdinalIgnoreCase);
    }

    private async Task ScanForDevicesInternalAsync(TimeSpan duration, CancellationToken token, bool collectInitialScan = false)
    {
        var manager = (BluetoothManager?)_context.GetSystemService(Context.BluetoothService);
        var scanner = manager?.Adapter?.BluetoothLeScanner
            ?? throw new InvalidOperationException("Skaner BLE jest niedostępny.");
        await _scanLock.WaitAsync(token);
        try
        {
            ScanCallbacks callback;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_pairingResume is not null) return;
                if (collectInitialScan) _selector.BeginInitialScan(SelectionNow());
                if (_scanCallbacks is null)
                {
                    callback = new ScanCallbacks(this);
                    _scanner = scanner;
                    _scanCallbacks = callback;
                    var filters = new List<ScanFilter>
                    {
                        new ScanFilter.Builder()!.SetServiceUuid(new ParcelUuid(ServiceId))!.Build()!
                    };
                    try
                    {
                        scanner.StartScan(filters, new ScanSettings.Builder()!
                            .SetScanMode(global::Android.Bluetooth.LE.ScanMode.LowLatency)!.Build(), callback);
                    }
                    catch
                    {
                        _scanner = null;
                        _scanCallbacks = null;
                        throw;
                    }
                }
                callback = _scanCallbacks;
            }
            await Task.Delay(duration, token);
            if (callback.Error is not null)
            {
                lock (_sync)
                    if (ReferenceEquals(_scanCallbacks, callback)) StopScanLocked();
                throw callback.Error;
            }
        }
        finally { _scanLock.Release(); }
    }

    private void StopScanLocked()
    {
        var scanner = _scanner;
        var callback = _scanCallbacks;
        _scanner = null;
        _scanCallbacks = null;
        if (scanner is not null && callback is not null) scanner.StopScan(callback);
    }

    private void InvalidateAdvertisementLocked(string address)
    {
        _advertisements.Remove(address);
        _reconnect.MarkLost(address, global::Android.OS.SystemClock.ElapsedRealtimeNanos());
        var deviceId = _deviceSettings.Devices.FirstOrDefault(device =>
            string.Equals(device.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase))?.DeviceId;
        if (deviceId is not null)
        {
            _signals.RemoveAll(signal => string.Equals(signal.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            _selector.ForgetScan(deviceId);
        }
        _discoveredDevices = _discoveredDevices.Where(candidate =>
            !string.Equals(candidate.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private string? ResolveTargetAddress(BluetoothAdapter adapter, bool collectedInitialScan, out bool initialAutomaticSelection)
    {
        lock (_sync)
        {
            initialAutomaticSelection = false;
            if (_pinnedDevice is { } pinned)
                return CanAttemptConnection(pinned.Address) ? pinned.Address : null;
            if (_requestedBluetoothAddress is not null)
            {
                if (_pendingAdd is not null) return _requestedBluetoothAddress;
                if (!IsReconnectSuppressedAddressLocked(_requestedBluetoothAddress) &&
                    CanAttemptConnection(_requestedBluetoothAddress)) return _requestedBluetoothAddress;
                if (!_deviceSettings.AutomaticSelection) return null;
                _requestedBluetoothAddress = null;
                _switchRequested = false;
            }
            if (!_deviceSettings.AutomaticSelection)
            {
                var manualDevice = _deviceSettings.Devices.FirstOrDefault(device =>
                    string.Equals(device.DeviceId, _deviceSettings.ManualDeviceId, StringComparison.OrdinalIgnoreCase));
                if (manualDevice is not null &&
                    string.Equals(_suppressedReconnectDeviceId, manualDevice.DeviceId, StringComparison.OrdinalIgnoreCase))
                    return null;
                var manualAddress = manualDevice?.BluetoothAddress;
                return manualAddress is not null && CanAttemptConnection(manualAddress) ? manualAddress : null;
            }
            if (_deviceSettings.Devices.Count == 0)
            {
                var bonded = _discoveredDevices.Where(candidate =>
                {
                    try { return adapter.GetRemoteDevice(candidate.BluetoothAddress)?.BondState == Bond.Bonded; }
                    catch (ArgumentException) { return false; }
                }).Select(candidate => candidate.BluetoothAddress)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var legacyAddress = bonded.Length == 1 ? bonded[0] : null;
                return legacyAddress is not null && CanAttemptConnection(legacyAddress) ? legacyAddress : null;
            }
            if (!collectedInitialScan) return null;
            var targetId = _selector.ChooseInitial(EligibleDeviceIdsLocked(), SelectionNow());
            initialAutomaticSelection = targetId is not null;
            var automaticAddress = _deviceSettings.Devices.FirstOrDefault(device =>
                string.Equals(device.DeviceId, targetId, StringComparison.OrdinalIgnoreCase))
                ?.BluetoothAddress;
            return automaticAddress;
        }
    }

    private IEnumerable<string> EligibleDeviceIdsLocked() =>
        _deviceSettings.Devices.Where(device =>
                !string.Equals(_suppressedReconnectDeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase) &&
                CanAttemptConnection(device.BluetoothAddress))
            .Select(device => device.DeviceId);

    private bool IsReconnectSuppressedAddressLocked(string address)
    {
        var saved = _deviceSettings.Devices.FirstOrDefault(device =>
            string.Equals(device.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase));
        return saved is not null &&
            string.Equals(_suppressedReconnectDeviceId, saved.DeviceId, StringComparison.OrdinalIgnoreCase);
    }

    private bool CanAttemptConnection(string address) =>
        _reconnect.CanAttempt(address, _advertisements.GetValueOrDefault(address),
            global::Android.OS.SystemClock.ElapsedRealtimeNanos(), DateTimeOffset.UtcNow);

    private string RegisterAuthenticatedConnection(
        string deviceId,
        string address,
        BluetoothAdapter adapter,
        DongleProtocolVersions protocolVersions)
    {
        lock (_sync)
        {
            var saved = _deviceSettings.Devices.FirstOrDefault(device =>
                string.Equals(device.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase));
            if (saved is not null &&
                !string.Equals(saved.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Identyfikator protokołu nie pasuje do zapamiętanego urządzenia.");

            var explicitlyAdded = string.Equals(_requestedBluetoothAddress, address, StringComparison.OrdinalIgnoreCase) &&
                _pendingAdd is not null;
            if (saved is null)
            {
                if (!explicitlyAdded)
                {
                    var bondedCompatible = _discoveredDevices.Where(candidate =>
                    {
                        try { return adapter.GetRemoteDevice(candidate.BluetoothAddress)?.BondState == Bond.Bonded; }
                        catch (ArgumentException) { return false; }
                    }).Select(candidate => candidate.BluetoothAddress)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (bondedCompatible.Length != 1 || !string.Equals(bondedCompatible[0], address,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("To urządzenie nie zostało dodane ani uwierzytelnione w aplikacji.");

                    _deviceSettings = RssiDeviceSelector.MigrateSingleBondedDevice(
                        _deviceSettings, deviceId, address, true);
                }
                else
                {
                    var defaultName = $"Dongiel PassMgr {deviceId}";
                    _deviceSettings = _deviceSettings.AddAuthenticatedDevice(deviceId, address, defaultName);
                }
                SaveSettingsLocked();
                saved = _deviceSettings.Devices.First(item =>
                    string.Equals(item.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            }
            var updated = saved.WithVersions(protocolVersions);
            if (updated != saved)
            {
                _deviceSettings = _deviceSettings with
                {
                    Devices = _deviceSettings.Devices.Select(item => item == saved ? updated : item).ToArray()
                };
                SaveSettingsLocked();
                saved = updated;
            }

            var manualTarget = explicitlyAdded && !_deviceSettings.AutomaticSelection
                ? _deviceSettings.Devices.FirstOrDefault(item =>
                    string.Equals(item.DeviceId, _deviceSettings.ManualDeviceId, StringComparison.OrdinalIgnoreCase))
                : null;
            _discoveredDevices = _discoveredDevices.Where(candidate =>
                !string.Equals(candidate.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase)).ToArray();
            _activeDeviceId = deviceId;
            _activeRssi = _signals.Where(signal =>
                    string.Equals(signal.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(signal => signal.ObservedAt).Select(signal => (int?)signal.Rssi).FirstOrDefault();
            if (_pendingAdd is not null && string.Equals(_requestedBluetoothAddress, address, StringComparison.OrdinalIgnoreCase))
            {
                _pendingAdd.TrySetResult(true);
                _pendingAdd = null;
            }
            _requestedBluetoothAddress = manualTarget?.BluetoothAddress;
            _switchRequested = manualTarget is not null &&
                !string.Equals(manualTarget.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
            global::Android.Util.Log.Info("PassMgr.Pairing",
                $"{DateTimeOffset.UtcNow:O} Authenticated device {deviceId}; explicit add={explicitlyAdded}.");
            return saved.Name;
        }
    }

    private async Task MonitorConnectionAsync(BluetoothGatt gatt, GattCallbacks callbacks, CancellationToken token)
    {
        var nextRssiAt = DateTimeOffset.UtcNow;
        while (!token.IsCancellationRequested && !callbacks.Disconnected.Task.IsCompleted)
        {
            var wait = nextRssiAt - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
            var switchNow = false;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (_switchRequested && !_sending)
                {
                    RequestConnectionChangeLocked();
                    switchNow = true;
                }
                if (_sending)
                {
                    nextRssiAt = DateTimeOffset.UtcNow.AddMilliseconds(
                        RssiDeviceSelector.ActiveRssiIntervalMilliseconds);
                    continue;
                }
            }
            if (switchNow)
            {
                StateChanged?.Invoke(Status, false);
                DevicesChanged?.Invoke();
                return;
            }

            callbacks.Rssi = new TaskCompletionSource<(int Rssi, TimeSpan At)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rssiTask = gatt.ReadRemoteRssi() ? callbacks.Rssi.Task : null;
            if (rssiTask is null)
            {
                lock (_sync) _activeRssi = null;
                DevicesChanged?.Invoke();
            }
            nextRssiAt = DateTimeOffset.UtcNow.AddMilliseconds(RssiDeviceSelector.ActiveRssiIntervalMilliseconds);
            await ScanForDevicesInternalAsync(TimeSpan.FromMilliseconds(400), token);
            if (rssiTask is not null)
            {
                try
                {
                    var remaining = nextRssiAt - DateTimeOffset.UtcNow;
                    var timeout = remaining > TimeSpan.Zero
                        ? remaining : TimeSpan.FromMilliseconds(RssiDeviceSelector.ActiveRssiIntervalMilliseconds);
                    var (rssi, observedAt) = await rssiTask.WaitAsync(timeout, token);
                    var now = DateTimeOffset.UtcNow;
                    lock (_sync)
                    {
                        if (!ReferenceEquals(_callbacks, callbacks) || callbacks.Disconnected.Task.IsCompleted)
                            continue;
                        _activeRssi = rssi;
                        _selector.ObserveGatt(_activeDeviceId, rssi, observedAt);
                        _signals.Add(new HidDeviceSignal(_activeDeviceId, rssi, now));
                        _signals.RemoveAll(signal => now - signal.ObservedAt > TimeSpan.FromSeconds(10));
                    }
                    DevicesChanged?.Invoke();
                }
                catch (TimeoutException)
                {
                    lock (_sync) _activeRssi = null;
                    global::Android.Util.Log.Warn("PassMgr.BLE", "Timed out reading active dongle RSSI.");
                    DevicesChanged?.Invoke();
                }
                catch (InvalidOperationException ex)
                {
                    lock (_sync) _activeRssi = null;
                    global::Android.Util.Log.Warn("PassMgr.BLE", ex.Message);
                    DevicesChanged?.Invoke();
                }
            }

            switchNow = false;
            lock (_sync)
            {
                token.ThrowIfCancellationRequested();
                if (callbacks.Disconnected.Task.IsCompleted) return;
                if (_pinnedDevice is not null || _sending || _addingDevice || _pendingAdd is not null) continue;
                if (!_switchRequested && _deviceSettings.AutomaticSelection && _ready)
                {
                    var now = SelectionNow();
                    var nextId = _selector.ChooseConnected(_activeDeviceId, EligibleDeviceIdsLocked(), now);
                    if (!string.Equals(nextId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
                    {
                        var nextAddress = _deviceSettings.Devices.FirstOrDefault(device =>
                            string.Equals(device.DeviceId, nextId, StringComparison.OrdinalIgnoreCase))
                            ?.BluetoothAddress;
                        if (nextAddress is not null)
                        {
                            _requestedBluetoothAddress = nextAddress;
                            _switchRequested = true;
                            _automaticHandoffPending = true;
                            _selector.MarkAutomaticSwitch(now);
                        }
                    }
                }
                else if (!_switchRequested && !_deviceSettings.Devices.Any(device =>
                             string.Equals(device.DeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase)))
                {
                    _requestedBluetoothAddress = null;
                    _switchRequested = true;
                }

                if (_switchRequested && !_sending)
                {
                    RequestConnectionChangeLocked();
                    switchNow = true;
                }
            }
            if (switchNow)
            {
                StateChanged?.Invoke(Status, false);
                DevicesChanged?.Invoke();
                return;
            }
        }
    }

    private async Task<(string DeviceId, DongleProtocolVersions Versions)> ReadInfoAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command, GattCallbacks callback, CancellationToken token)
    {
        var id = NextRequestId();
        var info = await SendRequestAsync(gatt, command, callback, id,
            JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "info" }), token);
        using var document = JsonDocument.Parse(info);
        var root = document.RootElement;
        if (GetCode(root) != "info" ||
            !root.TryGetProperty("deviceId", out var deviceId) || deviceId.ValueKind != JsonValueKind.String ||
            deviceId.GetString() is not { Length: 12 } identifier || !identifier.All(Uri.IsHexDigit) ||
            !root.TryGetProperty("protocolVersion", out var protocol) || protocol.ValueKind != JsonValueKind.String ||
            protocol.GetString()?.StartsWith("1.", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("Błędna odpowiedź info od dongla.");

        _protocolExtensionMinor = Protocol.ReadExtensionMinor(root);
        var versions = DongleProtocolVersions.FromInfo(root);
        _maxCommandBytes = Math.Min(ReadInt(root, "maxCommandBytes", 480), 480);
        _maxAssembledCommandBytes = ReadInt(root, "maxAssembledCommandBytes",
            _protocolExtensionMinor >= 1 ? QuickActionRules.MaximumCommandBytes : _maxCommandBytes);
        _maxSequenceActions = Math.Min(ReadInt(root, "maxSequenceActions", QuickActionRules.MaximumSteps),
            QuickActionRules.MaximumSteps);
        _maxDelayMs = Math.Min(ReadInt(root, "maxDelayMs", 5000), 5000);
        _maxCustomTextBytes = Math.Min(ReadInt(root, "maxCustomTextBytes", QuickActionRules.MaximumTextBytes),
            QuickActionRules.MaximumTextBytes);
        _maxPasswordBytes = Math.Min(ReadInt(root, "maxPasswordBytes", 256), 256);
        _keyIntervalMs = ReadInt(root, "keyIntervalMs", 50);
        _supportsFragmentation = ReadBoolean(root, "supportsFragmentation");
        _operations = ReadStringSet(root, "operations");
        _supportsShortcuts = false;
        _supportsInlineText = false;
        _maxInlineTextBytes = QuickActionRules.MaximumTextBytes;
        _supportedKeys.Clear();
        _supportedModifiers.Clear();
        _fragmentationOperations = new HashSet<string>(_operations.Where(x =>
            x is "typeBegin" or "typeChunk" or "typeCommit"), StringComparer.Ordinal);
        var intervals = await Protocol.ReadKeyIntervalCapabilitiesAsync(
            operation => SendOptionalIntervalOperationAsync(gatt, command, callback, operation, token));
        lock (_sync)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_callbacks, callback) || callback.Disconnected.Task.IsCompleted)
                throw new InvalidOperationException("Sesja BLE uległa zmianie podczas negocjacji interwału.");
            _keyIntervalCapabilities = intervals;
        }
        if (_protocolExtensionMinor >= 2 && _operations.Contains("capabilities"))
        {
            var capabilities = await SendOperationAsync(gatt, command, callback, "capabilities", token);
            using var capsDocument = JsonDocument.Parse(capabilities);
            var caps = capsDocument.RootElement;
            if (GetCode(caps) != "capabilities") throw new InvalidOperationException("Nieprawidłowa odpowiedź capabilities.");
            _supportsShortcuts = ReadBoolean(caps, "supportsShortcuts");
            _supportsInlineText = ReadBoolean(caps, "supportsInlineText");
            _maxInlineTextBytes = ReadInt(caps, "maxInlineTextBytes", QuickActionRules.MaximumTextBytes);
            _fragmentationOperations = ReadStringSet(caps, "fragmentationOperations");
            _supportedKeys = ReadStringSet(caps, "supportedKeys");
            var macros = await Protocol.ReadMacroCapabilitiesAsync(_protocolExtensionMinor,
                operation => SendOperationAsync(gatt, command, callback, operation, token));
            callback.LedStatusConfigurable = macros.LedStatusConfigurable;
            callback.LedStatusSupported = macros.LedStatusConfigurable && macros.LedStatusSupported;
            versions = versions with
            {
                FirmwareVersion = macros.FirmwareVersion ?? versions.FirmwareVersion,
                CdcProtocolVersion = macros.CdcProtocolVersion ?? versions.CdcProtocolVersion
            };
            _supportedKeys.UnionWith(macros.Keys);
            _supportedModifiers.UnionWith(macros.Modifiers);
        }
        if (_protocolExtensionMinor >= 3)
        {
            try
            {
                var rx = await SendOperationAsync(gatt, command, callback, "rxCapabilities", token);
                using var rxDocument = JsonDocument.Parse(rx);
                var rxRoot = rxDocument.RootElement;
                if (GetCode(rxRoot) == "rxCapabilities" &&
                    ReadBoolean(rxRoot, "supportsUsbRx"))
                {
                    var operations = ReadStringSet(rxRoot, "operations");
                    _rxCapabilities = new RxCapabilities(
                        ReadInt(rxRoot, "maxMessageBytes", 32768),
                        ReadInt(rxRoot, "timeoutMs", 30000),
                        ReadInt(rxRoot, "minReadMtu", 138),
                        ReadInt(rxRoot, "attMtu", _mtu),
                        operations.ToArray());
                    _supportsUsbRx = operations.Contains("rxEnable") &&
                        operations.Contains("rxDisable") && operations.Contains("rxRead");
                }
            }
            catch
            {
                _supportsUsbRx = false;
                _rxCapabilities = null;
            }
        }
        global::Android.Util.Log.Info("PassMgr.BLE",
            $"Negotiated extension=1.{_protocolExtensionMinor}, keys={_supportedKeys.Count}, " +
            $"modifiers={_supportedModifiers.Count}, shortcuts={_supportsShortcuts}, " +
            $"inlineText={_supportsInlineText}, fragmentation={_supportsFragmentation}, maxBytes={_maxAssembledCommandBytes}");
        var restoreInterval = TextPreferences.GetInt("restore_" + identifier.ToUpperInvariant(), -1);
        if (restoreInterval >= 0)
        {
            if (intervals.Supports(restoreInterval) && _keyIntervalMs != restoreInterval)
                await SetTypingIntervalAsync(gatt, command, callback, restoreInterval, token);
            SavePendingInterval(identifier, null);
        }
        if (_protocolExtensionMinor >= 4 &&
            (versions.FirmwareVersion is null || versions.CdcProtocolVersion is null))
        {
            // Use the short pairing reply, not the already MTU-constrained info packet.
            using var optionalRead = CancellationTokenSource.CreateLinkedTokenSource(token);
            optionalRead.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var versionRequestId = NextRequestId();
                var response = await SendRequestAsync(gatt, command, callback, versionRequestId,
                    JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        v = 1, id = versionRequestId, op = "deviceSettingsGet", group = "pairing"
                    }), optionalRead.Token);
                using var pairing = JsonDocument.Parse(response);
                versions = versions.WithPairingInfo(pairing.RootElement);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is System.OperationCanceledException or TimeoutException or InvalidOperationException or JsonException)
            {
                global::Android.Util.Log.Debug("PassMgr.BLE", "Optional dongle version read unavailable.");
            }
        }

        return (identifier, versions);
    }

    private async Task WriteAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command, GattCallbacks callback,
        byte[] payload, CancellationToken token, CancellationToken startToken = default, bool foregroundOnly = false)
    {
        using var start = CancellationTokenSource.CreateLinkedTokenSource(token, startToken);
        await _writeLock.WaitAsync(start.Token);
        try
        {
            lock (_sync)
            {
                start.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_gatt, gatt) || !ReferenceEquals(_callbacks, callback))
                    throw new InvalidOperationException("Sesja BLE uległa zmianie.");
                if (foregroundOnly && _run is null)
                    throw new System.OperationCanceledException("Wysyłanie w tle jest niedostępne.");
                callback.Write = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                {
                    if (gatt.WriteCharacteristic(command, payload, (int)GattWriteType.Default) != (int)CurrentBluetoothStatusCodes.Success)
                        throw new InvalidOperationException("Nie udało się wysłać polecenia BLE.");
                }
                else
                {
                    command.WriteType = GattWriteType.Default;
                    command.SetValue(payload);
                    if (!gatt.WriteCharacteristic(command)) throw new InvalidOperationException("Nie udało się wysłać polecenia BLE.");
                }
            }
            await callback.Write.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        }
        finally { _writeLock.Release(); }
    }

    private uint NextRequestId()
    {
        lock (_sync)
        {
            var id = ++_nextId;
            if (id == 0) id = ++_nextId;
            return id;
        }
    }

    private TaskCompletionSource<string> RegisterReplyLocked(uint id)
    {
        if (id == 0 || _pendingReplies.ContainsKey(id))
            throw new InvalidOperationException("Identyfikator żądania BLE jest już aktywny.");
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingReplies.Add(id, reply);
        return reply;
    }

    private void UnregisterReplyLocked(uint id, TaskCompletionSource<string> reply)
    {
        if (_pendingReplies.TryGetValue(id, out var current) && ReferenceEquals(current, reply))
            _pendingReplies.Remove(id);
    }

    private void FailPendingRepliesLocked(Exception error)
    {
        foreach (var reply in _pendingReplies.Values)
            reply.TrySetException(error);
        _pendingReplies.Clear();
    }

    private async Task<string> SendOperationAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, string operation, CancellationToken token)
    {
        var id = NextRequestId();
        return await SendRequestAsync(gatt, command, callback, id,
            JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = operation }), token);
    }

    private async Task<string?> SendOptionalIntervalOperationAsync(BluetoothGatt gatt,
        BluetoothGattCharacteristic command, GattCallbacks callback, string operation, CancellationToken token)
    {
        var id = NextRequestId();
        TaskCompletionSource<string> reply;
        lock (_sync) reply = RegisterReplyLocked(id);
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = operation });
            await WriteAsync(gatt, command, callback, payload, token);
            try { return await reply.Task.WaitAsync(TimeSpan.FromSeconds(3), token); }
            catch (TimeoutException)
            {
                global::Android.Util.Log.Warn("PassMgr.BLE",
                    "No keyIntervalCapabilities response; using legacy interval limits.");
                return null;
            }
        }
        finally { lock (_sync) UnregisterReplyLocked(id, reply); }
    }

    public Task<RxCapabilities?> ReadRxCapabilitiesAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!_supportsUsbRx) return Task.FromResult<RxCapabilities?>(null);
            return Task.FromResult(_rxCapabilities);
        }
    }

    private (BluetoothGatt Gatt, BluetoothGattCharacteristic Command, GattCallbacks Callback) GetRxSession()
    {
        lock (_sync)
        {
            if (!_ready || _gatt is null || _command is null || _callbacks is null || !_supportsUsbRx)
                throw new InvalidOperationException("Kanał odbiorczy nie jest dostępny.");
            return (_gatt, _command, _callbacks);
        }
    }

    private (BluetoothGatt Gatt, BluetoothGattCharacteristic Command, GattCallbacks Callback)
        GetDeviceManagementSession(string deviceId, int minimumMtu)
    {
        lock (_sync)
        {
            if (!_ready || _gatt is null || _command is null || _callbacks is null ||
                !string.Equals(_activeDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Połączony dongiel uległ zmianie lub jest niedostępny.");
            if (!DeviceManagementProtocol.SupportsExtension(_protocolExtensionMinor))
                throw new NotSupportedException("Device Management wymaga rozszerzenia protokołu EXT 1.4 lub nowszego.");
            if (_mtu < minimumMtu)
                throw new InvalidOperationException($"Dongiel uzgodnił MTU {_mtu}; wymagane jest co najmniej {minimumMtu}.");
            return (_gatt, _command, _callbacks);
        }
    }

    private async Task<string> SendDeviceManagementRequestAsync(
        string deviceId,
        string operation,
        int minimumMtu,
        string? group,
        IReadOnlyDictionary<string, object>? settings,
        string? bondId,
        int? offset,
        CancellationToken cancellationToken)
    {
        var session = GetDeviceManagementSession(deviceId, minimumMtu);
        if (group == "led" && !session.Callback.LedStatusConfigurable)
            throw new NotSupportedException("Ustawienia LED nie są obsługiwane.");
        var id = NextRequestId();
        var request = new Dictionary<string, object>
        {
            ["v"] = 1,
            ["id"] = id,
            ["op"] = operation
        };
        if (group is not null) request["group"] = group;
        if (settings is not null) request["settings"] = settings;
        if (bondId is not null) request["bondId"] = bondId;
        if (offset is int pageOffset) request["offset"] = pageOffset;
        var payload = JsonSerializer.SerializeToUtf8Bytes(request);
        if (payload.Length > Math.Min(_maxCommandBytes, _mtu - 3))
            throw new InvalidOperationException("Polecenie Device Management przekracza limit bieżącego połączenia BLE.");

        return await SendRequestAsync(session.Gatt, session.Command, session.Callback,
            id, payload, cancellationToken);
    }

    public async Task<DeviceSettingsSnapshot> ReadDeviceSettingsAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        var session = GetDeviceManagementSession(deviceId, DeviceManagementProtocol.DeviceSettingsMinimumMtu);
        var settings = DeviceSettingsSnapshot.Empty;
        string[] groups = session.Callback.LedStatusConfigurable
            ? ["usb", "bootloader", "pairing", "led"]
            : ["usb", "bootloader", "pairing"];
        foreach (var group in groups)
        {
            var response = await SendDeviceManagementRequestAsync(
                deviceId, "deviceSettingsGet", DeviceManagementProtocol.DeviceSettingsMinimumMtu,
                group, null, null, null, cancellationToken);
            using var document = JsonDocument.Parse(response);
            settings = DeviceManagementProtocol.ReadSettingsGroup(settings, document.RootElement, group);
        }
        session.Callback.LedStatusSupported = settings.Led?.Supported == true;
        return settings;
    }

    public async Task IdentifyDongleAsync(string deviceId, CancellationToken cancellationToken)
    {
        var session = GetDeviceManagementSession(deviceId, DeviceManagementProtocol.DeviceSettingsMinimumMtu);
        if (!session.Callback.LedStatusSupported)
            throw new NotSupportedException("Najpierw zapisz włączenie statusu LED na tym donglu.");

        var id = NextRequestId();
        var response = await SendRequestAsync(session.Gatt, session.Command, session.Callback,
            id, JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "ledIdentify" }), cancellationToken);
        using var document = JsonDocument.Parse(response);
        if (GetCode(document.RootElement) != "led_identifying")
            throw new InvalidOperationException("Dongiel nie rozpoczął identyfikacji LED.");
    }

    public async Task SetAiShellLedAsync(string deviceId, bool active, CancellationToken cancellationToken)
    {
        (BluetoothGatt Gatt, BluetoothGattCharacteristic Command, GattCallbacks Callback) session;
        lock (_sync)
        {
            if (!_ready || _callbacks?.LedStatusSupported != true ||
                !string.Equals(deviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
                return;
            session = GetDeviceManagementSession(deviceId, DeviceManagementProtocol.DeviceSettingsMinimumMtu);
        }

        var id = NextRequestId();
        var response = await SendRequestAsync(session.Gatt, session.Command, session.Callback,
            id, JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "ledAiShell", active }), cancellationToken);
        using var document = JsonDocument.Parse(response);
        if (GetCode(document.RootElement) != "led_ai_shell")
            throw new InvalidOperationException("Dongiel nie potwierdził trybu LED AI Shell.");
    }

    public async Task<string> ReadCdcDiagnosticsSectionAsync(
        string deviceId, int section, CancellationToken cancellationToken)
    {
        var session = GetDeviceManagementSession(deviceId, 4);
        var id = NextRequestId();
        return await SendRequestAsync(session.Gatt, session.Command, session.Callback,
            id, CdcDiagnostics.Request(id, section), cancellationToken);
    }

    public async Task<IReadOnlyList<BondedBleDevice>> ReadBondedDevicesAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        return await DeviceManagementProtocol.ReadAllBondedDevicesAsync(async offset =>
            await SendDeviceManagementRequestAsync(
                deviceId, "bondedDevicesGet", DeviceManagementProtocol.BondManagementMinimumMtu,
                null, null, null, offset, cancellationToken));
    }

    public async Task<DeviceSettingsWriteResult> SetDeviceSettingsAsync(
        string deviceId,
        DeviceSettingsWrite change,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidSettingsChange(change))
            throw new ArgumentException("Nieprawidłowa grupa lub parametry Device Management.", nameof(change));

        var response = await SendDeviceManagementRequestAsync(
            deviceId, "deviceSettingsSet", DeviceManagementProtocol.DeviceSettingsMinimumMtu,
            change.Group, change.Values, null, null, cancellationToken);
        using var document = JsonDocument.Parse(response);
        var restartRequired = DeviceManagementProtocol.ReadRestartRequired(
            document.RootElement, "deviceSettingsUpdated", change.Group);
        return new DeviceSettingsWriteResult(restartRequired);
    }

    private static bool IsValidSettingsChange(DeviceSettingsWrite change)
    {
        var allowed = change.Group switch
        {
            "usb" => new[] { "usbVid", "usbPid" },
            "bootloader" => new[] { "remoteBootloaderEnabled" },
            "pairing" => new[] { "pairingLocked", "cdcDiagnosticsEnabled" },
            "led" => new[] { "ledEnabled", "ledBrightness" },
            _ => Array.Empty<string>()
        };
        if (change.Values.Count == 0 || change.Values.Keys.Any(key => !allowed.Contains(key, StringComparer.Ordinal)))
            return false;
        foreach (var value in change.Values)
        {
            if (value.Key is "usbVid" or "usbPid")
            {
                if (value.Value is not int id || id is < 1 or > 65534) return false;
            }
            else if (value.Key == "ledBrightness")
            {
                if (value.Value is not int brightness || brightness is < 1 or > 100) return false;
            }
            else if (value.Value is not bool)
                return false;
        }
        return true;
    }

    public async Task<BondRemovalResult> RemoveBondedDeviceAsync(
        string deviceId,
        string bondId,
        bool current,
        CancellationToken cancellationToken = default)
    {
        var session = GetDeviceManagementSession(deviceId, DeviceManagementProtocol.BondManagementMinimumMtu);
        if (string.IsNullOrWhiteSpace(bondId))
            throw new ArgumentException("Brak identyfikatora bondId.", nameof(bondId));
        if (current)
        {
            lock (_sync)
            {
                EnsureDeviceSelectionUnlocked();
                _suppressedReconnectDeviceId = deviceId;
            }
        }

        try
        {
            var response = await SendDeviceManagementRequestAsync(
                deviceId, "bondedDeviceRemove", DeviceManagementProtocol.BondManagementMinimumMtu,
                null, null, bondId, null, cancellationToken);
            using var document = JsonDocument.Parse(response);
            var result = DeviceManagementProtocol.ReadBondRemoval(document.RootElement);
            if (result.Disconnecting)
            {
                try { await session.Callback.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken); }
                catch (TimeoutException) { }
            }
            else if (current)
            {
                lock (_sync)
                    if (string.Equals(_suppressedReconnectDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                        _suppressedReconnectDeviceId = null;
            }
            return result;
        }
        catch (Exception) when (current && session.Callback.Disconnected.Task.IsCompleted)
        {
            return new BondRemovalResult(false, 0, true);
        }
        catch
        {
            if (current)
            {
                lock (_sync)
                    if (string.Equals(_suppressedReconnectDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
                        _suppressedReconnectDeviceId = null;
            }
            throw;
        }
    }

    public async Task<string> EnableUsbRxAsync(CancellationToken cancellationToken)
    {
        var session = GetRxSession();
        var result = await SendOperationAsync(session.Gatt, session.Command, session.Callback, "rxEnable", cancellationToken);
        using var document = JsonDocument.Parse(result);
        var root = document.RootElement;
        if (GetCode(root) != "rx_enabled")
            throw new InvalidOperationException("Nie udało się włączyć odbiornika: " +
                (root.TryGetProperty("code", out var code) ? code.GetString() : "błąd dongla") + ".");
        return result;
    }

    public async Task<string> DisableUsbRxAsync(CancellationToken cancellationToken)
    {
        var session = GetRxSession();
        var result = await SendOperationAsync(session.Gatt, session.Command, session.Callback, "rxDisable", cancellationToken);
        using var document = JsonDocument.Parse(result);
        if (GetCode(document.RootElement) != "rx_disabled")
            throw new InvalidOperationException("Nie udało się wyłączyć odbiornika.");
        return result;
    }

    public async Task<RxStatus> ReadUsbRxStatusAsync(CancellationToken cancellationToken)
    {
        var session = GetRxSession();
        var result = await SendOperationAsync(session.Gatt, session.Command, session.Callback, "rxStatus", cancellationToken);
        using var document = JsonDocument.Parse(result);
        var root = document.RootElement;
        if (GetCode(root) != "rx_status")
            throw new InvalidOperationException("Nieprawidłowy wynik rxStatus.");
        return new RxStatus(
            ReadBoolean(root, "enabled"),
            ReadBoolean(root, "receiving"),
            ReadBoolean(root, "pending"),
            root.TryGetProperty("transferId", out var tid) ? tid.GetUInt32() : null,
            root.TryGetProperty("receivedBytes", out var rb) ? rb.GetInt32() : null,
            root.TryGetProperty("totalBytes", out var tb) ? tb.GetInt32() : null,
            root.TryGetProperty("crc32", out var crc) ? crc.GetUInt32() : null);
    }

    public async Task<RxReadChunk> ReadUsbRxChunkAsync(uint transferId, int offset, CancellationToken cancellationToken)
    {
        var session = GetRxSession();
        var id = NextRequestId();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "rxRead", transferId, offset });
        var result = await SendRequestAsync(session.Gatt, session.Command, session.Callback, id, payload, cancellationToken);
        using var document = JsonDocument.Parse(result);
        var root = document.RootElement;
        if (GetCode(root) != "rx_chunk")
            throw new InvalidOperationException("Nie udało się odczytać fragmentu odbiornika.");
        var data = Convert.FromBase64String(root.GetProperty("data").GetString() ?? "");
        return new RxReadChunk(
            root.GetProperty("transferId").GetUInt32(),
            root.GetProperty("offset").GetInt32(),
            data,
            root.GetProperty("nextOffset").GetInt32(),
            root.TryGetProperty("eof", out var eof) && eof.ValueKind == JsonValueKind.True);
    }

    public async Task<string> CommitUsbRxAsync(uint transferId, int totalBytes, uint crc32, CancellationToken cancellationToken)
    {
        var session = GetRxSession();
        var id = NextRequestId();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "rxCommit", transferId, totalBytes, crc32 });
        var result = await SendRequestAsync(session.Gatt, session.Command, session.Callback, id, payload, cancellationToken);
        using var document = JsonDocument.Parse(result);
        if (GetCode(document.RootElement) != "rx_committed")
            throw new InvalidOperationException("Nie udało się zatwierdzić odebranej wiadomości.");
        return result;
    }

    public async Task<string> CancelUsbRxAsync(CancellationToken cancellationToken)
    {
        var session = GetRxSession();
        var result = await SendOperationAsync(session.Gatt, session.Command, session.Callback, "rxCancel", cancellationToken);
        using var document = JsonDocument.Parse(result);
        if (GetCode(document.RootElement) != "rx_cancelled")
            throw new InvalidOperationException("Nie udało się anulować transferu odbiornika.");
        return result;
    }

    private async Task<string> SendRequestAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, uint id, byte[] payload, CancellationToken token,
        CancellationToken startToken = default, bool foregroundOnly = false)
    {
        TaskCompletionSource<string> reply;
        lock (_sync)
        {
            reply = RegisterReplyLocked(id);
        }
        try
        {
            await WriteAsync(gatt, command, callback, payload, token, startToken, foregroundOnly);
            return await reply.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        }
        finally { lock (_sync) UnregisterReplyLocked(id, reply); }
    }

    private static string GetCode(JsonElement root)
    {
        var code = root.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        if (code is null) return "nieprawidłowa odpowiedź";
        return root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False
            ? "błąd: " + code : code;
    }

    private static int ReadInt(JsonElement root, string property, int fallback) =>
        root.TryGetProperty(property, out var value) && value.TryGetInt32(out var number) && number > 0
            ? number : fallback;

    private static bool ReadBoolean(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static HashSet<string> ReadStringSet(JsonElement root, string property)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } text)
                    result.Add(text);
        return result;
    }

    public string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps)
    {
        if (!IsConnected) return "Połącz dongiel, aby wykonać szybką akcję.";
        try
        {
            if (steps.Count is < 1 || steps.Count > _maxSequenceActions)
                return $"Dongiel obsługuje od 1 do {_maxSequenceActions} kroków.";
            var unsupportedDelay = steps.FirstOrDefault(s =>
                s.Type == QuickActionStepType.Delay && s.DelayMs > _maxDelayMs);
            if (unsupportedDelay is not null)
                return $"Opóźnienie przekracza limit {_maxDelayMs} ms zgłoszony przez dongiel.";
            if (_protocolExtensionMinor < 2 && steps.Any(s => s.Type == QuickActionStepType.Shortcut))
                return "Połączony dongiel nie obsługuje skrótów klawiszowych (wymagany protokół 1.2).";
            if (_protocolExtensionMinor < 2 && steps.Count(s => s.Type == QuickActionStepType.Text) > 1)
                return "Połączony dongiel obsługuje tylko jeden tekst w sekwencji.";
            if (_protocolExtensionMinor < 1 && steps.Any(s => s.Type is QuickActionStepType.Delay or QuickActionStepType.Text))
                return "Opóźnienia i tekst wymagają rozszerzenia protokołu 1.1.";
            if (_protocolExtensionMinor >= 2)
            {
                if (steps.Any(s => s.Type == QuickActionStepType.Shortcut) && !_supportsShortcuts)
                    return "Połączony dongiel nie zgłasza obsługi skrótów klawiszowych.";
                if (steps.Any(s => s.Type == QuickActionStepType.Text) && !_supportsInlineText)
                    return "Połączony dongiel nie zgłasza obsługi tekstu w sekwencji.";
                var oversizedText = steps.FirstOrDefault(s =>
                    s.Type == QuickActionStepType.Text && Encoding.ASCII.GetByteCount(s.Text) > _maxInlineTextBytes);
                if (oversizedText is not null)
                    return $"Tekst przekracza limit {_maxInlineTextBytes} bajtów zgłoszony przez dongiel.";
                var unsupportedKey = steps.FirstOrDefault(s =>
                    (s.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut) &&
                    !_supportedKeys.Contains(s.Key));
                if (unsupportedKey is not null)
                    return $"Połączony dongiel nie obsługuje klawisza {unsupportedKey.Key}.";
                var unsupportedModifier = steps.Where(s => s.Type == QuickActionStepType.Shortcut)
                    .SelectMany(s => s.Modifiers ?? Array.Empty<string>())
                    .FirstOrDefault(m => !_supportedModifiers.Contains(m));
                if (unsupportedModifier is not null)
                    return $"Połączony dongiel nie obsługuje modyfikatora {unsupportedModifier}.";
            }
            else
            {
                var legacyOversizedText = steps.FirstOrDefault(s =>
                    s.Type == QuickActionStepType.Text && Encoding.ASCII.GetByteCount(s.Text) > _maxCustomTextBytes);
                if (legacyOversizedText is not null)
                    return $"Tekst przekracza limit {_maxCustomTextBytes} bajtów zgłoszony przez dongiel.";
                var unsupportedKey = steps.FirstOrDefault(s =>
                    (s.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut) &&
                    s.Key is not ("TAB" or "ENTER"));
                if (unsupportedKey is not null)
                    return $"Dongiel nie udostępnia możliwości klawisza {unsupportedKey.Key}; wykonanie zablokowano.";
            }

            var test = Protocol.QuickActionCommand(1, steps, _protocolExtensionMinor);
            var maximumWrite = Math.Min(_maxCommandBytes, _mtu - 3);
            if (test.Length > maximumWrite &&
                (!_supportsFragmentation || !_fragmentationOperations.Contains("typeBegin") ||
                 !_fragmentationOperations.Contains("typeChunk") || !_fragmentationOperations.Contains("typeCommit")))
                return "Polecenie przekracza limit połączenia, a dongiel nie zgłasza obsługi fragmentacji.";
            if (test.Length > _maxAssembledCommandBytes)
                return "Polecenie przekracza limit rozmiaru sekwencji zgłoszony przez dongiel.";
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    public Task<string> TypeAsync(string username, string password, bool passwordOnly = false) =>
        TypeAsyncCore(username, password, passwordOnly, null);

    public Task<string> TypeForDeviceAsync(string username, string password, bool passwordOnly, string expectedDeviceId) =>
        TypeAsyncCore(username, password, passwordOnly, expectedDeviceId);

    private async Task<string> TypeAsyncCore(
        string username, string password, bool passwordOnly, string? expectedDeviceId)
    {
        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        CancellationToken foregroundToken;
        TaskCompletionSource<string> reply;
        uint id;
        byte[] payload;
        lock (_sync)
        {
            if (_run is null || _sending || _gatt is null || _command is null || !_ready ||
                expectedDeviceId is not null &&
                !string.Equals(expectedDeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Brak gotowego połączenia BLE albo trwa wysyłanie.");
            gatt = _gatt;
            command = _command;
            callback = _callbacks ?? throw new InvalidOperationException("Brak obsługi połączenia BLE.");
            foregroundToken = _run.Token;
            id = ++_nextId;
            if (id == 0) id = ++_nextId;
            payload = Protocol.TypeCommand(id, username, password, _mtu, passwordOnly);
            reply = RegisterReplyLocked(id);
            _selector.ResetAdvantage();
            _sending = true;
        }
        try
        {
            var globalDelay = GlobalTypingDelay;
            if (_keyIntervalMs != globalDelay)
                await SetTypingIntervalAsync(gatt, command, callback, globalDelay, foregroundToken);
            await WriteAsync(gatt, command, callback, payload, CancellationToken.None, foregroundToken, foregroundOnly: true);
            var code = await reply.Task.WaitAsync(TimeSpan.FromSeconds(30 + (username.Length + password.Length + 2) / 2.0));
            var resultCode = GetReplyCode(code);
            return resultCode == "completed" ? "Pisanie zakończone." : $"Dongiel odrzucił lub przerwał polecenie: {resultCode}.";
        }
        catch (TimeoutException)
        {
            lock (_sync) if (ReferenceEquals(_gatt, gatt)) CloseConnection();
            throw new InvalidOperationException("Brak potwierdzenia dongla. Wynik pisania jest nieznany; sprawdź komputer przed ponowieniem.");
        }
        finally
        {
            Array.Clear(payload);
            lock (_sync) { UnregisterReplyLocked(id, reply); _sending = false; }
        }
    }

    public Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps) =>
        TypeQuickActionCoreAsync(steps, null);

    public Task<string> TypeQuickActionForDeviceAsync(IReadOnlyList<QuickActionStep> steps, string expectedDeviceId) =>
        TypeQuickActionCoreAsync(steps, expectedDeviceId);

    private async Task<string> TypeQuickActionCoreAsync(
        IReadOnlyList<QuickActionStep> steps, string? expectedDeviceId)
    {
        var incompatibility = QuickActionCompatibilityError(steps);
        if (incompatibility is not null) throw new InvalidOperationException(incompatibility);

        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        CancellationToken foregroundToken;
        uint id;
        byte[] payload;
        var extension = _protocolExtensionMinor;
        lock (_sync)
        {
            if (_run is null || _sending || _gatt is null || _command is null || !_ready ||
                expectedDeviceId is not null &&
                !string.Equals(expectedDeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Dongiel jest niedostępny albo trwa inna sekwencja.");
            gatt = _gatt;
            command = _command;
            callback = _callbacks ?? throw new InvalidOperationException("Brak obsługi połączenia BLE.");
            foregroundToken = _run.Token;
            id = ++_nextId;
            if (id == 0) id = ++_nextId;
            payload = Protocol.QuickActionCommand(id, steps, extension);
            _selector.ResetAdvantage();
            _sending = true;
            _activeTypeId = id;
        }

        global::Android.Util.Log.Info("PassMgr.BLE",
            $"Quick action id={id}, steps={string.Join(",", steps.Select(s => s.Type))}, bytes={payload.Length}");
        try
        {
            var globalDelay = GlobalTypingDelay;
            if (_keyIntervalMs != globalDelay)
                await SetTypingIntervalAsync(gatt, command, callback, globalDelay, foregroundToken);
            var maxWrite = Math.Min(_maxCommandBytes, _mtu - 3);
            string response;
            if (payload.Length <= maxWrite)
            {
                response = await SendFinalTypeAsync(gatt, command, callback, id, payload, GetActionTimeout(steps), foregroundToken);
            }
            else
            {
                if (payload.Length > _maxAssembledCommandBytes)
                    throw new InvalidOperationException("Polecenie przekracza limit 8192 bajtów.");
                var begin = Protocol.TransferEnvelope(id, "typeBegin", totalBytes: payload.Length);
                var beginResponse = await SendRequestAsync(gatt, command, callback, id, begin, CancellationToken.None,
                    foregroundToken, foregroundOnly: true);
                if (GetReplyCode(beginResponse) != "upload_started")
                    throw new InvalidOperationException($"Dongiel odrzucił transfer sekwencji: {GetReplyCode(beginResponse)}.");

                var commandJson = Encoding.ASCII.GetString(payload);
                var offset = 0;
                while (offset < commandJson.Length)
                {
                    var chunkLength = Protocol.MaximumChunkLength(id, offset, commandJson, maxWrite);
                    var chunk = Protocol.TransferEnvelope(id, "typeChunk", offset: offset,
                        data: commandJson.Substring(offset, chunkLength));
                    var chunkResponse = await SendRequestAsync(gatt, command, callback, id, chunk, CancellationToken.None,
                        foregroundToken, foregroundOnly: true);
                    using var chunkDocument = JsonDocument.Parse(chunkResponse);
                    var chunkCode = GetCode(chunkDocument.RootElement);
                    if (chunkCode is "błąd: cancelled" or "cancelled")
                        throw new System.OperationCanceledException("Dongiel anulował szybką akcję.");
                    if (chunkCode != "chunk_received" ||
                        !chunkDocument.RootElement.TryGetProperty("receivedBytes", out var received) ||
                        !received.TryGetInt32(out var acknowledged) || acknowledged != offset + chunkLength)
                        throw new InvalidOperationException($"Dongiel nie potwierdził poprawnego fragmentu sekwencji: {chunkCode}.");
                    offset += chunkLength;
                }

                response = await SendFinalTypeAsync(gatt, command, callback, id,
                    Protocol.TransferEnvelope(id, "typeCommit"), GetActionTimeout(steps), foregroundToken);
            }
            var code = GetReplyCode(response);
            return code == "completed" ? "Szybka akcja zakończona." :
                code is "cancelled" or "błąd: cancelled" ? "Szybka akcja anulowana." :
                $"Dongiel odrzucił lub przerwał szybką akcję: {code}.";
        }
        catch (System.OperationCanceledException)
        {
                return "Szybka akcja anulowana.";
        }
        catch (TimeoutException)
        {
            lock (_sync) if (ReferenceEquals(_gatt, gatt)) CloseConnection();
            throw new InvalidOperationException("Brak potwierdzenia dongla. Wynik akcji jest nieznany; sprawdź komputer przed ponowieniem.");
        }
        finally
        {
            Array.Clear(payload);
            lock (_sync) { _activeTypeId = 0; _sending = false; }
        }
    }

    private async Task<string> SendFinalTypeAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, uint id, byte[] payload, TimeSpan timeout, CancellationToken foregroundToken)
    {
        TaskCompletionSource<string> reply;
        lock (_sync) reply = RegisterReplyLocked(id);
        try
        {
            await WriteAsync(gatt, command, callback, payload, CancellationToken.None, foregroundToken, foregroundOnly: true);
            return await reply.Task.WaitAsync(timeout);
        }
        finally { lock (_sync) UnregisterReplyLocked(id, reply); }
    }

    private static TimeSpan GetActionTimeout(IReadOnlyList<QuickActionStep> steps)
    {
        var delays = steps.Where(s => s.Type == QuickActionStepType.Delay).Sum(s => (long)s.DelayMs);
        var characters = steps.Where(s => s.Type == QuickActionStepType.Text).Sum(s => (long)s.Text.Length);
        var hidActions = steps.Count(s => s.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut) + characters;
        return TimeSpan.FromMilliseconds(30_000 + delays + hidActions * 500L);
    }

    private static string GetReplyCode(string reply)
    {
        using var document = JsonDocument.Parse(reply);
        return GetCode(document.RootElement);
    }

    public string TextShortcutHelp
    {
        get
        {
            lock (_sync)
            {
                if (!_ready) return "Połącz dongiel, aby sprawdzić obsługiwane klawisze.";
                var keys = _protocolExtensionMinor >= 2 ? _supportedKeys.OrderBy(k => k, StringComparer.Ordinal) :
                    new[] { "ENTER", "TAB" }.AsEnumerable();
                var description = "Klawisze dongla: " + string.Join(", ", keys) + ".";
                if (_protocolExtensionMinor >= 2 && _supportsShortcuts)
                    description += "\nModyfikatory: " + string.Join(", ", _supportedModifiers.OrderBy(m => m, StringComparer.Ordinal)) + ".";
                else description += "\nTen dongiel nie zgłasza obsługi kombinacji.";
                if (_protocolExtensionMinor >= 1)
                    description += $"\nDELAY: 1–{_maxDelayMs} ms.";
                else description += "\nTen dongiel nie obsługuje DELAY.";
                return description;
            }
        }
    }

    public async Task SendTextAsync(ParsedTextTransfer text, int intervalMs, string expectedDeviceId,
        IProgress<int> progress, CancellationToken cancellationToken)
    {
        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        int previousInterval;
        int extension;
        int maxTextBytes;
        int maxActions;
        int maxBytes;
        TextTransferCapabilities capabilities;
        lock (_sync)
        {
            if (_run is null || _sending || _gatt is null || _command is null || !_ready ||
                !string.Equals(expectedDeviceId, _activeDeviceId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Dongiel jest niedostępny albo trwa inna sekwencja.");
            if (!_keyIntervalCapabilities.Supports(intervalMs) || intervalMs > 50 || intervalMs % 5 != 0)
                throw new ArgumentException($"Dongiel obsługuje opóźnienie od {_keyIntervalCapabilities.MinimumMs} " +
                    $"do {_keyIntervalCapabilities.MaximumMs} ms; suwak używa wartości 5–50 ms co 5 ms.");
            if (!_operations.Contains("setConfig"))
                throw new InvalidOperationException("Dongiel nie obsługuje regulacji opóźnienia.");
            extension = _protocolExtensionMinor;
            maxTextBytes = extension >= 1 ? _maxCustomTextBytes : _maxPasswordBytes;
            maxActions = _maxSequenceActions;
            maxBytes = Math.Min(_maxAssembledCommandBytes, Math.Min(_maxCommandBytes, _mtu - 3));
            var keys = extension >= 2
                ? new HashSet<string>(_supportedKeys, StringComparer.Ordinal)
                : new HashSet<string>(new[] { "ENTER", "TAB" }, StringComparer.Ordinal);
            capabilities = new TextTransferCapabilities(extension, maxTextBytes, maxActions, maxBytes, keys,
                new HashSet<string>(_supportedModifiers, StringComparer.Ordinal), _supportsShortcuts, _maxDelayMs)
            {
                // In MAX the dongle checks STOP between key actions, so avoid
                // a full BLE write/ACK round trip for every 20 characters.
                MaxKeysPerChunk = intervalMs == 0 && _operations.Contains("cancel")
                    ? QuickActionRules.MaximumTextBytes : TextTransfer.MaximumKeysPerChunk
            };
            gatt = _gatt;
            command = _command;
            callback = _callbacks ?? throw new InvalidOperationException("Brak obsługi połączenia BLE.");
            previousInterval = _keyIntervalCapabilities.Supports(_keyIntervalMs)
                ? _keyIntervalMs : _keyIntervalCapabilities.DefaultMs;
            _selector.ResetAdvantage();
            _sending = true;
        }

        TimeoutException? replyTimeout = null;
        try
        {
            var chunks = await Task.Run(() => TextTransfer.Prepare(text, capabilities, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await TextTransfer.WithTemporaryIntervalAsync(previousInterval != intervalMs,
                async () =>
                {
                    SavePendingInterval(expectedDeviceId, previousInterval);
                    await SetTypingIntervalAsync(gatt, command, callback, intervalMs);
                },
                async () =>
                {
                    var firstChunk = true;
                    var previousWasDelay = false;
                    await TextTransfer.SendAsync(chunks, async chunk =>
                    {
                        if (!firstChunk && !previousWasDelay && intervalMs > 0)
                            await Task.Delay(intervalMs, cancellationToken);
                        firstChunk = false;
                        previousWasDelay = chunk.Steps.Count == 1 && chunk.Steps[0].Type == QuickActionStepType.Delay;
                        cancellationToken.ThrowIfCancellationRequested();
                        var id = NextRequestId();
                        var payload = Protocol.TextCommand(id, chunk.Steps, extension);
                        TaskCompletionSource<string> reply;
                        lock (_sync) { reply = RegisterReplyLocked(id); _activeTypeId = id; }
                        try
                        {
                            await WriteAsync(gatt, command, callback, payload, CancellationToken.None, cancellationToken, foregroundOnly: true);
                            string response;
                            try
                            {
                                response = await TextTransfer.WaitForReplyAsync(reply.Task,
                                    _operations.Contains("cancel") ? CancelTypingAsync : null,
                                    TimeSpan.FromSeconds(30), cancellationToken);
                            }
                            catch (TimeoutException ex)
                            {
                                replyTimeout = ex;
                                throw;
                            }
                            var code = GetReplyCode(response);
                            if (code is "cancelled" or "błąd: cancelled")
                                throw new System.OperationCanceledException(cancellationToken);
                            if (code != "completed")
                                throw new InvalidOperationException($"Dongiel przerwał wpisywanie: {code}.");
                        }
                        finally
                        {
                            Array.Clear(payload);
                            lock (_sync) { UnregisterReplyLocked(id, reply); _activeTypeId = 0; }
                        }
                    }, progress, cancellationToken);
                },
                async () =>
                {
                    if (!callback.Disconnected.Task.IsCompleted)
                    {
                        try
                        {
                            await SetTypingIntervalAsync(gatt, command, callback, previousInterval);
                            SavePendingInterval(expectedDeviceId, null);
                        }
                        catch (Exception ex) when (replyTimeout is not null)
                        {
                            throw new InvalidOperationException(replyTimeout.Message +
                                " Nie udało się przywrócić opóźnienia dongla: " + ex.Message,
                                new System.AggregateException(replyTimeout, ex));
                        }
                    }
                });
        }
        finally { lock (_sync) { _activeTypeId = 0; _sending = false; } }
    }

    private async Task SetTypingIntervalAsync(BluetoothGatt gatt, BluetoothGattCharacteristic command,
        GattCallbacks callback, int interval, CancellationToken token = default)
    {
        var id = NextRequestId();
        var reply = await SendRequestAsync(gatt, command, callback, id,
            JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id, op = "setConfig", keyIntervalMs = interval }),
            token);
        var code = GetReplyCode(reply);
        if (code != "config_updated") throw new InvalidOperationException($"Nie udało się ustawić opóźnienia: {code}.");
        _keyIntervalMs = interval;
    }

    public Task CancelTypingAsync() => CancelTypingAsync(CancellationToken.None);

    private async Task CancelTypingAsync(CancellationToken cancellationToken)
    {
        BluetoothGatt gatt;
        BluetoothGattCharacteristic command;
        GattCallbacks callback;
        uint cancelId;
        lock (_sync)
        {
            if (!_sending || _activeTypeId == 0 || _gatt is null || _command is null || _callbacks is null)
                throw new InvalidOperationException("Nie ma aktywnej szybkiej akcji do anulowania.");
            gatt = _gatt;
            command = _command;
            callback = _callbacks;
            cancelId = ++_nextId;
            if (cancelId == 0) cancelId = ++_nextId;
        }
        await WriteAsync(gatt, command, callback, Protocol.TransferEnvelope(cancelId, "cancel"), cancellationToken);
    }

    private void HandleEvent(GattCallbacks callbacks, byte[] value)
    {
        try
        {
            using var json = JsonDocument.Parse(value);
            var root = json.RootElement;
            if (root.TryGetProperty("type", out var eventType) &&
                eventType.ValueKind == JsonValueKind.String)
            {
                var type = eventType.GetString();
                if (type is "rxReceiving" or "rxReady" or "rxError")
                {
                    uint? transferId = root.TryGetProperty("transferId", out var tid) ? tid.GetUInt32() : null;
                    int? totalBytes = root.TryGetProperty("totalBytes", out var tb) ? tb.GetInt32() : null;
                    uint? crc32 = root.TryGetProperty("crc32", out var crc) ? crc.GetUInt32() : null;
                    string? rxCode = root.TryGetProperty("code", out var eventCode) ? eventCode.GetString() : null;
                    RxEventReceived?.Invoke(new RxEvent(type, transferId, totalBytes, crc32, rxCode));
                    return;
                }
            }
            if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1 ||
                !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetUInt32(out var requestId) ||
                !root.TryGetProperty("code", out var codeValue) || codeValue.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("ok", out var ok) || (ok.ValueKind != JsonValueKind.True && ok.ValueKind != JsonValueKind.False)) return;
            var code = codeValue.GetString();
            global::Android.Util.Log.Info("PassMgr.BLE",
                $"Reply id={requestId}, ok={ok.ValueKind == JsonValueKind.True}, code={code}");
            if (code is null || (ok.ValueKind == JsonValueKind.True && code == "accepted")) return;
            lock (_sync)
                if (ReferenceEquals(_callbacks, callbacks) &&
                    _pendingReplies.TryGetValue(requestId, out var reply))
                    reply.TrySetResult(root.GetRawText());
        }
        catch (JsonException)
        {
            lock (_sync)
                if (ReferenceEquals(_callbacks, callbacks))
                    FailPendingRepliesLocked(new InvalidOperationException(
                        "Nieprawidłowa odpowiedź dongla; wynik operacji może być nieznany."));
        }
    }

    private sealed class BondStateReceiver : BroadcastReceiver
    {
        private readonly string _bluetoothAddress;
        private readonly SemaphoreSlim _changed = new(0, 100);
        private readonly object _stateSync = new();
        private bool _sawBonding;

        public BondStateReceiver(string bluetoothAddress) => _bluetoothAddress = bluetoothAddress;

        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action != BluetoothDevice.ActionBondStateChanged)
                return;
            var device = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableExtra(BluetoothDevice.ExtraDevice,
                    Java.Lang.Class.FromType(typeof(BluetoothDevice))) as BluetoothDevice
                : intent.GetParcelableExtra(BluetoothDevice.ExtraDevice) as BluetoothDevice;
            if (device is null ||
                !string.Equals(device.Address, _bluetoothAddress, StringComparison.OrdinalIgnoreCase))
                return;

            var rawState = intent.GetIntExtra(BluetoothDevice.ExtraBondState, -1);
            if (rawState < 0) return;
            var state = (Bond)rawState;
            var previous = intent.GetIntExtra(BluetoothDevice.ExtraPreviousBondState, -1);
            lock (_stateSync)
                if (state == Bond.Bonding || previous == (int)Bond.Bonding)
                    _sawBonding = true;
            // Some Android versions include a native reason; it is diagnostic only.
            var reason = intent.GetIntExtra("android.bluetooth.device.extra.REASON", -1);
            PairingLog($"bond: Android broadcast previous={previous}, state={state}, reason={reason}");
            try { _changed.Release(); }
            catch (SemaphoreFullException) { }
        }

        public Task WaitForChangeAsync(TimeSpan timeout, CancellationToken token) =>
            _changed.WaitAsync(timeout, token);

        public bool HasSeenBonding
        {
            get { lock (_stateSync) return _sawBonding; }
        }

        public void DisposeSignal() => _changed.Dispose();
    }

    private sealed class ScanCallbacks : ScanCallback
    {
        private readonly BleService _owner;
        public Exception? Error { get; private set; }
        public ScanCallbacks(BleService owner) => _owner = owner;
        public override void OnScanResult(ScanCallbackType callbackType, ScanResult? result)
        {
            _owner.RecordScanResult(this, result);
        }
        public override void OnScanFailed(ScanFailure errorCode) =>
            Error = new InvalidOperationException($"Błąd skanowania BLE: {errorCode}.");
    }

    private sealed class GattCallbacks : BluetoothGattCallback
    {
        private readonly BleService _owner;
        private BlePendingConnectionClose? _pendingClose;
        private readonly TaskCompletionSource<bool> _pendingCloseCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public BluetoothGatt? Gatt { get; set; }
        public bool LedStatusConfigurable { get; set; }
        public volatile bool LedStatusSupported;
        public Exception? DisconnectionError { get; private set; }
        public TaskCompletionSource<bool> Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Services { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Mtu { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<(int Rssi, TimeSpan At)> Rssi { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Descriptor { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Write { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public GattCallbacks(BleService owner) => _owner = owner;
        public void ClosePendingConnection(BluetoothGatt gatt)
        {
            // Keep the callback registered until Android resolves a connection canceled mid-flight.
            _pendingClose = new BlePendingConnectionClose(gatt.Disconnect, gatt.Close);
            _pendingClose.Start();
            _ = FinishPendingCloseAsync();
        }

        private async Task FinishPendingCloseAsync()
        {
            try
            {
                var timeout = Task.Delay(TimeSpan.FromSeconds(20));
                if (await Task.WhenAny(_pendingCloseCompleted.Task, timeout) == timeout)
                {
                    lock (_owner._sync)
                    {
                        if (!_pendingCloseCompleted.Task.IsCompleted)
                        {
                            _pendingClose?.OnTimeout();
                            global::Android.Util.Log.Warn("PassMgr.BLE", "Canceled GATT connection cleanup timed out.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("PassMgr.BLE", $"Canceled GATT connection cleanup failed: {ex.GetType().Name}.");
            }
        }

        private static void Complete(TaskCompletionSource<bool> task, GattStatus status) {
            if (status == GattStatus.Success) task.TrySetResult(true);
            else task.TrySetException(new InvalidOperationException($"Błąd GATT: {status}."));
        }
        public override void OnConnectionStateChange(BluetoothGatt? gatt, GattStatus status, ProfileState newState)
        {
            bool pairingInProgress;
            lock (_owner._sync)
            {
                if (_pendingClose is not null)
                {
                    if (Gatt is not null && gatt is not null && !ReferenceEquals(Gatt, gatt)) return;
                    if (status == GattStatus.Success && newState == ProfileState.Connected)
                        _pendingClose.OnConnected();
                    else if (newState == ProfileState.Disconnected || status != GattStatus.Success)
                    {
                        _pendingClose.OnDisconnected();
                        _pendingCloseCompleted.TrySetResult(true);
                    }
                    return;
                }
                if (!ReferenceEquals(_owner._callbacks, this) ||
                    Gatt is not null && gatt is not null && !ReferenceEquals(Gatt, gatt))
                    return;
                global::Android.Util.Log.Info("PassMgr.BLE",
                    $"{DateTimeOffset.UtcNow:O} GATT connection state={newState}, status={status} ({(int)status}).");
                if (status == GattStatus.Success && newState == ProfileState.Connected)
                {
                    Connected.TrySetResult(true);
                    return;
                }
                if (newState != ProfileState.Disconnected && status == GattStatus.Success) return;
                var error = new InvalidOperationException($"Połączenie BLE przerwane: {(int)status} ({status}).");
                Connected.TrySetException(error);
                Services.TrySetException(error);
                Mtu.TrySetException(error);
                Descriptor.TrySetException(error);
                Write.TrySetException(error);
                Rssi.TrySetException(error);
                DisconnectionError = error;
                if (!_owner._switchRequested && gatt?.Device?.Address is { } address)
                    _owner.InvalidateAdvertisementLocked(address);
                _owner._ready = false;
                _owner._keyIntervalCapabilities = KeyIntervalCapabilities.Legacy;
                _owner._protocolVersions = null;
                _owner.IsConnected = false;
                _owner.Status = "Ponowne łączenie…";
                pairingInProgress = _owner._addingDevice;
                _owner.FailPendingRepliesLocked(new InvalidOperationException("Połączenie przerwane; wynik operacji może być nieznany."));
                Disconnected.TrySetResult(true);
            }
            if (!pairingInProgress) _owner.StateChanged?.Invoke("Ponowne łączenie…", false);
            _owner.DevicesChanged?.Invoke();
        }
        public override void OnServicesDiscovered(BluetoothGatt? gatt, GattStatus status)
        {
            global::Android.Util.Log.Info("PassMgr.BLE",
                $"{DateTimeOffset.UtcNow:O} GATT service discovery status={status}.");
            Complete(Services, status);
        }
        public override void OnMtuChanged(BluetoothGatt? gatt, int mtu, GattStatus status)
        {
            if (status == GattStatus.Success) Mtu.TrySetResult(mtu);
            else Mtu.TrySetException(new InvalidOperationException($"Nie udało się uzgodnić MTU: {status}."));
        }
        public override void OnReadRemoteRssi(BluetoothGatt? gatt, int rssi, GattStatus status)
        {
            if (status == GattStatus.Success) Rssi.TrySetResult((rssi, SelectionNow()));
            else Rssi.TrySetException(new InvalidOperationException($"Nie udało się odczytać RSSI: {status}."));
        }
        public override void OnDescriptorWrite(BluetoothGatt? gatt, BluetoothGattDescriptor? descriptor, GattStatus status) => Complete(Descriptor, status);
        public override void OnCharacteristicWrite(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, GattStatus status) => Complete(Write, status);
        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(33) && ReferenceEquals(_owner._callbacks, this) &&
                characteristic?.Uuid?.Equals(EventsId) == true && characteristic.GetValue() is { } bytes)
                _owner.HandleEvent(this, bytes);
        }
        public override void OnCharacteristicChanged(BluetoothGatt gatt, BluetoothGattCharacteristic characteristic, byte[] value)
        {
            if (ReferenceEquals(_owner._callbacks, this) && characteristic.Uuid?.Equals(EventsId) == true)
                _owner.HandleEvent(this, value);
        }
    }
}
