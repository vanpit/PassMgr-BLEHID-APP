using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;

namespace PassMgr.Ble;

public interface IBleService
{
    event Action<string, bool>? StateChanged;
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
    Task ScanForDevicesAsync() => Task.FromException(new NotSupportedException("Menedżer urządzeń HID jest niedostępny."));
    Task AddDeviceAsync(string bluetoothAddress) => Task.FromException(new NotSupportedException("Menedżer urządzeń HID jest niedostępny."));
    void RenameDevice(string deviceId, string name) => throw new NotSupportedException("Menedżer urządzeń HID jest niedostępny.");
    void RemoveDevice(string deviceId) => throw new NotSupportedException("Menedżer urządzeń HID jest niedostępny.");
    Task SelectDeviceAsync(string deviceId) => Task.FromException(new NotSupportedException("Menedżer urządzeń HID jest niedostępny."));
    void SetAutomaticSelection(bool enabled) { }
    int GlobalTypingDelay => 30;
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
}
