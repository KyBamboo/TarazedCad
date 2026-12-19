"""Regenerates the WebP decoder test assets. Each NAME.webp has a NAME.ref.png holding Pillow's (libwebp's) RGBA decode.

Needs Pillow with WebP support. Optional, for the files Pillow cannot make:
  LIBWEBP=/path/to/libwebp  (a source checkout with a CMake build in $LIBWEBP_BUILD, default $LIBWEBP/build)
                            -> encoder settings Pillow does not expose: partitions, segments, simple filter, sharpness,
                               alpha compression/filtering;
  ffmpeg with libvpx        -> VP8 key frames from libvpx, which (unlike libwebp) uses loop-filter and quantizer deltas.
Files whose tool is missing are kept as they are.

The committed files were made with Pillow 12.3 (libwebp 1.6.0), libwebp commit 1844042 for the encoder helper and
ffmpeg's libvpx:  LIBWEBP=~/libwebp LIBWEBP_BUILD=~/libwebp-build python3 make_webp_images.py
"""
import math, os, random, shutil, struct, subprocess, tempfile
from PIL import Image, ImageDraw

here = os.path.dirname(os.path.abspath(__file__))
tmp = tempfile.mkdtemp()


def clamp(v):
    return 0 if v < 0 else 255 if v > 255 else int(v)


