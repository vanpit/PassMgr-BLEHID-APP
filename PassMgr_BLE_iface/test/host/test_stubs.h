#pragma once

#include <array>
#include <atomic>
#include <cstring>
#include <string>
#include <vector>
#include <algorithm>
#include "device_settings.h"
#include "bond_management.h"

int mockNvsInitResult = ESP_OK;
extern "C" esp_err_t __real_nvs_flash_init() { return mockNvsInitResult; }

#define KEY_LEFT_GUI 0x83
#define KEY_UP_ARROW 0xDA
#define KEY_DOWN_ARROW 0xD9
#define KEY_LEFT_ARROW 0xD8
#define KEY_RIGHT_ARROW 0xD7
#define KEY_BACKSPACE 0xB2
#define KEY_TAB 0xB3
#define KEY_RETURN 0xB0
#define KEY_ESC 0xB1
#define KEY_INSERT 0xD1
#define KEY_DELETE 0xD4
#define KEY_PAGE_UP 0xD3
#define KEY_PAGE_DOWN 0xD6
#define KEY_HOME 0xD2
#define KEY_END 0xD5
#define KEY_F1 0xC2
#define KEY_F10 0xCB

// Only the US-layout entries used by MAX host tests. Production uses Arduino's table.
constexpr uint8_t SHIFT = 0x80, ALT_GR = 0x40, ISO_REPLACEMENT = 0x32, ISO_KEY = 0x64;
constexpr auto KeyboardLayout_en_US = [] {
  std::array<uint8_t, 128> map{};
  map['a'] = 0x04;
  map['b'] = 0x05;
  map['A'] = SHIFT | 0x04;
  map['Y'] = SHIFT | 0x1c;
  map['W'] = SHIFT | 0x1a;
  map['F'] = SHIFT | 0x09;
  map['h'] = 0x0b;
  map['+'] = SHIFT | 0x2e;
  map['/'] = 0x38;
  map['='] = 0x2e;
  return map;
}();

struct KeyReport {
  uint8_t modifiers{};
  uint8_t reserved{};
  uint8_t keys[6]{};
};

struct KeyboardMock {
  std::vector<uint8_t> writes;
  std::vector<KeyReport> reports;
  size_t releases = 0;
  bool failWrite = false;
  bool failReport = false;
  size_t write(uint8_t key) {
    writes.push_back(key);
    return failWrite ? 0 : 1;
  }
  void releaseAll() { ++releases; }
} keyboard;

#define HID_REPORT_ID_KEYBOARD 1
struct HidMock {
  bool SendReport(uint8_t, const void* data, size_t size) {
    if (size != sizeof(KeyReport)) return false;
    keyboard.reports.push_back(*static_cast<const KeyReport*>(data));
    return !keyboard.failReport;
  }
} shortcutHid;

