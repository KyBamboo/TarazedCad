using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;

namespace TarazedCad.Core.IO;

/// <summary>Where the imported drawing is placed before offset/rotation/scale.</summary>
public enum DxfAnchor { File, BottomLeft, Center }

/// <summary>Mirror applied on export (e.g. to cut a part from its back side).</summary>
public enum DxfMirror { None, Horizontal, Vertical }

/// <summary>Placement of exported faces.</summary>
public enum DxfFaceAnchor
{
    /// <summary>Each face's bounding-box corner at (0, 0); several faces are laid out left to right.</summary>
    Corner,
    /// <summary>The face's own plane frame (origin = projection of the world origin onto the face plane).</summary>
    Face,
}

public sealed class DxfImportSettings
{
    /// <summary>"auto" (from the file) or a unit name (mm, cm, m, in, ft, mil, um).</summary>
    public string Units { get; set; } = "auto";
    /// <summary>Layer filter: comma-separated names/wildcards; '-NAME' excludes. Empty = all visible layers.</summary>
    public string Layers { get; set; } = "";
    public bool IncludeHiddenLayers { get; set; }
    /// <summary>Layers (wildcards) whose curves become construction geometry, e.g. "CENTER*, DIM*".</summary>
    public string ConstructionLayers { get; set; } = "";
    public DxfAnchor Anchor { get; set; } = DxfAnchor.File;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    /// <summary>Rotation about the anchor, degrees.</summary>
    public double RotationDeg { get; set; }
    public double Scale { get; set; } = 1;
    public double JoinTolerance { get; set; } = 0.01;
    public SketchJoinMode Join { get; set; } = SketchJoinMode.Merge;
    public bool ImportPoints { get; set; } = true;
    public bool RemoveDuplicates { get; set; } = true;
}

public sealed class DxfExportSettings
{
    public DxfVersion Version { get; set; } = DxfVersion.R2000;
    /// <summary>Output units (coordinates are scaled from mm).</summary>
    public DxfUnit Units { get; set; } = DxfUnit.Millimeters;
    /// <summary>Layer for profile curves (face export: outer boundaries).</summary>
    public string Layer { get; set; } = "0";
    /// <summary>Face export: layer of the inner loops (holes); empty = <see cref="Layer"/>.</summary>
    public string HoleLayer { get; set; } = "";
    public bool IncludeConstruction { get; set; }
    public string ConstructionLayer { get; set; } = "CONSTRUCTION";
    /// <summary>Sketch points not on any curve (hole centres...) as DXF POINTs.</summary>
    public bool IncludePoints { get; set; }
    public string PointLayer { get; set; } = "POINTS";
    public DxfMirror Mirror { get; set; } = DxfMirror.None;
    /// <summary>Chain connected lines and arcs into closed/open LWPOLYLINEs with bulges (still exact).</summary>
    public bool Polylines { get; set; }
    /// <summary>Also store the fit points of fit-point splines (the curve is always written as exact control points).</summary>
    public bool SplineFitPoints { get; set; }
    public DxfFaceAnchor FaceAnchor { get; set; } = DxfFaceAnchor.Corner;
    /// <summary>Gap between faces laid out side by side (mm).</summary>
    public double FaceGap { get; set; } = 10;
}

/// <summary>Result of importing a DXF into a sketch.</summary>
public sealed record DxfImportReport(DxfDrawing Drawing, SketchImportResult Result)
{
    public string Summary(string fileName)
    {
        var d = Drawing; var r = Result;
        var s = $"Imported {fileName} ({d.VersionName}, {DxfUnits.Symbol(d.Units)}{(d.UnitsSource == "default" ? " assumed" : d.UnitsSource == "override" ? "" : " from file")}): {r}";
        var skipped = new List<string>();
        if (d.Texts.Count > 0) skipped.Add($"{d.Texts.Count} text");
        foreach (var (k, v) in d.Skipped) if (!k.StartsWith('(')) skipped.Add($"{v} {k}");
        if (skipped.Count > 0) s += "; skipped " + string.Join(", ", skipped);
        return s;
    }

