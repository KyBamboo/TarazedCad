"""Regenerates features.glb (needs Pillow): glTF features beyond plain meshes, one node each (units: metres, Y up).
  Quad   20×20 mm in XZ, UVs, COLOR_0 (red, green, blue, white), alpha-MASK texture (left half cut out) with
         KHR_texture_transform (scale 2×, offset 0.5).
  Morph  quad whose single morph target lifts vertex 2 by 10 mm; node weight 0.5 → 5 mm.
  Arm    two-joint skinned strip along +X (0..20 mm); joint J1 at 10 mm; vertices beyond carry J1; animation "Bend"
         rotates J1 by 90° about +Z from t = 0 to t = 1 s.
  Quant  KHR_mesh_quantization: SHORT positions (1 unit = 0.1 mm via node scale 1e-4) for a 30 × 10 mm triangle.
  Quad also has TEXCOORD_1 (= UV/2) and an occlusion map on set 1 (strength 0.8).
  Lamp   spot light 100 mm above the origin pointing down (50 cd, orange, range 2 m, cones 0.2/0.5 rad); SunNode a
         directional light (3 lux) along glTF −Z; CamNode a camera at (10, 10, 200) mm looking along glTF −Z."""
import io, json, math, os, struct
from PIL import Image
here = os.path.dirname(os.path.abspath(__file__))
bin_ = bytearray(); views = []; accessors = []

def add_view(data, target=None):
    while len(bin_) % 4: bin_.append(0)
    off = len(bin_); bin_.extend(data)
    v = {"buffer": 0, "byteOffset": off, "byteLength": len(data)}
    if target: v["target"] = target
    views.append(v); return len(views) - 1

def add_acc(values, typ, ctype=5126, target=34962, normalized=False, minmax=False):
    fmt = {5126: "f", 5123: "H", 5121: "B", 5122: "h"}[ctype]
    flat = [c for v in values for c in (v if isinstance(v, tuple) else (v,))]
    data = struct.pack("<%d%s" % (len(flat), fmt), *flat)
    vi = add_view(data, target)
    a = {"bufferView": vi, "componentType": ctype, "count": len(values), "type": typ}
    if normalized: a["normalized"] = True
    if minmax:
        n = len(values[0]); a["min"] = [min(v[i] for v in values) for i in range(n)]; a["max"] = [max(v[i] for v in values) for i in range(n)]
    accessors.append(a); return len(accessors) - 1

# --- Quad: XZ plane facing +Y.
quad_p = [(0, 0, 0.02), (0.02, 0, 0.02), (0.02, 0, 0), (0, 0, 0)]
quad_n = [(0, 1, 0)] * 4
quad_uv = [(0, 1), (1, 1), (1, 0), (0, 0)]
quad_c = [(1, 0, 0, 1), (0, 1, 0, 1), (0, 0, 1, 1), (1, 1, 1, 1)]
quad_i = [0, 1, 2, 0, 2, 3]
quad = {"attributes": {"POSITION": add_acc(quad_p, "VEC3", minmax=True), "NORMAL": add_acc(quad_n, "VEC3"), "TEXCOORD_0": add_acc(quad_uv, "VEC2"),
                       "TEXCOORD_1": add_acc([(u * 0.5, v * 0.5) for (u, v) in quad_uv], "VEC2"),
                       "COLOR_0": add_acc(quad_c, "VEC4")}, "indices": add_acc(quad_i, "SCALAR", 5123, 34963), "material": 0}
img = Image.new("RGBA", (8, 8), (255, 255, 255, 255))
for y in range(8):
    for x in range(4): img.putpixel((x, y), (255, 255, 255, 0))
b = io.BytesIO(); img.save(b, "PNG"); img0 = add_view(b.getvalue())
b = io.BytesIO(); Image.new("RGB", (2, 2), (128, 128, 128)).save(b, "PNG"); img1 = add_view(b.getvalue())   # occlusion map

# --- Morph: same quad, target lifts vertex 2 by 10 mm.
morph = {"attributes": {"POSITION": add_acc(quad_p, "VEC3", minmax=True), "NORMAL": add_acc(quad_n, "VEC3")},
         "indices": add_acc(quad_i, "SCALAR", 5123, 34963),
         "targets": [{"POSITION": add_acc([(0, 0, 0), (0, 0, 0), (0, 0.01, 0), (0, 0, 0)], "VEC3", minmax=True)}]}

# --- Arm: strip along X, 3 columns (x = 0, 10, 20 mm), z = 0 / 2 mm.
arm_p = [(0, 0, 0), (0, 0, 0.002), (0.01, 0, 0), (0.01, 0, 0.002), (0.02, 0, 0), (0.02, 0, 0.002)]
arm_j = [(0, 0, 0, 0), (0, 0, 0, 0), (0, 1, 0, 0), (0, 1, 0, 0), (1, 0, 0, 0), (1, 0, 0, 0)]
arm_w = [(1, 0, 0, 0), (1, 0, 0, 0), (0.5, 0.5, 0, 0), (0.5, 0.5, 0, 0), (1, 0, 0, 0), (1, 0, 0, 0)]
arm_i = [0, 2, 3, 0, 3, 1, 2, 4, 5, 2, 5, 3]
arm = {"attributes": {"POSITION": add_acc(arm_p, "VEC3", minmax=True), "JOINTS_0": add_acc(arm_j, "VEC4", 5121),
                      "WEIGHTS_0": add_acc(arm_w, "VEC4")}, "indices": add_acc(arm_i, "SCALAR", 5123, 34963)}
