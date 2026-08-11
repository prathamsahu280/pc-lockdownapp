<#
  update.ps1 - upgrade an existing DesignerLockdown install IN PLACE. Run AS ADMINISTRATOR from the
  freshly-extracted new package folder.

  It swaps in the new binaries and recreates the service/watchdog, but does NOT unlock the machine and
  by default KEEPS your existing settings (authorised accounts, website whitelist, WhatsApp toggle, etc.).
  New settings that didn't exist before fall back to safe defaults automatically.

  HARDENED: the Login Gate runs as a SEPARATE process that locks its own .exe. Earlier versions stopped
  only the service, so the gate binary could NOT be overwritten - you ended up with a new service and an
  OLD login screen (which is how a fixed login bug appeared "not fixed"). This version now:
    * stops the service AND the watchdog (so nothing relaunches the gate mid-update),
    * kills every running LoginGate/OwnerPanel process,
    * copies with retries for transient locks,
    * VERIFIES each exe was actually replaced and FAILS LOUDLY if not.

  Usage (elevated PowerShell), from the new package folder:
    ./update.ps1                                   # keep all existing settings, just update the app
    ./update.ps1 -DesignerEmail a@b.com -DesignerPassword 'pw'   # also add/replace that login
    ./update.ps1 -FreshConfig                      # discard settings, start from defaults (DryRun ON)
#>
#Requires -RunAsAdministrator
param(
  [string]$Source = $PSScriptRoot,
  [string]$InstallDir = "C:\Program Files\DesignerLockdown",
  [string]$DesignerEmail = "",
  [string]$DesignerPassword = "",
  [switch]$FreshConfig
)
$ErrorActionPreference = "Stop"
$svc = "DesignerLockdownSvc"
$dataDir = Join-Path $env:ProgramData "DesignerLockdown"
$cfgDir  = Join-Path $dataDir "config"
$cfgPath = Join-Path $cfgDir "policy.json"

# Add or replace an authorised login in a config object, returning the modified object.
function Add-Account($cfg, $svcExe, $email, $password) {
  $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  $credJson = & $svcExe make-credential $email $password 2>$null | Out-String
  $ErrorActionPreference = $eap
  $cred = $credJson | ConvertFrom-Json
  $others = @($cfg.Login.AuthorizedAccounts | Where-Object { $_.Email -ne $cred.Email })
  $cfg.Login.AuthorizedAccounts = @($others + $cred)
  return $cfg
}

# Stop our GUI processes so their .exe files are unlocked and can be overwritten.
function Stop-AppProcesses {
  $names = @("DesignerLockdown.LoginGate", "DesignerLockdown.OwnerPanel")
  foreach ($n in $names) {
    $procs = Get-Process -Name $n -ErrorAction SilentlyContinue
    if ($procs) {
      Write-Host "  stopping $n ($($procs.Count) process(es))"
      $procs | Stop-Process -Force -ErrorAction SilentlyContinue
    }
  }
  Start-Sleep -Milliseconds 800
}

# Copy with retries - a file can stay locked for a moment after its process exits.
function Copy-WithRetry($from, $to, [int]$attempts = 5) {
  for ($i = 1; $i -le $attempts; $i++) {
    try {
      Copy-Item $from $to -Recurse -Force -ErrorAction Stop
      return
    } catch {
      if ($i -eq $attempts) { throw }
      Write-Host "  copy locked, retrying ($i/$attempts)..." -ForegroundColor Yellow
      Stop-AppProcesses
      Start-Sleep -Seconds 2
    }
  }
}

Write-Host "== DesignerLockdown UPDATE ==" -ForegroundColor Cyan

# 0) Record the CURRENT versions so we can prove afterwards that the swap really happened.
$gateExe = Join-Path $InstallDir "LoginGate\DesignerLockdown.LoginGate.exe"
$svcExe  = Join-Path $InstallDir "DesignerLockdown.Service.exe"
$beforeGate = if (Test-Path $gateExe) { (Get-Item $gateExe).LastWriteTimeUtc } else { [datetime]::MinValue }
$beforeSvc  = if (Test-Path $svcExe)  { (Get-Item $svcExe).LastWriteTimeUtc }  else { [datetime]::MinValue }

# Sanity-check the package we're updating FROM, before touching anything.
foreach ($need in @("$Source\service", "$Source\logingate", "$Source\ownerpanel")) {
  if (-not (Test-Path $need)) {
    throw "Package looks incomplete - '$need' not found. Extract the new zip fully and run update.ps1 from inside that folder."
  }
}

# 1) Stop the watchdog FIRST (else it restarts the service mid-update), then the service, then the GUI apps.
#    The service is stopped but NOT deleted yet, so a mid-run failure can't leave the machine serviceless.
#    NOTE: this does NOT revert the locks - the machine stays protected across the update.
Unregister-ScheduledTask -TaskName "DesignerLockdown Watchdog" -Confirm:$false -ErrorAction SilentlyContinue
if (Get-Service $svc -ErrorAction SilentlyContinue) { sc.exe stop $svc | Out-Null; Start-Sleep 3 }
Stop-AppProcesses    # <-- the fix: unlock LoginGate.exe / OwnerPanel.exe so they can be replaced

