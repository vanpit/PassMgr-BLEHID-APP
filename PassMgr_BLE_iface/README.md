# PassMgr BLE interface

PlatformIO firmware for the LilyGo T-Dongle-S3. The Android password manager
connects over encrypted BLE; the dongle presents as a USB HID keyboard to the
computer.

## Build and flash

Install the PlatformIO IDE extension, open this folder, and use **Build** or
**Upload** in the PlatformIO toolbar. The PlatformIO Core executable can also
be called directly from PowerShell:

```powershell
$pio = "$env:USERPROFILE\.platformio\penv\Scripts\pio.exe"
& $pio run
& $pio run -t upload
& $pio device monitor
```

The PlatformIO environment is configured for the attached `COM13` device.
If upload cannot connect, hold BOOT while reconnecting the dongle to enter
download mode, release BOOT, then retry. If the screen remains black after a
successful upload and `COM13` still identifies as USB Serial/JTAG, the board
may still be in the bootloader. Disconnect and reconnect it without holding
BOOT. Alternatively, while it is in download mode on `COM13`, restart it with:

```powershell
& "$env:USERPROFILE\.platformio\penv\Scripts\python.exe" `
  "$env:USERPROFILE\.platformio\packages\tool-esptoolpy\esptool.py" `
  --chip esp32s3 --port COM13 --before no_reset --after watchdog_reset chip_id
```

In normal operation USB changes to TinyUSB HID and CDC, and Windows may assign
the serial interface a different COM number. Use that number for the monitor;
the bootloader's upload port may still be `COM13`.

The project includes its own board definition in `boards/` because the
PlatformIO release used here does not ship LilyGo's `dongles3` board profile.
`USE_FSPI_PORT` is required with TFT_eSPI 2.5.43 and the ESP32-S3 Arduino
core: without it, display initialization accesses an invalid SPI register and
the board repeatedly resets before USB starts.

## Protocol

Discovery, BLE security, GATT UUIDs, request/response JSON, command limits,
and keyboard actions are specified in [docs/protocol.md](docs/protocol.md).

