"""Regenerates textured_board.glb (needs Pillow): a 40 × 1.6 × 30 mm board with a PNG texture (red orientation dot at
the image's top-left) and a child 'Chip' node (rotated 90° about +Y, no normals) with a JPEG texture."""
import io, json, math, os, struct
from PIL import Image, ImageDraw
here = os.path.dirname(os.path.abspath(__file__))

def box(sx, sy, sz, y0):
    """24-vertex box in metres: x ∈ ±sx/2, y ∈ [y0, y0+sy], z ∈ ±sz/2. Top face UV: u = +x, v = +z (image top = −z)."""
    x0, x1, z0, z1, y1 = -sx / 2, sx / 2, -sz / 2, sz / 2, y0 + sy
    faces = [  # (normal, 4 corners CCW seen from outside)
        ((0, 1, 0), [(x0, y1, z1), (x1, y1, z1), (x1, y1, z0), (x0, y1, z0)]),
        ((0, -1, 0), [(x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1)]),
        ((1, 0, 0), [(x1, y0, z1), (x1, y0, z0), (x1, y1, z0), (x1, y1, z1)]),
        ((-1, 0, 0), [(x0, y0, z0), (x0, y0, z1), (x0, y1, z1), (x0, y1, z0)]),
        ((0, 0, 1), [(x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)]),
        ((0, 0, -1), [(x1, y0, z0), (x0, y0, z0), (x0, y1, z0), (x1, y1, z0)]),
    ]
    pos, nrm, uv, idx = [], [], [], []
    for n, quad in faces:
        b = len(pos)
        for (x, y, z) in quad:
            pos.append((x, y, z)); nrm.append(n); uv.append(((x - x0) / sx, (z - z0) / sz))
        idx += [b, b + 1, b + 2, b, b + 2, b + 3]
    return pos, nrm, uv, idx

def png_texture():
    im = Image.new("RGB", (128, 96), (18, 92, 40))
    d = ImageDraw.Draw(im)
    d.rectangle([40, 30, 88, 66], outline=(245, 245, 245), width=3)
    d.ellipse([6, 6, 20, 20], fill=(230, 20, 20))           # orientation mark: image top-left
    b = io.BytesIO(); im.save(b, "PNG"); return b.getvalue()

def jpg_texture():
    im = Image.new("RGB", (64, 32), (25, 25, 28))
    ImageDraw.Draw(im).rectangle([10, 10, 54, 22], fill=(170, 170, 170))
    b = io.BytesIO(); im.save(b, "JPEG", quality=92); return b.getvalue()

bin_ = bytearray(); views = []; accessors = []
def add_view(data, target=None):
    while len(bin_) % 4: bin_.append(0)
    off = len(bin_); bin_.extend(data)
    v = {"buffer": 0, "byteOffset": off, "byteLength": len(data)}
    if target: v["target"] = target
    views.append(v); return len(views) - 1
def add_acc(values, comp, typ, ctype=5126, minmax=False, target=34962):
    fmt = {5126: "f", 5123: "H"}[ctype]
    flat = [c for v in values for c in (v if isinstance(v, tuple) else (v,))]
    vi = add_view(struct.pack("<%d%s" % (len(flat), fmt), *flat), target)
    a = {"bufferView": vi, "componentType": ctype, "count": len(values), "type": typ}
    if minmax:
        a["min"] = [min(v[i] for v in values) for i in range(comp)]; a["max"] = [max(v[i] for v in values) for i in range(comp)]
    accessors.append(a); return len(accessors) - 1

p, n, t, i = box(0.040, 0.0016, 0.030, 0.0)
board = {"attributes": {"POSITION": add_acc(p, 3, "VEC3", minmax=True), "NORMAL": add_acc(n, 3, "VEC3"), "TEXCOORD_0": add_acc(t, 2, "VEC2")},
         "indices": add_acc(i, 1, "SCALAR", 5123, target=34963), "material": 0}
p, n, t, i = box(0.010, 0.001, 0.006, 0.0)
chip = {"attributes": {"POSITION": add_acc(p, 3, "VEC3", minmax=True), "TEXCOORD_0": add_acc(t, 2, "VEC2")},
        "indices": add_acc(i, 1, "SCALAR", 5123, target=34963), "material": 1}
img0 = add_view(png_texture()); img1 = add_view(jpg_texture())
s45 = math.sin(math.pi / 4)
gltf = {
    "asset": {"version": "2.0", "generator": "TarazedCad test generator"},
    "scene": 0, "scenes": [{"nodes": [0]}],
    "nodes": [{"name": "Board", "mesh": 0, "children": [1]},
              {"name": "Chip", "mesh": 1, "translation": [0.005, 0.0016, 0.0], "rotation": [0, s45, 0, s45]}],
    "meshes": [{"name": "Board", "primitives": [board]}, {"name": "Chip", "primitives": [chip]}],
    "materials": [
        {"name": "PCB", "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}, "metallicFactor": 0.0, "roughnessFactor": 0.5}},
        {"name": "Package", "pbrMetallicRoughness": {"baseColorTexture": {"index": 1}, "metallicFactor": 0.0, "roughnessFactor": 0.4}},
    ],
    "textures": [{"source": 0, "sampler": 0}, {"source": 1, "sampler": 0}],
    "samplers": [{"wrapS": 33071, "wrapT": 33071}],
    "images": [{"bufferView": img0, "mimeType": "image/png"}, {"bufferView": img1, "mimeType": "image/jpeg"}],
    "accessors": accessors, "bufferViews": views, "buffers": [{"byteLength": len(bin_)}],
}
js = json.dumps(gltf, separators=(",", ":")).encode()
while len(js) % 4: js += b" "
while len(bin_) % 4: bin_.append(0)
glb = struct.pack("<III", 0x46546C67, 2, 12 + 8 + len(js) + 8 + len(bin_)) + struct.pack("<II", len(js), 0x4E4F534A) + js + struct.pack("<II", len(bin_), 0x004E4942) + bytes(bin_)
open(os.path.join(here, "textured_board.glb"), "wb").write(glb)
print(len(glb), "bytes")

# Compressed variants for the importer tests (needs npm @gltf-transform/cli 4.x):
#   gltf-transform draco   textured_board.glb textured_board_draco.glb
#   gltf-transform meshopt textured_board.glb textured_board_meshopt.glb
#   gltf-transform webp    textured_board.glb textured_board_webp.glb
