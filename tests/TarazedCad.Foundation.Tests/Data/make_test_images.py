"""Regenerates the image-decoder test assets (needs Pillow). Reference PNGs hold Pillow's decode of each JPEG."""
from PIL import Image, ImageDraw
import os
here = os.path.dirname(os.path.abspath(__file__))

def scene(w=72, h=50):
    im = Image.new("RGB", (w, h))
    px = im.load()
    for y in range(h):
        for x in range(w):
            px[x, y] = (int(255 * x / (w - 1)), int(255 * y / (h - 1)), 128)
    d = ImageDraw.Draw(im)
    d.rectangle([8, 8, 30, 26], fill=(20, 160, 60))
    d.ellipse([38, 12, 64, 40], fill=(230, 210, 40))
    d.line([0, h - 1, w - 1, 0], fill=(255, 255, 255), width=2)
    return im

img = scene()
img.save(os.path.join(here, "baseline420.jpg"), quality=90, subsampling=2)
img.save(os.path.join(here, "baseline444.jpg"), quality=90, subsampling=0)
img.save(os.path.join(here, "progressive.jpg"), quality=85, progressive=True, subsampling=2)
img.convert("L").save(os.path.join(here, "grey.jpg"), quality=90)
img.save(os.path.join(here, "restart.jpg"), quality=90, subsampling=2, restart_marker_blocks=3)
for name in ["baseline420", "baseline444", "progressive", "grey", "restart"]:
    Image.open(os.path.join(here, name + ".jpg")).convert("RGBA").save(os.path.join(here, name + ".ref.png"))
# PNG variants: 16-bit RGB, interlaced RGBA, 4-bit palette with transparency.
img.convert("RGBA").save(os.path.join(here, "interlaced.png"), interlace=1)
img.convert("RGBA").save(os.path.join(here, "plain.ref.png"))
img.quantize(16).save(os.path.join(here, "palette4.png"), bits=4)
img.quantize(16).convert("RGBA").save(os.path.join(here, "palette4.ref.png"))

# Pillow cannot write Adam7-interlaced or 16-bit RGB PNGs: build them by hand.
import struct, zlib
def chunk(t, data):
    c = struct.pack(">I", len(data)) + t + data
    return c + struct.pack(">I", zlib.crc32(t + data) & 0xffffffff)
def write_png(path, w, h, depth, ctype, rows_for_pass, interlace):
    raw = b"".join(rows_for_pass)
    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, depth, ctype, 0, 0, interlace))
    data += chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")
    open(path, "wb").write(data)
rgba = img.convert("RGBA"); W, H = rgba.size; P = rgba.load()
adam7 = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
rows = []
for (x0, y0, dx, dy) in adam7:
    for y in range(y0, H, dy):
        xs = list(range(x0, W, dx))
        if not xs: continue
        rows.append(b"\x00" + b"".join(bytes(P[x, y]) for x in xs))
write_png(os.path.join(here, "interlaced.png"), W, H, 8, 6, rows, 1)
rows16 = [b"\x00" + b"".join(struct.pack(">HHH", P[x, y][0] * 257, P[x, y][1] * 257, P[x, y][2] * 257) for x in range(W)) for y in range(H)]
write_png(os.path.join(here, "rgb16.png"), W, H, 16, 2, rows16, 0)
