using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PassMgr.AiShell;

public enum AiShellKind
{
    PowerShell,
    Bash
}

public static class ShellCommandWrapper
{
    public const int MaximumPayloadBytes = 32768;
    private static readonly string CompressedBashCdcHelper = CompressBashCdcHelper();

    public static bool TryParseOversizedResult(string result, string executionId, out long resultBytes, out long payloadBytes)
    {
        resultBytes = payloadBytes = 0;
        var prefix = "__PASSMGR_SIZE_" + executionId + "__:";
        if (!result.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var parts = result[prefix.Length..].Split(':');
        return parts.Length == 2 &&
               long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out resultBytes) &&
               long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out payloadBytes) &&
               resultBytes >= 0 && payloadBytes > MaximumPayloadBytes &&
               payloadBytes - resultBytes == Encoding.UTF8.GetByteCount("__PASSMGR_EOT_" + executionId + "__\n");
    }

    public static string CreateFunctionName() => "pm" + CreateExecutionId()[..8];

    public static string CreateInvocation(string functionName, string command, string executionId)
    {
        ValidateName(functionName);
        ValidateId(executionId);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(command));
        return functionName + " '" + encoded + "' '" + executionId + "'";
    }

    public static string CreateInitialization(AiShellKind shell, string functionName, string executionId)
    {
        ValidateName(functionName);
        ValidateId(executionId);
        var ready = "PASSMGR_READY_" + executionId;
        if (shell == AiShellKind.PowerShell)
        {
            var invocation = CreateInvocation(functionName, "Write-Output '" + ready + "'", executionId);
            return "if(Get-Command " + functionName + " -ErrorAction SilentlyContinue){Write-Host 'PASSMGR: name in use'}else{" +
                   "function global:" + functionName + "{param($c,$n);$u=[Text.Encoding]::UTF8;" +
                   "$c=$u.GetString([Convert]::FromBase64String($c));try{$o=(&([ScriptBlock]::Create($c)) 2>&1|Out-String -Width 4096)}" +
                   "catch{$o=$_|Out-String -Width 4096};$ErrorActionPreference='Stop';" +
                   "$e='__PASSMGR_EOT_'+$n+'__'+[char]10;$z=$u.GetByteCount($o);$k=$z+$u.GetByteCount($e);" +
                   "if($k -gt 32768){$o='__PASSMGR_SIZE_'+$n+'__:'+$z+':'+$k};" +
                   "$b=$u.GetBytes($o+$e);$p=$null;$x=$false;try{" +
                   "$r='(?i)VID_303A&PID_(?:1001|82C1)&MI_01(?:&|\\\\|$)';" +
                   "$d=@(Get-PnpDevice -PresentOnly|Where-Object{$_.Class -eq 'Ports' -and $_.InstanceId -match $r}|" +
                   "Where-Object{$i=(Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName 'DEVPKEY_Device_HardwareIds' -ErrorAction Stop).Data;" +
                   "@($i|Where-Object{$_ -match $r}).Count -gt 0});" +
                   "if($d.Count -ne 1){throw ('CDC device count: '+$d.Count)};" +
                   "if($d[0].FriendlyName -notmatch '\\((COM\\d+)\\)\\s*$'){throw 'CDC port name'};" +
                   "$p=[IO.Ports.SerialPort]::new($Matches[1],115200,[IO.Ports.Parity]::None,8,[IO.Ports.StopBits]::One);" +
                   "$p.ReadTimeout=150;$p.WriteTimeout=1000;$p.Handshake=[IO.Ports.Handshake]::None;" +
                   "$p.DtrEnable=$true;$p.RtsEnable=$false;$p.Open();Start-Sleep -Milliseconds 500;$p.DiscardInBuffer();" +
                   "$h=$u.GetBytes('PASSMGR-PING'+[char]10);$p.Write($h,0,$h.Length);" +
                   "$t=[Diagnostics.Stopwatch]::StartNew();$q=$false;while($t.ElapsedMilliseconds -lt 1800){" +
                   "try{if($p.ReadLine().TrimEnd([char]13) -ceq 'PASSMGR-PONG 1.4'){$q=$true;break}}" +
                   "catch [TimeoutException]{}};if(!$q){throw 'CDC PONG timeout'};" +
                   "$h=$u.GetBytes('PASSMGR-RX 1 '+$b.Length+[char]10);" +
                   "$f=[byte[]]::new($h.Length+$b.Length);[Array]::Copy($h,0,$f,0,$h.Length);" +
                   "[Array]::Copy($b,0,$f,$h.Length,$b.Length);$x=$true;$p.Write($f,0,$f.Length);" +
                   "$p.BaseStream.Flush();$t=[Diagnostics.Stopwatch]::StartNew();$q=$false;" +
                   "while($t.ElapsedMilliseconds -lt 5000){try{$l=$p.ReadLine().TrimEnd([char]13)}" +
                   "catch [TimeoutException]{continue};" +
                   "if($l -ceq ('PASSMGR-RX-ACK 1 '+$b.Length)){$q=$true;$x=$false;break};" +
                   "if($l -match '^PASSMGR-RX-NAK 1 ([A-Z_]+)$'){$x=$false;throw ('CDC NAK: '+$Matches[1])};" +
                   "if($l -cmatch '^PASSMGR-RX-ACK '){throw 'CDC invalid ACK'}};" +
                   "if(!$q){throw 'CDC ACK timeout'}" +
                   "}catch{$m=$_.Exception.Message;if($x){$m='CDC transmission outcome unknown; check receiver before retrying: '+$m};" +
                   "Write-Host ('PASSMGR: '+$m)}finally{if($p){$p.Dispose()}}};" +
                   invocation + "}";
        }
        var bashInvocation = CreateInvocation(functionName, "printf %s " + ready, executionId);
        return "if builtin type " + functionName + " >/dev/null 2>&1;then echo 'PASSMGR: name in use' >&2;else " +
               functionName + "(){ local _pm_c _pm_e;command -v python3 >/dev/null||{ echo 'PASSMGR: python3 missing' >&2;return 1;};" +
               "_pm_c=$(printf %s \"$1\"|base64 -d)||return 1;" +
               "{ if (eval \"$_pm_c\");then _pm_e=0;else _pm_e=$?;fi;" +
               "printf '\\n[exit code: %s]\\n' \"$_pm_e\";}" +
               " 2>&1|python3 -B -c 'import base64,zlib;exec(zlib.decompress(base64.b64decode(\"" +
               CompressedBashCdcHelper + "\")))' \"$2\";};" + bashInvocation + ";fi";
    }

    private static void ValidateId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Any(c => !Uri.IsHexDigit(c)))
            throw new ArgumentException("Execution ID must contain hexadecimal characters.", nameof(id));
    }

    private static void ValidateName(string name)
    {
        if (name.Length != 10 || !name.StartsWith("pm", StringComparison.Ordinal) ||
            name.AsSpan(2).ToString().Any(c => !Uri.IsHexDigit(c)))
            throw new ArgumentException("Invalid function name.", nameof(name));
    }

    private static string CompressBashCdcHelper()
    {
        using var buffer = new MemoryStream();
        using (var compressor = new ZLibStream(buffer, CompressionLevel.SmallestSize, true))
            compressor.Write(Encoding.UTF8.GetBytes(BashCdcHelper));
        return Convert.ToBase64String(buffer.ToArray());
    }

    private const string BashCdcHelper = """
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
        vendor = os.path.join(current, "idVendor")
        product = os.path.join(current, "idProduct")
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

def run():
    execution_id = sys.argv[1]
    eot = ("__PASSMGR_EOT_" + execution_id + "__\n").encode("ascii")
    body = bytearray()
    result_bytes = 0
    while True:
        chunk = sys.stdin.buffer.read(65536)
        if not chunk:
            break
        result_bytes += len(chunk)
        if result_bytes + len(eot) <= 32768:
            body.extend(chunk)
    payload_bytes = result_bytes + len(eot)
    if payload_bytes > 32768:
        body = ("__PASSMGR_SIZE_" + execution_id + "__:" + str(result_bytes) + ":" + str(payload_bytes)).encode("ascii")
    body = bytes(body) + eot
    devices = ["/dev/" + os.path.basename(p) for p in sorted(glob.glob("/sys/class/tty/*")) if identify(p)]
    if not devices:
        raise RuntimeError("CDC not found")
    if len(devices) != 1:
        raise RuntimeError("Multiple CDC devices")
    device = devices[0]
    fd = os.open(device, os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK)
    try:
        attrs = tty.tcgetattr(fd)
        attrs[0] = 0
        attrs[1] = 0
        attrs[2] = (attrs[2] & ~(tty.CSIZE | tty.PARENB | tty.CSTOPB | getattr(tty, "CRTSCTS", 0))) | tty.CS8 | tty.CREAD | tty.CLOCAL
        attrs[3] = 0
        attrs[4] = attrs[5] = tty.B115200
        attrs[6][tty.VMIN] = 0
        attrs[6][tty.VTIME] = 0
        tty.tcsetattr(fd, tty.TCSANOW, attrs)
        flags = array.array("i", [0])
        fcntl.ioctl(fd, tty.TIOCMGET, flags, True)
        flags[0] = (flags[0] | tty.TIOCM_DTR) & ~tty.TIOCM_RTS
        fcntl.ioctl(fd, tty.TIOCMSET, flags)
        time.sleep(0.5)
        tty.tcflush(fd, tty.TCIFLUSH)
        write_all(fd, b"PASSMGR-PING\n")
        deadline = time.monotonic() + 1.8
        pending = b""
        pong = False
        while not pong:
            remaining = deadline - time.monotonic()
            if remaining <= 0 or not select.select([fd], [], [], remaining)[0]:
                break
            try:
                pending += os.read(fd, 1024)
            except BlockingIOError:
                continue
            while b"\n" in pending:
                line, pending = pending.split(b"\n", 1)
                if line.rstrip(b"\r") == b"PASSMGR-PONG 1.4":
                    pong = True
                    break
            if len(pending) > 4096:
                pending = pending[-4096:]
        if not pong:
            raise TimeoutError("CDC PONG timeout: " + device)
        header = ("PASSMGR-RX 1 " + str(len(body)) + "\n").encode("ascii")
        frame = header + body
        try:
            write_all(fd, frame)
            deadline = time.monotonic() + 5.0
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0 or not select.select([fd], [], [], remaining)[0]:
                    raise TimeoutError("CDC ACK timeout")
                try:
                    pending += os.read(fd, 1024)
                except BlockingIOError:
                    continue
                while b"\n" in pending:
                    line, pending = pending.split(b"\n", 1)
                    line = line.rstrip(b"\r")
                    if line == b"PASSMGR-RX-ACK 1 " + str(len(body)).encode("ascii"):
                        return
                    if line.startswith(b"PASSMGR-RX-NAK 1 "):
                        reason = line[len(b"PASSMGR-RX-NAK 1 "):]
                        if reason and all(c in b"ABCDEFGHIJKLMNOPQRSTUVWXYZ_" for c in reason):
                            raise ValueError("CDC NAK: " + reason.decode("ascii"))
                    if line.startswith(b"PASSMGR-RX-ACK "):
                        raise RuntimeError("CDC transmission outcome unknown; invalid ACK")
                if len(pending) > 4096:
                    pending = pending[-4096:]
        except (OSError, TimeoutError) as error:
            raise RuntimeError("CDC transmission outcome unknown; check receiver before retrying: " + str(error)) from error
    finally:
        os.close(fd)

try:
    run()
except Exception as error:
    print("PASSMGR: " + str(error), file=sys.stderr, flush=True)
    sys.exit(1)
""";

    public static string CreateExecutionId()
    {
        Span<byte> bytes = stackalloc byte[12];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
