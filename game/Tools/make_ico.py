"""Turn the 1024px render from render_icon.gd into assets/stonerbone.ico.

Usage: python make_ico.py <icon_1024.png> <out.ico> [preview_dir]

Rounded transparent corners, then one 32bpp image per size. Small sizes are
downscaled from the full render with LANCZOS and a light sharpen so the bone
still reads in the notification area.
"""
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

SIZES = [16, 24, 32, 48, 64, 128, 256]


def rounded(img: Image.Image, radius_frac: float = 0.18) -> Image.Image:
    img = img.convert("RGBA")
    w, h = img.size
    scale = 4
    mask = Image.new("L", (w * scale, h * scale), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (0, 0, w * scale - 1, h * scale - 1), radius=int(w * scale * radius_frac), fill=255
    )
    mask = mask.resize((w, h), Image.LANCZOS)
    r, g, b, a = img.split()
    a = Image.composite(a, Image.new("L", (w, h), 0), mask)
    return Image.merge("RGBA", (r, g, b, a))


def main() -> None:
    src, out = Path(sys.argv[1]), Path(sys.argv[2])
    preview = Path(sys.argv[3]) if len(sys.argv) > 3 else None
    base = rounded(Image.open(src))
    frames = []
    for s in SIZES:
        f = base.resize((s, s), Image.LANCZOS)
        if s <= 48:
            f = f.filter(ImageFilter.UnsharpMask(radius=1, percent=80, threshold=0))
        frames.append(f)
        if preview:
            f.save(preview / f"icon_{s}.png")
    if preview:
        base.save(preview / "icon_1024_rounded.png")
    out.parent.mkdir(parents=True, exist_ok=True)
    frames[-1].save(out, format="ICO", sizes=[(s, s) for s in SIZES], append_images=frames[:-1], bitmap_format="bmp")
    # Godot can only reference files inside the project, so the export icon is a
    # copy. Write both here so they cannot drift apart.
    game_copy = Path(__file__).resolve().parent.parent / "icon.ico"
    game_copy.write_bytes(out.read_bytes())


if __name__ == "__main__":
    main()
