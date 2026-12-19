"""Regenerates the Zstandard decoder test files (needs `pip install zstandard`).

Payloads are produced by a deterministic xorshift32 generator that ZstdTests.cs mirrors, so only the compressed
frames are stored. File names are <payload>_<variant>.zst; "multi" holds text + skippable frame + binary.
"""
import os, struct
import zstandard

here = os.path.dirname(os.path.abspath(__file__))


def xorshift(seed):
    x = seed & 0xFFFFFFFF
    while True:
        x ^= (x << 13) & 0xFFFFFFFF
        x ^= x >> 17
        x ^= (x << 5) & 0xFFFFFFFF
        yield x


WORDS = ("the quick brown fox jumps over lazy dog zstandard frame block literal sequence offset match huffman "
         "entropy table window checksum decoder encoder texture basis universal transcoder level stream bit "
         "state repeat").split()


def text(n, seed):
    g = xorshift(seed)
    out = bytearray()
    col = 0
    while len(out) < n:
        out += WORDS[next(g) % len(WORDS)].encode()
        col += 1
        out += b"\n" if col % 12 == 0 else b" "
    return bytes(out[:n])


def binary(n, seed):
    g = xorshift(seed)
    out = bytearray()
    i = 0
    while len(out) < n:
        r = next(g)
        out += struct.pack("<IHBB", i, (i * 7) % 1000, r & 0xFF, 0 if r & 0x100 else 0xFF) + bytes(8)
        i += 1
    return bytes(out[:n])


def rand(n, seed, mask=0xFF):
    g = xorshift(seed)
    return bytes(next(g) & mask for _ in range(n))


def records(n, seed):
    # Two random bytes then a fixed 14-byte run: the sequences share their match length (RLE sequence table).
    # The random bytes always differ from the previous record's, so no match can grow past the run.
    g = xorshift(seed)
    out = bytearray()
    p0 = p1 = -1
    while len(out) < n:
        r = next(g)
        b0, b1 = r & 0xFF, (r >> 8) & 0xFF
        b0 ^= 0x80 if b0 == p0 else 0
        b1 ^= 0x80 if b1 == p1 else 0
        out += bytes([b0, b1]) + b"0123456789ABCD"
        p0, p1 = b0, b1
    return bytes(out[:n])


def shifted(n, seed):
    # A random run, its first half, then its second half minus one byte: level 19 codes that last match with
    # the "repeat offset 1 minus one" form (offset value 3 after a zero literal length).
    g = xorshift(seed)
    out = bytearray()
    while len(out) < n:
        x = bytes(next(g) & 0xFF for _ in range(64))
        out += x + x[:32] + x[33:]
    return bytes(out[:n])


PAYLOADS = {
    "empty": b"",
    "text": text(24000, 1),
    "binary": binary(16000, 2),
    "random": rand(4000, 3),
    "large": text(60000, 4) + bytes(70000) + rand(3000, 5) + binary(8000, 6),
    "repetitive": b"A" * 300000 + b"abcabcabd" * 4000,
    "records": records(4800, 7),
    "nibbles": rand(3000, 8, 0x0F),   # 16-symbol alphabet: Huffman weights stored directly
    "sixbit": rand(2500, 9, 0x3F),    # no matches at level 1: literals-only block (no sequences)
    "shifted": shifted(4000, 10),
}


def write(name, data):
    with open(os.path.join(here, name + ".zst"), "wb") as f:
        f.write(data)


for f in os.listdir(here):
    if f.endswith(".zst"):
        os.remove(os.path.join(here, f))

levels = {
    "empty": [1, 19],
    "text": [1, 3, 9, 19, 22],
    "binary": [1, 3, 19],
    "random": [3],
    "large": [1, 19],
    "repetitive": [1, 19],
    "records": [3],
    "nibbles": [1],
    "sixbit": [1],
    "shifted": [19],
}
for name, lv in levels.items():
    for level in lv:
        write(f"{name}_l{level}", zstandard.ZstdCompressor(level=level).compress(PAYLOADS[name]))

# Content checksum, no content size in the header (streaming frame), and several frames with a skippable one.
write("text_checksum", zstandard.ZstdCompressor(level=5, write_checksum=True).compress(PAYLOADS["text"]))
write("large_nosize", zstandard.ZstdCompressor(level=3, write_content_size=False, write_checksum=True).compress(PAYLOADS["large"]))
skippable = struct.pack("<II", 0x184D2A53, 5) + b"skip!"
write("multi_frames", zstandard.ZstdCompressor(level=3).compress(PAYLOADS["text"]) + skippable +
      zstandard.ZstdCompressor(level=1, write_checksum=True).compress(PAYLOADS["binary"]))

# Sanity check with the reference decoder.
for f in sorted(os.listdir(here)):
    if f.endswith(".zst"):
        data = open(os.path.join(here, f), "rb").read()
        name = f.split("_")[0]
        expected = PAYLOADS["text"] + PAYLOADS["binary"] if name == "multi" else PAYLOADS[name]
        out = zstandard.ZstdDecompressor().decompressobj()
        got = b""
        rest = data
        while rest:
            d = zstandard.ZstdDecompressor().decompressobj()
            got += d.decompress(rest)
            rest = d.unused_data
        assert got == expected, f
        print(f"{f}: {len(data)} bytes -> {len(expected)}")
