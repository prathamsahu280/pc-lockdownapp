<#
  diagnose.ps1 - "why isn't the Firefox extension installing?" checker.
  Reports every reason the browser lock can silently do nothing. Read-only: changes NOTHING.
  Run AS ADMINISTRATOR (4-DIAGNOSE.bat does that for you).
#>
$ErrorActionPreference = "Continue"
$installDir = "C:\Program Files\DesignerLockdown"
$cfgPath = Join-Path $env:ProgramData "DesignerLockdown\config\policy.json"
$logPath = Join-Path $env:ProgramData "DesignerLockdown\logs\service.log"
$problems = @()

function Say($label, $value, $ok) {
  $mark = if ($ok -eq $true) { "[OK]  " } elseif ($ok -eq $false) { "[BAD] " } else { "      " }
  Write-Host ("  {0}{1,-34}{2}" -f $mark, $label, $value)
}

Write-Host ""
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  DesignerLockdown - EXTENSION DIAGNOSTIC" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Service
Write-Host "1. SERVICE" -ForegroundColor White
$svc = Get-Service DesignerLockdownSvc -ErrorAction SilentlyContinue
if ($svc) { Say "status" $svc.Status ($svc.Status -eq 'Running'); if ($svc.Status -ne 'Running') { $problems += "The service is not running - start it or re-run the installer." } }
else { Say "status" "NOT INSTALLED" $false; $problems += "The app is not installed on this PC. Run 1-INSTALL.bat." }

$svcExe = Join-Path $installDir "DesignerLockdown.Service.exe"
if (Test-Path $svcExe) { Say "app build date" (Get-Item $svcExe).LastWriteTime $null }

# 2. Settings
Write-Host ""
Write-Host "2. SETTINGS" -ForegroundColor White
if (Test-Path $cfgPath) {
  $c = Get-Content $cfgPath -Raw | ConvertFrom-Json
  Say "Protection turned on" $c.Enforcement ([bool]$c.Enforcement)
  if (-not $c.Enforcement) { $problems += "Protection is OFF. Owner Console > Home > 'Turn protection ON'." }
  Say "Test mode (DryRun)" $c.DryRun (-not [bool]$c.DryRun)
  if ($c.DryRun) { $problems += "TEST MODE is on, so nothing is really applied. Owner Console > Home > 'Turn protection ON'." }
  Say "Browser lock enabled" $c.BrowserLock.Enabled ([bool]$c.BrowserLock.Enabled)
  if (-not $c.BrowserLock.Enabled) { $problems += "Browser lock is OFF. Owner Console > 'WhatsApp & Canva' tab > tick 'Lock the machine to Firefox + policy extension' > Save & Apply." }
  Say "Block sending files" $c.BrowserLock.BlockAllUploads ([bool]$c.BrowserLock.BlockAllUploads)
} else {
  Say "policy.json" "NOT FOUND" $false
  $problems += "No settings file - the app was never installed properly."
}

# 3. The signed extension file
Write-Host ""
Write-Host "3. EXTENSION FILE" -ForegroundColor White
$xpi = Join-Path $installDir "extension\guard.xpi"
if (Test-Path $xpi) {
  Say "guard.xpi present" ("yes (" + [math]::Round((Get-Item $xpi).Length/1KB) + " KB)") $true
} else {
  Say "guard.xpi present" "MISSING" $false
  $problems += "guard.xpi is missing from $installDir\extension - reinstall from a package that contains it."
}

