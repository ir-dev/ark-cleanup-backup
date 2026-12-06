# Play Console: the forms, answered

What to enter under **Policy › App content** and during the first upload. The answers follow from
how the app is built; the form names and wording are Google's and change now and then, so read
each form as it is on the day (this was written on 2026-11-11 from the policies as I know them up
to mid-2026).

## Facts the answers rest on

| | |
|---|---|
| Package | `co.immanuel.arkcleanup` |
| Target / minimum Android | API 36 (Android 16) / API 26 (Android 8.0) |
| Internet permission | **yes, since Move to a drive** (2026-12-03): used only to copy files the person picks to their own drive on the home Wi-Fi (SMB or FTP). Every connection is refused unless the address is on the home network (`net/LanGuard.kt`) and goes over Wi-Fi only. Nothing is ever sent to the developer or anyone else |
| Ads, analytics, crash reporting, sign-in | none |
| Code libraries | Kotlin and Android Jetpack (Compose, Activity, Lifecycle, WorkManager, Core); for Move to a drive: smbj, dcerpc, Apache Commons Net, Bouncy Castle (cryptography for SMB 3), with mbassador, SLF4J (no logger bundled), Guava and Commons Lang under them. None of them is an SDK that sends data anywhere by itself |
| Native code | one small library from Jetpack Compose (`libandroidx.graphics.path.so`), aligned for 16 KB pages |
| Cloud backup / device transfer | switched off for all app data |

## Permissions in the release build

`aapt2 dump permissions app-release.apk` prints exactly these.

| Permission | Used for | Asked when |
|---|---|---|
| `INTERNET` | Move to a drive: copying the files the person picks to their own drive on the home Wi-Fi, and Find my drive (the router on two ports, then mDNS for 3 s). Only home-network addresses, only over Wi-Fi | Never asked (granted at install); used only after the person taps **Move to a drive** |
| `RUN_USER_INITIATED_JOBS` | A move the person started carries on with the screen off, as Android 14+'s *user-initiated data transfer* job, with its own notification | Never asked (granted at install) |
| `ACCESS_WIFI_STATE` (up to Android 11 only) | Signal strength and link speed for the move's time estimate and "what's slowing this down". Never the Wi-Fi's name | Never asked |
| `MANAGE_EXTERNAL_STORAGE` | Checking the whole storage, the file browser, the bin (Android 11+) | The person taps **Allow storage access** |
| `READ_` / `WRITE_EXTERNAL_STORAGE` (up to Android 10 only) | The same, on Android 8–10 | The same button |
| `PACKAGE_USAGE_STATS` | Sizes and "last opened" in the Apps list | The person taps **Allow usage access** on the Apps screen |
| `REQUEST_DELETE_PACKAGES` | Opening Android's own uninstall dialog from the Apps list | Never asked; Android shows its dialog |
| `POST_NOTIFICATIONS` | "A check finished", clean-up reminder, "nearly full" | From the Access tab |
| `RECORD_AUDIO` | The speaker-and-microphone test; nothing is recorded | The person taps **Test** on Microphone |
| `CAMERA` | Live preview and torch in the camera test; nothing is captured | **Test** on Cameras |
| `ACCESS_FINE_` / `COARSE_LOCATION` | One position fix in the GPS test, shown on screen | **Test** on Location |
| `READ_CONTACTS` | Finding contacts saved twice; read-only, nothing kept | **Check my contacts** |
| `BLUETOOTH_SCAN` (`neverForLocation`) | Counting nearby devices in the Bluetooth test (Android 12+) | **Test** on Bluetooth |
| `BLUETOOTH` (up to Android 11 only) | Reading whether the radio is on | Never asked |
| `NFC`, `VIBRATE`, `USE_BIOMETRIC`, `ACCESS_NETWORK_STATE` | NFC test, vibration, "is a fingerprint sensor set up", "Wi-Fi or mobile data" in the check-up | Never asked (Android grants these at install) |
| `WAKE_LOCK`, `RECEIVE_BOOT_COMPLETED` | Added by WorkManager for the once-a-day background visit (empties old things from the bin, decides whether a reminder is due) | Never asked |

Not in the build: `QUERY_ALL_PACKAGES`, `READ_MEDIA_IMAGES` / `VIDEO`, any background location,
any foreground service or foreground-service type, `NEARBY_WIFI_DEVICES`, `CHANGE_WIFI_MULTICAST_STATE`,
exact alarms, accessibility services, SMS or call-log access. So the forms for those do not apply.
`tools/permissions.txt` is the exact list; `tools/release.sh` stops on any difference.

