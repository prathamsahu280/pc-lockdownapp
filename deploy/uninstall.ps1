<#
  uninstall.ps1 - cleanly removes DesignerLockdown and RETURNS THE MACHINE TO NORMAL.
  Run AS ADMINISTRATOR. It reverts every enforced setting (USB block, firewall, proxy, policies)
  BEFORE deleting the service, so nothing is left locked down.
#>
#Requires -RunAsAdministrator
param(
  [string]$InstallDir = "C:\Program Files\DesignerLockdown",
  [switch]$KeepLogs
)
$ErrorActionPreference = "SilentlyContinue"
$svc = "DesignerLockdownSvc"
$svcExe = Join-Path $InstallDir "DesignerLockdown.Service.exe"

Write-Host "== DesignerLockdown uninstall ==" -ForegroundColor Cyan

# 1) Revert all enforced changes first (while the binaries still exist).
if (Test-Path $svcExe) {
  Write-Host "Reverting enforced settings ..."
  & $svcExe revert
}

# 2) Stop + delete the service.
if (Get-Service $svc -ErrorAction SilentlyContinue) {
  sc.exe stop $svc | Out-Null; Start-Sleep 2
  sc.exe delete $svc | Out-Null
}

# 3) Remove the watchdog task and the login-gate autostart.
schtasks /Delete /TN "DesignerLockdown Watchdog" /F | Out-Null
Remove-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "DesignerLockdownGate" -ErrorAction SilentlyContinue

# 4) Remove files.
if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
if (-not $KeepLogs) { Remove-Item (Join-Path $env:ProgramData "DesignerLockdown") -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host "Removed. A reboot is recommended to clear any in-memory policy caches." -ForegroundColor Green
