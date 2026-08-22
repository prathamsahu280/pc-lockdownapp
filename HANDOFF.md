# DesignerLockdown — Project Handoff

> **New Claude session / new machine? Read this file top to bottom first.** It is self-contained.
> Repo: https://github.com/prathamsahu280/pc-lockdownapp

Last updated: 2026-08-11.

---

## 0. Current state — READ FIRST

**Everything builds clean (0 errors), all known audit findings are fixed, and it is pushed to GitHub.**

Git history (author is always `prathamsahu280` — never add Claude as author/co-author, and keep commit
messages minimal, e.g. "Fix bugs"):

```
771b81e  Fix bugs              <- all 9 audit findings fixed
a4a5dc1  Add signed extension  <- deploy/guard.xpi (Mozilla-signed v1.1.0)
884c24d  Initial commit
```

### What has NOT been verified
Everything below was verified by build + automated self-test + targeted timing/logic tests. The one thing
that can only be tested by a human on the target machine:

- **A real standard-user login through the gate.** WPF UI can't be driven headlessly.
- The browser layer end-to-end (extension actually blocking an upload in Firefox).
- Deletion protection behaving as expected for the restricted account.

### Known history of pain (don't repeat these)
1. **The login gate froze after entering the correct password.** Cause: a blocking `.GetAwaiter().GetResult()`
   on the UI thread. Fixed — the unlock path is fully async and hard-capped (~2.5 s measured worst case).
   There are now **zero** sync-over-async calls in the codebase (verified by grep).
2. **The owner got locked out.** Cause: `IsInRole(Administrator)` returns **false** for a non-elevated
   admin (UAC filters the token), and the gate runs non-elevated. Fixed in `Common/AdminCheck.cs` by
   resolving real local-group membership. **This was fixed twice** — the first attempt (enumerating
   `WindowsIdentity.Groups`) was ALSO wrong for the same reason. Verified on a real unelevated admin account.
3. **`update.ps1` appeared to do nothing.** Cause: it stopped the service but not the running
   `LoginGate.exe`, which locks its own file — so the service updated and the gate did not. Fixed: it now
   kills the GUI processes, retries copies, and **prints VERIFY lines** proving each exe was replaced.
4. **Browser lock silently did nothing.** Cause: `JsonNode.ToJsonString(new JsonSerializerOptions{...})`
   threw `TypeInfoResolver` every cycle, so `policies.json` was never written and the extension never
   installed. Fixed with an explicit `DefaultJsonTypeInfoResolver`.

---

## 1. What this is

A **data-loss-prevention / device-lockdown app for Windows 11 Home**, built under the **Cerebrotech** brand
for a print-shop owner. A designer produces artwork on a shop PC and files were leaking out to be printed
elsewhere. The app confines files to that machine: **the only intended way a design leaves is a printout.**

**Load-bearing rule:** it only holds because the designer is a **STANDARD (non-admin) user** and the owner
keeps a separate **admin** account. Windows Home has no Group Policy / AppLocker / PPL anti-tamper. If the
designer gets admin, everything here can be undone.

---

## 2. Security model (pivoted 2026-07-10 to "open web")

The owner wants the designer to use **any** site (ChatGPT, Gmail, SBI mail, banking) but files must not
leave. So we block **sending files**, not sites. Four independent layers:

1. **Egress firewall (the real guarantee).** Outbound **default-deny**; only the managed
   `firefox.exe` (allowed by full path) + design apps (Adobe/Corel/Affinity, UltraViewer) + DNS get out.
   Kills CLI uploaders, portable/renamed browsers, desktop sync clients, mail clients, outbound SMB.
   A browser-only control could never cover these.
2. **Blocked file-host list** (Dropbox/WeTransfer/Mega/pastebin/…) via Firefox `WebsiteFilter`.
   Google is deliberately allowed.
3. **Browser extension (Mozilla-signed, force-installed, unremovable)** blocks file pickers, drag-drop and
   paste-of-file on **every** site. Downloads and normal browsing untouched; desktop design tools unaffected
   (they open local files). Per-site exceptions default to `drive.google.com`, locked to one Google account.