**User-initiated data transfer jobs:** no Play Console declaration was asked for them as of mid-2026 (the
foreground-service declaration does not apply: the app has no foreground service). Check
**App content** on the day; if a declaration appears, the answer is: "The user picks files and a drive
on their home network and taps Move; the job copies them there, checks every byte, and shows its own
notification with Pause and Stop."

**Later (target API 37, Android 17):** `ACCESS_LOCAL_NETWORK` ("Nearby devices") is added in that
update, asked for the first time the person taps Find my drive.

## All files access (the one that needs a written case)

Play Console shows this form when the bundle contains `MANAGE_EXTERNAL_STORAGE`.

**Core functionality:** File management. (ARK Cleanup is a storage cleaner with a file manager; both
need it.)

The form now asks two separate questions (seen 2026-11-13). Paste these (each under 500 characters). Lead
with the file manager: Play's list of permitted uses has file managers but no storage cleaners.

**"Describe 1 feature in your app that requires a permitted use of the All files access permission"** (486):

```text
File manager. Manage > Browse shows all of shared storage (internal storage and SD card) folder by folder, with sizes. The user can open, share, rename, move, copy and delete files of any type and create folders anywhere, e.g. move a PDF from Download to Documents. Deleted files go to the app's bin and can be restored to their original path for 30 days. The clean-up check uses the same access to find unfinished downloads, old installers and duplicate files the user can then remove.
```

**"Explain why your app can't make use of more privacy friendly best practices, such as the Storage
Access Framework, or the Media Store API"** (463; speed is not an accepted reason, so none is given):

```text
SAF: on Android 11+ the folder picker cannot grant the storage root, the SD card root or the Download folder, so a file manager could never show the whole storage or work in Download, where most user files are. MediaStore only exposes other apps' photos, video and audio: PDFs, APKs, archives and files in hidden folders are missing, and it cannot rename, move or delete other apps' non-media files. The bin must move any file out and back to its original folder.
```

**Longer version**, from the older single-box form (for an appeal or a reply to a reviewer):

```text
ARK Cleanup is a storage cleaner and file manager. Its core features need broad access to shared storage:

1. Finding clutter. ARK Cleanup walks every folder on shared storage and classifies files by fixed rules: gallery thumbnail caches (.thumbnails), leftovers of unfinished downloads, files already in Android's bin (.trashed-*), APK installers, archives, old chat backups, byte-identical duplicates across folders, large and old files. Most of these are not media and many are hidden files, so MediaStore does not list them.

2. File management. A file browser over the whole storage with open, share, rename, move, copy, new folder and remove; folder sizes; search by name, kind, size and age; empty-folder detection.

3. A bin. Removed files are moved (renamed) into the app's own folder on the same volume so they can be restored to their original path for 30 days. That needs write access to the original locations.

Why the alternatives are not enough: the Storage Access Framework cannot grant the storage root or the Download folder, needs one grant per folder, and cannot move a file out of a granted folder into the bin. MediaStore covers media only and hides non-media and dot-files. ARK Cleanup does offer a folder-picker mode for people who decline this permission, with reduced function (no bin, no whole-storage check).

The permission is requested only after the user taps "Allow storage access" on a screen that explains it. The same access lets the user move big files they pick to their own drive on their home network (a USB disk on the router, a NAS) and remove them from the phone after every byte is checked. No file data ever goes to us or to anyone else, and no other network address can be reached.
```

**Video.** The form asks for a link to a short video that shows the permission in use, with
captions or a voice-over where the screen alone does not explain it.
`store/video/ark-cleanup-all-files-access-1080p.mp4` is that video (2:00, 1920×1080, captions
burned in, no sound). It was recorded on 2026-11-13 from the 1.0.0 release APK on an Android 16
emulator with synthetic files. Upload it to YouTube as **Unlisted** (not Private: the reviewer
must be able to open it) and paste the link. It opens with a title card, then one captioned step
each:

1. The first screen explains the request. **Allow storage access** opens Android's own
   All files access page, and the switch is turned on.
2. **Start checking** walks the whole storage and fills the three cards.
3. **Easy to get back**: an old installer and a downloaded archive (its reason on screen) go to
   the bin.
4. **Manage › Browse Internal storage**: a PDF moves from Download to Documents, and a scanned
   letter is renamed.
5. **Manage › Bin**: **Put back** returns the archive to Download, with its original name and date.

