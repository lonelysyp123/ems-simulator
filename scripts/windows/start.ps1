#Requires -Version 5.1
<#
.SYNOPSIS
  EssSimulator Windows 启动器（由 start.bat 在新 PowerShell 窗口中调起）。

.DESCRIPTION
  直接由 PowerShell 托管程序进程，避免批处理在 Ctrl+C 停止时询问
  “终止批处理操作吗(Y/N)?”。程序退出后若存在 .restart 哨兵则自动重新拉起。
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $root 'EssSimulator.exe'
$restartFlag = Join-Path $root '.restart'
$url = 'http://localhost:5050'

try { $Host.UI.RawUI.WindowTitle = 'EssSimulator (B/S)' } catch { }
Set-Location -LiteralPath $root

if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host "错误: 找不到 EssSimulator.exe（$exe）" -ForegroundColor Red
    try { [void][Console]::ReadKey($true) } catch { }
    exit 1
}

Write-Host 'Starting EssSimulator (B/S architecture)...'
Write-Host "Web UI: $url"
Write-Host 'Modbus TCP ports: see appsettings.json -> Simulator.Protocol'
Write-Host '按 Ctrl+C 停止（无需再输入 Y）。'
Write-Host
try { Start-Process $url | Out-Null } catch { }

while ($true) {
    & $exe
    $exitCode = $LASTEXITCODE
    Write-Host

    if (Test-Path -LiteralPath $restartFlag) {
        Write-Host '[Restart] Reinitialize requested, restarting backend...'
        Remove-Item -LiteralPath $restartFlag -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        continue
    }

    if ($null -eq $exitCode) { $exitCode = 0 }
    Write-Host "Program exited (code $exitCode). Press any key to close."
    try { [void][Console]::ReadKey($true) } catch { }
    exit $exitCode
}
