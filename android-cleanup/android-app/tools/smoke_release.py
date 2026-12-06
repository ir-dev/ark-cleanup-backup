#!/usr/bin/env python3
"""A last look at the release build before it is uploaded: install it on the connected phone or
emulator, walk through the main screens by tapping what a person would tap, and fail loudly if
anything is missing or the app crashed. Standard library only.

    python3 tools/smoke_release.py                      # uses app/build/outputs/apk/release/app-release.apk
    python3 tools/smoke_release.py path/to/app.apk
    python3 tools/smoke_release.py app/build/outputs/apk/debug/app-debug.apk co.immanuel.arkcleanup.debug
    python3 tools/smoke_release.py --installed          # walk the copy that is already on the device (say, one installed from the bundle)

It only uses the sample files, so none of the phone's own files are touched. It does remove any
copy of ARK Cleanup that is already on the device first (its settings and its bin go with it), so that
every run starts the same way. The minified release build is
what people get from the store; the test suites run on the debug build, so this is the check that
shrinking did not break a screen.
"""
import os
import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

HERE = os.path.dirname(os.path.abspath(__file__))
ARGS = [a for a in sys.argv[1:] if a != "--installed"]
INSTALLED = "--installed" in sys.argv[1:]   # do not install anything: walk what is on the device, after clearing its data
APK = ARGS[0] if ARGS else os.path.join(HERE, "..", "app", "build", "outputs", "apk", "release", "app-release.apk")
PKG = ARGS[1] if len(ARGS) > 1 else "co.immanuel.arkcleanup"   # pass co.immanuel.arkcleanup.debug to walk a debug build


def adb(*args, check=True):
    r = subprocess.run(["adb"] + list(args), capture_output=True, text=True)
    if check and r.returncode != 0:
        sys.exit("adb %s failed: %s" % (" ".join(args), r.stderr.strip() or r.stdout.strip()))
    return r.stdout


def listed_permissions(sdk, all_files):
    """tools/permissions.txt as this device should see it: Android leaves out a max=N line above API N."""
    out = set()
    with open(os.path.join(HERE, "permissions.txt")) as f:
        for line in f:
            words = line.split("#")[0].split()
            if not words:
                continue
            top = [int(w[4:]) for w in words[1:] if w.startswith("max=")]
            if (top and sdk > top[0]) or ("all-files" in words[1:] and not all_files):
                continue
            out.add(words[0].replace("{package}", PKG))
    return out


def requested_permissions(dump):
    """The "requested permissions:" block of `dumpsys package`."""
    out, depth = set(), None
    for line in dump.splitlines():
        indent = len(line) - len(line.lstrip())
        if depth is None:
            if line.strip() == "requested permissions:":
                depth = indent
            continue
        if not line.strip() or indent <= depth:
            break
        out.add(line.strip().split(":")[0].split(",")[0].strip())
    return out


