# Move to a drive: plan (router USB drive, network share, FTP)

Plan written 2026-12-03, before any code. The research it rests on is condensed at the end. Policies change: re-read
the linked pages on the day each app ships.

## Status (2026-12-03, uncommitted)

Built in all three apps to [move-spec/SPEC.md](move-spec/SPEC.md). Nothing has been tried on a real router, a real
Windows PC or a physical phone yet.

| App | Tested here | Not yet proven | Known gaps |
|---|---|---|---|
| Mac (reference) | 74 unit/API tests; end to end in Chrome with a real exFAT disk image and the FTP test drive, including a hard kill mid-move and Carry on | A real router drive; macOS's own SMB mount (`open smb://`) with a router; the Local Network prompt in the signed .app | None known |
| Windows | Core 99 passed (7 Windows-only skipped), App 20/20, FTP against the test drive | Share sign-in (WNetAddConnection2), share listing, Credential Manager, USB drives, the real 24H2 error codes, packaging | Single files only (no folders); no mDNS; with `AllowPermanentDelete=0` originals go to the Recycle Bin (open question in SPEC); after a restart the pending move's files show in the lists again |
| Android | 96 unit tests (10 against the test drive's SMB, SMB1 and FTP), lint, debug and R8 release builds; permission list checked by `tools/permissions.txt` | Every screen, the Android 14+ transfer job and its notification, the 8–13 WorkManager steps, Keystore passwords, mDNS, a real router | Moves do not survive a reboot (shown as interrupted); after an app restart mid-move the files show in the lists again; FTPS servers that require TLS session reuse refuse encrypted data; Doze slows 8–13 moves |

Still open for Immanuel: the Data safety answer (both readings are in `android-app/store/play-console.md`), the
Windows Recycle Bin question above, version numbers (Windows 1.1.0 suggested; Android stays 1.0.0 unless 1.0.0
reaches a Play track first; Mac 0.3.0 → 0.4.0), and screenshots of the new screens for the stores and the landing page.

## Second round: status (2026-12-04, uncommitted)

After trying the first round, Immanuel asked for more (2026-12-03): FTP and cloud folders such as OneDrive and Dropbox
as destinations, a backup that runs fully by itself with a restore point it restarts from, and care for the battery,
so that ordinary people can look after their memories without hurdles. This replaces "drives only, never internet
servers" below. The contract is the second-round part of [move-spec/SPEC.md](move-spec/SPEC.md); its particulars
(decisions 5 to 9) were chosen while building and are his to confirm. Everything below this section describes the
first round and is kept as the record of why.

What was added, in every app: **a cloud folder** and **a server you type** as destinations; **Back up by itself**;
**Make room by itself** (off unless chosen); **Bring everything back**.

| App | Tested here | Not yet proven |
|---|---|---|
| Mac (reference) | 111 unit/API tests, none skipped with the test drive up (FTPS beyond home with a checked, pinned and changed certificate; plain FTP only after a yes). In Chrome against a scratch home with a pretend OneDrive folder: turn on, "Waiting for the charger." on battery, Back up now, Make room now, Bring everything back, no page errors. A real `python -m ark_cleanup.backup` process killed mid-copy and mid-check: the next run finished the same file, and the copy matched. | A real OneDrive, Dropbox, Google Drive or iCloud folder (the only one on this Mac belongs to an employer, so it was left alone): the "uploaded" answer and making a file online-only. The LaunchAgent in the signed .app: macOS's Files and Folders questions for Pictures and Movies, and reading an FTP password from the Keychain in the background. |
| Windows | Core 142 passed (7 skipped: FTP rig, Windows-only), App 21; FTP and choosing its folder against the test drive. Back up by itself, Make room by itself and Bring everything back as engine and wording only, with no screen until the third round. | A real PC: OneDrive's Files On-Demand ("online-only"), the scheduled task, Credential Manager. There is no screen yet for the question about a server beyond home (the sign-in returns to the list). |
| Android | 173 unit tests, lint clean; OneDrive and Dropbox against fakes of their APIs; FTP folder step against fakes. | Every new screen on a phone; a real OneDrive or Dropbox sign-in (it needs the app ids below); the background turns on Android 8–13 and 14+; a typed server beyond home (the move sheet never routes one yet). |

Only Immanuel can do these:

- **Confirm the particulars** in SPEC.md decisions 5 to 9 (which clouds, charging and Wi-Fi by default, Make room off by
  default with "30 days", "almost full" and, since 2026-12-04, "Remove each file as soon as it is safe on the drive",
  nothing for SFTP, WebDAV or Google Drive on Android yet).
- **Register the two cloud apps for Android** and put their ids in the build settings (`arkOneDriveClientId`,
  `arkDropboxAppKey`); until then the Android app simply does not offer that cloud:
  - Microsoft Entra: a public client (no secret), delegated permission `Files.ReadWrite.AppFolder` and
    `offline_access`, personal and work accounts, the app's redirect address.
  - Dropbox: an app with **App folder** access, PKCE, no secret, the app's redirect address.
- **Google Play Data safety:** the app can now send photos and videos to OneDrive or Dropbox when the person sets
  that up. The privacy page (4 December 2026) already says so; the Play form has to match it.
- **Release notes:** the privacy page promises that a change which sends anything off the device is announced in the
  release notes before that version ships.
- Version numbers, new screenshots, and a try on a real router, cloud account, PC and phone.

## Third round: a backup a family can live with (2026-12-16, uncommitted)

Immanuel asked (2026-12-15) for a backup that a middle-class family can keep without hurdles: one drive at home,
several phones and a computer, nobody who wants to read a manual. The contract is the third-round part of
[move-spec/SPEC.md](move-spec/SPEC.md) ("A backup a family can live with"). Its particulars (decisions 10 to 19) were
chosen while building and are his to confirm.

What was added, in every app:
- **the Back up by itself screen**, which opens with one plain answer to "is everything safe?", and a card for it on
  the first screen (Windows and Android had the engine but no screen until now);
- **Everyone on {drive}**: each device leaves a small status file in its own folder, and every app shows them all;
- **`Read me first.txt`** on the drive, which keeps any notes the family adds;
- **Check my backup**: copies are read back a little in every run, and more when asked. A bad copy is made again while
  its original is still here, and nothing is ever deleted;
- **the room on the drive**, said in weeks or months;
- a weekly **reminder** on a phone;
- **a file that cannot be backed up** (over 4 GB on FAT32, or not allowed to be read) is named, and no longer makes
  the backup look late. On Windows, neither does a file another app keeps open.

| App | Tested here | Not yet proven |
|---|---|---|
| Mac (reference) | 194 unit/API tests (13 need the test drive and skip without it); the shared vectors, version 3. In Chrome against a scratch home: the answer when safe, late, off and damaged, and the guide's pictures. | A drive shared with a real Windows PC and phone; the check run by the LaunchAgent in the signed .app; a real FAT32 drive holding a file over 4 GB; a real cloud folder. |
| Windows | Core 243 tests (19 need the test drive or real Windows), App 36 on headless screens: setting up in one choice and the first run, damaged until OK, the cannot answer, the card, both policies, the kinds hint, Make room now asking once, Bring everything back, a folder of your own, the Store edition's turns while the app is open, the installed edition's task kept in step (against a pretend Task Scheduler), the `--backup` decision, the dark theme. 0 build warnings. | Nothing has run on real Windows: the task registered with `schtasks` and started by Task Scheduler under its power and network conditions, the task removing itself under policy, the Store and organisation MSIX turns, signing in again from the answer, a real USB disk, share or cloud folder, screen readers. |
| Android | 275 unit tests (15 need the test drive), lint clean. Every tap of the screen runs against the engine, with a folder as the drive: setting up in one choice, the switch, the folders, the WhatsApp offer, all eleven answers on the screen and on the card, Everyone on the drive with hostile names, Make room now, Bring everything back holding the drive, and the reminder's once-a-week rule. | No screen has been drawn on a phone or emulator: not the screen, the card, the folder sheet, the notification question, the reminder or the restore list. Android's folder window for Add a folder… has never been opened. There is no cloud in the drive picker yet. Make room now and Bring everything back stop when the app is left, and carry on when started again. |

Only Immanuel can do these:
- **Confirm decisions 10 to 19** in SPEC.md.
- Try it on one real drive shared by a Mac, a PC and a phone.
- Decide what the Android edition without access to all files shows. It cannot read the folders, and today its card
  asks for storage access.
- Decide whether Windows should stop FluentFTP reconnecting by itself. It reconnects with the stored password and
  without the drive's marker check; the change needs the FTP test drive to test.
- Windows Store: a screenshot of the Backup page, and a search keyword for backup.

## The requirement, as understood

- The person selects several large files, then picks a destination: a shared drive (SMB) or an FTP server. ARK Cleanup
  copies the files there, checks every copy, and only then removes them from the device. It is **a move, not a delete**.
- It is built for people who are not technical. The main path is "plug a USB drive into the Wi-Fi router, then move
  files to it". A short, simple step-by-step video of that setup is shown on the screen.
- **Mac and Windows:** reaching the drive must simply work, with no fights against permission prompts, the firewall or
  Windows 11's SMB rules.
- **Android:** state exactly which access is needed and why, and limit it so that it cannot be used for anything else.
- Moves get interrupted. Track every file's progress, and estimate the time from measured Wi-Fi and drive speeds.
  Explain what is slowing the move down, keep checkpoints, and continue from where it stopped.
- When there is not enough room, say so **before** starting and show how to make room. ("No buffer memory" is read
  here as two cases: the drive is too small for the selection, or the device is so full that the app cannot work safely.)

## What the person sees (every app)

1. **Select** files: in Worth a look, in the large-files list, or (on Android) in the file browser. The bar at the
   bottom gets **Move to a drive** next to Remove, and the remove sheet gets a choice: "Move them to a drive instead".
2. **Pick a drive.** Remembered drives come first, with a status: Connected, Not found or Needs sign-in. Then:
   - "A drive plugged into this phone / computer"
   - "A drive on my router, or a NAS" → **Find my drive** (searches only when tapped)
   - "An FTP server" (address, user name, password)
   - "How do I set this up?" → the video
3. **Check** (a few seconds): the drive is found, signed in, has free space, and a test write passes. The result reads
   like "About 1 h 10 min for 38 GB. The router's drive writes about 11 MB/s; your Wi-Fi is fine." Any problem stops
   the move here, with the fix.
4. **Moving.** One bar for the whole move, with the time left and the current speed. One row per file: Waiting,
   Copying 61%, Checking, Safe on the drive · removed, or Couldn't move (and why). There is a **Pause** button and a
   "What's slowing this down" line. The move carries on with the app closed where the system allows, showing a
   notification.
5. **Done.** "30 files moved; 38 GB free on your phone. They are in *ARK Cleanup / Pixel 8* on *Router drive*."
   Each moved file is listed under **Moved**, with **Bring back**.

## Shared design (the same in every app)

### Destinations

| Kind | Mac | Windows | Android |
|---|---|---|---|
| Drive plugged into this device | `/Volumes/…` | removable drive letter | removable volume (`Storage.volumes()` already lists them), or the system picker |
| Share the system already connected | `/Volumes/…` (smbfs) | mapped drive or `\\host\share` | (Android does not connect shares itself) |
| Share on the router or a NAS (SMB 2/3) | macOS connects it (`open smb://…`, the Keychain keeps the password), then plain file copy | `\\host\share`; Windows signs in and keeps the password | built-in SMB client (`smbj`) |
| FTP or FTPS | `ftplib` (in Python's standard library) | FluentFTP (MIT) | Apache Commons Net |
| Any folder the system picker offers | | | system picker (cloud drives, SMB provider apps) |

- Each drive is remembered by a random id in a marker file on the drive (`ARK Cleanup/.ark-destination`). Never by
  Wi-Fi name: on Android that needs the location permission.
- Passwords go into the system's own store: Keychain, Credential Manager, or a file encrypted with an Android
  Keystore key. **Forget this drive** deletes them.
- Files go under `ARK Cleanup/<device name>/<original folder path>/`. Some names cannot be stored on the drive
  (`: * ? " < > |`, a trailing dot or space, too long). Those are mapped to safe names, and the drive's index keeps
  the original, so **Bring back** restores it.

### Finding the drive on the router (only when **Find my drive** is tapped)

1. Look at the drives the system already has.
2. Ask the router itself, at the network's gateway address: SMB on port 445, then FTP on port 21. That is two ports
   on one device, never a sweep of the network. Then list the router's shares: `NetShareEnum` on Windows,
   `smbutil view` on Mac, `smbj` plus a DCE/RPC add-on on Android.
3. Look for devices announcing `_smb._tcp` or `_ftp._tcp` (mDNS).
4. Let the person type an address.

If the router speaks only SMB1: try its FTP, otherwise say "This router only speaks an old, unsafe version of file
sharing" and suggest a firmware update or a NAS. Never guess passwords. Try guest access only when the share offers
it, then ask.

### The move engine: one design, written three times

Each file goes **waiting → copying (offset) → copied → checking → safe → removed → done**. Any step can end in
*failed (reason)* or *skipped (reason)*.

- **Copy** to a hidden part file (`.<name>.ark-part`) in 4 MB chunks. After each chunk, the journal records the offset
  and that chunk's SHA-256.
- **Check:** read the copy back and compare it chunk by chunk. A bad chunk is written again; the rest of the file is
  not. Then rename the part file to its real name and set its date.
- **Remove** the local file only after "safe" is recorded. **Verified moves skip the bin:** a file in the bin still
  takes up its space, and the copy on the drive is the safety copy. Each file's space comes back as soon as it is
  removed, not at the end of the move.
- **Write the index** on the drive (`ARK Cleanup/<device>/.ark-index.json`: path, size, date, SHA-256) and the local
  Moved list.
- **Resume** without harm, because every step can be repeated safely:
  - continue from the smaller of the part file's size and the journal's offset;
  - if the local file has changed (size or date), start that file again and say so;
  - if a finished file with the same SHA-256 is already there, count it as done;
  - if a different file has that name, save as "name (2)".
- **Journal:** one small JSON file per move, written safely (temp file, then rename) at most every ~2 seconds. It
  survives the app being closed and the device restarting.
- **Order:** biggest files first, so space comes back soonest.
- **Shared test vectors** (JSON) cover state changes, resume decisions, name mapping and the estimate, the way the
  parity vectors work for the clean-up rules. Python, C# and Kotlin must give the same answers.

### Time, speed and "what's slowing this down"

- **Before starting:** write 32 MB, read it back, and create 5 small files. That measures write speed, read speed and
  the cost of each file. The results are kept per drive and refined with every move.
- **Estimate** = bytes ÷ write speed + bytes ÷ read speed (the check) + number of files × per-file cost. While moving,
  it uses a rolling ~30-second average and shows a range when speed is unsteady ("40–55 min").
- **The slow part, in plain words:**
  - Weak signal (below about −70 dBm) or a low link speed: "Move closer to the router."
  - On the 2.4 GHz band: "Your phone is on the slower Wi-Fi band."
  - Wi-Fi fast but the move slow: "The drive on the router is the slow part. A blue (USB 3) port on the router helps."
  - No progress for a while: "The drive stopped answering. Is it still plugged in and powered?"
  - Battery below 20% and not charging: suggest charging. Pause at 10%. If the device runs hot, slow down.
- **Where the Wi-Fi figures come from, with no location access:**
  - Android: `NetworkCapabilities` → `WifiInfo` (signal, link speed, band).
  - Windows: the adapter's link speed. Avoid the WLAN functions that need location consent on 24H2.
  - Mac: measured speed only.
  
  Measured speed is always the main figure.

### Room, before starting

- **On the drive:**
  - Needed = the selection + ~1%. If there isn't room: "Your drive has 18 GB free; you picked 25 GB", with
    **Choose the biggest that fit**, or a pointer to making room on the drive.
  - FAT32 (common on router drives) holds no file over 4 GB. When the drive reports FAT32, list those files as not
    fitting; otherwise recognise the error and explain it.
  - Some FTP servers do not report free space. Say so, stop cleanly if the drive fills up, and delete the part file.
- **On the device:**
  - The move itself needs almost no room, since it copies straight from the file and only keeps a small journal.
    But a nearly full device misbehaves.
  - Below a threshold (about 500 MB or 2% free), first offer **Safe to clean** (scraps, instant) and emptying the bin.
    Say plainly that what sits in the bin still takes up space.

### The setup video

- **Content:** 60–90 seconds, captions, no voice, plain words.
  1. Find the USB port on your router.
  2. Plug in the drive. Big hard disks need their own power; a note on drive formats.
  3. Switch on USB or storage sharing in your router's app or settings page.
  4. Stay on the same Wi-Fi, and tap Find my drive.
  5. Sign in if asked: that is the sharing password, not the Wi-Fi password.
  6. Select files → Move to a drive.
- **One source for every app:**
  - The source is an animated SVG/HTML storyboard in ARK Harbour, showing a generic router with no brand.
  - The captions live in a JSON file, so they can be translated. The same text appears as a numbered list under the
    video, for screen readers and for people who turn off motion.
  - A script renders the storyboard with headless Chrome and ffmpeg (both on this Mac).
  - Outputs: an **MP4** (720p, ~2–3 MB) for Android (`VideoView`, no new library), Mac (`<video>` in the web UI) and
    the landing page. An **animated WebP** for Windows: Avalonia has no video player, but SkiaSharp, already inside
    Avalonia, decodes its frames, so no new dependency.
- **Shipped inside each app, never streamed:** Android must not reach the internet.
- **Later:** tips for particular router makes (TP-Link, AVM FRITZ!Box, ASUS, Netgear, …), shown when the router
  identifies itself.

## Mac (`mac-cleanup`)

Today: a Python ≥ 3.9 standard-library server with a browser UI (`ark_cleanup/server.py`, `web/static/ui.js`).
`actions.py` handles Trash and delete, and `packaging/macos/build.sh` builds the `.app`.

- `ark_cleanup/drives.py`:
  - finding drives: `statfs` on `/Volumes` (smbfs, afpfs, nfs, exfat, msdos, external APFS), the gateway
    (`route -n get default`), `smbutil view`, `dns-sd -B` with a time limit;
  - connecting: `open smb://…`, then wait for the volume.
- `ark_cleanup/mover.py`:
  - the engine;
  - targets: a mounted path (open, seek, write) and FTP/FTPS via `ftplib` (`REST` to resume, passive mode only);
  - FTP passwords in the Keychain via the `security` tool.
- **API:**
  - drives: `/api/drives`, `/api/drives/find`, `/api/drives/check`;
  - moving: `/api/move`, `/api/move/state`, `/api/move/pause`, `/api/move/resume`;
  - moved files: `/api/moved`, `/api/moved/bring-back`.
- **UI:** the Move button and the sheets in `ui.js`; the video in `static/`.
- **Keep awake** while moving: `caffeinate -i -w <pid>`.
- **Local Network permission (macOS 15+):**
  - Add `NSLocalNetworkUsageDescription` and `NSBonjourServices` (`_smb._tcp`, `_ftp._tcp`) to the app's
    `Info.plist`, and explain before the first search.
  - If the person says no, point to System Settings › Privacy & Security › Local Network.
  - Copying into a share that Finder connected does not need this permission. FTP and asking the router do.
  - An ad-hoc-signed build may ask again after every rebuild (`build.sh` falls back to `--sign -`), so test with the
    Developer ID build.
- **Tests:** engine tests against a temporary folder with injected failures, plus the shared test rig. Runtime stays
  standard-library only.

## Windows (`win-cleanup`)

Today: .NET 10 with Avalonia 12.1.6. `ArkCleanup.Core` holds scanning, `Actions/Remover`, `Policy` and `Audit`;
`ArkCleanup.App` holds the Clean, Tier and Confirm views; `ArkCleanup.Cli` is the command line. Editions: Store
(`runFullTrust`), organisation MSIX, MSI, portable.

- `ArkCleanup.Core/Moving/`:
  - the engine, platform-neutral and unit-tested;
  - targets: a file path (UNC or drive letter: `FileStream` with seek) and FTP via FluentFTP (passive only; FTPS
    whenever the server offers it).
- `ArkCleanup.Windows/Drives.cs`:
  - finding drives: `DriveInfo` (Network, Removable), `WNetGetConnection`, `NetShareEnum` on the router, mDNS
    (`DnsServiceBrowse`), the gateway from `NetworkInterface`;
  - signing in: `WNetAddConnection2` with the system's credential prompt, so Windows keeps the password. FTP
    passwords go in Credential Manager.
- **Windows 11 24H2 errors explained in plain words:**
  - `STATUS_INVALID_SIGNATURE` / `0xc000a000`: the router cannot sign.
  - Guest access blocked.
  
  Either way, the advice is "give the router's share a user name and password", or use its FTP. **Never change the
  person's Windows security settings.**
- **No firewall prompt:** connections only go out (FTP in passive mode).
- **Keep awake** during a move: `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)`.
- **Organisation policy:** new keys `AllowMoveToDrive`, `AllowFtp`, `AllowedDestinations` (host patterns) and
  `RequireFtps`. The audit log records every moved file. A CLI `move` command comes later.
- **UI:**
  - a "Move to a drive" choice in `ConfirmView`;
  - a new `MoveView` (pick, check, progress, done);
  - a small player for the animated WebP guide.
- **Store edition:** no new capability; `runFullTrust` already covers it.

## Android (`android-app`)

Today: Kotlin and Compose, min API 26, target 36. No INTERNET, All files access, its own bin, WorkManager. A remove
sheet offering bin, remove for good, or a checklist. A file hasher.

### Exactly what access it needs: the whole list

| Permission | Asked how | Why, exactly | Limited how |
|---|---|---|---|
| `INTERNET` **(new)** | at install, no dialog | Android's only way to open any connection, even to a drive in the same house | The home-network guard below |
| `RUN_USER_INITIATED_JOBS` **(new)** | at install, no dialog | Lets a move the person started carry on with the screen off or the app closed (Android 14+) | Only ever started by tapping Move |
| `ACCESS_WIFI_STATE` **(new, Android 8–11 only:** `maxSdkVersion="30"`**)** | at install, no dialog | Wi-Fi signal and link speed for the estimate on older Android | Never reads the Wi-Fi name; no location |
| `ACCESS_LOCAL_NETWORK` **(new, from the update that targets API 37, ~2027)** | dialog ("Nearby devices") | Android 17's switch for talking to devices at home | Asked the first time Find my drive is tapped, after an explanation. Android 17's own device picker is offered first |
| `MANAGE_EXTERNAL_STORAGE` (already held) | special settings page | Read the selected files, and delete them once their copy is checked | Unchanged |
| `ACCESS_NETWORK_STATE` (already held) | at install | Wi-Fi up or down, keeping the connection on Wi-Fi, signal and link speed (Android 12+) | |
| `POST_NOTIFICATIONS` (already held) | dialog | The progress notification Android requires for a background move | |
| `WAKE_LOCK` (already held, via WorkManager) | at install | Keep the phone awake while copying | |

**Not requested:**
- location: not needed, because the Wi-Fi name is never read;
- `NEARBY_WIFI_DEVICES`;
- `READ_MEDIA_*`;
- any `FOREGROUND_SERVICE_*` (decision 3);
- `CHANGE_WIFI_MULTICAST_STATE`: SSDP and NetBIOS answers come back unicast, and mDNS goes through `NsdManager`;
- `CHANGE_NETWORK_STATE`;
- `QUERY_ALL_PACKAGES`.

### Limits built in, so the access cannot be misused

- **Every connection passes one guard** (`net/LanGuard.kt`). It refuses any address that is not on the home network:
  10/8, 172.16/12, 192.168/16, 169.254/16, fe80::/10, fc00::/7. That includes names that resolve elsewhere, and FTP
  passive replies that point elsewhere. Unit-tested.
- **No HTTP library, analytics, update check or ads**, and network code lives only in `net/`. The device test that
  checks "no INTERNET permission" becomes "the permission list is exactly this list", so any new permission fails the
  build.
- **Searches only when the person taps Find my drive.** Reads only the files the person picked. Writes only under
  `ARK Cleanup/` on the drive, and looks elsewhere on it only when the person browses to choose a folder.
- **Passwords** are encrypted with an Android Keystore key, sent only to that drive, and deleted by Forget this drive.
  App data is already kept out of cloud backup.
- **Connections are tied to the Wi-Fi network** (its own socket factory). Nothing ever goes over mobile data, and a
  Wi-Fi whose internet is down still works.
- **Protocols:** never SMB1. Plain FTP only inside the home network, with a "not encrypted" note. FTPS whenever the
  router offers it.
- The **Access tab** gets a "Home network" row that says all of this in plain words.

### Libraries

- `smbj` (Apache 2.0, SMB 2/3), plus a DCE/RPC add-on to list a router's shares, as Material Files does (check its
  licence). `smbj` brings Bouncy Castle: R8 shrinks it, but measure the app's size before and after.
- Apache Commons Net (Apache 2.0) for FTP and FTPS.

### Long moves

- **Android 14+:** a user-initiated data transfer job (JobScheduler), started by tapping Move, with a progress
  notification. Its network request asks for Wi-Fi and unmetered, and drops the "internet" capability.
- **Android 8–13:**
  - the move runs while the app is open, with the screen kept on, as removal does now;
  - when the app is closed, it continues in resumable WorkManager steps (about 10 minutes each), so it is slower in
    the background (decision 3).
- **When the Wi-Fi drops:** pause, wait for Wi-Fi, check the drive's marker, carry on. No action needed from the person.

### Code and screens

- New files:
  - `core/Mover.kt`: pure Kotlin, tested on the JVM with the shared vectors;
  - `net/LanGuard.kt`, `net/Smb.kt`, `net/Ftp.kt`;
  - `data/Drives.kt`: remembered drives and passwords;
  - `data/MoveJournal.kt`;
  - `ui/MoveSheet.kt`: pick, check, progress, done.
- Changed screens:
  - `ui/RemoveSheet.kt` gets the "Move them to a drive instead" choice;
  - `ui/BrowserScreen.kt` gets Move for selected files;
  - Manage gets **Moved** next to Bin.
- **Verified moves bypass the bin.** `Bin.moveTree` is a rename on the same volume, so binning frees nothing.
- **The `-without-all-files` build** moves files from the folders the person granted, and deletes through
  `DocumentsContract`.

### Play Console, policy and release work (in the same change)

- `store/play-console.md`:
  - the permission table;
  - All files access: drop "no INTERNET", and add backup to the person's own drive (backup is a permitted use);
  - Data safety (open item 4);
  - possibly a new scene in the All files access video.
- **Privacy policy** (`pwa-app/app/privacy.html`, its date and its change list), per CLAUDE.md:
  - what is sent: the files the person picks;
  - where: only to their drive;
  - how: SMB or FTP on the home network;
  - what is kept: the drive's address, the user name, the encrypted password, the Moved list.
- Store listing: "connects only to the drive you choose on your home Wi-Fi, never to the internet".
- **Testing:** the API 26 emulator (any change touching permissions), one real phone, and one real router with a USB
  drive.

## PWA

The network part is out of scope: a web page cannot open SMB or FTP connections or search the network. An optional
later step is "Move to a folder" through `showDirectoryPicker` (a USB drive on the phone, or a provider app), with the
same copy, check and remove steps.

## Test rig (one for all apps)

`tools/test-drive/` runs on this Mac's Docker:
- Samba (SMB 2/3, one guest share and one user share);
- an SMB1-only Samba, for the "old router" message;
- an FTP server with FTPS;
- Toxiproxy in front of each, to slow connections down, add delay and cut them mid-file;
- for the 4 GB limit, a small FAT32 image, or a server-side file-size limit.

The Android emulator reaches the rig at `10.0.2.2`, a private address, so it passes the home-network guard. One real
router with a USB drive is still needed before any release.

## Order of work

0. **Shared groundwork:**
   - the "Move to a drive" wording, used everywhere (CLAUDE.md: shared wording changes together);
   - the engine spec and test vectors;
   - the test rig;
   - the video storyboard and its render script;
   - a draft of the privacy-policy change.
1. **Mac.** Fastest to build (standard library, runs on this Mac), and it becomes the reference engine.
2. **Windows.** The C# port, FluentFTP, 24H2 errors, policy keys.
3. **Android.** The Kotlin port, the home-network guard, `smbj` and Commons Net, the transfer job, the permission-list
   test, the Play Console and policy updates, a real-phone test.

## Decisions (taken 2026-12-03)

1. **Destinations: only a drive,** in every app. A drive plugged into the device, or a drive on the home network
   (the router's USB drive, a NAS, a shared folder). Never an internet server, on desktop either: FTP is only a way to
   reach the router's drive. (This is stricter than the desktop recommendation above, which allowed internet FTPS.)
2. **After a checked copy, the original is removed for good,** never put in a bin.
3. **Android 8–13: no foreground service.**
4. **Data safety:** left to Immanuel, to settle with Play before release (`android-app/store/play-console.md`).
5. **Order:** all three apps, with the Mac as the reference.

The binding contract that came out of these is [move-spec/SPEC.md](move-spec/SPEC.md).

## Research this rests on (2026-12-03)

- **Android needs `INTERNET` for any socket**, home network included. The app deliberately has none today, and a
  device test asserts that.
- **Android 17 (API 37):** `ACCESS_LOCAL_NETWORK` is a runtime permission in the NEARBY_DEVICES group, enforced once
  an app targets 37. Below that, `INTERNET` gives an implicit grant, and Google says not to ask before targeting 37.
  - It covers TCP, UDP (unicast, broadcast, multicast), `.local` names and `NsdManager`.
  - Without it, TCP times out and UDP fails with `EPERM`.
  - Anyone who already allowed `BLUETOOTH_SCAN` (same group) is not asked again.
  - **The device picker exemption:** `DiscoveryRequest.FLAG_SHOW_PICKER` (API 37 only) shows a system list of one
    service type, and the app may connect to the device the person picks without the permission. Not stated: whether
    that still holds when reconnecting to the remembered address on a later day.
  - Play's yearly target rule makes API 37 compulsory around August 2027.
- **Long transfers:** a user-initiated data transfer job (Android 14+) needs `RUN_USER_INITIATED_JOBS`, a notification,
  and to be started while the app is visible. It needs no Play foreground-service declaration. A `dataSync`
  foreground service needs that declaration, with a video.
- **All files access:** "Backup and restore apps" and "File managers" are both permitted uses.
- **Data safety:** "Collect" means "transmitting data from your app off a user's device". No verbatim exception covers
  a destination the person picks, so the answer is still open.
- **Device and Network Abuse:** forbids accessing other devices or networks "in an unauthorized manner", and
  downloading executable code. Nothing forbids home-network discovery of shares the person picks.
- **Windows 11 24H2:** SMB signing is required on Pro, Enterprise and Education (not Home), and Pro blocks guest
  access. That locks out many router USB shares.
- **Routers:** many older router USB shares are SMB1-only (older TP-Link Archer, older Netgear ReadySHARE). Newer
  models do SMB2 or later. Router drives are often FAT32.
- **This Mac's network on 2026-12-03:** no mounted network drive and no announced file service. The router at
  `192.168.0.1` has ports 445, 139, 21, 5000 and 5001 closed, so no drive is shared there today.

### Sources

- [Android: Local network permission](https://developer.android.com/privacy-and-security/local-network-permission)
- [Android: `DiscoveryRequest` (FLAG_SHOW_PICKER)](https://developer.android.com/reference/android/net/nsd/DiscoveryRequest)
- [Android: User-initiated data transfer jobs](https://developer.android.com/develop/background-work/background-tasks/uidt)
- [Android: Foreground service types](https://developer.android.com/develop/background-work/services/fgs/service-types) and [alternatives to dataSync](https://developer.android.com/about/versions/15/changes/datasync-migration)
- [Play: All files access policy](https://support.google.com/googleplay/android-developer/answer/10467955)
- [Play: Data safety section](https://support.google.com/googleplay/android-developer/answer/10787469)
- [Play: Device and Network Abuse](https://support.google.com/googleplay/android-developer/answer/9888379)
- [Play: Foreground service requirements](https://support.google.com/googleplay/android-developer/answer/13392821)
- [Microsoft: Third-party NAS with SMB in Windows 11 24H2 may fail](https://techcommunity.microsoft.com/blog/filecab/accessing-a-third-party-nas-with-smb-in-windows-11-24h2-may-fail/4154300) and [SMB security hardening](https://learn.microsoft.com/en-us/windows-server/storage/file-server/smb-security-hardening)
- Router SMB versions: [TP-Link community](https://community.tp-link.com/en/home/forum/topic/601816), [Netgear ReadySHARE](https://community.netgear.com/t5/Connect-with-the-SMB-GM/ReadyShare-SMB1-Error/m-p/1484684)
