@echo off
rem Runs build-mobile.ps1 without changing the system execution policy (bypass for this run only).
rem Usage: build-mobile.cmd [-SkipApk] [-SkipData] [-OutDir <dossier>] [-NoDrive] [-DriveDir <dossier>] [-AllowPartial]   (or double-click)
rem   -AllowPartial builds from a tree missing commits of dev: to avoid. See build-mobile.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-mobile.ps1" %*
echo.
pause
