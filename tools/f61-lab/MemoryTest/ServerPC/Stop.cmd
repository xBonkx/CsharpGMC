@echo off
type nul > "%~dp0STOP.flag"
echo Stop requested. Wait for RELEASED in the load window.
pause
