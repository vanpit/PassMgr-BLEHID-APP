import os
import re
from pathlib import Path
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[2]
SOURCE = (ROOT / "src" / "main.cpp").read_text(encoding="utf-8")
JSON_INCLUDE = ROOT / ".pio" / "libdeps" / "t-dongle-s3" / "ArduinoJson" / "src"


def section(start, end):
    return SOURCE[SOURCE.index(start) : SOURCE.index(end)]


def main():
    if not JSON_INCLUDE.is_dir():
        raise SystemExit("ArduinoJson dependency is missing; build the firmware first.")
    if re.search(r"Serial\.(?:write|print|println|printf|flush|availableForWrite)\s*\(", SOURCE):
        raise SystemExit("CDC TX must not bypass the single-owner transmitter through Serial.")
    outside_tx = SOURCE.replace(section("void serviceUsbCdcTx()", "void reportUsbCdcTxDiagnostics()"), "")
    diagnostics = section("void handleUsbCdcDiagnostics(", "void handleUsbRxEnable(")
    if re.search(r"\btud_cdc_n_write(?:_flush|_clear)?\s*\(", diagnostics):
        raise SystemExit("BLE diagnostics must not write or clear CDC.")
    outside_tx = outside_tx.replace(diagnostics, "")
    if re.search(r"\btud_cdc_n_write(?:_flush|_clear|_available)?\s*\(", outside_tx):
        raise SystemExit("TinyUSB TX calls must remain inside serviceUsbCdcTx (diagnostics may query space).")
    generated = "\n".join(
        [
            section("constexpr size_t kMaxCommandBytes", "constexpr uint32_t kCpuActiveMhz"),
            section("constexpr uint32_t kButtonDebounceMs", "// ST7735 datasheet"),
            section("enum class ActionKind", "TFT_eSPI& lcdDisplay()"),
            section("enum class LcdNotice", "LcdNotice lcdNotice"),
            '#include "test_stubs.h"',
            '#include "firmware_version.h"',
            section("enum class UsbCdcTxKind", "std::atomic<bool> cpuCommandRequest"),
            section("bool queueUsbCdcLine", "void logUsbRxDiagnostic"),
            '#include "nvs_guard.cpp"',
            section("std::atomic<uint16_t> keyIntervalMs", "std::atomic<uint16_t> connectionHandle"),
            section("constexpr uint32_t kLcdTypingHoldMs", "// --- LCD power management"),
            section("void showLcdNotice(", "void serviceLcdWake("),
            section("void wipeMemory(", "void clearTypeTransferLocked("),
            section("void clearTypeTransferLocked(", "bool queueTypeJob("),
            section("bool queueTypeJob(", "void sendJson("),
            section("bool copyAsciiText(", "void sendInfo("),
            section("void sendInfo(", "bool typeTransferInProgress("),
            section("bool pairingAvailableAt(", "uint32_t generatePairingPasskey()"),
            section("bool typeTransferInProgress(", "class ServerCallbacks"),
            section("class ServerCallbacks", "class CommandCallbacks"),
            section("bool rxNotificationReady()", "const char* connectionState()"),
            section("class CommandCallbacks", "class EventCallbacks"),
            section("bool maxSpeedJob = false;", "void initializeDisplay("),
            section("void activatePairingMode()", "}  // namespace"),
        ]
    )
    with tempfile.TemporaryDirectory(prefix="passmgr-host-tests-") as directory:
        temp = Path(directory)
        (temp / "firmware_extracted.h").write_text(generated, encoding="utf-8")
        command = [
            "cl",
            "/nologo",
            "/EHsc",
            "/std:c++17",
            "/W4",
            "/D_CRT_SECURE_NO_WARNINGS",
            f"/I{JSON_INCLUDE}",
            f"/I{temp}",
            f"/I{Path(__file__).parent}",
            f"/I{ROOT / 'src'}",
            str(Path(__file__).with_name("test_protocol.cpp")),
            f"/Fe:{temp / 'test_protocol.exe'}",
            f"/Fo:{temp / 'test_protocol.obj'}",
        ]
        subprocess.run(command, cwd=temp, check=True)
        subprocess.run([str(temp / "test_protocol.exe")], cwd=temp, check=True)
        guard = (ROOT / "src" / "cdc_tx_guard.cpp").read_text(encoding="utf-8")
        (temp / "guard_extracted.h").write_text(
            re.sub(r"^#include .*?$", "", guard, flags=re.MULTILINE), encoding="utf-8"
        )
        command[-3:] = [
            str(Path(__file__).with_name("test_cdc_guard.cpp")),
            f"/Fe:{temp / 'test_cdc_guard.exe'}",
            f"/Fo:{temp / 'test_cdc_guard.obj'}",
        ]
        subprocess.run(command, cwd=temp, check=True)
        subprocess.run([str(temp / "test_cdc_guard.exe")], cwd=temp, check=True)
        command = command[:-3] + [
            str(Path(__file__).with_name("test_led.cpp")),
            str(ROOT / "src" / "led_status.cpp"),
            f"/Fe:{temp / 'test_led.exe'}",
        ]
        subprocess.run(command, cwd=temp, check=True)
        subprocess.run([str(temp / "test_led.exe")], cwd=temp, check=True)
        subprocess.run([str(temp / "test_led.exe"), "fail"], cwd=temp, check=True)


if __name__ == "__main__":
    main()
