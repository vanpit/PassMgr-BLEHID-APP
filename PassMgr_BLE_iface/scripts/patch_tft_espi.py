Import("env")

from pathlib import Path


header = (
    Path(env.subst("$PROJECT_LIBDEPS_DIR"))
    / env.subst("$PIOENV")
    / "TFT_eSPI" / "Processors" / "TFT_eSPI_ESP32_S3.h"
)
source = header.read_bytes()
newline = b"\r\n" if b"\r\n" in source else b"\n"
original = newline.join((
    b"    #if defined(CONFIG_IDF_TARGET_ESP32S3) || defined(CONFIG_IDF_TARGET_ESP32S2)",
    b"      #if (TFT_MISO == -1)",
    b"        #undef TFT_MISO",
    b"        #define TFT_MISO TFT_MOSI",
    b"      #endif",
    b"    #endif",
))
replacement = newline.join((
    b"    // PassMgr: preserve -1 for the write-only LCD. Arduino Peripheral",
    b"    // Manager detaches SPI if MOSI reclaims the pin previously used as MISO.",
))
if source.count(original) == 1 and replacement not in source:
    header.write_bytes(source.replace(original, replacement, 1))
elif original in source or source.count(replacement) != 1:
    raise RuntimeError(f"Unrecognized TFT_eSPI 2.5.43 ESP32-S3 MISO fallback: {header}")
