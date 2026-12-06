#!/bin/sh
# Builds a release the way RELEASE.md describes, checks it, and keeps the result:
#
#     tools/release.sh                         the app as designed, with "All files access"
#     tools/release.sh --without-all-files     the same app without that permission, in case Google Play refuses it
#
#   dist/<version>-<code>/ark-cleanup-<version>.aab     what is uploaded to Google Play
#   (the second build goes to dist/<version>-<code>-without-all-files/, its files named likewise)
#   dist/<version>-<code>/ark-cleanup-<version>.apk     the same code as one file, for trying on a phone
#   dist/<version>-<code>/mapping.txt               turns a crash report from Play back into real names: keep it with the release
#   dist/<version>-<code>/SHA256SUMS
#
# It refuses to produce an unsigned build: signing must be set up first (RELEASE.md, "Before the
# first upload"). With a phone or emulator connected it also runs the device tests and walks the
# release build through its screens; without one it says so and skips those two steps.
set -e
cd "$(dirname "$0")/.."
BT="${ANDROID_HOME:-$HOME/Library/Android/sdk}/build-tools/36.1.0"
# -PrequireSigning: Gradle stops at once when it cannot find the upload key (app/build.gradle.kts).
FLAVOUR=""
ARGS="-PrequireSigning"
if [ "$1" = "--without-all-files" ]; then FLAVOUR="-without-all-files"; ARGS="$ARGS -PwithoutAllFiles"; fi
VERSION=$(sed -n 's/.*versionName = "\(.*\)".*/\1/p' app/build.gradle.kts | head -1)
# The release workflow sets the versionCode (ARK_CLEANUP_VERSION_CODE, from the release tag); otherwise the file's.
CODE=$(printf '%s' "${ARK_CLEANUP_VERSION_CODE:-}" | tr -d '[:space:]')
[ -n "$CODE" ] || CODE=$(sed -n 's/.*versionCode = \([0-9][0-9]*\).*/\1/p' app/build.gradle.kts | head -1)
OUT="dist/$VERSION-$CODE$FLAVOUR"
DEVICE=$(adb devices 2>/dev/null | awk 'NR > 1 && $2 == "device"' | wc -l | tr -d ' ')

echo "== ARK Cleanup $VERSION ($CODE)$FLAVOUR: checks"
./gradlew -q $ARGS lintRelease testDebugUnitTest
if [ "$DEVICE" != "0" ]; then ./gradlew -q $ARGS connectedDebugAndroidTest; else echo "   no phone or emulator connected: device tests skipped"; fi

echo "== build"
./gradlew -q $ARGS bundleRelease assembleRelease
AAB=app/build/outputs/bundle/release/app-release.aab
APK=app/build/outputs/apk/release/app-release.apk
"$BT/apksigner" verify "$APK" || { echo "The APK is not signed." >&2; exit 1; }
jarsigner -verify "$AAB" | grep -q "jar verified" || { echo "The bundle is not signed." >&2; exit 1; }
"$BT/zipalign" -c -P 16 4 "$APK" || { echo "The APK is not aligned for 16 KB pages." >&2; exit 1; }
BUILT=$("$BT/aapt2" dump badging "$APK" | sed -n "s/^package: .* versionCode='\([0-9]*\)'.*/\1/p")
[ "$BUILT" = "$CODE" ] || { echo "The APK's versionCode is '$BUILT', not $CODE." >&2; exit 1; }
# The permission list, exactly as tools/permissions.txt has it (with each max SDK): one more or one fewer stops here.
WANT=$(mktemp); GOT=$(mktemp)
sed -e 's/#.*//' -e '/^[[:space:]]*$/d' tools/permissions.txt \
  | awk -v full="$([ -z "$FLAVOUR" ] && echo 1)" '$0 !~ / all-files/ || full { m = ""; for (i = 2; i <= NF; i++) if ($i ~ /^max=/) m = " " $i; print $1 m }' \
  | sed "s/{package}/co.immanuel.arkcleanup/" | sort > "$WANT"
"$BT/aapt2" dump permissions "$APK" \
  | sed -n "s/^uses-permission: name='\([^']*\)'\(.*maxSdkVersion='\([0-9]*\)'\)\{0,1\}.*/\1 max=\3/p" \
  | sed 's/ max=$//' | sort > "$GOT"
if ! cmp -s "$WANT" "$GOT"; then
  echo "The build's permissions are not the ones in tools/permissions.txt (< listed, > in the build):" >&2
  diff "$WANT" "$GOT" >&2; rm -f "$WANT" "$GOT"; exit 1
fi
rm -f "$WANT" "$GOT"
# The build that was asked for is the build that came out.
if "$BT/aapt2" dump permissions "$APK" | grep -q "MANAGE_EXTERNAL_STORAGE"; then HAS=yes; else HAS=no; fi
if [ -n "$FLAVOUR" ] && [ "$HAS" = yes ]; then echo "This build still asks for All files access." >&2; exit 1; fi
if [ -z "$FLAVOUR" ] && [ "$HAS" = no ]; then echo "This build is missing the All files access permission." >&2; exit 1; fi

if [ "$DEVICE" != "0" ]; then echo "== walk-through of the release build"; python3 tools/smoke_release.py "$APK"; else echo "   no phone or emulator connected: walk-through skipped"; fi

mkdir -p "$OUT"
NAME="ark-cleanup-$VERSION$FLAVOUR"
rm -f "$OUT"/*
cp "$AAB" "$OUT/$NAME.aab"
cp "$APK" "$OUT/$NAME.apk"
cp app/build/outputs/mapping/release/mapping.txt "$OUT/mapping.txt"
(cd "$OUT" && shasum -a 256 "$NAME.aab" "$NAME.apk" mapping.txt > SHA256SUMS)
echo "== done: $OUT"
ls -l "$OUT" | awk 'NR > 1 { print "   " $5, $9 }'
echo "   signed by: $("$BT/apksigner" verify --print-certs "$APK" | sed -n 's/^Signer #1 certificate DN: //p')"
echo "   upload: $OUT/$NAME.aab"
