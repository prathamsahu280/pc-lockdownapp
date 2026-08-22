# DesignerLockdown — Install Guide

Locks a Windows 11 Home design workstation so files can't leave it. The user can browse the web normally
and use their design tools; the only intended way a design leaves is a **printout**.

---

## THE ONE RULE

> The restricted user must be a **STANDARD (non-administrator)** Windows account, and you (the owner) keep a
> separate **administrator** account.

Windows Home has no Group Policy or real anti-tamper. Everything here holds because a standard user cannot
write to HKLM, stop a SYSTEM service, or change the firewall. **If they have admin rights, all of this can
be undone.**

---

## Before you start

1. Your own **administrator** account exists.
2. The restricted user's account is a **Standard user** (Settings → Accounts → Other users).
3. **Firefox** is installed — the normal installer from mozilla.org, *not* the Microsoft Store version.
   (Needed for the browser layer.)
4. Manual, one-time, and the app cannot do them for you:
   - BIOS/UEFI **supervisor password**, **disable USB boot**, lock the boot order
   - Turn on **BitLocker / Device Encryption**

   Without 4, someone can boot a USB stick and bypass everything.

---

## Install — the easy way

1. Extract this whole folder somewhere simple, e.g. `C:\DesignerLockdown`.
2. Double-click **`1-INSTALL.bat`** → click **Yes** on the administrator prompt.

It asks for three things:

| Prompt | What it means |
| --- | --- |
| Designer login email | what the user types at the lock screen (any address — not a real mail login) |
| Designer password | what the user types at the lock screen |
| **Your master password** | **your emergency way in — keep it secret** |

It then does a **test run that changes nothing**, and only goes live after you type `YES`.

> Prefer typing commands? See `COMMANDS.txt`.

---

## Finish setup — Owner Console

Open **Owner Console** from the desktop shortcut (needs administrator; it has its own password).

| Tab | Set this |
| --- | --- |
| **Who can log in** | approved accounts, and the master/recovery password |
| **File safety** | the restricted user's Windows account name, tick "Protect all drives", turn deletion protection on |
| **Websites** | choose **Open web (recommended)** |
| **WhatsApp & Canva** | turn on browser lock + "Block sending / attaching files"; set the approved Google account |
| **Home** | press **Turn protection ON** |

Then **restart the PC**, or have the user sign out and back in, so the lock screen loads.

---

## ⚠️ IF YOU EVER GET LOCKED OUT

You have **four** ways in. You never need to reinstall Windows.

1. **Log in with an administrator account** — the lock screen never appears for admins.
2. **At the lock screen, hold `T` + `H` + `O` together** → it switches to "Emergency disable" → type your
   **master password** → protection turns off.
3. **Run `3-EMERGENCY-UNLOCK.bat`** — stops everything and restores normal internet. Keeps your settings.
4. **Safe Mode** — the app doesn't run there.
   `Ctrl+Alt+Delete` → power icon → hold **Shift** and click **Restart** →
   Troubleshoot → Advanced options → Startup Settings → Restart → press **4**.

---

## Checking it works

Run **`4-DIAGNOSE.bat`** — it checks the whole browser layer and tells you in plain English what to fix.
It only reads; it changes nothing.

Then test **from the restricted account**:

| Test | Expected |
| --- | --- |
| Copy a file to a USB stick | blocked (reading still works) |
| Open a normal site (mail, banking, AI tools) | works |
| Try to attach a file in webmail | blocked |
| Download a file | works |
| Open WeTransfer / Dropbox | blocked |
| Delete a protected design file | blocked (or logged, depending on mode) |
| Run AnyDesk / TeamViewer | blocked |
| Print to the local printer | works, and appears in the activity log |
| Try to stop the service from that account | access denied |

In Firefox: `about:addons` should list **Workstation Guard** with **no Remove button**.

---

## Updating later

1. Extract the new package over the old folder.
2. Double-click **`2-UPDATE.bat`**.

Settings are preserved. Watch for these lines:

```
VERIFY service exe : REPLACED
VERIFY gate exe    : REPLACED
```

If the gate says `unchanged` when you expected a fix, sign the restricted user out (or reboot) and run it
again. Afterwards have them sign out and back in so the new lock screen loads.

---

## Uninstall

Run **`uninstall.ps1`** from an administrator PowerShell (or `revert-all.ps1` as a standalone emergency
removal). These undo the service, watchdog, lock screen, registry policies, firewall rules and the Firefox
policy file.

---

## What's in this folder

| File | Purpose |
| --- | --- |
| `1-INSTALL.bat` | first-time install (asks the 3 questions, test-runs first) |
| `2-UPDATE.bat` | update an existing install, keeping settings |
| `3-EMERGENCY-UNLOCK.bat` | panic button — make the PC normal again |
| `4-DIAGNOSE.bat` | check why the browser layer isn't working |
| `COMMANDS.txt` | full command cheat sheet + lockout recovery |
| `install.ps1` / `update.ps1` / `uninstall.ps1` / `revert-all.ps1` / `emergency-unlock.ps1` / `diagnose.ps1` | the scripts the .bat files call |
| `service\` `logingate\` `ownerpanel\` | the three applications (self-contained — the target needs no .NET) |
| `extension\guard.xpi` | the Mozilla-signed Firefox extension, installed automatically |

---

## What this does NOT stop

- **Photographing the screen** — impossible to prevent in software. The print log exists to *trace* leaks.
- **An administrator** — admin rights undo everything.
- **Booting another OS / removing the drive** — needs the BIOS password + encryption above.
- **Cloud accounts** (e.g. Canva) — work saved in the user's own cloud can be opened on another device.
- **Adobe Creative Cloud sync** — shares servers with licensing; also disable file sync inside Adobe.

Logs and settings live in `C:\ProgramData\DesignerLockdown\`.
