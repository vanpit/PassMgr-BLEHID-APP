#include <ArduinoJson.h>
#include <array>
#include <cassert>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

#include "firmware_extracted.h"

void drainUsbCdcTx() {
  for (int i = 0; i < 128; ++i) {
    const size_t offset = usbCdcActiveTx.offset;
    const size_t queued = usbCdcProtocolTx.count + usbCdcDiagnosticTx.count;
    serviceUsbCdcTx();
    if (usbCdcActiveTx.length == 0 &&
        usbCdcProtocolTx.count == 0 && usbCdcDiagnosticTx.count == 0) break;
    if (offset == usbCdcActiveTx.offset &&
        queued == usbCdcProtocolTx.count + usbCdcDiagnosticTx.count) break;
  }
}

void serviceRxAndTx() {
  serviceUsbSerialRx();
  drainUsbCdcTx();
}

void serviceBootReplyAndTx() {
  serviceUsbBootReply();
  drainUsbCdcTx();
}

void reset() {
  mockNvsValue.clear();
  mockNvsPending.clear();
  mockNvsExists = false;
  mockNvsFail = false;
  mockNvsCommitFail = false;
  mockNvsWrites = 0;
  mockNamesValue.clear();
  mockNamesPending.clear();
  mockNamesExist = false;
  mockNamesWrites = 0;
  mockNamesReadFail = false;
  mockNamesCommitFailures = 0;
  mockBonds.clear();
  mockPersistedBonds.clear();
  mockBondReadFail = false;
  mockBondDeleteFail = false;
  mockPrivacyFail = false;
  mockPeerHasIrk = false;
  mockPrivacyRemovals = 0;
  mockCurrentAddress = {};
  mockOtaAddress = {};
  bondSessionRevoked = false;
  bondDisconnectPending = false;
  bondDisconnectStartedMs = 0;
  bondDisconnectHandle = UINT16_MAX;
  bondServer.disconnects = 0;
  bondServer.fail = false;
  pairingModeActive = false;
  pairingEndedByAuthentication = false;
  connectionWasBonded = false;
  lcdNotice = LcdNotice::None;
  lcdNoticeDrawn = false;
  pairingScreenDrawn = false;
  pairingStartedMs = 0;
  pairingPasskey = 0;
  mockSecure = true;
  mockMtu = 517;
  deviceSettings.load();
  clearUsbRxLocked();
  clearUsbRxParserLocked();
  clearUsbRxPingProbeLocked();
  clearPendingJob();
  clearJob(activeJob);
  clearTypeTransferLocked();
  hasActiveJob = false;
  typing = false;
  lcdTypingHold = false;
  abortTyping = false;
  cancelRequested = false;
  connected = true;
  authenticated = true;
  keyIntervalMs = kDefaultKeyIntervalMs;
  lastTypeRequestId = 0;
  clockMs = 0;
  usbStarted = true;
  usbBeginMs = 20;
  usbReadyMs = 21;
  firstUsbMountedMs.store(kUsbNotMounted);
  usbRxEnabled.store(false);
  usbRxDrainBeforeEnable.store(false);
  usbRxSessionEnded.store(false);
  usbRxOverflow.store(false);
  bootloaderRequested.store(false);
  cpuCommandInProgress.store(false);
  usbServiceReply = UsbServiceReply::None;
  usbServiceReplyQueued = false;
  usbServiceReplyStartedMs = 0;
  bootReplySentMs = 0;
  bootReplySent = false;
  usbRxBootUnsafe = false;
  bootDiagnostics = {};
  mockBootBusyMutex = -1;
  mockCdcConnected = true;
  mockCdcWriteLimit = SIZE_MAX;
  mockCdcWriteAvailable = 64;
  mockCdcWriteCalls = mockCdcFlushCalls = mockCdcClearCalls = 0;
  mockCdcFlushResult = 64;
  mockCdcClearResult = true;
  mockCdcPaused = false;
  mockRxMutexBusy = false;
  mockCriticalAvailable = true;
  mockCpuReady = true;
  mockCpuAcquires = 0;
  mockCdcDisconnectOnWrite = mockCdcSessionEndOnWrite = false;
  usbCdcProtocolTx = {};
  usbCdcDiagnosticTx = {};
  usbCdcActiveTx = {};
  usbCdcDiscardUnstartedDiagnostic = false;
  usbCdcSession = 0;
  usbCdcObservedSession = 0;
  usbCdcTxConnected = true;
  usbCdcTxFaulted = false;
  usbCdcTxNeedsClear = false;
  usbLoopIterations = usbCdcActiveRemaining = 0;
  usbCdcPings = usbCdcPongs = usbCdcAcks = usbCdcNaks = 0;
  usbCdcOverflows = usbCdcInterrupted = usbCdcTimeouts = 0;
  usbCdcTxQueueFull = usbCdcTxUnavailable = 0;
  usbCdcTxShortWrites = usbCdcTxZeroWrites = 0;
  usbCdcTxExpired = usbCdcTxCancelled = 0;
  usbCdcTxPartialExpired = 0;
  usbCdcTxDroppedLogs = usbCdcTxFlushDeferred = 0;
  usbCdcTxClearFailed = usbCdcTxInvalidLines = 0;
  mockBootRestarts = 0;
  usbRxNextTransferId = 0;
  usbRxLastCommittedId = 0;
  usbRxLastCommittedBytes = 0;
  usbRxLastCommittedCrc32 = 0;
  negotiatedMtu.store(517);
  connected.store(true);
  authenticated.store(true);
  eventsSubscribed.store(true);
  Serial.clear();
  keyboard.writes.clear();
  keyboard.reports.clear();
  keyboard.releases = 0;
  keyboard.failWrite = false;
  keyboard.failReport = false;
  events.clear();
  lastJson.clear();
  eventCharacteristicInstance.notificationCount = 0;
  eventCharacteristicInstance.fail = false;
}

JsonDocument readJson(const std::string& json) {
  JsonDocument doc;
  assert(!deserializeJson(doc, json));
  return doc;
}

bool parse(const std::string& json, TypeJob& job, const char*& error) {
  JsonDocument doc = readJson(json);
  return parseTypeJob(doc, 42, job, error);
}

void rejects(const std::string& json, const char* expected) {
  TypeJob job{};
  const char* error = nullptr;
  assert(!parse(json, job, error));
  assert(error != nullptr && strcmp(error, expected) == 0);
  clearJob(job);
}

void runUntilDone() {
  for (int i = 0; i < 20000 && (hasPendingJob || hasActiveJob); ++i) {
    processTyping();
    clockMs += 50;
  }
  assert(!hasPendingJob && !hasActiveJob);
}

void testKeyIntervalConfig() {
  reset();
  assert(keyIntervalMs.load() == 50);
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  for (int interval = 0; interval <= 501; ++interval) {
    characteristic.value = "{\"v\":1,\"id\":1,\"op\":\"setConfig\",\"keyIntervalMs\":" +
                           std::to_string(interval) + "}";
    const uint16_t before = keyIntervalMs.load();
    callback.onWrite(&characteristic, info);
    if (interval == 0 || (interval >= 5 && interval <= 500)) {
      assert(events.back() == "config_updated");
      assert(keyIntervalMs.load() == interval);
    } else {
      assert(events.back() == "invalid_interval");
      assert(keyIntervalMs.load() == before);
    }
  }
  for (const char* interval : {"65535", "65536", "-1", "\"5\""}) {
    characteristic.value = std::string("{\"v\":1,\"id\":1,\"op\":\"setConfig\",\"keyIntervalMs\":") +
                           interval + "}";
    callback.onWrite(&characteristic, info);
    assert(events.back() == "invalid_interval");
    assert(keyIntervalMs.load() == 500);
  }
  reset();
  assert(keyIntervalMs.load() == 50);
}

void testPacedScheduling(uint16_t interval) {
  reset();
  keyIntervalMs = interval;
  clockMs = UINT32_MAX - 2;
  auto doc = readJson(R"({"sequence":[{"text":"ab"},{"key":"TAB"},{"shortcut":{"modifiers":["RALT"],"key":"A"}}]})");
  handleTypeRequest(doc, 42);
  processTyping();
  assert(keyboard.writes == std::vector<uint8_t>({'a'}));
  clockMs += interval - 1;
  processTyping();
  assert(keyboard.writes.size() == 1);
  ++clockMs;
  processTyping();
  assert(keyboard.writes == std::vector<uint8_t>({'a', 'b'}));
  clockMs += interval - 1;
  processTyping();
  assert(keyboard.writes.size() == 2);
  ++clockMs;
  processTyping();
  assert(keyboard.writes == std::vector<uint8_t>({'a', 'b', KEY_TAB}));
  clockMs += interval - 1;
  processTyping();
  assert(keyboard.reports.empty());
  ++clockMs;
  processTyping();
  assert(keyboard.reports.size() == 1);
  assert(keyboard.reports[0].modifiers == 0x40 && keyboard.reports[0].keys[0] == 0x04);
  assert(!hasActiveJob && events.back() == "completed");
}

void testMaxSpeedTyping() {
  reset();
  keyIntervalMs = 0;
  auto doc = readJson(R"({"sequence":[{"text":"aabA+/="},{"key":"TAB"},{"delay":5},{"shortcut":{"modifiers":["RALT"],"key":"A"}},{"key":"ENTER"}]})");
  handleTypeRequest(doc, 42);
  while (processTyping()) {}
  assert(hasActiveJob && keyboard.writes.empty());
  assert(keyboard.reports.size() == 13);
  assert(keyboard.reports[0].keys[0] == 4 && keyboard.reports[1].keys[0] == 0);
  assert(keyboard.reports[2].keys[0] == 4 && keyboard.reports[3].keys[0] == 5);
  assert(keyboard.reports[4].keys[0] == 0 && keyboard.reports[5].modifiers == 2);
  assert(keyboard.reports[6].modifiers == 2 && keyboard.reports[6].keys[0] == 0x2e);
  assert(keyboard.reports[11].keys[0] == 0x2b && keyboard.reports[12].keys[0] == 0);
  clockMs += 4;
  assert(!processTyping() && keyboard.reports.size() == 13);
  ++clockMs;
  assert(processTyping());
  assert(keyboard.reports[13].modifiers == 0x40 && keyboard.reports[13].keys[0] == 4);
  assert(processTyping());
  assert(keyboard.reports[15].keys[0] == 0x28 && keyboard.reports[16].keys[0] == 0);
  assert(!processTyping() && events.back() == "completed");

  reset();
  keyIntervalMs = 0;
  doc = readJson(R"({"sequence":[{"text":"Aab"}]})");
  handleTypeRequest(doc, 43);
  assert(processTyping());
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  characteristic.value = R"({"v":1,"id":1,"op":"cancel"})";
  callback.onWrite(&characteristic, info);
  assert(events.back() == "cancel_requested");
  keyboard.failReport = true; // Initial key-up did not complete.
  assert(!processTyping() && events.back() == "cancelled" && hidReleasePending);
  keyboard.failReport = false;
  assert(!processTyping() && !hidReleasePending);
  assert(keyboard.reports.size() == 3);
  assert(keyboard.reports.back().modifiers == 0 && keyboard.reports.back().keys[0] == 0);
}

void testMaxSpeedBase64Payload() {
  for (const auto& pattern : {std::string{"YWFh"}, std::string{"aaaa"}}) {
    for (const int length : {4, 256, 2220}) {
      reset();
      keyIntervalMs = 0;
      JsonDocument doc;
      auto sequence = doc["sequence"].to<JsonArray>();
      std::string expected;
      for (int i = 0; i < length; i += 4) expected += pattern;
      for (int i = 0; i < length; i += 256) {
        auto action = sequence.add<JsonObject>();
        action["text"] = expected.substr(i, 256);
      }
      handleTypeRequest(doc, 42);
      int progress = 0;
      while (processTyping()) ++progress;
      assert(progress == length && events.back() == "completed");
      assert(clockMs == 0); // Fake time: verifies scheduling, not throughput.
      std::string received;
      uint8_t previousKey = 0;
      for (const auto& report : keyboard.reports) {
        const auto usage = report.keys[0];
        if (usage && usage != previousKey) {
          if (report.modifiers == 0 && usage == 0x04) received += 'a';
          else if (report.modifiers == 0 && usage == 0x0b) received += 'h';
          else if (report.modifiers == 2 && usage == 0x1c) received += 'Y';
          else if (report.modifiers == 2 && usage == 0x1a) received += 'W';
          else if (report.modifiers == 2 && usage == 0x09) received += 'F';
          else assert(false);
        }
        previousKey = usage;
      }
      assert(received == expected && previousKey == 0);
    }
  }
}