def nodes():
    """Everything on screen with a text or a description: [(label, x, y)]."""
    for _ in range(5):
        adb("shell", "uiautomator", "dump", "/sdcard/window_dump.xml", check=False)
        xml = adb("shell", "cat", "/sdcard/window_dump.xml", check=False)
        if xml.strip().startswith("<?xml"):
            break
        time.sleep(0.5)
    else:
        return []
    out = []
    for n in ET.fromstring(xml).iter("node"):
        label = n.get("text") or n.get("content-desc") or ""
        m = re.match(r"\[(\d+),(\d+)\]\[(\d+),(\d+)\]", n.get("bounds", ""))
        if label and m:
            x1, y1, x2, y2 = map(int, m.groups())
            out.append((label, (x1 + x2) // 2, (y1 + y2) // 2))
    return out


def find(text, exact=False):
    for label, x, y in nodes():
        if label == text or (not exact and text in label):
            return x, y
    return None


def expect(text, seconds=20):
    end = time.time() + seconds
    tries = 0
    while time.time() < end:
        if find(text):
            print("  ok   ", text)
            return
        tries += 1
        if tries % 4 == 0:   # on a short screen the line may have scrolled off the top
            adb("shell", "input", "swipe", "540", "700", "540", "1500", "200")
        time.sleep(0.5)
    crashed()
    sys.exit("  MISSING: “%s” never appeared. On screen: %s" % (text, " | ".join(l for l, _, _ in nodes())[:600]))


def tap(text, exact=False, scroll=True):
    for _ in range(12):
        at = find(text, exact)
        if at:
            adb("shell", "input", "tap", str(at[0]), str(at[1]))
            time.sleep(0.6)
            return
        if not scroll:
            break
        adb("shell", "input", "swipe", "540", "1500", "540", "900", "250")
        time.sleep(0.5)
    sys.exit("  MISSING: nothing to tap called “%s”" % text)


def crashed():
    log = adb("logcat", "-d", "-s", "AndroidRuntime:E", check=False)
    if PKG in log and "FATAL EXCEPTION" in log:
        sys.exit("  CRASH:\n" + "\n".join(log.splitlines()[-25:]))


def main():
    if INSTALLED:
        print("walking the copy of", PKG, "that is on the device")
        adb("shell", "pm", "clear", PKG)
    else:
        if not os.path.exists(APK):
            sys.exit("No APK at %s. Build it first: ./gradlew :app:assembleRelease (signing set up as RELEASE.md says)." % APK)
        print("installing", os.path.relpath(APK))
        adb("uninstall", PKG, check=False)
        adb("install", "-r", APK)
    adb("logcat", "-c", check=False)
    adb("shell", "am", "start", "-n", PKG + "/co.immanuel.arkcleanup.ui.MainActivity")
    expect("Let's find space on")
    tap("Try it with sample files")
    expect("You could free up to 4.8 MB")
    tap("Clean all of this")
    expect("Free up 981 KB?")
    tap("Yes, free up space")
    expect("981 KB freed")
    tap("Done", exact=True)
    expect("You could free up to 3.9 MB")
    tap("Choose what to remove")
    expect("Easy to get back")
    tap("Select all")
    tap("Free up space", exact=True)
    expect("Move to ARK Cleanup's bin")
    tap("Yes, move to the bin")
    expect("moved to the bin")
    tap("Undo", exact=True)
    expect("11 items")
    adb("shell", "input", "keyevent", "KEYCODE_BACK")
    tap("Manage", exact=True, scroll=False)
    expect("What takes the space")
    tap("Duplicate copies")
    expect("Remove all extras")
    adb("shell", "input", "keyevent", "KEYCODE_BACK")
    tap("Care", exact=True, scroll=False)
    expect("Care for the phone itself")
    tap("Access", exact=True, scroll=False)
    expect("allowed or ready")
    tap("Settings", exact=True, scroll=False)
    expect("What counts as clutter")
    crashed()
    jobs = adb("shell", "dumpsys", "jobscheduler", check=False)
    print("  ok   " if PKG + "/androidx.work.impl.background.systemjob.SystemJobService" in jobs else "  note  the daily background visit is not scheduled yet:", "background visit scheduled")
    asked = requested_permissions(adb("shell", "dumpsys", "package", PKG, check=False))
    sdk = int(adb("shell", "getprop", "ro.build.version.sdk").strip() or 0)
    want = listed_permissions(sdk, "android.permission.MANAGE_EXTERNAL_STORAGE" in asked)
    if asked != want:
        sys.exit("  WRONG: the permissions are not the ones in tools/permissions.txt\n    not listed: %s\n    missing: %s"
                 % (", ".join(sorted(asked - want)) or "-", ", ".join(sorted(want - asked)) or "-"))
    print("  ok    exactly the %d permissions in tools/permissions.txt for Android API %d" % (len(want), sdk))
    print("This build walked through every main screen without a problem.")


if __name__ == "__main__":
    main()
