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
- **A third round** (2026-12-15, Immanuel: "make this backup feature very supportive for a middle class family to
  keep all their backups easily, without many hurdles") made the backup one a household can live with: every app
  has the screen, it opens with one plain answer, the drive shows everyone who backs up to it and explains itself,
  and copies are read back before they are needed. See "A backup a family can live with".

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

## Decisions (2026-12-15, third round)

Immanuel asked for a backup that a middle-class family can keep without hurdles: one drive at home, several phones
and a computer, nobody who wants to read a manual. What that means was chosen while building it and is his to
confirm.

10. **Every app has the Back up by itself screen**, with the same parts in the same order, and a card for it on
    the first screen. Until now only the Mac had one; Windows and Android had the engine and no way to turn it on.
11. **One plain answer.** The screen and the card open with the answer to "is everything safe?": one headline, one
    sentence, at most one button (`backup_health`, `health_words`). Setting it up is one choice: **Set up backup**,
    then the drive. Everything else has a default.
12. **Everyone on {drive}.** A family shares one drive. Each device leaves a small status file in its own folder,
    and every app shows all of them, so one person can see that the whole household is safe, and who is not.
13. **The drive explains itself.** `Read me first.txt` in the `ARK Cleanup` folder says, in plain words, what the
    folder is and how to get the files back with or without the app.
14. **Check my backup.** Copies are read back from the drive and compared with what was recorded, a little in
    every automatic run and more when the person asks. A copy that went bad is made again while its original is
    still here. Nothing is ever deleted for this, on the drive or on the device.
15. **Room on the drive.** The screen says how long the drive's room will last at the rate the household adds
    files, before it is full.
16. **A reminder**, on a phone, when the backup has needed the person for a week. At most one a week.
17. Not in this round: a second drive kept in step with the first (the Read me asks for one by hand), reminders on
    a computer, bringing back what is left of a damaged copy, other languages, and showing a backup that another
    process of the app is running right now.
18. **A file that cannot be backed up is named, and does not make the backup look late** (after a review of the Mac
    reference, the same day). A file over 4 GB on a FAT32 drive, or one the app may not read, gets its own answer
    (`cannot`); every other file is still copied, and the backup still counts as finished. Before, one such file
    made the answer "Not backed up for 8 days" a week later. The same review made a check call nothing damaged on a
    drive that has gone away, never call a copy lost because its original could not be looked at, never let a
    damaged copy count as safe, and keep the family's own notes in the Read me.
19. **A file another app keeps open waits; it is not a failure** (Windows, after the first ports, 2026-12-16). A
    mail file Outlook keeps open would otherwise make the answer "late" a week later, as FAT32 did before decision
    18. It is counted as waiting for the next run. The same day the ports' questions settled smaller points, now in
    the sections they belong to: the kinds chosen are part of "a file the backup copies today"; a drive that wants
    a new sign-in during a check has gone away; Bring everything back leaves out damaged copies and holds the
    drive; a link where a copy should be is never looked through and that copy is skipped.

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
| Backup: no task (Windows) | Store and organisation MSIX editions: "This edition backs up while ARK Cleanup is open. Keep it open, or click Back up now." · a task Windows refused: "Windows would not schedule the backup, so it runs while ARK Cleanup is open." |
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
| Restore: choosing the drive | "Choose the drive your files are on." |
| Backup: the answer | headline · sentence · button from `health_words` ("The answer the backup opens with", below) |
| Backup: card on the first screen | **Back up by itself** · the answer's headline and sentence · the answer's button, when it has one |
| `{when}` | "today at {time}" · "yesterday at {time}" · "on {day} {month}" (another year: "on {day} {month} {year}"), such as "today at 7:42" or "on 1 December". `{time}` is hours and minutes the way the device writes them (its own 12- or 24-hour setting: "19:42", or "7:42 PM", with "12:05 AM" just after midnight); `{month}` is the English name. After "as of", `as_of(when)` drops the "on": "Safe as of 1 December". |
| Backup: no drive | "No drive chosen yet" · **Choose a drive** (once a drive is chosen: **Change**) |
| Backup: sign in found another drive | **This is not {drive}** · "Another drive answers at its address. ARK Cleanup backs up only to the drive it was set up with. If you replaced {drive}, choose the new one with Change." |
| Drive: it holds the backup | **{drive} holds your backup** · "It has the same ARK Cleanup folder as {backup drive}, the drive your backup uses. To use it here, choose it for the backup with Change first." |
| Backup: choosing the drive | "ARK Cleanup copies new photos and videos there and checks every copy. Nothing is removed from this {device}." |
| Backup: room on the drive | the `text` of `runway(free, recent, {drive})`, under **Where**; shown as a caution when `tight` |
| Backup: kinds hint | "Only photos and videos are copied from these folders. To include documents too, choose Everything in these folders." |
| Backup: WhatsApp (phone) | "WhatsApp photos and videos" · **Add** (WhatsApp Business: "WhatsApp Business photos and videos") |
| Backup: folders | "Keep at least one folder ticked." |
| Backup: buttons | **Back up now** (while it runs: "Backing up…") · **Check my backup** · **Bring everything back** |
| Check: progress and result | "Checking: {done} of {n}" · `check_text(checked, bad, {drive}, skipped, copies)` · "Could not check your backup: {reason}." (busy: "ARK Cleanup is busy with the backup; try again in a moment") · otherwise "Last checked {when}." |
| Everyone: title | **Everyone on {drive}** |
| Everyone: a row | `family_line(row, {device}, {size}, {when})`, such as "Pixel 8 (this phone) · 4212 files · 38 GB · safe as of today at 7:42" |
| Everyone: notes | "As of {when}." (`as_of`) · with no other device there: "Other phones and computers at home can back up to {drive} too. Each gets its own folder and shows up here." |
| Make room: now | **Make room now ({size})** · "Remove {n} files ({size}) from this {device}? Each one is safe on {drive}, and ARK Cleanup checks its copy again first. You can bring any of them back." · "Nothing could be removed just now." · "Could not make room: {reason}." (while copies are damaged: "Could not make room: some copies on {drive} are damaged; press OK first.") |
| Reminder (phone) | title: the answer's headline · text: the answer's sentence · a tap opens the backup screen |
| Notifications (phone) | "Allow notifications, so ARK Cleanup can tell you when the backup needs you." · **Allow** · **Not now** |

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

**The answer the backup opens with** (`backup_health` picks the first code that applies; `health_words` writes it,
singular forms included, and both are in the vectors):

| Code | When | Headline | Sentence | Button |
|---|---|---|---|---|
| `off` | it is off, or no drive is chosen | **Not backed up yet** | "Choose a drive once. ARK Cleanup then keeps your photos and videos copied there by itself." | **Set up backup** |
| `damaged` | Check my backup found copies that read wrong, and the person has not pressed OK yet | **Some copies on {drive} are damaged** | originals still here: "{n} copies could not be read back correctly. The originals are still on this {device}, so nothing is lost. If it happens again, the drive may be wearing out." · otherwise: "{n} files could not be read back correctly, and they are no longer on this {device}: {names}. The drive may be wearing out. Copy your ARK Cleanup folder to a new drive soon." | **OK** |
| `act` | only the person can get it going: `sign_in` or `full` | **{drive} needs you to sign in again** · **{drive} is full** | "The backup carries on as soon as you have signed in." · "Free some room on it, or move to a bigger drive. The backup carries on from where it stopped." | **Sign in** · none |
| `working` | a backup, Make room or a check is running in the app now | **Backing up now** · **Making room now** · **Checking your backup** | the progress line ("Backing up: {done} of {n}" …) | none |
| `late` | no backup has finished for 7 days or more (`health_days`) | **Not backed up for {n} days** | why it waits (`auto_text`; for `wait_drive` plus "Check that it is plugged in and switched on."; nothing known: "The backup has not been able to run."), then "Anything new since then is only on this {device}." | **Back up now** |
| `first` | the first backup has not finished | **The first backup is not finished yet** | why it waits, or "It carries on by itself." | none |
| `cannot` | the last whole run left files it cannot copy, for a reason of their own (`cannot_why`) | **{n} files cannot be backed up** | `fat32`: "{which} are over 4 GB. The format of {drive} (FAT32) cannot hold files that big." · `denied`: "ARK Cleanup is not allowed to read {which}." · reasons that differ: "{which} could not be copied." · then, when nothing waits, "Everything else is safe." · then "Last backed up {when}." `{which}` is up to three names in plain English ("a.jpg", "a.jpg and b.jpg", "a.jpg, b.jpg, c.jpg and 2 more"), or "{n} files" | none |
| `waiting` | files are waiting, or the backup waits for something | **{n} new files are waiting** · with none counted: **Safe as of {when}** (`as_of`) | why it waits, or "The next backup copies them." · then "Last backed up {when}." | none |
| `safe` | otherwise | **Everything is safe** | "{n} files are on {drive}. Last backed up {when}." (nothing copied yet: "Nothing needed copying yet.") | none |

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
    Read me first.txt                    readme_text(): the drive explains itself (third round)
    <device folder>/                     device_folder(device name)
      .ark-index.json                    every file moved here (below)
      .ark-status.json                   how this device's backup stands, for the others (third round)
      <relative path…>/<name>            remote_path(device, relative)
      <relative path…>/.<name>.ark-part  part_name(name): an unfinished copy
      <relative path…>/<name (damaged)>  damaged_name(name): a copy that read wrong, put aside (third round)
```

- **Marker.** It tells the app that this is the same drive it saw before, even after the router hands out a new
  address. Create it at the first check if it is missing, except when signing in again to the backup's drive
  ("The answer's buttons"). Never decide by Wi-Fi name: on Android that needs location.
- **The backup's id at another place.** Copying the whole `ARK Cleanup` folder copies the marker, so two drives
  can carry one id ("The drive explains itself"), and a drive at home can come back at another address. When a
  check finds the id of the backup's drive (`driveId`) at another place than the remembered drive, that drive takes
  the remembered drive's place only when the person chose it for the backup (setting it up, or **Change**). Chosen
  for a move or for **Bring everything back**, it is refused with "{drive} holds your backup" right after its marker
  is read, before anything is written there, and the remembered drive, its password and the backup stay as they
  were. Another place: another kind of drive; for a drive plugged in or a folder, another volume (when both records
  have one) or another path; for a network drive or FTP, another host (letter case aside), port, share or folder;
  for a cloud, another folder. On Windows every drive plugged in counts as one place: Windows hands out drive
  letters freely, and the backup already finds its drive by the marker on whatever letter it has. A drive whose id
  is not the backup's is remembered as before. (Added 2026-12-17,
  after a security review: before, opening such a drive for Bring everything back made the backup go there, and
  on a phone forgot the backup drive's password.)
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

  The third round adds two keys an entry may carry, both written by Check my backup only: `"checked"` (ISO 8601
  UTC: when the copy was last read back and found right) and `"damaged"` (when it was found wrong and left where
  it is, because its original is gone or is no longer one the backup copies). A file that is copied again gets a
  new entry without either. An entry whose `"damaged"` is text that is not empty (`is_damaged`; null, "", a number
  or true do not count) is no copy: `backup_pick` copies its file again when it is still here, and `index_totals`,
  Make room and Check my backup leave it out.
- **Times on the drive** are written `2026-12-15T07:42:00Z`: UTC, whole seconds, that exact shape. `iso_seconds`
  reads them and answers 0 for anything else, so a time another program wrote differently counts as not known.
- **Status file** (third round, "Everyone on the drive"), one per device folder, written by that device only:
  ```json
  {"app":"ARK Cleanup","v":1,"device":"<device name>","system":"<{system}>","files":0,"bytes":0,"recent":0,
   "lastOk":"<ISO 8601 UTC, or empty>","written":"<ISO 8601 UTC>"}
  ```
  `files`, `bytes` and `recent` are `index_totals` of the device's index. `lastOk` is when its backup last finished
  with no file failed (a file that cannot be backed up, `cannot_why`, does not count as failed). Written like the
  index (part, then rename). Every other app only ever shows it.
- **Read me first.txt** (third round) is `readme_text()`: plain ASCII, CR LF line ends, the same bytes from every
  app. See "The drive explains itself".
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
 "lastTry":0,"lastOk":0,"failures":0,"wait":"","safe":0,"waiting":0,
 "since":0,"checkedAt":0,"damaged":0,"lost":0,"lostNames":[],"cannot":0,"cannotWhy":"","cannotNames":[]}
```

The last line is the third round's ("A backup a family can live with"): `since` is when the backup was turned on
or given another drive, `checkedAt` when a check last went through everything it picked, `damaged` and `lost`
count what checks found since the person last pressed **OK**, and `lostNames` holds up to three file names for the
sentence. `cannot` counts the files the last run that tried every file it picked could not copy for a reason of
their own (`cannot_why`), `cannotWhy` is that reason's code when they all share it ("" otherwise) and
`cannotNames` up to three of their names. Times are seconds since 1970. A file from before has none of them and
reads as zeros. A count that is not a whole number of 0 or more reads as 0, a list keeps only its texts (three at
most), and `cannotWhy` keeps only `fat32` or `denied`. Android also keeps `nudged` (when it last reminded).

- **What.** `kinds` is `"memories"` (photos and videos, `is_memory`) or `"all"`. Default folders:
  - Android: `DCIM`, `Pictures`, `Movies` on the primary storage;
  - Mac: `~/Pictures`, `~/Movies`;
  - Windows: Pictures, Videos.

  Never followed or copied: hidden files and folders, links, packages the system treats as one item (a Mac
  `.photoslibrary`), files the cloud has made online-only, and the destination itself.
- **Folders of your own** (added 2026-12-05, Immanuel: "provide an option to bring any of our local folder also in
  the list and do a mapping to the target directory and run the back up process"; ported to Windows and Android the
  same day). The Mac had the screen first; Windows and Android had only the engine (`OwnFolders` in each) until the
  third round gave every app the screen ("The screen in every app").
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
  - Windows: a per-user scheduled task with "start only on AC power" unless `onBattery`; same quick checks. Only the
    installed (MSI) and portable editions keep one: an MSIX package cannot schedule its own executable in a
    supported way, so the Microsoft Store and organisation MSIX editions back up while the app is open (a turn
    every 15 minutes under the same checks), and the screen says so. So does an edition whose task Windows refused.
- **A run:**
  1. `auto_due(now, lastTry, failures)`, then `auto_may_run`. If it must wait, record `wait` and stop.
  2. Connect; the marker id must be `driveId`. Not there: `wait_drive`. Signed out: `sign_in`. Never ask for a
     password from the background.
  3. Read the drive's index; list the folders; `backup_pick` gives the files, newest first (an entry marked
     damaged is no copy, so its file goes again). A chosen folder, or a folder inside it, that is there but that
     the app may not open is not "nothing to copy": it counts as one that cannot be backed up, with the reason
     `denied` and the folder's name (added 2026-12-17, after a security review: before, a folder macOS or Android
     would not let the app read made the answer "Everything is safe"). A chosen folder that is not there at all
     is left out, as before.
  4. Each file goes through the same journal, chunks and check as a move, **but the original stays**:
     `… → checking → safe → done`, recorded in the index with `"kept": true`. A changed file goes again and is
     stored as `collision_name` next to the older version.
  5. No speed test, and nothing is shown unless the person opens the app (Android: one silent notification while a
     turn runs, as WorkManager requires on 14+; none when nothing was copied).
  6. Then **Make room by itself**, when it is on.
  7. Then, when the run reached the drive and nothing stopped it, **after the copying** (third round, "After the
     copying"): a few copies are read back, this device's status is left for the others, and the drive is made to
     explain itself. None of it can fail the run.
  8. Record `lastTry`, `lastOk`, `failures` (0 after a run that finished or had nothing to do; +1 when the drive
     could not be reached or a file failed), `wait`, `safe` (index entries not marked damaged, in the index as step
     7 left it when it got past its check, else as the copying left it) and `waiting`.
     What counts as a file that failed (third round): not a file `cannot_why` names (too big for FAT32, not allowed
     to read it), which is counted in `cannot` instead; not "it is no longer here", which is nothing to do; and not
     "the file changed while it was being moved", which simply waits for the next run. Nor, on Windows, "it is in
     use by an app that is open" (a mail file Outlook keeps open, say), which waits in the same way: a file that is
     always open must not make the backup look late. `waiting` is the files
     picked, less those copied, those that cannot be and those that are gone. After a run that tried every file it
     picked (nothing stopped it), `cannot`, `cannotWhy` and `cannotNames` are set from it, the folders it may not
     open first; a run with nothing to copy sets them from those folders alone (`cannot` 0 when there are none). A run cut short leaves them as they were.
- **A run never blocks the person.** A move started by hand takes over: the backup stops after its current chunk,
  keeps its journal and carries on at the next run. While a move runs, a backup waits (`busy`).
- **A full drive** stops the run (`full`); the next run tries again after `auto_retry_seconds`.
- **Turning it on** (or choosing another drive while it is on) starts a run at once, under the same conditions,
  so the person sees "Backing up: …" or why it waits, never an empty status. It also sets `since` to now; another
  drive also clears `lastOk`, `checkedAt`, `damaged`, `lost`, `lostNames`, `cannot`, `cannotWhy` and
  `cannotNames`, which belonged to the old one.
- **Turning it off** stops the job or agent and keeps everything on the drive.

## Make room by itself

- `room` is `"never"` (default), `"age"`, `"tight"` or `"moved"`. `free_up_pick(entries, room, now, free, total)`
  picks from the candidates. `"moved"` (added 2026-12-04) picks every candidate, however recently its copy was
  checked, so an original goes at the end of the same run that copied it. It is still proved equal just before
  the removal, like every other pick.
- **The index is a file on the drive and does not decide what is removed.** A candidate is an index entry marked
  `kept`, with a sound `remote` (see Bring everything back), whose `source` is still on the device with the recorded
  size and mtime **and is a file the backup itself would copy today**: inside a folder chosen for the backup, of
  the kinds chosen (with "memories", only what `is_memory` takes), not hidden, not a link, not inside a package,
  not online-only, not on the drive. Anything else the index names is ignored.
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
- **Not while copies are damaged.** While `damaged` or `lost` is above 0 (a check found copies on the drive that
  read wrong, and the person has not pressed **OK**), Make room removes nothing: a run leaves step 6 out, and
  **Make room now** ends at once with "Could not make room: some copies on {drive} are damaged; press OK first."
  A drive that damages files is wearing out, and the originals may soon be the only good copies. (Added
  2026-12-17, after a security review.)

## Bring everything back

- The drive's `ARK Cleanup` folder is listed: every `<device folder>` with a readable index is offered with its
  file count and size. This device's own folder comes first.
- An index entry is used only when it is sound: `remote` is text naming a file inside that device folder (not
  empty, no backslash or NUL, and no empty, `.` or `..` segment, so it cannot begin with `/` or climb out),
  `size` (0 or more) and `mtime` are whole numbers, and it is not marked damaged (`is_damaged`: a damaged copy is
  no copy, so the newest copy that is not damaged stands for its file). Any other entry is ignored and not counted.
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
- It holds the drive like any other work: while it runs, no backup run, check or Make room works on that drive, and
  a tap on one of them gets the busy words.
- The copies on the drive stay.

## A backup a family can live with

The third round (2026-12-15). One drive at home, several phones and a computer, and nobody who reads manuals: the
backup has to say plainly whether everything is safe, for everyone, and has to notice trouble before the day the
files are wanted. The rules are in `movecore.py` and the vectors, words included, so every app says the same.

### The screen in every app

Every app has the **Back up by itself** screen, with these parts in this order. The wording is in the table above;
anything not there is copied from the Mac (`web/templates/index.html`, `web/static/backup.js`).

1. **The answer**: the headline, the sentence and, when there is one, the button ("Is everything safe?" below).
2. The **Back up by itself** switch and its one line of explanation. Turning it on with no drive chosen opens the
   drive picker first.
3. **Where**: the drive's name with **Change** (none yet: "No drive chosen yet", **Choose a drive**). It opens the
   same picker, check and sign-in as Move to a drive, with **How do I set this up?**. Under it, the room line
   ("Room on the drive") when there is one.
4. **What**: "Photos and videos" or "Everything in these folders"; the folders, each with a tick; the folders the
   person added, each with its target, **Change** and **Remove**; **Add a folder…**; the kinds hint when it
   applies; on a phone the WhatsApp suggestion. At least one folder stays ticked.
5. **When**: "While charging, on Wi-Fi", "Also on battery (above 40%)", and on a phone "Also on mobile data".
6. **Back up now** · **Check my backup** · **Bring everything back**.
7. **Everyone on {drive}** ("Everyone on the drive"), once a run has reached the drive.
8. **Make room by itself**: the four choices, the note, and **Make room now ({size})** when there is something to
   remove. It asks once before removing.

- **On the first screen**, below the three cards, a card titled **Back up by itself** shows the same answer and the
  same button; anywhere else on the card opens the screen. (On the Mac the whole screen already sits on the first
  screen, so the card and the screen are one.)
- **The answer's buttons.** **Set up backup** opens the drive picker; when the drive has passed its check the
  backup is turned on with what is ticked (the default folders, photos and videos) and the first run starts. That
  one choice is the whole set-up. (When a drive is already chosen and the backup was only switched off, it simply
  switches it on again.) **Back up now** starts a run. **Sign in** opens the sign-in for the backup's
  drive, and a run follows. **OK** clears `damaged`, `lost` and `lostNames`.
- **Signing in again proves the drive.** Whatever answers at the drive's address asked for the password, so it may
  not be the drive (another device on another Wi-Fi with the same address, or a new disk in the router). The check
  after **Sign in** reads the marker and never makes one: when the marker is another drive's, or there is none, the
  check stops with "This is not {drive}" and changes nothing. The backup keeps its drive, nothing is written there
  (no marker, folder or Read me), and that drive is not remembered. It applies to the check of the backup's own
  drive only: when the person picks another drive in the same window, that is **Change**, and its check is the
  usual one. (Added 2026-12-17, after a security review: before, the check made a marker on whatever answered and
  the backup went on to that drive.)
- **The kinds hint** shows while `kinds` is `"memories"` and a ticked folder is neither a default folder nor inside
  one: its documents are not being copied, and the person should know.
- **WhatsApp (Android).** Most of a family's photos arrive there. When
  `Android/media/com.whatsapp/WhatsApp/Media` is on the phone's storage and not in the list, the screen offers
  "WhatsApp photos and videos" with **Add**: that adds the folder with the target `WhatsApp` (Folders of your own).
  The same for WhatsApp Business (`Android/media/com.whatsapp.w4b/WhatsApp Business/Media`, target
  `WhatsApp Business`). Nothing is added unasked.
- Where an organisation's policy turns the backup or Make room off (Windows), the card and those parts follow the
  policy as the rest of the app does.

### Is everything safe?

- `backup_health(s)` gives the code; `health_words(code, f)` the headline, sentence and button. The inputs:
  `on`; `drive` (the chosen drive is one the app still knows); `running` (a backup run, Make room or a check is
  working in this app now, an automatic check inside a run included); `now`, `lastOk`, `since`, `waiting`, `wait`,
  `damaged`, `lost`, `cannot` from `backup.json`. For the words also: `{device}`, the drive's name, `health_days`,
  `safe`, `{when}` of `lastOk`, the `auto_text` sentence for `wait`, the running job (`backup`, `room` or
  `check`) with its progress line, `lostNames`, and `cannotWhy` and `cannotNames` (as `why` and `cannotNames`).
- **Late** is the answer that matters most: a backup that silently stopped weeks ago. It counts from the later of
  `lastOk` and `since` (`health_days`), so a backup set up on a phone that is never charged at home says so after
  a week instead of saying nothing.
- The old status line ("Up to date. …", "Last backed up {when}.") is now inside the answer and is not shown twice.

### After the copying

A run that reached the drive (the marker matched) and was not stopped (`wait` is empty; failed files do not matter)
ends with these steps, in this order, holding the drive like any other work. Each step is on its own: whatever
goes wrong in one (a file on the drive that cannot be read, an index entry no path can hold) is ignored, does not
stop the next, and is tried again by the next run. When the drive goes away during step 1, the rest wait for the
next run.

1. **A few copies are read back** ("Check my backup"), when the run was not started with **Back up now** and
   `now - checkedAt >= CHECK_EVERY` (or the clock went backwards): at most `CHECK_FILES` copies or `CHECK_BYTES`.
   Here `now` is the time the copying ended, not the time the run began, so a check never reads back what its own
   run has just copied.
2. **The status file.** `index_totals(index, now)` of the index as step 1 left it, and `lastOk` (this run's time
   when no file failed, as step 8 of a run counts it, else the earlier `lastOk`). It is written when the drive has none that can be read, when `device`, `system`, `files` or
   `bytes` differ from the one there, or when the new `lastOk` is a day or more after the one there. So an hourly
   run with nothing to do leaves the drive untouched, and a quiet device still says once a day that it is safe.
3. **Everyone on the drive.** Only while the drive's marker is still the backup's. List the folders in
   `ARK Cleanup` whose names do not start with a dot: this device's own first, then at most `FAMILY_MAX - 1`
   others, the first in the order `family_rows` shows them. Read each one's status file: only when it is at most
   `STATUS_MAX_BYTES` long and holds a JSON object, else it counts as having none. Keep the result in the local
   `family.json` with the drive's free bytes (-1 when it does not say) and the time.
4. **Read me first.txt** is written when `readme_due(SHA-256 of the file there, or none)` says so: when there is
   none, or the file there is exactly a text an earlier version of the apps wrote (`README_OLD`, none yet). Anything
   else is left alone: the current text, a newer version's, a file someone made, or the app's text with the
   family's notes added to it. So is a file longer than 64 KiB, which is not read at all, and a link in its place.

### Everyone on the drive

- `family_rows(folders, own folder, now)` turns `family.json` into rows, this device's first; `family_line` writes
  each. A device folder without a status file (an older app, or a device that only moved files there) shows by its
  folder name with "no backup date yet".
- **A status file is a file on a drive.** Anyone who can write to the drive can write one. It is only ever shown:
  it never decides what is copied, removed or brought back, and its text is shown as text, never as markup. Its
  numbers are used only when they are whole numbers from 0 to 2^53, its device name only when it has no control
  characters, and a `lastOk` more than a day in the future counts as not known.
- The list is what the last run saw. Under it: "As of {when}." (`as_of`: "As of 1 December."). It is hidden until
  a run has reached the drive and after another drive is chosen.

### The drive explains itself

- The check that first makes the marker and the device folder also writes **Read me first.txt** (the same rule as
  step 4 above), so even a drive that was only ever used for a move has it.
- It says what the folder is, that the files are ordinary files, how to bring them back with and without the app,
  what to do with a new phone or a bigger drive, that one drive is not enough for what cannot be replaced, and
  what the hidden `.ark` files are. No names, no dates, nothing about the household.
- What it promises must stay true: copying the whole `ARK Cleanup` folder to a bigger drive and choosing that drive
  carries on where the old one stopped (the marker and the indexes came along, so only new files are copied).

### Check my backup

A copy that was right on the day it was made can go bad on the drive years later, and nobody notices until the
photo is wanted. So copies are read back while most originals are still around to copy again.

- **Which copies.** `check_candidates(index entries)`, then `check_pick(candidates, now, max files, max bytes)`.
  An entry is a candidate when it is an object whose `remote` is sound (`sound_remote`) and named by no earlier
  entry, whose `size` is a whole number from 0 to 2^53 and whose `sha256` is 64 hex digits, and that is not marked
  damaged (`is_damaged`). Its `checked` time is the later of the entry's `checked` and `moved`; a copy found right
  in the last `CHECK_REST_DAYS` days is left alone. Moved files are checked like backed-up ones.
- **When.** By itself after the copying (above), under the run's own conditions: it stops between files when
  `auto_may_run` no longer answers "", a move asks for the drive, or the app closes. And when the person taps
  **Check my backup**: up to `CHECK_NOW_FILES` copies or `CHECK_NOW_BYTES`, in the background, showing
  "Checking: {done} of {n}", then `check_text`. When a check is already under way, the tap is answered with the
  busy words and that check keeps showing how far it is. Android's automatic turns are short: a copy that one turn
  could not read to the end is left out of later automatic turns and left to **Check my backup** from the screen.
  That changes neither what a check says nor when `checkedAt` is set.
- **One copy.** Only a file counts as a copy: a folder, or anything else, at its place counts as no copy. A link
  there is the exception: it is never looked through (see "Links"), so that copy is left unjudged and counted as
  skipped, like a read the drive refuses. Its
  length, then its SHA-256 read back whole from the drive, against the index entry. One that differs or is gone is
  looked at a second time, and only two looks that both disagree make it damaged, and only while the drive still
  answers and still holds the marker of the backup's drive. Otherwise the drive went away (unplugged, or another
  drive answers in its place): the check stops there and judges nothing. A drive that asks to be signed in again
  while it is read (a password no longer accepted, a question about its certificate, a cloud that wants a new
  sign-in) has gone away in the same sense. A read the drive refuses leaves the copy
  unjudged and counted as skipped, with no date written; it comes first again next time. A move that asks for the
  drive, or the app closing, stops the check within the file.
  - A cloud folder on a computer: a copy its sync app has made online-only is not read (that would download it
    again). It counts as right when it has the recorded size and the sync app says it is in the cloud, as Make
    room takes it; when the sync app does not say, it is skipped.
  - A cloud signed in from a phone: nothing is downloaded. The copy is right when the cloud still holds it with
    the recorded size and, where the cloud gives a SHA-256 of the stored file, the recorded hash.
