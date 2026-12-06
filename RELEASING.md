# Releasing ARK Cleanup

One tag builds all three apps, puts every download on a GitHub release, and republishes the landing page with links to
it. Two workflows do the work: [`release.yml`](.github/workflows/release.yml) and
[`publish-site.yml`](.github/workflows/publish-site.yml). Each app's own release notes (`win-cleanup/RELEASE.md`,
`android-cleanup/android-app/RELEASE.md`) still cover the stores and the per-app checks.

## Cut a release

1. **Raise the version of each app that changed**, in its one place. An app that did not change is rebuilt at the
   same version.

   | App | Version lives in |
   |---|---|
   | Windows | `win-cleanup/Directory.Build.props` (`<Version>`) |
   | macOS | `mac-cleanup/ark_cleanup/__init__.py` (`__version__`) |
   | Android app | `android-cleanup/android-app/app/build.gradle.kts` (`versionName`; the release sets `versionCode`, below) |
   | Android web app | `android-cleanup/pwa-app/app/js/version.js` (and `sw.js`, which a test keeps equal) |

2. **Commit and push to `main`, then run Actions › release › Run workflow** with the tag left empty. The release
   gets the next number, `vYYYY.MM.N`: `v2026.12.1`, `v2026.12.2`, … and `v2027.01.1` in a new month. Tick
   **pre-release** to make the next release candidate instead (`v2026.12.3-rc.1`, `-rc.2`, …): it builds and publishes
   the same way, marked as a pre-release. The tag is created on the commit the workflow runs from.

   ```text
   gh workflow run release.yml                              # the next number
   gh workflow run release.yml -f prerelease=true           # the next release candidate
   ```

   You can still choose the tag: type it into the form, or `git tag v2026.12.4 && git push origin v2026.12.4`.
   It must be a calendar tag like these (see [Release numbers](#release-numbers)).

3. **Wait about 30–45 minutes.** The release appears only when all three apps have built and passed their tests.
   Then the landing page is uploaded. The run's summary names the tag and the Android versionCode; the Play bundle
   is in its `google-play-upload-<tag>` artifact.

## Release numbers

The tag names the release as a whole; the apps keep their own version names inside it. It is always a calendar tag:
`vYYYY.MM.N` (month as two digits, `N` from 1 to 99), with an optional `-<label>.<number>` for a release candidate
(`v2026.12.1-rc.2`, number 1–98). A hyphen makes it a pre-release.

The tag also gives the Android app its `versionCode`, which Google Play needs to be higher for every bundle it
takes, so nobody has to raise it by hand:

| Tag | versionCode | |
|---|---|---|
| `v2026.12.1-rc.1` | `26120101` | `YY MM NN` + the candidate's number |
| `v2026.12.1` | `26120199` | `YY MM NN` + `99`: above all of its candidates |
| `v2026.12.2` | `26120299` | |
| `v2027.01.1` | `27010199` | |

The *Release number* job (`.github/scripts/release_version.py`, tested by `test_release_version.py` in the same
folder) works this out from the repository's tags and releases. It refuses a tag that is not a calendar tag, and a
tag whose versionCode would not be higher than every existing tag's (an older month, or a candidate after its own
release), because Play would refuse that bundle. A build on your own machine keeps the `versionCode` in
`build.gradle.kts` (1); to make a bundle Play would take there, set the code yourself:
`ARK_CLEANUP_VERSION_CODE=26120399 tools/release.sh`.

## What the workflow does

| Job | Runs on | What it runs | Produces |
|---|---|---|---|
| Release number | Ubuntu | picks the next tag (or checks yours) and the Android versionCode; stops if that release exists or Play would refuse the code | the tag, the versionCode |
| Windows | macOS | `./build.sh --test-sign windows`: tests, MSI, portable zip, organisation MSIX, signing, verification | `dist/windows/` |
| macOS | macOS (Apple silicon) | `./build.sh macos`: tests, `ARK Cleanup.app`, `.dmg`, `.zip`, ad-hoc signature | `dist/macos/` |
| Android | Ubuntu | checks the Gradle wrapper, opens the upload key, then `./build.sh android web` with that versionCode: lint, unit tests, both signed APKs, the web app's tests and zip | `dist/android/` and, privately, the Play bundle |
| GitHub release | Ubuntu | merges the three `dist/` folders, checks every file against the SHA-256 its build recorded, writes `SHA256SUMS.txt`, `downloads.json` and the notes, creates the release as a draft, uploads, publishes | the release |
| Landing page | Ubuntu | `publish-site.yml` with the new tag | the site |

The build jobs run the same `build.sh` you run locally, unchanged, so a release contains what `./build.sh` would put in
`dist/`. The Play upload (`.aab`, `mapping.txt`) is kept off the public release, as a workflow artifact named
`google-play-upload-<tag>` (kept 90 days) on the run's page. The device tests and the release walk-through need a
phone or emulator, so CI skips them (`tools/release.sh` says so in the log). Run them locally before a store upload.

## One-time setup

### Secrets

Set these in **Settings › Secrets and variables › Actions › Secrets**, or with `gh secret set` (it prompts for the
value, so nothing lands in your shell history).

| Secret | Needed by | Value |
|---|---|---|
| `ANDROID_KEYSTORE_BASE64` | Android, **required** | the upload key file, base64-encoded |
| `ANDROID_KEYSTORE_PASSWORD` | Android, **required** | `storePassword` from the upload key's properties file (`android-app/RELEASE.md`, step 2) |
| `ANDROID_KEY_ALIAS` | Android, **required** | `keyAlias` (`upload`) |
| `ANDROID_KEY_PASSWORD` | Android, **required** | `keyPassword` |
| `WINDOWS_PFX_BASE64` | Windows, optional | a code-signing certificate (.pfx), base64-encoded. Its subject must equal `publisher` in `win-cleanup/packaging/msix/identity.json` › `enterprise`. Without it, the files are signed with a throwaway test certificate, shipped as a `.cer`, as today |
| `WINDOWS_PFX_PASSWORD` | with the PFX | its password |
| `FTP_SERVER` | landing page, **required** | the host name only, such as `ftp.example.com` |
| `FTP_USERNAME` | landing page, **required** | |
| `FTP_PASSWORD` | landing page, **required** | |

```text
base64 -i path/to/ark-cleanup-upload.jks | gh secret set ANDROID_KEYSTORE_BASE64
gh secret set ANDROID_KEYSTORE_PASSWORD
gh secret set ANDROID_KEY_ALIAS --body upload
gh secret set ANDROID_KEY_PASSWORD
gh secret set FTP_SERVER
gh secret set FTP_USERNAME
gh secret set FTP_PASSWORD
base64 -i path/to/code-signing.pfx | gh secret set WINDOWS_PFX_BASE64      # when you have a certificate
gh secret set WINDOWS_PFX_PASSWORD
```

The key files are written to the runner's temporary folder only for the build that needs them, and removed after.
Passwords are passed through the environment, never on a command line. GitHub masks secrets in the logs.

### Variables (all optional)

Set these in **Settings › Secrets and variables › Actions › Variables**.

| Variable | Default | Meaning |
|---|---|---|
| `DOWNLOADS_HOST` | `github` on a public repository, `site` on a private one | `github`: the page links to the files on the GitHub release (needs a public repository, below). `site`: the release's files are uploaded with the page, to `dist/<tag>/`, and the page links there |
| `FTP_PROTOCOL` | `sftp` when `FTP_PORT` is 22, else `ftps` | `ftps` (explicit TLS, usually port 21), `ftps-implicit` (port 990), `sftp`, or `ftp` (unencrypted: only if the host offers nothing else) |
| `FTP_PORT` | the protocol's own | |
| `FTP_REMOTE_DIR` | `/` | the site's folder on the host, such as `/public_html` or `/site/wwwroot` |

### A private repository and the download links

The files on a private repository's releases need a GitHub login, so a visitor clicking *Download* on the landing page
would get a 404. So while `DOWNLOADS_HOST` is not set, `publish-site.yml` looks at the repository:

- **private**: it uploads each release's files (about 450 MB) to the host under `dist/<tag>/`, as with
  `DOWNLOADS_HOST=site`, and the page links there. Each release's files go up once; publishing the page again does
  not send them again. Old releases' folders are not removed: delete them on the host when you no longer want them.
- **public** (as today: `ir-dev/ark-cleanup-backup`, since 2026-12-05): the page links to the GitHub release, and the shields.io badges in
  the README (latest release, downloads) light up.

Setting `DOWNLOADS_HOST=github` on a private repository stops the job with an error rather than publish broken links.

The release itself works either way. It is only the public links that need one of the two.

## The landing page

`publish-site.yml` runs:

- after every release, linking to that release,
- when `index.html`, `assets/` or a page it links to changes on `main`, linking to the newest release,
- by hand: **Actions › publish-site › Run workflow**, optionally naming an older release to link to.

It uploads `index.html`, `assets/`, the privacy policy (with its icons and pictures), `win-cleanup/ENTERPRISE.md`, `dist/downloads.js` (made
from the release's `downloads.json`) and `dist/SHA256SUMS.txt`. It also adds `?v=<tag>.<commit>` to the page's script,
styles and download list, so browsers pick up the new ones at once. Nothing on the host is deleted: the upload adds
and overwrites only. The page stays as it is locally: opened from a checkout, it still lists the local `dist/`.

## When something fails

| What happened | What to do |
|---|---|
| A build job failed | Nothing was published, and a run with the tag left empty made no tag. Fix it, then re-run the failed jobs (same commit), or run the workflow again from the fixed commit: it takes the same next number. A tag you pushed yourself stays: move it (`git tag -d v… && git push --delete origin v…`, then tag the fixed commit and push again) |
| *Release v… already exists* | Leave the tag empty for the next number, or delete that release first: `gh release delete v… --cleanup-tag` |
| *… is not a calendar tag* | Tags look like `v2026.12.1` or `v2026.12.1-rc.1` ([Release numbers](#release-numbers)). Delete the tag you pushed (`git push --delete origin v…`) and run the workflow with the tag empty |
| *… versionCode … is not higher than …* | The tag is older than one there already is (an earlier month, or a candidate after its release). Leave the tag empty: the error names the next one |
| *The upload key does not open* | `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD` or `ANDROID_KEY_ALIAS` is wrong: set them again as under [Secrets](#secrets) |
| The release is out, the landing page failed | Fix the FTP secrets or variables, then re-run the failed job, or run **publish-site** by hand with the tag |
| *This repository is private* | See [A private repository and the download links](#a-private-repository-and-the-download-links) |
| FTP: certificate errors | `FTP_SERVER` must be the name on the host's certificate (often the provider's server name rather than your domain) |
| A draft release was left behind | An upload broke halfway. Delete the draft under Releases and re-run |
| *Android signing secrets missing* | Add the four `ANDROID_*` secrets: the Android build is never released unsigned |

## Not automated yet

- **macOS Developer ID signing and notarisation.** `mac-cleanup/packaging/macos/build.sh` already signs with
  `CODESIGN_IDENTITY`. CI would also need the certificate imported into a temporary keychain, and `notarytool` plus
  `stapler` run inside that script, so the checksums cover the stapled disk image.
- **Store uploads.** Google Play takes the `.aab` from the `google-play-upload-<tag>` artifact. The Microsoft Store
  package needs the Store identity in `win-cleanup/packaging/msix/identity.json` first (`win-cleanup/RELEASE.md`).
- **An Intel Mac build.** The macOS job builds for Apple silicon only, like the builds on the page today.
