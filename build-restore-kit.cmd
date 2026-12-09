@echo off
rem Runs build-restore-kit.ps1 without changing the system execution policy (bypass for this run only).
rem Usage: build-restore-kit.cmd [-Server <adresse>] [-NoSend] [-AllowPartial]   (or double-click: build and send)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-restore-kit.ps1" %*
echo.
pause
