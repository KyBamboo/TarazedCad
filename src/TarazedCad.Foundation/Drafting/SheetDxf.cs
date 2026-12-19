using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Drafting;

/// <summary>
/// Writes <see cref="SheetGraphics"/> into a <see cref="DxfWriter"/>: one layer per line class (VISIBLE, HIDDEN, CENTER,
/// DIM, HATCH, TEXT, BORDER) with matching linetypes and lineweights; exact lines, arcs, circles and ellipses; HATCH
/// entities (ANSI31) for sections; SOLID arrowheads; TEXT. Coordinates are sheet millimetres (1:1 paper size).
/// </summary>
public static class SheetDxf
{
    /// <summary>
    /// Declares the drawing layers. Colours are AutoCAD Color Index numbers and lineweights are in hundredths of a
    /// millimetre (W050 = 0.50 mm), following the usual thick-visible / thin-hidden convention of engineering drawings.
    /// </summary>
    public static void AddLayers(DxfWriter w)
    {
        w.AddLayer("VISIBLE", DxfColors.White, DxfLinetypes.Continuous, DxfLineweights.W050);
        w.AddLayer("HIDDEN", DxfColors.Yellow, DxfLinetypes.Hidden2, DxfLineweights.W035);
        w.AddLayer("CENTER", DxfColors.Red, DxfLinetypes.Center2, DxfLineweights.W025);
        w.AddLayer("DIM", DxfColors.Cyan, DxfLinetypes.Continuous, DxfLineweights.W025);
        w.AddLayer("HATCH", DxfColors.Gray, DxfLinetypes.Continuous, DxfLineweights.W018);
        w.AddLayer("TEXT", DxfColors.White, DxfLinetypes.Continuous, DxfLineweights.W025);
        w.AddLayer("BORDER", DxfColors.White, DxfLinetypes.Continuous, DxfLineweights.W070);
    }

    /// <summary>Adds the sheet's entities, shifted by <paramref name="offset"/> (to lay several sheets out in model space).</summary>
    public static void Render(DxfWriter w, SheetGraphics sheet, Vec2d offset = default)
    {
        if (!w.LayerNames.Contains("VISIBLE")) AddLayers(w);
        Vec2d M(Vec2d p) => p + offset;
        foreach (var it in sheet.Items)
        {
            var layer = DraftStyles.Layer(it.Class);
            // Classes that share a layer but draw differently get per-entity overrides of the layer's defaults.
            DxfStyle style = it.Class switch
            {
                LineClass.Tangent => new DxfStyle(Layer: layer, Lineweight: DxfLineweights.W025),
                LineClass.CenterMark => new DxfStyle(Layer: layer, Linetype: DxfLinetypes.Continuous),
                LineClass.CuttingPlane => new DxfStyle(Layer: layer, Linetype: DxfLinetypes.Phantom2, Lineweight: DxfLineweights.W050),
                LineClass.Thin => new DxfStyle(Layer: layer, Lineweight: DxfLineweights.W025),
                _ => new DxfStyle(Layer: layer),
            };
            switch (it)
            {
                case SheetCurve c:
                    WriteCurve(w, c.Curve.Transformed(M), style);
                    break;
                case SheetFill f when f.Polygon.Count >= 3:
                    {
                        // DXF SOLID holds 3 or 4 corners; larger fills are fanned from the first corner, which is only
                        // right for convex shapes (arrowheads and symbol parts are).
                        var p = f.Polygon.Select(M).ToList();
                        if (p.Count == 3) w.Solid(p[0], p[1], p[2], null, style);
                        else if (p.Count == 4) w.Solid(p[0], p[1], p[2], p[3], style);
                        else for (int i = 1; i + 1 < p.Count; i++) w.Solid(p[0], p[i], p[i + 1], null, style);
                        break;
                    }
                case SheetHatch h:
                    WriteHatch(w, h, M);
                    break;
                case SheetText t:
                    WriteText(w, t, M, it.Class == LineClass.Dimension ? new DxfStyle(Layer: "DIM") : new DxfStyle(Layer: "TEXT"));
                    break;
            }
        }
    }

