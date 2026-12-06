#!/usr/bin/env python3
# /// script
# requires-python = ">=3.9"
# dependencies = ["pillow>=10"]
# ///
"""Build ARK Cleanup's macOS app icon from the ARK Harbour masters in packaging/brand/.

    python packaging/macos/make_icon.py build/macos/AppIcon.icns   # .icns + a 512 px PNG; build.sh runs this

Masters (written by brand/make_brand.py at the repository root; square, full-bleed, no rounding, no shadow):
  app-icon.png        the ARK mark on the Deep Harbour tile, for 64 px and up
  app-icon-small.png  the small-size glyph on the same tile, for the 16 and 32 px slots

Each is cut to the macOS icon grid (a rounded square 824/1024 of the canvas) and given a system-style shadow.
The header marks and favicons of both screens are SVG/PNG files written by brand/make_brand.py, not by this script.
The .icns step needs iconutil (part of macOS); elsewhere only the PNG is written.
"""
from __future__ import annotations

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[2]
BRAND = ROOT / "packaging" / "brand"
S = 1024
MARGIN, RADIUS = 100, 185                         # macOS grid: 824 px tile, ~22.5% corner radius
SIZES = [16, 32, 128, 256, 512]                  # each also as @2x
SMALL_UNDER = 64                                 # pixel sizes below this use the glyph master


def app_icon(master: str) -> Image.Image:
    """A 1024 px icon on the macOS grid: rounded tile plus a soft drop shadow."""
    side = S - 2 * MARGIN
    face = Image.open(BRAND / master).convert("RGBA").resize((side, side), Image.LANCZOS)
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((MARGIN, MARGIN, S - MARGIN, S - MARGIN), radius=RADIUS, fill=255)
    shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    shadow.putalpha(mask.point(lambda v: v * 30 // 100))
    shadow = ImageChops.offset(shadow, 0, 12).filter(ImageFilter.GaussianBlur(14))
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    layer.paste(face, (MARGIN, MARGIN))
    layer.putalpha(mask)
    return Image.alpha_composite(shadow, layer)


def _shrink(img: Image.Image, px: int) -> Image.Image:
    """Resize with premultiplied alpha, so transparent pixels do not bleed a halo into the edges."""
    return img.convert("RGBa").resize((px, px), Image.LANCZOS).convert("RGBA")


def write_icns(out: Path) -> int:
    out.parent.mkdir(parents=True, exist_ok=True)
    big, small = app_icon("app-icon.png"), app_icon("app-icon-small.png")
    _shrink(big, 512).save(out.with_suffix(".png"))
    with tempfile.TemporaryDirectory() as tmp:
        iconset = Path(tmp) / "AppIcon.iconset"
        iconset.mkdir()
        for size in SIZES:
            for px, name in ((size, "icon_%dx%d.png" % (size, size)), (size * 2, "icon_%dx%d@2x.png" % (size, size))):
                _shrink(small if px < SMALL_UNDER else big, px).save(iconset / name)
        if not shutil.which("iconutil"):
            print("iconutil not found (not macOS?): wrote %s only" % out.with_suffix(".png"), file=sys.stderr)
            return 0
        subprocess.run(["iconutil", "-c", "icns", str(iconset), "-o", str(out)], check=True)
    print("wrote %s and %s" % (out, out.with_suffix(".png")))
    return 0


def main(argv) -> int:
    if len(argv) != 1 or argv[0].startswith("-"):
        print(__doc__, file=sys.stderr)
        return 2
    return write_icns(Path(argv[0]))


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
