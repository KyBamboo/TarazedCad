using TarazedCad.Core.Drawings;
using TarazedCad.Core.Rna;
using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Ops;

// GD&T (geometric dimensioning and tolerancing, ASME Y14.5) annotations on drawing sheets: feature control frames
// (the boxed "characteristic | tolerance | datums" callouts) and datum feature symbols (a lettered box on a
// triangle). Each can be attached to a dimension, to view geometry through a leader, or placed freely. An attached
// annotation stores its Offset relative to its attachment point, so it follows the geometry when the model changes;
// a free one stores its sheet position (mm) in Offset.

/// <summary>Attachment of GD&amp;T annotations to view geometry (shared by the frame and datum operators).</summary>
internal static class GdtAttach
{
    /// <summary>
    /// The edge, silhouette, circle or vertex at a sheet point or world point of a view, and where along a straight edge
    /// it was picked. Null when nothing is there.
    /// </summary>
    public static (DimRef Ref, double T)? Target(PlacedView pv, Vec2d? sheet, Vec3d? model, double snap = 3)
    {
        if (pv.Geometry == null) return null;
        SnapHit? line, circle, point;
        Vec2d at;
        if (sheet is { } p)
        {
            at = p;
            circle = DrawingSnap.Circle(pv, p, snap);
            line = DrawingSnap.Line(pv, p, snap);
            point = DrawingSnap.Points(pv, p, snap).FirstOrDefault();
        }
        else if (model is { } w)
        {
            at = pv.ToSheet(pv.Frame.Project(w));
            line = DrawingSnap.LineAt3d(pv, w);
            circle = DrawingSnap.CircleAt3d(pv, w);
            point = DrawingSnap.PointAt3d(pv, w);
            if (point?.Ref.Kind == DimRefKind.Point) point = null;
            // A point well inside a hole's circle means the hole; one on an edge means the edge.
            if (circle != null && line != null && RefResolver.TryCircle(pv, circle.Ref, out var ci) && Vec2d.Distance(pv.ToSheet(ci.Center), at) > ci.Radius * pv.Scale * 0.5) circle = null;
        }
        else return null;
        // Priority: the nearer of circle and line, then a vertex. T is the pick's position along a straight edge,
        // 0 at its start and 1 at its end: the projection of the pick onto the segment, clamped to it (0.5 when the
        // edge has no length or the target is not a line).
        if (circle != null && (line == null || circle.Distance <= line.Distance)) return (circle.Ref, 0.5);
        if (line != null)
        {
            RefResolver.TryLine(pv, line.Ref, out var a, out var b);
            var sa = pv.ToSheet(a); var sb = pv.ToSheet(b);
            double len2 = Vec2d.Dot(sb - sa, sb - sa);
            double t = len2 > 1e-12 ? MathX.Clamp(Vec2d.Dot(at - sa, sb - sa) / len2, 0, 1) : 0.5;
            return (line.Ref, t);
        }
        if (point != null) return (point.Ref, 0.5);
        return null;
    }

    /// <summary>The view holding a sheet point (or the named view).</summary>
    public static PlacedView? ViewFor(OpContext ctx, DrawingSheet sheet, Dictionary<string, PlacedView> placed, string view, Vec2d? at)
    {
        if (!string.IsNullOrWhiteSpace(view))
        {
            var (_, v) = DrawingOpsUtil.View(ctx, view);
            return placed.TryGetValue(v.Id, out var pv) ? pv : null;
        }
        return at is { } p ? DrawingSnap.ViewAt(placed.Values, p) : null;
    }

