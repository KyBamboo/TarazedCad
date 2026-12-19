using System.Numerics;
using TarazedCad.Imaging;
using TarazedCad.Materials;

namespace TarazedCad.Rendering;

/// <summary>
/// A <see cref="PreparedScene"/> laid out for the GPU kernel (PathTrace.comp): the same BVH, triangles, attributes,
/// materials, textures, lights and sampling tables the CPU traces, packed into the kernel's storage buffers — geometry
/// and BVH nodes as vec4s, per-triangle attribute floats, scene floats, scene ints and RGBA8 texels — plus the uniform
/// values that locate each table inside them. Pure CPU work; <see cref="GpuTracer"/> uploads it.
/// <para>
/// Traversal reads whole 16-byte vectors (one load instruction each) instead of scattered floats: a triangle is three
/// vec4s, its vertices with the flags, material and nothing in the w components, so the intersection and its
/// culling and alpha tests touch nothing else; a node is <see cref="NodeVec4s"/> vec4s, the CPU's SoA bounds
/// (min X of children 0–3, of 4–7, max X …, then Y and Z) and the eight child links, so four child slabs are one
/// vector operation. Lanes beyond a node's child count get an inverted box at ±3·10³⁸ that no ray enters, so the
/// kernel needs no count.
/// </para>
/// </summary>
internal sealed class GpuScene
{
    public const int MatF = 28, MatI = 8, RectF = 24, PuncF = 16, DecalF = 24, TexI = 8;
    /// <summary>vec4s per BVH node: 12 of bounds, 2 of child links.</summary>
    public const int NodeVec4s = 14;
    private const float EmptyLane = 3e38f;

    /// <summary>Triangles (3 vec4 each: v0 + flags, v1 + material, v2) then vertex normals (3 vec4 each), as floats.</summary>
    public float[] Geo = Array.Empty<float>();
    /// <summary>BVH nodes, <see cref="NodeVec4s"/> vec4 each, as floats.</summary>
    public float[] Nodes = Array.Empty<float>();
    public float[] Attr = Array.Empty<float>();
    public readonly List<float> SceneF = new();
    public readonly List<int> SceneI = new();
    /// <summary>RGBA8 texels in total (as many uints), and each distinct pixel array with its first texel: uploaded straight from the textures.</summary>
    public long TexelCount;
    public readonly List<(byte[] Rgba, int Bytes, int Start)> TexelSources = new();
    /// <summary>Integer uniforms (offsets, counts, flags) by name.</summary>
    public readonly Dictionary<string, int> Ints = new(StringComparer.Ordinal);
    /// <summary>Float uniforms by name.</summary>
    public readonly Dictionary<string, float> Floats = new(StringComparer.Ordinal);
    /// <summary>vec3 uniforms by name.</summary>
    public readonly Dictionary<string, Vector3> Vec3s = new(StringComparer.Ordinal);

    /// <summary>Largest of the six scene buffers in bytes.</summary>
    public long LargestBufferBytes => new[] { (long)Geo.Length, Nodes.Length, Attr.Length, SceneF.Count, SceneI.Count, TexelCount }.Max() * 4;

    private int OffF(float[] data) { int o = SceneF.Count; SceneF.AddRange(data); return o; }
    private int OffI(int[] data) { int o = SceneI.Count; SceneI.AddRange(data); return o; }
    private static void Put(List<float> l, Vector3 v) { l.Add(v.X); l.Add(v.Y); l.Add(v.Z); }

    public static GpuScene Build(PreparedScene ps, RenderSettings st, bool shadowCatcher)
    {
        var g = new GpuScene();
        g.Pack(ps, st, shadowCatcher);
        return g;
    }

