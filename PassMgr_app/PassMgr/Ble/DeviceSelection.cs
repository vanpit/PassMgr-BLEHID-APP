using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace PassMgr.Ble;

public sealed record SavedHidDevice(string DeviceId, string BluetoothAddress, string Name)
{
    public string? ProtocolVersion { get; init; }
    public string? ProtocolExtensionVersion { get; init; }
    public string? FirmwareVersion { get; init; }
    public string? CdcProtocolVersion { get; init; }

    public DongleProtocolVersions LastKnownVersions =>
        new(ProtocolVersion, ProtocolExtensionVersion, FirmwareVersion, CdcProtocolVersion);

    public SavedHidDevice WithVersions(DongleProtocolVersions reported) => this with
    {
        ProtocolVersion = reported.ProtocolVersion ?? ProtocolVersion,
        ProtocolExtensionVersion = reported.ExtensionVersion ?? ProtocolExtensionVersion,
        FirmwareVersion = reported.FirmwareVersion ?? FirmwareVersion,
        CdcProtocolVersion = reported.CdcProtocolVersion ?? CdcProtocolVersion
    };
}

public sealed record HidDeviceSignal(string DeviceId, int Rssi, DateTimeOffset ObservedAt);

public sealed record DongleProtocolVersions(
    string? ProtocolVersion = null, string? ExtensionVersion = null,
    string? FirmwareVersion = null, string? CdcProtocolVersion = null)
{
    public static DongleProtocolVersions FromInfo(JsonElement info) =>
        new(ReadVersion(info, "protocolVersion"), ReadVersion(info, "protocolExtensionVersion"),
            ReadVersion(info, "firmwareVersion"), ReadVersion(info, "cdcProtocolVersion"));

    public DongleProtocolVersions WithPairingInfo(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !response.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String ||
            code.GetString() != "deviceSettings" ||
            !response.TryGetProperty("group", out var group) || group.ValueKind != JsonValueKind.String ||
            group.GetString() != "pairing")
            return this;

        return this with
        {
            FirmwareVersion = ReadVersion(response, "firmwareVersion") ?? FirmwareVersion,
            CdcProtocolVersion = ReadVersion(response, "cdcProtocolVersion") ?? CdcProtocolVersion
        };
    }

    private static string? ReadVersion(JsonElement response, string name)
    {
        if (!response.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String)
            return null;
        var version = item.GetString()?.Trim();
        return version is { Length: > 0 and <= 48 } && char.IsAsciiDigit(version[0]) &&
            version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-') ? version : null;
    }

    public string Display =>
        $"FW {FirmwareVersion ?? "—"} · Proto {ProtocolVersion ?? "—"} · Ext {ExtensionVersion ?? "—"} · CDC {CdcProtocolVersion ?? "—"}";
}

public sealed record HidDeviceStatus(
    string DeviceId,
    string Name,
    int? Rssi,
    bool Available,
    bool Active)
{
    public DongleProtocolVersions? ProtocolVersions { get; init; }
    public bool Authenticated { get; init; }
    public DongleProtocolVersions? LastKnownVersions { get; init; }
    public string? ProtocolDisplay => (LastKnownVersions ?? ProtocolVersions)?.Display;
    public string SavedVersionsDisplay => (LastKnownVersions ?? ProtocolVersions ?? new()).Display;
    public bool CanOpenDeviceSettings => Active && Authenticated && ProtocolVersions is not null &&
        DeviceManagementProtocol.SupportsExtension(Protocol.ReadExtensionMinor(ProtocolVersions.ExtensionVersion));
    public string DeviceSettingsToolTip => ProtocolVersions is not null &&
        !DeviceManagementProtocol.SupportsExtension(Protocol.ReadExtensionMinor(ProtocolVersions.ExtensionVersion))
        ? "Device Management wymaga EXT 1.4 lub nowszego."
        : CanOpenDeviceSettings
            ? "Ustawienia dongla"
            : "Połącz się i uwierzytelnij ten dongiel, aby otworzyć ustawienia.";
    public int SignalStrength => Rssi is null ? 0 : Math.Clamp(Rssi.Value + 100, 0, 70) * 100 / 70;
    public string RssiDisplay => Rssi is int rssi ? $"{rssi} dBm" : Available ? "RSSI: —" : "Poza zasięgiem";
    public bool CanSelect => Available && !Active;
}

public sealed record HidDeviceCandidate(string BluetoothAddress, string Name, int Rssi, DateTimeOffset LastSeen);

