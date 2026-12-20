#pragma once

#include <ArduinoJson.h>
#include <nvs.h>
#ifdef USING_NIMBLE_ARDUINO_HEADERS
#include <nimble/nimble/host/include/host/ble_store.h>
#else
#include <host/ble_store.h>
#endif
#include <cstdio>
#include <cstring>

#if !MYNEWT_VAL(BLE_HOST_BASED_PRIVACY)
extern "C" int ble_hs_pvcy_remove_entry(uint8_t addr_type, const uint8_t* addr);
#endif

namespace bond_management {

constexpr size_t kMaxNameBytes = 24;
constexpr size_t kMetadataBytes = 512;
constexpr uint16_t kMinMtu = 300;
constexpr uint32_t kDisconnectGraceMs = 300;

struct Snapshot {
  ble_addr_t addresses[CONFIG_BT_NIMBLE_MAX_BONDS]{};
  int count = 0;
  bool read() {
    count = 0;
    return ble_store_util_bonded_peers(addresses, &count, CONFIG_BT_NIMBLE_MAX_BONDS) == 0;
  }
};

inline bool equal(const ble_addr_t& a, const ble_addr_t& b) {
  return a.type == b.type && memcmp(a.val, b.val, sizeof(a.val)) == 0;
}

inline bool erase(const ble_addr_t& address) {
#if !MYNEWT_VAL(BLE_HOST_BASED_PRIVACY)
  ble_store_key_sec key{};
  key.peer_addr = address;
  ble_store_value_sec peer{};
  const int status = ble_store_read_peer_sec(&key, &peer);
  if (status != 0 && status != BLE_HS_ENOENT) return false;
  if (status == 0 && peer.irk_present &&
      ble_hs_pvcy_remove_entry(address.type, address.val) != 0) return false;
#endif
  return ble_store_util_delete_peer(&address) == 0;
}

inline void addressText(const ble_addr_t& address, char (&text)[18]) {
  snprintf(text, sizeof(text), "%02X:%02X:%02X:%02X:%02X:%02X",
           address.val[5], address.val[4], address.val[3],
           address.val[2], address.val[1], address.val[0]);
}

inline void bondId(const ble_addr_t& address, char (&id)[22]) {
  char text[18];
  addressText(address, text);
  snprintf(id, sizeof(id), "%u:%s", static_cast<unsigned>(address.type), text);
}

inline int find(const Snapshot& snapshot, JsonString id) {
  if (id.isNull()) return -1;
  for (int i = 0; i < snapshot.count; ++i) {
    char candidate[22];
    bondId(snapshot.addresses[i], candidate);
    if (id == JsonString(candidate)) return i;
  }
  return -1;
}

inline bool validName(JsonVariantConst value) {
  if (!value.is<const char*>()) return false;
  JsonString name = value.as<JsonString>();
  if (name.isNull() || name.size() == 0 || name.size() > kMaxNameBytes) return false;
  for (size_t i = 0; i < name.size(); ++i) {
    unsigned char c = static_cast<unsigned char>(name.c_str()[i]);
    if (c < 0x20 || c > 0x7e) return false;
  }
  return true;
}

class Metadata {
 public:
  bool load() {
    data_.clear();
    nvs_handle_t handle;
    esp_err_t error = nvs_open("passmgr_names", NVS_READONLY, &handle);
    if (error == ESP_ERR_NVS_NOT_FOUND) return true;
    if (error != ESP_OK) return false;
    char buffer[kMetadataBytes];
    size_t size = sizeof(buffer);
    error = nvs_get_blob(handle, "names", buffer, &size);
    nvs_close(handle);
    if (error == ESP_ERR_NVS_NOT_FOUND) return true;
    if (error != ESP_OK || size == 0 || size > sizeof(buffer) ||
        deserializeJson(data_, buffer, size) || !data_.is<JsonObject>()) return false;
    return true;
  }

  bool reconcile(const Snapshot& snapshot) {
    JsonDocument filtered;
    JsonObject result = filtered.to<JsonObject>();
    size_t kept = 0;
    for (int i = 0; i < snapshot.count; ++i) {
      char id[22];
      bondId(snapshot.addresses[i], id);
      JsonVariantConst value = data_[id];
      if (!value.isUnbound()) {
        if (!validName(value)) return false;
        result[id] = value;
        ++kept;
      }
    }
    if (data_.as<JsonObjectConst>().size() == kept) return true;
    if (!persist(filtered)) return false;
    data_.clear();
    data_.set(filtered);
    return !data_.overflowed();
  }

  bool remove(const ble_addr_t& address) {
    char id[22];
    bondId(address, id);
    if (data_[id].isUnbound()) return true;
    data_.remove(id);
    return persist(data_);
  }

  bool set(const ble_addr_t& address, JsonVariantConst name) {
    char id[22];
    bondId(address, id);
    if (name.isNull()) {
      return remove(address);
    }
    if (!validName(name)) return false;
    if (data_[id].as<JsonString>() == name.as<JsonString>()) return true;
    data_[id] = name;
    return !data_.overflowed() && persist(data_);
  }

  JsonVariantConst name(const ble_addr_t& address) const {
    char id[22];
    bondId(address, id);
    return data_[id];
  }

 private:
  bool persist(JsonDocument& data) {
    char buffer[kMetadataBytes];
    const size_t size = serializeJson(data, buffer, sizeof(buffer));
    if (data.overflowed() || size == 0 || size >= sizeof(buffer)) return false;
    nvs_handle_t handle;
    if (nvs_open("passmgr_names", NVS_READWRITE, &handle) != ESP_OK) return false;
    esp_err_t error = nvs_set_blob(handle, "names", buffer, size);
    if (error == ESP_OK) error = nvs_commit(handle);
    nvs_close(handle);
    return error == ESP_OK;
  }
  JsonDocument data_;
};

}  // namespace bond_management
