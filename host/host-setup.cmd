@echo off
rem Run this once on each PC you want to view from your main PC. Keep host-setup.ps1 next to it.
net session >nul 2>&1
if errorlevel 1 (
  echo Asking for administrator rights...
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0host-setup.ps1"
