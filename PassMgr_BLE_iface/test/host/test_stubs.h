#pragma once

#include <atomic>
#include <cstring>
#include <string>
#include <vector>
#include <algorithm>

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
std::atomic<bool> bootloaderRequested{false}, cpuCommandInProgress{false};
std::atomic<bool> abortTyping{false}, cancelRequested{false};
std::atomic<bool> eventsSubscribed{true};
std::atomic<uint16_t> negotiatedMtu{517};
std::atomic<uint16_t> connectionHandle{1};
int jobMux = 0;
#define portENTER_CRITICAL(mux) ((void)(mux))
#define portEXIT_CRITICAL(mux) ((void)(mux))
#define portMAX_DELAY 0
#define pdTRUE 1
int typeTransferMutex = 0;
int cpuMutex = 0;
int xSemaphoreTake(int, int) { return pdTRUE; }
void xSemaphoreGive(int) {}
int usbRxMutex = 0;
int usbRxMutexStorage = 0;
void logUsbRxDiagnostic(const char*, char) {}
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
  bool notify(const uint8_t* payload, size_t length, uint16_t) {
    ++notificationCount;
    lastJson.assign(reinterpret_cast<const char*>(payload), length);
    return true;
  }
};
EventCharacteristicMock eventCharacteristicInstance;
EventCharacteristicMock* eventCharacteristic = &eventCharacteristicInstance;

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
std::atomic<bool> usbRxDrainBeforeEnable{false};
enum class UsbServiceReply : uint8_t { None, Busy, Boot };
UsbServiceReply usbServiceReply = UsbServiceReply::None;
size_t usbServiceReplyOffset = 0;
uint32_t usbServiceReplyStartedMs = 0, bootReplySentMs = 0;
bool bootReplySent = false, usbRxBootUnsafe = false;
bool mockCdcConnected = true;
size_t mockCdcWriteLimit = SIZE_MAX;
int mockBootRestarts = 0;
constexpr int RESTART_BOOTLOADER = 1;
bool tud_cdc_n_connected(int) { return mockCdcConnected; }
size_t tud_cdc_n_write(int, const void* data, size_t length) {
  const size_t written = std::min(length, mockCdcWriteLimit);
  Serial.output.append(static_cast<const char*>(data), written);
  return written;
}
void tud_cdc_n_write_flush(int) {}
void usb_persist_restart(int mode) {
  if (mode == RESTART_BOOTLOADER) ++mockBootRestarts;
}
enum class UsbRxParserState : uint8_t { Header, Body, DiscardBody };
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

class CommandCpuGuard {
 public:
  bool ready() const { return true; }
};

class NimBLECharacteristic {
 public:
  std::string value;
  std::string getValue() const { return value; }
};

class NimBLEConnInfo {
 public:
  bool isEncrypted() const { return true; }
  bool isAuthenticated() const { return true; }
  bool isBonded() const { return true; }
  uint16_t getMTU() const { return 517; }
};

class NimBLECharacteristicCallbacks {
 public:
  virtual ~NimBLECharacteristicCallbacks() = default;
  virtual void onWrite(NimBLECharacteristic*, NimBLEConnInfo&) {}
};
