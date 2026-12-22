# ARK Cleanup & Backup (ARK Cleanup for Windows)

ARK Cleanup & Backup (ARK Cleanup for short) finds what is filling up a Windows PC, says in plain words why each item is safe to remove (or not),
and removes only what you pick. It works offline: no account, no advertising, no telemetry. The only things that use the
network are **Move to a drive** and **Back up by itself**, and only to a drive of yours (see below).

It is the Windows member of the ARK Cleanup family, built on the same three cards and the same wording as
[`../mac-cleanup`](../mac-cleanup/README.md) (Python, the macOS app) and [`../android-cleanup`](../android-cleanup/README.md)
(PWA and native app): **Safe to clean**, **Easy to get back**, **Worth a look**.

## Editions: one codebase, four ways to install

| Edition | Built as | For | Windows-level clean-ups (System page) |
|---|---|---|---|
| **Microsoft Store** | MSIX bundle (x64 + ARM64), signed by the Store | everyone | handed to Windows Settings (the Store does not approve elevation) |
| **Organisation MSIX** | MSIX bundle with `allowElevation`, signed with your certificate | Intune / App Installer | elevated helper, one UAC prompt per session |
| **Installer** | per-machine MSI (WiX 5), silent install | Intune Win32, SCCM, GPO, winget | elevated helper; `ark-cleanup-cli system run` as SYSTEM |
| **Portable** | zip | trying it, USB sticks | elevated helper |

Every edition includes `ark-cleanup-cli.exe` for scripts (an app execution alias in the MSIX editions). The edition is detected at
run time (package identity and its manifest, or where the exe lives); nothing is compiled differently.

## Run it

```text
dotnet run --project src/ArkCleanup.App -- --sample     # the app on the built-in sample PC (any OS: this is how the screens are developed)
dotnet run --project src/ArkCleanup.App                 # on Windows: scans this PC
dotnet run --project src/ArkCleanup.Cli -- help         # the command line (on macOS/Linux add --sample)

dotnet test --project tests/ArkCleanup.Core.Tests       # rules, scanner, guards, policy, audit, elevation protocol, parsers, packaging
ARK_CLEANUP_SHOTS=$PWD/.shots dotnet test --project tests/ArkCleanup.App.Tests   # every screen headless, light and dark, plus the Store screenshots

pwsh packaging/build.ps1                             # on Windows: tests, then portable zip, MSI, Store and organisation MSIX into dist/<version>/
packaging/mac/build.sh                               # on macOS/Linux: the same deliverables (msitools wixl, tools/MsixPack, osslsigncode), each verified
uv run tools/make_assets.py                          # redraw the icon, tiles and store logo after ../brand/make_brand.py
```

Needs the .NET 10 SDK (pinned in `global.json`). Installers build on Windows (Windows SDK) or on macOS/Linux
(`brew install msitools osslsigncode`); see `RELEASE.md` › Two ways to build.
Windows 10 version 2004 (build 19041) or later, x64 or ARM64.

## The six parts

