@echo off
rem Builds CustomRemote.exe with the C# compiler that ships with Windows. No SDK needed.
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" (echo Could not find %FW%\csc.exe & exit /b 1)
schtasks /End /TN "Remote keep-alive" >nul 2>&1
taskkill /im CustomRemote.exe /f >nul 2>&1
ping -n 2 127.0.0.1 >nul
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /out:"%~dp0CustomRemote.exe" ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.Management.dll ^
  /r:"%FW%\WPF\PresentationFramework.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\WindowsBase.dll" ^
  "%~dp0src\Core.cs" "%~dp0src\Clip.cs" "%~dp0src\App.cs"
if errorlevel 1 exit /b 1
echo Built %~dp0CustomRemote.exe

rem The small agent that host-setup installs on each remote PC.
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /out:"%~dp0host\CustomRemoteHost.exe" /r:System.Windows.Forms.dll ^
  "%~dp0src\Clip.cs" "%~dp0src\Host.cs"
if errorlevel 1 exit /b 1
echo Built %~dp0host\CustomRemoteHost.exe
