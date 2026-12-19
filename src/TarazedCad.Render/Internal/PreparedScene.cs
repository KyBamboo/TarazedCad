using System.Numerics;
using TarazedCad.Geometry;
using TarazedCad.Materials;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering;

/// <summary>
/// Render-ready scene: every triangle (model instances and photo-box backdrop) flattened into one world-space
/// <see cref="Bvh"/>, re-centred on the model so single precision stays accurate, plus the light set and camera rig.
/// </summary>
internal sealed class PreparedScene
{
    /// <summary>
    /// Per-triangle BVH flags: backdrop or model instance. Queries can skip either group (the shadow catcher traces a
    /// second shadow ray that ignores the model).
    /// </summary>
    public const byte FlagBackdrop = 1, FlagInstance = 2;

    public Bvh Bvh = null!;
    /// <summary>Leaf-ordered vertex normals, 9 floats per triangle (zero vector = use the geometric normal).</summary>
    public float[] Normals = null!;
    /// <summary>Per triangle: the instance it belongs to (-1 = backdrop) and its B-rep face (-1 = unknown); outlines use them.</summary>
    public int[] TriObject = null!, TriFace = null!;
    /// <summary>Leaf-ordered material index per triangle.</summary>
    public int[] TriMaterial = null!;
    public MaterialData[] Materials = null!;
    /// <summary>Per-material shadow transmittance, or null when shadow rays are fully blocked by every surface.</summary>
    public Vector3[]? ShadowTransmittance;

    public RectLight[] Rects = Array.Empty<RectLight>();
    public float[] RectLuminance = Array.Empty<float>();
    public EnvLight Env = null!;

    // Emissive meshes act as an additional importance-sampled light ("set").
    public float[]? EmissiveProb;          // per leaf triangle: probability of picking it inside the set (0 = not emissive)
    public int[] EmissiveTris = Array.Empty<int>();
    public float[] EmissiveCdf = Array.Empty<float>();
    public float EmissivePower;            // Σ luminance × area
    public Vector3 EmissiveCentre;
    public float EmissiveRadius;

    /// <summary>Scene lamps (delta emitters reached only by next-event estimation); light indices PunctualStart … NumLights − 1.</summary>
    public PunctualLightData[] Punctual = Array.Empty<PunctualLightData>();

    public int NumLights, EnvIndex = -1, EmissiveIndex = -1, PunctualStart = -1;

    /// <summary>Texture maps and decals; null when the scene has neither.</summary>
    public SurfaceDetail? Detail;

    /// <summary>
    /// SceneScale is the diagonal of the bounds the studio is laid out around (normally the model's, in model units);
    /// RayEps (3e-5 of it) is how far new rays start off a surface so they do not re-hit it through rounding.
    /// </summary>
    public float SceneScale, RayEps;
    /// <summary>
    /// World point (double precision) the render frame is centred on; subtracted from every position.
    /// </summary>
    public Vec3d Origin;
    public CameraRig Camera;
    public int TriangleCount;

    /// <summary>Area of leaf-ordered triangle <paramref name="prim"/>.</summary>
    public float TriangleArea(int prim)
    {
        var v = Bvh.Vertices; int i = prim * 9;
        var a = new Vector3(v[i], v[i + 1], v[i + 2]);
        var e1 = new Vector3(v[i + 3], v[i + 4], v[i + 5]) - a;
        var e2 = new Vector3(v[i + 6], v[i + 7], v[i + 8]) - a;
        return 0.5f * Vector3.Cross(e1, e2).Length();
    }

    /// <summary>Where the photo box goes: the bounds it is fitted to, the render-frame origin and scale, the direction it faces.</summary>
    internal readonly record struct Layout(Box3d Bounds, Vec3d Origin, double Scale, Vec3d ViewDir)
    {
        public static Layout Of(RenderScene scene)
        {
            var cam = scene.Camera ?? new RenderCamera();
            var bounds = scene.LayoutBounds is { IsEmpty: false } lb ? lb : scene.Bounds();
            if (!bounds.IsEmpty && !(IsFinite(bounds.Min) && IsFinite(bounds.Max))) bounds = Box3d.Empty;
            // No usable bounds: lay the studio out around a 100-unit cube standing on z = 0.
            var layoutBox = bounds.IsEmpty ? new Box3d(new Vec3d(-50, -50, 0), new Vec3d(50, 50, 100)) : bounds;
            var viewDir = scene.StudioDirection is { } d && IsFinite(d) && !d.IsZero() ? d : cam.Forward;
            return new Layout(bounds, layoutBox.Center, PhotoBoxEnvironment.SceneScale(bounds), viewDir);
        }
    }

