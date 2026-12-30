@echo off
rem Hand off to a dedicated PowerShell window so Ctrl+C never triggers Cmd's Y/N prompt.
cd /d "%~dp0"
start "" powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0start.ps1"
exit /b 0
