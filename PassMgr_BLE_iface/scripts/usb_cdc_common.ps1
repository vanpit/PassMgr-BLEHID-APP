$ErrorActionPreference = 'Stop'

function Get-PassMgrPortDevices {
    param([Parameter(Mandatory)] [ValidateSet('01', '00')] [string] $Interface)

    foreach ($device in Get-PnpDevice -PresentOnly | Where-Object { $_.Class -eq 'Ports' }) {
        $pattern = "(?i)VID_303A&PID_(?:1001|82C1)&MI_$Interface(?:&|\\|$)"
        if ($device.InstanceId -notmatch $pattern) { continue }
        $hardwareIds = (Get-PnpDeviceProperty -InstanceId $device.InstanceId `
            -KeyName 'DEVPKEY_Device_HardwareIds' -ErrorAction Stop).Data
        if (@($hardwareIds | Where-Object { $_ -match $pattern }).Count -eq 0) { continue }
        if ($device.FriendlyName -notmatch '\((COM\d+)\)\s*$') {
            throw "Cannot read the COM port number for '$($device.FriendlyName)'."
        }
        $portName = $Matches[1]
        $parent = (Get-PnpDeviceProperty -InstanceId $device.InstanceId `
            -KeyName 'DEVPKEY_Device_Parent' -ErrorAction Stop).Data
        $serial = ($parent -split '\\')[-1] -replace ':', ''
        [pscustomobject]@{
            PortName = $portName
            FriendlyName = $device.FriendlyName
            InstanceId = $device.InstanceId
            Serial = $serial.ToUpperInvariant()
        }
    }
}

function Open-PassMgrCdc {
    $candidates = @(Get-PassMgrPortDevices -Interface '01')
    if ($candidates.Count -eq 0) {
        throw 'PassMgr USB CDC interface not found (VID 303A, PID 1001/82C1, MI_01).'
    }
    if ($candidates.Count -gt 1) {
        $names = ($candidates | ForEach-Object { "$($_.FriendlyName) [$($_.PortName)]" }) -join ', '
        throw "Multiple PassMgr interfaces found: $names. Disconnect other dongles and retry."
    }
    $candidate = $candidates[0]
    $port = [System.IO.Ports.SerialPort]::new(
        $candidate.PortName, 115200, [System.IO.Ports.Parity]::None, 8,
        [System.IO.Ports.StopBits]::One
    )
    $port.ReadTimeout = 150
    $port.WriteTimeout = 1000
    $port.Handshake = [System.IO.Ports.Handshake]::None
    $port.DtrEnable = $true
    $port.RtsEnable = $false
    try {
        try {
            $port.Open()
        }
        catch [System.UnauthorizedAccessException] {
            throw "Port $($candidate.PortName) is busy or access was denied. Close other serial applications and retry."
        }
        catch [System.IO.IOException] {
            throw "Cannot open port $($candidate.PortName): $($_.Exception.Message)"
        }
        Start-Sleep -Milliseconds 500
        $port.DiscardInBuffer()
        $ping = [System.Text.Encoding]::ASCII.GetBytes("PASSMGR-PING`n")
        $port.Write($ping, 0, $ping.Length)
        $timer = [System.Diagnostics.Stopwatch]::StartNew()
        while ($timer.ElapsedMilliseconds -lt 1800) {
            try {
                if ($port.ReadLine().TrimEnd([char]13) -ceq 'PASSMGR-PONG 1.4') {
                    return [pscustomobject]@{ Device = $candidate; Port = $port }
                }
            }
            catch [System.TimeoutException] { }
        }
        throw "Port $($candidate.PortName) did not identify as PassMgr 1.4 within 1800 ms."
    }
    catch {
        $port.Dispose()
        throw
    }
}
