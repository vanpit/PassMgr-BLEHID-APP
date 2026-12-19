# PassMgr BLE / USB HID protocol

Protocol base version **1.0**, with additive **1.2** and **1.3 extensions**, for the
LilyGo T-Dongle-S3 firmware. The phone is the BLE central and sends commands;
the dongle is the BLE peripheral and acts as a USB HID keyboard connected to
the computer. BLE is used only for control and delivery of a user-approved
credential entry. The firmware does not save credentials to flash or print
them to the display or serial log.

## Device discovery and connection

- BLE local name: `PassMgr-XXXXXX` (the suffix is derived from the chip ID).
- Filter scan results by the 128-bit service UUID below rather than by name.
- The device starts advertising immediately at boot. Advertising interval is
  20–30 ms; after connection it requests a 7.5–15 ms connection interval.
- The app should request explicit user confirmation before sending ordinary
  password entries. A previously defined quick action may instead be launched
  by an intentional user action. The firmware verifies the bonded BLE peer but
  does not show a second per-entry confirmation dialog.
- Read the `Status` characteristic or subscribe to it for current state. Send
  `info` to obtain the stable 12-hex-digit `deviceId` and capabilities.
- The dongle advertises at boot and accepts previously bonded devices using
  their stored keys. New BLE bonding is available only for 60 seconds after
  pressing the physical BOOT button while no authenticated app connection is
  active. During that window, a fresh six-digit passkey is shown only on the
  dongle's pairing screen; enter it in Android's system pairing prompt.
  Cancelling or timing out aborts an unfinished new pairing. Commands that can
  control the keyboard require an encrypted, authenticated, bonded connection.
- Existing bonds are retained if a peer attempts to pair again; NimBLE's
  default repeat-pairing behavior is patched at build time to reject that
  attempt instead of deleting the stored bond. The configured bond-store limit
  remains unchanged; a full store rejects additional keys rather than evicting
  an existing bond.
- Subscribe to `Events` after connecting. A single command write must fit in
  both the negotiated ATT MTU minus 3 bytes and `maxCommandBytes` (480 bytes).
  For legacy, unfragmented commands, request an MTU of at least 483 (preferably
  517). Fragmented requests can use smaller MTUs down to the reported
  `minFragmentMtu`; each operation's encoded size must be calculated against the
  actual negotiated MTU.
- `Events` notifications are sent to the connected subscriber as individual
  messages. Subscribe before sending requests if their replies are required.

Fast reconnection depends on Android allowing the app to scan/connect in its
current background state. Use a foreground or companion-device connection
strategy where Android requires one; BLE advertising cannot force the OS to
start a stopped application.

## GATT service

| Attribute | UUID | Properties | Purpose |
|---|---|---|---|
| PassMgr service | `31d584b1-6409-42fb-8a37-c08bbc5dc9f4` | — | Discovery and protocol service |
| Command | `31d584b2-6409-42fb-8a37-c08bbc5dc9f4` | Write Request, authenticated | One JSON request per write |
| Events | `31d584b3-6409-42fb-8a37-c08bbc5dc9f4` | Notify | Replies, completion, and lifecycle events |
| Status | `31d584b4-6409-42fb-8a37-c08bbc5dc9f4` | Read, Notify | Current non-secret device state |

JSON is UTF-8 on the wire, but all typed text in v1 is restricted to
printable ASCII (`0x20`–`0x7e`). The target computer must use a keyboard layout
compatible with the USB HID US layout. `maxCommandBytes` limits each GATT write
value, not the size of a reassembled 1.1 request. Do not send secrets using
Write Without Response.

## Request and reply envelope

Every request is a JSON object with:

```json
{"v":1,"id":42,"op":"ping"}
```

- `v`: protocol major version (`1`).
- `id`: non-zero unsigned 32-bit request ID. The client should keep IDs unique
  during a connection.
- `op`: operation name. Unknown operations receive `unsupported_operation`.

Replies are notifications on `Events`:

```json
{"v":1,"id":42,"ok":true,"code":"pong"}
```

