# ARK Cleanup for Android — the native app

ARK Cleanup finds what is filling up an Android phone, says in plain words why each item is safe to
remove (or not), and removes what you pick. This folder holds the native app (Kotlin, Jetpack
Compose), built for Google Play. It does everything the web app in `../pwa-app` does, by the same
rules, plus what only a native app can: the whole storage in one go, a bin to put things back
from, a file browser, and how full the phone really is.

It never goes online. It holds Android's internet permission for one thing only, **Move to a
drive**: copying files the person picks to their own drive on the home Wi-Fi (a USB disk on the
router, a NAS) or plugged into the phone, then removing them from the phone. Every connection it
opens goes through one gate (`net/LanGuard.kt`) that refuses any address outside the home network
and ties the socket to the Wi-Fi, never mobile data. There is no account, no advertising, no
analytics, no update check and no HTTP library.

## Run it

```text
./gradlew installDebug                 # put the debug build on the connected phone or emulator
./gradlew testDebugUnitTest            # 279 tests of the core, on this computer, no phone needed (15 use the test drives, below)
./gradlew connectedDebugAndroidTest    # 11 tests that drive the real screens on a phone or emulator
./gradlew lintRelease                  # Android's own checks; a warning fails the build
python3 tools/test_results.py          # every test of the last run by name: pass, FAIL or skip
tools/release.sh                       # all of the above, then the signed bundle into dist/
tools/test_on_android.sh 26 30         # the device tests and the release walk-through on other Android versions
tools/screenshots.sh                   # a picture of every screen, light and dark
python3 tools/smoke_release.py         # walks the release build through its main screens
```

Needs the Android SDK (platform 36) and a JDK 17 or newer; Android Studio brings both. Open this
folder in Android Studio to work on it. Building and uploading a release is in `RELEASE.md`.

Android 8.0 and newer (API 26+). Built against Android 16 (API 36).

## The five parts

