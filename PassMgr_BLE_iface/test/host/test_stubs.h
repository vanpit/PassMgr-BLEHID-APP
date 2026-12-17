#pragma once

#include <atomic>
#include <cstring>
#include <string>
#include <vector>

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
std::atomic<bool> abortTyping{false}, cancelRequested{false};
std::atomic<uint16_t> keyIntervalMs{kDefaultKeyIntervalMs};
int jobMux = 0;
#define portENTER_CRITICAL(mux) ((void)(mux))
#define portEXIT_CRITICAL(mux) ((void)(mux))
#define portMAX_DELAY 0
#define pdTRUE 1
int typeTransferMutex = 0;
int xSemaphoreTake(int, int) { return pdTRUE; }
void xSemaphoreGive(int) {}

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
