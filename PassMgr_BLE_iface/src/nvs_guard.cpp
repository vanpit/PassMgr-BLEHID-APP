#include <esp_log.h>
#include <nvs_flash.h>

extern "C" esp_err_t __real_nvs_flash_init();

extern "C" esp_err_t __wrap_nvs_flash_init() {
  const esp_err_t error = __real_nvs_flash_init();
  if (error == ESP_ERR_NVS_NO_FREE_PAGES || error == ESP_ERR_NVS_NEW_VERSION_FOUND) {
    ESP_EARLY_LOGE("PassMgr", "NVS initialization failed (%d); preserving stored data", error);
    return ESP_FAIL;
  }
  return error;
}
