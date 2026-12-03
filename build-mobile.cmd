@echo off
rem Runs build-mobile.ps1 without changing the system execution policy (bypass for this run only).
rem Usage: build-mobile.cmd [-WithData] [-SkipApk] [-OutDir <dossier>] [-NoDrive] [-DriveDir <dossier>] [-AllowPartial] [-DryRun]   (or double-click: APK only)
rem   -WithData also packs the PC's data (old way, never for a phone linked to the hub). -SkipData: accepted, changes nothing now.
rem   -AllowPartial builds from a tree missing commits of dev: to avoid. See build-mobile.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build-mobile.ps1" %*
echo.
pause
