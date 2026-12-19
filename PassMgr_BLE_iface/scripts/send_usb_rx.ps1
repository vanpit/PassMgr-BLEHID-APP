param(
    [string] $Text = "Zażółć gęślą jaźń.`r`nDruga linia.`r`nTabulator:`tkoniec."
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
