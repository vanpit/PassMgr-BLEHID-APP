#pragma once

#include <cstdint>

namespace led_status {

constexpr uint16_t kEnabled = 0x100;
constexpr uint16_t kConfirmed = 0x200;
constexpr uint8_t kDefaultBrightness = 10;

struct Color {
  uint8_t red, green, blue;
  constexpr bool operator==(const Color& other) const {
    return red == other.red && green == other.green && blue == other.blue;
  }
};

struct Activity {
  bool connected, pairing, aiShell, typing, returnBuffer, receiving;
};

enum class Mode : uint8_t {
  Off, Identify, Error, Pairing, AiTransfer, AiWaiting, ReturnTyping,
  Typing, ReturnWaiting, Connected, Disconnected
};

constexpr Mode select(const Activity& state, bool enabled, bool identify, bool error) {
  if (identify) return Mode::Identify;
  if (!enabled) return Mode::Off;
  if (error) return Mode::Error;
  if (state.pairing) return Mode::Pairing;
  if (state.aiShell) return state.typing || state.receiving ? Mode::AiTransfer : Mode::AiWaiting;
  if (state.typing) return state.returnBuffer ? Mode::ReturnTyping : Mode::Typing;
  if (state.returnBuffer) return Mode::ReturnWaiting;
  return state.connected ? Mode::Connected : Mode::Disconnected;
}

constexpr Color colorAt(Mode mode, uint32_t elapsed) {
  constexpr Color off{}, blue{0, 0, 255}, green{0, 255, 0}, white{255, 255, 255};
  constexpr Color purple{160, 0, 255}, cyan{0, 255, 255}, orange{255, 96, 0}, red{255, 0, 0};
  switch (mode) {
    case Mode::Off: return off;
    case Mode::Identify: return elapsed % 200 < 100 ? cyan : off;
    case Mode::Error: return elapsed < 500 && elapsed % 200 < 100 ? red : off;
    case Mode::Pairing: return elapsed % 500 < 125 ? orange : off;
    case Mode::AiTransfer: return cyan;
    case Mode::AiWaiting: {
      const auto phase = elapsed % 3000;
      return phase < 60 || (phase >= 210 && phase < 270) ? cyan : off;
    }
    case Mode::ReturnTyping: return purple;
    case Mode::Typing: return white;
    case Mode::ReturnWaiting: return elapsed % 5000 < 60 ? purple : off;
    case Mode::Connected: return elapsed % 5000 < 60 ? green : off;
    case Mode::Disconnected: return elapsed % 5000 < 60 ? blue : off;
  }
  return off;
}

// Millisecond offsets of the next visible transition; no LED timer or task
// is needed because the firmware's existing loop already services I/O.
constexpr uint32_t nextEdge(Mode mode, uint32_t elapsed) {
  switch (mode) {
    case Mode::Identify: return 100 - elapsed % 100;
    case Mode::Error: return 100 - elapsed % 100;
    case Mode::Pairing: return (elapsed % 500 < 125 ? 125 : 500) - elapsed % 500;
    case Mode::AiWaiting: {
      const auto phase = elapsed % 3000;
      return (phase < 60 ? 60 : phase < 210 ? 210 : phase < 270 ? 270 : 3000) - phase;
    }
    case Mode::ReturnWaiting:
    case Mode::Connected:
    case Mode::Disconnected: return (elapsed % 5000 < 60 ? 60 : 5000) - elapsed % 5000;
    default: return 0;
  }
}

class Pattern {
 public:
  void identify(uint32_t now) {
    identifying_ = true;
    identifiedAt_ = now;
    if (mode_ == Mode::Identify) mode_ = Mode::Off;
  }
  void error() { errorPending_ = true; }
  Color update(uint32_t now, const Activity& state, bool enabled) {
    if (identifying_ && now - identifiedAt_ >= 10000) identifying_ = false;
    if (!enabled || (mode_ == Mode::Error && now - startedAt_ >= 500)) {
      errorPending_ = false;
    }
    const Mode next = select(state, enabled, identifying_, errorPending_);
    const bool changed = next != mode_;
    if (changed) {
      mode_ = next;
      startedAt_ = now;
      remaining_ = 0;
    }
    if (changed || (remaining_ != 0 && now - sampledAt_ >= remaining_)) {
      const uint32_t elapsed = now - startedAt_;
      color_ = colorAt(mode_, elapsed);
      remaining_ = nextEdge(mode_, elapsed);
      sampledAt_ = now;
    }
    return color_;
  }
  bool identifying() const { return identifying_; }

 private:
  Mode mode_ = Mode::Off;
  Color color_{};
  uint32_t sampledAt_ = 0, remaining_ = 0, startedAt_ = 0, identifiedAt_ = 0;
  bool identifying_ = false, errorPending_ = false;
};

void service(uint32_t now, uint16_t settings, const Activity& state);
bool available();
void identify();
void communicationError();

}  // namespace led_status
