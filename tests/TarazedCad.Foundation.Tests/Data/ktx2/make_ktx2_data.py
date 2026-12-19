"""Regenerates the KTX2 / Basis Universal decoder test files.

Needs Pillow, python-zstandard and the basisu command-line tool built from
https://github.com/BinomialLLC/basis_universal (pass its path as the first argument or set BASISU).

* src64.png / src70x38.png: RGBA sources with gradients, hard edges, grey+alpha areas, noise and solid blocks.
* srcmodes.png: smooth ramps (some with alpha) plus 4x4 blocks lying exactly on 5-bit endpoint/weight grids, which
  make basisu pick UASTC modes 12 and 18 (unused by the other files) for uastc_64_modes.ktx2.
* uastc_64_random.ktx2: uastc_64_rgba.ktx2 with its 256 blocks replaced by random blocks of all 19 UASTC modes
  (random endpoints, weights, dual-plane channels; partition patterns kept in range), unpacked by basisu.
* etc1s_64_video.ktx2: a 3-frame ETC1S video (KTXanimData, P-frames) of the opaque src64 panned; level 0 layer 0 is
  the I-frame, compared with basisu's unpack of layer 0.
* <name>.ktx2: basisu encodes (ETC1S and UASTC LDR 4x4, with/without alpha, zstd, RDO, mipmaps, qualities).
* <name>.ref.png: basisu -unpack's RGBA32 output for level 0 (the transcoder's own unpack), used as exact reference.
* etc1s_64_rgba_lu.ktx2: etc1s_64_rgba.ktx2 with KTXorientation "lu" added (decode = reference flipped both ways).
* raw_*.ktx2: hand-written uncompressed R8/R8G8/R8G8B8/R8G8B8A8 files (none/Zstandard/ZLIB supercompression,
  "ru" orientation, two mip levels); their expected pixels are derived from the sources by Ktx2Tests.cs.
* Dot_C.ktx2 / Dot_N.ktx2: textures of the Khronos glTF sample model "Car Concept" (ETC1S and UASTC+zstd,
  written by libktx), CC-BY 4.0, (c) 2024 Darmstadt Graphics Group GmbH, artist Eric Chadwick.
"""
import glob, math, os, random, shutil, struct, subprocess, sys, tempfile, urllib.request, zlib
import zstandard
from PIL import Image, ImageChops, ImageDraw

here = os.path.dirname(os.path.abspath(__file__))
basisu = sys.argv[1] if len(sys.argv) > 1 else os.environ.get("BASISU", "basisu")


def xorshift(seed):
    x = seed
    while True:
        x ^= (x << 13) & 0xFFFFFFFF
        x ^= x >> 17
        x ^= (x << 5) & 0xFFFFFFFF
        yield x


def src64():
    w = h = 64
    im = Image.new("RGBA", (w, h))
    px = im.load()
    g = xorshift(7)
    for y in range(h):
        for x in range(w):
            if x < 32 and y < 32:      # smooth colour gradient, opaque
                px[x, y] = (x * 8, y * 8, 255 - x * 4, 255)
            elif y < 32:               # hard-edged colour shapes on a flat background
                px[x, y] = (30, 60, 200, 255)
            elif x < 32:               # grey with an alpha ramp (luminance+alpha blocks)
                v = (x * 8 + y * 3) & 255
                px[x, y] = (v, v, v, (y - 32) * 8)
            else:                      # noisy colour with independent alpha
                r = next(g)
                px[x, y] = (r & 255, (r >> 8) & 255, (r >> 16) & 255, 64 + ((r >> 24) & 127))
    d = ImageDraw.Draw(im)
    d.ellipse([36, 2, 58, 24], fill=(240, 220, 30, 255))
    d.rectangle([33, 20, 44, 30], fill=(200, 20, 40, 255))
    d.line([32, 31, 63, 0], fill=(255, 255, 255, 255), width=1)
    d.rectangle([4, 4, 11, 11], fill=(0, 0, 0, 0))   # fully transparent hole
    return im


