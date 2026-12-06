#!/usr/bin/env python3
"""Checks that a gradle-wrapper.jar is one Gradle published, before release.yml runs ./gradlew with signing keys.

  check_gradle_wrapper.py android-cleanup/android-app/gradle/wrapper

The jar's SHA-256 must equal the wrapper checksum gradle.org publishes for some final Gradle release: first the
version gradle-wrapper.properties downloads, then every final release (the jar is often written by an older or newer
Gradle than the one it fetches). This is what gradle/actions/wrapper-validation does, without its licence terms (v6)
or its Node 20 runtime (v4). Standard library only.
"""
import hashlib
import json
import os
import re
import sys
import urllib.request

BASE = "https://services.gradle.org"


def fetch(url):
    with urllib.request.urlopen(url, timeout=30) as r:
        return r.read().decode("utf-8").strip()


def main():
    folder = sys.argv[1] if len(sys.argv) > 1 else "gradle/wrapper"
    jar = os.path.join(folder, "gradle-wrapper.jar")
    have = hashlib.sha256(open(jar, "rb").read()).hexdigest()
    props = open(os.path.join(folder, "gradle-wrapper.properties"), encoding="utf-8").read()
    m = re.search(r"gradle-([0-9][0-9A-Za-z.-]*?)-(?:bin|all)\.zip", props)
    if m and fetch("%s/distributions/gradle-%s-wrapper.jar.sha256" % (BASE, m.group(1))) == have:
        print("%s: the published wrapper of Gradle %s (%s)" % (jar, m.group(1), have))
        return
    for v in json.loads(fetch(BASE + "/versions/all")):
        if v.get("snapshot") or v.get("nightly") or v.get("releaseNightly") or v.get("rcFor") or v.get("milestoneFor"):
            continue
        if v.get("wrapperChecksumUrl") and fetch(v["wrapperChecksumUrl"]) == have:
            print("%s: the published wrapper of Gradle %s (%s), fetching Gradle %s"
                  % (jar, v["version"], have, m.group(1) if m else "?"))
            return
    sys.exit("%s (SHA-256 %s) is not a wrapper Gradle published: do not run it" % (jar, have))


if __name__ == "__main__":
    main()
