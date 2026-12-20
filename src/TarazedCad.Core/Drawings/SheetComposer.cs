using System.Globalization;
using TarazedCad.Core.Session;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>Evaluated dimension: measured value, display text, whether its references were found.</summary>
public sealed record DimResult(string Id, double Value, string Text, bool Dangling, Box2d Bounds);

/// <summary>What the composer placed on a sheet (for the editor: picking, snapping, dragging).</summary>
public sealed class SheetLayout
{
    public Dictionary<string, PlacedView> Views { get; init; } = new();
    public Dictionary<string, DimResult> Dimensions { get; } = new();
    public Dictionary<string, Box2d> Notes { get; } = new();
    /// <summary>Feature control frames and datum symbols: extent and the attachment point their offset is measured from.</summary>
    public Dictionary<string, Box2d> Annotations { get; } = new();
    public Dictionary<string, Vec2d> AnnotationBases { get; } = new();
    /// <summary>Sheet position of each frame's upper left corner and each datum's letter box centre.</summary>
    public Dictionary<string, Vec2d> AnnotationPositions { get; } = new();
    /// <summary>Text and leader geometry of each dimension (what GD&amp;T attaches to).</summary>
    public Dictionary<string, DimAnchors> DimensionAnchors { get; } = new();
    public List<string> Problems { get; } = new();
    public Box2d Frame { get; set; }
    public Box2d TitleBlock { get; set; } = Box2d.Empty;
    public bool Computing => Views.Values.Any(v => v.Computing);
}

/// <summary>Finds the view geometry a <see cref="DimRef"/> points at (by body and index, else by its world hint).</summary>
public static class RefResolver
{
    /// <summary>
    /// Search radius for re-finding geometry: 5 % of the model's bounding-box diagonal, at least 0.05 mm.
    /// </summary>
    private static double Tol(ViewGeometry g) => Math.Max(1, g.WorldBounds.IsEmpty ? 1 : g.WorldBounds.Diagonal) * 0.05;

    private static bool Parallel(HlrEdgeInfo x, Vec3d dir)
    {
        var d = x.End3 - x.Start3;
        return d.Length > 1e-9 && Math.Abs(Vec3d.Dot(d.Normalized(), dir)) > 0.99;
    }

    /// <summary>
    /// The candidate nearest where the reference should be — its creation point, else the same place relative to the
    /// bodies' bounding box — accepted only when clearly nearer than every other candidate position (half the distance or
    /// less) and within a quarter of the model size. Otherwise the reference counts as lost.
    /// </summary>
    private static bool Unambiguous<T>(ViewGeometry g, DimRef r, IEnumerable<(Vec3d P3, T Item)> candidates, out T item)
    {
        item = default!;
        var list = candidates.ToList();
        var targets = new List<Vec3d> { r.Hint };
        if (r.HintRel is { } rel && !g.WorldBounds.IsEmpty) targets.Insert(0, DimRef.Absolute(g.WorldBounds, rel));
        foreach (var target in targets)
        {
            var ordered = list.Select(c => (D: Vec3d.Distance(c.P3, target), c.P3, c.Item)).OrderBy(c => c.D).ToList();
            if (ordered.Count == 0 || ordered[0].D > 5 * Tol(g)) continue;
            var first = ordered[0];
            double second = ordered.Where(c => Vec3d.Distance(c.P3, first.P3) > 1e-6).Select(c => c.D).DefaultIfEmpty(double.MaxValue).First();
            if (first.D < 0.5 * second || first.D < 1e-6) { item = first.Item; return true; }
        }
        return false;
    }

    /// <summary>
    /// An edge found by its index is the referenced one only if it runs the way the referenced edge did (circles: the same
    /// axis). Suppressed or added features renumber edges (configurations); a mismatch falls back to the hint search,
    /// which flags the reference when nothing is there, instead of measuring another edge.
    /// </summary>
    private static bool SameDirection(HlrEdgeInfo e, DimRef r, bool axis = false)
    {
        if (r.HintDir.IsZero()) return true;
        var h = r.HintDir.Normalized();
        // Centre references store a circle's axis; vertex and edge references the edge's chord (arcs included).
        if (axis) return Math.Abs(Vec3d.Dot(e.Axis3, h)) > 0.999;
        var d = e.End3 - e.Start3;
        return d.Length < 1e-9 || Math.Abs(Vec3d.Dot(d.Normalized(), h)) > 0.99;
    }

    /// <summary>View-plane point of a vertex, circle centre, point or edge midpoint. False when it no longer exists (the hint is returned).</summary>
    public static bool TryPoint(PlacedView pv, DimRef r, out Vec2d q)
    {
        q = pv.Frame.Project(r.Hint);
        if (r.Kind == DimRefKind.Point) { q = r.Point; return true; }
        var g = pv.Geometry;
        if (g == null) return false;
        int bi = g.BodyIndex(r.Body);
        switch (r.Kind)
        {
            case DimRefKind.Vertex:
                {
                    var e = bi >= 0 ? g.Hlr.FindEdge(bi, r.Index) : null;
                    if (e != null && (e.Closed || r.End is 0 or 1) && SameDirection(e, r))
                    {
                        // The edge with that number runs the right way. It is taken, unless its end is somewhere else
                        // while a corner still sits exactly where the reference was made: then the edges were only
                        // renumbered (a feature suppressed in this configuration) and that corner is the one meant.
                        var at = r.End == 1 ? e.End3 : e.Start3;
                        double exact = 1e-6 * Math.Max(1, g.WorldBounds.IsEmpty ? 1 : g.WorldBounds.Diagonal);
                        bool stillThere = Vec3d.Distance(at, r.Hint) > exact && !e.Closed
                            && g.Hlr.Edges.Any(x => x.Body == bi && (Vec3d.Distance(x.Start3, r.Hint) <= exact || Vec3d.Distance(x.End3, r.Hint) <= exact));
                        if (!stillThere) { q = r.End == 1 ? e.End : e.Start; return true; }
                    }
                    // Renumbered: nearest edge end to the hint.
                    double best = Tol(g); bool found = false;
                    foreach (var x in g.Hlr.Edges.Where(x => bi < 0 || x.Body == bi))
                        foreach (var (p3, p2) in new[] { (x.Start3, x.Start), (x.End3, x.End) })
                        {
                            var dd = Vec3d.Distance(p3, r.Hint);
                            if (dd < best) { best = dd; q = p2; found = true; }
                        }
                    if (found || r.HintDir.IsZero()) return found;
                    // The vertex also moved (a parameter changed too): an end of an edge running the same way, at the
                    // position the reference had relative to the part's size, when that is unambiguous.
                    var hd = r.HintDir.Normalized();
                    var ends = g.Hlr.Edges.Where(x => (bi < 0 || x.Body == bi) && !x.Closed && Parallel(x, hd))
                        .SelectMany(x => new[] { (x.Start3, x.Start), (x.End3, x.End) });
                    if (Unambiguous(g, r, ends, out var hit)) { q = hit; return true; }
                    return false;
                }
            case DimRefKind.Center:
                {
                    if (TryCircle(pv, r, out var c)) { q = c.Center; return true; }
                    return false;
                }
            case DimRefKind.Edge:
                {
                    if (TryLine(pv, r, out var a, out var b)) { q = (a + b) * 0.5; return true; }
                    return false;
                }
            case DimRefKind.Silhouette:
                {
                    if (TryLine(pv, r, out var a, out var b)) { q = (a + b) * 0.5; return true; }
                    return false;
                }
        }
        return false;
    }

