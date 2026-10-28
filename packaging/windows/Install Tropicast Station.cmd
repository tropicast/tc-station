@echo off
rem Tropicast Station setup (tc-station#103): double-click this file in the extracted ZIP.
rem It runs install-windows-msix.ps1 -Setup, which asks Windows for administrator permission,
rem trusts tropicast.cer and installs the MSIX next to it.
setlocal
cd /d "%~dp0"
if not exist "%~dp0install-windows-msix.ps1" goto extract
if not exist "%~dp0tropicast.cer" goto extract
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-windows-msix.ps1" -Setup
set "code=%errorlevel%"
if not "%TC_SETUP_NO_PAUSE%"=="1" pause
exit /b %code%

:extract
echo Extract the ZIP first: right-click it, choose "Extract all", then double-click
echo "Install Tropicast Station" in the extracted folder.
if not "%TC_SETUP_NO_PAUSE%"=="1" pause
exit /b 1
