@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-F61HomeSeries.ps1" -HomeServer WIN-PJILKU9M5U1 -HomePort 14333 -SqlLogin
echo.
pause