- **A copy found right** gets `"checked": now` in its index entry.
- **A damaged copy** is dealt with by where its original stands:
  - **Here**: an ordinary file is at `source` now, whatever its date or content (an edited photo is still the
    family's photo, and its new version is what gets copied). When it is a file the backup copies today (as Make
    room means it: in a chosen folder and of the kinds chosen), the copy
    is put aside under `damaged_name(name, 1…9)`, the first that is free (a rename of a file, never of a folder,
    never a delete; a drive that refuses leaves it where it is), and its entry leaves the index, so the next run
    copies the file again under its own name. When the backup no longer copies it (its folder was removed, or its
    kind is no longer chosen), the
    entry gets `"damaged": now` and stays. Either way it is counted in `damaged`: nothing is lost.
  - **Gone**: nothing at `source`, in a place that is there; or the entry names no `source`; or the "copy" is the
    original itself (see "Links"). The copy stays exactly where it is, its entry gets `"damaged": now`, and it is
    counted in `lost` with the file's name (the newest three are kept in `lostNames`).
  - **Not known**: the device cannot look there just now (any error but "not found"), or the file was on a disk
    that is not connected (inside an added folder that is not there; on a Mac, under a `/Volumes` disk that is not
    mounted). The copy is skipped and comes first again next time. A copy is never called lost because its
    original could not be looked at. On Windows, `source` is also not looked at when it is a network or device path
    (`\\server\share\…`, `\\?\…`, `\\.\…`, `\??\…`) outside every folder the backup copies and every folder of
    your own: the index is a file on the drive, and looking would make Windows sign in to that server as the
    person. Only a path on a drive letter (`C:\…`), or one inside those folders, is looked at. Make room goes by
    the same rule: an entry is not one of its candidates until "a file the backup copies today" holds, and
    nothing is looked up before that.
  - A marked entry is never picked again and is no copy (`is_damaged`): if its file is still here, the next run
    copies it again (under `collision_name`, as the damaged one keeps the name).
