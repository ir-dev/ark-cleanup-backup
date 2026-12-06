#!/usr/bin/env python3
"""Release numbers for .github/workflows/release.yml. Standard library only.

  release_version.py plan [--tag TAG] [--prerelease] [--existing FILE] [--today YYYY-MM-DD] [--output FILE]

Prints, as GitHub output lines (tag=, prerelease=, version_code=), the release to make, and appends them to
FILE ($GITHUB_OUTPUT) too:

  * With no --tag, the next calendar tag: vYYYY.MM.N, N one more than the month's last release
    (v2026.12.1, v2026.12.2, ... and v2027.01.1 in a new month). With --prerelease, the next
    release candidate of it instead: v2026.12.3-rc.1, -rc.2, ...
  * With --tag, that tag, after checking it.

Every tag is a calendar tag, vYYYY.MM.N with an optional -<label>.<number> (v2026.12.1-rc.2), because
the Android versionCode is made from it, and Google Play takes a bundle only when its versionCode is
higher than every one it has had:

    versionCode = YY MM NN RR      v2026.12.1 -> 26120199     v2026.12.3-rc.2 -> 26120302

RR is 99 for a release and the candidate's number (1-98) before it, so a candidate's code always sits
below its own release and above every earlier one. A tag whose code is not higher than that of every
other tag (FILE: the repository's tags and releases, one per line) is refused, so a build Play would
refuse never gets as far as a release. The codes fit Play's limit (2100000000) until the year 2099.
"""
import argparse
import datetime
import re
import sys

TAG = re.compile(r"^v(?P<y>20\d\d)\.(?P<m>0[1-9]|1[0-2])\.(?P<n>[1-9]\d?)"
                 r"(?:-(?P<label>[A-Za-z]+)\.?(?P<pre>[1-9]\d?))?$")
FINAL = 99


class Refused(Exception):
    pass


def parse(tag):
    """(year, month, number, pre) for a calendar tag, pre None for a release; None for any other tag."""
    m = TAG.match(tag)
    if not m:
        return None
    pre = int(m["pre"]) if m["pre"] else None
    if pre is not None and pre >= FINAL:
        return None
    return int(m["y"]), int(m["m"]), int(m["n"]), pre


def version_code(tag):
    p = parse(tag)
    if p is None:
        raise Refused("Tag '%s' is not a calendar tag such as v2026.12.1 or v2026.12.1-rc.1 "
                      "(month as two digits, release 1-99, candidate 1-98)." % tag)
    y, mo, n, pre = p
    return (y - 2000) * 1000000 + mo * 10000 + n * 100 + (FINAL if pre is None else pre)


def next_tag(existing, today, prerelease=False):
    month = [p for p in map(parse, existing) if p and (p[0], p[1]) == (today.year, today.month)]
    released = max((n for _, _, n, pre in month if pre is None), default=0)
    candidates = max((n for _, _, n, pre in month if pre is not None), default=0)
    n = max(released + 1, candidates)       # an open candidate (rc of a number not yet released) is finished
    base = "v%04d.%02d.%d" % (today.year, today.month, n)
    if not prerelease:
        return base
    rc = max((pre for _, _, k, pre in month if k == n and pre is not None), default=0) + 1
    if rc >= FINAL:
        raise Refused("%s already has %d candidates; release it first." % (base, rc - 1))
    return "%s-rc.%d" % (base, rc)


def plan(tag, existing, today, prerelease=False):
    existing = [t.strip() for t in existing if t.strip()]
    if not tag:
        tag = next_tag(existing, today, prerelease)
    code = version_code(tag)
    others = [(version_code(t), t) for t in existing if t != tag and parse(t)]
    if others:
        top_code, top = max(others)
        if code <= top_code:
            raise Refused("Tag %s would give the Android app versionCode %d, which is not higher than %d from %s: "
                          "Google Play only takes a higher one. Leave the tag empty for the next one (%s), or pick a "
                          "later tag." % (tag, code, top_code, top, next_tag(existing, today, prerelease)))
    return {"tag": tag, "prerelease": "true" if parse(tag)[3] is not None else "false", "version_code": str(code)}


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("plan")
    p.add_argument("--tag", default="", help="the tag to check; empty: the next one")
    p.add_argument("--prerelease", action="store_true", help="with no --tag: the next release candidate")
    p.add_argument("--existing", help="file of the tags and releases there already are, one per line")
    p.add_argument("--today", help="YYYY-MM-DD (default: today, UTC)")
    p.add_argument("--output", help="also append the lines to this file ($GITHUB_OUTPUT)")
    a = ap.parse_args()
    existing = open(a.existing, encoding="utf-8").read().splitlines() if a.existing else []
    today = (datetime.date.fromisoformat(a.today) if a.today
             else datetime.datetime.now(datetime.timezone.utc).date())
    try:
        out = plan(a.tag.strip(), existing, today, a.prerelease)
    except Refused as e:
        print("::error::%s" % e)
        sys.exit(1)
    lines = "".join("%s=%s\n" % kv for kv in out.items())
    print(lines, end="")
    if a.output:
        with open(a.output, "a", encoding="utf-8") as fh:
            fh.write(lines)


if __name__ == "__main__":
    main()