public sealed class BleReconnectTracker
{
    private sealed record State(long LostAtNanos, DateTimeOffset RetryAfter, int Failures);
    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);

    public void MarkLost(string address, long elapsedRealtimeNanos)
    {
        _states.TryGetValue(address, out var state);
        _states[address] = new State(elapsedRealtimeNanos, state?.RetryAfter ?? default, state?.Failures ?? 0);
    }

    public int RecordFailure(string address, long elapsedRealtimeNanos, DateTimeOffset now)
    {
        _states.TryGetValue(address, out var state);
        var failures = Math.Min((state?.Failures ?? 0) + 1, 4);
        var delay = Math.Min(5 * (1 << (failures - 1)), 30);
        _states[address] = new State(elapsedRealtimeNanos, now.AddSeconds(delay), failures);
        return failures;
    }

    public bool IsFreshAdvertisement(string address, long timestampNanos) =>
        !_states.TryGetValue(address, out var state) || timestampNanos > state.LostAtNanos;

    public bool CanAttempt(string address, long advertisementNanos, long elapsedRealtimeNanos, DateTimeOffset now) =>
        advertisementNanos > 0 && elapsedRealtimeNanos >= advertisementNanos &&
        elapsedRealtimeNanos - advertisementNanos <= 5_000_000_000L &&
        IsFreshAdvertisement(address, advertisementNanos) &&
        (!_states.TryGetValue(address, out var state) || now >= state.RetryAfter);

    public void Reset(string address) => _states.Remove(address);
}

