#!/usr/bin/env python3
"""Trace the ARK mark from its two-tone master art into brand/mark.paths.json.

    python3 brand/tools/trace_mark.py /path/to/ark-claimup-13.png

The master art is kept outside this repository (it is not covered by the code's licence: TRADEMARKS.md).

Run it only when the master art changes; make_brand.py builds every app's files from mark.paths.json. Needs potrace
(brew install potrace), Pillow and numpy. Writes four paths on a 0..1000 grid:

  hull, keel              the full mark: the sage half (plus the check) and the deep half; the white lines are the gaps
  glyph_hull, glyph_keel  the small-size glyph: roof, solid hull halves and the check, without the book, the circuit
                          lines and their dots, for anything drawn under 40 px (favicons, the status bar, themed icons)
"""
from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageFilter

sys.path.insert(0, str(Path(__file__).resolve().parent))
import vector  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
MASTER = Path(sys.argv[1]).expanduser() if len(sys.argv) > 1 else None
OUT = ROOT / "brand" / "mark.paths.json"
INKS = {"hull": (0x61, 0x8F, 0x8B), "keel": (0x19, 0x39, 0x44)}
PAPER = (0xFC, 0xFC, 0xFC)
GRID, PAD = 1000.0, 40.0
CLOSE_RADIUS = 16          # grid units: wider than the circuit lines (~14), narrower than the centre split's surroundings
SMOOTH = 4                 # px of blur at 2x before thresholding: irons out the AI art's jaggies, halves the curve count
OPT_TOLERANCE = "1.0"      # potrace -O: how freely curves are joined


def absolute(d):
    """potrace emits M/m, c, l and z with implicit repeats; return [(cmd, [(x, y), ...])] in absolute units."""
    buf = re.findall(r"[MmLlCcZz]|-?\d+(?:\.\d+)?", d)
    out, cmd, x, y, sx, sy, i = [], None, 0.0, 0.0, 0.0, 0.0, 0
    while i < len(buf):
        t = buf[i]
        if t.isalpha():
            cmd = t
            i += 1
            if cmd in "Zz":
                out.append(("Z", []))
                x, y = sx, sy
                continue
        n = {"M": 2, "m": 2, "L": 2, "l": 2, "C": 6, "c": 6}[cmd]
        v = [float(a) for a in buf[i:i + n]]
        i += n
        rel = cmd.islower()
        pts = [(v[k] + (x if rel else 0), v[k + 1] + (y if rel else 0)) for k in range(0, n, 2)]
        up = cmd.upper()
        out.append((up, pts))
        x, y = pts[-1]
        if up == "M":
            sx, sy = x, y
            cmd = "l" if rel else "L"   # implicit repeats after a moveto are linetos
    return out


def potrace(bitmap: Image.Image, to_grid) -> str:
    """Trace a black-on-white L image; to_grid maps potrace's (10x, y-up) units to grid coordinates."""
    with tempfile.TemporaryDirectory() as tmp:
        pbm, svg = os.path.join(tmp, "in.pbm"), os.path.join(tmp, "out.svg")
        bitmap.convert("1").save(pbm)
        subprocess.run(["potrace", pbm, "-s", "-o", svg, "-t", "40", "-a", "1.0", "-O", OPT_TOLERANCE, "--flat"], check=True)
        segs = []
        for d in re.findall(r'<path d="([^"]+)"', Path(svg).read_text(), re.S):
            for c, pts in absolute(" ".join(d.split())):
                q = [to_grid(u, v) for u, v in pts]
                segs.append(c + " ".join(f"{u:g},{v:g}" for u, v in q))
        return "".join(segs)


def kind(piece: str, layer: str) -> str:
    x0, y0, x1, y1 = vector.bbox(piece)
    if y0 < 80:
        return "roof"
    if x1 - x0 < 70 and y1 - y0 < 70:
        return "dot"
    if layer == "hull" and x0 > 690:
        return "check"
    if 200 < y0 < 260 and y1 < 520:
        return "book"
    return "band"


def glyph(paths: dict, layer: str) -> str:
    pieces = vector.split(paths[layer])
    bands = vector.join(p for p in pieces if kind(p, layer) in ("band", "dot"))   # dots fill the node rings before closing
    m = vector.mask(bands, (1000, 1000), (0, 0, 1000), ss=2)
    k = 2 * CLOSE_RADIUS + 1
    solid = m.filter(ImageFilter.MaxFilter(k)).filter(ImageFilter.MinFilter(k)).point(lambda v: 0 if v > 127 else 255)
    traced = potrace(solid, lambda u, v: (round(u / 10, 1), round(1000 - v / 10, 1)))
    keep = vector.join(p for p in pieces if kind(p, layer) in ("roof", "check"))
    return keep + traced


def main():
    if MASTER is None or not MASTER.is_file():
        return "usage: trace_mark.py /path/to/ark-claimup-13.png (the master art, kept outside this repository)"
    im = Image.open(MASTER).convert("RGB")
    im = im.resize((im.width * 2, im.height * 2), Image.LANCZOS)
    a = np.asarray(im).astype(int)
    names = list(INKS)
    dist = np.stack([((a - np.array(INKS[k])) ** 2).sum(-1) for k in names] + [((a - np.array(PAPER)) ** 2).sum(-1)])
    lab = np.argmin(dist, 0)
    ys, xs = np.where(lab < len(names))
    x0, x1, y0, y1 = xs.min(), xs.max(), ys.min(), ys.max()
    side = max(x1 - x0, y1 - y0)
    scale = (GRID - 2 * PAD) / side
    ox = PAD + ((GRID - 2 * PAD) - (x1 - x0) * scale) / 2 - x0 * scale
    oy = PAD + ((GRID - 2 * PAD) - (y1 - y0) * scale) / 2 - y0 * scale
    H = im.height
    to_grid = lambda u, v: (round((u / 10) * scale + ox, 1), round((H - v / 10) * scale + oy, 1))  # noqa: E731
    paths = {}
    for i, k in enumerate(names):
        bmp = Image.fromarray(np.where(lab == i, 0, 255).astype("uint8")).filter(ImageFilter.MedianFilter(5))
        bmp = bmp.filter(ImageFilter.GaussianBlur(SMOOTH)).point(lambda v: 0 if v < 128 else 255)
        paths[k] = potrace(bmp, to_grid)
    paths["glyph_hull"] = glyph(paths, "hull")
    paths["glyph_keel"] = glyph(paths, "keel")
    OUT.write_text(json.dumps({"source": MASTER.name, "grid": GRID, **paths}, indent=1) + "\n")
    print(f"wrote {OUT.relative_to(ROOT)}: " + ", ".join(f"{k} {len(v)} chars" for k, v in paths.items()))


if __name__ == "__main__":
    sys.exit(main())