It ends with a summary of why the Storage Access Framework and MediaStore are not enough. Record
it again if any of those screens changes before review.

**If Google says no:** upload the second build instead,
`dist/<version>-<code>-without-all-files/…aab` (`tools/release.sh --without-all-files`). It does
not contain this permission, so this form no longer appears; the rest of this page applies
unchanged. `RELEASE.md`, "What a reviewer will look at first", says what that build can and
cannot do.

## Data safety

**Undecided since Move to a drive (2026-12-03): Immanuel settles it with Google Play** (Play Console
help, or the policy support form, describing the feature exactly as below). Until Move to a drive, the
answer was "No" for everything; everything else the app reads still never leaves the phone.

The fact both readings start from: when the person picks files and a drive and taps Move, ARK Cleanup
copies those files from the phone to **that person's own drive on their home network** (or one
plugged into the phone), over SMB or FTP, encrypted when the drive offers it (SMB 3, FTPS) and in the
clear when it does not (older SMB 2, plain FTP, with a note on screen first). Nothing goes to the
developer, to Google or to any other party, and no server outside the home network can be reached.

**Reading A: "No data collected"** (the reading file managers that copy to a NAS or USB stick use)

| Question | Answer |
|---|---|
| Does your app collect or share any of the required user data types? | **No** |
| Is all of the user data collected by your app encrypted in transit? | Not asked after "No" |
| Do you provide a way for users to request that their data is deleted? | Not asked after "No" |

Why it can hold: Google's form is about data *the developer or third parties* obtain. The files go
from one device of the person's to another device of the person's, at their request, and the
developer has no way to see them; that is the same as copying to an SD card. The store page shows
"No data collected" and "No data shared with third parties".

**Reading B: "Files and docs collected, for app functionality"** (the cautious reading: Google's help
defines collection as "transmitting data from your app off a user's device")

| Question | Answer |
|---|---|
| Does your app collect or share any of the required user data types? | **Yes** |
| Data types | **Photos and videos** (photos, videos), **Audio files**, **Files and docs**: whichever the person moves |
| Collected or shared? | Collected only; **not shared** (it goes to the person's own drive, not to a third party) |
| Processed ephemerally? | No (the copy stays on their drive) |
| Required or optional? | **Optional**: users choose whether to move anything |
| Purpose | **App functionality** |
| Is all of the user data collected by your app encrypted in transit? | **No**: a drive that offers only plain FTP or unencrypted SMB 2 gets the files in the clear (the app says so first) |
| Do you provide a way for users to request that their data is deleted? | **Yes**: the moved files are on the person's own drive; Bring back returns them, and they can delete them there at any time; the app keeps only the list of what was moved, which uninstalling removes |

What changes with B: the store page shows "Data collected: Photos and videos, Audio, Files and docs"
and "Data isn't encrypted in transit". Accurate, but likely to put people off for a feature that sends
nothing to anyone else.

Either way: no other data type changes (contacts, location, app list, device data stay on the phone
and are read only for what the screen shows), and the privacy policy must describe Move to a drive
the same way (see `../../pwa-app/app/privacy.html`).

## The other App content forms

| Form | Answer |
|---|---|
| Privacy policy | `https://ark-cleanup-android.immanuel.co/privacy.html` (must be live before review) |
| App access | All functionality is available without special access. No sign-in. |
| Ads | No, the app does not contain ads. |
| Content rating | Category **Utility, productivity, communication or other**; every content question "No". Expect the lowest rating everywhere. |
| Target audience | 13 and over (13–15, 16–17, 18+). It is not built for children; choosing an age under 13 brings the Families rules with it. |
| News app | No |
| Health apps | None of the health features |
| Financial features | None |
| Government app | No |
| Advertising ID | The app does not use an advertising ID. |

## Before production: the testing requirement

If your developer account is a personal one created after 13 November 2023, Google asks for a
closed test first (a number of testers opted in for 14 days running; it was 12 testers when I last
saw the rule) before it unlocks production. Upload the first bundle to **Closed testing**, add
the testers by email, and apply for production when the console says the condition is met.
Organisation accounts skip this.

## A check on your own phone first

The automated tests ran on emulators (every Android version from 8.0 to 16). Before sending the build for
review, put the release APK on a real phone and spend ten minutes with real files:

```text
python3 tools/smoke_release.py        # installs the release APK on the phone and walks through it
```

(it removes any copy of ARK Cleanup already on that phone first, its bin included), then allow storage
access, run a real check, send a few things to the bin and put one back.
`README.md` lists what has not been seen on real hardware yet.
