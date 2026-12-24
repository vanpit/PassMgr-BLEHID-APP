using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;

namespace PassMgr.Ble;

public sealed record RxCapabilities(int MaxMessageBytes, int TimeoutMs, int MinReadMtu,
    int AttMtu, IReadOnlyList<string> Operations);

public sealed record RxEvent(string Type, uint? TransferId, int? TotalBytes, uint? Crc32, string? Code);

public sealed record RxStatus(bool Enabled, bool Receiving, bool Pending, uint? TransferId,
    int? ReceivedBytes, int? TotalBytes, uint? Crc32);

public sealed record RxReadChunk(uint TransferId, int Offset, byte[] Data, int NextOffset, bool Eof);

public sealed record KeyIntervalCapabilities(int MinimumMs, int DefaultMs, int MaximumMs)
{
    public bool SupportsMaxSpeed { get; init; }

    public bool Supports(int intervalMs) => intervalMs == 0
        ? SupportsMaxSpeed
        : intervalMs >= MinimumMs && intervalMs <= MaximumMs;

    public static KeyIntervalCapabilities Legacy { get; } = new(10, 50, 500);
}

public interface IBleService
{
    event Action<string, bool>? StateChanged;
    event Action<RxEvent>? RxEventReceived { add { } remove { } }
    event Action? DevicesChanged { add { } remove { } }
    event Action<string>? DeviceOperationChanged { add { } remove { } }
    string Status { get; }
    bool IsConnected { get; }
    bool IsReady => IsConnected;
    string ActiveDeviceId => IsConnected ? "legacy" : "";
    string ActiveDeviceName => "Dongiel PassMgr";
    int? ActiveRssi => null;
    bool AutomaticSelection => true;
    string? ManualDeviceId => null;
    int InRangeDeviceCount => IsConnected ? 1 : 0;
    IReadOnlyList<HidDeviceStatus> Devices => Array.Empty<HidDeviceStatus>();
    IReadOnlyList<HidDeviceCandidate> DiscoveredDevices => Array.Empty<HidDeviceCandidate>();
    int GetProtocolExtensionMinor(string deviceId) =>
        Devices.FirstOrDefault(device =>
            string.Equals(device.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase))?.ProtocolVersions is { } versions
                ? Protocol.ReadExtensionMinor(versions.ExtensionVersion)
                : 0;
    Task ScanForDevicesAsync() => Task.FromException(new NotSupportedException("Menedżer urządzeń HID jest niedostępny."));
    Task AddDeviceAsync(string bluetoothAddress) => Task.FromException(new NotSupportedException("Menedżer urządzeń HID jest niedostępny."));
    void RenameDevice(string deviceId, string name) => throw new NotSupportedException("Menedżer urządzeń HID jest niedostępny.");
    void RemoveDevice(string deviceId) => throw new NotSupportedException("Menedżer urządzeń HID jest niedostępny.");
    bool TryPinActiveDevice(string deviceId) => IsReady &&
        !string.IsNullOrEmpty(deviceId) && string.Equals(ActiveDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
    void UnpinActiveDevice() { }
    Task SelectDeviceAsync(string deviceId) => Task.FromException(new NotSupportedException("Menedżer urządzeń HID jest niedostępny."));
    Task<DeviceSettingsSnapshot> ReadDeviceSettingsAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromException<DeviceSettingsSnapshot>(new NotSupportedException("Device Management nie jest obsługiwany."));
    Task IdentifyDongleAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("Identyfikacja LED nie jest obsługiwana."));
    Task SetAiShellLedAsync(string deviceId, bool active, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
    Task<string> ReadCdcDiagnosticsSectionAsync(string deviceId, int section, CancellationToken cancellationToken) =>
        Task.FromException<string>(new NotSupportedException("Diagnostyka CDC nie jest dostępna."));
    Task<IReadOnlyList<BondedBleDevice>> ReadBondedDevicesAsync(string deviceId, CancellationToken cancellationToken = default) =>
        Task.FromException<IReadOnlyList<BondedBleDevice>>(new NotSupportedException("Bond Management nie jest obsługiwany."));
    Task<DeviceSettingsWriteResult> SetDeviceSettingsAsync(string deviceId, DeviceSettingsWrite change,
        CancellationToken cancellationToken = default) =>
        Task.FromException<DeviceSettingsWriteResult>(new NotSupportedException("Device Management nie jest obsługiwany."));
    Task<BondRemovalResult> RemoveBondedDeviceAsync(string deviceId, string bondId, bool current,
        CancellationToken cancellationToken = default) =>
        Task.FromException<BondRemovalResult>(new NotSupportedException("Bond Management nie jest obsługiwany."));
    void SetAutomaticSelection(bool enabled) { }
    int GlobalTypingDelay => 30;
    KeyIntervalCapabilities KeyIntervalCapabilities => KeyIntervalCapabilities.Legacy;
    Task SetGlobalTypingDelayAsync(int intervalMs) => intervalMs is >= 10 and <= 100 && intervalMs % 5 == 0
        ? Task.CompletedTask
        : Task.FromException(new ArgumentOutOfRangeException(nameof(intervalMs)));
    void OpenBluetoothSettings() { }
    Task<string> TypeAsync(string username, string password, bool passwordOnly = false);
    Task<string> TypeForDeviceAsync(string username, string password, bool passwordOnly, string expectedDeviceId) =>
        string.Equals(ActiveDeviceId, expectedDeviceId, StringComparison.Ordinal)
            ? TypeAsync(username, password, passwordOnly)
            : Task.FromException<string>(new InvalidOperationException("Aktywne urządzenie uległo zmianie."));
    string? QuickActionCompatibilityError(IReadOnlyList<QuickActionStep> steps);
    Task<string> TypeQuickActionAsync(IReadOnlyList<QuickActionStep> steps);
    Task<string> TypeQuickActionForDeviceAsync(IReadOnlyList<QuickActionStep> steps, string expectedDeviceId) =>
        string.Equals(ActiveDeviceId, expectedDeviceId, StringComparison.Ordinal)
            ? TypeQuickActionAsync(steps)
            : Task.FromException<string>(new InvalidOperationException("Aktywne urządzenie uległo zmianie."));
    Task CancelTypingAsync();
    string TextShortcutHelp => "Połącz dongiel, aby sprawdzić obsługiwane klawisze.";
    Task SendTextAsync(ParsedTextTransfer text, int intervalMs, string expectedDeviceId, IProgress<int> progress, CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("Wysyłanie tekstu jest niedostępne."));
    bool SupportsUsbRx => false;
    Task<RxCapabilities?> ReadRxCapabilitiesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<RxCapabilities?>(null);
    Task<string> EnableUsbRxAsync(CancellationToken cancellationToken) =>
        Task.FromException<string>(new NotSupportedException("Kanał odbiorczy nie jest obsługiwany."));
    Task<string> DisableUsbRxAsync(CancellationToken cancellationToken) =>
        Task.FromException<string>(new NotSupportedException("Kanał odbiorczy nie jest obsługiwany."));
    Task<RxStatus> ReadUsbRxStatusAsync(CancellationToken cancellationToken) =>
        Task.FromException<RxStatus>(new NotSupportedException("Kanał odbiorczy nie jest obsługiwany."));
    Task<RxReadChunk> ReadUsbRxChunkAsync(uint transferId, int offset, CancellationToken cancellationToken) =>
        Task.FromException<RxReadChunk>(new NotSupportedException("Kanał odbiorczy nie jest obsługiwany."));
    Task<string> CommitUsbRxAsync(uint transferId, int totalBytes, uint crc32, CancellationToken cancellationToken) =>
        Task.FromException<string>(new NotSupportedException("Kanał odbiorczy nie jest obsługiwany."));
    Task<string> CancelUsbRxAsync(CancellationToken cancellationToken) =>
        Task.FromException<string>(new NotSupportedException("Kanał odbiorczy nie jest obsługiwany."));
}