- **After a check from the screen** that put copies aside, a backup run starts at once, as **Back up now** does.
- **What a check never does:** remove an original, delete anything on the drive, or stand in for Make room's own
  proof. Make room still reads each copy and its original itself just before it removes anything.
- The index is rewritten every 20 judged copies and at the end. One entry that cannot be looked at (a name no path
  can hold) is skipped and stops nothing. `checkedAt` is set only when a check went through everything it picked:
  one cut short is not dated, so the next run tries again. What it found is kept only while the backup still has
  the drive it checked: when another drive is chosen during a check, none of it is kept.
- **What it says** when it ends: `check_text(checked, bad, {drive}, skipped, copies)`, where `bad` is `damaged` +
  `lost` of this check and `copies` the number of `check_candidates` in the index, or -1 when the index is on the
  drive but cannot be read (not JSON, or not an object with a `files` list; an empty file too). "Every copy … was
  checked" is said only when the index holds copies and all of them were found right lately. With none, it says it
  found no copies to check; with an index it could not read, that it could not read the list of copies. Neither is
  dated (`checkedAt` stays), so the next run looks again. (Added 2026-12-17, after a security review: before, a
  missing or unreadable index read as "Every copy on {drive} was checked in the last 30 days.")
- The answer is `damaged` until the person presses **OK**. A drive that damages files is wearing out, and the
  sentence says so, because the family's next step is a new drive, not a setting.

