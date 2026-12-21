# PassMgr BLE interface

PlatformIO firmware for the LilyGo T-Dongle-S3. The Android password manager
connects over encrypted BLE; the dongle presents as a USB HID keyboard to the
computer.

Firmware version: **0.1.0**. BLE protocol: **1.0**; protocol extension and
USB CDC protocol: **1.4**. These versions are independent.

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

Device Settings can disable the software bootloader command with
`remoteBootloaderEnabled:false`. The helper reports this condition; restore the
setting or use the physical BOOT procedure below.

As a fallback, hold BOOT while reconnecting the dongle, release BOOT, and run
`& $pio run -t upload --upload-port COM5`, replacing `COM5` with the detected
USB Serial/JTAG port. PlatformIO's 1200-baud touch and port-change waiting are
disabled. The manual upload leaves the dongle in the bootloader; use the
restart command below afterward.

The PowerShell helpers identify the runtime CDC/HID interfaces by VID 303A and
PID 1001 or 82C1. They continue to work with the default Device Settings
(303A:1001), but cannot find arbitrary custom VID/PID values. Restore defaults
locally by holding BOOT for 15 seconds after normal startup with no BLE peer
connected, then reconnect USB. A short press controls pairing on release; holding
BOOT while connecting USB instead enters the ROM bootloader. If custom IDs are
used, manual bootloader entry and upload remain available as described above.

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
COM number, and verify `PASSMGR-PING` / `PASSMGR-PONG 1.4` with DTR enabled,
RTS disabled, and a 500 ms wait after opening. In the verified case COM5
became COM6. If the application does not start, disconnect and reconnect the
dongle without holding BOOT.

The project includes its own board definition in `boards/` because the
PlatformIO release used here does not ship LilyGo's `dongles3` board profile.
`USE_FSPI_PORT` is required with TFT_eSPI 2.5.43 and the ESP32-S3 Arduino
core: without it, display initialization accesses an invalid SPI register and
the board repeatedly resets before USB starts.

The resolved `espressif32@6.12.0` environment uses **Arduino-ESP32 2.0.17**
(`framework-arduinoespressif32` package `3.20017.241212+sha.dcc1105b`) and its
bundled **TinyUSB 0.16.0**. These versions were verified with PlatformIO package
resolution, compiler include paths, `esp_arduino_version.h` and
`tusb_option.h`. A separately installed Arduino-ESP32 3.2.0 is not used by this
project. No framework or dependency upgrade is required for the CDC correction.

The firmware suppresses Arduino-ESP32 and NimBLE's automatic NVS partition
erase when initialization reports no free pages or an unsupported NVS version.
This preserves BLE bonds and other data, but storage and BLE may be unavailable
until the underlying NVS problem is resolved; an early diagnostic is logged.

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
keyboard actions, Device Settings, and the USB CDC receive channel are specified in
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

The tests execute the firmware's parser, Device Settings and bond management with
mocked NVS and NimBLE,
USB RX framing/CRC/read lifecycle (including pending-message survival after overflow),
bounded CDC TX, session-clear retries, read-only BLE diagnostics, transfer, and typing code with mocked BLE,
Serial, and USB HID; they do not
replace testing on the physical device.
The same runner also compiles the production TX guard with a mock FIFO and
threaded lock-contention cases. This verifies guard exclusion/retry and generation
handling, not TinyUSB task scheduling, physical endpoint cancellation or Windows
ERROR_SEM_TIMEOUT recovery.

For Bond Management hardware verification, use at least two real bonded BLE
peers, including a peer using a resolvable private address. Check paginated
listing and names, removal of an inactive peer, then removal of the active peer
and clearing all bonds. Verify the last response and disconnect, rejection of
the old keys after reconnect and after power cycling, and pairing only after a
new BOOT press. Also verify that Device Settings and unrelated bonds survive
their respective operations. Automated host mocks cannot establish radio
delivery, real address resolution, or actual NVS persistence.

### USB RX restart diagnostics

Monitor the application CDC port continuously with DTR enabled and RTS
disabled while reproducing a transfer. First enable `cdcDiagnosticsEnabled` in
Device Settings; CDC diagnostic logging defaults to off, including on upgrade.
The change is persistent and takes effect immediately. Disabling it discards
queued unstarted diagnostic lines, but completes an already started line.
Protocol and service replies and on-demand BLE diagnostics are unaffected.
`RX` lines mark entry (`+`) and exit
(`-`) for `rxReceiving`, `rxReady`, `rxRead`, `rxCommit` and RX JSON
notifications. They include the task name, minimum free task stack `s`,
current free heap `h`, largest free 8-bit heap block `b` (all in bytes), and
the numeric `esp_reset_reason()` value `r` and uptime `t` in milliseconds. `PASSMGR-PING` also emits a
diagnostic line with the last reset reason after the PONG, so it can be read
after reconnecting the CDC port. Lines never include the message contents.

