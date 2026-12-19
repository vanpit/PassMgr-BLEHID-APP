#include <ArduinoJson.h>
#include <cassert>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

#include "firmware_extracted.h"

void reset() {
  clearPendingJob();
  clearJob(activeJob);
  clearTypeTransferLocked();
  hasActiveJob = false;
  typing = false;
  abortTyping = false;
  cancelRequested = false;
  connected = true;
  authenticated = true;
  keyIntervalMs = 50;
  lastTypeRequestId = 0;
  clockMs = 0;
  keyboard.writes.clear();
  keyboard.reports.clear();
  keyboard.releases = 0;
  keyboard.failWrite = false;
  keyboard.failReport = false;
  events.clear();
  lastJson.clear();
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
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"macroCapabilities\"") != std::string::npos);
  sendCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"supportsShortcuts\":true") != std::string::npos);
  sendMacroCapabilities(UINT32_MAX);
  assert(lastJson.size() <= 480);
  assert(lastJson.find("\"A-Z\"") != std::string::npos);
  assert(lastJson.find("\"RALT\"") != std::string::npos);
}

int main() {
  testLegacyAndValidation();
  testMixedExecution();
  testAllKeys();
  testFragmentationAndLimits();
  testCancellation();
  testResponseLimits();
  std::puts("PASS: firmware parser, HID scheduling, cancellation, fragmentation and limits");
}
