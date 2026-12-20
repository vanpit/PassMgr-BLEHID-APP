#pragma once
#include <cstdint>
#include <cstring>
#include <vector>
#include <algorithm>

#define CONFIG_BT_NIMBLE_MAX_BONDS 3
#define MYNEWT_VAL(name) 0
constexpr int BLE_HS_ENOENT = 2;
struct ble_addr_t {
  uint8_t type;
  uint8_t val[6];
};
inline std::vector<ble_addr_t> mockBonds;
inline std::vector<ble_addr_t> mockPersistedBonds;
inline bool mockBondReadFail = false;
inline bool mockBondDeleteFail = false;
inline bool mockPrivacyFail = false;
inline bool mockPeerHasIrk = false;
inline int mockPrivacyRemovals = 0;
struct ble_store_key_sec { ble_addr_t peer_addr{}; };
struct ble_store_value_sec { bool irk_present = false; };
inline int ble_store_read_peer_sec(const ble_store_key_sec*, ble_store_value_sec* peer) {
  peer->irk_present = mockPeerHasIrk;
  return 0;
}
extern "C" inline int ble_hs_pvcy_remove_entry(uint8_t, const uint8_t*) {
  ++mockPrivacyRemovals;
  return mockPrivacyFail ? 1 : 0;
}
inline int ble_store_util_bonded_peers(ble_addr_t* addresses, int* count, int max) {
  if (mockBondReadFail || static_cast<int>(mockBonds.size()) > max) return 1;
  *count = static_cast<int>(mockBonds.size());
  std::copy(mockBonds.begin(), mockBonds.end(), addresses);
  return 0;
}
inline int ble_store_util_delete_peer(const ble_addr_t* address) {
  if (mockBondDeleteFail) return 1;
  auto same = [&](const ble_addr_t& value) {
    return value.type == address->type && memcmp(value.val, address->val, 6) == 0;
  };
  auto it = std::find_if(mockBonds.begin(), mockBonds.end(), same);
  if (it == mockBonds.end()) return 1;
  mockBonds.erase(it);
  mockPersistedBonds = mockBonds;
  return 0;
}