    public static bool TryCircle(PlacedView pv, DimRef r, out HlrEdgeInfo circle)
    {
        circle = null!;
        var g = pv.Geometry;
        if (g == null) return false;
        int bi = g.BodyIndex(r.Body);
        var e = bi >= 0 ? g.Hlr.FindEdge(bi, r.Index) : null;
        if (e != null && e.Kind == CurveKind.Circle && SameDirection(e, r, axis: true)) { circle = e; return true; }
        double best = Tol(g);
        foreach (var x in g.Hlr.Edges.Where(x => x.Kind == CurveKind.Circle && (bi < 0 || x.Body == bi)))
        {
            if (!r.HintDir.IsZero() && Math.Abs(Vec3d.Dot(x.Axis3, r.HintDir.Normalized())) < 0.999) continue;
            var d = Vec3d.Distance(x.Center3, r.Hint);
            if (d < best) { best = d; circle = x; }
        }
        if (circle != null || r.HintRel == null) return circle != null;
        var axis = r.HintDir.IsZero() ? Vec3d.Zero : r.HintDir.Normalized();
        var circles = g.Hlr.Edges.Where(x => x.Kind == CurveKind.Circle && (bi < 0 || x.Body == bi) && (axis.IsZero() || Math.Abs(Vec3d.Dot(x.Axis3, axis)) > 0.999))
            .Select(x => (x.Center3, x));
        if (Unambiguous(g, r, circles, out var c2)) { circle = c2; return true; }
        return false;
    }

    /// <summary>
    /// A fold dimension's two view-plane points: <paramref name="q1"/> the picked edge's start, <paramref name="q2"/> the
    /// point square across from it on the fold's bend line (both lines run the same way); and whether the fold is up.
    /// Every fold measured from one edge starts at the same point, so they stack as baseline dimensions. False when
    /// the edge or the bend line is gone, or they no longer run the same way (within a degree).
    /// </summary>
    public static bool TryFold(PlacedView pv, DrawingDimension dim, out Vec2d q1, out Vec2d q2, out bool up)
    {
        q1 = q2 = default; up = true;
        if (dim.Refs.Count < 2 || pv.Geometry == null) return false;
        var br = dim.Refs[1];
        bool lineOk = TryLine(pv, dim.Refs[0], out var a, out var b);
        q1 = a;
        var pieces = pv.Geometry.BendLines.Where(l => l.Body == br.Body && l.Bend == br.Index).ToList();
        if (pieces.Count == 0)
        {
            // Gone (or renumbered): the stored middle stands in, so the dimension is drawn where it was, flagged.
            q2 = pv.Frame.Project(br.Hint);
            return false;
        }
        var l0 = pieces[0];
        up = l0.Up;
        var u = l0.B - l0.A;
        if (u.Length < 1e-12) return false;
        u = u.Normalized();
        // The foot of the edge's start on the bend line.
        q2 = l0.A + u * Vec2d.Dot(q1 - l0.A, u);
        var ed = b - a;
        if (!lineOk || ed.Length < 1e-12) return false;
        return Math.Abs(Vec2d.Cross(ed.Normalized(), u)) < Math.Sin(Math.PI / 180);
    }

    /// <summary>A straight edge or silhouette as two view-plane points.</summary>
    public static bool TryLine(PlacedView pv, DimRef r, out Vec2d a, out Vec2d b)
    {
        a = b = pv.Frame.Project(r.Hint);
        var g = pv.Geometry;
        if (g == null) return false;
        int bi = g.BodyIndex(r.Body);
        if (r.Kind == DimRefKind.Silhouette)
        {
            var hint = a;
            var s = g.Hlr.Silhouettes.FirstOrDefault(x => x.Body == bi && x.Face == r.Index && x.Side == r.End)
                    ?? g.Hlr.Silhouettes.Where(x => bi < 0 || x.Body == bi).OrderBy(x => Vec2d.Distance((x.Start + x.End) * 0.5, hint)).FirstOrDefault(x => Vec2d.Distance((x.Start + x.End) * 0.5, hint) < Tol(g));
            if (s == null) return false;
            a = s.Start; b = s.End; return true;
        }
        var e = bi >= 0 ? g.Hlr.FindEdge(bi, r.Index) : null;
        if (e != null && e.Kind == CurveKind.Line && SameDirection(e, r)) { a = e.Start; b = e.End; return true; }
        double best = Tol(g); HlrEdgeInfo? hit = null;
        foreach (var x in g.Hlr.Edges.Where(x => x.Kind == CurveKind.Line && (bi < 0 || x.Body == bi)))
        {
            var dir = (x.End3 - x.Start3).Normalized();
            if (!r.HintDir.IsZero() && Math.Abs(Vec3d.Dot(dir, r.HintDir.Normalized())) < 0.99) continue;
            var d = Vec3d.Distance((x.Start3 + x.End3) * 0.5, r.Hint);
            if (d < best) { best = d; hit = x; }
        }
        if (hit == null && r.HintRel != null && !r.HintDir.IsZero())
        {
            var hd = r.HintDir.Normalized();
            var lines = g.Hlr.Edges.Where(x => x.Kind == CurveKind.Line && (bi < 0 || x.Body == bi) && Parallel(x, hd)).Select(x => ((x.Start3 + x.End3) * 0.5, x));
            if (Unambiguous(g, r, lines, out var h2)) hit = h2;
        }
        if (hit == null) return false;
        a = hit.Start; b = hit.End; return true;
    }
}

/// <summary>Builds the vector graphics of a sheet: frame, zones, title block, notes, views and annotations.</summary>
public static class SheetComposer
{
    public const double Margin = 10, TitleWidth = 180, TitleHeight = 48;