    /// <summary>Which optional per-triangle attributes the model's instances need.</summary>
    internal readonly record struct Needs(bool Decals, bool Maps, bool Uv2, bool Colors, bool Alpha)
    {
        public static Needs Of(RenderScene scene)
        {
            // Each flag is true when at least one instance needs that attribute. Texture maps need a UV per vertex in
            // the set the material's textures use.
            bool anyDecals = scene.Instances.Any(i => i?.Mesh != null && i.Decals.Any(d => d?.Image != null));
            bool anyMaps = scene.Instances.Any(i => i?.Mesh != null && i.Material?.HasTextures == true
                                                    && (i.Mesh.UVs.Count == i.Mesh.Positions.Count || UsesUvSet1(i.Material) && HasUv2(i.Mesh)));
            bool anyUv2 = anyMaps && scene.Instances.Any(i => i?.Mesh != null && i.Material?.HasTextures == true && UsesUvSet1(i.Material) && HasUv2(i.Mesh));
            bool anyColors = scene.Instances.Any(i => i?.Mesh != null && i.Mesh.Colors.Count == i.Mesh.Positions.Count && i.Mesh.Colors.Count > 0);
            bool anyAlpha = scene.Instances.Any(i => i?.Mesh != null && i.Material != null && i.Material.AlphaMode != AlphaMode.Opaque);
            return new Needs(anyDecals, anyMaps, anyUv2, anyColors, anyAlpha);
        }
    }

    /// <summary>Materials of a scene in render form, indexed by the triangles.</summary>
    internal sealed class MaterialSet
    {
        public readonly List<MaterialData> List = new();
        // Keyed by object identity: two materials with equal settings are still separate entries.
        public readonly Dictionary<object, int> Index = new(ReferenceEqualityComparer.Instance);
        public int Get(PbrMaterial? m)
        {
            m ??= MaterialLibrary.Default;
            if (!Index.TryGetValue(m, out var idx)) { idx = List.Count; Index[m] = idx; List.Add(MaterialData.From(m)); }
            return idx;
        }
    }

    /// <summary>Triangles flattened into the render frame (input order) with their attributes, before the BVH.</summary>
    private sealed class Flat
    {
        public float[] Verts, Nrms; public int[] Mat; public bool[] OneSided; public byte[] Flags;
        public int[] Obj, Face;
        public int[]? Inst; public float[]? Uv, Uv2, Col;
        public int Count;

        public Flat(int capacity, Needs needs)
        {
            Verts = new float[capacity * 9]; Nrms = new float[capacity * 9]; Mat = new int[capacity];
            OneSided = new bool[capacity]; Flags = new byte[capacity];
            Obj = new int[capacity]; Face = new int[capacity];
            Inst = needs.Decals ? new int[capacity] : null;
            Uv = needs.Maps ? new float[capacity * 6] : null;
            Uv2 = needs.Maps && needs.Uv2 ? new float[capacity * 6] : null;
            Col = needs.Colors ? new float[capacity * 12] : null;
        }

