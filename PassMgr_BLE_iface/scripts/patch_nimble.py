Import("env")

from pathlib import Path


project_dir = Path(env.subst("$PROJECT_DIR"))
environment = env.subst("$PIOENV")
nimble_source = (
    project_dir
    / ".pio"
    / "libdeps"
    / environment
    / "NimBLE-Arduino"
    / "src"
)


def replace_checked(path, original, replacement, description):
    source = path.read_bytes()
    if source.count(original) == 1 and replacement not in source:
        path.write_bytes(source.replace(original, replacement, 1))
    elif original in source or source.count(replacement) != 1:
        raise RuntimeError(f"Unrecognized NimBLE {description}: {path}")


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

replace_checked(
    nimble_source / "NimBLEServer.cpp", delete_and_retry, preserve_and_reject,
    "repeat-pairing handler; refusing to build without bond preservation",
)

# Arduino 4's sdkconfig.h defines the stack size itself. Preserve the previous
# 8192-byte stack in the external NimBLE host without redefining an SDK macro.
replace_checked(
    nimble_source / "nimble/porting/nimble/include/nimble/nimble_port.h",
    b"#define NIMBLE_HS_STACK_SIZE CONFIG_BT_NIMBLE_HOST_TASK_STACK_SIZE\n",
    b"#define NIMBLE_HS_STACK_SIZE PASSMGR_NIMBLE_HOST_STACK_SIZE\n",
    "ESP host-task stack definition",
)