void testLegacyAndValidation() {
  reset();
  TypeJob job{};
  const char* error = nullptr;
  assert(parse(R"({"username":"alice","password":"secret","sequence":[{"field":"username"},{"key":"TAB"},{"field":"password"},{"key":"ENTER"}]})", job, error));
  assert(job.actionCount == 4 && job.inlineText == nullptr);
  clearJob(job);
  assert(parse(R"({"customtext":"abc","sequence":[{"field":"customtext"},{"delay":5000},{"key":"WIN"}]})", job, error));
  clearJob(job);
  rejects(R"({"sequence":[{"shortcut":{"modifiers":[],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["CTRL","CTRL"],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["BAD"],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["CTRL",7],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["CTRL","ALT","SHIFT","WIN","CTRL"],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["CTRL","ALT","SHIFT","WIN","RALT"],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["RALT","RALT"],"key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["CTRL"],"key":"F13"}}]})", "unsupported_key");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":["CTRL"],"key":"A","extra":1}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"shortcut":{"modifiers":"CTRL","key":"A"}}]})", "invalid_shortcut");
  rejects(R"({"sequence":[{"text":null}]})", "invalid_text");
  rejects(R"({"sequence":[{"text":"a\u0000b"}]})", "invalid_text");
  rejects(R"({"sequence":[{"text":"bad\n"}]})", "invalid_text");
  rejects(R"({"sequence":[{"text":123}]})", "invalid_text");
  rejects(R"({"sequence":[{"text":"\u007f"}]})", "invalid_text");
  rejects(R"({"sequence":[{"key":"A\u0000B"}]})", "unsupported_key");
  assert(parse(R"({"sequence":[{"text":""}]})", job, error));
  assert(job.inlineTextBytes == 1 && job.inlineText[0] == '\0');
  clearJob(job);
  rejects("{\"sequence\":[{\"text\":\"" + std::string(257, 'x') + "\"}]}", "invalid_text");
  assert(parse("{\"sequence\":[{\"text\":\"" + std::string(256, 'x') + "\"}]}", job, error));
  clearJob(job);
  rejects(R"({"sequence":[{"delay":0}]})", "invalid_delay");
  rejects(R"({"sequence":[{"delay":5001}]})", "invalid_delay");
  rejects(R"({"sequence":[{"text":"x","key":"A"}]})", "invalid_sequence");
  rejects(R"({"customtext":"x","sequence":[{"field":"customtext"},{"field":"customtext"}]})", "invalid_field");
  std::string actions = "{\"sequence\":[";
  for (int i = 0; i < 32; ++i) actions += (i ? "," : "") + std::string("{\"key\":\"A\"}");
  assert(parse(actions + "]}", job, error));
  clearJob(job);
  rejects(actions + ",{\"key\":\"A\"}]}", "invalid_sequence");
}

void testMixedExecution() {
  reset();
  auto doc = readJson(R"({"username":"u","sequence":[{"shortcut":{"modifiers":["WIN"],"key":"R"}},{"delay":50},{"text":"abc"},{"key":"ENTER"},{"shortcut":{"modifiers":["CTRL","SHIFT"],"key":"ESC"}},{"text":"xyz"},{"field":"username"}]})");
  handleTypeRequest(doc, 42);
  assert(hasPendingJob && pendingJob.inlineTextBytes == 8);
  processTyping();
  assert(keyboard.reports.size() == 1);
  assert(keyboard.reports[0].modifiers == 0x08 && keyboard.reports[0].keys[0] == 0x15);
  assert(keyboard.releases == 1);
  assert(keyboard.writes.empty());
  clockMs += 49;
  processTyping();
  assert(keyboard.writes.empty());
  clockMs += 1;
  processTyping();
  assert(keyboard.writes.empty());
  clockMs += 50;
  runUntilDone();
  assert(keyboard.reports.size() == 2);
  assert(keyboard.reports[1].modifiers == 0x03 && keyboard.reports[1].keys[0] == 0x29);
  const std::vector<uint8_t> expected = {'a', 'b', 'c', KEY_RETURN, 'x', 'y', 'z', 'u'};
  assert(keyboard.writes == expected);
  assert(keyboard.releases >= 3);
  assert(activeJob.inlineText == nullptr && pendingJob.inlineText == nullptr);
  assert(events.back() == "completed");
}

void testAllKeys() {
  reset();
  const char* modifiers[] = {"CTRL", "ALT", "SHIFT", "WIN", "RALT"};
  const uint8_t masks[] = {0x01, 0x04, 0x02, 0x08, 0x40};
  for (int i = 0; i < 5; ++i) {
    auto doc = readJson(std::string("{\"sequence\":[{\"shortcut\":{\"modifiers\":[\"") +
                        modifiers[i] + "\"],\"key\":\"A\"}}]}");
    handleTypeRequest(doc, 100 + i);
    runUntilDone();
    assert(keyboard.reports.back().modifiers == masks[i]);
    assert(keyboard.reports.back().keys[0] == 0x04);
  }
  size_t releasesBeforeCombinedShortcut = keyboard.releases;
  auto rightAltShift = readJson(R"({"sequence":[{"shortcut":{"modifiers":["RALT","SHIFT"],"key":"A"}}]})");
  handleTypeRequest(rightAltShift, 150);
  runUntilDone();
  assert(keyboard.reports.back().modifiers == 0x42);
  assert(keyboard.reports.back().keys[0] == 0x04);
  assert(keyboard.releases == releasesBeforeCombinedShortcut + 2);
  auto combinedModifiers = readJson(R"({"sequence":[{"shortcut":{"modifiers":["RALT","CTRL","ALT","SHIFT"],"key":"A"}}]})");
  handleTypeRequest(combinedModifiers, 151);
  runUntilDone();
  assert(keyboard.reports.back().modifiers == 0x47);
  assert(keyboard.reports.back().keys[0] == 0x04);
  auto doc = readJson(R"({"sequence":[{"shortcut":{"modifiers":["CTRL","ALT","SHIFT","WIN"],"key":"F12"}},{"shortcut":{"modifiers":["SHIFT"],"key":"0"}},{"shortcut":{"modifiers":["CTRL"],"key":"WIN"}},{"key":"A"},{"key":"F1"},{"key":"DELETE"},{"key":"INSERT"},{"key":"WIN"}]})");
  handleTypeRequest(doc, 200);
  runUntilDone();
  const size_t n = keyboard.reports.size();
  assert(keyboard.reports[n - 4].modifiers == 15 && keyboard.reports[n - 4].keys[0] == 0x45);
  assert(keyboard.reports[n - 3].modifiers == 2 && keyboard.reports[n - 3].keys[0] == 0x27);
  assert(keyboard.reports[n - 2].modifiers == 9 && keyboard.reports[n - 2].keys[0] == 0);
  assert(keyboard.reports[n - 1].modifiers == 8 && keyboard.reports[n - 1].keys[0] == 0);
  assert(keyboard.writes == std::vector<uint8_t>({'a', KEY_F1, KEY_DELETE, KEY_INSERT}));
  for (char c = 'A'; c <= 'Z'; ++c) {
    uint8_t key = 0;
    const char name[] = {c, '\0'};
    assert(parseKey(name, key) && key == c - 'A' + 'a');
  }
  for (char c = '0'; c <= '9'; ++c) {
    uint8_t key = 0;
    const char name[] = {c, '\0'};
    assert(parseKey(name, key) && key == c);
  }
  for (int i = 1; i <= 12; ++i) {
    uint8_t key = 0;
    const std::string name = "F" + std::to_string(i);
    assert(parseKey(name.c_str(), key) && key == KEY_F1 + i - 1);
  }
}

void testFragmentationAndLimits() {
  reset();
  std::string payload = R"({"v":1,"id":42,"op":"type","sequence":[)";
  for (int i = 0; i < 32; ++i) {
    if (i) payload += ",";
    payload += "{\"text\":\"" + std::string(240, static_cast<char>('a' + i % 26)) + "\"}";
  }
  payload += "]}";
  assert(payload.size() > kMaxCommandBytes && payload.size() <= kMaxAssembledCommandBytes);
  JsonDocument begin;
  begin["total"] = payload.size();
  beginTypeTransfer(42, begin["total"]);
  for (size_t offset = 0; offset < payload.size();) {
    const std::string chunk = payload.substr(offset, 100);
    JsonDocument part;
    part["offset"] = offset;
    part["data"] = chunk;
    appendTypeTransferChunk(42, part["offset"], part["data"]);
    assert(keyboard.writes.empty() && keyboard.reports.empty());
    offset += chunk.size();
  }
  commitTypeTransfer(42);
  assert(hasPendingJob && pendingJob.actionCount == 32);
  assert(pendingJob.inlineTextBytes == 32 * 241);
  assert(keyboard.writes.empty());
  runUntilDone();
  assert(keyboard.writes.size() == 32 * 240);
  commitTypeTransfer(42);
  assert(events.back() == "duplicate_ignored");
  assert(!hasPendingJob);
  reset();
  begin["total"] = 8193;
  beginTypeTransfer(43, begin["total"]);
  assert(events.back() == "invalid_length" && !typeTransferActive);
  begin["total"] = 20;
  beginTypeTransfer(44, begin["total"]);
  commitTypeTransfer(44);
  assert(events.back() == "incomplete_transfer" && !typeTransferActive);
  assert(keyboard.writes.empty() && keyboard.reports.empty());
  beginTypeTransfer(45, begin["total"]);
  JsonDocument badPart;
  badPart["offset"] = 1;
  badPart["data"] = "x";
  appendTypeTransferChunk(45, badPart["offset"], badPart["data"]);
  assert(events.back() == "invalid_chunk" && !typeTransferActive);
  assert(keyboard.writes.empty() && keyboard.reports.empty());

  reset();
  const std::string mixed = R"({"v":1,"id":46,"op":"type","password":"pw","sequence":[{"text":"first\""},{"shortcut":{"modifiers":["CTRL","ALT"],"key":"DELETE"}},{"field":"password"},{"delay":1},{"text":"second"}]})";
  begin["total"] = mixed.size();
  beginTypeTransfer(46, begin["total"]);
  for (size_t offset = 0; offset < mixed.size();) {
    const std::string chunk = mixed.substr(offset, 30);
    JsonDocument part;
    part["v"] = 1;
    part["id"] = 46;
    part["op"] = "typeChunk";
    part["offset"] = offset;
    part["data"] = chunk;
    std::string encoded;
    serializeJson(part, encoded);
    assert(encoded.size() <= 128 - 3);
    JsonDocument decoded = readJson(encoded);
    appendTypeTransferChunk(46, decoded["offset"], decoded["data"]);
    offset += chunk.size();
  }
  assert(keyboard.writes.empty() && keyboard.reports.empty());
  commitTypeTransfer(46);
  runUntilDone();
  assert(keyboard.reports.size() == 1 && keyboard.reports[0].modifiers == 5);
  assert(keyboard.reports[0].keys[0] == KEY_DELETE - 0x88);
  assert(keyboard.writes == std::vector<uint8_t>({'f','i','r','s','t','"','p','w','s','e','c','o','n','d'}));

  reset();
  const std::string invalid = R"({"v":1,"id":47,"op":"type","sequence":[{"text":"safe"},{"shortcut":{"modifiers":["CTRL","CTRL"],"key":"A"}}]})";
  begin["total"] = invalid.size();
  beginTypeTransfer(47, begin["total"]);
  JsonDocument part;
  part["offset"] = 0;
  part["data"] = invalid;
  appendTypeTransferChunk(47, part["offset"], part["data"]);
  commitTypeTransfer(47);
  assert(events.back() == "invalid_shortcut" && !hasPendingJob);
  assert(keyboard.writes.empty() && keyboard.reports.empty());
}

void testCancellation() {
  for (int disconnected = 0; disconnected < 2; ++disconnected) {
    reset();
    auto doc = readJson(R"({"sequence":[{"shortcut":{"modifiers":["CTRL"],"key":"A"}},{"delay":5000},{"text":"secret"}]})");
    handleTypeRequest(doc, 42);
    processTyping();
    clockMs += 50;
    processTyping();
    assert(hasActiveJob && activeJob.inlineText != nullptr);
    if (disconnected) {
      connected = false;
      authenticated = false;
      abortTyping = true;
    } else {
      cancelRequested = true;
    }
    processTyping();
    assert(!hasActiveJob && activeJob.inlineText == nullptr);
    assert(keyboard.releases >= 2 && keyboard.writes.empty());
  }
  reset();
  auto doc = readJson(R"({"sequence":[{"text":"secret"}]})");
  handleTypeRequest(doc, 42);
  cancelRequested = true;
  processTyping();
  assert(!hasPendingJob && pendingJob.inlineText == nullptr);
  reset();
  auto failure = readJson(R"({"sequence":[{"text":"secret"}]})");
  handleTypeRequest(failure, 42);
  keyboard.failWrite = true;
  processTyping();
  assert(!hasActiveJob && activeJob.inlineText == nullptr);
  assert(keyboard.releases > 0 && events.back() == "keyboard_write_failed");
  reset();
  auto reportFailure = readJson(R"({"sequence":[{"shortcut":{"modifiers":["CTRL"],"key":"A"}},{"text":"secret"}]})");
  handleTypeRequest(reportFailure, 42);
  keyboard.failReport = true;
  processTyping();
  assert(!hasActiveJob && activeJob.inlineText == nullptr);
  assert(keyboard.releases >= 1 && events.back() == "keyboard_write_failed");
}

