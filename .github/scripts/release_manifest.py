#!/usr/bin/env python3
"""Release helpers for .github/workflows/release.yml and publish-site.yml. Standard library only.

  release_manifest.py assemble PARTS OUT --tag v2026.11.1 --repo owner/name [--commit SHA] [--android-code N]
      PARTS holds one folder per build job: the dist/ that `./build.sh <platform>` wrote, with its downloads.js.
      Checks every file against the SHA-256 its build recorded, then writes
        OUT/assets/      every downloadable file, flat (a GitHub release has no folders), SHA256SUMS.txt (flat names,
                         so `shasum -a 256 -c SHA256SUMS.txt` works in a folder of downloads) and downloads.json (the
                         merged manifest, every link pointing at the release)
        OUT/notes.md     the release notes: what is in the release, per app
      --android-code: the versionCode the Android app was built with (release_version.py), shown with its version.

  release_manifest.py site MANIFEST OUT_JS [--href-base PATH] [--no-release-link]
      Turns a release's downloads.json into the dist/downloads.js that index.html reads. --href-base points the links
      at PATH on the site instead (the files were uploaded with the page). --no-release-link drops the link to the
      release page (a private repository, where visitors cannot open it).

The manifest format is the one build.sh writes (window.ARK_CLEANUP_DIST); a release adds a "release" object.
"""
import argparse
import datetime
import hashlib
import json
import os
import shutil
import sys

PREFIX = "window.ARK_CLEANUP_DIST = "
PLATFORMS = ("windows", "macos", "android")
NAMES = {"windows": "Windows", "macos": "macOS", "android": "Android"}
SIGNING = {
    "test": "throwaway test certificate (preview)",
    "signed": "code-signed",
    "unsigned": "unsigned (preview)",
    "ad-hoc": "ad-hoc, not notarised (preview)",
    "developer-id": "Developer ID",
    "upload-key": "signed with the upload key",
    "unknown": "unknown",
}
KIND = {
    "msi": "Installer (MSI)",
    "portable": "Portable (zip)",
    "msix": "Organisation MSIX",
    "test-cert": "Test signing certificate",
    "dmg": "Disk image (.dmg)",
    "app-zip": "ARK Cleanup.app (.zip)",
    "apk": "Android app (APK)",
    "apk-without-all-files": "Android app without All files access (APK)",
    "web-app-zip": "Android web app, to host yourself (zip)",
}


def fail(msg):
    sys.exit("release_manifest.py: " + msg)


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def read_js(path):
    text = open(path, encoding="utf-8").read()
    at = text.find(PREFIX)
    if at < 0:
        fail("%s does not hold %s..." % (path, PREFIX.strip()))
    return json.loads(text[at + len(PREFIX):].strip().rstrip(";"))


def mb(n):
    return "%.1f MB" % (n / 1048576) if n >= 1048576 else "%d KB" % max(1, round(n / 1024))


