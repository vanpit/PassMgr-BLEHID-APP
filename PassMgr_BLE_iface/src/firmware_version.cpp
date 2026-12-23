#include "esp_app_desc.h"
#include "esp_idf_version.h"
#include "firmware_version.h"
#include "sdkconfig.h"

#define STRINGIFY_VERSION_PART(value) #value
#define VERSION_PART(value) STRINGIFY_VERSION_PART(value)

// Override Arduino's weak, precompiled descriptor. esptool supplies the ELF SHA.
extern "C" const esp_app_desc_t esp_app_desc __attribute__((section(".rodata_desc"))) = {
    .magic_word = ESP_APP_DESC_MAGIC_WORD,
#ifdef CONFIG_BOOTLOADER_APP_SECURE_VERSION
    .secure_version = CONFIG_BOOTLOADER_APP_SECURE_VERSION,
#endif
    .version = PASSMGR_FIRMWARE_VERSION,
    .project_name = "PassMgr_BLE_iface",
#ifdef CONFIG_APP_COMPILE_TIME_DATE
    .time = __TIME__,
    .date = __DATE__,
#endif
    .idf_ver = "v" VERSION_PART(ESP_IDF_VERSION_MAJOR) "." VERSION_PART(ESP_IDF_VERSION_MINOR)
               "." VERSION_PART(ESP_IDF_VERSION_PATCH),
    .min_efuse_blk_rev_full = CONFIG_ESP_EFUSE_BLOCK_REV_MIN_FULL,
    .max_efuse_blk_rev_full = CONFIG_ESP_EFUSE_BLOCK_REV_MAX_FULL,
    .mmu_page_size = 31 - __builtin_clz(CONFIG_MMU_PAGE_SIZE),
    .spi_flash_mode = CONFIG_ESPTOOLPY_FLASHMODE_VAL,
};