void testDeviceSettings() {
  reset();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const std::string& value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  const std::string get =
      R"({"v":1,"id":4294967295,"op":"deviceSettingsGet","group":"usb"})";
  command(get);
  auto reply = readJson(lastJson);
  assert(reply["settings"]["usbVid"] == 0x303a);
  assert(reply["settings"]["usbPid"] == 0x1001);
  assert(reply["settings"]["usbManufacturer"] == "Espressif Systems");
  assert(reply["settings"]["usbProduct"] == "LilyGo T-Dongle S3 (16 MB QD, No PSRAM)");
  assert(reply["restartRequired"] == false && mockNvsWrites == 0);

  const std::string set =
      R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"usb","settings":{"usbVid":4660,"usbProduct":"Custom"}})";
  command(set);
  reply = readJson(lastJson);
  assert(reply["code"] == "deviceSettingsUpdated" && reply["restartRequired"] == true);
  assert(deviceSettings.current().usbVid == 4660 && deviceSettings.current().usbPid == 0x1001);
  assert(mockNvsWrites == 1);
  command(set);
  assert(mockNvsWrites == 1);
  deviceSettings.load();
  assert(deviceSettings.current().usbVid == 4660);
  assert(strcmp(deviceSettings.current().usbProduct, "Custom") == 0);
  assert(!deviceSettings.restartRequired());

  const char* invalid[] = {
      R"({"usbVid":0})", R"({"usbPid":65535})", R"({"usbPid":65536})",
      R"({"usbVid":"1234"})", R"({"usbManufacturer":""})",
      R"({"usbProduct":"a\u0000b"})", R"({"usbProduct":"\u00e9"})",
      R"({"usbPid":22,"usbProduct":"a\nb"})", R"({"unknown":1})", R"({})"};
  for (const char* value : invalid) {
    command(std::string(R"({"v":1,"id":3,"op":"deviceSettingsSet","group":"usb","settings":)") +
            value + "}");
    assert(events.back() == "invalid_settings");
    assert(deviceSettings.current().usbVid == 4660 && deviceSettings.current().usbPid == 0x1001);
    assert(mockNvsWrites == 1);
  }
  mockMtu = 482;
  command(set);
  assert(events.back() == "mtu_too_small" && mockNvsWrites == 1);
  mockMtu = 517;
  mockSecure = false;
  command(set);
  assert(events.back() == "authentication_required" && mockNvsWrites == 1);
  mockSecure = true;
  eventsSubscribed = false;
  command(set);
  assert(mockNvsWrites == 1);
  eventsSubscribed = true;
  mockNvsFail = true;
  command(R"({"v":1,"id":4,"op":"deviceSettingsSet","group":"usb","settings":{"usbPid":42}})");
  assert(events.back() == "settings_storage_error" && deviceSettings.current().usbPid == 0x1001);
  mockNvsFail = false;
  mockNvsCommitFail = true;
  command(R"({"v":1,"id":4,"op":"deviceSettingsSet","group":"usb","settings":{"usbPid":42}})");
  assert(events.back() == "settings_storage_error" && deviceSettings.current().usbPid == 0x1001);
  deviceSettings.load();
  assert(deviceSettings.current().usbPid == 0x1001);
  mockNvsCommitFail = false;

  command(R"({"v":1,"id":5,"op":"deviceSettingsReset","group":"usb"})");
  assert(readJson(lastJson)["restartRequired"] == true);
  deviceSettings.load();
  assert(device_settings::equal(deviceSettings.current(), device_settings::kDefaults));
  assert(!deviceSettings.restartRequired());
  const int writes = mockNvsWrites;
  command(R"({"v":1,"id":5,"op":"deviceSettingsReset","group":"usb"})");
  assert(mockNvsWrites == writes);

  mockNvsValue = R"({"schema":1,"values":{"usbVid":4444,"usbProduct":"old","futureParameter":123}})";
  deviceSettings.load();
  assert(deviceSettings.current().usbVid == 4444 && deviceSettings.current().usbPid == 0x1001);
  assert(deviceSettings.remoteBootloaderEnabled());
  assert(!deviceSettings.pairingLocked());
  assert(strcmp(deviceSettings.current().usbManufacturer, "Espressif Systems") == 0);
  mockNvsValue = R"({"schema":1,"values":{"usbVid":4444,"usbPid":0}})";
  deviceSettings.load();
  assert(deviceSettings.needsRepair());
  assert(device_settings::equal(deviceSettings.current(), device_settings::kDefaults));
  assert(deviceSettings.reset());
  mockNvsValue = R"({"schema":2,"values":{"usbVid":4444}})";
  deviceSettings.load();
  assert(!deviceSettings.writable());
  assert(!deviceSettings.save(deviceSettings.current()));
  assert(deviceSettings.reset());

  reset();
  const std::string maxText(64, '\\');
  JsonDocument setDoc;
  setDoc["v"] = 1;
  setDoc["id"] = UINT32_MAX;
  setDoc["op"] = "deviceSettingsSet";
  setDoc["group"] = "usb";
  setDoc["settings"]["usbManufacturer"] = maxText;
  setDoc["settings"]["usbProduct"] = maxText;
  std::string encoded;
  serializeJson(setDoc, encoded);
  assert(encoded.size() <= 480);
  mockMtu = 483;
  command(encoded);
  assert(events.back() == "deviceSettingsUpdated" && lastJson.size() <= 480);
  command(get);
  assert(events.back() == "deviceSettings" && lastJson.size() <= 480);
}

void testNvsInitPreservesData() {
  for (int error : {ESP_ERR_NVS_NO_FREE_PAGES, ESP_ERR_NVS_NEW_VERSION_FOUND}) {
    mockNvsInitResult = error;
    assert(__wrap_nvs_flash_init() == ESP_FAIL);
  }
  mockNvsInitResult = 99;
  assert(__wrap_nvs_flash_init() == 99);
  mockNvsInitResult = ESP_OK;
  assert(__wrap_nvs_flash_init() == ESP_OK);
}

void testBondManagement() {
  reset();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const std::string& value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  const std::string get = R"({"v":1,"id":4294967295,"op":"bondedDevicesGet","offset":0})";
  command(get);
  auto reply = readJson(lastJson);
  assert(reply["code"] == "bondedDevices" && reply["total"] == 0);
  assert(reply["devices"].size() == 0 && reply["next"].isNull());

  const ble_addr_t a{0, {1, 2, 3, 4, 5, 6}};
  const ble_addr_t b{1, {7, 8, 9, 10, 11, 12}};
  const ble_addr_t c{0, {13, 14, 15, 16, 17, 18}};
  mockBonds = {a};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = a;
  mockOtaAddress = b;
  command(get);
  reply = readJson(lastJson);
  assert(reply["total"] == 1 && reply["devices"][0]["current"] == true);
  assert(reply["devices"][0]["bondId"] == "0:06:05:04:03:02:01");
  assert(reply["devices"][0]["address"] == "06:05:04:03:02:01");
  assert(reply["devices"][0]["addressType"] == 0);
  assert(reply["devices"][0]["name"].isNull());
  mockOtaAddress = c;
  command(get);
  assert(readJson(lastJson)["devices"][0]["current"] == true);

  mockBonds = {a, b, c};
  mockPersistedBonds = mockBonds;
  JsonDocument setName;
  setName["v"] = 1;
  setName["id"] = 10;
  setName["op"] = "bondedDeviceSetName";
  setName["name"] = std::string(24, '\\');
  for (const ble_addr_t& address : mockBonds) {
    char id[22];
    bond_management::bondId(address, id);
    setName["bondId"] = id;
    std::string encoded;
    serializeJson(setName, encoded);
    command(encoded);
    assert(events.back() == "bond_name_updated");
  }
  const int nameWrites = mockNamesWrites;
  {
    std::string encoded;
    serializeJson(setName, encoded);
    command(encoded);
    assert(mockNamesWrites == nameWrites);
  }
  mockMtu = 300;
  unsigned offset = 0;
  int seen = 0;
  do {
    command(std::string(R"({"v":1,"id":4294967295,"op":"bondedDevicesGet","offset":)") +
            std::to_string(offset) + "}");
    assert(lastJson.size() <= mockMtu - 3);
    reply = readJson(lastJson);
    assert(reply["code"] == "bondedDevices" && reply["total"] == 3);
    JsonArrayConst entries = reply["devices"].as<JsonArrayConst>();
    assert(!entries.isNull() && entries.size() > 0);
    for (JsonObjectConst entry : entries) {
      char id[22];
      bond_management::bondId(mockBonds[seen], id);
      assert(entry["bondId"] == id);
      assert(entry["current"].as<bool>() == (seen == 0));
      assert(entry["name"].as<std::string>() == std::string(24, '\\'));
      ++seen;
    }
    if (reply["next"].isNull()) break;
    offset = reply["next"].as<unsigned>();
    assert(offset == static_cast<unsigned>(seen));
  } while (true);
  assert(seen == 3);
  mockMtu = 299;
  command(get);
  assert(events.back() == "mtu_too_small");
  mockMtu = 517;
  mockSecure = false;
  command(R"({"v":1,"id":2,"op":"bondedDevicesClear"})");
  assert(events.back() == "authentication_required" && mockBonds.size() == 3);
  mockSecure = true;
  command(R"({"v":1,"id":3,"op":"bondedDeviceRemove","bondId":"0:00:00:00:00:00:00"})");
  assert(events.back() == "bond_not_found" && mockBonds.size() == 3);
  command(R"({"v":1,"id":4,"op":"bondedDeviceRemove","bondId":"1:0C:0B:0A:09:08:07"})");
  reply = readJson(lastJson);
  assert(reply["code"] == "bond_removed" && reply["removed"] == 1);
  assert(reply["disconnecting"] == false && mockBonds.size() == 2);
  assert(mockNamesValue.find("1:0C:0B:0A:09:08:07") == std::string::npos);
  assert(!bondSessionRevoked && bondServer.disconnects == 0);
  mockBonds = mockPersistedBonds;
  command(get);
  reply = readJson(lastJson);
  assert(reply["total"] == 2);

  device_settings::Settings configured = deviceSettings.current();
  configured.usbPid = 42;
  assert(deviceSettings.save(configured));
  assert(deviceSettings.reset() && mockBonds.size() == 2);
  assert(deviceSettings.save(configured));
  mockBondDeleteFail = true;
  command(R"({"v":1,"id":5,"op":"bondedDeviceRemove","bondId":"0:12:11:10:0F:0E:0D"})");
  reply = readJson(lastJson);
  assert(reply["ok"] == false && reply["code"] == "bond_storage_error");
  assert(mockBonds.size() == 2 && !bondSessionRevoked);
  mockBondDeleteFail = false;
  mockPeerHasIrk = true;
  mockPrivacyFail = true;
  command(R"({"v":1,"id":5,"op":"bondedDeviceRemove","bondId":"0:12:11:10:0F:0E:0D"})");
  reply = readJson(lastJson);
  assert(reply["code"] == "bond_storage_error" && mockBonds.size() == 2);
  assert(mockPrivacyRemovals == 1);
  mockPrivacyFail = false;
  command(R"({"v":1,"id":6,"op":"bondedDevicesClear"})");
  reply = readJson(lastJson);
  assert(reply["code"] == "bonds_cleared" && reply["removed"] == 2);
  assert(reply["disconnecting"] == true && mockBonds.empty());
  assert(mockPrivacyRemovals == 3);
  assert(bondSessionRevoked && !authenticated && bondDisconnectPending);
  assert(deviceSettings.current().usbPid == 42);
  assert(mockNamesValue == "{}");
  command(R"({"v":1,"id":7,"op":"ping"})");
  assert(events.back() == "authentication_required");
  clockMs += bond_management::kDisconnectGraceMs - 1;
  serviceBondDisconnect();
  assert(bondServer.disconnects == 0);
  ++clockMs;
  serviceBondDisconnect();
  assert(bondServer.disconnects == 1);
  mockBonds = mockPersistedBonds;
  assert(mockBonds.empty());

  reset();
  mockBonds = {a, b};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = a;
  command(R"({"v":1,"id":8,"op":"bondedDeviceRemove","bondId":"0:06:05:04:03:02:01"})");
  reply = readJson(lastJson);
  assert(reply["code"] == "bond_removed" && reply["disconnecting"] == true);
  assert(mockBonds.size() == 1 && bondSessionRevoked && bondDisconnectPending);
  assert(!pairingModeActive);
}

