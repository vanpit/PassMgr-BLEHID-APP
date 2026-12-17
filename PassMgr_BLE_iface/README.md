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

The PlatformIO environment uses the application CDC port (`COM14` in the
current setup). Upload opens that port at 1200 baud to request ROM bootloader
mode, waits for the bootloader's new USB serial port, and then runs esptool.
After flashing, esptool resets the dongle and the application re-enumerates as
the CDC/HID composite device. Do not select the ROM bootloader port as
`upload_port`; it disappears when the application is running.

If automatic upload fails, hold BOOT while reconnecting the dongle to enter
download mode, release BOOT, then retry. If the screen remains black after a
successful upload and the port still identifies as USB Serial/JTAG, the board
may still be in the bootloader. Disconnect and reconnect it without holding
BOOT. Alternatively, while it is in download mode, restart it with:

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

## LCD and CPU power management

The existing LCD timeout remains 300 seconds after startup without an app
connection, or 30 seconds after disconnect. The ST7735 is sent `DISPOFF` and
`SLPIN` as well as having its backlight turned off. After the 120 ms sleep-in
settling period, the CPU can change from 240 to 80 MHz. It returns to 240 MHz
before LCD wake or pairing; authenticated commands wait for the main loop
to restore 240 MHz. Clock changes and errors are reported once on serial.
On a clock-change failure, idle scaling is disabled and the firmware attempts
to restore 240 MHz; a command is rejected as busy if full speed is unavailable.
No light sleep or deep sleep is used.

The pinned Arduino-ESP32 2.0.17 core accepts both clock rates on ESP32-S3 and
keeps APB at 80 MHz at either rate; its SPI callbacks run on a frequency
change. The core uses the ESP32-S3 system timer for `millis()` and FreeRTOS
ticks, rather than a CPU-cycle-based delay. USB has its own PLL, and the BLE
controller's documented APB requirement remains 80 MHz. This analysis does not
replace testing BLE and USB timing and stability on the actual device.

### Hardware regression checks

- Verify the original startup and disconnect LCD timeouts, sleep/wake redraw,
  BOOT button, pairing screen, cancellation, and existing bonds.
- Leave the device advertising for hours at 80 MHz; reconnect a previously
  bonded phone, including immediately around LCD sleep, and verify commands
  and notifications. Repeat disconnect/reconnect and new pairing.
- Verify USB enumeration remains stable across repeated frequency changes and
  that typing, cancellation and configured key intervals work after idle.
- Check serial transition/error messages and compare steady-state temperature
  under the same ambient and USB conditions as before the change.

## Protocol

Discovery, BLE security, GATT UUIDs, request/response JSON, command limits,
and keyboard actions are specified in [docs/protocol.md](docs/protocol.md).

## Host protocol tests

On Windows, after building the firmware to obtain ArduinoJson, run from a
Visual Studio C++ developer command prompt:

```powershell
python test\host\run_tests.py
```

The tests execute the firmware's parser, transfer, and typing code with mocked
BLE and USB HID; they do not replace testing on the physical device.

