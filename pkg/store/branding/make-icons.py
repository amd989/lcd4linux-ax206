#!/usr/bin/env python3
"""Draws the theme editor's icon and writes every size the app and the stores use.

    python pkg/store/branding/make-icons.py      (needs Pillow)

Writes:
  ThemeEditor/Assets/icon.ico               the window icon (16 to 256 px)
  pkg/store/branding/icon-1024.png              the Mac icon; publish.sh turns it into AppIcon.icns
  pkg/store/windows/Assets/*.png            the MSIX tiles and store logo

The icon is a small picture-frame display showing a theme: a gauge and two bars in the
editor's teal, on the dark background the editor uses.
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[3]
SS = 4  # supersampling for smooth edges

BACKGROUND = (27, 27, 31)
PANEL = (37, 37, 48)
BEZEL = (58, 58, 72)
SCREEN = (10, 14, 20)
TEAL = (13, 115, 119)
TEAL_LIGHT = (96, 192, 196)
ORANGE = (240, 140, 60)


def glyph(size: int, with_tile: bool) -> Image.Image:
    """The icon at size x size. with_tile draws the rounded dark tile (Mac and .ico);
    without it the display floats on transparency (Windows tiles get the theme's color)."""
    s = size * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    if with_tile:
        # macOS icon grid: an 824 px tile centred on a 1024 px canvas, lit from the top.
        inset = round(s * 100 / 1024)
        gradient = Image.new("RGBA", (1, s))
        for y in range(s):
            t = y / (s - 1)
            gradient.putpixel((0, y), tuple(round(a + (b - a) * t) for a, b in zip(PANEL, BACKGROUND)) + (255,))
        mask = Image.new("L", (s, s), 0)
        ImageDraw.Draw(mask).rounded_rectangle([inset, inset, s - inset, s - inset], radius=round(s * 185 / 1024), fill=255)
        img.paste(gradient.resize((s, s)), (0, 0), mask)
        area = (s * 0.21, s * 0.24, s * 0.79, s * 0.76)
    else:
        area = (s * 0.08, s * 0.16, s * 0.92, s * 0.84)

    # The display: a bezel and a 3:2 screen, as on a 3.5" AX206 frame.
    x0, y0, x1, y1 = area
    w, h = x1 - x0, y1 - y0
    bh = w * 2 / 3 + w * 0.12
    top = y0 + (h - bh) / 2
    d.rounded_rectangle([x0, top, x1, top + bh], radius=w * 0.07, fill=BEZEL)
    pad = w * 0.06
    sx0, sy0, sx1, sy1 = x0 + pad, top + pad, x1 - pad, top + bh - pad
    d.rounded_rectangle([sx0, sy0, sx1, sy1], radius=w * 0.025, fill=SCREEN)

    sw, sh = sx1 - sx0, sy1 - sy0
    # A gauge on the left: track, value arc and needle hub.
    cx, cy, r = sx0 + sw * 0.30, sy0 + sh * 0.55, sh * 0.32
    stroke = max(1, round(sh * 0.09))
    box = [cx - r, cy - r, cx + r, cy + r]
    d.arc(box, 135, 405, fill=(40, 52, 60), width=stroke)
    d.arc(box, 135, 320, fill=TEAL_LIGHT, width=stroke)
    hub = sh * 0.05
    d.ellipse([cx - hub, cy - hub, cx + hub, cy + hub], fill=TEAL_LIGHT)

    # Two bars on the right.
    bx0, bx1 = sx0 + sw * 0.60, sx1 - sw * 0.08
    bar = sh * 0.13
    for i, (frac, color) in enumerate([(0.85, TEAL), (0.55, ORANGE)]):
        by = sy0 + sh * (0.34 + i * 0.26)
        d.rounded_rectangle([bx0, by, bx1, by + bar], radius=bar / 2, fill=(40, 52, 60))
        d.rounded_rectangle([bx0, by, bx0 + (bx1 - bx0) * frac, by + bar], radius=bar / 2, fill=color)

    return img.resize((size, size), Image.LANCZOS)


def tile(width: int, height: int, scale: float = 0.8) -> Image.Image:
    """The bare display centred on a transparent width x height canvas."""
    side = round(min(width, height) * scale)
    out = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    out.alpha_composite(glyph(side, with_tile=False), ((width - side) // 2, (height - side) // 2))
    return out


def main() -> None:
    icon_dir = ROOT / "pkg" / "store" / "branding"
    glyph(1024, with_tile=True).save(icon_dir / "icon-1024.png")

    ico = glyph(256, with_tile=True)
    ico.save(ROOT / "ThemeEditor" / "Assets" / "icon.ico",
             sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])

    assets = ROOT / "pkg" / "store" / "windows" / "Assets"
    assets.mkdir(parents=True, exist_ok=True)
    # Base size and 200% for each, as Partner Center's validation suggests.
    for name, (w, h), scale in [
        ("Square44x44Logo", (44, 44), 1.0),
        ("Square150x150Logo", (150, 150), 0.7),
        ("Wide310x150Logo", (310, 150), 0.7),
        ("StoreLogo", (50, 50), 1.0),
    ]:
        tile(w, h, scale).save(assets / f"{name}.png")
        tile(w * 2, h * 2, scale).save(assets / f"{name}.scale-200.png")
    # Taskbar and Start list sizes without the plate behind them.
    for size in (16, 24, 32, 48, 256):
        tile(size, size, 1.0).save(assets / f"Square44x44Logo.targetsize-{size}_altform-unplated.png")

    store_art(icon_dir / "store-art")


def store_art(out_dir: Path) -> None:
    """Microsoft Store listing art: 1:1 box art and 9:16 poster art with the app's name."""
    out_dir.mkdir(parents=True, exist_ok=True)
    font = ROOT / "fonts" / "source-sans-3" / "SourceSans3-Semibold.ttf"

    box = Image.new("RGBA", (2160, 2160), BACKGROUND + (255,))
    box.alpha_composite(glyph(1600, with_tile=True), (280, 280))
    box.convert("RGB").save(out_dir / "box-art-2160.png")

    poster = Image.new("RGBA", (1440, 2160), BACKGROUND + (255,))
    poster.alpha_composite(glyph(1200, with_tile=True), (120, 380))
    draw = ImageDraw.Draw(poster)
    title = ImageFont.truetype(str(font), 150)
    for i, line in enumerate(("AX206", "Theme Editor")):
        width = draw.textlength(line, font=title)
        draw.text(((1440 - width) / 2, 1600 + i * 175), line, font=title, fill=(235, 235, 240))
    poster.convert("RGB").save(out_dir / "poster-art-1440x2160.png")


if __name__ == "__main__":
    main()
