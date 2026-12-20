#pragma once

#include <cstring>
#include <string>

using esp_err_t = int;
using nvs_handle_t = int;
constexpr int ESP_OK = 0;
constexpr int ESP_FAIL = -1;
constexpr int ESP_ERR_NVS_NOT_FOUND = 1;
constexpr int ESP_ERR_NVS_INVALID_LENGTH = 2;
constexpr int ESP_ERR_NVS_TYPE_MISMATCH = 3;
constexpr int ESP_ERR_NVS_NO_FREE_PAGES = 4;
constexpr int ESP_ERR_NVS_NEW_VERSION_FOUND = 5;
constexpr int NVS_READONLY = 0;
constexpr int NVS_READWRITE = 1;

inline std::string mockNvsValue;
inline std::string mockNvsPending;
inline bool mockNvsExists = false;
inline bool mockNvsFail = false;
inline bool mockNvsCommitFail = false;
inline int mockNvsWrites = 0;
inline std::string mockNamesValue;
inline std::string mockNamesPending;
inline bool mockNamesExist = false;
inline int mockNamesWrites = 0;
inline bool mockNamesReadFail = false;
inline int mockNamesCommitFailures = 0;

inline esp_err_t nvs_open(const char* ns, int mode, nvs_handle_t* handle) {
  if (mockNvsFail) return 9;
  const bool names = strcmp(ns, "passmgr_names") == 0;
  if (names && mode == NVS_READONLY && mockNamesReadFail) return 9;
  if (mode == NVS_READONLY && !(names ? mockNamesExist : mockNvsExists))
    return ESP_ERR_NVS_NOT_FOUND;
  *handle = names ? 2 : 1;
  return ESP_OK;
}
inline esp_err_t nvs_get_blob(nvs_handle_t handle, const char*, void* value, size_t* size) {
  const bool exists = handle == 2 ? mockNamesExist : mockNvsExists;
  const std::string& data = handle == 2 ? mockNamesValue : mockNvsValue;
  if (!exists) return ESP_ERR_NVS_NOT_FOUND;
  if (*size < data.size()) return ESP_ERR_NVS_INVALID_LENGTH;
  *size = data.size();
  memcpy(value, data.data(), *size);
  return ESP_OK;
}
inline esp_err_t nvs_set_blob(nvs_handle_t handle, const char*, const void* value, size_t size) {
  if (mockNvsFail) return 9;
  if (handle == 2) {
    mockNamesPending.assign(static_cast<const char*>(value), size);
    ++mockNamesWrites;
  } else {
    mockNvsPending.assign(static_cast<const char*>(value), size);
    ++mockNvsWrites;
  }
  return ESP_OK;
}
inline esp_err_t nvs_commit(nvs_handle_t handle) {
  if (mockNvsFail || mockNvsCommitFail) return 9;
  if (handle == 2 && mockNamesCommitFailures > 0) {
    --mockNamesCommitFailures;
    return 9;
  }
  if (handle == 2) {
    mockNamesValue = mockNamesPending;
    mockNamesExist = true;
  } else {
    mockNvsValue = mockNvsPending;
    mockNvsExists = true;
  }
  return ESP_OK;
}
inline void nvs_close(nvs_handle_t) {}