    private void Pack(PreparedScene ps, RenderSettings st, bool shadowCatcher)
    {
        int t = ps.TriangleCount;
        var bvh = ps.Bvh;
        var detail = ps.Detail;

        // ---- geometry: leaf-ordered triangles (vertices with flags and material in w) then vertex normals
        Geo = new float[Math.Max(4, 24 * t)];
        var verts = bvh.Vertices; var normals = ps.Normals;
        for (int i = 0; i < t; i++)
        {
            int o = 12 * i, n = 12 * (t + i), v = 9 * i;
            for (int k = 0; k < 3; k++)
            {
                Geo[o + 4 * k] = verts[v + 3 * k]; Geo[o + 4 * k + 1] = verts[v + 3 * k + 1]; Geo[o + 4 * k + 2] = verts[v + 3 * k + 2];
                Geo[n + 4 * k] = normals[v + 3 * k]; Geo[n + 4 * k + 1] = normals[v + 3 * k + 1]; Geo[n + 4 * k + 2] = normals[v + 3 * k + 2];
            }
            Geo[o + 3] = BitConverter.Int32BitsToSingle(bvh.FlagsOf(i) | (bvh.IsOneSided(i) ? 8 : 0));
            Geo[o + 7] = BitConverter.Int32BitsToSingle(i < ps.TriMaterial.Length ? ps.TriMaterial[i] : 0);
        }
        Ints["uNrmOff"] = 3 * t;

        // ---- per-triangle attributes (texture coordinates, vertex colours)
        var attr = new List<float>();
        int AddAttr(float[]? a) { if (a == null) return -1; int o = attr.Count; attr.AddRange(a); return o; }
        Ints["uUvOff"] = AddAttr(detail?.Uv);
        Ints["uUv2Off"] = AddAttr(detail?.Uv2);
        Ints["uColOff"] = AddAttr(detail?.Colors);
        if (attr.Count == 0) attr.Add(0);
        Attr = attr.ToArray();

        // ---- BVH nodes (8-wide, the CPU's tree; an empty scene gets one root without children)
        var (bounds, children, childCount, nodeCount) = bvh.Nodes;
        Nodes = new float[Math.Max(1, nodeCount) * NodeVec4s * 4];
        if (nodeCount == 0) for (int f = 0; f < 48; f++) Nodes[f] = (f / 8) % 2 == 0 ? EmptyLane : -EmptyLane;
        for (int nd = 0; nd < nodeCount; nd++)
        {
            int o = nd * NodeVec4s * 4, kc = childCount[nd];
            for (int f = 0; f < 48; f++) Nodes[o + f] = f % 8 < kc ? bounds[48 * nd + f] : (f / 8) % 2 == 0 ? EmptyLane : -EmptyLane;
            for (int j = 0; j < 8; j++) Nodes[o + 48 + j] = BitConverter.Int32BitsToSingle(j < kc ? children[8 * nd + j] : 0);
        }

        // ---- per-triangle ints
        Ints["uTriMat"] = OffI(ps.TriMaterial.Length > 0 ? ps.TriMaterial : new int[1]);
        Ints["uTriInst"] = detail?.TriInstance is { } ti ? OffI(ti) : -1;

        // ---- textures (each distinct ImageTexture once; texel arrays shared between views of the same pixels)
        var texIds = new Dictionary<ImageTexture, int>(ReferenceEqualityComparer.Instance);
        var texList = new List<ImageTexture>();
        int Tex(ImageTexture? tex)
        {
            if (tex == null) return -1;
            if (!texIds.TryGetValue(tex, out var id)) { id = texList.Count; texIds[tex] = id; texList.Add(tex); }
            return id;
        }

        // ---- materials
        var mats = ps.Materials;
        var matF = new float[Math.Max(1, mats.Length) * MatF];
        var matI = new int[Math.Max(1, mats.Length) * MatI];
        Array.Fill(matI, -1);
        bool anyMaps = false;
        for (int k = 0; k < mats.Length; k++)
        {
            ref readonly var m = ref mats[k];
            int o = k * MatF;
            matF[o] = m.Base.X; matF[o + 1] = m.Base.Y; matF[o + 2] = m.Base.Z; matF[o + 3] = m.Metallic;
            matF[o + 4] = m.Roughness; matF[o + 5] = m.Alpha; matF[o + 6] = m.Transmission; matF[o + 7] = m.Ior;
            matF[o + 8] = m.ClearCoat; matF[o + 9] = m.ClearCoatAlpha;
            matF[o + 10] = m.Emission.X; matF[o + 11] = m.Emission.Y; matF[o + 12] = m.Emission.Z; matF[o + 13] = m.Emissive ? 1 : 0;
            matF[o + 14] = m.RefractionTint.X; matF[o + 15] = m.RefractionTint.Y; matF[o + 16] = m.RefractionTint.Z;
            matF[o + 17] = m.ShadowTransmittance.X; matF[o + 18] = m.ShadowTransmittance.Y; matF[o + 19] = m.ShadowTransmittance.Z;
            matF[o + 20] = m.IsBackdrop ? 1 : 0; matF[o + 21] = m.Occlusion;
            matF[o + 22] = 1; matF[o + 23] = 1;
            int io = k * MatI;
            matI[io + 6] = 0;
            if (detail != null && k < detail.Maps.Length && detail.Maps[k] is { } maps && detail.Uv != null)
            {
                anyMaps = true;
                matI[io] = Tex(maps.BaseColor); matI[io + 1] = Tex(maps.MetallicRoughness); matI[io + 2] = Tex(maps.Normal);
                matI[io + 3] = Tex(maps.Emissive); matI[io + 4] = Tex(maps.Occlusion); matI[io + 6] = 1;
                matF[o + 22] = maps.NormalScale; matF[o + 23] = maps.OcclusionStrength;
                // The kernel multiplies maps by the prepared material's own values; MaterialMaps holds the same numbers.
                if (maps.BaseFactor != m.Base || maps.EmissionFactor != m.Emission || maps.RoughnessFactor != m.Roughness || maps.MetallicFactor != m.Metallic)
                    throw new GpuException("texture factors differ from the material (internal)");
            }
            if (detail != null && k < detail.Alpha.Length && detail.Alpha[k] is { } ai)
            {
                matF[o + 24] = ai.Mode == AlphaMode.Mask ? 1 : 2; matF[o + 25] = ai.Cutoff; matF[o + 26] = ai.Factor;
                matI[io + 5] = Tex(ai.Texture);
            }
        }
        Ints["uMatF"] = OffF(matF);
        Ints["uMatI"] = OffI(matI);
        Ints["uHasMaps"] = anyMaps ? 1 : 0;
        Ints["uHasAlpha"] = bvh.Coverage != null && detail != null ? 1 : 0;

        // ---- decals
        int decalCount = 0;
        var decalF = new List<float>(); var decalI = new List<int>(); var instRanges = new List<int>();
        if (detail?.TriInstance != null)
        {
            foreach (var list in detail.Decals)
            {
                instRanges.Add(decalCount); instRanges.Add(list.Length);
                foreach (var d in list)
                {
                    Put(decalF, d.Origin); Put(decalF, d.RightScaled); Put(decalF, d.UpScaled); Put(decalF, d.Normal);
                    decalF.Add(d.Depth); decalF.Add(d.Front); Put(decalF, d.Color); decalF.Add(d.Opacity); decalF.Add(d.Roughness);
                    decalF.Add(d.Metallic); decalF.Add(d.ClearCoat);
                    while (decalF.Count % DecalF != 0) decalF.Add(0);
                    decalI.Add(Tex(d.Image));
                    decalCount++;
                }
            }
        }
        Ints["uHasDecals"] = detail?.TriInstance != null ? 1 : 0;
        Ints["uNumInst"] = instRanges.Count / 2;
        Ints["uDecalF"] = OffF(decalF.Count > 0 ? decalF.ToArray() : new float[1]);
        Ints["uDecalI"] = OffI(decalI.Count > 0 ? decalI.ToArray() : new int[1]);
        Ints["uInstDecal"] = OffI(instRanges.Count > 0 ? instRanges.ToArray() : new int[2]);

        // ---- texture table and texels
        var texI = new int[Math.Max(1, texList.Count) * TexI];
        var texF = new float[Math.Max(1, texList.Count) * 6];
        var texelStart = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
        var pixels = new List<ImageTexture>();
        long texelCount = 0;
        for (int k = 0; k < texList.Count; k++)
        {
            var tex = texList[k];
            if (!texelStart.TryGetValue(tex.Rgba, out var start))
            {
                if (texelCount + (long)tex.Width * tex.Height > int.MaxValue) throw new GpuException("textures exceed 2³¹ texels");
                start = (int)texelCount;
                texelStart[tex.Rgba] = start;
                pixels.Add(tex);
                texelCount += (long)tex.Width * tex.Height;
            }
            int o = k * TexI;
            texI[o] = start; texI[o + 1] = tex.Width; texI[o + 2] = tex.Height; texI[o + 3] = tex.Srgb ? 1 : 0;
            texI[o + 4] = (int)tex.WrapU; texI[o + 5] = (int)tex.WrapV; texI[o + 6] = tex.UvSet; texI[o + 7] = tex.HasUvTransform ? 1 : 0;
            var mt = tex.UvTransform;
            texF[k * 6] = mt.M11; texF[k * 6 + 1] = mt.M12; texF[k * 6 + 2] = mt.M21; texF[k * 6 + 3] = mt.M22; texF[k * 6 + 4] = mt.M31; texF[k * 6 + 5] = mt.M32;
        }
        // RGBA8 texels as stored (byte order R, G, B, A = a little-endian uint), uploaded without a staging copy.
        TexelCount = Math.Max(1, texelCount);
        foreach (var tex in pixels) TexelSources.Add((tex.Rgba, tex.Width * tex.Height * 4, texelStart[tex.Rgba]));
        Ints["uTexI"] = OffI(texI);
        Ints["uTexF"] = OffF(texF);
        var srgb = new float[256]; var unit = new float[256];
        for (int i = 0; i < 256; i++) { srgb[i] = ColorRgba.SrgbToLinear(i / 255f); unit[i] = i / 255f; }
        Ints["uSrgbLut"] = OffF(srgb);
        Ints["uUnitLut"] = OffF(unit);

        // ---- GGX directional albedo
        var (ggxTable, ggxAvg) = GgxAlbedo.Tables;
        Ints["uGgxT"] = OffF(ggxTable);
        Ints["uGgxA"] = OffF(ggxAvg);

        // ---- soft boxes
        var rects = new List<float>();
        for (int k = 0; k < ps.Rects.Length; k++)
        {
            ref readonly var r = ref ps.Rects[k];
            Put(rects, r.Corner); Put(rects, r.Ex); Put(rects, r.Ey); Put(rects, r.N); Put(rects, r.Center); Put(rects, r.Radiance);
            rects.Add(r.Area); rects.Add(r.ExLen); rects.Add(r.EyLen); rects.Add(r.Visible ? 1 : 0); rects.Add(ps.RectLuminance[k]);
            while (rects.Count % RectF != 0) rects.Add(0);
        }
        Ints["uRect"] = OffF(rects.Count > 0 ? rects.ToArray() : new float[1]);
        Ints["uNumRects"] = ps.Rects.Length;

        // ---- sky
        var env = ps.Env.Parts;
        var (nu, nv, func, cdf, marg) = env.Distribution.Tables;
        var head = new List<float>();
        Put(head, env.Top); Put(head, env.Horizon); Put(head, env.Bottom); Put(head, env.GlowColor); Put(head, env.GlowDir);
        head.Add(env.GlowPower); head.Add(env.HasGlow ? 1 : 0); head.Add(ps.Env.UpperMeanLuminance); head.Add(env.Distribution.Integral); head.Add(0);
        Ints["uEnv"] = OffF(head.ToArray());
        Ints["uEnvFunc"] = OffF(func);
        Ints["uEnvCdf"] = OffF(cdf);
        Ints["uEnvMarg"] = OffF(marg);
        Ints["uEnvNu"] = nu; Ints["uEnvNv"] = nv;

        // ---- emissive meshes
        Ints["uEmProb"] = OffF(ps.EmissiveProb ?? new float[1]);
        Ints["uEmCdf"] = OffF(ps.EmissiveCdf.Length > 0 ? ps.EmissiveCdf : new float[1]);
        Ints["uEmTris"] = OffI(ps.EmissiveTris.Length > 0 ? ps.EmissiveTris : new int[1]);
        Ints["uNumEmTris"] = ps.EmissiveProb != null ? ps.EmissiveTris.Length : 0;
        Vec3s["uEmCentre"] = ps.EmissiveCentre;
        Floats["uEmRadius"] = ps.EmissiveRadius; Floats["uEmPower"] = ps.EmissivePower;

        // ---- scene lamps
        var punc = new List<float>();
        foreach (var l in ps.Punctual)
        {
            punc.Add((int)l.Type); Put(punc, l.Position); Put(punc, l.Direction); Put(punc, l.Intensity);
            punc.Add(l.Luminance); punc.Add(l.InvRange); punc.Add(l.CosOuter); punc.Add(l.CosInner); punc.Add(l.InvConeWidth); punc.Add(l.Radius);
        }
        Ints["uPunc"] = OffF(punc.Count > 0 ? punc.ToArray() : new float[1]);
        Ints["uNumPunc"] = ps.Punctual.Length;
        Ints["uNumLights"] = ps.NumLights; Ints["uEnvIndex"] = ps.EnvIndex; Ints["uEmIndex"] = ps.EmissiveIndex; Ints["uPuncStart"] = ps.PunctualStart;

        // ---- integrator settings (PathIntegrator's constructor)
        float rf = Math.Clamp(st.IndirectRoughnessFloor, 0f, 1f);
        Floats["uRayEps"] = ps.RayEps;
        Floats["uClamp"] = st.ClampIndirect > 0 ? (float)st.ClampIndirect : float.MaxValue;
        Floats["uAlphaFloor"] = rf * rf;
        Floats["uEnvWeight"] = MathF.PI * ps.Env.UpperMeanLuminance;
        Ints["uMaxDiffuse"] = Math.Max(0, st.MaxBounces);
        Ints["uTransparentBg"] = st.TransparentBackground ? 1 : 0;
        Ints["uCatcher"] = shadowCatcher && st.TransparentBackground ? 1 : 0;
        Ints["uTransparentShadows"] = st.TransparentShadows ? 1 : 0;
        Ints["uUseShadowTr"] = ps.ShadowTransmittance != null ? 1 : 0;
    }

    /// <summary>Sets the camera uniforms of <paramref name="cam"/> (a sequence frame may move only the camera).</summary>
    public void SetCamera(in CameraRig cam)
    {
        Vec3s["uCamPos"] = cam.Pos; Vec3s["uCamFwd"] = cam.Fwd; Vec3s["uCamRight"] = cam.Right; Vec3s["uCamUp"] = cam.Up;
        Floats["uTanX"] = cam.TanX; Floats["uTanY"] = cam.TanY; Floats["uHalfW"] = cam.HalfW; Floats["uHalfH"] = cam.HalfH;
        Floats["uAperture"] = cam.Aperture; Floats["uFocus"] = cam.Focus; Floats["uInvW"] = cam.InvW; Floats["uInvH"] = cam.InvH;
        Ints["uOrtho"] = cam.Ortho ? 1 : 0;
    }
}
