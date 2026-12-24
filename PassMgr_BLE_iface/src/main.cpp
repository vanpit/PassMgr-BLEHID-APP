#include <Arduino.h>
#include <ArduinoJson.h>
#include <TFT_eSPI.h>
#include <NimBLEDevice.h>
#include <USB.h>
#include <USBHIDKeyboard.h>
#include <keyboardLayout/KeyboardLayout.h>
#include <esp32-hal-tinyusb.h>
#include <esp_heap_caps.h>
#include <esp_random.h>
#include <esp_system.h>
#include "device_settings.h"
#include "firmware_version.h"
#include "led_status.h"
#include "bond_management.h"
#include "cdc_tx_guard.h"
#include "boot_trace.h"

#include <atomic>
#include <cstdarg>
#include <cstddef>
#include <cstdlib>
#include <cstring>

// Register CDC after the core's USB event loop exists, but before USB.begin().
USBCDC& passMgrSerial() {
  static USBCDC serial(0);
  return serial;
}
#undef Serial
#define Serial passMgrSerial()

namespace {

constexpr char kDevicePrefix[] = "PassMgr-";
constexpr char kServiceUuid[] = "31d584b1-6409-42fb-8a37-c08bbc5dc9f4";
constexpr char kCommandUuid[] = "31d584b2-6409-42fb-8a37-c08bbc5dc9f4";
constexpr char kEventUuid[] = "31d584b3-6409-42fb-8a37-c08bbc5dc9f4";
constexpr char kStatusUuid[] = "31d584b4-6409-42fb-8a37-c08bbc5dc9f4";

constexpr uint8_t kBacklightPin = 38;
constexpr uint8_t kBootButtonPin = 0;
constexpr size_t kMaxCommandBytes = 480;
constexpr size_t kMaxUsernameBytes = 96;
constexpr size_t kMaxPasswordBytes = 256;
constexpr size_t kMaxCustomTextBytes = 256;
constexpr size_t kMaxInlineTextBytes = 256;
constexpr size_t kMaxActions = 32;
constexpr size_t kMaxAssembledCommandBytes = 8192;
constexpr size_t kMaxUsbRxMessageBytes = 32768;
constexpr uint16_t kMinFragmentMtu = 81;
constexpr uint16_t kMaxDelayMs = 5000;
constexpr uint32_t kTypeTransferTimeoutMs = 30000;
constexpr uint32_t kUsbRxInactivityTimeoutMs = 5000;
constexpr uint32_t kBootReplyTimeoutMs = 2000;
constexpr uint32_t kBootReplyGraceMs = 300;
constexpr size_t kUsbCdcTxLineCapacity = 256;
constexpr size_t kUsbCdcTxBytesPerLoop = 64;
constexpr uint32_t kUsbCdcTxTimeoutMs = 5000;
constexpr size_t kUsbRxBytesPerLoop = 128;
constexpr size_t kUsbRxHeaderCapacity = 48;
constexpr size_t kUsbRxMaxChunkBytes = 360;
constexpr uint16_t kDefaultKeyIntervalMs = 50;
constexpr uint16_t kMinKeyIntervalMs = 5;
constexpr uint16_t kMaxKeyIntervalMs = 500;
constexpr uint32_t kCpuActiveMhz = 240;
constexpr uint32_t kCpuIdleMhz = 80;
constexpr uint32_t kCpuCommandWaitMs = 1000;

// LCD power management timeouts.
constexpr uint32_t LCD_STARTUP_TIMEOUT_MS = 300000;    // No app connection since boot.
constexpr uint32_t LCD_DISCONNECT_TIMEOUT_MS = 30000;  // Grace period after disconnect.
constexpr uint32_t PAIRING_TIMEOUT_MS = 60000;
constexpr uint32_t kButtonDebounceMs = 35;
constexpr uint32_t kSettingsResetHoldMs = 15000;
// ST7735 datasheet: minimum 120 ms between SLPIN and SLPOUT, and 120 ms after
// SLPOUT before the panel output is stable.
constexpr uint32_t kLcdSleepInSettleMs = 120;
constexpr uint32_t kLcdSleepOutSettleMs = 120;

enum class ActionKind : uint8_t {
  Username,
  Password,
  CustomText,
  Key,
  Delay,
  Shortcut,
  Text
};

struct TypeAction {
  ActionKind kind;
  uint8_t key;
  uint16_t delayMs;
  uint16_t textOffset;
  uint8_t modifiers;
};

struct TypeJob {
  uint32_t requestId;
  uint8_t actionCount;
  TypeAction actions[kMaxActions];
  char username[kMaxUsernameBytes + 1];
  char password[kMaxPasswordBytes + 1];
  char customText[kMaxCustomTextBytes + 1];
  char* inlineText;
  size_t inlineTextBytes;
};

TFT_eSPI& lcdDisplay() {
  static TFT_eSPI display;
  return display;
}
USBHIDKeyboard keyboard;
USBHID shortcutHid;
device_settings::Store deviceSettings;
NimBLEServer* bleServer = nullptr;
NimBLECharacteristic* commandCharacteristic = nullptr;
NimBLECharacteristic* eventCharacteristic = nullptr;
NimBLECharacteristic* statusCharacteristic = nullptr;

std::atomic<bool> connected{false};
std::atomic<bool> eventsSubscribed{false};
std::atomic<bool> authenticated{false};
std::atomic<bool> typing{false};
std::atomic<bool> bleAdvertising{false};
std::atomic<bool> abortTyping{false};
std::atomic<bool> cancelRequested{false};
std::atomic<bool> pairingModeActive{false};
std::atomic<bool> pairingEndedByAuthentication{false};
std::atomic<bool> connectionWasBonded{false};
std::atomic<bool> bondSessionRevoked{false};
std::atomic<bool> bondDisconnectPending{false};
std::atomic<uint32_t> bondDisconnectStartedMs{0};
std::atomic<uint16_t> bondDisconnectHandle{UINT16_MAX};
std::atomic<uint16_t> keyIntervalMs{kDefaultKeyIntervalMs};
std::atomic<uint16_t> connectionHandle{UINT16_MAX};
std::atomic<uint16_t> negotiatedMtu{23};
std::atomic<uint32_t> pairingPasskey{0};
std::atomic<uint32_t> pairingStartedMs{0};
bond_management::Snapshot pairingInitialBonds;

portMUX_TYPE jobMux = portMUX_INITIALIZER_UNLOCKED;
TypeJob pendingJob{};
bool hasPendingJob = false;
TypeJob activeJob{};
bool hasActiveJob = false;
uint8_t activeActionIndex = 0;
size_t activeTextIndex = 0;
uint32_t lastKeyAt = 0;
bool hasTypedKey = false;
bool delayActive = false;
uint32_t delayStartedAt = 0;
uint32_t lastTypeRequestId = 0;
char deviceId[13]{};
char deviceName[24]{};
uint16_t lastDisplayedState = UINT16_MAX;
uint16_t lastDisplayedInterval = UINT16_MAX;
bool pairingScreenDrawn = false;
int16_t lastPairingProgressWidth = -1;
enum class LcdNotice : uint8_t { None, PairingLocked, SettingsReset, SettingsResetFailed };
LcdNotice lcdNotice = LcdNotice::None;
bool lcdNoticeDrawn = false;
uint32_t lcdNoticeStartedMs = 0;

StaticSemaphore_t cpuMutexStorage;
SemaphoreHandle_t cpuMutex = nullptr;
StaticSemaphore_t typeTransferMutexStorage;
SemaphoreHandle_t typeTransferMutex = nullptr;
char typeTransferBuffer[kMaxAssembledCommandBytes + 1]{};
bool typeTransferActive = false;
uint32_t typeTransferId = 0;
size_t typeTransferExpectedBytes = 0;
size_t typeTransferReceivedBytes = 0;
uint32_t typeTransferLastActivityMs = 0;
StaticSemaphore_t usbRxMutexStorage;
SemaphoreHandle_t usbRxMutex = nullptr;
std::atomic<bool> usbRxEnabled{false};
std::atomic<bool> ledAiShell{false};
std::atomic<bool> ledReceivingBody{false};
std::atomic<bool> usbRxDrainBeforeEnable{false};
std::atomic<bool> usbRxSessionEnded{false};
std::atomic<bool> usbRxOverflow{false};
std::atomic<bool> bootloaderRequested{false};
enum class UsbServiceReply : uint8_t { None, Busy, Boot, BootDisabled };
UsbServiceReply usbServiceReply = UsbServiceReply::None;
bool usbServiceReplyQueued = false;
uint32_t usbServiceReplyStartedMs = 0;
uint32_t bootReplySentMs = 0;
bool bootReplySent = false;
bool usbRxBootUnsafe = false;
enum class UsbRxParserState : uint8_t { Header, Body, DiscardBody, DiscardHeader, Quarantine };
UsbRxParserState usbRxParserState = UsbRxParserState::Header;
char usbRxHeader[kUsbRxHeaderCapacity]{};
size_t usbRxHeaderLength = 0;
char usbRxPingProbe[kUsbRxHeaderCapacity]{};
size_t usbRxPingProbeLength = 0;
bool usbRxPingProbeOverflow = false;
bool usbRxDiscardOnly = false;
uint8_t* usbRxBuffer = nullptr;
size_t usbRxExpectedBytes = 0;
size_t usbRxReceivedBytes = 0;
bool usbRxPending = false;
uint32_t usbRxTransferId = 0;
uint32_t usbRxPendingTransferId = 0;
size_t usbRxPendingBytes = 0;
uint32_t usbRxPendingCrc32 = 0;
uint32_t usbRxNextTransferId = 0;
uint32_t usbRxLastActivityMs = 0;
uint32_t usbRxCrc32 = 0;
uint32_t usbRxLastCommittedId = 0;
size_t usbRxLastCommittedBytes = 0;
uint32_t usbRxLastCommittedCrc32 = 0;
enum class UsbCdcTxKind : uint8_t { Protocol, Diagnostic, BootReply };
struct UsbCdcTxLine {
  char data[kUsbCdcTxLineCapacity]{};
  size_t length = 0;
  size_t offset = 0;
  uint32_t session = 0;
  uint32_t queuedMs = 0;
  UsbCdcTxKind kind = UsbCdcTxKind::Protocol;
};
template <size_t Capacity>
struct UsbCdcTxQueue {
  UsbCdcTxLine lines[Capacity]{};
  size_t head = 0;
  size_t count = 0;
  bool push(const UsbCdcTxLine& line) {
    if (count == Capacity) return false;
    lines[(head + count) % Capacity] = line;
    ++count;
    return true;
  }
  bool pop(UsbCdcTxLine& line) {
    if (count == 0) return false;
    line = lines[head];
    lines[head] = {};
    head = (head + 1) % Capacity;
    --count;
    return true;
  }
};
portMUX_TYPE usbCdcTxMux = portMUX_INITIALIZER_UNLOCKED;
UsbCdcTxQueue<6> usbCdcProtocolTx;
UsbCdcTxQueue<2> usbCdcDiagnosticTx;
UsbCdcTxLine usbCdcActiveTx;
std::atomic<bool> usbCdcDiscardUnstartedDiagnostic{false};
std::atomic<uint32_t> usbCdcSession{0};
std::atomic<bool> usbCdcTxConnected{false};
std::atomic<uint32_t> usbCdcTxQueueFull{0}, usbCdcTxUnavailable{0};
std::atomic<uint32_t> usbCdcTxShortWrites{0}, usbCdcTxZeroWrites{0};
std::atomic<uint32_t> usbCdcTxExpired{0}, usbCdcTxCancelled{0};
std::atomic<uint32_t> usbCdcTxPartialExpired{0};
std::atomic<uint32_t> usbCdcTxDroppedLogs{0}, usbCdcTxFlushDeferred{0};
std::atomic<uint32_t> usbCdcTxClearFailed{0}, usbCdcTxInvalidLines{0};
std::atomic<uint32_t> usbCdcObservedSession{0};
std::atomic<bool> usbCdcTxFaulted{false};
bool usbCdcTxNeedsClear = false;
std::atomic<uint32_t> usbLoopIterations{0}, usbCdcActiveRemaining{0};
std::atomic<uint32_t> usbCdcPings{0}, usbCdcPongs{0}, usbCdcAcks{0}, usbCdcNaks{0};
std::atomic<uint32_t> usbCdcOverflows{0}, usbCdcInterrupted{0}, usbCdcTimeouts{0};
// Written by setup before starting BLE; the mount timestamp is written by the USB event task.
bool usbStarted = false;
uint32_t usbBeginMs = 0;
uint32_t usbReadyMs = 0;
constexpr uint32_t kUsbNotMounted = UINT32_MAX;
std::atomic<uint32_t> firstUsbMountedMs{kUsbNotMounted};
bool logUsbCdc(const char* format, ...);
std::atomic<bool> cpuCommandRequest{false};
std::atomic<bool> cpuCommandInProgress{false};
bool cpuIdleDisabled = false;
bool cpuActiveFailed = false;

// Only the Arduino loop changes the clock. The mutex also prevents a clock
// transition while the NimBLE host is processing a command.
bool setCpuFrequency(uint32_t mhz) {
  const uint32_t before = getCpuFrequencyMhz();
  if (before == mhz) {
    return true;
  }
  const bool changed = setCpuFrequencyMhz(mhz);
  const uint32_t after = getCpuFrequencyMhz();
  if (changed && after == mhz) {
    logUsbCdc("PassMgr CPU: %lu -> %lu MHz",
                  static_cast<unsigned long>(before),
                  static_cast<unsigned long>(after));
    return true;
  }

  cpuIdleDisabled = true;
  logUsbCdc("PassMgr CPU: failed to set %lu MHz (actual %lu MHz)",
                static_cast<unsigned long>(mhz),
                static_cast<unsigned long>(after));
  if (after != kCpuActiveMhz) {
    const bool restored = setCpuFrequencyMhz(kCpuActiveMhz);
    const uint32_t actual = getCpuFrequencyMhz();
    logUsbCdc("PassMgr CPU: fallback to %lu MHz %s (actual %lu MHz)",
                  static_cast<unsigned long>(kCpuActiveMhz),
                  restored && actual == kCpuActiveMhz ? "succeeded" : "failed",
                  static_cast<unsigned long>(actual));
  }
  return getCpuFrequencyMhz() == mhz;
}

bool ensureActiveCpu() {
  xSemaphoreTake(cpuMutex, portMAX_DELAY);
  const bool active = setCpuFrequency(kCpuActiveMhz);
  xSemaphoreGive(cpuMutex);
  cpuActiveFailed = !active;
  return active;
}

void serviceCpuCommandRequest() {
  if (cpuCommandRequest.load()) {
    ensureActiveCpu();
    cpuCommandRequest.store(false);
  }
}

class CommandCpuGuard {
 public:
  CommandCpuGuard() {
    cpuCommandInProgress.store(true);
    xSemaphoreTake(cpuMutex, portMAX_DELAY);
    if (getCpuFrequencyMhz() != kCpuActiveMhz) {
      cpuCommandRequest.store(true);
      xSemaphoreGive(cpuMutex);
      const uint32_t started = millis();
      while (cpuCommandRequest.load()) {
        if (millis() - started >= kCpuCommandWaitMs) {
          logUsbCdc("PassMgr CPU: command wait timed out");
          return;
        }
        delay(1);
      }
      xSemaphoreTake(cpuMutex, portMAX_DELAY);
    }
    if (getCpuFrequencyMhz() == kCpuActiveMhz) {
      locked_ = true;
    } else {
      xSemaphoreGive(cpuMutex);
      logUsbCdc("PassMgr CPU: command rejected without active frequency");
    }
  }

  ~CommandCpuGuard() {
    if (locked_) {
      xSemaphoreGive(cpuMutex);
    }
    cpuCommandInProgress.store(false);
  }

  bool ready() const { return locked_; }

 private:
  bool locked_ = false;
};

void wipeMemory(void* data, size_t length) {
  volatile uint8_t* bytes = static_cast<volatile uint8_t*>(data);
  for (size_t i = 0; i < length; ++i) {
    bytes[i] = 0;
  }
}

void clearInlineText(char* text, size_t length) {
  if (text != nullptr) {
    wipeMemory(text, length);
    free(text);
  }
}

void clearJob(TypeJob& job) {
  clearInlineText(job.inlineText, job.inlineTextBytes);
  wipeMemory(&job, sizeof(job));
}

class SecureJsonAllocator final : public ArduinoJson::Allocator {
  struct alignas(max_align_t) Block {
    size_t size;
  };

 public:
  void* allocate(size_t size) override {
    if (size > SIZE_MAX - sizeof(Block)) {
      return nullptr;
    }
    Block* block = static_cast<Block*>(malloc(sizeof(Block) + size));
    if (block == nullptr) {
      return nullptr;
    }
    block->size = size;
    return block + 1;
  }

  void deallocate(void* pointer) override {
    if (pointer == nullptr) {
      return;
    }
    Block* block = static_cast<Block*>(pointer) - 1;
    wipeMemory(pointer, block->size);
    free(block);
  }

  void* reallocate(void* pointer, size_t size) override {
    if (pointer == nullptr) {
      return allocate(size);
    }
    if (size == 0) {
      deallocate(pointer);
      return nullptr;
    }
    Block* oldBlock = static_cast<Block*>(pointer) - 1;
    void* replacement = allocate(size);
    if (replacement == nullptr) {
      return nullptr;
    }
    memcpy(replacement, pointer, size < oldBlock->size ? size : oldBlock->size);
    deallocate(pointer);
    return replacement;
  }
};

void clearPayload(std::string& payload) {
  volatile char* bytes = payload.empty() ? nullptr : &payload[0];
  for (size_t i = 0; i < payload.size(); ++i) {
    bytes[i] = 0;
  }
}

void clearTypeTransferLocked() {
  volatile char* bytes = typeTransferBuffer;
  for (size_t i = 0; i <= typeTransferReceivedBytes; ++i) {
    bytes[i] = 0;
  }
  typeTransferActive = false;
  typeTransferId = 0;
  typeTransferExpectedBytes = 0;
  typeTransferReceivedBytes = 0;
  typeTransferLastActivityMs = 0;
}

bool queueTypeJob(TypeJob& job) {
  bool queued = false;
  portENTER_CRITICAL(&jobMux);
  if (!hasPendingJob && !typing.load()) {
    memcpy(&pendingJob, &job, sizeof(pendingJob));
    job.inlineText = nullptr;
    job.inlineTextBytes = 0;
    hasPendingJob = true;
    queued = true;
  }
  portEXIT_CRITICAL(&jobMux);
  return queued;
}

void clearPendingJob() {
  char* text = nullptr;
  size_t textBytes = 0;
  portENTER_CRITICAL(&jobMux);
  text = pendingJob.inlineText;
  textBytes = pendingJob.inlineTextBytes;
  wipeMemory(&pendingJob, sizeof(pendingJob));
  hasPendingJob = false;
  portEXIT_CRITICAL(&jobMux);
  clearInlineText(text, textBytes);
}

uint32_t cancelPendingJob() {
  uint32_t requestId = 0;
  char* text = nullptr;
  size_t textBytes = 0;
  portENTER_CRITICAL(&jobMux);
  if (hasPendingJob) {
    requestId = pendingJob.requestId;
    text = pendingJob.inlineText;
    textBytes = pendingJob.inlineTextBytes;
    wipeMemory(&pendingJob, sizeof(pendingJob));
    hasPendingJob = false;
  }
  portEXIT_CRITICAL(&jobMux);
  clearInlineText(text, textBytes);
  return requestId;
}

bool hasPendingTypeJob() {
  portENTER_CRITICAL(&jobMux);
  const bool pending = hasPendingJob;
  portEXIT_CRITICAL(&jobMux);
  return pending;
}

void sendJson(JsonDocument& document) {
  if (eventCharacteristic == nullptr || !connected.load() || !eventsSubscribed.load()) {
    return;
  }
  char payload[512]{};
  const size_t length = serializeJson(document, payload, sizeof(payload));
  if (length == 0 || length >= sizeof(payload)) {
    return;
  }
  if (!eventCharacteristic->notify(reinterpret_cast<const uint8_t*>(payload), length,
                                   connectionHandle.load())) {
    logUsbCdc("PassMgr event notification failed");
  }
}

void sendResponse(uint32_t requestId, bool ok, const char* code) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = ok;
  response["code"] = code;
  sendJson(response);
}