4. **Everything else:** USB read-only, MTP/CD write-block, Bluetooth file-send off, cloud sync/clipboard/
   Phone Link off, MS-account sign-in blocked, remote tools blocked+killed, deletion protection (NTFS
   deny-delete or log-only), login gate, print audit log, PDF/XPS printer removal.

**Two network modes** (`NetworkPolicy`, mutually exclusive):
- `OpenWebMode` (default true) — no proxy; Firefox goes out directly, filtered by `WebsiteFilter`. **What the client wants.**
- `WhitelistOnly` — only listed domains, via the loopback `AllowlistProxy`. Firefox is pinned+locked to it.

---

## 3. Build / test / package

- **.NET 8 SDK.** `dotnet` = `C:\Users\prath\.dotnet\dotnet.exe`; set `DOTNET_ROOT=C:\Users\prath\.dotnet`.
- **⚠️ OneDrive gotcha:** the project lived under `OneDrive\Desktop\pc app`, which causes **stale builds and
  file-lock/paste failures**. Build to a path OUTSIDE OneDrive. Strongly consider moving the repo to e.g.
  `C:\dev\pc-lockdownapp`.

```bash
# build (outside OneDrive, clean, no shared compilation)
dotnet build DesignerLockdown.sln -c Debug --nologo --no-incremental \
  -p:UseSharedCompilation=false -o C:\Users\prath\AppData\Local\dlk-build\bin

# self-test: full policy engine in forced dry-run, touches nothing
$env:DLK_ROOT="C:\Users\prath\AppData\Local\dlk-scratch"   # scratch dir
DesignerLockdown.Service.exe reconcile-once

# package (self-contained win-x64 + zip). Bakes in deploy\guard.xpi if present.
.\deploy\publish.ps1 -NoSign -Zip     # -> %LOCALAPPDATA%\dlk-dist + DesignerLockdown-dist.zip
```

Service CLI verbs: `reconcile-once`, `print-default-config`, `make-credential <email> <pw>`,
`test-whatsapp-filter`, `revert`.

**PowerShell scripts must be ASCII.**

### Rebuilding the package from a fresh clone
The zip/exes are **fully reproducible from source** — install the .NET 8 SDK, clone, run `publish.ps1`.
The only artifact that can NOT be regenerated without Mozilla is `deploy/guard.xpi`, which **is committed**.

---

## 4. The Firefox extension

Source in `firefox-extension/` (MV2). Add-on id **`workstation-guard@cerebrotech`**, currently **v1.1.0**.

| File | Role |
| --- | --- |
| `guard.js` | every site — blocks file inputs, drag-drop, paste-of-file (allow-list aware) |
| `google.js` | Google/Drive one-account lock |
| `whatsapp.js` | blocks sending files, locks to one number, blocks re-linking |
| `canva.js` | hides Share, blocks account switching |

**A signed build is committed at `deploy/guard.xpi`** — no signing needed to deploy.
**Re-sign ONLY if you change files inside `firefox-extension/`:**
1. `publish.ps1` → `extension/guard-unsigned.xpi`
2. addons.mozilla.org → your add-on → **Upload New Version** → **"On your own"** (unlisted) → auto-signed
3. Download → rename `guard.xpi` → replace `deploy/guard.xpi` → re-run `publish.ps1`

Signing is tied to the add-on, **not** to a machine — one signature works on every PC.

**Why Firefox, not Chrome:** Chrome refuses to force-install a self-hosted extension on a non-enterprise-
managed machine (`Invalid extension ID; not enterprise managed`) — needs CBCM/a domain. Firefox's policy
engine works on Home with no domain and no enrolment.

---

## 5. Deploy & operate

**Click-to-run (self-elevating, all shipped in the package):**

| File | Purpose |
| --- | --- |
| `1-INSTALL.bat` | prompts for designer email/password + master password; **dry-runs first**, requires typing `YES` to go live |
| `2-UPDATE.bat` | hardened update; keeps settings; prints `VERIFY ... REPLACED` lines |
| `3-EMERGENCY-UNLOCK.bat` | **panic button** → `emergency-unlock.ps1` |
| `4-DIAGNOSE.bat` | read-only "why isn't the extension installing?" checker → `diagnose.ps1` |
| `COMMANDS.txt` | plain-English cheat sheet |