`ok` is false for rejected requests. Common error codes include
`authentication_required`, `invalid_length`, `invalid_json`,
`invalid_envelope`, `busy`, `invalid_sequence`, `invalid_username`,
`invalid_password`, `invalid_customtext`, `invalid_delay`, `invalid_text`,
`invalid_shortcut`, `unsupported_key`, `insufficient_memory`,
`keyboard_write_failed`, `unsupported_operation`, and the transfer errors
described below. `keyboard_write_failed` reports a failed USB HID write; the
firmware attempts to release all keys and stops the sequence.

## Operations

### `info`

```json
{"v":1,"id":1,"op":"info"}
```

Returns `code:"info"`, `deviceId`, `deviceName`, `protocolVersion`,
`keyIntervalMs`, `maxCommandBytes`, `maxUsernameBytes`, `maxPasswordBytes`,
and the supported `operations` list, as before. Firmware 1.3 keeps
`protocolVersion:"1.0"` as the base-version field and reports these extension
fields. The `operations` list includes the additive `macroCapabilities`
operation:

- `protocolExtensionVersion:"1.3"`
- `supportsUsbRx:true` when the negotiated ATT MTU is at least 500; at smaller
  MTUs use `capabilities`/`rxCapabilities` to discover the feature without
  exceeding the legacy 480-byte notification size.
- `maxSequenceActions:32`
- `maxCustomTextBytes:256`
- `maxDelayMs:5000`
- `supportsFragmentation:true`
- `maxAssembledCommandBytes:8192`

The legacy `maxCommandBytes:480` remains the maximum size of one GATT write
value, including a fragment operation's JSON wrapper.
The `minFragmentMtu` transport detail is returned by `capabilities`.

### `capabilities`

Use this additive operation to read the full special-key list and transfer
details while keeping `info` small enough for BLE notifications:

```json
{"v":1,"id":2,"op":"capabilities"}
```

The reply has `code:"capabilities"`, `protocolExtensionVersion:"1.3"`,
`typeTransferTimeoutMs:30000`, and `minFragmentMtu:81`.
`supportedKeys` contains `TAB`, `ENTER`, `ESC`, `BACKSPACE`, `SPACE`, `PAGE_UP`,
`PAGE_DOWN`, `HOME`, `END`, `ARROW_UP`, `ARROW_DOWN`, `ARROW_LEFT`,
`ARROW_RIGHT`, `WIN`, `DELETE`, and `INSERT`. `WIN` sends the left GUI key.
`fragmentationOperations` lists `typeBegin`, `typeChunk`, and `typeCommit`.
The reply also includes `supportsShortcuts:true`, `supportsInlineText:true`,
and `maxInlineTextBytes:256`. At an ATT MTU of at least 500 it additionally
includes `supportsUsbRx:true` and `rxCapabilities:true`; at smaller MTUs use
the `rxCapabilities` operation directly. Other numeric limits are reported by
`info`.
`minFragmentMtu` is the minimum ATT MTU for a one-byte chunk and its largest
`chunk_received` reply to fit; 483 or greater is still recommended.

### `keyIntervalCapabilities`

```json
{"v":1,"id":3,"op":"keyIntervalCapabilities"}
```

The reply has `code:"keyIntervalCapabilities"` and numeric fields
`minKeyIntervalMs:5`, `defaultKeyIntervalMs:50`, and `maxKeyIntervalMs:500`.
Request an ATT MTU of at least 483 before using this operation. To keep the
existing `info` and `capabilities` responses within their size limits, the
operation is not listed in `info.operations`; clients can probe it directly
and handle `unsupported_operation` on older firmware.

### `macroCapabilities`

```json
{"v":1,"id":3,"op":"macroCapabilities"}
```

The reply has `code:"macroCapabilities"`, `protocolExtensionVersion:"1.3"`,
`supportedModifiers:["CTRL","ALT","SHIFT","WIN","RALT"]`, and
`supportedKeyRanges:["A-Z","0-9","F1-F12"]`. These ranges denote the individual
case-sensitive key names `A` through `Z`, `0` through `9`, and `F1` through
`F12`; they are additional to the named keys in `capabilities`. This separate
operation keeps the existing responses within the GATT notification limit.
Request an MTU of at least 483 before reading `info` or `capabilities`; all
responses are sent as individual notifications, not fragmented responses.

