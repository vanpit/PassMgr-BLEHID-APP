#include "cdc_tx_guard.h"
#include "freertos/FreeRTOS.h"
#include "freertos/portmacro.h"
#include <atomic>

namespace {
portMUX_TYPE txFifoMux = portMUX_INITIALIZER_UNLOCKED;
std::atomic<uint32_t> txGeneration{0};
std::atomic<uint32_t> clearedGeneration{0};
}

extern "C" void passmgr_cdc_block_tx(void) {
  ++txGeneration;
}

extern "C" bool passmgr_cdc_tx_paused(void) {
  return txGeneration.load() != clearedGeneration.load();
}

extern "C" uint16_t passmgr_cdc_fifo_read(tu_fifo_t* fifo, void* buffer,
                                         uint16_t count) {
  if (!portTRY_ENTER_CRITICAL(&txFifoMux, 0)) return 0;
  // CDC 0.16.0 has no TX reader mutex; both flush callers enter here.
  const uint16_t read = passmgr_cdc_tx_paused()
                            ? 0 : tu_fifo_read_n(fifo, buffer, count);
  portEXIT_CRITICAL(&txFifoMux);
  return read;
}

extern "C" bool passmgr_cdc_fifo_clear(tu_fifo_t* fifo, bool resume) {
  const uint32_t generation = txGeneration.load();
  // Preserve TinyUSB's writer synchronization without waiting inside a critical section.
  if (!osal_mutex_lock(fifo->mutex_wr, 0)) return false;
  if (!portTRY_ENTER_CRITICAL(&txFifoMux, 0)) {
    osal_mutex_unlock(fifo->mutex_wr);
    return false;
  }
  fifo->rd_idx = 0;
  fifo->wr_idx = 0;
  if (resume) clearedGeneration.store(generation);
  portEXIT_CRITICAL(&txFifoMux);
  osal_mutex_unlock(fifo->mutex_wr);
  return true;
}