        /// <summary>
        /// Appends <paramref name="mesh"/> transformed by <paramref name="m"/> and shifted by -<paramref name="o"/>
        /// into the render frame, with its normals and the attributes this scene needs. Triangles with out-of-range
        /// indices, zero area or non-finite coordinates are skipped.
        /// </summary>
        public void AddMesh(ShapeMesh mesh, Mat4d m, Vec3d o, int mat, bool isBackdrop, int instanceIndex = -1, bool alphaTested = false)
        {
            var verts = Verts; var nrms = Nrms; var tmat = Mat; var tinst = Inst; var tuv = Uv; var tuv2 = Uv2; var tcol = Col;
            bool hasUv = tuv != null && mesh.UVs.Count == mesh.Positions.Count;
            // Second set: meshes without UVs2 fall back to the first set.
            var uv2Src = tuv2 == null ? null : mesh.UVs2.Count == mesh.Positions.Count && mesh.Positions.Count > 0 ? mesh.UVs2 : hasUv ? mesh.UVs : null;
            bool hasCol = tcol != null && mesh.Colors.Count == mesh.Positions.Count;
            int vc = mesh.Positions.Count;
            if (vc == 0 || mesh.Indices.Count < 3) return;
            var inv = m.Inverse();
            // A mirroring transform (negative determinant) turns counter-clockwise triangles clockwise; the index
            // swap below restores the winding so the front side stays outwards.
            bool mirror = m.IsMirroring;
            var wp = new Vector3[vc];
            var wn = new Vector3[vc];
            bool hasN = mesh.Normals.Count == vc;
            for (int i = 0; i < vc; i++)
            {
                // Subtract the frame origin in double precision before the conversion to float, so float precision is
                // spent near the model rather than on its distance from the world origin.
                var p = m.TransformPoint(mesh.Positions[i]) - o;
                wp[i] = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
                if (hasN)
                {
                    var n = mesh.Normals[i];
                    // inverse-transpose of the linear part
                    var nn = new Vec3d(inv.M00 * n.X + inv.M10 * n.Y + inv.M20 * n.Z,
                                       inv.M01 * n.X + inv.M11 * n.Y + inv.M21 * n.Z,
                                       inv.M02 * n.X + inv.M12 * n.Y + inv.M22 * n.Z).Normalized();
                    wn[i] = new Vector3((float)nn.X, (float)nn.Y, (float)nn.Z);
                }
            }
            var idxs = mesh.Indices;
            var faces = mesh.TriangleFace;
            int t = Count;
            for (int k = 0; k + 2 < idxs.Count; k += 3)
            {
                int ia = idxs[k], ib = idxs[k + 1], ic = idxs[k + 2];
                if ((uint)ia >= (uint)vc || (uint)ib >= (uint)vc || (uint)ic >= (uint)vc) continue;
                if (mirror) (ib, ic) = (ic, ib);
                var a = wp[ia]; var b = wp[ib]; var c = wp[ic];
                var cr = Vector3.Cross(b - a, c - a);
                float l2 = cr.LengthSquared();
                if (!(l2 > 1e-24f) || !float.IsFinite(l2)) continue;
                int vi = t * 9;
                verts[vi] = a.X; verts[vi + 1] = a.Y; verts[vi + 2] = a.Z;
                verts[vi + 3] = b.X; verts[vi + 4] = b.Y; verts[vi + 5] = b.Z;
                verts[vi + 6] = c.X; verts[vi + 7] = c.Y; verts[vi + 8] = c.Z;
                if (hasN)
                {
                    var na = wn[ia]; var nb = wn[ib]; var nc = wn[ic];
                    nrms[vi] = na.X; nrms[vi + 1] = na.Y; nrms[vi + 2] = na.Z;
                    nrms[vi + 3] = nb.X; nrms[vi + 4] = nb.Y; nrms[vi + 5] = nb.Z;
                    nrms[vi + 6] = nc.X; nrms[vi + 7] = nc.Y; nrms[vi + 8] = nc.Z;
                }
                tmat[t] = mat;
                Obj[t] = isBackdrop ? -1 : instanceIndex;
                // The B-rep face (boundary representation: the CAD solid's own face) this triangle was tessellated
                // from, for outlines; -1 when the mesh does not record it.
                Face[t] = k / 3 < faces.Count ? faces[k / 3] : -1;
                if (tinst != null) tinst[t] = instanceIndex;
                if (hasUv)
                {
                    int ui = t * 6;
                    var ta = mesh.UVs[ia]; var tb = mesh.UVs[ib]; var tc = mesh.UVs[ic];
                    tuv![ui] = (float)ta.X; tuv[ui + 1] = (float)ta.Y; tuv[ui + 2] = (float)tb.X; tuv[ui + 3] = (float)tb.Y; tuv[ui + 4] = (float)tc.X; tuv[ui + 5] = (float)tc.Y;
                }
                if (uv2Src != null)
                {
                    int ui = t * 6;
                    var ta = uv2Src[ia]; var tb = uv2Src[ib]; var tc = uv2Src[ic];
                    tuv2![ui] = (float)ta.X; tuv2[ui + 1] = (float)ta.Y; tuv2[ui + 2] = (float)tb.X; tuv2[ui + 3] = (float)tb.Y; tuv2[ui + 4] = (float)tc.X; tuv2[ui + 5] = (float)tc.Y;
                }
                if (tcol != null)
                {
                    int ci = t * 12;
                    for (int q = 0; q < 3; q++)
                    {
                        var vcol = hasCol ? mesh.Colors[q == 0 ? ia : q == 1 ? ib : ic] : Imaging.ColorRgba.White;
                        tcol[ci + q * 4] = vcol.R; tcol[ci + q * 4 + 1] = vcol.G; tcol[ci + q * 4 + 2] = vcol.B; tcol[ci + q * 4 + 3] = vcol.A;
                    }
                }
                // The backdrop is one-sided: from outside the studio, rays pass through its walls.
                OneSided[t] = isBackdrop;
                Flags[t] = (byte)((isBackdrop ? FlagBackdrop : FlagInstance) | (alphaTested ? Bvh.FlagAlphaTested : 0));
                t++;
            }
            Count = t;
        }