void testBondMetadataFailuresAndCleanup() {
  reset();
  auto enableLogs = []() {
    auto settings = deviceSettings.current();
    settings.cdcDiagnosticsEnabled = true;
    assert(deviceSettings.save(settings));
  };
  enableLogs();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const char* value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  const ble_addr_t a{0, {1, 2, 3, 4, 5, 6}};
  const ble_addr_t sameBytesOtherType{1, {1, 2, 3, 4, 5, 6}};
  mockBonds = {a, sameBytesOtherType};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = sameBytesOtherType;
  mockNamesValue = R"({"0:06:05:04:03:02:01":"first","1:06:05:04:03:02:01":"second","0:AA:BB:CC:DD:EE:FF":"orphan"})";
  mockNamesExist = true;
  command(R"({"v":1,"id":1,"op":"bondedDevicesGet"})");
  auto reply = readJson(lastJson);
  assert(reply["total"] == 2 && reply["devices"][0]["current"] == false);
  assert(reply["devices"][1]["current"] == true);
  assert(reply["devices"][0]["name"] == "first" && reply["devices"][1]["name"] == "second");
  assert(mockNamesValue.find("orphan") == std::string::npos && mockNamesWrites == 1);
  command(R"({"v":1,"id":2,"op":"bondedDeviceSetName","bondId":"0:06:05:04:03:02:01","name":null})");
  assert(events.back() == "bond_name_updated");
  command(R"({"v":1,"id":3,"op":"bondedDeviceSetName","bondId":"0:06:05:04:03:02:01","name":"bad\n"})");
  assert(events.back() == "invalid_bond_name");
  command(R"({"v":1,"id":4,"op":"bondedDevicesGet","offset":3})");
  assert(events.back() == "invalid_page");
  mockNvsFail = true;
  command(R"({"v":1,"id":5,"op":"bondedDevicesGet"})");
  reply = readJson(lastJson);
  assert(reply["metadataAvailable"] == false && reply["devices"][0]["name"].isNull());
  command(R"({"v":1,"id":6,"op":"bondedDeviceRemove","bondId":"0:06:05:04:03:02:01"})");
  assert(readJson(lastJson)["code"] == "bond_removed" && mockBonds.size() == 1);
  drainUsbCdcTx();
  assert(Serial.output.find("metadata unavailable") != std::string::npos);
  mockNvsFail = false;
  mockBondReadFail = true;
  command(R"({"v":1,"id":7,"op":"bondedDevicesGet"})");
  assert(events.back() == "bond_storage_error");
  mockBondReadFail = false;
  eventsSubscribed = false;
  command(R"({"v":1,"id":8,"op":"bondedDevicesClear"})");
  assert(mockBonds.size() == 1 && !bondSessionRevoked);
  eventsSubscribed = true;

  reset();
  enableLogs();
  mockBonds = {a, sameBytesOtherType};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = sameBytesOtherType;
  mockNamesValue = "{broken";
  mockNamesExist = true;
  command(R"({"v":1,"id":12,"op":"bondedDeviceSetName","bondId":"0:06:05:04:03:02:01","name":"test"})");
  assert(events.back() == "bond_metadata_error");
  command(R"({"v":1,"id":13,"op":"bondedDevicesClear"})");
  reply = readJson(lastJson);
  assert(reply["ok"] == true && reply["removed"] == 2 && reply["disconnecting"] == true);
  assert(mockBonds.empty() && bondSessionRevoked && bondDisconnectPending);
  drainUsbCdcTx();
  assert(Serial.output.find("metadata unavailable") != std::string::npos);

  reset();
  enableLogs();
  mockBonds = {a, sameBytesOtherType};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = sameBytesOtherType;
  mockNamesValue = R"({"0:06:05:04:03:02:01":false,"1:06:05:04:03:02:01":"valid"})";
  mockNamesExist = true;
  command(R"({"v":1,"id":14,"op":"bondedDevicesGet"})");
  assert(readJson(lastJson)["metadataAvailable"] == false);
  command(R"({"v":1,"id":15,"op":"bondedDeviceRemove","bondId":"0:06:05:04:03:02:01"})");
  assert(readJson(lastJson)["code"] == "bond_removed" && mockBonds.size() == 1);
  assert(mockNamesValue.find("false") == std::string::npos);
  drainUsbCdcTx();
  assert(Serial.output.find("metadata reconciliation failed") != std::string::npos);

  reset();
  enableLogs();
  mockBonds = {a, sameBytesOtherType};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = sameBytesOtherType;
  mockNamesValue = R"({"0:06:05:04:03:02:01":"first","1:06:05:04:03:02:01":"second"})";
  mockNamesExist = true;
  mockNamesCommitFailures = 2;
  command(R"({"v":1,"id":16,"op":"bondedDevicesClear"})");
  reply = readJson(lastJson);
  assert(reply["ok"] == true && reply["removed"] == 2 && reply["disconnecting"] == true);
  assert(mockBonds.empty() && mockNamesWrites == 2 && bondSessionRevoked);
  drainUsbCdcTx();
  assert(Serial.output.find("metadata removal failed") != std::string::npos);
  bond_management::Snapshot empty;
  assert(empty.read());
  bond_management::Metadata metadata;
  assert(metadata.load() && metadata.reconcile(empty) && mockNamesValue == "{}");

  reset();
  mockBonds = {a, sameBytesOtherType};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = sameBytesOtherType;
  mockNamesValue = R"({"0:06:05:04:03:02:01":"first","1:06:05:04:03:02:01":"second"})";
  mockNamesExist = true;
  mockNamesCommitFailures = 1;
  command(R"({"v":1,"id":17,"op":"bondedDeviceRemove","bondId":"0:06:05:04:03:02:01"})");
  assert(readJson(lastJson)["code"] == "bond_removed" && mockBonds.size() == 1);
  assert(mockNamesValue.find("first") != std::string::npos);
  command(R"({"v":1,"id":18,"op":"bondedDevicesGet"})");
  assert(readJson(lastJson)["metadataAvailable"] == true);
  assert(mockNamesValue.find("first") == std::string::npos);

  reset();
  mockBonds = {a, sameBytesOtherType};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = sameBytesOtherType;
  mockNamesReadFail = true;
  command(R"({"v":1,"id":19,"op":"bondedDevicesClear"})");
  assert(readJson(lastJson)["code"] == "bonds_cleared" && mockBonds.empty());
  assert(bondSessionRevoked && bondDisconnectPending);

  reset();
  mockCurrentAddress = a;
  command(R"({"v":1,"id":9,"op":"bondedDevicesClear"})");
  reply = readJson(lastJson);
  assert(reply["code"] == "bonds_cleared" && reply["removed"] == 0);
  assert(reply["disconnecting"] == true && bondSessionRevoked);

  reset();
  mockBonds = {a};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = a;
  mockBondDeleteFail = true;
  mockNamesValue = R"({"0:06:05:04:03:02:01":"keep"})";
  mockNamesExist = true;
  command(R"({"v":1,"id":10,"op":"bondedDeviceRemove","bondId":"0:06:05:04:03:02:01"})");
  reply = readJson(lastJson);
  assert(reply["ok"] == false && reply["disconnecting"] == true);
  assert(bondSessionRevoked && bondDisconnectPending);
  assert(mockNamesValue.find("keep") != std::string::npos);

  reset();
  mockBonds = {a};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = a;
  eventCharacteristicInstance.fail = true;
  command(R"({"v":1,"id":11,"op":"bondedDeviceRemove","bondId":"0:06:05:04:03:02:01"})");
  assert(mockBonds.empty() && bondSessionRevoked && bondDisconnectPending);
  clockMs += bond_management::kDisconnectGraceMs;
  bondServer.fail = true;
  serviceBondDisconnect();
  assert(bondDisconnectPending && bondServer.disconnects == 1);
  clockMs += bond_management::kDisconnectGraceMs;
  bondServer.fail = false;
  serviceBondDisconnect();
  assert(!bondDisconnectPending && bondServer.disconnects == 2);
}

void testLocalSettingsReset() {
  reset();
  const ble_addr_t bond{0, {1, 2, 3, 4, 5, 6}};
  mockBonds = {bond};
  mockPersistedBonds = mockBonds;
  device_settings::Settings changed = deviceSettings.current();
  changed.usbPid = 42;
  changed.remoteBootloaderEnabled = false;
  changed.pairingLocked = true;
  assert(deviceSettings.save(changed));
  connected = false;
  pairingModeActive = false;
  auto press = [&]() {
    mockButtonState = LOW;
    serviceBootButton();
    clockMs += kButtonDebounceMs;
    serviceBootButton();
  };
  auto release = [&]() {
    mockButtonState = HIGH;
    serviceBootButton();
    clockMs += kButtonDebounceMs;
    serviceBootButton();
  };
  press();
  assert(!pairingModeActive && lcdNotice == LcdNotice::None);
  release();
  assert(!pairingModeActive && lcdNotice == LcdNotice::PairingLocked);
  displayStatus();
  assert(display.text.find("PAIRING LOCKED") != std::string::npos);
  clockMs += 2500;
  displayStatus();
  assert(lcdNotice == LcdNotice::None && display.text.find("BLE ADVERTISING") != std::string::npos);

  press();
  assert(!pairingModeActive);
  clockMs += kSettingsResetHoldMs - 1;
  serviceBootButton();
  assert(deviceSettings.current().usbPid == 42 && !pairingModeActive);
  ++clockMs;
  serviceBootButton();
  assert(deviceSettings.current().usbPid == 0x1001);
  assert(deviceSettings.remoteBootloaderEnabled() && !deviceSettings.pairingLocked());
  assert(!deviceSettings.restartRequired() && mockBonds.size() == 1);
  drainUsbCdcTx();
  assert(Serial.output.find("settings reset;") == std::string::npos);
  assert(lcdNotice == LcdNotice::SettingsReset);
  displayStatus();
  assert(display.text.find("SETTINGS RESET") != std::string::npos);
  assert(display.text.find("RECONNECT USB") != std::string::npos);
  release();
  assert(!pairingModeActive && lcdNotice == LcdNotice::SettingsReset);
  clockMs += 2500;
  displayStatus();
  assert(lcdNotice == LcdNotice::None && display.text.find("BLE ADVERTISING") != std::string::npos);

  press();
  assert(!pairingModeActive);
  release();
  assert(pairingModeActive);
  press();
  assert(pairingModeActive);
  release();
  assert(!pairingModeActive);

  press();
  release();
  assert(pairingModeActive);
  press();
  clockMs += kSettingsResetHoldMs;
  serviceBootButton();
  assert(!pairingModeActive && lcdNotice == LcdNotice::SettingsReset);
  release();
  assert(!pairingModeActive);

  changed.usbPid = 43;
  changed.pairingLocked = false;
  assert(deviceSettings.save(changed));
  press();
  clockMs += kSettingsResetHoldMs;
  mockNvsCommitFail = true;
  serviceBootButton();
  mockNvsCommitFail = false;
  assert(deviceSettings.current().usbPid == 43 && lcdNotice == LcdNotice::SettingsResetFailed);
  drainUsbCdcTx();
  assert(Serial.output.find("settings reset failed") == std::string::npos);
  displayStatus();
  assert(display.text.find("SETTINGS RESET FAILED") != std::string::npos);
  release();
  assert(!pairingModeActive);
  clockMs += 2500;
  displayStatus();
  assert(lcdNotice == LcdNotice::None && display.text.find("BLE ADVERTISING") != std::string::npos);

  press();
  release();
  assert(pairingModeActive);
  displayStatus();
  assert(display.text.find("BLE PAIRING") != std::string::npos);
  press();
  clockMs += kSettingsResetHoldMs;
  mockNvsCommitFail = true;
  serviceBootButton();
  mockNvsCommitFail = false;
  assert(pairingModeActive && lcdNotice == LcdNotice::SettingsResetFailed);
  displayStatus();
  assert(display.text.find("SETTINGS RESET FAILED") != std::string::npos);
  release();
  assert(pairingModeActive);
  clockMs += 2500;
  displayStatus();
  assert(display.text.find("BLE PAIRING") != std::string::npos);
  press();
  release();
  assert(!pairingModeActive);

  connected = true;
  press();
  clockMs += kSettingsResetHoldMs;
  serviceBootButton();
  assert(deviceSettings.current().usbPid == 43 && lcdNotice == LcdNotice::SettingsResetFailed);
  connected = false;
  release();
  assert(deviceSettings.current().usbPid == 43 && !pairingModeActive);

  // A release at the threshold remains a long press even if the loop missed it.
  press();
  clockMs += kSettingsResetHoldMs;
  release();
  assert(deviceSettings.current().usbPid == 0x1001 && !pairingModeActive);
}

void testResponseLimits() {
  reset();
  keyIntervalMs = 500;
  sendInfo(UINT32_MAX);
  assert(lastJson.size() <= 511);
  assert(lastJson.find("\"protocolVersion\":\"1.0\"") != std::string::npos);
  assert(lastJson.find("\"protocolExtensionVersion\":\"1.4\"") != std::string::npos);
  assert(lastJson.find("\"supportsUsbRx\":true") != std::string::npos);
  assert(lastJson.find("\"macroCapabilities\"") != std::string::npos);
  negotiatedMtu.store(500);
  sendInfo(UINT32_MAX);
  assert(lastJson.size() <= 497);
  assert(lastJson.find("\"supportsUsbRx\":true") != std::string::npos);
  sendCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 497);
  negotiatedMtu.store(483);
  sendInfo(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"supportsUsbRx\"") == std::string::npos);
  sendCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"supportsUsbRx\"") == std::string::npos);
  negotiatedMtu.store(517);
  sendCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 511);
  assert(lastJson.find("\"supportsShortcuts\":true") != std::string::npos);
  assert(lastJson.find("\"supportsUsbRx\":true") != std::string::npos);
  assert(lastJson.find("\"rxCapabilities\":true") != std::string::npos);
  sendMacroCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"firmwareVersion\":\"" PASSMGR_FIRMWARE_VERSION "\"") != std::string::npos);
  assert(lastJson.find("\"cdcProtocolVersion\":\"" PASSMGR_USB_CDC_PROTOCOL_VERSION "\"") != std::string::npos);
  assert(lastJson.find("\"A-Z\"") != std::string::npos);
  assert(lastJson.find("\"RALT\"") != std::string::npos);
  sendUsbRxCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"maxMessageBytes\":32768") != std::string::npos);
  assert(lastJson.find("\"minReadMtu\":138") != std::string::npos);
  assert(readJson(lastJson)["timeoutMs"].as<uint32_t>() == 5000);
  negotiatedMtu.store(483);
  sendUsbRxCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
}

void testKeyIntervalCapabilities() {
  reset();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  characteristic.value = R"({"v":1,"id":4294967295,"op":"keyIntervalCapabilities"})";
  callback.onWrite(&characteristic, info);
  assert(events.back() == "keyIntervalCapabilities");
  auto response = readJson(lastJson);
  assert(response["id"].as<uint32_t>() == UINT32_MAX);
  assert(response["ok"].as<bool>());
  assert(response["supportsMaxSpeed"].as<bool>());
  assert(response["minKeyIntervalMs"].is<uint16_t>());
  assert(response["minKeyIntervalMs"].as<uint16_t>() == 5);
  assert(response["defaultKeyIntervalMs"].is<uint16_t>());
  assert(response["defaultKeyIntervalMs"].as<uint16_t>() == 50);
  assert(response["maxKeyIntervalMs"].is<uint16_t>());
  assert(response["maxKeyIntervalMs"].as<uint16_t>() == 500);
  assert(lastJson.size() <= 480 && lastJson.size() <= 511);
}

void feedAndService(const std::string& bytes) {
  Serial.feed(bytes);
  serviceRxAndTx();
}

void enableUsbRx() {
  handleUsbRxEnable(1);
  serviceRxAndTx();
  assert(!usbRxDrainBeforeEnable.load());
}

