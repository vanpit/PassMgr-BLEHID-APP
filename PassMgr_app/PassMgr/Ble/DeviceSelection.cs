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
    public const int SwitchAdvantageDbm = 10;
    public const int MinimumAdvantageSeconds = 3;
    public const int UnavailableAfterSeconds = 10;

    private readonly Dictionary<string, DateTimeOffset> _advantageSince = new(StringComparer.OrdinalIgnoreCase);
    private string? _challenger;
    private string? _preferredDeviceId;

    public void PreferUntilUnavailable(string? deviceId)
    {
        _preferredDeviceId = deviceId;
        _challenger = null;
        _advantageSince.Clear();
    }

    public string? Choose(
        string? activeDeviceId,
        IReadOnlyList<HidDeviceSignal> signals,
        DateTimeOffset now)
    {
        var recent = signals
            .Where(signal => now - signal.ObservedAt <= TimeSpan.FromSeconds(UnavailableAfterSeconds))
            .GroupBy(signal => signal.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => Average(group, now), StringComparer.OrdinalIgnoreCase);

        if (_preferredDeviceId is not null)
        {
            if (string.Equals(activeDeviceId, _preferredDeviceId, StringComparison.OrdinalIgnoreCase) &&
                recent.ContainsKey(_preferredDeviceId))
                return activeDeviceId;

            _preferredDeviceId = null;
        }

        if (activeDeviceId is null || !recent.TryGetValue(activeDeviceId, out var activeRssi))
        {
            _challenger = null;
            _advantageSince.Clear();
            return recent.OrderByDescending(pair => pair.Value).Select(pair => pair.Key).FirstOrDefault();
        }

        var best = recent.OrderByDescending(pair => pair.Value).FirstOrDefault();
        if (best.Key is null || string.Equals(best.Key, activeDeviceId, StringComparison.OrdinalIgnoreCase) ||
            best.Value < activeRssi + SwitchAdvantageDbm)
        {
            _challenger = null;
            _advantageSince.Clear();
            return activeDeviceId;
        }

        if (!string.Equals(_challenger, best.Key, StringComparison.OrdinalIgnoreCase))
        {
            _challenger = best.Key;
            _advantageSince.Clear();
            _advantageSince[best.Key] = now;
            return activeDeviceId;
        }

        if (now - _advantageSince[best.Key] < TimeSpan.FromSeconds(MinimumAdvantageSeconds))
            return activeDeviceId;

        _challenger = null;
        _advantageSince.Clear();
        return best.Key;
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

    private static int Average(IEnumerable<HidDeviceSignal> signals, DateTimeOffset now) =>
        (int)Math.Round(AverageRecent(signals, now));

    private static double AverageRecent(IEnumerable<HidDeviceSignal> signals, DateTimeOffset now)
    {
        var samples = signals.ToArray();
        var window = samples.Where(signal =>
            now - signal.ObservedAt <= TimeSpan.FromSeconds(AverageWindowSeconds)).ToArray();
        return window.Length > 0
            ? window.Average(signal => signal.Rssi)
            : samples.OrderByDescending(signal => signal.ObservedAt).First().Rssi;
    }
}
