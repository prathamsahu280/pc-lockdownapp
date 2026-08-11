<#
  install.ps1 - deploys DesignerLockdown on the TARGET Windows 11 Home PC. Run AS ADMINISTRATOR.

  What it does:
    * copies the self-contained binaries to Program Files
    * creates the LocalSystem service, hardens it (deny non-admins stop/delete), sets auto-restart
    * creates a watchdog scheduled task that restarts the service if it stops
    * writes the initial policy.json (enforcement ON; DryRun controlled by -DryRunPolicy)
    * registers the Login Gate to run for standard users (it auto-skips for admins, so YOU are never locked out)
    * trusts the signing cert if present

  SAFETY: run with -DryRunPolicy first. The service will log everything it WOULD do without changing
  the machine. Verify the log, then re-run without the flag (or use the Owner Panel) to go live.

  Usage (elevated PowerShell), from the folder produced by publish.ps1:
    ./install.ps1 -DesignerEmail designer@shop.com -DesignerPassword 'S3cret!' -DryRunPolicy
    ./install.ps1 -DesignerEmail designer@shop.com -DesignerPassword 'S3cret!'      # go live
#>
#Requires -RunAsAdministrator
param(
  [string]$Source = $PSScriptRoot,
  [string]$InstallDir = "C:\Program Files\DesignerLockdown",
  [string]$DesignerEmail = "",
  [string]$DesignerPassword = "",
  [string]$MasterPassword = "",
  [switch]$DryRunPolicy
)
$ErrorActionPreference = "Stop"
$svc = "DesignerLockdownSvc"
$dataDir = Join-Path $env:ProgramData "DesignerLockdown"
$cfgDir  = Join-Path $dataDir "config"
$cfgPath = Join-Path $cfgDir "policy.json"

Write-Host "== DesignerLockdown install ==" -ForegroundColor Cyan

# 0) Stop + remove any existing service FIRST, so its running .exe isn't locked while we copy new binaries.
if (Get-Service $svc -ErrorAction SilentlyContinue) {
  Stop-Service $svc -Force -ErrorAction SilentlyContinue
  sc.exe delete $svc | Out-Null
  Start-Sleep 3
}

# 1) Copy binaries
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item "$Source\service\*"    $InstallDir -Recurse -Force
Copy-Item "$Source\logingate"    (Join-Path $InstallDir "LoginGate")  -Recurse -Force
Copy-Item "$Source\ownerpanel"   (Join-Path $InstallDir "OwnerPanel") -Recurse -Force
$svcExe  = Join-Path $InstallDir "DesignerLockdown.Service.exe"
$gateExe = Join-Path $InstallDir "LoginGate\DesignerLockdown.LoginGate.exe"

# 1b) Firefox lockdown extension (if packaged): copy the SIGNED xpi. The service writes Firefox's
#     policies.json itself, pointing at this file.
$extDst = Join-Path $InstallDir "extension"
if (Test-Path "$Source\extension\guard.xpi") {
  New-Item -ItemType Directory -Force -Path $extDst | Out-Null
  Copy-Item "$Source\extension\guard.xpi" $extDst -Force
  Write-Host "  installed Firefox lockdown extension (guard.xpi)"
} elseif (Test-Path "$Source\extension\guard-unsigned.xpi") {
  Write-Host "  NOTE: extension is UNSIGNED - sign it at addons.mozilla.org and place guard.xpi in extension\ before enabling browser lock." -ForegroundColor Yellow
}

# 2) Trust the signing cert (if publish.ps1 produced one)
$cer = Join-Path $Source "Cerebrotech.cer"
if (Test-Path $cer) {
  Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\Root         | Out-Null
  Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPublisher | Out-Null
  Write-Host "  trusted signing certificate"
}

