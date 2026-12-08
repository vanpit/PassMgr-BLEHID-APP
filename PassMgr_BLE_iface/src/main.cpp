#include <Arduino.h>
#include <ArduinoJson.h>
#include <TFT_eSPI.h>
#include <NimBLEDevice.h>
#include <USB.h>
#include <USBHIDKeyboard.h>
#include <esp_random.h>

#include <atomic>
#include <cstring>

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
constexpr size_t kMaxActions = 8;
constexpr uint16_t kDefaultKeyIntervalMs = 50;
constexpr uint16_t kMinKeyIntervalMs = 10;
constexpr uint16_t kMaxKeyIntervalMs = 500;
constexpr uint32_t kCpuActiveMhz = 240;
constexpr uint32_t kCpuIdleMhz = 80;
constexpr uint32_t kCpuCommandWaitMs = 1000;

// LCD power management timeouts.
constexpr uint32_t LCD_STARTUP_TIMEOUT_MS = 300000;    // No app connection since boot.
constexpr uint32_t LCD_DISCONNECT_TIMEOUT_MS = 30000;  // Grace period after disconnect.
constexpr uint32_t PAIRING_TIMEOUT_MS = 60000;
constexpr uint32_t kButtonDebounceMs = 35;
// ST7735 datasheet: minimum 120 ms between SLPIN and SLPOUT, and 120 ms after
// SLPOUT before the panel output is stable.
constexpr uint32_t kLcdSleepInSettleMs = 120;
constexpr uint32_t kLcdSleepOutSettleMs = 120;

enum class ActionKind : uint8_t {
  Username,
  Password,
  Key
};

struct TypeAction {
  ActionKind kind;
  uint8_t key;
};

struct TypeJob {
  uint32_t requestId;
  uint8_t actionCount;
  TypeAction actions[kMaxActions];
  char username[kMaxUsernameBytes + 1];
  char password[kMaxPasswordBytes + 1];
};

TFT_eSPI display;
USBHIDKeyboard keyboard;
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
std::atomic<uint16_t> keyIntervalMs{kDefaultKeyIntervalMs};
std::atomic<uint16_t> connectionHandle{UINT16_MAX};
std::atomic<uint32_t> pairingPasskey{0};
std::atomic<uint32_t> pairingStartedMs{0};

portMUX_TYPE jobMux = portMUX_INITIALIZER_UNLOCKED;
TypeJob pendingJob{};
bool hasPendingJob = false;
TypeJob activeJob{};
bool hasActiveJob = false;
uint8_t activeActionIndex = 0;
size_t activeTextIndex = 0;
uint32_t lastKeyAt = 0;
bool hasTypedKey = false;
uint32_t lastTypeRequestId = 0;
char deviceId[13]{};
char deviceName[24]{};
uint16_t lastDisplayedState = UINT16_MAX;
uint16_t lastDisplayedInterval = UINT16_MAX;
bool pairingScreenDrawn = false;
int16_t lastPairingProgressWidth = -1;