    /// <summary>
    /// Automatic placement: moves a new frame or datum symbol from its first spot, in growing steps along
    /// <paramref name="primary"/>, then sideways, then the other way, to the nearest spot where its frame (or letter box)
    /// clears views, dimensions, notes, other GD&amp;T and the title block and stays inside the sheet frame.
    /// </summary>
    public static void Clear(OpContext ctx, DrawingSheet sheet, string id, Func<Vec2d> get, Action<Vec2d> set, Vec2d primary, Func<Vec2d, Box2d> core)
    {
        if (primary.Length < 1e-9) primary = new Vec2d(0, 1);
        primary = primary.Normalized();
        SheetComposer.Compose(ctx.Session, sheet, wait: true, out var layout);
        if (!layout.AnnotationPositions.TryGetValue(id, out var at)) return;
        var obstacles = layout.Views.Values.Select(v => v.SheetBounds)
            .Concat(layout.Dimensions.Values.Select(d => d.Bounds)).Concat(layout.Notes.Values)
            .Concat(layout.Annotations.Where(kv => kv.Key != id).Select(kv => kv.Value)).Append(layout.TitleBlock)
            .Where(b => !b.IsEmpty).ToList();
        // Free = at least 2 mm inside the sheet frame and 1 mm clear of every obstacle (sheet mm).
        bool Free(Box2d b) => (layout.Frame.IsEmpty || (layout.Frame.Contains(b.Min, -2) && layout.Frame.Contains(b.Max, -2))) && !obstacles.Any(o => o.Overlaps(b, 1.0));
        var dirs = new[] { primary, primary.Perp(), -primary.Perp(), -primary };
        var offset = get();
        // Search outward in 3 mm rings up to 90 mm, trying the four directions at each distance; the first free
        // spot wins (the stored offset is shifted by the same amount). If none is free it stays where it was.
        for (double d = 0; d <= 90; d += 3)
            foreach (var dir in d == 0 ? dirs.Take(1) : dirs)
                if (Free(core(at + dir * d))) { set(offset + dir * d); return; }
    }

    /// <summary>Unit sheet direction from the view's centre toward a point (where an annotation goes by default).</summary>
    public static Vec2d Away(PlacedView pv, Vec2d p)
    {
        var c = pv.SheetBounds.IsEmpty ? pv.Position : pv.SheetBounds.Center;
        var d = p - c;
        return d.Length > 1e-9 ? d.Normalized() : new Vec2d(1, 1).Normalized();
    }
}

[Operator("drawing.feature_control_frame", "Feature Control Frame",
    Description = "GD&T feature control frame (ASME Y14.5-2018): characteristic, tolerance with Ø, MMC/LMC, projected zone, up to three datums with modifiers, composite or two-segment rows. Attach it to a dimension (dimension=), to an edge or hole with a leader (point= on the sheet or model_point=), or place it freely (position=).",
    Icon = "drawing_fcf")]
