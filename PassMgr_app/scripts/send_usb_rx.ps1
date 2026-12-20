$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\..\PassMgr_BLE_iface\scripts\usb_cdc_common.ps1"

$connection = Open-PassMgrCdc
$port = $connection.Port
$outcomeUnknown = $false
try {
    $body = [Text.Encoding]::UTF8.GetBytes('PASSMGR-USB-ACK-TEST')
    $header = [Text.Encoding]::ASCII.GetBytes("PASSMGR-RX 1 $($body.Length)`n")
    $frame = [byte[]]::new($header.Length + $body.Length)
    [Array]::Copy($header, 0, $frame, 0, $header.Length)
    [Array]::Copy($body, 0, $frame, $header.Length, $body.Length)
    $outcomeUnknown = $true
    $port.Write($frame, 0, $frame.Length)
    $port.BaseStream.Flush()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.ElapsedMilliseconds -lt 5000) {
        try {
            $line = $port.ReadLine().TrimEnd([char]13)
        }
        catch [TimeoutException] {
            continue
        }
        if ($line -ceq "PASSMGR-RX-ACK 1 $($body.Length)") {
            $outcomeUnknown = $false
            Write-Host 'ACK: dongle accepted the frame; check the app receive buffer for BLE delivery.'
            return
        }
        if ($line -match '^PASSMGR-RX-NAK 1 ([A-Z_]+)$') {
            $outcomeUnknown = $false
            throw "CDC NAK: $($Matches[1])"
        }
        if ($line -cmatch '^PASSMGR-RX-ACK ') {
            throw 'CDC invalid ACK'
        }
    }
    throw 'CDC ACK timeout'
}
catch {
    if ($outcomeUnknown) {
        throw "CDC transmission outcome unknown; check the receiver before retrying: $($_.Exception.Message)"
    }
    throw
}
finally {
    $port.Dispose()
}
