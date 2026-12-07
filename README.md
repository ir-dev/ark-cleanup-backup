<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="brand/mark-dark.svg">
  <img src="brand/mark.svg" alt="The ARK mark" width="120">
</picture>

# ARK Cleanup

**Free up space on Windows, Mac and Android without the guesswork.**<br>
Three plain cards, the reason behind every suggestion, and nothing ever leaves the device.

[![Release workflow](https://github.com/ir-dev/ark-cleanup-backup/actions/workflows/release.yml/badge.svg)](https://github.com/ir-dev/ark-cleanup-backup/actions/workflows/release.yml)
[![Windows CI](https://github.com/ir-dev/ark-cleanup-backup/actions/workflows/win-cleanup.yml/badge.svg)](https://github.com/ir-dev/ark-cleanup-backup/actions/workflows/win-cleanup.yml)
[![Latest release](https://img.shields.io/github/v/release/ir-dev/ark-cleanup-backup?include_prereleases&sort=semver&display_name=tag&label=release&color=2a5d66)](https://github.com/ir-dev/ark-cleanup-backup/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/ir-dev/ark-cleanup-backup/total?label=downloads&color=2a5d66)](https://github.com/ir-dev/ark-cleanup-backup/releases)
[![Licence: Apache 2.0](https://img.shields.io/badge/licence-Apache%202.0-2a5d66)](LICENSE)

[![Windows 10 (2004) or later, x64 and ARM64](https://img.shields.io/badge/Windows-10%20%282004%29%2B%20%7C%20x64%2C%20ARM64-2a5d66)](#download)
[![macOS 11 or later, Apple silicon](https://img.shields.io/badge/macOS-11%2B%20%7C%20Apple%20silicon-2a5d66?logo=apple&logoColor=white)](#download)
[![Android 8.0 or later](https://img.shields.io/badge/Android-8.0%2B%20%7C%20app%20and%20web%20app-2a5d66?logo=android&logoColor=white)](#download)

[![Works offline](https://img.shields.io/badge/works-offline-377d5e)](#security-and-privacy)
[![No telemetry](https://img.shields.io/badge/telemetry-none-377d5e)](#security-and-privacy)
[![SHA-256 for every file](https://img.shields.io/badge/checksums-SHA--256-377d5e)](#download)
[![MSI, MSIX, Group Policy, Intune](https://img.shields.io/badge/enterprise-MSI%20%7C%20MSIX%20%7C%20ADMX%20%7C%20Intune-35648c)](#for-it-teams)

[![.NET 10 and Avalonia 12](https://img.shields.io/badge/.NET%2010-Avalonia%2012-142b33)](win-cleanup/README.md)
[![Kotlin and Jetpack Compose](https://img.shields.io/badge/Kotlin-Jetpack%20Compose-142b33?logo=kotlin&logoColor=white)](android-cleanup/README.md)
[![Python 3.9 or later](https://img.shields.io/badge/Python-3.9%2B-142b33?logo=python&logoColor=white)](mac-cleanup/README.md)

[**Download**](https://github.com/ir-dev/ark-cleanup-backup/releases/latest) ·
[For IT teams](#for-it-teams) ·
[Security and privacy](#security-and-privacy) ·
[Build from source](#build-from-source) ·
[Releases](RELEASING.md)

</div>

---

ARK Cleanup finds what is filling up a PC, a Mac or a phone and sorts it into three plain cards. It says why for
every item, and removes only what you pick. There is one app per platform, with the same cards in the same words on
each, and every one of them works offline and sends nothing anywhere.

## The three cards

| Card | What lands on it | Removing it |
|---|---|---|
| **Safe to clean** | Temporary files your apps keep to start faster. They come back on their own, so there is nothing to lose. | One button: “Clean all of this”. |
| **Easy to get back** | Installers you already used, developer packages, tool downloads, exact duplicates. Each is one download or rebuild away. | Opens a list. Nothing is picked for you. |
| **Worth a look** | Big files only you can judge: videos, virtual machine disks, AI models, forgotten downloads. Nothing here goes unless you pick it. | Removing needs a tick: “I have looked at them”. |

Every suggestion carries its reason, such as *“Nothing in it changed for 214 days”*, *“Recognised by billing-api.csproj
next to it”* or *“Same bytes as holiday.mp4, which stays”*.

## Download

Every release carries all three apps. GitHub Actions builds them from a tagged commit, runs each app's tests first,
and publishes them with a SHA-256 for every file. Get them from the
[**latest release**](https://github.com/ir-dev/ark-cleanup-backup/releases/latest) or from the landing page.

| Platform | Needs | File | Use it for |
|---|---|---|---|
| **Windows** | Windows 10 version 2004 or later, x64 or ARM64 | `ARK-Cleanup-<v>-<arch>.msi` | Per-machine install. Intune (Win32 app), Configuration Manager, Group Policy |
| | | `ARK-Cleanup-<v>-<arch>-portable.zip` | No install: evaluation, and scripts with `ark-cleanup-cli.exe` |
| | | `ARK-Cleanup-<v>-<arch>.msix` | Organisation MSIX: Intune line-of-business app or App Installer |
| **macOS** | macOS 11 or later, Apple silicon | `ARK-Cleanup-<v>-arm64.dmg` (or `.zip`) | Drag to Applications. It brings its own Python |
| **Android** | Android 8.0 or later | `ark-cleanup-<v>.apk` | The full app, with All files access and a 30-day bin |
| | | `ark-cleanup-<v>-without-all-files.apk` | The same app without that permission: you add folders instead |
| | any HTTPS host | `ark-cleanup-web-app-<v>.zip` | The Android web app (PWA): static files to host yourself |

Each release also holds `SHA256SUMS.txt` and `downloads.json` (the same list, for scripts). To check a download:

```text
shasum -a 256 -c SHA256SUMS.txt --ignore-missing                 # macOS, Linux
Get-FileHash .\ARK-Cleanup-<v>-x64.msi -Algorithm SHA256         # Windows: compare with SHA256SUMS.txt
```

## For IT teams

ARK Cleanup & Backup, the Windows app, is built for managed PCs. The details are in [`win-cleanup/ENTERPRISE.md`](win-cleanup/ENTERPRISE.md).

| | |
|---|---|
| **Silent install** | `msiexec /i ARK-Cleanup-<v>-x64.msi /qn` (`ADDTOPATH=1` puts `ark-cleanup-cli` on PATH). Per machine, upgrades in place, `msiexec /x … /qn` to remove |
| **Intune and Configuration Manager** | The MSI as a Win32 app (detected by product code), the organisation MSIX as a line-of-business app, and detect/remediate scripts in [`win-cleanup/packaging/intune/`](win-cleanup/packaging/intune/) |
| **Group Policy** | ADMX/ADML in [`win-cleanup/packaging/policy/`](win-cleanup/packaging/policy/): report-only mode, cap which cards can be cleaned, Recycle Bin only, switch off rules, exclude folders, a central audit folder. Computer policy wins over user policy, value by value |
| **Audit trail** | One JSON line per removed path in a per-user log, optionally appended to a share too, and (MSI installs) summaries in the Application event log under the source “ARK Cleanup” |
| **Least privilege** | Runs as the user. Windows-level tasks go to a helper behind one UAC prompt, which accepts only task names from a fixed list, never a path or a command, over a pipe only the same user can open |
| **Automation** | `ark-cleanup-cli`: scan to JSON, dry runs, the policy in force, the rule list |
| **Shared PCs, kiosks, VDI** | Report-only pilots across a fleet, and removal of user profiles nobody has used in a set number of days |

```powershell
msiexec /i ARK-Cleanup-<v>-x64.msi /qn                     # install silently, for everyone on the PC
ark-cleanup-cli scan --no-system --json scan.json --top 15  # what could go, as JSON
ark-cleanup-cli clean --tier 1 --dry-run                    # a dry run of the "Safe to clean" card
ark-cleanup-cli policy                                      # the policy in force on this PC
```

## Security and privacy

- **Nothing leaves the device.** There is no account, no ads and no telemetry. The Windows app has no network code, and
  its MSIX declares no internet capability. The Android app's release build is rejected if it asks for internet
  access. The Mac screen listens on 127.0.0.1 only, and every request needs a code that only the page ARK Cleanup
  opened knows.
- **Only what you picked, only where the scan saw it.** Only items from the latest scan can be removed, at the exact
  path the scan found. System folders, your main folders, credentials, keys and `.ssh` are always refused. Files an app
  is using are named and skipped, never forced.
- **Undo where the device allows.** A removal offers the Recycle Bin, the Trash or the Android app's 30-day bin
  wherever the device has one.
- **Built in the open.** Releases are built by GitHub Actions from a tagged commit. Every file is listed with its
  SHA-256, and the Gradle wrapper is checked against gradle.org's published checksums before the Android build runs.
  The signing keys live only in Actions secrets, never in this repository.
- Privacy policy: one page for every app, [android-cleanup/pwa-app/app/privacy.html](android-cleanup/pwa-app/app/privacy.html),
  live at https://ark-cleanup-android.immanuel.co/privacy.html with the web app.

## Platform status

| | Windows | macOS | Android |
|---|---|---|---|
| **Built with** | .NET 10, Avalonia 12 | Python 3.9+, Flask, PyInstaller | Kotlin, Jetpack Compose. Web app: a PWA in plain JavaScript |
| **Signing today** | A throwaway test certificate, until a code-signing certificate is added (`RELEASING.md`) | Ad-hoc, not notarised | The Google Play upload key |
| **Stores** | Microsoft Store: coming | — | Google Play: coming |
| **Proven so far** | Unit and UI tests. CI installs and removes the MSI and MSIX on `windows-latest`. Not yet installed on a real Windows PC | Unit tests, and a smoke test of the built app in every build | Unit tests, emulators for Android 8.0 to 16. Not yet on a physical phone |
| **Version lives in** | `win-cleanup/Directory.Build.props` | `mac-cleanup/ark_cleanup/__init__.py` | `android-app/app/build.gradle.kts`, `pwa-app/app/js/version.js` |

These are preview builds. What is and is not proven is listed at the end of each app's README.

## Repository layout

| Folder | What it is | Start with |
|---|---|---|
| [`win-cleanup/`](win-cleanup/README.md) | **ARK Cleanup & Backup** (Windows): .NET 10 + Avalonia 12. Installer (MSI), portable zip, organisation MSIX, Microsoft Store MSIX. Group Policy, Intune, `ark-cleanup-cli` | `README.md`, `RELEASE.md`, `ENTERPRISE.md` |
| [`mac-cleanup/`](mac-cleanup/README.md) | **ARK Cleanup for Mac**: Python, a guided screen in the browser, packaged as `ARK Cleanup.app` / `.dmg`. The same package runs on Linux and Windows | `README.md` |
| [`android-cleanup/`](android-cleanup/README.md) | **ARK Cleanup for Android**: `android-app/` (Kotlin, Jetpack Compose, for Google Play) and `pwa-app/` (an installable web app), built on one set of rules | `README.md`, then each app's own |
| [`brand/`](brand/README.md) | **ARK Harbour**, the house style all the apps share: colour tokens (Harbour Light and Harbour Night), the ARK mark as vectors, the wordmark rules, and `make_brand.py`, which writes them into every app (`--check` catches drift). [`preview.html`](brand/preview.html) shows it on one page | `brand/README.md` |
| `index.html`, `assets/` | The landing page and its images | — |
| [`build.sh`](build.sh) | Builds every app and collects the downloads in `dist/` | `./build.sh --help` |
| [`.github/`](.github/workflows/) | `release.yml` (build all three apps, publish a release), `publish-site.yml` (the landing page, over FTP), `win-cleanup.yml` (Windows CI on real Windows), `secret-scan.yml` (every push and pull request, with [`.gitleaks.toml`](.gitleaks.toml)); `hooks/pre-commit` runs the same scan before each commit | [`RELEASING.md`](RELEASING.md) |
| [`LICENSE`](LICENSE), [`NOTICE`](NOTICE), [`TRADEMARKS.md`](TRADEMARKS.md) | Apache 2.0 for the code; the name, mark, icons and store graphics stay the owner's | — |

## One look everywhere

Every app uses the **ARK Harbour** style. The icon is the two-tone ARK mark on a Deep Harbour tile, and every screen
has the mark plus the wordmark at the top (**ARK** in the accent colour, **Cleanup** in ink). The colours are cream
and teal in light mode and teal-black in dark. None of it is copied by hand: it is generated from `brand/` (see
[`brand/README.md`](brand/README.md)). After changing it, run `python3 brand/make_brand.py` and rebuild.

## Build from source

```text
./build.sh                    # Windows, macOS, Android (app + web app): tests, builds, then dist/
./build.sh --test-sign        # the same, with the Windows files signed by a throwaway test certificate (shipped as .cer)
./build.sh macos android      # only some apps
./build.sh --collect          # build nothing; gather what each app's own dist/ already holds
```

It runs on macOS, because the Mac app can only be built on a Mac. Each app needs its own tools:

- Windows: the .NET 10 SDK and `brew install msitools osslsigncode`.
- macOS: `uv`.
- Android: the Android SDK with JDK 17, and its signing set up (`android-cleanup/android-app/RELEASE.md`).
- Web app: Node 20+ for its tests.

Each app keeps its own build script and its own `dist/`. `build.sh` runs them, then hard-links the files people
download into `dist/` (so nothing is stored twice) and writes:

```text
dist/windows/   ARK-Cleanup-<v>-x64.msi, -arm64.msi, -portable.zip per arch, organisation .msix per arch (+ test .cer)
dist/macos/     ARK-Cleanup-<v>-arm64.dmg, .zip
dist/android/   ark-cleanup-<v>.apk, ark-cleanup-<v>-without-all-files.apk, ark-cleanup-web-app-<v>.zip
dist/SHA256SUMS.txt, dist/README.txt
dist/downloads.js   the list index.html shows (versions, sizes, SHA-256)
```

Some files are uploads, not downloads, and stay in the app's own `dist/`: the Google Play bundle (`.aab`) with its
`mapping.txt`, and the Microsoft Store package (once `win-cleanup/packaging/msix/identity.json` holds the Store
identity). `dist/` is git-ignored, because the builds are large (each MSIX is over 100 MB).

## Releases and the landing page

A release is one tag. Push `v2026.11.1` (or run the **release** workflow by hand) and GitHub Actions does the rest:

```mermaid
flowchart LR
  T["git tag v2026.11.1"] --> W["Windows<br/>macOS runner"] & M["macOS<br/>macOS runner"] & A["Android + web app<br/>Ubuntu runner"]
  W & M & A --> R["GitHub release<br/>every file, SHA256SUMS.txt, downloads.json"]
  R --> S["Landing page over FTP<br/>download links point at the release"]
```

Nothing is published unless all three apps build and pass their tests. The landing page is published again whenever
`index.html` or `assets/` change on `main`, always linking to the newest release. [`RELEASING.md`](RELEASING.md) covers
the steps, the secrets (signing keys and FTP), and what to do when a run fails.

The page itself is static and loads nothing from other sites. Opened from a checkout, it lists the local `dist/`
instead; without a build, its download section says that nothing has been built yet. The Android web app is deployed
separately: copy `android-cleanup/pwa-app/app/` to its own HTTPS address (see `android-cleanup/pwa-app/README.md`).

## Licence

The code is licensed under the [Apache License 2.0](LICENSE) (see also [`NOTICE`](NOTICE)). The name **ARK Cleanup**,
the ARK mark, the app icons and the store graphics are not covered by it: see [`TRADEMARKS.md`](TRADEMARKS.md).
The open-source libraries inside the apps keep their own licences.

This repository is public. Before committing, enable the secret check once per clone with
`git config core.hooksPath .github/hooks` (it needs `gitleaks`: `brew install gitleaks`); the same check runs on every
push and pull request.