public sealed record DeviceManagerSettings(
    IReadOnlyList<SavedHidDevice> Devices,
    bool AutomaticSelection,
    string? ManualDeviceId)
{
    public static DeviceManagerSettings Empty { get; } =
        new(Array.Empty<SavedHidDevice>(), true, null);

    public static DeviceManagerSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        var settings = JsonSerializer.Deserialize<DeviceManagerSettings>(json)
            ?? throw new InvalidOperationException("Nieprawidłowa konfiguracja urządzeń HID.");
        if (settings.Devices is null || settings.ManualDeviceId is not null &&
            !settings.Devices.Any(device =>
                string.Equals(device.DeviceId, settings.ManualDeviceId, StringComparison.OrdinalIgnoreCase)) ||
            settings.Devices.Any(device =>
                device is null ||
                device.DeviceId.Length != 12 || !device.DeviceId.All(Uri.IsHexDigit) ||
                string.IsNullOrWhiteSpace(device.BluetoothAddress) ||
                string.IsNullOrWhiteSpace(device.Name) || device.Name.Length > 40) ||
            settings.Devices.Select(device => device.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != settings.Devices.Count ||
            settings.Devices.Select(device => device.BluetoothAddress)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != settings.Devices.Count)
            throw new InvalidOperationException("Konfiguracja zawiera nieprawidłowe lub powtórzone urządzenie HID.");
        return settings;
    }

    public string Serialize() => JsonSerializer.Serialize(this);

    public DeviceManagerSettings AddAuthenticatedDevice(string deviceId, string bluetoothAddress, string name)
    {
        if (deviceId.Length != 12 || !deviceId.All(Uri.IsHexDigit))
            throw new ArgumentException("Nieprawidłowy identyfikator dongla.", nameof(deviceId));
        if (string.IsNullOrWhiteSpace(bluetoothAddress) || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 40)
            throw new ArgumentException("Brak prawidłowych danych zapamiętanego urządzenia.");
        if (Devices.Any(device =>
                string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(device.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("To urządzenie jest już zapamiętane.");
        return this with { Devices = Devices.Append(new SavedHidDevice(deviceId, bluetoothAddress, name.Trim())).ToArray() };
    }

    public DeviceManagerSettings Rename(string deviceId, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 40)
            throw new ArgumentException("Nazwa musi zawierać od 1 do 40 znaków.", nameof(name));
        if (!Devices.Any(device => string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Nie znaleziono zapamiętanego urządzenia.");
        return this with
        {
            Devices = Devices.Select(device =>
                string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                    ? device with { Name = name.Trim() } : device).ToArray()
        };
    }

    public DeviceManagerSettings Remove(string deviceId)
    {
        if (!Devices.Any(device => string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Nie znaleziono zapamiętanego urządzenia.");
        var remaining = Devices.Where(device =>
            !string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)).ToArray();
        var removedManualSelection = string.Equals(ManualDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
        return this with
        {
            Devices = remaining,
            AutomaticSelection = remaining.Length == 0 || removedManualSelection ? true : AutomaticSelection,
            ManualDeviceId = remaining.Length == 0 || removedManualSelection ? null : ManualDeviceId
        };
    }

    public DeviceManagerSettings SelectManually(string deviceId)
    {
        if (!Devices.Any(device => string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Nie znaleziono zapamiętanego urządzenia.");
        return AutomaticSelection ? this : this with { ManualDeviceId = deviceId };
    }

    public DeviceManagerSettings SetAutomatic(bool enabled, string? activeDeviceId)
    {
        var manualId = enabled ? null : activeDeviceId ?? ManualDeviceId;
        if (manualId is not null && !Devices.Any(device =>
                string.Equals(device.DeviceId, manualId, StringComparison.OrdinalIgnoreCase)))
            manualId = null;
        return this with { AutomaticSelection = enabled, ManualDeviceId = manualId };
    }
}

public sealed class RssiDeviceSelector
{
    public const int ActiveRssiIntervalMilliseconds = 1_000;
    public const int AverageWindowSeconds = 3;
    public const int ActiveConnectionBonusDb = 8;
    public const double EmaAlpha = 0.3;
    public const int MinimumAdvantageSeconds = 3;
    public const int AutomaticSwitchIntervalSeconds = 10;
    public const int GattCalibrationSamples = 3;
    public const int UnavailableAfterSeconds = 10;
    public static readonly TimeSpan MaximumSampleAge = TimeSpan.FromMilliseconds(2_500);
    public static readonly TimeSpan SourceComparisonWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReconnectSampleAge = TimeSpan.FromSeconds(5);

    private sealed record Signal(double Ema, int Raw, TimeSpan At);
    private sealed record Advantage(string Candidate, TimeSpan Since, TimeSpan ActiveAt, TimeSpan CandidateAt)
    {
        public TimeSpan Duration => (ActiveAt < CandidateAt ? ActiveAt : CandidateAt) - Since;
    }

    private readonly Dictionary<string, Signal> _scan = new(StringComparer.OrdinalIgnoreCase);
    private Signal? _gatt;
    private double? _scanReference;
    private int _calibrationSamples;
    private double _gattToScanOffset;
    private TimeSpan? _pairedScanAt;
    private Advantage? _advantage;
    private TimeSpan? _lastAutomaticSwitch;
    private string? _preferredDeviceId;
    private (string Reason, string? Active, string? Candidate)? _lastDecision;
    private readonly Action<string>? _log;

    public RssiDeviceSelector(Action<string>? log = null) => _log = log;

    public void ObserveScan(string id, int rssi, TimeSpan at) =>
        _scan[id] = Smooth(_scan.GetValueOrDefault(id), rssi, at);

    public void ObserveGatt(string id, int rssi, TimeSpan at)
    {
        var firstGatt = _gatt is null;
        if (_gatt is not null && at <= _gatt.At) return;
        _gatt = Smooth(_gatt, rssi, at);
        if (firstGatt && _scan.TryGetValue(id, out var reference) &&
            at >= reference.At && at - reference.At <= MaximumSampleAge)
            _scanReference = reference.Ema;

        // The last scan before connecting and the first GATT readings place
        // this link on the scan scale. Freeze that offset so real movement
        // still changes the score. Do not mix the two streams in either EMA.
        if (_scanReference is double scanReference && _calibrationSamples < GattCalibrationSamples)
        {
            _calibrationSamples++;
            _gattToScanOffset = scanReference - _gatt.Ema;
            if (_calibrationSamples == GattCalibrationSamples)
                _log?.Invoke(FormattableString.Invariant(
                    $"normalization id={id} scanReference={scanReference:F1} gattReference={_gatt.Ema:F1} offsetDb={_gattToScanOffset:F1}"));
        }

        // Connected dongles need not advertise. Compare against the last scan of
        // this same dongle, not against a different device or an old scan.
        if (_scan.TryGetValue(id, out var scan) && scan.At != _pairedScanAt &&
            at >= scan.At && at - scan.At <= SourceComparisonWindow)
        {
            _pairedScanAt = scan.At;
            _log?.Invoke(FormattableString.Invariant(
                $"sources id={id} gatt={rssi} scan={scan.Raw} delta={rssi - scan.Raw} dB gapMs={(at - scan.At).TotalMilliseconds:F0}"));
        }
    }

    private static Signal Smooth(Signal? previous, int rssi, TimeSpan at)
    {
        if (previous is null || at - previous.At > MaximumSampleAge)
            return new Signal(rssi, rssi, at);
        return at <= previous.At ? previous : new Signal(previous.Ema + EmaAlpha * (rssi - previous.Ema), rssi, at);
    }

    public void ForgetScan(string id)
    {
        _scan.Remove(id);
        if (string.Equals(id, _preferredDeviceId, StringComparison.OrdinalIgnoreCase))
            _preferredDeviceId = null;
    }

    public void ResetAdvantage()
    {
        _advantage = null;
        _lastDecision = null;
    }

    public void EndConnection()
    {
        _gatt = null;
        _scanReference = null;
        _calibrationSamples = 0;
        _gattToScanOffset = 0;
        _pairedScanAt = null;
        ResetAdvantage();
    }

    public void PreferUntilUnavailable(string? deviceId)
    {
        _preferredDeviceId = deviceId;
        ResetAdvantage();
    }

    public void MarkAutomaticSwitch(TimeSpan now)
    {
        _lastAutomaticSwitch = now;
        ResetAdvantage();
    }

    public string? Choose(string? activeId, IEnumerable<string> eligibleIds, TimeSpan now)
    {
        var active = _gatt; // Never blend scan and GATT in one EMA.
        var maxAge = activeId is null ? ReconnectSampleAge : MaximumSampleAge;
        var best = eligibleIds
            .Where(id => !string.Equals(id, activeId, StringComparison.OrdinalIgnoreCase))
            .Select(id => (Id: id, Signal: _scan.GetValueOrDefault(id)))
            .Where(item => item.Signal is not null && item.Signal.At <= now && now - item.Signal.At <= maxAge)
            .OrderByDescending(item => item.Signal!.Ema)
            .FirstOrDefault();

        string? Decide(string reason, string? selected, bool reset = true)
        {
            if (reset) _advantage = null;
            var decision = (reason, activeId, best.Id);
            if (_lastDecision != decision)
            {
                _lastDecision = decision;
                _log?.Invoke(FormattableString.Invariant(
                    $"decision={reason} active={activeId} candidate={best.Id} gattEma={active?.Ema:F1} offsetDb={_gattToScanOffset:F1} bonusDb={ActiveConnectionBonusDb} scanEma={best.Signal?.Ema:F1} heldMs={(_advantage?.Duration.TotalMilliseconds ?? 0):F0}"));
            }
            return selected;
        }

        if (activeId is null)
            return Decide(best.Id is null ? "no-reconnect-target" : "connect-without-active-link", best.Id);
        if (string.Equals(activeId, _preferredDeviceId, StringComparison.OrdinalIgnoreCase))
            return Decide("manual-preference", activeId);
        _preferredDeviceId = null;
        if (active is null || now - active.At > MaximumSampleAge)
            return Decide("no-fresh-gatt", activeId);
        if (_scanReference is not null && _calibrationSamples < GattCalibrationSamples)
            return Decide("calibrating-gatt-source", activeId);
        if (best.Signal is not { } candidate)
            return Decide("no-fresh-scan", activeId);
        if (candidate.Ema <= active.Ema + _gattToScanOffset + ActiveConnectionBonusDb)
            return Decide("insufficient-advantage", activeId);

        var pairAt = active.At < candidate.At ? active.At : candidate.At;
        if (_advantage is not { } lead || !string.Equals(lead.Candidate, best.Id, StringComparison.OrdinalIgnoreCase) ||
            active.At - lead.ActiveAt > MaximumSampleAge || candidate.At - lead.CandidateAt > MaximumSampleAge)
        {
            _advantage = new Advantage(best.Id, pairAt, active.At, candidate.At);
            return Decide("confirming-advantage", activeId, reset: false);
        }

        // Neither the clock alone nor updates from only one radio source can
        // confirm the advantage. Require a new pair to finish the interval.
        if (active.At <= lead.ActiveAt || candidate.At <= lead.CandidateAt)
            return Decide("awaiting-new-pair", activeId, reset: false);

        _advantage = lead with { ActiveAt = active.At, CandidateAt = candidate.At };
        if (_advantage.Duration < TimeSpan.FromSeconds(MinimumAdvantageSeconds))
            return Decide("confirming-advantage", activeId, reset: false);
        if (_lastAutomaticSwitch is { } last && now - last < TimeSpan.FromSeconds(AutomaticSwitchIntervalSeconds))
            return Decide("cooldown", activeId, reset: false);

        return Decide("automatic-switch", best.Id, reset: false);
    }

    public int? AverageRssi(string deviceId, IReadOnlyList<HidDeviceSignal> signals, DateTimeOffset now)
    {
        var matching = signals.Where(signal =>
            string.Equals(signal.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase) &&
            now - signal.ObservedAt <= TimeSpan.FromSeconds(AverageWindowSeconds)).ToArray();
        return matching.Length == 0 ? null : (int)Math.Round(matching.Average(signal => signal.Rssi));
    }

    public static DeviceManagerSettings MigrateSingleBondedDevice(
        DeviceManagerSettings settings,
        string deviceId,
        string bluetoothAddress,
        bool bonded)
    {
        if (!bonded || settings.Devices.Count != 0) return settings;
        return settings.AddAuthenticatedDevice(deviceId, bluetoothAddress, "Dongiel PassMgr");
    }
}
