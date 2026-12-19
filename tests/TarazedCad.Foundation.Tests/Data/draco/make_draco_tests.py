#!/usr/bin/env python3
"""Generates the Draco decoder test data in this directory.

    pip install DracoPy numpy
    python3 make_draco_tests.py [--khronos DIR] [--draco-testdata DIR]

For every case it writes <name>.drc (the Draco buffer) and <name>.ref.gz (the decode of the same buffer by
Google's reference decoder, via DracoPy) and lists the cases in cases.json. Reference format (gzip, little endian):

    "DREF" u32 version(1) i32 numPoints i32 numIndices i32 numAttributes
    i32[numIndices] indices
    per attribute: i32 uniqueId i32 type i32 dataType i32 components f32[numPoints*components] values

Each array is byte-shuffled (all first bytes, then all second bytes, ...) so that it compresses well.

Sources:
  * synthetic meshes encoded with DracoPy at several quantizations and compression levels (level L means encoder
    speed 10-L: 0 = sequential, 1-4 = standard edgebreaker with seams split, 5 = standard edgebreaker with
    attribute seams, 6-10 = valence edgebreaker for meshes of >= 1000 faces; prediction schemes follow the speed);
  * handmade_seq_raw.drc, written by this script: sequential connectivity with rANS-compressed indices and raw
    (uncompressed) integer attribute values, which the stock encoders never emit;
  * patched_*.drc: DracoPy buffers with one prediction setting rewritten to a scheme only old encoders emitted
    (multi-parallelogram, the non-canonicalized octahedron transform). The values these decode to are not the
    original mesh, but the reference decoder defines them, which is what the test needs;
  * Box and Avocado from KhronosGroup/glTF-Sample-Assets (glTF-Draco variants; Box is CC-BY 4.0 Cesium,
    Avocado CC0), the Draco bufferView extracted;
  * test_nm / cube_att files from google/draco's testdata (Apache-2.0) for bitstreams 2.0, 2.1 and metadata.
"""
import argparse
import gzip
import json
import os
import struct
import sys
import urllib.request

import numpy as np
import DracoPy

OUT = os.path.dirname(os.path.abspath(__file__))
KHRONOS = "https://raw.githubusercontent.com/KhronosGroup/glTF-Sample-Assets/main/Models/{0}/glTF-Draco/{1}"
DRACO_TESTDATA = "https://raw.githubusercontent.com/google/draco/main/testdata/{0}"


# ----------------------------------------------------------------------------------------------- meshes

def uv_sphere(nlat=20, nlon=32):
    """Sphere with a UV seam (duplicated meridian) and one pole vertex per segment: attribute seams."""
    pos, uv = [], []
    idx = {}
    for i in range(1, nlat):
        th = np.pi * i / nlat
        for j in range(nlon + 1):
            ph = 2 * np.pi * (j % nlon) / nlon
            idx[(i, j)] = len(pos)
            pos.append((np.sin(th) * np.cos(ph), np.sin(th) * np.sin(ph), np.cos(th)))
            uv.append((j / nlon, i / nlat))
    poles = {}
    for j in range(nlon):
        for k, z in ((0, 1.0), (nlat, -1.0)):
            poles[(k, j)] = len(pos)
            pos.append((0.0, 0.0, z))
            uv.append(((j + 0.5) / nlon, k / nlat))
    faces = []
    for j in range(nlon):
        faces.append((poles[(0, j)], idx[(1, j)], idx[(1, j + 1)]))
        faces.append((poles[(nlat, j)], idx[(nlat - 1, j + 1)], idx[(nlat - 1, j)]))
    for i in range(1, nlat - 1):
        for j in range(nlon):
            a, b, c, d = idx[(i, j)], idx[(i + 1, j)], idx[(i + 1, j + 1)], idx[(i, j + 1)]
            faces.append((a, b, c))
            faces.append((a, c, d))
    pos = np.array(pos, dtype=np.float32) * np.array([1.5, 1.0, 0.8], dtype=np.float32)
    nrm = pos / np.linalg.norm(pos, axis=1, keepdims=True)
    col = np.clip((nrm * 0.5 + 0.5) * 255, 0, 255).astype(np.uint8)
    return pos, np.array(faces, dtype=np.uint32), nrm.astype(np.float32), np.array(uv, dtype=np.float32), col