void testUsbRxPingAndFraming() {
  reset();
  const std::string crcVector = "123456789";
  assert(calculateUsbRxCrc32(
             reinterpret_cast<const uint8_t*>(crcVector.data()), crcVector.size()) ==
         0xcbf43926U);
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-PONG 1.4\n");
  assert(!usbRxEnabled.load() && !usbRxPending);
  assert(events.empty());
  handleUsbRxStatus(2);
  assert(lastJson.find("\"receiving\":false") != std::string::npos);

  feedAndService("PASSMGR-RX 1 ");
  handleUsbRxStatus(3);
  assert(lastJson.find("\"receiving\":false") != std::string::npos);
  assert(!usbRxPending);
  enableUsbRx();
  feedAndService("4\nold!");
  assert(!usbRxPending);

  const std::string text =
      "\xc5\xbb\xc3\xb3\xc5\x82\xc4\x87\nPASSMGR-PING\nsecond\tline\r!";
  const std::string header = "PASSMGR-RX 1 " + std::to_string(text.size());
  feedAndService("PASSMGR-RX 1 ");
  feedAndService(header.substr(13));
  feedAndService("\n" + text.substr(0, 5));
  assert(!usbRxPending);
  assert(Serial.output ==
         "PASSMGR-PONG 1.4\nPASSMGR-RX-NAK 1 RX_UNAVAILABLE\n");
  feedAndService(text.substr(5));
  assert(usbRxPending);
  assert(Serial.output ==
         "PASSMGR-PONG 1.4\nPASSMGR-RX-NAK 1 RX_UNAVAILABLE\n"
         "PASSMGR-RX-ACK 1 " + std::to_string(text.size()) + "\n");
  assert(usbRxPendingBytes == text.size());
  assert(usbRxBuffer != nullptr);
  assert(memcmp(usbRxBuffer, text.data(), text.size()) == 0);
  assert(usbRxPendingCrc32 ==
         calculateUsbRxCrc32(reinterpret_cast<const uint8_t*>(text.data()), text.size()));

  handleUsbRxStatus(2);
  assert(lastJson.find("\"pending\":true") != std::string::npos);
  assert(lastJson.find("\"totalBytes\":" + std::to_string(text.size())) != std::string::npos);
  const uint32_t transferId = usbRxPendingTransferId;
  negotiatedMtu.store(128);
  JsonDocument readRequest;
  readRequest["transferId"] = transferId;
  readRequest["offset"] = 0;
  handleUsbRxRead(readRequest, 3);
  const std::string firstRead = lastJson;
  assert(firstRead.size() <= 125);
  const std::string firstData = readJson(firstRead)["data"].as<const char*>();
  handleUsbRxRead(readRequest, 4);
  const std::string repeatedData = readJson(lastJson)["data"].as<const char*>();
  assert(firstData == repeatedData);
  assert(usbRxPending);
  const size_t notifications = eventCharacteristicInstance.notificationCount;
  eventsSubscribed.store(false);
  handleUsbRxRead(readRequest, 4);
  assert(eventCharacteristicInstance.notificationCount == notifications);
  eventsSubscribed.store(true);
  authenticated.store(false);
  handleUsbRxRead(readRequest, 4);
  assert(eventCharacteristicInstance.notificationCount == notifications);
  authenticated.store(true);

  JsonDocument invalidCommit;
  invalidCommit["transferId"] = transferId;
  invalidCommit["totalBytes"] = text.size();
  invalidCommit["crc32"] = usbRxPendingCrc32 ^ 1U;
  handleUsbRxCommit(invalidCommit, 5);
  assert(usbRxPending && events.back() == "invalid_commit");
  invalidCommit["crc32"] = usbRxPendingCrc32;
  handleUsbRxCommit(invalidCommit, 6);
  assert(!usbRxPending && events.back() == "rx_committed");
  handleUsbRxCommit(invalidCommit, 7);
  assert(events.back() == "rx_committed");
}

void testUsbRxReadSizing() {
  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 160\n" + std::string(160, 'A'));
  serviceRxAndTx();
  assert(usbRxPending);
  JsonDocument request;
  request["transferId"] = usbRxPendingTransferId;
  request["offset"] = 0;
  handleUsbRxRead(request, 42);
  JsonDocument full = readJson(lastJson);
  assert(full["nextOffset"].as<size_t>() == 160);
  assert(full["eof"].as<bool>());
  const std::string encoded = full["data"].as<const char*>();
  std::string expected;
  for (size_t i = 0; i < 53; ++i) expected += "QUFB";
  expected += "QQ==";
  assert(encoded == expected);
  assert(lastJson.size() <= 511);
  const std::string firstRead = lastJson;
  handleUsbRxRead(request, 42);
  assert(lastJson == firstRead);
  request["offset"] = 160;
  handleUsbRxRead(request, 43);
  JsonDocument empty = readJson(lastJson);
  assert(empty["nextOffset"].as<size_t>() == 160);
  assert(empty["eof"].as<bool>());
  assert(strcmp(empty["data"].as<const char*>(), "") == 0);

  handleUsbRxCancel(44);
  feedAndService("PASSMGR-RX 1 158\n" + std::string(158, 'A'));
  serviceRxAndTx();
  request["transferId"] = usbRxPendingTransferId;
  request["offset"] = 0;
  JsonDocument envelope;
  envelope["v"] = 1;
  envelope["id"] = 45;
  envelope["ok"] = true;
  envelope["code"] = "rx_chunk";
  envelope["transferId"] = usbRxPendingTransferId;
  envelope["offset"] = 0;
  envelope["nextOffset"] = 158;
  envelope["eof"] = true;
  envelope["data"] = std::string(212, 'Q');
  negotiatedMtu.store(static_cast<uint16_t>(measureJson(envelope) + 3));
  handleUsbRxRead(request, 45);
  JsonDocument boundary = readJson(lastJson);
  assert(boundary["nextOffset"].as<size_t>() == 158);
  assert(boundary["eof"].as<bool>());
  assert(lastJson.size() == negotiatedMtu.load() - 3);

  negotiatedMtu.store(23);
  handleUsbRxRead(request, 46);
  assert(events.back() == "mtu_too_small");
  assert(usbRxPending);
}

void testUsbRxInvalidLengthTimeoutAndDisconnect() {
  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 32769\n");
  assert(!usbRxPending && lastJson.find("\"code\":\"invalid_header\"") != std::string::npos);
  while (usbRxParserState == UsbRxParserState::DiscardBody) {
    const size_t remaining = usbRxExpectedBytes - usbRxReceivedBytes;
    feedAndService(std::string(std::min(remaining, kUsbRxBytesPerLoop), 'x'));
  }
  feedAndService("PASSMGR-RX 1 nope\n");
  assert(lastJson.find("\"code\":\"invalid_header\"") != std::string::npos);
  clockMs += kUsbRxInactivityTimeoutMs;
  serviceRxAndTx();

  feedAndService("PASSMGR-RX 1 8\nabc");
  assert(usbRxParserState == UsbRxParserState::Body && usbRxBuffer != nullptr);
  clockMs += kUsbRxInactivityTimeoutMs;
  serviceRxAndTx();
  assert(!usbRxPending && usbRxBuffer == nullptr);
  assert(lastJson.find("\"code\":\"timeout\"") != std::string::npos);

  feedAndService("PASSMGR-RX 1 4\ntest");
  assert(usbRxPending);
  handleUsbRxDisable(8);
  assert(!usbRxEnabled.load() && !usbRxPending && usbRxBuffer == nullptr);
  assert(events.back() == "rx_disabled");
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 4\ntest");
  assert(usbRxPending);
  disableUsbRxOnDisconnect();
  assert(!usbRxEnabled.load() && !usbRxPending && usbRxBuffer == nullptr);
}

void testUsbRxBusyBufferAndPingIsolation() {
  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 3\none");
  assert(usbRxPending);
  const std::string original(reinterpret_cast<const char*>(usbRxBuffer), usbRxPendingBytes);
  feedAndService("PASSMGR-RX 1 3\ntwo");
  assert(usbRxPending);
  assert(std::string(reinterpret_cast<const char*>(usbRxBuffer), usbRxPendingBytes) == original);
  assert(lastJson.find("\"type\":\"rxError\"") != std::string::npos);
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output ==
         "PASSMGR-RX-ACK 1 3\nPASSMGR-RX-NAK 1 RX_BUSY\n"
         "PASSMGR-PONG 1.4\n");
  assert(usbRxPending);
}

void testUsbRxDiscardAcrossEnable() {
  reset();
  feedAndService("PASSMGR-RX 1 5\nab");
  assert(usbRxDiscardOnly && usbRxBuffer == nullptr && !usbRxPending);
  enableUsbRx();
  feedAndService("cde");
  assert(!usbRxPending && usbRxBuffer == nullptr);
  feedAndService("PASSMGR-RX 1 2\nok");
  assert(usbRxPending && usbRxPendingBytes == 2);
  assert(memcmp(usbRxBuffer, "ok", 2) == 0);
}

void testUsbRxAckNakAndSessionRetention() {
  reset();
  enableUsbRx();
  const std::string body = "static test payload";
  const std::string header = "PASSMGR-RX 1 " + std::to_string(body.size()) + "\n";
  feedAndService(header);
  assert(!usbRxPending && Serial.output.empty());
  feedAndService(body.substr(0, 4));
  assert(!usbRxPending && Serial.output.empty());
  feedAndService(body.substr(4));
  assert(usbRxPending && usbRxPendingBytes == body.size());
  assert(Serial.output ==
         "PASSMGR-RX-ACK 1 " + std::to_string(body.size()) + "\n");
  assert(memcmp(usbRxBuffer, body.data(), body.size()) == 0);

  arduino_usb_cdc_event_data_t dtrLow{};
  emitCdcSessionEnd();
  serviceRxAndTx();
  assert(usbRxPending && usbRxPendingBytes == body.size());
  assert(memcmp(usbRxBuffer, body.data(), body.size()) == 0);
  assert(Serial.output ==
         "PASSMGR-RX-ACK 1 " + std::to_string(body.size()) + "\n");

  handleUsbRxCancel(1);
  Serial.output.clear();
  feedAndService("PASSMGR-RX 1 2\nok");
  assert(usbRxPending && Serial.output == "PASSMGR-RX-ACK 1 2\n");

  reset();
  enableUsbRx();
  feedAndService("not-a-frame\n");
  assert(Serial.output == "PASSMGR-RX-NAK 1 INVALID_HEADER\n");
  assert(!usbRxPending);

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 nope\n");
  assert(Serial.output == "PASSMGR-RX-NAK 1 INVALID_LENGTH\n");
  assert(!usbRxPending);

  reset();
  feedAndService("PASSMGR-RX 1 2\nok");
  assert(Serial.output == "PASSMGR-RX-NAK 1 RX_UNAVAILABLE\n");
  assert(!usbRxPending && usbRxBuffer == nullptr);

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 5\nabc");
  clockMs += kUsbRxInactivityTimeoutMs;
  serviceRxAndTx();
  assert(Serial.output == "PASSMGR-RX-NAK 1 TIMEOUT\n");
  assert(!usbRxPending && usbRxBuffer == nullptr);

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 5\nabc");
  usbCdcEvent(nullptr, nullptr, ARDUINO_USB_CDC_RX_OVERFLOW_EVENT, nullptr);
  serviceRxAndTx();
  assert(Serial.output == "PASSMGR-RX-NAK 1 OVERFLOW\n");
  assert(!usbRxPending && usbRxBuffer == nullptr);

  reset();
  enableUsbRx();
  mockCdcConnected = false;
  feedAndService("PASSMGR-RX 1 2\nok");
  assert(usbRxPending && Serial.output.empty());
}

void testBootBusyDiagnostics() {
  const auto expectBusy = [](uint16_t reasons) {
    const uint32_t rejectedSession = usbCdcSession.load();
    Serial.output.clear();
    feedAndService("PASSMGR-BOOTLOADER\n");
    serviceBootReplyAndTx();
    assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());
    assert(bootDiagnostics.busyMask == reasons && bootDiagnostics.busySession == rejectedSession);
  };
  reset();
  for (const auto& guard : {std::pair{cpuMutex, BootBusyCpuMutex},
                           std::pair{typeTransferMutex, BootBusyTransferMutex},
                           std::pair{usbRxMutex, BootBusyRxMutex}}) {
    mockBootBusyMutex = guard.first;
    expectBusy(guard.second);
  }
  mockBootBusyMutex = -1;
  cpuCommandInProgress = true;
  expectBusy(BootBusyCpuCommand);
  cpuCommandInProgress = false;

  // A malformed frame while RX is disabled latches the cause without a NAK.
  feedAndService("PASSMGR-RX 1 invalid\n");
  assert(bootDiagnostics.unsafeCause == BootUnsafeCause::InvalidLength);
  usbRxOverflow = true;
  serviceUsbSerialRx();
  assert(bootDiagnostics.unsafeCause == BootUnsafeCause::InvalidLength);
  observeUsbCdcSessionEnd();
  serviceRxAndTx();
  handleUsbRxDisable(1);
  assert(!usbRxEnabled && !usbRxPending && usbRxParserState == UsbRxParserState::Header);
  expectBusy(BootBusyRxUnsafe);
  enableUsbRx();
  expectBusy(BootBusyRxUnsafe | BootBusyRxEnabled);
}

