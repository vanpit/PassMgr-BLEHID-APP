# PassMgr BLE / USB HID protocol

Protocol version **1.0** for the LilyGo T-Dongle-S3 firmware. The phone is the
BLE central and sends commands; the dongle is the BLE peripheral and acts as a
USB HID keyboard connected to the computer. BLE is used only for control and
delivery of a user-approved credential entry. The firmware does not save
credentials to flash or print them to the display or serial log.

## Device discovery and connection

- BLE local name: `PassMgr-XXXXXX` (the suffix is derived from the chip ID).
- Filter scan results by the 128-bit service UUID below rather than by name.
- The device starts advertising immediately at boot. Advertising interval is
  20–30 ms; after connection it requests a 7.5–15 ms connection interval.
- The app should request explicit user confirmation before sending `type`;
  the firmware verifies the bonded BLE peer but does not show a second
  per-entry confirmation dialog.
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
- Subscribe to `Events` after connecting. Android applications should request
  an MTU of at least 483 (preferably 517) before sending a maximum-size command.
  A command must fit in one GATT Write Request; long writes are rejected rather
  than interpreted as partial commands.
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

JSON is UTF-8 on the wire, but credential text in v1 is restricted to printable
ASCII (`0x20`–`0x7e`). The target computer must use a keyboard layout compatible
with the USB HID US layout. A command is limited to 480 bytes; the negotiated
ATT MTU must therefore be at least 483. Do not send secrets using Write Without
Response.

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
`invalid_password`, `unsupported_key`, and `unsupported_operation`.

## Operations

### `info`

```json
{"v":1,"id":1,"op":"info"}
```

Returns `code:"info"`, `deviceId`, `deviceName`, `protocolVersion`,
`keyIntervalMs`, `maxCommandBytes`, `maxUsernameBytes`, `maxPasswordBytes`,
and the supported `operations` list.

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
10–500 ms, inclusive. The setting is runtime-only and returns to 50 ms after a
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

`sequence` is an ordered array of 1–8 actions. A `field` action is either
`username` or `password`; each field may occur at most once. A field included
in `sequence` must have a matching string property in the request. Credential
properties not referenced by the sequence are rejected. This supports:

```json
{"v":1,"id":4,"op":"type","username":"alice","sequence":[{"field":"username"}]}
```

```json
{"v":1,"id":5,"op":"type","password":"example-secret","sequence":[{"field":"password"}]}
```

The supported `key` names are `TAB`, `ENTER`, `ESC`, and `BACKSPACE`. Other
keys are rejected. The username limit is 96 bytes and password limit is 256
bytes; NUL, control characters, CR/LF, and non-ASCII text are rejected.

Each character and special key is sent as a separate USB HID action. The
configured interval is observed between actions. Typing is scheduled without
blocking BLE processing. Do not change focus on the computer until the
completion notification arrives. If the BLE connection is lost during typing,
the remaining sequence is discarded and held keys are released.

Request IDs for `type` are deduplicated for the lifetime of the BLE connection:
re-sending the most recently accepted ID returns `duplicate_ignored` and does
not type the credentials again. A new ID is required for a new intentional
entry.

### `cancel`

```json
{"v":1,"id":6,"op":"cancel"}
```

Requests cancellation of the active or queued typing job. The immediate reply
uses `cancel_requested`; the original `type` request receives `cancelled` when
active typing is stopped or a queued job is discarded.

## Compatibility and extension

Version 1 uses the `v` and `op` envelope so future operations can be added
without changing the GATT UUIDs. New operations must use new `op` names and
explicitly documented request/reply fields. Changes to existing field meaning
or action semantics require a new protocol major version. Clients should ignore
unknown response fields and reject unsupported major versions.

## Security and operational notes

- Do not log request payloads, credential strings, or HID text.
- Credentials exist briefly in RAM while queued/typed and are erased from the
  firmware's job buffers on completion, cancellation, or disconnect.
- BLE pairing must be completed from the intended Android application/device.
  Remove unknown bonds using the phone's Bluetooth settings; v1 intentionally
  has no unauthenticated remote unpair command.
- The dongle types into whichever computer window has focus. Confirm the
  intended target is focused before sending `type`.
- USB HID is enabled at boot but sends no keystrokes until an authenticated
  BLE `type` request is accepted.