public sealed class DrawingFeatureControlOp : Operator
{
    [Prop("Sheet")] public string Sheet { get; set; } = "";
    [Prop("Dimension", Description = "Dimension id (or \"last\"): the frame goes under its text (a feature of size).")] public string Dimension { get; set; } = "";
    [Prop("View", Description = "View of the edge or hole (empty = the view under point=).")] public string View { get; set; } = "";
    [Prop("Point", Description = "Sheet point (mm) on the edge, silhouette or circle the leader points at.")] public Vec2d? Point { get; set; }
    [Prop("Model Point", Description = "Alternative: world point (mm) on an edge or hole axis.")] public Vec3d? ModelPoint { get; set; }
    [Prop("Position", Description = "Sheet point of the frame's upper left corner; empty = automatic.")] public Vec2d? Position { get; set; }
    [Prop("Characteristic", Description = "straightness, flatness, circularity, cylindricity, profile_of_a_line, profile_of_a_surface, angularity, perpendicularity, parallelism, position, concentricity, symmetry, circular_runout, total_runout (or the symbol).")]
    public string Characteristic { get; set; } = "position";
    [Prop("Tolerance", Description = "Drawing units.")] public double Tolerance { get; set; } = 0.1;
    [Prop("Diameter", Description = "Ø: a cylindrical tolerance zone (default: on for position of a hole).")] public bool? Diameter { get; set; }
    [Prop("Modifier", Description = "MMC, LMC or none.")] public string Modifier { get; set; } = "";
    [Prop("Datums", Description = "Up to three datum references, e.g. \"A, B, C\" or \"A, B(M)\".")] public string Datums { get; set; } = "";
    [Prop("Projected", Description = "Projected tolerance zone height (drawing units); 0 = none.")] public double Projected { get; set; }
    [Prop("Free State")] public bool FreeState { get; set; }
    [Prop("Tangent Plane")] public bool TangentPlane { get; set; }
    [Prop("Rows", Description = "Single, Composite (one symbol over two rows) or TwoSegment (two stacked frames).")] public FcfRows Rows { get; set; }
    [Prop("Characteristic 2", Description = "Two-segment frames: the second row's characteristic (default the first's).")] public string Characteristic2 { get; set; } = "";
    [Prop("Tolerance 2")] public double Tolerance2 { get; set; } = 0.05;
    [Prop("Diameter 2")] public bool? Diameter2 { get; set; }
    [Prop("Modifier 2")] public string Modifier2 { get; set; } = "";
    [Prop("Datums 2", Description = "Second row's datum references.")] public string Datums2 { get; set; } = "";
    [Prop("Above", Description = "Text above the frame.")] public string Above { get; set; } = "";
    [Prop("Below", Description = "Text below the frame.")] public string Below { get; set; } = "";
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var f = new DrawingFeatureControl
        {
            Id = d.NewId("gdt"), Characteristic = GdtGraphics.ParseCharacteristic(Characteristic), Tolerance = Math.Max(0, Tolerance),
            Modifier = GdtGraphics.ParseModifier(Modifier), ProjectedHeight = Math.Max(0, Projected), FreeState = FreeState, TangentPlane = TangentPlane,
            Rows = Rows, Tolerance2 = Math.Max(0, Tolerance2), Modifier2 = GdtGraphics.ParseModifier(Modifier2), Above = Above, Below = Below,
        };
        f.Characteristic2 = string.IsNullOrWhiteSpace(Characteristic2) ? f.Characteristic : GdtGraphics.ParseCharacteristic(Characteristic2);
        var datums = GdtGraphics.ParseDatums(Datums);
        var datums2 = GdtGraphics.ParseDatums(Datums2);
        if (datums.Count > 3 || datums2.Count > 3) return Fail(ctx, "A feature control frame takes at most three datum references.");
        if (datums.Count > 0 && !GdtGlyphs.TakesDatums(f.Characteristic)) return Fail(ctx, $"{GdtGlyphs.Name(f.Characteristic)} is a form tolerance: it takes no datum references.");
        DatumFields.Set(f, 1, datums);
        DatumFields.Set(f, 2, datums2);

