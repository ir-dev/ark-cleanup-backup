#!/bin/sh
# Takes a picture of every screen on the connected device or emulator, in light and dark.
#
#     tools/screenshots.sh
#
#   build/screenshots/        every screen, both themes: for looking them over after a change
#   store/screenshots/        the eight that go on the Play Store page (phone-1.png ... phone-8.png)
#
# Google Play wants pictures no taller than twice their width, so the display is set to
# 1080 x 1920 for the run and put back afterwards. The status bar is put in Android's demo mode,
# so every picture shows the same clock and a full battery.
set -e
cd "$(dirname "$0")/.."
PKG=co.immanuel.arkcleanup.debug
restore() {
  adb shell wm size reset >/dev/null 2>&1 || true
  adb shell am broadcast -a com.android.systemui.demo -e command exit >/dev/null 2>&1 || true
}
trap restore EXIT
./gradlew -q :app:installDebug :app:installDebugAndroidTest
adb shell wm size 1080x1920
adb shell settings put global sysui_demo_allowed 1
adb shell am broadcast -a com.android.systemui.demo -e command enter >/dev/null
adb shell am broadcast -a com.android.systemui.demo -e command clock -e hhmm 0900 >/dev/null
adb shell am broadcast -a com.android.systemui.demo -e command battery -e level 100 -e plugged false >/dev/null
adb shell am broadcast -a com.android.systemui.demo -e command notifications -e visible false >/dev/null
adb shell am broadcast -a com.android.systemui.demo -e command network -e wifi show -e level 4 >/dev/null
adb shell am instrument -w -e shots 1 -e class co.immanuel.arkcleanup.Screenshots $PKG.test/androidx.test.runner.AndroidJUnitRunner
rm -rf build/screenshots && mkdir -p build/screenshots store/screenshots
adb pull /sdcard/Android/data/$PKG/files/shots/. build/screenshots/ >/dev/null
n=1
for shot in 02-result 03-cards 04-list 05-confirm 07-manage 09-browser 18-duplicates 13-care; do
  cp "build/screenshots/light-$shot.png" "store/screenshots/phone-$n.png"
  n=$((n + 1))
done
echo "every screen: build/screenshots ($(ls build/screenshots | wc -l | tr -d ' ') pictures)"
echo "for the store: store/screenshots ($(ls store/screenshots | wc -l | tr -d ' ') pictures)"
