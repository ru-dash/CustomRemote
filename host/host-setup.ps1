# CustomRemote host setup. Run host-setup.cmd (not this file) on each PC you want to view.
# Installs the streaming engine (Sunshine) silently and sets the password CustomRemote uses.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$exe = Join-Path $env:ProgramFiles 'Sunshine\sunshine.exe'

try {
    if (-not (Test-Path $exe)) {
        Write-Host 'Downloading the streaming engine...'
        [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
        $release = Invoke-RestMethod 'https://api.github.com/repos/LizardByte/Sunshine/releases/latest' -Headers @{ 'User-Agent' = 'setup-script' }
        $asset = $release.assets | Where-Object { $_.name -match 'Windows.*AMD64.*installer\.(msi|exe)$' } | Select-Object -First 1
        if (-not $asset) { throw 'No Windows installer found in the latest Sunshine release.' }
        $file = Join-Path $env:TEMP $asset.name
        Invoke-WebRequest $asset.browser_download_url -OutFile $file

        Write-Host 'Installing...'
        if ($file -like '*.msi') {
            $p = Start-Process msiexec.exe -ArgumentList '/i', "`"$file`"", '/qn', '/norestart' -Wait -PassThru
        } else {
            $p = Start-Process $file -ArgumentList '/S' -Wait -PassThru
        }
        if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { throw "The installer failed (exit code $($p.ExitCode))." }
        if (-not (Test-Path $exe)) { throw "Installed, but $exe was not found." }
    }

    Write-Host ''
    $password = Read-Host 'Choose a password for this PC (you will type it once in CustomRemote on your main PC)'
    if (-not $password) { throw 'A password is required.' }
    & $exe --creds customremote $password | Out-Null

    # Clipboard sharing: a small agent that starts with Windows and talks only to a
    # CustomRemote that knows this PC's password.
    $agent = Join-Path $PSScriptRoot 'CustomRemoteHost.exe'
    if (Test-Path $agent) {
        $dir = Join-Path $env:ProgramFiles 'CustomRemote'
        New-Item -ItemType Directory -Force $dir | Out-Null
        Get-Process CustomRemoteHost -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Milliseconds 500
        Copy-Item $agent $dir -Force
        $kdf = New-Object Security.Cryptography.Rfc2898DeriveBytes($password, [Text.Encoding]::UTF8.GetBytes('CustomRemote.clipboard.v1'), 20000)
        [IO.File]::WriteAllText((Join-Path $dir 'clip.key'), [Convert]::ToBase64String($kdf.GetBytes(64)))
        Set-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run' -Name CustomRemoteHost -Value "`"$dir\CustomRemoteHost.exe`""
        Get-NetFirewallRule -DisplayName 'CustomRemote clipboard' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        New-NetFirewallRule -DisplayName 'CustomRemote clipboard' -Direction Inbound -Protocol TCP -LocalPort 47995 -Action Allow -Profile Any | Out-Null
        Start-Process (Join-Path $dir 'CustomRemoteHost.exe')
        Write-Host 'Clipboard sharing is set up.'
    } else {
        Write-Host 'Clipboard sharing skipped: CustomRemoteHost.exe is not next to this script.'
    }

    $service = Get-Service SunshineService -ErrorAction SilentlyContinue
    if ($service) { Restart-Service SunshineService -Force } else { Write-Host 'Note: the Sunshine service was not found; restart this PC to finish.' }

    $ips = Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.PrefixOrigin -in 'Dhcp', 'Manual' } | Select-Object -ExpandProperty IPAddress
    Write-Host ''
    Write-Host "Done. This PC is '$env:COMPUTERNAME' at $($ips -join ', ')."
    Write-Host 'On your main PC, open CustomRemote, click Find PCs, and add it with the password you just chose.'
}
catch {
    Write-Host ''
    Write-Host "Setup failed: $($_.Exception.Message)" -ForegroundColor Red
}
Write-Host ''
Read-Host 'Press Enter to close'