void testUsbBootloaderCommand() {
  reset();
  connected.store(false);
  authenticated.store(false);
  feedAndService("PASSMGR-BOOTLOADER\n");
  assert(bootloaderRequested.load() && keyboard.releases == 1);
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-BOOTLOADER-OK\n" && mockBootRestarts == 0);
  clockMs += kBootReplyGraceMs - 1;
  serviceBootReplyAndTx();
  assert(mockBootRestarts == 0);
  ++clockMs;
  serviceBootReplyAndTx();
  assert(mockBootRestarts == 1);

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());
  handleUsbRxDisable(1);
  typeTransferActive = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(!bootloaderRequested.load());
  assert(Serial.output == "PASSMGR-ERROR BUSY\nPASSMGR-ERROR BUSY\n");
  typeTransferActive = false;
  typing.store(true);
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(!bootloaderRequested.load());
  typing.store(false);
  hasPendingJob = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(!bootloaderRequested.load());
  assert(Serial.output ==
         "PASSMGR-ERROR BUSY\nPASSMGR-ERROR BUSY\n"
         "PASSMGR-ERROR BUSY\nPASSMGR-ERROR BUSY\n");

  reset();
  usbRxPending = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());

  reset();
  feedAndService(std::string(kUsbRxHeaderCapacity + 10, 'x') +
                 "PASSMGR-BOOTLOADER\n");
  assert(!bootloaderRequested.load() && Serial.output.empty());
  feedAndService("PASSMGR-BOOTLOADERx\n");
  assert(!bootloaderRequested.load() && Serial.output.empty());

  reset();
  const std::string body = "prefix\nPASSMGR-BOOTLOADER\nsuffix";
  feedAndService("PASSMGR-RX 1 " + std::to_string(body.size()) + "\n" + body);
  const std::string unavailableNak = "PASSMGR-RX-NAK 1 RX_UNAVAILABLE\n";
  assert(!bootloaderRequested.load() && Serial.output == unavailableNak);
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 " + std::to_string(body.size()) + "\n" + body);
  assert(usbRxPending && !bootloaderRequested.load());
  assert(Serial.output == unavailableNak + "PASSMGR-RX-ACK 1 " +
                              std::to_string(body.size()) + "\n");
  handleUsbRxDisable(2);
  feedAndService("PASSMGR-RX 1 " + std::to_string(body.size()) + "\nprefix\n");
  handleUsbRxCancel(3);
  feedAndService("PASSMGR-BOOTLOADER\nsuffix");
  assert(!bootloaderRequested.load());
  assert(Serial.output == unavailableNak + "PASSMGR-RX-ACK 1 " +
                              std::to_string(body.size()) + "\n" +
                              unavailableNak);

  reset();
  feedAndService("PASSMGR-RX 1 32769\nprefix\nPASSMGR-BOOTLOADER\n");
  assert(usbRxParserState == UsbRxParserState::DiscardBody);
  assert(!bootloaderRequested.load() && Serial.output == unavailableNak);
  clockMs += kUsbRxInactivityTimeoutMs;
  serviceRxAndTx();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output ==
         unavailableNak + "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());

  reset();
  feedAndService("PASSMGR-RX 1 " + std::string(60, '9') +
                 "\nPASSMGR-BOOTLOADER\n");
  assert(Serial.output.empty() && !bootloaderRequested.load());
  clockMs += kUsbRxInactivityTimeoutMs;
  serviceRxAndTx();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());

  reset();
  mockCdcWriteLimit = 4;
  feedAndService("PASSMGR-BOOTLOADER\n");
  for (int i = 0; i < 10 && !bootReplySent; ++i) serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-BOOTLOADER-OK\n" && bootReplySent);

  reset();
  mockCdcConnected = false;
  feedAndService("PASSMGR-BOOTLOADER\n");
  clockMs += kBootReplyTimeoutMs;
  serviceBootReplyAndTx();
  assert(!bootloaderRequested.load() && mockBootRestarts == 0);
}

void testUsbRxFiveSecondInactivity() {
  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 ");
  clockMs += 4999;
  serviceRxAndTx();
  assert(usbRxParserState == UsbRxParserState::Header && usbRxHeaderLength != 0);
  ++clockMs;
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output ==
         "PASSMGR-RX-NAK 1 TIMEOUT\nPASSMGR-PONG 1.4\n");
  assert(usbRxBootUnsafe);
  handleUsbRxDisable(1);
  Serial.output.clear();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 5\n");
  clockMs += 4000;
  feedAndService("he");
  clockMs += 4000;
  feedAndService("ll");
  clockMs += 4000;
  feedAndService("o");
  assert(clockMs == 12000 && usbRxPending && usbRxPendingBytes == 5);
  assert(memcmp(usbRxBuffer, "hello", 5) == 0);

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 invalid\n");
  clockMs += 4000;
  feedAndService("fragment\nPASSMGR-PING\n");
  clockMs += 4000;
  serviceRxAndTx();
  assert(usbRxParserState == UsbRxParserState::Quarantine);
  assert(Serial.output == "PASSMGR-RX-NAK 1 INVALID_LENGTH\n");
  clockMs += 1000;
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output ==
         "PASSMGR-RX-NAK 1 INVALID_LENGTH\nPASSMGR-PONG 1.4\n");
  assert(usbRxBootUnsafe && !bootloaderRequested.load());
  handleUsbRxDisable(1);
  Serial.output.clear();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());
}

void testUsbRxRecovery() {
  auto verifyRecovery = []() {
    Serial.output.clear();
    feedAndService("PASSMGR-PING\n");
    const std::string pingOutput = Serial.output;
    assert(pingOutput == "PASSMGR-PONG 1.4\n" ||
           pingOutput == "PASSMGR-RX-NAK 1 TIMEOUT\nPASSMGR-PONG 1.4\n");
    feedAndService("PASSMGR-RX 1 2\nok");
    assert(usbRxPending && usbRxPendingBytes == 2);
    assert(memcmp(usbRxBuffer, "ok", 2) == 0);
    assert(Serial.output == pingOutput + "PASSMGR-RX-ACK 1 2\n");
    handleUsbRxCancel(1);
  };
  auto expire = []() {
    clockMs += kUsbRxInactivityTimeoutMs;
    serviceRxAndTx();
    assert(usbRxParserState == UsbRxParserState::Header);
  };

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-R");
  clockMs += kUsbRxInactivityTimeoutMs - 1;
  serviceRxAndTx();
  assert(usbRxHeaderLength != 0);
  ++clockMs;
  // The next byte may already be queued when the timeout is serviced.
  verifyRecovery();

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 4");
  expire();
  verifyRecovery();

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 40\nabc");
  feedAndService("\nPASSMGR-PING\nPASSMGR-BOOTLOADER\n");
  assert(Serial.output.empty() && !bootloaderRequested.load());
  expire();
  verifyRecovery();

  for (const std::string& bad : {
           std::string("PASSMGR-RX 1 nope\n"),
           std::string("PASSMGR-RX 1 99999999999999999999999999999\n"),
           std::string("PASSMGR-RX 1 ") + std::string(80, '9') + "\n"}) {
    reset();
    enableUsbRx();
    feedAndService(bad + "garbage\nPASSMGR-PING\nPASSMGR-BOOTLOADER\n");
    while (Serial.available() > 0) serviceRxAndTx();
    assert(Serial.output.find("PASSMGR-RX-NAK 1 ") != std::string::npos);
    assert(Serial.output.find("PASSMGR-PONG") == std::string::npos);
    assert(Serial.output.find("PASSMGR-BOOTLOADER-OK") == std::string::npos);
    assert(!bootloaderRequested.load() && !usbRxPending);
    assert(usbRxParserState == UsbRxParserState::Quarantine);
    expire();
    verifyRecovery();
  }

  reset();
  enableUsbRx();
  feedAndService(std::string(60, 'x'));
  expire();
  verifyRecovery();

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 32769\npayload\nPASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-RX-NAK 1 TOO_LARGE\n");
  assert(usbRxParserState == UsbRxParserState::DiscardBody);
  expire();
  verifyRecovery();

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 99\npartial");
  usbCdcEvent(nullptr, nullptr, ARDUINO_USB_CDC_RX_OVERFLOW_EVENT, nullptr);
  feedAndService("\nPASSMGR-PING\nPASSMGR-BOOTLOADER\n");
  assert(Serial.output == "PASSMGR-RX-NAK 1 OVERFLOW\n");
  assert(usbRxBuffer == nullptr && !usbRxPending);
  assert(lastJson.find("\"code\":\"overflow\"") != std::string::npos);
  expire();
  verifyRecovery();

  for (int sessionEnd = 0; sessionEnd < 2; ++sessionEnd) {
    reset();
    enableUsbRx();
    feedAndService("PASSMGR-RX 1 100\npartial");
    Serial.feed("stale\nPASSMGR-PING\n");
    // Both synchronous driver notifications (DTR-low and bus reset) use this hook.
    emitCdcSessionEnd();
    serviceRxAndTx();
    assert(Serial.available() == 0 && Serial.output.empty());
    assert(usbRxBuffer == nullptr && !usbRxPending);
    assert(lastJson.find("\"code\":\"interrupted\"") != std::string::npos);
    verifyRecovery();
  }

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 2\nok");
  assert(usbRxPending);
  const uint32_t acceptedId = usbRxPendingTransferId;
  const uint32_t acceptedCrc = usbRxPendingCrc32;
  emitCdcSessionEnd();
  serviceRxAndTx();
  assert(usbRxPending && memcmp(usbRxBuffer, "ok", 2) == 0);
  assert(Serial.output == "PASSMGR-RX-ACK 1 2\n");
  usbCdcEvent(nullptr, nullptr, ARDUINO_USB_CDC_RX_OVERFLOW_EVENT, nullptr);
  serviceRxAndTx();
  assert(usbRxPending && memcmp(usbRxBuffer, "ok", 2) == 0);
  assert(Serial.output == "PASSMGR-RX-ACK 1 2\nPASSMGR-RX-NAK 1 OVERFLOW\n");
  assert(lastJson.find("\"code\":\"overflow\"") != std::string::npos);
  expire();
  feedAndService("PASSMGR-RX 1 2\nno");
  assert(Serial.output.find("PASSMGR-RX-NAK 1 RX_BUSY\n") != std::string::npos);
  assert(usbRxPendingTransferId == acceptedId && usbRxPendingCrc32 == acceptedCrc);
  JsonDocument read;
  read["transferId"] = acceptedId;
  read["offset"] = 0;
  handleUsbRxRead(read, 80);
  assert(readJson(lastJson)["data"] == "b2s=");
  JsonDocument commit;
  commit["transferId"] = acceptedId;
  commit["totalBytes"] = 2;
  commit["crc32"] = acceptedCrc;
  handleUsbRxCommit(commit, 81);
  assert(!usbRxPending && events.back() == "rx_committed");
  verifyRecovery();

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 99\npartial");
  handleUsbRxDisable(1);
  enableUsbRx();
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output.empty() && !usbRxPending);
  expire();
  verifyRecovery();

  reset();
  enableUsbRx();
  clockMs = UINT32_MAX - 100;
  feedAndService("PASSMGR-");
  expire();
  verifyRecovery();

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 ");
  clockMs += kUsbRxInactivityTimeoutMs - 1;
  feedAndService("5\nhe");
  clockMs += kUsbRxInactivityTimeoutMs - 1;
  feedAndService("llo");
  assert(usbRxPending && usbRxPendingBytes == 5);
  assert(memcmp(usbRxBuffer, "hello", 5) == 0);
}

void testRemoteBootloaderSetting() {
  reset();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const std::string& value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  const std::string disable =
      R"({"v":1,"id":1,"op":"deviceSettingsSet","group":"bootloader","settings":{"remoteBootloaderEnabled":false}})";
  const std::string enable =
      R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"bootloader","settings":{"remoteBootloaderEnabled":true}})";
  command(R"({"v":1,"id":6,"op":"deviceSettingsGet","group":"bootloader"})");
  assert(readJson(lastJson)["settings"]["remoteBootloaderEnabled"] == true);
  command(R"({"v":1,"id":7,"op":"deviceSettingsSet","group":"usb","settings":{"remoteBootloaderEnabled":false}})");
  assert(events.back() == "invalid_settings" && deviceSettings.remoteBootloaderEnabled());
  command(disable);
  auto reply = readJson(lastJson);
  assert(reply["code"] == "deviceSettingsUpdated" && reply["restartRequired"] == false);
  assert(!deviceSettings.remoteBootloaderEnabled() && mockNvsWrites == 1);
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BOOTLOADER_DISABLED\n");
  assert(!bootloaderRequested && keyboard.releases == 0);
  clockMs += kBootReplyGraceMs;
  serviceBootReplyAndTx();
  assert(mockBootRestarts == 0);

  deviceSettings.load();
  assert(!deviceSettings.remoteBootloaderEnabled());
  command(R"({"v":1,"id":3,"op":"deviceSettingsGet","group":"bootloader"})");
  reply = readJson(lastJson);
  assert(reply["settings"]["remoteBootloaderEnabled"] == false);
  assert(reply["restartRequired"] == false);
  for (const char* invalid : {"0", "1", "\"false\"", "null"}) {
    command(std::string(R"({"v":1,"id":4,"op":"deviceSettingsSet","group":"bootloader","settings":{"remoteBootloaderEnabled":)") +
            invalid + "}}");
    assert(events.back() == "invalid_settings" && !deviceSettings.remoteBootloaderEnabled());
    assert(mockNvsWrites == 1);
  }
  mockNvsCommitFail = true;
  command(enable);
  assert(events.back() == "settings_storage_error" && !deviceSettings.remoteBootloaderEnabled());
  mockNvsCommitFail = false;
  Serial.clear();
  typing = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-ERROR BOOTLOADER_DISABLED\n");
  typing = false;

  command(enable);
  assert(deviceSettings.remoteBootloaderEnabled());
  assert(readJson(lastJson)["restartRequired"] == false);
  Serial.clear();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceBootReplyAndTx();
  assert(Serial.output == "PASSMGR-BOOTLOADER-OK\n" && bootloaderRequested);

  reset();
  command(disable);
  command(R"({"v":1,"id":5,"op":"deviceSettingsReset","group":"usb"})");
  assert(deviceSettings.remoteBootloaderEnabled());
  assert(readJson(lastJson)["restartRequired"] == false);
  deviceSettings.load();
  assert(deviceSettings.remoteBootloaderEnabled());
}

