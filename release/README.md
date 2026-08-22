# Prebuilt release package

`DesignerLockdown-dist.zip` is ~154 MB, but GitHub rejects any single file over 100 MB — so it is stored
here split into three parts. Rejoin them before use.

## Rejoin the zip

**Windows (PowerShell, from this folder):**
```powershell
cmd /c copy /b DesignerLockdown-dist.zip.part00+DesignerLockdown-dist.zip.part01+DesignerLockdown-dist.zip.part02 DesignerLockdown-dist.zip
```

**Or Git Bash / Linux / macOS:**
```bash
cat DesignerLockdown-dist.zip.part* > DesignerLockdown-dist.zip
```

Then extract the zip and run `1-INSTALL.bat` (see the main README).

## Verify it rejoined correctly

```powershell
Get-FileHash DesignerLockdown-dist.zip -Algorithm SHA256
```
Compare with `DesignerLockdown-dist.zip.sha256` in this folder — they must match.

## Note

This package is fully reproducible from source: install the .NET 8 SDK and run `deploy\publish.ps1 -NoSign -Zip`.
It is committed here only as a convenience so the app can be deployed without a build environment.
