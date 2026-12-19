"""Draws the TarazedCad application icon and writes every format the build uses.

    python tools/make_icon.py            # writes assets/icon/*

The mark: an extruded "T" (a solid, seen in 3/4) on the accent-blue tile, the foot of its stem in the selection
orange (a face picked, as in the program). Until v160 the mark was an "A", from the program's first name.
Geometry is defined once (in a 256-unit square) and rendered separately at every size, 8x supersampled, so the
small sizes are drawn, not shrunk; sizes up to 24 px fill the whole square and drop the shadow.

Outputs (assets/icon/):
    tarazedcad.svg            editable master (same geometry)
    tarazedcad.ico            Windows: 16, 20, 24, 32, 40, 48, 64, 256 (256 as PNG, the rest as 32-bit BMP)
    tarazedcad-<n>.png        16, 32, 48, 64, 128, 192, 256, 512 (window icons on Linux, README, docs; 192 and 512
                              are also the browser version's icons as an installed app, see web/)
Needs Pillow.
"""
import io
import os
import struct

from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "assets", "icon")

# ---- geometry (256-unit square) ----------------------------------------------------------------------------------
TILE = (12, 12, 244, 244)          # rounded tile
TILE_RADIUS = 54
TILE_TOP, TILE_BOTTOM = (0x22, 0xA8, 0xEC), (0x05, 0x66, 0xA8)   # around the accent #0696D7
DEPTH = (15, -13)                  # extrusion direction (towards the back, up and right)
# Front face of the "T" (its outline, with a corner where the orange foot begins), its counter (a "T" has none;
# a letter with a hole lists it here) and the foot of the stem, which is drawn in orange.
A_OUTER = [(50, 52), (206, 52), (206, 96), (150, 96), (150, 172), (150, 212), (106, 212), (106, 172), (106, 96), (50, 96)]
A_HOLE = []
A_BAR = [(106, 172), (150, 172), (150, 212), (106, 212)]
FRONT = (0xFF, 0xFF, 0xFF)
SIDE_TOP, SIDE_RIGHT = (0xC9, 0xE6, 0xF8), (0x86, 0xBE, 0xE4)     # faces turned up / turned right
BAR, BAR_SIDE = (0xFF, 0x96, 0x28), (0xD2, 0x6A, 0x0E)            # crossbar front / its top face in the counter
SHADOW = (0, 28, 56)


def add(p, d, t=1.0):
    return (p[0] + d[0] * t, p[1] + d[1] * t)


def inside(pt, poly):
    x, y = pt
    c = False
    for i in range(len(poly)):
        (x0, y0), (x1, y1) = poly[i], poly[(i + 1) % len(poly)]
        if (y0 > y) != (y1 > y) and x < x0 + (y - y0) * (x1 - x0) / (y1 - y0):
            c = not c
    return c


def solid(pt):
    return inside(pt, A_OUTER) and not (A_HOLE and inside(pt, A_HOLE))


def side_faces():
    """Visible side faces of the extrusion as (quad, colour), far ones first."""
    faces = []
    for loop, is_hole in ((A_OUTER, False), (A_HOLE, True)):
        n = len(loop)
        if n == 0:
            continue
        for i in range(n):
            a, b = loop[i], loop[(i + 1) % n]
            ex, ey = b[0] - a[0], b[1] - a[1]
            ln = (ex * ex + ey * ey) ** 0.5
            nx, ny = -ey / ln, ex / ln
            mid = ((a[0] + b[0]) / 2, (a[1] + b[1]) / 2)
            if solid((mid[0] + nx * 0.5, mid[1] + ny * 0.5)):
                nx, ny = -nx, -ny          # make it point away from the material
            if nx * DEPTH[0] + ny * DEPTH[1] <= 1e-9:
                continue                   # faces away from the viewer
            quad = [a, b, add(b, DEPTH), add(a, DEPTH)]
            on_bar = a in A_BAR and b in A_BAR        # a side of the orange foot
            col = BAR_SIDE if on_bar else (SIDE_TOP if -ny > 0.5 else SIDE_RIGHT)
            depth = (mid[0] * DEPTH[0] + mid[1] * DEPTH[1])
            faces.append((depth, quad, col))
    faces.sort(key=lambda f: -f[0])
    return [(q, c) for _, q, c in faces]


