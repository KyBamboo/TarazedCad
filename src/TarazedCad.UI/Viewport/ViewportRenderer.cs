using TarazedCad.Core.Data;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>
/// Viewport display style (the navigation bar's display menu): shaded with visible edges, shaded, wireframe, or
/// shaded with the hidden edges shown faint as well.
/// </summary>
public enum DisplayMode { ShadedWithEdges, Shaded, Wireframe, HiddenEdges }

/// <summary>What the renderer draws for one body.</summary>
public sealed class BodyDraw
{
    public required string Key { get; init; }
    public required ShapeMesh Mesh { get; init; }
    /// <summary>Body-local → world transform (component placement, previewed joint drives, explode offsets).</summary>
    public required Mat4d World { get; init; }
    public required PbrMaterial Material { get; init; }
    public float Opacity { get; init; } = 1;
    public bool Selected { get; init; }
    public bool Hover { get; init; }
    /// <summary>Selected faces and edges: indices into the body mesh's Faces and Edges lists.</summary>
    public HashSet<int> SelectedFaces { get; init; } = new();
    public HashSet<int> SelectedEdges { get; init; } = new();
    /// <summary>Pre-selected (hovered) face and edge, −1 for none.</summary>
    public int HoverFace { get; init; } = -1;
    public int HoverEdge { get; init; } = -1;
    /// <summary>False for bodies made unselectable in the browser: drawn, but left out of the ID buffer.</summary>
    public bool Pickable { get; init; } = true;
    /// <summary>
    /// Set while a feature dialog is open on a feature that changes this body: the body as it was before that feature.
    /// <see cref="Mesh"/> (the preview of the result) is still what is drawn, but picking is done on this mesh and the
    /// selected and hovered faces and edges are indices into it — the dialog's inputs are parts of the body before the
    /// feature, and most of them (a rounded edge, a face a shell removed) are no longer there in the preview.
    /// </summary>
    public ShapeMesh? InputMesh { get; init; }
    /// <summary>The mesh picks and highlights refer to: <see cref="InputMesh"/> when set, else <see cref="Mesh"/>.</summary>
    public ShapeMesh PickMesh => InputMesh ?? Mesh;
    /// <summary>Key of <see cref="PickMesh"/> in the renderer's table of uploaded meshes (apart from the drawn mesh's).</summary>
    public string PickKey => InputMesh != null ? Key + "\u0001input" : Key;
    /// <summary>Decals on this body (body-local coordinates).</summary>
    public IReadOnlyList<Rendering.RenderDecal> Decals { get; init; } = Array.Empty<Rendering.RenderDecal>();
    /// <summary>
    /// Faces painted on their own (Core's FaceAppearance): each paint's material and the faces (indices into
    /// <see cref="Mesh"/>'s Faces) it is on. They are drawn again over the body with that material.
    /// </summary>
    public IReadOnlyList<(PbrMaterial Material, int[] Faces)> FacePaint { get; init; } = Array.Empty<(PbrMaterial, int[])>();
}

/// <summary>Plane/axis glyphs (origin and construction geometry).</summary>
public sealed record GuideDraw(string Key, SelKind Kind, Frame3d Frame, double Size, Col Color, bool IsAxis, bool Selected, bool Hover);

/// <summary>A set of world-space polylines drawn by <see cref="ViewportRenderer.Overlays"/>.</summary>
public sealed record OverlayLines(IReadOnlyList<IReadOnlyList<Vec3d>> Lines, Col Color, float Width = 1.5f);

/// <summary>Decoded pick id from the ID buffer.</summary>
/// <remarks>
/// <c>Kind</c> is one of the constants below; <c>Body</c> indexes the bodies drawn into the ID buffer and
/// <c>Element</c> is the face, edge or guide index.
/// </remarks>
public readonly record struct PickResult(int Kind, int Body, int Element)
{
    public const int None = 0, Face = 1, Edge = 2, Guide = 3;
    public bool IsNone => Kind == None;
}

/// <summary>
/// OpenGL viewport renderer: studio-lit bodies (metal/roughness approximation of the path tracer
/// materials), crisp B-rep edges, selection/pre-selection highlighting, ground grid, guides, and an
/// integer ID buffer for exact face/edge picking (Blender's selection buffer).
/// </summary>
/// <remarks>
/// B-rep (boundary representation: a solid described by its faces, edges and vertices) edges are the model's true
/// edges, not the triangle edges of its tessellation. <see cref="Render"/> draws into a 4× multisampled offscreen
/// target, in this order: background gradient; opaque bodies, each followed by its face highlights; section caps;
/// decals; the grid, when see-through bodies are present (they do not write depth); see-through bodies, sorted back to
/// front; edges (not in Shaded mode; in HiddenEdges mode a faint pass of all edges first); overlay lines (cosmetic threads); edge highlights; the grid, if not drawn
/// earlier; plane and axis guides. The samples are then resolved into <see cref="ColorTexture"/>, which the viewport
/// draws as an image in the 2D UI. The ID buffer used for picking is a separate single-sample target, rendered only
/// when a pick needs it (<see cref="Pick"/>).
/// </remarks>
public sealed class ViewportRenderer : IDisposable
{
    private readonly IGpu _gpu;
    private int _bodyProg, _lineProg, _flatProg, _pickProg;
    /// <summary>
    /// GPU copies of the body meshes by body key: triangles grouped by face, edge lines, and each face's and edge's
    /// index range (for highlight draws). Re-uploaded when the body's ShapeMesh instance changes.
    /// </summary>
    private readonly Dictionary<string, (ShapeMesh Source, GpuMesh Tris, GpuMesh Edges, (int First, int Count)[] FaceRanges, (int First, int Count)[] EdgeRanges)> _meshes = new();
    private GpuMesh? _grid, _guides;
    private RenderTarget? _color, _pick;
    /// <summary>The ID buffer matches the last colour render; every render and every evaluation clear it.</summary>
    private bool _pickValid;
    /// <summary>
    /// Body keys and guides in ID-buffer order: the Body and (for guides) Element numbers of a pick id.
    /// </summary>
    private readonly List<string> _pickBodies = new();
    private readonly List<GuideDraw> _pickGuides = new();
    private readonly Dictionary<ImageTexture, (int Tex, int LastFrame)> _textures = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Rendering.RenderDecal, (ShapeMesh Source, GpuMesh Mesh, int LastFrame)> _decals = new(ReferenceEqualityComparer.Instance);
    /// <summary>Render counter for cache pruning (see <c>PruneTextures</c>).</summary>
    private int _frame;
    /// <summary>Section analysis: the cutting plane (normal towards the removed side) and whether to draw caps.</summary>
    public (Plane3d Plane, bool Caps)? Section { get; set; }
    /// <summary>Section caps per body: the mesh, its placement and the plane they were cut for.</summary>
    private readonly Dictionary<string, (ShapeMesh Source, Mat4d World, Plane3d Plane, GpuMesh? Mesh, int LastFrame)> _caps = new();

    /// <summary>Body vertex layout: position, normal, face id, uv, colour, uv (second set).</summary>
    private static readonly int[] Layout = { 3, 3, 1, 2, 4, 2 };
    /// <summary>Floats per body vertex (the sum of <see cref="Layout"/>).</summary>
    private const int Stride = 15;
    /// <summary>Back-to-front index buffers of transparent bodies, re-sorted when the view changes.</summary>
    private readonly Dictionary<string, (ShapeMesh Source, GpuMesh Mesh, float[] Centroids, uint[] Indices, Vec3d Eye, int LastFrame)> _sorted = new();

    public ViewportRenderer(IGpu gpu)
    {
        _gpu = gpu;
        _bodyProg = gpu.CreateProgram(BodyVs, BodyFs, "body");
        _lineProg = gpu.CreateProgram(LineVs, LineFs, "line");
        _flatProg = gpu.CreateProgram(FlatVs, FlatFs, "flat");
        _pickProg = gpu.CreateProgram(PickVs, PickFs, "pick");
    }

    public int ColorTexture => _color?.ColorTex ?? 0;

    /// <summary>World-space polylines drawn over the model with depth testing (cosmetic thread indications).</summary>
    public IReadOnlyList<OverlayLines> Overlays { get; set; } = Array.Empty<OverlayLines>();
    private IReadOnlyList<OverlayLines>? _overlaySource;
    private readonly List<(GpuMesh Mesh, Col Color, float Width)> _overlayMeshes = new();
    public DisplayMode Mode { get; set; } = DisplayMode.ShadedWithEdges;
    public bool ShowGrid { get; set; } = true;
    public Frame3d GridFrame { get; set; } = Frame3d.XY;
    public Col Background0 { get; set; } = Col.Hex("#C9D4DF");
    public Col Background1 { get; set; } = Col.Hex("#F7F8FA");

    // ---------------- mesh cache ----------------

