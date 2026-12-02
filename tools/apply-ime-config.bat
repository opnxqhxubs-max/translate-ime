@echo off
chcp 65001 >nul
setlocal
set "SCRIPT=%~dp0tools\apply-rime-config.ps1"
if not exist "%SCRIPT%" set "SCRIPT=%~dp0apply-rime-config.ps1"
powershell -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT%"
echo.
pause