| Page | What it does |
|---|---|
| **Clean** | A ring showing how full the Windows drive is, one sentence ("You could free up to 58 GB"), the three cards. *Clean all of this* on the first card; the others open a list grouped by the app or project the files belong to, with a search box, a switch per group and per item, *Show me*, *Hide this*, a sticky bar that totals the selection with **Move to a drive** beside *Free up space*, and one confirmation (Recycle Bin, Delete now, or *Move them to a drive instead*; a tick for "Worth a look"). Below the cards, the **Back up by itself** card. |
| **Backup** | **Back up by itself**: the one plain answer, the switch, the drive, the folders, Check my backup, Bring everything back, everyone on the drive, Make room by itself (below). |
| **Windows** | Windows' own leftovers: update files, the previous Windows, upgrade leftovers, the update sharing cache, the component store (DISM), memory dumps, error reports, old logs, restore points, the hibernation file, older driver packages, unused profiles (policy), CompactOS. *Measure everything* sizes the admin-only ones. |
| **Apps** | Large apps Windows has no record of you opening in months (UserAssist), superseded .NET SDKs, Steam games not played in months, big Epic games, and what starts with Windows (switched off the Task Manager way). |
| **Insights** | Drives, space by kind of file, biggest folders, tool clean-ups (WSL disks, Docker, Outlook's offline copy, search index, Storage Sense, pending restart), and what ARK Cleanup deliberately leaves alone. |
| **Settings** | Thresholds, Recycle Bin by default, folders never looked in, extra folders, hidden items, theme, **Moved to a drive** (with *Bring back*), the history (audit log), policy in force, about and privacy. |

## What it looks for

| Card | Examples |
|---|---|
| **Safe to clean** | `%TEMP%` (only items untouched for 2 days, by creation *and* change time), Chromium and Gecko browser caches per profile (Chrome, Edge, Brave, Vivaldi, Opera, Firefox, Thunderbird…), cache folders inside any app's data (Electron apps: Slack, Discord, Teams, VS Code…), Service Worker caches, crash reports, logs (only folders that really hold logs), DirectX/NVIDIA/AMD/Intel shader caches, INetCache, WER, CrashDumps, thumbnail and icon caches, RDP cache, Store-app TempState, npm/Yarn/pip/uv/NuGet/Go/Cargo caches, VS MEF cache, superseded VS Code-family extension versions, workspace storage of deleted folders, old CachedData, caches of IDE versions you replaced, Squirrel update packages, Steam/Epic web caches, the Recycle Bin |
| **Easy to get back** | `node_modules`, `bin`/`obj`, `target`, `.venv`… *only with a marker beside them* (`package.json`, `*.csproj`, `Cargo.toml`, `pyvenv.cfg`…), NuGet/Gradle/Maven/Go/Pub stores, Playwright/Cypress browsers, Android system images, Hugging Face cache, used installers (with "an app called … is installed" evidence), archives already unpacked, ISO images, byte-identical duplicates (the copy in your own folders stays), classic-Teams leftovers, old JetBrains settings, IDE indexes, Spotify offline storage, **OneDrive files made online-only instead of deleted** |
| **Worth a look** | big files and videos, VM disks (`.vhdx`, `.vmdk`…), AI models (`.gguf`, Ollama, LM Studio), Android virtual devices (with their `.ini`), iPhone backups, old screenshots and game clips, forgotten downloads, large app data unchanged for a year |

The catalogue is data: `src/ArkCleanup.Core/Catalogue/LocationRules.cs` (known places, one line each), `Names.cs` (browsers, cache
names, artefact markers, extensions), `Categories.cs` (cards and wording). `ark-cleanup-cli rules` prints all of it.

### Intelligent, but never a guess

Every suggestion carries the facts behind it, shown on screen and in reports: "Nothing in it changed for 214 days",
"Recognised by billing-api.csproj next to it", "Same bytes as C:\Users\…\Videos\holiday.mp4, which stays",
"Windows has no record of you opening it from Start, the taskbar or the desktop in 10 months", "Already unpacked into
'photos-2024' next to it". Deterministic: fixed rules, sorted listings, no sampling; the same disk gives the same list.

* **Sizes are what you would get back**: allocated bytes (compressed, sparse and MFT-resident files), cloud placeholders count as 0 and are never read, hard links are one file.
* **Apps that hold files**: "Google Chrome is open: close it first"; files in use are named via Restart Manager ("in use by Microsoft Teams").
* **Unused apps** only when Windows' own launch record (UserAssist) exists; if "Let Windows track app launches" is off, ARK Cleanup says so instead of guessing.
* **Orphaned workspaces** only when the drive is present and the folder is not (an unplugged drive is never "gone").
* **Windows.old**: how many of the 10 rollback days are left. **Hibernation**: reduced size keeps Fast Startup; desktops vs laptops. **Windows Update**: refused while updates install or a restart is pending.
* **Old drivers**: superseded versions not used by any device, removed with `pnputil` without `/force`, so Windows refuses anything still needed.

## Guards on removing (checked at the moment of removal)

* Only findings the latest scan issued, with exactly the paths it issued; never a protected place (Windows, Program Files,
  your top-level folders, credentials, keys, `.ssh`, Office's upload cache, Package Cache, ARK Cleanup's own data).
* Never through a link: links inside a folder are removed as links, and a folder swapped for a junction after the scan is refused.
* Reviewed files that changed since the scan stay; a duplicate goes only while its twin is still there with the same size.
* The Recycle Bin only where Windows really keeps the item (drive has a bin, path not too long, fits the bin); otherwise skipped and said so, never silently deleted. `FOF_WANTNUKEWARNING` as a last line.
* "Safe to clean" items are deleted (not recycled); everything else follows the person's choice, and policy can force the Recycle Bin.
* Files in use are skipped, never forced. Every path's outcome goes to the audit log.

The elevated helper accepts only a task id from a fixed list and finds its own targets again; it never receives a path or command.
See `ENTERPRISE.md` › Security model.

## Move to a drive

Big files you want to keep but not on this PC (videos, photo folders, old projects) can go to your own drive instead of
the bin: a USB disk plugged into the PC, or a USB disk on your router or a NAS. Shared contract with the Mac and Android
apps: `../move-spec/SPEC.md` (wording, journal, on-drive layout, test vectors); the plan: `../NETWORK-STORAGE.md`.

* **Pick → sign in → check → moving → done.** *Find my drive* looks only at the PC's default gateway (TCP 445 for
  SMB, 21 for FTP; shares listed with `NetShareEnum`) and at drives Windows already has mapped; or type an address.
  SMB goes through Windows' own client (`WNetAddConnection2/3`, the system credential prompt); FTP through FluentFTP
  (passive, EPSV then PASV, TLS whenever offered, names in UTF-8). A new FTP server then asks **Choose a folder on
  {drive}** (open, Up one folder, New folder, Use this folder); a remembered one keeps its folder. The check measures
  room and speed and estimates the time.