    /// <summary>
    /// The cached GPU meshes of a body, uploaded first when the key is new or its mesh instance changed.
    /// </summary>
    private (ShapeMesh Source, GpuMesh Tris, GpuMesh Edges, (int First, int Count)[] FaceRanges, (int First, int Count)[] EdgeRanges) Upload(string key, ShapeMesh mesh)
    {
        if (_meshes.TryGetValue(key, out var e) && ReferenceEquals(e.Source, mesh)) return e;
        if (_meshes.TryGetValue(key, out var old)) { _gpu.DeleteMesh(old.Tris); _gpu.DeleteMesh(old.Edges); }
        // Triangles grouped by face so each face is a contiguous index range (for highlight draws).
        int nf = Math.Max(1, mesh.Faces.Count);
        // byFace[f] lists the triangles of face f; the extra last list collects triangles without a valid face (face
        // id −1: drawn, but never highlighted or picked).
        var byFace = new List<int>[nf + 1];
        for (int i = 0; i <= nf; i++) byFace[i] = new List<int>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            var f = mesh.TriangleFace.Count > t ? mesh.TriangleFace[t] : -1;
            byFace[f >= 0 && f < nf ? f : nf].Add(t);
        }
        // Vertices: pos(3) normal(3) faceId(1) uv(2) colour(4) uv2(2). Vertices are per-face already in ShapeMesh,
        // but a vertex may be referenced by triangles of different faces in foreign meshes, so expand per
        // triangle-corner where needed.
        bool hasUv = mesh.UVs.Count == mesh.Positions.Count;
        bool hasCol = mesh.Colors.Count == mesh.Positions.Count;
        bool hasUv2 = mesh.UVs2.Count == mesh.Positions.Count;
        var verts = new List<float>(mesh.VertexCount * Stride);
        var indices = new List<uint>(mesh.Indices.Count);
        // (mesh vertex, face) → GPU vertex: each vertex is copied once per face that uses it.
        var remap = new Dictionary<(int Vertex, int Face), uint>();
        var ranges = new (int First, int Count)[nf];
        for (int f = 0; f <= nf; f++)
        {
            int first = indices.Count;
            foreach (var t in byFace[f])
                for (int k = 0; k < 3; k++)
                {
                    var vi = mesh.Indices[3 * t + k];
                    if (!remap.TryGetValue((vi, f), out var ni))
                    {
                        ni = (uint)(verts.Count / Stride);
                        var p = mesh.Positions[vi]; var n = mesh.Normals.Count > vi ? mesh.Normals[vi] : Vec3d.UnitZ;
                        verts.Add((float)p.X); verts.Add((float)p.Y); verts.Add((float)p.Z);
                        verts.Add((float)n.X); verts.Add((float)n.Y); verts.Add((float)n.Z);
                        verts.Add(f == nf ? -1 : f);
                        var uv = hasUv ? mesh.UVs[vi] : default;
                        verts.Add((float)uv.X); verts.Add((float)uv.Y);
                        var vc = hasCol ? mesh.Colors[vi] : ColorRgba.White;
                        verts.Add(vc.R); verts.Add(vc.G); verts.Add(vc.B); verts.Add(vc.A);
                        var uv2 = hasUv2 ? mesh.UVs2[vi] : uv;
                        verts.Add((float)uv2.X); verts.Add((float)uv2.Y);
                        remap[(vi, f)] = ni;
                    }
                    indices.Add(ni);
                }
            if (f < nf) ranges[f] = (first, indices.Count - first);
        }
        var tris = _gpu.CreateMesh(verts.ToArray(), Layout, indices.ToArray());
        // Edges as line segments: pos(3) edgeId(1).
        var ev = new List<float>(); var ei = new List<uint>();
        var eranges = new (int First, int Count)[mesh.Edges.Count];
        for (int e2 = 0; e2 < mesh.Edges.Count; e2++)
        {
            var edge = mesh.Edges[e2];
            int first = ei.Count;
            if (!edge.IsSeam && edge.Points.Count >= 2)
            {
                uint baseIdx = (uint)(ev.Count / 4);
                foreach (var p in edge.Points) { ev.Add((float)p.X); ev.Add((float)p.Y); ev.Add((float)p.Z); ev.Add(e2); }
                for (int i = 0; i + 1 < edge.Points.Count; i++) { ei.Add(baseIdx + (uint)i); ei.Add(baseIdx + (uint)i + 1); }
            }
            eranges[e2] = (first, ei.Count - first);
        }
        // A body without drawable edges still gets a valid buffer (one dummy vertex with id −1).
        if (ev.Count == 0) { ev.AddRange(new float[] { 0, 0, 0, -1 }); }
        var edges = _gpu.CreateMesh(ev.ToArray(), new[] { 3, 1 }, ei.ToArray());
        var entry = (mesh, tris, edges, ranges, eranges);
        _meshes[key] = entry;
        return entry;
    }

    /// <summary>Frees GPU meshes of bodies no longer present.</summary>
    public void Prune(IEnumerable<string> liveKeys)
    {
        var live = liveKeys.ToHashSet();
        foreach (var k in _meshes.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _gpu.DeleteMesh(_meshes[k].Tris); _gpu.DeleteMesh(_meshes[k].Edges);
            _meshes.Remove(k);
        }
    }

    // ---------------- render ----------------

    private void EnsureTargets(int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        if (_color == null || _color.Width != w || _color.Height != h)
        {
            if (_color != null) _gpu.DeleteTarget(_color);
            if (_pick != null) _gpu.DeleteTarget(_pick);
            // Colour: 4× MSAA for smooth edges. ID buffer: single-sample, since averaging samples would blend ids into
            // meaningless numbers.
            _color = _gpu.CreateTarget(w, h, 4);
            _pick = _gpu.CreateTarget(w, h, 0);
            _pickValid = false;
        }
    }

    public void InvalidatePick() => _pickValid = false;

    /// <summary>Renders the colour pass into the offscreen target (pixel size w×h).</summary>
    public void Render(ViewCamera cam, int w, int h, IReadOnlyList<BodyDraw> bodies, IReadOnlyList<GuideDraw> guides, Theme theme)
    {
        EnsureTargets(w, h);
        var gpu = _gpu;
        gpu.BindTarget(_color);
        gpu.Clear(0, 0, 0, 0);
        var vp = cam.ViewProjection;

        // Background gradient (full-screen quad drawn with the flat shader in NDC).
        DrawBackground(theme);

        gpu.SetDepthTest(true); gpu.SetDepthWrite(true); gpu.SetBlend(false); gpu.SetCull(false);

        // Bodies (opaque first, transparent later).
        bool showFaces = Mode != DisplayMode.Wireframe;
        gpu.UseProgram(_bodyProg);
        gpu.SetVec3(_bodyProg, "uEye", cam.Eye);
        // Key and fill lights fixed to the camera (key above-right, fill from the left), so every view is lit alike.
        gpu.SetVec3(_bodyProg, "uKeyDir", (cam.Right * 0.5 + cam.Up * 0.8 + cam.Back * 0.6).Normalized());
        gpu.SetVec3(_bodyProg, "uFillDir", (-cam.Right * 0.7 + cam.Up * 0.1 + cam.Back * 0.5).Normalized());
        // Faces are pushed slightly back in depth so edges drawn later at the same depth win (no z-fighting).
        // uFaceFilter −2 turns the shader's per-face discard off.
        gpu.SetPolygonOffset(true, 1, 1);
        gpu.SetFloat(_bodyProg, "uFaceFilter", -2);
        SetClip(_bodyProg, true);
        gpu.SetFloat(_bodyProg, "uHatch", 0);
        bool gridDrawn = false;
        // Pass false: opaque bodies (depth written). Pass true: see-through bodies, blended without writing depth, so
        // what lies behind them still shows.
        foreach (var pass in new[] { false, true })
        {
            if (!showFaces) break;
            if (pass) { gpu.SetBlend(true); gpu.SetDepthWrite(false); }
            static bool IsTransparent(BodyDraw b) => b.Opacity < 0.999f || b.Material.Transmission > 0.5f || b.Material.AlphaMode == AlphaMode.Blend;
            // Transparent bodies are drawn farthest first, and their triangles back to front (painter's order).
            var order = pass
                ? bodies.Where(IsTransparent).OrderByDescending(b => (b.World.TransformPoint(DecalBounds(b.Mesh).Center) - cam.Eye).LengthSquared).ToList()
                : bodies.Where(b => !IsTransparent(b)).ToList();
            foreach (var b in order)
            {
                var e = Upload(b.Key, b.Mesh);
                // uMvp = view-projection × body placement (body-local → clip space); uModel alone gives world
                // positions for lighting.
                gpu.SetMat4(_bodyProg, "uMvp", vp * b.World);
                gpu.SetMat4(_bodyProg, "uModel", b.World);
                SetMaterial(b, theme);
                gpu.SetFloat(_bodyProg, "uHighlight", 0);
                var tris = pass ? SortedTriangles(b, cam.Eye) : e.Tris;
                gpu.DrawTriangles(tris);
                if (b.FacePaint.Count > 0)
                {
                    // Faces painted on their own: each face's triangles are drawn again with the paint's material, at
                    // the same depth as the body's (LEQUAL lets them pass, as for the highlights below). On a
                    // see-through body the paint is blended over the body's own colour there.
                    gpu.SetDepthTest(true, lessEqual: true);
                    foreach (var (paint, faces) in b.FacePaint)
                    {
                        SetMaterial(b, paint, theme);
                        foreach (var f in faces)
                            if (f >= 0 && f < e.FaceRanges.Length && e.FaceRanges[f].Count > 0) gpu.DrawTriangles(e.Tris, e.FaceRanges[f].First, e.FaceRanges[f].Count);
                    }
                    gpu.SetDepthTest(true);
                    SetMaterial(b, theme);
                }
                gpu.SetFloat(_bodyProg, "uUseTex", 0);
                // Face highlights.
                var hl = new List<(int Face, bool Hover)>();
                foreach (var f in b.SelectedFaces) hl.Add((f, false));
                if (b.HoverFace >= 0) hl.Add((b.HoverFace, true));
                // The highlight redraws the face's own triangles at the same depth: it needs LEQUAL to pass (with LESS
                // it was rejected and hovered or selected faces never showed).
                if (hl.Count > 0) gpu.SetDepthTest(true, lessEqual: true);
                // In a feature dialog the highlighted faces are faces of the body before the feature (InputMesh): they are
                // drawn from that mesh, over the preview. Where the feature left the face alone the two coincide.
                var he = b.InputMesh != null ? Upload(b.PickKey, b.PickMesh) : e;
                foreach (var (f, hov) in hl)
                {
                    if (f < 0 || f >= he.FaceRanges.Length || he.FaceRanges[f].Count == 0) continue;
                    // A painted face is highlighted over its paint, not over the body's colour (a pointer resting on
                    // an orange face would otherwise turn it the body's blue).
                    PbrMaterial? own = null;
                    if (b.InputMesh == null)
                        foreach (var (paint, faces) in b.FacePaint)
                            if (Array.IndexOf(faces, f) >= 0) { own = paint; break; }
                    if (own != null) SetMaterial(b, own, theme);
                    var c = hov ? theme.Preselect : theme.Selected;
                    gpu.SetVec4(_bodyProg, "uHighlightColor", c.R / 255f, c.G / 255f, c.B / 255f, 1);
                    // (Lighter over a paint, so that the colour just clicked for the selected faces can be seen on them.)
                    gpu.SetFloat(_bodyProg, "uHighlight", own != null ? 0.3f : hov ? 0.45f : 0.6f);
                    if (b.InputMesh != null) gpu.DrawTriangles(he.Tris, he.FaceRanges[f].First, he.FaceRanges[f].Count);
                    else if (pass)
                    {
                        // Keep the back-to-front order inside the highlighted face.
                        gpu.SetFloat(_bodyProg, "uFaceFilter", f);
                        gpu.DrawTriangles(tris);
                        gpu.SetFloat(_bodyProg, "uFaceFilter", -2);
                    }
                    else gpu.DrawTriangles(e.Tris, e.FaceRanges[f].First, e.FaceRanges[f].Count);
                    if (own != null) SetMaterial(b, theme);
                }
                if (hl.Count > 0) gpu.SetDepthTest(true);
            }
            if (pass) { gpu.SetBlend(false); gpu.SetDepthWrite(true); }
            else
            {
                DrawCaps(cam, bodies, theme);
                DrawDecals(cam, bodies, theme);
                // The grid goes behind see-through bodies (they do not write depth, so a later grid would paint over them).
                if (ShowGrid && bodies.Any(IsTransparent))
                {
                    gpu.SetPolygonOffset(false);
                    gpu.SetBlend(true); gpu.SetDepthWrite(false);
                    DrawGrid(cam, theme);
                    gpu.SetBlend(false); gpu.SetDepthWrite(true);
                    gpu.UseProgram(_bodyProg);
                    gpu.SetPolygonOffset(true, 1, 1);
                    gridDrawn = true;
                }
            }
        }
        gpu.SetPolygonOffset(false);
        gpu.SetFloat(_bodyProg, "uUseTex", 0);
        gpu.SetFloat(_bodyProg, "uDecal", 0);
        PruneTextures();

        // Edges.
        if (Mode != DisplayMode.Shaded)
        {
            gpu.UseProgram(_lineProg);
            SetClip(_lineProg, true);
            // B-rep edges as 1.2 px lines (the driver may clamp to 1), depth-tested so edges behind faces stay hidden.
            gpu.SetLineWidth(1.2f);
            if (Mode == DisplayMode.HiddenEdges)
            {
                // Hidden edges: every edge first, faint and without the depth test, so the ones behind faces show
                // through; the depth-tested pass below then draws the visible ones over them at full strength. Depth
                // test, depth writes and blending go back to how the body passes left them.
                gpu.SetDepthTest(false); gpu.SetDepthWrite(false); gpu.SetBlend(true);
                foreach (var b in bodies)
                {
                    var e = Upload(b.Key, b.Mesh);
                    gpu.SetMat4(_lineProg, "uMvp", vp * b.World);
                    gpu.SetMat4(_lineProg, "uModel", b.World);
                    var c = b.Selected ? theme.Selected : b.Hover ? theme.Preselect : theme.BodyEdge;
                    gpu.SetVec4(_lineProg, "uColor", c.R / 255f, c.G / 255f, c.B / 255f, 0.3f);
                    gpu.DrawLines(e.Edges);
                }
                gpu.SetBlend(false); gpu.SetDepthWrite(true); gpu.SetDepthTest(true);
            }
            foreach (var b in bodies)
            {
                var e = Upload(b.Key, b.Mesh);
                gpu.SetMat4(_lineProg, "uMvp", vp * b.World);
                gpu.SetMat4(_lineProg, "uModel", b.World);
                var c = b.Selected ? theme.Selected : b.Hover ? theme.Preselect : theme.BodyEdge;
                var alpha = Mode == DisplayMode.Wireframe ? 1f : 0.85f;
                gpu.SetVec4(_lineProg, "uColor", c.R / 255f, c.G / 255f, c.B / 255f, alpha);
                gpu.DrawLines(e.Edges);
            }
        }
        DrawOverlays(vp);
        // Edge highlights (thicker, always on top within depth tolerance).
        gpu.UseProgram(_lineProg);
        SetClip(_lineProg, true);
        gpu.SetLineWidth(3f);
        gpu.SetDepthTest(true, lessEqual: true);
        foreach (var b in bodies)
        {
            if (b.SelectedEdges.Count == 0 && b.HoverEdge < 0) continue;
            // The selected and hovered edges are edges of the pick mesh: in a feature dialog that is the body before
            // the feature, whose picked edges the preview no longer has (a rounded edge is gone from the round body).
            var e = Upload(b.PickKey, b.PickMesh);
            gpu.SetMat4(_lineProg, "uMvp", vp * b.World);
            gpu.SetMat4(_lineProg, "uModel", b.World);
            void Hl(int edge, Col c, float alpha)
            {
                if (edge < 0 || edge >= e.EdgeRanges.Length || e.EdgeRanges[edge].Count == 0) return;
                gpu.SetVec4(_lineProg, "uColor", c.R / 255f, c.G / 255f, c.B / 255f, alpha);
                gpu.DrawLines(e.Edges, e.EdgeRanges[edge].First, e.EdgeRanges[edge].Count);
            }
            if (b.InputMesh != null)
            {
                // An input edge can lie inside the previewed result (the edge of an inside corner is buried in its
                // round; a chamfered edge is cut away but one buried by a join is not). Drawn once faintly without
                // the depth test, so every picked edge shows, then at full strength where nothing covers it.
                gpu.SetDepthTest(false); gpu.SetDepthWrite(false); gpu.SetBlend(true);
                foreach (var ed in b.SelectedEdges) Hl(ed, theme.Selected, 0.45f);
                Hl(b.HoverEdge, theme.Preselect, 0.45f);
                gpu.SetBlend(false); gpu.SetDepthWrite(true); gpu.SetDepthTest(true, lessEqual: true);
            }
            foreach (var ed in b.SelectedEdges) Hl(ed, theme.Selected, 1);
            Hl(b.HoverEdge, theme.Preselect, 1);
        }
        gpu.SetLineWidth(1f);
        SetClip(_lineProg, false);
        gpu.SetMat4(_lineProg, "uModel", Mat4d.Identity);

        // Grid and guides (transparent, depth-tested, no depth write).
        gpu.SetBlend(true); gpu.SetDepthWrite(false);
        if (ShowGrid && !gridDrawn) DrawGrid(cam, theme);
        DrawGuides(cam, guides, theme);
        gpu.SetDepthWrite(true); gpu.SetBlend(false);
        // Average the MSAA samples into the colour texture and leave GL as the 2D painter expects it.
        gpu.Resolve(_color!);
        gpu.BindTarget(null);
        gpu.ResetState();
        _pickValid = false;
        _lastBodies = bodies; _lastGuides = guides; _lastCam = cam.ViewProjection;
    }

    private void DrawOverlays(Mat4d vp)
    {
        if (!ReferenceEquals(_overlaySource, Overlays))
        {
            foreach (var m in _overlayMeshes) _gpu.DeleteMesh(m.Mesh);
            _overlayMeshes.Clear();
            foreach (var o in Overlays)
            {
                var v = new List<float>(); var idx = new List<uint>();
                foreach (var line in o.Lines)
                {
                    uint b0 = (uint)(v.Count / 4);
                    foreach (var p in line) { v.Add((float)p.X); v.Add((float)p.Y); v.Add((float)p.Z); v.Add(-1); }
                    for (int i = 0; i + 1 < line.Count; i++) { idx.Add(b0 + (uint)i); idx.Add(b0 + (uint)i + 1); }
                }
                if (idx.Count > 0) _overlayMeshes.Add((_gpu.CreateMesh(v.ToArray(), new[] { 3, 1 }, idx.ToArray()), o.Color, o.Width));
            }
            _overlaySource = Overlays;
        }
        if (_overlayMeshes.Count == 0) return;
        _gpu.UseProgram(_lineProg);
        _gpu.SetDepthTest(true, lessEqual: true);
        _gpu.SetMat4(_lineProg, "uMvp", vp);
        foreach (var (mesh, c, w) in _overlayMeshes)
        {
            _gpu.SetLineWidth(w);
            _gpu.SetVec4(_lineProg, "uColor", c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
            _gpu.DrawLines(mesh);
        }
        _gpu.SetLineWidth(1f);
    }

    private IReadOnlyList<BodyDraw> _lastBodies = Array.Empty<BodyDraw>();
    private IReadOnlyList<GuideDraw> _lastGuides = Array.Empty<GuideDraw>();
    private Mat4d _lastCam;

    /// <summary>Turns the section clip on (when a section is active) or off for a program.</summary>
    private void SetClip(int program, bool on)
    {
        if (on && Section is { } sec)
        {
            // The plane goes to the shaders as (normal, D); they discard fragments with dot(p, normal) − D > 0, the
            // removed side.
            var n = sec.Plane.Normal;
            _gpu.SetFloat(program, "uClipOn", 1);
            _gpu.SetVec4(program, "uClipPlane", (float)n.X, (float)n.Y, (float)n.Z, (float)sec.Plane.D);
        }
        else _gpu.SetFloat(program, "uClipOn", 0);
    }

    /// <summary>Hatched caps over the cut faces of opaque bodies.</summary>
    private void DrawCaps(ViewCamera cam, IReadOnlyList<BodyDraw> bodies, Theme theme)
    {
        if (Section is not { Caps: true } sec) return;
        var gpu = _gpu;
        var plane = sec.Plane;
        var frame = Frame3d.FromNormal(plane.Point, plane.Normal);
        gpu.SetFloat(_bodyProg, "uClipOn", 0);
        gpu.SetMat4(_bodyProg, "uMvp", cam.ViewProjection);
        gpu.SetMat4(_bodyProg, "uModel", Mat4d.Identity);
        gpu.SetFloat(_bodyProg, "uHatch", 1);
        gpu.SetVec3(_bodyProg, "uHatchDir", (frame.XDir + frame.YDir).Normalized());
        // Hatch lines run at 45° across the cap, about 9 px apart at the target's depth.
        gpu.SetFloat(_bodyProg, "uHatchSpacing", (float)Math.Max(1e-9, cam.PixelSize(cam.Target) * 9));
        foreach (var b in bodies)
        {
            if (b.Opacity < 0.999f || b.Material.Transmission > 0.5f || b.Material.AlphaMode == AlphaMode.Blend) continue;
            if (!_caps.TryGetValue(b.Key, out var c) || !ReferenceEquals(c.Source, b.Mesh) || !c.World.Equals(b.World)
                || c.Plane.D != plane.D || !c.Plane.Normal.Equals(plane.Normal))
            {
                if (c.Mesh != null) gpu.DeleteMesh(c.Mesh);
                // Cut again only when the mesh, placement or plane changed: slice the body (in world coordinates) with
                // the plane and fill the outline. Caps are therefore drawn with an identity model matrix.
                var cap = MeshSection.Cap(MeshSection.Slice(b.Mesh, b.World, plane), plane);
                GpuMesh? gm = null;
                if (!cap.IsEmpty)
                {
                    var (verts, idx) = BuildTriangles(cap);
                    gm = gpu.CreateMesh(verts, Layout, idx);
                }
                c = (b.Mesh, b.World, plane, gm, _frame);
            }
            _caps[b.Key] = c with { LastFrame = _frame };
            if (c.Mesh == null) continue;
            SetMaterial(b, theme);
            gpu.SetFloat(_bodyProg, "uUseTex", 0);
            gpu.SetFloat(_bodyProg, "uAoStrength", 0);
            gpu.SetFloat(_bodyProg, "uUseEm", 0);
            gpu.SetFloat(_bodyProg, "uAlphaMode", 0);
            gpu.SetVec3(_bodyProg, "uEmission", Vec3d.Zero);
            // Cap colour: the material's base colour (times the average colour of its texture), 10% darker.
            var bc = b.Material.BaseColorTexture is { } t ? t.Average() : System.Numerics.Vector4.One;
            var mc = b.Material.BaseColor;
            gpu.SetVec4(_bodyProg, "uBase", mc.R * bc.X * 0.9f, mc.G * bc.Y * 0.9f, mc.B * bc.Z * 0.9f, 1);
            gpu.SetFloat(_bodyProg, "uHighlight", 0);
            gpu.DrawTriangles(c.Mesh);
        }
        gpu.SetFloat(_bodyProg, "uHatch", 0);
        SetClip(_bodyProg, true);
    }

    private static Box3d DecalBounds(ShapeMesh m) => Core.RenderBridge.DecalService.MeshBounds(m);

    /// <summary>
    /// Index buffer of a transparent body sorted by triangle distance from the eye (farthest first). Re-sorted when the eye
    /// moves by more than a small fraction of the body's size.
    /// </summary>
    private GpuMesh SortedTriangles(BodyDraw b, Vec3d eyeWorld)
    {
        // Work in body-local coordinates (the eye is moved into the body's frame), so the cached centroids stay valid.
        var eye = b.World.Inverse().TransformPoint(eyeWorld);
        double size = Math.Max(1e-6, (DecalBounds(b.Mesh).Max - DecalBounds(b.Mesh).Min).Length);
        if (_sorted.TryGetValue(b.Key, out var s) && ReferenceEquals(s.Source, b.Mesh))
        {
            // Keep the last order while the eye has moved less than 2% of the body size plus 2% of its distance from
            // the body.
            if ((s.Eye - eye).Length < 0.02 * size + 0.02 * (s.Eye - DecalBounds(b.Mesh).Center).Length)
            {
                _sorted[b.Key] = s with { LastFrame = _frame };
                return s.Mesh;
            }
        }
        else
        {
            if (s.Mesh != null) _gpu.DeleteMesh(s.Mesh);
            var (verts, idx) = BuildTriangles(b.Mesh);
            // Centroid of triangle k at cent[3k .. 3k + 2] (x, y, z).
            var cent = new float[idx.Length];
            for (int t = 0; t + 2 < idx.Length; t += 3)
                for (int k = 0; k < 3; k++)
                    cent[t + k] = (verts[idx[t] * Stride + k] + verts[idx[t + 1] * Stride + k] + verts[idx[t + 2] * Stride + k]) / 3f;
            s = (b.Mesh, _gpu.CreateMesh(verts, Layout, idx, dynamic: true), cent, idx, new Vec3d(double.NaN, 0, 0), _frame);
        }
        int n = s.Indices.Length / 3;
        // Sort keys are negative squared distances, so Array.Sort's ascending order puts the farthest triangle first.
        var keys = new float[n]; var ids = new int[n];
        float ex = (float)eye.X, ey = (float)eye.Y, ez = (float)eye.Z;
        for (int t = 0; t < n; t++)
        {
            float dx = s.Centroids[3 * t] - ex, dy = s.Centroids[3 * t + 1] - ey, dz = s.Centroids[3 * t + 2] - ez;
            keys[t] = -(dx * dx + dy * dy + dz * dz);
            ids[t] = t;
        }
        Array.Sort(keys, ids);
        var sortedIdx = new uint[n * 3];
        for (int i = 0; i < n; i++) { int t = ids[i]; sortedIdx[3 * i] = s.Indices[3 * t]; sortedIdx[3 * i + 1] = s.Indices[3 * t + 1]; sortedIdx[3 * i + 2] = s.Indices[3 * t + 2]; }
        _gpu.UpdateIndices(s.Mesh, sortedIdx);
        _sorted[b.Key] = s with { Eye = eye, LastFrame = _frame };
        return s.Mesh;
    }

    /// <summary>Vertex and index arrays of a body mesh in the GPU layout (one vertex per mesh vertex and face).</summary>
    private static (float[] Verts, uint[] Indices) BuildTriangles(ShapeMesh mesh)
    {
        bool hasUv = mesh.UVs.Count == mesh.Positions.Count, hasCol = mesh.Colors.Count == mesh.Positions.Count, hasUv2 = mesh.UVs2.Count == mesh.Positions.Count;
        var verts = new List<float>(mesh.VertexCount * Stride);
        var idx = new uint[mesh.TriangleCount * 3];
        // A vertex shared by triangles of different faces is split so every vertex carries one face id.
        var remap = new Dictionary<(int Vertex, int Face), uint>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int f = mesh.TriangleFace.Count > t ? mesh.TriangleFace[t] : -1;
            for (int k = 0; k < 3; k++)
            {
                int i = mesh.Indices[3 * t + k];
                if (!remap.TryGetValue((i, f), out var ni))
                {
                    ni = remap[(i, f)] = (uint)(verts.Count / Stride);
                    var p = mesh.Positions[i]; var n = mesh.Normals.Count > i ? mesh.Normals[i] : Vec3d.UnitZ;
                    var uv = hasUv ? mesh.UVs[i] : default; var c = hasCol ? mesh.Colors[i] : ColorRgba.White; var uv2 = hasUv2 ? mesh.UVs2[i] : uv;
                    verts.AddRange(new[] { (float)p.X, (float)p.Y, (float)p.Z, (float)n.X, (float)n.Y, (float)n.Z, f,
                        (float)uv.X, (float)uv.Y, c.R, c.G, c.B, c.A, (float)uv2.X, (float)uv2.Y });
                }
                idx[3 * t + k] = ni;
            }
        }
        return (verts.ToArray(), idx);
    }

    /// <summary>
    /// GPU texture of an image, uploaded on first use and cached by instance (marked as used this frame).
    /// </summary>
    private int TextureFor(ImageTexture t)
    {
        if (_textures.TryGetValue(t, out var e)) { _textures[t] = (e.Tex, _frame); return e.Tex; }
        int id = _gpu.CreateTexture(t.Rgba, t.Width, t.Height, t.Srgb, t.WrapU != TextureWrap.Clamp, t.WrapV != TextureWrap.Clamp);
        _textures[t] = (id, _frame);
        return id;
    }

    private void PruneTextures()
    {
        _frame++;
        // Every 120 renders: free textures, decal patches and sorted index buffers not used for 600 renders, and
        // section caps not drawn in the last 2.
        if (_frame % 120 != 0) return;
        foreach (var (t, e) in _textures.ToList())
            if (_frame - e.LastFrame > 600) { _gpu.DeleteTexture(e.Tex); _textures.Remove(t); }
        foreach (var (d, e) in _decals.ToList())
            if (_frame - e.LastFrame > 600) { _gpu.DeleteMesh(e.Mesh); _decals.Remove(d); }
        foreach (var (k, e) in _sorted.ToList())
            if (_frame - e.LastFrame > 600) { _gpu.DeleteMesh(e.Mesh); _sorted.Remove(k); }
        foreach (var (k, e) in _caps.ToList())
            if (_frame - e.LastFrame > 2) { if (e.Mesh != null) _gpu.DeleteMesh(e.Mesh); _caps.Remove(k); }
    }

    /// <summary>Decal patches over the opaque bodies: depth-tested, pulled toward the eye, blended by artwork alpha.</summary>
    private void DrawDecals(ViewCamera cam, IReadOnlyList<BodyDraw> bodies, Theme theme)
    {
        if (Mode == DisplayMode.Wireframe || bodies.All(b => b.Decals.Count == 0)) return;
        var gpu = _gpu;
        gpu.SetBlend(true); gpu.SetDepthWrite(false); gpu.SetDepthTest(true, lessEqual: true);
        // A negative offset pulls the decal patch toward the eye so it wins the depth test against the surface it lies
        // on.
        gpu.SetPolygonOffset(true, -1, -4);
        gpu.SetFloat(_bodyProg, "uDecal", 1);
        gpu.SetFloat(_bodyProg, "uUseTex", 1);
        gpu.SetFloat(_bodyProg, "uAlphaMode", 0);
        gpu.SetFloat(_bodyProg, "uAoStrength", 0);
        gpu.SetFloat(_bodyProg, "uUseEm", 0);
        SetIdentityUv();
        gpu.SetInt(_bodyProg, "uBaseTex", 3);
        gpu.SetFloat(_bodyProg, "uHighlight", 0);
        foreach (var b in bodies)
        {
            if (b.Decals.Count == 0 || b.Opacity < 0.999f) continue;
            gpu.SetMat4(_bodyProg, "uMvp", cam.ViewProjection * b.World);
            gpu.SetMat4(_bodyProg, "uModel", b.World);
            foreach (var d in b.Decals)
            {
                if (!_decals.TryGetValue(d, out var e) || !ReferenceEquals(e.Source, b.Mesh))
                {
                    if (e.Mesh != null) gpu.DeleteMesh(e.Mesh);
                    var patch = Rendering.DecalProjector.BuildPatch(b.Mesh, d, 0.002);
                    var vv = new List<float>(patch.VertexCount * Stride);
                    for (int i = 0; i < patch.VertexCount; i++)
                    {
                        var p = patch.Positions[i]; var n = patch.Normals[i]; var uv = patch.UVs[i];
                        vv.AddRange(new[] { (float)p.X, (float)p.Y, (float)p.Z, (float)n.X, (float)n.Y, (float)n.Z, -1f, (float)uv.X, (float)uv.Y, 1f, 1f, 1f, 1f, (float)uv.X, (float)uv.Y });
                    }
                    if (vv.Count == 0) vv.AddRange(new float[Stride]);
                    e = (b.Mesh, gpu.CreateMesh(vv.ToArray(), Layout, patch.Indices.Select(i => (uint)i).ToArray()), _frame);
                }
                _decals[d] = (e.Source, e.Mesh, _frame);
                if (e.Mesh.IndexCount == 0) continue;
                var c = d.Color;
                gpu.SetVec4(_bodyProg, "uBase", c.R, c.G, c.B, d.Opacity);
                gpu.SetFloat(_bodyProg, "uMetal", d.Metallic);
                gpu.SetFloat(_bodyProg, "uRough", Math.Clamp(d.Roughness, 0.04f, 1f));
                gpu.SetFloat(_bodyProg, "uClearcoat", d.ClearCoat);
                gpu.SetVec3(_bodyProg, "uEmission", Vec3d.Zero);
                gpu.SetFloat(_bodyProg, "uUnlit", 0);
                var sel = b.Selected ? theme.Selected : b.Hover ? theme.Preselect : Col.Transparent;
                gpu.SetVec4(_bodyProg, "uTint", sel.R / 255f, sel.G / 255f, sel.B / 255f, b.Selected ? 0.35f : b.Hover ? 0.2f : 0f);
                gpu.BindTexture(3, TextureFor(d.Image));
                gpu.DrawTriangles(e.Mesh);
            }
        }
        gpu.SetFloat(_bodyProg, "uDecal", 0);
        gpu.SetFloat(_bodyProg, "uUseTex", 0);
        gpu.SetPolygonOffset(true, 1, 1);
        gpu.SetDepthTest(true); gpu.SetDepthWrite(true); gpu.SetBlend(false);
    }

    private void SetIdentityUv()
    {
        _gpu.SetVec3(_bodyProg, "uUvRow0", new Vec3d(1, 0, 0));
        _gpu.SetVec3(_bodyProg, "uUvRow1", new Vec3d(0, 1, 0));
        _gpu.SetFloat(_bodyProg, "uBaseUvSet", 0);
    }

    private void SetMaterial(BodyDraw b, Theme theme) => SetMaterial(b, b.Material, theme);

    /// <summary>How much of a plain colour's strength the 3D view draws (see <see cref="SetMaterial(BodyDraw, PbrMaterial, Theme)"/>).</summary>
    /// <remarks>Measured on a block in the picture sheets' blue (#9EBDE6): at 0.45 its top face, the best lit, is drawn
    /// as (164, 195, 234) for the (158, 189, 230) picked; at 1 it is drawn white.</remarks>
    public const float PlainColourGain = 0.45f;

    /// <summary>Sets the body shader up for material <paramref name="m"/> on body <paramref name="b"/> (its own, or a painted face's).</summary>
    private void SetMaterial(BodyDraw b, PbrMaterial m, Theme theme)
    {
        var c = m.BaseColor;
        // A plain colour (not a library material) is turned down here, so that its best-lit faces come out as the
        // colour that was picked and the others darker. The view's lights are set for the metals and dark paints of the
        // library: a pale colour drawn at full strength comes out white wherever the key light falls on it.
        if (m.Category == "Colour") { float k = PlainColourGain; c = new ColorRgba(c.R * k, c.G * k, c.B * k, c.A); }
        if (m.BaseColorTexture is { } bt && b.Mesh.UVs.Count == b.Mesh.Positions.Count)
        {
            _gpu.SetInt(_bodyProg, "uBaseTex", 3);
            _gpu.BindTexture(3, TextureFor(bt));
            _gpu.SetFloat(_bodyProg, "uUseTex", 1);
            // The texture's uv transform as two rows of a 3×2 matrix; the shader applies them to (u, v, 1).
            var t = bt.UvTransform;
            _gpu.SetVec3(_bodyProg, "uUvRow0", new Vec3d(t.M11, t.M21, t.M31));
            _gpu.SetVec3(_bodyProg, "uUvRow1", new Vec3d(t.M12, t.M22, t.M32));
            _gpu.SetFloat(_bodyProg, "uBaseUvSet", bt.UvSet);
        }
        else
        {
            _gpu.SetFloat(_bodyProg, "uUseTex", 0);
            SetIdentityUv();
        }
        if (m.OcclusionTexture is { } ao && b.Mesh.UVs.Count == b.Mesh.Positions.Count)
        {
            _gpu.SetInt(_bodyProg, "uAoTex", 4);
            _gpu.BindTexture(4, TextureFor(ao));
            _gpu.SetFloat(_bodyProg, "uAoStrength", Math.Clamp(m.OcclusionStrength, 0f, 1f));
            _gpu.SetFloat(_bodyProg, "uAoUvSet", ao.UvSet);
            var t = ao.UvTransform;
            _gpu.SetVec3(_bodyProg, "uAoRow0", new Vec3d(t.M11, t.M21, t.M31));
            _gpu.SetVec3(_bodyProg, "uAoRow1", new Vec3d(t.M12, t.M22, t.M32));
        }
        else _gpu.SetFloat(_bodyProg, "uAoStrength", 0);
        if (m.EmissiveTexture is { } et && b.Mesh.UVs.Count == b.Mesh.Positions.Count)
        {
            _gpu.SetInt(_bodyProg, "uEmTex", 5);
            _gpu.BindTexture(5, TextureFor(et));
            _gpu.SetFloat(_bodyProg, "uUseEm", 1);
            _gpu.SetFloat(_bodyProg, "uEmUvSet", et.UvSet);
            var t = et.UvTransform;
            _gpu.SetVec3(_bodyProg, "uEmRow0", new Vec3d(t.M11, t.M21, t.M31));
            _gpu.SetVec3(_bodyProg, "uEmRow1", new Vec3d(t.M12, t.M22, t.M32));
        }
        else _gpu.SetFloat(_bodyProg, "uUseEm", 0);
        _gpu.SetFloat(_bodyProg, "uAlphaMode", (float)(int)m.AlphaMode);
        _gpu.SetFloat(_bodyProg, "uAlphaCutoff", m.AlphaCutoff);
        _gpu.SetFloat(_bodyProg, "uAlphaFactor", Math.Clamp(m.BaseColor.A, 0f, 1f));
        // Transmissive (glass-like) materials show at 35% opacity: the viewport has no refraction.
        _gpu.SetVec4(_bodyProg, "uBase", c.R, c.G, c.B, b.Opacity * (m.Transmission > 0.5f ? 0.35f : 1f));
        _gpu.SetFloat(_bodyProg, "uMetal", m.Metallic);
        _gpu.SetFloat(_bodyProg, "uRough", Math.Clamp(m.Roughness, 0.04f, 1f));
        _gpu.SetFloat(_bodyProg, "uClearcoat", m.ClearCoat);
        var em = m.Emission * m.EmissionStrength;
        _gpu.SetVec3(_bodyProg, "uEmission", new Vec3d(em.R, em.G, em.B));
        _gpu.SetFloat(_bodyProg, "uUnlit", m.Unlit ? 1 : 0);
        // Studio sky and ground for the ambient light and reflections: the theme's background colours, sRGB → linear.
        var top = theme.ViewTop; var bot = theme.ViewBottom;
        _gpu.SetVec3(_bodyProg, "uSky", new Vec3d(Lin(top.R), Lin(top.G), Lin(top.B)));
        _gpu.SetVec3(_bodyProg, "uGround", new Vec3d(Lin(bot.R) * 0.55, Lin(bot.G) * 0.55, Lin(bot.B) * 0.55));
        // A whole-body selection or hover tints the colour (35% and 20%).
        var sel = b.Selected ? theme.Selected : b.Hover ? theme.Preselect : Col.Transparent;
        _gpu.SetVec4(_bodyProg, "uTint", sel.R / 255f, sel.G / 255f, sel.B / 255f, b.Selected ? 0.35f : b.Hover ? 0.2f : 0f);
    }

    private static double Lin(byte v) => ColorRgba.SrgbToLinear(v / 255f);

    private void DrawBackground(Theme t)
    {
        var top = t.ViewTop; var bot = t.ViewBottom;
        // A full-screen quad in NDC (identity matrix): bottom colour at y = −1, top colour at y = +1. Depth is neither
        // tested nor written, so the scene draws over it.
        float[] v =
        {
            -1, -1, 0, bot.R / 255f, bot.G / 255f, bot.B / 255f, 1,
             1, -1, 0, bot.R / 255f, bot.G / 255f, bot.B / 255f, 1,
             1,  1, 0, top.R / 255f, top.G / 255f, top.B / 255f, 1,
            -1,  1, 0, top.R / 255f, top.G / 255f, top.B / 255f, 1,
        };
        _bg ??= _gpu.CreateMesh(v, new[] { 3, 4 }, new uint[] { 0, 1, 2, 0, 2, 3 }, dynamic: true);
        _gpu.UpdateMesh(_bg, v, new uint[] { 0, 1, 2, 0, 2, 3 });
        _gpu.SetDepthTest(false); _gpu.SetDepthWrite(false);
        _gpu.UseProgram(_flatProg);
        _gpu.SetMat4(_flatProg, "uMvp", Mat4d.Identity);
        _gpu.DrawTriangles(_bg);
        _gpu.SetDepthWrite(true);
    }

    private GpuMesh? _bg;

    private void DrawGrid(ViewCamera cam, Theme t)
    {
        var f = GridFrame;
        // Choose spacing so lines are 24-120 px apart at the target: the smallest power of ten at least 24 px,
        // halved when that is wider than 120 px.
        var px = cam.PixelSize(cam.Target);
        double step = Math.Pow(10, Math.Ceiling(Math.Log10(px * 24)));
        if (step / px > 120) step /= 2;
        int n = 60;
        // Centre the grid on the target as seen in the grid plane, snapped to a whole step; 121 lines each way, fading
        // out towards the ends. Every 10th line is a major line; the lines through the origin take the axis colours
        // (the line x = 0 is the Y axis).
        var centre = f.ToLocal(cam.Target);
        double cx = Math.Round(centre.X / step) * step, cy = Math.Round(centre.Y / step) * step;
        var verts = new List<float>(); var idx = new List<uint>();
        var g = t.Grid; var gm = t.GridMajor;
        void Line(Vec2d a, Vec2d b, Col c, float alphaScale)
        {
            uint i0 = (uint)(verts.Count / 7);
            foreach (var q in new[] { a, b })
            {
                var w = f.PointAt(q);
                verts.Add((float)w.X); verts.Add((float)w.Y); verts.Add((float)w.Z);
                verts.Add(c.R / 255f); verts.Add(c.G / 255f); verts.Add(c.B / 255f); verts.Add(c.A / 255f * alphaScale);
            }
            idx.Add(i0); idx.Add(i0 + 1);
        }
        for (int i = -n; i <= n; i++)
        {
            var x = cx + i * step; var y = cy + i * step;
            var fade = 1 - Math.Abs(i) / (float)n;
            bool majorX = Math.Abs(Math.Round(x / (step * 10)) * step * 10 - x) < step * 0.01;
            bool majorY = Math.Abs(Math.Round(y / (step * 10)) * step * 10 - y) < step * 0.01;
            Line(new Vec2d(x, cy - n * step), new Vec2d(x, cy + n * step), Math.Abs(x) < step * 0.01 ? t.AxisY : majorX ? gm : g, fade);
            Line(new Vec2d(cx - n * step, y), new Vec2d(cx + n * step, y), Math.Abs(y) < step * 0.01 ? t.AxisX : majorY ? gm : g, fade);
        }
        if (_grid == null) _grid = _gpu.CreateMesh(verts.ToArray(), new[] { 3, 4 }, idx.ToArray(), dynamic: true);
        else _gpu.UpdateMesh(_grid, verts.ToArray(), idx.ToArray());
        _gpu.UseProgram(_flatProg);
        _gpu.SetMat4(_flatProg, "uMvp", cam.ViewProjection);
        _gpu.SetDepthTest(true, lessEqual: true);
        _gpu.DrawLines(_grid);
    }

    private void DrawGuides(ViewCamera cam, IReadOnlyList<GuideDraw> guides, Theme t)
    {
        if (guides.Count == 0) return;
        var verts = new List<float>(); var tri = new List<uint>(); var lines = new List<uint>();
        uint V(Vec3d p, Col c, float a)
        {
            var i = (uint)(verts.Count / 7);
            verts.Add((float)p.X); verts.Add((float)p.Y); verts.Add((float)p.Z);
            verts.Add(c.R / 255f); verts.Add(c.G / 255f); verts.Add(c.B / 255f); verts.Add(a);
            return i;
        }
        foreach (var g in guides)
        {
            var c = g.Selected ? t.Selected : g.Hover ? t.Preselect : g.Color;
            if (g.IsAxis)
            {
                var a = g.Frame.Origin - g.Frame.ZDir * g.Size; var b = g.Frame.Origin + g.Frame.ZDir * g.Size;
                lines.Add(V(a, c, 1)); lines.Add(V(b, c, 1));
                continue;
            }
            var s = g.Size;
            var p0 = g.Frame.PointAt(-s, -s); var p1 = g.Frame.PointAt(s, -s); var p2 = g.Frame.PointAt(s, s); var p3 = g.Frame.PointAt(-s, s);
            var fa = g.Selected || g.Hover ? 0.35f : c.A / 255f;
            uint i0 = V(p0, c, fa), i1 = V(p1, c, fa), i2 = V(p2, c, fa), i3 = V(p3, c, fa);
            tri.AddRange(new[] { i0, i1, i2, i0, i2, i3 });
            uint j0 = V(p0, c, 0.9f), j1 = V(p1, c, 0.9f), j2 = V(p2, c, 0.9f), j3 = V(p3, c, 0.9f);
            lines.AddRange(new[] { j0, j1, j1, j2, j2, j3, j3, j0 });
        }
        // One dynamic mesh for all guides: plane quads first (translucent fill), then outlines and axis lines.
        var all = tri.Concat(lines).ToArray();
        if (_guides == null) _guides = _gpu.CreateMesh(verts.ToArray(), new[] { 3, 4 }, all, dynamic: true);
        else _gpu.UpdateMesh(_guides, verts.ToArray(), all);
        _gpu.UseProgram(_flatProg);
        _gpu.SetMat4(_flatProg, "uMvp", cam.ViewProjection);
        _gpu.SetCull(false);
        if (tri.Count > 0) _gpu.DrawTriangles(_guides, 0, tri.Count);
        _gpu.SetLineWidth(1.5f);
        if (lines.Count > 0) _gpu.DrawLines(_guides, tri.Count, lines.Count);
        _gpu.SetLineWidth(1f);
    }

    // ---------------- picking ----------------

    /// <summary>
    /// Renders the ID buffer if stale and decodes the best hit near a pixel (bottom-left origin). Hits that
    /// <paramref name="accept"/> rejects are skipped, so e.g. an origin axis drawn over a plane does not hide the plane
    /// from a command that only takes planes.
    /// </summary>
    public PickResult Pick(ViewCamera cam, int px, int py, int radius, bool preferEdges, out string? bodyKey, out GuideDraw? guide, Func<PickResult, GuideDraw?, bool>? accept = null)
    {
        bodyKey = null; guide = null;
        if (_pick == null) return default;
        if (!_pickValid) RenderPick(cam);
        int x0 = Math.Clamp(px - radius, 0, _pick.Width - 1), y0 = Math.Clamp(py - radius, 0, _pick.Height - 1);
        int x1 = Math.Clamp(px + radius, 0, _pick.Width - 1), y1 = Math.Clamp(py + radius, 0, _pick.Height - 1);
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        // Read back the (2·radius + 1)² block around the pixel (clamped to the target), bottom-left origin like GL.
        var data = _gpu.ReadPixels(_pick, x0, y0, w, h);
        _gpu.BindTarget(null); _gpu.ResetState();
        PickResult best = default; double bestScore = double.MaxValue;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                // Bytes R, G, B, A hold bits 0–7, 8–15, 16–23 and 24–31 of the id (see PickFs); 0 is the cleared
                // background.
                uint id = (uint)(data[i] | data[i + 1] << 8 | data[i + 2] << 16 | data[i + 3] << 24);
                if (id == 0) continue;
                var r = Decode(id);
                if (accept != null && !accept(r, r.Kind == PickResult.Guide && r.Element >= 0 && r.Element < _pickGuides.Count ? _pickGuides[r.Element] : null)) continue;
                double d = Math.Sqrt((x0 + x - px) * (x0 + x - px) + (y0 + y - py) * (y0 + y - py));
                // Edges win within the radius when preferred; faces only count at the exact pixel area.
                // Score = distance in pixels plus a penalty: edges +2.5 (none when preferred), guides +1, faces +4.
                double score = r.Kind == PickResult.Edge ? (preferEdges ? d : d + 2.5) : r.Kind == PickResult.Guide ? d + 1 : d + 4;
                if (score < bestScore) { bestScore = score; best = r; }
            }
        if (best.Kind is PickResult.Face or PickResult.Edge && best.Body >= 0 && best.Body < _pickBodies.Count) bodyKey = _pickBodies[best.Body];
        if (best.Kind == PickResult.Guide && best.Element >= 0 && best.Element < _pickGuides.Count) guide = _pickGuides[best.Element];
        return best;
    }

    /// <summary>
    /// Pick id layout, the same packing PickFs does on the GPU: kind in bits 28–31, body index in bits 16–27
    /// (4096 bodies), element index in bits 0–15 (65536 faces, edges or guides); larger indices wrap.
    /// </summary>
    private static uint Encode(int kind, int body, int element) => (uint)(kind & 0xF) << 28 | (uint)(body & 0xFFF) << 16 | (uint)(element & 0xFFFF);
    private static PickResult Decode(uint id) => new((int)(id >> 28), (int)((id >> 16) & 0xFFF), (int)(id & 0xFFFF));

    /// <summary>
    /// Renders the ID buffer for the last drawn bodies and guides: faces (pushed back in depth), then edges as 5 px
    /// lines so they are easy to hit, then guides (depth-tested, not written). Each pixel holds a packed pick id.
    /// </summary>
    private void RenderPick(ViewCamera cam)
    {
        var gpu = _gpu;
        gpu.BindTarget(_pick);
        gpu.Clear(0, 0, 0, 0);
        gpu.SetBlend(false); gpu.SetDepthTest(true); gpu.SetDepthWrite(true); gpu.SetCull(false);
        var vp = cam.ViewProjection;
        _pickBodies.Clear(); _pickGuides.Clear();
        gpu.UseProgram(_pickProg);
        SetClip(_pickProg, true);
        // Faces with polygon offset so coincident edges win.
        gpu.SetPolygonOffset(true, 1, 1);
        foreach (var b in _lastBodies)
        {
            if (!b.Pickable) continue;
            var bi = _pickBodies.Count; _pickBodies.Add(b.Key);
            // The pick mesh, not the drawn one: in a feature dialog the body before the feature is what gets picked.
            var e = Upload(b.PickKey, b.PickMesh);
            gpu.SetMat4(_pickProg, "uMvp", vp * b.World);
            gpu.SetMat4(_pickProg, "uModel", b.World);
            gpu.SetInt(_pickProg, "uKind", PickResult.Face);
            gpu.SetInt(_pickProg, "uBody", bi);
            // In wireframe the faces are not drawn, so only edges can be picked; the body still gets its index.
            if (Mode != DisplayMode.Wireframe) gpu.DrawTriangles(e.Tris);
        }
        gpu.SetPolygonOffset(false);
        gpu.SetLineWidth(5f);
        for (int bi = 0; bi < _pickBodies.Count; bi++)
        {
            var b = _lastBodies.First(x => x.Key == _pickBodies[bi]);
            var e = Upload(b.PickKey, b.PickMesh);
            gpu.SetMat4(_pickProg, "uMvp", vp * b.World);
            gpu.SetMat4(_pickProg, "uModel", b.World);
            gpu.SetInt(_pickProg, "uKind", PickResult.Edge);
            gpu.SetInt(_pickProg, "uBody", bi);
            gpu.DrawLines(e.Edges);
        }
        gpu.SetLineWidth(1f);
        // Guides: one id per guide (planes as quads, axes as lines).
        for (int gi = 0; gi < _lastGuides.Count; gi++)
        {
            var g = _lastGuides[gi];
            _pickGuides.Add(g);
            var s = g.Size;
            float[] v; uint[] idx;
            if (g.IsAxis)
            {
                var a = g.Frame.Origin - g.Frame.ZDir * s; var b = g.Frame.Origin + g.Frame.ZDir * s;
                v = new[] { (float)a.X, (float)a.Y, (float)a.Z, gi, (float)b.X, (float)b.Y, (float)b.Z, gi };
                idx = new uint[] { 0, 1 };
            }
            else
            {
                var p0 = g.Frame.PointAt(-s, -s); var p1 = g.Frame.PointAt(s, -s); var p2 = g.Frame.PointAt(s, s); var p3 = g.Frame.PointAt(-s, s);
                v = new[] { (float)p0.X, (float)p0.Y, (float)p0.Z, gi, (float)p1.X, (float)p1.Y, (float)p1.Z, gi, (float)p2.X, (float)p2.Y, (float)p2.Z, gi, (float)p3.X, (float)p3.Y, (float)p3.Z, gi };
                idx = new uint[] { 0, 1, 2, 0, 2, 3 };
            }
            _pickGuide ??= gpu.CreateMesh(v, new[] { 3, 1 }, idx, dynamic: true);
            gpu.UpdateMesh(_pickGuide, v, idx);
            gpu.SetMat4(_pickProg, "uMvp", vp);
            SetClip(_pickProg, false);
            gpu.SetInt(_pickProg, "uKind", PickResult.Guide);
            gpu.SetInt(_pickProg, "uBody", 0);
            gpu.SetDepthWrite(false);
            if (g.IsAxis) { gpu.SetLineWidth(6f); gpu.DrawLines(_pickGuide); gpu.SetLineWidth(1f); }
            else gpu.DrawTriangles(_pickGuide);
            gpu.SetDepthWrite(true);
        }
        gpu.BindTarget(null);
        gpu.ResetState();
        _pickValid = true;
    }

    private GpuMesh? _pickGuide;

    public void Dispose()
    {
        foreach (var e in _meshes.Values) { _gpu.DeleteMesh(e.Tris); _gpu.DeleteMesh(e.Edges); }
        _meshes.Clear();
        foreach (var m in _overlayMeshes) _gpu.DeleteMesh(m.Mesh);
        _overlayMeshes.Clear();
        foreach (var e in _textures.Values) _gpu.DeleteTexture(e.Tex);
        _textures.Clear();
        foreach (var e in _decals.Values) _gpu.DeleteMesh(e.Mesh);
        _decals.Clear();
        foreach (var e in _sorted.Values) _gpu.DeleteMesh(e.Mesh);
        _sorted.Clear();
        foreach (var e in _caps.Values) if (e.Mesh != null) _gpu.DeleteMesh(e.Mesh);
        _caps.Clear();
        if (_color != null) _gpu.DeleteTarget(_color);
        if (_pick != null) _gpu.DeleteTarget(_pick);
    }

    // ---------------- shaders ----------------

    // Body vertex shader: world position and normal for lighting and the section clip, uvs, vertex colour, and the
    // face id (flat: taken from one vertex, not interpolated). mat3(uModel) as the normal matrix assumes no
    // non-uniform scale.
    private const string BodyVs = @"#version 330 core
