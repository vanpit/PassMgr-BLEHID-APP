#pragma once

#include <cassert>
#include <cstddef>
#include <cstdint>
#include <vector>
#include <array>

constexpr int SPI3_HOST = 3, SPI_DMA_DISABLED = 0, SPI_DEVICE_HALFDUPLEX = 1;
constexpr int ESP_OK = 0, ESP_ERR_TIMEOUT = 1;
using spi_device_handle_t = void*;

struct spi_bus_config_t {
  int mosi_io_num, miso_io_num, sclk_io_num, quadwp_io_num, quadhd_io_num;
  int data4_io_num, data5_io_num, data6_io_num, data7_io_num, max_transfer_sz;
};
struct spi_device_interface_config_t {
  int clock_speed_hz, spics_io_num, queue_size, flags;
};
struct spi_transaction_t {
  size_t length;
  const void* tx_buffer;
};

namespace mock_spi {
inline unsigned initializations = 0;
inline bool failInit = false;
inline bool transferComplete = true;
inline spi_transaction_t* inFlight = nullptr;
inline std::vector<std::array<uint8_t, 12>> frames;
}

inline int spi_bus_initialize(int host, const spi_bus_config_t* bus, int dma) {
  assert(host == SPI3_HOST && dma == SPI_DMA_DISABLED);
  assert(bus->sclk_io_num == 39 && bus->mosi_io_num == 40 && bus->miso_io_num == -1);
  ++mock_spi::initializations;
  return mock_spi::failInit ? -1 : ESP_OK;
}
inline int spi_bus_add_device(int, const spi_device_interface_config_t* config, spi_device_handle_t* dev) {
  assert(config->spics_io_num == -1 && config->queue_size == 1);
  *dev = dev;
  return ESP_OK;
}
inline void spi_bus_free(int) {}
inline int spi_device_queue_trans(spi_device_handle_t, spi_transaction_t* transfer, int wait) {
  assert(wait == 0 && mock_spi::inFlight == nullptr && transfer->length == 96);
  mock_spi::inFlight = transfer;
  const auto* data = static_cast<const uint8_t*>(transfer->tx_buffer);
  std::array<uint8_t, 12> frame{};
  for (size_t i = 0; i < frame.size(); ++i) frame[i] = data[i];
  mock_spi::frames.push_back(frame);
  return ESP_OK;
}
inline int spi_device_get_trans_result(spi_device_handle_t, spi_transaction_t** transfer, int wait) {
  assert(wait == 0 && mock_spi::inFlight != nullptr);
  if (!mock_spi::transferComplete) return ESP_ERR_TIMEOUT;
  *transfer = mock_spi::inFlight;
  mock_spi::inFlight = nullptr;
  return ESP_OK;
}