uint32_t clockMs = 0;
uint32_t millis() { return clockMs; }
std::atomic<bool> connected{true}, authenticated{true}, typing{false};
std::atomic<bool> bleAdvertising{true};
std::atomic<bool> bootloaderRequested{false}, cpuCommandInProgress{false};
std::atomic<bool> abortTyping{false}, cancelRequested{false};
std::atomic<bool> eventsSubscribed{true};
std::atomic<bool> pairingModeActive{false};
std::atomic<bool> pairingEndedByAuthentication{false}, connectionWasBonded{false};
std::atomic<uint32_t> pairingPasskey{0}, pairingStartedMs{0};
bond_management::Snapshot pairingInitialBonds;
bool pairingScreenDrawn = false;
int16_t lastPairingProgressWidth = -1;
uint16_t lastDisplayedState = UINT16_MAX, lastDisplayedInterval = UINT16_MAX;
LcdNotice lcdNotice = LcdNotice::None;
bool lcdNoticeDrawn = false;
uint32_t lcdNoticeStartedMs = 0;
std::atomic<bool> bondSessionRevoked{false}, bondDisconnectPending{false};
std::atomic<uint32_t> bondDisconnectStartedMs{0};
std::atomic<uint16_t> bondDisconnectHandle{UINT16_MAX};
std::atomic<uint16_t> negotiatedMtu{517};
device_settings::Store deviceSettings;
namespace led_status {
bool mockAvailable = true;
unsigned mockIdentifications = 0, mockErrors = 0;
bool available() { return mockAvailable; }
void identify() { ++mockIdentifications; }
void communicationError() { ++mockErrors; }
}
bool mockSecure = true;
uint16_t mockMtu = 517;
std::atomic<uint16_t> connectionHandle{1};
int jobMux = 0;
using portMUX_TYPE = int;
#define portMUX_INITIALIZER_UNLOCKED 0
#define portENTER_CRITICAL(mux) ((void)(mux))
#define portEXIT_CRITICAL(mux) ((void)(mux))
bool mockCriticalAvailable = true;
#define portTRY_ENTER_CRITICAL(mux, timeout) ((void)(mux), (void)(timeout), mockCriticalAvailable)
#define portMAX_DELAY -1
#define pdTRUE 1
#define CONFIG_TINYUSB_CDC_TX_BUFSIZE 64
#define log_e(...) ((void)0)
int typeTransferMutex = 1;
int cpuMutex = 0;
constexpr int LOW = 0, HIGH = 1;
constexpr int INPUT_PULLUP = 2;
constexpr int kBootButtonPin = 0;
constexpr uint32_t PAIRING_TIMEOUT_MS = 60000;
constexpr uint32_t LCD_DISCONNECT_TIMEOUT_MS = 30000;
int mockButtonState = HIGH;
int digitalRead(int) { return mockButtonState; }
void pinMode(int, int) {}
bool ensureActiveCpu() { return true; }
uint32_t generatePairingPasskey() { return 123456; }
void cancelLcdTimer() {}
void startLcdTimer(uint32_t) {}
void lcdRequestWake() {}
constexpr int TFT_BLACK = 0, TFT_WHITE = 1, TFT_YELLOW = 2, TFT_CYAN = 3;
constexpr int TFT_GREEN = 4, TFT_RED = 5, TFT_DARKGREY = 6;
struct DisplayMock {
  std::string text;
  void fillScreen(int) { text.clear(); }
  void fillRect(int, int, int, int, int) {}
  int16_t width() { return 160; }
  int16_t textWidth(const char* label) { return static_cast<int16_t>(strlen(label) * 6); }
  void setTextSize(int) {}
  void setTextColor(int, int) {}
  void setCursor(int, int) {}
  void print(const char* value) { text += value; }
  void println(const char* value) { text += value; text += '\n'; }
  void printf(const char*, unsigned) {}
} display;
DisplayMock& lcdDisplay() { return display; }
void drawPairingScreen(uint32_t) {
  if (!pairingScreenDrawn) {
    display.fillScreen(TFT_BLACK);
    display.println("BLE PAIRING");
    pairingScreenDrawn = true;
  }
}
void disableUsbRxOnDisconnect();
bool mockRxMutexBusy = false;
int mockBootBusyMutex = -1;
int xSemaphoreTake(int handle, int timeout) {
  return timeout == 0 && (handle == mockBootBusyMutex || (handle == 2 && mockRxMutexBusy))
      ? 0 : pdTRUE;
}
void xSemaphoreGive(int) {}
int usbRxMutex = 2;
int usbRxMutexStorage = 0;
void logUsbRxDiagnostic(const char*, char) {}
bool logUsbCdc(const char*, ...);
class UsbRxDiagnosticScope {
 public:
  explicit UsbRxDiagnosticScope(const char*) {}
};
extern std::string lastJson;
struct SerialMock {
  std::vector<uint8_t> input;
  size_t inputOffset = 0;
  std::string output;
  int available() const { return static_cast<int>(input.size() - inputOffset); }
  int read() {
    return inputOffset < input.size() ? input[inputOffset++] : -1;
  }
  void print(const char* value) { output += value; }
  void println(const char* value) {
    output += value;
    output += '\n';
  }
  void feed(const std::string& value) {
    input.insert(input.end(), value.begin(), value.end());
  }
  void clear() {
    input.clear();
    inputOffset = 0;
    output.clear();
  }
} Serial;
struct EventCharacteristicMock {
  size_t notificationCount = 0;
  bool fail = false;
  bool notify(const uint8_t* payload, size_t length, uint16_t) {
    ++notificationCount;
    if (fail) return false;
    lastJson.assign(reinterpret_cast<const char*>(payload), length);
    return true;
  }
};
EventCharacteristicMock eventCharacteristicInstance;
EventCharacteristicMock* eventCharacteristic = &eventCharacteristicInstance;
class NimBLEConnInfo;
struct BondServerMock {
  int disconnects = 0;
  bool fail = false;
  bool disconnect(uint16_t) { ++disconnects; return !fail; }
  bool disconnect(NimBLEConnInfo&) { ++disconnects; return !fail; }
  void updateConnParams(uint16_t, uint16_t, uint16_t, uint16_t, uint16_t) {}
};
using NimBLEServer = BondServerMock;
BondServerMock bondServer;
BondServerMock* bleServer = &bondServer;

