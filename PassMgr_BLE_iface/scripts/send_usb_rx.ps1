param(
    [string] $Text = "Zażółć gęślą jaźń.`r`nDruga linia.`r`nTabulator:`tkoniec."
)

$ErrorActionPreference = 'Stop'
$probeTimeoutMs = 1800
$utf8 = [System.Text.UTF8Encoding]::new($false)

$candidates = foreach ($device in Get-PnpDevice -Class Ports -PresentOnly) {
    if ($device.InstanceId -notmatch '(?i)VID_303A&PID_(?:1001|82C1)&MI_01(?:&|\\|$)') {
        continue
    }
    $hardwareIds = (Get-PnpDeviceProperty -InstanceId $device.InstanceId `
        -KeyName 'DEVPKEY_Device_HardwareIds' -ErrorAction Stop).Data
    $matchesHardwareId = @($hardwareIds | Where-Object {
        $_ -match '(?i)VID_303A&PID_(?:1001|82C1)&MI_01(?:&|\\|$)'
    }).Count -gt 0
    if (-not $matchesHardwareId) { continue }

    if ($device.FriendlyName -notmatch '\((COM\d+)\)\s*$') {
        throw "Znaleziono interfejs PassMgr '$($device.FriendlyName)', ale nie można odczytać z jego FriendlyName numeru COM."
    }

    [pscustomobject]@{
        PortName = $Matches[1]
        FriendlyName = $device.FriendlyName
        InstanceId = $device.InstanceId
    }
}
$candidates = @($candidates)

if ($candidates.Count -eq 0) {
    throw 'Nie znaleziono podłączonego interfejsu USB CDC PassMgr (VID 303A, PID 1001/82C1, MI_01).'
}
if ($candidates.Count -gt 1) {
    $names = ($candidates | ForEach-Object { "$($_.FriendlyName) [$($_.PortName)]" }) -join ', '
    throw "Wykryto kilka interfejsów PassMgr: $names. Nie wybieram urządzenia arbitralnie; odłącz pozostałe dongle i ponów próbę."
}

$candidate = $candidates[0]
$port = [System.IO.Ports.SerialPort]::new(
    $candidate.PortName,
    115200,
    [System.IO.Ports.Parity]::None,
    8,
    [System.IO.Ports.StopBits]::One
)
$port.ReadTimeout = 150
$port.WriteTimeout = 1000
$port.Handshake = [System.IO.Ports.Handshake]::None
$port.DtrEnable = $true
$port.RtsEnable = $false
$identified = $false

try {
    try {
        $port.Open()
    }
    catch [System.UnauthorizedAccessException] {
        throw "Port $($candidate.PortName) jest zajęty lub brak uprawnień. Zamknij aplikację korzystającą z portu i ponów próbę."
    }
    catch [System.IO.IOException] {
        throw "Nie można otworzyć portu $($candidate.PortName): $($_.Exception.Message)"
    }

    Start-Sleep -Milliseconds 500
    $port.DiscardInBuffer()
    $ping = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-PING`n")
    $port.Write($ping, 0, $ping.Length)

    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($timer.ElapsedMilliseconds -lt $probeTimeoutMs) {
        try {
            $line = $port.ReadLine().TrimEnd([char]13)
            if ($line -ceq 'PASSMGR-PONG 1.3') {
                $identified = $true
                break
            }
            # Ignore boot and diagnostic lines; they share the CDC stream.
        }
        catch [System.TimeoutException] {
            # Keep waiting until the overall identity-probe timeout expires.
        }
    }

    if (-not $identified) {
        throw "Port $($candidate.PortName) nie potwierdził tożsamości w ciągu $probeTimeoutMs ms (oczekiwano PASSMGR-PONG 1.3)."
    }

    $body = $utf8.GetBytes($Text)
    if ($body.Length -gt 32768) {
        throw "Wiadomość ma $($body.Length) bajtów; maksymalny rozmiar to 32768 bajtów."
    }

    $header = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-RX 1 $($body.Length)`n")
    $frame = [byte[]]::new($header.Length + $body.Length)
    [Array]::Copy($header, 0, $frame, 0, $header.Length)
    [Array]::Copy($body, 0, $frame, $header.Length, $body.Length)
    $port.Write($frame, 0, $frame.Length)
    $port.BaseStream.Flush()
    Write-Host "Wysłano $($body.Length) bajtów UTF-8 do potwierdzonego urządzenia PassMgr na $($candidate.PortName)."
}
finally {
    $port.Dispose()
}
