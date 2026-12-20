param(
    [string] $Text = "PASSMGR-USB-ACK-TEST"
)

$ErrorActionPreference = 'Stop'
$utf8 = [System.Text.UTF8Encoding]::new($false)
. "$PSScriptRoot\usb_cdc_common.ps1"

$connection = Open-PassMgrCdc
$candidate = $connection.Device
$port = $connection.Port
try {
    $body = $utf8.GetBytes($Text)
    if ($body.Length -gt 32768) {
        throw "Message is $($body.Length) bytes; the maximum is 32768 bytes."
    }

    $header = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-RX 1 $($body.Length)`n")
    $frame = [byte[]]::new($header.Length + $body.Length)
    [Array]::Copy($header, 0, $frame, 0, $header.Length)
    [Array]::Copy($body, 0, $frame, $header.Length, $body.Length)
    $port.Write($frame, 0, $frame.Length)
    $port.BaseStream.Flush()
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    $acknowledged = $false
    $ackLatencyMs = 0.0
    while ($timer.ElapsedMilliseconds -lt 5000) {
        try {
            $response = $port.ReadLine().TrimEnd([char]13)
        }
        catch [System.TimeoutException] {
            continue
        }

        if ($response -ceq "PASSMGR-RX-ACK 1 $($body.Length)") {
            $acknowledged = $true
            $ackLatencyMs = $timer.Elapsed.TotalMilliseconds
            break
        }
        if ($response -match '^PASSMGR-RX-ACK 1 ([0-9]+)$') {
            throw "ACK length mismatch ($($Matches[1])); transmission outcome is unknown."
        }
        if ($response -match '^PASSMGR-RX-NAK 1 ([A-Z_]+)$') {
            throw "Dongle rejected the frame with code $($Matches[1])."
        }
    }

    if (-not $acknowledged) {
        throw 'No ACK received within 5000 ms; transmission outcome is unknown. Check the receive buffer before retrying.'
    }
    $latencyText = [string]::Format(
        [System.Globalization.CultureInfo]::InvariantCulture,
        '{0:F3}',
        $ackLatencyMs
    )
    Write-Output "ACK_LATENCY_MS=$latencyText"
    Write-Host "Dongle accepted $($body.Length) bytes on $($candidate.PortName) after $latencyText ms. The port is closing after ACK."
}
finally {
    $port.Dispose()
}