        /// <summary>The backdrop as one-sided triangles; its coat (floor reflections) fades out over the cove.</summary>
        public void AddBackdrop(ShapeMesh backdrop, PhotoBoxEnvironment env, MaterialSet mats, Vec3d origin)
        {
            int backdropMat = mats.List.Count;
            var backdropBase = env.BackdropMaterial();
            mats.List.Add(MaterialData.From(backdropBase, isBackdrop: true));
            int backdropStart = Count;
            AddMesh(backdrop, Mat4d.Identity, origin, backdropMat, true);
            // The glossy coat (floor reflections) belongs on the floor and fades out over the cove, so back and side walls stay
            // matte instead of mirroring the soft boxes. Quantised into a few coat levels by how much the surface faces up.
            var coatLevels = new Dictionary<int, int>();
            for (int k = backdropStart; k < Count; k++)
            {
                // How much the triangle faces up (mean vertex normal Z), mapped to 9 coat levels: full coat at up ≥
                // 0.95, none at up ≤ 0.5.
                float up = (Nrms[9 * k + 2] + Nrms[9 * k + 5] + Nrms[9 * k + 8]) / 3f;
                int level = (int)MathF.Round(Math.Clamp((up - 0.5f) / 0.45f, 0f, 1f) * 8f);
                if (!coatLevels.TryGetValue(level, out var mi))
                {
                    var bm = backdropBase.Clone();
                    bm.ClearCoat *= level / 8f;
                    mi = mats.List.Count; mats.List.Add(MaterialData.From(bm, isBackdrop: true)); coatLevels[level] = mi;
                }
                Mat[k] = mi;
            }
        }

        /// <summary>BVH over the triangles and the attributes in its leaf order.</summary>
        public Part Finish()
        {
            int t = Count;
            var bvh = new Bvh(Verts, t, OneSided, Flags);
            var part = new Part { Bvh = bvh, Normals = new float[t * 9], TriMaterial = new int[t], TriObject = new int[t], TriFace = new int[t] };
            var oi = bvh.OriginalIndex;
            for (int i = 0; i < t; i++)
            {
                int orig = oi[i];
                Array.Copy(Nrms, orig * 9, part.Normals, i * 9, 9);
                part.TriMaterial[i] = Mat[orig];
                part.TriObject[i] = Obj[orig];
                part.TriFace[i] = Face[orig];
            }
            if (Col != null) { part.Colors = new float[t * 12]; for (int i = 0; i < t; i++) Array.Copy(Col, oi[i] * 12, part.Colors, i * 12, 12); }
            if (Inst != null) { part.TriInstance = new int[t]; for (int i = 0; i < t; i++) part.TriInstance[i] = Inst[oi[i]]; }
            if (Uv != null)
            {
                part.Uv = new float[t * 6];
                for (int i = 0; i < t; i++) Array.Copy(Uv, oi[i] * 6, part.Uv, i * 6, 6);
                if (Uv2 != null) { part.Uv2 = new float[t * 6]; for (int i = 0; i < t; i++) Array.Copy(Uv2, oi[i] * 6, part.Uv2, i * 6, 6); }
            }
            return part;
        }
    }

    /// <summary>Triangles in BVH leaf order with their attributes (a whole scene, or the model or the studio alone).</summary>
    internal sealed class Part
    {
        public Bvh Bvh = null!;
        public float[] Normals = null!;
        public int[] TriMaterial = null!;
        public int[] TriObject = null!, TriFace = null!;
        public int[]? TriInstance;
        public float[]? Uv, Uv2, Colors;
        public int Count => Bvh.TriangleCount;
    }

    /// <summary>The model's instances alone, prepared once and reused while they do not change (camera moves, studio turns).</summary>
    internal sealed class ModelPart
    {
        public Part Geometry = null!;
        public MaterialSet Materials = null!;
        public DecalSampler[][] Decals = null!;
        public Needs Needs;
    }

    /// <summary>The photo-box backdrop alone, with its own materials (indices local to the studio).</summary>
    internal sealed class StudioPart
    {
        public Part Geometry = null!;
        public List<MaterialData> Materials = null!;
    }

    private static int CountTriangles(RenderScene scene)
    {
        int total = 0;
        foreach (var inst in scene.Instances) if (inst?.Mesh != null) total += inst.Mesh.TriangleCount;
        return total;
    }