bool queueUsbCdcLine(const char* data, size_t length, UsbCdcTxKind kind,
                     uint32_t session = usbCdcSession.load()) {
  if (kind == UsbCdcTxKind::Diagnostic && !deviceSettings.cdcDiagnosticsEnabled()) return false;
  if (!usbCdcTxConnected.load() || session != usbCdcSession.load()) {
    ++usbCdcTxUnavailable;
    if (kind == UsbCdcTxKind::Diagnostic) ++usbCdcTxDroppedLogs;
    return false;
  }
  if (length == 0 || length >= kUsbCdcTxLineCapacity || data[length - 1] != '\n') {
    if (kind == UsbCdcTxKind::Diagnostic) ++usbCdcTxDroppedLogs;
    else ++usbCdcTxInvalidLines;
    return false;
  }
  UsbCdcTxLine line;
  memcpy(line.data, data, length);
  line.length = length;
  line.session = session;
  line.queuedMs = millis();
  line.kind = kind;
  portENTER_CRITICAL(&usbCdcTxMux);
  const bool disabled = kind == UsbCdcTxKind::Diagnostic &&
                        !deviceSettings.cdcDiagnosticsEnabled();
  const bool queued = !disabled && (kind == UsbCdcTxKind::Diagnostic
                          ? usbCdcDiagnosticTx.push(line)
                          : usbCdcProtocolTx.push(line));
  portEXIT_CRITICAL(&usbCdcTxMux);
  if (disabled) return false;
  if (!queued) {
    if (kind == UsbCdcTxKind::Diagnostic) ++usbCdcTxDroppedLogs;
    else ++usbCdcTxQueueFull;
  }
  return queued;
}

bool logUsbCdc(const char* format, ...) {
  if (!deviceSettings.cdcDiagnosticsEnabled()) return false;
  char line[kUsbCdcTxLineCapacity];
  const int prefix = snprintf(line, sizeof(line), "CDC t=%lu ",
                              static_cast<unsigned long>(millis()));
  if (prefix < 0 || static_cast<size_t>(prefix) >= sizeof(line) - 1) {
    ++usbCdcTxDroppedLogs;
    return false;
  }
  va_list args;
  va_start(args, format);
  const int body = vsnprintf(line + prefix, sizeof(line) - prefix - 1, format, args);
  va_end(args);
  if (body < 0 || static_cast<size_t>(body) >= sizeof(line) - prefix - 1) {
    ++usbCdcTxDroppedLogs;
    return false;
  }
  const size_t length = static_cast<size_t>(prefix + body);
  line[length] = '\n';
  return queueUsbCdcLine(line, length + 1, UsbCdcTxKind::Diagnostic);
}

void finishUsbCdcTxLine(bool queuedToUsb) {
  if (usbCdcActiveTx.kind == UsbCdcTxKind::BootReply) {
    if (queuedToUsb && usbServiceReply == UsbServiceReply::Boot) {
      bootReplySentMs = millis();
      bootReplySent = true;
    } else {
      usbServiceReply = UsbServiceReply::None;
      if (!queuedToUsb) bootloaderRequested.store(false);
    }
    usbServiceReplyQueued = false;
  }
  usbCdcActiveTx = {};
  usbCdcActiveRemaining.store(0);
}

void discardUsbCdcTx() {
  if (usbCdcActiveTx.length != 0) {
    ++usbCdcTxCancelled;
    finishUsbCdcTxLine(false);
  }
  UsbCdcTxLine discarded;
  portENTER_CRITICAL(&usbCdcTxMux);
  while (usbCdcProtocolTx.pop(discarded)) ++usbCdcTxCancelled;
  while (usbCdcDiagnosticTx.pop(discarded)) ++usbCdcTxDroppedLogs;
  portEXIT_CRITICAL(&usbCdcTxMux);
  if (!bootReplySent && usbServiceReply != UsbServiceReply::None) {
    usbServiceReply = UsbServiceReply::None;
    usbServiceReplyQueued = false;
    bootloaderRequested.store(false);
  }
}

void discardPendingUsbCdcDiagnostics() {
  usbCdcDiscardUnstartedDiagnostic.store(true);
  UsbCdcTxLine discarded;
  portENTER_CRITICAL(&usbCdcTxMux);
  while (usbCdcDiagnosticTx.pop(discarded)) ++usbCdcTxDroppedLogs;
  portEXIT_CRITICAL(&usbCdcTxMux);
}

void serviceUsbCdcTx() {
  const bool discardUnstarted = usbCdcDiscardUnstartedDiagnostic.exchange(false);
  if ((discardUnstarted || !deviceSettings.cdcDiagnosticsEnabled()) &&
      usbCdcActiveTx.length != 0 && usbCdcActiveTx.offset == 0 &&
      usbCdcActiveTx.kind == UsbCdcTxKind::Diagnostic) {
    ++usbCdcTxDroppedLogs;
    finishUsbCdcTxLine(false);
  }
  const uint32_t session = usbCdcSession.load();
  const bool changedSession = session != usbCdcObservedSession.load();
  if (changedSession || usbCdcTxNeedsClear) {
    usbCdcTxConnected.store(false);
    discardUsbCdcTx();
    if (!tud_cdc_n_write_clear(0)) {
      ++usbCdcTxClearFailed;
      return;
    }
    if (session != usbCdcSession.load()) return;
    usbCdcObservedSession = session;
    usbCdcTxNeedsClear = false;
    if (changedSession) usbCdcTxFaulted = false;
  }
  const bool previouslyConnected = usbCdcTxConnected.load();
  const bool available = tud_cdc_n_connected(0);
  usbCdcTxConnected.store(available && !usbCdcTxFaulted.load());
  if (!available) {
    discardUsbCdcTx();
    if (previouslyConnected) {
      passmgr_cdc_block_tx();
      usbCdcTxNeedsClear = true;
    }
    return;
  }
  if (usbCdcTxFaulted) return;
  if (usbCdcActiveTx.length == 0) {
    portENTER_CRITICAL(&usbCdcTxMux);
    if (!usbCdcProtocolTx.pop(usbCdcActiveTx) && deviceSettings.cdcDiagnosticsEnabled()) {
      usbCdcDiagnosticTx.pop(usbCdcActiveTx);
    }
    portEXIT_CRITICAL(&usbCdcTxMux);
    usbCdcActiveRemaining.store(static_cast<uint32_t>(usbCdcActiveTx.length));
  }
  if (usbCdcActiveTx.length == 0) {
    // A previous flush may have deferred after the line entered TinyUSB's FIFO.
    if (tud_cdc_n_write_available(0) < CONFIG_TINYUSB_CDC_TX_BUFSIZE &&
        tud_cdc_n_write_flush(0) == 0) ++usbCdcTxFlushDeferred;
    return;
  }
  if (usbCdcActiveTx.session != session) {
    ++usbCdcTxCancelled;
    finishUsbCdcTxLine(false);
    return;
  }
  const bool boot = usbCdcActiveTx.kind == UsbCdcTxKind::BootReply;
  const uint32_t timeout = boot ? kBootReplyTimeoutMs : kUsbCdcTxTimeoutMs;
  if ((boot && usbServiceReply == UsbServiceReply::None) ||
      millis() - usbCdcActiveTx.queuedMs >= timeout) {
    ++usbCdcTxExpired;
    // A partially emitted line cannot safely be followed by another response.
    usbCdcTxFaulted = usbCdcActiveTx.offset != 0;
    if (usbCdcTxFaulted) {
      ++usbCdcTxPartialExpired;
      usbCdcTxConnected.store(false);
      passmgr_cdc_block_tx();
      usbCdcTxNeedsClear = true;
    }
    finishUsbCdcTxLine(false);
    return;
  }
  const size_t remaining = usbCdcActiveTx.length - usbCdcActiveTx.offset;
  size_t count = tud_cdc_n_write_available(0);
  if (count > remaining) count = remaining;
  if (count > kUsbCdcTxBytesPerLoop) count = kUsbCdcTxBytesPerLoop;
  if (count == 0) {
    ++usbCdcTxZeroWrites;
    if (tud_cdc_n_write_flush(0) == 0) ++usbCdcTxFlushDeferred;
    return;
  }
  const size_t written = tud_cdc_n_write(
      0, usbCdcActiveTx.data + usbCdcActiveTx.offset, count);
  if (written == 0) ++usbCdcTxZeroWrites;
  else if (written < count) ++usbCdcTxShortWrites;
  usbCdcActiveTx.offset += written;
  usbCdcActiveRemaining.store(
      static_cast<uint32_t>(usbCdcActiveTx.length - usbCdcActiveTx.offset));
  if (tud_cdc_n_write_flush(0) == 0) ++usbCdcTxFlushDeferred;
  if (usbCdcSession.load() != session || !tud_cdc_n_connected(0)) {
    usbCdcTxConnected.store(false);
    discardUsbCdcTx();
    passmgr_cdc_block_tx();
    usbCdcTxNeedsClear = true;
    return;
  }
  if (usbCdcActiveTx.offset == usbCdcActiveTx.length) {
    finishUsbCdcTxLine(true);
  }
}

void reportUsbCdcTxDiagnostics() {
  if (!deviceSettings.cdcDiagnosticsEnabled()) return;
  static uint32_t lastReportedMs = 0;
  static uint32_t lastCounters[11]{};
  const uint32_t now = millis();
  if (!usbCdcTxConnected.load() || now - lastReportedMs < 1000) return;
  const uint32_t counters[] = {
      usbCdcTxQueueFull.load(), usbCdcTxUnavailable.load(),
      usbCdcTxShortWrites.load(), usbCdcTxZeroWrites.load(),
      usbCdcTxExpired.load(), usbCdcTxCancelled.load(),
      usbCdcTxDroppedLogs.load(), usbCdcTxFlushDeferred.load(),
      usbCdcTxClearFailed.load(), usbCdcTxInvalidLines.load(), usbCdcTxPartialExpired.load()};
  if (memcmp(counters, lastCounters, sizeof(counters)) == 0) return;
  lastReportedMs = now;
  const bool reported = logUsbCdc(
            "TX qfull=%lu unavail=%lu short=%lu zero=%lu expired=%lu "
            "cancel=%lu logdrop=%lu flush0=%lu clearfail=%lu invalid=%lu partial=%lu",
            static_cast<unsigned long>(counters[0]), static_cast<unsigned long>(counters[1]),
            static_cast<unsigned long>(counters[2]), static_cast<unsigned long>(counters[3]),
            static_cast<unsigned long>(counters[4]), static_cast<unsigned long>(counters[5]),
            static_cast<unsigned long>(counters[6]), static_cast<unsigned long>(counters[7]),
            static_cast<unsigned long>(counters[8]), static_cast<unsigned long>(counters[9]),
            static_cast<unsigned long>(counters[10]));
  if (reported) memcpy(lastCounters, counters, sizeof(counters));
}

void logUsbRxDiagnostic(const char* stage, char phase) {
  if (!deviceSettings.cdcDiagnosticsEnabled()) return;
  const unsigned long stack = uxTaskGetStackHighWaterMark(nullptr);
  const unsigned long heap = esp_get_free_heap_size();
  const unsigned long largest = heap_caps_get_largest_free_block(MALLOC_CAP_8BIT);
  char line[128];
  const int length = snprintf(line, sizeof(line),
                              "RX t=%lu %s%c %s s=%lu h=%lu b=%lu r=%d\n",
                              static_cast<unsigned long>(millis()), stage, phase, pcTaskGetName(nullptr), stack, heap,
                              largest, static_cast<int>(esp_reset_reason()));
  if (length > 0 && static_cast<size_t>(length) < sizeof(line)) {
    queueUsbCdcLine(line, static_cast<size_t>(length), UsbCdcTxKind::Diagnostic);
  }
}

class UsbRxDiagnosticScope {
 public:
  explicit UsbRxDiagnosticScope(const char* stage) : stage_(stage) {
    if (stage_ != nullptr) {
      logUsbRxDiagnostic(stage_, '+');
    }
  }
  ~UsbRxDiagnosticScope() {
    if (stage_ != nullptr) {
      logUsbRxDiagnostic(stage_, '-');
    }
  }

 private:
  const char* stage_;
};

bool rxNotificationReady() {
  return connected.load() && authenticated.load() && eventsSubscribed.load() &&
         eventCharacteristic != nullptr;
}

void sendUsbRxJson(JsonDocument& document) {
  UsbRxDiagnosticScope diagnostic("json");
  if (!rxNotificationReady()) {
    return;
  }
  char payload[512]{};
  const size_t length = serializeJson(document, payload, sizeof(payload));
  if (length != 0 && length < sizeof(payload) &&
      length <= (negotiatedMtu.load() > 3 ? negotiatedMtu.load() - 3 : 0) &&
      rxNotificationReady()) {
    if (!eventCharacteristic->notify(reinterpret_cast<const uint8_t*>(payload), length,
                                     connectionHandle.load())) {
      logUsbCdc("PassMgr RX notification failed");
    }
  }
  wipeMemory(payload, sizeof(payload));
}

void sendUsbRxEvent(const char* type, const char* errorCode = nullptr,
                    uint32_t transferId = 0, size_t totalBytes = 0,
                    uint32_t crc32 = 0) {
  UsbRxDiagnosticScope diagnostic(
      strcmp(type, "rxReceiving") == 0 || strcmp(type, "rxReady") == 0 ? type : nullptr);
  if (!rxNotificationReady()) {
    return;
  }
  JsonDocument event;
  event["v"] = 1;
  event["type"] = type;
  if (errorCode != nullptr) {
    event["code"] = errorCode;
  }
  if (transferId != 0) {
    event["transferId"] = transferId;
  }
  if (strcmp(type, "rxReceiving") == 0 || strcmp(type, "rxReady") == 0) {
    event["totalBytes"] = totalBytes;
  }
  if (strcmp(type, "rxReady") == 0) {
    event["crc32"] = crc32;
  }
  sendUsbRxJson(event);
}

bool sendUsbRxCdcLine(const char* line, uint32_t session = usbCdcSession.load()) {
  return queueUsbCdcLine(line, strlen(line), UsbCdcTxKind::Protocol, session);
}

void sendUsbRxAck(size_t totalBytes, uint32_t session = usbCdcSession.load()) {
  ++usbCdcAcks;
  char line[48];
  const int length = snprintf(line, sizeof(line),
                              "PASSMGR-RX-ACK 1 %lu\n",
                              static_cast<unsigned long>(totalBytes));
  if (length > 0 && static_cast<size_t>(length) < sizeof(line)) {
    sendUsbRxCdcLine(line, session);
  }
}

void sendUsbRxNak(const char* reason, uint32_t session = usbCdcSession.load()) {
  ++usbCdcNaks;
  if ((deviceSettings.led() & led_status::kEnabled) &&
      (strcmp(reason, "TIMEOUT") == 0 || strcmp(reason, "OVERFLOW") == 0 ||
       strcmp(reason, "INVALID_HEADER") == 0 || strcmp(reason, "INVALID_LENGTH") == 0)) {
    led_status::communicationError();
  }
  char line[64];
  const int length = snprintf(line, sizeof(line),
                              "PASSMGR-RX-NAK 1 %s\n", reason);
  if (length > 0 && static_cast<size_t>(length) < sizeof(line)) {
    sendUsbRxCdcLine(line, session);
  }
}

bool usbRxTransferAccepted(uint32_t transferId, size_t totalBytes,
                           uint32_t crc32) {
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  const bool noOverflow = !usbRxOverflow.load();
  const bool pending = noOverflow && usbRxPending &&
                       usbRxPendingTransferId == transferId &&
                       usbRxPendingBytes == totalBytes &&
                       usbRxPendingCrc32 == crc32;
  const bool committed = noOverflow && usbRxLastCommittedId == transferId &&
                         usbRxLastCommittedBytes == totalBytes &&
                         usbRxLastCommittedCrc32 == crc32;
  xSemaphoreGive(usbRxMutex);
  return pending || committed;
}

void clearUsbRxParserLocked() {
  wipeMemory(usbRxHeader, sizeof(usbRxHeader));
  usbRxHeaderLength = 0;
  if (usbRxParserState == UsbRxParserState::Body) ledReceivingBody.store(false);
  usbRxParserState = UsbRxParserState::Header;
  usbRxExpectedBytes = 0;
  usbRxReceivedBytes = 0;
  usbRxTransferId = 0;
  usbRxLastActivityMs = 0;
  usbRxDiscardOnly = false;
}

void clearUsbRxPingProbeLocked() {
  wipeMemory(usbRxPingProbe, sizeof(usbRxPingProbe));
  usbRxPingProbeLength = 0;
  usbRxPingProbeOverflow = false;
}

void clearUsbRxLocked() {
  if (usbRxBuffer != nullptr) {
    wipeMemory(usbRxBuffer, usbRxPending ? usbRxPendingBytes : usbRxExpectedBytes);
    free(usbRxBuffer);
    usbRxBuffer = nullptr;
  }
  usbRxPending = false;
  usbRxCrc32 = 0;
  usbRxPendingTransferId = 0;
  usbRxPendingBytes = 0;
  usbRxPendingCrc32 = 0;
  if (usbRxParserState == UsbRxParserState::Body) {
    ledReceivingBody.store(false);
    usbRxParserState = UsbRxParserState::DiscardBody;
    usbRxDiscardOnly = true;
    usbRxTransferId = 0;
  } else if (usbRxParserState != UsbRxParserState::Header) {
    usbRxDiscardOnly = true;
  } else if (usbRxHeaderLength != 0) {
    usbRxDiscardOnly = true;
  } else {
    clearUsbRxParserLocked();
  }
}

uint32_t calculateUsbRxCrc32(const uint8_t* data, size_t length) {
  uint32_t crc = 0xffffffffU;
  for (size_t i = 0; i < length; ++i) {
    crc ^= data[i];
    for (uint8_t bit = 0; bit < 8; ++bit) {
      crc = (crc >> 1) ^ ((crc & 1U) != 0 ? 0xedb88320U : 0U);
    }
  }
  return crc ^ 0xffffffffU;
}

uint32_t updateUsbRxCrc32(uint32_t crc, uint8_t byte) {
  crc ^= byte;
  for (uint8_t bit = 0; bit < 8; ++bit) {
    crc = (crc >> 1) ^ ((crc & 1U) != 0 ? 0xedb88320U : 0U);
  }
  return crc;
}