void testPairingLock() {
  reset();
  const ble_addr_t existing{0, {1, 2, 3, 4, 5, 6}};
  const ble_addr_t newcomer{1, {7, 8, 9, 10, 11, 12}};
  mockBonds = {existing};
  mockPersistedBonds = mockBonds;
  mockCurrentAddress = existing;
  connectionWasBonded = true;
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const std::string& value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  const std::string lock =
      R"({"v":1,"id":1,"op":"deviceSettingsSet","group":"pairing","settings":{"pairingLocked":true}})";
  command(R"({"v":1,"id":2,"op":"deviceSettingsGet","group":"pairing"})");
  assert(readJson(lastJson)["settings"]["pairingLocked"] == false);
  assert(lastJson.size() <= 480);
  pairingModeActive = true;
  pairingStartedMs = clockMs;
  assert(pairingAvailableAt(clockMs));
  command(lock);
  assert(readJson(lastJson)["restartRequired"] == false);
  assert(deviceSettings.pairingLocked() && !pairingAvailableAt(clockMs));
  assert(!pairingModeActive && pairingEndedByAuthentication);
  assert(connected && authenticated && bondServer.disconnects == 0);
  assert(mockBonds.size() == 1 && bond_management::equal(mockBonds[0], existing));
  servicePairingMode();
  assert(!pairingEndedByAuthentication);
  const int writes = mockNvsWrites;
  command(lock);
  assert(mockNvsWrites == writes);
  deviceSettings.load();
  assert(deviceSettings.pairingLocked() && !deviceSettings.restartRequired());
  command(R"({"v":1,"id":3,"op":"deviceSettingsSet","group":"pairing","settings":{"pairingLocked":1}})");
  assert(events.back() == "invalid_settings" && deviceSettings.pairingLocked());
  mockNvsCommitFail = true;
  command(R"({"v":1,"id":4,"op":"deviceSettingsSet","group":"pairing","settings":{"pairingLocked":false}})");
  assert(events.back() == "settings_storage_error" && deviceSettings.pairingLocked());
  mockNvsCommitFail = false;
  const ble_addr_t removable{0, {13, 14, 15, 16, 17, 18}};
  mockBonds.push_back(removable);
  mockPersistedBonds = mockBonds;
  command(R"({"v":1,"id":5,"op":"bondedDevicesGet","offset":0})");
  assert(readJson(lastJson)["code"] == "bondedDevices" &&
         readJson(lastJson)["total"] == 2);
  command(R"({"v":1,"id":7,"op":"bondedDeviceRemove","bondId":"0:12:11:10:0F:0E:0D"})");
  assert(readJson(lastJson)["code"] == "bond_removed" && mockBonds.size() == 1);
  assert(deviceSettings.pairingLocked() && authenticated);

  connected = false;
  authenticated = false;
  activatePairingMode();
  assert(!pairingModeActive && lcdNotice == LcdNotice::PairingLocked);
  ServerCallbacks serverCallbacks;
  pairingModeActive = true;
  pairingPasskey = 123456;
  assert(serverCallbacks.onPassKeyDisplay() == 0 && bondServer.disconnects == 1);
  pairingModeActive = false;
  mockCurrentAddress = newcomer;
  mockSecure = false;
  serverCallbacks.onConnect(&bondServer, info);
  assert(bondServer.disconnects == 2 && !connectionWasBonded);
  pairingModeActive = true;
  enforcePairingLock();
  assert(!pairingModeActive && pairingEndedByAuthentication && bondServer.disconnects == 3);
  servicePairingMode();
  connected = false;
  mockCurrentAddress = existing;
  mockSecure = true;
  serverCallbacks.onConnect(&bondServer, info);
  assert(bondServer.disconnects == 3 && connectionWasBonded && authenticated);
  // The peer identity can resolve after the initial connection event.
  connectionWasBonded = false;
  serverCallbacks.onAuthenticationComplete(info);
  assert(authenticated && connectionWasBonded && mockBonds.size() == 1);

  // A new bond completed concurrently with locking must not survive.
  mockCurrentAddress = newcomer;
  mockBonds.push_back(newcomer);
  mockPersistedBonds = mockBonds;
  connectionWasBonded = false;
  serverCallbacks.onAuthenticationComplete(info);
  assert(!authenticated && bondSessionRevoked && bondServer.disconnects == 4);
  assert(mockBonds.size() == 1 && bond_management::equal(mockBonds[0], existing));

  bondSessionRevoked = false;
  connected = true;
  authenticated = true;
  connectionWasBonded = true;
  command(R"({"v":1,"id":6,"op":"deviceSettingsReset","group":"pairing"})");
  assert(!deviceSettings.pairingLocked() && mockBonds.size() == 1);
  deviceSettings.load();
  assert(!deviceSettings.pairingLocked());

  command(lock);
  connected = false;
  authenticated = false;
  lcdNotice = LcdNotice::None;
  mockButtonState = LOW;
  serviceBootButton();
  clockMs += kButtonDebounceMs;
  serviceBootButton();
  assert(lcdNotice == LcdNotice::None && !pairingModeActive);
  clockMs += kSettingsResetHoldMs;
  serviceBootButton();
  assert(!deviceSettings.pairingLocked() && mockBonds.size() == 1);
  assert(lcdNotice == LcdNotice::SettingsReset);
  mockButtonState = HIGH;
  serviceBootButton();
  assert(!pairingModeActive);
  clockMs += kButtonDebounceMs;
  serviceBootButton();
  activatePairingMode();
  assert(pairingModeActive && pairingAvailableAt(clockMs));
}

