#pragma once

#ifdef PASSMGR_BOOT_TRACE
void bootTrace(const char* stage, int result = 0);
#else
inline void bootTrace(const char*, int = 0) {}
#endif