enum class UsbServiceCommand : uint8_t { None, Ping, Boot };

void usbCdcEvent(void*, esp_event_base_t, int32_t eventId, void* eventData) {
  (void)eventData;
  if (eventId == ARDUINO_USB_CDC_RX_OVERFLOW_EVENT) {
    ++usbCdcOverflows;
    usbRxOverflow.store(true);
  }
}

void usbMountedEvent(void*, esp_event_base_t, int32_t, void*) {
  uint32_t expected = kUsbNotMounted;
  firstUsbMountedMs.compare_exchange_strong(expected, millis());
}

void observeUsbCdcSessionEnd() {
  usbCdcTxConnected.store(false);
  usbRxSessionEnded.store(true);
  ++usbCdcSession;
}

UsbServiceCommand processUsbRxPingProbeLocked(uint8_t byte) {
  if (byte == '\n') {
    constexpr char kPing[] = "PASSMGR-PING";
    constexpr char kBoot[] = "PASSMGR-BOOTLOADER";
    UsbServiceCommand command = UsbServiceCommand::None;
    if (!usbRxPingProbeOverflow && usbRxPingProbeLength == sizeof(kPing) - 1 &&
        memcmp(usbRxPingProbe, kPing, sizeof(kPing) - 1) == 0) {
      command = UsbServiceCommand::Ping;
    } else if (!usbRxPingProbeOverflow &&
               usbRxPingProbeLength == sizeof(kBoot) - 1 &&
               memcmp(usbRxPingProbe, kBoot, sizeof(kBoot) - 1) == 0) {
      command = UsbServiceCommand::Boot;
    }
    clearUsbRxPingProbeLocked();
    return command;
  }
  if (!usbRxPingProbeOverflow) {
    if (usbRxPingProbeLength + 1 >= sizeof(usbRxPingProbe)) {
      clearUsbRxPingProbeLocked();
      usbRxPingProbeOverflow = true;
    } else {
      usbRxPingProbe[usbRxPingProbeLength++] = static_cast<char>(byte);
    }
  }
  return UsbServiceCommand::None;
}

bool parseUsbRxHeader(const char* header, size_t length, size_t& totalBytes,
                      bool& lengthOverflow) {
  constexpr char prefix[] = "PASSMGR-RX 1 ";
  constexpr size_t prefixLength = sizeof(prefix) - 1;
  if (length <= prefixLength ||
      memcmp(header, prefix, prefixLength) != 0) {
    return false;
  }
  size_t value = 0;
  for (size_t i = prefixLength; i < length; ++i) {
    const char digit = header[i];
    if (digit < '0' || digit > '9') {
      return false;
    }
    const size_t number = static_cast<size_t>(digit - '0');
    if (value > (SIZE_MAX - number) / 10) {
      lengthOverflow = true;
      return false;
    }
    value = value * 10 + number;
  }
  totalBytes = value;
  return true;
}

enum BootBusyReason : uint16_t {
  BootBusyCpuMutex = 1u << 0,
  BootBusyCpuCommand = 1u << 1,
  BootBusyTransferMutex = 1u << 2,
  BootBusyRxMutex = 1u << 3,
  BootBusyAlreadyRequested = 1u << 4,
  BootBusyTyping = 1u << 5,
  BootBusyPendingJob = 1u << 6,
  BootBusyTypeTransfer = 1u << 7,
  BootBusyRxEnabled = 1u << 8,
  BootBusyRxPending = 1u << 9,
  BootBusyRxParser = 1u << 10,
  BootBusyRxHeader = 1u << 11,
  BootBusyRxUnsafe = 1u << 12,
};

enum class BootUnsafeCause : uint8_t {
  None, HeaderTooLong, InvalidLength, Timeout, Overflow, SessionEnd,
};

struct BootDiagnostics {
  uint16_t busyMask = 0;
  uint32_t busySession = 0;
  BootUnsafeCause unsafeCause = BootUnsafeCause::None;
};

portMUX_TYPE bootDiagnosticsMux = portMUX_INITIALIZER_UNLOCKED;
BootDiagnostics bootDiagnostics;

// Called with usbRxMutex held. Like the latch, the cause lasts until restart.
void markUsbRxBootUnsafe(BootUnsafeCause cause) {
  if (!usbRxBootUnsafe) {
    usbRxBootUnsafe = true;
    portENTER_CRITICAL(&bootDiagnosticsMux);
    bootDiagnostics.unsafeCause = cause;
    portEXIT_CRITICAL(&bootDiagnosticsMux);
  }
}

void requestUsbBootloader(uint32_t now, uint32_t session) {
  uint16_t busyMask = 0;
  bool disabled = !deviceSettings.remoteBootloaderEnabled();
  if (!disabled) {
    if (xSemaphoreTake(cpuMutex, 0) != pdTRUE) {
      busyMask = BootBusyCpuMutex;
    } else {
      disabled = !deviceSettings.remoteBootloaderEnabled();
      if (!disabled) {
        if (cpuCommandInProgress.load()) {
          busyMask = BootBusyCpuCommand;
        } else if (xSemaphoreTake(typeTransferMutex, 0) != pdTRUE) {
          busyMask = BootBusyTransferMutex;
        } else {
          if (xSemaphoreTake(usbRxMutex, 0) != pdTRUE) {
            busyMask = BootBusyRxMutex;
          } else {
            portENTER_CRITICAL(&jobMux);
            if (bootloaderRequested.load()) busyMask |= BootBusyAlreadyRequested;
            if (typing.load()) busyMask |= BootBusyTyping;
            if (hasPendingJob) busyMask |= BootBusyPendingJob;
            if (typeTransferActive) busyMask |= BootBusyTypeTransfer;
            if (usbRxEnabled.load()) busyMask |= BootBusyRxEnabled;
            if (usbRxPending) busyMask |= BootBusyRxPending;
            if (usbRxParserState != UsbRxParserState::Header) busyMask |= BootBusyRxParser;
            if (usbRxHeaderLength != 0) busyMask |= BootBusyRxHeader;
            if (usbRxBootUnsafe) busyMask |= BootBusyRxUnsafe;
            if (busyMask == 0) {
              bootloaderRequested.store(true);
            }
            portEXIT_CRITICAL(&jobMux);
            xSemaphoreGive(usbRxMutex);
          }
          xSemaphoreGive(typeTransferMutex);
        }
      }
      xSemaphoreGive(cpuMutex);
    }
  }
  if (busyMask != 0) {
    portENTER_CRITICAL(&bootDiagnosticsMux);
    bootDiagnostics.busyMask = busyMask;
    bootDiagnostics.busySession = session;
    portEXIT_CRITICAL(&bootDiagnosticsMux);
  }
  const bool accepted = !disabled && busyMask == 0;
  if (accepted) {
    keyboard.releaseAll();
  }
  usbServiceReply = disabled ? UsbServiceReply::BootDisabled
                             : (accepted ? UsbServiceReply::Boot : UsbServiceReply::Busy);
  usbServiceReplyQueued = false;
  usbServiceReplyStartedMs = now;
  bootReplySentMs = 0;
  bootReplySent = false;
}

void serviceUsbBootReply() {
  if (usbServiceReply == UsbServiceReply::None) {
    return;
  }
  const uint32_t now = millis();
  if (bootReplySent) {
    if (now - bootReplySentMs >= kBootReplyGraceMs) {
      usb_persist_restart(RESTART_BOOTLOADER);
    }
    return;
  }
  const char* reply = usbServiceReply == UsbServiceReply::Boot
                          ? "PASSMGR-BOOTLOADER-OK\n"
                          : (usbServiceReply == UsbServiceReply::BootDisabled
                                 ? "PASSMGR-ERROR BOOTLOADER_DISABLED\n"
                                 : "PASSMGR-ERROR BUSY\n");
  if (now - usbServiceReplyStartedMs >= kBootReplyTimeoutMs) {
    bootloaderRequested.store(false);
    usbServiceReply = UsbServiceReply::None;
    usbServiceReplyQueued = false;
  } else if (!usbServiceReplyQueued) {
    usbServiceReplyQueued = queueUsbCdcLine(reply, strlen(reply), UsbCdcTxKind::BootReply);
  }
}

void processUsbRxByte(uint8_t byte, uint32_t now) {
  const uint32_t session = usbCdcSession.load();
  const char* eventType = nullptr;
  const char* errorCode = nullptr;
  const char* cdcNakReason = nullptr;
  uint32_t eventTransferId = 0;
  size_t eventTotalBytes = 0;
  uint32_t eventCrc32 = 0;

  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  const bool acceptingFrames = usbRxEnabled.load() &&
                               !usbRxDrainBeforeEnable.load();
  const UsbServiceCommand command = usbRxParserState == UsbRxParserState::Header
                                        ? processUsbRxPingProbeLocked(byte)
                                        : UsbServiceCommand::None;
  if (command != UsbServiceCommand::None) {
    clearUsbRxParserLocked();
    xSemaphoreGive(usbRxMutex);
    if (command == UsbServiceCommand::Ping) {
      ++usbCdcPings;
      ++usbCdcPongs;
      sendUsbRxCdcLine("PASSMGR-PONG " PASSMGR_USB_CDC_PROTOCOL_VERSION "\n", session);
      logUsbRxDiagnostic("ping", '+');
    } else {
      requestUsbBootloader(now, session);
    }
    return;
  }
  if (usbRxParserState == UsbRxParserState::Header) {
    if (byte != '\n') {
      if (usbRxHeaderLength == 0) {
        usbRxDiscardOnly = !acceptingFrames;
      }
      if (usbRxHeaderLength + 1 >= sizeof(usbRxHeader)) {
        const bool reportError = acceptingFrames && !usbRxDiscardOnly;
        constexpr char kFramePrefix[] = "PASSMGR-RX 1 ";
        const bool frame = usbRxHeaderLength >= sizeof(kFramePrefix) - 1 &&
                           memcmp(usbRxHeader, kFramePrefix, sizeof(kFramePrefix) - 1) == 0;
        if (frame) {
          markUsbRxBootUnsafe(BootUnsafeCause::HeaderTooLong);
        }
        usbRxParserState = UsbRxParserState::DiscardHeader;
        usbRxDiscardOnly = true;
        usbRxLastActivityMs = now;
        clearUsbRxPingProbeLocked();
        if (reportError) {
          eventType = "rxError";
          errorCode = "invalid_header";
          cdcNakReason = "INVALID_HEADER";
        }
      } else {
        usbRxHeader[usbRxHeaderLength++] = static_cast<char>(byte);
        usbRxLastActivityMs = now;
      }
    } else {
      size_t totalBytes = 0;
      bool lengthOverflow = false;
      const bool discardOnly = usbRxDiscardOnly || !acceptingFrames;
      const bool valid = parseUsbRxHeader(usbRxHeader, usbRxHeaderLength, totalBytes,
                                          lengthOverflow);
      constexpr char kFramePrefix[] = "PASSMGR-RX 1 ";
      const bool frame = usbRxHeaderLength >= sizeof(kFramePrefix) - 1 &&
                         memcmp(usbRxHeader, kFramePrefix, sizeof(kFramePrefix) - 1) == 0;
      wipeMemory(usbRxHeader, sizeof(usbRxHeader));
      usbRxHeaderLength = 0;
      if (!valid) {
        if (lengthOverflow || frame) {
          markUsbRxBootUnsafe(BootUnsafeCause::InvalidLength);
          usbRxParserState = UsbRxParserState::Quarantine;
          usbRxDiscardOnly = true;
          usbRxLastActivityMs = now;
        } else {
          clearUsbRxParserLocked();
        }
        if (!discardOnly) {
          eventType = "rxError";
          errorCode = "invalid_header";
          cdcNakReason = frame ? "INVALID_LENGTH" : "INVALID_HEADER";
        }
      } else {
        usbRxExpectedBytes = totalBytes;
        usbRxReceivedBytes = 0;
        usbRxLastActivityMs = now;
        if (totalBytes > kMaxUsbRxMessageBytes) {
          usbRxDiscardOnly = true;
          usbRxParserState = UsbRxParserState::DiscardBody;
          if (!discardOnly) {
            eventType = "rxError";
            errorCode = "invalid_header";
          }
          cdcNakReason = discardOnly ? "RX_UNAVAILABLE" : "TOO_LARGE";
        } else if (discardOnly) {
          usbRxDiscardOnly = true;
          usbRxParserState = UsbRxParserState::DiscardBody;
          cdcNakReason = "RX_UNAVAILABLE";
          if (totalBytes == 0) {
            clearUsbRxParserLocked();
          }
        } else if (usbRxPending) {
          usbRxParserState = UsbRxParserState::DiscardBody;
          usbRxDiscardOnly = true;
          eventType = "rxError";
          errorCode = "rx_busy";
          cdcNakReason = "RX_BUSY";
          if (totalBytes == 0) {
            clearUsbRxParserLocked();
          }
        } else {
          usbRxBuffer = totalBytes == 0 ? nullptr
                                        : static_cast<uint8_t*>(malloc(totalBytes));
          if (totalBytes != 0 && usbRxBuffer == nullptr) {
            usbRxDiscardOnly = true;
            usbRxParserState = UsbRxParserState::DiscardBody;
            eventType = "rxError";
            errorCode = "insufficient_memory";
            cdcNakReason = "NO_MEMORY";
          } else {
            ++usbRxNextTransferId;
            if (usbRxNextTransferId == 0) {
              ++usbRxNextTransferId;
            }
            usbRxTransferId = usbRxNextTransferId;
            usbRxParserState = UsbRxParserState::Body;
            ledReceivingBody.store(true);
            usbRxCrc32 = 0xffffffffU;
            eventType = "rxReceiving";
            eventTransferId = usbRxTransferId;
            eventTotalBytes = totalBytes;
            if (totalBytes == 0) {
              usbRxCrc32 = 0;
              usbRxPending = true;
              usbRxPendingTransferId = usbRxTransferId;
              usbRxPendingBytes = 0;
              usbRxPendingCrc32 = usbRxCrc32;
              clearUsbRxParserLocked();
              eventType = "rxReady";
              eventTransferId = usbRxPendingTransferId;
              eventTotalBytes = 0;
              eventCrc32 = usbRxPendingCrc32;
            }
          }
        }
      }
    }
  } else if (usbRxParserState == UsbRxParserState::DiscardHeader) {
    usbRxLastActivityMs = now;
    if (byte == '\n') {
      constexpr char kFramePrefix[] = "PASSMGR-RX 1 ";
      if (usbRxHeaderLength >= sizeof(kFramePrefix) - 1 &&
          memcmp(usbRxHeader, kFramePrefix, sizeof(kFramePrefix) - 1) == 0) {
        usbRxParserState = UsbRxParserState::Quarantine;
        usbRxDiscardOnly = true;
      } else {
        clearUsbRxParserLocked();
      }
    }
  } else if (usbRxParserState == UsbRxParserState::Quarantine) {
    usbRxLastActivityMs = now;
  } else {
    usbRxLastActivityMs = now;
    if (usbRxParserState == UsbRxParserState::Body) {
      usbRxBuffer[usbRxReceivedBytes] = byte;
      usbRxCrc32 = updateUsbRxCrc32(usbRxCrc32, byte);
    }
    ++usbRxReceivedBytes;
    if (usbRxReceivedBytes >= usbRxExpectedBytes) {
      if (usbRxParserState == UsbRxParserState::Body) {
        usbRxCrc32 ^= 0xffffffffU;
        usbRxPending = true;
        usbRxPendingTransferId = usbRxTransferId;
        usbRxPendingBytes = usbRxExpectedBytes;
        usbRxPendingCrc32 = usbRxCrc32;
        eventType = "rxReady";
        eventTransferId = usbRxPendingTransferId;
        eventTotalBytes = usbRxPendingBytes;
        eventCrc32 = usbRxPendingCrc32;
      }
      clearUsbRxParserLocked();
    }
  }
  xSemaphoreGive(usbRxMutex);

  if (eventType != nullptr) {
    sendUsbRxEvent(eventType, errorCode, eventTransferId, eventTotalBytes, eventCrc32);
  }
  if (cdcNakReason != nullptr) {
    sendUsbRxNak(cdcNakReason, session);
  } else if (eventType != nullptr && strcmp(eventType, "rxReady") == 0 &&
             usbRxTransferAccepted(eventTransferId, eventTotalBytes, eventCrc32)) {
    sendUsbRxAck(eventTotalBytes, session);
  }
}

void respondUsbRxError(const char* code) {
  sendUsbRxEvent("rxError", code);
}

void serviceUsbRxTimeout() {
  const uint32_t session = usbCdcSession.load();
  const uint32_t now = millis();
  const char* timeoutError = nullptr;
  bool sendNak = false;
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  const bool incomplete = usbRxHeaderLength != 0 ||
                          usbRxParserState != UsbRxParserState::Header;
  if (incomplete && (!usbRxEnabled.load() || !usbRxDrainBeforeEnable.load()) &&
      now - usbRxLastActivityMs >= kUsbRxInactivityTimeoutMs) {
    ++usbCdcTimeouts;
    constexpr char kFramePrefix[] = "PASSMGR-RX 1 ";
    const size_t prefixBytes = usbRxHeaderLength < sizeof(kFramePrefix) - 1
                                   ? usbRxHeaderLength : sizeof(kFramePrefix) - 1;
    if (usbRxParserState == UsbRxParserState::Body ||
        usbRxParserState == UsbRxParserState::DiscardBody ||
        usbRxParserState == UsbRxParserState::Quarantine ||
        (prefixBytes != 0 && memcmp(usbRxHeader, kFramePrefix, prefixBytes) == 0)) {
      markUsbRxBootUnsafe(BootUnsafeCause::Timeout);
    }
    if (usbRxParserState == UsbRxParserState::Body && !usbRxPending &&
        !usbRxDiscardOnly) {
      if (usbRxBuffer != nullptr) {
        wipeMemory(usbRxBuffer, usbRxExpectedBytes);
        free(usbRxBuffer);
        usbRxBuffer = nullptr;
      }
      usbRxTransferId = 0;
    }
    const bool reportTimeout = usbRxEnabled.load() &&
                              !usbRxDrainBeforeEnable.load() &&
                              !usbRxDiscardOnly;
    clearUsbRxParserLocked();
    clearUsbRxPingProbeLocked();
    if (reportTimeout) {
      timeoutError = "timeout";
      sendNak = true;
    }
  }
  xSemaphoreGive(usbRxMutex);
  if (timeoutError != nullptr) {
    respondUsbRxError(timeoutError);
    if (sendNak) {
      sendUsbRxNak("TIMEOUT", session);
    }
  }
}

