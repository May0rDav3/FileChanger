"""Regenerates the brand assets (PNG logo with transparency, app icon) from the source artwork.

Usage:  python tools/make_assets.py
Requires Pillow (pip install pillow).
"""
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "assets" / "brand" / "dv3-logo-source.webp"
OUT_BRAND = ROOT / "assets" / "brand"
OUT_APP = ROOT / "src" / "Dv3.FileChanger.App" / "Assets"


def to_transparent(im: Image.Image) -> Image.Image:
    """Turn a glow-on-black image into straight-alpha RGBA (screen-blend friendly)."""
    im = im.convert("RGB")
    px = im.load()
    out = Image.new("RGBA", im.size)
    opx = out.load()
    w, h = im.size
    for y in range(h):
        for x in range(w):
            r, g, b = px[x, y]
            a = max(r, g, b)
            if a < 6:
                opx[x, y] = (0, 0, 0, 0)
                continue
            opx[x, y] = (min(255, r * 255 // a), min(255, g * 255 // a), min(255, b * 255 // a), a)
    return out


def main() -> None:
    OUT_APP.mkdir(parents=True, exist_ok=True)
    src = Image.open(SRC).convert("RGB")
    src.save(OUT_BRAND / "dv3-logo-full.png", optimize=True)

    t = to_transparent(src)
    bbox = t.getchannel("A").point(lambda v: 255 if v > 18 else 0).getbbox()
    t = t.crop(bbox)
    t.save(OUT_BRAND / "dv3-logo.png", optimize=True)

    small = t.copy()
    small.thumbnail((560, 560), Image.LANCZOS)
    small.save(OUT_APP / "dv3-logo.png", optimize=True)

    # Square icon: the letters + swoosh, centred on a transparent square with a dark rounded plate
    side = max(t.size)
    sq = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    plate = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    from PIL import ImageDraw
    d = ImageDraw.Draw(plate)
    d.rounded_rectangle((0, 0, side - 1, side - 1), radius=side // 5, fill=(8, 11, 17, 255))
    sq.alpha_composite(plate)
    inner = t.copy()
    inner.thumbnail((int(side * 0.94), int(side * 0.94)), Image.LANCZOS)
    sq.alpha_composite(inner, ((side - inner.width) // 2, (side - inner.height) // 2))
    sq = sq.resize((256, 256), Image.LANCZOS)
    sq.save(OUT_APP / "dv3-icon-256.png", optimize=True)
    sq.save(OUT_APP / "app.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    print("assets written")


if __name__ == "__main__":
    main()