### Room on the drive

- `runway(free, recent, {drive})`: `free` is the drive's free bytes from `family.json`, `recent` the sum of every
  row's `recent` that is known (the bytes whose own date lies in the last `RECENT_DAYS` days, so a first backup of
  ten years of photos does not look like the household's monthly rate). No line when the drive does not say how
  much room it has, or nothing was added lately.
- Under 60 days it is a caution: the family hears about a full drive two months early, not on the day.

### A reminder

- Android only in this round. When the answer has been `late`, `act` or `damaged`, `nudge_due(now, nudged, code)`
  allows one notification and `nudged` is set: at most one in `NUDGE_DAYS` days. Its title is the answer's
  headline, its text the sentence, and a tap opens the backup screen. It is taken down when the answer is no
  longer one of those three.
- It is looked at after every backup turn and at the app's daily visit, which needs no charger and no network (a
  backup that never gets its conditions is exactly the one to say something about). Both only read `backup.json`.
- Notifications are asked for once (Android 13 and later), from the backup screen when the backup is turned on,
  with the line in the wording table before the system's own question. Declined: no reminders, nothing else
  changes, and it is not asked again. A reminder is never the only place the answer shows.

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
to free their space). The third round adds `family.json`, what the last run saw on the drive:

```json
{"v":1,"driveId":"<marker id>","at":0,"free":0,
 "folders":[{"folder":"<device folder>","status":{…the status file as read, or null}}]}
```

