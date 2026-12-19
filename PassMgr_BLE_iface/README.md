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
& $pio device monitor
```

CDC-triggered reboot is disabled to prevent serial-port line-state changes
from unexpectedly entering the bootloader, as observed when closing a Windows
serial port. This also disables the 1200-baud touch used by automatic
PlatformIO upload.

With the normal firmware running, disable the Android USB receiver and finish
all transfers. From this directory, run the following and confirm the selected
device when prompted:

```powershell
.\scripts\enter_bootloader.ps1 -Upload
```

The helper identifies the CDC port with PING/PONG, requests bootloader mode,
matches the new USB Serial/JTAG port to the same device, and passes that port
to PlatformIO. Omit `-Upload` to only enter the bootloader and display its
port. The service command is available to any local USB host and does not
authenticate the computer.

As a fallback, hold BOOT while reconnecting the dongle, release BOOT, and run
`& $pio run -t upload --upload-port COM5`, replacing `COM5` with the detected
USB Serial/JTAG port. PlatformIO's 1200-baud touch and port-change waiting are
disabled. The manual upload leaves the dongle in the bootloader; use the
restart command below afterward.

### Restart after flashing

The `-Upload` helper runs the watchdog restart automatically and verifies
CDC, HID, and PING/PONG. After a manual upload, close any serial monitor and
run the following in PowerShell. Replace `COM5` with the current USB
Serial/JTAG bootloader port of the intended dongle:

```powershell
& "$env:USERPROFILE\.platformio\penv\Scripts\python.exe" `
  "$env:USERPROFILE\.platformio\packages\tool-esptoolpy\esptool.py" `
  --chip esp32s3 --port COM5 --before no_reset --after watchdog_reset run
```

This watchdog restart was verified on the T-Dongle-S3 with esptool 4.11.0.
Windows may report a serial exception because the bootloader port disappears
during the reset; this alone does not confirm success. Check that the normal
CDC interface (`VID_303A&PID_1001&MI_01`) appears, possibly under a different
COM number, and verify `PASSMGR-PING` / `PASSMGR-PONG 1.3` with DTR enabled,
RTS disabled, and a 500 ms wait after opening. In the verified case COM5
became COM6. If the application does not start, disconnect and reconnect the
dongle without holding BOOT.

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
keyboard actions, and the 1.3 USB CDC receive channel are specified in
[docs/protocol.md](docs/protocol.md).

The key interval can be set from 5 to 500 ms; it defaults to 50 ms after reboot.
The `keyIntervalCapabilities` operation reports these numeric limits.

To send a UTF-8 sample over the active CDC port without entering bootloader
mode, run `.\scripts\send_usb_rx.ps1` in PowerShell. The script locates the
board's CDC interface, verifies it with `PASSMGR-PING`/`PASSMGR-PONG`, and
refuses ambiguous or busy matches before sending a frame. USB CDC requires DTR
enabled and RTS disabled; the script waits 500 ms after opening before probing.
The BLE client must enable `rxEnable` first.

## Host protocol tests

On Windows, after building the firmware to obtain ArduinoJson, run from a
Visual Studio C++ developer command prompt:

```powershell
python test\host\run_tests.py
```

The tests execute the firmware's parser, USB RX framing/CRC/read lifecycle,
transfer, and typing code with mocked BLE, Serial, and USB HID; they do not
replace testing on the physical device.

### USB RX restart diagnostics

Monitor the application CDC port continuously with DTR enabled and RTS
disabled while reproducing a transfer. `RX` lines mark entry (`+`) and exit
(`-`) for `rxReceiving`, `rxReady`, `rxRead`, `rxCommit` and RX JSON
notifications. They include the task name, minimum free task stack `s`,
current free heap `h`, largest free 8-bit heap block `b` (all in bytes), and
the numeric `esp_reset_reason()` value `r`. `PASSMGR-PING` also emits a
diagnostic line with the last reset reason after the PONG, so it can be read
after reconnecting the CDC port. Lines never include the message contents.

Diagnostics are dropped if there is insufficient space in the CDC transmit
buffer, so a missing line alone does not establish where a restart occurred.
Compare the reset reason and captured lines with the BLE and CDC timeline,
including port closure. A stack high-water mark is the minimum observed since
the task started, not the current free stack.

