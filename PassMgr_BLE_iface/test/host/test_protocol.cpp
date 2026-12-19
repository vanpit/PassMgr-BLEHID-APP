#include <ArduinoJson.h>
#include <cassert>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

#include "firmware_extracted.h"

void reset() {
  clearUsbRxLocked();
  clearUsbRxParserLocked();
  clearUsbRxPingProbeLocked();
  clearPendingJob();
  clearJob(activeJob);
  clearTypeTransferLocked();
  hasActiveJob = false;
  typing = false;
  abortTyping = false;
  cancelRequested = false;
  connected = true;
  authenticated = true;
  keyIntervalMs = kDefaultKeyIntervalMs;
  lastTypeRequestId = 0;
  clockMs = 0;
  usbRxEnabled.store(false);
  usbRxDrainBeforeEnable.store(false);
  bootloaderRequested.store(false);
  cpuCommandInProgress.store(false);
  usbServiceReply = UsbServiceReply::None;
  usbServiceReplyOffset = 0;
  usbServiceReplyStartedMs = 0;
  bootReplySentMs = 0;
  bootReplySent = false;
  usbRxBootUnsafe = false;
  mockCdcConnected = true;
  mockCdcWriteLimit = SIZE_MAX;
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
    if (interval >= 5 && interval <= 500) {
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

void testFiveMillisecondScheduling() {
  reset();
  keyIntervalMs = 5;
  clockMs = UINT32_MAX - 2;
  auto doc = readJson(R"({"sequence":[{"text":"ab"},{"key":"TAB"},{"shortcut":{"modifiers":["RALT"],"key":"A"}}]})");
  handleTypeRequest(doc, 42);
  processTyping();
  assert(keyboard.writes == std::vector<uint8_t>({'a'}));
  clockMs += 4;
  processTyping();
  assert(keyboard.writes.size() == 1);
  ++clockMs;
  processTyping();
  assert(keyboard.writes == std::vector<uint8_t>({'a', 'b'}));
  clockMs += 4;
  processTyping();
  assert(keyboard.writes.size() == 2);
  ++clockMs;
  processTyping();
  assert(keyboard.writes == std::vector<uint8_t>({'a', 'b', KEY_TAB}));
  clockMs += 4;
  processTyping();
  assert(keyboard.reports.empty());
  ++clockMs;
  processTyping();
  assert(keyboard.reports.size() == 1);
  assert(keyboard.reports[0].modifiers == 0x40 && keyboard.reports[0].keys[0] == 0x04);
  assert(!hasActiveJob && events.back() == "completed");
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

void testResponseLimits() {
  reset();
  keyIntervalMs = 500;
  sendInfo(UINT32_MAX);
  assert(lastJson.size() <= 511);
  assert(lastJson.find("\"protocolVersion\":\"1.0\"") != std::string::npos);
  assert(lastJson.find("\"protocolExtensionVersion\":\"1.3\"") != std::string::npos);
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
  assert(lastJson.find("\"A-Z\"") != std::string::npos);
  assert(lastJson.find("\"RALT\"") != std::string::npos);
  sendUsbRxCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"maxMessageBytes\":32768") != std::string::npos);
  assert(lastJson.find("\"minReadMtu\":138") != std::string::npos);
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
  serviceUsbSerialRx();
}

void enableUsbRx() {
  handleUsbRxEnable(1);
  serviceUsbSerialRx();
  assert(!usbRxDrainBeforeEnable.load());
}

void testUsbRxPingAndFraming() {
  reset();
  const std::string crcVector = "123456789";
  assert(calculateUsbRxCrc32(
             reinterpret_cast<const uint8_t*>(crcVector.data()), crcVector.size()) ==
         0xcbf43926U);
  feedAndService("PASSMGR-PING\n");
  assert(Serial.output == "PASSMGR-PONG 1.3\n");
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
  feedAndService(text.substr(5));
  assert(usbRxPending);
  assert(Serial.output == "PASSMGR-PONG 1.3\n");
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
  serviceUsbSerialRx();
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
  serviceUsbSerialRx();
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

  feedAndService("PASSMGR-RX 1 8\nabc");
  assert(usbRxParserState == UsbRxParserState::Body && usbRxBuffer != nullptr);
  clockMs += kUsbRxTimeoutMs;
  serviceUsbSerialRx();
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
  assert(Serial.output == "PASSMGR-PONG 1.3\n");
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

void testUsbBootloaderCommand() {
  reset();
  connected.store(false);
  authenticated.store(false);
  feedAndService("PASSMGR-BOOTLOADER\n");
  assert(bootloaderRequested.load() && keyboard.releases == 1);
  serviceUsbBootReply();
  assert(Serial.output == "PASSMGR-BOOTLOADER-OK\n" && mockBootRestarts == 0);
  clockMs += kBootReplyGraceMs - 1;
  serviceUsbBootReply();
  assert(mockBootRestarts == 0);
  ++clockMs;
  serviceUsbBootReply();
  assert(mockBootRestarts == 1);

  reset();
  enableUsbRx();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());
  handleUsbRxDisable(1);
  typeTransferActive = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
  assert(!bootloaderRequested.load());
  assert(Serial.output == "PASSMGR-ERROR BUSY\nPASSMGR-ERROR BUSY\n");
  typeTransferActive = false;
  typing.store(true);
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
  assert(!bootloaderRequested.load());
  typing.store(false);
  hasPendingJob = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
  assert(!bootloaderRequested.load());
  assert(Serial.output ==
         "PASSMGR-ERROR BUSY\nPASSMGR-ERROR BUSY\n"
         "PASSMGR-ERROR BUSY\nPASSMGR-ERROR BUSY\n");

  reset();
  usbRxPending = true;
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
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
  assert(!bootloaderRequested.load() && Serial.output.empty());
  enableUsbRx();
  feedAndService("PASSMGR-RX 1 " + std::to_string(body.size()) + "\n" + body);
  assert(usbRxPending && !bootloaderRequested.load() && Serial.output.empty());
  handleUsbRxDisable(2);
  feedAndService("PASSMGR-RX 1 " + std::to_string(body.size()) + "\nprefix\n");
  handleUsbRxCancel(3);
  feedAndService("PASSMGR-BOOTLOADER\nsuffix");
  assert(!bootloaderRequested.load() && Serial.output.empty());

  reset();
  feedAndService("PASSMGR-RX 1 32769\nprefix\nPASSMGR-BOOTLOADER\n");
  assert(usbRxParserState == UsbRxParserState::DiscardBody);
  assert(!bootloaderRequested.load() && Serial.output.empty());
  clockMs += kUsbRxTimeoutMs;
  serviceUsbSerialRx();
  feedAndService("PASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());

  reset();
  feedAndService("PASSMGR-RX 1 " + std::string(60, '9') +
                 "\nPASSMGR-BOOTLOADER\n");
  serviceUsbBootReply();
  assert(Serial.output == "PASSMGR-ERROR BUSY\n" && !bootloaderRequested.load());

  reset();
  mockCdcWriteLimit = 4;
  feedAndService("PASSMGR-BOOTLOADER\n");
  for (int i = 0; i < 10 && !bootReplySent; ++i) serviceUsbBootReply();
  assert(Serial.output == "PASSMGR-BOOTLOADER-OK\n" && bootReplySent);

  reset();
  mockCdcConnected = false;
  feedAndService("PASSMGR-BOOTLOADER\n");
  clockMs += kBootReplyTimeoutMs;
  serviceUsbBootReply();
  assert(!bootloaderRequested.load() && mockBootRestarts == 0);
}

int main() {
  assert(keyIntervalMs.load() == 50);
  testKeyIntervalConfig();
  testFiveMillisecondScheduling();
  testLegacyAndValidation();
  testMixedExecution();
  testAllKeys();
  testFragmentationAndLimits();
  testCancellation();
  testResponseLimits();
  testKeyIntervalCapabilities();
  testUsbRxPingAndFraming();
  testUsbRxReadSizing();
  testUsbRxInvalidLengthTimeoutAndDisconnect();
  testUsbRxBusyBufferAndPingIsolation();
  testUsbRxDiscardAcrossEnable();
  testUsbBootloaderCommand();
  std::puts("PASS: firmware parser, HID scheduling, cancellation, fragmentation, USB RX and limits");
}