        DrawingSheet sheet;
        if (!string.IsNullOrWhiteSpace(Dimension))
        {
            var fd = d.FindDimensionOrLast(Dimension) ?? throw new ArgumentException($"No dimension '{Dimension}'.");
            sheet = fd.Sheet;
            f.DimensionId = fd.Dim.Id;
            // A position tolerance on a hole or pin is a cylindrical zone.
            f.Diameter = Diameter ?? (f.Characteristic == GdtCharacteristic.Position && fd.Dim.Kind is DimensionKind.Diameter or DimensionKind.HoleCallout);
        }
        else if (Point != null || ModelPoint != null)
        {
            sheet = DrawingOpsUtil.Sheet(ctx, Sheet, View);
            var placed = DrawingOpsUtil.Place(ctx, sheet);
            var pv = GdtAttach.ViewFor(ctx, sheet, placed, View, Point) ?? throw new ArgumentException("No view at that point.");
            var hit = GdtAttach.Target(pv, Point, ModelPoint) ?? throw new ArgumentException("No edge, circle or vertex there for the leader.");
            f.ViewId = pv.View.Id; f.Target = hit.Ref; f.TargetT = hit.T;
            f.Diameter = Diameter ?? (f.Characteristic == GdtCharacteristic.Position && hit.Ref.Kind == DimRefKind.Center);
            if (Position == null)
            {
                // First guess: 10 mm diagonally off the leader tip, away from the view. The offset is the frame's
                // upper-left corner, so on the left the frame's width is subtracted and above its height is added.
                GdtPlacement.TargetPoint(pv, hit.Ref, hit.T, out var tip, out _, out _);
                var L = GdtGraphics.Measure(f, d.Settings, d.Settings.TextHeight);
                var away = GdtAttach.Away(pv, tip);
                f.Offset = new Vec2d(away.X >= 0 ? 10 : -10 - L.RowWidths[0], away.Y >= 0 ? 10 + L.Height : -10);
            }
        }
        else
        {
            sheet = DrawingOpsUtil.Sheet(ctx, Sheet);
            if (Position == null) return Fail(ctx, "Attach the frame (dimension=, point= or model_point=) or give its position.");
            f.Diameter = Diameter ?? false;
            f.Offset = Position.Value;
        }
        f.Diameter2 = Diameter2 ?? f.Diameter;
        sheet.FeatureControls.Add(f);
        // An explicit position for an attached frame is a sheet point; it is converted to an offset from the
        // attachment base, which is only known after the sheet is laid out with the frame on it.
        if (Position is { } pos && (f.DimensionId != null || f.ViewId != null))
        {
            SheetComposer.Compose(ctx.Session, sheet, wait: true, out var layout);
            f.Offset = pos - (layout.AnnotationBases.TryGetValue(f.Id, out var b) ? b : Vec2d.Zero);
        }
        else if (Position == null && f.ViewId != null)
        {
            // Slide it up or down (whichever side it starts on) until it overlaps nothing; the box function turns
            // an upper-left corner into the frame's sheet rectangle.
            var L = GdtGraphics.Measure(f, d.Settings, d.Settings.TextHeight);
            GdtAttach.Clear(ctx, sheet, f.Id, () => f.Offset, o => f.Offset = o, new Vec2d(0, Math.Sign(f.Offset.Y + L.Height / 2)),
                tl => new Box2d(new Vec2d(tl.X, tl.Y - L.Height), new Vec2d(tl.X + L.Width, tl.Y)));
        }
        Created = f.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

/// <summary>Datum-reference fields of a frame row.</summary>
internal static class DatumFields
{
    // Fills the primary, secondary and tertiary datum slots of row 1 or row 2 in order; unused slots are cleared.
    public static void Set(DrawingFeatureControl f, int row, List<(string Letter, MaterialCondition Modifier)> datums)
    {
        (string, MaterialCondition) At(int i) => i < datums.Count ? datums[i] : ("", MaterialCondition.None);
        if (row == 1)
        {
            (f.Datum1, f.Datum1Modifier) = At(0); (f.Datum2, f.Datum2Modifier) = At(1); (f.Datum3, f.Datum3Modifier) = At(2);
        }
        else
        {
            (f.Datum2_1, f.Datum2_1Modifier) = At(0); (f.Datum2_2, f.Datum2_2Modifier) = At(1); (f.Datum2_3, f.Datum2_3Modifier) = At(2);
        }
    }
}

[Operator("drawing.edit_feature_control_frame", "Edit Feature Control Frame", Description = "Change a feature control frame's characteristic, tolerance, modifiers, datums, rows or text.", Icon = "drawing_fcf")]
public sealed class DrawingEditFeatureControlOp : Operator
{
    [Prop("Frame", Description = "Frame id.")] public string Frame { get; set; } = "";
    [Prop("Characteristic")] public string? Characteristic { get; set; }
    [Prop("Tolerance")] public double? Tolerance { get; set; }
    [Prop("Diameter")] public bool? Diameter { get; set; }
    [Prop("Modifier")] public string? Modifier { get; set; }
    [Prop("Datums")] public string? Datums { get; set; }
    [Prop("Projected")] public double? Projected { get; set; }
    [Prop("Free State")] public bool? FreeState { get; set; }
    [Prop("Tangent Plane")] public bool? TangentPlane { get; set; }
    [Prop("Rows")] public FcfRows? Rows { get; set; }
    [Prop("Characteristic 2")] public string? Characteristic2 { get; set; }
    [Prop("Tolerance 2")] public double? Tolerance2 { get; set; }
    [Prop("Diameter 2")] public bool? Diameter2 { get; set; }
    [Prop("Modifier 2")] public string? Modifier2 { get; set; }
    [Prop("Datums 2")] public string? Datums2 { get; set; }
    [Prop("Above")] public string? Above { get; set; }
    [Prop("Below")] public string? Below { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var ff = ctx.Doc.Drawing.FindFeatureControl(Frame);
        if (ff == null) return Fail(ctx, $"No feature control frame '{Frame}'.");
        var f = ff.Value.Frame;
        // Everything is parsed and checked before the frame changes: a refused edit returns Cancelled, which records
        // no undo step, so a half-applied edit would stay in the document with nothing to take it back. The parse
        // methods throw ArgumentException for an unknown name (an error report from the session).
        var characteristic = Characteristic != null ? GdtGraphics.ParseCharacteristic(Characteristic) : f.Characteristic;
        var modifier = Modifier != null ? GdtGraphics.ParseModifier(Modifier) : f.Modifier;
        var datums = Datums != null ? GdtGraphics.ParseDatums(Datums) : null;
        var characteristic2 = Characteristic2 != null ? GdtGraphics.ParseCharacteristic(Characteristic2) : f.Characteristic2;
        var modifier2 = Modifier2 != null ? GdtGraphics.ParseModifier(Modifier2) : f.Modifier2;
        var datums2 = Datums2 != null ? GdtGraphics.ParseDatums(Datums2) : null;
        if (datums?.Count > 3 || datums2?.Count > 3) return Fail(ctx, "At most three datum references.");
        if ((datums ?? f.DatumsOf(1)).Count > 0 && !GdtGlyphs.TakesDatums(characteristic))
            return Fail(ctx, $"{GdtGlyphs.Name(characteristic)} is a form tolerance: it takes no datum references.");

        f.Characteristic = characteristic;
        if (Tolerance is { } t) f.Tolerance = Math.Max(0, t);
        if (Diameter is { } dia) f.Diameter = dia;
        f.Modifier = modifier;
        if (datums != null) DatumFields.Set(f, 1, datums);
        if (Projected is { } p) f.ProjectedHeight = Math.Max(0, p);
        if (FreeState is { } fs) f.FreeState = fs;
        if (TangentPlane is { } tp) f.TangentPlane = tp;
        if (Rows is { } r) f.Rows = r;
        f.Characteristic2 = characteristic2;
        if (Tolerance2 is { } t2) f.Tolerance2 = Math.Max(0, t2);
        if (Diameter2 is { } d2) f.Diameter2 = d2;
        f.Modifier2 = modifier2;
        if (datums2 != null) DatumFields.Set(f, 2, datums2);
        if (Above != null) f.Above = Above;
        if (Below != null) f.Below = Below;
        return OpStatus.Finished;
    }
}

[Operator("drawing.datum", "Datum Feature",
    Description = "Datum feature symbol (ASME Y14.5-2018): the letter in a box on a leader ending in a filled triangle on an edge or its extension line (point= / model_point=), on the dimension line or shoulder of a feature-of-size dimension (dimension=), or free (position=).",
    Icon = "drawing_datum")]
public sealed class DrawingDatumOp : Operator
{
    [Prop("Sheet")] public string Sheet { get; set; } = "";
    [Prop("Letter", Description = "Empty = the next unused letter (I, O, Q skipped).")] public string Letter { get; set; } = "";
    [Prop("Dimension", Description = "Dimension id (or \"last\") of a feature of size (the datum is its axis or centre plane).")] public string Dimension { get; set; } = "";
    [Prop("View")] public string View { get; set; } = "";
    [Prop("Point", Description = "Sheet point (mm) on the edge (or silhouette) that is the datum feature.")] public Vec2d? Point { get; set; }
    [Prop("Model Point", Description = "Alternative: world point (mm) on the edge.")] public Vec3d? ModelPoint { get; set; }
    [Prop("Position", Description = "Sheet point of the letter box centre; empty = automatic (10 mm off the edge, away from the view).")] public Vec2d? Position { get; set; }
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var letter = string.IsNullOrWhiteSpace(Letter) ? d.NextDatumLetter() : Letter.Trim().ToUpperInvariant();
        if (letter is "I" or "O" or "Q") return Fail(ctx, $"Datum letters I, O and Q are not used (ASME Y14.5).");
        if (d.Sheets.SelectMany(s => s.Datums).Any(x => string.Equals(x.Letter, letter, StringComparison.OrdinalIgnoreCase)))
            ctx.Report(ReportLevel.Warning, $"Datum {letter} already exists on the drawing.");
        var dt = new DrawingDatum { Id = d.NewId("datum"), Letter = letter };
        DrawingSheet sheet;
        if (!string.IsNullOrWhiteSpace(Dimension))
        {
            var fd = d.FindDimensionOrLast(Dimension) ?? throw new ArgumentException($"No dimension '{Dimension}'.");
            sheet = fd.Sheet;
            dt.DimensionId = fd.Dim.Id;
        }
        else if (Point != null || ModelPoint != null)
        {
            sheet = DrawingOpsUtil.Sheet(ctx, Sheet, View);
            var placed = DrawingOpsUtil.Place(ctx, sheet);
            var pv = GdtAttach.ViewFor(ctx, sheet, placed, View, Point) ?? throw new ArgumentException("No view at that point.");
            var hit = GdtAttach.Target(pv, Point, ModelPoint) ?? throw new ArgumentException("No edge there for the datum symbol.");
            dt.ViewId = pv.View.Id; dt.Target = hit.Ref; dt.TargetT = hit.T;
            if (Position == null)
            {
                // Off the edge, perpendicular to it, on the side away from the view.
                GdtPlacement.TargetPoint(pv, hit.Ref, hit.T, out var tp, out var line, out _);
                var away = GdtAttach.Away(pv, tp);
                var dir = away;
                if (line is { } ln && Vec2d.Distance(ln.A, ln.B) > 1e-9)
                {
                    var nrm = (ln.B - ln.A).Normalized().Perp();
                    dir = Vec2d.Dot(nrm, away) >= 0 ? nrm : -nrm;
                }
                // Leader length: 8 mm plus two text heights (sheet mm).
                dt.Offset = dir * (8 + 2 * d.Settings.TextHeight);
            }
        }
        else
        {
            sheet = DrawingOpsUtil.Sheet(ctx, Sheet);
            if (Position == null) return Fail(ctx, "Attach the datum symbol (dimension=, point= or model_point=) or give its position.");
            dt.Offset = Position.Value;
        }
        sheet.Datums.Add(dt);
        if (Position is { } pos && (dt.DimensionId != null || dt.ViewId != null))
        {
            SheetComposer.Compose(ctx.Session, sheet, wait: true, out var layout);
            dt.Offset = pos - (layout.AnnotationBases.TryGetValue(dt.Id, out var b) ? b : Vec2d.Zero);
        }
        else if (Position == null && dt.ViewId != null)
        {
            double half = d.Settings.TextHeight;
            GdtAttach.Clear(ctx, sheet, dt.Id, () => dt.Offset, o => dt.Offset = o, dt.Offset, c => new Box2d(c - new Vec2d(half, half), c + new Vec2d(half, half)));
        }
        Created = dt.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("drawing.edit_datum", "Edit Datum Feature", Description = "Change a datum feature symbol's letter.", Icon = "drawing_datum")]
public sealed class DrawingEditDatumOp : Operator
{
    [Prop("Datum", Description = "Datum symbol id.")] public string Datum { get; set; } = "";
    [Prop("Letter")] public string? Letter { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var fd = ctx.Doc.Drawing.FindDatum(Datum);
        if (fd == null) return Fail(ctx, $"No datum symbol '{Datum}'.");
        if (Letter != null)
        {
            var l = Letter.Trim().ToUpperInvariant();
            if (l.Length == 0 || l is "I" or "O" or "Q") return Fail(ctx, "Use a datum letter other than I, O or Q.");
            fd.Value.Datum.Letter = l;
        }
        return OpStatus.Finished;
    }
}

[Operator("drawing.broken_out_section", "Broken-Out Section",
    Description = "Remove material inside a closed boundary on a base or projected view down to a depth: the cut face is hatched and the boundary is a thin break line where it crosses material.",
    Icon = "drawing_broken_out")]
public sealed class DrawingBrokenOutOp : Operator
{
    [Prop("View")] public string View { get; set; } = "";
    [Prop("Boundary", Description = "Sheet points (mm) of the closed boundary, at least three.")] public List<Vec2d> Boundary { get; set; } = new();
    [Prop("Model Boundary", Description = "Alternative: world points (mm), seen along the view direction.")] public List<Vec3d> ModelBoundary { get; set; } = new();
    [Prop("Spline", Description = "A smooth closed spline through the points (else straight segments).")] public bool Spline { get; set; } = true;
    [Prop("Depth", Description = "Model mm removed from the front of the view's bodies; empty = half way through (or to point=).")] public double? Depth { get; set; }
    [Prop("Point", Description = "Alternative to depth: a world point the cut face passes through (e.g. on a hole axis).")] public Vec3d? Point { get; set; }
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, view) = DrawingOpsUtil.View(ctx, View);
        if (view.Kind is DrawingViewKind.Section or DrawingViewKind.Detail) return Fail(ctx, "Broken-out sections go on base or projected views.");
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        var pv = placed[view.Id];
        if (pv.Geometry == null) return Fail(ctx, "The view has no geometry.");
        // Boundary in view-plane coordinates (model mm), so it scales and moves with the view.
        var pts = Boundary.Select(pv.FromSheet).Concat(ModelBoundary.Select(pv.Frame.Project)).ToList();
        if (pts.Count < 3) return Fail(ctx, "A broken-out boundary needs at least three points.");
        var b = new DrawingBreakOut { Id = d.NewId("brk"), Boundary = pts, Spline = Spline };
        // Shoelace signed area; near zero means the points are collinear or coincide.
        if (Math.Abs(Polygon2d.SignedArea(b.Polygon())) < 1e-6) return Fail(ctx, "The boundary encloses no area.");
        // Depth is measured from the front of the bodies' bounding box, toward the back (model mm).
        var (front, back) = DepthRange(pv);
        b.Depth = Depth ?? (Point is { } p ? front - pv.Frame.Depth(p) : (front - back) / 2);
        if (!(b.Depth > 0)) return Fail(ctx, "The depth must reach into the part (positive, from its front).");
        view.BreakOuts.Add(b);
        Created = b.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    /// <summary>Depth (p·toward) of the front and back of the view's bodies' bounding box.</summary>
    public static (double Front, double Back) DepthRange(PlacedView pv)
    {
        // The 8 corners of the world bounding box, picked by the three bits of i; their depths along the view
        // direction give the nearest (front, largest) and farthest (back) values.
        var box = pv.Geometry!.WorldBounds;
        double front = double.MinValue, back = double.MaxValue;
        for (int i = 0; i < 8; i++)
        {
            var c = new Vec3d((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            double z = pv.Frame.Depth(c);
            front = Math.Max(front, z); back = Math.Min(back, z);
        }
        return (front, back);
    }
}

[Operator("drawing.edit_broken_out", "Edit Broken-Out Section", Description = "Change a broken-out section's depth or its spline/polygon boundary.", Icon = "drawing_broken_out")]
public sealed class DrawingEditBrokenOutOp : Operator
{
    [Prop("Broken Out", Description = "Broken-out section id.")] public string BrokenOut { get; set; } = "";
    [Prop("Depth", Description = "Model mm from the front of the view's bodies.")] public double? Depth { get; set; }
    [Prop("Point", Description = "Alternative: a world point the cut face passes through.")] public Vec3d? Point { get; set; }
    [Prop("Spline")] public bool? Spline { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var fb = ctx.Doc.Drawing.FindBreakOut(BrokenOut);
        if (fb == null) return Fail(ctx, $"No broken-out section '{BrokenOut}'.");
        var (sheet, view, b) = fb.Value;
        if (Depth is { } dp) b.Depth = Math.Max(1e-3, dp);
        if (Point is { } p)
        {
            var pv = DrawingOpsUtil.Place(ctx, sheet)[view.Id];
            if (pv.Geometry == null) return Fail(ctx, "The view has no geometry.");
            b.Depth = Math.Max(1e-3, DrawingBrokenOutOp.DepthRange(pv).Front - pv.Frame.Depth(p));
        }
        if (Spline is { } sp) b.Spline = sp;
        return OpStatus.Finished;
    }
}
