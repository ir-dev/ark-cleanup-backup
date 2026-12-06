"""Small vector helpers for the ARK Harbour brand files: no SVG renderer needed.

Paths are absolute SVG path data using only M, L, C and Z, on the 0..1000 grid of mark.paths.json. Every subpath is a
separate filled piece (the traced mark has no holes), and pieces are combined even-odd, which for non-overlapping
pieces is the same as a union.
"""
from __future__ import annotations

import math
import re
from typing import Iterable, List, Sequence, Tuple

from PIL import Image, ImageChops, ImageDraw

Point = Tuple[float, float]
GRID = 1000.0


def split(d: str) -> List[str]:
    """The subpaths of d, each starting with M."""
    return [s for s in re.findall(r"M[^M]*", d) if s.strip()]


def numbers(s: str) -> List[float]:
    return [float(v) for v in re.findall(r"-?\d+(?:\.\d+)?", s)]


def bbox(d: str) -> Tuple[float, float, float, float]:
    n = numbers(d)
    xs, ys = n[0::2], n[1::2]
    return min(xs), min(ys), max(xs), max(ys)


def polylines(d: str) -> List[List[Point]]:
    """Flatten d into closed polylines (cubics subdivided by their control-polygon length)."""
    out: List[List[Point]] = []
    cur: List[Point] = []
    x = y = 0.0
    for cmd, args in re.findall(r"([MLCZ])([^MLCZ]*)", d):
        v = numbers(args)
        if cmd == "M":
            if cur:
                out.append(cur)
            x, y = v[0], v[1]
            cur = [(x, y)]
            for i in range(2, len(v), 2):
                x, y = v[i], v[i + 1]
                cur.append((x, y))
        elif cmd == "L":
            for i in range(0, len(v), 2):
                x, y = v[i], v[i + 1]
                cur.append((x, y))
        elif cmd == "C":
            for i in range(0, len(v), 6):
                x1, y1, x2, y2, x3, y3 = v[i:i + 6]
                length = math.dist((x, y), (x1, y1)) + math.dist((x1, y1), (x2, y2)) + math.dist((x2, y2), (x3, y3))
                steps = max(2, min(24, int(length / 6)))
                for k in range(1, steps + 1):
                    t = k / steps
                    mt = 1 - t
                    cur.append((mt ** 3 * x + 3 * mt * mt * t * x1 + 3 * mt * t * t * x2 + t ** 3 * x3,
                                mt ** 3 * y + 3 * mt * mt * t * y1 + 3 * mt * t * t * y2 + t ** 3 * y3))
                x, y = x3, y3
        elif cmd == "Z":
            if cur:
                out.append(cur)
            cur = []
    if cur:
        out.append(cur)
    return out


def mask(d: str, size: Tuple[int, int], box: Tuple[float, float, float], ss: int = 4) -> Image.Image:
    """An anti-aliased L mask of d. box = (left, top, width) in output pixels that the 0..1000 grid maps onto."""
    W, H = size[0] * ss, size[1] * ss
    left, top, width = box[0] * ss, box[1] * ss, box[2] * ss
    s = width / GRID
    acc = Image.new("1", (W, H), 0)
    for line in polylines(d):
        if len(line) < 3:
            continue
        piece = Image.new("1", (W, H), 0)
        ImageDraw.Draw(piece).polygon([(left + px * s, top + py * s) for px, py in line], fill=1)
        acc = ImageChops.logical_xor(acc, piece)
    return acc.convert("L").resize(size, Image.BOX)


def hex_rgba(color: str) -> Tuple[int, int, int, int]:
    c = color.lstrip("#")
    if len(c) == 6:
        c += "ff"
    return tuple(int(c[i:i + 2], 16) for i in (0, 2, 4, 6))  # type: ignore[return-value]


def render(size: Tuple[int, int], layers: Sequence[Tuple[str, str]], box: Tuple[float, float, float],
           background: Image.Image | None = None, ss: int = 4) -> Image.Image:
    """Paint (path, '#rrggbb[aa]') layers into an RGBA image, over background if given."""
    img = background.copy() if background is not None else Image.new("RGBA", size, (0, 0, 0, 0))
    for d, color in layers:
        r, g, b, a = hex_rgba(color)
        m = mask(d, size, box, ss)
        if a != 255:
            m = m.point(lambda v: v * a // 255)
        fill = Image.new("RGBA", size, (r, g, b, 255))
        fill.putalpha(m)
        img.alpha_composite(fill)
    return img


def rounded_rect_mask(size: int, radius_ratio: float, inset: float = 0.0, ss: int = 4) -> Image.Image:
    big = size * ss
    m = Image.new("L", (big, big), 0)
    pad = inset * big
    ImageDraw.Draw(m).rounded_rectangle((pad, pad, big - 1 - pad, big - 1 - pad), radius=(big - 2 * pad) * radius_ratio, fill=255)
    return m.resize((size, size), Image.BOX)


def join(paths: Iterable[str]) -> str:
    return "".join(paths)
