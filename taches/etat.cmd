@echo off
rem Double-clic, ou depuis un terminal : taches\etat.cmd   (explications : taches\LISEZ-MOI.md)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\etat.ps1" %*
set CODE=%ERRORLEVEL%
echo.
pause
exit /b %CODE%