void testUsbCdcUnavailableAndCallbacks() {
  reset();
  auto settings = deviceSettings.current();
  settings.cdcDiagnosticsEnabled = true;
  assert(deviceSettings.save(settings));
  eventCharacteristicInstance.fail = true;
  handleUsbRxStatus(1);
  assert(mockCdcWriteCalls == 0 && mockCdcFlushCalls == 0);
  assert(usbCdcDiagnosticTx.count == 1);
  arduino_usb_cdc_event_data_t dtrLow{};
  emitCdcSessionEnd();
  assert(mockCdcWriteCalls == 0 && mockCdcClearCalls == 0);
  serviceRxAndTx();
  assert(mockCdcClearCalls == 1 && usbCdcDiagnosticTx.count == 0);

  mockCdcConnected = false;
  serviceUsbCdcTx();
  assert(!sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  assert(usbCdcTxUnavailable == 1 && mockCdcWriteCalls == 0);
  mockCdcConnected = true;
  serviceUsbCdcTx();
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-PONG 1.4\n");
}

void testUsbCdcQueueAndPriority() {
  reset();
  auto settings = deviceSettings.current();
  settings.cdcDiagnosticsEnabled = true;
  assert(deviceSettings.save(settings));
  for (int i = 0; i < 6; ++i) assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  assert(!sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  logUsbCdc("first static diagnostic");
  logUsbCdc("second static diagnostic");
  logUsbCdc("third static diagnostic");
  assert(usbCdcTxQueueFull == 1 && usbCdcTxDroppedLogs == 1);
  assert(mockCdcWriteCalls == 0);
  drainUsbCdcTx();
  std::string expected;
  for (int i = 0; i < 6; ++i) expected += "PASSMGR-PONG 1.4\n";
  expected += "CDC t=0 first static diagnostic\nCDC t=0 second static diagnostic\n";
  assert(Serial.output == expected);

  reset();
  settings = deviceSettings.current();
  settings.cdcDiagnosticsEnabled = true;
  assert(deviceSettings.save(settings));
  mockCdcWriteLimit = 3;
  logUsbCdc("static diagnostic");
  serviceUsbCdcTx();
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  drainUsbCdcTx();
  assert(Serial.output == "CDC t=0 static diagnostic\nPASSMGR-PONG 1.4\n");
  assert(usbCdcTxShortWrites > 0);
}

void testCdcLoggingSetting() {
  reset();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const std::string& value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  mockNvsValue = R"({"schema":1,"values":{"usbVid":4444,"pairingLocked":true}})";
  mockNvsExists = true;
  deviceSettings.load();
  assert(!deviceSettings.cdcDiagnosticsEnabled() && deviceSettings.current().usbVid == 4444);
  command(R"({"v":1,"id":4294967295,"op":"deviceSettingsGet","group":"pairing"})");
  auto reply = readJson(lastJson);
  assert(reply["firmwareVersion"] == kFirmwareVersion);
  assert(reply["cdcProtocolVersion"] == "1.4");
  assert(reply["settings"]["cdcDiagnosticsEnabled"] == false && lastJson.size() <= 480);
  assert(!logUsbCdc("disabled"));
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-PONG 1.4\n");
  assert(usbCdcDiagnosticTx.count == 0);

  command(R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"pairing","settings":{"cdcDiagnosticsEnabled":true}})");
  assert(events.back() == "deviceSettingsUpdated" && deviceSettings.cdcDiagnosticsEnabled());
  deviceSettings.load();
  assert(deviceSettings.cdcDiagnosticsEnabled() && deviceSettings.current().usbVid == 4444);
  mockCdcWriteAvailable = 0;
  assert(logUsbCdc("unstarted"));
  serviceUsbCdcTx();
  assert(usbCdcActiveTx.offset == 0 && usbCdcActiveTx.length != 0);
  assert(logUsbCdc("queued"));
  command(R"({"v":1,"id":3,"op":"deviceSettingsSet","group":"pairing","settings":{"cdcDiagnosticsEnabled":false}})");
  assert(!deviceSettings.cdcDiagnosticsEnabled() && usbCdcDiagnosticTx.count == 0);
  deviceSettings.load();
  assert(!deviceSettings.cdcDiagnosticsEnabled());
  mockCdcWriteAvailable = 64;
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  drainUsbCdcTx();
  assert(Serial.output == "PASSMGR-PONG 1.4\nPASSMGR-PONG 1.4\n");

  command(R"({"v":1,"id":4,"op":"deviceSettingsSet","group":"pairing","settings":{"cdcDiagnosticsEnabled":true}})");
  mockCdcWriteLimit = 3;
  assert(logUsbCdc("partial"));
  serviceUsbCdcTx();
  assert(usbCdcActiveTx.offset == 3);
  assert(logUsbCdc("discard"));
  command(R"({"v":1,"id":5,"op":"deviceSettingsSet","group":"pairing","settings":{"cdcDiagnosticsEnabled":false}})");
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  drainUsbCdcTx();
  assert(Serial.output == "PASSMGR-PONG 1.4\nPASSMGR-PONG 1.4\nCDC t=0 partial\nPASSMGR-PONG 1.4\n");
}

void testUsbCdcBoundedWritesAndTimeout() {
  reset();
  const std::string line(100, 'x');
  assert(sendUsbRxCdcLine((line + "\n").c_str()));
  serviceUsbCdcTx();
  assert(mockCdcWriteCalls == 1 && Serial.output.size() == kUsbCdcTxBytesPerLoop);
  drainUsbCdcTx();
  assert(Serial.output == line + "\n");

  reset();
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  mockCdcWriteAvailable = 0;
  mockCdcFlushResult = 0;
  serviceUsbCdcTx();
  assert(mockCdcWriteCalls == 0 && mockCdcFlushCalls == 1);
  assert(usbCdcTxZeroWrites == 1 && usbCdcTxFlushDeferred == 1);
  clockMs = kUsbCdcTxTimeoutMs - 1;
  serviceUsbCdcTx();
  assert(usbCdcActiveTx.length != 0 && usbCdcTxExpired == 0);
  ++clockMs;
  serviceUsbCdcTx();
  assert(usbCdcTxExpired == 1 && usbCdcActiveTx.length == 0);
  assert(!usbCdcTxFaulted && Serial.output.empty());
  mockCdcWriteAvailable = 64;
  mockCdcWriteLimit = 0;
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  serviceUsbCdcTx();
  assert(mockCdcWriteCalls == 1 && Serial.output.empty());
  mockCdcWriteLimit = SIZE_MAX;
  drainUsbCdcTx();
  assert(Serial.output == "PASSMGR-PONG 1.4\n");
  assert(usbCdcTxFlushDeferred > 1);
}

void testUsbCdcPartialTimeoutAndSessions() {
  reset();
  mockCdcWriteLimit = 4;
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  serviceUsbCdcTx();
  assert(Serial.output == "PASS");
  clockMs += kUsbCdcTxTimeoutMs;
  serviceUsbCdcTx();
  assert(usbCdcTxExpired == 1 && usbCdcTxFaulted);
  assert(!sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  serviceUsbCdcTx();
  assert(Serial.output == "PASS");
  arduino_usb_cdc_event_data_t dtrLow{};
  emitCdcSessionEnd();
  serviceRxAndTx();
  assert(!usbCdcTxFaulted);
  mockCdcWriteLimit = SIZE_MAX;
  Serial.output.clear();
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-PONG 1.4\n");

  reset();
  assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  sendUsbRxAck(2);
  sendUsbRxNak("OVERFLOW");
  const uint32_t previousSession = usbCdcSession;
  emitCdcSessionEnd();
  assert(mockCdcWriteCalls == 0 && mockCdcClearCalls == 0);
  mockCdcClearResult = false;
  serviceRxAndTx();
  assert(Serial.output.empty() && usbCdcTxCancelled == 3);
  assert(usbCdcTxClearFailed == 1);
  assert(usbCdcObservedSession != usbCdcSession && !usbCdcTxConnected);
  mockCdcClearResult = true;
  serviceUsbCdcTx();
  assert(!sendUsbRxCdcLine("PASSMGR-PONG 1.4\n", previousSession));
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-PONG 1.4\n");
}

void testUsbCdcAcceptedFrameAndDisconnect() {
  for (bool sessionEvent : {false, true}) {
    reset();
    enableUsbRx();
    serviceUsbSerialRx();
    Serial.feed("PASSMGR-RX 1 2\nok");
    serviceUsbSerialRx();
    assert(usbRxPending && Serial.output.empty());
    assert(usbCdcProtocolTx.count == 1 && mockCdcWriteCalls == 0);
    mockCdcWriteLimit = 4;
    mockCdcDisconnectOnWrite = !sessionEvent;
    mockCdcSessionEndOnWrite = sessionEvent;
    serviceUsbCdcTx();
    assert(Serial.output == "PASS" && usbCdcTxCancelled == 1);
    assert(usbRxPending && memcmp(usbRxBuffer, "ok", 2) == 0);
    mockCdcDisconnectOnWrite = mockCdcSessionEndOnWrite = false;
    arduino_usb_cdc_event_data_t dtrLow{};
    emitCdcSessionEnd();
    mockCdcConnected = true;
    serviceRxAndTx();
    assert(usbRxPending && Serial.output == "PASS");
    handleUsbRxCancel(1);
    mockCdcWriteLimit = SIZE_MAX;
    Serial.output.clear();
    feedAndService("PASSMGR-PING\n");
    feedAndService("PASSMGR-RX 1 2\nok");
    assert(Serial.output == "PASSMGR-PONG 1.4\nPASSMGR-RX-ACK 1 2\n");
  }
}

void testUsbCdcBootReplyFailure() {
  reset();
  for (int i = 0; i < 6; ++i) assert(sendUsbRxCdcLine("PASSMGR-PONG 1.4\n"));
  Serial.feed("PASSMGR-BOOTLOADER\n");
  serviceUsbSerialRx();
  serviceUsbBootReply();
  assert(bootloaderRequested && !usbServiceReplyQueued && usbCdcTxQueueFull == 1);
  clockMs += kBootReplyTimeoutMs;
  serviceBootReplyAndTx();
  assert(!bootloaderRequested && mockBootRestarts == 0);
  assert(Serial.output.find("BOOTLOADER-OK") == std::string::npos);

  reset();
  mockCdcWriteLimit = 4;
  Serial.feed("PASSMGR-BOOTLOADER\n");
  serviceUsbSerialRx();
  serviceUsbBootReply();
  serviceUsbCdcTx();
  assert(Serial.output == "PASS" && !bootReplySent);
  clockMs += kBootReplyTimeoutMs;
  serviceBootReplyAndTx();
  assert(!bootloaderRequested && !bootReplySent && mockBootRestarts == 0);
  assert(usbCdcTxFaulted);
}

void testUsbCdcDiagnostics() {
  reset();
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 16\nSTATIC-DIAG-ONLY!");
  assert(usbRxPending && usbRxPendingBytes == 16);
  Serial.feed("not-consumed");
  mockCpuReady = false;
  mockCdcConnected = false;
  mockCdcPaused = true;
  usbCdcTxFaulted = true;
  usbLoopIterations = UINT32_MAX;
  const auto snapshot = []() {
    return std::array<uint32_t, 24>{
        usbCdcSession.load(), usbCdcObservedSession.load(), usbCdcPings.load(),
        usbCdcPongs.load(), usbCdcAcks.load(), usbCdcNaks.load(),
        usbCdcOverflows.load(), usbCdcInterrupted.load(), usbCdcTimeouts.load(),
        usbCdcTxQueueFull.load(), usbCdcTxUnavailable.load(),
        usbCdcTxShortWrites.load(), usbCdcTxZeroWrites.load(), usbCdcTxExpired.load(),
        usbCdcTxCancelled.load(), usbCdcTxPartialExpired.load(),
        usbCdcTxDroppedLogs.load(), usbCdcTxFlushDeferred.load(),
        usbCdcTxClearFailed.load(), usbCdcTxInvalidLines.load(),
        static_cast<uint32_t>(usbCdcProtocolTx.count),
        static_cast<uint32_t>(usbCdcDiagnosticTx.count),
        static_cast<uint32_t>(usbCdcActiveTx.offset),
        static_cast<uint32_t>(usbCdcActiveTx.length)};
  };
  const auto before = snapshot();
  const uint32_t transferId = usbRxPendingTransferId;
  const uint32_t crc = usbRxPendingCrc32;
  const auto parser = usbRxParserState;
  const int rxBytes = Serial.available();
  uint8_t* const buffer = usbRxBuffer;
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto query = [&](int section) {
    characteristic.value =
        "{\"v\":1,\"id\":4294967295,\"op\":\"cdcDiagnostics\",\"section\":" +
        std::to_string(section) + "}";
    callback.onWrite(&characteristic, info);
    assert(lastJson.size() <= 511 && lastJson.size() <= mockMtu - 3);
    return readJson(lastJson);
  };
  for (int section = 0; section < 8; ++section) {
    JsonDocument reply = query(section);
    assert(reply["ok"] == true && reply["code"] == "cdcDiagnostics");
    assert(reply["section"] == section && reply["sections"] == 8);
    assert(lastJson.find("STATIC-DIAG-ONLY!") == std::string::npos);
    if (section == 0) {
      assert(reply["loopIterations"] == UINT32_MAX && reply["uptimeMs"] == clockMs);
      assert(reply["resetReason"] == static_cast<int>(ESP_RST_POWERON));
      assert(reply["resetReasonName"] == "Power on");
      assert(reply["usbStarted"] == true && reply["usbBeginMs"] == 20 && reply["usbReadyMs"] == 21);
      assert(reply["firstUsbMountedMs"].isNull());
    }
    if (section == 1) assert(reply["txFaulted"] == true && reply["dtr"] == false);
    if (section == 2) assert(reply["pending"] == true && reply["pendingBytes"] == 16);
    if (section == 5) {
      assert(reply["bootBusyMask"] == 0 && reply["bootBusySession"] == 0);
      assert(reply["bootUnsafeCause"] == 0);
    }
  }
  assert(mockCpuAcquires == 0 && snapshot() == before);
  assert(usbRxEnabled && usbRxPending && usbCdcTxFaulted && mockCdcPaused);
  assert(buffer == usbRxBuffer && memcmp(buffer, "STATIC-DIAG-ONLY!", 16) == 0);
  assert(usbRxPendingTransferId == transferId && usbRxPendingCrc32 == crc);
  assert(parser == usbRxParserState && Serial.available() == rxBytes);

  mockRxMutexBusy = true;
  JsonDocument reply = query(2);
  assert(reply["rxBusy"] == true && reply["pending"].isNull());
  mockRxMutexBusy = false;
  mockCriticalAvailable = false;
  reply = query(3);
  assert(reply["queuesBusy"] == true && reply["protocolLines"].isNull());
  mockCriticalAvailable = true;
  reply = query(8);
  assert(reply["ok"] == false && reply["code"] == "invalid_section");
  mockMtu = 150;
  reply = query(5);
  assert(reply["ok"] == true && reply["parserTimeouts"] == 0);
  assert(reply["bootBusyMask"].isNull() && reply["bootUnsafeCause"].isNull());
  mockMtu = 180;
  reply = query(0);
  assert(reply["ok"] == true && reply["loopIterations"] == UINT32_MAX);
  assert(!reply["usbStarted"].is<bool>());
  mockMtu = 100;
  reply = query(0);
  assert(reply["ok"] == false && reply["code"] == "mtu_too_small");
  assert(negotiatedMtu == 517 && snapshot() == before && mockCpuAcquires == 0);
  mockSecure = false;
  query(0);
  assert(events.back() == "authentication_required");

  reset();
  mockMtu = 483;
  clockMs = 43;
  usbMountedEvent(nullptr, nullptr, 0, nullptr);
  clockMs = 900;
  usbMountedEvent(nullptr, nullptr, 0, nullptr);
  reply = query(0);
  assert(reply["firstUsbMountedMs"] == 43 && reply["uptimeMs"] == 900);

  reset();
  usbStarted = false;
  reply = query(0);
  assert(reply["ok"] == true && reply["usbStarted"] == false && reply["usbBeginMs"] == 20);
  assert(reply["usbReadyMs"].isNull() && reply["firstUsbMountedMs"].isNull());
  assert(query(1)["dtr"] == false);
  reply = query(3);
  assert(reply["rxArduinoBytes"] == 0 && reply["rxTinyUsbBytes"] == 0 && reply["txTinyUsbFree"] == 0);
  handleUsbRxEnable(1);
  assert(events.back() == "usb_unavailable" && !usbRxEnabled);
  beginTypeTransfer(2, ArduinoJson::JsonVariantConst{});
  assert(events.back() == "usb_unavailable" && !typeTransferActive);
  JsonDocument typeRequest;
  handleTypeRequest(typeRequest, 3);
  assert(events.back() == "usb_unavailable" && !hasPendingJob);
}

void testLcdTypingPresentation() {
  reset();
  lastDisplayedState = UINT16_MAX;
  lastDisplayedInterval = UINT16_MAX;
  displayStatus();
  assert(lastDisplayedState == 2);
  const std::string footer = std::string("FW ") + kFirmwareVersion;
  assert(display.text.find(footer) == display.text.rfind(footer));
  assert(display.text.find(footer) != std::string::npos);

  typing = true;
  displayStatus();
  assert(lastDisplayedState == 3);
  clockMs = UINT32_MAX - 100;
  finishTyping(true, "completed");
  assert(!typing.load());
  clockMs += 499;
  displayStatus();
  assert(lastDisplayedState == 3);

  typing = true;
  ++clockMs;
  displayStatus();
  assert(lastDisplayedState == 3);
  finishTyping(true, "completed");
  clockMs += 500;
  displayStatus();
  assert(lastDisplayedState == 2);
  assert(display.text.find(footer) == display.text.rfind(footer));

  finishTyping(true, "completed");
  cancelRequested = true;
  processTyping();
  assert(!lcdShowsTyping(clockMs));
  finishTyping(true, "completed");
  connected = false;
  assert(!lcdShowsTyping(clockMs));
  connected = true;
  assert(!lcdShowsTyping(clockMs));
  finishTyping(false, "keyboard_write_failed");
  assert(!lcdShowsTyping(clockMs));
}

void testLedSettingsAndSession() {
  reset();
  CommandCallbacks callback;
  NimBLECharacteristic characteristic;
  NimBLEConnInfo info;
  auto command = [&](const std::string& value) {
    characteristic.value = value;
    callback.onWrite(&characteristic, info);
  };
  constexpr auto get = R"({"v":1,"id":1,"op":"deviceSettingsGet","group":"led"})";
  constexpr auto enable = R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"led","settings":{"ledEnabled":true,"ledBrightness":22}})";
  constexpr auto identify = R"({"v":1,"id":3,"op":"ledIdentify"})";
  constexpr auto shell = R"({"v":1,"id":4,"op":"ledAiShell","active":true})";

  command(get);
  auto response = readJson(lastJson);
  assert(response["settings"]["ledEnabled"] == false);
  assert(response["settings"]["ledBrightness"] == 10);
  assert(response["ledStatusSupported"] == false);
  command(identify);
  assert(events.back() == "led_unavailable");
  command(shell);
  assert(events.back() == "led_unavailable" && !ledAiShell.load());
  command(R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"led","settings":{"ledBrightness":101}})");
  assert(events.back() == "invalid_settings");
  command(R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"led","settings":{"ledConfirmed":true}})");
  assert(events.back() == "invalid_settings" && mockNvsWrites == 0);

  mockNvsCommitFail = true;
  command(enable);
  assert(events.back() == "settings_storage_error" && !(deviceSettings.led() & led_status::kConfirmed));
  mockNvsCommitFail = false;
  command(enable);
  const int writes = mockNvsWrites;
  assert(events.back() == "deviceSettingsUpdated");
  command(enable);
  assert(mockNvsWrites == writes);
  deviceSettings.load();
  assert(deviceSettings.led() == (22 | led_status::kEnabled | led_status::kConfirmed));
  sendMacroCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480 && readJson(lastJson)["ledStatusSupported"] == true);

  command(shell);
  assert(events.back() == "led_ai_shell" && ledAiShell.load() && mockNvsWrites == writes);
  command(R"({"v":1,"id":4,"op":"ledAiShell","active":false})");
  assert(!ledAiShell.load());
  command(shell);
  ServerCallbacks callbacks;
  callbacks.onDisconnect(nullptr, info, 0);
  assert(!ledAiShell.load());
  reset();
  command(enable);
  command(R"({"v":1,"id":2,"op":"deviceSettingsSet","group":"led","settings":{"ledEnabled":false}})");
  deviceSettings.load();
  assert(deviceSettings.led() == (22 | led_status::kConfirmed));
  command(identify);
  assert(events.back() == "led_identifying");
  led_status::mockAvailable = false;
  command(identify);
  assert(events.back() == "led_unavailable");
  command(R"({"v":1,"id":5,"op":"ping"})");
  assert(events.back() == "pong");
  led_status::mockAvailable = true;
}

int main() {
  assert(keyIntervalMs.load() == 50);
  testKeyIntervalConfig();
  for (const uint16_t interval : {5, 10, 50}) testPacedScheduling(interval);
  testMaxSpeedTyping();
  testMaxSpeedBase64Payload();
  testLegacyAndValidation();
  testMixedExecution();
  testAllKeys();
  testFragmentationAndLimits();
  testCancellation();
  testLcdTypingPresentation();
  testDeviceSettings();
  testNvsInitPreservesData();
  testBondManagement();
  testBondMetadataFailuresAndCleanup();
  testLocalSettingsReset();
  testResponseLimits();
  testKeyIntervalCapabilities();
  testUsbRxPingAndFraming();
  testUsbRxReadSizing();
  testUsbRxInvalidLengthTimeoutAndDisconnect();
  testUsbRxBusyBufferAndPingIsolation();
  testUsbRxDiscardAcrossEnable();
  testUsbRxAckNakAndSessionRetention();
  testUsbRxFiveSecondInactivity();
  testUsbRxRecovery();
  testUsbBootloaderCommand();
  testBootBusyDiagnostics();
  testRemoteBootloaderSetting();
  testPairingLock();
  testUsbCdcUnavailableAndCallbacks();
  testUsbCdcQueueAndPriority();
  testUsbCdcBoundedWritesAndTimeout();
  testUsbCdcPartialTimeoutAndSessions();
  testUsbCdcAcceptedFrameAndDisconnect();
  testUsbCdcBootReplyFailure();
  testUsbCdcDiagnostics();
  testCdcLoggingSetting();
  testLedSettingsAndSession();
  std::puts("PASS: firmware regression groups, including CDC session barriers, RX retention and BLE diagnostics");
}