def assemble(a):
    base = "https://github.com/%s/releases/download/%s" % (a.repo, a.tag)
    parts = sorted(d for d in os.listdir(a.parts) if os.path.isfile(os.path.join(a.parts, d, "downloads.js")))
    if not parts:
        fail("no downloads.js in any folder under %s" % a.parts)
    assets = os.path.join(a.out, "assets")
    os.makedirs(assets, exist_ok=True)

    apps, files, seen = {}, [], set()
    for part in parts:
        root = os.path.join(a.parts, part)
        m = read_js(os.path.join(root, "downloads.js"))
        for platform, app in m.get("apps", {}).items():
            have = apps.setdefault(platform, {"versions": [], "signing": app.get("signing")})
            if have["signing"] != app.get("signing"):
                fail("%s is signed two ways (%s, %s)" % (platform, have["signing"], app.get("signing")))
            have["versions"] += [v for v in app.get("versions", []) if v not in have["versions"]]
        for f in m.get("files", []):
            if f["file"] in seen:
                fail("%s comes from two build jobs" % f["file"])
            seen.add(f["file"])
            src = os.path.join(root, f["platform"], f["file"])
            if not os.path.isfile(src):
                fail("%s is in %s/downloads.js but not in the artifact" % (f["file"], part))
            if sha256(src) != f["sha256"]:
                fail("%s does not match the SHA-256 its build recorded" % f["file"])
            shutil.copy2(src, os.path.join(assets, f["file"]))
            files.append(dict(f, href=base + "/" + f["file"]))
            print("%10s  %s" % (mb(f["bytes"]), f["file"]))

    if a.android_code and "android" in apps:
        apps["android"]["versionCode"] = int(a.android_code)
    missing = [p for p in PLATFORMS if p not in apps]
    if missing and not a.allow_partial:
        fail("no files for %s: a release carries all three apps" % ", ".join(missing))
    files.sort(key=lambda f: PLATFORMS.index(f["platform"]) if f["platform"] in PLATFORMS else 99)

    manifest = {
        "generated": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "release": {
            "tag": a.tag,
            "url": "https://github.com/%s/releases/tag/%s" % (a.repo, a.tag),
            "commit": a.commit,
            "sums": base + "/SHA256SUMS.txt",
        },
        "apps": {p: apps[p] for p in sorted(apps, key=lambda p: PLATFORMS.index(p) if p in PLATFORMS else 99)},
        "files": files,
    }
    with open(os.path.join(assets, "downloads.json"), "w", encoding="utf-8") as fh:
        json.dump(manifest, fh, indent=1)
        fh.write("\n")
    with open(os.path.join(assets, "SHA256SUMS.txt"), "w", encoding="utf-8") as fh:
        for f in files:
            fh.write("%s  %s\n" % (f["sha256"], f["file"]))

    lines = [
        "Every app works offline and sends nothing anywhere. Built by GitHub Actions from commit %s." % (a.commit or "?")[:12],
        "",
        "| App | Version | Signing |",
        "|---|---|---|",
    ]
    for p, app in manifest["apps"].items():
        # The Android row also lists the web app's version: the versionCode belongs to the APK's.
        apk = next((f["version"] for f in files if f["platform"] == p and f["kind"] == "apk"), None)
        version = ", ".join(v + (" (versionCode %d)" % app["versionCode"] if app.get("versionCode") and v == apk else "")
                            for v in app["versions"]) or "-"
        lines.append("| %s | %s | %s |" % (NAMES.get(p, p), version, SIGNING.get(app["signing"], app["signing"])))
    lines += ["", "### Files", "", "| File | What it is | Size | SHA-256 |", "|---|---|---|---|"]
    for f in files:
        what = KIND.get(f["kind"], f["kind"]) + (" · " + f["arch"] if f.get("arch") and f["kind"] != "test-cert" else "")
        lines.append("| `%s` | %s | %s | `%s…` |" % (f["file"], what, mb(f["bytes"]), f["sha256"][:16]))
    lines += [
        "",
        "Check a download: `shasum -a 256 -c SHA256SUMS.txt --ignore-missing` (macOS, Linux) or "
        "`Get-FileHash <file> -Algorithm SHA256` (Windows). `downloads.json` lists the same files for scripts.",
        "",
    ]
    with open(os.path.join(a.out, "notes.md"), "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines))
    print("%d files, %s in all -> %s" % (len(files), mb(sum(f["bytes"] for f in files)), assets))


def site(a):
    m = json.load(open(a.manifest, encoding="utf-8"))
    rel = m.get("release") or {}
    if a.href_base:
        b = a.href_base.rstrip("/")
        for f in m["files"]:
            f["href"] = b + "/" + f["file"]
        rel["sums"] = b + "/SHA256SUMS.txt"
    if a.no_release_link:
        rel.pop("url", None)
    if rel:
        m["release"] = rel
    os.makedirs(os.path.dirname(os.path.abspath(a.out_js)), exist_ok=True)
    with open(a.out_js, "w", encoding="utf-8") as fh:
        fh.write("/* Written by .github/workflows/publish-site.yml from release %s, read by index.html. "
                 "Do not edit by hand. */\n" % rel.get("tag", "?"))
        fh.write("%s%s;\n" % (PREFIX, json.dumps(m, indent=1)))
    print("%s: %d downloads from %s, linked at %s" % (a.out_js, len(m["files"]), rel.get("tag", "?"),
                                                     a.href_base or "the GitHub release"))


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("assemble")
    p.add_argument("parts")
    p.add_argument("out")
    p.add_argument("--tag", required=True)
    p.add_argument("--repo", required=True)
    p.add_argument("--commit", default="")
    p.add_argument("--allow-partial", action="store_true", help="accept a release without all three apps (testing)")
    p.add_argument("--android-code", default="", help="the Android app's versionCode, for the notes and the manifest")
    p.set_defaults(fn=assemble)
    p = sub.add_parser("site")
    p.add_argument("manifest")
    p.add_argument("out_js")
    p.add_argument("--href-base", default="")
    p.add_argument("--no-release-link", action="store_true")
    p.set_defaults(fn=site)
    a = ap.parse_args()
    a.fn(a)


if __name__ == "__main__":
    main()
