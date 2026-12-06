# Store page text

Paste these into Play Console › Grow › Store presence › Main store listing. Limits: name 30
characters, short description 80, full description 4,000.

## App name (23)

```text
ARK Cleanup: phone clean-up
```

## Short description (80)

```text
Free up phone storage: see what fills it, clear it, or move big files to a drive
```

## Full description (3994)

```text
ARK Cleanup finds what is filling up your phone, says in plain words why each item is safe to remove (or not), and removes only what you pick. Nothing is guessed, and nothing is sent anywhere, except big files you choose to move to a drive of your own.

THREE CARDS, NOT A HUNDRED SETTINGS
• Safe to clean: scraps the phone rebuilds or no longer needs. Gallery preview pictures, things already in Android's bin, unfinished downloads, temporary files, watched statuses, tracking leftovers, hidden files a computer added.
• Easy to get back: app installers you already used, exact duplicate copies, chat downloads that are still in the cloud, older chat backups.
• Worth a look: big videos, old screenshots, forgotten downloads, old chat media. Only you can judge these, so nothing here is ever selected for you.

Every item says what it is, which app it belongs to, and what happens if you remove it.

COPIES AND LOOK-ALIKES
• Duplicate files: anything saved twice or more, every byte the same. You choose the copy that stays.
• Similar photos: retakes and burst shots of one scene. Choose how alike they must be (1% to 30% different) and how close together they were taken; the best shot of each group always stays.

A BIN, SO A MISTAKE IS NOT FOREVER
What you choose to remove goes to ARK Cleanup's own bin and can be put back exactly where it was for 30 days. Scraps the phone rebuilds anyway go at once; one switch sends them to the bin too. A file is only called a duplicate when every byte matches, and one copy always stays. Each file is checked again just before it goes, and one that changed is left alone. A chat app's live backup is never offered.

MOVE BIG FILES TO YOUR OWN DRIVE
• Keep your videos and photos, just not on the phone: move them to a USB drive on your router, a NAS, or a drive plugged into the phone.
• Every byte is checked on the drive before the phone's copy goes. Cut off? It carries on where it stopped.
• It says how long it will take and what slows it down. Bring back returns any file.

MANAGE YOUR FILES BY HAND
• What takes the space: photos, videos, audio, documents, archives, installers, and the biggest folders.
• A file browser: open, share, rename, move, copy, remove.
• Find files by name, kind, size and age. Large files and old files are one tap away.
• Empty folders, and your apps listed by size and by when you last opened them.

CARE FOR THE PHONE ITSELF
• Speaker clean: a low tone and vibration shake water and dust out of the speaker.
• Screen wipe: locks the touch screen so you can wipe the glass.
• Pixel check, clipboard wipe, duplicate contacts.
• Device check-up: battery, memory, storage, screen, and tests for the touch screen, vibration, speaker, microphone, cameras and torch, GPS, motion sensors, Bluetooth and NFC.

YOUR RULES
Decide when a file counts as big, when a download is forgotten or a screenshot is old, which folders are never looked in, and how long the bin keeps things. Optional reminders: a clean-up nudge every few weeks, and a warning when the phone is nearly full. Light and dark themes.

PRIVATE BY CONSTRUCTION
• It reaches only drives on your home network, and only to move files you picked. No account. No ads. No analytics.
• Each permission is asked for only when you start the tool that needs it, with a plain explanation of what it is for. The Access tab shows them all in one place.
• Works without the "All files access" permission too: add just the folders you want checked.

WHY "ALL FILES ACCESS"
Finding clutter means looking in every folder of your storage, including files that are not photos or videos, and managing files means being able to move, rename and remove them. Android offers one permission for that. ARK Cleanup uses it for exactly this and nothing else. Other apps' private folders stay out of reach of every app, ARK Cleanup included.

Try it first with the built-in sample files: they show what ARK Cleanup finds and what removing feels like, without touching anything of yours.
```

### If the build without "All files access" is the one uploaded

Replace the last-but-one paragraph ("WHY ALL FILES ACCESS …") and the line "Works without the
All files access permission too…" with:

```text
NO SWEEPING PERMISSIONS
ARK Cleanup only sees the folders and files you choose with Android's own pickers. Add your Camera, Pictures or chat folders and it checks just those. Removing something from a picked folder is final, and the app says so before you confirm.
```

and in the paragraph "A BIN, SO A MISTAKE IS NOT FOREVER" change the first sentence to: "On
Android 10 and older, what you choose to remove goes to ARK Cleanup's own bin and can be put back
exactly where it was for 30 days."

## What's new (1.0.0, version code 1)

Play allows 500 characters per language. Paste it inside the language tag in the release's
"Release notes" box.

The upload, with "All files access" (488):

```text
<en-US>
ARK Cleanup 1.0, the first release.

• Three cards: Safe to clean, Easy to get back, Worth a look. Each item says in plain words what it is and why it can go.
• Duplicate files and similar photos: you pick what stays.
• A bin: put things back where they were for 30 days.
• A file browser, big and old files, apps by size.
• Speaker clean, screen wipe and a full device check-up.
• Move big files to a drive at home, every byte checked.
• No account, no ads. Try it on sample files first.
</en-US>
```

If the build without "All files access" is the one uploaded (497), the bin line becomes:

```text
• No all-files permission: it checks just the folders you add.
```

## The rest of the page

| Field | Value |
|---|---|
| App category | Tools |
| Tags | Storage & file management (pick from Play's list) |
| App icon | `graphics/icon-512.png` |
| Feature graphic | `graphics/feature-1024x500.png` |
| Phone screenshots | `screenshots/phone-1.png` … `phone-8.png` (1080 × 1920) |
| Contact email | yours; Play requires one and shows it on the page |
| Website | https://ark-cleanup-android.immanuel.co/ |
| Privacy policy | https://ark-cleanup-android.immanuel.co/privacy.html |

The eight screenshots, in order: the result of a check, the three cards, a list with reasons, the
confirmation with the bin, what takes the space, the file browser, duplicate copies, the Care
tools. Each one shows the sample files, so nothing personal is in them.

Tablet screenshots are optional. The layout keeps to a readable width on large screens; to add
them, run `tools/screenshots.sh` against a tablet emulator after changing the `wm size` line.