* **Home first.** A drive found on the network, and every address a name for a drive at home resolves to, must be
  private, link-local or loopback; checked on every connection. Only an FTP address the person types can lead beyond
  home (SPEC.md "Servers beyond home": TLS with a certificate that checks out). This app has no screen yet for the
  questions about an unchecked certificate or a server that does not encrypt, so such a server is not used. SMB1-only
  routers are refused. Windows 11 24H2's SMB refusals (signing, guest
  access) are explained in plain words; ARK Cleanup never changes Windows' settings.
* **Copied, checked, then removed.** 4 MiB chunks with SHA-256 each; the whole file is read back from the drive and
  compared; a bad chunk is rewritten once; the file is renamed into place and checked again for changes on the PC before
  the original is deleted (or, under `AllowPermanentDelete=0`, sent to the Recycle Bin). Never binned otherwise: the
  checked copy is the backup.
* **Survives everything.** A journal (`%LOCALAPPDATA%\ARK Cleanup\moves\<id>.json`) resumes after the drive drops out
  (it waits and carries on), the app closes or the PC restarts; a full drive stops cleanly; files over 4 GB skip FAT32
  drives; the PC stays awake (`SetThreadExecutionState`) and pauses at low battery. Quitting leaves a move interrupted:
  **Carry on** resumes it, **Stop** deletes the unfinished copy. While a move runs its files leave the lists.
* **Bring back** (Settings › Moved to a drive) copies a file home, checks its SHA-256 and keeps the drive's copy.
* **Policy**: `AllowMoveToDrive`, `AllowFtp`, `RequireFtps`, `AllowedDestinations` (`ENTERPRISE.md`). Every moved file is
  in the audit log with its destination.
* **Set-up guide**: numbered steps and an animated WebP (`src/ArkCleanup.App/Assets/Guide/drive-guide.webp`, made by
  `../guide/`), played frame by frame with SkiaSharp; only the steps when Windows' animations are off.

Back up by itself, Make room by itself and Bring everything back (`Backup.cs`, `RestoreAll.cs`) follow
`../move-spec/SPEC.md` too, with **Folders of your own** (`OwnFolders.cs`, added 2026-12-05): any folder on the PC added
to the backup, with the folder on the drive its files go to. Their screen is the next section.

The third round of SPEC.md, "a backup a family can live with" (`BackupFamily.cs`, added 2026-12-15), is in the engine
too. A run that reached the drive ends by reading a few copies back (**Check my backup**: at most once a day, never
after **Back up now**), leaving this PC's `.ark-status.json` in its folder, reading the other devices' status files into
the local `family.json`, and making sure `Read me first.txt` is in the drive's `ARK Cleanup` folder. A check never
removes an original and never deletes anything on the drive: a copy that reads wrong while its original is still good
is renamed "name (damaged).ext" and copied again; any other is left where it is and reported. A status file is only ever
shown. The screen binds to one object, `BackupKeeper.Status()` (`BackupStatus`): the one plain answer (headline,
sentence, button), **Everyone on {drive}**, the room line and what the last check found, with the wording made by
`MoveCore` (`HealthWords`, `FamilyLine`, `CheckText`, `Runway`, `ReadmeText`).

