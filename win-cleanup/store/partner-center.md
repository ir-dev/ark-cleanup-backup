# Partner Center: submission answers

Everything Partner Center asks for, in the order it asks. Upload `dist/<version>/ARK-Cleanup-<version>-store.msixupload`.

## Product identity (before the first build)

Partner Center › Product management › Product identity. Copy into `packaging/msix/identity.json` › `store`:

| Partner Center | identity.json |
|---|---|
| Package/Identity/Name | `name` |
| Package/Identity/Publisher | `publisher` (starts with `CN=`) |
| Package/Properties/PublisherDisplayName | `publisherDisplayName` |

`packaging/build.ps1 -Edition Store` refuses to build while the placeholders are there.

## Pricing and availability

Free. All markets. Visibility: public (or private audience for a first test flight).

## Properties

* Category: Utilities & tools.
* Privacy policy URL: required, because the app reads file names, sizes and dates on the device. See `listing.md`.
* "This product accesses, collects or transmits personal information": answer **Yes, accesses** (local only) and point to the privacy policy. It collects and transmits nothing.
* Product declarations: no in-app purchases, not a game, no advertising, works offline. "Can be installed to alternate drives": yes.
* System requirements: Windows 10 version 2004 (build 19041) or later, x64 or ARM64.

## Age ratings

IARC questionnaire: utility, no user-generated content, no communication between users, no location sharing, no
purchases. Expected rating: 3+ / Everyone.

## Packages

Upload the `.msixupload` (it holds one bundle with x64 and arm64). Device family: Windows Desktop.

## Submission options › Restricted capabilities

The Store manifest declares one restricted capability. Paste this justification:

> **runFullTrust** — ARK Cleanup is a desktop (Win32) application packaged with MSIX. It needs full trust to read the
> sizes and dates of files in the user's profile (app caches, temporary files, Downloads, developer tool caches)
> and to delete the ones the user explicitly selects, using standard Win32 file APIs, the Recycle Bin
> (SHFileOperation) and Windows' own settings pages. It does not elevate and does not change system files. Its only
> network use is "Move to a drive": when the user picks a drive on their home network (a router's USB disk or a NAS),
> it copies the files they chose there over SMB (Windows' own client) or FTP. It connects only to private
> (home-network) addresses, never to the internet.

`allowElevation` is **not** in the Store package (Microsoft does not approve it for Store apps); the Store edition
sends people to Windows Settings for Windows-level clean-ups instead. The organisation MSIX (sideloaded) does
declare it.

## Notes for certification (paste into "Notes for certification")

> ARK Cleanup scans the signed-in user's own folders and removes only items the user selects and confirms. To see it
> working without touching your test machine's files, choose **Try the sample PC first** on the first screen: it
> builds a pretend PC in the temp folder and every action (including "Clean all of this") acts only on that sample.
> The Windows page opens Windows Settings › Storage for Windows-level files; nothing asks for administrator rights.
> No account or internet connection is needed. **Move to a drive** can be tried on the sample PC too: it offers a pretend
> USB stick and a pretend router drive, both folders inside the sample. No performance claims are made: the app reports
> file sizes only.

## Store policy points a reviewer checks for cleaner apps

* **No misleading claims** (Store policy 10.1 accurate representation; Microsoft's unwanted-software criteria for
  cleaners): ARK Cleanup never says the PC "has problems", shows no scary counts or "issues found", and makes no speed
  claims. Every suggestion carries its facts; the startup-apps section says outright that it frees no space.
* **Detailed information about what will be changed**: every item lists its path, size, owner, evidence and
  consequence before anything happens, and nothing outside "Safe to clean" is pre-selected.
* **No registry cleaning**: explicitly not done, and the Insights page says why.
* **Uninstall is clean**: MSIX removes ARK Cleanup and its settings (`%LOCALAPPDATA%\ARK Cleanup` is virtualised into the package).

## After certification

Store listing screenshots: `store/screenshots/` (1920 × 1080). Trailers: none.