void serviceUsbSerialRx() {
  const bool ended = usbRxSessionEnded.exchange(false);
  const bool overflow = usbRxOverflow.exchange(false);
  if (ended || overflow) {
    xSemaphoreTake(usbRxMutex, portMAX_DELAY);
    const bool interrupted = ended && !overflow && usbRxEnabled.load() &&
                             !usbRxDiscardOnly &&
                             (usbRxHeaderLength != 0 ||
                              usbRxParserState == UsbRxParserState::Body);
    if (usbRxParserState != UsbRxParserState::Header || overflow) {
      markUsbRxBootUnsafe(overflow ? BootUnsafeCause::Overflow : BootUnsafeCause::SessionEnd);
    }
    if (!usbRxPending) {
      clearUsbRxLocked();
    }
    clearUsbRxParserLocked();
    clearUsbRxPingProbeLocked();
    if (overflow && !ended) {
      usbRxParserState = UsbRxParserState::Quarantine;
      usbRxDiscardOnly = true;
      usbRxLastActivityMs = millis();
    }
    xSemaphoreGive(usbRxMutex);
    if (ended) {
      const int queued = Serial.available();
      for (int i = 0; i < queued; ++i) {
        Serial.read();
      }
    }
    if (overflow && usbRxEnabled.load()) {
      respondUsbRxError("overflow");
      if (!ended) {
        sendUsbRxNak("OVERFLOW");
      }
    } else if (interrupted) {
      ++usbCdcInterrupted;
      respondUsbRxError("interrupted");
    }
  }
  if (usbServiceReply != UsbServiceReply::None) {
    return;
  }
  serviceUsbRxTimeout();
  for (size_t count = 0; count < kUsbRxBytesPerLoop && Serial.available() > 0; ++count) {
    if (usbRxSessionEnded.load() || usbRxOverflow.load()) {
      break;
    }
    const int value = Serial.read();
    if (value < 0) {
      break;
    }
    processUsbRxByte(static_cast<uint8_t>(value), millis());
    if (usbServiceReply != UsbServiceReply::None) {
      break;
    }
  }
  if (usbRxDrainBeforeEnable.load() && Serial.available() == 0) {
    usbRxDrainBeforeEnable.store(false);
  }
  serviceUsbRxTimeout();
}

void sendUsbRxCapabilities(uint32_t requestId) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "rxCapabilities";
  response["protocolExtensionVersion"] = "1.4";
  response["supportsUsbRx"] = true;
  response["maxMessageBytes"] = kMaxUsbRxMessageBytes;
  response["timeoutMs"] = kUsbRxInactivityTimeoutMs;
  response["encoding"] = "UTF-8";
  response["framing"] = "PASSMGR-RX 1 <totalBytes>\\n followed by totalBytes";
  response["maxResponseJsonBytes"] = 511;
  response["attMtu"] = negotiatedMtu.load();
  response["maxNotificationBytes"] =
      negotiatedMtu.load() > 3
          ? (negotiatedMtu.load() - 3 < 511 ? negotiatedMtu.load() - 3 : 511)
          : 0;
  response["minReadMtu"] = 138;
  response["crc32Variant"] = "CRC-32/ISO-HDLC";
  response["crc32Representation"] = "uint32 decimal";
  JsonArray operations = response["operations"].to<JsonArray>();
  operations.add("rxEnable");
  operations.add("rxDisable");
  operations.add("rxStatus");
  operations.add("rxRead");
  operations.add("rxCommit");
  operations.add("rxCancel");
  sendUsbRxJson(response);
}

const char* resetReasonName(esp_reset_reason_t reason) {
  switch (reason) {
    case ESP_RST_POWERON: return "Power on";
    case ESP_RST_EXT: return "External reset";
    case ESP_RST_SW: return "Software reset";
    case ESP_RST_PANIC: return "Panic";
    case ESP_RST_INT_WDT: return "Interrupt watchdog";
    case ESP_RST_TASK_WDT: return "Task watchdog";
    case ESP_RST_WDT: return "Other watchdog";
    case ESP_RST_DEEPSLEEP: return "Deep sleep wakeup";
    case ESP_RST_BROWNOUT: return "Brownout";
    case ESP_RST_SDIO: return "SDIO reset";
    case ESP_RST_USB: return "USB reset";
    case ESP_RST_JTAG: return "JTAG reset";
    case ESP_RST_EFUSE: return "eFuse error";
    case ESP_RST_PWR_GLITCH: return "Power glitch";
    case ESP_RST_CPU_LOCKUP: return "CPU lockup";
    default: return "Unknown";
  }
}

void handleUsbCdcDiagnostics(JsonDocument& request, uint32_t requestId, uint16_t mtu) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "cdcDiagnostics";
  JsonVariantConst sectionValue = request["section"];
  if (!sectionValue.is<uint8_t>() || sectionValue.as<uint8_t>() >= 8) {
    response["ok"] = false;
    response["code"] = "invalid_section";
  } else {
    const uint8_t section = sectionValue.as<uint8_t>();
    response["section"] = section;
    response["sections"] = 8;
    if (section == 0) {
      response["uptimeMs"] = millis();
      response["loopIterations"] = usbLoopIterations.load();
      response["heapFree"] = esp_get_free_heap_size();
      response["heapMin"] = esp_get_minimum_free_heap_size();
      const esp_reset_reason_t reason = esp_reset_reason();
      response["resetReason"] = static_cast<int>(reason);
      response["resetReasonName"] = resetReasonName(reason);
      response["usbBeginMs"] = usbBeginMs;
      response["usbReadyMs"] = nullptr;
      if (usbStarted) response["usbReadyMs"] = usbReadyMs;
      response["usbStarted"] = usbStarted;
      const uint32_t mountedMs = firstUsbMountedMs.load();
      response["firstUsbMountedMs"] = nullptr;
      if (mountedMs != kUsbNotMounted) response["firstUsbMountedMs"] = mountedMs;
      if (mtu <= 3 || measureJson(response) > mtu - 3) {
        response.remove("resetReason");
        response.remove("resetReasonName");
        response.remove("usbBeginMs");
        response.remove("usbReadyMs");
        response.remove("usbStarted");
        response.remove("firstUsbMountedMs");
      }
    } else if (section == 1) {
      response["dtr"] = usbStarted && (tud_cdc_n_get_line_state(0) & 1) != 0;
      response["session"] = usbCdcSession.load();
      response["observedSession"] = usbCdcObservedSession.load();
      response["txFaulted"] = usbCdcTxFaulted.load();
      response["txConnected"] = usbCdcTxConnected.load();
      response["txPaused"] = passmgr_cdc_tx_paused();
    } else if (section == 2) {
      const bool locked = xSemaphoreTake(usbRxMutex, 0) == pdTRUE;
      response["rxBusy"] = !locked;
      if (locked) {
        const uint8_t parser = static_cast<uint8_t>(usbRxParserState);
        const bool enabled = usbRxEnabled.load();
        const bool pending = usbRxPending;
        const bool drain = usbRxDrainBeforeEnable.load();
        const bool discard = usbRxDiscardOnly;
        const size_t expected = usbRxExpectedBytes;
        const size_t received = usbRxReceivedBytes;
        const size_t pendingBytes = usbRxPendingBytes;
        xSemaphoreGive(usbRxMutex);
        response["parser"] = parser;
        response["enabled"] = enabled;
        response["pending"] = pending;
        response["drain"] = drain;
        response["discard"] = discard;
        response["expectedBytes"] = expected;
        response["receivedBytes"] = received;
        response["pendingBytes"] = pendingBytes;
      }
    } else if (section == 3) {
      response["rxArduinoBytes"] = usbStarted ? Serial.available() : 0;
      response["rxTinyUsbBytes"] = usbStarted ? tud_cdc_n_available(0) : 0;
      response["txTinyUsbFree"] = usbStarted ? tud_cdc_n_write_available(0) : 0;
      response["activeRemaining"] = usbCdcActiveRemaining.load();
      if (portTRY_ENTER_CRITICAL(&usbCdcTxMux, 0)) {
        const size_t protocol = usbCdcProtocolTx.count;
        const size_t diagnostic = usbCdcDiagnosticTx.count;
        portEXIT_CRITICAL(&usbCdcTxMux);
        response["protocolLines"] = protocol;
        response["diagnosticLines"] = diagnostic;
        response["queuesBusy"] = false;
      } else {
        response["queuesBusy"] = true;
      }
    } else if (section == 4) {
      response["pingReceived"] = usbCdcPings.load();
      response["pongGenerated"] = usbCdcPongs.load();
      response["ackGenerated"] = usbCdcAcks.load();
      response["nakGenerated"] = usbCdcNaks.load();
    } else if (section == 5) {
      response["overflowEvents"] = usbCdcOverflows.load();
      response["interrupted"] = usbCdcInterrupted.load();
      response["parserTimeouts"] = usbCdcTimeouts.load();
      portENTER_CRITICAL(&bootDiagnosticsMux);
      const BootDiagnostics snapshot = bootDiagnostics;
      portEXIT_CRITICAL(&bootDiagnosticsMux);
      response["bootBusyMask"] = snapshot.busyMask;
      response["bootBusySession"] = snapshot.busySession;
      response["bootUnsafeCause"] = static_cast<uint8_t>(snapshot.unsafeCause);
      if (mtu <= 3 || measureJson(response) > mtu - 3) {
        response.remove("bootBusyMask");
        response.remove("bootBusySession");
        response.remove("bootUnsafeCause");
      }
    } else if (section == 6) {
      response["queueFull"] = usbCdcTxQueueFull.load();
      response["unavailable"] = usbCdcTxUnavailable.load();
      response["shortWrites"] = usbCdcTxShortWrites.load();
      response["zeroWrites"] = usbCdcTxZeroWrites.load();
      response["expired"] = usbCdcTxExpired.load();
      response["cancelled"] = usbCdcTxCancelled.load();
    } else {
      response["droppedLogs"] = usbCdcTxDroppedLogs.load();
      response["flushDeferred"] = usbCdcTxFlushDeferred.load();
      response["clearDeferred"] = usbCdcTxClearFailed.load();
      response["invalidLines"] = usbCdcTxInvalidLines.load();
      response["partialExpired"] = usbCdcTxPartialExpired.load();
    }
  }
  const bool noMemory = response.overflowed();
  if (noMemory || mtu <= 3 || measureJson(response) > mtu - 3 ||
      measureJson(response) >= 512) {
    response.clear();
    response["v"] = 1;
    response["id"] = requestId;
    response["ok"] = false;
    response["code"] = noMemory ? "insufficient_memory" : "mtu_too_small";
  }
  char payload[512]{};
  const size_t length = serializeJson(response, payload, sizeof(payload));
  if (rxNotificationReady() && mtu > 3 && length <= mtu - 3 &&
      length < sizeof(payload)) {
    if (!eventCharacteristic->notify(reinterpret_cast<const uint8_t*>(payload), length,
                                     connectionHandle.load())) {
      log_e("CDC BLE diagnostic notification failed");
    }
  } else {
    log_e("CDC BLE diagnostic response unavailable");
  }
}

void handleUsbRxEnable(uint32_t requestId) {
  if (!usbStarted) {
    sendResponse(requestId, false, "usb_unavailable");
    return;
  }
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  if (usbRxEnabled.load()) {
    xSemaphoreGive(usbRxMutex);
    sendResponse(requestId, true, "rx_enabled");
    return;
  }
  const bool continueDiscardingInactiveFrame =
      usbRxDiscardOnly &&
      (usbRxHeaderLength != 0 || usbRxParserState != UsbRxParserState::Header) &&
      millis() - usbRxLastActivityMs < kUsbRxInactivityTimeoutMs;
  if (!continueDiscardingInactiveFrame) {
    clearUsbRxLocked();
  }
  usbRxDrainBeforeEnable.store(true);
  usbRxEnabled.store(true);
  xSemaphoreGive(usbRxMutex);
  sendResponse(requestId, true, "rx_enabled");
}

void handleUsbRxDisable(uint32_t requestId) {
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  usbRxEnabled.store(false);
  usbRxDrainBeforeEnable.store(false);
  clearUsbRxLocked();
  usbRxLastCommittedId = 0;
  usbRxLastCommittedBytes = 0;
  usbRxLastCommittedCrc32 = 0;
  xSemaphoreGive(usbRxMutex);
  sendResponse(requestId, true, "rx_disabled");
}

void handleUsbRxStatus(uint32_t requestId) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "rx_status";
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  response["enabled"] = usbRxEnabled.load();
  response["receiving"] =
      usbRxEnabled.load() && !usbRxDrainBeforeEnable.load() &&
      !usbRxDiscardOnly &&
      (usbRxParserState != UsbRxParserState::Header || usbRxHeaderLength != 0);
  response["pending"] = usbRxPending;
  if (usbRxPending) {
    response["transferId"] = usbRxPendingTransferId;
    response["totalBytes"] = usbRxPendingBytes;
    response["crc32"] = usbRxPendingCrc32;
  } else if (!usbRxDiscardOnly &&
             (usbRxParserState == UsbRxParserState::Body ||
              usbRxParserState == UsbRxParserState::DiscardBody)) {
    if (usbRxParserState == UsbRxParserState::Body) {
      response["transferId"] = usbRxTransferId;
    }
    response["receivedBytes"] = usbRxReceivedBytes;
    response["totalBytes"] = usbRxExpectedBytes;
  }
  xSemaphoreGive(usbRxMutex);
  sendUsbRxJson(response);
}

void handleUsbRxRead(JsonDocument& request, uint32_t requestId) {
  UsbRxDiagnosticScope diagnostic("rxRead");
  JsonVariantConst transferValue = request["transferId"];
  JsonVariantConst offsetValue = request["offset"];
  if (!transferValue.is<uint32_t>() || !offsetValue.is<uint32_t>()) {
    sendResponse(requestId, false, "invalid_offset");
    return;
  }
  const uint32_t transferId = transferValue.as<uint32_t>();
  const size_t offset = offsetValue.as<uint32_t>();
  size_t totalBytes = 0;
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  if (!usbRxPending || usbRxPendingTransferId != transferId) {
    xSemaphoreGive(usbRxMutex);
    sendResponse(requestId, false, "transfer_not_found");
    return;
  }
  totalBytes = usbRxPendingBytes;
  if (offset > totalBytes) {
    xSemaphoreGive(usbRxMutex);
    sendResponse(requestId, false, "invalid_offset");
    return;
  }
  xSemaphoreGive(usbRxMutex);

  const size_t remaining = totalBytes - offset;
  const uint16_t mtu = negotiatedMtu.load();
  const size_t maxNotificationBytes = mtu > 3 ? mtu - 3 : 0;
  const size_t upper = remaining < kUsbRxMaxChunkBytes ? remaining : kUsbRxMaxChunkBytes;
  SecureJsonAllocator allocator;
  JsonDocument response(&allocator);
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "rx_chunk";
  response["transferId"] = transferId;
  response["offset"] = offset;
  response["nextOffset"] = offset;
  response["eof"] = false;
  response["data"] = "";

  if (response.overflowed()) {
    sendResponse(requestId, false, "insufficient_memory");
    return;
  }
  const auto fits = [&](size_t candidate) {
    response["nextOffset"] = offset + candidate;
    response["eof"] = offset + candidate == totalBytes;
    const size_t length = measureJson(response) + 4 * ((candidate + 2) / 3);
    return length < 512 && length <= maxNotificationBytes;
  };

  size_t best = 0;
  if (fits(upper)) {
    best = upper;
  } else if (upper != 0) {
    size_t low = 0;
    size_t high = upper - 1;
    while (low <= high) {
      const size_t candidate = low + (high - low) / 2;
      if (fits(candidate)) {
        best = candidate;
        low = candidate + 1;
      } else {
        if (candidate == 0) {
          break;
        }
        high = candidate - 1;
      }
    }
  }
  if ((best == 0 && remaining != 0) || !fits(best)) {
    sendResponse(requestId, false, "mtu_too_small");
    return;
  }

  const size_t encodedCapacity = 4 * ((best + 2) / 3) + 1;
  char* encoded = static_cast<char*>(malloc(encodedCapacity));
  if (encoded == nullptr) {
    sendResponse(requestId, false, "insufficient_memory");
    return;
  }

  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  if (!usbRxPending || usbRxPendingTransferId != transferId ||
      usbRxPendingBytes != totalBytes) {
    xSemaphoreGive(usbRxMutex);
    wipeMemory(encoded, encodedCapacity);
    free(encoded);
    sendResponse(requestId, false, "transfer_not_found");
    return;
  }

  size_t encodedLength = 0;
  constexpr char alphabet[] =
      "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
  for (size_t i = 0; i < best; i += 3) {
    const size_t left = best - i;
    const uint32_t value = (static_cast<uint32_t>(usbRxBuffer[offset + i]) << 16) |
                           (left > 1 ? static_cast<uint32_t>(usbRxBuffer[offset + i + 1]) << 8 : 0) |
                           (left > 2 ? static_cast<uint32_t>(usbRxBuffer[offset + i + 2]) : 0);
    encoded[encodedLength++] = alphabet[(value >> 18) & 0x3f];
    encoded[encodedLength++] = alphabet[(value >> 12) & 0x3f];
    encoded[encodedLength++] = left > 1 ? alphabet[(value >> 6) & 0x3f] : '=';
    encoded[encodedLength++] = left > 2 ? alphabet[value & 0x3f] : '=';
  }
  xSemaphoreGive(usbRxMutex);
  encoded[encodedLength] = '\0';
  response["data"] = JsonString(encoded, encodedLength, true);
  response["nextOffset"] = offset + best;
  response["eof"] = offset + best == totalBytes;
  sendUsbRxJson(response);
  response["data"] = "";
  wipeMemory(encoded, encodedCapacity);
  free(encoded);
}

void handleUsbRxCommit(JsonDocument& request, uint32_t requestId) {
  UsbRxDiagnosticScope diagnostic("rxCommit");
  JsonVariantConst transferValue = request["transferId"];
  JsonVariantConst totalValue = request["totalBytes"];
  JsonVariantConst crcValue = request["crc32"];
  if (!transferValue.is<uint32_t>() || !totalValue.is<uint32_t>() ||
      !crcValue.is<uint32_t>()) {
    sendResponse(requestId, false, "invalid_commit");
    return;
  }
  const uint32_t transferId = transferValue.as<uint32_t>();
  const size_t totalBytes = totalValue.as<uint32_t>();
  const uint32_t crc32 = crcValue.as<uint32_t>();
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  if (transferId == usbRxLastCommittedId &&
      totalBytes == usbRxLastCommittedBytes && crc32 == usbRxLastCommittedCrc32) {
    xSemaphoreGive(usbRxMutex);
    sendResponse(requestId, true, "rx_committed");
    return;
  }
  if (!usbRxPending || usbRxPendingTransferId != transferId) {
    xSemaphoreGive(usbRxMutex);
    sendResponse(requestId, false, "transfer_not_found");
    return;
  }
  if (totalBytes != usbRxPendingBytes || crc32 != usbRxPendingCrc32) {
    xSemaphoreGive(usbRxMutex);
    sendResponse(requestId, false, "invalid_commit");
    return;
  }
  usbRxLastCommittedId = usbRxPendingTransferId;
  usbRxLastCommittedBytes = usbRxPendingBytes;
  usbRxLastCommittedCrc32 = usbRxPendingCrc32;
  clearUsbRxLocked();
  xSemaphoreGive(usbRxMutex);
  sendResponse(requestId, true, "rx_committed");
}

void handleUsbRxCancel(uint32_t requestId) {
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  clearUsbRxLocked();
  xSemaphoreGive(usbRxMutex);
  sendResponse(requestId, true, "rx_cancelled");
}

