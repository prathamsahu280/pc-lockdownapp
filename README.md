# DesignerLockdown

A **data-loss-prevention / device-lockdown app for Windows 11 Home.**

It locks a shared design workstation so that files created on it **cannot leave the machine** — while the
person using it can still browse the web normally and use their design tools. The only intended way a
finished design leaves is a **printout**.

Built for a print shop where a designer produced artwork on a shop PC and files were leaking out to be
printed elsewhere.

---

## Table of contents

- [The problem](#the-problem)
- [How it works](#how-it-works)
- [The one rule everything depends on](#the-one-rule-everything-depends-on)
- [Requirements](#requirements)
- [Install](#install)
- [Configure (Owner Console)](#configure-owner-console)
- [If you ever get locked out](#if-you-ever-get-locked-out)
- [Verifying it actually works](#verifying-it-actually-works)
- [Updating](#updating)
- [Uninstall](#uninstall)
- [Build from source](#build-from-source)
- [The browser extension](#the-browser-extension)
- [Project structure](#project-structure)
- [What it does NOT stop](#what-it-does-not-stop)
- [License](#license)

---

## The problem

A designer needs a normal, usable PC — web access, design software, printing. But every one of those is
also a way to walk off with the shop's artwork: USB stick, WhatsApp Web, Gmail attachment, Google Drive,
a file-transfer site, a phone over USB, Bluetooth, a remote-desktop tool, a network share.

Blocking the internet outright makes the machine useless. So instead of blocking *sites*, this blocks
**the act of sending a file out** — everywhere at once, at several independent layers.

---

## How it works

Four layers. Each one is independent, so defeating one doesn't open the door.

### 1. Egress firewall (the backbone)

Windows Firewall is set to **deny all outbound traffic by default**, then a short allow-list is added:

- the managed **Firefox** (allowed by its full executable path)
- the **design applications** (Adobe / Corel / Affinity licence checks)
- DNS, and optionally one network-printer IP

Everything else simply has no internet. That single rule kills a whole category of leaks at once —
command-line upload tools, portable or renamed browsers, desktop sync clients, mail clients, outbound
SMB to another PC. A browser-only control could never cover those.

### 2. Blocked file-transfer sites

Cloud-storage, file-transfer and paste-bin hosts (Dropbox, WeTransfer, Mega, pastebin, …) are blocked in
Firefox via its enterprise `WebsiteFilter` policy.

Two network modes are available:

| Mode | Behaviour |
| --- | --- |
| **Open web** (default) | Any site may load, except the blocked file-host list. Best for a user who needs mail, banking, AI tools, etc. |
| **Whitelist only** | Only explicitly listed domains load. Traffic goes through a local loopback proxy. Stricter, more maintenance. |

### 3. Browser extension — blocks *sending*, not *using*

A Mozilla-signed Firefox extension is **force-installed by policy** (the user cannot remove or disable it).
On every site it blocks the ways a file gets uploaded:

- file pickers / `<input type="file">`
- drag-and-drop of files
- paste of a file into a page

**Downloads and ordinary browsing are untouched**, and desktop design tools are entirely unaffected because
they open local files rather than going through the browser.

Per-site exceptions are configurable (default: Google Drive, so files can still reach one approved account).
It also locks WhatsApp Web to a single number, hides Canva's Share button, and blocks Google account
switching.

### 4. Everything else

- **USB / external disks** — read-only (read works, writing blocked)
- **Phones & cameras** over USB (MTP/PTP) — writing blocked
- **CD/DVD burning**, **Bluetooth file send**, **Nearby Sharing** — blocked
- **OneDrive / cloud sync / cloud clipboard / Phone Link** — disabled
- **Personal Microsoft account sign-in** — blocked
- **Remote-control tools** (AnyDesk, TeamViewer, RDP, …) — blocked and terminated on sight
- **File deletion protection** — NTFS deny-delete on chosen folders (or all drives), with an audit trail;
  or a "log every deleted file" mode instead of blocking
- **Login gate** — a full-screen lock at sign-in; only approved accounts get in
- **Print audit log** — every print job recorded (time, user, document, pages)

A background Windows service re-applies all of this every ~20 seconds, so a setting that gets changed
is put back automatically, and any tampering is logged.

---

## The one rule everything depends on

> **The person being restricted must be a STANDARD (non-administrator) Windows user.
> The owner keeps a separate administrator account.**

Windows 11 **Home** has no Group Policy, no AppLocker and no protected-process anti-tamper. What makes these
controls hold is simply that a standard user cannot write to `HKLM`, cannot stop a SYSTEM service, cannot
change the firewall and cannot install drivers.

**If the restricted user has administrator rights, every control here can be undone.** Accept that or
don't deploy it.

---

## Requirements

- Windows 11 Home (or Pro) — x64
- **Firefox** installed (normal installer from mozilla.org — *not* the Microsoft Store build) if you want
  the browser layer
- An administrator account for the owner, and a standard account for the restricted user
- Nothing else — the apps are published self-contained, so **.NET does not need to be installed** on the
  target machine

---

## Install

> **Prebuilt package:** a ready-to-deploy build is committed under [`release/`](release/), split into
> three parts because GitHub rejects files over 100 MB. Rejoin them first — see
> [`release/README.md`](release/README.md). You can also build it yourself with
> `deploy\publish.ps1 -NoSign -Zip`.


1. Copy the release package to the target PC and **extract it** (e.g. to `C:\DesignerLockdown`).
2. Double-click **`1-INSTALL.bat`** and approve the administrator prompt.

It asks for three things:

| Prompt | Meaning |
| --- | --- |
| Designer login email | what the user types at the lock screen (any address — it is not a real mail login) |
| Designer password | what the user types at the lock screen |
| **Your master password** | **your** emergency way in — keep it secret |

It then performs a **dry run** that changes nothing and writes a log, and only goes live after you type
`YES`. Review `C:\ProgramData\DesignerLockdown\logs\service.log` before confirming.

> Prefer the command line? See `deploy/COMMANDS.txt`, or run `install.ps1` directly with
> `-DesignerEmail`, `-DesignerPassword`, `-MasterPassword` and `-DryRunPolicy`.

### Manual steps the installer cannot do

- Set a **BIOS/UEFI password**, disable USB boot, lock the boot order
- Turn on **drive encryption** (BitLocker / Device Encryption)

Without these, someone can bypass everything by booting another OS from a USB stick.

---

## Configure (Owner Console)

Open **Owner Console** from the desktop shortcut (requires administrator, and is password-protected).

| Tab | What to set |
| --- | --- |
| **Home** | Plain-language status, a checklist of what is protected, and the master on/off switch |
| **Who can log in** | Approved accounts, and the **master/recovery password** |
| **Websites** | Choose *Open web* or *Whitelist only*; manage allowed/blocked sites |
| **Protections** | USB, Bluetooth, cloud sync, remote tools, printing, login |
| **File safety** | The restricted user's Windows account name, protected folders, block-vs-log deletion mode |
| **WhatsApp & Canva** | Browser lock, block sending files, per-site upload exceptions, Google account lock |
| **Activity log** | Recent events — blocked attempts, print jobs, deletions |

Finish with **Home → Turn protection ON**.

---

## If you ever get locked out

There are **three independent ways in**. You never need to reinstall Windows.

1. **Log in with an administrator account.** The lock screen never appears for administrators.
2. **At the lock screen, hold `T` + `H` + `O` together.** It switches to *Emergency disable* — enter the
   **master password** and protection is switched off.
3. **Safe Mode.** The service and lock screen do not run there.
   `Ctrl+Alt+Delete` → power icon → hold **Shift** and click **Restart** →
   *Troubleshoot → Advanced options → Startup Settings → Restart → press 4*.
   Then run **`3-EMERGENCY-UNLOCK.bat`**.

`3-EMERGENCY-UNLOCK.bat` stops the service, watchdog and lock screen, restores normal internet, and
re-enables Task Manager — **without deleting any settings or logs**.

---

## Verifying it actually works

Run **`4-DIAGNOSE.bat`** for an automatic check of the browser layer (service, settings, extension file,
Firefox location, policy file, recent errors). It only reads — it changes nothing.

Then test manually **from the restricted account**:

| Test | Expected |
| --- | --- |
| Copy a file to a USB stick | blocked (reading from it still works) |
| Open a normal site (mail, news, banking) | works |
| Try to attach a file in webmail | blocked |
| Download a file | works |
| Open WeTransfer / Dropbox | blocked |
| Delete a protected design file | blocked (or logged, depending on mode) |
| Run AnyDesk / TeamViewer | blocked |
| Print to the local printer | works, and appears in the activity log |
| Try to stop the service from the standard account | access denied |

In Firefox, `about:addons` should list **Workstation Guard** with **no Remove button**, and
`about:policies` should show the applied policies.

---

## Updating

1. Extract the new package over the old folder.
2. Double-click **`2-UPDATE.bat`**.

All settings are preserved (accounts, master password, site lists, toggles). The updater stops the
service, the watchdog **and the lock-screen process** (which locks its own file), copies with retries, and
then prints:

```
VERIFY service exe : REPLACED
VERIFY gate exe    : REPLACED
```

If the gate says `unchanged` when you expected a fix, sign the restricted user out (or reboot) and run it
again. Have the user sign out and back in afterwards so the new lock screen loads.

---

## Uninstall

Run **`uninstall.ps1`** (or `revert-all.ps1` for a standalone emergency removal) from an administrator
PowerShell. These remove the service, watchdog, lock screen, registry policies, firewall rules and the
Firefox policy file.

---

## Build from source

Requires the **.NET 8 SDK**.

```powershell
# build
dotnet build DesignerLockdown.sln -c Debug

# self-test: runs the full policy engine in dry-run, changing nothing
$env:DLK_ROOT = "C:\temp\dlk-test"          # scratch dir so it never touches the real machine
.\path\to\DesignerLockdown.Service.exe reconcile-once

# produce the deployable package (self-contained win-x64, plus a zip)
.\deploy\publish.ps1 -NoSign -Zip
```

`publish.ps1` stages everything to `%LOCALAPPDATA%\dlk-dist` and writes `DesignerLockdown-dist.zip`.

**Note:** building inside a OneDrive-synced folder can produce stale output and file-lock errors. Build to
a path outside OneDrive, and use `--no-incremental -p:UseSharedCompilation=false` if you hit oddities.

Useful service CLI verbs:

| Verb | Purpose |
| --- | --- |
| `reconcile-once` | one dry-run pass of every enforcer |
| `print-default-config` | emit the default `policy.json` |
| `make-credential <email> <pw>` | produce a hashed credential |
| `revert` | undo enforced settings |

---

## The browser extension

Source lives in `firefox-extension/` (Manifest V2).

| File | Role |
| --- | --- |
| `guard.js` | runs on every site — blocks file pickers, drag-drop and paste-of-file (with a per-site allow list) |
| `google.js` | locks Google/Drive to one account |
| `whatsapp.js` | blocks sending files, locks to one number, blocks re-linking |
| `canva.js` | hides Share, blocks account switching |

**A ready-to-use signed build is included at [`deploy/guard.xpi`](deploy/guard.xpi)** — you do not need to
sign anything to deploy this. `publish.ps1` picks it up automatically and the installer copies it to the
target machine.

Firefox refuses to force-install an *unsigned* add-on, so **if you modify anything inside
`firefox-extension/` you must get your build signed by Mozilla** before it will install:

1. Run `deploy/publish.ps1` — it packages your changes into `extension/guard-unsigned.xpi`.
2. Upload that at [addons.mozilla.org](https://addons.mozilla.org) → your add-on → **Upload New Version** →
   distribute **"On your own"** (unlisted) → it is signed automatically, usually within seconds.
3. Download the signed file, rename it to **`guard.xpi`**, replace **`deploy/guard.xpi`**, and re-run
   `publish.ps1`.

Signing is tied to the add-on, not to a machine — a signed `.xpi` works on any PC, so this is a one-time
step per extension change.

The service then writes Firefox's `distribution/policies.json` pointing at that file, which force-installs
the extension and prevents the user from removing or disabling it.

---

## Project structure

```
DesignerLockdown.sln
├─ src/Common/        configuration model, password hashing, IPC contracts, paths & ACLs, logging
├─ src/Service/       LocalSystem Windows service — the policy engine and all enforcers
│   ├─ Enforcers/     registry, firewall, file protection, browser lock, remote tools
│   ├─ Proxy/         loopback allow-list proxy (whitelist mode)
│   └─ ...            process guard, print auditor, deletion watcher, gate guardian, IPC servers
├─ src/LoginGate/     full-screen WPF lock screen (keyboard hook, emergency chord)
├─ src/OwnerPanel/    WPF administrator console
├─ firefox-extension/ the Manifest V2 browser extension
├─ browser-extension/ superseded Chrome/MV3 version (kept for reference)
└─ deploy/            installer, updater, emergency unlock, diagnostics, packaging scripts
```

Runtime data lives in `C:\ProgramData\DesignerLockdown\` (settings, logs, secrets) with hardened ACLs —
the restricted user can read logs but cannot modify configuration.

### Why Firefox and not Chrome

Chrome refuses to force-install a self-hosted extension on a machine that is not enrolled in enterprise
management (`Invalid extension ID; not enterprise managed`), which needs a domain or paid Chrome Browser
Cloud Management. Firefox's enterprise policy engine works on Windows Home with **no domain and no
enrolment**, which is why the browser layer targets Firefox and other browsers are blocked.

---

## What it does NOT stop

Stated plainly, because pretending otherwise is worse than useless:

- **Photographing the screen.** No software can prevent this. The print audit log exists to *trace* a leak,
  not to prevent this one.
- **An administrator.** If the restricted user gains admin rights, everything here can be undone.
- **Booting another OS** from USB, or removing the drive — unless you set a BIOS password and enable drive
  encryption (both manual steps).
- **Cloud-native design tools.** Work saved inside a cloud account (e.g. Canva) lives on that provider's
  servers and can be reached from any other device by signing in there. This app controls *this* machine.
- **Adobe Creative Cloud sync**, which shares hostnames with the licensing traffic the applications need.
  Disable file sync inside the Adobe application settings.
- **Retyping or re-creating** the work by hand.

---

## License

No license granted. All rights reserved.
