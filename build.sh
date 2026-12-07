#!/usr/bin/env bash
# Builds every ARK Cleanup app and collects the files people download in dist/ (what index.html links to).
#
#   ./build.sh                          all four: windows, macos, android, web
#   ./build.sh macos android            only those
#   ./build.sh --test-sign windows      sign the Windows files with a throwaway self-signed certificate (subject from
#                                       win-cleanup/packaging/msix/identity.json), shipped as a .cer; the key is deleted after
#   ./build.sh --collect                build nothing: take what each app's own dist/ already holds, rewrite the manifest
#   ./build.sh --skip-tests ...         skip the test suites that run before the Windows, Mac and web builds
#                                       (the Android release script always runs its checks: it refuses to skip them)
#
# dist/
#   windows/   ARK-Cleanup-<v>-x64.msi / -arm64.msi, -portable.zip per arch, organisation .msix per arch (+ test .cer)
#   macos/     ARK-Cleanup-<v>-<arch>.dmg and .zip
#   android/   ark-cleanup-<v>.apk, ark-cleanup-<v>-without-all-files.apk, ark-cleanup-web-app-<v>.zip (the PWA, for any HTTPS host)
#   SHA256SUMS.txt   downloads.js (read by index.html)   README.txt
#
# Each app keeps its own build script and its own dist/, unchanged. This script runs them and hard-links the downloadable
# files here, so nothing is stored twice. Left out on purpose (they are uploads, not downloads, and stay in the app's own
# dist/): the Microsoft Store MSIX (Partner Center signs it), the Google Play bundle (.aab) and its mapping.txt.
#
# Runs on macOS (the Mac app can only be built on a Mac). Each app needs its own tools:
#   windows  .NET 10 SDK, brew install msitools osslsigncode   (signing: ARK_CLEANUP_PFX + ARK_CLEANUP_PFX_PASSWORD, see win-cleanup/RELEASE.md)
#   macos    uv                                                (signing: CODESIGN_IDENTITY, see mac-cleanup/README.md)
#   android  Android SDK 36 + JDK 17, signing set up           (android-cleanup/android-app/RELEASE.md, "Before the first upload")
#   web      node 20+ (tests), zip
# On Windows itself, use build.ps1 (same targets and dist/, via win-cleanup/packaging/build.ps1; no macos build).
set -euo pipefail

ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DIST=$ROOT/dist
cd "$ROOT"

collect_only=0; test_sign=0; skip_tests=0; targets=""
for arg in "$@"; do
  case "$arg" in
    --collect) collect_only=1 ;;
    --test-sign) test_sign=1 ;;
    --skip-tests) skip_tests=1 ;;
    windows|macos|android|web) targets="$targets $arg" ;;
    -h|--help) sed -n '2,/^set -euo/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) echo "build.sh: unknown argument '$arg' (try --help)" >&2; exit 2 ;;
  esac
done
[ -n "$targets" ] || targets=" windows macos android web"

step() { printf '\n\033[1m== %s\033[0m\n' "$*"; }
want() { case "$targets " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }
link() { ln -f "$1" "$2/" 2>/dev/null || cp -p "$1" "$2/"; }   # a hard link, or a copy across volumes

# ------------------------------------------------------------------------------------------------------------- Windows
make_test_cert() {   # exports ARK_CLEANUP_CERT, ARK_CLEANUP_KEY, ARK_CLEANUP_CA, ARK_CLEANUP_SIGNER for win-cleanup/packaging/mac/build.sh
  local publisher subj
  publisher=$(python3 -c "import json; print(json.load(open('packaging/msix/identity.json'))['enterprise']['publisher'])")
  subj="/$(printf '%s' "$publisher" | sed 's/, */\//g')"
  CERT_DIR=$(mktemp -d)
  trap 'rm -rf "$CERT_DIR"' EXIT                    # the private key never outlives this build
  cat > "$CERT_DIR/openssl.cnf" <<'EOF'
[req]
distinguished_name = dn
x509_extensions = codesign
[dn]
[codesign]
basicConstraints = critical, CA:FALSE
keyUsage = critical, digitalSignature
extendedKeyUsage = codeSigning
subjectKeyIdentifier = hash
EOF
  openssl req -x509 -newkey rsa:3072 -nodes -sha256 -days 30 -subj "$subj" -config "$CERT_DIR/openssl.cnf" \
    -keyout "$CERT_DIR/key.pem" -out "$CERT_DIR/cert.pem" 2>/dev/null
  chmod 600 "$CERT_DIR/key.pem"
  export ARK_CLEANUP_CERT="$CERT_DIR/cert.pem" ARK_CLEANUP_KEY="$CERT_DIR/key.pem" ARK_CLEANUP_CA="$CERT_DIR/cert.pem"
  export ARK_CLEANUP_SIGNER="$publisher (TEST certificate, self-signed, 30 days)"
  echo "Signing with a throwaway TEST certificate: $publisher (its key is deleted when this build ends)"
}