### `ping` and `status`

`ping` returns `code:"pong"`. `status` sends the current state notification.
Status events have no request ID and look like:

```json
{"v":1,"type":"status","deviceId":"A1B2C3D4E5F6","state":"ready","keyIntervalMs":50}
```

`state` is `advertising`, `pairing`, `ready`, or `typing`. Status contains no
credential data.

### `setConfig`

```json
{"v":1,"id":2,"op":"setConfig","keyIntervalMs":75}
```

Sets the delay between consecutive HID key actions in milliseconds. The
default is **50 ms**, matching the proof of concept. Accepted range:
5–500 ms, inclusive. The setting is runtime-only and returns to 50 ms after a
reboot.

### `type`

Send credentials and their exact keyboard order as a sequence of typed
actions. The operation is accepted only when the device is idle. On acceptance
the dongle acknowledges with `code:"accepted"` and later sends a second
notification with `code:"completed"` or an error/cancellation code.

```json
{
  "v": 1,
  "id": 3,
  "op": "type",
  "username": "alice",
  "password": "example-secret",
  "sequence": [
    {"field": "username"},
    {"key": "TAB"},
    {"field": "password"},
    {"key": "ENTER"}
  ]
}
```

`sequence` is an ordered array of 1–32 actions. A `field` action is `username`,
`password`, or `customtext`; each field may occur at most once. A field included
in `sequence` must have a matching string property in the request. Credential
properties not referenced by the sequence are rejected. The new field has the
same printable-ASCII validation, transient RAM storage, and clearing behavior
as `password`, with a maximum length of 256 bytes. It is never written to flash,
logs, or the display. Any of the three fields may be used on its own or
together with the others.

The following continue to be valid 1.0 requests:

```json
{"v":1,"id":4,"op":"type","username":"alice","sequence":[{"field":"username"}]}
```

```json
{"v":1,"id":5,"op":"type","password":"example-secret","sequence":[{"field":"password"}]}
```

The supported keys are `TAB`, `ENTER`, `ESC`, `BACKSPACE`, `SPACE`, `PAGE_UP`,
`PAGE_DOWN`, `HOME`, `END`, `ARROW_UP`, `ARROW_DOWN`, `ARROW_LEFT`,
`ARROW_RIGHT`, `WIN`, `DELETE`, `INSERT`, `A`–`Z`, `0`–`9`, and `F1`–`F12`.
Unknown keys are rejected with `unsupported_key`. Letters name physical US
keyboard keys and do not implicitly press SHIFT. `WIN` maps to the standard
USB HID left GUI key. Ordinary `key` actions use the existing individual
press/release behavior.

The 1.2 `shortcut` action combines one or more distinct modifiers with a main
key in one sequence step:

```json
{"shortcut":{"modifiers":["CTRL","SHIFT"],"key":"ESC"}}
```

`modifiers` must be a nonempty array of at most four distinct `CTRL`, `ALT`,
`SHIFT`, `WIN`, and `RALT` strings, in any order. `ALT` maps to left Alt;
`RALT` maps to right Alt (USB HID modifier bit `0x40`). The other modifiers
map to their corresponding left USB HID modifiers. `key` accepts the same
names as an ordinary `key` action, including `WIN`. The shortcut object must
contain exactly `modifiers` and `key`; malformed structures or unknown/duplicate
modifiers return `invalid_shortcut`, and unknown main keys return
`unsupported_key`. The firmware sends all modifiers and the key in one HID
report, releases all keys immediately afterward, and respects `keyIntervalMs`.
There are no independent keyDown/keyUp actions or modifiers held between steps.

The 1.2 `text` action types its own independent string:

```json
{"text":"Example text"}
```

Each `text` value must be a string of 0–256 printable ASCII bytes. Multiple
`text` actions may occur in any order among fields, keys, shortcuts, and
delays. Invalid or overlong values return `invalid_text`. `text` contents are
confidential, use the same keyboard timing and memory-clearing policy as
passwords, and are not written to flash, logs, or the display. Each action
counts toward the 32-action limit.

For example:

