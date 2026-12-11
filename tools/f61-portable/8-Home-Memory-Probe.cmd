@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-F61HomeMemoryProbe.ps1"
set "F61_EXIT=%ERRORLEVEL%"
pause
exit /b %F61_EXIT%