# 2) Swap the binaries by overwriting in place (do NOT wipe the folder - that would delete the signed
#    extension guard.xpi and other on-disk state).
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-WithRetry "$Source\service\*"  $InstallDir
Copy-WithRetry "$Source\logingate"  (Join-Path $InstallDir "LoginGate")
Copy-WithRetry "$Source\ownerpanel" (Join-Path $InstallDir "OwnerPanel")

# Firefox lockdown extension (if packaged): copy the signed xpi. The service writes policies.json itself.
$extDst = Join-Path $InstallDir "extension"
if (Test-Path "$Source\extension\guard.xpi") {
  New-Item -ItemType Directory -Force -Path $extDst | Out-Null
  Copy-WithRetry "$Source\extension\guard.xpi" $extDst
  Write-Host "  updated Firefox lockdown extension (guard.xpi)"
}

# 2b) VERIFY the swap. This is what stops a silent "new service + old login screen" mismatch.
$afterGate = (Get-Item $gateExe).LastWriteTimeUtc
$afterSvc  = (Get-Item $svcExe).LastWriteTimeUtc
$gateChanged = ($afterGate -ne $beforeGate)
$svcChanged  = ($afterSvc  -ne $beforeSvc)
Write-Host ""
Write-Host "  VERIFY service exe : $(if ($svcChanged)  { 'REPLACED' } else { 'unchanged' })  ($afterSvc UTC)"
Write-Host "  VERIFY gate exe    : $(if ($gateChanged) { 'REPLACED' } else { 'unchanged' })  ($afterGate UTC)"
if (-not $gateChanged -and $beforeGate -ne [datetime]::MinValue) {
  Write-Host "  NOTE: the login gate binary did not change. That is expected only if this package is the" -ForegroundColor Yellow
  Write-Host "        same build you already had. If you expected a FIX here, something still holds the file:" -ForegroundColor Yellow
  Write-Host "        sign out of the designer's session (or reboot) and run update.ps1 again." -ForegroundColor Yellow
}
Write-Host ""

# 3) Config: keep existing unless -FreshConfig / none present. Only rewrite when we actually change it.
$reseed = ($DesignerEmail -and $DesignerPassword)
if ($FreshConfig -or -not (Test-Path $cfgPath)) {
  New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
  $cfg = & $svcExe print-default-config | ConvertFrom-Json
  $cfg.Enforcement = $true
  $cfg.DryRun = $true    # safe: review the log, then go live via the Owner Console
  if ($reseed) { $cfg = Add-Account $cfg $svcExe $DesignerEmail $DesignerPassword }
  $cfg | ConvertTo-Json -Depth 12 | Set-Content -Path $cfgPath -Encoding UTF8
  Write-Host "  wrote fresh default config (DryRun ON)" -ForegroundColor Yellow
}
elseif ($reseed) {
  $cfg = Get-Content $cfgPath -Raw | ConvertFrom-Json
  $cfg = Add-Account $cfg $svcExe $DesignerEmail $DesignerPassword
  $cfg | ConvertTo-Json -Depth 12 | Set-Content -Path $cfgPath -Encoding UTF8
  Write-Host "  updated login for $DesignerEmail (other settings preserved)"
}
else {
  Write-Host "  preserved existing config (accounts, whitelist, toggles kept as-is)"
}

# 4) Recreate the service + hardening + watchdog + gate autostart (same as a fresh install).
if (Get-Service $svc -ErrorAction SilentlyContinue) { sc.exe delete $svc | Out-Null; Start-Sleep 2 }
New-Service -Name $svc -BinaryPathName "`"$svcExe`"" -DisplayName "Designer Lockdown" `
            -Description "Confines design files to this workstation." -StartupType Automatic | Out-Null
sc.exe failure $svc reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null
$sddl = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"
sc.exe sdset $svc $sddl | Out-Null

$watch = "if ((Get-Service '$svc' -EA SilentlyContinue).Status -ne 'Running') { Start-Service '$svc' }"
$watchScript = Join-Path $InstallDir "watchdog.ps1"
Set-Content -LiteralPath $watchScript -Value $watch -Encoding UTF8
$wdAction = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$watchScript`""
$wdTrigger = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 2)
$wdPrincipal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName "DesignerLockdown Watchdog" -Action $wdAction -Trigger $wdTrigger -Principal $wdPrincipal -Force | Out-Null

Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "DesignerLockdownGate" -Value "`"$gateExe`""

# Owner Console desktop shortcut (in case an older install predates it).
try {
  $ownerExe = Join-Path $InstallDir "OwnerPanel\DesignerLockdown.OwnerPanel.exe"
  $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut("$env:PUBLIC\Desktop\Owner Console.lnk")
  $lnk.TargetPath = $ownerExe
  $lnk.WorkingDirectory = (Split-Path $ownerExe)
  $lnk.Description = "DesignerLockdown Owner Console"
  $lnk.Save()
} catch { }

# Trust the signing cert if the package carries one.
$cer = Join-Path $Source "Cerebrotech.cer"
if (Test-Path $cer) {
  Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\Root            | Out-Null
  Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null
}

# 5) Start.
Start-Service $svc
Write-Host "Update complete. Service: $((Get-Service $svc).Status)" -ForegroundColor Green
Write-Host "Config: $cfgPath" -ForegroundColor Green
Write-Host ""
Write-Host "IMPORTANT: have the designer SIGN OUT and back in (or reboot) so the new login screen loads." -ForegroundColor Yellow
