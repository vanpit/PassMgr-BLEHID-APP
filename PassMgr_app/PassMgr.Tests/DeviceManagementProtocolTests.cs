using System.Text.Json;
using PassMgr.Ble;

namespace PassMgr.Tests;

public class DeviceManagementProtocolTests
{
    [Theory]
    [InlineData("", false, false)]
    [InlineData(",\"ledStatusConfigurable\":true", true, false)]
    [InlineData(",\"ledStatusConfigurable\":true,\"ledStatusSupported\":true", true, true)]
    public async Task NegotiatesLedCapabilitiesWithoutRequiringThem(string fields, bool configurable, bool supported)
    {
        var caps = await Protocol.ReadMacroCapabilitiesAsync(4, _ => Task.FromResult(
            """{"ok":true,"code":"macroCapabilities","supportedKeyRanges":[],"supportedModifiers":[]"""
            + fields + "}"));
        Assert.Equal(configurable, caps.LedStatusConfigurable);
        Assert.Equal(supported, caps.LedStatusSupported);
    }

    [Fact]
    public void LedSettingsAreOptionalAndSavedAsOneChangedGroup()
    {
        var legacy = new DeviceSettingsSnapshot(0x303A, 0x1001, true, false, true, false);
        Assert.Empty(DeviceManagementProtocol.GetChanges(legacy, "303A", "1001", false, false,
            ledEnabled: true, ledBrightness: 30));

        using var document = JsonDocument.Parse("""
            {"ok":true,"code":"deviceSettings","group":"led","schemaVersion":1,"restartRequired":false,
             "writable":true,"ledStatusSupported":false,"settings":{"ledEnabled":false,"ledBrightness":10}}
            """);
        var saved = DeviceManagementProtocol.ReadSettingsGroup(legacy, document.RootElement, "led");
        Assert.Equal(new LedStatusSettings(false, 10, false), saved.Led);
        Assert.Empty(DeviceManagementProtocol.GetChanges(saved, "303A", "1001", false, false));
        var change = Assert.Single(DeviceManagementProtocol.GetChanges(saved, "303A", "1001", false, false,
            ledEnabled: true, ledBrightness: 30));
        Assert.Equal("led", change.Group);
        Assert.Equal(true, change.Values["ledEnabled"]);
        Assert.Equal(30, change.Values["ledBrightness"]);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DeviceManagementProtocol.GetChanges(saved, "303A", "1001", false, false, ledBrightness: 101));
    }

    [Theory]
    [InlineData("1.3", false)]
    [InlineData("1.4", true)]
    [InlineData("1.5", true)]
    public void DetectsDeviceManagementExtensionWithoutChangingBaseProtocol(string extension, bool supported)
    {
        using var info = JsonDocument.Parse(
            $$"""{"protocolVersion":"1.0","protocolExtensionVersion":"{{extension}}"}""");

        Assert.Equal(0, Protocol.ReadExtensionMinor(JsonDocument.Parse("""{"protocolVersion":"1.0"}""").RootElement));
        Assert.Equal(supported, DeviceManagementProtocol.SupportsExtension(
            Protocol.ReadExtensionMinor(info.RootElement)));
        var device = new HidDeviceStatus("A", "Dongle", null, true, true)
        {
            Authenticated = true,
            ProtocolVersions = new DongleProtocolVersions("1.0", extension)
        };
        Assert.Equal(supported, device.CanOpenDeviceSettings);
    }

    [Fact]
    public void SettingsRequireAnActiveAuthenticatedDongleWithKnownSupportedFirmware()
    {
        var device = new HidDeviceStatus("A", "Dongle", null, false, false);

        Assert.False(device.CanOpenDeviceSettings);
        Assert.False(new HidDeviceStatus("B", "Dongle", null, true, false)
            {
                Authenticated = true,
                ProtocolVersions = new DongleProtocolVersions("1.0", "1.4")
            }.CanOpenDeviceSettings);
        Assert.False(new HidDeviceStatus("C", "Dongle", null, true, true)
            {
                ProtocolVersions = new DongleProtocolVersions("1.0", "1.4")
            }.CanOpenDeviceSettings);
        Assert.False(new HidDeviceStatus("D", "Old dongle", null, true, true)
            {
                Authenticated = true,
                ProtocolVersions = new DongleProtocolVersions("1.0", "1.3")
            }.CanOpenDeviceSettings);
        Assert.True(new HidDeviceStatus("E", "Dongle", null, true, true)
            {
                Authenticated = true,
                ProtocolVersions = new DongleProtocolVersions("1.0", "1.4")
            }.CanOpenDeviceSettings);
    }

    [Theory]
    [InlineData("303a", 0x303A)]
    [InlineData("0001", 1)]
    [InlineData("FFFE", 0xFFFE)]
    public void ParsesHexIdsAndFormatsThemAsFourUppercaseDigits(string input, int expected)
    {
        Assert.True(DeviceManagementProtocol.TryParseUsbId(input, out var value));
        Assert.Equal(expected, value);
        Assert.Equal(expected.ToString("X4"), DeviceManagementProtocol.FormatUsbId(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("GGGG")]
    [InlineData("0000")]
    [InlineData("FFFF")]
    public void RejectsUsbIdsOutsideFirmwareRangeOrFormat(string input) =>
        Assert.False(DeviceManagementProtocol.TryParseUsbId(input, out _));

    [Fact]
    public void ReadsSettingsGroupsAndInterpretsBootloaderLockAsInverse()
    {
        var settings = DeviceSettingsProtocolRead();
        Assert.Equal((ushort)0x303A, settings.UsbVid);
        Assert.Equal((ushort)0x1001, settings.UsbPid);
        Assert.True(settings.RemoteBootloaderEnabled);
        Assert.False(settings.BootloaderLocked);
        Assert.False(settings.PairingLocked);
        Assert.True(settings.Writable);
        Assert.False(settings.RestartRequired);
        Assert.Null(settings.CdcDiagnosticsEnabled);
        Assert.Null(settings.FirmwareVersion);

        using var locked = JsonDocument.Parse(
            """{"ok":true,"code":"deviceSettings","group":"bootloader","writable":true,"restartRequired":false,"settings":{"remoteBootloaderEnabled":false}}""");
        settings = DeviceManagementProtocol.ReadSettingsGroup(settings, locked.RootElement, "bootloader");
        Assert.True(settings.BootloaderLocked);
    }

    [Fact]
    public void ReadsNewDiagnosticSettingAndFirmwareVersionWithoutConfusingProtocolVersion()
    {
        using var response = JsonDocument.Parse(
            """{"ok":true,"code":"deviceSettings","group":"pairing","firmwareVersion":"0.1.0","writable":true,"restartRequired":false,"settings":{"pairingLocked":false,"cdcDiagnosticsEnabled":true}}""");
        var saved = DeviceManagementProtocol.ReadSettingsGroup(
            DeviceSettingsSnapshot.Empty with { UsbVid = 0x303A, UsbPid = 0x1001 },
            response.RootElement, "pairing");
        Assert.True(saved.CdcDiagnosticsEnabled);
        Assert.Equal("0.1.0", saved.FirmwareVersion);
        var change = Assert.Single(DeviceManagementProtocol.GetChanges(saved, "303A", "1001", true, false, false));
        Assert.Equal(false, change.Values["cdcDiagnosticsEnabled"]);
        Assert.Empty(DeviceManagementProtocol.GetChanges(saved with { CdcDiagnosticsEnabled = null }, "303A", "1001", true, false, false));
    }

    [Fact]
    public void BuildsOnlyChangedFieldsAndKeepsFirmwareLockSemantics()
    {
        var saved = new DeviceSettingsSnapshot(0x303A, 0x1001, true, false, true, false);

        var changes = DeviceManagementProtocol.GetChanges(saved, "1234", "1001", true, true);

        Assert.Equal(new[] { "usb", "bootloader", "pairing" }, changes.Select(change => change.Group));
        Assert.Equal(new Dictionary<string, object> { ["usbVid"] = 0x1234 }, changes[0].Values);
        Assert.Equal(false, changes[1].Values["remoteBootloaderEnabled"]);
        Assert.Equal(true, changes[2].Values["pairingLocked"]);
        Assert.DoesNotContain("usbManufacturer", changes[0].Values.Keys);
        Assert.DoesNotContain("usbProduct", changes[0].Values.Keys);
    }

    [Fact]
    public void DoesNotScheduleWritesForUnchangedFieldsAndRejectsInvalidInput()
    {
        var saved = new DeviceSettingsSnapshot(0x303A, 0x1001, false, true, true, false);

        Assert.Empty(DeviceManagementProtocol.GetChanges(saved, "303A", "1001", true, true));
        Assert.Throws<ArgumentException>(() =>
            DeviceManagementProtocol.GetChanges(saved, "0000", "1001", true, true));
    }

    [Fact]
    public async Task ReadsEveryBondPageByFollowingNextAndUsesFallbackName()
    {
        var offsets = new List<int>();
        var devices = await DeviceManagementProtocol.ReadAllBondedDevicesAsync(offset =>
        {
            offsets.Add(offset);
            return Task.FromResult(offset == 0
                ? """{"ok":true,"code":"bondedDevices","offset":0,"total":2,"next":1,"devices":[{"bondId":"1:AA","address":"AA:BB:CC:DD:EE:FF","name":null,"current":true}]}"""
                : """{"ok":true,"code":"bondedDevices","offset":1,"total":2,"next":null,"devices":[{"bondId":"0:11","address":"11:22:33:44:55:66","name":"Phone","current":false}]}""");
        });

        Assert.Equal(new[] { 0, 1 }, offsets);
        Assert.Equal(2, devices.Count);
        Assert.Equal("Urządzenie BLE", devices[0].DisplayName);
        Assert.True(devices[0].Current);
        Assert.Equal("Phone", devices[1].DisplayName);
    }

    [Fact]
    public void ParsesBondRemovalAcknowledgmentAndExpectedDisconnect()
    {
        using var response = JsonDocument.Parse(
            """{"ok":true,"code":"bond_removed","removed":1,"disconnecting":true}""");

        var result = DeviceManagementProtocol.ReadBondRemoval(response.RootElement);

        Assert.True(result.Acknowledged);
        Assert.Equal(1, result.Removed);
        Assert.True(result.Disconnecting);
    }

    private static DeviceSettingsSnapshot DeviceSettingsProtocolRead()
    {
        var settings = DeviceSettingsSnapshot.Empty;
        using var usb = JsonDocument.Parse(
            """{"ok":true,"code":"deviceSettings","group":"usb","writable":true,"restartRequired":false,"settings":{"usbVid":12346,"usbPid":4097,"usbManufacturer":"unchanged","usbProduct":"unchanged"}}""");
        using var bootloader = JsonDocument.Parse(
            """{"ok":true,"code":"deviceSettings","group":"bootloader","writable":true,"restartRequired":false,"settings":{"remoteBootloaderEnabled":true}}""");
        using var pairing = JsonDocument.Parse(
            """{"ok":true,"code":"deviceSettings","group":"pairing","writable":true,"restartRequired":false,"settings":{"pairingLocked":false}}""");
        settings = DeviceManagementProtocol.ReadSettingsGroup(settings, usb.RootElement, "usb");
        settings = DeviceManagementProtocol.ReadSettingsGroup(settings, bootloader.RootElement, "bootloader");
        return DeviceManagementProtocol.ReadSettingsGroup(settings, pairing.RootElement, "pairing");
    }
}