void disableUsbRxOnDisconnect() {
  xSemaphoreTake(usbRxMutex, portMAX_DELAY);
  usbRxEnabled.store(false);
  usbRxDrainBeforeEnable.store(false);
  clearUsbRxLocked();
  usbRxLastCommittedId = 0;
  usbRxLastCommittedBytes = 0;
  usbRxLastCommittedCrc32 = 0;
  xSemaphoreGive(usbRxMutex);
}

const char* connectionState() {
  if (!connected.load()) {
    return bleAdvertising.load() ? "advertising" : "error";
  }
  if (!authenticated.load()) {
    return "pairing";
  }
  if (typing.load()) {
    return "typing";
  }
  return "ready";
}

void publishStatus() {
  if (statusCharacteristic == nullptr) {
    return;
  }

  JsonDocument status;
  status["v"] = 1;
  status["type"] = "status";
  status["deviceId"] = deviceId;
  status["state"] = connectionState();
  status["keyIntervalMs"] = keyIntervalMs.load();

  char payload[192]{};
  const size_t length = serializeJson(status, payload, sizeof(payload));
  if (length == 0 || length >= sizeof(payload)) {
    return;
  }
  statusCharacteristic->setValue(reinterpret_cast<const uint8_t*>(payload), length);
  if (connected.load()) {
    statusCharacteristic->notify();
  }
}

void sendStatusEvent() {
  JsonDocument status;
  status["v"] = 1;
  status["type"] = "status";
  status["deviceId"] = deviceId;
  status["state"] = connectionState();
  status["keyIntervalMs"] = keyIntervalMs.load();
  sendJson(status);
  publishStatus();
}

bool pairingAvailableAt(uint32_t now) {
  return !deviceSettings.pairingLocked() && pairingModeActive.load() &&
         now - pairingStartedMs.load() < PAIRING_TIMEOUT_MS;
}

uint32_t generatePairingPasskey() {
  constexpr uint32_t kPasskeyRange = 1000000U;
  constexpr uint32_t kAcceptableRandomLimit =
      UINT32_MAX - (UINT32_MAX % kPasskeyRange);
  uint32_t value = 0;
  do {
    value = esp_random();
  } while (value >= kAcceptableRandomLimit);
  return value % kPasskeyRange;
}

void drawPairingScreen(uint32_t now) {
  auto& display = lcdDisplay();
  const int16_t width = static_cast<int16_t>(display.width());
  const int16_t height = static_cast<int16_t>(display.height());
  const int16_t barX = 8;
  const int16_t barY = height - 4;
  const int16_t barWidth = width - 16;
  constexpr int16_t barHeight = 2;

  if (!pairingScreenDrawn) {
    display.fillScreen(TFT_BLACK);
    display.setTextSize(1);
    display.setTextColor(TFT_CYAN, TFT_BLACK);
    display.setCursor((width - 66) / 2, 4);
    display.print("BLE PAIRING");

    char passkeyText[7]{};
    snprintf(passkeyText, sizeof(passkeyText), "%06lu",
             static_cast<unsigned long>(pairingPasskey.load()));
    display.setTextSize(4);
    display.setTextColor(TFT_WHITE, TFT_BLACK);
    display.setCursor((width - 144) / 2, (height - 32) / 2 - 1);
    display.print(passkeyText);

    display.setTextSize(1);
    display.setTextColor(TFT_LIGHTGREY, TFT_BLACK);
    display.setCursor((width - 132) / 2, height - 20);
    display.print("Press button to cancel");

    display.fillRect(barX, barY, barWidth, barHeight, TFT_DARKGREY);
    pairingScreenDrawn = true;
    lastPairingProgressWidth = barWidth;
  }

  const uint32_t elapsed = now - pairingStartedMs.load();
  const uint32_t remaining =
      elapsed >= PAIRING_TIMEOUT_MS ? 0 : PAIRING_TIMEOUT_MS - elapsed;
  const int16_t progressWidth =
      static_cast<int16_t>((remaining * static_cast<uint32_t>(barWidth)) /
                           PAIRING_TIMEOUT_MS);
  if (progressWidth < lastPairingProgressWidth) {
    display.fillRect(barX + progressWidth, barY,
                     lastPairingProgressWidth - progressWidth, barHeight,
                     TFT_DARKGREY);
    lastPairingProgressWidth = progressWidth;
  }
}

constexpr uint32_t kLcdTypingHoldMs = 500;
bool lcdTypingHold = false;
uint32_t lcdTypingEndedMs = 0;

bool lcdShowsTyping(uint32_t now) {
  if (!connected.load() || !authenticated.load() || abortTyping.load() ||
      cancelRequested.load()) {
    lcdTypingHold = false;
    return false;
  }
  if (lcdTypingHold && now - lcdTypingEndedMs >= kLcdTypingHoldMs) {
    lcdTypingHold = false;
  }
  return typing.load() || lcdTypingHold;
}

void displayStatus() {
  auto& display = lcdDisplay();
  if (lcdNotice != LcdNotice::None) {
    if (millis() - lcdNoticeStartedMs < 2500) {
      if (!lcdNoticeDrawn) {
        display.fillScreen(TFT_BLACK);
        display.setTextSize(1);
        display.setTextColor(TFT_YELLOW, TFT_BLACK);
        display.setCursor(4, 25);
        if (lcdNotice == LcdNotice::PairingLocked) {
          display.println("PAIRING LOCKED");
        } else if (lcdNotice == LcdNotice::SettingsReset) {
          display.println("SETTINGS RESET");
          display.setCursor(4, 39);
          display.println("RECONNECT USB");
        } else {
          display.println("SETTINGS RESET FAILED");
        }
        pairingScreenDrawn = false;
        lcdNoticeDrawn = true;
      }
      return;
    }
    lcdNotice = LcdNotice::None;
    lcdNoticeDrawn = false;
    lastDisplayedState = UINT16_MAX;
    lastDisplayedInterval = UINT16_MAX;
  }
  if (pairingModeActive.load()) {
    drawPairingScreen(millis());
    return;
  }
  if (pairingScreenDrawn) {
    pairingScreenDrawn = false;
    lastDisplayedState = UINT16_MAX;
    lastDisplayedInterval = UINT16_MAX;
  }

  const bool showTyping = lcdShowsTyping(millis());
  uint16_t state = 0;
  if (connected.load()) {
    state = authenticated.load() ? (showTyping ? 3 : 2) : 1;
  } else if (!bleAdvertising.load()) {
    state = 4;
  }
  const uint16_t interval = keyIntervalMs.load();
  if (state == lastDisplayedState && interval == lastDisplayedInterval) {
    return;
  }
  const bool fullRedraw = lastDisplayedState == UINT16_MAX;
  const bool stateChanged = state != lastDisplayedState;
  const bool intervalChanged = interval != lastDisplayedInterval;
  lastDisplayedState = state;
  lastDisplayedInterval = interval;

  constexpr int16_t kMargin = 4;
  constexpr int16_t kFooterY = 64;
  constexpr char kLcdFirmwareLabel[] = "FW " PASSMGR_FIRMWARE_VERSION;
  display.setTextSize(1);
  const int16_t versionX = display.width() - kMargin - display.textWidth(kLcdFirmwareLabel);
  if (fullRedraw) {
    display.fillScreen(TFT_BLACK);
    display.setTextColor(TFT_WHITE, TFT_BLACK);
    display.setCursor(kMargin, 5);
    display.print("PASSMGR  ");
    display.setTextColor(TFT_CYAN, TFT_BLACK);
    display.println(deviceId);
    display.setTextColor(TFT_DARKGREY, TFT_BLACK);
    display.setCursor(versionX, kFooterY);
    display.print(kLcdFirmwareLabel);
  }
  if (fullRedraw || intervalChanged) {
    display.fillRect(kMargin, kFooterY, versionX - kMargin, 8, TFT_BLACK);
    display.setTextColor(TFT_DARKGREY, TFT_BLACK);
    display.setCursor(kMargin, kFooterY);
    display.printf("Interval %u ms", interval);
  }
  if (!stateChanged) {
    return;
  }
  if (!fullRedraw) {
    display.fillRect(0, 25, display.width(), 23, TFT_BLACK);
  }

  display.setCursor(4, 25);
  display.setTextColor(state == 2 ? TFT_GREEN : (state == 3 ? TFT_YELLOW : TFT_WHITE), TFT_BLACK);
  switch (state) {
    case 1:
      display.println("BLE CONNECTED");
      break;
    case 2:
      display.println("APP CONNECTED");
      display.setCursor(4, 39);
      display.println(usbStarted ? "Keyboard ready" : "USB start failed");
      break;
    case 3:
      display.println("TYPING...");
      display.setCursor(4, 39);
      display.println("Keep target focused");
      break;
    default:
      if (state == 4) {
        display.setTextColor(TFT_RED, TFT_BLACK);
        display.println("BLE START FAILED");
      } else {
        display.println("BLE ADVERTISING");
      }
      break;
  }
}

// --- LCD power management -------------------------------------------------
// Keeps the panel awake while the app is connected, blanks it 300 s after
// boot without a connection or 30 s after a disconnect, and wakes it again on
// every connection. Sleep/wake uses the ST7735 sleep mode plus the backlight
// pin (active low). All timing is non-blocking and overflow-safe thanks to
// unsigned millis() subtraction.

enum class LcdPowerState : uint8_t {
  On,          // Panel awake, backlight on.
  SleepSettle, // SLPIN sent, waiting for the panel to enter sleep.
  Off,         // Panel in sleep mode, backlight off.
  WakeGuard,   // Wake requested, honouring the SLPIN -> SLPOUT minimum delay.
  WakeSettle,  // SLPOUT sent, waiting for the panel to stabilise.
};

LcdPowerState lcdPowerState = LcdPowerState::On;
bool lcdTimerActive = false;
uint32_t lcdTimerStartMs = 0;
uint32_t lcdTimerDurationMs = 0;
uint32_t lcdSleepEnteredMs = 0;
uint32_t lcdWakeStartedMs = 0;
bool lcdWasConnected = false;

bool lcdIsOn() {
  return lcdPowerState == LcdPowerState::On;
}

void startLcdTimer(uint32_t durationMs) {
  lcdTimerActive = true;
  lcdTimerStartMs = millis();
  lcdTimerDurationMs = durationMs;
}

void cancelLcdTimer() {
  lcdTimerActive = false;
}

void lcdEnterSleep() {
  if (lcdPowerState != LcdPowerState::On) {
    return;
  }
  digitalWrite(kBacklightPin, HIGH);  // Backlight off (active low).
  lcdDisplay().writecommand(ST7735_DISPOFF);
  lcdDisplay().writecommand(ST7735_SLPIN);
  lcdSleepEnteredMs = millis();
  lcdPowerState = LcdPowerState::SleepSettle;
}

void lcdRequestWake() {
  if (lcdPowerState != LcdPowerState::Off &&
      lcdPowerState != LcdPowerState::SleepSettle) {
    return;
  }
  if (!ensureActiveCpu()) {
    return;
  }
  lcdPowerState = LcdPowerState::WakeGuard;
}

void showLcdNotice(LcdNotice notice) {
  lcdNotice = notice;
  lcdNoticeDrawn = false;
  lcdNoticeStartedMs = millis();
  startLcdTimer(LCD_DISCONNECT_TIMEOUT_MS);
  lcdRequestWake();
}

void serviceLcdWake(uint32_t now) {
  switch (lcdPowerState) {
    case LcdPowerState::SleepSettle:
      if (now - lcdSleepEnteredMs >= kLcdSleepInSettleMs) {
        lcdPowerState = LcdPowerState::Off;
      }
      break;
    case LcdPowerState::WakeGuard:
      if (now - lcdSleepEnteredMs >= kLcdSleepInSettleMs) {
        lcdDisplay().writecommand(ST7735_SLPOUT);
        lcdWakeStartedMs = now;
        lcdPowerState = LcdPowerState::WakeSettle;
      }
      break;
    case LcdPowerState::WakeSettle:
      if (now - lcdWakeStartedMs >= kLcdSleepOutSettleMs) {
        lcdDisplay().writecommand(ST7735_DISPON);
        // Force a full redraw of the current state before enabling the
        // backlight so stale content never flashes on screen.
        lastDisplayedState = UINT16_MAX;
        lastDisplayedInterval = UINT16_MAX;
        lcdPowerState = LcdPowerState::On;
        displayStatus();
        digitalWrite(kBacklightPin, LOW);  // Backlight on (active low).
      }
      break;
    default:
      break;
  }
}

void updateLcdPower() {
  const uint32_t now = millis();
  const bool isConnected = connected.load() && authenticated.load();

  if (isConnected != lcdWasConnected) {
    lcdWasConnected = isConnected;
    if (isConnected) {
      cancelLcdTimer();
      lcdRequestWake();
    } else {
      startLcdTimer(LCD_DISCONNECT_TIMEOUT_MS);
    }
  }

  if (pairingModeActive.load()) {
    cancelLcdTimer();
    lcdRequestWake();
  }

  if (isConnected && lcdPowerState == LcdPowerState::Off && !cpuActiveFailed) {
    lcdRequestWake();
  }

  serviceLcdWake(now);

  if (!pairingModeActive.load() && lcdTimerActive && !isConnected &&
      lcdPowerState == LcdPowerState::On &&
      now - lcdTimerStartMs >= lcdTimerDurationMs) {
    lcdTimerActive = false;
    lcdEnterSleep();
  }

  if (lcdPowerState == LcdPowerState::Off && !cpuIdleDisabled &&
      !connected.load() && !pairingModeActive.load() &&
      !cpuCommandInProgress.load() && !cpuCommandRequest.load() &&
      getCpuFrequencyMhz() != kCpuIdleMhz) {
    xSemaphoreTake(cpuMutex, portMAX_DELAY);
    if (!connected.load() && !pairingModeActive.load() &&
        !cpuCommandInProgress.load() && !cpuCommandRequest.load()) {
      setCpuFrequency(kCpuIdleMhz);
    }
    xSemaphoreGive(cpuMutex);
  }
}
// ---------------------------------------------------------------------------

bool copyAsciiText(JsonVariantConst value, char* destination, size_t capacity) {
  if (!value.is<const char*>()) {
    return false;
  }
  const JsonString text = value.as<JsonString>();
  const char* source = text.c_str();
  const size_t length = text.size();
  if (length >= capacity) {
    return false;
  }
  for (size_t i = 0; i < length; ++i) {
    const uint8_t character = static_cast<uint8_t>(source[i]);
    if (character < 0x20 || character > 0x7e) {
      return false;
    }
  }
  memcpy(destination, source, length + 1);
  return true;
}

bool parseKey(const char* name, uint8_t& key) {
  if (name[0] >= 'A' && name[0] <= 'Z' && name[1] == '\0') {
    key = name[0] - 'A' + 'a';
  } else if (name[0] >= '0' && name[0] <= '9' && name[1] == '\0') {
    key = name[0];
  } else if (name[0] == 'F' && name[1] >= '1' && name[1] <= '9' &&
             name[2] == '\0') {
    key = KEY_F1 + (name[1] - '1');
  } else if (name[0] == 'F' && name[1] == '1' &&
             name[2] >= '0' && name[2] <= '2' && name[3] == '\0') {
    key = KEY_F10 + (name[2] - '0');
  } else if (strcmp(name, "TAB") == 0) {
    key = KEY_TAB;
  } else if (strcmp(name, "ENTER") == 0) {
    key = KEY_RETURN;
  } else if (strcmp(name, "ESC") == 0) {
    key = KEY_ESC;
  } else if (strcmp(name, "BACKSPACE") == 0) {
    key = KEY_BACKSPACE;
  } else if (strcmp(name, "SPACE") == 0) {
    key = ' ';
  } else if (strcmp(name, "PAGE_UP") == 0) {
    key = KEY_PAGE_UP;
  } else if (strcmp(name, "PAGE_DOWN") == 0) {
    key = KEY_PAGE_DOWN;
  } else if (strcmp(name, "HOME") == 0) {
    key = KEY_HOME;
  } else if (strcmp(name, "END") == 0) {
    key = KEY_END;
  } else if (strcmp(name, "ARROW_UP") == 0) {
    key = KEY_UP_ARROW;
  } else if (strcmp(name, "ARROW_DOWN") == 0) {
    key = KEY_DOWN_ARROW;
  } else if (strcmp(name, "ARROW_LEFT") == 0) {
    key = KEY_LEFT_ARROW;
  } else if (strcmp(name, "ARROW_RIGHT") == 0) {
    key = KEY_RIGHT_ARROW;
  } else if (strcmp(name, "WIN") == 0) {
    key = KEY_LEFT_GUI;
  } else if (strcmp(name, "DELETE") == 0) {
    key = KEY_DELETE;
  } else if (strcmp(name, "INSERT") == 0) {
    key = KEY_INSERT;
  } else {
    return false;
  }
  return true;
}

bool parseShortcut(JsonVariantConst value, TypeAction& action, const char*& errorCode) {
  JsonObjectConst shortcut = value.as<JsonObjectConst>();
  JsonArrayConst modifiers = shortcut["modifiers"].as<JsonArrayConst>();
  if (shortcut.isNull() || shortcut.size() != 2 || modifiers.isNull() ||
      modifiers.size() == 0 || modifiers.size() > 4 ||
      !shortcut["key"].is<const char*>()) {
    errorCode = "invalid_shortcut";
    return false;
  }
  const JsonString keyName = shortcut["key"].as<JsonString>();
  if (strlen(keyName.c_str()) != keyName.size() || !parseKey(keyName.c_str(), action.key)) {
    errorCode = "unsupported_key";
    return false;
  }
  uint8_t mask = 0;
  for (JsonVariantConst modifier : modifiers) {
    if (!modifier.is<const char*>()) {
      errorCode = "invalid_shortcut";
      return false;
    }
    const JsonString name = modifier.as<JsonString>();
    uint8_t bit = 0;
    if (name == JsonString("CTRL")) {
      bit = 0x01;
    } else if (name == JsonString("SHIFT")) {
      bit = 0x02;
    } else if (name == JsonString("ALT")) {
      bit = 0x04;
    } else if (name == JsonString("WIN")) {
      bit = 0x08;
    } else if (name == JsonString("RALT")) {
      bit = 0x40;
    }
    if (bit == 0 || (mask & bit) != 0) {
      errorCode = "invalid_shortcut";
      return false;
    }
    mask |= bit;
  }
  action.kind = ActionKind::Shortcut;
  action.modifiers = mask;
  return true;
}

