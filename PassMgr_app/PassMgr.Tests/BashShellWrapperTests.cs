using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using PassMgr.AiShell;
using Xunit;

namespace PassMgr.Tests;

public sealed class BashShellWrapperTests
{
    [Fact]
    public async Task BashWrapperCapturesOutputAndProducesFirmwareCompatibleFrame()
    {
        var wrapper = ShellCommandWrapper.CreateInitialization(AiShellKind.Bash, "pm1234abcd", "abc123");
        var invocation = ShellCommandWrapper.CreateInvocation("pm1234abcd",
            "printf 'out λ\\n'; printf 'err\\n' >&2; exit 7", "def456");
        var noClearInvocation = ShellCommandWrapper.CreateInvocation("pm1234abcd",
            "printf 'out λ\\n'; printf 'err\\n' >&2; exit 7", "def456", false);
        Assert.All(wrapper, character => Assert.InRange((int)character, 32, 126));
        Assert.DoesNotContain("mktemp", wrapper);
        var encoded = Regex.Match(wrapper, "base64\\.b64decode\\(\"([A-Za-z0-9+/=]+)\"\\)");
        Assert.True(encoded.Success);
        using var compressed = new MemoryStream(Convert.FromBase64String(encoded.Groups[1].Value));
        using var decompressor = new ZLibStream(compressed, CompressionMode.Decompress);
        using var reader = new StreamReader(decompressor, Encoding.UTF8);
        var helper = await reader.ReadToEndAsync();
        var manualScript = await File.ReadAllTextAsync(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "../../../../scripts/send_usb_rx.sh")));
        var manualHelper = manualScript.Replace("\r\n", "\n").Split("python3 - <<'PY'\n", 2)[1].Split("\nPY", 2)[0];
        Assert.Contains("b\"PASSMGR-PING\\n\"", helper);
        Assert.Contains("\"PASSMGR-RX 1 \" + str(len(body)) + \"\\n\"", helper);
        Assert.Contains("tty.TIOCM_DTR", helper);
        Assert.Contains("tty.TIOCM_RTS", helper);
        Assert.Contains("PASSMGR-PONG 1.4", helper);

        var wslDistro = Environment.GetEnvironmentVariable("PASSMGR_TEST_WSL_DISTRO");
        var bashPath = Environment.GetEnvironmentVariable("PASSMGR_TEST_BASH");
        var useWsl = OperatingSystem.IsWindows() && !string.IsNullOrEmpty(wslDistro);
        if (!OperatingSystem.IsLinux() && !useWsl && string.IsNullOrEmpty(bashPath))
            return;

        var start = new ProcessStartInfo(useWsl ? "wsl.exe" : bashPath ?? "bash")
        {
            UseShellExecute = false, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false),
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (useWsl)
        {
            start.ArgumentList.Add("-d");
            start.ArgumentList.Add(wslDistro!);
            start.ArgumentList.Add("--");
            start.ArgumentList.Add("bash");
        }
        start.ArgumentList.Add("-s");
        var script = """
set -eu
linux_cdc=__LINUX_CDC__
export LC_ALL=C.UTF-8
testdir=$(mktemp -d)
trap 'rm -rf -- "$testdir"' EXIT
export testdir
python3() {
    if [ "$linux_cdc" = 1 ]; then
        /usr/bin/python3 -c 'import base64,re,sys,zlib; open(sys.argv[2],"wb").write(zlib.decompress(base64.b64decode(re.search(r"b64decode\(\"([^\"]+)\"",sys.argv[1]).group(1))))' "$3" "$testdir/helper.py"
    fi
    rm -f "$testdir/ack"
    cat > "$testdir/body"
    printf '__PASSMGR_EOT_%s__\n' "$4" >> "$testdir/body"
    if [ "${fail_transport:-0}" = 1 ]; then return 7; fi
    touch "$testdir/ack"
}
clear() {
    printf 'clear\n' >> "$testdir/clears"
    test -f "$testdir/ack" || printf 'premature\n' >> "$testdir/clears"
    return 1
}
wrapper=$(printf %s '__WRAPPER__' | base64 --decode)
invocation=$(printf %s '__INVOCATION__' | base64 --decode)
printf '%s' "$wrapper" | bash -n
eval "$wrapper"
grep -q 'PASSMGR_READY_abc123' "$testdir/body"
test "$(wc -l < "$testdir/clears")" -eq 1
test "$(eval "$wrapper" 2>&1)" = 'PASSMGR: name in use'
eval "$invocation"
test "$(wc -l < "$testdir/clears")" -eq 2
eval "$(printf %s '__NO_CLEAR_INVOCATION__' | base64 --decode)"
test "$(wc -l < "$testdir/clears")" -eq 2
fail_transport=1
if eval "$invocation"; then exit 1; else test "$?" -eq 7; fi
test "$(wc -l < "$testdir/clears")" -eq 2
fail_transport=0
unset -f pm1234abcd
if eval "$invocation" >/dev/null 2>&1; then exit 1; fi
eval "$wrapper"
eval "$invocation"
test "$(wc -l < "$testdir/clears")" -eq 4
printf 'out λ\nerr\n\n[exit code: 7]\n__PASSMGR_EOT_def456__\n' | cmp - "$testdir/body"
/usr/bin/python3 - "$testdir" <<'PY'
import contextlib
import io
import os
import sys
import tempfile
import termios
from unittest.mock import patch

root = sys.argv[1]
body_path = os.path.join(root, "body")
source = open(os.path.join(root, "helper.py"), encoding="utf-8").read()
body = open(body_path, "rb").read()
expected_body = "out λ\nerr\n\n[exit code: 7]\n__PASSMGR_EOT_def456__\n".encode()
assert body == expected_body, body

def device(name, vid, pid, interface):
    usb = os.path.join(root, "sys", name)
    iface = os.path.join(usb, "interface")
    tty = os.path.join(root, "tty", name)
    os.makedirs(iface)
    os.makedirs(tty)
    for path, value in ((os.path.join(usb, "idVendor"), vid),
                        (os.path.join(usb, "idProduct"), pid),
                        (os.path.join(iface, "bInterfaceNumber"), interface)):
        with open(path, "w", encoding="ascii") as f:
            f.write(value)
    os.symlink(iface, os.path.join(tty, "device"))
    return tty

valid = device("ttyACM0", "303a", "1001", "01")
second = device("ttyACM1", "303a", "82c1", "01")
wrong = device("ttyACM2", "303a", "1001", "00")
wrong_vendor = device("ttyACM3", "1234", "1001", "01")
wrong_product = device("ttyACM4", "303a", "9999", "01")

def run(paths, pong=True, payload=body, response="ack"):
    state = {"written": bytearray(), "closed": [], "modem": [], "attrs": [], "port_events": []}
    incoming = [b"boot message\nPASSMGR-PONG 1.", b"4\r\n"]
    responses = {
        "nak": [b"PASSMGR-RX-NAK 1 RX_BUSY\n"],
        "mismatch": [b"PASSMGR-RX-ACK 1 99999\n"],
        "timeout": []
    }
    def write(fd, data):
        part = bytes(data[:7])
        state["written"].extend(part)
        return len(part)
    def read(fd, count):
        state["port_events"].append("read")
        return incoming.pop(0)
    def ready(readers, writers, errors, timeout):
        if readers and not incoming and b"PASSMGR-RX 1 " in state["written"]:
            if response == "ack" and "ack" not in responses:
                header = bytes(state["written"]).split(b"\n")[1]
                responses["ack"] = [b"diagnostic\nPASSMGR-RX-ACK 1 ", header.split()[-1] + b"\r\n"]
            incoming.extend(responses.pop(response, []))
        return (readers if pong and incoming else [], writers, [])
    def ioctl(fd, request, flags, *args):
        if request == termios.TIOCMGET:
            flags[0] = termios.TIOCM_RTS
        elif request == termios.TIOCMSET:
            state["modem"].append(flags[0])
    def close(fd):
        state["closed"].append(fd)
        state["port_events"].append("close")
    attrs = [0, 0, 0, 0, 0, 0, [0] * 32]
    out, err = io.StringIO(), io.StringIO()
    with contextlib.ExitStack() as stack:
        for target, options in [
            ("glob.glob", {"return_value": paths}),
            ("os.open", {"return_value": 42}),
            ("os.close", {"side_effect": close}),
            ("os.write", {"side_effect": write}),
            ("os.read", {"side_effect": read}),
            ("select.select", {"side_effect": ready}),
            ("fcntl.ioctl", {"side_effect": ioctl}),
            ("termios.tcgetattr", {"return_value": attrs}),
            ("termios.tcsetattr", {"side_effect": lambda fd, when, value: state["attrs"].append(value[:])}),
            ("termios.tcflush", {}),
            ("time.sleep", {}),
            ("sys.stdin", {"new": io.TextIOWrapper(io.BytesIO(
                payload.removesuffix(b"__PASSMGR_EOT_def456__\n") if "execution_id = sys.argv[1]" in source else payload), encoding="utf-8")}),
            ("sys.argv", {"new": ["helper.py", "def456"]})
        ]:
            stack.enter_context(patch(target, **options))
        stack.enter_context(contextlib.redirect_stdout(out))
        stack.enter_context(contextlib.redirect_stderr(err))
        try:
            exec(compile(source, "helper.py", "exec"), {"__name__": "__main__"})
            code = 0
        except SystemExit as error:
            code = error.code
    return code, state, out.getvalue(), err.getvalue()

for candidate in (valid, second):
    code, state, out, err = run([wrong, wrong_vendor, wrong_product, candidate])
    assert code == 0, err
    header = ("PASSMGR-RX 1 " + str(len(body)) + "\n").encode("ascii")
    assert state["written"] == b"PASSMGR-PING\n" + header + body
    assert state["closed"] == [42]
    assert state["port_events"] == ["read", "read", "read", "read", "close"]
    assert state["modem"][0] & termios.TIOCM_DTR
    assert not state["modem"][0] & termios.TIOCM_RTS
    a = state["attrs"][0]
    assert a[0] == a[1] == a[3] == 0 and a[4] == a[5] == termios.B115200
    assert a[2] & termios.CS8 and a[2] & termios.CREAD and a[2] & termios.CLOCAL
    assert not a[2] & (termios.PARENB | termios.CSTOPB | getattr(termios, "CRTSCTS", 0))
    assert not out and not err

code, state, out, err = run([wrong])
assert code == 1 and not state["closed"] and "CDC not found" in err
code, state, out, err = run([valid, second])
assert code == 1 and not state["closed"] and "Multiple CDC devices" in err
code, state, out, err = run([valid], pong=False)
assert code == 1 and state["closed"] == [42] and "CDC PONG timeout" in err
assert state["written"] == b"PASSMGR-PING\n"
marker = b"__PASSMGR_EOT_def456__\n"
for payload in (b"x" * (32768 - len(marker)), b"x" * (32769 - len(marker)),
                b"x" * 100000, "ż".encode() * 16372, "ż".encode() * 16373):
    size = len(payload)
    code, state, out, err = run([valid], payload=payload)
    assert code == 0 and not err
    frame = bytes(state["written"]).split(b"\n", 2)[2]
    expected = (payload if size + len(marker) <= 32768 else
                ("__PASSMGR_SIZE_def456__:" + str(size) + ":" + str(size + len(marker))).encode()) + marker
    assert frame == expected
for response, expected in (("nak", "CDC NAK: RX_BUSY"),
                           ("mismatch", "transmission outcome unknown; invalid ACK"),
                           ("timeout", "transmission outcome unknown; check receiver before retrying")):
    code, state, out, err = run([valid], response=response)
    assert code == 1 and state["closed"] == [42] and expected in err
    header = ("PASSMGR-RX 1 " + str(len(body)) + "\n").encode("ascii")
    assert state["written"] == b"PASSMGR-PING\n" + header + body

source = __import__("base64").b64decode("__MANUAL__").decode()
body = b"PASSMGR-USB-ACK-TEST"
for response, expected in (("ack", "dongle accepted"), ("nak", "CDC NAK: RX_BUSY"),
                           ("mismatch", "transmission outcome unknown"),
                           ("timeout", "transmission outcome unknown")):
    code, state, out, err = run([valid], payload=body, response=response)
    assert code == (0 if response == "ack" else 1), err
    assert expected in out + err and state["closed"] == [42]
    header = ("PASSMGR-RX 1 " + str(len(body)) + "\n").encode("ascii")
    assert state["written"] == b"PASSMGR-PING\n" + header + body
PY
""".Replace("__WRAPPER__", Convert.ToBase64String(Encoding.UTF8.GetBytes(wrapper)))
   .Replace("__LINUX_CDC__", OperatingSystem.IsLinux() || useWsl ? "1" : "0")
   .Replace("__INVOCATION__", Convert.ToBase64String(Encoding.UTF8.GetBytes(invocation)))
   .Replace("__NO_CLEAR_INVOCATION__", Convert.ToBase64String(Encoding.UTF8.GetBytes(noClearInvocation)))
   .Replace("__MANUAL__", Convert.ToBase64String(Encoding.UTF8.GetBytes(manualHelper)))
   .Replace("\r\n", "\n");
        if (!OperatingSystem.IsLinux() && !useWsl)
            script = script.Split("/usr/bin/python3 - \"$testdir\" <<'PY'", 2)[0];
        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(script);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(process.ExitCode == 0, await output + "\n" + await errors);
    }
}