layout(location=0) in vec3 aPos;
layout(location=1) in vec3 aNormal;
layout(location=2) in float aFace;
flat out float vFace;
layout(location=3) in vec2 aUV;
layout(location=4) in vec4 aColor;
layout(location=5) in vec2 aUV2;
uniform mat4 uMvp;
uniform mat4 uModel;
out vec3 vWorld;
out vec3 vNormal;
out vec2 vUV;
out vec2 vUV2;
out vec4 vColor;
void main(){
    vUV = aUV;
    vUV2 = aUV2;
    vColor = aColor;
    vFace = aFace;
    vec4 w = uModel * vec4(aPos,1.0);
    vWorld = w.xyz;
    vNormal = mat3(uModel) * aNormal;
    gl_Position = uMvp * vec4(aPos,1.0);
}";

    // Body fragment shader, in linear light: hemisphere ambient from the studio colours; two camera-fixed lights with
    // GGX specular (a microfacet distribution) and Schlick's Fresnel approximation; a fake studio reflection; clear
    // coat and emission. Then the selection tint and highlight, section hatching, a soft tone curve and sRGB encoding.
    private const string BodyFs = @"#version 330 core
in vec3 vWorld;
in vec3 vNormal;
in vec2 vUV;
in vec2 vUV2;
in vec4 vColor;
flat in float vFace;
uniform float uFaceFilter;
uniform float uClipOn;
uniform vec4 uClipPlane;
uniform float uHatch;
uniform vec3 uHatchDir;
uniform float uHatchSpacing;
out vec4 oColor;
uniform vec3 uUvRow0;
uniform vec3 uUvRow1;
uniform float uBaseUvSet;
uniform sampler2D uAoTex;
uniform sampler2D uEmTex;
uniform float uUseEm;
uniform float uEmUvSet;
uniform vec3 uEmRow0;
uniform vec3 uEmRow1;
uniform float uAoStrength;
uniform float uAoUvSet;
uniform vec3 uAoRow0;
uniform vec3 uAoRow1;
uniform sampler2D uBaseTex;
uniform float uUseTex;
uniform float uDecal;
uniform float uAlphaMode;   // 0 opaque, 1 mask, 2 blend
uniform float uAlphaCutoff;
uniform float uAlphaFactor;
uniform vec3 uEye;
uniform vec3 uKeyDir;
uniform vec3 uFillDir;
uniform vec4 uBase;
uniform float uMetal;
uniform float uRough;
uniform float uClearcoat;
uniform vec3 uEmission;
uniform vec3 uSky;
uniform vec3 uGround;
uniform vec4 uTint;
uniform float uHighlight;
uniform vec4 uHighlightColor;
uniform float uUnlit;

