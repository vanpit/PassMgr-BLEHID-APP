#include "led_status.h"

#include <atomic>
#include <driver/spi_master.h>

namespace led_status {
namespace {

// The LCD owns SPI2 (FSPI). Use the other general-purpose SPI controller.
constexpr auto kHost = SPI3_HOST;
constexpr int kClock = 39;
constexpr int kData = 40;
std::atomic<bool> failed{false}, identifyRequested{false}, errorRequested{false};

class LedStatusController {
 public:
  void service(uint32_t now, uint16_t settings, const Activity& state) {
    if (failed.load(std::memory_order_relaxed)) return;
    const bool confirmed = settings & kConfirmed;
    if (!confirmed && device_ == nullptr) return;
    const bool enabled = settings & kEnabled;
    if (!confirmed && pattern_.identifying()) pattern_ = {};
    if (identifyRequested.load(std::memory_order_relaxed) &&
        identifyRequested.exchange(false, std::memory_order_relaxed) && confirmed) {
      pattern_.identify(now);
    }
    if (errorRequested.load(std::memory_order_relaxed) &&
        errorRequested.exchange(false, std::memory_order_relaxed) && enabled) pattern_.error();
    if (!enabled && !pattern_.identifying() && !pending_ && sent_ == Color{}) {
      if (wasEnabled_) pattern_ = {};
      wasEnabled_ = false;
      return;
    }
    wasEnabled_ = enabled;

    Color color = confirmed ? pattern_.update(now, state, enabled) : Color{};
    const auto brightness = static_cast<uint8_t>(settings);
    color.red = scale(color.red, brightness);
    color.green = scale(color.green, brightness);
    color.blue = scale(color.blue, brightness);

    if (pending_) {
      spi_transaction_t* completed = nullptr;
      const auto result = spi_device_get_trans_result(device_, &completed, 0);
      if (result == ESP_ERR_TIMEOUT) {
        if (now - queuedAt_ >= 50) fail();
        return;
      }
      pending_ = false;
      if (result != ESP_OK) { fail(); return; }
    }
    if (color == sent_ && (device_ != nullptr || !enabled)) return;
    if (device_ == nullptr && !initialize()) { fail(); return; }

    // APA102: 32 zero start bits, global brightness + BGR, then end clocks.
    frame_[4] = 0xff;
    frame_[5] = color.blue;
    frame_[6] = color.green;
    frame_[7] = color.red;
    transaction_.length = sizeof(frame_) * 8;
    transaction_.tx_buffer = frame_;
    if (spi_device_queue_trans(device_, &transaction_, 0) != ESP_OK) { fail(); return; }
    sent_ = color;
    queuedAt_ = now;
    pending_ = true;
  }

 private:
  static uint8_t scale(uint8_t channel, uint8_t brightness) {
    return (static_cast<unsigned>(channel) * brightness + 50) / 100;
  }

  bool initialize() {
    spi_bus_config_t bus{};
    bus.mosi_io_num = kData;
    bus.miso_io_num = -1;
    bus.sclk_io_num = kClock;
    bus.quadwp_io_num = -1;
    bus.quadhd_io_num = -1;
    bus.data4_io_num = -1;
    bus.data5_io_num = -1;
    bus.data6_io_num = -1;
    bus.data7_io_num = -1;
    bus.max_transfer_sz = sizeof(frame_);
    if (spi_bus_initialize(kHost, &bus, SPI_DMA_DISABLED) != ESP_OK) return false;
    spi_device_interface_config_t config{};
    config.clock_speed_hz = 1000000;
    config.spics_io_num = -1;
    config.queue_size = 1;
    config.flags = SPI_DEVICE_HALFDUPLEX;
    if (spi_bus_add_device(kHost, &config, &device_) == ESP_OK) return true;
    spi_bus_free(kHost);
    return false;
  }

  void fail() { failed.store(true, std::memory_order_relaxed); }

  Pattern pattern_{};
  Color sent_{};
  spi_device_handle_t device_ = nullptr;
  spi_transaction_t transaction_{};
  uint8_t frame_[12]{0, 0, 0, 0, 0xff, 0, 0, 0, 0xff, 0xff, 0xff, 0xff};
  uint32_t queuedAt_ = 0;
  bool pending_ = false;
  bool wasEnabled_ = false;
};

LedStatusController controller;
}  // namespace

void service(uint32_t now, uint16_t settings, const Activity& state) {
  controller.service(now, settings, state);
}
bool available() { return !failed.load(std::memory_order_relaxed); }
void identify() { identifyRequested.store(true, std::memory_order_relaxed); }
void communicationError() { errorRequested.store(true, std::memory_order_relaxed); }

}  // namespace led_status