    private static void WriteCurve(DxfWriter w, Curve2d c, DxfStyle style)
    {
        switch (c)
        {
            case PolylineSeg2d p:
                w.Polyline(p.Points, p.Closed, style);
                break;
            case EllipseSeg2d e when Math.Abs(e.MajorRadius - e.MinorRadius) <= 1e-12 * e.MajorRadius:
                // A circle drawn as an ellipse (degenerate projection).
                if (e.IsClosed) w.Circle(e.Center, e.MajorRadius, style);
                else w.Arc(new ArcSeg2d(e.Center, e.MajorRadius, e.StartParam + e.Rotation, e.Sweep), style);
                break;
            // A circle seen edge-on: DXF ELLIPSE needs a minor/major ratio above 0, so write it as a polyline.
            case EllipseSeg2d e when e.MinorRadius <= 1e-9 * Math.Max(1, e.MajorRadius):
                {
                    var pts = e.Polyline(0.005);
                    w.Polyline(pts, false, style);
                    break;
                }
            default:
                w.Curve(c, style);
                break;
        }
    }

    private static void WriteHatch(DxfWriter w, SheetHatch h, Func<Vec2d, Vec2d> map)
    {
        var loops = h.Loops;
        if (h.ClipCenter is { } cc) loops = loops.Select(l => CurveUtil.ClipPolygonToCircle(l, cc, h.ClipRadius)).Where(l => l.Count >= 3).ToList();
        var boundary = loops.Where(l => l.Count >= 3 && Math.Abs(Polygon2d.SignedArea(l)) > 1e-9)
            .Select(l => new Loop2d(Enumerable.Range(0, l.Count).Select(i => (Curve2d)new LineSeg2d(map(l[i]), map(l[(i + 1) % l.Count]))).ToList())).ToList();
        if (boundary.Count == 0) return;
        // ANSI31: 45° lines 3.175 mm apart at scale 1.
        // (3.175 mm = 1/8 in.) The pattern already runs at 45°, so the rotation passed is the extra angle on top.
        var pattern = DxfHatchPattern.Ansi31(h.Spacing / 3.175, h.AngleDeg - 45);
        w.Hatch(boundary, pattern, new DxfStyle(Layer: "HATCH"));
    }

    private static void WriteText(DxfWriter w, SheetText t, Func<Vec2d, Vec2d> map, DxfStyle style)
    {
        if (!t.Text.Any(DraftFont.IsSymbol))
        {
            // One TEXT with the same justification, so CAD fonts of other widths stay aligned to the anchor.
            // DxfTextAlign is laid out as 3 horizontal values per vertical row, hence V·3 + H.
            w.Text(map(t.Position), t.Text, t.Height, t.Rotation, (DxfTextAlign)((int)t.V * 3 + (int)t.H), style);
            return;
        }
        // Text with GD&T or other symbols no CAD font has: split into runs, write the plain runs as left-aligned
        // TEXT at their measured offsets and draw each symbol as polylines from the drafting font's strokes.
        var origin = t.Position + DraftFont.AnchorOffset(t.Text, t.Height, t.H, t.V).Rotate(t.Rotation);
        foreach (var run in DraftFont.Runs(t.Text, t.Height))
        {
            var at = origin + new Vec2d(run.X, 0).Rotate(t.Rotation);
            if (run.Symbol == '\0')
            {
                if (!string.IsNullOrWhiteSpace(run.Text)) w.Text(map(at), run.Text, t.Height, t.Rotation, DxfTextAlign.BaselineLeft, style);
                continue;
            }
            foreach (var stroke in DraftFont.SymbolStrokes(run.Symbol, t.Height))
                w.Polyline(stroke.Select(p => map(at + p.Rotate(t.Rotation))).ToList(), false, style);
        }
    }
}