    private static DecalSampler[][] AddInstances(Flat flat, RenderScene scene, MaterialSet mats, Needs needs, Vec3d o, double scale)
    {
        var instanceDecals = new List<DecalSampler[]>();
        foreach (var inst in scene.Instances)
        {
            if (inst?.Mesh == null || inst.Mesh.IsEmpty) continue;
            var m = inst.Transform;
            if (Math.Abs(m.Determinant3x3) < 1e-18) continue;   // collapsed instance
            int index = instanceDecals.Count;
            instanceDecals.Add(needs.Decals ? FlattenDecals(inst, m, o, scale) : Array.Empty<DecalSampler>());
            flat.AddMesh(inst.Mesh, m, o, mats.Get(inst.Material), false, index, inst.Material != null && inst.Material.AlphaMode != AlphaMode.Opaque);
        }
        return instanceDecals.ToArray();
    }

    /// <summary>
    /// Prepares the whole scene in one go: model instances and backdrop into one BVH, then lights and camera.
    /// </summary>
    public static PreparedScene Build(RenderScene scene, RenderSettings settings, int width, int height)
    {
        var env = scene.Environment ?? PhotoBoxEnvironment.Create("Photo Booth");
        var lay = Layout.Of(scene);
        var backdrop = env.BuildBackdrop(lay.Bounds, lay.ViewDir);
        var needs = Needs.Of(scene);
        var mats = new MaterialSet();
        var flat = new Flat(backdrop.TriangleCount + CountTriangles(scene), needs);
        var decals = AddInstances(flat, scene, mats, needs, lay.Origin, lay.Scale);
        flat.AddBackdrop(backdrop, env, mats, lay.Origin);
        var part = flat.Finish();
        return Finish(part, mats, decals, needs, scene, env, lay, settings, width, height);
    }

    /// <summary>Prepares the model's instances on their own (see <see cref="Assemble"/>).</summary>
    internal static ModelPart BuildModel(RenderScene scene, Layout lay)
    {
        var needs = Needs.Of(scene);
        var mats = new MaterialSet();
        var flat = new Flat(CountTriangles(scene), needs);
        var decals = AddInstances(flat, scene, mats, needs, lay.Origin, lay.Scale);
        return new ModelPart { Geometry = flat.Finish(), Materials = mats, Decals = decals, Needs = needs };
    }

    /// <summary>Prepares the backdrop on its own, for the studio orientation of <paramref name="lay"/>.</summary>
    internal static StudioPart BuildStudio(PhotoBoxEnvironment env, Layout lay)
    {
        var backdrop = env.BuildBackdrop(lay.Bounds, lay.ViewDir);
        var mats = new MaterialSet();
        var flat = new Flat(backdrop.TriangleCount, default);
        flat.AddBackdrop(backdrop, env, mats, lay.Origin);
        return new StudioPart { Geometry = flat.Finish(), Materials = mats.List };
    }

    /// <summary>
    /// Joins a prepared model and studio into a render-ready scene: their BVHs under a common root (no rebuild), the model's
    /// triangle attributes followed by the studio's, the studio's materials after the model's; then lights and camera.
    /// </summary>
    internal static PreparedScene Assemble(ModelPart model, StudioPart studio, RenderScene scene, RenderSettings settings, Layout lay, int width, int height)
    {
        var env = scene.Environment ?? PhotoBoxEnvironment.Create("Photo Booth");
        var a = model.Geometry; var b = studio.Geometry;
        int na = a.Count, nb = b.Count, offset = model.Materials.List.Count;
        var part = new Part { Bvh = Bvh.Merge(a.Bvh, b.Bvh), Normals = new float[(na + nb) * 9], TriMaterial = new int[na + nb], TriObject = new int[na + nb], TriFace = new int[na + nb] };
        Array.Copy(a.TriObject, part.TriObject, na); Array.Copy(b.TriObject, 0, part.TriObject, na, nb);
        Array.Copy(a.TriFace, part.TriFace, na); Array.Copy(b.TriFace, 0, part.TriFace, na, nb);
        Array.Copy(a.Normals, part.Normals, na * 9);
        Array.Copy(b.Normals, 0, part.Normals, na * 9, nb * 9);
        Array.Copy(a.TriMaterial, part.TriMaterial, na);
        // The studio's material indices follow the model's.
        for (int i = 0; i < nb; i++) part.TriMaterial[na + i] = b.TriMaterial[i] + offset;
        // Backdrop triangles have no UVs (zeros), white vertex colours and no instance, as in a single build.
        if (a.TriInstance != null) { part.TriInstance = new int[na + nb]; Array.Copy(a.TriInstance, part.TriInstance, na); Array.Fill(part.TriInstance, -1, na, nb); }
        if (a.Uv != null) { part.Uv = new float[(na + nb) * 6]; Array.Copy(a.Uv, part.Uv, na * 6); }
        if (a.Uv2 != null) { part.Uv2 = new float[(na + nb) * 6]; Array.Copy(a.Uv2, part.Uv2, na * 6); }
        if (a.Colors != null) { part.Colors = new float[(na + nb) * 12]; Array.Copy(a.Colors, part.Colors, na * 12); Array.Fill(part.Colors, 1f, na * 12, nb * 12); }
        var mats = new MaterialSet();
        mats.List.AddRange(model.Materials.List);
        foreach (var (k, v) in model.Materials.Index) mats.Index[k] = v;
        mats.List.AddRange(studio.Materials);
        return Finish(part, mats, model.Decals, model.Needs, scene, env, lay, settings, width, height);
    }

