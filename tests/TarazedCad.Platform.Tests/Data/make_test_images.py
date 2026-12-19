"""Regenerates the Windows Imaging Component test assets (needs Pillow with AVIF support: PIL.features.check('avif'),
otherwise pip install pillow-avif-plugin).

avif/NAME.avif is an opaque 8-bit 4:2:0 AVIF (AV1 Main profile, which every AV1 decoder supports) and NAME.ref.png
holds Pillow's (libavif) RGBA decode of it. png/*.png are 8-bit PNGs of the colour types WIC converts to RGBA,
without gAMA/sRGB/iCCP chunks so no decoder applies a colour transform.
"""
from PIL import Image, ImageDraw, features
import os

here = os.path.dirname(os.path.abspath(__file__))
assert features.check("avif"), "Pillow has no AVIF support (pip install pillow-avif-plugin)"


def scene(w=72, h=50):
    # Smooth gradients plus flat shapes in distinct corners, so a flipped or transposed decode is caught.
    im = Image.new("RGB", (w, h))
    px = im.load()
    for y in range(h):
        for x in range(w):
            px[x, y] = (int(255 * x / (w - 1)), int(255 * y / (h - 1)), 128)
    d = ImageDraw.Draw(im)
    d.rectangle([4, 4, 22, 18], fill=(200, 30, 30))
    d.ellipse([44, 26, 66, 46], fill=(30, 60, 210))
    return im


os.makedirs(os.path.join(here, "avif"), exist_ok=True)
os.makedirs(os.path.join(here, "png"), exist_ok=True)
img = scene()
for name, rng in [("scene", "full"), ("scene_limited", "limited")]:
    path = os.path.join(here, "avif", name + ".avif")
    img.save(path, quality=90, subsampling="4:2:0", range=rng, speed=6)
    Image.open(path).convert("RGBA").save(os.path.join(here, "avif", name + ".ref.png"))

img.save(os.path.join(here, "png", "rgb.png"))
img.convert("L").save(os.path.join(here, "png", "grey.png"))
pal = img.quantize(16)
pal.info["transparency"] = 3  # one palette entry transparent (tRNS)
pal.save(os.path.join(here, "png", "palette.png"), transparency=3)
rgba = img.convert("RGBA")
a = rgba.load()
for y in range(img.height):
    for x in range(img.width):
        r, g, b, _ = a[x, y]
        a[x, y] = (r, g, b, (x * 7 + y * 3) % 256)  # every alpha level, including 0 with colour (straight alpha)
rgba.save(os.path.join(here, "png", "rgba.png"))
