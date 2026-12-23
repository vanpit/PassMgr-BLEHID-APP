#include "esp32-hal-tinyusb.h"
#include "tusb.h"
#include "boot_trace.h"

#include <cstddef>

namespace {
tinyusb_descriptor_cb_t loadHidDescriptor = nullptr;
tinyusb_descriptor_cb_t loadCdcDescriptor = nullptr;

uint16_t loadReportOnlyHidDescriptor(uint8_t* destination, uint8_t* interfaceNumber) {
  bootTrace("usb.hid.descriptor.before");
  const uint16_t length = loadHidDescriptor(destination, interfaceNumber);
  if (length != TUD_HID_INOUT_DESC_LEN || destination[1] != TUSB_DESC_INTERFACE) {
    bootTrace("usb.hid.descriptor.after", 0);
    return 0;
  }

  // Arduino 4 advertises a boot keyboard. Keep the 2.0.17 report-only HID
  // descriptor while letting Arduino reserve and fill the same endpoints.
  destination[offsetof(tusb_desc_interface_t, bInterfaceSubClass)] = 0;
  destination[offsetof(tusb_desc_interface_t, bInterfaceProtocol)] = HID_ITF_PROTOCOL_NONE;
  bootTrace("usb.hid.descriptor.after", length);
  return length;
}

uint16_t loadLegacyCdcDescriptor(uint8_t* destination, uint8_t* interfaceNumber) {
  bootTrace("usb.cdc.descriptor.before");
  const uint16_t length = loadCdcDescriptor(destination, interfaceNumber);
  if (length != TUD_CDC_DESC_LEN) {
    bootTrace("usb.cdc.descriptor.after", 0);
    return 0;
  }

  // IAD, communication interface, CDC header and call-management descriptor.
  constexpr size_t acm = 8 + 9 + 5 + 5;
  constexpr size_t notificationEndpoint = acm + 4 + 5;
  if (destination[acm + 2] != CDC_FUNC_DESC_ABSTRACT_CONTROL_MANAGEMENT ||
      destination[notificationEndpoint + 1] != TUSB_DESC_ENDPOINT) {
    bootTrace("usb.cdc.descriptor.after", 0);
    return 0;
  }

  // Preserve the advertised ACM capabilities and interrupt polling interval.
  destination[acm + 3] = 2;
  destination[notificationEndpoint + offsetof(tusb_desc_endpoint_t, bInterval)] = 16;
  bootTrace("usb.cdc.descriptor.after", length);
  return length;
}
}

extern "C" esp_err_t __real_tinyusb_enable_interface(tinyusb_interface_t interface,
                                                    uint16_t length, tinyusb_descriptor_cb_t loader);

extern "C" esp_err_t __wrap_tinyusb_enable_interface(tinyusb_interface_t interface,
                                                    uint16_t length, tinyusb_descriptor_cb_t loader) {
  if (interface == USB_INTERFACE_CDC) {
    loadCdcDescriptor = loader;
    loader = loadLegacyCdcDescriptor;
  }
  bootTrace("usb.interface.register.before", interface);
  const esp_err_t result = __real_tinyusb_enable_interface(interface, length, loader);
  bootTrace("usb.interface.register.after", result);
  return result;
}

extern "C" esp_err_t __real_tinyusb_enable_interface2(tinyusb_interface_t interface,
                                                     uint16_t length, tinyusb_descriptor_cb_t loader,
                                                     bool reserveEndpoints);

extern "C" esp_err_t __wrap_tinyusb_enable_interface2(tinyusb_interface_t interface,
                                                     uint16_t length, tinyusb_descriptor_cb_t loader,
                                                     bool reserveEndpoints) {
  if (interface == USB_INTERFACE_HID && reserveEndpoints) {
    loadHidDescriptor = loader;
    loader = loadReportOnlyHidDescriptor;
  }
  bootTrace("usb.interface2.register.before", interface);
  const esp_err_t result = __real_tinyusb_enable_interface2(interface, length, loader, reserveEndpoints);
  bootTrace("usb.interface2.register.after", result);
  return result;
}