# 4. Firefox
Write-Host ""
Write-Host "4. FIREFOX" -ForegroundColor White
$ffDir = $null
foreach ($v in @('Registry64','Registry32')) {
  foreach ($h in @('LocalMachine','CurrentUser')) {
    try {
      $b = [Microsoft.Win32.RegistryKey]::OpenBaseKey($h, $v)
      $k = $b.OpenSubKey('SOFTWARE\Mozilla\Mozilla Firefox')
      if ($k) { $ver = $k.GetValue('CurrentVersion'); if ($ver) { $m = $k.OpenSubKey("$ver\Main"); if ($m) { $d = $m.GetValue('Install Directory'); if ($d -and (Test-Path (Join-Path $d 'firefox.exe'))) { $ffDir = $d } } } }
    } catch {}
  }
}
if (-not $ffDir) {
  foreach ($r in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:LOCALAPPDATA)) {
    if ($r) { $d = Join-Path $r 'Mozilla Firefox'; if (Test-Path (Join-Path $d 'firefox.exe')) { $ffDir = $d; break } }
  }
}
if (-not $ffDir) {
  Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $d = Join-Path $_.FullName 'AppData\Local\Mozilla Firefox'
    if (-not $ffDir -and (Test-Path (Join-Path $d 'firefox.exe'))) { $ffDir = $d }
  }
}
if ($ffDir) { Say "installed at" $ffDir $true }
else { Say "installed" "NOT FOUND" $false; $problems += "Firefox is not installed. Install Firefox (the normal installer from mozilla.org - NOT the Microsoft Store version), then re-run this." }

# 5. The policy file that installs the extension
Write-Host ""
Write-Host "5. FIREFOX POLICY FILE" -ForegroundColor White
if ($ffDir) {
  $pol = Join-Path $ffDir "distribution\policies.json"
  if (Test-Path $pol) {
    Say "policies.json" ("written " + (Get-Item $pol).LastWriteTime) $true
    $raw = Get-Content $pol -Raw
    $hasExt = $raw -match 'workstation-guard@cerebrotech'
    Say "contains our extension" $hasExt $hasExt
    if (-not $hasExt) { $problems += "policies.json exists but does not reference our extension - turn browser lock on and Save & Apply." }
    if ($raw -match 'install_url"\s*:\s*"file:///([^"]+)"') {
      $target = $matches[1] -replace '/','\'
      $exists = Test-Path $target
      Say "points to a real file" $exists $exists
      if (-not $exists) { $problems += "policies.json points at a guard.xpi that does not exist ($target)." }
    }
  } else {
    Say "policies.json" "NOT WRITTEN YET" $false
    $problems += "Firefox policy file was never written - see the log section below."
  }
}

# 6. Log
Write-Host ""
Write-Host "6. RECENT [BrowserLock] LOG LINES" -ForegroundColor White
if (Test-Path $logPath) {
  $lines = Get-Content $logPath -ErrorAction SilentlyContinue | Select-String -Pattern 'BrowserLock' | Select-Object -Last 6
  if ($lines) { $lines | ForEach-Object { Write-Host ("      " + $_.Line) } }
  else { Write-Host "      (no BrowserLock activity logged - browser lock has never run)" }
  $errs = Get-Content $logPath -ErrorAction SilentlyContinue | Select-String -Pattern 'BrowserLock.*(Error|failed|MISSING)' | Select-Object -Last 3
  if ($errs) { Write-Host ""; Write-Host "   ERRORS FOUND:" -ForegroundColor Red; $errs | ForEach-Object { Write-Host ("      " + $_.Line) -ForegroundColor Red } }
} else { Write-Host "      (no log file)" }

# Verdict
Write-Host ""
Write-Host "==========================================================" -ForegroundColor Cyan
if ($problems.Count -eq 0) {
  Write-Host "  EVERYTHING LOOKS CORRECT." -ForegroundColor Green
  Write-Host ""
  Write-Host "  If the extension still is not in Firefox:" -ForegroundColor Green
  Write-Host "    * FULLY close Firefox (all windows) and open it again"
  Write-Host "    * then check  about:support  ->  'Enterprise Policies' should say Active"
  Write-Host "    * and  about:addons  -> 'Workstation Guard' with no Remove button"
} else {
  Write-Host "  WHAT TO FIX (in order):" -ForegroundColor Yellow
  $i = 1
  foreach ($p in $problems) { Write-Host ("   {0}. {1}" -f $i, $p) -ForegroundColor Yellow; $i++ }
}
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host ""
