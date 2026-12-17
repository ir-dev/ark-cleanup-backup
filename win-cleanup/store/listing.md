# Microsoft Store listing

Paste into Partner Center › your app › Store listings › English. Limits: description 10,000 characters, short
description 1,000 (shown on Windows 11's product page header), features 20 × 200, keywords 7 × 40.

## Product name (reserve it first)

```text
ARK Cleanup & Backup
```

It must match `<DisplayName>` in `packaging/msix/AppxManifest.xml` character for character. Reserve `ARK Cleanup` for the
same app too (Product management › Manage app names), so nobody else can list under the short name. If the main name is
taken, try `ARK Cleanup and Backup`.

**This name needs the backup.** Store policy 10.1 wants the name to match what the app does, so a build submitted under
it must have the Back up by itself screen (`../README.md` › Back up by itself), and this listing must describe it: the
BACK UP BY ITSELF section of the description and its feature line, both saying that this edition backs up while the
app is open (the Store edition keeps no scheduled task). Both are below; keep them in step with the screen. A
reservation lapses if nothing is submitted within three months.

## Short description

```text
Find what fills your PC, see in plain words why each item can go, and remove only what you pick, or move it to your own drive. Back up your photos and videos to that drive by itself, every copy checked. No internet needed.
```

## Description

```text
ARK Cleanup finds what is filling up your PC, says in plain words why each item is safe to remove (or not), and removes only what you pick. Nothing is guessed and nothing goes to the internet: ARK Cleanup has no account, shows no ads and sends no usage data. Files leave your PC only when you move them, or back them up, to a drive of your own.

THREE CARDS, NOT A HUNDRED SETTINGS
• Safe to clean: temporary files and caches your apps and browsers rebuild on their own, graphics caches, crash reports, old update leftovers, the Recycle Bin. One button cleans the whole card.
• Easy to get back: installers you already used, developer packages and build output, duplicate copies, leftovers from removed apps, files already in OneDrive (made "online-only" instead of deleted).
• Worth a look: big videos, virtual machines, AI models, old phone backups and forgotten downloads. Only you can judge these, so nothing is ever selected for you.

Every item says what it is, which app or project it belongs to, the facts behind the suggestion ("not changed for 214 days", "the same bytes as a file in Videos, which stays"), and what happens after it goes.

SAFE BY DESIGN
• Caches are emptied, not deleted folder and all; everything else goes to the Recycle Bin unless you choose otherwise.
• A file that changed since the scan is left alone. A duplicate is only removed while the other copy is still there.
• Links and junctions are never followed, so a removal can never reach outside the folder it was meant for.
• Files in use are skipped, never forced, and ARK Cleanup tells you which app holds them.
• Passwords, history, cookies, mailboxes, keys and Windows' own system folders are never touched.
• Every removal is written to a log on your PC.

MOVE TO YOUR OWN DRIVE
Keep big files without keeping them on your PC: move them to a USB disk, a disk plugged into your router or a NAS at home, a cloud folder such as OneDrive or Dropbox, or an FTP server whose address you type. Each file is copied, checked, and only then removed from your PC. A move waits if the drive drops out and carries on by itself, and Bring back copies any file home again. ARK Cleanup never looks beyond your home network by itself: it reaches a server elsewhere only at an address you type.

BACK UP BY ITSELF
Choose a drive once, and ARK Cleanup keeps your photos and videos copied there by itself (or everything in the folders you tick, and any folder you add). Every copy is read back and checked before it counts as safe, and the screen opens with one plain answer: "Everything is safe", or what needs you, with the one button that fixes it. Check my backup reads copies back again whenever you like and says what it found.
One drive serves the whole family: each phone and computer that runs ARK Cleanup gets its own folder on it, and the screen shows when each of them was last backed up.
Make room by itself, if you turn it on, removes from your PC only what is already safe on the drive, after reading its copy again. Bring everything back puts the files back where they were, on this PC or a new one.
This edition backs up while ARK Cleanup is open: keep it open, or click Back up now.

WINDOWS ITSELF
ARK Cleanup shows what Windows keeps after updates and upgrades (update files, the previous version of Windows, error reports, the update sharing cache) and opens the matching page in Windows Settings, which removes them the way Windows does.

APPS AND GAMES
See the large apps Windows has no record of you opening in months, and games you have not played in a long time, with each app's own uninstaller one click away. Turn off apps that start with Windows, the same way Task Manager does.

INSIGHTS
How full each drive is, what kinds of files take the space, the biggest folders, tools that clean their own data best (Docker, WSL, Outlook's offline copy), and a clear list of what ARK Cleanup deliberately leaves alone and why.

TRY IT ON A SAMPLE PC FIRST
A built-in sample PC shows what ARK Cleanup finds and what cleaning feels like, without touching anything of yours.
```

## Features (one per line)

```text
Three plain-language cards: Safe to clean, Easy to get back, Worth a look
Facts behind every suggestion, grouped by the app or project it belongs to
Caches emptied, everything else to the Recycle Bin by default
Never follows links, never forces files in use, never touches passwords or system folders
Windows Update leftovers, previous Windows and error reports via Windows Settings
Apps and games not used in months, with their own uninstallers
Startup apps switched off the Task Manager way
Move big files to your own USB disk, router drive or NAS, checked before removal
Back up by itself: one drive for the family, every copy checked, one plain answer, Check my backup (backs up while the app is open)
No internet, no account, no ads, no data collection
A built-in sample PC to try it safely
Every removal logged on your PC
```

## Keywords

```text
disk cleanup
free up space
storage cleaner
cache cleaner
temporary files
duplicate files
low disk space
```

## Category

Utilities & tools › File managers (alternatively Utilities & tools › Backup & manage).

## Screenshots

`store/screenshots/*.png`, 1920 × 1080, made by the UI tests from the sample PC:

```text
ARK_CLEANUP_SHOTS=$PWD/.shots dotnet test --project tests/ArkCleanup.App.Tests
cp .shots/store/*.png store/screenshots/
```

Order and captions: 1 "Three cards, one sentence", 2 "Every item explained", 3 "Windows itself",
4 "Apps you no longer use", 5 "Where the space goes", 6 "Dark mode".

## Privacy policy URL

https://ark-cleanup-android.immanuel.co/privacy.html#windows

One policy covers every ARK Cleanup app. It is `../android-cleanup/pwa-app/app/privacy.html`, served with the Android web
app; this is its Windows section, and the address the app's About section opens. It must be live before submitting.

## Support contact

https://immanuel.co
