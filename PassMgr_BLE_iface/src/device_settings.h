#pragma once

#include <ArduinoJson.h>
#include <nvs.h>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include "led_status.h"

namespace device_settings {

constexpr uint16_t kSchemaVersion = 1;
constexpr size_t kMaxUsbStringBytes = 64;
constexpr size_t kMaxStoredBytes = 512;
constexpr uint16_t kMinSettingsMtu = 483;

struct Settings {
  uint16_t usbVid;
  uint16_t usbPid;
  char usbManufacturer[kMaxUsbStringBytes + 1];
  char usbProduct[kMaxUsbStringBytes + 1];
  bool remoteBootloaderEnabled;
  bool pairingLocked;
  bool cdcDiagnosticsEnabled;
  bool ledEnabled;
  uint8_t ledBrightness;
  bool ledConfirmed;
};

constexpr Settings kDefaults = {
    0x303A, 0x1001, "Espressif Systems",
    "LilyGo T-Dongle S3 (16 MB QD, No PSRAM)", true, false, false,
    false, led_status::kDefaultBrightness, false};

enum class FieldType : uint8_t { UsbId, UsbString, Boolean, Percent };
struct Field {
  const char* name;
  const char* group;
  FieldType type;
  size_t offset;
  bool requiresRestart;
};

constexpr Field kFields[] = {
    {"usbVid", "usb", FieldType::UsbId, offsetof(Settings, usbVid), true},
    {"usbPid", "usb", FieldType::UsbId, offsetof(Settings, usbPid), true},
    {"usbManufacturer", "usb", FieldType::UsbString, offsetof(Settings, usbManufacturer), true},
    {"usbProduct", "usb", FieldType::UsbString, offsetof(Settings, usbProduct), true},
    {"remoteBootloaderEnabled", "bootloader", FieldType::Boolean,
     offsetof(Settings, remoteBootloaderEnabled), false},
    {"pairingLocked", "pairing", FieldType::Boolean,
     offsetof(Settings, pairingLocked), false},
    {"cdcDiagnosticsEnabled", "pairing", FieldType::Boolean,
     offsetof(Settings, cdcDiagnosticsEnabled), false},
    {"ledEnabled", "led", FieldType::Boolean, offsetof(Settings, ledEnabled), false},
    {"ledBrightness", "led", FieldType::Percent, offsetof(Settings, ledBrightness), false},
    {"ledConfirmed", "hardware", FieldType::Boolean, offsetof(Settings, ledConfirmed), false},
};

inline void* address(Settings& settings, const Field& field) {
  return reinterpret_cast<uint8_t*>(&settings) + field.offset;
}

inline const void* address(const Settings& settings, const Field& field) {
  return reinterpret_cast<const uint8_t*>(&settings) + field.offset;
}

inline bool assign(Settings& settings, const Field& field, JsonVariantConst value) {
  if (field.type == FieldType::Percent) {
    if (!value.is<uint8_t>()) return false;
    const uint8_t percent = value.as<uint8_t>();
    if (percent < 1 || percent > 100) return false;
    *static_cast<uint8_t*>(address(settings, field)) = percent;
    return true;
  }
  if (field.type == FieldType::Boolean) {
    if (!value.is<bool>()) return false;
    *static_cast<bool*>(address(settings, field)) = value.as<bool>();
    return true;
  }
  if (field.type == FieldType::UsbId) {
    if (!value.is<uint16_t>()) return false;
    const uint16_t id = value.as<uint16_t>();
    if (id == 0 || id == UINT16_MAX) return false;
    *static_cast<uint16_t*>(address(settings, field)) = id;
    return true;
  }
  if (!value.is<const char*>()) return false;
  const JsonString text = value.as<JsonString>();
  if (text.isNull() || text.size() == 0 || text.size() > kMaxUsbStringBytes) return false;
  for (size_t i = 0; i < text.size(); ++i) {
    const unsigned char c = static_cast<unsigned char>(text.c_str()[i]);
    if (c < 0x20 || c > 0x7e) return false;
  }
  char* destination = static_cast<char*>(address(settings, field));
  memcpy(destination, text.c_str(), text.size());
  destination[text.size()] = '\0';
  return true;
}

inline bool equal(const Settings& a, const Settings& b, bool restartOnly = false) {
  for (const Field& field : kFields) {
    if (restartOnly && !field.requiresRestart) continue;
    if (field.type == FieldType::UsbId) {
      if (*static_cast<const uint16_t*>(address(a, field)) !=
          *static_cast<const uint16_t*>(address(b, field))) return false;
    } else if (field.type == FieldType::Percent) {
      if (*static_cast<const uint8_t*>(address(a, field)) !=
          *static_cast<const uint8_t*>(address(b, field))) return false;
    } else if (field.type == FieldType::Boolean) {
      if (*static_cast<const bool*>(address(a, field)) !=
          *static_cast<const bool*>(address(b, field))) return false;
    } else if (strcmp(static_cast<const char*>(address(a, field)),
                      static_cast<const char*>(address(b, field))) != 0) {
      return false;
    }
  }
  return true;
}

inline void encode(JsonObject object, const Settings& settings, const char* group = nullptr) {
  for (const Field& field : kFields) {
    if (group != nullptr && strcmp(group, field.group) != 0) continue;
    if (field.type == FieldType::UsbId) {
      object[field.name] = *static_cast<const uint16_t*>(address(settings, field));
    } else if (field.type == FieldType::Percent) {
      object[field.name] = *static_cast<const uint8_t*>(address(settings, field));
    } else if (field.type == FieldType::Boolean) {
      object[field.name] = *static_cast<const bool*>(address(settings, field));
    } else {
      object[field.name] = static_cast<const char*>(address(settings, field));
    }
  }
}

inline bool update(Settings& settings, JsonObjectConst values, bool rejectUnknown,
                   const char* group = nullptr) {
  if (values.isNull()) return false;
  for (JsonPairConst pair : values) {
    const Field* found = nullptr;
    for (const Field& field : kFields) {
      if (pair.key() == field.name &&
          (group == nullptr || strcmp(group, field.group) == 0)) {
        found = &field;
        break;
      }
    }
    if (found == nullptr) {
      if (rejectUnknown) return false;
    } else if (!assign(settings, *found, pair.value())) {
      return false;
    }
  }
  return true;
}

class Store {
 public:
  void load() {
    current_ = kDefaults;
    applied_ = kDefaults;
    remoteBootloaderEnabled_.store(kDefaults.remoteBootloaderEnabled);
    pairingLocked_.store(kDefaults.pairingLocked);
    cdcDiagnosticsEnabled_.store(kDefaults.cdcDiagnosticsEnabled);
    publishLed(kDefaults);
    writable_ = true;
    repair_ = false;
    future_ = false;
    nvs_handle_t handle;
    esp_err_t error = nvs_open("passmgr_cfg", NVS_READONLY, &handle);
    if (error == ESP_ERR_NVS_NOT_FOUND) return;
    if (error != ESP_OK) {
      writable_ = false;
      return;
    }
    char buffer[kMaxStoredBytes];
    size_t size = sizeof(buffer);
    error = nvs_get_blob(handle, "settings", buffer, &size);
    nvs_close(handle);
    if (error == ESP_ERR_NVS_NOT_FOUND) return;
    if (error != ESP_OK && error != ESP_ERR_NVS_INVALID_LENGTH &&
        error != ESP_ERR_NVS_TYPE_MISMATCH) {
      writable_ = false;
      return;
    }
    if (error != ESP_OK || size == 0 || size > sizeof(buffer)) {
      repair_ = true;
      return;
    }
    JsonDocument document;
    if (deserializeJson(document, buffer, size) ||
        !document["schema"].is<uint16_t>()) {
      repair_ = true;
      return;
    }
    const uint16_t schema = document["schema"].as<uint16_t>();
    if (schema > kSchemaVersion) {
      writable_ = false;
      future_ = true;
      return;
    }
    Settings candidate = kDefaults;
    if (schema == 0 || !update(candidate, document["values"].as<JsonObjectConst>(), false)) {
      repair_ = true;
      return;
    }
    current_ = candidate;
    applied_ = candidate;
    remoteBootloaderEnabled_.store(candidate.remoteBootloaderEnabled);
    pairingLocked_.store(candidate.pairingLocked);
    cdcDiagnosticsEnabled_.store(candidate.cdcDiagnosticsEnabled);
    publishLed(candidate);
  }

