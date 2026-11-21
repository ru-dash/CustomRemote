@echo off
rem Run this on a remote PC (after host-setup.cmd) to give it a virtual screen that matches
rem your main PC's monitors exactly. Keep virtual-screen.ps1 and screen-sizes.txt next to it.
net session >nul 2>&1
if errorlevel 1 (
  echo Asking for administrator rights...
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "try { & '%~dp0virtual-screen.ps1' } catch { Write-Host ''; Write-Host ('Failed: ' + $_.Exception.Message) -ForegroundColor Red }; Write-Host ''; Read-Host 'Press Enter to close'"
