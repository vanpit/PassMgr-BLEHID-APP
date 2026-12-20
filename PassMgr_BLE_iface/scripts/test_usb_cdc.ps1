param(
    [ValidateRange(1, 20)] [int] $Count = 20
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\usb_cdc_common.ps1"

Write-Host 'Enable manual USB RX in PassMgr. This test sends only PING and numbered static markers.'
Write-Host 'Do not run another serial sender. No HID commands, configuration writes or retransmissions are used.'
$ready = Read-Host 'Type READY when manual RX is enabled'
if ($ready -cne 'READY') { throw 'Test cancelled before opening the COM port.' }

$results = [System.Collections.Generic.List[object]]::new()
for ($index = 1; $index -le $Count; $index++) {
    $marker = 'PASSMGR-CDC-TEST-{0:D2}' -f $index
    $body = [System.Text.Encoding]::ASCII.GetBytes($marker)
    $header = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-RX 1 $($body.Length)`n")
    $frame = [byte[]]::new($header.Length + $body.Length)
    [Array]::Copy($header, 0, $frame, 0, $header.Length)
    [Array]::Copy($body, 0, $frame, $header.Length, $body.Length)
    $result = [pscustomobject]@{
        Marker = $marker
        Pong = $false
        Outcome = 'NOT_SENT'
        AckMs = $null
        Nak = ''
        Manual = 'NOT_CHECKED'
        Error = ''
    }
    $connection = $null
    $timer = [System.Diagnostics.Stopwatch]::new()
    try {
        $connection = Open-PassMgrCdc
        $result.Pong = $true
        $port = $connection.Port
        $timer.Start()
        $port.Write($frame, 0, $frame.Length)
        $port.BaseStream.Flush()
        $result.Outcome = 'UNKNOWN'
        while ($timer.ElapsedMilliseconds -lt 5000) {
            try {
                $line = $port.ReadLine().TrimEnd([char]13)
            }
            catch [System.TimeoutException] { continue }
            if ($line -ceq "PASSMGR-RX-ACK 1 $($body.Length)") {
                $result.AckMs = $timer.Elapsed.TotalMilliseconds
                $port.Dispose()
                $connection = $null
                $result.Outcome = 'ACK'
                break
            }
            if ($line -match '^PASSMGR-RX-NAK 1 ([A-Z_]+)$') {
                $result.Outcome = 'NAK'
                $result.Nak = $Matches[1]
                break
            }
            if ($line -match '^PASSMGR-RX-ACK ') {
                $result.Outcome = 'INVALID_ACK'
                break
            }
            if ($line -match '^(CDC |RX )') { Write-Host $line }
        }
        if ($result.Outcome -eq 'UNKNOWN') { $result.Outcome = 'ACK_TIMEOUT_UNKNOWN' }
    }
    catch {
        $result.Error = $_.Exception.Message
        if ($result.Pong) { $result.Outcome = 'IO_ERROR_UNKNOWN' }
        else { $result.Outcome = 'OPEN_OR_PONG_FAILED' }
    }
    finally {
        if ($null -ne $connection) { $connection.Port.Dispose() }
        $timer.Stop()
    }
    Write-Host "$marker : $($result.Outcome), ACK ms=$($result.AckMs), NAK=$($result.Nak) $($result.Error)"
    $result.Manual = Read-Host 'Check the app buffer and BLE diagnostics: OK, MISSING or INTERRUPTED'
    $results.Add($result)
    if ($result.Outcome -ne 'ACK' -or $result.Manual -cne 'OK') {
        Write-Host 'Stopped without retransmission. Inspect the app buffer; a missing ACK is an unknown outcome.'
        break
    }
}

$latencies = @($results | Where-Object { $_.Outcome -eq 'ACK' } | ForEach-Object { $_.AckMs })
$results | Format-Table Marker, Pong, Outcome, AckMs, Nak, Manual, Error -AutoSize
Write-Host "Completed $($results.Count)/$Count trials."
if ($latencies.Count -gt 0) {
    $stats = $latencies | Measure-Object -Minimum -Average -Maximum
    Write-Host ('ACK ms min={0:F3}, mean={1:F3}, max={2:F3}' -f $stats.Minimum, $stats.Average, $stats.Maximum)
}
Write-Host ('NAK={0}; ACK timeout={1}; Interrupted (manual)={2}; missing marker (manual)={3}' -f
    @($results | Where-Object { $_.Outcome -eq 'NAK' }).Count,
    @($results | Where-Object { $_.Outcome -eq 'ACK_TIMEOUT_UNKNOWN' }).Count,
    @($results | Where-Object { $_.Manual -ceq 'INTERRUPTED' }).Count,
    @($results | Where-Object { $_.Manual -ceq 'MISSING' }).Count)
if ($results.Count -eq $Count -and @($results | Where-Object { $_.Outcome -ne 'ACK' -or $_.Manual -cne 'OK' }).Count -eq 0) {
    $finalProbe = Open-PassMgrCdc
    $finalProbe.Port.Dispose()
    Write-Host 'Final PASSMGR-PONG 1.4 verified. Check that every numbered marker remains in the app buffer.'
}