Manual: `install.ps1 -DesignerEmail x -DesignerPassword y -MasterPassword z [-DryRunPolicy]`.

**Installer also does:** service with hardened SDDL (designer can't stop/delete), `sc failure` auto-restart,
watchdog scheduled task, gate in HKLM Run key, Owner Console desktop shortcut, copies `guard.xpi`.

**Manual steps the installer cannot do:** BIOS/UEFI password, disable USB boot, enable drive encryption.
Without these, booting a live USB defeats everything.

**Owner Console** (desktop shortcut, admin + password): Home (plain-language status + master on/off) ·
Who can log in · Websites · Protections · File safety · WhatsApp & Canva · Activity log.

---

## 6. THE FAILSAFES (never allow a lockout)

Four ways in:
1. **Admin account** — the gate exits immediately for administrators.
2. **`T` + `H` + `O`** held at the lock screen → "Emergency disable" → master password → protection off.
3. **`3-EMERGENCY-UNLOCK.bat`** — stops service/watchdog/gate, restores internet + Task Manager + touchpad,
   keeps settings and logs.
4. **Safe Mode** — service and gate don't run there.

Automatic fail-open behaviour (deliberate design):
- If the gate can't reach the service in ~3 s it **unlocks anyway**. Safe because the service is what would
  re-lock, and a standard user cannot stop it (SDDL) — so they can't force this path.
- Every login-path call is time-bounded; exceptions can't crash the gate.

**Design rule: when anything goes wrong, let the owner in.**

---

## 7. Architecture / file map

```
DesignerLockdown.sln
├─ src/Common/
│   PolicyConfig.cs        ALL config models (Network, BrowserLock, Login, Protection, Printing, ...)
│   AdminCheck.cs          owner-vs-restricted-user detection (UAC-safe)  <- critical
│   LocalGroupMembers.cs   NetLocalGroupGetMembers P/Invoke
│   PasswordHasher.cs      PBKDF2-SHA256, 210k iterations
│   AppPaths.cs            %ProgramData%\DesignerLockdown layout + hardened ACLs + pipe names
│   SessionState.cs        per-boot unlock markers (SYSTEM-written only)
│   Ipc/                   IpcContracts (incl. NotifyUnlock, EmergencyDisable, GetGateStatus), IpcClient
├─ src/Service/            LocalSystem service; reconciles desired state every ~20s
│   Enforcers/             Registry · Firewall · RemoteTool · FileProtection · BrowserLock · Printer
│   Proxy/AllowlistProxy   loopback CONNECT proxy (whitelist mode only)
│   GateGuardian.cs        relaunches the gate; auto-lock on idle; verifies gate exe path (anti-decoy)
│   GateIpcServer.cs       pipe the standard user may reach; re-verifies passwords server-side
│   IpcServer.cs           Admins-only pipe for the Owner Console
│   ProcessGuard · PrintJobAuditor · DeletionAuditor · DeletionWatcher · Reverter · ConfigStore · PolicyEngine
├─ src/LoginGate/          full-screen WPF lock (KeyboardBlocker incl. T+H+O chord)
├─ src/OwnerPanel/         WPF admin console
├─ firefox-extension/      MV2 extension source
├─ browser-extension/      superseded Chrome/MV3 version (reference only)
└─ deploy/                 installers, updater, emergency unlock, diagnose, publish, guard.xpi
```

Runtime data: `C:\ProgramData\DesignerLockdown\` — `config\policy.json` (**now SYSTEM+Admins only**),
`logs\service.log`, `logs\audit.jsonl`, `logs\prints.jsonl`, `secrets\`, `runtime\` (user-read-only).
Gate also logs to `%LOCALAPPDATA%\DesignerLockdown\gate.log`.

---

## 8. Audit findings — ALL FIXED (2026-08-11, commit 771b81e)

| # | Finding | Fix |
| --- | --- | --- |
| 1 | Per-user restrictions also hit the OWNER | All per-user enforcers skip Administrators-group SIDs; `ProcessGuard` checks each process's owner via `ProcessOwner.GetSid` |
| 2 | Uninstall left files permanently undeletable | `Reverter` now uses `ComputeProtectedFolders` (the same set the enforcer applied) — the ProtectAllDrives case works |
| 3 | Revert stripped ALL of the user's ACEs | Removes only our Deny + Delete ACE; also clears audit SACLs + `auditpol` |
| 4 | Blocked-delete logging dead in all-drives mode | `DeletionAuditor` uses the computed set for both gate and match |
| 5 | Password hashes world-readable in policy.json | Gate no longer reads config: service verifies via `GetGateStatus`/`NotifyUnlock`; **ConfigDir is now SYSTEM+Admins only** |
| 6 | Six dead toggles | Bluetooth `fsquirt` + casting UI blocked via DisallowRun; `Connect` + Adobe `DisableFileSync` registry policies; **new `PrinterEnforcer`** removes Print-to-PDF/XPS and non-approved printers; **auto-lock-on-idle** implemented (`WTSQuerySessionInformation` `LastInputTime`) + UI added |
| 7 | Proxy died permanently on transient error | Retries with backoff; forces rebind after 10 consecutive failures |
| 8 | Ctrl+Shift+Esc unblocked at lock screen | Blocked |
| 9 | Firewall re-issued `netsh` every cycle | Re-asserts periodically instead |

Also fixed earlier: login deadlock · UAC admin detection (twice) · `update.ps1` gate-exe replacement ·
BrowserLock JSON crash · Firefox location detection (registry + per-user installs) · missing-xpi warning ·
break-glass firewall brick · atomic config save · stable BootId · OwnerPanel blank-default overwrite ·
Win+Tab and touchpad-gesture bypasses.

---

## 9. Remaining LIMITATIONS (not bugs — tell the owner)

- **Screen photography** — unpreventable by software. Print audit log exists to *trace*, not prevent.
- **Admin rights** — if the designer gets them, everything is undone.
- **Boot from USB / drive removal** — needs BIOS password + encryption (manual).
- **Adobe Creative Cloud sync** — shares hostnames with licensing traffic, so it can't be split at the
  network layer. Registry switch is applied best-effort; also disable file sync inside Adobe's settings.
- **Google one-account lock** — best-effort on plain Firefox; robust version needs Google Workspace + DLP.
- **Cloud-native tools (Canva)** — designs live in the user's cloud account and can be reached from any
  other device. This app controls *this* machine only.
- **`browser-extension/`** is dead Chrome code kept for reference.

---

## 10. Facts

- Restricted user's Windows account on the client machine: a standard account (config field
  `Protection.DesignerAccount`). Owner uses a separate **admin** account.
- Target machine id `F546ED993D16`; dev machine `678E18310B32`.
- Gate credentials are the **app's own** email+password (owner-chosen, PBKDF2-hashed) — NOT a real
  Gmail/OAuth login. Test values used during development: `designer@shop.com` / `sahil`.
- Settings live in `C:\ProgramData\DesignerLockdown\config\policy.json`, **separate from the install
  folder** — replacing/reinstalling the app folder does NOT reset passwords or settings.
- `deploy/extension-key/key.pem` is the OLD Chrome extension private key. **Gitignored — never commit.**

---

## 11. Suggested next steps

1. **Test on the target**: install → configure in Owner Console → sign in as the standard user and confirm
   the gate unlocks in ~1 s. Then run the verification table in `README.md`.
2. Run `4-DIAGNOSE.bat` if the extension doesn't appear in `about:addons`.
3. Optional hardening not yet done: execution control (WDAC/AppLocker-style) so only the managed
   `firefox.exe` can run at all; blocking WebRTC P2P file-transfer sites; owner alerting on bypass attempts.
4. v2 ideas from the original plan: covert watermarking via a signed V4 print driver; a real credential
   provider instead of the shell-level gate.
