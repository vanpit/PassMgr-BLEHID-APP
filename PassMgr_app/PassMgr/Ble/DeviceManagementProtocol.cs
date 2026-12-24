using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;

namespace PassMgr.Ble;

public sealed record DeviceSettingsSnapshot(
    ushort UsbVid,
    ushort UsbPid,
    bool RemoteBootloaderEnabled,
    bool PairingLocked,
    bool Writable,
    bool RestartRequired)
{
    public static DeviceSettingsSnapshot Empty { get; } = new(0, 0, false, false, true, false);
    public bool BootloaderLocked => !RemoteBootloaderEnabled;
    public bool? CdcDiagnosticsEnabled { get; init; }
    public string? FirmwareVersion { get; init; }
    public LedStatusSettings? Led { get; init; }
}

public sealed record LedStatusSettings(bool Enabled, int Brightness, bool Supported);

public sealed record BondedBleDevice(string BondId, string Address, string? Name, bool Current)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "Urządzenie BLE" : Name;
}

public sealed record BondedDevicesPage(
    int Offset,
    int Total,
    int? Next,
    IReadOnlyList<BondedBleDevice> Devices);

public sealed record DeviceSettingsWrite(string Group, IReadOnlyDictionary<string, object> Values);

public sealed record DeviceSettingsWriteResult(bool RestartRequired);

public sealed record BondRemovalResult(bool Acknowledged, int Removed, bool Disconnecting);

public static class DeviceManagementProtocol
{
    public const int DeviceSettingsMinimumMtu = 483;
    public const int BondManagementMinimumMtu = 300;

    public static bool SupportsExtension(int extensionMinor) => extensionMinor >= 4;

    public static string FormatUsbId(ushort value) => value.ToString("X4");

    public static bool TryParseUsbId(string? text, out ushort value)
    {
        value = 0;
        if (text is null || text.Length != 4 ||
            !ushort.TryParse(text, System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture, out value) ||
            value is 0 or ushort.MaxValue)
        {
            value = 0;
            return false;
        }

        return true;
    }

    public static DeviceSettingsSnapshot ReadSettingsGroup(
        DeviceSettingsSnapshot current,
        JsonElement response,
        string expectedGroup)
    {
        if (!IsSuccessfulResponse(response, "deviceSettings") ||
            !response.TryGetProperty("group", out var group) ||
            group.ValueKind != JsonValueKind.String ||
            !string.Equals(group.GetString(), expectedGroup, StringComparison.Ordinal) ||
            !response.TryGetProperty("settings", out var settings) ||
            settings.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"Nieprawidłowa odpowiedź deviceSettingsGet ({expectedGroup}).");
        }

