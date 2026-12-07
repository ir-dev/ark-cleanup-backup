# ark-cleanup-backup: the ARK Cleanup apps

One disk clean-up app per platform, sharing three cards (**Safe to clean** / **Easy to get back** / **Worth a look**)
and the same plain wording. Each app folder is self-contained, with its own README, build script, tests and `dist/`:
read that README before changing an app.

- `win-cleanup/` Windows (.NET 10, Avalonia 12) · `mac-cleanup/` macOS + Python package · `android-cleanup/` native app
  (`android-app/`) and PWA (`pwa-app/`) · `brand/` the ARK Harbour style (tokens, mark, generator) ·
  `index.html` + `assets/` landing page · `build.sh` builds every app into `dist/` (git-ignored).
- `move-spec/` the shared contract of **Move to a drive** and **Back up by itself** (`SPEC.md`, cross-app test vectors,
  `test-drive/` Docker SMB/FTP rig) · `guide/` makes its set-up video and installs it into each app · `NETWORK-STORAGE.md` the plan and research.
- This public repository (`ir-dev/ark-cleanup-backup`) took over from an earlier private one on 2026-12-05: reviewed
  files only, no history. Older transcripts and notes name earlier paths; the layout inside each folder is unchanged.
- **This repository is public.** No password, key, token, certificate, personal note (`key_points*.txt` is
  git-ignored), real home-folder path, private-project name or real device name ever goes in, in any file or picture.
  Signing material and FTP credentials live only in Actions secrets and the owner's private folder. `.gitleaks.toml`
  is enforced by `.github/hooks/pre-commit` (`git config core.hooksPath .github/hooks`) and `secret-scan.yml`.
  The code is Apache-2.0 (`LICENSE`, `NOTICE`); the name, mark, icons and store graphics are not (`TRADEMARKS.md`).

Rules that cross folders:

- A rule changed in `android-cleanup/pwa-app/app/js/` (`rules.js`, `scanner.js`, `similar.js`, …) must be mirrored in
  `android-app`'s Kotlin core. `node tools/make_parity_vectors.mjs`, then `./gradlew testDebugUnitTest`, enforce it.
- The card names and their wording are shared by all apps and by `index.html`: change them everywhere together.
- Move to a drive follows `move-spec/SPEC.md` in every app (wording, on-drive layout, resume rules). Its pure rules live
  in `mac-cleanup/ark_cleanup/movecore.py` and are ported to C# and Kotlin: after a change run
  `python3 move-spec/make_vectors.py`, then every app's tests; `make_vectors.py --check` must pass. A destination is a
  drive plugged in, a drive on the home network, a cloud folder, or an FTP server the person typed (second round,
  2026-12-03). The app never looks beyond the home network by itself: it leaves it only for a cloud the person signed in
  to or an address they typed and, where SPEC.md says so, confirmed. **Back up by itself**, **Make room by itself** and
  **Bring everything back** follow the same SPEC.md. A change to the guide's steps goes in SPEC.md and
  `guide/steps.json` together: `python3 guide/install.py --check`.
- One privacy policy covers every app: `android-cleanup/pwa-app/app/privacy.html` (live at https://ark-cleanup-android.immanuel.co/privacy.html; Windows opens
  `#windows`). A change in what any app reads, keeps or sends, or a new permission, updates that page, its date and its change
  list in the same edit.
- `build.sh` only runs each app's own build script and hard-links the results. Keep app-specific steps in the app's
  script, not in `build.sh`. Each app keeps its version in one place (see its README).
- The product is **ARK Cleanup** (renamed from Reclaim on 2026-11-12; `Reclaimable` in the Windows code is DISM's and
  Docker's own word and stays). Identifiers: `ArkCleanup`, `ark-cleanup`, `ark_cleanup`, `co.immanuel.arkcleanup`.
  The Windows app is shown as **ARK Cleanup & Backup** (title, Start menu, Store, installer, Group Policy; since
  2026-12-06); its prose says "ARK Cleanup" for short, and its folders (`%LOCALAPPDATA%\ARK Cleanup`,
  `Program Files\ARK Cleanup`), event-log source, credential names and the on-drive `ARK Cleanup` folder (SPEC.md) keep the old name.
- Colours, the mark, app icons and the wordmark come from `brand/` (the **ARK Harbour** style, `brand/README.md`). Never
  edit a block between `ark-harbour:begin`/`end` or a file marked generated: change `brand/ark-harbour.json`, run
  `python3 brand/make_brand.py` (then `win-cleanup/tools/make_assets.py`), and `python3 brand/make_brand.py --check` must
  pass. A colour hard-coded outside the tokens is a bug.
- Releases: a `v*` tag runs `.github/workflows/release.yml` (`./build.sh <platform>` per job, merged by
  `.github/scripts/release_manifest.py` into one GitHub release + `downloads.json`), then `publish-site.yml` uploads the
  landing page over FTP with `dist/downloads.js` made from that release. Steps, secrets and variables: `RELEASING.md`.
  `site.js` must keep reading `dist.release` (tag, url, sums) when it is present and fall back to `dist/` without it.
- The landing page uses the same ARK Harbour tokens (generated into `assets/site.css`) and must not load anything from
  other sites. Its screenshots (`assets/shots/`) come from the apps' `store/screenshots/`. The macOS ones come from a
  scan of a synthetic home folder (`HOME=<scratch dir> ark-cleanup-app`), never a real home folder.