    /// <summary>Surface detail, shadow transmittance, lights and camera for prepared triangles.</summary>
    private static PreparedScene Finish(Part part, MaterialSet mats, DecalSampler[][] instanceDecals, Needs needs, RenderScene scene,
        PhotoBoxEnvironment env, Layout lay, RenderSettings settings, int width, int height)
    {
        var cam = scene.Camera ?? new RenderCamera();
        var origin = lay.Origin;
        var o = origin;
        var ps = new PreparedScene { Origin = origin, SceneScale = (float)lay.Scale };
        // RayEps scales with the scene so the offset is small relative to the model at any size.
        ps.RayEps = (float)(3e-5 * lay.Scale);
        ps.Camera = CameraRig.Create(cam, origin, width, height);
        int t = part.Count;
        ps.TriangleCount = t;
        ps.Bvh = part.Bvh;
        var bvh = ps.Bvh;
        ps.Normals = part.Normals;
        ps.TriMaterial = part.TriMaterial;
        ps.TriObject = part.TriObject;
        ps.TriFace = part.TriFace;
        ps.Materials = mats.List.ToArray();

        if (needs.Decals || needs.Maps || needs.Colors || needs.Alpha)
        {
            var detail = new SurfaceDetail { Decals = instanceDecals, TriMaterial = ps.TriMaterial };
            if (part.Colors != null) detail.Colors = part.Colors;
            if (needs.Alpha)
            {
                detail.Alpha = new SurfaceDetail.AlphaInfo?[ps.Materials.Length];
                foreach (var (mat, idx) in mats.Index)
                    if (mat is PbrMaterial pm && pm.AlphaMode != AlphaMode.Opaque)
                        detail.Alpha[idx] = new SurfaceDetail.AlphaInfo(pm.AlphaMode, pm.AlphaCutoff, Math.Clamp(pm.BaseColor.A, 0f, 1f), pm.BaseColorTexture);
                // Alpha-tested and blended materials are cut out by the BVH itself through the coverage callback.
                bvh.Coverage = detail.Coverage;
            }
            if (part.TriInstance != null) detail.TriInstance = part.TriInstance;
            if (part.Uv != null)
            {
                detail.Uv = part.Uv;
                if (part.Uv2 != null) detail.Uv2 = part.Uv2;
                detail.Maps = new MaterialMaps?[ps.Materials.Length];
                foreach (var (mat, idx) in mats.Index) detail.Maps[idx] = MaterialMaps.From(mat as PbrMaterial, in ps.Materials[idx]);
            }
            ps.Detail = detail;
        }

        // The shadow transmittance table is only built when it matters: transparent shadows on and some see-through
        // material.
        if (settings.TransparentShadows && ps.Materials.Any(m => m.IsTransmissive && m.ShadowTransmittance != Vector3.Zero))
            ps.ShadowTransmittance = ps.Materials.Select(m => m.IsTransmissive ? m.ShadowTransmittance : Vector3.Zero).ToArray();

        // ---- lights
        var frame = env.GetStudioFrame(lay.Bounds, lay.ViewDir);
        var rectDefs = env.BuildLightRects(lay.Bounds, lay.ViewDir);
        var rects = new List<RectLight>();
        foreach (var r in rectDefs)
        {
            if (r.Radiance.X <= 0 && r.Radiance.Y <= 0 && r.Radiance.Z <= 0) continue;
            var c = r.Center - o;
            rects.Add(new RectLight(F(c), F(r.HalfU), F(r.HalfV), F(r.Normal), F(r.Radiance), r.Visible));
            if (rects.Count >= 12) break;
        }
        ps.Rects = rects.ToArray();
        ps.RectLuminance = ps.Rects.Select(r => Bsdf.Luminance(r.Radiance)).ToArray();
        ps.Env = new EnvLight(env, frame);

        BuildEmissiveSet(ps);
        ps.Punctual = PunctualLightData.Build(scene.Lights, origin);

        // Light index layout used by the integrator: soft boxes [0, Rects.Length), then the sky, then the emissive
        // set as one light, then each lamp.
        int n = ps.Rects.Length;
        if (!ps.Env.IsBlack) ps.EnvIndex = n++;
        if (ps.EmissiveProb != null) ps.EmissiveIndex = n++;
        if (ps.Punctual.Length > 0) { ps.PunctualStart = n; n += ps.Punctual.Length; }
        ps.NumLights = n;
        return ps;
    }

