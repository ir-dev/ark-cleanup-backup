# ARK Cleanup & Backup in an organisation

Deploying, configuring and automating ARK Cleanup & Backup on managed PCs: Intune, Configuration Manager, Group Policy, scripts.

## Which package

| Package | Install | Notes |
|---|---|---|
| `ARK-Cleanup-<v>-x64.msi` / `-arm64.msi` | `msiexec /i ARK-Cleanup-<v>-x64.msi /qn` (add `ADDTOPATH=1` to put `ark-cleanup-cli` on PATH) | per-machine, `C:\Program Files\ARK Cleanup`; registers the "ARK Cleanup" event-log source; uninstall `msiexec /x … /qn`; upgrades in place (fixed UpgradeCode) |
| `ARK-Cleanup-<v>.msixbundle` (organisation) | Intune line-of-business app, or `Add-AppxPackage`, or App Installer with `ArkCleanup.appinstaller` | signed with your certificate; may elevate; `ark-cleanup-cli` via app execution alias; clean uninstall |
| Microsoft Store | Intune › Microsoft Store app (new) › "ARK Cleanup & Backup" | never elevates: Windows-level clean-ups go to Windows Settings |
| Portable zip | unzip and run | for evaluation |

Intune Win32 app (MSI): install command `msiexec /i "ARK-Cleanup-<v>-x64.msi" /qn`, uninstall `msiexec /x "{ProductCode}" /qn`,
detection rule: MSI product code (Intune reads it from the MSI).

## Policies (Group Policy and Intune)

ADMX: `packaging/policy/ArkCleanup.admx` + `en-US/ArkCleanup.adml`. Copy to `%SystemRoot%\PolicyDefinitions` (or the Central Store);
in Intune, import as custom ADMX (Devices › Configuration › Import ADMX) and create an Administrative Templates profile.
Values live in `Software\Policies\Ark\Cleanup` under HKLM (computer) or HKCU (user); **computer wins over user, value by value**.
`ark-cleanup-cli policy` shows what is in force. Any policy set makes the app show "Managed by your organisation".

| Value | Type | Effect |
|---|---|---|
| `ReportOnly` | DWORD 1 | scan and report only; nothing can be removed (UI, CLI exit 4, elevated helper refuses all but measuring) |
| `MaxTier` | DWORD 1–3 | cards shown (1 = Safe to clean only) |
| `AllowSystemCleanup` | DWORD 0 | no Windows-level tasks (measuring still allowed) |
| `AllowPermanentDelete` | DWORD 0 | everything outside "Safe to clean" goes to the Recycle Bin; too-big items are skipped |
| `AllowUninstall` | DWORD 0 | Apps page shows suggestions without Uninstall buttons |
| `AllowProfileCleanup` + `ProfileMaxAgeDays` | DWORD 1, days | offer removing unused user profiles (shared PCs) |
| `DisabledRules` | list (subkey of values, or REG_MULTI_SZ) | rule ids, `prefix.*`, or categories never suggested (`ark-cleanup-cli rules`) |
| `ExcludedPaths` | list, env vars expanded | folders never scanned or touched |
| `AuditLogPath` | string (UNC) | also append every audit record to `<path>\<COMPUTERNAME>.jsonl` |
| `TempMinAgeDays`, `LargeFileMB`, `StaleDays` | DWORD | thresholds |
| `AllowMoveToDrive` | DWORD 0 | no "Move to a drive" (button, confirmation choice and Carry on are hidden) |
| `AllowFtp` | DWORD 0 | no FTP drives: only drives plugged into the PC and SMB shares |
| `RequireFtps` | DWORD 1 | FTP only when the server accepts TLS (explicit FTPS); plain FTP is refused |
| `AllowedDestinations` | list | the only drives files may be moved to: `usb` (any drive plugged into the PC), an address, a range with `*`/`?` (`192.168.1.*`) or a name (`nas.home.arpa`, which must still resolve to a home address). Set = everything else refused, plugged-in drives included unless `usb` is listed |

Without ADMX (Intune OMA-URI or a script), set the registry values directly, e.g.
`reg add HKLM\Software\Policies\Ark\Cleanup /v ReportOnly /t REG_DWORD /d 1 /f`.

### Move to a drive