The review of the Mac reference (2026-12-16, vectors version 3) changed this round, and the port follows it. A file too
big for a FAT32 drive, or one the app may not read, is named in its own answer (`cannot`) and no longer makes the backup
look late. A check calls nothing damaged on a drive that went away or was swapped (it stops and says so), skips a copy
whose original cannot be looked at or is on a disk that is not connected, steps aside within a file when a move asks for
the drive, and is dated only when it went through everything it picked. A copy marked damaged is no copy anywhere: it is
copied again and not counted as safe, offered to Make room or brought back (Bring everything back takes the newest
version that is sound). Each step after a run stands on its own, the Read me is
renewed only when it is exactly an older text of the app's own (so a family's notes in it stay), times read "today at
7:42" or, where the PC writes 12-hour times, "today at 7:42 PM", and one index entry with a name no path can hold never
stops a run, a check, Make room or a restore. Decided after that (2026-12-16): "a file the backup copies today" includes
the kinds chosen, so with photos and videos only, the damaged copy of any other file is marked and stays, and Make room
never removes its original; an FTP drive that asks to be signed in again during a check counts as a drive that went
away; the check after a run goes by the clock as it starts (`lastOk` stays the run's own time); and `safe` counts the
index as that check left it.

Code: `src/ArkCleanup.Core/Moving/` (MoveCore, the engine, folder and FTP targets, home-network guard, store),
`src/ArkCleanup.Windows/Drives.cs` + `NativeDrives.cs` (drives, shares, credentials, keep-awake, link speed),
`src/ArkCleanup.App/ViewModels/MoveViewModel.cs` + `Views/MoveView.axaml`, `Controls/AnimatedWebp.cs`.

## Back up by itself

The **Backup** page (added 2026-12-16) is SPEC.md's "The screen in every app", its eight parts in that order: the one
plain answer with its one button (**Set up backup**, **Back up now**, **Sign in** or **OK**); the switch; **Where** (the
drive, and the room left on it); **What** (photos and videos, or everything; the usual folders to tick, at least one;
**Add a folder…** with its folder on the drive); **When** (**Also on battery**); **Back up now** · **Check my backup** ·
**Bring everything back**; **Everyone on {drive}**; **Make room by itself** (**Make room now** asks once). **Sign in**
checks that the drive at that address holds the backup's own marker and never makes one there
(`DriveFiles.ExpectMarkerAsync`): another drive, or a new disk, gets *This is not {drive}* and nothing changes (SPEC.md
"Signing in again proves the drive"). Check my backup never looks up a network or device path (`\\server\…`) that the
drive's index names outside the backup's folders (`BackupCheck.MayLookAt`), and Make room tests a place against the
chosen folders before it looks at it, so a written-to drive cannot make Windows sign in to a server. A drive that
carries the backup drive's id at another place (`DriveService.SamePlace`; every drive plugged in counts as one place,
since the backup finds its USB drive by its marker on any letter) is refused for a move and for Bring everything back
with *{drive} holds your backup* (`DriveService.HoldsBackupAsync`), and taken only by Change. While a check's damaged
copies wait for OK, Make room removes nothing. Check my backup never says "Every copy … was checked" of an index that
is missing or cannot be read (`DriveFiles.LoadIndexAsync`), and a chosen folder Windows will not let the app open
counts as one that cannot be backed up rather than as nothing to copy. All it shows
is `BackupKeeper.Status()`; its jobs (a run, a check, Make room now) work in the background one at a time, and stop where
they are when the window closes (a run's journal stays). Text from a drive (device names, file names) is only ever plain
text.

* **One choice sets it up.** *Set up backup* opens Move to a drive's picker, with its sign-in and check but no speed
  test; the drive that passes the check becomes the backup's, the switch goes on and a first run starts under the usual
  conditions. *Bring everything back* uses the same picker, then lists the drive's device folders, this PC's first; the
  restore holds the drive like a backup run (`RestoreAll.RunHoldingAsync`).
* **The card.** Below the three cards on the Clean page: the same answer and button; anywhere else on it opens the page.
* **The scheduled task** (installed and portable editions, `BackupScheduler.KeepsTask`). The switch, *Also on battery*
  and the drive keep one per-user task in step (`BackupScheduler.Sync` with `BackupTask`'s definition, registered with
  `schtasks`, never elevated): at sign-in and every 15 minutes it starts `ArkCleanup.exe --backup`, which opens no window,
  does one run when one is due (`Services/QuietBackup.cs`) and otherwise ends at once. Without *Also on battery* Windows
  starts it only on AC power. When Windows refuses the task, the page says so and the app backs up while it is open
  instead.
* **The Store and organisation MSIX editions** register no task (a package cannot schedule its own executable in a
  supported way). While the app is open, it offers a run every 15 minutes (the first two minutes after it opens) when
  one is due, and the page says "This edition backs up while ARK Cleanup is open. Keep it open, or click Back up now."
* **Never on the sample PC**: no task, no turns, and `--backup --sample` (or `--backup` anywhere but Windows) does nothing.
* **Policy**: `AllowBackup` or `AllowMoveToDrive` off hides the switch and shows the organisation's words on the page and
  the card; `AllowMakeRoom` off (or report-only) does the same for Make room by itself. A run refuses to start under
  such a policy, and the task removes itself at its next start.
* Times are the PC's own: its culture and time zone ("today at 7:42 PM" where it writes 12-hour times).

Code: `src/ArkCleanup.App/ViewModels/BackupViewModel.cs` + `Views/BackupView.axaml` (the page, the card in
`Views/CleanView.axaml`, the sheets in `MainWindow.axaml`), `Program.cs` (`--backup`), `Services/QuietBackup.cs`,
`src/ArkCleanup.Windows/Cloud.cs` (`WindowsBackupSchedule`).

## What it leaves alone, deliberately

The registry ("registry cleaners" free nothing and break things), `WinSxS` by hand (DISM instead), `C:\Windows\Installer`,
Package Cache, Prefetch, the page file, Office's upload cache, mailboxes, browser history/cookies/passwords, credentials and keys.
The Insights page explains each.

## Layout

```text
src/ArkCleanup.Core/        no Windows API: runs and is tested anywhere
  Catalogue/             Categories (cards, wording), LocationRules, Names (browsers, artefacts, extensions), Owners
  Scanning/              Walker (safe enumeration), ScanContext, phases: KnownPhases, EditorPhases, AppDataPhase, HomePhases; Scanner (finalise, sort)
  Actions/               Remover (guards), SafeDelete (no-follow delete), ProtectedPaths
  Inspection/            Parsers (VDF, UserAssist, DISM, docker df, PowerShell JSON, SDK/driver supersession), SystemCatalogue, StartupApps
  Elevation/             the helper protocol (line-delimited JSON over a pipe), ElevatedWorker, ElevationSession
  Moving/                Move to a drive: MoveCore (shared rules), MoveEngine, BringBack, FolderTarget, FtpTarget, HomeNetwork, DriveService, MoveStore;
                         Back up by itself: Backup, BackupFamily (check my backup, everyone on the drive, the status the screen shows),
                         OwnFolders, RestoreAll, Cloud, BackupTask
  Policy/ Audit/ Settings/ Reporting/ Json/ Platform/ Sample/
src/ArkCleanup.Windows/     P/Invoke, file facts, Recycle Bin, known folders, registry policy, edition, event log, Restart Manager,
                         WindowsSystemInspector (unelevated), WindowsSystemTasks (elevated), ElevationLauncher/ElevatedHost, InstalledApps, startup apps
src/ArkCleanup.App/         Avalonia 12 UI (ArkCleanup.exe; also the elevated helper with --elevated)
src/ArkCleanup.Cli/         ark-cleanup-cli.exe
tests/ArkCleanup.Core.Tests core + packaging tests; WindowsTests run only on Windows (CI)
tests/ArkCleanup.App.Tests  headless UI tests and screenshots
packaging/               build.ps1 (Windows), mac/build.sh + mac/ArkCleanup.wixl.wxs (macOS/Linux), msix/ (manifest, identity, assets, appinstaller), msi/ (WiX 5), policy/ (ADMX/ADML), intune/, winget/, brand/
store/                   listing, Partner Center answers, screenshots (the privacy policy is ../android-cleanup/pwa-app/app/privacy.html)
tools/make_assets.py     icon, tiles and store logo from the ARK Harbour masters in packaging/brand/ (../brand/README.md)
tools/MsixPack/          msixpack: builds and checks MSIX packages on any OS (block map, content types, PE architecture vs manifest)
```

Version: `<Version>` in `Directory.Build.props` is the only place; assemblies, the MSIX and MSI versions and the About page read it
(a test enforces it). Packages: `Directory.Packages.props`.

## What has and has not been proven

Proven here (macOS, 2026-11-12):

* **Core**: 61 tests (of 68; the other 7 need Windows) on a Windows-shaped profile in a temp folder: every phase, determinism, nesting, policy (disabled rules,
  max tier, exclusions, report-only), hidden items, every removal guard including a real symbolic link inside a cache and a
  folder swapped for a link after the scan, the Recycle Bin fallbacks, the audit log, the elevation protocol over a real named
  pipe, every parser against captured tool output, and the packaging files (manifests, assets at the right sizes, ADMX/ADML in
  step with the code, one version).
* **UI**: 12 headless tests render every page with Skia and drive the flows on the sample PC: clean all, list selection and
  the bar, Recycle Bin choice, the tick for "Worth a look", search and hide, Analyze and a Windows task, the Store edition,
  report-only policy, startup switches. The screenshots in `store/screenshots` come from them.
* **Today's counts** (2026-12-17): Core 247 tests, 228 pass here and 19 are skipped (8 need Windows, 11 the FTP and SMB
  test rig in `../move-spec/test-drive/`); UI 37, all pass. Sixteen of the UI tests are Back up by itself
  (`BackupScreens.cs`), light and dark: set up by one choice and the first run; the damaged answer until OK; files that
  cannot be backed up; the card; both policies; the kinds hint and the last ticked folder; Make room now asking once;
  Bring everything back; a folder of your own; the Store edition's turns with no task; the installed edition's task kept
  in step, and refused, against a pretend Task Scheduler; what `--backup` starts; and **Sign in** finding another drive,
  or a new disk, at the backup drive's address (nothing written or remembered) and then its own; and a drive that holds
  the backup's folder at another place, refused for Bring everything back and taken by Change.
