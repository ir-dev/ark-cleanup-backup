#!/usr/bin/env python3
# /// script
# requires-python = ">=3.9"
# dependencies = ["pillow>=10"]
# ///
"""Build every image ARK Cleanup for Windows ships, from the ARK Harbour masters in packaging/brand/.

    uv run tools/make_assets.py

Writes (all kept in git, so a Windows build needs no Python):
  packaging/brand/ark-cleanup.ico          app + CLI icon (16 … 256 px)
  packaging/msix/Assets/*.png              MSIX tiles, logos and splash at scale-100/200, targetsize and unplated variants
  src/ArkCleanup.App/Assets/               app-icon.png (window), ark-cleanup.ico
  store/graphics/                          a 300 px logo for listings

Masters (written by brand/make_brand.py at the repository root; square, full-bleed, no rounding, no shadow):
  app-icon.png        the ARK mark on the Deep Harbour tile, for 40 px and up
  app-icon-small.png  the small-size glyph on the same tile, under 40 px
The header mark in the app is vector (src/ArkCleanup.App/Styles/ArkMark.axaml, also generated), so no logo PNGs.
Run this again only when the masters change.
"""
from __future__ import annotations

import sys
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
BRAND = ROOT / "packaging" / "brand"
MSIX = ROOT / "packaging" / "msix" / "Assets"
APP = ROOT / "src" / "ArkCleanup.App" / "Assets"
STORE = ROOT / "store" / "graphics"
ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
SMALL_UNDER = 40


def shrink(img: Image.Image, size) -> Image.Image:
    return img.convert("RGBa").resize(size, Image.LANCZOS).convert("RGBA")


def master(px: int) -> Image.Image:
    return Image.open(BRAND / ("app-icon-small.png" if px < SMALL_UNDER else "app-icon.png")).convert("RGBA")


def icon(px: int, margin: float = 0.0, radius_ratio: float = 0.18) -> Image.Image:
    """The tile with Windows 11-style rounded corners at px x px, optionally inset by a margin (fraction of the canvas)."""
    side = max(1, round(px * (1 - 2 * margin)))
    big = master(side).resize((side * 4, side * 4), Image.LANCZOS)
    mask = Image.new("L", big.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, big.width - 1, big.height - 1), radius=int(big.width * radius_ratio), fill=255)
    big.putalpha(mask)
    canvas = Image.new("RGBA", (px, px), (0, 0, 0, 0))
    canvas.alpha_composite(shrink(big, (side, side)), ((px - side) // 2, (px - side) // 2))
    return canvas


def on_canvas(w: int, h: int, mark_ratio: float) -> Image.Image:
    """The tile centred on a transparent canvas, mark_ratio of the smaller side."""
    side = round(min(w, h) * mark_ratio)
    canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    canvas.alpha_composite(icon(side), ((w - side) // 2, (h - side) // 2))
    return canvas


def save(img: Image.Image, path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    img.save(path, optimize=True)
    print("wrote", path.relative_to(ROOT))


def write_ico(path: Path) -> None:
    """Each size drawn on its own (the small ones from the glyph), not scaled down from 256."""
    path.parent.mkdir(parents=True, exist_ok=True)
    frames = [icon(s, margin=0.02) for s in ICO_SIZES]
    frames[-1].save(path, format="ICO", sizes=[(s, s) for s in ICO_SIZES], append_images=frames[:-1])
    print("wrote", path.relative_to(ROOT))


def main() -> int:
    write_ico(BRAND / "ark-cleanup.ico")
    write_ico(APP / "ark-cleanup.ico")
    save(icon(256, margin=0.02), APP / "app-icon.png")
    save(icon(300, margin=0.04), STORE / "store-logo-300.png")

    # MSIX visual assets. The unqualified file is what the manifest names; the qualified ones are picked by the
    # resource index (makepri) when packaging/build.ps1 builds resources.pri.
    for scale in (100, 200):
        f = scale / 100
        suffix = "" if scale == 100 else f".scale-{scale}"
        save(on_canvas(round(50 * f), round(50 * f), 1.0), MSIX / f"StoreLogo{suffix}.png")
        save(on_canvas(round(44 * f), round(44 * f), 1.0), MSIX / f"Square44x44Logo{suffix}.png")
        save(on_canvas(round(71 * f), round(71 * f), 0.62), MSIX / f"SmallTile{suffix}.png")
        save(on_canvas(round(150 * f), round(150 * f), 0.56), MSIX / f"Square150x150Logo{suffix}.png")
        save(on_canvas(round(310 * f), round(150 * f), 0.62), MSIX / f"Wide310x150Logo{suffix}.png")
        save(on_canvas(round(310 * f), round(310 * f), 0.5), MSIX / f"LargeTile{suffix}.png")
        save(on_canvas(round(620 * f), round(300 * f), 0.5), MSIX / f"SplashScreen{suffix}.png")
    for t in (16, 24, 32, 48, 256):
        save(icon(t), MSIX / f"Square44x44Logo.targetsize-{t}.png")
        save(icon(t), MSIX / f"Square44x44Logo.targetsize-{t}_altform-unplated.png")
        save(icon(t), MSIX / f"Square44x44Logo.targetsize-{t}_altform-lightunplated.png")
    return 0


if __name__ == "__main__":
    sys.exit(main())
