# ARK Cleanup — local disk-space advisor

ARK Cleanup finds what can be removed from a full disk, says why each item is safe (or not), ranks
everything deterministically, and gives you a screen to delete from. It runs on macOS, Linux and
Windows. Nothing leaves your machine ([privacy policy](../android-cleanup/pwa-app/app/privacy.html#macos), shared by every ARK Cleanup app).

Three ways to get it:

| | What you get | How |
|---|---|---|
| **macOS app** | `ARK Cleanup.app` in a `.dmg`: double-click, the screen opens in your browser. Nothing to install, not even Python. | build it with `packaging/macos/build.sh`, see [The macOS app](#the-macos-app) |
| **Installed package** | the commands `ark-cleanup`, `ark-cleanup-app` and `ark-cleanup-desktop` on your PATH | `uv tool install .` (or `pipx install .`, `pip install .`) from this folder |
| **From the checkout** | the same, with nothing installed | `uv run app.py` or `python3 classic.py` |

Two screens share the same scanner, rules and delete actions:

| | Guided screen (Flask) | Classic screen (standard library) |
|---|---|---|
| Start | `uv run app.py` (fetches Flask for the run), `python3 app.py` after `pip install -r requirements.txt`, or `ark-cleanup-app` once installed | `python3 classic.py` or `ark-cleanup`, no dependencies |
| For | anyone: plain language, grouped by app, three cards, one big button | people who want every path in a sortable table |
| Headless | `python3 app.py --report` | `python3 classic.py --report` or `--json out.json` |

Windows: `py app.py` / `py classic.py`. Both screens bind to 127.0.0.1 and every API call needs a
per-run token that only the served page knows, so other sites in your browser cannot reach them.

## The guided screen

* A ring shows how full the disk is, then one sentence: "You could free up to 310 GB".
* Three cards in plain words. **Safe to clean** (temporary files apps rebuild on their own) has a
  single *Clean all of this* button. **Easy to get back** (installers already used, developer
  packages, tool caches, duplicates) and **Worth a look** (big files only you can judge) open a
  list instead; nothing in them is ever pre-selected.
* Lists are grouped by the app or project the files belong to: "Google Chrome · 7.7 GB · saved
  website files", "Project: svg-designer · 4.3 GB · developer packages & build output". A
  switch per group or per item, a search box, *Show me* to reveal the file, *Hide this* so it is
  never suggested again.
* A sticky bar totals what you picked; *Free up space* asks once: move to Trash (safest) or delete
  now, with a warning if anything from *Worth a look* is included, then shows what was freed and
  offers to empty the Trash.
* **More ways to free space** lists tool-owned cleanups (`docker system prune`, `brew cleanup`,
  `uv cache clean`…) with plain titles and Run / Copy buttons.
* **Move to a drive** (next to *Free up space*, and a third choice in its sheet) copies the picked files to a
  drive instead of deleting them, checks every copy, and only then removes the file here. See below.

## Move to a drive

The shared contract is [../move-spec/SPEC.md](../move-spec/SPEC.md) (wording, on-drive layout, the move, resume
rules); the reasons behind it are in [../NETWORK-STORAGE.md](../NETWORK-STORAGE.md). This app is the reference
implementation.

* **Where files can go:** a drive plugged into the Mac, a shared folder macOS has connected (router drive, NAS),
  the router's drive over FTP/FTPS, a cloud folder, or an FTP server whose address the person types.
  - *A cloud folder* is found, never typed (`drives.cloud_folders`): the folders the sync apps registered under
    `~/Library/CloudStorage` (OneDrive, Dropbox, Google Drive, Box), iCloud Drive, and the older `~/Dropbox` /
    `~/OneDrive*`. ARK Cleanup does not sign in and holds no token. It places an APFS clone of the file in
    `ARK Cleanup/` there (`dest.CloudDest`), checks it, and the sync app uploads it. After a move the file lives in
    the cloud folder, still on this Mac, until the sync app reports it uploaded; only then is it made online-only
    (`dest.cloud_release`, tried again later while it is still uploading: `mover.Releases`), and the space counts as
    freed only when the file really is a placeholder.
  - *An FTP server* (at home or beyond) is followed, after sign-in, by **Choose a folder on {drive}**
    (`/api/drives/folders`, `/api/drives/folder`; `dest.FtpDest.folders`, `use_ftp_folder`, `make_ftp_folder`). It
    opens at the typed folder, else where the server put the person (`PWD`). Nothing is written while they look
    around; **Use this folder** is tested (ARK Cleanup's folder made there, or found) before the check. A remembered
    FTP drive keeps its folder; another folder on the same server is a new drive.
  - *A server beyond the home network* is reached only for an address the person typed. `movecore.server_trust`
    decides: TLS with a checked certificate goes ahead; a certificate that cannot be checked is shown by fingerprint
    and pinned once accepted; a server without TLS needs a plain "yes" first; a changed certificate stops everything.
    The app never falls back from TLS to plain by itself, and *Find my drive* still looks only at home.
* **Finding the drive** happens only on *Find my drive*: the drives macOS has, the router at the gateway address
  (ports 445 and 21), and Bonjour `_smb._tcp` / `_ftp._tcp` for 3 s. No network sweep. macOS itself connects SMB
  shares (`open smb://…`, its own password window and Keychain); the screen waits for the volume to appear.
* **The move:** biggest files first, 4 MiB chunks with SHA-256 each, a journal in `~/.ark-cleanup/moves/`, a
  read-back check that repairs bad chunks, then the original is removed for good (the copy is the safety copy).
  Cut connections, a drive that goes away, Pause, Quit or a crash all resume from the last checked chunk.
  Quitting leaves the move interrupted; closing the tab does not stop it.
* **What it keeps:** `~/.ark-cleanup/drives.json` (remembered drives, no passwords), `moves/` (journals),
  `moved.json` (the Moved list, with *Bring back*). FTP passwords go to the Keychain only when *Remember* is ticked.
  On the drive: `ARK Cleanup/.ark-destination` (its id) and `ARK Cleanup/<Mac name>/.ark-index.json`.
* **Code:** `movecore.py` (pure rules, vectors in `../move-spec/`), `dest.py` (folder, cloud and FTP destinations,
  the guard), `mover.py` (engine), `backup.py` (Back up by itself, Make room, Bring everything back, the agent),
  `drives.py` (finding), `keychain.py`, `web/static/move.js` and `backup.js` (screen).

## Back up by itself

The panel directly under the three cards. Rules and wording: [../move-spec/SPEC.md](../move-spec/SPEC.md).

* **The answer first** (third round, SPEC.md "A backup a family can live with"): the panel opens with one headline,
  one sentence and at most one button, from `movecore.backup_health` and `health_words`: *Not backed up yet* with
  **Set up backup**, *Everything is safe*, *3 new files are waiting*, *Not backed up for 9 days* with **Back up
  now** and the reason ("Waiting for My Passport. Check that it is plugged in and switched on."), *… needs you to
  sign in again* with **Sign in**, *Some copies on … are damaged* with **OK**, *1 file cannot be backed up* (a file
  over 4 GB on a FAT32 drive, or one the app may not read: named, and the backup is not called late for it).
  **Sign in** sends the drive's marker id with the check (`/api/drives/check` `expect`): the drive at that address
  must hold it, and no marker is made there; another drive, or a new disk, gets *This is not {drive}* and nothing
  is written or remembered (SPEC.md "Signing in again proves the drive"). `Backup.status()` gives them; times read
  "today at 7:42", or "today at 7:42 PM" when the Mac uses a 12-hour clock (`backup.said_when`; the page sends
  `X-Ark-Clock`).
* **What it does:** keeps the chosen folders (`~/Pictures` and `~/Movies`; photos and videos unless *Everything in
  these folders* is chosen) copied to one drive, newest first, through the same journal, chunks and read-back check
  as a move. The original stays. Hidden files, links, packages such as a `.photoslibrary`, online-only cloud files
  and the drive itself are never copied.
* **Folders of your own:** **Add a folder…** opens macOS's Choose window (`actions.choose_folder`, AppleScript via
  `osascript`, its arguments passed as `argv`), then asks which folder on the drive it goes to (offered: its path
  below home, or its own name outside home). Its files go to `ARK Cleanup/<Mac>/<that folder>/…`; the innermost
  ticked added folder decides. Change keeps what is already on the drive where it is; Remove keeps the copies and
  takes the folder out of Make room. Refused: the home folder and above, `~/Library`, the system's folders, hidden
  folders, links, packages and the drive itself (`backup.folder_problem`, `Backup.check_folder`). Kept in
  `backup.json` as `added: [{path, target}]`. Rules: SPEC.md "Folders of your own".
* **When:** while charging. On battery only if *Also on battery* is ticked, then only above 40% and never in Low
  Power Mode. Turning it on starts a run at once under those rules; **Back up now** skips them. The status line always says
  what it is doing or why it waits ("Waiting for the charger.", "Waiting for OneDrive.").
* **By itself:** turning it on writes `~/Library/LaunchAgents/co.immanuel.arkcleanup.backup.plist` and loads it.
  macOS then starts `ARK Cleanup --backup` (or `python -m ark_cleanup.backup` from a checkout) hourly and when a
  drive is connected, at low priority; it checks `auto_due` and `auto_may_run` first and exits within a second when
  there is nothing to do. Turning it off removes the agent. The agent is only loaded when `HOME` is the real home
  folder, so tests and scratch homes never register one.
* **Restore point:** every file has a journal entry with its checked chunks (`~/.ark-cleanup/moves/auto.json`).
  After a quit, a restart, the drive going away or the lid closing, the next run carries on from the last checked
  chunk; nothing asks for a tap. A failed run backs off (15 min, doubling to 6 h).
* **One job at a time:** a move started by hand takes over (`mover.WorkLock`, a lock file both the app and the agent
  honour); the backup stops after its current chunk and carries on at its next run.
* **Make room by itself** (off by default): removes originals that are safe on the drive: those safe for 30 days,
  only when the Mac is almost full, or each one as soon as its copy is checked (in the same run). **Make room now** does it once, after asking, in the background.
  Just before each removal the copy is read back from the drive and compared with the original (SHA-256 of both,
  `Backup._same_copy`); a copy that is gone or differs keeps its original and is copied again at the next run. While
  a check's damaged copies wait for **OK**, Make room removes nothing (a run leaves it out; **Make room now** says
  "Could not make room: some copies on … are damaged; press OK first."). The
  drive's index never decides what is removed: only files the backup itself would copy today, in a chosen folder
  and of the kinds chosen, are candidates (`backup.would_back_up`). What it removed shows under *Moved to a drive*,
  with *Bring back*.
* **Bring everything back** reads the drive's own index and copies everything back, on this Mac or a new one, with
  a check of each file and a resume of half-copied ones. A copy Check my backup marked damaged is left out, so the
  newest copy that is not damaged stands for its file. An index written by another device is not trusted: its files
  never land in `~/Library`, hidden folders or outside the home folder (`movecore.restore_relative`).
* **After the copying** (`Backup._after_run`), in a run that reached the drive: a few copies are read back once a day
  (automatic runs only), this Mac's `.ark-status.json` is written when it says something new or a day has passed (an
  idle hourly run leaves the drive untouched), the other devices' status files are read into `family.json` (only
  while the drive still holds the backup's marker; this Mac and at most 49 others), and `Read me first.txt` is
  written when `movecore.readme_due` says so. Each step is on its own: one that fails never stops the next, and
  nothing there can fail the run.
* **Everyone on the drive:** one line per device folder on the drive, this Mac first ("Pixel 8 · 4212 files · 38 GB ·
  safe as of today at 7:42", or "not backed up for 12 days"), and how long the drive's room lasts at the rate the
  household adds files ("My Passport has room for about 16 more months of new files."). A status file is a file on a
  drive: its words are only shown, as text, never acted on (`movecore.family_rows`).
* **Check my backup** reads copies back and compares their SHA-256 with the index (`Backup._check`; 50 copies or
  512 MB a day by itself, 200 or 2 GB when pressed). A copy is damaged only after two reads disagree while the drive
  still holds the backup's marker: a drive that went away, another in its place, or one that wants a new sign-in
  calls nothing damaged. The check after a run goes by the time the copying ended, so it never reads back what that
  run just copied, and the run's `safe` is counted after it. A
  damaged copy whose original is still here and still backed up is renamed "name (damaged).ext" and copied again;
  one whose original is here but no longer backed up is marked `damaged` in the index; one whose original is gone is
  marked and named in the answer. An original this Mac cannot look at just now (no permission, a disk not
  connected) leaves the copy for next time: it is never called lost. A marked entry is no copy anywhere
  (`movecore.is_damaged`). `checkedAt` moves on only when a check went through everything it picked and the index
  held copies: an index that is missing or holds none says "ARK Cleanup found no copies on … to check.", and one
  that is there but cannot be read (`mover.load_index`) says so; neither is "Every copy … was checked". It never
  deletes anything, here or on the drive.
* **The drive explains itself:** the drive check writes `ARK Cleanup/Read me first.txt` (`mover.ensure_readme`,
  `movecore.readme_text`): what the folder is, how to get the files back with or without the app, and how to move to
  a bigger drive (copy the whole folder; the backup carries on there, copying only what is new). It is written only
  when there is none or the file is exactly an older version's text (`movecore.readme_due`, `README_OLD`), so notes
  the family adds to it are kept.
* **Files that cannot be backed up:** a file over 4 GB on a FAT32 drive, or one the app may not read, is counted in
  `cannot` (with the reason and up to three names) instead of failing the run, so the rest is copied and the answer
  never turns into "Not backed up for 8 days" because of one file. A chosen folder macOS will not let the app open
  (`list_files`' `denied`) counts the same way, by its name, rather than as nothing to copy.
* **A copy of the backup's drive:** a drive that carries the backup drive's marker id at another place (its
  `ARK Cleanup` folder copied, or the drive at another address: `mover.same_place`) is refused for a move and for
  Bring everything back, before anything is written ("{drive} holds your backup", `mover.holds_backup`), and the
  backup keeps its drive. Chosen for the backup with Change, it takes the drive's place.
* **What it keeps:** `backup.json` (the choices and the last run, `since`, what the last check found, the files that
  cannot be backed up),
  `backed.json` (what is already safe, so a run need not read the drive first), `family.json` (what the last run saw
  on the drive), `release.json` (cloud copies still waiting to become online-only).
* **Testing by hand:** `../move-spec/test-drive/rig.sh up` starts SMB and FTP servers in Docker. An exFAT disk
  image makes a real plugged-in drive: `hdiutil create -size 300m -fs ExFAT -volname ARKTEST /tmp/t.dmg` and
  `hdiutil attach -nobrowse /tmp/t.dmg`.

## What it looks for

| Tier | Meaning | Examples |
|---|---|---|
| 1 Safe | regenerates on its own | `~/Library/Caches/*`, `~/.cache/*`, browser caches, logs, crash reports, DerivedData, pip / uv / npm caches, superseded VS Code extension versions, orphaned workspace storage, Trash |
| 2 Restorable | one command brings it back, or it is redundant | `node_modules`, `.venv`, `bin/obj`, `target`, NuGet / Gradle / Maven / Cargo / Go stores, Hugging Face cache, installers and old archives in Downloads, byte-identical duplicates, screenshots older than 90 days, simulators |
| 3 Review | large; only you know | files ≥ 250 MB, stale downloads, Docker / VM disk images, downloaded model weights, device backups, Xcode archives |

Six deterministic phases produce the list (fixed rules, sorted traversal, no sampling):

1. **Known locations** for the current OS (`ark_cleanup/rules.py`, `RULES`).
2. **Cache-named folders** inside app data: `Cache`, `Code Cache`, `GPUCache`, `CacheStorage`, `logs`, `Crashpad`… up to 8 levels deep under Application Support / Containers (`~/.config`, `%LOCALAPPDATA%` elsewhere).
3. **Home walk**: project artifacts recognised by folder name *plus* a marker in the parent (`bin/` next to a `.csproj`, `target/` next to `Cargo.toml`, any folder containing `pyvenv.cfg`), installers and archives in Downloads, large files, stale downloads, old screen captures. `.git`, cloud placeholders (iCloud dataless files, OneDrive on-demand) and symlinks are skipped; `~/Library` / `AppData` are left to phases 1–2.
4. **Editors**: VS Code / Cursor / Windsurf extension folders superseded by a newer version, and `workspaceStorage` entries whose folder no longer exists.
5. **Duplicates**: files ≥ 5 MB of equal size are hashed (first/last 64 KB, then fully up to 2 GB). The oldest copy is kept.
6. **Finalize**: nested items are dropped in favour of their outermost parent, sizes are allocated bytes (sparse files such as `Docker.raw` show what they really use), items on the keep list are excluded from totals, and `score = log2(size) × tier weight × staleness` is attached.

The default order is tier, then size, then path, so the output is reproducible run to run.

## The classic screen

* Disk gauge, scan progress, and three tier tiles (click to filter). Tier 1 is pre-selected when the scan finishes.
* Filter by text, category and minimum size; sort by priority, score, size, age or path.
* **Show** reveals the item in Finder / Explorer / your file manager. **Keep** hides it from totals on every future scan (stored in `~/.ark-cleanup/keep.json`).
* **Delete selected…** asks for a mode: *Move to Trash* (recoverable; macOS `~/.Trash`, freedesktop Trash on Linux, Recycle Bin on Windows) or *Delete permanently*. The Trash item itself is always emptied permanently. After a Trash move you can empty the Trash from the same dialog.
* **Also consider**: tool-owned cleanups (`docker system prune`, `brew cleanup`, `uv cache clean`, `dotnet nuget locals all --clear`, `xcrun simctl delete unavailable`, …) shown only when the tool is installed, with Copy and, where safe, Run.
* Export the full list as CSV or JSON.

Safety: the server only ever deletes paths the scan produced, refuses protected locations (home, Documents, `/System`, `~/.ssh`…), never follows symlinks, and refuses to delete while a scan is running.

## The macOS app

`ARK Cleanup.app` is the guided screen packaged with its own Python, so it runs on a Mac that has
nothing installed. It is an *agent* app: no Dock icon and no window of its own. Double-click it
and the screen opens in your default browser; the app lives as long as that tab.

* **Quit ARK Cleanup** (top right of the screen) stops it at once. Closing the tab stops it within
  about twenty seconds; if the page can not say goodbye (browser crash, sleep), it stops after three
  minutes without a heartbeat. A delete that is under way always finishes first. While files are being
  moved to a drive it does not stop by itself; Quit leaves the move interrupted, to carry on next time.
* Launching it again while it runs opens the **same screen** instead of a second scan. It knows via
  `~/.ark-cleanup/instance.json`, which is removed on exit and ignored when stale.
* Its output goes to `~/Library/Logs/ARK Cleanup/ark-cleanup.log` (Console.app shows it), rotated at 2 MB.
* The next launch scans again: nothing is kept between runs except the keep list and Move to a drive's records.
* On macOS 15 and later, macOS asks once whether ARK Cleanup may find devices on the local network, the first
  time it looks for or connects to a router drive (`NSLocalNetworkUsageDescription` in the bundle). A drive
  plugged into the Mac and shares macOS connected itself work without it.

### Build it

```text
brew install uv                  # the only prerequisite; codesign, hdiutil, iconutil come with macOS
packaging/macos/build.sh         # about two minutes
```

The script fetches a Python (3.12 by default, `ARK_CLEANUP_PYTHON=3.13` to change), PyInstaller and
Pillow into `build/macos/venv`, builds the icon from the brand art (`make_icon.py`), freezes `ark_cleanup.desktop` with
`ark_cleanup.spec`, signs the bundle, checks `ARK Cleanup --version` inside it, and writes to `dist/macos/`:

```text
ARK Cleanup.app                      the bundle (arm64 on Apple silicon, x86_64 on an Intel Mac)
ARK-Cleanup-<version>-<arch>.dmg     drag-to-Applications disk image
ARK-Cleanup-<version>-<arch>.zip     the same bundle, zipped
```

The version comes from `ark_cleanup/__init__.py` and lands in `Info.plist` and the file names. The
bundle is built for the CPU of the Mac that runs the script; a universal build would need a
universal Python (python.org installer) and `target_arch="universal2"` in the spec.

### Signing

Without `CODESIGN_IDENTITY` the bundle is **ad-hoc signed**: it runs on the Mac that built it, and on
another Mac macOS asks once for right-click > Open (or `xattr -dr com.apple.quarantine
"/Applications/ARK Cleanup.app"`). For distribution, sign with your Developer ID and notarize; the script
uses the hardened runtime and `entitlements.plist` (the two entitlements PyInstaller needs):

```text
CODESIGN_IDENTITY="Developer ID Application: Your Name (TEAMID)" packaging/macos/build.sh
xcrun notarytool submit dist/macos/ARK-Cleanup-<version>-arm64.dmg --keychain-profile <profile> --wait
xcrun stapler staple dist/macos/ARK-Cleanup-<version>-arm64.dmg
```

## Options

```text
--root DIR         folder to search (repeatable; default: your home)
--large-mb N       file size that lands in the review tier (250)
--stale-days N     a download untouched this long is stale (180)
--dup-min-mb N     smallest file considered for duplicates (5)
--workers N        measurement threads (4 per CPU, max 32)
--port N           fixed port for the screen
--no-browser       do not open the browser
--top N            rows in --report (40)
```

`ark-cleanup-desktop` (what the app bundle runs) takes the scan and server options above plus
`--idle-seconds N` (quit after this long without a heartbeat, 180) and `--no-detach` (serve from
the launcher process itself; inside the bundle the launcher normally hands the server to a
background process so that the app can be launched again while it runs).

## Tests

```text
python3 -m unittest discover -s tests -v
```

The tests build a synthetic home folder and cover artifact detection with markers, Downloads
rules, duplicate detection, nesting, determinism, the keep list, trash/permanent deletion guards,
both servers' token and host checks, the plain-language owner names, and the desktop launcher:
lifecycle rules (idle, goodbye, Quit, nothing stops mid-request), the single-instance record, the
app-mode API, the server stopping on Quit, and that every launcher answers `--version`.

`tests/test_backup.py` covers Back up by itself (a run, what it skips, the waits, a cut mid-file that carries on by
itself, back-off), Make room, Bring everything back (this Mac, another device's folder, a tampered index), cloud
folders, the LaunchAgent file and the lock between a move and a backup; and the third round (`Family`, `SaidWhen`):
the answer, the status file and Everyone on the drive with hostile status files, an idle run that writes nothing,
the Read me (the family's notes kept), Check my backup (damaged, missing, lost, a drive that stops answering or is
swapped mid-check or wants a new sign-in, one bad read, a tampered index, an original it may not read, a disk not
connected, online-only cloud copies, a move that asks for the drive mid-file, a file whose kind is no longer chosen,
a tap during a check), a damaged copy left out of Bring everything back, a file too big for FAT32, names no path can
hold, the room line and moving to a bigger drive. Its servers-beyond-home tests need the test
drive.

`tests/test_move.py` covers Move to a drive: every section of the shared vectors, the engine against a folder
(a whole move, a cut and resume, a paused app that quits and carries on, chunk repair, a file changed mid-move,
name collisions, a full drive, FAT32's 4 GB limit, Stop, Bring back, the battery pause), and the home-network
guard. Its FTP tests run against the test drive (`../move-spec/test-drive/rig.sh up`) and skip when it is down.
`test_web.py` drives the same flow through the API.

## Layout

```text
pyproject.toml           the package `ark-cleanup`: commands ark-cleanup, ark-cleanup-app, ark-cleanup-desktop
app.py                   guided screen launcher (Flask; PEP 723 header so `uv run app.py` needs no setup)
classic.py               classic screen launcher (standard library only)
ark_cleanup/__main__.py  `python -m ark_cleanup` = the guided screen
ark_cleanup/cli.py       shared arguments, headless report, the main_classic / main_guided entry points
ark_cleanup/desktop.py   what ARK Cleanup.app runs: log file, single instance, heartbeat / Quit lifecycle
ark_cleanup/rules.py     the catalogue: categories, per-OS locations, artifact names, hints
ark_cleanup/scanner.py   phases 1–6, threaded measurement, duplicate hashing, scoring
ark_cleanup/actions.py   trash, permanent delete, empty trash, reveal, run hint
ark_cleanup/movecore.py  Move to a drive: the pure rules every app shares (../move-spec/SPEC.md)
ark_cleanup/dest.py      destinations (a folder on a drive, FTP/FTPS) and the home-network guard
ark_cleanup/mover.py     the move engine: plan, copy, check, remove, resume, Moved list, Bring back
ark_cleanup/drives.py    Find my drive: mounted volumes, the router's ports 445/21, Bonjour, `open smb://`
ark_cleanup/keychain.py  FTP passwords in the Keychain (Security.framework through ctypes)
ark_cleanup/friendly.py  plain-language labels and "which app owns this" for the guided screen
ark_cleanup/server.py    127.0.0.1 HTTP server + JSON API (classic screen)
ark_cleanup/static/      classic screen: index.html, style.css, app.js, mark.svg, mark-dark.svg, favicon.png
ark_cleanup/web/         Flask app factory, templates/index.html, static/ui.css, ui.js, move.js, guide/ (set-up video), images
packaging/brand/         app-icon.png / app-icon-small.png: the icon masters the .icns is cut from (generated)
packaging/macos/         build.sh, ark_cleanup.spec (PyInstaller), make_icon.py, launcher.py, entitlements.plist
tests/                 unittest suite (Flask tests skip when Flask is absent)
```

Brand: the **ARK Harbour** style (`../brand/README.md`). The colours at the top of `ui.css` and `style.css`, the
header marks, the favicons, the theme-color tags and the icon masters in `packaging/brand/` are all written by
`python3 ../brand/make_brand.py`; do not edit them here. `build.sh` cuts the .icns from the masters
(`packaging/macos/make_icon.py`).

Renamed from Reclaim to ARK Cleanup in 0.3.0: the keep list moved from `~/.reclaim` to `~/.ark-cleanup` (moved
over by itself on the first run, `ark_cleanup/util.py` `data_dir`), and the log from `~/Library/Logs/Reclaim` to
`~/Library/Logs/ARK Cleanup` (the old log folder is left alone; delete it whenever you like).

Version: `__version__` in `ark_cleanup/__init__.py` is the only place; the package metadata, the
`--version` flag, the page footer and the app bundle all read it.
