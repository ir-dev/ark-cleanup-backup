# ARK Cleanup for Android

ARK Cleanup finds what is filling up an Android phone, says in plain words why each item is safe to
remove (or not), and removes what you pick. Everything runs on the phone and nothing is uploaded.

It exists twice, built on the same rules:

| Folder | What it is | Reaches | Removing |
|---|---|---|---|
| [`pwa-app/`](pwa-app/README.md) | A web app, installable from Chrome. Static files, no build step. Deployed at https://ark-cleanup-android.immanuel.co/ by copying `pwa-app/app/`. | Folders you grant one by one in Chrome's picker | Final: a web page has no bin |
| [`android-app/`](android-app/README.md) | The native app (Kotlin, Jetpack Compose), built for Google Play. | The whole storage with one permission, or folders you add | To ARK Cleanup's own bin for 30 days, with undo |

Both have two screens next to the three cards: **Duplicate files** (every byte-identical group,
with a choice of the copy that stays) and **Similar photos** (retakes and bursts of one scene, as
alike as the person chooses, from 1% to 30% different; the best shot of each group stays).

The native app does everything the web app does and adds what only a native app can: a file
browser, find-by-size-and-age, the bin, the Apps list, real storage figures.

## One set of rules

What counts as clutter, which of the three cards it lands on, and the words shown for it are
written once in JavaScript (`pwa-app/app/js/rules.js`, `scanner.js`, `similar.js`) and ported line for line to
Kotlin (`android-app/app/src/main/java/co/immanuel/arkcleanup/core/`). A test keeps the two from
drifting: the web app's code answers 56,760 file names, seven whole scans, 32 photo fingerprints and 45 groupings of look-alikes, and the Kotlin code
must give the same answers.

```text
cd android-app
node tools/make_parity_vectors.mjs     # after changing a rule in the web app
./gradlew testDebugUnitTest            # fails until the Kotlin side matches
```

## Where to start

* Run or deploy the web app: `pwa-app/README.md`.
* Build, test or change the native app: `android-app/README.md`.
* Put the native app on Google Play: `android-app/RELEASE.md`, then `android-app/store/`.
* The privacy policy for every ARK Cleanup app (Windows, Mac, Android and the web app) is one page, `pwa-app/app/privacy.html`,
  served with the web app. The Android app links to it, the Windows app to its `#windows` section.
