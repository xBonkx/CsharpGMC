@echo off
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%LOCALAPPDATA%\GmcSmetaS01Setup\Update-S01.ps1"
set "S01_UPDATE_EXIT=%ERRORLEVEL%"
echo.
pause
exit /b %S01_UPDATE_EXIT%
