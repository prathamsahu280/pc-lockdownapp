<#
  revert-all.ps1 - EMERGENCY / STANDALONE UNDO for DesignerLockdown.

  Removes EVERYTHING the app can change, even if the service is broken, half-installed, or already
  deleted. It does NOT need the app binaries. Safe to run repeatedly. Run in an ELEVATED PowerShell
  (right-click PowerShell -> Run as administrator).

  Use this if you tested on a real PC (not a VM) and want the machine back to normal:
  internet, USB write, Task Manager, printers, proxy - all restored.

    powershell -ExecutionPolicy Bypass -File .\revert-all.ps1
#>
#Requires -RunAsAdministrator
$ErrorActionPreference = "SilentlyContinue"
$svc = "DesignerLockdownSvc"
Write-Host "== DesignerLockdown - FULL REVERT ==" -ForegroundColor Cyan
$count = 0

# 1) Service, watchdog task, and login-gate autostart
if (Get-Service $svc -ErrorAction SilentlyContinue) {
  sc.exe stop $svc | Out-Null; Start-Sleep 2; sc.exe delete $svc | Out-Null
  Write-Host "  removed service"; $count++
}
if (schtasks /Query /TN "DesignerLockdown Watchdog" 2>$null) {
  schtasks /Delete /TN "DesignerLockdown Watchdog" /F | Out-Null; Write-Host "  removed watchdog task"; $count++
}
Remove-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "DesignerLockdownGate" -ErrorAction SilentlyContinue

# 2) Machine-wide policy keys (HKLM)
$hklm = @(
  @{ P = "SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices"; Key = $true }   # USB/MTP/CD read-only
  @{ P = "SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer"; N = "NoCDBurning" }
  @{ P = "SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer"; N = "NoAddPrinter" }
  @{ P = "SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";   N = "NoConnectedUser" }
  @{ P = "SOFTWARE\Policies\Microsoft\Windows\System"; N = "AllowCrossDeviceClipboard" }
  @{ P = "SOFTWARE\Policies\Microsoft\Windows\System"; N = "EnableCdp" }
  @{ P = "SOFTWARE\Policies\Microsoft\Windows\System"; N = "EnableMmx" }
  @{ P = "SOFTWARE\Policies\Microsoft\Windows\OneDrive"; N = "DisableFileSyncNGSC" }
  @{ P = "SOFTWARE\Policies\Microsoft\Windows NT\DNSClient"; N = "DoHPolicy" }
  @{ P = "SOFTWARE\Policies\Microsoft\Edge";  N = "DnsOverHttpsMode" }
  @{ P = "SOFTWARE\Policies\Google\Chrome";   N = "DnsOverHttpsMode" }
)
foreach ($e in $hklm) {
  $full = "HKLM:\$($e.P)"
  if ($e.Key) { if (Test-Path $full) { Remove-Item $full -Recurse -Force; $count++ } }
  else { if ((Get-ItemProperty $full -Name $e.N -ErrorAction SilentlyContinue)) { Remove-ItemProperty $full -Name $e.N -Force; $count++ } }
}
Write-Host "  cleared machine policy keys"

# 3) Per-user keys for EVERY loaded user hive (Task Manager, printers, remote-tool blocklist, proxy)
Get-ChildItem "Registry::HKEY_USERS" |
  Where-Object { $_.PSChildName -match '^S-1-5-21-' -and $_.PSChildName -notmatch '_Classes$' } |
  ForEach-Object {
    $b = "Registry::HKEY_USERS\$($_.PSChildName)"
    Remove-Item        "$b\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\DisallowRun" -Recurse -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty "$b\Software\Microsoft\Windows\CurrentVersion\Policies\System"   -Name DisableTaskMgr -ErrorAction SilentlyContinue
    Remove-ItemProperty "$b\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" -Name NoAddPrinter   -ErrorAction SilentlyContinue
    Remove-ItemProperty "$b\Software\Microsoft\Windows\CurrentVersion\Policies\Explorer" -Name DisallowRun    -ErrorAction SilentlyContinue
    Set-ItemProperty    "$b\Software\Microsoft\Windows\CurrentVersion\Internet Settings" -Name ProxyEnable -Value 0 -ErrorAction SilentlyContinue
    Remove-ItemProperty "$b\Software\Microsoft\Windows\CurrentVersion\Internet Settings" -Name ProxyServer   -ErrorAction SilentlyContinue
    Remove-ItemProperty "$b\Software\Microsoft\Windows\CurrentVersion\Internet Settings" -Name ProxyOverride -ErrorAction SilentlyContinue
  }
Write-Host "  cleared per-user keys + restored proxy"

# 4) Firewall: remove our rules and restore the Windows default (outbound = allow)
foreach ($r in @("DLK-Proxy-Out","DLK-DNS-UDP","DLK-DNS-TCP","DLK-Printer")) {
  netsh advfirewall firewall delete rule "name=$r" | Out-Null
}
netsh advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound | Out-Null
Write-Host "  restored firewall default (internet works again)"

# 4b) Firefox lockdown policy (we own distribution\policies.json)
foreach ($ff in @("$env:ProgramFiles\Mozilla Firefox\distribution\policies.json", "${env:ProgramFiles(x86)}\Mozilla Firefox\distribution\policies.json")) {
  if (Test-Path $ff) { Remove-Item $ff -Force -ErrorAction SilentlyContinue }
}
Write-Host "  cleared Firefox lockdown policy"

# 5) App files + data/logs
Remove-Item "C:\Program Files\DesignerLockdown" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:ProgramData "DesignerLockdown") -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "REVERT COMPLETE. Please REBOOT to clear any cached policy." -ForegroundColor Green
Write-Host "Restored: internet, USB write, Task Manager, printers, cloud sync, proxy." -ForegroundColor Green