def src70x38():
    w, h = 70, 38
    im = Image.new("RGBA", (w, h))
    px = im.load()
    for y in range(h):
        for x in range(w):
            stripe = ((x + y) // 5) % 2
            px[x, y] = ((x * 255) // (w - 1), 200 if stripe else 40, (y * 255) // (h - 1), 255 - (x * 255) // (w - 1))
    d = ImageDraw.Draw(im)
    d.rectangle([8, 8, 23, 23], fill=(90, 160, 60, 255))      # solid blocks
    d.ellipse([40, 6, 66, 32], fill=(250, 250, 250, 180))
    d.line([0, 37, 69, 0], fill=(0, 0, 0, 255), width=2)
    return im


def srcmodes():
    w = h = 64
    im = Image.new("RGBA", (w, h))
    px = im.load()
    for y in range(h):
        for x in range(w):
            q = (x // 16) + 4 * (y // 16)       # 16 tiles of slightly curved two-colour ramps, odd tiles with alpha
            fx, fy = (x % 16) / 15.0, (y % 16) / 15.0
            c0 = ((q * 53) % 256, (q * 97 + 40) % 256, (q * 151 + 90) % 256)
            c1 = ((q * 29 + 128) % 256, (q * 71 + 10) % 256, (q * 13 + 200) % 256)
            tt = min(max(fx * 0.6 + fy * 0.4 + 0.04 * math.sin(fx * 7 + q) * math.cos(fy * 5), 0), 1)
            rgb = tuple(int(round(a + (b - a) * tt)) for a, b in zip(c0, c1))
            a = 255 if q % 2 == 0 else int(round(40 + 200 * (1 - tt) + 6 * math.sin(fx * 11)))
            px[x, y] = rgb + (max(0, min(255, a)),)
    # Top-left 32x32: opaque blocks interpolated exactly between 5-bit endpoints with mostly odd 5-bit weights.
    w5 = [0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 34, 36, 38, 40, 42, 44, 46, 48, 50, 52, 54, 56, 58,
          60, 62, 64]

    def interp(lo, hi, wt):
        lo, hi = (lo << 8) | lo, (hi << 8) | hi
        return ((lo * (64 - wt) + hi * wt + 32) >> 6) >> 8

    def q5(v):
        return (v << 3) | (v >> 2)

    r = random.Random(5)
    for by in range(8):
        for bx in range(8):
            e0 = [q5(r.randrange(32)) for _ in range(3)]
            e1 = [q5(r.randrange(32)) for _ in range(3)]
            ks = [0, 31] + [r.randrange(16) * 2 + 1 for _ in range(14)]
            r.shuffle(ks)
            for i, k in enumerate(ks):
                px[bx * 4 + i % 4, by * 4 + i // 4] = tuple(interp(a, b, w5[k]) for a, b in zip(e0, e1)) + (255,)
    return im


def run(*args):
    subprocess.run([basisu, *args], check=True, stdout=subprocess.DEVNULL)


def unpack_reference(name):
    tmp = tempfile.mkdtemp()
    try:
        shutil.copy(os.path.join(here, name + ".ktx2"), tmp)
        subprocess.run([basisu, "-unpack", "-no_ktx", name + ".ktx2"], cwd=tmp, check=True, stdout=subprocess.DEVNULL)
        ref = os.path.join(tmp, name + "_unpacked_rgba_RGBA32_level_0_face_0_layer0000.png")
        Image.open(ref).convert("RGBA").save(os.path.join(here, name + ".ref.png"), optimize=True)
    finally:
        shutil.rmtree(tmp)


# ---- KTX2 writing helpers (uncompressed formats and metadata injection)

KTX2_ID = bytes([0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A])


def align(n, a):
    return (n + a - 1) // a * a


def kvd_bytes(pairs):
    out = b""
    for k, v in pairs:
        kv = k.encode() + b"\0" + v
        out += struct.pack("<I", len(kv)) + kv
        out += b"\0" * (align(len(out), 4) - len(out))
    return out


def dfd_rgba(channels, srgb):
    # Basic descriptor block: RGBSDA colour model, BT.709 primaries, 8-bit unsigned samples.
    ids = [0, 1, 2, 15][:channels]
    samples = b""
    for i, cid in enumerate(ids):
        qualifier = 0x10 if (cid == 15 and srgb) else 0     # alpha is linear in sRGB formats
        samples += struct.pack("<HBBIII", 8 * i, 7, cid | qualifier, 0, 0, 255)
    block_size = 24 + len(samples)
    block = struct.pack("<IHHBBBB4B8B", 0, 2, block_size, 1, 1, 2 if srgb else 1, 0, 0, 0, 0, 0,
                        channels, 0, 0, 0, 0, 0, 0, 0) + samples
    return struct.pack("<I", 4 + len(block)) + block


def write_ktx2(path, vk_format, width, height, levels, dfd, kvd, scheme=0, texel_bytes=1):
    """levels: list of raw level images, level 0 first; scheme 0 none, 2 zstd, 3 zlib."""
    payloads = []
    for raw in levels:
        if scheme == 2:
            payloads.append((zstandard.ZstdCompressor(level=9).compress(raw), len(raw)))
        elif scheme == 3:
            payloads.append((zlib.compress(raw, 9), len(raw)))
        else:
            payloads.append((raw, len(raw)))
    n = len(levels)
    dfd_off = 80 + 24 * n
    kvd_off = dfd_off + len(dfd)
    pos = kvd_off + len(kvd)
    unit = {1: 4, 2: 4, 3: 12, 4: 4}[texel_bytes] if scheme == 0 else 1
    body = bytearray()
    index = [None] * n
    for lv in reversed(range(n)):          # smallest level first, as the spec lays them out
        start = align(pos + len(body), unit)
        body += b"\0" * (start - pos - len(body))
        data, ulen = payloads[lv]
        index[lv] = (start, len(data), ulen)
        body += data
    hdr = KTX2_ID + struct.pack("<IIIIIIIIIIIIIQQ", vk_format, 1, width, height, 0, 0, 1, n, scheme,
                                 dfd_off, len(dfd), kvd_off if kvd else 0, len(kvd), 0, 0)
    for off, ln, ulen in index:
        hdr += struct.pack("<QQQ", off, ln, ulen)
    with open(path, "wb") as f:
        f.write(hdr + dfd + kvd + bytes(body))


def add_orientation(src_path, dst_path, orientation):
    d = open(src_path, "rb").read()
    (vk, ts, w, h, dep, layers, faces, nlev, scheme, dfd_off, dfd_len, kvd_off, kvd_len, sgd_off, sgd_len) = \
        struct.unpack_from("<IIIIIIIIIIIIIQQ", d, 12)
    n = max(nlev, 1)
    levels = [struct.unpack_from("<QQQ", d, 80 + 24 * i) for i in range(n)]
    dfd = d[dfd_off:dfd_off + dfd_len]
    kvd = d[kvd_off:kvd_off + kvd_len] if kvd_len else b""
    kvd += kvd_bytes([("KTXorientation", orientation.encode() + b"\0")])
    old_start = sgd_off if sgd_len else min(l[0] for l in levels)
    new_kvd_off = 80 + 24 * n + dfd_len
    new_start = align(new_kvd_off + len(kvd), 8)
    delta = new_start - old_start
    hdr = d[:12] + struct.pack("<IIIIIIIIIIIIIQQ", vk, ts, w, h, dep, layers, faces, nlev, scheme,
                               80 + 24 * n, dfd_len, new_kvd_off, len(kvd), sgd_off + delta if sgd_len else 0, sgd_len)
    for off, ln, ulen in levels:
        hdr += struct.pack("<QQQ", off + delta, ln, ulen)
    out = hdr + dfd + kvd
    out += b"\0" * (new_start - len(out)) + d[old_start:]
    open(dst_path, "wb").write(out)


# UASTC mode code (value, length) and total hint bits per mode (basisu_transcoder.cpp g_uastc_mode_huff_codes,
# g_uastc_mode_total_hint_bits) and the partition pattern field: mode -> (bits, number of patterns).
UASTC_CODES = [(0x1, 4), (0x35, 6), (0x1D, 5), (0x3, 5), (0x13, 5), (0xB, 5), (0x1B, 5), (0x7, 5), (0x17, 5), (0xF, 5),
               (0x2, 3), (0x0, 2), (0x6, 3), (0x1F, 5), (0xD, 5), (0x5, 7), (0x15, 6), (0x25, 6), (0x9, 4)]
UASTC_HINT_BITS = [15, 15, 15, 15, 15, 15, 15, 15, 0, 23, 17, 17, 17, 23, 23, 23, 23, 23, 15]
UASTC_PATTERN_FIELD = {2: (5, 30), 4: (5, 30), 9: (5, 30), 16: (5, 30), 7: (5, 19), 3: (4, 11)}


def random_uastc_blocks(count, seed):
    r = random.Random(seed)
    out = b""
    for i in range(count):
        mode = i % 19
        v = r.getrandbits(128)
        code, n = UASTC_CODES[mode]
        v = (v & ~((1 << n) - 1)) | code
        if mode in UASTC_PATTERN_FIELD:
            bits, total = UASTC_PATTERN_FIELD[mode]
            at = n + UASTC_HINT_BITS[mode]
            v = (v & ~(((1 << bits) - 1) << at)) | (r.randrange(total) << at)
        out += v.to_bytes(16, "little")
    return out


def replace_level0(src_path, dst_path, payload):
    d = bytearray(open(src_path, "rb").read())
    off, ln, ulen = struct.unpack_from("<QQQ", d, 80)
    assert ln == len(payload) == ulen and struct.unpack_from("<I", d, 12 + 32)[0] == 0
    d[off:off + ln] = payload
    open(dst_path, "wb").write(bytes(d))


def main():
    for f in glob.glob(os.path.join(here, "*.ktx2")) + glob.glob(os.path.join(here, "*.png")):
        os.remove(f)
    a, b = src64(), src70x38()
    a.save(os.path.join(here, "src64.png"), optimize=True)
    b.save(os.path.join(here, "src70x38.png"), optimize=True)
    srcmodes().save(os.path.join(here, "srcmodes.png"), optimize=True)
    tmp = tempfile.mkdtemp()
    try:
        a_rgb = os.path.join(tmp, "src64_opaque.png")
        b_rgb = os.path.join(tmp, "src70x38_opaque.png")
        a.convert("RGB").save(a_rgb)
        b.convert("RGB").save(b_rgb)
        a_png, b_png = os.path.join(here, "src64.png"), os.path.join(here, "src70x38.png")
        frames = [os.path.join(tmp, f"frame{i}.png") for i in range(3)]
        for i, fr in enumerate(frames):
            ImageChops.offset(a.convert("RGB"), 3 * i, i).save(fr)
        encodes = {
            "etc1s_64_rgb": [a_rgb],
            "etc1s_64_rgba": [a_png],
            "etc1s_64_rgba_mip": [a_png, "-mipmap"],
            "etc1s_70x38_rgba_q255": [b_png, "-q", "255"],
            "etc1s_70x38_rgb_q16_linear": [b_rgb, "-q", "16", "-linear"],
            "uastc_64_rgba": [a_png, "-uastc", "-ktx2_no_zstandard"],
            "uastc_64_rgba_rdo": [a_png, "-uastc", "-uastc_rdo_l", "2.0", "-ktx2_zstandard_level", "9"],
            "uastc_70x38_rgba_zstd": [b_png, "-uastc", "-uastc_level", "3", "-ktx2_zstandard_level", "19", "-mipmap"],
            "uastc_70x38_rgb_linear": [b_rgb, "-uastc", "-uastc_level", "4", "-linear", "-ktx2_no_zstandard"],
            "uastc_64_rgb_l0": [a_rgb, "-uastc", "-uastc_level", "0"],
            "etc1s_64_video": [frames[0], "-file", frames[1], "-file", frames[2], "-tex_type", "video"],
            "uastc_64_modes": [os.path.join(here, "srcmodes.png"), "-uastc", "-uastc_level", "3", "-ktx2_no_zstandard"],
        }
        for name, args in encodes.items():
            run("-file", args[0], *args[1:], "-output_file", os.path.join(here, name + ".ktx2"), "-quiet")
            unpack_reference(name)
    finally:
        shutil.rmtree(tmp)

    add_orientation(os.path.join(here, "etc1s_64_rgba.ktx2"), os.path.join(here, "etc1s_64_rgba_lu.ktx2"), "lu")
    replace_level0(os.path.join(here, "uastc_64_rgba.ktx2"), os.path.join(here, "uastc_64_random.ktx2"),
                   random_uastc_blocks(256, 99))
    unpack_reference("uastc_64_random")

    # Uncompressed formats. VK_FORMAT_R8_UNORM 9, R8_SRGB 15, R8G8_UNORM 16, R8G8B8_UNORM 23, R8G8B8A8_SRGB 43.
    def raw(im, channels, flip=False):
        im = im.transpose(Image.FLIP_TOP_BOTTOM) if flip else im
        return b"".join(bytes(p[:channels]) for p in im.getdata())
    half = a.resize((32, 32), Image.NEAREST)
    write_ktx2(os.path.join(here, "raw_rgba8_srgb_ru.ktx2"), 43, 64, 64, [raw(a, 4, flip=True)], dfd_rgba(4, True),
               kvd_bytes([("KTXorientation", b"ru\0"), ("KTXwriter", b"make_ktx2_data.py\0")]), 0, 4)
    write_ktx2(os.path.join(here, "raw_rgb8_zstd.ktx2"), 23, 70, 38, [raw(b, 3)], dfd_rgba(3, False), b"", 2, 3)
    write_ktx2(os.path.join(here, "raw_rg8_zlib.ktx2"), 16, 70, 38, [raw(b, 2)], dfd_rgba(2, False), b"", 3, 2)
    write_ktx2(os.path.join(here, "raw_r8_srgb_mip.ktx2"), 15, 64, 64, [raw(a, 1), raw(half, 1)], dfd_rgba(1, True), b"", 0, 1)

    for name in ("Dot_C", "Dot_N"):
        url = f"https://raw.githubusercontent.com/KhronosGroup/glTF-Sample-Assets/main/Models/CarConcept/glTF-KTX-BasisU-Draco/{name}.ktx2"
        with urllib.request.urlopen(url) as r:
            open(os.path.join(here, name + ".ktx2"), "wb").write(r.read())
        unpack_reference(name)

    total = sum(os.path.getsize(f) for f in glob.glob(os.path.join(here, "*")) if not f.endswith(".py"))
    print(f"wrote {len(os.listdir(here)) - 1} files, {total} bytes")


if __name__ == "__main__":
    main()
