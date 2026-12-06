# Releasing ARK Cleanup on Google Play

Every command here was run on 2026-11-11 and 12 with the tools in this folder. What is not in here
because it cannot be done from this folder: anything inside Play Console, and putting the privacy
page on the web host.

**Where things stand (2026-11-12, 09:20).** Version 1.0.0 (code 1) was built that morning, signed
with the upload key below, and kept in `dist/`:

| Kept | Built | What it is |
|---|---|---|
| `dist/1.0.0-1/ark-cleanup-1.0.0.aab` | 08:11 | the app as designed, with "All files access": the upload |
| `dist/1.0.0-1-without-all-files/ark-cleanup-1.0.0-without-all-files.aab` | 08:18 | the same app without that permission, in case Google refuses it |

Both passed lint, the unit tests, the device tests and the release walk-through on Android 16,
and the device tests and walk-through on Android 8.0, 8.1, 9, 10, 11, 12, 12L, 13 and 14. On
Android 15 the first passed both; the second passed its walk-through, and its device tests passed
there on the code one small fix earlier (its last run was cut short, see below).

**These two files are a snapshot.** From 08:50 that day the source was being changed again (a
"similar photos" feature, in both apps), so what is in this folder is newer than what is in
`dist/`. A bundle to upload has to be built from the source as it finally is: `tools/release.sh`,
then `tools/test_on_android.sh` for the older versions. The app has not been on a physical phone,
and `https://ark-cleanup-android.immanuel.co/privacy.html` answered 404 that day (the
`pwa-app/app/` folder with the page in it had not been copied to the host yet).

**Since then (2026-12-03): Move to a drive.** The app now holds `INTERNET`, `RUN_USER_INITIATED_JOBS`
and `ACCESS_WIFI_STATE` (Android 8–11) and brings smbj, dcerpc and Apache Commons Net (see
`README.md`, "Move to a drive"). Unit tests (96, ten of them against the test drives of
`../../move-spec/test-drive/`), lint and an R8 release build pass on this Mac; **none of it has run on an
emulator or phone yet**. Before the first upload:

* still version 1.0.0 (code 1): nothing has been uploaded, so no bump is needed for the first upload.
  If code 1 reaches any Play track before this feature, the build with it becomes 1.1.0 (code 2),
  with its own "What's new";
* run the device tests (`FlowTest` now checks the permission list exactly) and the walk-through, at
  least on Android 16, 14 (the first with the move job), 13 and 8.0 (`tools/test_on_android.sh 26 33 34`);