def icosphere(levels=2):
    t = (1 + 5 ** 0.5) / 2
    verts = [(-1, t, 0), (1, t, 0), (-1, -t, 0), (1, -t, 0), (0, -1, t), (0, 1, t), (0, -1, -t), (0, 1, -t),
             (t, 0, -1), (t, 0, 1), (-t, 0, -1), (-t, 0, 1)]
    verts = [np.array(v, dtype=np.float64) / np.linalg.norm(v) for v in verts]
    faces = [(0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11), (1, 5, 9), (5, 11, 4), (11, 10, 2),
             (10, 7, 6), (7, 1, 8), (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9), (4, 9, 5), (2, 4, 11),
             (6, 2, 10), (8, 6, 7), (9, 8, 1)]
    for _ in range(levels):
        cache, nf = {}, []

        def mid(a, b):
            key = (min(a, b), max(a, b))
            if key not in cache:
                m = verts[a] + verts[b]
                cache[key] = len(verts)
                verts.append(m / np.linalg.norm(m))
            return cache[key]

        for a, b, c in faces:
            ab, bc, ca = mid(a, b), mid(b, c), mid(c, a)
            nf += [(a, ab, ca), (b, bc, ab), (c, ca, bc), (ab, bc, ca)]
        faces = nf
    return np.array(verts, dtype=np.float32), np.array(faces, dtype=np.uint32)


def messy_mesh():
    """Grid with a hole, a non-manifold fin, a bowtie vertex and a separate closed tetrahedron."""
    pos, faces = [], []
    n = 8
    for y in range(n + 1):
        for x in range(n + 1):
            pos.append((x, y, 0.1 * np.sin(x + 2 * y)))
    for y in range(n):
        for x in range(n):
            if 3 <= x <= 4 and 3 <= y <= 4:
                continue  # hole
            a = y * (n + 1) + x
            faces += [(a, a + 1, a + n + 2), (a, a + n + 2, a + n + 1)]
    # Fin on the interior edge (1,1)-(2,2): a third face on that edge.
    e0, e1 = 1 * (n + 1) + 1, 2 * (n + 1) + 2
    pos.append((1.5, 1.5, 2.0))
    faces.append((e0, e1, len(pos) - 1))
    # Bowtie: two triangles sharing one vertex.
    b = len(pos)
    pos += [(12, 0, 0), (13, 1, 0), (13, -1, 0), (11, 1, 0), (11, -1, 0)]
    faces += [(b, b + 1, b + 2), (b, b + 3, b + 4)]
    # Tetrahedron.
    t = len(pos)
    pos += [(0, 12, 0), (2, 12, 0), (1, 14, 0), (1, 13, 2)]
    faces += [(t, t + 2, t + 1), (t, t + 1, t + 3), (t + 1, t + 2, t + 3), (t + 2, t, t + 3)]
    pos = np.array(pos, dtype=np.float32)
    nrm = np.tile(np.array([[0, 0, 1]], dtype=np.float32), (len(pos), 1))
    nrm[-9:] = pos[-9:] - pos[-9:].mean(axis=0)
    nrm /= np.linalg.norm(nrm, axis=1, keepdims=True)
    uv = (pos[:, :2] / 14.0).astype(np.float32)
    col = (np.abs(np.sin(pos * 0.7)) * 255).astype(np.uint8)
    return pos, np.array(faces, dtype=np.uint32), nrm, uv, col


# ----------------------------------------------------------------------------------------------- output

def shuffled(arr):
    return np.frombuffer(arr.tobytes(), dtype=np.uint8).reshape(-1, 4).T.tobytes()


