# ARK Cleanup for Android — phone clean-up as an installable web app

> This is the web app. The native app for Google Play, built on the same rules, is in
> [`../android-app`](../android-app/README.md); [`../README.md`](../README.md) compares the two.

ARK Cleanup finds what is filling up an Android phone, says in plain words why each item is safe to
remove (or not), and removes what you pick. It is a PWA: plain static files, no build step, no
server-side code, no account. Everything runs on the phone and nothing is uploaded (the page's
content policy only lets it talk to the place it was loaded from).

It follows the guided screen of the Mac app in `../../mac-cleanup`: a ring, one sentence, three cards
(**Safe to clean** / **Easy to get back** / **Worth a look**), lists grouped by the app the files
belong to, a bar that totals what you picked, and one confirmation.

## Run it

```text
python3 serve.py                 # http://localhost:8377 on this computer
node --test tests/*.test.mjs     # 89 unit tests, no install
node tests/e2e/run.mjs           # 26 end-to-end checks in headless Chrome, phone-sized
```

On a real phone, Chrome only installs an app, opens folders or asks for the camera on a *secure*
address. `http://localhost` counts; `http://192.168…` does not.

* **Try it over USB:** `adb reverse tcp:8377 tcp:8377`, then open `http://localhost:8377` in Chrome
  on the phone.
* **Use it for real:** put the `app/` folder on any HTTPS host. All paths are relative, so a
  sub-folder works. The host must not send a `Permissions-Policy` header that switches features off.
  Nothing runs on the server: `serve.py` is only for trying it on this computer.
* **Windows hosting (IIS):** copy `app/` as it is, `web.config` included. That file tells IIS what a
  `.webmanifest` is (it answers 404 otherwise, and the app then cannot be installed). Give it its
  own site or sub-domain, or a sub-folder of a plain static site. A sub-folder *inside an ASP.NET
  Core site* does not work as it stands, because that site's own `web.config` sends every address
  under it to the .NET app.

Needs **Chrome 132 or newer on Android** to open folders and remove from them. Older Chrome and
other browsers still get the sample, "Check loose files" and the checklist.

## What a web app can and cannot reach on Android