    /// <summary>Instance decals in the render frame: projector axes scaled so u, v ∈ [−1, 1] over the artwork.</summary>
    private static DecalSampler[] FlattenDecals(RenderInstance inst, Mat4d m, Vec3d origin, double sceneScale)
    {
        var list = new List<DecalSampler>();
        foreach (var d in inst.Decals)
        {
            if (d?.Image == null || !(d.Width > 0) || !(d.Height > 0)) continue;
            var (r, u, n) = d.Axes();
            var o = m.TransformPoint(d.Origin) - origin;
            var rw = m.TransformVector(r * (d.Width * 0.5));
            var uw = m.TransformVector(u * (d.Height * 0.5));
            var nw = m.TransformNormal(n).Normalized();
            double rl2 = rw.LengthSquared, ul2 = uw.LengthSquared;
            if (!(rl2 > 1e-24) || !(ul2 > 1e-24) || nw.IsZero()) continue;
            double depthScale = m.TransformVector(n).Length;
            float depth = (float)(Math.Max(0, d.Depth) * depthScale + 1e-4 * sceneScale);
            float front = (float)(Math.Max(0.002 * Math.Max(0, d.Depth), 1e-4 * sceneScale) + 0.01);
            var c = d.Color;
            // Dividing an axis by its squared length makes dot(p - o, axis) the decal coordinate directly: ±1 at the
            // edges.
            list.Add(new DecalSampler(F(o), F(rw / rl2), F(uw / ul2), F(nw), depth, front, d.Image,
                new Vector3(Math.Max(0, c.R), Math.Max(0, c.G), Math.Max(0, c.B)), Math.Clamp(d.Opacity, 0, 1),
                Math.Clamp(d.Roughness, 0, 1), Math.Clamp(d.Metallic, 0, 1), Math.Clamp(d.ClearCoat, 0, 1)));
        }
        return list.ToArray();
    }

    private static bool HasUv2(ShapeMesh mesh) => mesh.Positions.Count > 0 && mesh.UVs2.Count == mesh.Positions.Count;

    /// <summary>Some texture of the material is sampled with the second texture-coordinate set.</summary>
    private static bool UsesUvSet1(PbrMaterial? m) =>
        m != null && (m.BaseColorTexture?.UvSet == 1 || m.MetallicRoughnessTexture?.UvSet == 1 || m.NormalTexture?.UvSet == 1
                      || m.EmissiveTexture?.UvSet == 1 || m.OcclusionTexture?.UvSet == 1);

