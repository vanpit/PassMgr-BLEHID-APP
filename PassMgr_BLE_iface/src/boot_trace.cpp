#include "boot_trace.h"

#ifdef PASSMGR_BOOT_TRACE
#include "esp_private/usb_phy.h"
#include "esp_rom_sys.h"
#include "esp_system.h"
#include "hal/uart_ll.h"
#include "soc/uart_struct.h"

#include <algorithm>
#include <cstdio>

extern "C" {
const char* volatile passmgr_boot_trace_stage = nullptr;
volatile int passmgr_boot_trace_result = 0;
void __real_app_main();
esp_err_t __real_usb_new_phy(const usb_phy_config_t* config, usb_phy_handle_t* handle);
}

void bootTrace(const char* stage, int result) {
  passmgr_boot_trace_result = result;
  passmgr_boot_trace_stage = stage;

  // The SDK already configures UART0 at 115200 baud. Do not initialize a new
  // UART driver, reconfigure any pins, or depend on the USB controller.
  char line[96];
  const int length = std::snprintf(line, sizeof(line), "YOLO11 %s rc=%d\r\n", stage, result);
  if (length <= 0 || length >= sizeof(line)) return;

  const auto* bytes = reinterpret_cast<const uint8_t*>(line);
  uint32_t remaining = static_cast<uint32_t>(length);
  // Allow the FIFO to drain, but never block boot if UART0 is unavailable.
  for (unsigned attempt = 0; remaining && attempt < 100; ++attempt) {
    const uint32_t count = std::min(remaining, uart_ll_get_txfifo_len(&UART0));
    if (count) {
      uart_ll_write_txfifo(&UART0, bytes, count);
      bytes += count;
      remaining -= count;
    }
    if (remaining) esp_rom_delay_us(100);
  }
}

extern "C" void __wrap_app_main() {
  bootTrace("app_main.enter reset_reason", esp_reset_reason());
  __real_app_main();
}

extern "C" esp_err_t __wrap_usb_new_phy(const usb_phy_config_t* config, usb_phy_handle_t* handle) {
  const bool devicePhy = config && config->controller == USB_PHY_CTRL_OTG &&
                         config->otg_mode == USB_OTG_MODE_DEVICE;
  if (devicePhy) bootTrace("usb.phy.before");
  const esp_err_t result = __real_usb_new_phy(config, handle);
  if (devicePhy) bootTrace("usb.phy.after", result);
  return result;
}
#endif