# 3) Initial policy.json (enforcement ON; dry-run per switch; optional first account)
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
$cfg = (& $svcExe print-default-config | Out-String) | ConvertFrom-Json
$cfg.Enforcement = $true
$cfg.DryRun = [bool]$DryRunPolicy
if ($DesignerEmail -and $DesignerPassword) {
  # Relax error handling around the native call so a stray stderr line can't abort the install.
  $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  $credJson = & $svcExe make-credential $DesignerEmail $DesignerPassword 2>$null | Out-String
  $ErrorActionPreference = $eap
  $cred = $credJson | ConvertFrom-Json
  $cfg.Login.AuthorizedAccounts = @($cred)
  Write-Host "  seeded authorised account: $DesignerEmail"
}
if ($MasterPassword) {
  # Break-glass master password: reuse make-credential to hash it, then keep only the hash fields.
  $eap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  $mcJson = & $svcExe make-credential "recovery@local" $MasterPassword 2>$null | Out-String
  $ErrorActionPreference = $eap
  $mc = $mcJson | ConvertFrom-Json
  $cfg.Login.RecoveryPassword = [pscustomobject]@{
    PasswordHash = $mc.PasswordHash; Salt = $mc.Salt; Iterations = $mc.Iterations
  }
  Write-Host "  seeded break-glass master password"
}
$cfg | ConvertTo-Json -Depth 10 | Set-Content -Path $cfgPath -Encoding UTF8
Write-Host "  wrote policy.json (Enforcement=ON, DryRun=$([bool]$DryRunPolicy))"

# 4) (Re)create the service as LocalSystem
if (Get-Service $svc -ErrorAction SilentlyContinue) {
  sc.exe stop $svc | Out-Null; Start-Sleep 2; sc.exe delete $svc | Out-Null; Start-Sleep 2
}
New-Service -Name $svc -BinaryPathName "`"$svcExe`"" -DisplayName "Designer Lockdown" `
            -Description "Confines design files to this workstation." -StartupType Automatic | Out-Null

# 5) Auto-restart on failure
sc.exe failure $svc reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

# 6) Harden the service ACL: SYSTEM + Admins full; interactive/authenticated users may only query
#    (no start/stop/pause/delete/config-change for the standard designer).
$sddl = "D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"
sc.exe sdset $svc $sddl | Out-Null

# 7) Watchdog: restart the service if it ever stops. Use the ScheduledTask cmdlets (they handle the
#    space in "Program Files" correctly, unlike schtasks.exe /TR string quoting).
$watch = "if ((Get-Service '$svc' -EA SilentlyContinue).Status -ne 'Running') { Start-Service '$svc' }"
$watchScript = Join-Path $InstallDir "watchdog.ps1"
Set-Content -LiteralPath $watchScript -Value $watch -Encoding UTF8
$wdAction = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$watchScript`""
$wdTrigger = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 2)
$wdPrincipal = New-ScheduledTaskPrincipal -UserId "SYSTEM" -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskName "DesignerLockdown Watchdog" -Action $wdAction -Trigger $wdTrigger -Principal $wdPrincipal -Force | Out-Null

# 8) Register the Login Gate to run for standard users (it self-exits for admins -> owner never locked out)
$runKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run"
Set-ItemProperty -Path $runKey -Name "DesignerLockdownGate" -Value "`"$gateExe`""
Write-Host "  registered login gate (runs for standard users only)"

# 8b) Desktop shortcut for the Owner Console (needs admin to open, so the designer can't use it).
try {
  $ownerExe = Join-Path $InstallDir "OwnerPanel\DesignerLockdown.OwnerPanel.exe"
  $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut("$env:PUBLIC\Desktop\Owner Console.lnk")
  $lnk.TargetPath = $ownerExe
  $lnk.WorkingDirectory = (Split-Path $ownerExe)
  $lnk.Description = "DesignerLockdown Owner Console"
  $lnk.Save()
  Write-Host "  created Owner Console desktop shortcut"
} catch { }

# 9) Start the service
Start-Service $svc
Write-Host "Service status: $((Get-Service $svc).Status)" -ForegroundColor Green
Write-Host "Done. Logs: $dataDir\logs   Owner Panel: $InstallDir\OwnerPanel" -ForegroundColor Green
if ($DryRunPolicy) {
  Write-Host "DRY-RUN policy active - nothing is being enforced yet. Review the log, then re-run without -DryRunPolicy." -ForegroundColor Yellow
}
