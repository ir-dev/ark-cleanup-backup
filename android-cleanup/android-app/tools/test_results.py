#!/usr/bin/env python3
"""Prints every test by name with its result, from the reports the last Gradle run left behind.

    python3 tools/test_results.py            # unit tests and device tests
    python3 tools/test_results.py device     # device tests only

Exit code 1 when a test failed or no report was found. Standard library only.
"""
import glob
import html
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
only_device = len(sys.argv) > 1 and sys.argv[1] == "device"
reports = sorted(glob.glob(os.path.join(ROOT, "app/build/outputs/androidTest-results/connected/debug/*.xml")))
if not only_device:
    reports = sorted(glob.glob(os.path.join(ROOT, "app/build/test-results/testDebugUnitTest/*.xml"))) + reports
total = failed = skipped = 0
for path in reports:
    xml = open(path, encoding="utf-8").read()
    suite = re.search(r'name="([^"]*)"', re.search(r"<testsuite [^>]*>", xml).group(0)).group(1)
    device = re.search(r'<property name="device" value="([^"]*)"', xml)
    print("\n" + suite + (" on " + device.group(1) if device else " (unit tests on this computer)"))
    for m in re.finditer(r'<testcase name="([^"]*)" classname="([^"]*)"[^>]*?(/>|>(.*?)</testcase>)', xml, re.S):
        body = m.group(4) or ""
        state = "FAIL" if "<failure" in body or "<error" in body else "skip" if "<skipped" in body else "pass"
        total += 1
        failed += state == "FAIL"
        skipped += state == "skip"
        other = "" if m.group(2).endswith(suite.split(".")[-1]) else "  [" + m.group(2).split(".")[-1] + "]"
        print("  %s  %s%s" % (state, html.unescape(m.group(1)), other))
        if state == "FAIL":
            why = [l.strip() for l in html.unescape(body).split("\n") if "Exception" in l or "Error" in l or "FlowTest.kt" in l][:4]
            print("        " + "\n        ".join(why))
print("\n%d tests: %d passed, %d failed, %d skipped" % (total, total - failed - skipped, failed, skipped))
sys.exit(1 if failed or not total else 0)
