<#
  emergency-unlock.ps1 - PANIC BUTTON. Makes this PC normal again.

  Stops the protection service, the watchdog and the login screen, turns enforcement off in the config, and
  restores normal internet (the firewall is left default-deny if the service was ever killed mid-flight).

  Settings and logs are NOT deleted - you can turn protection back on from the Owner Console afterwards.
  Run AS ADMINISTRATOR (3-EMERGENCY-UNLOCK.bat does that for you).
#>
#Requires -RunAsAdministrator
$ErrorActionPreference = "Continue"
$svc = "DesignerLockdownSvc"
$cfgPath = Join-Path $env:ProgramData "DesignerLockdown\config\policy.json"

Write-Host "Unlocking this PC..." -ForegroundColor Cyan

# 1) Turn enforcement OFF in the config so nothing re-applies the locks if the service ever runs again.
if (Test-Path $cfgPath) {
  try {
    $c = Get-Content $cfgPath -Raw | ConvertFrom-Json
    $c.Enforcement = $false
    $c | ConvertTo-Json -Depth 12 | Set-Content -Path $cfgPath -Encoding UTF8
    Write-Host "  enforcement turned OFF in config"
  } catch { Write-Host "  (could not edit config: $($_.Exception.Message))" -ForegroundColor Yellow }
}

# 2) Stop everything and stop it coming back.
try { Disable-ScheduledTask -TaskName "DesignerLockdown Watchdog" -ErrorAction Stop | Out-Null } catch {}
try { Stop-Service $svc -Force -ErrorAction Stop } catch {}
try { Set-Service $svc -StartupType Disabled -ErrorAction Stop } catch {}
Get-Process DesignerLockdown.LoginGate -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
try { Remove-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "DesignerLockdownGate" -ErrorAction Stop } catch {}
Write-Host "  service, watchdog and login screen stopped"

# 3) Restore normal internet: allow outbound again and drop our firewall rules.
netsh advfirewall set allprofiles firewallpolicy blockinbound,allowoutbound | Out-Null
foreach ($r in @("DLK-Proxy-Out","DLK-Firefox-Out","DLK-DNS-UDP","DLK-DNS-TCP","DLK-Printer")) {
  netsh advfirewall firewall delete rule name="$r" 2>&1 | Out-Null
}
# Drop any leftover per-app rules we created.
netsh advfirewall firewall show rule name=all 2>&1 |
  Select-String -Pattern '^Rule Name:\s+(DLK-.*)$' |
  ForEach-Object { $_.Matches[0].Groups[1].Value.Trim() } |
  Select-Object -Unique |
  ForEach-Object { netsh advfirewall firewall delete rule name="$_" 2>&1 | Out-Null }

# 4) Un-point every user's browser from our proxy (else they'd have no internet).
Get-ChildItem "Registry::HKEY_USERS" -ErrorAction SilentlyContinue |
  Where-Object { $_.PSChildName -like "S-1-5-21-*" -and $_.PSChildName -notlike "*_Classes" } |
  ForEach-Object {
    $k = "Registry::HKEY_USERS\" + $_.PSChildName + "\Software\Microsoft\Windows\CurrentVersion\Internet Settings"
    if (Test-Path $k) { Set-ItemProperty -Path $k -Name "ProxyEnable" -Value 0 -ErrorAction SilentlyContinue }
  }

# 5) Re-enable Task Manager and the touchpad gestures for every user.
Get-ChildItem "Registry::HKEY_USERS" -ErrorAction SilentlyContinue |
  Where-Object { $_.PSChildName -like "S-1-5-21-*" -and $_.PSChildName -notlike "*_Classes" } |
  ForEach-Object {
    $sid = $_.PSChildName
    $sys = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\Policies\System"
    if (Test-Path $sys) { Remove-ItemProperty -Path $sys -Name "DisableTaskMgr" -ErrorAction SilentlyContinue }
    $ptp = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad"
    if (Test-Path $ptp) {
      foreach ($n in @("FourFingerSlideEnabled","ThreeFingerSlideEnabled","FourFingerTapEnabled","ThreeFingerTapEnabled")) {
        Remove-ItemProperty -Path $ptp -Name $n -ErrorAction SilentlyContinue
      }
    }
  }
Write-Host "  internet, Task Manager and touchpad gestures restored"

Write-Host ""
Write-Host "UNLOCKED. Please RESTART the PC now." -ForegroundColor Green