```json
{"v":1,"id":42,"op":"type","sequence":[
  {"shortcut":{"modifiers":["WIN"],"key":"R"}},
  {"delay":500},
  {"text":"cmd"},
  {"key":"ENTER"},
  {"delay":1000},
  {"text":"ssh example.org"},
  {"key":"ENTER"}
]}
```

Every action object must contain exactly one action property. All actions and
fields are validated before the first HID report. If RAM allocation fails, the
whole request is rejected with `insufficient_memory`.

An additional delay is an action of its own:

```json
{"delay":1000}
```

The value must be an integer from 1 through 5000 milliseconds inclusive;
otherwise the request is rejected with `invalid_delay`. Delay actions generate
no HID report, do not change `keyIntervalMs`, and may be repeated. Waiting is
non-blocking: BLE commands, cancellation, and disconnection continue to be
serviced. The delay is additional to the configured interval: if a prior HID
action still has key-interval time remaining, that interval elapses first,
then the requested delay elapses.

The username limit remains 96 bytes and password limit remains 256 bytes.
NUL, control characters, CR/LF, and non-ASCII text are rejected for all fields.

Each character, special key, and shortcut is sent as a separate USB HID action. The
configured interval is observed between actions. Typing is scheduled without
blocking BLE processing. Do not change focus on the computer until the
completion notification arrives. If the BLE connection is lost during typing,
the remaining sequence is discarded and held keys are released.

Request IDs for `type` are deduplicated for the lifetime of the BLE connection:
re-sending the most recently accepted ID returns `duplicate_ignored` and does
not type the credentials again. A new ID is required for a new intentional
entry.

### Fragmented `type` transfer

Short requests continue to use one `type` GATT Write Request exactly as in
version 1.0. If the serialized `type` JSON exceeds the per-write limit, 1.1
clients may transfer it in parts. Only one transfer may be active. All parts
are application-level operations written to the existing authenticated,
encrypted `Command` characteristic using Write Request; GATT UUIDs and
security requirements do not change.

1. Serialize the complete ordinary `type` request as UTF-8 JSON, including
   `v:1` and its non-zero `id`. Let `totalBytes` be its UTF-8 byte length.
   `totalBytes` must be 1–8192.
2. Begin the upload with the same request ID:

   ```json
   {"v":1,"id":42,"op":"typeBegin","totalBytes":1800}
   ```

   The reply is `upload_started`. An exact retry while this upload is active
   returns `chunk_received` and the current `receivedBytes`; this does not
   restart or erase the upload.
3. Send contiguous byte ranges, starting at offset zero:

   ```json
   {"v":1,"id":42,"op":"typeChunk","offset":0,"data":"{\"v\":1,\"id\":42,..."}
   ```

   `data` is a JSON string containing the original serialized JSON bytes for
   this range. The outer command must be serialized normally, so quotes,
   backslashes, and other characters in `data` must be JSON-escaped. `offset`
   and `receivedBytes` count bytes in the original UTF-8 JSON, not bytes in the
   outer wrapper. Every `typeChunk` write must contain at least one byte and
   use the exact next offset. Wait for the `chunk_received` event and confirm
   its `receivedBytes` before sending the next chunk. The server rejects gaps,
   overlaps, duplicate chunks, or ranges beyond `totalBytes` with
   `invalid_chunk` and clears the transfer.
4. Commit after exactly `totalBytes` have been acknowledged:

   ```json
   {"v":1,"id":42,"op":"typeCommit"}
   ```

   The firmware then parses and validates the complete ordinary `type` request.
   It must contain `op:"type"` and the same `id` as the transfer. Only a
   successfully validated and queued request returns `accepted`; typing starts
   afterward. Repeating a commit for the accepted ID returns
   `duplicate_ignored`, never a second execution.

Each serialized `typeBegin`, `typeChunk`, and `typeCommit` envelope must fit in
a single GATT Write Request: its encoded byte length must not exceed the
smaller of 480 and the negotiated ATT MTU minus 3. Because the JSON wrapper
escapes `data`, calculate each chunk size from the actual serialized envelope
and negotiated MTU; do not assume that `MTU-3` bytes of original JSON fit in a
chunk. Split at UTF-8 character boundaries. A normal GATT Write Request (not
Write Without Response or a long write) is required for every operation.

