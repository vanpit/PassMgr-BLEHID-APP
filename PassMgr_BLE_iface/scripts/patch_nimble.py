Import("env")

from pathlib import Path


project_dir = Path(env.subst("$PROJECT_DIR"))
environment = env.subst("$PIOENV")
server_source = (
    project_dir
    / ".pio"
    / "libdeps"
    / environment
    / "NimBLE-Arduino"
    / "src"
    / "NimBLEServer.cpp"
)

if not server_source.is_file():
    raise RuntimeError("NimBLE-Arduino 2.6.0 source is missing: {}".format(server_source))

source = server_source.read_bytes()
delete_and_retry = (
    b"            ble_store_util_delete_peer(&peerInfo.m_desc.peer_id_addr);\n"
    b"\n"
    b"            /* Return BLE_GAP_REPEAT_PAIRING_RETRY to indicate that the host should\n"
    b"             * continue with the pairing operation.\n"
    b"             */\n"
    b"            return BLE_GAP_REPEAT_PAIRING_RETRY;"
)
preserve_and_reject = (
    b"            /* Preserve existing keys and reject the attempted re-pairing. */\n"
    b"            return BLE_GAP_REPEAT_PAIRING_IGNORE;"
)

if delete_and_retry in source:
    server_source.write_bytes(source.replace(delete_and_retry, preserve_and_reject, 1))
elif preserve_and_reject not in source:
    raise RuntimeError(
        "Unrecognized NimBLE repeat-pairing handler; refusing to build without "
        "reviewing its bond-preservation behavior."
    )