| Tab | What it does |
|---|---|
| **Clean** | The guided screen: a ring showing how full the phone is, one sentence, three cards (**Safe to clean** / **Easy to get back** / **Worth a look**), lists grouped by the app the files belong to, a bar that totals what you picked, and one confirmation. |
| **Clean: copies and look-alikes** | Two cards under the three: *Duplicate files* (every byte-identical group, choose the copy that stays, filter by kind or search) and *Similar photos* (retakes and bursts of one scene: a slider for how different, 1–30%, a "taken within" window, order and search; the best shot of each group always stays; removing needs a tick and goes to the bin). Fingerprints: `core/Similar.kt` (pure, the web app's `similar.js` line for line) and `data/Fingerprints.kt` (decoded small, turned upright by EXIF, remembered in `fingerprints-1.tsv`). |
| **Manage** | What takes the space, by kind of file. A file browser (open, share, rename, move, copy, new folder, remove). Find files by name, kind, size, age and place. Duplicate copies group by group, choosing which copy stays. Empty folders. The bin. Installed apps by size and by when they were last opened. |
| **Care** | Speaker clean, screen wipe, pixel check, clipboard wipe, duplicate contacts, and a device check-up with a test for each part: touch, vibration, speaker, microphone, cameras and torch, GPS, motion sensors and compass, light, Bluetooth, NFC, USB. |
| **Access** | Every kind of access ARK Cleanup can use, in one place: what it is for, where it stands, a button to ask. *Go through them* walks the open ones, one question each. |
| **Move to a drive** | From the picked bar, the remove sheet, Find files and the file browser: copy big files to a drive on the home Wi-Fi or plugged into the phone, check every byte, then remove them from the phone for good. *Moved to a drive* in Manage lists them, with **Bring back**. Below. |
| **Back up by itself** | A card under the three on the Clean tab (the same answer and button as the screen; a tap anywhere else opens it) and its own screen, in `../../move-spec/SPEC.md`'s order: the one answer and its button (Set up backup, Back up now, Sign in, OK; Sign in's check must find the backup drive's own marker at its address and never makes one, so another drive there gets "This is not {drive}" and nothing changes: SPEC.md "Signing in again proves the drive"; a drive that carries the backup drive's id at another place, such as a copy of its `ARK Cleanup` folder, is refused for a move and for Bring everything back with "{drive} holds your backup", and the backup keeps its drive and its password; while a check's damaged copies wait for OK, Make room removes nothing; Check my backup never says "Every copy … was checked" of an index that is missing or cannot be read; a chosen folder the phone will not let the app open counts as one that cannot be backed up), the switch, Where (Move to a drive's picker, check and sign-in), What (photos or everything, the folders with ticks, *Add a folder…* through Android's folder window, the WhatsApp folders when they are there), When, Back up now · Check my backup · Bring everything back, Everyone on the drive, and Make room by itself (Make room now asks once). Turning it on asks once for notifications (Android 13+); a late or stuck backup then gets one reminder a week at most. Decided in `core/BackupView.kt`, drawn by `ui/BackupScreen.kt`. |
| **Settings** (top right) | What counts as clutter (six thresholds), how things are removed (bin on or off, how long it keeps things), reminders, light or dark, hidden items, folders never to look in, clean-up history, privacy. |

## How it reaches files

| Way in | What it gives |
|---|---|
| **Storage access** (recommended) | Android 11+: the "All files access" switch in Settings. Android 8–10: the storage permission. ARK Cleanup then reads the built-in storage and any memory card as plain files: fastest, and removals can go to the bin. |
| **A folder you add** | Android's own folder picker, opened at the top of the storage. Needs no permission. ARK Cleanup can check that folder and remove from it, but a removal there is final (Android offers no way to move things out of a picked folder cheaply). |
| **Single files you pick** | Android's file picker, for when nothing else is granted. |
| **Sample files** | A pretend phone in ARK Cleanup's private storage, so anyone can see what it finds and what removing feels like first. |

There is a second build without the storage-access permission (`-PwithoutAllFiles`, or
`tools/release.sh --without-all-files`), kept ready in case Google Play refuses that permission.
On Android 11+ it offers only the last three ways in, and its screens say so.

Out of reach for every app, ARK Cleanup included: `Android/data` and `Android/obb`, where other apps
keep their private files. ARK Cleanup never walks into them. For those, the Clean tab ends with **More
ways to free space**: Android's own "clear app caches" dialog, the Apps list, and the few taps in
Google Photos or WhatsApp that do the rest.

## Move to a drive

The same feature, wording and journal format as the Mac and Windows apps: `../../move-spec/SPEC.md` is
the contract and `../../NETWORK-STORAGE.md` ("Android") the plan. In short:

* **Where to:** only a drive on the home network (SMB 2/3 through smbj, or FTP/FTPS through Apache
  Commons Net) or a drive plugged into the phone (USB, or a memory card). Internet servers are never a
  destination: `net/LanGuard.kt` refuses any address outside 10/8, 172.16/12, 192.168/16, 169.254/16,
  127/8, fe80::/10, fc00::/7 and ::1, reads typed numbers with its own strict parser, resolves names
  through the Wi-Fi's DNS and requires every answer to pass, checks before connecting, and binds each
  socket to the Wi-Fi network. A server that offers only SMB1 gets the SMB1 message and an FTP try.
* **Finding:** only when the person taps *Find my drive*: the router (the Wi-Fi's gateway) on ports
  445 and 21, then mDNS `_smb._tcp` / `_ftp._tcp` for 3 s through Android's NsdManager. Never a sweep.
  The router's shares are listed over DCE/RPC (dcerpc); if a router will not list them, the person
  types the name.
* **Choosing the folder (FTP):** after signing in to an FTP server it does not know yet, the person
  chooses the folder (**Choose a folder on {drive}**: Up one folder, New folder, Use this folder), starting
  at the folder typed in the address, else where the server put them. Nothing is written while they look
  around; Use this folder makes `ARK Cleanup` there (or finds it) before the check, and a router top that
  refuses it keeps them on the screen. The folder is part of the remembered drive, so a remembered FTP
  drive goes straight to the check. The app never picks or makes a folder by itself.
* **Moving:** 4 MiB chunks, each and the whole file checked with SHA-256, read back from the drive and
  compared before anything is removed; the phone's copy is then **removed for good, never binned**,
  and Android's media index told. A journal (`files/moves/<id>.json`) lets a cut-off move carry on
  from the last checked chunk (`REST` on FTP). Battery under 15% (not charging) or a hot phone pauses
  it. Passwords, only when asked to, are kept in a file encrypted with an Android Keystore AES-GCM key.
* **Screen off:** Android 14+ runs the move as a *user-initiated data transfer* job, with its own
  notification. Android 8–13 run it while ARK Cleanup is open and then in resumable WorkManager steps
  of 9 minutes, constrained to an unmetered Wi-Fi; there is no foreground service on any version.
  A move to a drive plugged into the phone always runs that second way (the job needs a network).
* **Permissions it added:** `INTERNET`, `RUN_USER_INITIATED_JOBS`, `ACCESS_WIFI_STATE` (Android 8–11
  only, for signal and link speed). Not location, not `NEARBY_WIFI_DEVICES`, not a foreground service.
  `ACCESS_LOCAL_NETWORK` comes with the update that targets API 37 (TODO in the manifest).
* **Tests:** `MoveVectorsTest` (the shared vectors in `src/test/resources/move-vectors.json`, made
  from `../../move-spec/`), `MoverTest` (the engine on a folder: resume, repair, a changed file, full,
  battery, a password that stops working, quit and Stop), `LanGuardTest` (every refusal, and a fake FTP
  server proving the plain-FTP fallback and the ignored PASV address), `FtpFolderTest` (Choose a folder
  against a fake server: MLSD, MLSD refused, a sign-in folder of its own, UTF-8 names), and `TestDriveTest`:
  real moves, cut and resumed, and Choose a folder (list, Up, New folder, Use this folder, a read-only
  folder), against the test drives of `../../move-spec/test-drive/` (SMB 127.0.0.1:1445, an SMB1
  server on 1446, FTP 2121). Each run writes to its own `android-<random>` folder and cleans up; with the
  drives down those tests are skipped, not failed.
* **Licences** of the libraries it brought (Apache-2.0, BSD-3-Clause, MIT) are shown in About ›
  *Show the licences* (`res/raw/third_party_notices.txt`).

## The same rules as the web app, and a test that keeps it so

The catalogue (what is clutter, which card it lands on, the words shown) and the six scan phases
are a line-for-line port of `../pwa-app/app/js/rules.js` and `scanner.js`:

```text
app/src/main/java/co/immanuel/arkcleanup/core/    no Android classes in here, so it runs in plain unit tests
  Rules.kt      categories, tiers, plain words, classify rules, owner names
  Scanner.kt    open, walk, measure, classify, duplicates, finalize
  Similar.kt    similar photos: perceptual hash, difference, groups, which photos take part
  Hasher.kt     content fingerprints (the same construction, so the same fingerprint in both apps)
  Remover.kt    guarded removal, CSV, checklist
  Bin.kt        the bin: move, restore, purge, repair
  Format.kt, Contacts.kt, Care.kt, Sample.kt, Fs.kt
```

`tools/make_parity_vectors.mjs` runs the web app's JavaScript on 56,760 file names, 3,080 folder
names and seven whole scans and writes the answers to `app/src/test/resources/parity.json`.
`ParityTest.kt` feeds the same inputs to the Kotlin code and expects the same answers, down to the
wording of each reason and the fingerprint of each duplicate group. Change a rule in one app and
the test fails until the other follows:

```text
node tools/make_parity_vectors.mjs     # after changing pwa-app/app/js/{rules,scanner,hash,actions,care,sample,format}.js
./gradlew testDebugUnitTest
```

A new kind of clutter is one entry in `PLAIN` plus one line in `classifyDir` or `classifyFile`,
in `rules.js` and in `Rules.kt`.

## Guards on removing

* Only things a check or a folder listing produced can be removed, through the folder they were
  read from.
* A file whose size or date changed since it was looked at is left alone.
* A duplicate ARK Cleanup suggested is only removed while another copy is verified to remain. Select a
  whole group and the best copy is kept and reported. (A file you pick by hand in the file
  browser is yours to remove, last copy or not.)
* One file reached through two places on the list is never treated as its own duplicate.
* A group of similar photos keeps one photo whatever is selected: the screen refuses to tick the
  last one, and the remover is handed the groups (best shot first) and keeps it if they all arrive.
* Anything from **Worth a look** needs a tick ("I have looked at them") before the button works.
* An empty folder is checked again, at any depth, before it goes.
* Never offered: `.nomedia`, `msgstore.db.crypt*` (the backup a restore reads), everything else in
  WhatsApp's `Databases` and `Backups`, a download younger than a day, any empty file.
* **Give me a checklist instead** removes nothing and hands over the list.

## The bin

What you remove is moved (a rename: instant, no extra space) to a hidden folder of ARK Cleanup's on
the same storage volume, `Android/media/<package>/.bin`, with a `.nomedia` marker so binned photos
stay out of the gallery. It can be put back exactly where it was, or as "name (2)" if something
has taken its name since. After 30 days (7 to 60, in Settings) the daily background visit deletes
it for good. Plain scraps from the green card skip the bin unless Settings says otherwise.
Uninstalling ARK Cleanup removes the bin with it. If ARK Cleanup's own list of the bin is ever lost, the
next start rebuilds it from what is in the folder.

## Layout

```text
app/src/main/AndroidManifest.xml            permissions (each one explained there; tools/permissions.txt is the exact list), the one activity, the file provider, the move job
app/src/main/java/co/immanuel/arkcleanup/
  core/                                     the rules, scanner, remover and bin (see above)
  core/MoveCore.kt, Mover.kt, Dest.kt       Move to a drive: the shared contract (move-spec/), the engine, a USB drive as a destination
  core/Backup.kt, OwnFolders.kt             Back up by itself, Make room, Bring everything back; folders of your own;
                                            the third round: the one answer, Everyone on the drive, Check my backup, the reminder rule
  core/BackupView.kt                        what the backup screen and its card show and what each tap does (BackupDesk),
                                            what WorkManager waits for (BackupPlan), the reminder (BackupReminder)
  net/                                      every network connection: LanGuard, SmbDest (smbj, dcerpc), FtpDest (Commons Net)
  data/Discovery.kt, Drives.kt, MoveRunner.kt   Find my drive, Wi-Fi/battery/heat, Keystore passwords, the move job and steps
  ui/MoveSheet.kt                           the Move to a drive sheet, the guide video, Moved to a drive; the same picker
                                            for the backup's drive and for Bring everything back (its list and its run)
  ui/BackupScreen.kt                        the Back up by itself screen, its folder sheet and questions, its card on the Clean tab
  data/Storage.kt                           volumes, storage access, folders from Android's picker
  data/Prefs.kt                             settings and the lists a person builds up
  data/Apps.kt, Thumbs.kt, Device.kt, Audio.kt
  data/Notify.kt                            notifications and the once-a-day background visit
  ui/AppState.kt                            places, the running check, selection, removal, undo
  ui/MainActivity.kt                        the frame, the tabs, Android's pickers and settings pages
  ui/CleanScreen.kt, TierScreen.kt, RemoveSheet.kt
  ui/ManageScreen.kt, ManageTools.kt, BrowserScreen.kt, AppsScreen.kt
  ui/CareScreen.kt, CareTests.kt, Stage.kt
  ui/AccessScreen.kt, SettingsScreen.kt
  ui/Theme.kt, Widgets.kt                   ARK Harbour colours (palettes generated by ../../brand/make_brand.py) and the shared pieces
  ui/Icons.kt                               GENERATED from the web app's icons: node tools/make_icons.mjs
app/src/test/                               ParityTest (against the web app), CoreTest (bin, guards, index), MoveVectorsTest,
                                            MoverTest, LanGuardTest, TestDriveTest (Move to a drive), BackupTest, BackupFamilyTest,
                                            CloudTest (Back up by itself), BackupScreenTest (its screen, without a screen)
app/src/androidTest/                        FlowTest (the real screens), Screenshots
tools/                                      generators, the release script, the other-Android-versions runner
store/                                      what the Play Store page and Play Console need
```

Screen text is in the Kotlin sources, in English, as the web app's is in its JavaScript.

## What has and has not been proven

Proven by the tests here:

* **The rules and the scan**, against the web app's own answers (see above), and the bin, every
  removal guard, the file index and folder sizes, on a temp directory.
* **The whole flow on eleven emulators**, one for every Android version the app accepts: Android
  16, 15, 14, 13, 12L, 12 and 11 (API 36 down to 30, with the "All files access" switch), and
  Android 10, 9, 8.1 and 8.0 (API 29 down to 26, with the older storage permission), for the
  normal build and for the build without "All files access" (`RELEASE.md` has the one exception). On each:
  first open, the sample, "Clean all", bin and undo
  (surviving a screen rotation), the tick for "Worth a look", checklist, hiding an item, duplicates,
  find, the file browser, the bin screen, every hardware test opening and closing, and a check of
  real shared storage with storage access switched on: found, binned into
  `Android/media/…/.bin`, restored; and a folder chosen in **Android's real folder picker**
  (driven by the test), checked and removed from through Android's document access, with the
  sheet saying that such a removal is final.
* **The release build** (shrunk by R8, signed with the upload key): `tools/smoke_release.py`
  walked it through the main screens on all eleven Android versions; its native library is 16 KB-page
  aligned; its permission list then had no INTERNET (it now matches `tools/permissions.txt`). An APK made from the bundle itself
  (`./gradlew :app:packageReleaseUniversalApk`, the conversion Google Play does) was installed and
  walked the same way.

* **Duplicate files and Similar photos** (added 2026-11-12): the fingerprint and the grouping
  against the web app's own answers, bit for bit; the turn-upright step for all eight EXIF
  orientations; the look-alike guard in the remover; and both screens driven end to end on the
  Android 16 emulator (sample burst and retake found at 10%, the best shot refused as a pick,
  removal to the bin, the slider regrouping). Not yet run on the other ten Android versions or
  through the release build, and not yet timed on a phone with thousands of photos.

* **Move to a drive** (added 2026-12-03): the engine, the guard and both network destinations on this
  computer's JVM, against real SMB and FTP servers (`TestDriveTest`): SMB 2/3 and FTPS moves cut off
  and resumed, the SMB1 refusal, share listing, a full drive, a wrong password, a changed FTPS
  certificate; and Choose a folder on FTP (added 2026-12-04) against vsftpd and a fake MLSD server, below
  the screen. **Not yet run on any emulator or phone**: not the screens (Choose a folder included), not the job on Android 14+,
  not the WorkManager steps on 8–13, not Wi-Fi binding, mDNS, the Keystore or a real router; and the
  release build has not been walked with it (`FlowTest` and `tools/smoke_release.py` now check the
  permission list exactly, but have not run since).
* **Folders of your own** for Back up by itself (added 2026-12-05): any folder on the phone or a memory
  card added to the backup, with the folder on the drive its files go to (`core/OwnFolders.kt`,
  `Backup.addFolder` / `retarget` / `removeFolder`). Tested on this computer's JVM (`BackupTest`,
  `BackupScreenTest`). The screen asks for the folder through Android's folder window, which has not been
  opened for it on any emulator or phone.
* **A backup a family can live with** (the third round of `../../move-spec/SPEC.md`, added 2026-12-15), the
  rules and the engine only: the rules in `core/MoveCore.kt` against the shared vectors (`MoveVectorsTest`),
  and in `core/Backup.kt` the one plain answer, this phone's status file and Everyone on the drive, room on the
  drive, *Read me first.txt*, Check my backup (by itself after a run, and from the screen with
  `Backup.startCheck`), OK on the damaged notice (`Backup.acknowledge`) and the reminder rule
  (`Backup.reminderDue`). `Backup.status()` gives the screen all of it in one object. Tested on this
  computer's JVM against a folder and against fake OneDrive and Dropbox servers (`BackupFamilyTest`,
  `CloudTest`): a damaged copy is put aside and copied again, an original is never removed, a link on the
  drive is never read or written through, and a status file or an index from the drive decides nothing. A
  cloud is asked what it holds and nothing is downloaded, so where it gives no SHA-256 of the stored file
  (Dropbox, and OneDrive where it gives only quickXorHash) only the size is compared. **Not yet run on any
  emulator or phone.**
