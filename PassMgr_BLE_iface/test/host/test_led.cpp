#include "led_status.h"
#include "driver/spi_master.h"
#include <cstdio>
#include <cstring>

using namespace led_status;

void testPriorities() {
  // Exhaust the six inputs and the three override/enable flags.
  for (unsigned bits = 0; bits < 512; ++bits) {
    const auto set = [bits](unsigned bit) { return (bits & (1u << bit)) != 0; };
    const Activity input{set(0), set(1), set(2), set(3), set(4), set(5)};
    const bool enabled = set(6), identifying = set(7), error = set(8);
    const std::pair<bool, Mode> priorities[] = {
        {identifying, Mode::Identify}, {!enabled, Mode::Off}, {error, Mode::Error},
        {set(1), Mode::Pairing}, {set(2) && (set(3) || set(5)), Mode::AiTransfer},
        {set(2), Mode::AiWaiting}, {set(4) && set(3), Mode::ReturnTyping},
        {set(3), Mode::Typing}, {set(4), Mode::ReturnWaiting}, {set(0), Mode::Connected},
        {true, Mode::Disconnected}};
    for (const auto& priority : priorities) {
      if (!priority.first) continue;
      assert(select(input, enabled, identifying, error) == priority.second);
      break;
    }
  }
}

void testTiming() {
  constexpr Color off{}, blue{0, 0, 255}, green{0, 255, 0}, cyan{0, 255, 255}, red{255, 0, 0};
  Pattern pattern;
  Activity state{};
  assert(pattern.update(0, state, true) == blue);
  assert(pattern.update(59, state, true) == blue);
  assert(pattern.update(60, state, true) == off);
  assert(pattern.update(4999, state, true) == off);
  assert(pattern.update(5000, state, true) == blue);
  state.connected = true;
  assert(pattern.update(5001, state, true) == green);
  state.aiShell = true;
  assert(pattern.update(5100, state, true) == cyan);
  assert(pattern.update(5160, state, true) == off);
  assert(pattern.update(5309, state, true) == off);
  assert(pattern.update(5310, state, true) == cyan);
  assert(pattern.update(5370, state, true) == off);
  assert(pattern.update(8100, state, true) == cyan);
  state.receiving = true;
  assert(pattern.update(9000, state, true) == cyan);
  assert(pattern.update(20000, state, true) == cyan);
  pattern.error();
  for (uint32_t t = 0; t < 500; ++t)
    assert(pattern.update(20100 + t, state, true) == (t % 200 < 100 ? red : off));
  assert(pattern.update(20600, state, true) == cyan);
  pattern.identify(UINT32_MAX - 100);
  assert(pattern.update(UINT32_MAX - 100, state, false) == cyan);
  assert(pattern.update(UINT32_MAX, state, false) == off);
  assert(pattern.update(99, state, false) == cyan);
  assert(pattern.update(9899, state, false) == off);
  assert(!pattern.identifying());
  for (const Mode mode : {Mode::Pairing, Mode::ReturnWaiting, Mode::Connected, Mode::Disconnected}) {
    const uint32_t pulse = mode == Mode::Pairing ? 125 : 60;
    const uint32_t period = mode == Mode::Pairing ? 500 : 5000;
    assert(!(colorAt(mode, pulse - 1) == off));
    assert(colorAt(mode, pulse) == off);
    assert(colorAt(mode, period - 1) == off);
    assert(!(colorAt(mode, period) == off));
  }
}

void testDriver(bool fail) {
  Activity input{};
  for (uint32_t now = 0; now < 10000; ++now) service(now, 10, input);
  assert(mock_spi::initializations == 0 && mock_spi::frames.empty());
  mock_spi::failInit = fail;
  service(10000, 10 | kConfirmed | kEnabled, input);
  assert(mock_spi::initializations == 1);
  if (fail) {
    assert(!available() && mock_spi::frames.empty());
    service(10001, 10 | kConfirmed | kEnabled, input);
    assert(mock_spi::initializations == 1);
    return;
  }
  assert(available());
  assert((mock_spi::frames.back() == std::array<uint8_t, 12>{0,0,0,0,255,26,0,0,255,255,255,255}));
  mock_spi::transferComplete = false;
  input.typing = true;
  service(10001, 10 | kConfirmed | kEnabled, input);
  assert(mock_spi::frames.size() == 1);
  mock_spi::transferComplete = true;
  service(10002, 10 | kConfirmed | kEnabled, input);
  assert(mock_spi::frames.size() == 2 && mock_spi::frames.back()[7] == 26);
  service(10003, 10 | kConfirmed, input);
  service(10004, 10 | kConfirmed, input);
  assert(mock_spi::frames.size() == 3 && mock_spi::frames.back()[5] == 0);
  identify();
  service(10005, 10 | kConfirmed, input);
  assert(mock_spi::frames.size() == 4 && mock_spi::frames.back()[5] == 26);
  service(20005, 10 | kConfirmed, input);
  service(20006, 10 | kConfirmed, input);
  assert(mock_spi::frames.size() == 5 && mock_spi::frames.back()[5] == 0);
}

int main(int argc, char** argv) {
  testPriorities();
  testTiming();
  testDriver(argc > 1 && std::strcmp(argv[1], "fail") == 0);
  std::puts("PASS: LED priorities, timing and nonblocking SPI");
}
