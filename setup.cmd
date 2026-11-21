@echo off
rem One-time setup on the PC you view FROM: fetch Moonlight (portable), build, start.
setlocal
cd /d "%~dp0"

if exist "moonlight\Moonlight.exe" goto build
if exist "%ProgramFiles%\Moonlight Game Streaming\Moonlight.exe" goto build
echo Downloading the viewer (portable Moonlight)...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue';" ^
  "[Net.ServicePointManager]::SecurityProtocol='Tls12';" ^
  "$r = Invoke-RestMethod 'https://api.github.com/repos/moonlight-stream/moonlight-qt/releases/latest' -Headers @{'User-Agent'='setup-script'};" ^
  "$a = $r.assets | Where-Object { $_.name -like 'MoonlightPortable-x64-*.zip' } | Select-Object -First 1;" ^
  "if (-not $a) { throw 'No portable x64 zip in the latest Moonlight release' };" ^
  "Invoke-WebRequest $a.browser_download_url -OutFile moonlight.zip;" ^
  "Expand-Archive moonlight.zip -DestinationPath moonlight -Force; Remove-Item moonlight.zip"
if errorlevel 1 (echo Moonlight download failed. Install it from https://moonlight-stream.org instead. & pause & exit /b 1)

:build
call "%~dp0build.cmd" || (pause & exit /b 1)
rem Keep it running: start at sign-in, and check every minute that it is still there.
schtasks /Create /F /TN "Remote keep-alive" /SC MINUTE /MO 1 /TR "\"%~dp0CustomRemote.exe\" --hidden" >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v CustomRemote /t REG_SZ /d "\"%~dp0CustomRemote.exe\" --hidden" /f >nul
start "" "%~dp0CustomRemote.exe"
echo CustomRemote is running. Its window is open; the blue monitor icon in the tray brings it back.