StaticSemaphore_t cpuMutexStorage;
SemaphoreHandle_t cpuMutex = nullptr;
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
    Serial.printf("PassMgr CPU: %lu -> %lu MHz\n",
                  static_cast<unsigned long>(before),
                  static_cast<unsigned long>(after));
    return true;
  }

  cpuIdleDisabled = true;
  Serial.printf("PassMgr CPU: failed to set %lu MHz (actual %lu MHz)\n",
                static_cast<unsigned long>(mhz),
                static_cast<unsigned long>(after));
  if (after != kCpuActiveMhz) {
    const bool restored = setCpuFrequencyMhz(kCpuActiveMhz);
    const uint32_t actual = getCpuFrequencyMhz();
    Serial.printf("PassMgr CPU: fallback to %lu MHz %s (actual %lu MHz)\n",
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
          Serial.println("PassMgr CPU: command wait timed out");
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
      Serial.println("PassMgr CPU: command rejected without active frequency");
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

void clearJob(TypeJob& job) {
  volatile uint8_t* bytes = reinterpret_cast<volatile uint8_t*>(&job);
  for (size_t i = 0; i < sizeof(job); ++i) {
    bytes[i] = 0;
  }
}

void clearPayload(std::string& payload) {
  volatile char* bytes = payload.empty() ? nullptr : &payload[0];
  for (size_t i = 0; i < payload.size(); ++i) {
    bytes[i] = 0;
  }
}

bool queueTypeJob(const TypeJob& job) {
  bool queued = false;
  portENTER_CRITICAL(&jobMux);
  if (!hasPendingJob && !typing.load()) {
    memcpy(&pendingJob, &job, sizeof(pendingJob));
    hasPendingJob = true;
    queued = true;
  }
  portEXIT_CRITICAL(&jobMux);
  return queued;
}

void clearPendingJob() {
  portENTER_CRITICAL(&jobMux);
  clearJob(pendingJob);
  hasPendingJob = false;
  portEXIT_CRITICAL(&jobMux);
}

uint32_t cancelPendingJob() {
  uint32_t requestId = 0;
  portENTER_CRITICAL(&jobMux);
  if (hasPendingJob) {
    requestId = pendingJob.requestId;
    clearJob(pendingJob);
    hasPendingJob = false;
  }
  portEXIT_CRITICAL(&jobMux);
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
    Serial.println("PassMgr event notification failed");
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
  return pairingModeActive.load() &&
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

void displayStatus() {
  if (pairingModeActive.load()) {
    drawPairingScreen(millis());
    return;
  }
  if (pairingScreenDrawn) {
    pairingScreenDrawn = false;
    lastDisplayedState = UINT16_MAX;
    lastDisplayedInterval = UINT16_MAX;
  }

  uint16_t state = 0;
  if (connected.load()) {
    state = authenticated.load() ? (typing.load() ? 3 : 2) : 1;
  } else if (!bleAdvertising.load()) {
    state = 4;
  }
  const uint16_t interval = keyIntervalMs.load();
  if (state == lastDisplayedState && interval == lastDisplayedInterval) {
    return;
  }
  lastDisplayedState = state;
  lastDisplayedInterval = interval;

  display.fillScreen(TFT_BLACK);
  display.setTextColor(TFT_WHITE, TFT_BLACK);
  display.setTextSize(1);
  display.setCursor(4, 5);
  display.print("PASSMGR  ");
  display.setTextColor(TFT_CYAN, TFT_BLACK);
  display.println(deviceId);

  display.setCursor(4, 25);
  display.setTextColor(state == 2 ? TFT_GREEN : (state == 3 ? TFT_YELLOW : TFT_WHITE), TFT_BLACK);
  switch (state) {
    case 1:
      display.println("BLE CONNECTED");
      break;
    case 2:
      display.println("APP CONNECTED");
      display.setCursor(4, 39);
      display.println("Keyboard ready");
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

  display.setCursor(4, 64);
  display.setTextColor(TFT_DARKGREY, TFT_BLACK);
  display.printf("Interval %u ms", keyIntervalMs.load());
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
  display.writecommand(ST7735_DISPOFF);
  display.writecommand(ST7735_SLPIN);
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

void serviceLcdWake(uint32_t now) {
  switch (lcdPowerState) {
    case LcdPowerState::SleepSettle:
      if (now - lcdSleepEnteredMs >= kLcdSleepInSettleMs) {
        lcdPowerState = LcdPowerState::Off;
      }
      break;
    case LcdPowerState::WakeGuard:
      if (now - lcdSleepEnteredMs >= kLcdSleepInSettleMs) {
        display.writecommand(ST7735_SLPOUT);
        lcdWakeStartedMs = now;
        lcdPowerState = LcdPowerState::WakeSettle;
      }
      break;
    case LcdPowerState::WakeSettle:
      if (now - lcdWakeStartedMs >= kLcdSleepOutSettleMs) {
        display.writecommand(ST7735_DISPON);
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
  const char* source = value.as<const char*>();
  const size_t length = strlen(source);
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
  if (strcmp(name, "TAB") == 0) {
    key = KEY_TAB;
  } else if (strcmp(name, "ENTER") == 0) {
    key = KEY_RETURN;
  } else if (strcmp(name, "ESC") == 0) {
    key = KEY_ESC;
  } else if (strcmp(name, "BACKSPACE") == 0) {
    key = KEY_BACKSPACE;
  } else {
    return false;
  }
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
        job.actions[job.actionCount++] = {ActionKind::Username, 0};
      } else if (strcmp(field, "password") == 0 && !needsPassword) {
        needsPassword = true;
        job.actions[job.actionCount++] = {ActionKind::Password, 0};
      } else {
        errorCode = "invalid_field";
        return false;
      }
    } else if (object["key"].is<const char*>()) {
      uint8_t key = 0;
      if (!parseKey(object["key"].as<const char*>(), key)) {
        errorCode = "unsupported_key";
        return false;
      }
      job.actions[job.actionCount++] = {ActionKind::Key, key};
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
  if ((!needsUsername && !request["username"].isUnbound()) ||
      (!needsPassword && !request["password"].isUnbound())) {
    errorCode = "unused_credential";
    return false;
  }
  return true;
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
  response["keyIntervalMs"] = keyIntervalMs.load();
  response["maxCommandBytes"] = kMaxCommandBytes;
  response["maxUsernameBytes"] = kMaxUsernameBytes;
  response["maxPasswordBytes"] = kMaxPasswordBytes;
  JsonArray operations = response["operations"].to<JsonArray>();
  operations.add("info");
  operations.add("ping");
  operations.add("status");
  operations.add("setConfig");
  operations.add("type");
  operations.add("cancel");
  sendJson(response);
}

class ServerCallbacks final : public NimBLEServerCallbacks {
 public:
  void onConnect(NimBLEServer* server, NimBLEConnInfo& info) override {
    if (connected.load()) {
      server->disconnect(info);
      return;
    }
    const bool peerWasBonded = NimBLEDevice::isBonded(info.getIdAddress());
    connectionHandle.store(info.getConnHandle());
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
    connectionWasBonded.store(false);
    eventsSubscribed.store(false);
    connectionHandle.store(UINT16_MAX);
    abortTyping.store(true);
    cancelRequested.store(false);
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
    const bool secure = info.isEncrypted() && info.isAuthenticated() && info.isBonded();
    authenticated.store(secure);
    if (!secure) {
      bleServer->disconnect(info);
    } else if (pairingModeActive.exchange(false)) {
      pairingEndedByAuthentication.store(true);
    }
    sendStatusEvent();
  }
};

class CommandCallbacks final : public NimBLECharacteristicCallbacks {
 public:
  void onWrite(NimBLECharacteristic* characteristic, NimBLEConnInfo& info) override {
    if (!info.isEncrypted() || !info.isAuthenticated() || !info.isBonded()) {
      sendResponse(0, false, "authentication_required");
      return;
    }

    CommandCpuGuard cpuGuard;
    if (!cpuGuard.ready()) {
      sendResponse(0, false, "busy");
      return;
    }

    std::string payload = characteristic->getValue();
    if (payload.empty() || payload.size() > kMaxCommandBytes) {
      sendResponse(0, false, "invalid_length");
      clearPayload(payload);
      return;
    }

    JsonDocument request;
    const DeserializationError parseError = deserializeJson(request, &payload[0], payload.size());
    if (parseError) {
      sendResponse(0, false, "invalid_json");
      clearPayload(payload);
      return;
    }

    JsonVariantConst version = request["v"];
    JsonVariantConst idValue = request["id"];
    JsonVariantConst operationValue = request["op"];
    if (!version.is<uint8_t>() || version.as<uint8_t>() != 1 ||
        !idValue.is<uint32_t>() || idValue.as<uint32_t>() == 0 ||
        !operationValue.is<const char*>()) {
      sendResponse(0, false, "invalid_envelope");
      clearPayload(payload);
      return;
    }

    const uint32_t requestId = idValue.as<uint32_t>();
    const char* operation = operationValue.as<const char*>();

    if (strcmp(operation, "info") == 0) {
      sendInfo(requestId);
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
        if (requested < kMinKeyIntervalMs || requested > kMaxKeyIntervalMs) {
          sendResponse(requestId, false, "invalid_interval");
        } else {
          keyIntervalMs.store(requested);
          sendResponse(requestId, true, "config_updated");
          publishStatus();
        }
      }
    } else if (strcmp(operation, "cancel") == 0) {
      cancelRequested.store(true);
      sendResponse(requestId, true, "cancel_requested");
    } else if (strcmp(operation, "type") == 0) {
      if (requestId == lastTypeRequestId) {
        sendResponse(requestId, true, "duplicate_ignored");
      } else if (abortTyping.load() || typing.load() || hasPendingTypeJob()) {
        sendResponse(requestId, false, "busy");
      } else {
        TypeJob job{};
        const char* errorCode = "invalid_type_request";
        if (!parseTypeJob(request, requestId, job, errorCode)) {
          sendResponse(requestId, false, errorCode);
        } else if (!queueTypeJob(job)) {
          clearJob(job);
          sendResponse(requestId, false, "busy");
        } else {
          lastTypeRequestId = requestId;
          sendResponse(requestId, true, "accepted");
        }
        clearJob(job);
      }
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

void finishTyping(bool success, const char* resultCode) {
  keyboard.releaseAll();
  const uint32_t requestId = activeJob.requestId;
  clearJob(activeJob);
  hasActiveJob = false;
  activeActionIndex = 0;
  activeTextIndex = 0;
  hasTypedKey = false;
  typing.store(false);
  cancelRequested.store(false);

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
    clearJob(pendingJob);
    hasPendingJob = false;
    hasActiveJob = true;
    activeActionIndex = 0;
    activeTextIndex = 0;
    hasTypedKey = false;
    typing.store(true);
  }
  portEXIT_CRITICAL(&jobMux);
  if (hasActiveJob) {
    publishStatus();
  }
}

void processTyping() {
  if (abortTyping.exchange(false)) {
    clearPendingJob();
    if (hasActiveJob) {
      finishTyping(false, "disconnected");
    } else {
      typing.store(false);
    }
    return;
  }

  if (cancelRequested.load()) {
    const uint32_t pendingRequestId = cancelPendingJob();
    if (hasActiveJob) {
      finishTyping(false, "cancelled");
    } else {
      cancelRequested.store(false);
      if (pendingRequestId != 0 && connected.load() && authenticated.load()) {
        sendResponse(pendingRequestId, false, "cancelled");
      }
    }
    return;
  }

  if (!connected.load() || !authenticated.load()) {
    return;
  }

  startNextJob();
  if (!hasActiveJob) {
    return;
  }

  while (activeActionIndex < activeJob.actionCount) {
    const TypeAction action = activeJob.actions[activeActionIndex];
    if (action.kind == ActionKind::Key) {
      if (hasTypedKey && millis() - lastKeyAt < keyIntervalMs.load()) {
        return;
      }
      keyboard.write(action.key);
      lastKeyAt = millis();
      hasTypedKey = true;
      ++activeActionIndex;
      continue;
    }

    const char* text = action.kind == ActionKind::Username ? activeJob.username : activeJob.password;
    const size_t textLength = strlen(text);
    if (activeTextIndex >= textLength) {
      activeTextIndex = 0;
      ++activeActionIndex;
      continue;
    }
    if (hasTypedKey && millis() - lastKeyAt < keyIntervalMs.load()) {
      return;
    }
    if (keyboard.write(static_cast<uint8_t>(text[activeTextIndex])) == 0) {
      finishTyping(false, "keyboard_write_failed");
      return;
    }
    ++activeTextIndex;
    lastKeyAt = millis();
    hasTypedKey = true;
    return;
  }

  finishTyping(true, "completed");
}

void initializeDisplay() {
  pinMode(kBacklightPin, OUTPUT);
  digitalWrite(kBacklightPin, LOW);
  display.init();
  display.setRotation(3);
  display.fillScreen(TFT_BLACK);
}

void initializeBluetooth() {
  NimBLEDevice::init(deviceName);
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
  Serial.println(started ? "PassMgr BLE advertising started" : "PassMgr BLE advertising failed");
}

void activatePairingMode() {
  if ((connected.load() && authenticated.load()) || pairingModeActive.load()) {
    return;
  }
  if (!ensureActiveCpu()) {
    Serial.println("PassMgr CPU: pairing could not start");
    return;
  }

  pairingPasskey.store(generatePairingPasskey());
  pairingStartedMs.store(millis());
  pairingEndedByAuthentication.store(false);
  pairingScreenDrawn = false;
  lastDisplayedState = UINT16_MAX;
  lastDisplayedInterval = UINT16_MAX;
  pairingModeActive.store(true);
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

void serviceBootButton() {
  static int lastRawState = HIGH;
  static int stableState = HIGH;
  static uint32_t lastRawChangeMs = 0;

  const uint32_t now = millis();
  const int rawState = digitalRead(kBootButtonPin);
  if (rawState != lastRawState) {
    lastRawState = rawState;
    lastRawChangeMs = now;
  }
  if (now - lastRawChangeMs < kButtonDebounceMs || rawState == stableState) {
    return;
  }

  stableState = rawState;
  if (stableState != LOW || (connected.load() && authenticated.load())) {
    return;
  }
  if (pairingModeActive.load()) {
    pairingModeActive.store(false);
    finishPairingMode(true);
  } else {
    activatePairingMode();
  }
}

}  // namespace

void setup() {
  Serial.begin(115200);
  cpuMutex = xSemaphoreCreateMutexStatic(&cpuMutexStorage);
  if (cpuMutex == nullptr) {
    Serial.println("PassMgr CPU: mutex initialization failed");
    abort();
  }
  if (!ensureActiveCpu()) {
    Serial.println("PassMgr CPU: startup at full frequency failed");
  }
  initializeDisplay();

  const uint64_t chipId = ESP.getEfuseMac();
  snprintf(deviceId, sizeof(deviceId), "%012llX",
           static_cast<unsigned long long>(chipId));
  snprintf(deviceName, sizeof(deviceName), "%s%.6s",
           kDevicePrefix, deviceId + 6);

  if (!USB.begin()) {
    Serial.println("PassMgr USB initialization failed");
  }
  keyboard.begin();
  Serial.println("PassMgr USB HID initialized");
  initializeBluetooth();
  displayStatus();
  startLcdTimer(LCD_STARTUP_TIMEOUT_MS);
  initializeBootButton();
}

void loop() {
  serviceCpuCommandRequest();
  if (connected.load() && !cpuActiveFailed &&
      getCpuFrequencyMhz() != kCpuActiveMhz) {
    ensureActiveCpu();
  }
  if (getCpuFrequencyMhz() == kCpuActiveMhz) {
    processTyping();
  }
  serviceBootButton();
  servicePairingMode();
  updateLcdPower();

  static uint32_t lastDisplayUpdate = 0;
  if (lcdIsOn() && millis() - lastDisplayUpdate >= 100) {
    lastDisplayUpdate = millis();
    displayStatus();
  }
  delay(1);
}
