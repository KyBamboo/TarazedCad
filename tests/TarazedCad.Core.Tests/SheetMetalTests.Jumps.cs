using TarazedCad.Core.Session;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// Folds that keep to their edges when the part changes under them. The author saw folds jump to another edge "after moving the
/// box / projected holes" on another computer (Dec 2026) and could not show it again; these tests try to make it happen.
/// A flange keeps its edge by a remembered point and direction (TopoRef): when the plate is moved or resized, or holes
/// change the numbering of its edges, the edge is found again by that. Each case is checked against the same part built
/// from scratch where it ends up: the same volume and bounds, and (on the exact kernels) the two bodies one inside the
/// other, so a fold on any other edge, or a hole on any other face, would show.
/// </summary>
public static partial class SheetMetalTests
{
    /// <summary>
    /// The rule and a plate driven by parameters: its corner at (ox, oy) from the sketch's origin, w × h, metal from
    /// z = 0 to 2. The rectangle is drawn where the parameters put it and every value is more than 0, so that each
    /// dimension has one way to go when it is changed.
    /// </summary>
    private static void ParamPlate(CadSession s, double ox, double oy, double w, double h)
    {
        Rule(s);
        foreach (var (name, value) in new[] { ("ox", ox), ("oy", oy), ("w", w), ("h", h) })
            Ok(s.Call("param.add", A(("name", name), ("expression", $"{value} mm"))), s);
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = ox, Y1 = oy, X2 = ox + w, Y2 = oy + h }), s);
        var id = s.ActiveSketchId!;
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        // The sketch's origin point (as clicking on the origin makes it), the rectangle's corner at (ox, oy), its bottom
        // and left lines.
        int origin = model.OriginPoint();
        int corner = model.Points.Single(p => !p.IsReference && Math.Abs(p.X - ox) < 1e-9 && Math.Abs(p.Y - oy) < 1e-9).Id;
        var lines = model.Curves.Where(c => c.Type == SkCurveType.Line).ToList();
        int bottom = lines.Single(c => model.Point(c.PointIds[0]).Y == oy && model.Point(c.PointIds[1]).Y == oy).Id;
        int left = lines.Single(c => model.Point(c.PointIds[0]).X == ox && model.Point(c.PointIds[1]).X == ox).Id;
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{origin},{corner}"), ("value", "ox"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{origin},{corner}"), ("value", "oy"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{bottom}"), ("value", "w"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{left}"), ("value", "h"))), s);
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), s);
        Ok(s.Call("feature.sheet_flange", A(("rule", "Test"), ("name", "Plate"))), s);
        Good(s);
        PlateAt(s, ox, oy, w, h);
    }

    /// <summary>The plate moved and resized by its parameters, and checked to stand where they put it.</summary>
    private static void MoveTo(CadSession s, double ox, double oy, double w, double h)
    {
        foreach (var (name, value) in new[] { ("ox", ox), ("oy", oy), ("w", w), ("h", h) })
            Ok(s.Call("param.set", A(("name", name), ("expression", $"{value} mm"))), s);
        PlateAt(s, ox, oy, w, h);
    }

    /// <summary>The first plate's outline is the rectangle (ox, oy) to (ox + w, oy + h).</summary>
    private static void PlateAt(CadSession s, double ox, double oy, double w, double h)
    {
        var box = s.State.Sheets.Values.Single().Plates[0].Outline.Bounds();
        Assert.True(Math.Abs(box.Min.X - ox) < 1e-9 && Math.Abs(box.Min.Y - oy) < 1e-9 && Math.Abs(box.Max.X - ox - w) < 1e-9 && Math.Abs(box.Max.Y - oy - h) < 1e-9,
            $"the plate stands at ({ox}, {oy}), {w} x {h}: it is {box.Min}..{box.Max}");
    }

    /// <summary>The four edges of the plate's top face where it stands at (ox, oy), w × h: far, near, left, right.</summary>
    private static string[] PlateEdges(double ox, double oy, double w, double h) => new[]
    {
        $"X: {ox + w / 2}, {oy + h}, 2", $"X: {ox + w / 2}, {oy}, 2", $"Y: {ox}, {oy + h / 2}, 2", $"Y: {ox + w}, {oy + h / 2}, 2",
    };

    /// <summary>The flat face of the body nearest a point whose normal is the one given (for a sketch on a wall).</summary>
    private static int FaceNear(CadSession s, Vec3d p, Vec3d normal)
    {
        var mesh = s.State.Bodies.Single(b => b.Shape != null).Mesh(s.Kernel, s.Evaluator.Tessellation);
        int best = -1; double bd = double.MaxValue;
        for (int f = 0; f < mesh.Faces.Count; f++)
        {
            if (mesh.Faces[f].Kind != SurfaceKind.Plane || Vec3d.Dot(mesh.FaceNormal(f), normal) < 0.999) continue;
            double d = Vec3d.Distance(mesh.FaceCentroid(f), p);
            if (d < bd) { bd = d; best = f; }
        }
        Assert.True(best >= 0, $"a face near {p} facing {normal}");
        return best;
    }

    /// <summary>
    /// Holes from projected geometry: a sketch on a flat face (picked by a point near its middle and its normal), the
    /// face projected into it, and circles tied to the projection, each centre dimensioned from the projected outline's
    /// lower-left corner by (dx, dy) (the dimensions say what is given: a length, or an expression of the plate's
    /// parameters worth dx, dy now) and its diameter given: they follow the face when it moves. Cut through, as "name".
    /// </summary>
    private static void ProjectedHoles(CadSession s, Vec3d near, Vec3d normal, string name, params (double Dx, string DxSaid, double Dy, string DySaid, double D)[] holes)
    {
        var key = s.State.Bodies.Single(b => b.Shape != null).Key;
        int face = FaceNear(s, near, normal);
        Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Ok(s.Call("sketch.create"), s);
        var id = s.ActiveSketchId!;
        Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Ok(s.Call("sketch.project"), s);
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        // The projected outline's corner nearest its lower left (the ends of the projected lines).
        var ends = model.Curves.SelectMany(c => c.PointIds).Distinct().Select(model.Point).ToList();
        Assert.True(ends.Count >= 3, "the face was projected");
        var corner = ends.OrderBy(p => p.X + p.Y).First();
        foreach (var (dx, dxSaid, dy, dySaid, d) in holes)
        {
            Ok(s.Call("sketch.circle", new { X = corner.X + dx, Y = corner.Y + dy, Radius = d / 2 }), s);
            var circle = model.Curves[^1];
            Assert.True(circle.Type == SkCurveType.Circle, "the circle just drawn");
            Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{corner.Id},{circle.PointIds[0]}"), ("value", dxSaid))), s);
            Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{corner.Id},{circle.PointIds[0]}"), ("value", dySaid))), s);
            Ok(s.Call("sketch.dimension", A(("type", "Diameter"), ("entities", $"{circle.Id}"), ("value", $"{d} mm"))), s);
        }
        Ok(s.Call("sketch.finish"), s);
        // The circles' own profiles: a region whose outline is one whole circle.
        var regions = s.State.Sketches[id].Regions;
        var circles = Enumerable.Range(0, regions.Count).Where(i => regions[i].Outer.Segments is [CircleSeg2d]).ToList();
        Assert.Equal(holes.Length, circles.Count, "each circle is a profile of its own");
        for (int i = 0; i < circles.Count; i++)
            Ok(s.Call("select.item", A(("kind", "Profile"), ("key", id), ("index", circles[i]), ("extend", i > 0))), s);
        Ok(s.Call("feature.extrude", A(("extent", "ThroughAll"), ("operation", "Cut"), ("flip", true), ("name", name))), s);
        Good(s);
    }

    /// <summary>Two holes in the plate 12 mm from its far edge and 20 mm in from its ends, before the flanges.</summary>
    private static void HolesInThePlate(CadSession s, double ox, double oy, double w, double h) =>
        ProjectedHoles(s, new Vec3d(ox + w / 2, oy + h / 2, 2), Vec3d.UnitZ, "Plate holes",
            (20, "20 mm", h - 12, "h - 12 mm", 6), (w - 20, "w - 20 mm", h - 12, "h - 12 mm", 6));

    /// <summary>Two holes in the wall on the plate's far edge (its outside face, facing +Y), after the flanges.</summary>
    private static void HolesInTheFarWall(CadSession s, double ox, double oy, double w, double h) =>
        ProjectedHoles(s, new Vec3d(ox + w / 2, oy + h, 11), Vec3d.UnitY, "Wall holes", (15, "15 mm", 10, "10 mm", 6), (30, "30 mm", 10, "10 mm", 4));

    /// <summary>
    /// What a design came to against the same part built from scratch: the same volume and bounds and, on the exact
    /// kernels, each inside the other (their common volume the whole), so no fold, wall or hole is anywhere else.
    /// </summary>
    private static void SameAs(CadSession s, CadSession fresh, string kernel, string what)
    {
        Good(s);
        Good(fresh);
        Shape a = Body(s), b = Body(fresh);
        Assert.True(s.Kernel.IsValid(a, out var problem), $"{what}: not sound: {problem}");
        double va = s.Kernel.MassProperties(a).Volume, vb = fresh.Kernel.MassProperties(b).Volume;
        Assert.RelNear(vb, va, Tol(kernel), $"{what}: volume against the part built where it ends up");
        var ba = s.Kernel.Bounds(a); var bb = fresh.Kernel.Bounds(b);
        double tol = kernel == "mesh" ? 5e-3 : 1e-7;
        Assert.True(Vec3d.Distance(ba.Min, bb.Min) < tol && Vec3d.Distance(ba.Max, bb.Max) < tol, $"{what}: bounds {ba.Min}..{ba.Max}, built where it ends up {bb.Min}..{bb.Max}");
        if (kernel == "mesh") return;
        var common = s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, a, new[] { s.Kernel.Deserialize(fresh.Kernel.Serialize(b)) })).Volume;
        Assert.RelNear(va, common, 1e-7, $"{what}: the two are one inside the other (a fold, wall or hole elsewhere would leave less in common)");
    }

    /// <summary>
    /// The plate moved and resized under its folds (its sketch's dimensions changed): a tray of four walls with closed
    /// corners, and two flanges and a hem each on its own edge. Each lands as the part built there.
    /// </summary>
    [Test]
    public static void FoldsKeepToTheirEdgesWhenThePlateIsMovedOrResized() => Kernels.ForEach((s, kernel) =>
    {
        foreach (bool tray in new[] { true, false })
            foreach (var (ox, oy, w, h) in Moves)
            {
                string what = $"{(tray ? "tray" : "two flanges and a hem")} moved to ({ox}, {oy}), {w} x {h}";
                s.New();
                ParamPlate(s, 10, 10, 100, 60);
                Build(s, tray, 10, 10, 100, 60);
                MoveTo(s, ox, oy, w, h);
                using var fresh = new CadSession(Fresh(kernel));
                ParamPlate(fresh, ox, oy, w, h);
                Build(fresh, tray, ox, oy, w, h);
                SameAs(s, fresh, kernel, what);
            }
    });

    /// <summary>Where the plate of 100 × 60 at (10, 10) is taken: moved, made wider and lower, lower, narrower and
    /// taller, and moved clear of where it was.</summary>
    private static readonly (double Ox, double Oy, double W, double H)[] Moves =
        { (50, 35, 100, 60), (10, 10, 140, 45), (10, 10, 100, 30), (5, 40, 70, 90), (130, 80, 100, 60) };

    /// <summary>
    /// The plate moved by a Move put in before the flanges (the timeline rolled back to just after the plate): the
    /// flanges, made where the plate was, follow it. (Before v193 the tray's flange lost its edge on the mesh kernel.)
    /// </summary>
    [Test]
    public static void FoldsKeepToTheirEdgesWhenThePlateIsMovedBeforeThem() => Kernels.ForEach((s, kernel) =>
    {
        foreach (bool tray in new[] { true, false })
        {
            string what = tray ? "tray, plate moved before it" : "two flanges and a hem, plate moved before them";
            s.New();
            ParamPlate(s, 10, 10, 100, 60);
            Build(s, tray, 10, 10, 100, 60);
            var plate = s.Doc.Features.First(f => f.Name == "Plate");
            Ok(s.Call("timeline.move_marker", A(("position", s.Doc.IndexOf(plate.Id) + 1))), s);
            var key = s.State.Bodies.Single(b => b.Shape != null).Key;
            Ok(s.Call("feature.move", A(("bodies", new List<string> { key }), ("dx", "40 mm"), ("dy", "25 mm"))), s);
            Ok(s.Call("timeline.move_marker", A(("position", -1))), s);
            using var fresh = new CadSession(Fresh(kernel));
            ParamPlate(fresh, 50, 35, 100, 60);
            Build(fresh, tray, 50, 35, 100, 60);
            SameAs(s, fresh, kernel, what);
        }
    });

    /// <summary>
    /// Holes drawn on the plate's projected outline before the folds (their edges renumber the plate's), and then the
    /// plate moved and resized: the holes keep to the plate and the folds to their edges. (Before v193, moved by (8, 4)
    /// the cut took the plate around the holes instead of the holes, leaving two discs.) The moves are small ones: a
    /// sketch on a face, and projected edges, are found again by where they were and are lost when the part moves
    /// much further (its features say so and ask for them to be picked again).
    /// </summary>
    [Test]
    public static void FoldsAndProjectedHolesKeepToTheirPlaces() => Kernels.ForEach((s, kernel) =>
    {
        foreach (bool tray in new[] { true, false })
            foreach (var (ox, oy, w, h) in new[] { (18.0, 14.0, 100.0, 60.0), (10.0, 10.0, 110.0, 60.0), (10.0, 10.0, 100.0, 50.0), (10.0, 10.0, 140.0, 45.0) })
            {
                string what = $"holes, {(tray ? "tray" : "two flanges and a hem")}, then the plate moved to ({ox}, {oy}), {w} x {h}";
                s.New();
                ParamPlate(s, 10, 10, 100, 60);
                HolesInThePlate(s, 10, 10, 100, 60);
                Build(s, tray, 10, 10, 100, 60);
                MoveTo(s, ox, oy, w, h);
                using var fresh = new CadSession(Fresh(kernel));
                ParamPlate(fresh, ox, oy, w, h);
                HolesInThePlate(fresh, ox, oy, w, h);
                Build(fresh, tray, ox, oy, w, h);
                SameAs(s, fresh, kernel, what);
            }
    });

    /// <summary>
    /// Where each edge lies on its plate is noted when it is picked and saved with the design: saved, opened and then
    /// moved, the folds still keep to their edges. A design saved before v193 has no notes and gets none from edges
    /// picked before (their points may lie where the plate no longer is): changing its flange leaves it as it was.
    /// </summary>
    [Test]
    public static void WhereTheEdgesLieIsSavedAndOldDesignsAreLeftAsTheyWere() => Kernels.ForEach((s, kernel) =>
    {
        ParamPlate(s, 10, 10, 100, 60);
        Build(s, false, 10, 10, 100, 60);
        string path = Path.Combine(Path.GetTempPath(), $"sheet_jump_{Guid.NewGuid():N}.apx");
        try { s.Save(path); s.Open(path); } finally { File.Delete(path); }
        var flanges = s.Doc.Features.OfType<SheetEdgeFlangeFeature>().ToList();
        var hem = s.Doc.Features.OfType<SheetHemFeature>().Single();
        Assert.True(flanges.Count == 2 && flanges.All(f => f.EdgeSides is [{ Side: >= 0, Top: true }]) && hem.EdgeSides is [{ Top: true }], "each fold's edge noted, saved and read back");
        Assert.True(flanges.All(f => f.EdgeSides![0].Edge == f.Edges[0]) && hem.EdgeSides![0].Edge == hem.Edges[0], "each note is for its fold's edge");
        MoveTo(s, 50, 35, 100, 60);
        using (var fresh = new CadSession(Fresh(kernel)))
        {
            ParamPlate(fresh, 50, 35, 100, 60);
            Build(fresh, false, 50, 35, 100, 60);
            SameAs(s, fresh, kernel, "saved, opened and moved");
        }

        s.Open(Path.Combine(AppContext.BaseDirectory, "Data", "sheet_tray_v188.apx"));
        var old = s.Doc.Features.OfType<SheetEdgeFlangeFeature>().Single();
        Assert.True(old.EdgeSides == null, "a design from before v193 has no notes");
        Ok(s.Call("timeline.set_property", A(("feature", old.Name), ("property", "height"), ("value", "20 mm"))), s);
        Assert.True(old.EdgeSides == null, "and changing its flange makes none from the edges it was saved with");
        Good(s);
    });

    /// <summary>
    /// Not sheet metal alone: a circle in a rectangle, the circle extruded, and the circle then moved by its dimension
    /// further than its own size. The extrusion keeps to the circle (the region in its place in the sketch's list, of
    /// the same size), where before v193 it took the rectangle around it (the region the picked point was left in).
    /// </summary>
    [Test]
    public static void AProfileMovedFurtherThanItsSizeIsStillThatProfile() => Kernels.ForEach((s, kernel) =>
    {
        Ok(s.Call("param.add", A(("name", "hx"), ("expression", "30 mm"))), s);
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = 0.0, Y1 = 0.0, X2 = 100.0, Y2 = 60.0 }), s);
        Ok(s.Call("sketch.circle", new { X = 30.0, Y = 30.0, Radius = 3.0 }), s);
        var id = s.ActiveSketchId!;
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        var circle = model.Curves.Single(c => c.Type == SkCurveType.Circle);
        int origin = model.OriginPoint();
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{origin},{circle.PointIds[0]}"), ("value", "hx"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{origin},{circle.PointIds[0]}"), ("value", "30 mm"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "Diameter"), ("entities", $"{circle.Id}"), ("value", "6 mm"))), s);
        Ok(s.Call("sketch.finish"), s);
        var regions = s.State.Sketches[id].Regions;
        int pin = Enumerable.Range(0, regions.Count).Single(i => regions[i].Outer.Segments is [CircleSeg2d]);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = id, Index = pin }), s);
        Ok(s.Call("feature.extrude", A(("distance", "10 mm"), ("name", "Pin"))), s);
        foreach (var x in new[] { 30.0, 60.0, 90.0, 12.0 })
        {
            Ok(s.Call("param.set", A(("name", "hx"), ("expression", $"{x} mm"))), s);
            Good(s);
            var body = Body(s);
            Assert.RelNear(Math.PI * 9 * 10, s.Kernel.MassProperties(body).Volume, Tol(kernel), $"the pin at x = {x} is the circle extruded");
            var box = s.Kernel.Bounds(body);
            Assert.Near(x, (box.Min.X + box.Max.X) / 2, kernel == "mesh" ? 5e-3 : 1e-6, $"the pin at x = {x} stands where the circle is");
        }
    });

    /// <summary>
    /// The folds of a case: the tray (one Edge Flange on all four edges, closed corners), or three of their own: an Edge
    /// Flange on the far edge, one at 60 degrees on the right edge and a Hem on the near edge.
    /// </summary>
    private static void Build(CadSession s, bool tray, double ox, double oy, double w, double h)
    {
        var edges = PlateEdges(ox, oy, w, h);
        if (tray) Flange(s, edges, ("height", "20 mm"), ("name", "Walls"));
        else
        {
            Flange(s, new[] { edges[0] }, ("height", "20 mm"), ("name", "Far wall"));
            Flange(s, new[] { edges[3] }, ("height", "15 mm"), ("angle", "60 deg"), ("name", "Right wall"));
            Pick(s, new[] { edges[1] });
            Ok(s.Call("feature.sheet_hem", A(("length", "8 mm"), ("name", "Near hem"))), s);
        }
        Good(s);
    }

    /// <summary>A kernel of the same kind as the session's, for the part built from scratch.</summary>
    private static IGeometryKernel Fresh(string kernel) => Kernels.All().Single(k => k.Name == kernel).Create();
}
