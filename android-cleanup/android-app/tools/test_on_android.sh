#!/bin/sh
# Runs the device tests, and the walk-through of the release build, on other Android versions,
# without adding anything to your Android SDK or to Android Studio's list of devices.
#
#     tools/test_on_android.sh 26            # the oldest Android the app accepts
#     tools/test_on_android.sh 28 30 33      # one after the other
#     BOTH=1 tools/test_on_android.sh 30 35                # both builds on each version, one start of the emulator each
#     WITHOUT_ALL_FILES=1 tools/test_on_android.sh 30 35   # only the build without "All files access"
#     KEEP=1 tools/test_on_android.sh 29     # keep the downloaded image for next time
#     HOLD=1 tools/test_on_android.sh 35     # leave the last emulator running afterwards, to look at a failure (adb emu kill ends it)
#
# For each version it downloads Google's plain Android image (330 to 770 MB) into
# build/emulators/, starts it without a window, runs ./gradlew connectedDebugAndroidTest and
# tools/smoke_release.py against it, shuts it down and deletes the image again. One at a time:
# an emulator and a build together are heavy on memory. The release APKs it walks through are the
# ones tools/release.sh left in dist/.
#
# Apple-silicon Macs only (the images are arm64). Nothing else may be connected while it runs,
# so the tests cannot land on your own phone by mistake. On battery it stops below 20%.
set -e
cd "$(dirname "$0")/.."
SDK="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
WORK="$PWD/build/emulators"
[ "$(uname -m)" = "arm64" ] || { echo "This needs an Apple-silicon Mac: the images it fetches are arm64." >&2; exit 1; }
[ $# -gt 0 ] || { echo "Which Android? Give API levels, for example: tools/test_on_android.sh 26 29 33" >&2; exit 1; }
if adb devices | awk 'NR > 1 && $2 == "device"' | grep -q .; then
  echo "A phone or emulator is already connected. Disconnect it (adb emu kill for an emulator) and run this again." >&2; exit 1
fi
rev() { case "$1" in 26) echo 02;; 27) echo 02;; 28) echo 02;; 29) echo 08;; 30) echo 02;; 31) echo 03;; 32) echo 02;; 33) echo 02;; 34) echo 04;; 35) echo 02;; *) echo "";; esac; }
APK_FULL=$(ls -t dist/*/ark-cleanup-*.apk 2>/dev/null | grep -v -- "-without-all-files" | head -1)
APK_FOLDERS=$(ls -t dist/*-without-all-files/ark-cleanup-*.apk 2>/dev/null | head -1)
if [ -n "$BOTH" ]; then BUILDS="full folders"; elif [ -n "$WITHOUT_ALL_FILES" ]; then BUILDS="folders"; else BUILDS="full"; fi
SUMMARY=""
BAD=0
for LAST in "$@"; do :; done   # the last version asked for

# Downloads a large file, carrying on from what is already there each time the connection drops.
# (curl's own --retry starts again from nothing, which never finishes on a line that drops often.)
fetch() {
  want=$(curl -fsSIL "$1" | awk 'tolower($1) == "content-length:" { n = $2 } END { gsub(/\r/, "", n); print n }')
  [ -n "$want" ] || return 1
  tries=0
  while :; do
    have=0
    [ -f "$2" ] && have=$(wc -c < "$2" | tr -d ' ')
    [ "$have" -ge "$want" ] && return 0
    tries=$((tries + 1))
    [ $tries -le 60 ] || return 1
    curl -fsS -C - -o "$2" "$1" 2>/dev/null || sleep 2
  done
}

stop_emulator() { adb emu kill >/dev/null 2>&1 || true; n=0; while pgrep -f "qemu-system.*ark-cleanup-api" >/dev/null && [ $n -lt 20 ]; do sleep 1; n=$((n + 1)); done; }
trap stop_emulator EXIT

# One build on the emulator that is running: the device tests, then the walk-through of its release APK.
run_build() {
  if [ "$1" = "folders" ]; then ARGS="-PwithoutAllFiles"; APK="$APK_FOLDERS"; WHAT="build without All files access"; else ARGS=""; APK="$APK_FULL"; WHAT="normal build"; fi
  echo "   -- $WHAT"
  RESULT="device tests passed"
  ./gradlew -q $ARGS connectedDebugAndroidTest >/dev/null 2>&1 || { RESULT="DEVICE TESTS FAILED"; BAD=1; }
  python3 tools/test_results.py device | sed 's/^/   /' || true
  if [ -n "$APK" ]; then
    if python3 tools/smoke_release.py "$APK" > "$WORK/$NAME-$1-smoke.log" 2>&1; then
      RESULT="$RESULT, release walk-through passed"
    else
      RESULT="$RESULT, RELEASE WALK-THROUGH FAILED"; BAD=1; tail -4 "$WORK/$NAME-$1-smoke.log" | sed 's/^/   /'
    fi
    adb uninstall co.immanuel.arkcleanup >/dev/null 2>&1 || true
  else
    RESULT="$RESULT, no release APK to walk through (run tools/release.sh first)"
  fi
  SUMMARY="$SUMMARY\n   Android $VERSION (API $API), $WHAT: $RESULT"
}

for API in "$@"; do
  # On battery, stop before a laptop is run flat: each version is a download and several minutes of emulator.
  if pmset -g batt 2>/dev/null | grep -q "discharging"; then
    LEVEL=$(pmset -g batt | sed -n 's/.*[^0-9]\([0-9][0-9]*\)%.*/\1/p' | head -1)
    if [ -n "$LEVEL" ] && [ "$LEVEL" -lt 20 ]; then
      SUMMARY="$SUMMARY\n   API $API: NOT RUN, the battery is at $LEVEL% and not charging"; BAD=1; continue
    fi
  fi
  REV=$(rev "$API")
  [ -n "$REV" ] || { echo "No image known for API $API (known: 26 to 35)." >&2; exit 1; }
  IMG="$WORK/img$API"
  NAME="ark-cleanup-api$API"
  echo "== Android API $API"
  if [ ! -f "$IMG/arm64-v8a/system.img" ]; then
    mkdir -p "$IMG"
    echo "   downloading the image"
    if ! fetch "https://dl.google.com/android/repository/sys-img/android/arm64-v8a-${API}_r${REV}.zip" "$IMG/sys.zip" \
        || ! (cd "$IMG" && unzip -q -o sys.zip && rm sys.zip); then
      rm -rf "$IMG"
      echo "   the image could not be downloaded" >&2
      SUMMARY="$SUMMARY\n   API $API: NOT RUN, the image could not be downloaded"; BAD=1; continue
    fi
  fi
  rm -rf "$WORK/avd/$NAME.avd"
  mkdir -p "$WORK/avd/$NAME.avd"
  printf 'avd.ini.encoding=UTF-8\npath=%s\ntarget=android-%s\n' "$WORK/avd/$NAME.avd" "$API" > "$WORK/avd/$NAME.ini"
  printf 'AvdId=%s\nPlayStore.enabled=false\nabi.type=arm64-v8a\navd.ini.encoding=UTF-8\nhw.cpu.arch=arm64\nhw.cpu.ncore=2\nhw.lcd.density=420\nhw.lcd.width=1080\nhw.lcd.height=1920\nhw.ramSize=2048\nhw.keyboard=yes\nhw.gpu.enabled=yes\nhw.gpu.mode=auto\nhw.sdCard=yes\nsdcard.size=512M\nhw.camera.back=emulated\nhw.camera.front=emulated\nimage.sysdir.1=%s/arm64-v8a/\ntag.id=default\ntag.display=\n' "$NAME" "$IMG" > "$WORK/avd/$NAME.avd/config.ini"
  ANDROID_AVD_HOME="$WORK/avd" nohup "$SDK/emulator/emulator" -avd "$NAME" -sysdir "$IMG/arm64-v8a" -no-window -no-audio -no-boot-anim -no-snapshot -memory 2048 -partition-size 3072 > "$WORK/$NAME.log" 2>&1 &
  n=0
  until [ "$(adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = "1" ]; do
    n=$((n + 1))
    if [ $n -gt 150 ]; then echo "   it did not start within five minutes; see $WORK/$NAME.log" >&2; break; fi
    sleep 2
  done
  if [ "$(adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" != "1" ]; then
    SUMMARY="$SUMMARY\n   API $API: the emulator did not start"; BAD=1; stop_emulator; continue
  fi
  sleep 5   # the launcher and the package manager settle
  VERSION=$(adb shell getprop ro.build.version.release | tr -d '\r')
  for scale in window_animation_scale transition_animation_scale animator_duration_scale; do adb shell settings put global $scale 0; done
  for BUILD in $BUILDS; do run_build "$BUILD"; done
  if [ -n "$HOLD" ] && [ "$API" = "$LAST" ]; then
    trap - EXIT
    SUMMARY="$SUMMARY\n   the Android $VERSION emulator is still running, with the image in $IMG: end it with adb emu kill"
    break
  fi
  stop_emulator
  rm -rf "$WORK/avd/$NAME.avd" "$WORK/avd/$NAME.ini"
  [ -n "$KEEP" ] || rm -rf "$IMG"
done
printf "== summary$SUMMARY\n"
exit $BAD