def render(size):
    small = size <= 24
    ss = 8
    n = size * ss
    k = n / 256.0

    def sc(pts):
        return [(x * k, y * k) for x, y in pts]

    img = Image.new("RGBA", (n, n), (0, 0, 0, 0))

    # tile with a vertical gradient
    grad = Image.new("RGBA", (n, n))
    gd = ImageDraw.Draw(grad)
    for y in range(n):
        t = y / (n - 1)
        c = tuple(int(TILE_TOP[i] + (TILE_BOTTOM[i] - TILE_TOP[i]) * t) for i in range(3))
        gd.line([(0, y), (n, y)], fill=c + (255,))
    mask = Image.new("L", (n, n), 0)
    if small:
        box, radius = (0, 0, n - 1, n - 1), TILE_RADIUS * k * 0.8   # fill the whole square at tiny sizes
    else:
        box, radius = tuple(v * k for v in TILE), TILE_RADIUS * k
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=radius, fill=255)
    img.paste(grad, (0, 0), mask)

    if not small:
        # soft shadow of the letter on the tile
        sh = Image.new("RGBA", (n, n), (0, 0, 0, 0))
        sd = ImageDraw.Draw(sh)
        sd.polygon(sc([add(p, (6, 9)) for p in A_OUTER]), fill=SHADOW + (95,))
        if A_HOLE:
            sd.polygon(sc([add(p, (6, 9)) for p in A_HOLE]), fill=(0, 0, 0, 0))
        sh = sh.filter(ImageFilter.GaussianBlur(7 * k))
        clip = Image.new("RGBA", (n, n), (0, 0, 0, 0))
        clip.paste(sh, (0, 0), mask)
        img = Image.alpha_composite(img, clip)

    # back face (with its counter), then the visible side faces, then the front face with its counter cut out
    back = Image.new("L", (n, n), 0)
    bd = ImageDraw.Draw(back)
    bd.polygon(sc([add(p, DEPTH) for p in A_OUTER]), fill=255)
    if A_HOLE:
        bd.polygon(sc([add(p, DEPTH) for p in A_HOLE]), fill=0)
    img.paste(SIDE_RIGHT + (255,), (0, 0), back)
    d = ImageDraw.Draw(img)
    for quad, col in side_faces():
        d.polygon(sc(quad), fill=col + (255,))
    front = Image.new("L", (n, n), 0)
    fd = ImageDraw.Draw(front)
    fd.polygon(sc(A_OUTER), fill=255)
    if A_HOLE:
        fd.polygon(sc(A_HOLE), fill=0)
    img.paste(FRONT + (255,), (0, 0), front)
    d = ImageDraw.Draw(img)
    d.polygon(sc(A_BAR), fill=BAR + (255,))
    return img.resize((size, size), Image.LANCZOS)


def svg():
    def pts(p):
        return " ".join(f"{x:.1f},{y:.1f}" for x, y in p)

    def hexc(c):
        return "#%02X%02X%02X" % c

    def hole(d):
        return f" M{pts([add(p, d) for p in A_HOLE])}Z" if A_HOLE else ""

    x0, y0, x1, y1 = TILE
    sides = "\n".join(f'  <polygon points="{pts(q)}" fill="{hexc(c)}"/>' for q, c in side_faces())
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 256 256">
  <!-- TarazedCad icon: generated by tools/make_icon.py (edit the geometry there, then re-run) -->
  <defs>
    <linearGradient id="tile" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="{hexc(TILE_TOP)}"/><stop offset="1" stop-color="{hexc(TILE_BOTTOM)}"/>
    </linearGradient>
  </defs>
  <rect x="{x0}" y="{y0}" width="{x1 - x0}" height="{y1 - y0}" rx="{TILE_RADIUS}" fill="url(#tile)"/>
  <path d="M{pts([add(p, DEPTH) for p in A_OUTER])}Z{hole(DEPTH)}" fill="{hexc(SIDE_RIGHT)}" fill-rule="evenodd"/>
{sides}
  <path d="M{pts(A_OUTER)}Z{hole((0, 0))}" fill="{hexc(FRONT)}" fill-rule="evenodd"/>
  <polygon points="{pts(A_BAR)}" fill="{hexc(BAR)}"/>
</svg>
"""


def bmp_entry(im):
    """32-bit BGRA DIB with an AND mask, as ICO entries for small sizes expect."""
    w, h = im.size
    px = im.load()
    rows = bytearray()
    for y in range(h - 1, -1, -1):
        for x in range(w):
            r, g, b, a = px[x, y]
            rows += bytes((b, g, r, a))
    mask_stride = ((w + 31) // 32) * 4
    mask = bytearray(mask_stride * h)
    for y in range(h - 1, -1, -1):
        row = (h - 1 - y) * mask_stride
        for x in range(w):
            if px[x, y][3] == 0:
                mask[row + x // 8] |= 0x80 >> (x % 8)
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, len(rows) + len(mask), 0, 0, 0, 0)
    return header + bytes(rows) + bytes(mask)


def write_ico(path, images):
    entries, blobs = [], []
    offset = 6 + 16 * len(images)
    for im in images:
        w, h = im.size
        if w >= 256:
            buf = io.BytesIO()
            im.save(buf, "PNG", optimize=True)
            data = buf.getvalue()
        else:
            data = bmp_entry(im)
        entries.append(struct.pack("<BBBBHHII", w % 256, h % 256, 0, 0, 1, 32, len(data), offset))
        blobs.append(data)
        offset += len(data)
    with open(path, "wb") as f:
        f.write(struct.pack("<HHH", 0, 1, len(images)))
        for e in entries:
            f.write(e)
        for b in blobs:
            f.write(b)


def main():
    os.makedirs(OUT, exist_ok=True)
    with open(os.path.join(OUT, "tarazedcad.svg"), "w") as f:
        f.write(svg())
    ico_sizes = [16, 20, 24, 32, 40, 48, 64, 256]
    write_ico(os.path.join(OUT, "tarazedcad.ico"), [render(s) for s in ico_sizes])
    for s in (16, 32, 48, 64, 128, 192, 256, 512):
        render(s).save(os.path.join(OUT, f"tarazedcad-{s}.png"), optimize=True)
    print("wrote", os.path.relpath(OUT))


if __name__ == "__main__":
    main()