    /// <summary>Layers with model-space entity counts, e.g. "OUTLINE 12, HOLES 8, DIM 3 (off)".</summary>
    public string LayerSummary() => string.Join(", ", Drawing.Layers.Where(l => l.EntityCount > 0)
        .Select(l => $"{l.Name} {l.EntityCount}{(l.Frozen ? " (frozen)" : l.Off ? " (off)" : "")}"));
}

/// <summary>DXF ⇄ sketch and planar faces → DXF.</summary>
public static class DxfExchange
{
    // ------------------------------------------------------------------ import

    public static DxfDrawing Read(string path, DxfImportSettings s) => DxfReader.ReadFile(path, ReadOptions(s));
    public static DxfDrawing Read(byte[] bytes, DxfImportSettings s) => DxfReader.Read(bytes, ReadOptions(s));

    private static DxfReadOptions ReadOptions(DxfImportSettings s) => new()
    {
        Units = DxfUnits.Parse(s.Units),
        Layers = DxfReadOptions.ParseLayerList(s.Layers),
        IncludeHiddenLayers = s.IncludeHiddenLayers,
    };

    /// <summary>Placement transform: anchor → scale → rotate → offset.</summary>
    public static Affine2 Placement(DxfDrawing d, DxfImportSettings s)
    {
        if (!(s.Scale > 0) || !double.IsFinite(s.Scale)) throw new ArgumentException("Scale must be a positive number.");
        var b = d.Bounds();
        // Composed right to left: move the anchor point to the origin, scale, rotate about it, then offset.
        var anchor = b.IsEmpty ? Vec2d.Zero : s.Anchor switch { DxfAnchor.BottomLeft => b.Min, DxfAnchor.Center => b.Center, _ => Vec2d.Zero };
        return Affine2.Translation(new Vec2d(s.OffsetX, s.OffsetY)) * Affine2.Rotation(MathX.Rad(s.RotationDeg)) * Affine2.Scale(s.Scale) * Affine2.Translation(-anchor);
    }

    /// <summary>Reads nothing; adds an already-read drawing to a sketch with the placement and joining settings.</summary>
    public static DxfImportReport AddToSketch(SketchModel model, DxfDrawing d, DxfImportSettings s)
    {
        var m = Placement(d, s);
        var cons = DxfReadOptions.ParseLayerList(s.ConstructionLayers);
        bool IsConstruction(string layer) => cons.Any(p => Glob(p, layer));
        var curves = new List<SketchImportCurve>(d.Curves.Count);
        foreach (var c in d.Curves)
        {
            var g = DxfGeometry.Transform(c.Curve, m);
            if (g == null) continue;
            curves.Add(new SketchImportCurve { Curve = g, Construction = IsConstruction(c.Layer), FitPoints = c.FitPoints?.Select(m.Apply).ToList() });
        }
        // The join tolerance is given at drawing scale, so it is scaled with the drawing.
        var pts = s.ImportPoints ? d.Points.Select(p => m.Apply(p.Position)).ToList() : null;
        var res = SketchImporter.Import(model, curves, pts, new SketchImportOptions { JoinTolerance = s.JoinTolerance * Math.Max(1e-12, s.Scale), Join = s.Join, RemoveDuplicates = s.RemoveDuplicates });
        return new DxfImportReport(d, res);
    }

