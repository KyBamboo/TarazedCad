"""Makes textured_board_ktx2.glb from textured_board.glb: the board's PNG becomes an ETC1S KTX2 texture and the
chip's JPEG a UASTC (+Zstandard) KTX2 texture, referenced through KHR_texture_basisu with no PNG/JPEG fallback.
Needs the basisu tool from https://github.com/BinomialLLC/basis_universal (argument 1 or $BASISU) and Pillow."""
import io, json, os, struct, subprocess, sys, tempfile
from PIL import Image
here = os.path.dirname(os.path.abspath(__file__))
basisu = sys.argv[1] if len(sys.argv) > 1 else os.environ.get("BASISU", "basisu")
data = open(os.path.join(here, "textured_board.glb"), "rb").read()
jlen = struct.unpack_from("<I", data, 12)[0]
gltf = json.loads(data[20:20 + jlen])
blen = struct.unpack_from("<I", data, 20 + jlen)[0]
bin_ = bytearray(data[28 + jlen:28 + jlen + blen])

def view_bytes(i):
    v = gltf["bufferViews"][i]
    return bytes(bin_[v.get("byteOffset", 0):v.get("byteOffset", 0) + v["byteLength"]])

def encode(img_bytes, args):
    with tempfile.TemporaryDirectory() as d:
        png = os.path.join(d, "in.png"); Image.open(io.BytesIO(img_bytes)).convert("RGBA").save(png)
        out = os.path.join(d, "out.ktx2")
        subprocess.run([basisu, "-ktx2", *args, "-file", png, "-output_file", out], check=True, capture_output=True)
        return open(out, "rb").read()

new_images = []
for i, img in enumerate(gltf["images"]):
    ktx = encode(view_bytes(img["bufferView"]), ["-q", "255"] if i == 0 else ["-uastc", "-ktx2_zstandard_level", "6"])
    while len(bin_) % 4: bin_.append(0)
    gltf["bufferViews"].append({"buffer": 0, "byteOffset": len(bin_), "byteLength": len(ktx)})
    bin_.extend(ktx)
    new_images.append({"bufferView": len(gltf["bufferViews"]) - 1, "mimeType": "image/ktx2"})
gltf["images"] = new_images   # the old PNG/JPEG views stay in the buffer, unreferenced
for t in gltf["textures"]:
    t["extensions"] = {"KHR_texture_basisu": {"source": t.pop("source")}}
gltf["extensionsUsed"] = ["KHR_texture_basisu"]; gltf["extensionsRequired"] = ["KHR_texture_basisu"]
while len(bin_) % 4: bin_.append(0)
gltf["buffers"][0]["byteLength"] = len(bin_)
js = json.dumps(gltf, separators=(",", ":")).encode()
while len(js) % 4: js += b" "
glb = struct.pack("<III", 0x46546C67, 2, 28 + len(js) + len(bin_)) + struct.pack("<II", len(js), 0x4E4F534A) + js + struct.pack("<II", len(bin_), 0x004E4942) + bytes(bin_)
open(os.path.join(here, "textured_board_ktx2.glb"), "wb").write(glb)
print(len(glb), "bytes")
