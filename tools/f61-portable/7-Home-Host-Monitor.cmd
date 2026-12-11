@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Check-F61HomeSetup.ps1" -Role Host -MonitorSeconds 600
set "F61_EXIT=%ERRORLEVEL%"
pause
exit /b %F61_EXIT%