def write_ref(path, mesh):
    pts = len(mesh.points)
    faces = np.asarray(mesh.faces, dtype=np.int32).reshape(-1)
    out = bytearray(b"DREF")
    attrs = mesh.attributes
    out += struct.pack("<iiii", 1, pts, len(faces), len(attrs))
    out += shuffled(faces.astype("<i4"))
    for a in attrs:
        data = np.asarray(a["data"], dtype=np.float64).reshape(-1)
        comps = a["num_components"]
        assert data.size == pts * comps, (path, a["unique_id"], data.size, pts, comps)
        out += struct.pack("<iiii", a["unique_id"], a["attribute_type"], a["data_type"], comps)
        out += shuffled(data.astype("<f4"))
    with open(path, "wb") as f:  # fixed mtime keeps the output byte-identical between runs
        with gzip.GzipFile(fileobj=f, mode="wb", compresslevel=9, mtime=0, filename="") as g:
            g.write(bytes(out))


cases = []


def add_case(name, drc, note):
    with open(os.path.join(OUT, name + ".drc"), "wb") as f:
        f.write(drc)
    mesh = DracoPy.decode(drc)
    write_ref(os.path.join(OUT, name + ".ref.gz"), mesh)
    method = drc[8]
    cases.append({"name": name, "note": note, "version": f"{drc[5]}.{drc[6]}",
                  "method": "sequential" if method == 0 else "edgebreaker",
                  "points": len(mesh.points), "faces": len(mesh.faces) // 3 if np.ndim(mesh.faces) == 1 else len(mesh.faces)})
    print(f"  {name}: {len(drc)} bytes, v{drc[5]}.{drc[6]}, {cases[-1]['method']}, "
          f"{cases[-1]['points']} points, {cases[-1]['faces']} faces")


def encode(points, faces, **kw):
    for k in ("tex_coord", "normals"):  # DracoPy insists on float64 here
        if kw.get(k) is not None:
            kw[k] = np.asarray(kw[k], dtype=np.float64)
    return DracoPy.encode(points, faces, **kw)


# ----------------------------------------------------------------------------------------------- handmade

def varint(v):
    out = bytearray()
    while True:
        b = v & 0x7F
        v >>= 7
        if v:
            out.append(b | 0x80)
        else:
            out.append(b)
            return bytes(out)


def rans_raw_symbols(symbols):
    """Draco's raw symbol scheme (SYMBOL_CODING_RAW) with a straightforward rANS encoder."""
    symbols = [int(s) for s in symbols]
    max_value = max(symbols)
    bit_len = max(1, max_value.bit_length())
    precision_bits = min(20, max(12, (3 * bit_len) // 2))
    precision = 1 << precision_bits
    n = max_value + 1
    freq = [0] * n
    for s in symbols:
        freq[s] += 1
    probs = [max(1, (f * precision) // len(symbols)) if f else 0 for f in freq]
    probs[max(range(n), key=lambda i: probs[i])] += precision - sum(probs)
    assert all(p >= 0 for p in probs) and sum(probs) == precision
    cum = [0] * n
    for i in range(1, n):
        cum[i] = cum[i - 1] + probs[i - 1]
    table = bytearray(varint(n))
    i = 0
    while i < n:
        p = probs[i]
        if p == 0:
            run = 0
            while run < 63 and i + run + 1 < n and probs[i + run + 1] == 0:
                run += 1
            table.append((run << 2) | 3)
            i += run + 1
            continue
        extra = 0 if p < (1 << 6) else 1 if p < (1 << 14) else 2
        table.append(((p << 2) | extra) & 0xFF)
        for b in range(extra):
            table.append((p >> (8 * (b + 1) - 2)) & 0xFF)
        i += 1
    l_base = precision * 4
    state = l_base
    data = bytearray()
    for s in reversed(symbols):
        p = probs[s]
        while state >= l_base // precision * 256 * p:
            data.append(state & 0xFF)
            state >>= 8
        state = (state // p) * precision + state % p + cum[s]
    state -= l_base
    if state < (1 << 6):
        data.append(state)
    elif state < (1 << 14):
        data += struct.pack("<H", (1 << 14) + state)
    elif state < (1 << 22):
        data += struct.pack("<I", (2 << 22) + state)[:3]
    else:
        data += struct.pack("<I", (3 << 30) + state)
    return bytes([1, bit_len]) + bytes(table) + varint(len(data)) + bytes(data)


def zigzag(v):
    return (v << 1) if v >= 0 else (((-v - 1) << 1) | 1)


def handmade_sequential_raw():
    """Sequential mesh: compressed indices + raw integer attributes (int16 positions, normalized uint8 generic
    attribute with difference prediction and the wrap transform)."""
    pos, faces = icosphere(1)
    ipos = np.round(pos * 9000).astype(np.int32)
    n = len(ipos)
    gen = [(int(64 + 50 * np.sin(i * 0.3)), int(128 + 40 * np.cos(i * 0.2))) for i in range(n)]
    out = bytearray(b"DRACO") + bytes([2, 2, 1, 0]) + struct.pack("<H", 0)
    out += varint(len(faces)) + varint(n) + bytes([0])  # compressed indices
    enc, last = [], 0
    for idx in faces.reshape(-1):
        d = int(idx) - last
        enc.append((abs(d) << 1) | (1 if d < 0 else 0))
        last = int(idx)
    out += rans_raw_symbols(enc)
    out += bytes([1])                                  # one attributes decoder
    out += varint(2)
    out += bytes([0, 3, 3, 0]) + varint(0)             # POSITION, DT_INT16, 3 comps
    out += bytes([4, 2, 2, 1]) + varint(7)             # GENERIC, DT_UINT8, 2 comps, normalized, unique id 7
    out += bytes([1, 1])                               # integer decoders
    out += struct.pack("<b", -2) + bytes([0, 2])       # no prediction, raw, 2 bytes per value
    for v in ipos.reshape(-1):
        out += struct.pack("<H", zigzag(int(v)))
    out += struct.pack("<bb", 0, 1) + bytes([0, 1])    # difference + wrap, raw, 1 byte per value
    prev = (0, 0)
    for g in gen:
        for c in range(2):
            out.append(zigzag((g[c] - prev[c] + 128) % 256 - 128))  # correction wrapped into [-128, 127]
        prev = g
    out += struct.pack("<ii", 0, 255)                  # wrap transform bounds
    return bytes(out)


def patch_until(drc, pattern, make, check):
    """Applies make(drc, i) at successive occurrences i of pattern until the reference decoder accepts the result
    and check() confirms the patch hit the intended attribute."""
    start = 11
    while True:
        i = drc.find(pattern, start)
        if i < 0:
            raise RuntimeError("patch location not found")
        cand = make(drc, i)
        try:
            mesh = DracoPy.decode(cand)
        except Exception:
            mesh = None
        if mesh is not None and check(mesh):
            return cand
        start = i + 1


def attr_data(mesh, att_type):
    return [np.asarray(a["data"]) for a in mesh.attributes if a["attribute_type"] == att_type]


def same_except(orig, mesh, changed_type):
    if not np.array_equal(np.asarray(orig.faces), np.asarray(mesh.faces)):
        return False
    for t in (0, 1, 2, 3, 4):
        a, b = attr_data(orig, t), attr_data(mesh, t)
        if len(a) != len(b):
            return False
        equal = all(np.array_equal(x, y) for x, y in zip(a, b))
        if equal == (t == changed_type):
            return False
    return True


def patched_multi_parallelogram(drc):
    """Position prediction method 1 (parallelogram, wrap transform, compressed) -> 2 (multi-parallelogram)."""
    orig = DracoPy.decode(drc)
    return patch_until(drc, bytes([1, 1, 1]), lambda d, i: d[:i] + bytes([2]) + d[i + 1:],
                       lambda m: same_except(orig, m, 0))


def patched_plain_octahedron(drc, normal_bits):
    """Geometric normal prediction with the canonicalized octahedron transform (3) -> plain octahedron transform
    (2), which in bitstream 2.2 stores no center value."""
    orig = DracoPy.decode(drc)
    maxq = (1 << normal_bits) - 1
    params = struct.pack("<ii", maxq, (maxq - 1) // 2)

    def make(d, i):
        j = d.find(params, i)
        if j < 0:
            return d
        d = d[:j + 4] + d[j + 8:]
        return d[:i + 1] + bytes([2]) + d[i + 2:]
    return patch_until(drc, bytes([6, 3, 1]), make, lambda m: same_except(orig, m, 1))


# ----------------------------------------------------------------------------------------------- downloads

def fetch(url, local_dir, name):
    if local_dir and os.path.exists(os.path.join(local_dir, name)):
        with open(os.path.join(local_dir, name), "rb") as f:
            return f.read()
    with urllib.request.urlopen(url) as r:
        return r.read()


def gltf_draco_buffer(model, local_dir):
    d = os.path.join(local_dir, model) if local_dir else None
    gltf = json.loads(fetch(KHRONOS.format(model, model + ".gltf"), d, model + ".gltf"))
    binary = fetch(KHRONOS.format(model, model + ".bin"), d, model + ".bin")
    prim = gltf["meshes"][0]["primitives"][0]
    ext = prim["extensions"]["KHR_draco_mesh_compression"]
    view = gltf["bufferViews"][ext["bufferView"]]
    start = view.get("byteOffset", 0)
    return binary[start:start + view["byteLength"]], ext["attributes"]


# ----------------------------------------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--khronos", help="directory with <Model>/<Model>.gltf|.bin copies (else download)")
    ap.add_argument("--draco-testdata", help="directory with google/draco testdata (else download)")
    args = ap.parse_args()
    for f in os.listdir(OUT):
        if f.endswith(".drc") or f.endswith(".ref.gz") or f == "cases.json":
            os.remove(os.path.join(OUT, f))

    print("sphere (1216 faces, UV seams):")
    pos, faces, nrm, uv, col = uv_sphere()
    common = dict(normals=nrm, tex_coord=uv, colors=col)
    for level, q, qt, qn, extra in [(4, 11, 10, 8, {}), (5, 11, 10, 8, {}), (7, 11, 10, 8, {}), (10, 11, 10, 8, {}),
                                    (8, 20, 12, 12, {}), (9, 8, 8, 6, {}), (6, 14, 12, 10, {"create_metadata": True})]:
        name = f"sphere_l{level}_q{q}" + ("_meta" if extra else "")
        add_case(name, encode(pos, faces, quantization_bits=q, compression_level=level, tex_coord_quantization_bits=qt,
                              normal_quantization_bits=qn, **common, **extra),
                 f"DracoPy level {level}, position/uv/normal bits {q}/{qt}/{qn}")
    add_case("sphere_preserve_order", encode(pos, faces, quantization_bits=12, compression_level=7, preserve_order=True,
                                             tex_coord_quantization_bits=10, normal_quantization_bits=8, **common),
             "DracoPy preserve_order (sequential, input order)")

    print("icosphere (320 faces) with raw floats and generic integer attributes:")
    ipos, ifaces = icosphere(2)
    inrm = ipos.copy()
    icol = np.concatenate([(np.abs(ipos) * 255).astype(np.uint8), np.full((len(ipos), 1), 200, np.uint8)], axis=1)
    generic = {5: (np.abs(ipos[:, :2]) * 60000).astype(np.uint16),
               9: (np.arange(len(ipos), dtype=np.uint64) * 2654435761 % 3000017).astype(np.uint32).reshape(-1, 1),
               12: np.concatenate([ipos, np.ones((len(ipos), 1), np.float32)], axis=1).astype(np.float32)}
    for level in (0, 3, 6, 10):
        add_case(f"ico_l{level}", encode(ipos, ifaces, quantization_bits=14, compression_level=level, normals=inrm,
                                         colors=icol, generic_attributes=generic),
                 f"DracoPy level {level}, unquantized normals, RGBA, generic uint16/uint32/float")

    print("messy mesh (holes, non-manifold fin, bowtie, two components):")
    mpos, mfaces, mnrm, muv, mcol = messy_mesh()
    for level in (0, 4, 5, 8, 10):
        add_case(f"messy_l{level}", encode(mpos, mfaces, quantization_bits=12, compression_level=level, normals=mnrm,
                                           tex_coord=muv, colors=mcol, tex_coord_quantization_bits=11,
                                           normal_quantization_bits=9),
                 f"DracoPy level {level}")

    print("integer positions:")
    big_pos, big_faces = icosphere(3)
    int_pos = np.round(big_pos * 5000).astype(np.int32)
    big_nrm = big_pos.copy()
    for level in (1, 8, 10):
        add_case(f"intpos_l{level}", encode(int_pos, big_faces, compression_level=level, normals=big_nrm,
                                            normal_quantization_bits=10),
                 f"DracoPy level {level}, int32 positions, quantized normals")
    add_case("uintpos_l6", encode((int_pos + 6000).astype(np.uint32), big_faces, compression_level=6),
             "DracoPy level 6, uint32 positions")

    print("handmade:")
    add_case("handmade_seq_raw", handmade_sequential_raw(), "sequential, compressed indices, raw integer values")
    messy5 = encode(mpos, mfaces, quantization_bits=12, compression_level=5, normals=mnrm, tex_coord=muv, colors=mcol,
                    tex_coord_quantization_bits=11, normal_quantization_bits=9)
    add_case("patched_multi_parallelogram", patched_multi_parallelogram(messy5),
             "messy_l5 with the position prediction switched to multi-parallelogram")
    messy8 = encode(mpos, mfaces, quantization_bits=12, compression_level=8, normals=mnrm, tex_coord=muv, colors=mcol,
                    tex_coord_quantization_bits=11, normal_quantization_bits=9)
    add_case("patched_plain_octahedron", patched_plain_octahedron(messy8, 9),
             "messy_l8 with the normal transform switched to the non-canonicalized octahedron transform")

    print("glTF sample assets:")
    for model in ("Box", "Avocado"):
        drc, attrs = gltf_draco_buffer(model, args.khronos)
        add_case(model.lower() + "_gltf", drc, f"KHR_draco_mesh_compression buffer of {model} ({json.dumps(attrs)})")

    print("google/draco testdata:")
    for f in ("test_nm.obj.edgebreaker.1.0.0.drc", "test_nm.obj.edgebreaker.1.1.0.drc",
              "test_nm.obj.sequential.1.0.0.drc", "test_nm.obj.sequential.1.1.0.drc", "cube_att_sub_o_2.drc"):
        drc = fetch(DRACO_TESTDATA.format(f), args.draco_testdata, f)
        add_case("draco_" + f.replace(".obj", "").replace(".drc", "").replace(".", "_"), drc, f"google/draco testdata/{f}")

    # Inputs that must be rejected.
    with open(os.path.join(OUT, "pointcloud.drc"), "wb") as f:
        f.write(DracoPy.encode(pos, None, quantization_bits=11, compression_level=5))
    with open(os.path.join(OUT, "old_v1_2.drc"), "wb") as f:
        f.write(fetch(DRACO_TESTDATA.format("test_nm.obj.edgebreaker.0.10.0.drc"), args.draco_testdata,
                      "test_nm.obj.edgebreaker.0.10.0.drc"))

    with open(os.path.join(OUT, "cases.json"), "w") as f:
        json.dump(cases, f, indent=1)
    total = sum(os.path.getsize(os.path.join(OUT, x)) for x in os.listdir(OUT))
    print(f"{len(cases)} cases, {total} bytes in {OUT}")


if __name__ == "__main__":
    sys.exit(main())