struct NimBLEAddressMock {
  ble_addr_t address{};
  const ble_addr_t* getBase() const { return &address; }
};
using NimBLEAddress = NimBLEAddressMock;
ble_addr_t mockCurrentAddress{};
ble_addr_t mockOtaAddress{};

TypeJob pendingJob{}, activeJob{};
bool hasPendingJob = false, hasActiveJob = false;
uint8_t activeActionIndex = 0;
size_t activeTextIndex = 0;
uint32_t lastKeyAt = 0;
bool hasTypedKey = false, delayActive = false;
uint32_t delayStartedAt = 0, lastTypeRequestId = 0;
char typeTransferBuffer[kMaxAssembledCommandBytes + 1]{};
bool typeTransferActive = false;
uint32_t typeTransferId = 0;
size_t typeTransferExpectedBytes = 0, typeTransferReceivedBytes = 0;
uint32_t typeTransferLastActivityMs = 0;
std::atomic<bool> usbRxEnabled{false};
std::atomic<bool> ledAiShell{false}, ledReceivingBody{false};
std::atomic<bool> usbRxDrainBeforeEnable{false};
std::atomic<bool> usbRxSessionEnded{false};
std::atomic<bool> usbRxOverflow{false};
using esp_event_base_t = const char*;
constexpr int ARDUINO_USB_CDC_LINE_STATE_EVENT = 1;
constexpr int ARDUINO_USB_CDC_RX_OVERFLOW_EVENT = 2;
struct arduino_usb_cdc_event_data_t {
  struct { bool dtr; bool rts; } line_state;
};
enum class UsbServiceReply : uint8_t { None, Busy, Boot, BootDisabled };
UsbServiceReply usbServiceReply = UsbServiceReply::None;
bool usbServiceReplyQueued = false;
uint32_t usbServiceReplyStartedMs = 0, bootReplySentMs = 0;
bool bootReplySent = false, usbRxBootUnsafe = false;
bool mockCdcConnected = true;
size_t mockCdcWriteLimit = SIZE_MAX;
size_t mockCdcWriteAvailable = 64;
size_t mockCdcWriteCalls = 0, mockCdcFlushCalls = 0, mockCdcClearCalls = 0;
size_t mockCdcFlushResult = 64;
bool mockCdcClearResult = true;
bool mockCdcDisconnectOnWrite = false, mockCdcSessionEndOnWrite = false;
bool mockCdcPaused = false;
void passmgr_cdc_block_tx() { mockCdcPaused = true; }
bool passmgr_cdc_tx_paused() { return mockCdcPaused; }
void observeUsbCdcSessionEnd();
void emitCdcSessionEnd() {
  passmgr_cdc_block_tx();
  observeUsbCdcSessionEnd();
}
extern std::atomic<uint32_t> usbCdcSession;
int mockBootRestarts = 0;
constexpr int RESTART_BOOTLOADER = 1;
bool tud_cdc_n_connected(int) { return mockCdcConnected; }
uint8_t tud_cdc_n_get_line_state(int) { return mockCdcConnected ? 1 : 0; }
uint32_t tud_cdc_n_available(int) { return 0; }
uint32_t esp_get_free_heap_size() { return 100000; }
uint32_t esp_get_minimum_free_heap_size() { return 90000; }
enum esp_reset_reason_t {
  ESP_RST_UNKNOWN, ESP_RST_POWERON, ESP_RST_EXT, ESP_RST_SW, ESP_RST_PANIC,
  ESP_RST_INT_WDT, ESP_RST_TASK_WDT, ESP_RST_WDT, ESP_RST_DEEPSLEEP,
  ESP_RST_BROWNOUT, ESP_RST_SDIO, ESP_RST_USB, ESP_RST_JTAG, ESP_RST_EFUSE,
  ESP_RST_PWR_GLITCH, ESP_RST_CPU_LOCKUP
};
esp_reset_reason_t esp_reset_reason() { return ESP_RST_POWERON; }
size_t tud_cdc_n_write(int, const void* data, size_t length) {
  ++mockCdcWriteCalls;
  const size_t written = std::min(length, mockCdcWriteLimit);
  Serial.output.append(static_cast<const char*>(data), written);
  if (mockCdcDisconnectOnWrite) mockCdcConnected = false;
  if (mockCdcSessionEndOnWrite) ++usbCdcSession;
  return written;
}
size_t tud_cdc_n_write_available(int) { return mockCdcWriteAvailable; }
size_t tud_cdc_n_write_flush(int) {
  ++mockCdcFlushCalls;
  return mockCdcFlushResult;
}
bool tud_cdc_n_write_clear(int) {
  ++mockCdcClearCalls;
  if (mockCdcClearResult) mockCdcPaused = false;
  return mockCdcClearResult;
}
void usb_persist_restart(int mode) {
  if (mode == RESTART_BOOTLOADER) ++mockBootRestarts;
}
enum class UsbRxParserState : uint8_t { Header, Body, DiscardBody, DiscardHeader, Quarantine };
UsbRxParserState usbRxParserState = UsbRxParserState::Header;
char usbRxHeader[kUsbRxHeaderCapacity]{};
size_t usbRxHeaderLength = 0;
char usbRxPingProbe[kUsbRxHeaderCapacity]{};
size_t usbRxPingProbeLength = 0;
bool usbRxPingProbeOverflow = false;
bool usbRxDiscardOnly = false;
uint8_t* usbRxBuffer = nullptr;
size_t usbRxExpectedBytes = 0, usbRxReceivedBytes = 0;
bool usbRxPending = false;
uint32_t usbRxTransferId = 0, usbRxPendingTransferId = 0;
size_t usbRxPendingBytes = 0;
uint32_t usbRxPendingCrc32 = 0, usbRxNextTransferId = 0;
uint32_t usbRxLastActivityMs = 0, usbRxCrc32 = 0;
uint32_t usbRxLastCommittedId = 0, usbRxLastCommittedCrc32 = 0;
size_t usbRxLastCommittedBytes = 0;
char deviceId[] = "A1B2C3D4E5F6";
char deviceName[] = "PassMgr-ABCDEF";
std::vector<std::string> events;
std::string lastJson;

