param([switch] $Upload)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\usb_cdc_common.ps1"

$connection = Open-PassMgrCdc
$device = $connection.Device
$port = $connection.Port
try {
    if ($device.Serial -notmatch '^[0-9A-F]{12}$') {
        throw "Nie można jednoznacznie ustalić identyfikatora urządzenia $($device.FriendlyName)."
    }
    $previous = @(Get-PassMgrPortDevices -Interface '00')
    if (@($previous | Where-Object { $_.Serial -eq $device.Serial }).Count -ne 0) {
        throw 'Port bootloadera tego urządzenia jest już widoczny; nie można jednoznacznie wykryć zmiany.'
    }
    Write-Host "Wykryto $($device.FriendlyName), port $($device.PortName), identyfikator $($device.Serial)."
    if ((Read-Host 'Wpisać TAK, aby przełączyć urządzenie w bootloader') -cne 'TAK') {
        throw 'Anulowano przejście w bootloader.'
    }
    $command = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-BOOTLOADER`n")
    $port.Write($command, 0, $command.Length)
    $timer = [System.Diagnostics.Stopwatch]::StartNew()
    $acknowledged = $false
    while ($timer.ElapsedMilliseconds -lt 2500) {
        try {
            $line = $port.ReadLine().TrimEnd([char]13)
            if ($line -ceq 'PASSMGR-BOOTLOADER-OK') {
                $acknowledged = $true
                break
            }
            if ($line -ceq 'PASSMGR-ERROR BUSY') {
                throw 'Dongiel jest zajęty. Wyłącz odbiornik i zakończ wszystkie transfery.'
            }
            if ($line -ceq 'PASSMGR-ERROR BOOTLOADER_DISABLED') {
                throw 'Programowe wejście w bootloader jest wyłączone. Włącz je w Device Settings lub użyj przycisku BOOT przy podłączaniu dongla.'
            }
        }
        catch [System.TimeoutException] { }
    }
    if (-not $acknowledged) {
        throw 'Nie odebrano potwierdzenia bootloadera w ciągu 2500 ms.'
    }
}
finally {
    $port.Dispose()
}

$timer = [System.Diagnostics.Stopwatch]::StartNew()
$bootPort = $null
while ($timer.ElapsedMilliseconds -lt 15000) {
    $current = @(Get-PassMgrPortDevices -Interface '00')
    $new = @($current | Where-Object { $_.InstanceId -notin $previous.InstanceId })
    if ($new.Count -gt 1) {
        throw 'Wykryto kilka nowych portów bootloadera; nie wybieram urządzenia arbitralnie.'
    }
    if ($new.Count -eq 1) {
        if ($new[0].Serial -cne $device.Serial) {
            throw 'Nowy port bootloadera nie odpowiada identyfikatorowi wybranego dongla.'
        }
        $bootPort = $new[0]
        break
    }
    Start-Sleep -Milliseconds 250
}
if ($null -eq $bootPort) {
    throw 'Nie wykryto portu USB Serial/JTAG wybranego dongla w ciągu 15 sekund.'
}
Write-Host "Bootloader: $($bootPort.PortName) ($($bootPort.FriendlyName))."

if ($Upload) {
    $pio = Join-Path $env:USERPROFILE '.platformio\penv\Scripts\pio.exe'
    if (-not (Test-Path -LiteralPath $pio)) {
        throw "Nie znaleziono PlatformIO: $pio"
    }
    $project = Split-Path -Parent $PSScriptRoot
    & $pio run -d $project -t upload --upload-port $bootPort.PortName
    if ($LASTEXITCODE -ne 0) {
        throw "Wgrywanie firmware'u nie powiodło się (kod $LASTEXITCODE)."
    }
    $python = Join-Path $env:USERPROFILE '.platformio\penv\Scripts\python.exe'
    $esptool = Join-Path $env:USERPROFILE '.platformio\packages\tool-esptoolpy\esptool.py'
    if (-not (Test-Path -LiteralPath $python) -or -not (Test-Path -LiteralPath $esptool)) {
        throw 'Nie znaleziono narzędzia esptool do uruchomienia wgranego firmware; podłącz dongla ponownie bez BOOT.'
    }
    & $python $esptool --chip esp32s3 --port $bootPort.PortName `
        --before no_reset --after watchdog_reset run
    $restartExitCode = $LASTEXITCODE
    $timer.Restart()
    $runtime = @()
    while ($timer.ElapsedMilliseconds -lt 15000) {
        $runtime = @(Get-PassMgrPortDevices -Interface '01' |
            Where-Object { $_.Serial -ceq $device.Serial })
        if ($runtime.Count -gt 1) {
            throw 'Wykryto kilka interfejsów CDC tego urządzenia po wgraniu.'
        }
        if ($runtime.Count -eq 1) { break }
        Start-Sleep -Milliseconds 250
    }
    if ($runtime.Count -ne 1) {
        throw "Po restarcie (kod $restartExitCode) nie wykryto CDC. Odłącz i podłącz dongla bez BOOT."
    }
    $hid = @(Get-PnpDevice -Class HIDClass -PresentOnly | Where-Object {
        if ($_.Status -ne 'OK' -or
            $_.InstanceId -notmatch '(?i)^USB\\VID_303A&PID_(?:1001|82C1)&MI_00\\') {
            return $false
        }
        $parent = (Get-PnpDeviceProperty -InstanceId $_.InstanceId `
            -KeyName 'DEVPKEY_Device_Parent' -ErrorAction Stop).Data
        (($parent -split '\\')[-1] -replace ':', '').ToUpperInvariant() -ceq $device.Serial
    })
    if ($hid.Count -ne 1) {
        throw 'Po wgraniu nie wykryto jednoznacznie interfejsu HID tego dongla.'
    }
    $probe = Open-PassMgrCdc
    try {
        if ($probe.Device.Serial -cne $device.Serial) {
            throw 'Odpowiedź PONG pochodzi od innego urządzenia.'
        }
    }
    finally {
        $probe.Port.Dispose()
    }
    if ($restartExitCode -ne 0) {
        Write-Warning "Restart zwrócił kod $restartExitCode podczas zaniku portu; uruchomiony firmware potwierdzono przez CDC, HID i PONG."
    }
    Write-Host "Firmware uruchomiony: $($runtime[0].PortName)."
}
