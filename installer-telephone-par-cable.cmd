@echo off
rem Installs the Akashic phone app over a USB cable (adb). See installer-telephone-par-cable.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0installer-telephone-par-cable.ps1" %*
echo.
pause
