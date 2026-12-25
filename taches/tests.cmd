@echo off
rem Double-clic, ou depuis un terminal : taches\tests.cmd   (explications : taches\LISEZ-MOI.md)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\tests.ps1" %*
set CODE=%ERRORLEVEL%
echo.
pause
exit /b %CODE%
