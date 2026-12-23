Import("env")

from pathlib import Path


# PlatformIO 9 can discover and build FS without exporting its headers to the
# separate Arduino USB library build. USBHostMSC.cpp needs the built-in FS.h.
framework = Path(env.PioPlatform().get_package_dir("framework-arduinoespressif32"))
env.AppendUnique(CPPPATH=[str(framework / "libraries" / "FS" / "src")])