An incomplete upload expires 30000 ms after the last accepted begin/chunk and
returns `transfer_timeout`. `cancel` aborts an upload and reports `cancelled`
for its request ID; disconnect, malformed transfer data, invalid offset/length,
and failed final JSON/type validation clear the assembly buffer. `typeCommit`
before all bytes arrive returns `incomplete_transfer` and clears the upload.
Other transfer errors include `transfer_in_progress`, `transfer_not_found`,
and `invalid_length`. No HID action is generated until the entire request has
passed the same validation as an unfragmented `type`.

### USB CDC reverse text channel (extension 1.3)

The base protocol remains `v:1` and `protocolVersion:"1.0"`. Firmware 1.3
advertises `protocolExtensionVersion:"1.3"`; at ATT MTU 500 or greater `info`
also includes `supportsUsbRx:true`. `rxCapabilities` always returns the support
flag, detailed limits, and operation list. All seven
operations below are additive. Older applications can continue using their
existing requests unchanged and may ignore the added fields. The channel is
disabled by default and is independent of USB HID typing and the fragmented
`type` upload.

The existing USB CDC `Serial` port at 115200 baud requires the host to assert
DTR, with RTS disabled, before opening the port. Allow 500 ms after opening for
the connection to stabilize before sending `PASSMGR-PING`. The port accepts
this framing only after an authenticated BLE client enables the receiver:

```text
PASSMGR-RX 1 <totalBytes>\n
<exactly totalBytes bytes of UTF-8 message body>
```

The header is ASCII, ends with LF (`0x0a`), and contains an unsigned decimal
byte count from 0 through 32768. The body immediately follows and is not
modified, interpreted as a firmware command, logged, saved to flash/NVS, or
shown on the LCD. It can contain Unicode, CR/LF, tabs, and arbitrary bytes
including NUL. The count is the UTF-8 byte length, not the character count.
The header and body may arrive in arbitrarily split USB CDC reads. An
incomplete header or body expires after 30000 ms of inactivity. A malformed
header or out-of-range length is rejected before payload allocation. At most
one complete message is queued; a second valid frame is discarded and reports
`rx_busy` without replacing the queued message. Data sent while disabled is
discarded. If a valid frame began while disabled, the firmware retains only
its expected/remaining byte counters and discards the rest of that frame even
if it arrives after `rxEnable`; no payload buffer or BLE event is created.

Outside a framed body, the standalone ASCII line `PASSMGR-PING\n` receives
`PASSMGR-PONG 1.3\n` on CDC. This identity probe is independent of `rxEnable`,
does not change receiver state, and is never forwarded over BLE. The same bytes
inside a declared frame body are ordinary content, not a probe. Existing
diagnostic serial logs remain enabled.

The standalone local CDC line `PASSMGR-BOOTLOADER\n` requests the ROM
bootloader independently of BLE connection or authentication. The entire
line must match exactly; bytes inside a frame, including a discarded frame,
are never interpreted as a service command. Service-command recognition
ignores an overlong line through LF. The firmware responds
`PASSMGR-ERROR BUSY\n` if HID typing or a
queued job, a fragmented type upload, the USB receiver, an incomplete frame,
or a pending RX message is active. The receiver must be disabled first.

When accepted, the firmware blocks new operations, releases HID keys and sends
`PASSMGR-BOOTLOADER-OK\n`. It waits 300 ms after queuing the complete response
before restarting into the bootloader. If the response cannot be queued within
two seconds, the request is cancelled instead of restarting. If an incomplete
frame body times out, or its declared length cannot be represented, the
firmware conservatively rejects bootloader requests until the next hardware
restart because later bytes cannot safely be distinguished from that body.
Cancelled, disabled and rejected frames are discarded through their declared
end. This local USB command does **not** authenticate the computer.

CDC line-state and 1200-baud automatic reboot are disabled because closing a
Windows serial port previously caused an unintended bootloader transition.
Use `.\scripts\enter_bootloader.ps1 -Upload` and confirm the detected device to
enter the bootloader and program it; omit `-Upload` to only display the
bootloader port. The physical BOOT button remains the fallback.