bool parseTypeJob(JsonDocument& request, uint32_t requestId, TypeJob& job, const char*& errorCode) {
  clearJob(job);
  job.requestId = requestId;
  JsonArrayConst sequence = request["sequence"].as<JsonArrayConst>();
  if (sequence.isNull() || sequence.size() == 0 || sequence.size() > kMaxActions) {
    errorCode = "invalid_sequence";
    return false;
  }

  bool needsUsername = false;
  bool needsPassword = false;
  bool needsCustomText = false;
  size_t inlineTextBytes = 0;
  for (JsonVariantConst item : sequence) {
    if (!item.is<JsonObjectConst>() || item.as<JsonObjectConst>().size() != 1 ||
        job.actionCount >= kMaxActions) {
      errorCode = "invalid_sequence";
      return false;
    }

    JsonObjectConst object = item.as<JsonObjectConst>();
    if (object["field"].is<const char*>()) {
      const char* field = object["field"].as<const char*>();
      if (strcmp(field, "username") == 0 && !needsUsername) {
        needsUsername = true;
        job.actions[job.actionCount++] = {ActionKind::Username, 0, 0};
      } else if (strcmp(field, "password") == 0 && !needsPassword) {
        needsPassword = true;
        job.actions[job.actionCount++] = {ActionKind::Password, 0, 0};
      } else if (strcmp(field, "customtext") == 0 && !needsCustomText) {
        needsCustomText = true;
        job.actions[job.actionCount++] = {ActionKind::CustomText, 0, 0};
      } else {
        errorCode = "invalid_field";
        return false;
      }
    } else if (object["key"].is<const char*>()) {
      uint8_t key = 0;
      const JsonString name = object["key"].as<JsonString>();
      if (strlen(name.c_str()) != name.size() || !parseKey(name.c_str(), key)) {
        errorCode = "unsupported_key";
        return false;
      }
      job.actions[job.actionCount++] = {ActionKind::Key, key, 0};
    } else if (!object["shortcut"].isUnbound()) {
      TypeAction action{};
      if (!parseShortcut(object["shortcut"], action, errorCode)) {
        return false;
      }
      job.actions[job.actionCount++] = action;
    } else if (!object["text"].isUnbound()) {
      const JsonString text = object["text"].as<JsonString>();
      if (text.isNull() || text.size() > kMaxInlineTextBytes) {
        errorCode = "invalid_text";
        return false;
      }
      for (size_t i = 0; i < text.size(); ++i) {
        const uint8_t character = static_cast<uint8_t>(text.c_str()[i]);
        if (character < 0x20 || character > 0x7e) {
          errorCode = "invalid_text";
          return false;
        }
      }
      if (inlineTextBytes + text.size() + 1 > kMaxAssembledCommandBytes) {
        errorCode = "invalid_length";
        return false;
      }
      TypeAction action{};
      action.kind = ActionKind::Text;
      action.textOffset = static_cast<uint16_t>(inlineTextBytes);
      job.actions[job.actionCount++] = action;
      inlineTextBytes += text.size() + 1;
    } else if (!object["delay"].isUnbound()) {
      JsonVariantConst delayValue = object["delay"];
      if (!delayValue.is<uint16_t>()) {
        errorCode = "invalid_delay";
        return false;
      }
      const uint16_t delayMs = delayValue.as<uint16_t>();
      if (delayMs == 0 || delayMs > kMaxDelayMs) {
        errorCode = "invalid_delay";
        return false;
      }
      job.actions[job.actionCount++] = {ActionKind::Delay, 0, delayMs};
    } else {
      errorCode = "invalid_sequence";
      return false;
    }
  }

  if (needsUsername && !copyAsciiText(request["username"], job.username, sizeof(job.username))) {
    errorCode = "invalid_username";
    return false;
  }
  if (needsPassword && !copyAsciiText(request["password"], job.password, sizeof(job.password))) {
    errorCode = "invalid_password";
    return false;
  }
  if (needsCustomText &&
      !copyAsciiText(request["customtext"], job.customText, sizeof(job.customText))) {
    errorCode = "invalid_customtext";
    return false;
  }
  if ((!needsUsername && !request["username"].isUnbound()) ||
      (!needsPassword && !request["password"].isUnbound()) ||
      (!needsCustomText && !request["customtext"].isUnbound())) {
    errorCode = "unused_credential";
    return false;
  }

  if (inlineTextBytes != 0) {
    job.inlineText = static_cast<char*>(malloc(inlineTextBytes));
    if (job.inlineText == nullptr) {
      errorCode = "insufficient_memory";
      return false;
    }
    job.inlineTextBytes = inlineTextBytes;
    size_t index = 0;
    for (JsonVariantConst item : sequence) {
      if (job.actions[index].kind == ActionKind::Text) {
        const JsonString text = item["text"].as<JsonString>();
        char* destination = job.inlineText + job.actions[index].textOffset;
        memcpy(destination, text.c_str(), text.size());
        destination[text.size()] = '\0';
      }
      ++index;
    }
  }
  return true;
}

void clearTypeTransferOnDisconnect();

bool sendBondJson(JsonDocument& response) {
  char payload[512];
  const size_t size = serializeJson(response, payload, sizeof(payload));
  const uint16_t mtu = negotiatedMtu.load();
  if (response.overflowed() || size == 0 || size >= sizeof(payload) ||
      mtu <= 3 || size > mtu - 3 || eventCharacteristic == nullptr ||
      !connected.load() || !eventsSubscribed.load()) {
    logUsbCdc("PassMgr bonds: response unavailable or exceeds MTU");
    return false;
  }
  if (!eventCharacteristic->notify(reinterpret_cast<const uint8_t*>(payload), size,
                                   connectionHandle.load())) {
    logUsbCdc("PassMgr bonds: notification failed");
    return false;
  }
  return true;
}

void revokeCurrentBondSession() {
  bondSessionRevoked.store(true);
  authenticated.store(false);
  abortTyping.store(true);
  cancelRequested.store(false);
  clearTypeTransferOnDisconnect();
  disableUsbRxOnDisconnect();
  pairingModeActive.store(false);
}

void scheduleBondDisconnect(uint16_t handle) {
  bondDisconnectHandle.store(handle);
  bondDisconnectStartedMs.store(millis());
  bondDisconnectPending.store(true);
}

void serviceBondDisconnect() {
  if (!bondDisconnectPending.load() ||
      millis() - bondDisconnectStartedMs.load() < bond_management::kDisconnectGraceMs) {
    return;
  }
  if (!connected.load() || connectionHandle.load() != bondDisconnectHandle.load()) {
    bondDisconnectPending.store(false);
    return;
  }
  if (bleServer == nullptr || !bleServer->disconnect(bondDisconnectHandle.load())) {
    logUsbCdc("PassMgr bonds: disconnect failed; retrying");
    bondDisconnectStartedMs.store(millis());
  } else {
    bondDisconnectPending.store(false);
  }
}

void handleBondManagement(JsonDocument& request, uint32_t requestId,
                          const char* operation, NimBLEConnInfo& info) {
  if (negotiatedMtu.load() < bond_management::kMinMtu) {
    sendResponse(requestId, false, "mtu_too_small");
    return;
  }
  if (!eventsSubscribed.load()) {
    logUsbCdc("PassMgr bonds: Events subscription required");
    return;
  }
  bond_management::Snapshot snapshot;
  if (!snapshot.read()) {
    sendResponse(requestId, false, "bond_storage_error");
    return;
  }
  bond_management::Metadata metadata;
  const bool deleting = strcmp(operation, "bondedDeviceRemove") == 0 ||
                        strcmp(operation, "bondedDevicesClear") == 0;
  bool metadataReady = false;
  bool metadataAttempted = false;
  if (!deleting) {
    metadataAttempted = true;
    metadataReady = metadata.load() && metadata.reconcile(snapshot);
    if (!metadataReady) logUsbCdc("PassMgr bonds: metadata unavailable");
  }
  const ble_addr_t currentAddress = *info.getIdAddress().getBase();

  if (strcmp(operation, "bondedDevicesGet") == 0) {
    JsonVariantConst offsetValue = request["offset"];
    if (!offsetValue.isUnbound() && !offsetValue.is<uint16_t>()) {
      sendResponse(requestId, false, "invalid_page");
      return;
    }
    const unsigned offset = offsetValue.isUnbound() ? 0 : offsetValue.as<uint16_t>();
    if (offset > static_cast<unsigned>(snapshot.count)) {
      sendResponse(requestId, false, "invalid_page");
      return;
    }
    JsonDocument response;
    response["v"] = 1;
    response["id"] = requestId;
    response["ok"] = true;
    response["code"] = "bondedDevices";
    response["offset"] = offset;
    response["total"] = snapshot.count;
    response["metadataAvailable"] = metadataReady;
    response["next"] = nullptr;
    JsonArray devices = response["devices"].to<JsonArray>();
    unsigned next = offset;
    for (; next < static_cast<unsigned>(snapshot.count); ++next) {
      const ble_addr_t& address = snapshot.addresses[next];
      char id[22];
      char text[18];
      bond_management::bondId(address, id);
      bond_management::addressText(address, text);
      JsonObject entry = devices.add<JsonObject>();
      entry["bondId"] = std::string(id);
      entry["address"] = std::string(text);
      entry["addressType"] = address.type;
      entry["current"] = bond_management::equal(address, currentAddress);
      JsonVariantConst name = metadataReady ? metadata.name(address) : JsonVariantConst();
      if (name.isUnbound()) entry["name"] = nullptr;
      else entry["name"] = name;
      if (next + 1 < static_cast<unsigned>(snapshot.count)) response["next"] = next + 1;
      else response["next"] = nullptr;
      const size_t attLimit = negotiatedMtu.load() - 3;
      const size_t replyLimit = attLimit < 511 ? attLimit : 511;
      if (response.overflowed() || measureJson(response) > replyLimit) {
        devices.remove(devices.size() - 1);
        response["next"] = next;
        break;
      }
    }
    if (next == offset && next < static_cast<unsigned>(snapshot.count)) {
      sendResponse(requestId, false, "mtu_too_small");
    } else {
      sendBondJson(response);
    }
    return;
  }
  if (strcmp(operation, "bondedDeviceSetName") == 0) {
    if (!metadataReady) {
      sendResponse(requestId, false, "bond_metadata_error");
      return;
    }
    const int index = bond_management::find(snapshot, request["bondId"].as<JsonString>());
    if (index < 0) {
      sendResponse(requestId, false, "bond_not_found");
      return;
    }
    JsonVariantConst name = request["name"];
    if (name.isUnbound() || (!name.isNull() && !bond_management::validName(name))) {
      sendResponse(requestId, false, "invalid_bond_name");
    } else if (!metadata.set(snapshot.addresses[index], name)) {
      sendResponse(requestId, false, "bond_metadata_error");
    } else {
      sendResponse(requestId, true, "bond_name_updated");
    }
    return;
  }
  int selected = -1;
  if (strcmp(operation, "bondedDeviceRemove") == 0) {
    selected = bond_management::find(snapshot, request["bondId"].as<JsonString>());
    if (selected < 0) {
      sendResponse(requestId, false, "bond_not_found");
      return;
    }
  }
  bool revoked = false;
  bool failed = false;
  int removed = 0;
  for (int pass = 0; pass < 2 && !failed; ++pass) {
    for (int i = 0; i < snapshot.count; ++i) {
      if (selected >= 0 && selected != i) continue;
      const ble_addr_t& address = snapshot.addresses[i];
      const bool current = bond_management::equal(address, currentAddress);
      if (current != (pass == 1)) continue;
      if (current) {
        revokeCurrentBondSession();
        revoked = true;
      }
      if (!bond_management::erase(address)) {
        failed = true;
        break;
      }
      ++removed;
      if (!metadataAttempted) {
        metadataAttempted = true;
        metadataReady = metadata.load();
        if (!metadataReady) logUsbCdc("PassMgr bonds: metadata unavailable");
        else if (!metadata.reconcile(snapshot)) {
          logUsbCdc("PassMgr bonds: metadata reconciliation failed");
        }
      }
      if (metadataReady && !metadata.remove(address)) {
        logUsbCdc("PassMgr bonds: metadata removal failed");
      }
    }
  }
  if (selected < 0 && !revoked) {
    revokeCurrentBondSession();
    revoked = true;
  }
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = !failed;
  response["code"] = failed ? "bond_storage_error"
                              : (selected >= 0 ? "bond_removed" : "bonds_cleared");
  response["removed"] = removed;
  response["disconnecting"] = revoked;
  sendBondJson(response);
  if (revoked) scheduleBondDisconnect(info.getConnHandle());
}

void enforcePairingLock() {
  if (!deviceSettings.pairingLocked()) return;
  if (pairingModeActive.exchange(false)) {
    pairingEndedByAuthentication.store(true);
  }
  if (connected.load() && !authenticated.load() && !connectionWasBonded.load() &&
      bleServer != nullptr && !bleServer->disconnect(connectionHandle.load())) {
    logUsbCdc("PassMgr pairing: disconnect failed");
  }
}

void handleDeviceSettings(JsonDocument& request, uint32_t requestId, const char* operation) {
  if (negotiatedMtu.load() < device_settings::kMinSettingsMtu) {
    sendResponse(requestId, false, "mtu_too_small");
    return;
  }
  if (!eventsSubscribed.load()) {
    logUsbCdc("PassMgr settings: Events subscription required");
    return;
  }
  JsonString group = request["group"].as<JsonString>();
  const char* groupName = nullptr;
  if (group == JsonString("usb")) groupName = "usb";
  else if (group == JsonString("bootloader")) groupName = "bootloader";
  else if (group == JsonString("pairing")) groupName = "pairing";
  else if (group == JsonString("led")) groupName = "led";
  if (groupName == nullptr) {
    sendResponse(requestId, false, "invalid_settings_group");
    return;
  }
  if (strcmp(operation, "deviceSettingsGet") == 0) {
    JsonDocument response;
    response["v"] = 1;
    response["id"] = requestId;
    response["ok"] = true;
    response["code"] = "deviceSettings";
    response["group"] = groupName;
    response["schemaVersion"] = device_settings::kSchemaVersion;
    response["restartRequired"] = deviceSettings.restartRequired();
    response["writable"] = deviceSettings.writable();
    if (strcmp(groupName, "pairing") == 0) {
      response["firmwareVersion"] = kFirmwareVersion;
      response["cdcProtocolVersion"] = PASSMGR_USB_CDC_PROTOCOL_VERSION;
    }
    if (strcmp(groupName, "led") == 0) {
      response["ledStatusSupported"] =
          (deviceSettings.led() & led_status::kConfirmed) && led_status::available();
    }
    device_settings::encode(response["settings"].to<JsonObject>(), deviceSettings.current(),
                            groupName);
    sendJson(response);
    return;
  }
  const bool diagnosticsWereEnabled = deviceSettings.cdcDiagnosticsEnabled();
  if (strcmp(operation, "deviceSettingsSet") == 0) {
    JsonObjectConst values = request["settings"].as<JsonObjectConst>();
    device_settings::Settings candidate = deviceSettings.current();
    if (values.isNull() || values.size() == 0 ||
        !device_settings::update(candidate, values, true, groupName)) {
      sendResponse(requestId, false, "invalid_settings");
      return;
    }
    if (group == JsonString("led") && candidate.ledEnabled) candidate.ledConfirmed = true;
    if (!deviceSettings.save(candidate)) {
      sendResponse(requestId, false, "settings_storage_error");
      return;
    }
  } else if (!deviceSettings.reset()) {
    sendResponse(requestId, false, "settings_storage_error");
    return;
  }
  if (diagnosticsWereEnabled && !deviceSettings.cdcDiagnosticsEnabled())
    discardPendingUsbCdcDiagnostics();
  enforcePairingLock();
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "deviceSettingsUpdated";
  response["group"] = groupName;
  response["restartRequired"] = deviceSettings.restartRequired();
  sendJson(response);
}

void handleLedStatus(JsonDocument& request, uint32_t requestId, const char* operation) {
  if (!eventsSubscribed.load()) return;
  if (!(deviceSettings.led() & led_status::kConfirmed) || !led_status::available()) {
    sendResponse(requestId, false, "led_unavailable");
  } else if (strcmp(operation, "ledIdentify") == 0) {
    led_status::identify();
    sendResponse(requestId, true, "led_identifying");
  } else if (!request["active"].is<bool>()) {
    sendResponse(requestId, false, "invalid_led_state");
  } else {
    ledAiShell.store(request["active"].as<bool>());
    sendResponse(requestId, true, "led_ai_shell");
  }
}

void sendInfo(uint32_t requestId) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "info";
  response["deviceId"] = deviceId;
  response["deviceName"] = deviceName;
  response["protocolVersion"] = "1.0";
  response["protocolExtensionVersion"] = "1.4";
  if (negotiatedMtu.load() >= 500) {
    response["supportsUsbRx"] = true;
  }
  response["keyIntervalMs"] = keyIntervalMs.load();
  response["maxCommandBytes"] = kMaxCommandBytes;
  response["maxUsernameBytes"] = kMaxUsernameBytes;
  response["maxPasswordBytes"] = kMaxPasswordBytes;
  response["maxSequenceActions"] = kMaxActions;
  response["maxCustomTextBytes"] = kMaxCustomTextBytes;
  response["maxDelayMs"] = kMaxDelayMs;
  response["supportsFragmentation"] = true;
  response["maxAssembledCommandBytes"] = kMaxAssembledCommandBytes;
  JsonArray operations = response["operations"].to<JsonArray>();
  operations.add("info");
  operations.add("ping");
  operations.add("status");
  operations.add("setConfig");
  operations.add("type");
  operations.add("cancel");
  operations.add("capabilities");
  operations.add("macroCapabilities");
  sendJson(response);
}

void sendCapabilities(uint32_t requestId) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "capabilities";
  response["protocolExtensionVersion"] = "1.4";
  response["typeTransferTimeoutMs"] = kTypeTransferTimeoutMs;
  response["minFragmentMtu"] = kMinFragmentMtu;
  response["supportsShortcuts"] = true;
  response["supportsInlineText"] = true;
  response["maxInlineTextBytes"] = kMaxInlineTextBytes;
  if (negotiatedMtu.load() >= 500) {
    response["supportsUsbRx"] = true;
    response["rxCapabilities"] = true;
  }
  JsonArray transferOperations = response["fragmentationOperations"].to<JsonArray>();
  transferOperations.add("typeBegin");
  transferOperations.add("typeChunk");
  transferOperations.add("typeCommit");
  JsonArray keys = response["supportedKeys"].to<JsonArray>();
  keys.add("TAB");
  keys.add("ENTER");
  keys.add("ESC");
  keys.add("BACKSPACE");
  keys.add("SPACE");
  keys.add("PAGE_UP");
  keys.add("PAGE_DOWN");
  keys.add("HOME");
  keys.add("END");
  keys.add("ARROW_UP");
  keys.add("ARROW_DOWN");
  keys.add("ARROW_LEFT");
  keys.add("ARROW_RIGHT");
  keys.add("WIN");
  keys.add("DELETE");
  keys.add("INSERT");
  sendJson(response);
}

void sendKeyIntervalCapabilities(uint32_t requestId) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "keyIntervalCapabilities";
  response["supportsMaxSpeed"] = true;
  response["minKeyIntervalMs"] = kMinKeyIntervalMs;
  response["defaultKeyIntervalMs"] = kDefaultKeyIntervalMs;
  response["maxKeyIntervalMs"] = kMaxKeyIntervalMs;
  sendJson(response);
}

void sendMacroCapabilities(uint32_t requestId) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "macroCapabilities";
  response["protocolExtensionVersion"] = "1.4";
  response["firmwareVersion"] = kFirmwareVersion;
  response["cdcProtocolVersion"] = PASSMGR_USB_CDC_PROTOCOL_VERSION;
  if (negotiatedMtu.load() >= device_settings::kMinSettingsMtu) {
    response["ledStatusConfigurable"] = true;
    if ((deviceSettings.led() & led_status::kConfirmed) && led_status::available())
      response["ledStatusSupported"] = true;
  }
  JsonArray modifiers = response["supportedModifiers"].to<JsonArray>();
  modifiers.add("CTRL");
  modifiers.add("ALT");
  modifiers.add("SHIFT");
  modifiers.add("WIN");
  modifiers.add("RALT");
  JsonArray ranges = response["supportedKeyRanges"].to<JsonArray>();
  ranges.add("A-Z");
  ranges.add("0-9");
  ranges.add("F1-F12");
  sendJson(response);
}

