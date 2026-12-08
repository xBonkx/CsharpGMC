@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0Collect-GmcClientCrash.ps1"
exit /b %errorlevel%