All BLE operations require the existing encrypted, authenticated, bonded BLE
connection and use the existing `Command` Write Request / `Events` notification
characteristics. Subscribe to `Events` before using them. Request an ATT MTU
large enough for the returned metadata; `rxRead` calculates each Base64 chunk
against the actual negotiated MTU and `sendJson`'s 511-byte serialized JSON
limit, and emits each response in one notification. Request an MTU of at least
500 before reading `info` if `supportsUsbRx` is required in that response;
517 is recommended. `rxCapabilities` fits at the existing minimum MTU 483.
Practical `rxRead` use requires `minReadMtu`; actual chunks shrink with the
negotiated MTU. If it cannot fit even a read response, `rxRead` returns
`mtu_too_small` where the envelope can fit.

```json
{"v":1,"id":20,"op":"rxCapabilities"}
```

`rxCapabilities` responds with `code:"rxCapabilities"`,
`protocolExtensionVersion:"1.3"`, `supportsUsbRx:true`, `maxMessageBytes:32768`,
`timeoutMs:30000`, `encoding:"UTF-8"`, the framing string, current `attMtu`,
`maxNotificationBytes` (`min(attMtu-3, 511)`), `maxResponseJsonBytes:511`,
`minReadMtu:138`, CRC32 variant/representation, and the six receiver
operations. It
defines CRC32 as CRC-32/ISO-HDLC (reflected polynomial `0xEDB88320`, initial
and final XOR `0xFFFFFFFF`). CRC values in JSON are unsigned 32-bit integers
in decimal notation.

Enable the receiver explicitly:

```json
{"v":1,"id":21,"op":"rxEnable"}
```

It responds `code:"rx_enabled"`. Bytes already queued in CDC when enabling are
drained first; a partial frame that began while disabled is also discarded
through its declared end before new frames are accepted. Repeating enable is
idempotent and preserves the current receiver state.

`rxStatus` gives a recoverable snapshot even if an asynchronous event was
missed:

```json
{"v":1,"id":22,"op":"rxStatus"}
```

The `rx_status` response contains booleans `enabled`, `receiving`, and
`pending`. A pending message also includes `transferId`, `totalBytes`, and
`crc32`. During an in-progress body it includes `transferId`, `receivedBytes`,
and `totalBytes`; partial headers have no assigned transfer ID yet.

The receiver emits these `Events` notifications, without request IDs:

```json
{"v":1,"type":"rxReceiving","transferId":7,"totalBytes":21}
{"v":1,"type":"rxReady","transferId":7,"totalBytes":21,"crc32":123456789}
{"v":1,"type":"rxError","code":"timeout"}
```

`transferId` is independent of BLE request `id`. A missing event never
consumes the message; query `rxStatus` and then read it explicitly.

`rxRead` reads from an offset in the immutable pending message. The firmware
chooses the largest Base64 fragment that fits one notification; offsets count
original message bytes. Repeating the same request/offset returns the same
data, and reading does not consume any bytes:

```json
{"v":1,"id":23,"op":"rxRead","transferId":7,"offset":0}
```

```json
{"v":1,"id":23,"ok":true,"code":"rx_chunk","transferId":7,"offset":0,"data":"...","nextOffset":200,"eof":false}
```

Decode `data` from Base64 and continue at `nextOffset`. Continue until `eof`
is true, then verify the byte length and CRC32 reported in `rxReady`/`rxStatus`.
An offset beyond the message returns `invalid_offset`; a missing or mismatched
transfer returns `transfer_not_found`.

Commit only after the client has received and validated the complete message:

```json
{"v":1,"id":24,"op":"rxCommit","transferId":7,"totalBytes":21,"crc32":123456789}
```

A matching confirmation responds `code:"rx_committed"` and clears the buffer.
It must match all three transfer metadata values; `invalid_commit` leaves the
message intact. Repeating an exact successful commit is idempotent and also
returns `rx_committed`.

`rxCancel` clears the current partial receive and/or pending message, but keeps
the channel enabled; it responds `rx_cancelled`. `rxDisable` disables the
receiver, clears parser/buffer state, and responds `rx_disabled`. BLE
disconnect or loss of authentication also disables it and securely erases
its RAM buffer.