build_windows() {
  cd "$ROOT/win-cleanup"
  local v src f
  v=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)
  if [ "$collect_only" = 0 ]; then
    step "Windows $v: win-cleanup/packaging/mac/build.sh"
    [ "$skip_tests" = 1 ] && export ARK_CLEANUP_SKIP_TESTS=1
    if [ "$test_sign" = 1 ] && [ -z "${ARK_CLEANUP_PFX:-}${ARK_CLEANUP_CERT:-}" ]; then make_test_cert; fi
    packaging/mac/build.sh
  fi
  src=dist/$v
  [ -d "$src" ] || { echo "win-cleanup/$src does not exist: build it first (./build.sh windows)" >&2; return 1; }
  rm -rf "$DIST/windows"; mkdir -p "$DIST/windows"
  for f in "$src"/ARK-Cleanup-"$v"-*.msi "$src"/ARK-Cleanup-"$v"-*-portable.zip "$src"/ARK-Cleanup-"$v"-x64.msix \
           "$src"/ARK-Cleanup-"$v"-arm64.msix "$src"/ARK-Cleanup-TEST-signing-certificate.cer; do
    [ -f "$f" ] && link "$f" "$DIST/windows"
  done
  return 0
}

# --------------------------------------------------------------------------------------------------------------- macOS
build_macos() {
  cd "$ROOT/mac-cleanup"
  local v f
  v=$(sed -n 's/^__version__ = "\(.*\)"/\1/p' ark_cleanup/__init__.py)
  if [ "$collect_only" = 0 ]; then
    [ "$(uname -s)" = Darwin ] || { echo "The Mac app can only be built on macOS." >&2; return 1; }
    if [ "$skip_tests" = 0 ]; then step "macOS $v: tests (system python3, the oldest Python the app supports)"; python3 -m unittest discover -s tests; fi
    step "macOS $v: mac-cleanup/packaging/macos/build.sh"
    packaging/macos/build.sh
  fi
  rm -rf "$DIST/macos"; mkdir -p "$DIST/macos"
  for f in dist/macos/ARK-Cleanup-"$v"-*.dmg dist/macos/ARK-Cleanup-"$v"-*.zip; do [ -f "$f" ] && link "$f" "$DIST/macos"; done
  ls "$DIST"/macos/*.dmg >/dev/null 2>&1 || { echo "mac-cleanup/dist/macos has no ARK-Cleanup-$v disk image: build it first (./build.sh macos)" >&2; return 1; }
}

# ------------------------------------------------------------------------------------------------- Android (native app)
build_android() {
  cd "$ROOT/android-cleanup/android-app"
  local v code f
  v=$(sed -n 's/.*versionName = "\(.*\)".*/\1/p' app/build.gradle.kts | head -1)
  code=$(printf '%s' "${ARK_CLEANUP_VERSION_CODE:-}" | tr -d '[:space:]')   # set by the release workflow
  [ -n "$code" ] || code=$(sed -n 's/.*versionCode = \([0-9][0-9]*\).*/\1/p' app/build.gradle.kts | head -1)
  if [ "$collect_only" = 0 ]; then
    step "Android $v ($code): android-cleanup/android-app/tools/release.sh"
    tools/release.sh
    step "Android $v ($code) without All files access: tools/release.sh --without-all-files"
    tools/release.sh --without-all-files
  fi
  mkdir -p "$DIST/android"; rm -f "$DIST"/android/ark-cleanup-[0-9]*.apk
  for f in "dist/$v-$code/ark-cleanup-$v.apk" "dist/$v-$code-without-all-files/ark-cleanup-$v-without-all-files.apk"; do
    [ -f "$f" ] && link "$f" "$DIST/android"
  done
  [ -f "$DIST/android/ark-cleanup-$v.apk" ] || { echo "android-app/dist/$v-$code has no APK: build it first (./build.sh android)" >&2; return 1; }
}

