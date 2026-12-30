@echo off
rem Hand off to a dedicated PowerShell window so Ctrl+C never triggers Cmd's Y/N prompt.
echo Dev services started in a new PowerShell window. Press Ctrl+C there to stop (no Y needed).
start "" powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0dev-up.ps1" %*
exit /b 0