    public static SheetGraphics Compose(CadSession s, DrawingSheet sheet, bool wait, out SheetLayout layout)
    {
        var d = s.Doc.Drawing;
        var engine = DrawingEngine.For(s);
        var (W, H) = sheet.Paper;
        var g = new SheetGraphics { Width = W, Height = H, Name = sheet.Name };
        var placed = engine.Place(d, sheet, wait);
        layout = new SheetLayout { Views = placed };
        var st = d.Settings;
        double sheetScale = SheetScale(sheet, placed);
        int sheetIndex = Math.Max(0, d.Sheets.IndexOf(sheet));

        // ---- frame, zones, title block, notes ----
        // ISO sheets keep a 20 mm filing margin on the left (ISO 5457); ANSI sheets use the 10 mm margin all round.
        double left = sheet.IsAnsi ? Margin : (sheet.Size <= SheetSize.A0 ? 20 : Margin);
        var fmin = new Vec2d(left, Margin); var fmax = new Vec2d(W - Margin, H - Margin);
        layout.Frame = new Box2d(fmin, fmax);
        g.Rect(fmin, fmax, LineClass.Border, "frame");
        if (st.Zones) Zones(g, sheet, fmin, fmax);
        if (sheet.TitleBlock)
        {
            var tb = TitleBlock(g, s, d, sheet, sheetIndex, sheetScale, fmax.X, fmin.Y);
            layout.TitleBlock = tb;
            if (st.NotesBlock) NotesBlock(g, d, fmin.X, fmin.Y, tb.Min.X - fmin.X - 8);
        }

        // ---- views ----
        foreach (var pv in placed.Values) DrawView(g, d, sheet, pv, placed, sheetScale, layout);

        // ---- dimensions ----
        var callouts = sheet.Dimensions.Any(x => x.Kind == DimensionKind.HoleCallout) ? HoleCallouts.All(s, st) : new List<HoleCalloutRecord>();
        // A datum symbol on a leader dimension sits on its shoulder: make that long enough for the triangle.
        var datumDims = sheet.Datums.Where(x => x.DimensionId != null).Select(x => x.DimensionId!).ToHashSet();
        foreach (var dim in sheet.Dimensions)
        {
            if (!placed.TryGetValue(dim.ViewId, out var pv)) { layout.Problems.Add($"{dim.Id}: view {dim.ViewId} is missing"); continue; }
            if (pv.Geometry == null) continue;
            var tag = "dim:" + dim.Id;
            int before = g.Items.Count;
            double shoulder = datumDims.Contains(dim.Id) ? Math.Max(3, 1.6 * st.TextHeight + 1) : 3;
            var r = DrawDimension(g, d, pv, dim, callouts, tag, shoulder);
            // A dimension whose view turned or changed side and no longer shows what it measures is lost, not re-measured.
            bool turnedAway = !DimensionAxes.StillMeasures(pv.Frame, dim);
            if (turnedAway) r = r with { Dangling = true };
            var b = Box2d.Empty; var label = Box2d.Empty;
            for (int i = before; i < g.Items.Count; i++)
            {
                var ib = SheetGraphics.ItemBounds(g.Items[i]);
                b.Add(ib);
                if (g.Items[i] is SheetText) label.Add(ib);
            }
            if (r.Dangling && !label.IsEmpty)
            {
                // Printed too: a stale value must not pass for a measured one.
                g.Text(new Vec2d(label.Max.X + 0.8, label.Max.Y), "LOST REF", st.TextHeight * 0.6, TextH.Left, TextV.Top, 0, tag, LineClass.Dimension);
                b.Add(SheetGraphics.ItemBounds(g.Items[^1]));
            }
            layout.Dimensions[dim.Id] = r with { Bounds = b };
            layout.DimensionAnchors[dim.Id] = Anchors(pv, dim, st, label, shoulder);
            if (turnedAway) layout.Problems.Add($"Dimension {dim.Id}: its view now shows another side, where what it measured does not lie across the sheet");
            else if (r.Dangling) layout.Problems.Add($"Dimension {dim.Id} lost its reference ({string.Join(", ", dim.Refs)})");
        }

        // ---- GD&T: feature control frames, then datum feature symbols ----
        var defined = d.Sheets.SelectMany(x => x.Datums).Select(x => x.Letter.Trim().ToUpperInvariant()).ToHashSet();
        foreach (var f in sheet.FeatureControls)
        {
            // Datum references (common datums "A-B" count each letter) must be defined by a datum feature symbol.
            foreach (var letter in f.DatumsOf(1).Concat(f.Rows == FcfRows.Single ? Enumerable.Empty<(string, MaterialCondition)>() : f.DatumsOf(2))
                         .SelectMany(x => x.Item1.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Distinct())
                if (!defined.Contains(letter)) layout.Problems.Add($"Feature control frame {f.Id} references datum {letter}, which no datum feature symbol defines");
            var tag = "gdt:" + f.Id;
            var L = GdtGraphics.Measure(f, st, st.TextHeight);
            var tl = GdtPlacement.Frame(f, L, placed, layout.DimensionAnchors, out var basePoint, out var leader, out var dangling);
            int before = g.Items.Count;
            GdtGraphics.DrawFrame(g, f, st, tl, st.TextHeight, tag);
            if (leader is { } ld)
            {
                g.Line(ld.Start, ld.Elbow, LineClass.Dimension, tag);
                g.Line(ld.Elbow, ld.Tip, LineClass.Dimension, tag);
                g.Arrow(ld.Tip, ld.Tip - ld.Elbow, st.ArrowSize, tag);
            }
            if (dangling) g.Text(new Vec2d(tl.X + L.Width + 0.8, tl.Y), "LOST REF", st.TextHeight * 0.6, TextH.Left, TextV.Top, 0, tag, LineClass.Dimension);
            var b = Box2d.Empty;
            for (int i = before; i < g.Items.Count; i++) b.Add(SheetGraphics.ItemBounds(g.Items[i]));
            layout.Annotations[f.Id] = b; layout.AnnotationBases[f.Id] = basePoint; layout.AnnotationPositions[f.Id] = tl;
            if (dangling) layout.Problems.Add($"Feature control frame {f.Id} lost its {(f.DimensionId != null ? "dimension" : "reference")}");
        }
        foreach (var dt in sheet.Datums)
        {
            var tag = "datum:" + dt.Id;
            var (box, foot, along) = GdtPlacement.Datum(dt, st.TextHeight, placed, layout.DimensionAnchors, out var basePoint, out var ext, out var dangling);
            int before = g.Items.Count;
            if (ext is { } e) g.Line(e.A, e.B, LineClass.Dimension, tag);
            GdtGraphics.DrawDatum(g, dt.Letter.Trim().ToUpperInvariant(), box, foot, along, st.TextHeight, tag);
            if (dangling) g.Text(box + new Vec2d(st.TextHeight + 0.8, st.TextHeight), "LOST REF", st.TextHeight * 0.6, TextH.Left, TextV.Top, 0, tag, LineClass.Dimension);
            var b = Box2d.Empty;
            for (int i = before; i < g.Items.Count; i++) b.Add(SheetGraphics.ItemBounds(g.Items[i]));
            layout.Annotations[dt.Id] = b; layout.AnnotationBases[dt.Id] = basePoint; layout.AnnotationPositions[dt.Id] = box;
            if (dangling) layout.Problems.Add($"Datum {dt.Letter} ({dt.Id}) lost its {(dt.DimensionId != null ? "dimension" : "reference")}");
        }

        // ---- notes ----
        foreach (var n in sheet.Notes)
        {
            var tag = "note:" + n.Id;
            int before = g.Items.Count;
            DrawNote(g, d, n, placed, tag);
            var b = Box2d.Empty;
            for (int i = before; i < g.Items.Count; i++) b.Add(SheetGraphics.ItemBounds(g.Items[i]));
            layout.Notes[n.Id] = b;
        }
        return g;
    }

    /// <summary>Dimension line ends (linear) or elbow and shoulder (leaders) of a drawn dimension, with its text extent.</summary>
    public static DimAnchors Anchors(PlacedView pv, DrawingDimension dim, DrawingSettings st, Box2d label, double shoulder = 3)
    {
        var a = new DimAnchors(dim.Kind, label);
        switch (dim.Kind)
        {
            case DimensionKind.Horizontal:
            case DimensionKind.Vertical:
            case DimensionKind.Aligned:
            case DimensionKind.Fold:
                {
                    if (!Ops.DimensionPlacement.Points(pv, dim, out var p1, out var p2)) return a;
                    var e = dim.Kind switch { DimensionKind.Horizontal => new Vec2d(1, 0), DimensionKind.Vertical => new Vec2d(0, 1), _ => (p2 - p1).Length > 1e-12 ? (p2 - p1).Normalized() : new Vec2d(1, 0) };
                    var n = e.Perp();
                    double L = Vec2d.Dot((p1 + p2) * 0.5, n) + dim.Offset;
                    var d1 = p1 + n * (L - Vec2d.Dot(p1, n)); var d2 = p2 + n * (L - Vec2d.Dot(p2, n));
                    if (Vec2d.Dot(d2 - d1, e) < 0) (d1, d2) = (d2, d1);
                    return a with { LineA = d1, LineB = d2, E = e };
                }
            case DimensionKind.Radius:
            case DimensionKind.Diameter:
            case DimensionKind.HoleCallout:
                {
                    if (dim.Refs.Count == 0 || !RefResolver.TryCircle(pv, dim.Refs[0], out var ci)) return a;
                    var c = pv.ToSheet(ci.Center); double rs = ci.Radius * pv.Scale;
                    var u = Vec2d.FromAngle(dim.LeaderAngle);
                    var elbow = c + u * (rs + Math.Max(dim.Offset, st.ArrowSize + 1));
                    double side = Math.Abs(u.X) < 0.05 ? 1 : Math.Sign(u.X);
                    return a with { Elbow = elbow, ShoulderEnd = elbow + new Vec2d(side * shoulder, 0) };
                }
        }
        return a;
    }

    public static double SheetScale(DrawingSheet sheet, Dictionary<string, PlacedView> placed)
    {
        if (!string.IsNullOrWhiteSpace(sheet.Scale)) return DrawingScale.Parse(sheet.Scale);
        var first = sheet.Views.FirstOrDefault(v => v.Kind == DrawingViewKind.Base);
        return first != null && placed.TryGetValue(first.Id, out var p) ? p.Scale : 1;
    }

    // ------------------------------------------------------------------ views

    private static void DrawView(SheetGraphics g, DrawingData d, DrawingSheet sheet, PlacedView pv, Dictionary<string, PlacedView> placed, double sheetScale, SheetLayout layout)
    {
        var v = pv.View;
        var tag = "view:" + v.Id;
        var geo = pv.Geometry;
        if (pv.Problem != null) layout.Problems.Add($"{v.Name}: {pv.Problem}");
        if (geo == null) return;
        var hlr = geo.Hlr;
        Curve2d Map(Curve2d c) => CurveUtil.Map(c, pv.Reference, pv.Scale, pv.Position);
        IEnumerable<Curve2d> Clip(Curve2d c) => pv.ClipCenter is { } cc ? CurveUtil.ClipToCircle(c, cc, pv.ClipRadius) : new[] { c };

        // Section hatching (per-body angle so adjacent parts differ).
        foreach (var sec in hlr.Sections)
        {
            var loops = sec.Loops.Select(l => l.Select(pv.ToSheet).ToList()).ToList();
            double angle = (v.HatchAngle + (sec.Body % 2) * 90) % 180;
            // Detail views hatch with their parent's spacing; bodies 2-3, 6-7, ... also get 1.5 times the spacing.
            double spacing = (v.Kind == DrawingViewKind.Detail ? (placed.TryGetValue(v.ParentId ?? "", out var pp) ? pp.View.HatchSpacing : v.HatchSpacing) : v.HatchSpacing) * (1 + 0.5 * ((sec.Body / 2) % 2));
            g.Items.Add(new SheetHatch
            {
                Loops = loops, AngleDeg = angle, Spacing = spacing, Class = LineClass.Hatch, Tag = tag,
                ClipCenter = pv.ClipCenter is { } cc ? pv.ToSheet(cc) : null, ClipRadius = pv.ClipRadius * pv.Scale,
            });
        }
        foreach (var c in hlr.Curves)
        {
            var cls = !c.Visible ? LineClass.Hidden : c.Kind == HlrLineKind.Tangent ? LineClass.Tangent : LineClass.Visible;
            foreach (var piece in Clip(c.Curve)) g.Curve(Map(piece), cls, tag);
        }
        // The bend lines of a flat pattern: a bend up is a chain line (long and short dashes, as a centre line is
        // drawn), a bend down a dashed line.
        foreach (var bend in geo.BendLines)
        {
            Vec2d a = pv.ToSheet(bend.A), b = pv.ToSheet(bend.B);
            IEnumerable<LineSeg2d> pieces = pv.ClipCenter is { } bc ? CurveUtil.ClipToCircle(new LineSeg2d(a, b), pv.ToSheet(bc), pv.ClipRadius * pv.Scale).OfType<LineSeg2d>() : new[] { new LineSeg2d(a, b) };
            foreach (var piece in pieces)
                if (bend.Up) DimGraphics.CenterLine(g, piece.A, piece.B, tag);
                else g.Line(piece.A, piece.B, LineClass.Hidden, tag);
        }
        // Broken-out sections: thin break lines where the boundary crosses removed material.
        foreach (var bl in hlr.BreakLines)
            if (bl.Count >= 2)
                foreach (var piece in Clip(bl.Count == 2 ? new LineSeg2d(bl[0], bl[1]) : new PolylineSeg2d(bl.ToList())))
                    g.Curve(Map(piece), LineClass.Thin, tag);
        // Half sections: a centre line divides the sectioned half from the unsectioned one.
        if (v.Kind == DrawingViewKind.Section && v.SectionType == SectionType.Half && geo.Cut is SteppedCut half && !hlr.Bounds.IsEmpty)
        {
            var along = pv.Frame.ProjectVector(half.Along);
            int k = Enumerable.Range(0, half.Steps.Count - 1).FirstOrDefault(i => half.Steps[i].Cuts != half.Steps[i + 1].Cuts, -1);
            if (along.Length > 0.5 && k >= 0)
            {
                along = along.Normalized(); var across = along.Perp();
                double sc = half.Steps[k].S1, lo = double.MaxValue, hi = double.MinValue;
                var hb = hlr.Bounds;
                foreach (var corner in new[] { hb.Min, hb.Max, new Vec2d(hb.Min.X, hb.Max.Y), new Vec2d(hb.Max.X, hb.Min.Y) })
                { double t = Vec2d.Dot(corner, across); lo = Math.Min(lo, t); hi = Math.Max(hi, t); }
                double over = 4 / pv.Scale;
                var a = pv.ToSheet(along * sc + across * (lo - over)); var b = pv.ToSheet(along * sc + across * (hi + over));
                if (pv.ClipCenter is { } cc)
                    foreach (var piece in CurveUtil.ClipToCircle(new LineSeg2d(a, b), pv.ToSheet(cc), pv.ClipRadius * pv.Scale).OfType<LineSeg2d>()) DimGraphics.CenterLine(g, piece.A, piece.B, tag);
                else DimGraphics.CenterLine(g, a, b, tag);
            }
        }
        // Centre marks (concentric circles share one, sized by the largest) and centre lines.
        if (v.CenterMarks)
        {
            var marks = new List<(Vec2d C, double R)>();
            foreach (var c in hlr.Circles.Where(c => c.Drawn))
            {
                int i = marks.FindIndex(m => Vec2d.Distance(m.C, c.Center) < 1e-3);
                if (i < 0) marks.Add((c.Center, c.Radius)); else marks[i] = (marks[i].C, Math.Max(marks[i].R, c.Radius));
            }
            foreach (var (c, r) in marks)
            {
                if (pv.ClipCenter is { } cc && Vec2d.Distance(c, cc) > pv.ClipRadius) continue;
                DimGraphics.CenterMark(g, pv.ToSheet(c), r * pv.Scale, tag);
            }
        }
        if (v.CenterLines)
            foreach (var ax in hlr.Axes.Where(a => a.Drawn))
            {
                var a = pv.ToSheet(ax.Start); var b = pv.ToSheet(ax.End);
                var e = (b - a).Normalized();
                a -= e * 3; b += e * 3;
                if (pv.ClipCenter is { } cc)
                {
                    var pieces = CurveUtil.ClipToCircle(new LineSeg2d(a, b), pv.ToSheet(cc), pv.ClipRadius * pv.Scale);
                    foreach (var p in pieces.OfType<LineSeg2d>()) DimGraphics.CenterLine(g, p.A, p.B, tag);
                }
                else DimGraphics.CenterLine(g, a, b, tag);
            }
        // Detail boundary.
        if (pv.ClipCenter is { } dc) g.Curve(new CircleSeg2d(pv.ToSheet(dc), pv.ClipRadius * pv.Scale), LineClass.Thin, tag);

        // Labels under the view.
        var bounds = pv.SheetBounds;
        if (!bounds.IsEmpty && v.ShowLabel)
        {
            var lines = new List<(string, double)>();
            double lh = d.Settings.LabelHeight;
            if (v.Kind == DrawingViewKind.Section) lines.Add(($"SECTION {v.Label}-{v.Label}", lh));
            if (v.Kind == DrawingViewKind.Detail) lines.Add(($"DETAIL {v.Label}", lh));
            if (v.Kind == DrawingViewKind.Detail || Math.Abs(pv.Scale - sheetScale) > 1e-9) lines.Add(($"SCALE {DrawingScale.Format(pv.Scale)}", d.Settings.TextHeight));
            double y = bounds.Min.Y - 6;
            foreach (var (text, h) in lines) { g.Text(new Vec2d(bounds.Center.X, y), text, h, TextH.Center, TextV.Top, 0, tag); y -= h * 1.7; }
        }

        // Annotations this view adds to its parent: cutting-plane line, detail circle.
        if (v.ParentId != null && placed.TryGetValue(v.ParentId, out var parent))
        {
            var ptag = "view:" + v.Id + ":marker";
            if (v.Kind == DrawingViewKind.Section) CuttingPlane(g, d, parent, v, ptag);
            if (v.Kind == DrawingViewKind.Detail)
            {
                var c = parent.ToSheet(v.DetailCenter); double r = v.DetailRadius * parent.Scale;
                g.Curve(new CircleSeg2d(c, r), LineClass.Thin, ptag);
                // Label on the diagonal pointing away from the parent's centre.
                var away = c - (parent.SheetBounds.IsEmpty ? parent.Position : parent.SheetBounds.Center);
                var diag = new Vec2d(away.X >= 0 ? 1 : -1, away.Y >= 0 ? 1 : -1).Normalized();
                var lp = c + diag * (r + 2);
                g.Text(lp, v.Label, d.Settings.LabelHeight, diag.X > 0 ? TextH.Left : TextH.Right, diag.Y > 0 ? TextV.Bottom : TextV.Top, 0, ptag);
            }
        }
    }

    /// <summary>
    /// Cutting-plane line on the parent (ASME Y14.2 thick phantom line): full sections a straight line, offset sections
    /// the stepped line with solid corners, half sections the cut leg to the axis and the leg along the line of sight.
    /// Arrows point the way of sight with the section letter beyond them (half sections: one arrow).
    /// </summary>
    private static void CuttingPlane(SheetGraphics g, DrawingData d, PlacedView parent, DrawingView v, string tag)
    {
        var a = parent.ToSheet(v.CutStart); var b = parent.ToSheet(v.CutEnd);
        var dir = (b - a).Normalized();
        if (dir.Length < 0.5) return;
        var box = parent.SheetBounds;
        var (_, arrow) = DrawingEngine.SectionDirections(parent.Frame, v, d.Settings.Projection);
        var arrowSheet = arrow.Normalized();
        // Extends an end of the line outward over the parent's geometry plus a margin.
        Vec2d Extend(Vec2d p, Vec2d outward)
        {
            double t = 0;
            if (!box.IsEmpty)
                foreach (var c in new[] { box.Min, box.Max, new Vec2d(box.Min.X, box.Max.Y), new Vec2d(box.Max.X, box.Min.Y) }) t = Math.Max(t, Vec2d.Dot(c - p, outward));
            return p + outward * (t + 5);
        }
        List<Vec2d> path;
        bool arrowAtEnd = true;
        switch (v.SectionType)
        {
            case SectionType.Offset when v.CutPath.Count >= 2:
                path = v.CutPath.Select(parent.ToSheet).ToList();
                path[0] = Extend(path[0], (path[0] - path[1]).Normalized());
                path[^1] = Extend(path[^1], (path[^1] - path[^2]).Normalized());
                break;
            case SectionType.Half:
                // From outside along the cut leg to the axis, then out along the line of sight (toward the removed quarter).
                path = new List<Vec2d> { Extend(b, dir), a, Extend(a, -arrowSheet) };
                arrowAtEnd = false;
                break;
            default:
                path = new List<Vec2d> { Extend(a, -dir), Extend(a + dir * Vec2d.Distance(a, b), dir) };
                break;
        }
        for (int i = 0; i + 1 < path.Count; i++) g.Line(path[i], path[i + 1], LineClass.CuttingPlane, tag);
        // Corners of a stepped line: short solid thick legs so the change of plane always shows.
        for (int i = 1; i + 1 < path.Count; i++)
            foreach (var nb in new[] { path[i - 1], path[i + 1] })
            {
                double len = Math.Min(4, Vec2d.Distance(nb, path[i]) / 2);
                if (len > 0.2) g.Line(path[i], path[i] + (nb - path[i]).Normalized() * len, LineClass.Visible, tag);
            }
        double lh = d.Settings.LabelHeight;
        foreach (var p in arrowAtEnd ? new[] { path[0], path[^1] } : new[] { path[0] })
        {
            // Short thick stub at the end of the line, arrow pointing the way of sight, letter just beyond the arrow tip.
            g.Line(p, p + arrowSheet * 8, LineClass.Visible, tag);
            g.Arrow(p + arrowSheet * 8, arrowSheet, 4, tag);
            double w = DraftFont.Width(v.Label, lh);
            var lp = p + arrowSheet * (9.5 + Math.Abs(arrowSheet.X) * w / 2 + Math.Abs(arrowSheet.Y) * lh / 2);
            g.Text(lp, v.Label, lh, TextH.Center, TextV.Middle, 0, tag);
        }
    }

    // ------------------------------------------------------------------ dimensions

    public static DimResult DrawDimension(SheetGraphics g, DrawingData d, PlacedView pv, DrawingDimension dim, IReadOnlyList<HoleCalloutRecord> callouts, string tag, double shoulder = 3)
    {
        var st = d.Settings;
        double h = st.TextHeight, arrow = st.ArrowSize;
        int dec = DimFormat.Decimals(st, dim.Precision);
        bool inch = st.Units == DrawingUnits.Inches;
        double toUnits = inch ? 1 / 25.4 : 1;
        DimLabel LengthLabel(double mm, string prefix)
        {
            var main = DimFormat.Length(mm, st, dim.Precision);
            if (!string.IsNullOrEmpty(dim.Text)) main = dim.Text.Replace("<>", main);
            return DimLabel.Value(dim.Prefix + prefix, main, dim.Suffix, dim.Tolerance, mm * toUnits, dim.Upper, dim.Lower, dec, st, h);
        }
        bool ok = true;
        // ok turns false when a reference cannot be re-found: the dimension
        // is then drawn from the stored hint positions and flagged LOST REF.
        Vec2d P(int i) { if (!RefResolver.TryPoint(pv, dim.Refs[i], out var q)) ok = false; return q; }
        switch (dim.Kind)
        {
            case DimensionKind.Horizontal:
            case DimensionKind.Vertical:
            case DimensionKind.Aligned:
                {
                    Vec2d q1, q2;
                    if (dim.Refs.Count == 1)
                    {
                        if (!RefResolver.TryLine(pv, dim.Refs[0], out q1, out q2)) ok = false;
                    }
                    else if (dim.Refs.Count >= 2) { q1 = P(0); q2 = P(1); }
                    else return new DimResult(dim.Id, 0, "", true, Box2d.Empty);
                    var e = dim.Kind switch
                    {
                        DimensionKind.Horizontal => new Vec2d(1, 0),
                        DimensionKind.Vertical => new Vec2d(0, 1),
                        _ => (q2 - q1).Length > 1e-12 ? (q2 - q1).Normalized() : new Vec2d(1, 0),
                    };
                    // Measured in view-plane (model) mm along e: the sheet's
                    // x or y axis, or the line between the points (aligned).
                    double value = Math.Abs(Vec2d.Dot(q2 - q1, e));
                    var label = LengthLabel(value, "");
                    DimGraphics.Linear(g, pv.ToSheet(q1), pv.ToSheet(q2), e, dim.Offset, dim.TextShift, label, arrow, tag);
                    return new DimResult(dim.Id, value, string.Join(" ", label.Parts.Select(p => p.Text)), !ok, Box2d.Empty);
                }
            case DimensionKind.Fold:
                {
                    // From the picked edge of the blank square across to the bend line, with the way the fold goes:
                    // what is set on the press brake's back gauge for that fold.
                    if (!RefResolver.TryFold(pv, dim, out var q1, out var q2, out var up)) ok = false;
                    var e = (q2 - q1).Length > 1e-12 ? (q2 - q1).Normalized() : new Vec2d(1, 0);
                    double value = (q2 - q1).Length;
                    var main = DimFormat.Length(value, st, dim.Precision);
                    if (!string.IsNullOrEmpty(dim.Text)) main = dim.Text.Replace("<>", main);
                    var label = DimLabel.Value(dim.Prefix, main, dim.Suffix + (up ? " UP" : " DOWN"), dim.Tolerance, value * toUnits, dim.Upper, dim.Lower, dec, st, h);
                    DimGraphics.Linear(g, pv.ToSheet(q1), pv.ToSheet(q2), e, dim.Offset, dim.TextShift, label, arrow, tag);
                    return new DimResult(dim.Id, value, string.Join(" ", label.Parts.Select(p => p.Text)), !ok, Box2d.Empty);
                }
            case DimensionKind.Radius:
            case DimensionKind.Diameter:
            case DimensionKind.HoleCallout:
                {
                    if (dim.Refs.Count < 1) return new DimResult(dim.Id, 0, "", true, Box2d.Empty);
                    Vec2d c2; double r;
                    HlrEdgeInfo? circle = null;
                    if (RefResolver.TryCircle(pv, dim.Refs[0], out var ci)) { circle = ci; c2 = ci.Center; r = ci.Radius; }
                    else
                    {
                        // Lost: drawn at the stored centre with the radius it had when placed (flagged LOST REF below).
                        // References saved before the radius was stored fall back to 1 mm.
                        ok = false; c2 = pv.Frame.Project(dim.Refs[0].Hint); r = dim.Refs[0].Radius > 0 ? dim.Refs[0].Radius : 1;
                    }
                    var c = pv.ToSheet(c2); double rs = r * pv.Scale;
                    if (dim.Kind == DimensionKind.HoleCallout)
                    {
                        List<string> lines;
                        if (!string.IsNullOrEmpty(dim.Text)) lines = dim.Text.Split('\n').ToList();
                        else
                        {
                            var key = circle != null && circle.Body >= 0 && circle.Body < pv.Geometry!.BodyKeys.Count ? pv.Geometry.BodyKeys[circle.Body] : dim.Refs[0].Body;
                            var rec = circle != null ? HoleCallouts.Match(callouts, key, circle.Center3, circle.Axis3, circle.Radius) : null;
                            if (rec != null)
                            {
                                lines = rec.Lines.ToList();
                                int count = HoleCallouts.CountOf(callouts, rec);
                                if (count > 1) lines[0] = $"{count}X " + lines[0];
                            }
                            else
                            {
                                // No hole feature: the cylinder's diameter, counted over equal circles of the body in this view.
                                lines = new List<string> { "Ø" + DimFormat.Length(2 * r, st, dim.Precision) };
                                if (circle != null)
                                {
                                    var centres = new List<Vec2d>();
                                    foreach (var e in pv.Geometry!.Hlr.Edges.Where(e => e.Kind == CurveKind.Circle && e.TrueCircle && e.Closed && e.AnyDrawn && e.Body == circle.Body && Math.Abs(e.Radius - r) < 1e-3))
                                        if (!centres.Any(c0 => Vec2d.Distance(c0, e.Center) < 1e-3)) centres.Add(e.Center);
                                    if (centres.Count > 1) lines[0] = $"{centres.Count}X " + lines[0];
                                }
                            }
                        }
                        if (dim.Prefix.Length > 0) lines[0] = dim.Prefix + lines[0];
                        if (dim.Suffix.Length > 0) lines[^1] += dim.Suffix;
                        var label = DimLabel.Lines(lines, h);
                        DimGraphics.Radial(g, c, rs, dim.LeaderAngle, dim.Offset, label, arrow, tag, true, shoulder);
                        return new DimResult(dim.Id, 2 * r, string.Join("\n", lines), !ok, Box2d.Empty);
                    }
                    bool dia = dim.Kind == DimensionKind.Diameter;
                    var lab = LengthLabel(dia ? 2 * r : r, dia ? "Ø" : "R");
                    DimGraphics.Radial(g, c, rs, dim.LeaderAngle, dim.Offset, lab, arrow, tag, false, shoulder);
                    return new DimResult(dim.Id, dia ? 2 * r : r, string.Join(" ", lab.Parts.Select(p => p.Text)), !ok, Box2d.Empty);
                }
            case DimensionKind.Angle:
                {
                    if (dim.Refs.Count < 2) return new DimResult(dim.Id, 0, "", true, Box2d.Empty);
                    if (!RefResolver.TryLine(pv, dim.Refs[0], out var a0, out var a1)) ok = false;
                    if (!RefResolver.TryLine(pv, dim.Refs[1], out var b0, out var b1)) ok = false;
                    // Measure first (the label needs the value).
                    var probe = new SheetGraphics();
                    if (!DimGraphics.Angle(probe, (pv.ToSheet(a0), pv.ToSheet(a1)), (pv.ToSheet(b0), pv.ToSheet(b1)), dim.Offset, new DimLabel(), arrow, tag, out var value))
                        return new DimResult(dim.Id, 0, "", true, Box2d.Empty);
                    var main = DimFormat.Angle(value, st, dim.Precision);
                    if (!string.IsNullOrEmpty(dim.Text)) main = dim.Text.Replace("<>", main);
                    var label = DimLabel.Value(dim.Prefix, main, dim.Suffix, dim.Tolerance == ToleranceKind.Symmetric ? ToleranceKind.None : dim.Tolerance, MathX.Deg(value), dim.Upper, dim.Lower, Math.Max(0, dim.Precision), st, h);
                    if (dim.Tolerance == ToleranceKind.Symmetric) label = DimLabel.Value(dim.Prefix, main + " ±" + DimFormat.Number(dim.Upper, 1, false, false) + "°", dim.Suffix, ToleranceKind.None, 0, 0, 0, 0, st, h);
                    DimGraphics.Angle(g, (pv.ToSheet(a0), pv.ToSheet(a1)), (pv.ToSheet(b0), pv.ToSheet(b1)), dim.Offset, label, arrow, tag, out _);
                    return new DimResult(dim.Id, value, main, !ok, Box2d.Empty);
                }
            case DimensionKind.OrdinateX:
            case DimensionKind.OrdinateY:
                {
                    if (dim.Refs.Count < 2) return new DimResult(dim.Id, 0, "", true, Box2d.Empty);
                    var o = P(0); var p = P(1);
                    bool x = dim.Kind == DimensionKind.OrdinateX;
                    // Ordinate: the feature's coordinate relative to the origin reference, shown without sign.
                    double value = x ? p.X - o.X : p.Y - o.Y;
                    var label = LengthLabel(Math.Abs(value), "");
                    var os = pv.ToSheet(o); var ps = pv.ToSheet(p);
                    var dir = x ? new Vec2d(0, 1) : new Vec2d(1, 0);
                    DimGraphics.Ordinate(g, ps, dir, Vec2d.Dot(os, dir) + dim.Offset, label, tag);
                    return new DimResult(dim.Id, Math.Abs(value), string.Join(" ", label.Parts.Select(q => q.Text)), !ok, Box2d.Empty);
                }
        }
        return new DimResult(dim.Id, 0, "", true, Box2d.Empty);
    }

    private static void DrawNote(SheetGraphics g, DrawingData d, DrawingNote n, Dictionary<string, PlacedView> placed, string tag)
    {
        var lines = n.Text.Replace("\r", "").Split('\n');
        double pitch = n.Height * 1.6;
        for (int i = 0; i < lines.Length; i++) g.Text(n.Position + new Vec2d(0, -i * pitch), lines[i], n.Height, TextH.Left, TextV.Top, 0, tag);
        Vec2d? target = n.LeaderPoint;
        if (n.Leader != null && n.ViewId != null && placed.TryGetValue(n.ViewId, out var pv) && RefResolver.TryPoint(pv, n.Leader, out var q)) target = pv.ToSheet(q);
        if (target is { } t)
        {
            double w = lines.Max(l => DraftFont.Width(l, n.Height));
            // Leader from the nearer side of the first line, with a short shoulder.
            bool right = t.X > n.Position.X + w / 2;
            var start = n.Position + new Vec2d(right ? w + 1 : -1, -n.Height / 2);
            var elbow = start + new Vec2d(right ? 3 : -3, 0);
            g.Line(start, elbow, LineClass.Dimension, tag);
            g.Line(elbow, t, LineClass.Dimension, tag);
            g.Arrow(t, t - elbow, d.Settings.ArrowSize, tag);
        }
    }

    // ------------------------------------------------------------------ border, zones, title block, notes

    private static (int Cols, int Rows) ZoneCount(DrawingSheet s)
    {
        (int, int) landscape = s.Size switch
        {
            SheetSize.A4 => (6, 4), SheetSize.A3 => (8, 6), SheetSize.A2 => (12, 8), SheetSize.A1 => (16, 12), SheetSize.A0 => (24, 16),
            SheetSize.AnsiA => (4, 2), SheetSize.AnsiB => (4, 4), SheetSize.AnsiC => (6, 4), SheetSize.AnsiD => (8, 4), _ => (10, 8),
        };
        return s.Orientation == SheetOrientation.Landscape ? landscape : (landscape.Item2, landscape.Item1);
    }

    /// <summary>Zone ticks and labels in the margin: ISO numbers left→right and letters top→bottom; ANSI from the lower right.</summary>
    private static void Zones(SheetGraphics g, DrawingSheet sheet, Vec2d fmin, Vec2d fmax)
    {
        var (cols, rows) = ZoneCount(sheet);
        double zw = (fmax.X - fmin.X) / cols, zh = (fmax.Y - fmin.Y) / rows;
        double th = 3;
        string Letter(int i) => ((char)('A' + i + (i >= 8 ? 1 : 0) + (i >= 13 ? 1 : 0))).ToString(); // skip I and O
        for (int i = 0; i <= cols; i++)
        {
            double x = fmin.X + i * zw;
            if (i > 0 && i < cols) { g.Line(new Vec2d(x, fmin.Y), new Vec2d(x, fmin.Y - 5), LineClass.Thin, "frame"); g.Line(new Vec2d(x, fmax.Y), new Vec2d(x, fmax.Y + 5), LineClass.Thin, "frame"); }
            if (i == cols) break;
            int num = sheet.IsAnsi ? cols - i : i + 1;
            double cx = x + zw / 2;
            g.Text(new Vec2d(cx, fmin.Y - Margin / 2), num.ToString(CultureInfo.InvariantCulture), th, TextH.Center, TextV.Middle, 0, "frame");
            g.Text(new Vec2d(cx, fmax.Y + Margin / 2), num.ToString(CultureInfo.InvariantCulture), th, TextH.Center, TextV.Middle, 0, "frame");
        }
        for (int j = 0; j <= rows; j++)
        {
            double y = fmin.Y + j * zh;
            if (j > 0 && j < rows) { g.Line(new Vec2d(fmin.X, y), new Vec2d(fmin.X - 5, y), LineClass.Thin, "frame"); g.Line(new Vec2d(fmax.X, y), new Vec2d(fmax.X + 5, y), LineClass.Thin, "frame"); }
            if (j == rows) break;
            int idx = sheet.IsAnsi ? j : rows - 1 - j;
            double cy = y + zh / 2;
            g.Text(new Vec2d((fmin.X) / 2, cy), Letter(idx), th, TextH.Center, TextV.Middle, 0, "frame");
            g.Text(new Vec2d(fmax.X + Margin / 2, cy), Letter(idx), th, TextH.Center, TextV.Middle, 0, "frame");
        }
    }

    /// <summary>ASME-style title block in the lower right corner; returns its extent.</summary>
    private static Box2d TitleBlock(SheetGraphics g, CadSession s, DrawingData d, DrawingSheet sheet, int index, double scale, double right, double bottom)
    {
        var tb = d.TitleBlock;
        var tv = TitleFields.Resolve(s.Doc, sheet);
        double w = Math.Min(TitleWidth, right - 30), h = TitleHeight;
        var min = new Vec2d(right - w, bottom); var max = new Vec2d(right, bottom + h);
        const string tag = "title";
        g.Rect(min, max, LineClass.Border, tag);
        double lw = w * 0.44; // left block
        double xL = min.X, xM = min.X + lw, xR = max.X;
        g.Line(new Vec2d(xM, min.Y), new Vec2d(xM, max.Y), LineClass.Thin, tag);
        const double lab = 1.8, val = 3.0;
        void Cell(double x0, double y0, double x1, double y1, string label, string value, double vh = val, TextH align = TextH.Left)
        {
            g.Text(new Vec2d(x0 + 1.2, y1 - 1.2), label, lab, TextH.Left, TextV.Top, 0, tag);
            if (string.IsNullOrEmpty(value)) return;
            // Shrink long values to fit the cell.
            double avail = x1 - x0 - 3;
            double hh = vh;
            while (hh > 1.6 && DraftFont.Width(value, hh) > avail) hh -= 0.2;
            // Bottom alignment includes the descender: in short (8 mm) cells sit the value lower so it clears the label.
            double by = y1 - y0 <= 8.01 ? y0 + 0.9 : y0 + 1.6;
            var at = align == TextH.Center ? new Vec2d((x0 + x1) / 2, by) : new Vec2d(x0 + 1.5, by);
            g.Text(at, value, hh, align, TextV.Bottom, 0, tag);
        }
        // Left block rows (top to bottom): material, finish, drawn, checked, units/weight.
        double[] lRows = { 12, 12, 8, 8, 8 };
        double y = max.Y;
        var lCells = new (string, string)[] { ("MATERIAL", tv.Material), ("FINISH", tv.Finish), ("DRAWN", tb.DrawnBy), ("CHECKED", tb.CheckedBy), ("UNITS", d.Settings.UnitName) };
        for (int i = 0; i < lRows.Length; i++)
        {
            double y0 = y - lRows[i];
            if (i > 0) g.Line(new Vec2d(xL, y), new Vec2d(xM, y), LineClass.Thin, tag);
            if (i is 2 or 3)
            {
                // Name and date columns.
                double xd = xL + lw * 0.55;
                g.Line(new Vec2d(xd, y0), new Vec2d(xd, y), LineClass.Thin, tag);
                Cell(xL, y0, xd, y, lCells[i].Item1, lCells[i].Item2, 2.4);
                Cell(xd, y0, xM, y, "DATE", i == 2 ? tb.Date : tb.CheckedDate, 2.4);
            }
            else if (i == 4)
            {
                double xd = xL + lw * 0.55;
                g.Line(new Vec2d(xd, y0), new Vec2d(xd, y), LineClass.Thin, tag);
                Cell(xL, y0, xd, y, "UNITS", d.Settings.UnitName, 2.4);
                Cell(xd, y0, xM, y, "WEIGHT", tb.Weight, 2.4);
            }
            else Cell(xL, y0, xM, y, lCells[i].Item1, lCells[i].Item2, 2.8);
            y = y0;
        }
        // Right block rows: company, title, size | dwg no | rev, scale | projection | sheet.
        double rw = xR - xM;
        y = max.Y;
        double yc = y - 10, yt = yc - 14, yn = yt - 12;
        g.Line(new Vec2d(xM, yc), new Vec2d(xR, yc), LineClass.Thin, tag);
        g.Line(new Vec2d(xM, yt), new Vec2d(xR, yt), LineClass.Thin, tag);
        g.Line(new Vec2d(xM, yn), new Vec2d(xR, yn), LineClass.Thin, tag);
        var company = string.IsNullOrWhiteSpace(tb.Company) ? "" : tb.Company.ToUpperInvariant();
        if (company.Length > 0)
        {
            double ch = 4.5; while (ch > 2 && DraftFont.Width(company, ch) > rw - 4) ch -= 0.25;
            g.Text(new Vec2d((xM + xR) / 2, (yc + y) / 2), company, ch, TextH.Center, TextV.Middle, 0, tag);
        }
        var title = tv.Title.ToUpperInvariant();
        if (tv.Description.Length == 0) Cell(xM, yt, xR, yc, "TITLE", title, 4.2, TextH.Center);
        else
        {
            // Title over the (configuration's) description.
            Cell(xM, yt + 4.2, xR, yc, "TITLE", title, 3.4, TextH.Center);
            var desc = tv.Description.ToUpperInvariant();
            double dh = 2.2; while (dh > 1.4 && DraftFont.Width(desc, dh) > rw - 4) dh -= 0.1;
            g.Text(new Vec2d((xM + xR) / 2, yt + 1.3), desc, dh, TextH.Center, TextV.Bottom, 0, tag);
        }
        double xs = xM + rw * 0.14, xr = xR - rw * 0.16;
        g.Line(new Vec2d(xs, yn), new Vec2d(xs, yt), LineClass.Thin, tag);
        g.Line(new Vec2d(xr, yn), new Vec2d(xr, yt), LineClass.Thin, tag);
        Cell(xM, yn, xs, yt, "SIZE", sheet.SizeLetter, 3.5, TextH.Center);
        Cell(xs, yn, xr, yt, "DWG NO.", tv.PartNumber, 3.6, TextH.Center);
        // The configuration this sheet shows (designs with configurations).
        if (tv.Configuration.Length > 0)
        {
            var cfg = "CONFIG " + tv.Configuration.ToUpperInvariant();
            double ch = lab; while (ch > 1.2 && DraftFont.Width(cfg, ch) > (xr - xs) * 0.6) ch -= 0.1;
            g.Text(new Vec2d(xr - 1.2, yt - 1.2), cfg, ch, TextH.Right, TextV.Top, 0, tag);
        }
        Cell(xr, yn, xR, yt, "REV", tv.Revision, 3.5, TextH.Center);
        double xp = xM + rw * 0.30, xq = xM + rw * 0.62;
        g.Line(new Vec2d(xp, min.Y), new Vec2d(xp, yn), LineClass.Thin, tag);
        g.Line(new Vec2d(xq, min.Y), new Vec2d(xq, yn), LineClass.Thin, tag);
        Cell(xM, min.Y, xp, yn, "SCALE", DrawingScale.Format(scale), 3.2, TextH.Center);
        ProjectionSymbol(g, new Vec2d((xp + xq) / 2, (min.Y + yn) / 2 - 0.6), d.Settings.Projection, tag);
        g.Text(new Vec2d(xp + 1.2, yn - 1.2), d.Settings.Projection == ProjectionAngle.Third ? "THIRD ANGLE" : "FIRST ANGLE", lab, TextH.Left, TextV.Top, 0, tag);
        Cell(xq, min.Y, xR, yn, "SHEET", $"{index + 1} OF {Math.Max(1, d.Sheets.Count)}", 3.2, TextH.Center);
        return new Box2d(min, max);
    }

    /// <summary>ISO 5456-2 projection symbol: truncated cone side view and end view (third angle: end view on the right).</summary>
    private static void ProjectionSymbol(SheetGraphics g, Vec2d c, ProjectionAngle angle, string tag)
    {
        double D = 6.0, d = 3.0, L = 7.0, gap = 3.5;
        double total = L + gap + D;
        double x0 = c.X - total / 2;
        // Side view: large end left, narrowing toward the end view (third angle) / away from it (first angle).
        double coneX = angle == ProjectionAngle.Third ? x0 : x0 + D + gap;
        double circX = angle == ProjectionAngle.Third ? x0 + L + gap + D / 2 : x0 + D / 2;
        var a = new Vec2d(coneX, c.Y - D / 2); var b = new Vec2d(coneX + L, c.Y - d / 2); var e = new Vec2d(coneX + L, c.Y + d / 2); var f = new Vec2d(coneX, c.Y + D / 2);
        g.Line(a, b, LineClass.Visible, tag); g.Line(b, e, LineClass.Visible, tag); g.Line(e, f, LineClass.Visible, tag); g.Line(f, a, LineClass.Visible, tag);
        g.Curve(new CircleSeg2d(new Vec2d(circX, c.Y), D / 2), LineClass.Visible, tag);
        g.Curve(new CircleSeg2d(new Vec2d(circX, c.Y), d / 2), LineClass.Visible, tag);
        g.Line(new Vec2d(coneX - 1, c.Y), new Vec2d(coneX + L + 1, c.Y), LineClass.CenterMark, tag);
        g.Line(new Vec2d(circX - D / 2 - 1, c.Y), new Vec2d(circX + D / 2 + 1, c.Y), LineClass.CenterMark, tag);
        g.Line(new Vec2d(circX, c.Y - D / 2 - 1), new Vec2d(circX, c.Y + D / 2 + 1), LineClass.CenterMark, tag);
    }

    /// <summary>Numbered general notes above the lower frame line, left of the title block (word-wrapped).</summary>
    private static void NotesBlock(SheetGraphics g, DrawingData d, double x, double bottom, double width)
    {
        if (width < 60) return;
        var st = d.Settings;
        double h = 2.5, pitch = h * 1.65;
        var lines = new List<string>();
        int n = 1;
        foreach (var raw in d.EffectiveNotes)
        {
            var text = raw.Replace("{TOL}", st.ToleranceText()).Replace("{UNITS}", st.UnitName).Replace("{BREAK}", st.EdgeBreak);
            var prefix = $"{n++}. ";
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var cur = prefix;
            foreach (var w in words)
            {
                var test = cur.Length == 0 || cur == prefix ? cur + w : cur + " " + w;
                if (DraftFont.Width(test, h) > width - 6 && cur.Trim().Length > 0 && cur != prefix) { lines.Add(cur); cur = "    " + w; }
                else cur = test;
            }
            lines.Add(cur);
        }
        double y = bottom + 4 + (lines.Count) * pitch;
        g.Text(new Vec2d(x + 4, y), "NOTES:", 3.0, TextH.Left, TextV.Bottom, 0, "notes");
        y -= pitch * 0.4;
        foreach (var l in lines) { y -= pitch; g.Text(new Vec2d(x + 4, y), l, h, TextH.Left, TextV.Bottom, 0, "notes"); }
    }
}