# ------------------------------------------------------------------------------------------------- Android (the web app)
build_web() {
  cd "$ROOT/android-cleanup/pwa-app"
  local v
  v=$(sed -n 's/.*VERSION = "\(.*\)".*/\1/p' app/js/version.js)
  if [ "$collect_only" = 0 ] && [ "$skip_tests" = 0 ]; then step "Web app $v: tests"; node --test tests/*.test.mjs; fi
  step "Web app $v: android-cleanup/pwa-app/app -> ark-cleanup-web-app-$v.zip"
  mkdir -p "$DIST/android"; rm -f "$DIST"/android/ark-cleanup-web-app-*.zip
  (cd app && zip -qrX "$DIST/android/ark-cleanup-web-app-$v.zip" . -x '.DS_Store' '*/.DS_Store')
}

# ------------------------------------------------------------------------------------------------------------- the run
mkdir -p "$DIST"
done_ok=""; failed=""
for t in windows macos android web; do
  want "$t" || continue
  set +e
  ( set -e; "build_$t" )
  status=$?
  set -e
  if [ "$status" = 0 ]; then done_ok="$done_ok $t"; else failed="$failed $t"; echo "!! $t failed (exit $status); going on with the others" >&2; fi
done

step "Manifest: dist/SHA256SUMS.txt, dist/downloads.js, dist/README.txt"
python3 - "$ROOT" <<'PY'
import datetime, hashlib, json, os, re, subprocess, sys

root = sys.argv[1]
dist = os.path.join(root, "dist")
# (platform, file pattern, kind) — index.html shows each kind as its own download.
KINDS = [
    ("windows", r"ARK-Cleanup-(?P<v>\d+\.\d+\.\d+)-(?P<arch>x64|arm64)\.msi", "msi"),
    ("windows", r"ARK-Cleanup-(?P<v>\d+\.\d+\.\d+)-(?P<arch>x64|arm64)-portable\.zip", "portable"),
    ("windows", r"ARK-Cleanup-(?P<v>\d+\.\d+\.\d+)-(?P<arch>x64|arm64)\.msix", "msix"),
    ("windows", r"ARK-Cleanup-TEST-signing-certificate\.cer", "test-cert"),
    ("macos", r"ARK-Cleanup-(?P<v>\d+\.\d+\.\d+)-(?P<arch>arm64|x86_64|universal2)\.dmg", "dmg"),
    ("macos", r"ARK-Cleanup-(?P<v>\d+\.\d+\.\d+)-(?P<arch>arm64|x86_64|universal2)\.zip", "app-zip"),
    ("android", r"ark-cleanup-(?P<v>\d+\.\d+\.\d+)\.apk", "apk"),
    ("android", r"ark-cleanup-(?P<v>\d+\.\d+\.\d+)-without-all-files\.apk", "apk-without-all-files"),
    ("android", r"ark-cleanup-web-app-(?P<v>\d+\.\d+\.\d+)\.zip", "web-app-zip"),
]

def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()

def signing(platform):
    if platform == "windows":
        for name in sorted(os.listdir(os.path.join(dist, "windows"))):
            m = re.match(r"ARK-Cleanup-(\d+\.\d+\.\d+)-", name)
            if m:
                readme = os.path.join(root, "win-cleanup", "dist", m.group(1), "README.txt")
                if os.path.exists(readme):
                    for line in open(readme, encoding="utf-8"):
                        if line.startswith("Signed:"):
                            text = line.split(":", 1)[1].strip()
                            return "test" if "TEST" in text else ("signed" if text.startswith("yes") else "unsigned")
        return "unsigned"
    if platform == "macos":
        app = os.path.join(root, "mac-cleanup", "dist", "macos", "ARK Cleanup.app")
        try:
            out = subprocess.run(["codesign", "-dv", app], capture_output=True, text=True).stderr
        except OSError:
            return "unknown"
        if "Signature=adhoc" in out:
            return "ad-hoc"
        return "developer-id" if "Authority=Developer ID Application" in out else "unknown"
    return "upload-key"   # android-app/tools/release.sh refuses to produce an unsigned build

