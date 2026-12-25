@echo off
rem Double-clic, ou depuis un terminal : taches\serveur.cmd   (explications : taches\LISEZ-MOI.md)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\serveur.ps1" %*
set CODE=%ERRORLEVEL%
echo.
pause
exit /b %CODE%