* **Windows build**: `dotnet publish -r win-x64` from macOS produces `ArkCleanup.exe` (GUI) and `ark-cleanup-cli.exe` (console)
  with icon, version and manifest embedded, plus the Skia/ANGLE natives and the UI Automation backend; 109 MB, ~50 MB zipped.
* **Deliverables** (`packaging/mac/build.sh`, 2026-11-12, `dist/1.0.0/`): portable zips, MSIs and organisation MSIX for x64 and
  ARM64, and the Store MSIX (built with placeholder identity, so not yet uploadable). Each was checked after building:
  zips pass `unzip -t`; each MSI has the right template (`x64;1033`, `Arm64;1033`), per-machine install, the fixed
  UpgradeCode and major-upgrade rows, and its embedded cabinet extracts to 231 files byte-identical to the build;
  each MSIX's 1,912/2,046 blocks match its block map. The exes, MSIs and organisation MSIX are signed with a throwaway
  test certificate, and `osslsigncode verify` recomputes the package digests (block map, content types, data,
  central directory) and accepts the signature. The packer's own tests catch a single changed byte, a wrong-architecture
  executable and unfilled manifest tokens.
* **CLI**: every command and exit code against the sample; the PowerShell scripts parse.

**Not yet proven**, because this Mac has no Windows:

* ARK Cleanup has **never run on a real Windows PC**. The Windows-only code (P/Invoke, registry, shell, DISM/cleanmgr/pnputil/vssadmin
  invocations, the UAC launch) is compiled and reviewed but unexecuted. The Windows-only tests in `WindowsTests` (junctions,
  hard links, allocated size, the real Recycle Bin, registry policy, known folders + installed apps + the inspector, the elevation
  pipe, and a pipe made by another program refused) run in the GitHub workflow on `windows-latest` once this folder is pushed.
* First run of the installed MSI on Windows 11 (2026-12-22): **Measure everything** said "The administrator helper did not
  answer". The helper got through UAC but refused the app's pipe, because `PipeOptions.CurrentUserOnly` compares the pipe's owner
  with an elevated token's owner (the Administrators group). Fixed with `ElevationPipe` (`WindowsPlatform.cs`); a helper that
  stops early is now reported at once, in plain words.
* None of the packages has been **installed** on Windows: MSI install/upgrade/uninstall, `Add-AppxPackage` of the MSIX
  (format and signatures were checked offline, not by Windows' own installer), and Partner Center's package validation.
  Wine was not an option (Homebrew disabled its cask for failing Gatekeeper).
* `packaging/build.ps1` (makeappx, makepri, WiX, signtool) has not run. The workflow runs it unsigned on every push.
* Back up by itself has run only on the sample PC: registering the task with `schtasks`, Task Scheduler starting
  `ArkCleanup.exe --backup` (and its AC-power and network conditions), the Store edition's turns while open, signing in
  again to a drive on the network from the answer, and the page with a real USB disk, share or cloud folder are untried.
* No Store submission yet: the Store identity in `packaging/msix/identity.json` must come from your Partner Center
  account (then `ARK_CLEANUP_EDITIONS=store packaging/mac/build.sh`), and production signing needs your certificate.
* English only (text is in the sources, as in the sibling apps).