People can move big files they chose to their own drive: one plugged into the PC (USB), or a router's USB drive or a NAS on
the home network, reached over SMB (Windows' own client, through `WNetAddConnection2/3` and the system credential prompt)
or FTP (passive; TLS whenever the server offers it). Each file is copied, its SHA-256 checked on the drive, and only then
removed from the PC; a move survives the drive going away, the app closing and the PC restarting (`moves\<id>.json`), and
**Stop** deletes the unfinished copy from the drive. The app only, not `ark-cleanup-cli`.

* **Where it connects**: only to private IPv4 (10/8, 172.16/12, 192.168/16), link-local (169.254/16, fe80::/10), IPv6 ULA (fc00::/7) and loopback
  addresses, checked again on every connection and after every name lookup (a name that resolves to a public address is
  refused). Drives Windows already has mapped are checked the same way. Looking for drives happens only when the person clicks
  **Find my drive**, and then only at the PC's default gateway (TCP 445 and 21) and the shares it lists. SMB1-only servers
  are refused. ARK Cleanup never changes Windows' SMB settings: when Windows 11 24H2 refuses a router (SMB signing, guest
  access), it says so in plain words and suggests giving the share a password, or FTP.
* **Passwords**: SMB passwords stay with Windows (its prompt, "Remember my credentials" = Credential Manager). FTP passwords,
  only when "Remember on this PC" is ticked, are kept in Credential Manager as `ARK Cleanup drive: ftp://<host>:<port>`.
  Forget this drive deletes it.
* **On the PC**: `%LOCALAPPDATA%\ARK Cleanup\drives.json` (remembered drives, no passwords), `moves\<id>.json` (journals),
  `moved.json` (what was moved, for Bring back).
* **On the drive**: `ARK Cleanup\<PC name>\…` with the files in their folders below the user profile, plus
  `ARK Cleanup\.ark-destination` (the drive's id) and `ARK Cleanup\<PC name>\.ark-index.json` (each file's size, date
  and SHA-256).
* **With `AllowPermanentDelete=0`**, a moved file's original goes to the Recycle Bin (the space comes back when it is emptied).
* **ReportOnly** hides it too.

## Automation: `ark-cleanup-cli`

```text
ark-cleanup-cli scan  [--json FILE|-] [--csv FILE] [--max-tier N] [--no-system] [--no-duplicates] [--root DIR]… [--fail-above-gb N] [--no-paths]
ark-cleanup-cli clean --tier 1|2 | --ids ID,… [--rules RULE,…] [--recycle-bin|--permanent] [--empty-recycle-bin] [--dry-run] [--yes] [--json FILE|-]
ark-cleanup-cli system list | system run TASK [--yes]      (administrator or SYSTEM)
ark-cleanup-cli policy [--json] · rules · audit [--max N] · version
```

| Exit code | Meaning |
|---|---|
| 0 | done |
| 1 | error |
| 2 | usage (including "tier 3 is never cleaned by tier": name items with `--ids`) |
| 3 | partly done (files in use were skipped) |
| 4 | blocked by policy |
| 5 | needs administrator (`system run`) |
| 6 | needs Windows |
| 10 | `scan --fail-above-gb`: more than that was found (for detection scripts) |

Per-user caches belong to the signed-in user: run `scan`/`clean` **in the user's context**. Windows-level tasks
(`system run`) need administrator rights or SYSTEM. Ready-made scripts in `packaging/intune/`:

* `Detect-ArkCleanupSafe.ps1` + `Remediate-ArkCleanupSafe.ps1`: an Intune Remediation (run as logged-on user) that cleans
  "Safe to clean" when more than 5 GB has built up.
* `Run-SystemCleanup.ps1`: Windows-level tasks as SYSTEM (platform script, SCCM, scheduled task).

### JSON report (`scan --json`)

Schema id `ark-cleanup.report/1` (fields are only ever added; a rename gets a new id):

```json
{ "schema": "ark-cleanup.report/1", "version": "1.0.0", "machine": "PC-042", "user": "alex", "generated": "2026-11-12T09:27:00+00:00",
  "durationSeconds": 41.2, "managed": true, "filesSeen": 412339,
  "volumes": [{ "name": "Windows (C:)", "root": "C:\\", "totalBytes": 511…, "freeBytes": 48…, "isSystem": true }],
  "totals": { "safeBytes": 21…, "restorableBytes": 29…, "reviewBytes": 93…, "systemBytes": 37…, "count": 58 },
  "findings": [{ "id": "dev.npm:2e0e19cbc283", "rule": "dev.npm", "category": "pkg-cache", "tier": 1, "kind": "files",
                 "title": "Downloaded tool parts", "owner": "npm (JavaScript packages)", "detail": "C:\\Users\\alex\\AppData\\Local\\npm-cache",
                 "bytes": 2516582400, "files": 18234, "action": "Remove", "tool": "npm cache clean --force",
                 "evidence": ["18,234 files."], "closeFirst": [], "paths": ["…"] }],
  "spaceByKind": { "Videos": 24…, "Code & projects": 11… } }
```