def smooth(w, h):
    """Flat areas and soft gradients: 16x16 prediction at the frame edges and DC-only macroblocks."""
    im = Image.new("RGB", (w, h), (90, 140, 200))
    px = im.load()
    for y in range(h // 2, h):
        for x in range(w):
            px[x, y] = (clamp(60 + 2 * x), clamp(100 + y), 120)
    ImageDraw.Draw(im).ellipse([w // 4, h // 8, w // 2, h // 2], fill=(240, 220, 120))
    return im


def scene(w, h, seed, alpha=False):
    """Photo-like content: gradients, a texture, noise and hard edges, so every predictor and filter path fires."""
    rnd = random.Random(seed)
    im = Image.new("RGBA", (w, h))
    px = im.load()
    for y in range(h):
        for x in range(w):
            n = rnd.randint(-18, 18)
            r = 255 * x / (w - 1) + n
            g = 255 * y / (h - 1) - n
            b = 128 + 90 * math.sin(x * 0.45 + y * 0.3) + n / 2
            a = 255
            if alpha:
                d = math.hypot(x - w * 0.6, y - h * 0.4) / max(w, h)
                a = 255 - 400 * d + rnd.randint(-6, 6)
            px[x, y] = (clamp(r), clamp(g), clamp(b), clamp(a))
    d = ImageDraw.Draw(im)
    d.rectangle([w // 8, h // 6, w // 3, h // 2], fill=(20, 160, 60, 255))
    d.ellipse([w // 2, h // 5, w - 3, h - 4], fill=(230, 210, 40, 200 if alpha else 255))
    d.line([0, h - 1, w - 1, 0], fill=(255, 255, 255, 255), width=2)
    for i in range(0, w // 3, 2):  # fine checker: sharp detail for the 4x4 intra modes
        for j in range(0, h // 4):
            if (i // 2 + j) % 2 == 0:
                d.point((w - w // 3 + i, h - h // 4 + j - 1), fill=(0, 0, 0, 255))
    if alpha:
        d.rectangle([2, h - h // 3, w // 4, h - 2], fill=(90, 40, 200, 0))  # fully transparent
    return im


def out(name):
    return os.path.join(here, name)


def save_ref(name):
    Image.open(out(name + ".webp")).convert("RGBA").save(out(name + ".ref.png"))


def pil(name, im, **kw):
    im.save(out(name + ".webp"), "WEBP", **kw)
    save_ref(name)


# ------------------------------------------------------------------ libwebp encoder helper

HELPER_C = r"""
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "webp/encode.h"
// helper in.rgba W H out.webp key=value ...
int main(int argc, char** argv) {
  int w = atoi(argv[2]), h = atoi(argv[3]), i;
  uint8_t* rgba = (uint8_t*)malloc((size_t)w * h * 4);
  FILE* f = fopen(argv[1], "rb");
  if (fread(rgba, 1, (size_t)w * h * 4, f) != (size_t)w * h * 4) return 2;
  fclose(f);
  WebPConfig c;
  WebPConfigInit(&c);
  for (i = 5; i < argc; ++i) {
    char k[64]; double v;
    if (sscanf(argv[i], "%63[^=]=%lf", k, &v) != 2) return 3;
#define OPT(name, field) else if (!strcmp(k, name)) c.field = v;
    if (0) {}
    OPT("q", quality) OPT("m", method) OPT("lossless", lossless) OPT("segments", segments)
    OPT("partitions", partitions) OPT("sns", sns_strength) OPT("f", filter_strength)
    OPT("sharpness", filter_sharpness) OPT("strong", filter_type) OPT("alpha_compression", alpha_compression)
    OPT("alpha_filtering", alpha_filtering) OPT("alpha_quality", alpha_quality) OPT("exact", exact)
    OPT("sharp_yuv", use_sharp_yuv) OPT("near_lossless", near_lossless) OPT("low_memory", low_memory)
    else return 4;
  }
  WebPPicture pic;
  WebPPictureInit(&pic);
  pic.width = w; pic.height = h; pic.use_argb = c.lossless;
  if (!WebPPictureImportRGBA(&pic, rgba, w * 4)) return 5;
  WebPMemoryWriter wr;
  WebPMemoryWriterInit(&wr);
  pic.writer = WebPMemoryWrite; pic.custom_ptr = &wr;
  if (!WebPValidateConfig(&c) || !WebPEncode(&c, &pic)) { fprintf(stderr, "encode error %d\n", pic.error_code); return 6; }
  f = fopen(argv[4], "wb");
  fwrite(wr.mem, 1, wr.size, f);
  fclose(f);
  return 0;
}
"""

helper = None
libwebp = os.environ.get("LIBWEBP")
if libwebp:
    build = os.environ.get("LIBWEBP_BUILD", os.path.join(libwebp, "build"))
    src = os.path.join(tmp, "helper.c")
    open(src, "w").write(HELPER_C)
    helper = os.path.join(tmp, "helper")
    subprocess.check_call(["gcc", "-O2", "-I" + os.path.join(libwebp, "src"), src, os.path.join(build, "libwebp.a"),
                           os.path.join(build, "libsharpyuv.a"), "-lm", "-lpthread", "-o", helper])


def enc(name, im, **opts):
    """Encodes with libwebp's full WebPConfig (skipped without LIBWEBP)."""
    if helper is None:
        print("skip (no LIBWEBP):", name)
        return
    raw = os.path.join(tmp, "in.rgba")
    open(raw, "wb").write(im.convert("RGBA").tobytes())
    subprocess.check_call([helper, raw, str(im.width), str(im.height), out(name + ".webp")]
                          + ["%s=%s" % kv for kv in opts.items()])
    save_ref(name)


# ------------------------------------------------------------------ RIFF helpers for hand-made files

def chunk(tag, payload):
    c = tag + struct.pack("<I", len(payload)) + payload
    return c + (b"\0" if len(payload) & 1 else b"")


def riff(body):
    return b"RIFF" + struct.pack("<I", 4 + len(body)) + b"WEBP" + body


def chunks(data):
    """Top-level chunks of a WebP file as (tag, payload)."""
    pos, res = 12, []
    while pos + 8 <= len(data):
        tag, size = data[pos:pos + 4], struct.unpack("<I", data[pos + 4:pos + 8])[0]
        res.append((tag, data[pos + 8:pos + 8 + size]))
        pos += 8 + size + (size & 1)
    return res


def vp8x(flags, w, h):
    return chunk(b"VP8X", struct.pack("<I", flags) + struct.pack("<I", w - 1)[:3] + struct.pack("<I", h - 1)[:3])


def lossy_chunk(im, quality=75):
    """The "VP8 " chunk of a lossy RGB encode."""
    path = os.path.join(tmp, "l.webp")
    im.convert("RGB").save(path, "WEBP", quality=quality)
    return dict(chunks(open(path, "rb").read()))[b"VP8 "]


def lossless_payload(im):
    """VP8L chunk payload of a lossless encode."""
    path = os.path.join(tmp, "ll.webp")
    im.save(path, "WEBP", lossless=True, exact=True)
    return dict(chunks(open(path, "rb").read()))[b"VP8L"]


def alpha_filter(a, w, h, method):
    """Forward alpha prediction filter (1 horizontal, 2 vertical, 3 gradient) as in libwebp's filters.c."""
    res = bytearray(w * h)
    for y in range(h):
        for x in range(w):
            if y == 0:
                pred = a[x - 1] if x > 0 else 0
            elif method == 1:
                pred = a[y * w + x - 1] if x > 0 else a[(y - 1) * w]
            elif method == 2:
                pred = a[(y - 1) * w + x]
            else:
                if x == 0:
                    pred = a[(y - 1) * w]
                else:
                    pred = clamp(a[y * w + x - 1] + a[(y - 1) * w + x] - a[(y - 1) * w + x - 1])
            res[y * w + x] = (a[y * w + x] - pred) & 255
    return bytes(res)


def alph_file(name, im, method, filt):
    """Lossy colour + a hand-built ALPH chunk: method 0 = raw bytes, 1 = VP8L (values in green), any filter."""
    w, h = im.size
    a = im.getchannel("A").tobytes()
    res = alpha_filter(a, w, h, filt) if filt else a
    if method == 0:
        payload = res
    else:
        g = Image.frombytes("L", (w, h), res)
        z = Image.new("L", (w, h), 0)
        payload = lossless_payload(Image.merge("RGB", (z, g, z)))[5:]  # drop the 5-byte VP8L header
    alph = chunk(b"ALPH", bytes([method | (filt << 2)]) + payload)
    open(out(name + ".webp"), "wb").write(riff(vp8x(0x10, w, h) + alph + chunk(b"VP8 ", lossy_chunk(im))))
    save_ref(name)


def anmf(x, y, w, h, frame_chunks, duration=100, flags=0):
    hdr = struct.pack("<I", x // 2)[:3] + struct.pack("<I", y // 2)[:3] + struct.pack("<I", w - 1)[:3] \
        + struct.pack("<I", h - 1)[:3] + struct.pack("<I", duration)[:3] + bytes([flags])
    return chunk(b"ANMF", hdr + frame_chunks)


# ------------------------------------------------------------------ the files

big, small = scene(64, 48, 1), scene(37, 23, 2)
big_a, small_a = scene(64, 48, 3, alpha=True), scene(37, 23, 4, alpha=True)

# Lossless.
pil("ll_photo", big.convert("RGB"), lossless=True)
pil("ll_photo_alpha", small_a, lossless=True, quality=100, method=6, exact=True)
pil("ll_m0", big_a, lossless=True, quality=0, method=0, exact=True)
for n in (2, 4, 16, 200):  # colour indexing: 8, 4, 2 and 1 pixels per byte
    pal = (big if n == 200 else small).convert("RGB").quantize(n).convert("RGBA")
    pil("ll_palette%d" % n, pal, lossless=True, method=6, exact=True)

# Hand-written VP8L streams for paths libwebp's encoder never takes.
class Bits:
    """LSB-first bit writer."""
    def __init__(self):
        self.acc, self.n, self.data = 0, 0, bytearray()

    def put(self, v, n):
        self.acc |= v << self.n
        self.n += n
        while self.n >= 8:
            self.data.append(self.acc & 255)
            self.acc >>= 8
            self.n -= 8

    def done(self):
        return bytes(self.data) + (bytes([self.acc]) if self.n else b"")

    def header(self, w, h):
        self.put(0x2f, 8); self.put(w - 1, 14); self.put(h - 1, 14); self.put(1, 1); self.put(0, 3)

    def code(self, *syms):
        """A 'simple' prefix code of one or two symbols (two symbols: bit 0 = the smaller one)."""
        self.put(1, 1); self.put(len(syms) - 1, 1)
        if syms[0] < 2: self.put(0, 1); self.put(syms[0], 1)
        else: self.put(1, 1); self.put(syms[0], 8)
        if len(syms) == 2: self.put(syms[1], 8)

    def group(self, green, red, blue, alpha):
        for c in (green, red, blue, alpha, (0,)):
            self.code(*c)


def vp8l_file(name, payload):
    open(out(name + ".webp"), "wb").write(riff(chunk(b"VP8L", payload)))
    save_ref(name)


# Meta prefix codes with sparse group ids 0 and 300: libwebp renumbers the groups (and still reads the 299 unused ones).
b = Bits()
b.header(8, 4)
b.put(0, 1)                                 # no transform
b.put(0, 1)                                 # no colour cache
b.put(1, 1); b.put(0, 3)                    # meta prefix codes, 4x4 tiles -> a 2x1 entropy image
b.put(0, 1)                                 # entropy image: no colour cache
b.group((0, 44), (0, 1), (0,), (0,))        # group id = (red << 8) | green
b.put(0, 1); b.put(0, 1)                    # pixel 0: green 0, red 0 -> group 0
b.put(1, 1); b.put(1, 1)                    # pixel 1: green 44, red 1 -> group 300
for g in range(301):
    if g == 0: b.group((10, 20), (200,), (30,), (255,))
    elif g == 300: b.group((100, 150), (5,), (60, 70), (128,))
    else: b.group((77,), (77,), (77,), (77,))  # unused
for y in range(4):
    for x in range(8):
        b.put((x + y) & 1, 1)                 # green
        if x >= 4: b.put((x * y) & 1, 1)       # blue of group 300
vp8l_file("ll_sparse_groups", b.done())

# Predictor modes 14 and 15 (reserved): libwebp predicts black, like mode 0.
b = Bits()
b.header(5, 3)
b.put(1, 1); b.put(0, 2); b.put(0, 3)       # predictor transform, 4x4 tiles -> 2x1 mode image
b.put(0, 1)                                 # mode image: no colour cache
b.group((14, 15), (0,), (0,), (0,))
b.put(0, 1); b.put(1, 1)                    # tile 0: mode 14, tile 1: mode 15
b.put(0, 1)                                 # no more transforms
b.put(0, 1); b.put(0, 1)                    # no colour cache, no meta prefix codes
b.group((3, 9), (1, 200), (7,), (0, 255))
for i in range(15):
    b.put(i & 1, 1); b.put((i >> 1) & 1, 1); b.put((i >> 2) & 1, 1)  # green, red, alpha
vp8l_file("ll_predictor14", b.done())

# Lossy, Pillow (libwebp defaults: segments, normal filter, partition 0).
pil("lossy_q20", big.convert("RGB"), quality=20)
pil("lossy_q75", big.convert("RGB"), quality=75)
pil("lossy_q95", small.convert("RGB"), quality=95)
pil("lossy_q75_m0", small.convert("RGB"), quality=75, method=0)
pil("lossy_q100_m6", small.convert("RGB"), quality=100, method=6)
pil("lossy_alpha", small_a, quality=70, alpha_quality=100)
pil("lossy_smooth", smooth(64, 48), quality=50)
flat = Image.new("RGB", (64, 48), (90, 140, 200))
ImageDraw.Draw(flat).rectangle([40, 30, 52, 40], fill=(240, 60, 20))
pil("lossy_skip", flat, quality=60, method=1)  # skipped macroblocks (methods >= 3 never signal skips)

# Lossy, finer libwebp control.
enc("lossy_simple_filter", big, q=60, strong=0, f=60, sharpness=0)
enc("lossy_sharpness", big, q=40, strong=1, f=80, sharpness=5, segments=4)
enc("lossy_sharpness2", small, q=50, strong=1, f=50, sharpness=2)
# libwebp only writes several token partitions without its token buffer (low_memory).
enc("lossy_partitions", big, q=80, partitions=3, segments=4, sns=100, low_memory=1)  # 8 partitions, 5 of them empty
enc("lossy_partitions2", small, q=30, partitions=1, segments=2, low_memory=1)
enc("lossy_strong_filter", big, q=5, strong=1, f=100, sharpness=0)  # filter level >= 40
enc("lossy_one_segment", small, q=70, segments=1, f=30)
enc("lossy_no_filter", small, q=70, f=0)
enc("lossy_sharp_yuv", big, q=85, sharp_yuv=1)
enc("alpha_raw", small_a, q=70, alpha_compression=0, alpha_filtering=0)
enc("alpha_vp8l_best", big_a, q=70, alpha_compression=1, alpha_filtering=2)
enc("alpha_levels", small_a, q=70, alpha_compression=1, alpha_filtering=1, alpha_quality=40)

# Hand-made ALPH chunks: every filter, raw and VP8L-coded.
for m in (0, 1):
    for flt in (1, 2, 3):
        alph_file("alpha_m%d_f%d" % (m, flt), small_a, m, flt)

# Extended file with ICCP / EXIF / XMP chunks around the image.
from PIL import ImageCms
icc = bytearray(ImageCms.ImageCmsProfile(ImageCms.createProfile("sRGB")).tobytes())
icc[24:36] = bytes(12)  # creation date: keep the file reproducible
pil("ext_metadata", small_a, quality=80, icc_profile=bytes(icc), exif=b"Exif\0\0MM\0*\0\0\0\x08\0\0", xmp=b"<x:xmpmeta/>")

# Animation made by Pillow (libwebp's WebPAnimEncoder).
frames = [scene(48, 40, 6, alpha=True), scene(48, 40, 7)]
frames[0].save(out("anim_pillow.webp"), "WEBP", save_all=True, append_images=frames[1:], duration=[80, 120], quality=80)
save_ref("anim_pillow")
# Animation built by hand: a 30x20 lossy+alpha first frame at (6, 4) on a 48x40 canvas, then a lossless frame.
f1 = scene(30, 20, 8, alpha=True)
path = os.path.join(tmp, "f1.webp")
f1.save(path, "WEBP", quality=80)
c1 = dict(chunks(open(path, "rb").read()))
frame1 = chunk(b"ALPH", c1[b"ALPH"]) + chunk(b"VP8 ", c1[b"VP8 "])
frame2 = chunk(b"VP8L", lossless_payload(scene(48, 40, 9)))
anim = vp8x(0x02 | 0x10, 48, 40) + chunk(b"ANIM", struct.pack("<IH", 0xff00ff00, 0)) \
    + anmf(6, 4, 30, 20, frame1) + anmf(0, 0, 48, 40, frame2, flags=2)
open(out("anim_offset.webp"), "wb").write(riff(anim))
save_ref("anim_offset")

# Key frames from libvpx: loop-filter deltas (ref 0, mode 0) at filter level 33, and a Y2-DC quantizer delta at Q 0.
def libvpx(name, *args):
    if not shutil.which("ffmpeg"):
        print("skip (no ffmpeg):", name)
        return
    w, h = big.size
    yb, cb, cr = big.convert("RGB").convert("YCbCr").split()
    yuv = yb.tobytes() + cb.resize((w // 2, h // 2)).tobytes() + cr.resize((w // 2, h // 2)).tobytes()
    open(os.path.join(tmp, "in.yuv"), "wb").write(yuv)
    ivf = os.path.join(tmp, "out.ivf")
    subprocess.check_call(["ffmpeg", "-loglevel", "error", "-y", "-f", "rawvideo", "-pix_fmt", "yuv420p", "-s", "%dx%d" % (w, h),
                           "-i", os.path.join(tmp, "in.yuv"), "-frames:v", "1", "-c:v", "libvpx"] + list(args) + ["-f", "ivf", ivf])
    data = open(ivf, "rb").read()
    size = struct.unpack("<I", data[32:36])[0]
    open(out(name + ".webp"), "wb").write(riff(chunk(b"VP8 ", data[44:44 + size])))
    save_ref(name)


libvpx("vp8_libvpx", "-qmin", "50", "-qmax", "63", "-b:v", "20k")
libvpx("vp8_libvpx_q0", "-qmin", "0", "-qmax", "0", "-crf", "0", "-b:v", "10M")

shutil.rmtree(tmp)
print("done")
