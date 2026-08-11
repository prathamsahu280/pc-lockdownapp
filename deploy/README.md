# DesignerLockdown — Deployment Runbook

Confines design files to one Windows 11 Home workstation so the only way a design leaves is a printout.
Built for the Cerebrotech client engagement. See the approved plan for the full design.

> **The one rule everything depends on:** the designer must be a **standard (non-admin)** Windows user, and
> you (the owner) keep the only administrator account. If the designer has admin, every control here can be
> undone. This is a deterrent that is strong against a normal user, not against an admin or a screwdriver.

---

## Components
| Piece | What it is |
|---|---|
| `DesignerLockdown.Service.exe` | LocalSystem Windows service — reconcile loop + enforcers + allowlist proxy + print audit + owner IPC |
| `DesignerLockdown.LoginGate.exe` | Full-screen email+password lock (auto-skips for admins) |
| `DesignerLockdown.OwnerPanel.exe` | Your admin console — accounts, whitelist, toggles, activity, break-glass |
| `install.ps1` / `uninstall.ps1` | Deploy / cleanly remove (uninstall reverts everything) |

## Build (on YOUR machine)
```powershell
cd "<project>\deploy"
./publish.ps1 -Zip        # self-contained win-x64 build + self-signed + DesignerLockdown-dist.zip
```
The target needs **no .NET installed** — everything is bundled. Copy the staged folder (or the zip) to a USB stick.

## Prepare the target PC (one-time, manual — an app can't do these)
1. Create/keep **your own administrator** account.
2. Create the **designer's account as a Standard user**.
3. In BIOS/UEFI: set a **supervisor password**, **disable USB boot**, lock the boot order.
4. Turn on **BitLocker / Device Encryption** (defeats pull-the-drive / live-USB attacks).

## Install (on the target, elevated PowerShell)
Always dry-run first — it logs what it *would* do and changes nothing:
```powershell
./install.ps1 -DesignerEmail designer@shop.com -DesignerPassword 'S3cret!' -DryRunPolicy
```
Review `C:\ProgramData\DesignerLockdown\logs\service.log`. When happy, go live:
```powershell
./install.ps1 -DesignerEmail designer@shop.com -DesignerPassword 'S3cret!'
```
Then open the **Owner Panel** (`...\OwnerPanel\DesignerLockdown.OwnerPanel.exe`, run as admin) to add more
accounts, tune the website whitelist, flip policies, watch activity, or hit **break-glass**.

## What gets enforced
USB/external disks read-only · phone-MTP + CD burning blocked · Bluetooth file-send off (paired devices keep
working) · whitelist-only internet (firewall default-deny + local allowlist proxy) · cloud sync / cloud
clipboard / Phone Link off · block MS-account sign-in · remote-control tools blocked (**UltraViewer allowed**
for your remote-in during testing) · SMB copy-out blocked · add-printer + Print-to-PDF removed · every print
job logged · Task Manager disabled for the designer.

## Tuning notes
- **Whitelist:** the design tools' activation domains are pre-seeded, but do a **tuning pass** — launch Adobe/
  Corel/Affinity, watch `service.log` for blocked hosts, and add the legit ones in the Owner Panel.
- **UltraViewer** is allowed so you can remote in to test. It can also transfer files, so **remove it from the
  whitelist (Owner Panel → Internet) before the designer uses the machine unattended.**
- **Canva / web design tools can't be contained** — those files live in Canva's cloud, not on the PC.

## Uninstall (returns the machine to normal)
```powershell
./uninstall.ps1        # reverts every enforced setting, then removes the service/files. Reboot after.
```