    private static bool IsFinite(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    private static Vector3 F(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

    /// <summary>
    /// Gathers emissive model triangles into one light: per-triangle selection probability proportional to luminance
    /// × area, its CDF, and the centre and radius of their bounds (used to rate the set in light selection).
    /// </summary>
    private static void BuildEmissiveSet(PreparedScene ps)
    {
        var tris = new List<int>();
        var power = new List<double>();
        double total = 0;
        var centre = Vector3.Zero;
        for (int i = 0; i < ps.TriangleCount; i++)
        {
            ref readonly var m = ref ps.Materials[ps.TriMaterial[i]];
            if (!m.Emissive || m.IsBackdrop) continue;
            float area = ps.TriangleArea(i);
            double pw = Bsdf.Luminance(m.Emission) * (double)area;
            if (!(pw > 0) || !double.IsFinite(pw)) continue;
            tris.Add(i); power.Add(pw); total += pw;
        }
        if (tris.Count == 0 || !(total > 0)) return;
        ps.EmissiveTris = tris.ToArray();
        ps.EmissiveCdf = new float[tris.Count];
        ps.EmissiveProb = new float[ps.TriangleCount];
        var bmin = new Vector3(float.MaxValue); var bmax = new Vector3(float.MinValue);
        double acc = 0;
        var v = ps.Bvh.Vertices;
        for (int k = 0; k < tris.Count; k++)
        {
            acc += power[k];
            ps.EmissiveCdf[k] = (float)(acc / total);
            ps.EmissiveProb[tris[k]] = (float)(power[k] / total);
            for (int j = 0; j < 3; j++)
            {
                var p = new Vector3(v[tris[k] * 9 + 3 * j], v[tris[k] * 9 + 3 * j + 1], v[tris[k] * 9 + 3 * j + 2]);
                bmin = Vector3.Min(bmin, p); bmax = Vector3.Max(bmax, p);
            }
        }
        // Exactly 1 at the end, so float rounding can never leave a random number past the last entry.
        ps.EmissiveCdf[^1] = 1f;
        ps.EmissivePower = (float)total;
        centre = (bmin + bmax) * 0.5f;
        ps.EmissiveCentre = centre;
        ps.EmissiveRadius = 0.5f * (bmax - bmin).Length();
    }
}

/// <summary>Camera in render space (single precision) with thin-lens and orthographic support.</summary>
internal readonly struct CameraRig
{
    public readonly Vector3 Pos, Fwd, Right, Up;
    public readonly float TanX, TanY, HalfW, HalfH, Aperture, Focus, InvW, InvH;
    public readonly bool Ortho;
    public readonly int Width, Height;

    private CameraRig(Vector3 pos, Vector3 fwd, Vector3 right, Vector3 up, float tanX, float tanY, float halfW, float halfH, float aperture, float focus, bool ortho, int w, int h)
    {
        Pos = pos; Fwd = fwd; Right = right; Up = up; TanX = tanX; TanY = tanY; HalfW = halfW; HalfH = halfH;
        Aperture = aperture; Focus = focus; Ortho = ortho; Width = w; Height = h; InvW = 1f / w; InvH = 1f / h;
    }

    public static CameraRig Create(RenderCamera cam, Vec3d origin, int w, int h)
    {
        var (r, u, f) = cam.Basis();
        double aspect = w / (double)h;
        // FovY is the vertical field of view in radians; TanX / TanY are the half-extents of the image plane at
        // distance 1.
        double fov = double.IsFinite(cam.FovY) ? Math.Clamp(cam.FovY, 0.01, 3.0) : 0.7;
        double tanY = Math.Tan(fov * 0.5);
        double halfH = Math.Max(1e-9, double.IsFinite(cam.OrthoHeight) ? cam.OrthoHeight : 100) * 0.5;
        var pos = cam.Position - origin;
        return new CameraRig(F(pos), F(f), F(r), F(u), (float)(tanY * aspect), (float)tanY, (float)(halfH * aspect), (float)halfH,
            (float)Math.Max(0, cam.ApertureRadius), (float)cam.EffectiveFocusDistance, cam.Orthographic, w, h);
    }

    private static Vector3 F(Vec3d v) => new((float)v.X, (float)v.Y, (float)v.Z);

    /// <summary>Ray through continuous pixel position (<paramref name="fx"/>, <paramref name="fy"/>) (row 0 = top) with a lens sample.</summary>
    public void GenerateRay(float fx, float fy, Vector2 lensU, out Vector3 o, out Vector3 d)
    {
        // Pixel position to [-1, 1] on both axes, with y flipped because row 0 is the top of the image.
        float sx = fx * InvW * 2f - 1f, sy = 1f - fy * InvH * 2f;
        if (Ortho)
        {
            o = Pos + Right * (sx * HalfW) + Up * (sy * HalfH);
            d = Fwd;
            return;
        }
        d = Vector3.Normalize(Fwd + Right * (sx * TanX) + Up * (sy * TanY));
        o = Pos;
        // Thin lens: the point where the pinhole ray meets the focal plane (Focus is measured along the view axis)
        // stays sharp; the origin moves to a random point on the aperture disk and the ray is aimed back at that
        // point, which blurs everything off the focal plane.
        if (Aperture > 0)
        {
            var fp = Pos + d * (Focus / MathF.Max(Vector3.Dot(d, Fwd), 1e-6f));
            var lens = Warp.ConcentricDisk(lensU) * Aperture;
            o = Pos + Right * lens.X + Up * lens.Y;
            d = Vector3.Normalize(fp - o);
        }
    }

    /// <summary>World size of one pixel at distance <paramref name="dist"/> from the camera.</summary>
    public float PixelFootprint(float dist) => Ortho ? 2f * HalfH * InvH : 2f * TanY * dist * InvH;
}
