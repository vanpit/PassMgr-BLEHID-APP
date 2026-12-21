#include <atomic>
#include <cassert>
#include <cstdint>
#include <cstdio>
#include <mutex>
#include <thread>

using portMUX_TYPE = std::mutex;
#define portMUX_INITIALIZER_UNLOCKED {}
#define portTRY_ENTER_CRITICAL(mux, timeout) ((void)(timeout), (mux)->try_lock())
#define portEXIT_CRITICAL(mux) (mux)->unlock()
struct tu_fifo_t {
  std::mutex* mutex_wr;
  uint16_t rd_idx, wr_idx;
};
extern "C" void passmgr_cdc_block_tx(void);
bool interruptClear = false;
bool osal_mutex_lock(std::mutex* mutex, int timeout) {
  assert(timeout == 0);
  const bool locked = mutex->try_lock();
  if (locked && interruptClear) {
    interruptClear = false;
    passmgr_cdc_block_tx();
  }
  return locked;
}
void osal_mutex_unlock(std::mutex* mutex) { mutex->unlock(); }
std::atomic<bool> readerEntered{false}, releaseReader{false};
uint16_t tu_fifo_read_n(tu_fifo_t* fifo, void*, uint16_t count) {
  readerEntered = true;
  while (!releaseReader.load()) std::this_thread::yield();
  fifo->rd_idx += count;
  return count;
}
extern "C" bool passmgr_cdc_tx_paused(void);
#include "guard_extracted.h"

int main() {
  std::mutex writer;
  tu_fifo_t fifo{&writer, 0, 8};
  uint8_t bytes[8]{};
  std::thread reader([&] { assert(passmgr_cdc_fifo_read(&fifo, bytes, 4) == 4); });
  while (!readerEntered.load()) std::this_thread::yield();
  passmgr_cdc_block_tx();
  assert(!passmgr_cdc_fifo_clear(&fifo, true));
  assert(fifo.wr_idx == 8 && passmgr_cdc_tx_paused());
  releaseReader = true;
  reader.join();
  assert(fifo.rd_idx == 4);
  assert(passmgr_cdc_fifo_read(&fifo, bytes, 4) == 0);
  writer.lock();
  std::thread clearer([&] { assert(!passmgr_cdc_fifo_clear(&fifo, true)); });
  clearer.join();
  writer.unlock();
  assert(passmgr_cdc_fifo_clear(&fifo, true));
  assert(fifo.rd_idx == 0 && fifo.wr_idx == 0 && !passmgr_cdc_tx_paused());
  fifo.wr_idx = 2;
  passmgr_cdc_block_tx();
  assert(passmgr_cdc_fifo_clear(&fifo, false) && passmgr_cdc_tx_paused());
  assert(passmgr_cdc_fifo_clear(&fifo, true) && !passmgr_cdc_tx_paused());
  assert(passmgr_cdc_fifo_read(&fifo, bytes, 2) == 2);
  passmgr_cdc_block_tx();
  interruptClear = true;
  assert(passmgr_cdc_fifo_clear(&fifo, true) && passmgr_cdc_tx_paused());
  assert(passmgr_cdc_fifo_clear(&fifo, true) && !passmgr_cdc_tx_paused());
  std::puts("PASS: CDC guard exclusion, zero-wait retry and generation barrier (mock FIFO)");
}