bool typeTransferInProgress() {
  xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
  const bool inProgress = typeTransferActive;
  xSemaphoreGive(typeTransferMutex);
  return inProgress;
}

void handleTypeRequest(JsonDocument& request, uint32_t requestId) {
  if (!usbStarted) {
    sendResponse(requestId, false, "usb_unavailable");
    return;
  }
  if (requestId == lastTypeRequestId) {
    sendResponse(requestId, true, "duplicate_ignored");
    return;
  }
  if (abortTyping.load() || typing.load() || hasPendingTypeJob() || typeTransferInProgress()) {
    sendResponse(requestId, false, "busy");
    return;
  }

  TypeJob job{};
  const char* errorCode = "invalid_type_request";
  if (!parseTypeJob(request, requestId, job, errorCode)) {
    sendResponse(requestId, false, errorCode);
  } else if (!queueTypeJob(job)) {
    sendResponse(requestId, false, "busy");
  } else {
    lastTypeRequestId = requestId;
    sendResponse(requestId, true, "accepted");
  }
  clearJob(job);
}

void sendChunkAccepted(uint32_t requestId, size_t receivedBytes) {
  JsonDocument response;
  response["v"] = 1;
  response["id"] = requestId;
  response["ok"] = true;
  response["code"] = "chunk_received";
  response["receivedBytes"] = receivedBytes;
  sendJson(response);
}

void beginTypeTransfer(uint32_t requestId, JsonVariantConst totalBytesValue) {
  if (!usbStarted) {
    sendResponse(requestId, false, "usb_unavailable");
    return;
  }
  if (requestId == lastTypeRequestId) {
    sendResponse(requestId, true, "duplicate_ignored");
    return;
  }
  if (!totalBytesValue.is<uint32_t>()) {
    sendResponse(requestId, false, "invalid_length");
    return;
  }
  const uint32_t totalBytes = totalBytesValue.as<uint32_t>();
  if (totalBytes == 0 || totalBytes > kMaxAssembledCommandBytes) {
    sendResponse(requestId, false, "invalid_length");
    return;
  }
  if (abortTyping.load() || typing.load() || hasPendingTypeJob()) {
    sendResponse(requestId, false, "busy");
    return;
  }

  xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
  if (typeTransferActive) {
    if (typeTransferId == requestId && typeTransferExpectedBytes == totalBytes) {
      const size_t receivedBytes = typeTransferReceivedBytes;
      typeTransferLastActivityMs = millis();
      xSemaphoreGive(typeTransferMutex);
      sendChunkAccepted(requestId, receivedBytes);
    } else {
      xSemaphoreGive(typeTransferMutex);
      sendResponse(requestId, false, "transfer_in_progress");
    }
    return;
  }

  typeTransferActive = true;
  typeTransferId = requestId;
  typeTransferExpectedBytes = totalBytes;
  typeTransferReceivedBytes = 0;
  typeTransferLastActivityMs = millis();
  typeTransferBuffer[0] = '\0';
  xSemaphoreGive(typeTransferMutex);
  sendResponse(requestId, true, "upload_started");
}

void appendTypeTransferChunk(uint32_t requestId, JsonVariantConst offsetValue,
                             JsonVariantConst dataValue) {
  JsonString chunk = dataValue.as<JsonString>();
  if (!offsetValue.is<uint32_t>() || chunk.isNull() || chunk.size() == 0) {
    xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
    if (typeTransferActive && typeTransferId == requestId) {
      clearTypeTransferLocked();
    }
    xSemaphoreGive(typeTransferMutex);
    sendResponse(requestId, false, "invalid_chunk");
    return;
  }

  const uint32_t offset = offsetValue.as<uint32_t>();
  xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
  if (!typeTransferActive || typeTransferId != requestId) {
    xSemaphoreGive(typeTransferMutex);
    sendResponse(requestId, false, "transfer_not_found");
    return;
  }
  if (offset != typeTransferReceivedBytes ||
      chunk.size() > typeTransferExpectedBytes - typeTransferReceivedBytes) {
    clearTypeTransferLocked();
    xSemaphoreGive(typeTransferMutex);
    sendResponse(requestId, false, "invalid_chunk");
    return;
  }
  if (memchr(chunk.c_str(), '\0', chunk.size()) != nullptr) {
    clearTypeTransferLocked();
    xSemaphoreGive(typeTransferMutex);
    sendResponse(requestId, false, "invalid_chunk");
    return;
  }

  memcpy(typeTransferBuffer + typeTransferReceivedBytes, chunk.c_str(), chunk.size());
  typeTransferReceivedBytes += chunk.size();
  typeTransferBuffer[typeTransferReceivedBytes] = '\0';
  typeTransferLastActivityMs = millis();
  const size_t receivedBytes = typeTransferReceivedBytes;
  xSemaphoreGive(typeTransferMutex);
  sendChunkAccepted(requestId, receivedBytes);
}

void commitTypeTransfer(uint32_t requestId) {
  if (requestId == lastTypeRequestId) {
    sendResponse(requestId, true, "duplicate_ignored");
    return;
  }

  xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
  if (!typeTransferActive || typeTransferId != requestId) {
    xSemaphoreGive(typeTransferMutex);
    sendResponse(requestId, false, "transfer_not_found");
    return;
  }
  if (typeTransferReceivedBytes != typeTransferExpectedBytes) {
    clearTypeTransferLocked();
    xSemaphoreGive(typeTransferMutex);
    sendResponse(requestId, false, "incomplete_transfer");
    return;
  }

  SecureJsonAllocator allocator;
  JsonDocument request(&allocator);
  const DeserializationError parseError =
      deserializeJson(request, typeTransferBuffer, typeTransferReceivedBytes);
  const char* errorCode = nullptr;
  TypeJob job{};
  bool accepted = false;
  if (parseError) {
    errorCode = parseError == DeserializationError::NoMemory
                    ? "insufficient_memory"
                    : "invalid_json";
  } else {
    JsonVariantConst version = request["v"];
    JsonVariantConst idValue = request["id"];
    JsonVariantConst operationValue = request["op"];
    if (!version.is<uint8_t>() || version.as<uint8_t>() != 1 ||
        !idValue.is<uint32_t>() || idValue.as<uint32_t>() != requestId ||
        !operationValue.is<const char*>() ||
        strcmp(operationValue.as<const char*>(), "type") != 0) {
      errorCode = "invalid_envelope";
    } else if (abortTyping.load() || typing.load() || hasPendingTypeJob()) {
      errorCode = "busy";
    } else {
      errorCode = "invalid_type_request";
      if (parseTypeJob(request, requestId, job, errorCode)) {
        if (queueTypeJob(job)) {
          lastTypeRequestId = requestId;
          accepted = true;
        } else {
          errorCode = "busy";
        }
      }
    }
  }
  clearJob(job);
  clearTypeTransferLocked();
  xSemaphoreGive(typeTransferMutex);

  if (accepted) {
    sendResponse(requestId, true, "accepted");
  } else {
    sendResponse(requestId, false, errorCode);
  }
}

void cancelTypeTransfer() {
  uint32_t cancelledRequestId = 0;
  xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
  if (typeTransferActive) {
    cancelledRequestId = typeTransferId;
    clearTypeTransferLocked();
  }
  xSemaphoreGive(typeTransferMutex);
  if (cancelledRequestId != 0) {
    sendResponse(cancelledRequestId, false, "cancelled");
  }
}

void clearTypeTransferOnDisconnect() {
  xSemaphoreTake(typeTransferMutex, portMAX_DELAY);
  clearTypeTransferLocked();
  xSemaphoreGive(typeTransferMutex);
}

void serviceTypeTransferTimeout() {
  if (xSemaphoreTake(typeTransferMutex, 0) != pdTRUE) {
    return;
  }
  uint32_t expiredRequestId = 0;
  if (typeTransferActive &&
      millis() - typeTransferLastActivityMs >= kTypeTransferTimeoutMs) {
    expiredRequestId = typeTransferId;
    clearTypeTransferLocked();
  }
  xSemaphoreGive(typeTransferMutex);
  if (expiredRequestId != 0 && connected.load() && authenticated.load()) {
    sendResponse(expiredRequestId, false, "transfer_timeout");
  }
}

class ServerCallbacks final : public NimBLEServerCallbacks {
 public:
  void onConnect(NimBLEServer* server, NimBLEConnInfo& info) override {
    if (connected.load()) {
      server->disconnect(info);
      return;
    }
    const bool peerWasBonded = NimBLEDevice::isBonded(info.getIdAddress());
    if (!peerWasBonded && !pairingInitialBonds.read()) {
      logUsbCdc("PassMgr pairing: could not read existing bonds");
      server->disconnect(info);
      return;
    }
    connectionHandle.store(info.getConnHandle());
    negotiatedMtu.store(info.getMTU());
    connected.store(true);
    connectionWasBonded.store(peerWasBonded);
    authenticated.store(info.isEncrypted() && info.isAuthenticated() && info.isBonded());
    lastTypeRequestId = 0;
    if (!peerWasBonded && !pairingAvailableAt(millis())) {
      server->disconnect(info);
      return;
    }
    server->updateConnParams(info.getConnHandle(), 6, 12, 0, 200);
    sendStatusEvent();
  }

  void onDisconnect(NimBLEServer*, NimBLEConnInfo& info, int) override {
    if (connectionHandle.load() != info.getConnHandle()) {
      return;
    }
    authenticated.store(false);
    connected.store(false);
    ledAiShell.store(false);
    negotiatedMtu.store(23);
    connectionWasBonded.store(false);
    eventsSubscribed.store(false);
    connectionHandle.store(UINT16_MAX);
    bondDisconnectPending.store(false);
    bondSessionRevoked.store(false);
    abortTyping.store(true);
    cancelRequested.store(false);
    clearTypeTransferOnDisconnect();
    disableUsbRxOnDisconnect();
    lastTypeRequestId = 0;
    sendStatusEvent();
    NimBLEDevice::startAdvertising();
  }

  uint32_t onPassKeyDisplay() override {
    const uint32_t now = millis();
    if (pairingAvailableAt(now)) {
      return pairingPasskey.load();
    }
    if (bleServer != nullptr) {
      bleServer->disconnect(connectionHandle.load());
    }
    return 0;
  }

  void onAuthenticationComplete(NimBLEConnInfo& info) override {
    if (deviceSettings.pairingLocked() && !connectionWasBonded.load()) {
      const NimBLEAddress address = info.getIdAddress();
      for (int i = 0; i < pairingInitialBonds.count; ++i) {
        if (bond_management::equal(pairingInitialBonds.addresses[i], *address.getBase())) {
          connectionWasBonded.store(true);
          break;
        }
      }
    }
    if (deviceSettings.pairingLocked() && !connectionWasBonded.load()) {
      bondSessionRevoked.store(true);
      authenticated.store(false);
      disableUsbRxOnDisconnect();
      const NimBLEAddress address = info.getIdAddress();
      if (NimBLEDevice::isBonded(address) &&
          !bond_management::erase(*address.getBase())) {
        logUsbCdc("PassMgr pairing: failed to remove blocked bond");
      }
      bleServer->disconnect(info);
      sendStatusEvent();
      return;
    }
    const bool secure = !bondSessionRevoked.load() &&
                        info.isEncrypted() && info.isAuthenticated() && info.isBonded();
    authenticated.store(secure);
    if (!secure) {
      disableUsbRxOnDisconnect();
      bleServer->disconnect(info);
    } else {
      connectionWasBonded.store(true);
      if (pairingModeActive.exchange(false)) {
        pairingEndedByAuthentication.store(true);
      }
    }
    sendStatusEvent();
  }
};

class CommandCallbacks final : public NimBLECharacteristicCallbacks {
 public:
  void onWrite(NimBLECharacteristic* characteristic, NimBLEConnInfo& info) override {
    if (bondSessionRevoked.load() || !info.isEncrypted() ||
        !info.isAuthenticated() || !info.isBonded()) {
      sendResponse(0, false, "authentication_required");
      return;
    }

    std::string payload = characteristic->getValue();
    const uint16_t mtu = info.getMTU();
    const size_t maxWriteBytes = mtu > 3 ? mtu - 3 : 0;
    if (payload.empty() || payload.size() > kMaxCommandBytes ||
        payload.size() > maxWriteBytes) {
      cancelTypeTransfer();
      sendResponse(0, false, "invalid_length");
      clearPayload(payload);
      return;
    }

    SecureJsonAllocator allocator;
    JsonDocument request(&allocator);
    const DeserializationError parseError = deserializeJson(request, &payload[0], payload.size());
    if (parseError) {
      cancelTypeTransfer();
      sendResponse(0, false, parseError == DeserializationError::NoMemory
                                  ? "insufficient_memory"
                                  : "invalid_json");
      clearPayload(payload);
      return;
    }

    JsonVariantConst version = request["v"];
    JsonVariantConst idValue = request["id"];
    JsonVariantConst operationValue = request["op"];
    if (!version.is<uint8_t>() || version.as<uint8_t>() != 1 ||
        !idValue.is<uint32_t>() || idValue.as<uint32_t>() == 0 ||
        !operationValue.is<const char*>()) {
      cancelTypeTransfer();
      sendResponse(0, false, "invalid_envelope");
      clearPayload(payload);
      return;
    }

    const uint32_t requestId = idValue.as<uint32_t>();
    const char* operation = operationValue.as<const char*>();

    if (strcmp(operation, "cdcDiagnostics") == 0 && !bootloaderRequested.load()) {
      handleUsbCdcDiagnostics(request, requestId, mtu);
      clearPayload(payload);
      return;
    }
    if (!bootloaderRequested.load() &&
        (strcmp(operation, "ledIdentify") == 0 || strcmp(operation, "ledAiShell") == 0)) {
      handleLedStatus(request, requestId, operation);
      clearPayload(payload);
      return;
    }
    CommandCpuGuard cpuGuard;
    if (!cpuGuard.ready()) {
      sendResponse(requestId, false, "busy");
      clearPayload(payload);
      return;
    }
    negotiatedMtu.store(mtu);

    if (bootloaderRequested.load()) {
      sendResponse(requestId, false, "busy");
    } else if (strcmp(operation, "info") == 0) {
      sendInfo(requestId);
    } else if (strcmp(operation, "capabilities") == 0) {
      sendCapabilities(requestId);
    } else if (strcmp(operation, "keyIntervalCapabilities") == 0) {
      sendKeyIntervalCapabilities(requestId);
    } else if (strcmp(operation, "macroCapabilities") == 0) {
      sendMacroCapabilities(requestId);
    } else if (strcmp(operation, "rxCapabilities") == 0) {
      sendUsbRxCapabilities(requestId);
    } else if (strcmp(operation, "rxEnable") == 0) {
      handleUsbRxEnable(requestId);
    } else if (strcmp(operation, "rxDisable") == 0) {
      handleUsbRxDisable(requestId);
    } else if (strcmp(operation, "rxStatus") == 0) {
      handleUsbRxStatus(requestId);
    } else if (strcmp(operation, "rxRead") == 0) {
      handleUsbRxRead(request, requestId);
    } else if (strcmp(operation, "rxCommit") == 0) {
      handleUsbRxCommit(request, requestId);
    } else if (strcmp(operation, "rxCancel") == 0) {
      handleUsbRxCancel(requestId);
    } else if (strcmp(operation, "deviceSettingsGet") == 0 ||
               strcmp(operation, "deviceSettingsSet") == 0 ||
               strcmp(operation, "deviceSettingsReset") == 0) {
      handleDeviceSettings(request, requestId, operation);
    } else if (strcmp(operation, "bondedDevicesGet") == 0 ||
               strcmp(operation, "bondedDeviceRemove") == 0 ||
               strcmp(operation, "bondedDevicesClear") == 0 ||
               strcmp(operation, "bondedDeviceSetName") == 0) {
      handleBondManagement(request, requestId, operation, info);
    } else if (strcmp(operation, "ping") == 0) {
      sendResponse(requestId, true, "pong");
    } else if (strcmp(operation, "status") == 0) {
      sendStatusEvent();
    } else if (strcmp(operation, "setConfig") == 0) {
      JsonVariantConst interval = request["keyIntervalMs"];
      if (!interval.is<uint16_t>()) {
        sendResponse(requestId, false, "invalid_interval");
      } else {
        const uint16_t requested = interval.as<uint16_t>();
        if ((requested != 0 && requested < kMinKeyIntervalMs) || requested > kMaxKeyIntervalMs) {
          sendResponse(requestId, false, "invalid_interval");
        } else {
          keyIntervalMs.store(requested);
          sendResponse(requestId, true, "config_updated");
          publishStatus();
        }
      }
    } else if (strcmp(operation, "cancel") == 0) {
      cancelTypeTransfer();
      cancelRequested.store(true);
      sendResponse(requestId, true, "cancel_requested");
    } else if (strcmp(operation, "type") == 0) {
      handleTypeRequest(request, requestId);
    } else if (strcmp(operation, "typeBegin") == 0) {
      beginTypeTransfer(requestId, request["totalBytes"]);
    } else if (strcmp(operation, "typeChunk") == 0) {
      appendTypeTransferChunk(requestId, request["offset"], request["data"]);
    } else if (strcmp(operation, "typeCommit") == 0) {
      commitTypeTransfer(requestId);
    } else {
      sendResponse(requestId, false, "unsupported_operation");
    }

    clearPayload(payload);
  }
};

class EventCallbacks final : public NimBLECharacteristicCallbacks {
 public:
  void onSubscribe(NimBLECharacteristic*, NimBLEConnInfo& info, uint16_t value) override {
    if (info.getConnHandle() == connectionHandle.load()) {
      eventsSubscribed.store((value & 1) != 0);
    }
  }
};

// Only the Arduino loop owns HID typing and the report state. A failed
// submission/completion may still have reached the host: keep the release
// pending until USB is usable again, and never start another job before it.
bool maxSpeedJob = false;
bool hidReleasePending = false;
KeyReport heldReport{};

bool releaseMaxKeys() {
  if (!hidReleasePending) return true;
  const KeyReport released{};
  if (!shortcutHid.SendReport(HID_REPORT_ID_KEYBOARD, &released, sizeof(released))) {
    return false;
  }
  hidReleasePending = false;
  heldReport = {};
  return true;
}

bool sendMaxKey(const KeyReport& report, bool standalone) {
  // A full-state report releases the previous usage while pressing the new
  // one. Repeated usages (including e.g. 'a' then 'A'), modifier changes and
  // explicit shortcuts require a separate release first.
  if (hidReleasePending &&
      (standalone || heldReport.keys[0] == report.keys[0] ||
       heldReport.modifiers != report.modifiers) && !releaseMaxKeys()) {
    return false;
  }
  if (cancelRequested.load() || abortTyping.load()) return false;
  hidReleasePending = true;
  if (!shortcutHid.SendReport(HID_REPORT_ID_KEYBOARD, &report, sizeof(report))) return false;
  heldReport = report;
  return !standalone || releaseMaxKeys();
}