It is only a cache for the screen: it is ignored when `driveId` is not the backup's drive, and anything in it goes
through `family_rows` before it is shown.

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
- Third round:
  - every third-round section of the vectors (`constants3` to `readme`), and the Read me's exact bytes;
  - the drive explains itself: the check writes the Read me; exactly a text an earlier version wrote is renewed
    (`README_OLD`, patched in the test); the app's text with notes added, and someone's own file, are left alone;
    a link in its place is never written through;
  - a run leaves this device's status file and reads the others: a late device, one without a status file, one
    with an oversized or unsound one, and one whose name is markup (kept as text);
  - an idle run an hour later writes nothing to the drive; a day later `lastOk` moves on;
  - the answer: off, first, safe, waiting, late (with the drive away, and on battery), and back to safe;
  - Check my backup: fresh copies are left alone; a month on they are read and dated; a helping at a time; a
    damaged copy whose original is here is put aside as "(damaged)", leaves the index and is copied again under its
    own name, an edited original too; a missing copy too; one whose original is gone stays untouched, is marked,
    named and counted once; a drive that stops answering damages nothing; one bad read is not enough; an index that
    points outside the device folder is ignored; **OK** clears the counts;
  - what the review of the Mac reference found: a drive that goes away during a check, or another drive in its
    place, makes nothing damaged and dates nothing; an original that cannot be looked at, or is on a disk that is
    not connected, leaves its copy for next time; one the app may not read is "damaged", never "lost", and then
    `cannot`; an entry marked damaged no longer counts as a copy (it is copied again, and not counted as safe); a
    busy check or Make room ends at once with the busy words; a move that asks for the drive stops a check within a
    file; a stopped check is not dated; Everyone on the drive keeps this device and at most `FAMILY_MAX - 1`
    others; an index entry no path can hold stops nothing; a check that read nothing says so; online-only copies
    are taken on the sync app's word; a file too big for FAT32 gives `cannot`, and a week of runs later the
    answer is still not late; an index entry naming a folder never makes the check rename it; another drive
    chosen during a check keeps none of its findings; an automatic check in the app says "Checking your backup";
    the 12-hour clock;
  - and what the first ports asked about the reference: a drive that wants a new sign-in during a check calls
    nothing damaged; a damaged copy of a file whose kind is no longer chosen is marked and stays, and Make room
    leaves that file alone; Bring everything back leaves out a damaged copy; `safe` is counted after the run's own
    check; that check goes by the time the copying ended; a tap on Check my backup during a check leaves that
    check's progress shown;
  - and what the security review of 2026-12-17 found: **Sign in** on a drive whose marker is another drive's, or
    missing, says "This is not {drive}", keeps the backup's drive, writes nothing there and remembers nothing; with
    the right marker it signs in and a run follows; (Windows) an index entry whose `source` is a network path
    outside the backup's folders is never looked at: its damaged copy is skipped, not called lost; a drive with
    the backup's id at another place is refused for a move and for Bring everything back ("{drive} holds your
    backup", nothing written, the backup's drive and its password kept) and taken when chosen for the backup; a
    check of an index with no copies, or one that cannot be read, says so and is not dated; Make room removes
    nothing while copies are damaged; a chosen folder the app may not open counts in `cannot` as `denied`;
  - an automatic run checks at most once a day, and **Back up now** does not check;
  - room on the drive: the line, the caution, and no line for a drive that does not say;
  - a bigger drive: the `ARK Cleanup` folder copied to another folder carries on, copying only what is new;
  - settings from before the third round read as they were;
  - the screen (each app's own UI tests): the answer and its button for each code, the list of everyone, and that
    a name from a status file is shown as text;
  - Android: a reminder is posted once for a late backup and not again within a week.