Receiver errors are returned asynchronously as `rxError` codes: `invalid_header`
(malformed or overlong header/length), `rx_busy` (pending message already
occupies the slot), `insufficient_memory`, and `timeout`. BLE operation errors
include `invalid_offset`, `transfer_not_found`, `invalid_commit`, and
`mtu_too_small`. `rxCancel` and `rxDisable` are safe when no message is active.

On Windows, the supplied `scripts/send_usb_rx.ps1` helper automatically finds
and verifies the dongle; a COM number must not be hard-coded. It enumerates
currently present serial devices with
`Get-PnpDevice -Class Ports -PresentOnly`, then filters their
`DEVPKEY_Device_HardwareIds` for Espressif VID `303A`, PID `1001` or `82C1`,
and CDC interface `MI_01`. It extracts `(COMn)` from the matching device's
`FriendlyName`. The COM number can differ between computers and can change
after the dongle is reprogrammed.

The helper opens the port with `System.IO.Ports.SerialPort` at 115200 baud,
`DtrEnable = $true` and `RtsEnable = $false`, then waits about 500 ms. It sends
`PASSMGR-PING` terminated by LF and waits up to 1800 ms for the exact line
`PASSMGR-PONG 1.3`. Other boot or diagnostic lines on the same port are ignored.
No matching dongle, a busy/inaccessible port, a missing PONG/timeout, and
multiple matching dongles are reported as errors. It deliberately refuses to
choose arbitrarily when more than one matching device is present. The port is
disposed in `finally`, including when probing or sending fails.

Run the helper from the firmware directory. The default sample is multi-line
UTF-8; a custom multi-line message can be sent like this:

```powershell
.\scripts\send_usb_rx.ps1
.\scripts\send_usb_rx.ps1 -Text "Pierwsza linia.`r`nDruga linia: zażółć gęślą jaźń."
```

The helper frames the message as the ASCII header
`PASSMGR-RX 1 <totalBytes>` plus LF, immediately followed by exactly
`totalBytes` bytes of UTF-8 body. `totalBytes` is the encoded byte length, not
the number of characters (for example, Polish letters use multiple UTF-8
bytes). The helper sends the combined frame as bytes and supports up to 32768
body bytes. It uses Windows PnP and .NET serial APIs and does not require
administrator privileges or extra installation.

### `cancel`

```json
{"v":1,"id":6,"op":"cancel"}
```

Requests cancellation of the active or queued typing job. The immediate reply
uses `cancel_requested`; the original `type` request receives `cancelled` when
active typing is stopped, a queued job is discarded, or an incomplete transfer
is aborted.

## Compatibility and extension

The 1.2 and 1.3 extensions are additive: existing operations, UUIDs, request
formats, `v:1`, and the meaning of existing actions remain unchanged. A 1.0,
1.1, or 1.2 client can continue sending the same requests without modification.
New clients should
use the existing one-write format whenever it fits and use the existing three
transfer operations only for larger requests. `maxCommandBytes` (480),
`maxAssembledCommandBytes` (8192), `maxSequenceActions` (32), and `maxDelayMs`
(5000) remain simultaneous limits, regardless of the number of text actions.
Clients should ignore unknown response fields and reject unsupported major
versions. Changes to existing field meaning or action semantics require a new
protocol major version.

## Security and operational notes

- Do not log request payloads, credential strings, or HID text.
- Credentials exist briefly in RAM while queued/typed and are erased from the
  firmware's job and transfer buffers on completion, cancellation, timeout,
  error, or disconnect.
- USB CDC RX payloads exist only in the bounded volatile receive buffer; the
  buffer is wiped on commit, cancellation, disable, timeout, error, or BLE
  disconnect/authentication loss. No RX payload is sent unless the BLE
  connection is still encrypted, authenticated, bonded, and subscribed to
  `Events`.
- BLE pairing must be completed from the intended Android application/device.
  Remove unknown bonds using the phone's Bluetooth settings; v1 intentionally
  has no unauthenticated remote unpair command.
- The dongle types into whichever computer window has focus. Confirm the
  intended target is focused before sending `type`.
- USB HID is enabled at boot but sends no keystrokes until an authenticated
  BLE `type` request is accepted.
