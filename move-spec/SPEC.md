# Move to a drive: the shared contract

Every ARK Cleanup app that moves files to a drive follows this page: mac-cleanup (Python, the reference),
win-cleanup (C#) and android-app (Kotlin). The plan and the research behind it are in
[../NETWORK-STORAGE.md](../NETWORK-STORAGE.md).

- **Pure rules:** the reference is `mac-cleanup/ark_cleanup/movecore.py`.
  `python3 move-spec/make_vectors.py` writes its answers into each app's tests, and `--check` fails when a copy is
  stale. A port is correct when it passes every vector.
- **Test drive:** [test-drive/](test-drive/README.md) runs Samba, an SMB1-only Samba and FTP/FTPS behind Toxiproxy,
  in Docker on this Mac.
- **Two rounds.** The first (morning of 2026-12-03) built Move to a drive for drives at home. The second (the same
  day, after Immanuel tried it: "without the FTP or an external place to back up to, this is of little use") added
  cloud folders, servers beyond home, **Back up by itself**, **Make room by itself** and **Bring everything back**.
  Where the two disagree, the second round wins; decision 1 below is the one it replaced.

## Decisions (2026-12-03, Immanuel)

1. ~~Moves go only to a drive at home; internet servers are never a destination.~~ **Replaced by decision 5.**
2. **A checked copy is a move:** the original is removed for good, never put in a bin. A bin keeps the space taken,
   and the copy on the drive is the safety copy.
   - *Open question for Immanuel:* on a Windows PC whose organisation forbids permanent deletion
     (`AllowPermanentDelete=0`), win-cleanup sends the original to the Recycle Bin and says so, rather than refusing.
3. Android 8–13 uses no foreground service.
4. The Data safety answer is Immanuel's to settle with Play (see `android-app/store/play-console.md`).

## Decisions (2026-12-03, second round)

Immanuel asked for FTP and cloud folders (OneDrive, Dropbox), a backup that runs by itself and resumes from a
restore point, and care for the battery. The particulars below were chosen while building it and are his to confirm.

5. **A destination is any of these**, and all of them are called "a drive" on screen:
   - a drive plugged into the device;
   - a drive on the home network (the router's USB drive, a NAS, a shared folder);
   - **a cloud folder**: OneDrive or Dropbox, and on a computer any cloud folder its own sync app keeps (Google
     Drive, iCloud Drive, Box);
   - **a server the person types**, anywhere, over FTP.

   The app still never looks beyond the home network by itself: **Find my drive** is unchanged. A connection leaves
   the home network only for a destination the person chose: a cloud they signed in to, or an address they typed and,
   where the rules below say so, confirmed.
6. **Back up by itself.** The app keeps chosen folders copied to one drive without being asked, while the device is
   charging and on Wi-Fi. It never needs a tap to carry on: after anything that stops it (the app closing, a restart
   of the device, the drive or the Wi-Fi going away), the next run continues from the last checked chunk.
7. **Make room by itself** removes originals that are safely backed up. It is off until the person turns it on.
8. **Bring everything back.** The drive alone is enough to restore every file, on this device or a new one.
9. Not yet, in any app: SFTP, WebDAV, and Google Drive on Android (it needs Google's own sign-in library).

## Wording (the same in every app)

`{device}` is "phone" on Android, "PC" on Windows and "Mac" on macOS. `{drive}` is the drive's display name.
`{system}` is "Android", "Windows" or "macOS".
On the Mac and Windows, "tap" reads "click" in on-screen text (the video says "tap" everywhere).

| Where | Text |
|---|---|
| Action (next to Remove) | **Move to a drive** |
| Choice in the remove sheet | **Move them to a drive instead** · "Each file is copied to your drive, checked, and only then removed from this {device}. The space comes back as each one is done." |
| Picker title | **Where should they go?** |
| Option | **A drive plugged into this {device}** · "A USB stick or disk connected to this {device}." |
| Option | **A drive on your router, or a NAS** · "Shared over your Wi-Fi. ARK Cleanup looks only when you tap Find my drive." |
| Option | **A cloud folder** · "OneDrive, Dropbox or another cloud folder. Your files go into an ARK Cleanup folder there." |
| Option | **Type an address** · "For example 192.168.1.1, or ftp://files.example.com" |
| Link | **How do I set this up?** |
| Button | **Find my drive** |
| While searching | "Looking on your home network…" |
| Nothing found | **No shared drive found on this network.** · "Check that the drive is plugged into the router and sharing is switched on, then try again." |
| Sign-in title | **Sign in to {drive}** · "Use the sharing user name and password from your router. This is not your Wi-Fi password." |
| Sign-in fields and buttons | "User name", "Password", "Remember on this {device}", **Sign in**, **Try as guest** |
| FTP folder: title | **Choose a folder on {drive}** · "Your files go into an ARK Cleanup folder inside the folder you choose." |
| FTP folder: where | "{drive} › {folder} › {folder}" (at the top of the server, {drive} alone) |
| FTP folder: list | first, below the top, **Up one folder**; then each folder · "No folders here." · "ARK Cleanup already has a folder here." |
| FTP folder: buttons | **Use this folder** · **New folder** (field "Name of the new folder", **Create**, **Cancel**) · **Back** |
| FTP folder: refused | "This folder does not take new files. Open a folder inside it, or choose another." |
| FTP folder: bad name | "Use a name without / or \\ that does not start with a dot." |
| FTP folder: gone | "That folder is not on {drive} any more." |
| Check title | **Checking your drive…** |
| Check lines | "Found {drive}" · "Signed in" · "{free} free" · "Writes about {speed}/s, reads about {speed}/s" |
| Time before starting | `eta_text(low, high)` without its trailing " left" (e.g. "About 40–55 min", "Less than a minute") |
| Start button | **Move 1 file** / **Move {n} files** |
| Moving title | **Moving to {drive}** |
| Moving lines | `eta_text(low, high)` · "{speed}/s" |
| File states | "Waiting" · "Copying {pct}%" · "Checking" · "Moved" · "Couldn't move: {reason}" · "Skipped: {reason}" |
| Buttons while moving | **Pause** · **Carry on** · **Stop** (stops after the current step: finished files stay moved, the rest stay here, the unfinished copy is deleted from the drive) |
| Drive gone | **Waiting for the drive…** · "It carries on by itself when the drive is back." |
| Done title | **Moved 1 file** / **Moved {n} files** |
| Done text | "{size} free again on this {device}. They are in ARK Cleanup › {folder} on {drive}." Plus, when some stayed: "{k} stayed here: {reason}" |
| Moved list | Section **Moved to a drive** · each row "{name} · {size} · {drive} · {date}" with **Bring back** |
| Brought back | "Back in {folder}. The copy on the drive stays there too." |
| Device nearly full | **Your {device} is almost full.** · "Free a little room first, so the move can run safely." · button **Clean up scraps first** (opens Safe to clean) |
| Drive too small | **Your drive has {free} free; you picked {needed}.** · buttons **Choose the biggest that fit** · **Pick again** |
| Too big for FAT32 | "{n} files are over 4 GB. The drive's format (FAT32) cannot hold files that big, so they stay here." (1 file: "1 file is over 4 GB. … so it stays here.") |
| Free space unknown | "This drive does not say how much room it has. If it fills up, ARK Cleanup stops cleanly and keeps the rest here." |
| Plain FTP | "This connection is not encrypted. That is usual for a router's drive at home." |
| SMB1 router | **This router only speaks an old, unsafe version of file sharing (SMB1).** · "ARK Cleanup will not use it. If your router also offers FTP, try ftp://{address}. A firmware update or a NAS fixes it for good." |
| Not on the home network | "ARK Cleanup only looks for drives on your home network. {address} is not on it." (only where the app itself chose the address: the router probe, a found device. A typed address goes through "Servers beyond home" instead, unless it was typed with smb://.) |
| No cloud folder (computer) | **No cloud folder found on this {device}.** · "Install OneDrive, Dropbox or Google Drive and sign in there. Its folder then shows up here." |
| Cloud sign-in (phone) | **Sign in to {cloud}** · "Your browser opens. ARK Cleanup gets its own folder there and cannot see your other files." · button **Sign in** |
| Cloud signed out | "{drive} needs you to sign in again." · button **Sign in** |
| Cloud folder, computer: done text | "{size} is in ARK Cleanup › {folder} on {drive}. The space comes back on this {device} as {drive} finishes uploading." |
| Cloud folder, computer: cannot free | "To free the space now, right-click the ARK Cleanup folder in {drive} and choose Free up space (Remove Download on a Mac)." |
| Server does not encrypt | **This server does not encrypt.** · "Your sign-in and your files would travel across the internet unprotected. Use it only if it is your own server and you trust the networks in between." · buttons **Use it anyway** · **Cancel** |
| Certificate not checked | **ARK Cleanup cannot confirm this server is who it says.** · "Its security certificate could not be checked. If this is your own server, you can carry on. ARK Cleanup remembers this certificate and stops if it ever changes." · buttons **Use it anyway** · **Cancel** |
| Certificate changed | **This server's certificate has changed.** · "ARK Cleanup stopped, in case something is pretending to be your server. If you changed it yourself, forget this drive and add it again." |
| Backup: section | **Back up by itself** |
| Backup: intro | "ARK Cleanup copies new photos and videos to your drive and checks every copy. Nothing is removed from this {device}." |
| Backup: rows | **Where** · {drive} · **What** · "Photos and videos" / "Everything in these folders" · **When** · "While charging, on Wi-Fi" |
| Backup: add a folder | **Add a folder…** (while the system's window is open: "Choose a folder in the window that opened…"; its prompt: "Choose a folder to back up") |
| Backup: an added folder | "{folder} → {target}" · **Change** · **Remove** · when its disk is not plugged in: "Not on this {device} just now" |
| Backup: where it goes | **Back up this folder** · {folder} · field "Folder on {drive}" · "{drive} › ARK Cleanup › {device folder} › {target}" · **Cancel** · **Add and back up now** (no drive chosen yet: **Add**) |
| Backup: another folder on the drive | **Where this folder goes** · the same field and line · "Files already on {drive} stay where they are. New ones go to the new folder." · **Cancel** · **Save** |
| Backup: remove a folder | "Stop backing up {folder}? What is already on {drive} stays there." |
| Backup: folder refused | "That folder is not on this {device} any more." · "That folder is already in the list." · "That folder holds too much to back up as one. Choose a folder inside it." · "ARK Cleanup does not back up the folders of {system} or of your apps." · "ARK Cleanup does not back up hidden folders, links or app packages." · "That folder is on {drive}, where the backup goes." |
| Backup: name refused | "Type the name of a folder on {drive}." · "Use names without \\ : * ? \" < > \| that do not start or end with a dot." · "ARK Cleanup is the name of its own folder there. Choose another name." · "{folder} already goes to {target}. Choose another name." |
| Backup: switches | "Also on battery (above 40%)" · "Also on mobile data" (phone only) |
| Backup: button | **Back up now** |
| Backup: status | `auto_text` below, or "Up to date. {n} files are safe on {drive}." · "Backing up: {done} of {n}" · "Making room: {done} of {n}" · "Last backed up {when}." |
| Make room: title | **Make room by itself** |
| Make room: choices | "Keep everything on this {device}" · "Remove what has been safe on the drive for 30 days" · "Only when this {device} is almost full" · "Remove each file as soon as it is safe on the drive" |
| Make room: note | "A file is removed only after ARK Cleanup has read its copy on the drive again and found it the same." |
| Make room: result | "Made {size} of room. Those files are safe on {drive}." · cloud folder on a computer: "Those files are safe on {drive}. The space comes back on this {device} as {drive} finishes uploading." |
| Restore: button | **Bring everything back** |
| Restore: title | **Bring back from {drive}** |
| Restore: row | "{device folder} · {n} files · {size}" |
| Restore: text | "Files go back where they were. Anything already here is left alone." |
| Restore: not enough room | "This {device} has {free} free; bringing these back needs {needed}." |
| Restore: progress | "Bringing back {done} of {n}" |
| Restore: done | **Brought back 1 file** / **Brought back {n} files** · "{k} were already here." (when k > 0) |

**Reasons** (after "Couldn't move: " or "Skipped: "):
- "the drive is full"
- "it is over 4 GB and the drive's format (FAT32) cannot hold it"
- "the file changed while it was being moved"
- "the copy on the drive did not match"
- "the drive stopped answering"
- "the drive would not accept it"
- "ARK Cleanup is not allowed to read it"
- "it is no longer here"

**Advice** (from `diagnose`):

| Code | Text |
|---|---|
| `stalled` | "The drive stopped answering. Is it still plugged in and powered?" |
| `weak_wifi` | "The Wi-Fi signal is weak here. Moving closer to the router speeds this up." |
| `slow_band` | "You are on the slower 2.4 GHz Wi-Fi band. Your router's 5 GHz network, if it has one, is faster." |
| `slow_drive` | "Your Wi-Fi is fast; the drive is the slow part. A blue (USB 3) port on the router can help." |
| `low_battery` | "The battery is low. Plug in the charger so the move is not paused." |
| `hot` | "The {device} is warm, so the move slows down to let it cool." |
| paused (`should_pause`) | "Paused to save the battery. Plug in the charger to carry on." |

**Why a backup waits** (`auto_text`, from `auto_may_run` and the run itself):

| Code | Text |
|---|---|
| `wait_charger` | "Waiting for the charger." |
| `wait_battery` | "Waiting for the battery to reach 40%." |
| `wait_saver` | "Paused while battery saver is on." |
| `wait_cool` | "Waiting for this {device} to cool down." |
| `wait_wifi` | "Waiting for Wi-Fi." |
| `wait_drive` | "Waiting for {drive}." |
| `sign_in` | "{drive} needs you to sign in again." |
| `full` | "{drive} is full. The backup starts again when there is room." |
| `busy` | "Waiting for the move to finish." |

**Set-up guide**: title **Use a drive on your router**, link **Watch the video**.

| # | Step | Text |
|---|---|---|
| 1 | Find the USB port on your router. | "It is usually on the back. A blue port (USB 3) is faster." |
| 2 | Plug in your drive. | "A large hard disk may need its own power supply. exFAT or NTFS formats hold files over 4 GB, if your router supports them." |
| 3 | Turn on sharing for the drive. | "Open your router's app or settings page and switch on USB sharing. It may be called Storage sharing, File sharing or Network drive." |
| 4 | Come back to ARK Cleanup on the same Wi-Fi. | "Then tap Find my drive." |
| 5 | Sign in if asked. | "Use the sharing user name and password from your router, not the Wi-Fi password. Some routers need none." |
| 6 | Choose files and tap Move to a drive. | "Each file is copied, checked, and only then removed here." |

**Guide assets.** `guide/` at the repo root makes them; its `install` step copies them to these paths. Each app shows
the numbered steps above under the video, and shows the steps alone when the video is missing or motion is turned off.

| App | Path |
|---|---|
| Mac | `mac-cleanup/ark_cleanup/web/static/guide/drive-guide.mp4` (+ `drive-guide.jpg` poster) |
| Windows | `win-cleanup/src/ArkCleanup.App/Assets/Guide/drive-guide.webp` (animated) |
| Android | `android-cleanup/android-app/app/src/main/res/raw/drive_guide.mp4` |

## On the drive

```
<share or chosen folder>/
  ARK Cleanup/
    .ark-destination                     {"app":"ARK Cleanup","v":1,"id":"<uuid4>","created":"<ISO 8601 UTC>"}
    <device folder>/                     device_folder(device name)
      .ark-index.json                    every file moved here (below)
      <relative path…>/<name>            remote_path(device, relative)
      <relative path…>/.<name>.ark-part  part_name(name): an unfinished copy
```

- **Marker.** It tells the app that this is the same drive it saw before, even after the router hands out a new
  address. Create it at the first check if it is missing. Never decide by Wi-Fi name: on Android that needs location.
- **Index:**
  ```json
  {"app":"ARK Cleanup","v":1,"device":"<device name>","files":[
    {"remote":"<path below the device folder>","source":"<original absolute path>","size":0,
     "mtime":0,"sha256":"<hex>","moved":"<ISO 8601 UTC>","kept":true}]}
  ```
  `mtime` is in milliseconds since 1970. `moved` is when the copy was checked. `kept` is there (and true) only while
  the original was left on the device (a backup); it is dropped when the original is removed. An app must keep
  entries and keys it does not know. Rewrite the index after every file whose original was removed: write
  `.ark-index.json.ark-part`, then rename it over the old one (on FTP: `DELE` the old one first if the rename fails).
  For kept files (a backup run) rewrite it at least every 20 files or 60 s, and at the end of the run: an entry
  lost there only costs a second check.
- **In a cloud folder** the layout is the same, with two notes:
  - *Signed in from a phone:* the app asks for the smallest access each cloud offers, its own folder (OneDrive
    `Files.ReadWrite.AppFolder`, a Dropbox "App folder" app). That folder (`Apps/ARK Cleanup`) **is** the
    `ARK Cleanup` folder: the leading `ARK Cleanup/` of every path maps onto it, and nothing is nested twice.
  - *A cloud folder on a computer:* if `<cloud folder>/Apps/ARK Cleanup` is already there (a phone made it), use
    it; otherwise `<cloud folder>/ARK Cleanup`. So a phone's backup can be brought back on the computer.
- **Links.** Anyone who can write to the drive can put a link on it. A link to the person's own home folder would
  make each original its own "copy", which the app would then remove. So:
  - Below the chosen folder (the chosen folder itself may be a link), the app never follows a symbolic link,
    junction or mount point. It never writes, reads or lists through one, and never opens a `.ark-part` that is one.
    Such a file fails with "the drive would not accept it", and its original stays.
  - A cloud-files placeholder (OneDrive, iCloud) is not a link.
  - Before removing an original, the app checks that the checked copy is not the original itself. That is the same
    file on a Mac. On Windows it is the same path, because a cloud copy on the same disk can be a hard link (see "The
    move", "Cloud folders change three steps"). If it is, the file fails the same way.
  - A backup never counts the original as its own copy.
- **Device name:**
  - Mac: `scutil --get ComputerName`;
  - Windows: `Environment.MachineName`;
  - Android: `Settings.Global.DEVICE_NAME`, else `Build.MODEL`.
- **`relative`** (what each app passes to `remote_path`):
  - **Mac:** the path below the home folder (`Movies/holiday.mov`). Outside home: `Other/` + the absolute path
    without its leading `/`.
  - **Every app, for Back up by itself:** a file inside a folder the person added (see "Folders of your own") gets
    that folder's `target` + `/` + its path below the folder instead.
  - **Windows:** the path below the user profile. Outside it: `Other/<drive letter>/<rest>` (`Other/D/Videos/a.mp4`).
  - **Android:** the path below the storage volume (`DCIM/Camera/x.mp4`). On any volume other than the primary one:
    `Other/<volume label>/<rest>`.

## The move

One move runs at a time. Files go **biggest first** (same size: by path), so space comes back soonest.

```
waiting → copying(offset) → copied → checking → safe → removed → done
            any step → failed(reason) or skipped(reason)
```

1. **Before copying**, record the local file's size and mtime. A file over 4 GiB − 1 bound for a FAT drive is
   *skipped* ("it is over 4 GB and …").
2. **Copy** into the part file in `CHUNK` (4 MiB) steps, hashing each chunk with SHA-256 and the whole file too.
   - The journal's offset advances only after the destination has the chunk:
     - a folder: flush and fsync;
     - SMB: the write is acknowledged;
     - FTP: it cannot be confirmed, so resuming always asks the server for the part file's size.
   - The journal is written at most every 2 s, and at every state change.
3. **Check:** read the part file back, chunk by chunk, and compare each chunk's SHA-256 with the recorded one.
   Chunks that differ are written again (FTP: re-send from the first bad chunk with `REST`), then the check runs
   again. A second mismatch fails the file ("the copy on the drive did not match"): delete the part file and keep the
   original.
4. **Finish the copy:**
   - Rename the part file to its real name.
   - If that name is taken by a file with the same size and SHA-256, delete the part file: the file was already
     there. If it is taken by something else, use `collision_name(name, 2…)`.
   - Set the date: a folder uses `utime`; SMB sets basic info; FTP uses `MFMT`, or `MDTM <time> <path>` when only
     that is listed in `FEAT`. Skip it if neither works.
5. **Remove** the original, for good. Just before that, check that its size and mtime are still what step 1
   recorded. If they are not, keep it ("Skipped: the file changed while it was being moved"); the copy on the drive
   stays. Android also tells the media index the file is gone.
6. **Record:** rewrite the index on the drive, and add the file to the local Moved list:
   `{id, name, source, remote, driveId, driveLabel, size, mtime, sha256, moved, broughtBack}`.

**Resume** (after the app closes, the device restarts, the Wi-Fi drops, or the person pauses):
- Copying carries on from `resume_from(journal offset, part file size)`. The part file size is −1 when there is no
  part file.
- Chunks before that point keep their recorded hashes, and the whole-file hash is rebuilt by re-reading the local
  file up to that point.
- If the local file's size or mtime has changed, that file starts again from 0.
- If the final file is already there with the right size, go straight to the check.
- **Never remove an original without a check that passed in this run,** or a recorded "safe" whose final file still
  has the right size.

**When the drive goes away:**
- Show "Waiting for the drive…", then retry after 2, 4, 8, 15, 30, 30, … seconds.
- Before carrying on, read the marker: the id must match.
- If the drive fills up ("the drive is full"): stop the move, delete the part file, and keep every original not yet
  moved.

**Quitting and closing the screen:**
- Quitting the app leaves the move interrupted: the journal and the part files stay, nothing on the drive is
  cleaned up, and the next start offers **Carry on** (or Stop). Only **Stop** cleans up.
- Closing the screen while files are being copied does not stop the move. The Mac app does not quit by itself
  (idle or tab closed) while a move is copying; Quit still works.
- A password that no longer works (FTP) asks again at Carry on; it never fails the move.
- While a move runs, its items leave the lists and the totals, so nobody removes them twice. Items that stay
  (failed or skipped files) come back when the move ends.

**Battery:** pause when `should_pause(battery, charging)` holds. Carry on when charging, or above 15%.

**Cloud folders change three steps:**
- *Signed in from a phone (OneDrive, Dropbox):*
  - The unfinished copy is the cloud's own upload session, not a part file. Its address (OneDrive) or id (Dropbox)
    is kept in the journal, and resuming asks the cloud how many bytes it holds: that is the "part file size".
    The session is finished under the part name, then renamed.
  - **The check asks the cloud for the file's hash** instead of reading it back: Dropbox `content_hash` against
    `dropbox_content_hash(chunk hashes)`; OneDrive `sha256Hash` when it gives one, else `quickXorHash`. No hash
    from the cloud: read the file back as usual. This halves the data sent and the battery used.
  - Free space comes from the cloud's quota when it says, else −1. No speed test is written: the ETA appears once
    the first samples exist.
- *A cloud folder on a computer:*
  - When the cloud folder is on the same disk, the copy uses no extra room: an APFS clone on a Mac, a hard link on
    Windows. The chunk hashes still come from reading the file, and the check still reads the copy.
  - After the original is removed the file is in the cloud folder only. The app then asks the sync app to keep it
    online-only (Mac: evict; Windows: mark it unpinned), and tries again later while it is still uploading. The
    "free again" figure counts a file only once that has happened.
  - Free space is unknown (−1); no speed test is written.

**Bring back:**
- Copy the file from the drive to its original path; if a file is in the way, use `collision_name`.
- Check its SHA-256 against the index or the Moved record, set its date, and mark it `broughtBack`.
- The copy on the drive stays.

## Back up by itself

One drive, chosen folders, no taps. Settings, kept in `backup.json` in the local state folder:

```json
{"v":1,"on":false,"driveId":"","folders":["<absolute path>"],
 "added":[{"path":"<absolute path>","target":"<folder below the device folder>"}],"kinds":"memories",
 "onBattery":false,"onMetered":false,"room":"never",
 "lastTry":0,"lastOk":0,"failures":0,"wait":"","safe":0,"waiting":0}
```

- **What.** `kinds` is `"memories"` (photos and videos, `is_memory`) or `"all"`. Default folders:
  - Android: `DCIM`, `Pictures`, `Movies` on the primary storage;
  - Mac: `~/Pictures`, `~/Movies`;
  - Windows: Pictures, Videos.

  Never followed or copied: hidden files and folders, links, packages the system treats as one item (a Mac
  `.photoslibrary`), files the cloud has made online-only, and the destination itself.
- **Folders of your own** (added 2026-12-05, Immanuel: "provide an option to bring any of our local folder also in
  the list and do a mapping to the target directory and run the back up process"; ported to Windows and Android the
  same day). The Mac has the screen; Windows and Android have the engine (`OwnFolders` in each) but no Back up by
  itself screen yet, so nothing there asks for a folder.
  - **Add a folder…** opens the system's own folder chooser (Mac: `choose folder`; Windows: the folder picker;
    Android: the document-tree picker, made a real path with `Storage.fileOf`). A folder is refused (wording above)
    when it is not a folder, a link, hidden (the folder itself, or a name starting with a dot on the way down) or
    inside a package; the base folder or a folder above it, or the top of a disk (too much at once); the system's or
    the apps' own folders; on the backup's own drive; or already in the list (the usual folders count, ticked or not).
    Per app:
    - Mac: base folder home; system `~/Library`, `~/Applications`, `/System`, `/Library`, `/Applications`, `/usr`,
      `/private` and the like; usual folders Pictures, Movies, Desktop, Documents, Downloads, Music.
    - Windows: base folder the user profile; a whole disk (`C:\`, `\\server\share`); system `AppData` and Windows,
      Program Files, ProgramData; usual folders Pictures, Videos, Desktop, Documents, Downloads, Music.
    - Android: base folder the phone's own storage; too much: any storage volume (the phone's storage, a memory card,
      a USB drive) or a folder above one; system `Android`, `Android/data`, `Android/obb` and anything outside the
      storage volumes (`Android/media`, where WhatsApp keeps the photos people send, may be added); usual folders
      DCIM, Pictures, Movies, Download, Documents, Music.
  - The person then names its **target**: a folder below `ARK Cleanup/<device folder>/` on the drive, `/` between
    names. `clean_target` drops whitespace around each name and empty names; `target_problem` refuses what cannot be
    used: each name must pass `folder_name_ok`, come through `safe_name` unchanged (so the folder on the drive has
    exactly the name typed) and not be `ARK Cleanup` (both in the vectors). No two
    folders may have the same target, ignoring case; the usual folders keep their own (`Pictures` goes to
    `Pictures`). Offered first: the path a move would give the folder (its path below the base folder, made safe),
    or for a folder outside the base folder its own name.
  - An added folder is ticked at once and stays in the list, ticked or not, until **Remove**. For each file the
    **innermost ticked** added folder it lies in decides its place on the drive (see `relative` above); a file in no
    ticked added folder keeps the usual place. So `~/Pictures/Holidays` added with its own target sends its files
    there, and unticked they go with `~/Pictures` as before.
  - **Add and back up now** saves the folder and starts **Back up now** (no drive chosen yet: **Add** only saves).
  - **Change** gives a new target. Whatever is already on the drive stays where it is and stays in the index (a file
    already safe is not copied again); new and changed files go to the new folder. A file half-copied when the
    target changed finishes where it began (the journal keeps its `remote`).
  - **Remove** stops backing the folder up. Its copies stay on the drive and in the index; Make room never removes
    its originals again, because they are no longer files the backup would copy.
  - Bring everything back needs nothing new: on the same device a file goes back to `source` under the usual rule
    (inside the base folder), anywhere else to `restore_relative(remote)` below the base folder, so a folder from
    outside the base folder comes back at `<base>/<target>/…`.
    (So does a folder whose own path `restore_relative` would change, such as Android's `Android/media/…`: nothing is
    ever written back into `Android`.)
  - `backup.json` from before this has no `added`: it reads as none. An entry that is not sound (no absolute path, a
    target `target_problem` refuses, a path twice) is left out, never the whole file.
- **When.** A run may work only while `auto_may_run` answers "". The app asks again every few files and at least
  every 30 s, and stops the run cleanly when the answer changes. **Back up now** skips this (the person asked),
  but `should_pause` still applies.
  - Android: one periodic WorkManager job with constraints (unmetered network unless `onMetered` or the drive is
    plugged in, charging unless `onBattery`, battery not low), plus a content trigger for new photos and videos.
    A turn lasts at most a few minutes; when files are still waiting and the conditions hold, the next turn is
    queued at once. No foreground service, no exact alarms, no wake-ups of its own.
  - Mac: a per-user LaunchAgent (`co.immanuel.arkcleanup.backup`) wakes hourly and when a drive is connected,
    checks `auto_may_run` and `auto_due` first and exits within a second when there is nothing to do.
  - Windows: a per-user scheduled task with "start only on AC power" unless `onBattery`; same quick checks.
- **A run:**
  1. `auto_due(now, lastTry, failures)`, then `auto_may_run`. If it must wait, record `wait` and stop.
  2. Connect; the marker id must be `driveId`. Not there: `wait_drive`. Signed out: `sign_in`. Never ask for a
     password from the background.
  3. Read the drive's index; list the folders; `backup_pick` gives the files, newest first.
  4. Each file goes through the same journal, chunks and check as a move, **but the original stays**:
     `… → checking → safe → done`, recorded in the index with `"kept": true`. A changed file goes again and is
     stored as `collision_name` next to the older version.
  5. No speed test, and nothing is shown unless the person opens the app (Android: one silent notification while a
     turn runs, as WorkManager requires on 14+; none when nothing was copied).
  6. Then **Make room by itself**, when it is on.
  7. Record `lastTry`, `lastOk`, `failures` (0 after a run that finished or had nothing to do; +1 when the drive
     could not be reached or a file failed), `wait`, `safe` (files safe on the drive) and `waiting`.
- **A run never blocks the person.** A move started by hand takes over: the backup stops after its current chunk,
  keeps its journal and carries on at the next run. While a move runs, a backup waits (`busy`).
- **A full drive** stops the run (`full`); the next run tries again after `auto_retry_seconds`.
- **Turning it on** (or choosing another drive while it is on) starts a run at once, under the same conditions,
  so the person sees "Backing up: …" or why it waits, never an empty status.
- **Turning it off** stops the job or agent and keeps everything on the drive.

## Make room by itself

- `room` is `"never"` (default), `"age"`, `"tight"` or `"moved"`. `free_up_pick(entries, room, now, free, total)`
  picks from the candidates. `"moved"` (added 2026-12-04) picks every candidate, however recently its copy was
  checked, so an original goes at the end of the same run that copied it. It is still proved equal just before
  the removal, like every other pick.
- **The index is a file on the drive and does not decide what is removed.** A candidate is an index entry marked
  `kept`, with a sound `remote` (see Bring everything back), whose `source` is still on the device with the recorded
  size and mtime **and is a file the backup itself would copy today**: inside a folder chosen for the backup, not
  hidden, not a link, not inside a package, not online-only, not on the drive. Anything else the index names is
  ignored.
- **For each pick, just before removing, the copy is proved equal to the original now.** Nothing recorded is trusted
  for this:
  - a drive (plugged in, shared folder, FTP): SHA-256 of the original, read now, against SHA-256 of the copy, read
    back whole from the drive; the lengths must match too;
  - a cloud signed in from a phone: the cloud's own hash of the stored file (no download) against the same hash
    computed now from the original (`dropbox_content_hash` of its chunk hashes; OneDrive `sha256Hash`, else
    `quick_xor_hash`);
  - a cloud folder on a computer: the copy in the folder is read like any file; one its sync app has already made
    online-only is accepted on its size and the sync app's answer that it is uploaded (reading it would download it
    again).

  Not equal, or gone: the original stays and the entry is taken out of the index, so the next run copies it again.
  The original's size and mtime are looked at once more after the comparison, immediately before the removal.
- It works in the background and can be interrupted between files (a move asks for the drive, the app closes, or,
  in an automatic run, `auto_may_run` no longer answers ""). Doing it again simply continues.
- Then exactly as step 5 and 6 of a move: remove for good, tell the media index (Android), drop `kept` from the
  index entry, add the file to the Moved list. **Bring back** works on it like on any moved file. Here the index
  may be rewritten once per 20 removals and at the end: a stale `kept` is harmless (the original is simply no
  longer on the device, so nothing picks it).
- The person can also do it by hand: the backup screen offers **Make room now** with the size it would free, asks
  once, then shows "Making room: {done} of {n}" in the backup status and the result when it has finished.

## Bring everything back

- The drive's `ARK Cleanup` folder is listed: every `<device folder>` with a readable index is offered with its
  file count and size. This device's own folder comes first.
- An index entry is used only when it is sound: `remote` is text naming a file inside that device folder (not
  empty, no backslash or NUL, and no empty, `.` or `..` segment, so it cannot begin with `/` or climb out), and
  `size` (0 or more) and `mtime` are whole numbers. Any other entry is ignored and not counted.
- `restore_pick(index files)` gives one version per original.
- Where each goes. **The index is a file on a drive and is not trusted to choose any place it likes:**
  - to `source`, only when all three hold: the folder is this device's own (same device name, same platform);
    `source` lies below this device's base folder (home, user profile, primary storage); and `restore_relative`
    leaves the path of `source` below that base unchanged;
  - otherwise below the base folder at `restore_relative(remote)`.

  `restore_relative` sends anything hidden (a segment starting with a dot), anything in the system's own folders
  (`Library`, `AppData`, `Android`, …) and anything from outside the base folder (`Other/…`) to
  `ARK Cleanup restored/…`, so a restore can never plant a file where the system would run or trust it. A restore
  never overwrites: see the next point.
- A file already there with the same size and mtime is "already here" and skipped. A different file in the way:
  `collision_name`.
- Copy to `part_name` next to the target, in chunks; SHA-256 against the index; rename; set the date. A part file
  left by an earlier try is hashed and continued from its end (`resume_from(its size, its size)`); a wrong hash
  deletes it and starts that file once more. A copy that turns out longer than the index says is stopped there
  and counts as failed, so a drive cannot fill the device.
- Check room first: `fit_check`-style, the device's free space against the sizes to bring back.
- Running it again is the resume: finished files are "already here".
- The copies on the drive stay.

## Servers beyond home

- **Only a typed address** can lead off the home network. Resolve the name; if every address passes
  `is_home_address` the server is at home and the old rules hold. Otherwise it is "beyond home".
- An address typed **without** `smb://` or `ftp://` (`host`, `host/folder`) means a shared drive at home. If it is
  beyond home it is an FTP server, because file sharing never leaves home: ask for its sign-in exactly as for
  `ftp://host/folder` (port 21 unless one was typed), and never show "Not on the home network" for it. A name that
  gives no address at all gets "Nothing answered at that address." Only `smb://` typed for a server beyond home is
  refused as "Not on the home network".
- Beyond home, `server_trust(home, tls, cert_ok, fingerprint, pinned, plain_ok)` decides:
  - try `AUTH TLS` first, and check the certificate against the name and the system's trusted roots;
  - `ask_cert`: show "Certificate not checked"; on **Use it anyway** keep `pin` = the certificate's SHA-256;
  - `ask_plain`: show "Server does not encrypt"; on **Use it anyway** keep `plainOk`;
  - `changed`: show "Certificate changed" and stop. Never offer to continue from that screen.
- The remembered drive keeps `"beyond": true`, `pin`, `plainOk`. A drive without `beyond` is refused if its name
  ever resolves off the home network (so a home drive cannot be redirected).
- FTPS data connections reuse the control connection's TLS session where the platform's library allows it (many
  servers refuse the data connection otherwise).
- Passive replies are handled as at home: the address in them is never used.
- Passwords are stored and sent exactly as at home, and only to that server.

## The check before a move, and speed

- **Write:** up to 32 MiB to `ARK Cleanup/.ark-speedtest`, for at most 8 s. `writeBps` = bytes ÷ seconds, including
  close/flush.
- **Read:** read it back, for at most 8 s: `readBps`. Then delete it.
- **Per-file cost:** create five 1-byte files `ARK Cleanup/.ark-probe-<n>`. `perFileS` = elapsed ÷ 5 (the deletes
  are not timed).
- **Kept** with the remembered drive: `{writeBps, readBps, perFileS, measured}`. Later moves refine it.
- **While moving:** take one speed sample per second. Throughput = the mean of the last 30 samples; `cv` = their
  standard deviation ÷ mean. Feed `estimate(…)` and then `eta_text(low, high)`. While no sample exists yet, use the
  probe's figures.
- **Room:** `fit_check(free, items, fs)` before starting (free = −1 when the drive does not say), and
  `device_space_tight(free, total)` for the device itself.
- **Wi-Fi figures** for `diagnose`, never needing location:
  - Android: `NetworkCapabilities` → `WifiInfo` (RSSI, link speed, band), on API 31+; on 26–30, `WifiManager` with
    `ACCESS_WIFI_STATE` (declared with `maxSdkVersion="30"`).
  - Windows: the adapter's `Speed`. No WLAN API: on 24H2 it asks for location.
  - Mac: none (measured speed only).

## Reaching the drive

**The home-network guard.**
- Every connection the app itself opens (FTP, SMB on Android, the router probe, share listing) goes to an address
  that passes `is_home_address`. The two exceptions are in decision 5: a cloud the person signed in to (only that
  cloud's own sign-in and file addresses), and a typed FTP server accepted under "Servers beyond home". SMB never
  leaves the home network.
- A typed name is resolved first, and **every** address it gives must pass, or the server is "beyond home".
- An FTP passive reply's address is never used: the data connection goes to the control connection's host. Use
  `EPSV` first, then `PASV` with its address ignored.
- Drives the operating system has already connected (a Mac `/Volumes` share, a Windows mapped drive) are the
  person's own choice and are used as they are. A `\\host\share` the person types on Windows is checked before use.

**Finding** (only when the person taps Find my drive, or checks a remembered drive):
1. Drives the system already has.
2. The router, at the gateway address: TCP 445 (SMB), then 21 (FTP), 1.5 s each. Two ports on one device. **Never
   sweep the network.**
3. mDNS `_smb._tcp` and `_ftp._tcp` for 3 s, where the platform offers it.
4. A typed address: `host`, `host/share`, `smb://host/share`, `ftp://host[:port]/path`, or (Windows)
   `\\host\share`.

**SMB:**
- SMB 2 or 3 only. A server that offers only SMB1 gets the SMB1 message, and the app tries its FTP.
- Try guest only when the share allows it; otherwise ask for a user name and password.
- **Never guess passwords.**
- Mac: macOS connects (`open smb://host/share`), and the app waits up to 2 minutes for the new volume.
- Windows: Windows connects (`WNetAddConnection2` with the system credential prompt).
- Android: `smbj`.

**FTP:**
- Passive mode only, so desktop firewalls never prompt; binary type.
- Try `AUTH TLS` first and use FTPS when the server accepts it. Otherwise plain FTP, with the plain-FTP note.
- Resume with `SIZE` + `REST` + `STOR`. Rename with `RNFR`/`RNTO`.
- Free space is unknown (−1).
- **The person chooses the folder** (added 2026-12-04). After signing in to an FTP server that is not yet
  remembered (found at home, or typed, at home or beyond), the app shows **Choose a folder on {drive}** before the
  check. Nothing is written while the person looks around.
  - It opens at the folder in the typed address when that folder exists, else at the folder the server put the
    person in after sign-in (`PWD`), else at `/`.
  - It lists the folders there (`MLSD`, else `LIST`), sorted by name ignoring case, without hidden ones (a name
    starting with a dot) and without `ARK Cleanup` itself, which is said instead ("ARK Cleanup already has a folder
    here."). Opening a folder and **Up one folder** go through `ftp_folder(cwd, name)`, which never climbs above `/`.
  - **New folder** takes a name that passes `folder_name_ok`, makes it (`MKD`) and opens it.
  - **Use this folder** is tested before it is kept: `MKD <folder>/ARK Cleanup`, or `CWD` into it when it is
    already there. Refused: "This folder does not take new files…", and the person stays on the screen (a
    router's FTP top often lists the drive's partitions and refuses files there). Then the usual check runs, with
    that folder as the drive's base.
  - The chosen folder is part of the remembered drive: a remembered FTP drive goes straight to the check. Another
    folder on the same server is a new drive (its own `.ark-destination`); the drive list shows the folder after
    the drive's line when it is not `/`.
  - The app never picks a folder by itself, and never makes one the person did not ask for.

**A cloud, signed in from a phone:**
- OAuth 2 with PKCE in the person's browser (a Custom Tab), no client secret, no embedded web view. `state` is
  checked. The app keeps the refresh token like a password (below) and the access token only in memory.
- OneDrive: `https://login.microsoftonline.com/common/oauth2/v2.0`, scopes `Files.ReadWrite.AppFolder
  offline_access`, files at `https://graph.microsoft.com/v1.0/me/drive/special/approot`. Upload sessions, in pieces
  that are multiples of 320 KiB.
- Dropbox: an "App folder" app, `token_access_type=offline`; `files/upload_session/*`, `files/move_v2`,
  `files/get_metadata`, `files/download`, `users/get_space_usage`.
- The client ids are build settings. A cloud without one is not offered.
- The app talks to those hosts only: `login.microsoftonline.com`, `graph.microsoft.com` and the upload/download
  hosts Graph hands out; `www.dropbox.com`, `api.dropboxapi.com`, `content.dropboxapi.com`.
- **Forget this drive** revokes the token where the cloud allows it, then deletes it.

**A cloud folder on a computer** is found, never typed: the folders the sync apps themselves registered.
- Mac: `~/Library/CloudStorage/*` (OneDrive, Dropbox, Google Drive, Box), `~/Library/Mobile Documents/com~apple~CloudDocs`
  (iCloud Drive), and the older `~/Dropbox`, `~/OneDrive*`.
- Windows: the `OneDrive`, `OneDriveConsumer` and `OneDriveCommercial` environment variables, Dropbox's
  `info.json`, Google Drive's mounted drive.
- The app never signs in to the cloud itself there and holds no token: the sync app does the uploading.

**Passwords and tokens:**
- Mac: the Keychain.
- Windows: Credential Manager.
- Android: a file encrypted with an Android Keystore AES-GCM key.

They are sent only to that drive, and **Forget this drive** deletes them.

**Local state:**
- Mac: `~/.ark-cleanup/`.
- Windows: `%LOCALAPPDATA%\ARK Cleanup\` (the folder the app already used for settings and history).
- Android: `filesDir`.

That folder holds `drives.json` (no passwords), `moves/<id>.json` (journals), `moved.json`, and for the second
round `backup.json` (settings and the last result) and `release.json` (computer: files waiting for the sync app
to free their space).

## What every port tests

- Every section of the vectors file.
- Choose a folder on an FTP server (against the test drive's FTP, or a fake): the list hides dot names and
  `ARK Cleanup`; **Up one folder** stops at `/`; **New folder** makes and opens it; **Use this folder** in a folder
  that refuses `MKD` keeps the person there; the folder used becomes the drive's base and holds `ARK Cleanup`.
- The engine against a local folder destination:
  - a whole move;
  - cut at a random chunk, then resumed (the final SHA-256 is right and nothing is duplicated);
  - a corrupted chunk on the drive is repaired;
  - a local file changed during the move is kept;
  - a name taken by the same content counts as done, and a name taken by other content becomes "(2)";
  - a full drive stops cleanly (part file deleted, originals kept);
  - a FAT32 file over 4 GB is skipped.
- FTP against the test drive, skipped when it is not running: a move, and a move cut halfway (`rig.sh cut`) and
  resumed.
- The guard: connecting to a public address is refused before any packet is sent, unless the drive is marked
  `beyond`.
- Second round:
  - a backup run against a folder: files are copied, checked and kept; a second run copies nothing; a changed file
    goes again as "(2)"; a run cut at a random chunk carries on by itself; a move by hand takes over;
  - Make room: `age`, `tight` and `moved` remove only what `free_up_pick` gives, and nothing whose copy is gone or
    changed; with `moved`, one run copies a new file and removes its original;
  - Bring everything back into an empty folder gives the same bytes and dates; running it twice changes nothing;
  - `server_trust`: an unchecked certificate asks, the accepted pin passes, another certificate is refused;
  - Folders of your own: an added folder's files go to its target and the innermost ticked one decides; each refusal;
    another target keeps what is on the drive; Remove keeps the copies and Make room leaves the originals; Bring
    everything back puts a folder from outside the base folder below it; unsound entries are dropped;
  - Android: OneDrive and Dropbox against a local fake of their APIs (sign-in, an upload cut and resumed, the
    hash check, rename, download).