        var writable = ReadBoolean(response, "writable");
        var restartRequired = ReadBoolean(response, "restartRequired");
        return expectedGroup switch
        {
            "usb" => current with
            {
                UsbVid = ReadUsbId(settings, "usbVid"),
                UsbPid = ReadUsbId(settings, "usbPid"),
                Writable = writable,
                RestartRequired = restartRequired
            },
            "bootloader" => current with
            {
                RemoteBootloaderEnabled = ReadBoolean(settings, "remoteBootloaderEnabled"),
                Writable = writable,
                RestartRequired = restartRequired
            },
            "pairing" => current with
            {
                PairingLocked = ReadBoolean(settings, "pairingLocked"),
                CdcDiagnosticsEnabled = settings.TryGetProperty("cdcDiagnosticsEnabled", out _)
                    ? ReadBoolean(settings, "cdcDiagnosticsEnabled") : null,
                FirmwareVersion = response.TryGetProperty("firmwareVersion", out var firmware)
                    ? firmware.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(firmware.GetString())
                        ? firmware.GetString()
                        : throw new InvalidOperationException("Dongiel zwrócił nieprawidłową wersję firmware.")
                    : null,
                Writable = writable,
                RestartRequired = restartRequired
            },
            "led" => current with
            {
                Led = new LedStatusSettings(ReadBoolean(settings, "ledEnabled"),
                    ReadLedBrightness(settings), ReadBoolean(response, "ledStatusSupported")),
                Writable = writable,
                RestartRequired = restartRequired
            },
            _ => throw new ArgumentOutOfRangeException(nameof(expectedGroup), expectedGroup, "Nieznana grupa ustawień.")
        };
    }

    public static IReadOnlyList<DeviceSettingsWrite> GetChanges(
        DeviceSettingsSnapshot saved,
        string usbVidText,
        string usbPidText,
        bool bootloaderLocked,
        bool pairingLocked,
        bool cdcDiagnosticsEnabled = false,
        bool ledEnabled = false,
        int ledBrightness = 10)
    {
        if (!TryParseUsbId(usbVidText, out var usbVid))
            throw new ArgumentException("VID musi być czterocyfrową wartością HEX z zakresu 0001–FFFE.", nameof(usbVidText));
        if (!TryParseUsbId(usbPidText, out var usbPid))
            throw new ArgumentException("PID musi być czterocyfrową wartością HEX z zakresu 0001–FFFE.", nameof(usbPidText));

        var changes = new List<DeviceSettingsWrite>(3);
        var usbValues = new Dictionary<string, object>(StringComparer.Ordinal);
        if (usbVid != saved.UsbVid) usbValues.Add("usbVid", (int)usbVid);
        if (usbPid != saved.UsbPid) usbValues.Add("usbPid", (int)usbPid);
        if (usbValues.Count > 0) changes.Add(new DeviceSettingsWrite("usb", usbValues));

        var remoteBootloaderEnabled = !bootloaderLocked;
        if (remoteBootloaderEnabled != saved.RemoteBootloaderEnabled)
        {
            changes.Add(new DeviceSettingsWrite("bootloader",
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["remoteBootloaderEnabled"] = remoteBootloaderEnabled
                }));
        }

        var pairingValues = new Dictionary<string, object>(StringComparer.Ordinal);
        if (pairingLocked != saved.PairingLocked) pairingValues["pairingLocked"] = pairingLocked;
        if (saved.CdcDiagnosticsEnabled is bool savedDiagnostics && cdcDiagnosticsEnabled != savedDiagnostics)
            pairingValues["cdcDiagnosticsEnabled"] = cdcDiagnosticsEnabled;
        if (pairingValues.Count > 0)
        {
            changes.Add(new DeviceSettingsWrite("pairing", pairingValues));
        }

        if (saved.Led is { } led)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(ledBrightness, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(ledBrightness, 100);
            var ledValues = new Dictionary<string, object>(StringComparer.Ordinal);
            if (ledEnabled != led.Enabled) ledValues.Add("ledEnabled", ledEnabled);
            if (ledBrightness != led.Brightness) ledValues.Add("ledBrightness", ledBrightness);
            if (ledValues.Count > 0) changes.Add(new DeviceSettingsWrite("led", ledValues));
        }
        return changes;
    }

    public static BondedDevicesPage ReadBondedDevicesPage(JsonElement response, int requestedOffset)
    {
        if (!IsSuccessfulResponse(response, "bondedDevices") ||
            !TryReadInt(response, "offset", out var offset) || offset != requestedOffset ||
            !TryReadInt(response, "total", out var total) || total < 0 ||
            !response.TryGetProperty("devices", out var devices) ||
            devices.ValueKind != JsonValueKind.Array ||
            !response.TryGetProperty("next", out var nextValue))
        {
            throw new InvalidOperationException("Nieprawidłowa odpowiedź bondedDevicesGet.");
        }

        int? next = nextValue.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.Number when nextValue.TryGetInt32(out var value) => value,
            _ => throw new InvalidOperationException("Nieprawidłowa strona bondedDevicesGet.")
        };
        if (next is int nextOffset && (nextOffset <= offset || nextOffset > total))
            throw new InvalidOperationException("Nieprawidłowy wskaźnik next w bondedDevicesGet.");

        var entries = new List<BondedBleDevice>(devices.GetArrayLength());
        foreach (var device in devices.EnumerateArray())
        {
            if (device.ValueKind != JsonValueKind.Object ||
                !TryReadString(device, "bondId", out var bondId) ||
                !TryReadString(device, "address", out var address) ||
                !device.TryGetProperty("name", out var nameValue) ||
                !device.TryGetProperty("current", out var currentValue) ||
                currentValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new InvalidOperationException("Nieprawidłowy wpis bondedDevicesGet.");
            }

            var name = nameValue.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => nameValue.GetString(),
                _ => throw new InvalidOperationException("Nieprawidłowa nazwa sparowanego urządzenia.")
            };
            entries.Add(new BondedBleDevice(
                bondId,
                address,
                name,
                currentValue.ValueKind == JsonValueKind.True));
        }

        if (next is int expectedNext && expectedNext != offset + entries.Count)
            throw new InvalidOperationException("Nieciągła paginacja bondedDevicesGet.");
        if (next is null && offset + entries.Count < total)
            throw new InvalidOperationException("bondedDevicesGet zakończył paginację przed końcem listy.");

        return new BondedDevicesPage(offset, total, next, entries);
    }

    public static async Task<IReadOnlyList<BondedBleDevice>> ReadAllBondedDevicesAsync(
        Func<int, Task<string>> readPage)
    {
        var devices = new List<BondedBleDevice>();
        var offset = 0;
        var seenOffsets = new HashSet<int>();
        while (true)
        {
            if (!seenOffsets.Add(offset))
                throw new InvalidOperationException("Dongiel zwrócił zapętloną paginację bondedDevicesGet.");
            var response = await readPage(offset);
            using var document = JsonDocument.Parse(response);
            var page = ReadBondedDevicesPage(document.RootElement, offset);
            devices.AddRange(page.Devices);
            if (page.Next is not int next) return devices;
            offset = next;
        }
    }

    public static bool ReadRestartRequired(JsonElement response, string expectedCode, string expectedGroup)
    {
        if (!IsSuccessfulResponse(response, expectedCode) ||
            !response.TryGetProperty("group", out var group) ||
            group.ValueKind != JsonValueKind.String ||
            !string.Equals(group.GetString(), expectedGroup, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Dongiel nie potwierdził zapisu grupy {expectedGroup}: {ReadCode(response)}.");
        }

        return ReadBoolean(response, "restartRequired");
    }

    public static BondRemovalResult ReadBondRemoval(JsonElement response)
    {
        if (!response.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !response.TryGetProperty("code", out var code) || code.GetString() != "bond_removed" ||
            !TryReadInt(response, "removed", out var removed) || removed < 0 ||
            !response.TryGetProperty("disconnecting", out var disconnecting) ||
            disconnecting.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidOperationException("Nie udało się usunąć parowania: " + ReadCode(response) + ".");
        }

        return new BondRemovalResult(true, removed, disconnecting.ValueKind == JsonValueKind.True);
    }

    private static bool IsSuccessfulResponse(JsonElement response, string expectedCode) =>
        response.ValueKind == JsonValueKind.Object &&
        response.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True &&
        response.TryGetProperty("code", out var code) &&
        code.ValueKind == JsonValueKind.String &&
        string.Equals(code.GetString(), expectedCode, StringComparison.Ordinal);

    private static ushort ReadUsbId(JsonElement settings, string property)
    {
        if (!settings.TryGetProperty(property, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) || number is < 1 or > 65534)
        {
            throw new InvalidOperationException($"Dongiel zwrócił nieprawidłowe {property}.");
        }

        return (ushort)number;
    }

    private static int ReadLedBrightness(JsonElement settings)
    {
        if (!TryReadInt(settings, "ledBrightness", out var brightness) || brightness is < 1 or > 100)
            throw new InvalidOperationException("Dongiel zwrócił nieprawidłową jasność LED.");
        return brightness;
    }

    private static bool ReadBoolean(JsonElement source, string property)
    {
        if (!source.TryGetProperty(property, out var value) ||
            value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidOperationException($"Dongiel zwrócił nieprawidłowe pole {property}.");
        }

        return value.ValueKind == JsonValueKind.True;
    }

    private static bool TryReadInt(JsonElement source, string property, out int value)
    {
        value = 0;
        return source.TryGetProperty(property, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out value);
    }

    private static bool TryReadString(JsonElement source, string property, out string value)
    {
        value = "";
        if (!source.TryGetProperty(property, out var element) ||
            element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
        {
            return false;
        }

        value = element.GetString()!;
        return true;
    }

    private static string ReadCode(JsonElement response) =>
        response.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
            ? code.GetString()!
            : "nieprawidłowa odpowiedź";
}
