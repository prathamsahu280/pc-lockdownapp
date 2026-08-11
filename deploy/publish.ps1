<#
  publish.ps1 - builds all three apps SELF-CONTAINED (win-x64) so the offline target PC needs
  no .NET installed, optionally code-signs them with a self-signed cert, and stages a dist folder
  ready to carry to the target on a USB stick.

  Run on the BUILD machine (not the target). Output goes OUTSIDE OneDrive to avoid sync/stale issues.

  Usage:
    ./publish.ps1                 # publish + sign into the staging dir
    ./publish.ps1 -NoSign         # skip signing
    ./publish.ps1 -Zip            # also produce DesignerLockdown-dist.zip
#>
param(
  [string]$Configuration = "Release",
  [switch]$NoSign,
  [switch]$Zip
)
$ErrorActionPreference = "Stop"

$dotnet = "C:\Users\prath\.dotnet\dotnet.exe"     # per-user SDK (has the WindowsDesktop runtime)
$env:DOTNET_ROOT = "C:\Users\prath\.dotnet"
$root = Split-Path -Parent $PSScriptRoot          # project root (deploy\ sits under it)
$sln  = Join-Path $root "DesignerLockdown.sln"
$stage = "C:\Users\prath\AppData\Local\dlk-dist"  # external staging (not OneDrive)

Write-Host "Publishing self-contained (win-x64) ..." -ForegroundColor Cyan
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$common = @(
  "-c", $Configuration, "-r", "win-x64", "--self-contained", "true",
  "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
  "-p:UseSharedCompilation=false", "--nologo"
)

& $dotnet publish "$root\src\Service\Service.csproj"       @common -o "$stage\service"    | Out-Null
& $dotnet publish "$root\src\LoginGate\LoginGate.csproj"   @common -o "$stage\logingate"  | Out-Null
& $dotnet publish "$root\src\OwnerPanel\OwnerPanel.csproj" @common -o "$stage\ownerpanel" | Out-Null
Copy-Item "$PSScriptRoot\install.ps1","$PSScriptRoot\update.ps1","$PSScriptRoot\uninstall.ps1","$PSScriptRoot\revert-all.ps1","$PSScriptRoot\README.md" $stage -Force
# Click-to-run launchers + cheat sheet, so the owner never has to type PowerShell.
Copy-Item "$PSScriptRoot\1-INSTALL.bat","$PSScriptRoot\2-UPDATE.bat","$PSScriptRoot\3-EMERGENCY-UNLOCK.bat","$PSScriptRoot\4-DIAGNOSE.bat","$PSScriptRoot\COMMANDS.txt","$PSScriptRoot\emergency-unlock.ps1","$PSScriptRoot\diagnose.ps1" $stage -Force

# --- pack the Firefox policy extension into an UNSIGNED .xpi (owner signs it once at addons.mozilla.org) ---
$extStage = Join-Path $stage "extension"
New-Item -ItemType Directory -Force -Path $extStage | Out-Null
$ffSrc = Join-Path $root "firefox-extension"
$tmpZip = Join-Path $extStage "guard-unsigned.zip"
if (Test-Path $tmpZip) { Remove-Item $tmpZip -Force }
Compress-Archive -Path "$ffSrc\*" -DestinationPath $tmpZip -Force
Move-Item $tmpZip (Join-Path $extStage "guard-unsigned.xpi") -Force
Write-Host "Packed Firefox extension -> guard-unsigned.xpi" -ForegroundColor Green
# If a SIGNED guard.xpi has been placed in deploy\, carry it into the package so browser lock can install.
if (Test-Path "$PSScriptRoot\guard.xpi") {
  Copy-Item "$PSScriptRoot\guard.xpi" $extStage -Force
  Write-Host "Included signed guard.xpi" -ForegroundColor Green
} else {
  Write-Host "NOTE: no signed guard.xpi yet. Sign guard-unsigned.xpi at addons.mozilla.org, save it as deploy\guard.xpi, and re-run publish (browser lock needs the signed one)." -ForegroundColor Yellow
}

# ---- optional self-signed code signing ----
if (-not $NoSign) {
  Write-Host "Signing ..." -ForegroundColor Cyan
  $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq "CN=Cerebrotech DesignerLockdown" } | Select-Object -First 1
  if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=Cerebrotech DesignerLockdown" `
              -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy Exportable -NotAfter (Get-Date).AddYears(5)
  }
  Get-ChildItem $stage -Recurse -Include *.exe | ForEach-Object {
    Set-AuthenticodeSignature -FilePath $_.FullName -Certificate $cert | Out-Null
  }
  # Export public cert so install.ps1 can trust it on the target.
  Export-Certificate -Cert $cert -FilePath "$stage\Cerebrotech.cer" | Out-Null
}

if ($Zip) {
  $zipPath = Join-Path $root "DesignerLockdown-dist.zip"
  if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
  Compress-Archive -Path "$stage\*" -DestinationPath $zipPath
  Write-Host "Zipped -> $zipPath" -ForegroundColor Green
}

Write-Host "Done. Staged at: $stage" -ForegroundColor Green