    // Case-insensitive wildcard match ('*' any run, '?' one character). Iterative with one backtrack point: on a
    // mismatch after a '*', the star is retried one character further into the text (linear for typical patterns).
    private static bool Glob(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
            else if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    // ------------------------------------------------------------------ export

    // Model millimetres → output units, after the optional mirror (applied first, about the sketch origin).
    private static Affine2 OutputMap(DxfExportSettings s)
    {
        double k = s.Units == DxfUnit.Unitless ? 1 : 1 / DxfUnits.ToMillimeters(s.Units);
        var mir = s.Mirror switch { DxfMirror.Horizontal => Affine2.Scale(-1, 1), DxfMirror.Vertical => Affine2.Scale(1, -1), _ => Affine2.Identity };
        return Affine2.Scale(k) * mir;
    }

    private static DxfWriter NewWriter(DxfExportSettings s)
    {
        var w = new DxfWriter(s.Version, s.Units);
        w.AddLayer(s.Layer, DxfColors.White);
        if (!string.IsNullOrWhiteSpace(s.HoleLayer)) w.AddLayer(s.HoleLayer, DxfColors.Green);
        return w;
    }

    /// <summary>
    /// A sketch as DXF: lines, arcs, circles, ellipses and splines exactly (fit-point splines as their exact control-point
    /// form). Construction geometry and free points optionally, on their own layers.
    /// </summary>
    public static DxfWriter ExportSketch(SketchModel model, DxfExportSettings s, DxfWriter? into = null)
    {
        var w = into ?? NewWriter(s);
        var map = OutputMap(s);
        if (s.IncludeConstruction) w.AddLayer(s.ConstructionLayer, DxfColors.Gray, DxfLinetypes.Dashed);
        var normal = new List<Curve2d>();
        foreach (var c in model.Curves)
        {
            if (c.Construction && !s.IncludeConstruction) continue;
            Curve2d g;
            try { g = model.ToCurve2d(c); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or KeyNotFoundException) { continue; }
            var t = DxfGeometry.Transform(g, map);
            if (t == null) continue;
            if (c.Construction) { w.Curve(t, DxfStyle.OnLayer(s.ConstructionLayer)); continue; }
            if (s.SplineFitPoints && c.Type == SkCurveType.Spline && c.Nurbs == null && t is SplineSeg2d sp)
            {
                w.Spline(sp, c.PointIds.Select(id => map.Apply(model.Point(id).Position)).ToList(), DxfStyle.OnLayer(s.Layer));
                continue;
            }
            normal.Add(t);
        }
        WriteCurves(w, normal, DxfStyle.OnLayer(s.Layer), s.Polylines);
        if (s.IncludePoints)
        {
            var used = new HashSet<int>(model.Curves.SelectMany(c => c.PointIds));
            var free = model.Points.Where(p => !used.Contains(p.Id)).ToList();
            if (free.Count > 0) w.AddLayer(s.PointLayer, DxfColors.Red);
            foreach (var p in free) w.Point(map.Apply(p.Position), DxfStyle.OnLayer(s.PointLayer));
        }
        return w;
    }

    /// <summary>Writes curves; with <paramref name="polylines"/>, chains of touching lines/arcs become (LW)POLYLINEs with bulges.</summary>
    public static void WriteCurves(DxfWriter w, IReadOnlyList<Curve2d> curves, DxfStyle style, bool polylines)
    {
        if (!polylines) { foreach (var c in curves) w.Curve(c, style); return; }
        var chainable = curves.Where(c => c is LineSeg2d or ArcSeg2d).ToList();
        foreach (var c in curves.Where(c => c is not (LineSeg2d or ArcSeg2d))) w.Curve(c, style);
        foreach (var chain in Chains(chainable))
        {
            if (chain.Count == 1 && !chain[0].IsClosed) { w.Curve(chain[0], style); continue; }
            bool closed = chain.Count > 1 && chain[0].Start.ApproxEquals(chain[^1].End, Tol(chain));
            // Each vertex carries the bulge of the segment that starts there (DXF: bulge = tan(sweep / 4), 0 for a
            // straight segment, negative for clockwise); an open polyline gets a final vertex at the chain's end.
            var verts = chain.Select(c => new DxfVertex(c.Start, c is ArcSeg2d a ? DxfGeometry.Bulge(a.Sweep) : 0)).ToList();
            if (!closed) verts.Add(new DxfVertex(chain[^1].End));
            w.Polyline(verts, closed, style);
        }
    }

    private static double Tol(IEnumerable<Curve2d> cs)
    {
        var b = Box2d.Empty; foreach (var c in cs) b.Add(c.Start);
        return Math.Max(1e-9, b.Size.Length * 1e-9);
    }

    /// <summary>Orders touching curves head to tail (reversing where needed); greedy, deterministic.</summary>
    internal static List<List<Curve2d>> Chains(List<Curve2d> curves)
    {
        // End points go into a hash grid of cells 4·tol wide, so finding the curve that continues a chain looks at the
        // 3×3 neighbouring cells only. Removed curves have n.List == null and are skipped.
        double tol = Tol(curves);
        var left = new LinkedList<Curve2d>(curves);
        var grid = new Dictionary<(long, long), List<LinkedListNode<Curve2d>>>();
        double cell = Math.Max(tol * 4, 1e-9);
        (long, long) K(Vec2d p) => ((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell));
        for (var n = left.First; n != null; n = n.Next)
            foreach (var p in new[] { n.Value.Start, n.Value.End })
            {
                if (!grid.TryGetValue(K(p), out var l)) grid[K(p)] = l = new();
                l.Add(n);
            }
        LinkedListNode<Curve2d>? Take(Vec2d p)
        {
            var (cx, cy) = K(p);
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (grid.TryGetValue((cx + dx, cy + dy), out var l))
                        foreach (var n in l)
                            if (n.List != null && (n.Value.Start.ApproxEquals(p, tol) || n.Value.End.ApproxEquals(p, tol))) return n;
            return null;
        }
        var chains = new List<List<Curve2d>>();
        while (left.First is { } first)
        {
            left.Remove(first);
            var chain = new List<Curve2d> { first.Value };
            while (Take(chain[^1].End) is { } n)
            {
                left.Remove(n);
                chain.Add(n.Value.Start.ApproxEquals(chain[^1].End, tol) ? n.Value : n.Value.Reversed());
            }
            while (Take(chain[0].Start) is { } n)
            {
                left.Remove(n);
                chain.Insert(0, n.Value.End.ApproxEquals(chain[0].Start, tol) ? n.Value : n.Value.Reversed());
            }
            chains.Add(chain);
        }
        return chains;
    }

    /// <summary>
    /// A sheet metal flat pattern as a cutting drawing: the outline and every hole on the layer OUTLINE, the bend
    /// lines on BEND_UP and BEND_DOWN (the sheet is seen from its top face; "up" folds toward the viewer). The
    /// pattern's lower left corner is put at the origin. Lines, arcs and circles are written as such.
    /// </summary>
    public static DxfWriter ExportFlatPattern(Sheet.FlatPattern flat, DxfExportSettings s)
    {
        var w = new DxfWriter(s.Version, s.Units);
        w.AddLayer("OUTLINE", DxfColors.White);
        w.AddLayer("BEND_UP", DxfColors.Green);
        w.AddLayer("BEND_DOWN", DxfColors.Red);
        var map = OutputMap(s) * Affine2.Translation(new Vec2d(-flat.Bounds.Min.X, -flat.Bounds.Min.Y));
        var outline = DxfStyle.OnLayer("OUTLINE");
        foreach (var r in flat.Regions)
            foreach (var loop in new[] { r.Outer }.Concat(r.Holes))
                WriteCurves(w, loop.Segments.Select(c => DxfGeometry.Transform(c, map)).Where(c => c != null).Cast<Curve2d>().ToList(), outline, s.Polylines);
        // A bend line is written where there is sheet under it: in pieces where cuts cross the bend.
        foreach (var b in flat.Bends)
            foreach (var piece in b.Pieces)
                w.Curve(DxfGeometry.Transform(new LineSeg2d(piece.A, piece.B), map)!, DxfStyle.OnLayer(b.Up ? "BEND_UP" : "BEND_DOWN"));
        return w;
    }

    /// <summary>
    /// Planar face profiles as DXF: outer loops on <see cref="DxfExportSettings.Layer"/>, holes on
    /// <see cref="DxfExportSettings.HoleLayer"/>, each face in its own 2D frame.
    /// </summary>
    public static DxfWriter ExportFaces(IReadOnlyList<PlanarProfile> faces, DxfExportSettings s)
    {
        var w = NewWriter(s);
        var map = OutputMap(s);
        var outer = DxfStyle.OnLayer(s.Layer);
        var hole = DxfStyle.OnLayer(string.IsNullOrWhiteSpace(s.HoleLayer) ? s.Layer : s.HoleLayer);
        double x = 0;
        foreach (var prof in faces)
        {
            var loops = prof.Regions.SelectMany(r => new[] { (Loop: r.Outer, Hole: false) }.Concat(r.Holes.Select(h => (Loop: h, Hole: true)))).ToList();
            var mapped = loops.Select(l => (Segs: l.Loop.Segments.Select(c => DxfGeometry.Transform(c, map)).Where(c => c != null).Cast<Curve2d>().ToList(), l.Hole)).ToList();
            var shift = Affine2.Identity;
            if (s.FaceAnchor == DxfFaceAnchor.Corner)
            {
                var b = Box2d.Empty;
                foreach (var (segs, _) in mapped) foreach (var c in segs) b.Add(c.Bounds());
                if (b.IsEmpty) continue;
                shift = Affine2.Translation(new Vec2d(x - b.Min.X, -b.Min.Y));
                double gap = s.FaceGap * (s.Units == DxfUnit.Unitless ? 1 : 1 / DxfUnits.ToMillimeters(s.Units));
                x += b.Size.X + gap;
            }
            foreach (var (segs, isHole) in mapped)
            {
                var moved = segs.Select(c => DxfGeometry.Transform(c, shift)!).ToList();
                WriteCurves(w, moved, isHole ? hole : outer, s.Polylines);
            }
        }
        return w;
    }

    /// <summary>
    /// Expresses a face profile in the face's canonical 2D frame: normal = the face plane normal, X from
    /// <see cref="Frame3d.FromNormal"/>, origin = projection of the world origin. Both kernels then agree.
    /// </summary>
    public static PlanarProfile CanonicalFrame(PlanarProfile p)
    {
        var f = p.Plane; var n = f.ZDir.Normalized();
        var canon = Frame3d.FromNormal(n * Vec3d.Dot(n, f.Origin), n);
        // 2D map from the profile frame into the canonical one (a rotation + translation).
        var o = canon.ToLocal(f.PointAt(Vec2d.Zero)); var ex = canon.ToLocal(f.PointAt(Vec2d.UnitX)) - o; var ey = canon.ToLocal(f.PointAt(Vec2d.UnitY)) - o;
        var m = new Affine2(ex.X, ey.X, ex.Y, ey.Y, o.X, o.Y);
        if (m.IsIdentity || (Math.Abs(m.A - 1) < 1e-15 && Math.Abs(m.D - 1) < 1e-15 && Math.Abs(m.B) < 1e-15 && Math.Abs(m.C) < 1e-15 && Math.Abs(m.Tx) < 1e-12 && Math.Abs(m.Ty) < 1e-12)) return new PlanarProfile(canon, p.Regions);
        Loop2d L(Loop2d l) => new(l.Segments.Select(c => DxfGeometry.Transform(c, m) ?? c).ToList());
        return new PlanarProfile(canon, p.Regions.Select(r => new Region2d(L(r.Outer), r.Holes.Select(L).ToList())).ToList());
    }

    /// <summary>
    /// The mesh kernel returns face boundaries as polylines. Where its own edge classification marks a boundary edge of
    /// the face as a circle (centre, radius, axis along the face normal), runs of loop vertices on that circle with
    /// tessellation-sized steps become exact arcs, and loops entirely on it become circles. Polygons (larger steps) stay.
    /// </summary>
    public static PlanarProfile RecoverArcs(PlanarProfile p, ShapeMesh mesh, int face)
    {
        // Candidate circles: the face's circular edges whose axis is along the face normal, in face (u, v) coordinates,
        // without duplicates.
        var f = p.Plane; var n = f.ZDir.Normalized();
        var circles = new List<(Vec2d C, double R)>();
        foreach (var e in mesh.Edges)
        {
            if (e.Kind != CurveKind.Circle || (e.FaceA != face && e.FaceB != face) || !(e.Radius > 0)) continue;
            if (Math.Abs(Math.Abs(Vec3d.Dot(e.Direction.Normalized(), n)) - 1) > 1e-6) continue;
            var c = f.ToLocal(e.Origin);
            if (!circles.Any(x => x.C.ApproxEquals(c, 1e-9 * Math.Max(1, e.Radius)) && Math.Abs(x.R - e.Radius) <= 1e-9 * Math.Max(1, e.Radius))) circles.Add((c, e.Radius));
        }
        if (circles.Count == 0) return p;
        Loop2d Fix(Loop2d loop)
        {
            if (!loop.Segments.All(s => s is LineSeg2d)) return loop;
            var v = loop.Segments.Select(s => s.Start).ToList();
            int nv = v.Count;
            foreach (var (c, r) in circles)
            {
                double tol = Math.Max(1e-7, r * 1e-6);
                bool On(int i) => Math.Abs(Vec2d.Distance(v[(i % nv + nv) % nv], c) - r) <= tol;
                // "On" the circle within 1 ppm of r (at least 0.1 µm); a step of at most 15.5° is tessellation-sized,
                // larger steps belong to a real polygon (a hexagon's corners also lie on a circle).
                bool Step(int i) => Math.Abs(MathX.WrapAngleSigned((v[(i + 1) % nv] - c).Angle - (v[i % nv] - c).Angle)) <= MathX.Rad(15.5);
                if (Enumerable.Range(0, nv).All(i => On(i) && Step(i)) && nv >= 8)
                {
                    var sign = Math.Sign(Polygon2d.SignedArea(v));
                    return new Loop2d(new CircleSeg2d(c, r, (v[0] - c).Angle, sign < 0));
                }
            }
            // Partial arcs: maximal runs of segments with both ends on one circle and small steps.
            var segs = new List<Curve2d>();
            int start = 0;
            for (int i = 0; i < nv; i++) if (!RunMember(i)) { start = i; break; }
            bool RunMember(int i) => circles.Any(cr => Math.Abs(Vec2d.Distance(v[i % nv], cr.C) - cr.R) <= Math.Max(1e-7, cr.R * 1e-6)
                && Math.Abs(Vec2d.Distance(v[(i + 1) % nv], cr.C) - cr.R) <= Math.Max(1e-7, cr.R * 1e-6));
            int k = 0;
            while (k < nv)
            {
                int i = (start + k) % nv;
                // Longest run from i on one circle.
                (Vec2d C, double R)? best = null; int bestLen = 0;
                foreach (var (c, r) in circles)
                {
                    double tol = Math.Max(1e-7, r * 1e-6);
                    int len = 0;
                    while (k + len < nv)
                    {
                        int a = (i + len) % nv, b = (a + 1) % nv;
                        if (Math.Abs(Vec2d.Distance(v[a], c) - r) > tol || Math.Abs(Vec2d.Distance(v[b], c) - r) > tol) break;
                        if (Math.Abs(MathX.WrapAngleSigned((v[b] - c).Angle - (v[a] - c).Angle)) > MathX.Rad(15.5)) break;
                        len++;
                    }
                    if (len > bestLen) { bestLen = len; best = (c, r); }
                }
                if (best is { } bc && bestLen >= 2)
                {
                    double sweep = 0;
                    for (int j = 0; j < bestLen; j++) sweep += MathX.WrapAngleSigned((v[(i + j + 1) % nv] - bc.C).Angle - (v[(i + j) % nv] - bc.C).Angle);
                    segs.Add(new ArcSeg2d(bc.C, bc.R, (v[i] - bc.C).Angle, sweep));
                    k += bestLen;
                }
                else { segs.Add(loop.Segments[i]); k++; }
            }
            // Lines meet the recovered arcs exactly (arc end points are on the true circle).
            for (int j = 0; j < segs.Count; j++)
            {
                var nx = (j + 1) % segs.Count;
                if (segs[j] is ArcSeg2d a && segs[nx] is LineSeg2d l1) segs[nx] = new LineSeg2d(a.End, l1.B);
                if (segs[nx] is ArcSeg2d b && segs[j] is LineSeg2d l2) segs[j] = new LineSeg2d(l2.A, b.Start);
            }
            return new Loop2d(segs);
        }
        return new PlanarProfile(f, p.Regions.Select(r => new Region2d(Fix(r.Outer), r.Holes.Select(Fix).ToList())).ToList());
    }
}