| | |
|---|---|
| Can | Any folder you grant with Android's picker: `DCIM`, `Pictures`, `Movies`, `Documents`, `Music`, `Android/media/…` (WhatsApp, Telegram), folders inside `Download`, an SD card's folders. It can list, read and delete there. |
| Cannot (Android blocks it for every app) | The top of the storage, the `Download` folder itself, `Android/data` and `Android/obb` (other apps' private caches). |
| Cannot (the web platform) | Know how full the phone is: Chrome reports a made-up storage quota. So the ring shows *how much of what was checked can go*, not disk fullness. |
| Cannot (the web platform) | Move things to a bin. A removal is final, which is why there are guards (below) and a *checklist instead* option. |

For what it cannot reach, the overview ends with **More ways to free space**: the few taps in
Settings, Google Photos, WhatsApp or Files that do it.

## The three cards

| Tier | Meaning | Examples |
|---|---|---|
| 1 Safe to clean | the phone rebuilds it or no longer needs it | `.thumbnails`, `.thumbdata*`, `.trashed-*` (already in the bin), `.pending-*` and `.crdownload` older than a day, WhatsApp `.Statuses` / `.Shared` / `.trash`, hidden cache folders, cache / temp / log folders inside an app's own folder, `.DS_Store`, `Thumbs.db`, tracking-kit droppings |
| 2 Easy to get back | redundant, or one download away | `.apk` installers, byte-identical duplicates, Telegram's downloaded media, WhatsApp's dated daily backups (`msgstore-YYYY-MM-DD…`), archives in Downloads older than 30 days |
| 3 Worth a look | only you can judge | files ≥ 100 MB, screenshots and screen recordings older than 90 days, WhatsApp "Sent" copies, received chat media older than a year, downloads untouched for 180 days, burst frames (not the cover), a RAW next to its JPEG, `LOST.DIR` |

Never offered, never removed: `.nomedia`, `msgstore.db.crypt*` (the backup a restore reads),
everything else in WhatsApp's `Databases` and `Backups`, a download younger than a day, and any
empty file.

Six fixed phases produce the list (`app/js/scanner.js`; rules in `app/js/rules.js`):

1. **Open** every granted folder. The same folder granted twice is taken once.
2. **Walk** in name order. A cache-like folder becomes one item and is not walked. A folder that is
   also granted on its own is left to that grant.
3. **Measure** the folder items.
4. **Classify** each file: one ordered rule list, first match wins.
5. **Duplicates:** same size → same first and last 64 KB → same whole content (SHA-256 in 4 MB
   pieces, so a 2 GB video never has to fit in memory). The copy in your own folders stays
   (`DCIM` before `Pictures` before `Documents` … before `Download` before chat folders).
6. **Finalize:** hidden items out of the totals, friendly owner names, order = tier, size, path.

Same folders in, same list out: no sampling, no guessing.

## Copies and look-alikes

Two more cards under the three, each opening a screen of its own:

* **Duplicate files** (`#duplicates`): every group of byte-identical files, whatever their kind,
  with the copies side by side. The scan suggests the copy that stays; tap another to keep that one
  instead. Filter by Pictures, Videos or Other files, or search. "Remove all extras" acts on the
  groups on screen. The same extra copies still appear in *Easy to get back*; removing one on
  either screen removes it from both, and a copy left on its own stops being called a duplicate.
* **Similar photos** (`#similar`): photos of one scene taken more than once. Each photo is drawn
  once, shrunk to 32 × 32 grey pixels, and turned into a 64-bit perceptual hash (the 8 × 8
  coarsest patterns of a cosine transform, each bit set when its pattern is above the median, so
  half the bits are always set and a shared sky or gradient does not make photos alike). The
  person chooses how different two photos may be (1–30% of the 64 bits, 10% to start) and
  optionally how close together they were taken (a minute … a day). Every photo in a group is
  within that limit of every other one; groups are listed most alike first (or by space, or
  newest). The best shot of a group (a burst's cover, else the biggest file, else the one in the
  person's own folders) is marked and always stays; nothing is picked for the person, and removing
  needs the same tick as *Worth a look*. Fingerprints are kept in IndexedDB under place, path, size
  and date, so moving the slider, or searching again later, draws nothing new.

Which photos take part: pictures of 16 KB or more, not protected, not scraps, and only the copy
that stays of an exact duplicate. HEIC is not drawn by Chrome on most phones and is counted as
"could not be drawn". The grouping (`app/js/similar.js`) is pure and ported line for line to the
native app; the parity test there checks fingerprints bit for bit and every grouping.

## Guards on removing

* Only items the scan produced can be removed, through the folder handle the scan read them from.
* A file whose size or date changed since the scan is left alone.
* A duplicate is only removed while another copy is verified to remain. Select a whole group and
  the best copy is kept and reported.
* One file reached through two granted folders is never treated as its own duplicate.
* A group of similar photos keeps one photo whatever is selected: the screen refuses to tick the
  last one, and the remover keeps the best shot if every photo of a group arrives anyway.
* Anything from **Worth a look** needs a tick ("I have looked at them") before *Remove now* works.
* **Give me a checklist instead** removes nothing and hands you the list for the Files or Gallery
  app, whose own bin keeps things for 30 days. Files picked one by one (no folder grant) can only
  go on a checklist.

## Care: the phone itself

| Tool | Hardware it uses |
|---|---|
| Speaker clean | speaker (165 Hz tone and sweeps for 30 s), vibration motor, screen kept on |
| Screen wipe | full screen with touch locked, white or black; press and hold two seconds to leave |
| Pixel check | full-screen red / green / blue / white / black |
| Clipboard wipe | clipboard write; optional read to say what kind of thing is on it |
| Duplicate contacts | Android's contact picker; matches by number, email, then name; read-only |
| Device check-up | battery, memory, processor, screen and refresh rate, connection, touch grid, vibration, speaker, microphone (with a speaker-to-microphone tone test), cameras and torch, GPS fix, motion sensors and compass, Bluetooth, NFC, USB, fingerprint/face sensor |

## Access: every device permission, one place

The **Access** tab lists all 24 kinds of device access a web page can ask a phone for
(`app/js/access.js`): what each is for, its current state, and a button to ask. *Go through them*
walks the ones still open, one tap each (browsers only show a prompt in answer to a tap, and a
site that stacks prompts gets blocked). Everything is feature-detected, so a phone without NFC or a
browser without Web Serial shows "Not offered here" instead of a dead button.

Files and folders · persistent storage · notifications · background reminder (periodic sync, needs
the installed app) · screen wake lock · vibration · microphone · camera and torch · clipboard ·
contacts · full screen · location · motion sensors · compass · light sensor · Bluetooth · NFC · USB
· serial · HID · MIDI · idle detection · biometric sensor presence · screen capture.

## Layout

```text
serve.py                 local static server (standard library, Python 3.9+)
app/index.html           the one page; no inline script, strict content policy
app/manifest.webmanifest install metadata, icons, shortcuts
app/icons/               app icons, favicon and the header mark: generated by ../../brand/make_brand.py (ARK Harbour)
app/privacy.html         the privacy policy for every ARK Cleanup app: this web app, ../android-app, Windows and Mac
app/privacy/             the pictures it shows (one screenshot per app; in the offline list like every other file)
app/web.config           for Windows hosting (IIS) only: the .webmanifest type, revalidate, two headers
app/sw.js                offline copy (network first), monthly reminder, notification taps
app/css/app.css          one stylesheet, light and dark
app/js/rules.js          the catalogue: categories, tiers, plain words, classify rules, owner names
app/js/scanner.js        the six phases
app/js/hash.js           chunked SHA-256 fingerprints
app/js/similar.js        similar photos: perceptual hash, difference, groups (pure; ported to Kotlin)
app/js/photos.js         draws each photo's fingerprint in the browser and remembers it
app/js/actions.js        guarded removal, CSV, checklist
app/js/access.js         the 24 capabilities: detect, state, ask
app/js/care.js           contacts matching, speaker programme, tone test, device facts
app/js/sample.js         the pretend phone in the browser's private storage
app/js/store.js          IndexedDB: granted folders, hidden items, history, last result
app/js/main.js           Clean screens and wiring;  care-ui.js, access-ui.js  the other two tabs
app/js/ui.js, thumbs.js, format.js, version.js   shared helpers
tests/*.test.mjs         unit tests on a fake file tree (tests/fakefs.mjs)
tests/e2e/run.mjs        drives real headless Chrome over the DevTools protocol
```

A new kind of clutter is one entry in `PLAIN` plus one line in `classifyDir` or `classifyFile`.
A new version: change `VERSION` in `app/js/version.js`, `app/sw.js` and `package.json` (a test
keeps the three equal), and add any new file to `SHELL` in `sw.js` (a test checks that too).

## What has and has not been proven

Proven by the tests here, in desktop Chrome sized and identified as a Pixel 8: the rules, the
determinism, duplicate handling and every removal guard; the whole flow from first visit to removal
with files really disappearing from storage; folders remembered across a reload; offline start;
light and dark; the Care tools; and that the Access screen asks the browser the way it says.

**Not yet proven on a physical Android phone.** The end-to-end test cannot open Android's own
folder picker, so real folders are stood in for by folders in the browser's private storage (the
same kind of handle, the same scanner and remover). Things to watch on the first real run:

* whether Android's picker hands over hidden files (`.thumbnails`, `.trashed-*`); if it does not,
  the green card will simply be small;
* speed on a folder with tens of thousands of photos (each file is one round trip to Android);
* that folder access is offered again after reopening (the *Reconnect* button).
