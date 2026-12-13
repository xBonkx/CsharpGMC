@echo off
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Memory-Pressure.ps1" -MiB 512 -Seconds 300
pause