def ibm(tx):  # inverse bind matrix of a joint translated by tx along X (column-major)
    return (1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -tx, 0, 0, 1)
ibms = add_acc([ibm(0), ibm(0.01)], "MAT4", target=None)
times = add_acc([0.0, 1.0], "SCALAR", target=None, minmax=False)
accessors[times]["min"] = [0.0]; accessors[times]["max"] = [1.0]
s45 = math.sin(math.pi / 4)
rots = add_acc([(0, 0, 0, 1), (0, 0, s45, s45)], "VEC4", target=None)

# --- Quant: SHORT positions, node scale 1e-4 (1 unit = 0.1 mm).
qp = [(0, 0, 0), (300, 0, 0), (0, 0, -100)]
quant = {"attributes": {"POSITION": add_acc(qp, "VEC3", 5122, minmax=True)}, "indices": add_acc([0, 1, 2], "SCALAR", 5123, 34963)}

gltf = {
    "asset": {"version": "2.0", "generator": "TarazedCad feature test generator"},
    "extensionsUsed": ["KHR_texture_transform", "KHR_mesh_quantization", "KHR_lights_punctual"], "extensionsRequired": ["KHR_mesh_quantization"],
    "extensions": {"KHR_lights_punctual": {"lights": [
        {"name": "Spot", "type": "spot", "intensity": 50, "color": [1, 0.5, 0.25], "range": 2, "spot": {"innerConeAngle": 0.2, "outerConeAngle": 0.5}},
        {"name": "Sun", "type": "directional", "intensity": 3}]}},
    "cameras": [{"name": "Front cam", "type": "perspective", "perspective": {"yfov": 0.5, "znear": 0.01}}],
    "scene": 0, "scenes": [{"nodes": [0, 1, 2, 5, 6, 7, 8, 9]}],
    "nodes": [
        {"name": "Quad", "mesh": 0},
        {"name": "Morph", "mesh": 1, "weights": [0.5], "translation": [0.05, 0, 0]},
        {"name": "Arm", "mesh": 2, "skin": 0, "translation": [5, 5, 5]},   # ignored: skinned mesh node transform
        {"name": "J0", "children": [4]},
        {"name": "J1", "translation": [0.01, 0, 0]},
        {"name": "Skeleton", "translation": [0, 0, 0.05], "children": [3]},
        {"name": "Quant", "mesh": 3, "scale": [1e-4, 1e-4, 1e-4], "translation": [0.1, 0, 0]},
        {"name": "Lamp", "translation": [0, 0.1, 0], "rotation": [-0.7071068, 0, 0, 0.7071068], "extensions": {"KHR_lights_punctual": {"light": 0}}},
        {"name": "SunNode", "extensions": {"KHR_lights_punctual": {"light": 1}}},
        {"name": "CamNode", "translation": [0.01, 0.01, 0.2], "camera": 0},
    ],
    "skins": [{"joints": [3, 4], "inverseBindMatrices": ibms}],
    "animations": [{"name": "Bend", "channels": [{"sampler": 0, "target": {"node": 4, "path": "rotation"}}],
                    "samplers": [{"input": times, "output": rots, "interpolation": "LINEAR"}]}],
    "meshes": [{"name": "Quad", "primitives": [quad]}, {"name": "Morph", "primitives": [morph], "weights": [0.0]},
               {"name": "Arm", "primitives": [arm]}, {"name": "Quant", "primitives": [quant]}],
    "materials": [{"name": "Masked", "alphaMode": "MASK", "alphaCutoff": 0.5, "pbrMetallicRoughness": {
        "baseColorTexture": {"index": 0, "extensions": {"KHR_texture_transform": {"scale": [2, 2], "offset": [0.5, 0]}}},
        "metallicFactor": 0.0}, "occlusionTexture": {"index": 1, "texCoord": 1, "strength": 0.8}}],
    "textures": [{"source": 0, "sampler": 0}, {"source": 1}], "samplers": [{"wrapS": 10497, "wrapT": 10497}],
    "images": [{"bufferView": img0, "mimeType": "image/png"}, {"bufferView": img1, "mimeType": "image/png"}],
    "accessors": accessors, "bufferViews": views, "buffers": [{"byteLength": len(bin_)}],
}
js = json.dumps(gltf, separators=(",", ":")).encode()
while len(js) % 4: js += b" "
while len(bin_) % 4: bin_.append(0)
glb = struct.pack("<III", 0x46546C67, 2, 28 + len(js) + len(bin_)) + struct.pack("<II", len(js), 0x4E4F534A) + js + struct.pack("<II", len(bin_), 0x004E4942) + bytes(bin_)
open(os.path.join(here, "features.glb"), "wb").write(glb)
print(len(glb), "bytes")
