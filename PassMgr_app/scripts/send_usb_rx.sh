#!/usr/bin/env bash
set -eu

python3 - <<'PY'
import array
import fcntl
import glob
import os
import select
import sys
import termios as tty
import time


def identify(path):
    current = os.path.realpath(os.path.join(path, "device"))
    interface = None
    while current != "/":
        interface_file = os.path.join(current, "bInterfaceNumber")
        if interface is None and os.path.isfile(interface_file):
            with open(interface_file, encoding="ascii") as f:
                interface = f.read().strip().lower()
        vendor, product = (os.path.join(current, name) for name in ("idVendor", "idProduct"))
        if os.path.isfile(vendor) and os.path.isfile(product):
            with open(vendor, encoding="ascii") as f:
                vid = f.read().strip().lower()
            with open(product, encoding="ascii") as f:
                pid = f.read().strip().lower()
            return interface == "01" and vid == "303a" and pid in ("1001", "82c1")
        current = os.path.dirname(current)
    return False


def write_all(fd, data):
    deadline = time.monotonic() + 5.0
    data = memoryview(data)
    while data:
        remaining = deadline - time.monotonic()
        if remaining <= 0 or not select.select([], [fd], [], remaining)[1]:
            raise TimeoutError("CDC write timeout")
        try:
            written = os.write(fd, data)
        except BlockingIOError:
            continue
        if written <= 0:
            raise OSError("CDC write failed")
        data = data[written:]


def read_lines(fd, timeout):
    deadline = time.monotonic() + timeout
    pending = b""
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0 or not select.select([fd], [], [], remaining)[0]:
            return
        try:
            pending += os.read(fd, 1024)
        except BlockingIOError:
            continue
        while b"\n" in pending:
            line, pending = pending.split(b"\n", 1)
            yield line.rstrip(b"\r")
        if len(pending) > 4096:
            pending = pending[-4096:]


def run():
    devices = ["/dev/" + os.path.basename(p) for p in sorted(glob.glob("/sys/class/tty/*")) if identify(p)]
    if len(devices) != 1:
        raise RuntimeError("Expected exactly one PassMgr CDC device; found " + str(len(devices)))
    fd = os.open(devices[0], os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK)
    try:
        attrs = tty.tcgetattr(fd)
        attrs[0] = attrs[1] = attrs[3] = 0
        attrs[2] = (attrs[2] & ~(tty.CSIZE | tty.PARENB | tty.CSTOPB | getattr(tty, "CRTSCTS", 0))) | tty.CS8 | tty.CREAD | tty.CLOCAL
        attrs[4] = attrs[5] = tty.B115200
        attrs[6][tty.VMIN] = attrs[6][tty.VTIME] = 0
        tty.tcsetattr(fd, tty.TCSANOW, attrs)
        flags = array.array("i", [0])
        fcntl.ioctl(fd, tty.TIOCMGET, flags, True)
        flags[0] = (flags[0] | tty.TIOCM_DTR) & ~tty.TIOCM_RTS
        fcntl.ioctl(fd, tty.TIOCMSET, flags)
        time.sleep(0.5)
        tty.tcflush(fd, tty.TCIFLUSH)
        write_all(fd, b"PASSMGR-PING\n")
        if not any(line == b"PASSMGR-PONG 1.4" for line in read_lines(fd, 1.8)):
            raise TimeoutError("CDC PONG 1.4 timeout")
        body = b"PASSMGR-USB-ACK-TEST"
        frame = b"PASSMGR-RX 1 " + str(len(body)).encode("ascii") + b"\n" + body
        try:
            write_all(fd, frame)
            for line in read_lines(fd, 5.0):
                if line == b"PASSMGR-RX-ACK 1 " + str(len(body)).encode("ascii"):
                    print("ACK: dongle accepted the frame; check the app receive buffer for BLE delivery.")
                    return
                if line.startswith(b"PASSMGR-RX-NAK 1 "):
                    reason = line[len(b"PASSMGR-RX-NAK 1 "):]
                    if reason and all(c in b"ABCDEFGHIJKLMNOPQRSTUVWXYZ_" for c in reason):
                        raise ValueError("CDC NAK: " + reason.decode("ascii"))
                if line.startswith(b"PASSMGR-RX-ACK "):
                    raise RuntimeError("CDC transmission outcome unknown: invalid ACK")
            raise TimeoutError("CDC ACK timeout")
        except (OSError, TimeoutError) as error:
            raise RuntimeError("CDC transmission outcome unknown; check the receiver before retrying: " + str(error)) from error
    finally:
        os.close(fd)


try:
    run()
except Exception as error:
    print("PASSMGR: " + str(error), file=sys.stderr)
    sys.exit(1)
PY