files, apps = [], {}
for platform in ("windows", "macos", "android"):
    folder = os.path.join(dist, platform)
    if not os.path.isdir(folder):
        continue
    for name in sorted(os.listdir(folder)):
        for plat, pattern, kind in KINDS:
            m = re.fullmatch(pattern, name)
            if plat == platform and m:
                path = os.path.join(folder, name)
                st = os.stat(path)
                entry = {
                    "platform": platform, "kind": kind, "file": name, "href": "dist/%s/%s" % (platform, name),
                    "version": m.groupdict().get("v"), "arch": m.groupdict().get("arch"),
                    "bytes": st.st_size, "sha256": sha256(path),
                    "built": datetime.datetime.fromtimestamp(st.st_mtime, datetime.timezone.utc).strftime("%Y-%m-%d"),
                }
                files.append(entry)
                app = apps.setdefault(platform, {"versions": [], "signing": signing(platform)})
                if entry["version"] and entry["version"] not in app["versions"]:
                    app["versions"].append(entry["version"])
                break

manifest = {"generated": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "apps": apps, "files": files}
with open(os.path.join(dist, "downloads.js"), "w", encoding="utf-8") as f:
    f.write("/* Written by build.sh: the files in dist/, read by index.html. Do not edit by hand. */\n")
    f.write("window.ARK_CLEANUP_DIST = %s;\n" % json.dumps(manifest, indent=1))
with open(os.path.join(dist, "SHA256SUMS.txt"), "w", encoding="utf-8") as f:
    for e in files:
        f.write("%s  %s/%s\n" % (e["sha256"], e["platform"], e["file"]))

about = {
    "msi": "Windows installer, per machine (msiexec /i ... /qn for a silent install)",
    "portable": "Windows, no install: unzip anywhere and run ArkCleanup.exe (ark-cleanup-cli.exe for scripts)",
    "msix": "Windows organisation MSIX (Intune / App Installer); Windows installs it only if it trusts the signing certificate",
    "test-cert": "the throwaway TEST certificate the Windows files are signed with: import into Local Machine > Trusted People to sideload the MSIX",
    "dmg": "macOS disk image: open it and drag ARK Cleanup to Applications",
    "app-zip": "macOS: the same ARK Cleanup.app, zipped",
    "apk": "Android 8.0+, install directly on the phone (the full app, with All files access)",
    "apk-without-all-files": "Android 8.0+, the same app without the All files access permission (folders you pick instead)",
    "web-app-zip": "ARK Cleanup for Android as a web app (PWA): put the contents on any HTTPS host",
}
with open(os.path.join(dist, "README.txt"), "w", encoding="utf-8") as f:
    f.write("ARK Cleanup downloads, collected by build.sh on %s. Checksums: SHA256SUMS.txt (shasum -a 256 -c SHA256SUMS.txt).\n\n" % manifest["generated"][:10])
    for e in files:
        f.write("%-58s %8.1f MB  %s\n" % (e["platform"] + "/" + e["file"], e["bytes"] / 1048576, about[e["kind"]]))
    f.write("\nOpen ../index.html for what each app does. Every app works offline and sends nothing anywhere.\n")

for e in files:
    print("%8.1f MB  dist/%s/%s" % (e["bytes"] / 1048576, e["platform"], e["file"]))
for platform, app in apps.items():
    print("%-8s %s  signing: %s" % (platform, ", ".join(app["versions"]), app["signing"]))
PY

echo
[ -n "$done_ok" ] && echo "Built:$done_ok"
if [ -n "$failed" ]; then echo "FAILED:$failed" >&2; exit 1; fi
echo "Open index.html: every download is linked from it."