* try one real move on an emulator to the test drives: start them on this Mac
  (`../../move-spec/test-drive/`), then in the app type `smb://10.0.2.2:1445/drive` or
  `ftp://10.0.2.2:2121/drive` (the emulator's address for this Mac). Watch that the move carries on
  with the screen off (Android 14+: the move job's notification; 8–13: the steps), that Stop cleans
  up, and that Bring back works;
* settle the Data safety answer with Google (`store/play-console.md`, "Data safety") and update the
  privacy page before review.

## Before the first upload (once)

1. **Decide the package name.** It is `co.immanuel.arkcleanup` (`applicationId` in
   `app/build.gradle.kts`). Google Play fixes it for good with the first upload. If it should be
   something else, change that one line, and the `PKG` default in `tools/smoke_release.py`.
2. **The upload key.** One was made on 2026-11-11 so that a real bundle could be built and tested:

   | | |
   |---|---|
   | Key file | `ark-cleanup-upload.jks` (alias `upload`, PKCS12, RSA 2048, valid until 2054; its certificate still says "Reclaim upload key", the app's earlier name) |
   | Its password | random, never shown on screen; written only in `ark-cleanup-upload.properties` next to the key |
   | Where both live | one private folder outside this repository, known only to the owner (never written in a tracked file). A `README.txt` there says what they are |
   | Certificate SHA-256 | `86:18:D0:DB:B4:90:48:05:CA:74:5E:34:67:91:02:EE:26:26:EE:A8:A1:F1:DE:D5:B1:C9:0A:A8:CA:4F:DE:67` (Play Console shows this for the upload key once the first bundle is in) |

   **Keep the key file and the properties file together.** Play App Signing keeps the real signing
   key at Google; this key only proves an upload is yours. If it is ever lost or leaked, Play
   Console can register a new upload key ("Request upload key reset"), so it is not the single point
   of failure the old signing keys were, but that takes days.

   Prefer a key of your own making? Before the first upload nothing depends on this one: replace
   the two files in that folder, keeping their names,

   ```text
   keytool -genkeypair -v -keystore ark-cleanup-upload.jks -storetype PKCS12 -alias upload -keyalg RSA -keysize 2048 -validity 10000
   ```

   and write its passwords into `ark-cleanup-upload.properties`. Then build again; `dist/` is rebuilt.
3. **How the build finds the key.** The key's folder holds `ark-cleanup-upload.properties`:

   ```properties
   storeFile=ark-cleanup-upload.jks
   storePassword=...
   keyAlias=upload
   keyPassword=...
   ```

   (a relative `storeFile` is read from that file's own folder). On each computer that builds
   releases, one line in `~/.gradle/gradle.properties` says where that file is. It holds no
   secret, and it is outside the repository:

   ```properties
   arkCleanupSigning=/path/to/your/private/folder/ark-cleanup-upload.properties
   ```

   The environment variable `ARK_CLEANUP_SIGNING` does the same for one shell, and wins over that
   line. Two older ways still
   work: a `keystore.properties` file in this folder (git refuses it), or four environment
   variables, which is how the build server does it: `ARK_CLEANUP_STORE_FILE`,
   `ARK_CLEANUP_STORE_PASSWORD`, `ARK_CLEANUP_KEY_ALIAS`, `ARK_CLEANUP_KEY_PASSWORD`. With none
   of them, `./gradlew bundleRelease` still works but comes out unsigned, and `tools/release.sh`
   refuses to run. If a synced folder has not been downloaded yet, the build says so.
4. **Publish the privacy policy.** It is `../pwa-app/app/privacy.html`, so it goes live with the
   web app at `https://ark-cleanup-android.immanuel.co/privacy.html` the next time that folder is
   copied to the host. The app links to that address (`PRIVACY_URL` in `app/build.gradle.kts`) and
   Play Console asks for it. Check its last line, **Contact**: it points to immanuel.co; add an
   email address there if you want one.
5. **Play Console**: create the app, then fill in the forms from `store/play-console.md` and the
   store page from `store/listing.md`.

## Each release

The short way, with a phone or an emulator connected, after steps 1 and 2:

```text
tools/release.sh
```

It runs steps 3 to 6 in order, stops at the first thing that is wrong, and leaves the bundle, the
APK, the mapping file and their checksums in `dist/<version>-<code>/`. Keep `mapping.txt` with
each release: it is what turns a crash report from Play back into readable names (Play Console
also takes it as an upload next to the bundle). The steps one by one:

1. Raise `versionName` in `app/build.gradle.kts`. The release workflow sets `versionCode` from the release tag
   (`v2026.12.1` gives 26120199; RELEASING.md, "Release numbers"), so a bundle it builds is always higher than the
   last. A build here keeps the file's `versionCode` (1): for one you will upload, pass a higher code yourself,
   `ARK_CLEANUP_VERSION_CODE=26120399 tools/release.sh`.
2. If a rule changed in either app: `node tools/make_parity_vectors.mjs`.
3. Check everything, with a phone or an emulator connected:

   ```text
   ./gradlew lintRelease testDebugUnitTest connectedDebugAndroidTest
   ```

   Lint treats a warning as an error. The device tests install the debug build fresh; they use
   sample files, apart from one that makes and removes a folder called `ArkCleanupE2E` on shared
   storage.
4. Build what Play takes, and an APK of the same code for trying on a phone:

   ```text
   ./gradlew bundleRelease assembleRelease
   ```

   `app/build/outputs/bundle/release/app-release.aab` is the upload.
   `app/build/outputs/apk/release/app-release.apk` is the same build as one file.
5. Walk the release build on a phone or emulator. The suites above test the debug build; this is
   the check that shrinking the code did not break a screen:

   ```text
   python3 tools/smoke_release.py
   ```

   It installs the APK, taps through the sample, the bin, undo and every tab, and stops at the
   first thing that is missing or crashes. It also checks that the installed app asks for exactly
   the permissions in `tools/permissions.txt`, no more and no fewer.
   To check the bundle itself rather than the APK built beside it, let the build turn the bundle
   into an APK the way Google Play does, install that, and walk it:

   ```text
   ./gradlew :app:packageReleaseUniversalApk
   adb install -r app/build/outputs/apk_from_bundle/release/app-release-universal.apk
   python3 tools/smoke_release.py --installed
   ```
6. For a second opinion on the files themselves (`release.sh` runs these three; `BT` is
   `~/Library/Android/sdk/build-tools/36.1.0`):

   ```text
   $BT/apksigner verify --print-certs app/build/outputs/apk/release/app-release.apk     # signed, and by your key
   $BT/zipalign -c -P 16 -v 4 app/build/outputs/apk/release/app-release.apk             # 16 KB pages: "Verification successful"
   $BT/aapt2 dump permissions app/build/outputs/apk/release/app-release.apk             # exactly tools/permissions.txt (release.sh compares)
   ```
   The second build, without "All files access", is `tools/release.sh --without-all-files`
   (plain Gradle: add `-PwithoutAllFiles` to each command above).
7. New pictures if a screen changed: `tools/screenshots.sh` (writes `store/screenshots/phone-1…8.png`
   at the size Play accepts). The store icon and feature graphic come from the ARK Harbour brand files:
   `python3 ../../brand/make_brand.py` from here (it redraws every app's icons; see `brand/README.md`).
8. Upload `dist/<version>-<code>/ark-cleanup-<version>.aab` to a testing track in Play Console, write
   the "What's new" text (`store/listing.md` has the first one), and send it for review.
9. Before a release that changes anything near permissions, storage or hardware, run the device
   tests and the walk-through on other Android versions too, at least the oldest one the app
   accepts and the first one with "All files access":

   ```text
   tools/test_on_android.sh 26 30
   BOTH=1 tools/test_on_android.sh 30 35        # the normal build and the one without "All files access"
   ```

   It fetches Google's plain image for each version into `build/emulators/`, runs it without a
   window, and deletes it afterwards; nothing is added to your Android SDK. Nothing else may be
   connected while it runs, and the Mac should be awake and on mains power: an emulator on a
   sleeping laptop's battery gets nowhere (on battery it stops by itself below 20%). It knows
   API 26 to 35; `HOLD=1` leaves the last emulator running so a failure can be looked at.

## What a reviewer will look at first

* **All files access.** Play only allows `MANAGE_EXTERNAL_STORAGE` for apps whose main job needs
  it, and asks for a written reason and usually a short video. Both are prepared in
  `store/play-console.md`. If Google refuses it, there is a second build of the same app without
  that permission, already made and tested:

  ```text
  tools/release.sh --without-all-files      # leaves dist/<version>-<code>-without-all-files/
  ```

  On Android 11+ that build reaches files through *Add a folder* and *Check single files* only
  (Android's own pickers), and its screens leave out the "Allow storage access" route; there is
  no bin in picked folders and no whole-storage check. On Android 8–10 it behaves like the normal
  build, because the classic storage permission still applies there. A device test drives
  Android's real folder picker for this path. For that upload, leave the "All files access" form
  out and drop the paragraph "WHY ALL FILES ACCESS" from the store description
  (`store/listing.md` has the replacement).
* **Internet, for Move to a drive.** The app's only network use is copying files the person picks to
  their own drive on the home Wi-Fi; every address outside the home network is refused
  (`net/LanGuard.kt`). The store text, the Data safety answer and the privacy page must all say the
  same. A screen-off move runs as Android 14+'s user-initiated data transfer job, which needs no
  foreground service. Two things a scanner might flag, both explained in the source: the app's own
  FTPS trust manager (it pins the certificate the person accepted on first use, `net/FtpDest.kt`),
  and Apache Commons Net's `TrustManagerUtils`, which FTPSClient creates before the app replaces it.
* **The sensitive permissions** (camera, microphone, location, contacts, nearby devices). Each is
  used by one named test or tool, asked for only when that tool is started, and described on the
  store page. Dropping a tool means dropping its permission line in the manifest; nothing else
  depends on them.

## Raising tool and library versions

The versions in `gradle/libs.versions.toml` are the set every test above ran against. Lint's
"a newer version is available" checks are switched off on purpose (`app/build.gradle.kts`), so a
release is never blocked by one. When raising them, do one group at a time (the Android Gradle
plugin with Gradle; Kotlin with the Compose compiler plugin; the Compose BOM; the rest) and run
step 3 after each. One thing to keep: `androidx.test.espresso:espresso-core` must stay at 3.7.0 or
newer, because the older one that Compose's test library brings cannot start on Android 16.

The Move to a drive libraries (smbj, dcerpc, commons-net) are raised the same way, with the test
drives running so `TestDriveTest` really moves files (it skips without them), and then an R8 release
build: a new "missing class" in `app/build/outputs/mapping/release/missing_rules.txt` is looked at
before it goes into `app/proguard-rules.pro`, and `res/raw/third_party_notices.txt` gets the new
versions and copyright years.
