# ARK Cleanup & Backup (ARK Cleanup for Windows)

ARK Cleanup & Backup (ARK Cleanup for short) finds what is filling up a Windows PC, says in plain words why each item is safe to remove (or not),
and removes only what you pick. It works offline: no account, no advertising, no telemetry. The one thing that uses the
network is **Move to a drive**, and only to a drive of yours on the home network (see below).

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

## The five parts

| Page | What it does |
|---|---|
| **Clean** | A ring showing how full the Windows drive is, one sentence ("You could free up to 58 GB"), the three cards. *Clean all of this* on the first card; the others open a list grouped by the app or project the files belong to, with a search box, a switch per group and per item, *Show me*, *Hide this*, a sticky bar that totals the selection with **Move to a drive** beside *Free up space*, and one confirmation (Recycle Bin, Delete now, or *Move them to a drive instead*; a tick for "Worth a look"). |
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
* **Only to a drive at home.** Every address, and every address a name resolves to, must be private, link-local or
  loopback; checked on every connection. SMB1-only routers are refused. Windows 11 24H2's SMB refusals (signing, guest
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
to the backup, with the folder on the drive its files go to. They have the engine and its tests only: there is no Back up
by itself screen in this app yet.

Code: `src/ArkCleanup.Core/Moving/` (MoveCore, the engine, folder and FTP targets, home-network guard, store),
`src/ArkCleanup.Windows/Drives.cs` + `NativeDrives.cs` (drives, shares, credentials, keep-awake, link speed),
`src/ArkCleanup.App/ViewModels/MoveViewModel.cs` + `Views/MoveView.axaml`, `Controls/AnimatedWebp.cs`.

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
                         Back up by itself: Backup, OwnFolders, RestoreAll, Cloud, BackupTask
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
  invocations, the UAC launch) is compiled and reviewed but unexecuted. The 7 Windows-only tests in `WindowsTests` (junctions,
  hard links, allocated size, the real Recycle Bin, registry policy, known folders + installed apps + the inspector, the same-user pipe)
  run in the GitHub workflow on `windows-latest` once this folder is pushed.
* None of the packages has been **installed** on Windows: MSI install/upgrade/uninstall, `Add-AppxPackage` of the MSIX
  (format and signatures were checked offline, not by Windows' own installer), and Partner Center's package validation.
  Wine was not an option (Homebrew disabled its cask for failing Gatekeeper).
* `packaging/build.ps1` (makeappx, makepri, WiX, signtool) has not run. The workflow runs it unsigned on every push.
* No Store submission yet: the Store identity in `packaging/msix/identity.json` must come from your Partner Center
  account (then `ARK_CLEANUP_EDITIONS=store packaging/mac/build.sh`), and production signing needs your certificate.
* English only (text is in the sources, as in the sibling apps).