KeyReport textKeyReport(uint8_t ascii) {
  KeyReport report{};
  const uint8_t mapped = ascii < 128 ? KeyboardLayout_en_US[ascii] : 0;
  if (mapped & SHIFT) report.modifiers |= 0x02;
  if (mapped & ALT_GR) report.modifiers |= 0x40;
  const uint8_t usage = mapped & ~(SHIFT | ALT_GR);
  report.keys[0] = usage == ISO_REPLACEMENT ? ISO_KEY : usage;
  return report;
}

void finishTyping(bool success, const char* resultCode) {
  if (maxSpeedJob) {
    if (!releaseMaxKeys() && success) {
      success = false;
      resultCode = "keyboard_write_failed";
    }
  } else {
    keyboard.releaseAll();
  }
  const uint32_t requestId = activeJob.requestId;
  clearJob(activeJob);
  hasActiveJob = false;
  activeActionIndex = 0;
  activeTextIndex = 0;
  hasTypedKey = false;
  delayActive = false;
  lcdTypingHold = success;
  lcdTypingEndedMs = millis();
  typing.store(false);
  cancelRequested.store(false);
  if (!success && (deviceSettings.led() & led_status::kEnabled) &&
      strcmp(resultCode, "keyboard_write_failed") == 0) {
    led_status::communicationError();
  }

  if (strcmp(resultCode, "disconnected") != 0 &&
      connected.load() && authenticated.load()) {
    sendResponse(requestId, success, resultCode);
    publishStatus();
  }
}

void startNextJob() {
  if (hasActiveJob || !authenticated.load()) {
    return;
  }
  portENTER_CRITICAL(&jobMux);
  if (hasPendingJob) {
    memcpy(&activeJob, &pendingJob, sizeof(activeJob));
    wipeMemory(&pendingJob, sizeof(pendingJob));
    hasPendingJob = false;
    hasActiveJob = true;
    maxSpeedJob = keyIntervalMs.load() == 0;
    activeActionIndex = 0;
    activeTextIndex = 0;
    hasTypedKey = false;
    delayActive = false;
    typing.store(true);
  }
  portEXIT_CRITICAL(&jobMux);
  if (hasActiveJob) {
    publishStatus();
  }
}

bool processTyping() {
  if (abortTyping.exchange(false)) {
    lcdTypingHold = false;
    clearPendingJob();
    if (hasActiveJob) {
      finishTyping(false, "disconnected");
    } else {
      typing.store(false);
    }
    return false;
  }

  if (cancelRequested.load()) {
    lcdTypingHold = false;
    const uint32_t pendingRequestId = cancelPendingJob();
    if (hasActiveJob) {
      finishTyping(false, "cancelled");
    } else {
      cancelRequested.store(false);
      if (pendingRequestId != 0 && connected.load() && authenticated.load()) {
        sendResponse(pendingRequestId, false, "cancelled");
      }
    }
    return false;
  }

  if (!hasActiveJob && !releaseMaxKeys()) return false;

  if (!connected.load() || !authenticated.load()) {
    return false;
  }

  startNextJob();
  if (!hasActiveJob) {
    return false;
  }

  const uint16_t interval = maxSpeedJob ? 0 : keyIntervalMs.load();
  while (activeActionIndex < activeJob.actionCount) {
    const TypeAction action = activeJob.actions[activeActionIndex];
    if (action.kind == ActionKind::Delay) {
      if (!delayActive) {
        if (hasTypedKey && millis() - lastKeyAt < interval) {
          return false;
        }
        if (maxSpeedJob && !releaseMaxKeys()) {
          finishTyping(false, "keyboard_write_failed");
          return false;
        }
        delayActive = true;
        delayStartedAt = millis();
        return false;
      }
      if (millis() - delayStartedAt < action.delayMs) {
        return false;
      }
      delayActive = false;
      ++activeActionIndex;
      continue;
    }

    if (!maxSpeedJob && action.kind == ActionKind::Key && action.key != KEY_LEFT_GUI) {
      if (hasTypedKey && millis() - lastKeyAt < interval) {
        return false;
      }
      keyboard.write(action.key);
      lastKeyAt = millis();
      hasTypedKey = true;
      ++activeActionIndex;
      continue;
    }

    if (action.kind == ActionKind::Shortcut || action.kind == ActionKind::Key) {
      if (hasTypedKey && millis() - lastKeyAt < interval) {
        return false;
      }
      KeyReport report{};
      report.modifiers = action.modifiers;
      if (action.key == KEY_LEFT_GUI) {
        report.modifiers |= 0x08;
      } else if (action.key >= 0x88) {
        report.keys[0] = action.key - 0x88;
      } else if (action.key >= 'a' && action.key <= 'z') {
        report.keys[0] = action.key - 'a' + 0x04;
      } else if (action.key >= '1' && action.key <= '9') {
        report.keys[0] = action.key - '1' + 0x1e;
      } else {
        report.keys[0] = action.key == '0' ? 0x27 : 0x2c;
      }
      const bool sent = maxSpeedJob
          ? sendMaxKey(report, true)
          : shortcutHid.SendReport(HID_REPORT_ID_KEYBOARD, &report, sizeof(report));
      if (!maxSpeedJob) keyboard.releaseAll();
      if (!sent) {
        if (maxSpeedJob && (cancelRequested.load() || abortTyping.load())) return false;
        finishTyping(false, "keyboard_write_failed");
        return false;
      }
      lastKeyAt = millis();
      hasTypedKey = true;
      ++activeActionIndex;
      if (maxSpeedJob) return true;
      continue;
    }

    const char* text = action.kind == ActionKind::Username ? activeJob.username
                       : action.kind == ActionKind::Password ? activeJob.password
                       : action.kind == ActionKind::CustomText ? activeJob.customText
                       : activeJob.inlineText + action.textOffset;
    if (text[activeTextIndex] == '\0') {
      activeTextIndex = 0;
      ++activeActionIndex;
      continue;
    }
    if (hasTypedKey && millis() - lastKeyAt < interval) {
      return false;
    }
    const uint8_t character = static_cast<uint8_t>(text[activeTextIndex]);
    bool sent;
    if (maxSpeedJob) {
      const KeyReport report = textKeyReport(character);
      sent = report.keys[0] != 0 && sendMaxKey(report, false);
    } else {
      sent = keyboard.write(character) != 0;
    }
    if (!sent) {
      if (maxSpeedJob && (cancelRequested.load() || abortTyping.load())) return false;
      finishTyping(false, "keyboard_write_failed");
      return false;
    }
    ++activeTextIndex;
    lastKeyAt = millis();
    hasTypedKey = true;
    return maxSpeedJob;
  }

  finishTyping(true, "completed");
  return false;
}

void initializeDisplay() {
  pinMode(kBacklightPin, OUTPUT);
  digitalWrite(kBacklightPin, LOW);
  auto& display = lcdDisplay();
  display.init();
  display.setRotation(3);
  display.fillScreen(TFT_BLACK);
}

void initializeBluetooth() {
  if (!NimBLEDevice::init(deviceName)) {
    logUsbCdc("PassMgr BLE initialization failed");
    return;
  }
  bond_management::Snapshot bonds;
  bond_management::Metadata metadata;
  if (!bonds.read() || !metadata.load() || !metadata.reconcile(bonds)) {
    logUsbCdc("PassMgr bonds: metadata reconciliation failed");
  }
  NimBLEDevice::setMTU(517);
  NimBLEDevice::setSecurityAuth(true, true, true);
  NimBLEDevice::setSecurityIOCap(BLE_HS_IO_DISPLAY_ONLY);
  NimBLEDevice::setSecurityPasskey(123456);
  NimBLEDevice::setPower(ESP_PWR_LVL_P9);

  bleServer = NimBLEDevice::createServer();
  bleServer->setCallbacks(new ServerCallbacks());
  bleServer->advertiseOnDisconnect(true);

  NimBLEService* service = bleServer->createService(kServiceUuid);
  commandCharacteristic = service->createCharacteristic(
      kCommandUuid, NIMBLE_PROPERTY::WRITE | NIMBLE_PROPERTY::WRITE_AUTHEN);
  commandCharacteristic->setCallbacks(new CommandCallbacks());

  eventCharacteristic = service->createCharacteristic(
      kEventUuid, NIMBLE_PROPERTY::NOTIFY);
  eventCharacteristic->setCallbacks(new EventCallbacks());
  statusCharacteristic = service->createCharacteristic(
      kStatusUuid, NIMBLE_PROPERTY::READ | NIMBLE_PROPERTY::NOTIFY);

  NimBLEAdvertising* advertising = NimBLEDevice::getAdvertising();
  advertising->enableScanResponse(true);
  advertising->setName(deviceName);
  advertising->addServiceUUID(kServiceUuid);
  advertising->setMinInterval(32);
  advertising->setMaxInterval(48);
  const bool started = advertising->start();
  bleAdvertising.store(started);
  publishStatus();
  logUsbCdc(started ? "PassMgr BLE advertising started" : "PassMgr BLE advertising failed");
}

void activatePairingMode() {
  if (deviceSettings.pairingLocked()) {
    showLcdNotice(LcdNotice::PairingLocked);
    return;
  }
  if (bleServer == nullptr || (connected.load() && authenticated.load()) ||
      pairingModeActive.load()) {
    return;
  }
  if (!ensureActiveCpu()) {
    logUsbCdc("PassMgr CPU: pairing could not start");
    return;
  }

  xSemaphoreTake(cpuMutex, portMAX_DELAY);
  if (deviceSettings.pairingLocked() || (connected.load() && authenticated.load())) {
    xSemaphoreGive(cpuMutex);
    return;
  }
  pairingPasskey.store(generatePairingPasskey());
  pairingStartedMs.store(millis());
  pairingEndedByAuthentication.store(false);
  pairingScreenDrawn = false;
  lastDisplayedState = UINT16_MAX;
  lastDisplayedInterval = UINT16_MAX;
  pairingModeActive.store(true);
  xSemaphoreGive(cpuMutex);
  cancelLcdTimer();
  lcdRequestWake();
}

void finishPairingMode(bool abortUnbondedPeer) {
  pairingPasskey.store(0);
  pairingScreenDrawn = false;
  lastPairingProgressWidth = -1;
  lastDisplayedState = UINT16_MAX;
  lastDisplayedInterval = UINT16_MAX;

  const bool secureConnection = connected.load() && authenticated.load();
  if (abortUnbondedPeer && !secureConnection && connected.load() &&
      !connectionWasBonded.load()) {
    bleServer->disconnect(connectionHandle.load());
  }

  if (secureConnection) {
    cancelLcdTimer();
  } else {
    startLcdTimer(LCD_DISCONNECT_TIMEOUT_MS);
    lcdRequestWake();
  }
}

void servicePairingMode() {
  if (pairingEndedByAuthentication.exchange(false)) {
    finishPairingMode(false);
    return;
  }
  if (pairingModeActive.load() &&
      millis() - pairingStartedMs.load() >= PAIRING_TIMEOUT_MS) {
    pairingModeActive.store(false);
    finishPairingMode(true);
  }
}

void initializeBootButton() {
  pinMode(kBootButtonPin, INPUT_PULLUP);
}

void resetSettingsFromBootButton() {
  bool success = false;
  const bool diagnosticsWereEnabled = deviceSettings.cdcDiagnosticsEnabled();
  if (!connected.load() && !typing.load() && !bootloaderRequested.load() &&
      ensureActiveCpu()) {
    xSemaphoreTake(cpuMutex, portMAX_DELAY);
    if (!connected.load() && !typing.load() && !bootloaderRequested.load()) {
      success = deviceSettings.reset();
    }
    if (success && diagnosticsWereEnabled && !deviceSettings.cdcDiagnosticsEnabled())
      discardPendingUsbCdcDiagnostics();
    xSemaphoreGive(cpuMutex);
  }
  if (success && pairingModeActive.exchange(false)) {
    finishPairingMode(true);
  }
  logUsbCdc(success ? "PassMgr settings reset; reconnect USB to apply"
                         : "PassMgr settings reset failed");
  showLcdNotice(success ? LcdNotice::SettingsReset : LcdNotice::SettingsResetFailed);
}

void serviceBootButton() {
  static int lastRawState = HIGH;
  static int stableState = HIGH;
  static uint32_t lastRawChangeMs = 0;
  static uint32_t pressedMs = 0;
  static bool resetHandled = false;

  const uint32_t now = millis();
  const int rawState = digitalRead(kBootButtonPin);
  if (rawState != lastRawState) {
    lastRawState = rawState;
    lastRawChangeMs = now;
  }
  if (now - lastRawChangeMs >= kButtonDebounceMs && rawState != stableState) {
    stableState = rawState;
    if (stableState == LOW) {
      pressedMs = now;
      resetHandled = false;
    } else if (!resetHandled) {
      if (lastRawChangeMs - pressedMs >= kSettingsResetHoldMs) {
        resetHandled = true;
        resetSettingsFromBootButton();
        return;
      }
      if (!(connected.load() && authenticated.load())) {
        if (pairingModeActive.load()) {
          pairingModeActive.store(false);
          finishPairingMode(true);
        } else {
          activatePairingMode();
        }
      }
    }
  }
  if (stableState == LOW && rawState == LOW && !resetHandled &&
      now - pressedMs >= kSettingsResetHoldMs) {
    resetHandled = true;
    resetSettingsFromBootButton();
  }
}

}  // namespace

extern "C" void passmgr_cdc_session_ended(void) {
  observeUsbCdcSessionEnd();
}

void setup() {
  bootTrace("setup.enter");
  cpuMutex = xSemaphoreCreateMutexStatic(&cpuMutexStorage);
  if (cpuMutex == nullptr) {
    logUsbCdc("PassMgr CPU: mutex initialization failed");
    abort();
  }
  usbRxMutex = xSemaphoreCreateMutexStatic(&usbRxMutexStorage);
  if (usbRxMutex == nullptr) {
    logUsbCdc("PassMgr RX: mutex initialization failed");
    abort();
  }
  bootTrace("setup.mutexes.ready");
  Serial.enableReboot(false);
  Serial.begin(115200);
  Serial.onEvent(ARDUINO_USB_CDC_RX_OVERFLOW_EVENT, usbCdcEvent);
  USB.onEvent(ARDUINO_USB_STARTED_EVENT, usbMountedEvent);
  if (!ensureActiveCpu()) {
    logUsbCdc("PassMgr CPU: startup at full frequency failed");
  }

  bootTrace("setup.settings.before");
  deviceSettings.load();
  bootTrace("setup.settings.after");
  const device_settings::Settings& usbSettings = deviceSettings.current();
  // TinyUSB adds the mandatory bmAttributes bit 7. Clear self-powered and
  // leave the core's 500 mA bMaxPower setting unchanged.
  const bool usbPowerConfigured = USB.usbAttributes(0);
  const bool usbIdentityConfigured =
      USB.VID(usbSettings.usbVid) && USB.PID(usbSettings.usbPid) &&
      USB.manufacturerName(usbSettings.usbManufacturer) &&
      USB.productName(usbSettings.usbProduct);
  bootTrace("setup.usb.begin.before");
  usbBeginMs = millis();
  usbStarted = USB.begin();
  if (usbStarted) usbReadyMs = millis();
  bootTrace("setup.usb.begin.after", usbStarted);
  if (usbStarted) {
    keyboard.begin();
  } else {
    logUsbCdc("PassMgr USB initialization failed");
  }

  // The core's usbd task can enumerate while the Arduino loop task initializes LCD.
  bootTrace("setup.lcd.before");
  initializeDisplay();
  bootTrace("setup.lcd.after");

  if (!deviceSettings.writable() || deviceSettings.needsRepair()) {
    logUsbCdc("PassMgr settings: defaults used; stored configuration unavailable or invalid");
  }
  if (!usbPowerConfigured || !usbIdentityConfigured) {
    logUsbCdc("PassMgr USB configuration failed");
  }
  typeTransferMutex = xSemaphoreCreateMutexStatic(&typeTransferMutexStorage);
  if (typeTransferMutex == nullptr) {
    logUsbCdc("PassMgr transfer: mutex initialization failed");
    abort();
  }
  const uint64_t chipId = ESP.getEfuseMac();
  snprintf(deviceId, sizeof(deviceId), "%012llX",
           static_cast<unsigned long long>(chipId));
  snprintf(deviceName, sizeof(deviceName), "%s%.6s",
           kDevicePrefix, deviceId + 6);
  bootTrace("setup.ble.before");
  initializeBluetooth();
  displayStatus();
  startLcdTimer(LCD_STARTUP_TIMEOUT_MS);
  initializeBootButton();
  bootTrace("setup.end");
}

void loop() {
  ++usbLoopIterations;
  if (usbStarted) serviceUsbCdcTx();
  serviceCpuCommandRequest();
  serviceBondDisconnect();
  serviceTypeTransferTimeout();
  if (usbStarted) {
    serviceUsbSerialRx();
    serviceUsbBootReply();
    reportUsbCdcTxDiagnostics();
  }
  if (bootloaderRequested.load()) {
    delay(1);
    return;
  }
  if (connected.load() && !cpuActiveFailed &&
      getCpuFrequencyMhz() != kCpuActiveMhz) {
    ensureActiveCpu();
  }
  const bool maxSpeedProgress =
      usbStarted && (getCpuFrequencyMhz() == kCpuActiveMhz || hidReleasePending) &&
      processTyping();
  serviceBootButton();
  servicePairingMode();
  updateLcdPower();

  static uint32_t lastDisplayUpdate = 0;
  const uint32_t now = millis();
  const uint16_t ledSettings = deviceSettings.led();
  static bool ledWasConfirmed = false;
  static bool previousAiTransfer = false;
  if ((ledSettings & led_status::kConfirmed) || ledWasConfirmed) {
    ledWasConfirmed = true;
    if (ledSettings & led_status::kEnabled) {
      // A short frame can start and finish within one loop iteration.
      static uint32_t observedAcks = 0, cdcPulseStart = 0;
      static bool cdcPulse = false;
      const bool bleConnected = connected.load();
      const bool aiShell = bleConnected && ledAiShell.load();
      const uint32_t acks = usbCdcAcks.load();
      if (!aiShell || !previousAiTransfer) {
        cdcPulse = false;
      } else if (acks != observedAcks) {
        cdcPulseStart = now;
        cdcPulse = true;
      }
      previousAiTransfer = aiShell;
      observedAcks = acks;
      cdcPulse = cdcPulse && now - cdcPulseStart < 60;
      led_status::service(now, ledSettings, {bleConnected, pairingModeActive.load(), aiShell,
          typing.load(), usbRxEnabled.load(), cdcPulse || ledReceivingBody.load()});
    } else {
      previousAiTransfer = false;
      led_status::service(now, ledSettings, {});
    }
  }
  const bool showTyping = lcdShowsTyping(now);
  const bool lcdTypingChanged = lcdNotice == LcdNotice::None && !pairingModeActive.load() &&
                                showTyping != (lastDisplayedState == 3);
  if (lcdIsOn() && (lcdTypingChanged || now - lastDisplayUpdate >= 100)) {
    lastDisplayUpdate = now;
    displayStatus();
  }
  // Successful MAX iterations already wait on USB completion. Keep the
  // normal yielding path for idle, explicit delays and USB failures.
  if (!maxSpeedProgress) delay(1);
}