All application CDC writes are performed by one main-loop TX service through
TinyUSB. BLE and USB callbacks never write to CDC. Six protocol queue slots and
two diagnostic queue slots hold complete lines, plus one active line; each slot
has a fixed 256-byte capacity. Protocol lines take priority at line boundaries.
Diagnostic lines are dropped and counted when their queue is full or CDC is
unavailable, so a missing line alone does not establish where a restart occurred.
Compare the reset reason and captured lines with the BLE and CDC timeline,
including port closure. A stack high-water mark is the minimum observed since
the task started, not the current free stack.

`CDC t=... TX ...` reports cumulative `qfull` (protocol queue full), `unavail`
(enqueue while unavailable), `short`, `zero` (no TX progress), `expired`,
`cancel` (abandoned lines), `logdrop`, `flush0` (flush deferred), `clearfail`
and `invalid` (invalid internal line), plus `partial` (timeout after a partial
line). Reports are queued at most once per second when counters change and CDC
is available; they may also be dropped. They contain no payload or credentials.
Counters survive COM close/reopen, but not a firmware restart.

The service writes at most 64 bytes per loop and retains the offset after a
short write. It never waits in an application loop for TX space. An unsent
response expires 5000 ms after enqueue; a partially emitted line expiring
blocks further TX until a session-end event so another line cannot be appended
to its prefix. Bootloader replies retain their existing two-second deadline
and 300 ms grace after full enqueue into USB. The parser's independent
five-second inactivity timeout is unchanged.

TinyUSB's internal locks and endpoint completion are not bounded by this
application service. Full FIFO enqueue and flush are not proof of host receipt.
The project builds `src/tinyusb/cdc_device.c`, derived from the exact bundled
TinyUSB commit `a0e5626bc50d484a23f33000c48082179f0cc2dd`, instead of the
archive's CDC class object. No installed framework package is edited or upgraded.
Its TX reader (including the internal TinyUSB completion path) and TX clear
share `cdc_tx_guard.cpp`. Clearing first tries TinyUSB's existing writer mutex
with zero wait, then the shared reader/clear critical section with zero wait;
the reader also tries that section without waiting. The TX reader mutex is
NULL in this exact class implementation, so the guarded read does not wait on
another FIFO mutex. Failed clear is retried by the main-loop owner, never
treated as success. The version/interface-count compile guard requires review
if TinyUSB or the number of CDC interfaces changes. Verify the linker map after
such a change: the archive's `cdc_device.c.obj` must not be selected.

DTR-low and class reset synchronously pause TX and advance the session before
Arduino's queued event callbacks. The main loop discards old application lines
and clears the FIFO before admitting new responses; response producers retain
their originating session ID. An idle service retries a deferred FIFO flush.
Session-end handling drops application TX queues and requests FIFO clearing;
already submitted endpoint packets cannot be recalled by that operation.
In particular, this is not a guarantee of recalling bytes already accepted by
the host driver before close/reopen. The existing conservative RX isolation and
host input discard/handshake remain necessary.

An accepted pending message now survives a later Arduino RX overflow. Overflow
still resets/quarantines the current parser and reports OVERFLOW; it does not
consume the pending slot. Explicit commit/cancel/disable and BLE disconnect or
authentication loss retain their existing clearing behavior.

When CDC is unresponsive but the authenticated BLE connection still works, use
the on-demand `cdcDiagnostics` command described in `docs/protocol.md`. Read all
eight sections before restarting the dongle, ideally twice to compare loop and
uptime progress. It bypasses the command CPU guard, never waits for the RX mutex
or TX queue critical section, and does not enqueue CDC diagnostics. `rxBusy` or
`queuesBusy` means those fields could not be sampled, not that they are empty.
Snapshots across sections are not atomic. A
bonded, authenticated BLE client subscribed to Events is required.

### Static CDC hardware test (no HID)

After manually flashing the Release build, enable manual USB RX in PassMgr and
close all other serial senders. From the firmware directory run:

```powershell
.\scripts\test_usb_cdc.ps1
```

The test runs up to 20 independent sessions using only `PASSMGR-PING` and fixed
numbered `PASSMGR-CDC-TEST-01` through `20` payloads. Each frame is one Write;
the port is closed immediately after the matching ACK, before console output
or manual confirmation. Verify each marker and any `Interrupted` in the app
before allowing the next trial. The script stops on the first failure, never
retransmits, reports the actual number of trials and ACK min/mean/max, and
performs a final PONG probe on complete success. ACK timing includes Write and
Flush. Flush is not treated as acceptance. BLE `Interrupted` is confirmed
manually, not inferred from the CDC log.

Also test finite PING bursts while the host temporarily does not read CDC,
then resume reading and check PONG plus a fresh standard BLE `Status`/`info`
response. Test partial-frame close/reopen and USB removal during TX, followed
by a new PING and static frame. Do not send HID or bootloader commands in these
checks. If USB removal cuts the only power source, it tests reboot rather than
recovery of a still-running device. Host mocks do not prove endpoint delivery,
internal TinyUSB lock behavior or physical session boundaries.
