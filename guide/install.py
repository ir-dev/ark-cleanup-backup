#!/usr/bin/env python3
"""Copy the rendered set-up video into the apps, and check it stayed in step.

    python3 guide/install.py           copy guide/out/* to the three apps (after node guide/render.mjs)
    python3 guide/install.py --check   fail if a copy is missing, differs from guide/out/ (when present) or from the
                                       other apps' copy, or if steps.json no longer matches move-spec/SPEC.md
    python3 guide/install.py --steps   only the steps.json / SPEC.md comparison (render.mjs runs this first)
"""
from __future__ import annotations

import hashlib
import json
import re
import shutil
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent
OUT = HERE / "out"

# rendered file -> where each app keeps it (move-spec/SPEC.md, "Guide assets")
TARGETS = {
    "drive-guide.mp4": [
        REPO / "mac-cleanup" / "ark_cleanup" / "web" / "static" / "guide" / "drive-guide.mp4",
        REPO / "android-cleanup" / "android-app" / "app" / "src" / "main" / "res" / "raw" / "drive_guide.mp4",
    ],
    "drive-guide.jpg": [
        REPO / "mac-cleanup" / "ark_cleanup" / "web" / "static" / "guide" / "drive-guide.jpg",
    ],
    "drive-guide.webp": [
        REPO / "win-cleanup" / "src" / "ArkCleanup.App" / "Assets" / "Guide" / "drive-guide.webp",
    ],
}


def digest(p: Path) -> str:
    return hashlib.sha256(p.read_bytes()).hexdigest()


def check_steps() -> list:
    """steps.json must say exactly what SPEC.md's set-up guide table says."""
    spec = (REPO / "move-spec" / "SPEC.md").read_text(encoding="utf-8")
    rows = re.findall(r'^\| (\d) \| (.+?) \| "(.+)" \|\s*$', spec, flags=re.M)
    title = re.search(r"\*\*Set-up guide\*\*: title \*\*(.+?)\*\*", spec)
    data = json.loads((HERE / "steps.json").read_text(encoding="utf-8"))
    bad = []
    if not title or data.get("title") != title.group(1):
        bad.append("title differs from SPEC.md")
    want = [(t, x) for _, t, x in sorted(rows, key=lambda r: int(r[0]))]
    have = [(s.get("title"), s.get("text")) for s in data.get("steps", [])]
    if len(want) != 6:
        bad.append(f"found {len(want)} guide steps in SPEC.md, expected 6")
    for i, (w, h) in enumerate(zip(want, have), 1):
        if w != h:
            bad.append(f"step {i} differs: SPEC.md {w!r} / steps.json {h!r}")
    if len(have) != len(want):
        bad.append(f"steps.json has {len(have)} steps, SPEC.md {len(want)}")
    return bad


def main(argv) -> int:
    bad = check_steps()
    if "--steps" in argv:
        for b in bad:
            print("steps:", b)
        return 1 if bad else 0
    if "--check" in argv:
        for name, dests in TARGETS.items():
            src = OUT / name
            ref = digest(src) if src.is_file() else None
            seen = set()
            for d in dests:
                if not d.is_file():
                    bad.append(f"missing: {d.relative_to(REPO)}")
                    continue
                h = digest(d)
                seen.add(h)
                if ref and h != ref:
                    bad.append(f"differs from guide/out/{name}: {d.relative_to(REPO)}")
            if len(seen) > 1:
                bad.append(f"the apps' copies of {name} differ")
        for b in bad:
            print(b)
        if bad:
            print("run: node guide/render.mjs && python3 guide/install.py")
            return 1
        print("guide: steps match SPEC.md; every app has the same video")
        return 0
    if bad:
        for b in bad:
            print("steps:", b)
        return 1
    for name, dests in TARGETS.items():
        src = OUT / name
        if not src.is_file():
            print(f"missing guide/out/{name}: run node guide/render.mjs first")
            return 1
        for d in dests:
            d.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, d)
            print(f"  {name} -> {d.relative_to(REPO)}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
