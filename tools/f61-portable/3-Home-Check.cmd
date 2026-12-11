@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-F61.ps1" -Home -Mode Check
echo.
pause
