param(
    [string] $Text = "Zażółć gęślą jaźń.`r`nDruga linia.`r`nTabulator:`tkoniec."
)

$ErrorActionPreference = 'Stop'
$vendorId = '303A'
$productIds = @('82C1', '1001')
$productIdPattern = $productIds -join '|'
$cdcInterface = 'MI_01'
$probeTimeoutMs = 1800
$serialPorts = @(Get-CimInstance -ClassName Win32_SerialPort | Where-Object {
    $_.PNPDeviceID -match "VID_$vendorId&PID_(?:$productIdPattern)&" -and
    $_.PNPDeviceID -match "&$cdcInterface(?:\\|$)"
})

if ($serialPorts.Count -eq 0) {
    throw "Nie znaleziono interfejsu USB CDC PassMgr (VID $vendorId, PID $($productIds -join '/'), $cdcInterface)."
}

$verified = [System.Collections.Generic.List[System.IO.Ports.SerialPort]]::new()
$busyPorts = [System.Collections.Generic.List[string]]::new()
$unidentifiedPorts = [System.Collections.Generic.List[string]]::new()
$utf8 = [System.Text.UTF8Encoding]::new($false)

foreach ($candidate in $serialPorts) {
    $port = [System.IO.Ports.SerialPort]::new(
        $candidate.DeviceID,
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

    try {
        $port.Open()
        Start-Sleep -Milliseconds 500
        $port.DiscardInBuffer()
        $port.Write([System.Text.Encoding]::ASCII.GetBytes("PASSMGR-PING`n"), 0, 13)
        $timer = [System.Diagnostics.Stopwatch]::StartNew()
        $identified = $false
        while ($timer.ElapsedMilliseconds -lt $probeTimeoutMs) {
            try {
                if ($port.ReadLine().TrimEnd([char]13) -ceq 'PASSMGR-PONG 1.3') {
                    $identified = $true
                    break
                }
            }
            catch [System.TimeoutException] {
            }
        }
        if ($identified) {
            $verified.Add($port)
        }
        else {
            $unidentifiedPorts.Add($candidate.DeviceID)
            $port.Dispose()
        }
    }
    catch [System.UnauthorizedAccessException] {
        $busyPorts.Add("$($candidate.DeviceID) (zajęty lub brak dostępu)")
        $port.Dispose()
    }
    catch [System.IO.IOException] {
        $busyPorts.Add("$($candidate.DeviceID) (port niedostępny)")
        $port.Dispose()
    }
}

if ($serialPorts.Count -gt 1) {
    $names = ($verified | ForEach-Object { $_.PortName }) -join ', '
    $verified | ForEach-Object { $_.Dispose() }
    throw "Wykryto wiele zgodnych interfejsów USB (potwierdzone: $names; niedostępne: $($busyPorts -join ', ')). Nie wybieram urządzenia automatycznie; odłącz pozostałe dongle i ponów próbę."
}
if ($verified.Count -eq 0) {
    if ($busyPorts.Count -gt 0) {
        throw "Nie można potwierdzić PassMgr. Port zajęty lub niedostępny: $($busyPorts -join ', '). Zamknij monitor portu szeregowego i ponów próbę."
    }
    throw "Znaleziono interfejs USB CDC, ale nie otrzymano PASSMGR-PONG 1.3. Porty: $($unidentifiedPorts -join ', ')."
}

$port = $verified[0]
try {
    $body = $utf8.GetBytes($Text)
    if ($body.Length -gt 32768) {
        throw "Wiadomość ma $($body.Length) bajtów; maksymalny rozmiar to 32768 bajtów."
    }
    $header = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-RX 1 $($body.Length)`n")
    $frame = [byte[]]::new($header.Length + $body.Length)
    [Array]::Copy($header, 0, $frame, 0, $header.Length)
    [Array]::Copy($body, 0, $frame, $header.Length, $body.Length)
    $port.Write($frame, 0, $frame.Length)
    Write-Host "Wysłano $($body.Length) bajtów UTF-8 do potwierdzonego urządzenia PassMgr na $($port.PortName)."
}
finally {
    $port.Dispose()
}