  bool save(const Settings& candidate) {
    if (!writable_) return false;
    if (!repair_ && equal(candidate, current_)) return true;
    JsonDocument document;
    document["schema"] = kSchemaVersion;
    encode(document["values"].to<JsonObject>(), candidate);
    char buffer[kMaxStoredBytes];
    const size_t size = serializeJson(document, buffer, sizeof(buffer));
    if (document.overflowed() || size == 0 || size >= sizeof(buffer)) return false;
    nvs_handle_t handle;
    if (nvs_open("passmgr_cfg", NVS_READWRITE, &handle) != ESP_OK) return false;
    esp_err_t error = nvs_set_blob(handle, "settings", buffer, size);
    if (error == ESP_OK) error = nvs_commit(handle);
    nvs_close(handle);
    if (error != ESP_OK) return false;
    current_ = candidate;
    remoteBootloaderEnabled_.store(candidate.remoteBootloaderEnabled);
    pairingLocked_.store(candidate.pairingLocked);
    cdcDiagnosticsEnabled_.store(candidate.cdcDiagnosticsEnabled);
    publishLed(candidate);
    repair_ = false;
    return true;
  }

  bool reset() {
    if (!writable_ && !future_) return false;
    if (future_) {
      writable_ = true;
      repair_ = true;
      if (!save(kDefaults)) {
        writable_ = false;
        return false;
      }
      future_ = false;
      return true;
    }
    return save(kDefaults);
  }

  const Settings& current() const { return current_; }
  bool restartRequired() const { return !equal(current_, applied_, true); }
  bool writable() const { return writable_; }
  bool needsRepair() const { return repair_; }
  bool remoteBootloaderEnabled() const { return remoteBootloaderEnabled_.load(); }
  bool pairingLocked() const { return pairingLocked_.load(); }
  bool cdcDiagnosticsEnabled() const { return cdcDiagnosticsEnabled_.load(); }
  uint16_t led() const { return led_.load(std::memory_order_relaxed); }

 private:
  void publishLed(const Settings& settings) {
    led_.store(settings.ledBrightness |
                   (settings.ledConfirmed ? led_status::kConfirmed : 0) |
                   (settings.ledConfirmed && settings.ledEnabled ? led_status::kEnabled : 0),
               std::memory_order_relaxed);
  }

  Settings current_ = kDefaults;
  Settings applied_ = kDefaults;
  std::atomic<bool> remoteBootloaderEnabled_{kDefaults.remoteBootloaderEnabled};
  std::atomic<bool> pairingLocked_{kDefaults.pairingLocked};
  std::atomic<bool> cdcDiagnosticsEnabled_{kDefaults.cdcDiagnosticsEnabled};
  std::atomic<uint16_t> led_{led_status::kDefaultBrightness};
  bool writable_ = true;
  bool repair_ = false;
  bool future_ = false;
};

}  // namespace device_settings
