using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Materials;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.IO;

/// <summary>
/// glTF 2.0 reader (binary .glb and .gltf with embedded or external data): node hierarchy, triangle meshes with normals
/// and UVs, metal/roughness materials with PNG/JPEG textures (base colour, metal/roughness, normal, emission), plus the
/// common material extensions (emissive strength, transmission, IOR, clear coat), KHR_texture_transform, vertex colours,
/// alpha modes, morph targets, skins and a chosen animation pose; Draco and meshopt geometry compression, quantized
/// attributes, and WebP / KTX2 (Basis Universal) textures. glTF is Y-up in metres; the result is Z-up in millimetres
/// (+Z glTF "front" becomes −Y, TarazedCad's front).
/// </summary>
/// <summary>Import choices for glTF files.</summary>
/// <param name="Animation">Animation (name or index) whose pose to import; empty = the file's rest pose.</param>
/// <param name="Time">Time in seconds at which the animation is sampled.</param>
public sealed record GltfImportOptions(string Animation = "", double Time = 0);

public static class GltfReader
{
    private const uint GlbMagic = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    /// <summary>True when the bytes look like a GLB container.</summary>
    public static bool IsGlb(ReadOnlySpan<byte> data) => data.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(data) == GlbMagic;

    /// <summary>
    /// Makes a .gltf self-contained: external buffers and images (relative to <paramref name="baseDir"/>) are inlined as
    /// base64 data URIs, so the design can embed the file. GLB input is returned unchanged.
    /// </summary>
    public static byte[] Embed(byte[] data, string baseDir)
    {
        if (IsGlb(data)) return data;
        var root = JsonNode.Parse(data) as JsonObject ?? throw new InvalidDataException("Not a glTF file.");
        void Inline(JsonArray? arr, string mimeFallback)
        {
            if (arr == null) return;
            foreach (var item in arr.OfType<JsonObject>())
            {
                if (item["uri"]?.GetValue<string>() is not { } uri || uri.StartsWith("data:", StringComparison.Ordinal)) continue;
                var path = Path.Combine(baseDir, Uri.UnescapeDataString(uri).Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path)) throw new FileNotFoundException($"glTF resource not found: {uri}", path);
                var bytes = File.ReadAllBytes(path);
                var mime = item["mimeType"]?.GetValue<string>() ?? (PngCodec.IsPng(bytes) ? "image/png" : JpegCodec.IsJpeg(bytes) ? "image/jpeg"
                    : WebpCodec.IsWebp(bytes) ? "image/webp" : bytes.Length > 12 && bytes[1] == (byte)'K' && bytes[2] == (byte)'T' && bytes[3] == (byte)'X' ? "image/ktx2" : mimeFallback);
                item["uri"] = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            }
        }
        Inline(root["buffers"] as JsonArray, "application/octet-stream");
        Inline(root["images"] as JsonArray, "application/octet-stream");
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    /// <summary>Reads a GLB or self-contained .gltf into an import tree (meshes as display bodies with materials).</summary>
    public static ImportedDocument Read(byte[] data, string fileName = "", GltfImportOptions? options = null)
    {
        byte[] jsonBytes; byte[]? bin = null;
        if (IsGlb(data))
        {
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
            if (version != 2) throw new NotSupportedException($"glTF version {version} is not supported (2.0 only).");
            int length = (int)Math.Min(data.Length, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)));
            int p = 12; jsonBytes = Array.Empty<byte>();
            while (p + 8 <= length)
            {
                int clen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p));
                uint ctype = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p + 4));
                p += 8;
                if (clen < 0 || p + clen > data.Length) throw new InvalidDataException("Truncated GLB chunk.");
                if (ctype == ChunkJson) jsonBytes = data.AsSpan(p, clen).ToArray();
                else if (ctype == ChunkBin && bin == null) bin = data.AsSpan(p, clen).ToArray();
                p += (clen + 3) & ~3;
            }
            if (jsonBytes.Length == 0) throw new InvalidDataException("GLB has no JSON chunk.");
        }
        else jsonBytes = data;
        var json = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { AllowTrailingCommas = true });
        var loader = new Loader(json.RootElement, bin, fileName, options ?? new GltfImportOptions());
        var doc = loader.Load();
        // Files with animations keep their parsed JSON for re-posing (the animator reads accessors on demand).
        if (doc.Animator == null) json.Dispose();
        return doc;
    }

    /// <summary>Extensions the reader understands (or that do not change the imported geometry and look).</summary>
    private static readonly HashSet<string> Supported = new()
    {
        "KHR_draco_mesh_compression", "EXT_meshopt_compression", "KHR_meshopt_compression", "KHR_mesh_quantization",
        "KHR_texture_basisu", "EXT_texture_webp", "EXT_texture_avif", "KHR_texture_transform", "KHR_materials_emissive_strength",
        "KHR_materials_transmission", "KHR_materials_ior", "KHR_materials_clearcoat", "KHR_materials_pbrSpecularGlossiness",
        "KHR_lights_punctual", "KHR_materials_variants", "KHR_xmp_json_ld",
    };

    private sealed class Loader
    {
        private readonly JsonElement _root;
        private readonly byte[]? _glbBin;
        private readonly string _fileName;
        private readonly ImportedDocument _doc = new() { SourceUnit = "m" };
        private readonly Dictionary<int, byte[]> _buffers = new();
        private readonly Dictionary<int, byte[]> _decodedViews = new();
        private readonly Dictionary<(int Image, bool Srgb, TextureWrap U, TextureWrap V), ImageTexture?> _textures = new();
        private readonly Dictionary<int, PbrMaterial> _materials = new();
        private readonly HashSet<string> _warned = new();
        private PbrMaterial? _defaultMaterial;

        private GltfImportOptions _options;

        public Loader(JsonElement root, byte[]? glbBin, string fileName, GltfImportOptions options) { _root = root; _glbBin = glbBin; _fileName = fileName; _options = options; }

        private void Warn(string w) { if (!_posing && _warned.Add(w)) _doc.Warnings.Add(w); }

        private JsonElement Arr(string name, int index)
        {
            if (!_root.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array || index < 0 || index >= a.GetArrayLength())
                throw new InvalidDataException($"glTF {name}[{index}] does not exist.");
            return a[index];
        }

        private static int Int(JsonElement e, string name, int def = -1) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : def;
        private static double Num(JsonElement e, string name, double def) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : def;
        private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        private static double[]? Nums(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return null;
            return v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0).ToArray();
        }

        public ImportedDocument Load()
        {
            if (_root.TryGetProperty("asset", out var asset))
            {
                var gen = Str(asset, "generator");
                if (gen.Length > 0) _doc.Metadata["Originating system"] = gen;
                var ver = Str(asset, "version");
                if (ver.Length > 0 && !ver.StartsWith('2')) throw new NotSupportedException($"glTF version {ver} is not supported (2.0 only).");
            }
            if (_root.TryGetProperty("extensionsRequired", out var req))
                foreach (var x in req.EnumerateArray().Select(e => e.GetString() ?? ""))
                    if (!Supported.Contains(x)) Warn($"The file requires {x}, which TarazedCad does not interpret; it may not look as intended.");

            var roots = new List<int>();
            int sceneIndex = Int(_root, "scene", 0);
            if (_root.TryGetProperty("scenes", out var scenes) && scenes.ValueKind == JsonValueKind.Array && scenes.GetArrayLength() > 0)
            {
                var sc = scenes[Math.Clamp(sceneIndex, 0, scenes.GetArrayLength() - 1)];
                if (sc.TryGetProperty("nodes", out var ns)) roots.AddRange(ns.EnumerateArray().Select(n => n.GetInt32()));
            }
            else if (_root.TryGetProperty("nodes", out var nodes))
            {
                // No scene: every node that is nobody's child is a root.
                var children = new HashSet<int>();
                foreach (var n in nodes.EnumerateArray())
                    if (n.TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) children.Add(c.GetInt32());
                for (int i = 0; i < nodes.GetArrayLength(); i++) if (!children.Contains(i)) roots.Add(i);
            }
            PrepareAnimation();
            PrepareWorldMatrices(roots);

            var top = new ImportedNode { Name = Path.GetFileNameWithoutExtension(_fileName) };
            var visiting = new HashSet<int>();
            foreach (var r in roots)
                if (BuildNode(r, visiting) is { } n) top.Children.Add(n);
            // A single root node stands for the file itself.
            if (top.Children.Count == 1 && top.Bodies.Count == 0)
            {
                var only = top.Children[0];
                if (string.IsNullOrWhiteSpace(only.Name)) only.Name = top.Name;
                _doc.Roots.Add(only);
            }
            else if (top.Children.Count > 0) _doc.Roots.Add(top);
            if (_doc.Roots.Count == 0) throw new InvalidDataException("The glTF file contains no triangle meshes.");
            _roots = roots;
            CollectLightsAndCameras(roots);
            if (_animationNames.Count > 0) _doc.Animator = new Animator(this);
            return _doc;
        }

        // ------------------------------------------------------------------ lights and cameras

        private List<int> _roots = new();

        private void CollectLightsAndCameras(List<int> roots)
        {
            JsonElement lights = default;
            bool hasLights = _root.TryGetProperty("extensions", out var rex) && rex.TryGetProperty("KHR_lights_punctual", out var lp)
                             && lp.TryGetProperty("lights", out lights) && lights.ValueKind == JsonValueKind.Array;
            var bounds = Box3d.Empty;
            foreach (var r in _doc.Roots) Bounds(r, ref bounds);
            var seen = new HashSet<int>();
            var stack = new Stack<int>(roots);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                if (!seen.Add(i) || i < 0 || i >= NodeCount) continue;
                var n = Arr("nodes", i);
                if (n.TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) stack.Push(c.GetInt32());
                var w = _world.TryGetValue(i, out var wm) ? wm : ToCad;
                var pos = w.TransformPoint(Vec3d.Zero);
                var fwd = w.TransformVector(-Vec3d.UnitZ).Normalized();
                var name = Str(n, "name");
                if (hasLights && n.TryGetProperty("extensions", out var nex) && nex.TryGetProperty("KHR_lights_punctual", out var nl))
                {
                    int li = Int(nl, "light");
                    if (li >= 0 && li < lights.GetArrayLength())
                    {
                        var l = lights[li];
                        var c = Nums(l, "color") is { Length: 3 } cc ? new ColorRgba((float)cc[0], (float)cc[1], (float)cc[2]) : ColorRgba.White;
                        double inner = 0, outer = Math.PI / 4;
                        if (l.TryGetProperty("spot", out var sp)) { inner = Num(sp, "innerConeAngle", 0); outer = Num(sp, "outerConeAngle", Math.PI / 4); }
                        var lname = Str(l, "name");
                        _doc.Lights.Add(new ImportedLight(lname.Length > 0 ? lname : name, Str(l, "type"), pos, fwd, c, Num(l, "intensity", 1),
                            Num(l, "range", 0) * 1000, inner, outer));
                    }
                }
                int ci = Int(n, "camera");
                if (ci >= 0 && _root.TryGetProperty("cameras", out var cams) && ci < cams.GetArrayLength())
                {
                    var cam = cams[ci];
                    bool ortho = Str(cam, "type") == "orthographic";
                    double fov = cam.TryGetProperty("perspective", out var persp) ? Num(persp, "yfov", 0.6) : 0.6;
                    var up = w.TransformVector(Vec3d.UnitY).Normalized();
                    // Look at the model: target where the view axis passes closest to the centre of the imported parts.
                    double dist = 1000;
                    if (!bounds.IsEmpty) { var along = Vec3d.Dot(bounds.Center - pos, fwd); if (along > 1e-6) dist = along; }
                    var cname = Str(cam, "name");
                    _doc.Cameras.Add(new ImportedCamera(cname.Length > 0 ? cname : name.Length > 0 ? name : $"Camera {ci}", pos, pos + fwd * dist, up, fov, ortho));
                }
            }
        }

        private static void Bounds(ImportedNode n, ref Box3d b)
        {
            foreach (var body in n.Bodies) foreach (var p in body.Mesh.Positions) b.Add(p);
            foreach (var c in n.Children) Bounds(c, ref b);
        }

        // ------------------------------------------------------------------ re-posing (animation player)

        private readonly List<(int Node, int Mesh, int Prim)> _parts = new();
        private readonly List<string> _animationNames = new();
        private readonly List<double> _animationDurations = new();
        private readonly Dictionary<(int Mesh, int Prim), PrimitiveData> _primCache = new();
        private bool _posing;

        /// <summary>Re-evaluates node motion, morph weights and skins for any animation time, reusing the decoded vertex data.</summary>
        private sealed class Animator : IPoseSource
        {
            private readonly Loader _l;
            private readonly Dictionary<int, (Mat4d World, double[]? Weights, ShapeMesh? Mesh)> _last = new();
            public Animator(Loader l)
            {
                _l = l;
                Animations = l._animationNames.Select((n, i) => (n, l._animationDurations[i])).ToList();
            }
            public IReadOnlyList<(string Name, double Duration)> Animations { get; }

            public IReadOnlyList<ShapeMesh?> Pose(int animation, double time)
            {
                lock (_l)
                {
                    var l = _l;
                    l._posing = true;
                    try
                    {
                        l._options = new GltfImportOptions(animation.ToString(System.Globalization.CultureInfo.InvariantCulture), time);
                        l._animated.Clear(); l._world.Clear();
                        l.PrepareAnimation();
                        l.PrepareWorldMatrices(l._roots);
                        var result = new ShapeMesh?[l._parts.Count];
                        for (int i = 0; i < l._parts.Count; i++)
                        {
                            var (node, meshIndex, primIndex) = l._parts[i];
                            var n = l.Arr("nodes", node);
                            var mesh = l.Arr("meshes", meshIndex);
                            l._animated.TryGetValue(node, out var anim);
                            var weights = anim.W ?? Nums(n, "weights") ?? Nums(mesh, "weights");
                            int skin = Int(n, "skin");
                            var world = l._world.TryGetValue(node, out var w) ? w : ToCad;
                            // Rigid parts that did not move keep their mesh.
                            if (skin < 0 && _last.TryGetValue(i, out var prev) && prev.Mesh != null && prev.World.Equals(world)
                                && (weights == null ? prev.Weights == null : prev.Weights != null && prev.Weights.SequenceEqual(weights)))
                            { result[i] = prev.Mesh; continue; }
                            var body = l.Primitive(mesh.GetProperty("primitives")[primIndex], world, skin, weights, meshIndex, primIndex);
                            result[i] = body?.Mesh;
                            _last[i] = (world, weights?.ToArray(), body?.Mesh);
                        }
                        return result;
                    }
                    finally { l._posing = false; }
                }
            }
        }

        // ------------------------------------------------------------------ scene pose (nodes, animation)

        /// <summary>glTF metres, Y-up → millimetres, Z-up: (x, y, z) → 1000·(x, −z, y).</summary>
        private static readonly Mat4d ToCad = new(1000, 0, 0, 0, 0, 0, -1000, 0, 0, 1000, 0, 0, 0, 0, 0, 1);

        private readonly Dictionary<int, Mat4d> _world = new();
        private readonly Dictionary<int, (Vec3d? T, Quatd? R, Vec3d? S, double[]? W)> _animated = new();

        private int NodeCount => _root.TryGetProperty("nodes", out var n) && n.ValueKind == JsonValueKind.Array ? n.GetArrayLength() : 0;

        /// <summary>World matrices (CAD space) of every node in the scene pose, so skins can reach any joint.</summary>
        private void PrepareWorldMatrices(List<int> roots)
        {
            var parent = new int[NodeCount];
            Array.Fill(parent, -1);
            for (int i = 0; i < parent.Length; i++)
                if (Arr("nodes", i).TryGetProperty("children", out var ch))
                    foreach (var c in ch.EnumerateArray()) { int k = c.GetInt32(); if ((uint)k < (uint)parent.Length && parent[k] < 0 && k != i) parent[k] = i; }
            Mat4d World(int i, int depth)
            {
                if (_world.TryGetValue(i, out var w)) return w;
                if (depth > 256) return ToCad;
                var p = parent[i] >= 0 ? World(parent[i], depth + 1) : ToCad;
                return _world[i] = p * LocalMatrix(i);
            }
            for (int i = 0; i < parent.Length; i++) World(i, 0);
        }

        private Mat4d LocalMatrix(int index)
        {
            var n = Arr("nodes", index);
            _animated.TryGetValue(index, out var a);
            if (a.T == null && a.R == null && a.S == null && Nums(n, "matrix") is { Length: 16 } m)
                return new Mat4d(m[0], m[4], m[8], m[12], m[1], m[5], m[9], m[13], m[2], m[6], m[10], m[14], m[3], m[7], m[11], m[15]);
            var t = a.T ?? (Nums(n, "translation") is { Length: 3 } tt ? new Vec3d(tt[0], tt[1], tt[2]) : Vec3d.Zero);
            var r = a.R ?? (Nums(n, "rotation") is { Length: 4 } rr ? new Quatd(rr[0], rr[1], rr[2], rr[3]) : Quatd.Identity);
            var s = a.S ?? (Nums(n, "scale") is { Length: 3 } ss ? new Vec3d(ss[0], ss[1], ss[2]) : new Vec3d(1, 1, 1));
            return Mat4d.Translate(t) * NormalizedQuat(r).ToMatrix() * Mat4d.Scale(s);
        }

        private static Quatd NormalizedQuat(Quatd q)
        {
            double l = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
            return l > 1e-12 ? new Quatd(q.X / l, q.Y / l, q.Z / l, q.W / l) : Quatd.Identity;
        }

        /// <summary>
        /// Lists the animations (metadata) and, when the options pick one, samples every channel at the chosen time so
        /// the scene is imported in that pose (translation, rotation, scale and morph weights; step, linear and cubic).
        /// </summary>
        private void PrepareAnimation()
        {
            if (!_root.TryGetProperty("animations", out var anims) || anims.ValueKind != JsonValueKind.Array || anims.GetArrayLength() == 0) return;
            var names = new List<string>();
            int pick = -1;
            for (int i = 0; i < anims.GetArrayLength(); i++)
            {
                var name = Str(anims[i], "name");
                var label = name.Length > 0 ? name : $"Animation {i}";
                names.Add($"{label} ({Duration(anims[i]):0.##} s)");
                if (!_posing) { _animationNames.Add(label); _animationDurations.Add(Duration(anims[i])); }
                var want = _options.Animation.Trim();
                if (want.Length > 0 && (string.Equals(want, name, StringComparison.OrdinalIgnoreCase) || string.Equals(want, label, StringComparison.OrdinalIgnoreCase)
                    || (int.TryParse(want, out var wi) && wi == i)))
                    pick = i;
            }
            _doc.Metadata["Animations"] = string.Join(", ", names);
            if (_options.Animation.Trim().Length == 0) return;
            if (pick < 0) { Warn($"Animation '{_options.Animation}' not found; available: {string.Join(", ", names)}."); return; }
            var anim = anims[pick];
            if (!anim.TryGetProperty("channels", out var channels) || !anim.TryGetProperty("samplers", out var samplers)) return;
            foreach (var ch in channels.EnumerateArray())
            {
                if (!ch.TryGetProperty("target", out var target)) continue;
                int node = Int(target, "node");
                var path = Str(target, "path");
                int si = Int(ch, "sampler");
                if (node < 0 || si < 0 || si >= samplers.GetArrayLength()) continue;
                var sampler = samplers[si];
                var times = ReadFloats(Int(sampler, "input"), out int tc, out _);
                var values = ReadFloats(Int(sampler, "output"), out int vc, out int vd);
                var interp = Str(sampler, "interpolation");
                if (tc == 0) continue;
                int comps = path == "weights" ? Math.Max(1, vc * vd / tc / (interp == "CUBICSPLINE" ? 3 : 1)) : vd;
                var v = SampleChannel(times, values, comps, interp, path == "rotation", (float)_options.Time);
                _animated.TryGetValue(node, out var cur);
                switch (path)
                {
                    case "translation" when v.Length >= 3: cur.T = new Vec3d(v[0], v[1], v[2]); break;
                    case "rotation" when v.Length >= 4: cur.R = new Quatd(v[0], v[1], v[2], v[3]); break;
                    case "scale" when v.Length >= 3: cur.S = new Vec3d(v[0], v[1], v[2]); break;
                    case "weights": cur.W = v.Select(x => (double)x).ToArray(); break;
                }
                _animated[node] = cur;
            }
        }

        private double Duration(JsonElement anim)
        {
            double max = 0;
            if (anim.TryGetProperty("samplers", out var samplers))
                foreach (var s in samplers.EnumerateArray())
                {
                    int input = Int(s, "input");
                    if (input >= 0 && Nums(Arr("accessors", input), "max") is { Length: > 0 } mx) max = Math.Max(max, mx[0]);
                }
            return max;
        }

        /// <summary>Evaluates an animation sampler (glTF 2.0 §3.11): step, linear (slerp for rotations) or cubic spline.</summary>
        internal static float[] SampleChannel(float[] times, float[] values, int comps, string interp, bool rotation, float t)
        {
            int n = times.Length;
            bool cubic = interp == "CUBICSPLINE";
            int stride = cubic ? 3 * comps : comps;
            float[] Key(int k, int part) // part: 0 in-tangent, 1 value, 2 out-tangent (cubic); value otherwise
            {
                var r = new float[comps];
                int o = k * stride + (cubic ? part * comps : 0);
                for (int c = 0; c < comps && o + c < values.Length; c++) r[c] = values[o + c];
                return r;
            }
            if (t <= times[0] || n == 1) return Norm(Key(0, 1));
            if (t >= times[n - 1]) return Norm(Key(n - 1, 1));
            int i = 0;
            while (i + 1 < n && times[i + 1] < t) i++;
            float t0 = times[i], t1 = times[i + 1], dt = MathF.Max(t1 - t0, 1e-9f), u = (t - t0) / dt;
            if (interp == "STEP") return Norm(Key(i, 1));
            if (cubic)
            {
                var p0 = Key(i, 1); var m0 = Key(i, 2); var p1 = Key(i + 1, 1); var m1 = Key(i + 1, 0);
                float u2 = u * u, u3 = u2 * u;
                var r = new float[comps];
                for (int c = 0; c < comps; c++)
                    r[c] = (2 * u3 - 3 * u2 + 1) * p0[c] + (u3 - 2 * u2 + u) * dt * m0[c] + (-2 * u3 + 3 * u2) * p1[c] + (u3 - u2) * dt * m1[c];
                return Norm(r);
            }
            var a = Key(i, 1); var b = Key(i + 1, 1);
            if (rotation && comps == 4)
            {
                // Shortest-path slerp.
                double dot = a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3];
                if (dot < 0) { for (int c = 0; c < 4; c++) b[c] = -b[c]; dot = -dot; }
                double wa, wb;
                if (dot > 0.9995) { wa = 1 - u; wb = u; }
                else { double th = Math.Acos(Math.Clamp(dot, -1, 1)), sn = Math.Sin(th); wa = Math.Sin((1 - u) * th) / sn; wb = Math.Sin(u * th) / sn; }
                return Norm(new[] { (float)(wa * a[0] + wb * b[0]), (float)(wa * a[1] + wb * b[1]), (float)(wa * a[2] + wb * b[2]), (float)(wa * a[3] + wb * b[3]) });
            }
            var lin = new float[comps];
            for (int c = 0; c < comps; c++) lin[c] = a[c] + (b[c] - a[c]) * u;
            return lin;

            float[] Norm(float[] q)
            {
                if (!rotation || q.Length != 4) return q;
                float l = MathF.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
                if (l > 1e-12f) for (int c = 0; c < 4; c++) q[c] /= l;
                return q;
            }
        }

        /// <summary>
        /// Node subtree with its meshes baked into world (CAD) coordinates; nodes without meshes below them are dropped
        /// and chains of mesh-less single-child nodes are collapsed. Component transforms stay identity, so scaled or
        /// sheared glTF nodes never reach the CAD component tree.
        /// </summary>
        private ImportedNode? BuildNode(int index, HashSet<int> visiting)
        {
            if (!visiting.Add(index)) { Warn("The node hierarchy has a cycle; it was cut."); return null; }
            try
            {
                var n = Arr("nodes", index);
                var node = new ImportedNode { Name = Str(n, "name") };
                int mesh = Int(n, "mesh");
                if (mesh >= 0) node.Bodies.AddRange(MeshBodies(mesh, index, node.Name));
                if (n.TryGetProperty("children", out var ch))
                    foreach (var c in ch.EnumerateArray())
                        if (BuildNode(c.GetInt32(), visiting) is { } cn) node.Children.Add(cn);
                if (node.Bodies.Count == 0 && node.Children.Count == 0) return null;
                if (node.Bodies.Count == 0 && node.Children.Count == 1)
                {
                    var only = node.Children[0];
                    if (string.IsNullOrWhiteSpace(only.Name)) only.Name = node.Name;
                    return only;
                }
                return node;
            }
            finally { visiting.Remove(index); }
        }

        // ------------------------------------------------------------------ meshes

        private IEnumerable<ImportedBody> MeshBodies(int meshIndex, int nodeIndex, string nodeName)
        {
            var mesh = Arr("meshes", meshIndex);
            var node = Arr("nodes", nodeIndex);
            var meshName = Str(mesh, "name");
            if (!mesh.TryGetProperty("primitives", out var prims)) yield break;
            // Morph weights: animated > node > mesh defaults.
            _animated.TryGetValue(nodeIndex, out var anim);
            var weights = anim.W ?? Nums(node, "weights") ?? Nums(mesh, "weights");
            int skin = Int(node, "skin");
            var world = _world.TryGetValue(nodeIndex, out var w) ? w : ToCad;
            int pi = 0, count = prims.GetArrayLength();
            foreach (var prim in prims.EnumerateArray())
            {
                ImportedBody? body;
                try { body = Primitive(prim, world, skin, weights, meshIndex, pi); }
                catch (NotSupportedException e) { Warn(e.Message); body = null; }
                pi++;
                if (body == null) continue;
                body.Part = _parts.Count;
                _parts.Add((nodeIndex, meshIndex, pi - 1));
                var baseName = meshName.Length > 0 ? meshName : nodeName.Length > 0 ? nodeName : $"Mesh{meshIndex}";
                body.Name = count > 1 ? $"{baseName} {pi}" : baseName;
                yield return body;
            }
        }

        /// <summary>Vertex data of one primitive in the file's own (glTF) space.</summary>
        private sealed class PrimitiveData
        {
            public int Count;
            public float[] Positions = Array.Empty<float>();   // 3 per vertex
            public float[]? Normals;                           // 3 per vertex
            public float[]? Uvs;                               // 2 per vertex
            public float[]? Uvs2;                              // 2 per vertex (TEXCOORD_1)
            public float[]? Colors;                            // 4 per vertex (linear RGBA)
            public float[]? Joints, Weights;                   // 4 per vertex per influence set
            public int InfluenceSets;
            public int[] Indices = Array.Empty<int>();         // as stored (before mode conversion)
            public PrimitiveData Copy() => (PrimitiveData)MemberwiseClone();
        }

        private PrimitiveData ReadPrimitive(JsonElement prim, JsonElement attrs)
        {
            var d = new PrimitiveData();
            if (prim.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("KHR_draco_mesh_compression", out var draco))
                return DecodeDraco(prim, attrs, draco);
            int posAcc = Int(attrs, "POSITION");
            if (posAcc < 0) return d;
            var pos = ReadFloats(posAcc, out int pc, out int pdim);
            d.Count = pc;
            d.Positions = Pack(pos, pc, pdim, 3, 0);
            int nAcc = Int(attrs, "NORMAL"), uvAcc = Int(attrs, "TEXCOORD_0"), cAcc = Int(attrs, "COLOR_0");
            if (nAcc >= 0) { var n = ReadFloats(nAcc, out int nc, out int nd); if (nd >= 3 && nc == pc) d.Normals = Pack(n, pc, nd, 3, 0); }
            if (uvAcc >= 0) { var u = ReadFloats(uvAcc, out int uc, out int ud); if (ud >= 2 && uc == pc) d.Uvs = Pack(u, pc, ud, 2, 0); }
            int uv2Acc = Int(attrs, "TEXCOORD_1");
            if (uv2Acc >= 0) { var u = ReadFloats(uv2Acc, out int uc, out int ud); if (ud >= 2 && uc == pc) d.Uvs2 = Pack(u, pc, ud, 2, 0); }
            if (cAcc >= 0) { var c = ReadFloats(cAcc, out int cc, out int cd); if (cd >= 3 && cc == pc) d.Colors = Pack(c, pc, cd, 4, 1); }
            for (int set = 0; set < 2; set++)
            {
                int ja = Int(attrs, $"JOINTS_{set}"), wa = Int(attrs, $"WEIGHTS_{set}");
                if (ja < 0 || wa < 0) break;
                var j = ReadFloats(ja, out int jc, out int jd); var wv = ReadFloats(wa, out int wc, out int wd);
                if (jc != pc || wc != pc || jd != 4 || wd != 4) break;
                d.Joints = d.Joints == null ? j : d.Joints.Concat(j).ToArray();
                d.Weights = d.Weights == null ? wv : d.Weights.Concat(wv).ToArray();
                d.InfluenceSets++;
            }
            int ia = Int(prim, "indices");
            if (ia >= 0) d.Indices = ReadInts(ia);
            else { d.Indices = new int[pc]; for (int i = 0; i < pc; i++) d.Indices[i] = i; }
            return d;
        }

        /// <summary>Copies <paramref name="dim"/>-component items into <paramref name="outDim"/> components (padding with <paramref name="pad"/>).</summary>
        private static float[] Pack(float[] src, int count, int dim, int outDim, float pad)
        {
            if (dim == outDim) return src;
            var r = new float[count * outDim];
            for (int i = 0; i < count; i++)
                for (int k = 0; k < outDim; k++) r[i * outDim + k] = k < dim ? src[i * dim + k] : pad;
            return r;
        }

        /// <summary>KHR_draco_mesh_compression: decodes the compressed buffer view and maps its attributes by unique id.</summary>
        private PrimitiveData DecodeDraco(JsonElement prim, JsonElement attrs, JsonElement draco)
        {
            int bv = Int(draco, "bufferView");
            if (bv < 0 || !draco.TryGetProperty("attributes", out var map)) throw new InvalidDataException("Draco extension without data.");
            var mesh = TarazedCad.Compression.Draco.DracoDecoder.Decode(View(bv, out _));
            var d = new PrimitiveData { Count = mesh.VertexCount, Indices = mesh.Indices };
            float[]? Attr(string name, int want)
            {
                int id = Int(map, name);
                if (id < 0 || mesh.ByUniqueId(id) is not { } a) return null;
                var vals = a.Values;
                // Integer attributes the glTF accessor marks as normalized (colours, weights) come back as plain numbers.
                int acc = Int(attrs, name);
                if (acc >= 0 && a.DataType is >= 1 and <= 8)
                {
                    var ad = Arr("accessors", acc);
                    bool norm = ad.TryGetProperty("normalized", out var nz) && nz.ValueKind == JsonValueKind.True;
                    float scale = Int(ad, "componentType", 5126) switch { 5121 => 255f, 5123 => 65535f, 5120 => 127f, 5122 => 32767f, _ => 1f };
                    if (norm && scale != 1f) { vals = (float[])vals.Clone(); for (int i = 0; i < vals.Length; i++) vals[i] = MathF.Max(vals[i] / scale, -1f); }
                }
                return Pack(vals, mesh.VertexCount, a.Components, want, want == 4 ? 1 : 0);
            }
            d.Positions = Attr("POSITION", 3) ?? throw new InvalidDataException("Draco mesh without positions.");
            d.Normals = Attr("NORMAL", 3);
            d.Uvs = Attr("TEXCOORD_0", 2);
            d.Uvs2 = Attr("TEXCOORD_1", 2);
            d.Colors = Attr("COLOR_0", 4);
            for (int set = 0; set < 2; set++)
            {
                var j = Attr($"JOINTS_{set}", 4); var w = Attr($"WEIGHTS_{set}", 4);
                if (j == null || w == null) break;
                d.Joints = d.Joints == null ? j : d.Joints.Concat(j).ToArray();
                d.Weights = d.Weights == null ? w : d.Weights.Concat(w).ToArray();
                d.InfluenceSets++;
            }
            return d;
        }

        private ImportedBody? Primitive(JsonElement prim, Mat4d world, int skin, double[]? morphWeights, int meshIndex, int primIndex)
        {
            int mode = Int(prim, "mode", 4);
            if (mode is not (4 or 5 or 6)) { Warn("Point and line primitives were skipped."); return null; }
            if (!prim.TryGetProperty("attributes", out var attrs)) return null;
            // Decoded vertex data is kept for files that will be re-posed (animations); morphing works on a copy.
            PrimitiveData d;
            if (_primCache.TryGetValue((meshIndex, primIndex), out var cached)) d = cached.Copy();
            else
            {
                d = ReadPrimitive(prim, attrs);
                if (_root.TryGetProperty("animations", out var an) && an.ValueKind == JsonValueKind.Array && an.GetArrayLength() > 0)
                    _primCache[(meshIndex, primIndex)] = d.Copy();
            }
            int pc = d.Count;
            if (pc == 0) return null;
            ApplyMorphTargets(prim, d, morphWeights);

            var idx = d.Indices;
            var tris = new List<int>(idx.Length);
            if (mode == 4) for (int i = 0; i + 2 < idx.Length; i += 3) { tris.Add(idx[i]); tris.Add(idx[i + 1]); tris.Add(idx[i + 2]); }
            else if (mode == 5)
                for (int i = 0; i + 2 < idx.Length; i++)
                {
                    if (i % 2 == 0) { tris.Add(idx[i]); tris.Add(idx[i + 1]); tris.Add(idx[i + 2]); }
                    else { tris.Add(idx[i + 1]); tris.Add(idx[i]); tris.Add(idx[i + 2]); }
                }
            else for (int i = 1; i + 1 < idx.Length; i++) { tris.Add(idx[0]); tris.Add(idx[i]); tris.Add(idx[i + 1]); }

            var material = Material(Int(prim, "material"));
            // Per-vertex placement: the node's world matrix, or the blend of joint matrices for skinned meshes (glTF: the
            // skinned mesh node's own transform is ignored).
            var vertexMatrix = SkinMatrices(skin, d, world);
            bool flip = vertexMatrix == null && world.IsMirroring;
            var normalMatrix = world.Inverse().Transposed();
            var pos = d.Positions; var nrm = d.Normals; var uv = d.Uvs; var uv2 = d.Uvs2; var col = d.Colors;
            Vec3d Local(int i) => new(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
            Vec3d P(int i) => vertexMatrix != null ? vertexMatrix[i].TransformPoint(Local(i)) : world.TransformPoint(Local(i));
            Vec3d N(int i)
            {
                var n = new Vec3d(nrm![i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]);
                return (vertexMatrix != null ? vertexMatrix[i].Inverse().Transposed() : normalMatrix).TransformVector(n).Normalized();
            }
            ColorRgba C(int i) => new(col![i * 4], col[i * 4 + 1], col[i * 4 + 2], col[i * 4 + 3]);
            var m = new ShapeMesh();
            m.Faces.Add(new MeshFace { Kind = SurfaceKind.Other, Name = "Mesh" });
            if (nrm != null)
            {
                // Indexed mesh with the file's normals.
                for (int i = 0; i < pc; i++)
                {
                    m.AddVertex(P(i), N(i));
                    if (uv != null) m.UVs.Add(new Vec2d(uv[i * 2], uv[i * 2 + 1]));
                    if (uv2 != null) m.UVs2.Add(new Vec2d(uv2[i * 2], uv2[i * 2 + 1]));
                    if (col != null) m.Colors.Add(C(i));
                }
                for (int t = 0; t + 2 < tris.Count; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if ((uint)a >= pc || (uint)b >= pc || (uint)c >= pc) continue;
                    if (flip) (b, c) = (c, b);
                    m.AddTriangle(a, b, c, 0);
                }
            }
            else
            {
                // No normals: flat shading (glTF rule), one vertex per corner.
                for (int t = 0; t + 2 < tris.Count; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    if ((uint)a >= pc || (uint)b >= pc || (uint)c >= pc) continue;
                    if (flip) (b, c) = (c, b);
                    var pa = P(a); var pb = P(b); var pcc = P(c);
                    var fn = Vec3d.Cross(pb - pa, pcc - pa).Normalized();
                    if (fn.IsZero()) continue;
                    int va = m.AddVertex(pa, fn), vb = m.AddVertex(pb, fn), vc = m.AddVertex(pcc, fn);
                    if (uv != null) { m.UVs.Add(new Vec2d(uv[a * 2], uv[a * 2 + 1])); m.UVs.Add(new Vec2d(uv[b * 2], uv[b * 2 + 1])); m.UVs.Add(new Vec2d(uv[c * 2], uv[c * 2 + 1])); }
                    if (uv2 != null) { m.UVs2.Add(new Vec2d(uv2[a * 2], uv2[a * 2 + 1])); m.UVs2.Add(new Vec2d(uv2[b * 2], uv2[b * 2 + 1])); m.UVs2.Add(new Vec2d(uv2[c * 2], uv2[c * 2 + 1])); }
                    if (col != null) { m.Colors.Add(C(a)); m.Colors.Add(C(b)); m.Colors.Add(C(c)); }
                    m.AddTriangle(va, vb, vc, 0);
                }
            }
            if (m.TriangleCount == 0) return null;
            if (_posing) return new ImportedBody { Mesh = m, Material = material };
            // Display colour for lists and exports: base colour × average texture colour × average vertex colour.
            var dc = material.BaseColor;
            if (material.BaseColorTexture is { } bt) { var avg = bt.Average(); dc = new ColorRgba(dc.R * avg.X, dc.G * avg.Y, dc.B * avg.Z); }
            if (m.Colors.Count > 0)
            {
                float r = 0, g = 0, b = 0;
                foreach (var c in m.Colors) { r += c.R; g += c.G; b += c.B; }
                int nC = m.Colors.Count;
                dc = new ColorRgba(dc.R * r / nC, dc.G * g / nC, dc.B * b / nC);
            }
            return new ImportedBody { Mesh = m, Material = material, Color = dc.WithAlpha(1) };
        }

        /// <summary>Adds the weighted POSITION/NORMAL deltas of the primitive's morph targets.</summary>
        private void ApplyMorphTargets(JsonElement prim, PrimitiveData d, double[]? weights)
        {
            if (weights == null || !prim.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Array) return;
            int k = 0;
            foreach (var target in targets.EnumerateArray())
            {
                double w = k < weights.Length ? weights[k] : 0;
                k++;
                if (w == 0) continue;
                void Add(string attr, float[]? dst)
                {
                    int acc = Int(target, attr);
                    if (acc < 0 || dst == null) return;
                    var delta = ReadFloats(acc, out int dc, out int dd);
                    if (dc != d.Count || dd < 3) return;
                    for (int i = 0; i < dc; i++)
                        for (int c = 0; c < 3; c++) dst[i * 3 + c] += (float)(w * delta[i * dd + c]);
                }
                // Copy-on-write: accessor arrays may be shared between primitives.
                d.Positions = (float[])d.Positions.Clone();
                Add("POSITION", d.Positions);
                if (d.Normals != null) { d.Normals = (float[])d.Normals.Clone(); Add("NORMAL", d.Normals); }
            }
            if (d.Normals != null)
                for (int i = 0; i < d.Count; i++)
                {
                    float x = d.Normals[i * 3], y = d.Normals[i * 3 + 1], z = d.Normals[i * 3 + 2], l = MathF.Sqrt(x * x + y * y + z * z);
                    if (l > 1e-12f) { d.Normals[i * 3] = x / l; d.Normals[i * 3 + 1] = y / l; d.Normals[i * 3 + 2] = z / l; }
                }
        }

        /// <summary>Per-vertex skinning matrices (CAD space) in the scene pose: Σ wᵢ · World(jointᵢ) · InverseBind(jointᵢ).</summary>
        private Mat4d[]? SkinMatrices(int skinIndex, PrimitiveData d, Mat4d nodeWorld)
        {
            if (skinIndex < 0 || d.Joints == null || d.Weights == null) return null;
            var skin = Arr("skins", skinIndex);
            if (!skin.TryGetProperty("joints", out var jointsEl)) return null;
            var joints = jointsEl.EnumerateArray().Select(j => j.GetInt32()).ToArray();
            var ibm = new Mat4d[joints.Length];
            int ibmAcc = Int(skin, "inverseBindMatrices");
            float[]? ib = ibmAcc >= 0 ? ReadFloats(ibmAcc, out _, out _) : null;
            var jointMatrix = new Mat4d[joints.Length];
            for (int j = 0; j < joints.Length; j++)
            {
                var inv = Mat4d.Identity;
                if (ib != null && ib.Length >= (j + 1) * 16)
                {
                    var m = ib.AsSpan(j * 16, 16);
                    inv = new Mat4d(m[0], m[4], m[8], m[12], m[1], m[5], m[9], m[13], m[2], m[6], m[10], m[14], m[3], m[7], m[11], m[15]);
                }
                var jw = _world.TryGetValue(joints[j], out var w) ? w : ToCad;
                jointMatrix[j] = jw * inv;
            }
            var result = new Mat4d[d.Count];
            Span<double> acc = stackalloc double[16];
            for (int i = 0; i < d.Count; i++)
            {
                acc.Clear();
                double total = 0;
                for (int set = 0; set < d.InfluenceSets; set++)
                    for (int k = 0; k < 4; k++)
                    {
                        int o = set * d.Count * 4 + i * 4 + k;
                        double wgt = d.Weights[o];
                        int ji = (int)d.Joints[o];
                        if (wgt <= 0 || (uint)ji >= (uint)joints.Length) continue;
                        var jm = jointMatrix[ji];
                        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) acc[r * 4 + c] += wgt * jm[r, c];
                        total += wgt;
                    }
                if (total <= 1e-12) { result[i] = nodeWorld; continue; }
                for (int q = 0; q < 16; q++) acc[q] /= total;
                result[i] = Mat4d.FromRowMajor(acc);
            }
            return result;
        }

        // ------------------------------------------------------------------ accessors

        private byte[] Buffer(int index)
        {
            if (_buffers.TryGetValue(index, out var b)) return b;
            var buf = Arr("buffers", index);
            var uri = Str(buf, "uri");
            if (uri.Length == 0) b = _glbBin ?? throw new InvalidDataException("glTF buffer without data.");
            else b = DataUri(uri) ?? throw new InvalidDataException($"glTF buffer '{uri}' is not embedded (insert the .gltf from its folder, or use .glb).");
            return _buffers[index] = b;
        }

        private static byte[]? DataUri(string uri)
        {
            if (!uri.StartsWith("data:", StringComparison.Ordinal)) return null;
            int comma = uri.IndexOf(',');
            if (comma < 0) return null;
            // RFC 2397 data URI: "data:[<media type>][;base64],<data>"; without ;base64 the data is percent-encoded
            // text.
            var head = uri.AsSpan(5, comma - 5);
            return head.EndsWith(";base64") ? Convert.FromBase64String(uri[(comma + 1)..]) : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(uri[(comma + 1)..]));
        }

        private ReadOnlySpan<byte> View(int viewIndex, out int stride)
        {
            // A meshopt-compressed view is decoded once (cached per view) from its compressed source range; a plain
            // view is a slice of its buffer.
            var v = Arr("bufferViews", viewIndex);
            if (v.TryGetProperty("extensions", out var ext)
                && (ext.TryGetProperty("EXT_meshopt_compression", out var mo) || ext.TryGetProperty("KHR_meshopt_compression", out mo)))
            {
                stride = Int(v, "byteStride", 0);
                if (_decodedViews.TryGetValue(viewIndex, out var done)) return done;
                var src = Buffer(Int(mo, "buffer", 0));
                int so = Int(mo, "byteOffset", 0), sl = Int(mo, "byteLength", 0);
                if (so < 0 || sl < 0 || so + sl > src.Length) throw new InvalidDataException("meshopt-compressed view out of range.");
                int count = Int(mo, "count", 0), bs = Int(mo, "byteStride", 0);
                var mode = Str(mo, "mode"); var filter = Str(mo, "filter");
                var decoded = TarazedCad.Compression.MeshoptDecoder.Decode(src.AsSpan(so, sl), count, bs, mode, filter.Length > 0 ? filter : "NONE");
                if (stride <= 0 && mode == "ATTRIBUTES") stride = bs;
                return _decodedViews[viewIndex] = decoded;
            }
            var buf = Buffer(Int(v, "buffer", 0));
            int off = Int(v, "byteOffset", 0), len = Int(v, "byteLength", 0);
            stride = Int(v, "byteStride", 0);
            if (off < 0 || len < 0 || off + len > buf.Length) throw new InvalidDataException("glTF buffer view out of range.");
            return buf.AsSpan(off, len);
        }

        // glTF componentType codes are the OpenGL enums: 5120 BYTE, 5121 UNSIGNED_BYTE, 5122 SHORT, 5123
        // UNSIGNED_SHORT, 5125 UNSIGNED_INT, 5126 FLOAT; all little-endian.
        private static int Components(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, _ => 1 };
        private static int ComponentSize(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };

        // Normalized integers map to [0, 1] (unsigned: v / max) or [-1, 1] (signed: v / max, clamped at -1 because the
        // most negative value is one below -max), as the glTF 2.0 specification defines them.
        private static double ReadComponent(ReadOnlySpan<byte> s, int ct, bool normalized) => ct switch
        {
            5126 => BinaryPrimitives.ReadSingleLittleEndian(s),
            5120 => normalized ? Math.Max((sbyte)s[0] / 127.0, -1) : (sbyte)s[0],
            5121 => normalized ? s[0] / 255.0 : s[0],
            5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(s) / 32767.0, -1) : BinaryPrimitives.ReadInt16LittleEndian(s),
            5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(s) / 65535.0 : BinaryPrimitives.ReadUInt16LittleEndian(s),
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(s),
            _ => 0,
        };

        /// <summary>Accessor as doubles (count × components), including sparse substitution.</summary>
        private double[] ReadAccessor(int index, out int count, out int dim)
        {
            var a = Arr("accessors", index);
            count = Int(a, "count", 0);
            dim = Components(Str(a, "type"));
            int ct = Int(a, "componentType", 5126);
            bool normalized = a.TryGetProperty("normalized", out var nz) && nz.ValueKind == JsonValueKind.True;
            if (count < 0 || (long)count * dim > 200_000_000) throw new InvalidDataException("glTF accessor is too large.");
            var r = new double[count * dim];
            int bv = Int(a, "bufferView");
            if (bv >= 0)
            {
                // Element i starts at byteOffset + i·stride inside the view; a view without byteStride is tightly
                // packed.
                var view = View(bv, out int stride);
                int off = Int(a, "byteOffset", 0);
                int es = ComponentSize(ct) * dim;
                if (stride <= 0) stride = es;
                for (int i = 0; i < count; i++)
                {
                    int p = off + i * stride;
                    if (p + es > view.Length) throw new InvalidDataException("glTF accessor runs past its buffer view.");
                    for (int k = 0; k < dim; k++) r[i * dim + k] = ReadComponent(view[(p + k * ComponentSize(ct))..], ct, normalized);
                }
            }
            // Sparse accessors: the base data (or zeros when there is no bufferView) with `count` elements replaced,
            // given as a list of element indices and a tightly packed list of values.
            if (a.TryGetProperty("sparse", out var sp))
            {
                int sc = Int(sp, "count", 0);
                var si = sp.GetProperty("indices"); var sv = sp.GetProperty("values");
                var iview = View(Int(si, "bufferView"), out _); int ioff = Int(si, "byteOffset", 0); int ict = Int(si, "componentType", 5125);
                var vview = View(Int(sv, "bufferView"), out _); int voff = Int(sv, "byteOffset", 0);
                int cs = ComponentSize(ct);
                for (int i = 0; i < sc; i++)
                {
                    int target = (int)ReadComponent(iview[(ioff + i * ComponentSize(ict))..], ict, false);
                    if ((uint)target >= (uint)count) continue;
                    for (int k = 0; k < dim; k++) r[target * dim + k] = ReadComponent(vview[(voff + (i * dim + k) * cs)..], ct, normalized);
                }
            }
            return r;
        }

        private float[] ReadFloats(int index, out int count, out int dim)
        {
            var d = ReadAccessor(index, out count, out dim);
            var f = new float[d.Length];
            for (int i = 0; i < d.Length; i++) f[i] = (float)d[i];
            return f;
        }

        private int[] ReadInts(int index)
        {
            var d = ReadAccessor(index, out _, out _);
            var r = new int[d.Length];
            for (int i = 0; i < d.Length; i++) r[i] = (int)d[i];
            return r;
        }

        // ------------------------------------------------------------------ materials & textures

        private PbrMaterial Material(int index)
        {
            if (index < 0) return _defaultMaterial ??= new PbrMaterial { Name = "glTF default", BaseColor = new ColorRgba(1, 1, 1), Metallic = 1, Roughness = 1, Category = "Imported" };
            if (_materials.TryGetValue(index, out var cached)) return cached;
            var m = Arr("materials", index);
            var name = Str(m, "name");
            var mat = new PbrMaterial { Name = name.Length > 0 ? name : $"Material {index}", Category = "Imported", Metallic = 1, Roughness = 1, BaseColor = new ColorRgba(1, 1, 1) };
            if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
            {
                if (Nums(pbr, "baseColorFactor") is { Length: >= 3 } bc) mat.BaseColor = new ColorRgba((float)bc[0], (float)bc[1], (float)bc[2], bc.Length > 3 ? (float)bc[3] : 1);
                mat.Metallic = (float)Math.Clamp(Num(pbr, "metallicFactor", 1), 0, 1);
                mat.Roughness = (float)Math.Clamp(Num(pbr, "roughnessFactor", 1), 0, 1);
                mat.BaseColorTexture = TextureRef(pbr, "baseColorTexture", srgb: true);
                mat.MetallicRoughnessTexture = TextureRef(pbr, "metallicRoughnessTexture", srgb: false);
            }
            if (m.TryGetProperty("normalTexture", out var nt))
            {
                mat.NormalTexture = TextureRef(m, "normalTexture", srgb: false);
                mat.NormalScale = (float)Num(nt, "scale", 1);
            }
            if (Nums(m, "emissiveFactor") is { Length: 3 } ef && (ef[0] > 0 || ef[1] > 0 || ef[2] > 0))
            {
                mat.Emission = new ColorRgba((float)ef[0], (float)ef[1], (float)ef[2]);
                mat.EmissiveTexture = TextureRef(m, "emissiveTexture", srgb: true);
            }
            if (m.TryGetProperty("occlusionTexture", out var occ))
            {
                mat.OcclusionTexture = TextureRef(m, "occlusionTexture", srgb: false);
                mat.OcclusionStrength = (float)Math.Clamp(Num(occ, "strength", 1), 0, 1);
            }
            // Alpha: base colour alpha × texture alpha × vertex colour alpha, cut out (MASK) or as partial coverage (BLEND).
            mat.AlphaMode = Str(m, "alphaMode") switch { "MASK" => AlphaMode.Mask, "BLEND" => AlphaMode.Blend, _ => AlphaMode.Opaque };
            mat.AlphaCutoff = (float)Math.Clamp(Num(m, "alphaCutoff", 0.5), 0, 1);
            if (m.TryGetProperty("extensions", out var ex))
            {
                if (ex.TryGetProperty("KHR_materials_emissive_strength", out var es)) mat.EmissionStrength = (float)Num(es, "emissiveStrength", 1);
                if (ex.TryGetProperty("KHR_materials_transmission", out var tr)) mat.Transmission = (float)Math.Clamp(Num(tr, "transmissionFactor", 0), 0, 1);
                if (ex.TryGetProperty("KHR_materials_ior", out var ior)) mat.Ior = (float)Math.Clamp(Num(ior, "ior", 1.5), 1, 4);
                if (ex.TryGetProperty("KHR_materials_clearcoat", out var cc))
                {
                    mat.ClearCoat = (float)Math.Clamp(Num(cc, "clearcoatFactor", 0), 0, 1);
                    mat.ClearCoatRoughness = (float)Math.Clamp(Num(cc, "clearcoatRoughnessFactor", 0), 0, 1);
                }
                if (ex.TryGetProperty("KHR_materials_pbrSpecularGlossiness", out var sg))
                {
                    // Legacy specular/glossiness: approximate as a dielectric with the diffuse colour.
                    if (Nums(sg, "diffuseFactor") is { Length: >= 3 } df) mat.BaseColor = new ColorRgba((float)df[0], (float)df[1], (float)df[2]);
                    mat.BaseColorTexture ??= TextureRef(sg, "diffuseTexture", srgb: true);
                    mat.Metallic = 0;
                    mat.Roughness = (float)Math.Clamp(1 - Num(sg, "glossinessFactor", 1), 0, 1);
                }
            }
            return _materials[index] = mat;
        }

        private ImageTexture? TextureRef(JsonElement owner, string name, bool srgb)
        {
            if (!owner.TryGetProperty(name, out var info)) return null;
            int ti = Int(info, "index");
            if (ti < 0) return null;
            int texCoord = Int(info, "texCoord", 0);
            var uvTransform = System.Numerics.Matrix3x2.Identity;
            if (info.TryGetProperty("extensions", out var ie) && ie.TryGetProperty("KHR_texture_transform", out var tt))
            {
                var off = Nums(tt, "offset") is { Length: 2 } o ? o : new[] { 0.0, 0.0 };
                var sc = Nums(tt, "scale") is { Length: 2 } sc2 ? sc2 : new[] { 1.0, 1.0 };
                uvTransform = ImageTexture.UvTransformFrom((float)off[0], (float)off[1], (float)Num(tt, "rotation", 0), (float)sc[0], (float)sc[1]);
                texCoord = Int(tt, "texCoord", texCoord);
            }
            if (texCoord > 1) Warn("Textures on a third or later UV set are mapped with the second.");
            var tex = Arr("textures", ti);
            // Image candidates: extension sources (KTX2 / WebP) first, then the core PNG/JPEG source as fallback.
            var sources = new List<int>();
            if (tex.TryGetProperty("extensions", out var tx))
                foreach (var extName in new[] { "KHR_texture_basisu", "EXT_texture_webp", "EXT_texture_avif" })
                    if (tx.TryGetProperty(extName, out var te) && Int(te, "source") is >= 0 and var es) sources.Add(es);
            if (Int(tex, "source") is >= 0 and var coreSource) sources.Add(coreSource);
            if (sources.Count == 0) { Warn("A texture has no image."); return null; }
            ImageTexture? found = null;
            foreach (var source in sources)
            {
                found = DecodeImage(tex, source, srgb, warn: source == sources[^1]);
                if (found != null) break;
            }
            return found?.WithUvTransform(uvTransform).WithUvSet(Math.Min(texCoord, 1));
        }

        private ImageTexture? DecodeImage(JsonElement tex, int source, bool srgb, bool warn)
        {
            var (wu, wv) = (TextureWrap.Repeat, TextureWrap.Repeat);
            int si = Int(tex, "sampler");
            if (si >= 0)
            {
                var s = Arr("samplers", si);
                static TextureWrap W(int v) => v switch { 33071 => TextureWrap.Clamp, 33648 => TextureWrap.Mirror, _ => TextureWrap.Repeat };
                wu = W(Int(s, "wrapS", 10497)); wv = W(Int(s, "wrapT", 10497));
            }
            var key = (source, srgb, wu, wv);
            if (_textures.TryGetValue(key, out var cached)) return cached;
            ImageTexture? result = null;
            try
            {
                var img = Arr("images", source);
                byte[]? bytes = null;
                int bv = Int(img, "bufferView");
                if (bv >= 0) bytes = View(bv, out _).ToArray();
                else if (Str(img, "uri") is { Length: > 0 } uri) bytes = DataUri(uri) ?? throw new InvalidDataException($"Image '{uri}' is not embedded.");
                if (bytes != null)
                {
                    // Decode once per image; colour space and wrap are views on the same pixels.
                    var basis = _textures.FirstOrDefault(kv => kv.Key.Image == source && kv.Value != null).Value
                                ?? ImageTexture.Decode(bytes, srgb, Str(img, "name"), wu, wv);
                    result = basis.With(srgb, wu, wv);
                }
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or FormatException)
            {
                if (warn) Warn($"Image {source} could not be read: {e.Message}");
            }
            return _textures[key] = result;
        }
    }
}
