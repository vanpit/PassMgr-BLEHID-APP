#pragma once

#include "common/tusb_fifo.h"

#ifdef __cplusplus
extern "C" {
#endif

void passmgr_cdc_block_tx(void);
bool passmgr_cdc_tx_paused(void);
uint16_t passmgr_cdc_fifo_read(tu_fifo_t* fifo, void* buffer, uint16_t count);
bool passmgr_cdc_fifo_clear(tu_fifo_t* fifo, bool resume);
void passmgr_cdc_session_ended(void);

#ifdef __cplusplus
}
#endif