vec3 envColor(vec3 dir, float rough){
    float t = clamp(dir.z*0.5+0.5, 0.0, 1.0);
    vec3 studio = mix(uGround, uSky*1.25, smoothstep(0.35, 0.65, t));
    // Soft-box streaks for metals (fake reflections of the studio lights).
    float band = smoothstep(0.85, 0.98, 1.0-abs(dir.z-0.55)) * (1.0-rough);
    return studio + vec3(1.6)*band;
}
float ggx(float NdotH, float a){ float a2=a*a; float d=NdotH*NdotH*(a2-1.0)+1.0; return a2/(3.14159*d*d); }
vec3 toSrgb(vec3 c){ return mix(c*12.92, 1.055*pow(c, vec3(1.0/2.4))-0.055, step(0.0031308, c)); }

void main(){
    if (uFaceFilter > -1.5 && abs(vFace - uFaceFilter) > 0.5) discard;
    if (uClipOn > 0.5 && dot(vWorld, uClipPlane.xyz) - uClipPlane.w > 0.0) discard;
    vec3 N = normalize(vNormal);
    vec3 V = normalize(uEye - vWorld);
    if (dot(N,V) < 0.0) N = -N; // two-sided lighting for open shells
    vec3 buv = vec3(uBaseUvSet > 0.5 ? vUV2 : vUV, 1.0);
    vec4 tex = uUseTex > 0.5 ? texture(uBaseTex, vec2(dot(uUvRow0, buv), dot(uUvRow1, buv))) : vec4(1.0);
    float ao = 1.0;
    if (uAoStrength > 0.0)
    {
        vec3 auv = vec3(uAoUvSet > 0.5 ? vUV2 : vUV, 1.0);
        ao = 1.0 + uAoStrength * (texture(uAoTex, vec2(dot(uAoRow0, auv), dot(uAoRow1, auv))).r - 1.0);
    }
    vec3 base = uBase.rgb * tex.rgb * (uDecal > 0.5 ? vec3(1.0) : vColor.rgb);
    float alpha = uDecal > 0.5 ? uBase.a * tex.a : uBase.a;
    if (uDecal > 0.5 && alpha < 0.004) discard;
    if (uDecal < 0.5 && uAlphaMode > 0.5)
    {
        float cover = uAlphaFactor * tex.a * vColor.a;
        if (uAlphaMode < 1.5) { if (cover < uAlphaCutoff) discard; }
        else alpha *= cover;
    }
    if (uUnlit > 0.5)
    {
        // A data picture (a flow section, streamlines): its own colours, no light or shade, so a colour on screen is
        // the value its legend gives. A selection still tints it.
        vec3 plain = mix(base, uTint.rgb, uTint.a);
        plain = mix(plain, uHighlightColor.rgb, uHighlight);
        oColor = vec4(toSrgb(clamp(plain, 0.0, 1.0)), alpha);
        return;
    }
    float rough = uRough;
    float a = max(0.02, rough*rough);
    vec3 F0 = mix(vec3(0.04), base, uMetal);
    vec3 diffuseCol = base * (1.0-uMetal);
    vec3 col = vec3(0.0);
    // Hemisphere ambient.
    float hemi = N.z*0.5+0.5;
    col += diffuseCol * mix(uGround*1.1, uSky*1.1, hemi) * 0.9 * ao;
    // Two lights.
    // (Each entry set on its own line, not by an array constructor: some phones' shader compilers refuse
    // one with: no default precision defined for variable 'vec3[2]'.)
    vec3 Ls[2]; Ls[0] = uKeyDir; Ls[1] = uFillDir;
    float Is[2]; Is[0] = 1.9; Is[1] = 0.6;
    for (int i=0;i<2;i++){
        vec3 L = normalize(Ls[i]);
        float NdotL = max(dot(N,L),0.0);
        vec3 H = normalize(L+V);
        float NdotH = max(dot(N,H),0.0);
        // (pow of a negative base is undefined, and two unit vectors' dot product can come out a hair over 1:
        // desktop drivers answer with a number near 0, some phones' with no number at all, which shows as black
        // or white specks. So the base is kept from going below 0.)
        vec3 F = F0 + (1.0-F0)*pow(max(1.0-max(dot(H,V),0.0),0.0),5.0);
        float spec = ggx(NdotH, a) * 0.25;
        col += (diffuseCol*(1.0-F)*NdotL + F*spec*NdotL) * Is[i];
    }
    // Environment reflection.
    vec3 R = reflect(-V, N);
    float fres = pow(max(1.0-max(dot(N,V),0.0),0.0), 5.0);
    vec3 Fenv = F0 + (max(vec3(1.0-rough), F0)-F0)*fres;
    col += envColor(R, rough) * Fenv * mix(0.35, 1.0, uMetal) * ao;
    // Clear coat.
    col += envColor(R, 0.05) * (0.04 + 0.96*fres) * uClearcoat * 0.6;
    vec3 emission = uEmission;
    if (uUseEm > 0.5)
    {
        vec3 euv = vec3(uEmUvSet > 0.5 ? vUV2 : vUV, 1.0);
        emission *= texture(uEmTex, vec2(dot(uEmRow0, euv), dot(uEmRow1, euv))).rgb;
    }
    col += emission;
    col = mix(col, uTint.rgb*1.0, uTint.a);
    col = mix(col, uHighlightColor.rgb, uHighlight);
    if (uHatch > 0.5)
    {
        // 45° section hatching, about 9 px apart, anti-aliased.
        float h = dot(vWorld, uHatchDir) / uHatchSpacing;
        float f = fract(h);
        float dist = min(f, 1.0 - f);
        float w = max(fwidth(h), 1e-6);
        col *= mix(1.0, 0.45, 1.0 - smoothstep(w * 0.6, w * 1.6, dist));
    }
    // Gentle filmic shoulder then sRGB.
    col = col/(1.0+col*0.15);
    oColor = vec4(toSrgb(clamp(col,0.0,1.0)), alpha);
}";

    // Line shaders (edges, overlays): one colour; vClip is the signed distance to the section plane (> 0 is
    // discarded).
    private const string LineVs = @"#version 330 core