void sendResponse(uint32_t, bool, const char* code) { events.emplace_back(code); }
void sendJson(JsonDocument& document) {
  events.emplace_back(document["code"].as<const char*>());
  lastJson.clear();
  serializeJson(document, lastJson);
}
void publishStatus() {}
void sendStatusEvent() {}

bool mockCpuReady = true;
int mockCpuAcquires = 0;
class CommandCpuGuard {
 public:
  CommandCpuGuard() { ++mockCpuAcquires; }
  bool ready() const { return mockCpuReady; }
};

class NimBLECharacteristic {
 public:
  std::string value;
  std::string getValue() const { return value; }
};

class NimBLEConnInfo {
 public:
  bool isEncrypted() const { return mockSecure; }
  bool isAuthenticated() const { return mockSecure; }
  bool isBonded() const { return mockSecure; }
  uint16_t getMTU() const { return mockMtu; }
  NimBLEAddressMock getIdAddress() const { return {mockCurrentAddress}; }
  NimBLEAddressMock getAddress() const { return {mockOtaAddress}; }
  uint16_t getConnHandle() const { return connectionHandle.load(); }
};

class NimBLEDevice {
 public:
  static bool isBonded(const NimBLEAddress& address) {
    return std::any_of(mockBonds.begin(), mockBonds.end(),
                       [&](const ble_addr_t& bond) {
                         return bond_management::equal(bond, *address.getBase());
                       });
  }
  static void startAdvertising() {}
};

class NimBLEServerCallbacks {
 public:
  virtual ~NimBLEServerCallbacks() = default;
  virtual void onConnect(NimBLEServer*, NimBLEConnInfo&) {}
  virtual void onDisconnect(NimBLEServer*, NimBLEConnInfo&, int) {}
  virtual uint32_t onPassKeyDisplay() { return 0; }
  virtual void onAuthenticationComplete(NimBLEConnInfo&) {}
};

class NimBLECharacteristicCallbacks {
 public:
  virtual ~NimBLECharacteristicCallbacks() = default;
  virtual void onWrite(NimBLECharacteristic*, NimBLEConnInfo&) {}
};