Finding ids are stable across scans (rule + path hash), so `clean --ids` can act on a report produced earlier.

## Audit and logging

* **On the PC, always**: `%LOCALAPPDATA%\ARK Cleanup\audit\<yyyy-MM>.jsonl`, one JSON object per removed path, refusal and system
  task: time, machine, user, version, edition, action, finding id, rule, category, tier, path, bytes, mode
  (`delete`, `delete-contents`, `recycle-bin`), outcome (`deleted`, `partial`, `recycled`, `skipped`, `refused`, `gone`), reason.
* **Moves**: action `move`, one per file (outcome `done` with mode `permanent` or `recycle`, or `failed`/`skipped` with the
  reason), `move-summary` per move (outcome `done`, `stopped` or `drive-full`) and `bring-back`. They carry a `destination`
  field: the drive's name and, for a moved file, its path on the drive.
* **Central** (policy `AuditLogPath`): the same lines appended to `<share>\<COMPUTERNAME>.jsonl`. Give users append rights only.
* **Application event log** (MSI installs, source `ARK Cleanup`): event 1000 = removal summary, 1001 = Windows-level task,
  1002 = move summary (a warning when the drive filled up), 1003 = bring back; warnings for refusals and failures. Per-file
  detail stays in the JSON log.

## Security model

* ARK Cleanup runs as the user (`asInvoker`). Windows-level tasks run in a separate copy of `ArkCleanup.exe --elevated <pipe>`, started
  with one UAC prompt per session (MSI, portable, organisation MSIX), never in the Store edition.
* The app and the helper talk over a named pipe with a random name per session. Only the same Windows user (and elevated
  administrators, for a person who typed an administrator's password at the prompt) can open it, and the helper serves the
  pipe only after checking that the process at the other end runs the same `ArkCleanup.exe` file it does
  (`ElevationPipe` in `WindowsPlatform.cs`; not `PipeOptions.CurrentUserOnly`, which always refuses across elevation).
* The helper accepts only **task ids from a fixed list** (`SystemTaskIds`); no paths, commands or file names cross the boundary.
  Each task finds its targets again itself (shadow copies by id from its own query, driver packages from its own
  supersession analysis, profiles from the registry with SID validation) and uses Windows' own mechanism (DISM, Disk Cleanup
  handlers via `/sagerun`, `Delete-DeliveryOptimizationCache`, `powercfg`, `pnputil` without `/force`, `vssadmin`, `Win32_UserProfile`).
* Tools are started by absolute path in `System32`, never through PATH. PowerShell gets fixed `-Command` text (single-quoted,
  only validated GUIDs/SIDs/numbers inserted), never `-EncodedCommand`.
* Policy is enforced again inside the helper. A same-user process that could reach the pipe could at most start one of the
  allow-listed clean-ups the user already consented to via UAC.
* The only network code is "Move to a drive" (above): it connects to the PC's own gateway and to home-network addresses
  only, never to the internet, and sends nothing but the files the person chose and the two small files that identify the
  drive. There is no telemetry, update check or account. The MSIX declares only `runFullTrust` (no `internetClient`
  or `privateNetworkClientServer`); full-trust apps are not limited by network capabilities, which is why the home-network
  check is in the code. The packaging tests assert the MSIX declares no internet capability.

## Shared PCs, kiosks, VDI

* Report-only pilots: `ReportOnly=1` + `AuditLogPath` gives a fleet-wide picture via `scan --json` without changing anything.
* Classrooms / shared PCs: `AllowProfileCleanup=1`, `ProfileMaxAgeDays=60`, run `ark-cleanup-cli system run user-profiles --yes` as SYSTEM.
* Developer workstations: `DisabledRules` = `dev.nuget.packages`, `dev.gradle.caches` keeps big package stores out of suggestions.