layout(location=0) in vec3 aPos;
layout(location=1) in float aId;
uniform mat4 uMvp;
uniform mat4 uModel;
uniform float uClipOn;
uniform vec4 uClipPlane;
out float vClip;
void main(){
    vClip = uClipOn > 0.5 ? dot((uModel * vec4(aPos,1.0)).xyz, uClipPlane.xyz) - uClipPlane.w : -1.0;
    gl_Position = uMvp * vec4(aPos,1.0);
}";

    private const string LineFs = @"#version 330 core
uniform vec4 uColor;
in float vClip;
out vec4 oColor;
void main(){ if (vClip > 0.0) discard; oColor = uColor; }";

    // Flat shaders (background, grid, guides): position and RGBA colour per vertex.
    private const string FlatVs = @"#version 330 core
layout(location=0) in vec3 aPos;
layout(location=1) in vec4 aColor;
uniform mat4 uMvp;
out vec4 vColor;
void main(){ vColor = aColor; gl_Position = uMvp * vec4(aPos,1.0); }";

    private const string FlatFs = @"#version 330 core
in vec4 vColor;
out vec4 oColor;
void main(){ oColor = vColor; }";

    // ID-buffer shaders: each fragment writes the packed pick id as four colour bytes. Faces use the body vertex
    // layout (face id in attribute 2), edges and guides the four-float line layout (id in attribute 1).
    private const string PickVs = @"#version 330 core
layout(location=0) in vec3 aPos;
layout(location=1) in float aA;
layout(location=2) in float aB;
uniform mat4 uMvp;
uniform mat4 uModel;
uniform int uKind;
uniform float uClipOn;
uniform vec4 uClipPlane;
flat out int vElem;
out float vClip;
void main(){
    vClip = uClipOn > 0.5 ? dot((uModel * vec4(aPos,1.0)).xyz, uClipPlane.xyz) - uClipPlane.w : -1.0;
    // Faces carry their id in attribute 2 (after the normal); edges/guides in attribute 1.
    vElem = uKind == 1 ? int(aB + 0.5) : int(aA + 0.5);
    gl_Position = uMvp * vec4(aPos,1.0);
}";

    private const string PickFs = @"#version 330 core
flat in int vElem;
in float vClip;
uniform int uKind;
uniform int uBody;
out vec4 oColor;
void main(){
    if (vElem < 0 || vClip > 0.0) discard;
    uint id = (uint(uKind) << 28u) | (uint(uBody & 4095) << 16u) | uint(vElem & 65535);
    oColor = vec4(float(id & 255u), float((id >> 8u) & 255u), float((id >> 16u) & 255u), float((id >> 24u) & 255u)) / 255.0;
}";
}
