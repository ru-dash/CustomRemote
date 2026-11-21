# Adds a virtual screen to this PC so CustomRemote can show a desktop that is exactly the
# shape of the space on your main PC (no black gaps at the sides).
# Run add-virtual-screen.cmd (not this file). Needs administrator rights.
#
# Uses the open-source Virtual Display Driver (github.com/VirtualDrivers/Virtual-Display-Driver).
# To remove it later: Device Manager > Display adapters > Virtual Display Driver > Uninstall device.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'

$driverDir = 'C:\VirtualDisplayDriver'          # the driver reads its settings from here
$settings  = Join-Path $driverDir 'vdd_settings.xml'
$hardware  = 'Root\MttVDD'

function Get-Vdd { Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $hardware } }

# Sizes to offer: this file is written by CustomRemote on the main PC (its monitors, with
# and without the taskbar). Standard sizes are always included.
$sizes = @('1920x1080', '2560x1440', '3840x2160')
$list = Join-Path $PSScriptRoot 'screen-sizes.txt'
if (Test-Path $list) { $sizes += Get-Content $list | Where-Object { $_ -match '^\d+x\d+$' } }
else { Write-Host 'Note: screen-sizes.txt not found; only standard sizes will be available.' }
$sizes = $sizes | Select-Object -Unique

$work = Join-Path $env:TEMP 'CustomRemote-vdd'
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null

$installed = [bool](Get-Vdd)
if (-not $installed) {
    Write-Host 'Downloading the virtual screen driver...'
    $release = Invoke-RestMethod 'https://api.github.com/repos/VirtualDrivers/Virtual-Display-Driver/releases/latest' -Headers @{ 'User-Agent' = 'setup-script' }
    $asset = $release.assets | Where-Object { $_.name -like 'VirtualDisplayDriver-x86*Driver.Only.zip' } | Select-Object -First 1
    if (-not $asset) { throw 'Could not find the driver download in the latest Virtual Display Driver release.' }
    Invoke-WebRequest $asset.browser_download_url -OutFile "$work\driver.zip"
    Expand-Archive "$work\driver.zip" -DestinationPath "$work\driver" -Force
    $inf = Get-ChildItem "$work\driver" -Recurse -Filter 'MttVDD.inf' | Select-Object -First 1
    if (-not $inf) { throw 'The driver download did not contain MttVDD.inf.' }

    New-Item -ItemType Directory -Force $driverDir | Out-Null
    Copy-Item (Join-Path $inf.DirectoryName '*') $driverDir -Recurse -Force
}
if (-not (Test-Path $settings)) { throw "Missing $settings; cannot configure the virtual screen." }

# Settings: one virtual monitor, and make sure every size we need is in its list.
[xml]$xml = Get-Content $settings
$xml.vdd_settings.monitors.count = '1'
$resolutions = $xml.vdd_settings.resolutions
foreach ($size in $sizes) {
    $w, $h = $size -split 'x'
    $exists = $resolutions.resolution | Where-Object { $_.width -eq $w -and $_.height -eq $h }
    if ($exists) { continue }
    foreach ($rate in 60, 120) {
        $node = $xml.CreateElement('resolution')
        foreach ($pair in @(@('width', $w), @('height', $h), @('refresh_rate', "$rate"))) {
            $child = $xml.CreateElement($pair[0]); $child.InnerText = $pair[1]; $node.AppendChild($child) | Out-Null
        }
        $resolutions.AppendChild($node) | Out-Null
    }
}
$xml.Save($settings)

if (-not $installed) {
    Write-Host 'Installing the driver...'
    # Trust the driver's publisher so Windows installs it without a prompt.
    $cat = Join-Path $driverDir 'mttvdd.cat'
    $cert = (Get-AuthenticodeSignature $cat).SignerCertificate
    if (-not $cert) { throw 'The driver package is not signed; stopping.' }
    $store = New-Object Security.Cryptography.X509Certificates.X509Store('TrustedPublisher', 'LocalMachine')
    $store.Open('ReadWrite'); $store.Add($cert); $store.Close()

    Invoke-WebRequest 'https://github.com/nefarius/nefcon/releases/download/v1.14.0/nefcon_v1.14.0.zip' -OutFile "$work\nefcon.zip"
    Expand-Archive "$work\nefcon.zip" -DestinationPath "$work\nefcon" -Force
    $nefcon = Get-ChildItem "$work\nefcon" -Recurse -Filter 'nefconw.exe' | Where-Object { $_.FullName -match 'x64' } | Select-Object -First 1
    if (-not $nefcon) { throw 'Could not find the driver installer tool (nefconw.exe).' }
    $p = Start-Process $nefcon.FullName -ArgumentList 'install', "`"$driverDir\MttVDD.inf`"", "`"$hardware`"" -Wait -PassThru
    Start-Sleep -Seconds 5
    if (-not (Get-Vdd)) { throw "The driver did not install (installer exit code $($p.ExitCode)). The Microsoft Visual C++ Redistributable may be missing." }
} else {
    Write-Host 'Virtual screen already installed; reloading it with the updated sizes...'
    $dev = Get-Vdd | Select-Object -First 1
    Disable-PnpDevice -InstanceId $dev.InstanceId -Confirm:$false
    Start-Sleep -Seconds 2
    Enable-PnpDevice -InstanceId $dev.InstanceId -Confirm:$false
    Start-Sleep -Seconds 4
}

# Windows adds the new screen as an extension of the desktop. Switch back to this PC's own
# monitor only; CustomRemote turns the virtual screen on by itself when you connect to it.
Start-Process "$env:WINDIR\System32\DisplaySwitch.exe" -ArgumentList '/internal' -Wait
Start-Sleep -Seconds 4
$active = @(Get-CimInstance -Namespace root\wmi -ClassName WmiMonitorBasicDisplayParams -ErrorAction SilentlyContinue | Where-Object Active)
if ($active.Count -gt 0 -and -not ($active | Where-Object { $_.InstanceName -notmatch 'MTT' })) {
    # Only the virtual screen is on: flip to the other one.
    Start-Process "$env:WINDIR\System32\DisplaySwitch.exe" -ArgumentList '/external' -Wait
}

# Restart the streaming engine so it lists the new screen.
if (Get-Service SunshineService -ErrorAction SilentlyContinue) { Restart-Service SunshineService -Force }

Write-Host ''
Write-Host "Virtual screen ready. Sizes: $($sizes -join ', ')"
Write-Host 'If this PC''s own monitor is blank, press Windows+P and choose "PC screen only" or "Second screen only".'
Write-Host 'In CustomRemote on your main PC, this PC now has a "Virtual screen" button.'