* **The Back up by itself screen and its card** (added 2026-12-16): every tap goes through `BackupDesk`
  (`core/BackupView.kt`), which `BackupScreenTest` drives against the engine and a folder as the drive: set up in
  one choice, the switch (off stops the schedule at once), at least one folder ticked, a folder of your own added,
  renamed and removed, its refusals, the WhatsApp offer, the When switches and what WorkManager then waits for, the
  answer and its button for every code (on the card too), a tap on Check my backup during a check, Make room now
  and its one question, Everyone on the drive with a name from the drive shown as plain text, the reminder (once,
  not again within a week, taken down when no longer needed) and the one question about notifications. **Never
  drawn**: no emulator or phone has shown the screen, the card, the folder sheet, the questions, the reminder or
  Bring everything back's list in the Move to a drive sheet, and `FlowTest` does not visit them. Make room now and
  Bring everything back run in ARK Cleanup's own process, with no job behind them: leaving the app while they
  work may stop them part way (each is safe to start again).
* **The review of the Mac reference** (2026-12-16, vectors version 3), rules and engine: a file that cannot be
  backed up for a reason of its own (over 4 GB for FAT32, not allowed to be read) is said (`cannot`) and does not
  make the backup late; a copy marked damaged counts nowhere (safe, status file, Make room, Bring everything back);
  a check reads the marker again before it calls anything damaged, skips an original it cannot tell, keeps its
  findings only while the backup still has that drive and is dated only when complete; the Read me is renewed only
  when it is exactly an older text of the app's; a name no path can hold stops nothing. Mirrors of the Mac's tests
  are in `BackupFamilyTest` and `CloudTest`. Android keeps `checkLater` (not in SPEC.md) because its turns are
  short: it changes neither what a check says nor when it is dated.

Running on Android 8.0 is what found a crash no other check had: the GPS test's listener lacked
three methods that only became optional in Android 11. It is fixed, and it is the reason the
oldest supported Android is worth an emulator run before a release.

**Not yet proven on a physical phone.** The emulator has a few megabytes of files and emulated
hardware. Things to watch on the first real run:

* how long a check takes on a phone with tens of thousands of photos (the walk is one thread);
* a memory card or USB drive: the code handles more than one volume, but no test had one;
* the hardware tests against real parts: the tone test's "heard / not heard" verdict, the torch,
  NFC with a real tag;
* phones whose makers changed Android's storage settings screens (the "All files access" switch
  is opened three different ways, in order, for that reason).

`tools/test_on_android.sh 26 27 28 29 30 31 32 33 34 35` repeats the ten older versions, about
four minutes each, on a Mac that is awake and on mains power; Android 16 is the emulator Android
Studio set up.
