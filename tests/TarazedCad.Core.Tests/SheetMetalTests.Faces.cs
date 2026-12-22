using TarazedCad.Core.Session;
using TarazedCad.Core.Data;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// Sketches on faces, and edges projected into them, that keep to their faces when the part changes under them: a
/// block, a turned part, a sheet plate and a sheet wall, each with holes drawn on a face's projected outline, then the
/// part moved and resized further than a quarter of its size (and back). Found by the fold tests (v193): a sketch on a
/// face was found again only by the point it was picked at, and was lost, or found on another face, when the part
/// moved far. Each case is checked against the same part built from scratch where it ends up (SameAs: volume, bounds
/// and, on the exact kernels, the common volume), so a hole on any other face, or anywhere else on its face, shows.
/// </summary>
public static partial class SheetMetalTests
{
    /// <summary>
    /// A rectangle driven by parameters on XY: its corner at (ox, oy) from the origin, w × h (each value more than 0, so
    /// that each dimension has one way to go). Returns the sketch's id; the sketch is finished.
    /// </summary>
    private static string ParamRectangle(CadSession s, double ox, double oy, double w, double h)
    {
        foreach (var (name, value) in new[] { ("ox", ox), ("oy", oy), ("w", w), ("h", h) })
            Ok(s.Call("param.add", A(("name", name), ("expression", $"{value} mm"))), s);
        Ok(s.Call("sketch.create", new { Plane = "XY" }), s);
        Ok(s.Call("sketch.rectangle", new { X1 = ox, Y1 = oy, X2 = ox + w, Y2 = oy + h }), s);
        var id = s.ActiveSketchId!;
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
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
        return id;
    }

    /// <summary>A block: the rectangle (ox, oy) w × h extruded "t" high (a parameter too).</summary>
    private static void ParamBlock(CadSession s, double ox, double oy, double w, double h, double t)
    {
        var id = ParamRectangle(s, ox, oy, w, h);
        Ok(s.Call("param.add", A(("name", "t"), ("expression", $"{t} mm"))), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), s);
        Ok(s.Call("feature.extrude", A(("distance", "t"), ("name", "Block"))), s);
        Good(s);
    }

    private static void SetParams(CadSession s, params (string Name, double Value)[] values)
    {
        foreach (var (name, value) in values)
            Ok(s.Call("param.set", A(("name", name), ("expression", $"{value} mm"))), s);
    }

    /// <summary>Two holes in the block's top face, dimensioned from its projected outline's corner.</summary>
    private static void HolesInTheTop(CadSession s, double ox, double oy, double w, double h, double t) =>
        ProjectedHoles(s, new Vec3d(ox + w / 2, oy + h / 2, t), Vec3d.UnitZ, "Top holes",
            (20, "20 mm", h - 12, "h - 12 mm", 6), (w - 20, "w - 20 mm", 12, "12 mm", 5));

    /// <summary>Two holes in the block's far side (facing +Y), dimensioned from its projected outline's corner.</summary>
    private static void HolesInTheSide(CadSession s, double ox, double oy, double w, double h, double t) =>
        ProjectedHoles(s, new Vec3d(ox + w / 2, oy + h, t / 2), Vec3d.UnitY, "Side holes",
            (15, "15 mm", 8, "8 mm", 5), (w - 15, "w - 15 mm", 8, "8 mm", 4));

    /// <summary>Where the block of 100 × 60 × 20 at (10, 10) is taken: (ox, oy, w, h, t).</summary>
    private static readonly (double Ox, double Oy, double W, double H, double T)[] BlockMoves =
    {
        (50, 35, 100, 60, 20), (10, 10, 140, 45, 20), (10, 10, 100, 60, 45), (5, 40, 70, 90, 30), (130, 80, 100, 60, 20), (10, 10, 100, 60, 20),
    };

    /// <summary>
    /// A block with holes in its top and in its far side, each drawn on the face's projected outline; the block then
    /// moved, made wider and lower, taller, narrower and moved clear of where it was (further than a quarter of its
    /// size), and taken back. The holes keep to their faces, where the part built there from scratch has them.
    /// </summary>
    [Test]
    public static void SketchesOnABlocksFacesKeepToThem() => Kernels.ForEach((s, kernel) =>
    {
        foreach (bool side in new[] { false, true })
        {
            s.New();
            ParamBlock(s, 10, 10, 100, 60, 20);
            if (side) HolesInTheSide(s, 10, 10, 100, 60, 20); else HolesInTheTop(s, 10, 10, 100, 60, 20);
            foreach (var (ox, oy, w, h, t) in BlockMoves)
            {
                string what = $"block with holes in its {(side ? "side" : "top")} moved to ({ox}, {oy}), {w} x {h} x {t}";
                SetParams(s, ("ox", ox), ("oy", oy), ("w", w), ("h", h), ("t", t));
                using var fresh = new CadSession(Fresh(kernel));
                ParamBlock(fresh, ox, oy, w, h, t);
                if (side) HolesInTheSide(fresh, ox, oy, w, h, t); else HolesInTheTop(fresh, ox, oy, w, h, t);
                SameAs(s, fresh, kernel, what);
            }
        }
    });

    /// <summary>
    /// A turned part (a tube of bore 5 and outside radius r, hgt long, revolved about Z) with a hole in its top end,
    /// dimensioned from the projected circles' centre; the tube made bigger, shorter and longer, and moved clear of where
    /// it was by a Move put in before the hole. The hole keeps to the end.
    /// </summary>
    [Test]
    public static void ASketchOnATurnedPartsEndKeepsToIt() => Kernels.ForEach((s, kernel) =>
    {
        s.New();
        Tube(s, 20, 30);
        HoleInTheEnd(s, 30);
        foreach (var (r, hgt) in new[] { (35.0, 30.0), (20.0, 10.0), (15.0, 45.0), (20.0, 30.0) })
        {
            string what = $"tube r {r}, {hgt} long";
            SetParams(s, ("r", r), ("hgt", hgt));
            using var fresh = new CadSession(Fresh(kernel));
            Tube(fresh, r, hgt);
            HoleInTheEnd(fresh, hgt);
            SameAs(s, fresh, kernel, what);
        }
        // Moved by a Move put in before the hole (the timeline rolled back to just after the tube).
        var tube = s.Doc.Features.First(f => f.Name == "Tube");
        Ok(s.Call("timeline.move_marker", A(("position", s.Doc.IndexOf(tube.Id) + 1))), s);
        var key = s.State.Bodies.Single(b => b.Shape != null).Key;
        Ok(s.Call("feature.move", A(("bodies", new List<string> { key }), ("dx", "60 mm"), ("dy", "45 mm"))), s);
        Ok(s.Call("timeline.move_marker", A(("position", -1))), s);
        using (var fresh = new CadSession(Fresh(kernel)))
        {
            Tube(fresh, 20, 30);
            var k2 = fresh.State.Bodies.Single(b => b.Shape != null).Key;
            Ok(fresh.Call("feature.move", A(("bodies", new List<string> { k2 }), ("dx", "60 mm"), ("dy", "45 mm"))), fresh);
            HoleInTheEnd(fresh, 30, new Vec3d(60, 45, 0));
            SameAs(s, fresh, kernel, "tube moved by (60, 45) before its hole");
        }
    });

    /// <summary>
    /// A tube about Z: bore radius 5, outside radius r, from z = 2 to 2 + hgt (r and hgt parameters). (It starts at 2,
    /// not 0: a distance of 0 from the origin does not hold the section's corner, which then slides when hgt changes.)
    /// </summary>
    private static void Tube(CadSession s, double r, double hgt)
    {
        Ok(s.Call("param.add", A(("name", "r"), ("expression", $"{r} mm"))), s);
        Ok(s.Call("param.add", A(("name", "hgt"), ("expression", $"{hgt} mm"))), s);
        Ok(s.Call("sketch.create", new { Plane = "XZ" }), s);
        var id = s.ActiveSketchId!;
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        // Where the XZ sketch puts world X and Z: its frame, for drawing the section in the right place.
        var frame = s.State.Sketches[id].Frame;
        Vec2d At(double x, double z) => frame.ToLocal(new Vec3d(x, 0, z));
        var a = At(5, 2); var b = At(r, 2 + hgt);
        Ok(s.Call("sketch.rectangle", new { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y }), s);
        int origin = model.OriginPoint();
        int inner = model.Points.Single(p => !p.IsReference && p.Id != origin && Vec2d.Distance(new Vec2d(p.X, p.Y), a) < 1e-9).Id;
        var lines = model.Curves.Where(c => c.Type == SkCurveType.Line).ToList();
        // The section's line along X (bottom) and along Z (inner side), in sketch coordinates.
        bool AlongX(SkCurve c) => Math.Abs(model.Point(c.PointIds[0]).Y - model.Point(c.PointIds[1]).Y) < 1e-9;
        int across = lines.First(c => AlongX(c) && Math.Abs(model.Point(c.PointIds[0]).Y - a.Y) < 1e-9).Id;
        int up = lines.First(c => !AlongX(c) && Math.Abs(model.Point(c.PointIds[0]).X - a.X) < 1e-9).Id;
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{origin},{inner}"), ("value", "5 mm"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{origin},{inner}"), ("value", "2 mm"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{across}"), ("value", "r - 5 mm"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{up}"), ("value", "hgt"))), s);
        Ok(s.Call("sketch.finish"), s);
        Ok(s.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), s);
        Ok(s.Call("feature.revolve", A(("axis", "Z"), ("extent", "Full"), ("name", "Tube"))), s);
        Good(s);
        var box = s.Kernel.Bounds(Body(s));
        Assert.True(Math.Abs(box.Max.Z - 2 - hgt) < 1e-6 && Math.Abs(box.Min.Z - 2) < 1e-6 && Math.Abs(box.Max.X - r) < (s.Kernel.Name == "mesh" ? 0.2 : 1e-6),
            $"the tube stands from 2 to {2 + hgt}, radius {r}: {box.Min}..{box.Max}");
    }

    /// <summary>
    /// A hole of 3 in the tube's top end (the annulus at z = 2 + hgt), about halfway across its wall: a sketch on the end,
    /// the end projected, the hole's centre dimensioned from the projected circles' centre by r/2 + 2.5 mm across and
    /// 2 mm up (a distance of 0 does not hold a point: the hole would stay where it was when the tube moves).
    /// </summary>
    private static void HoleInTheEnd(CadSession s, double hgt, Vec3d moved = default)
    {
        var key = s.State.Bodies.Single(b => b.Shape != null).Key;
        int face = FaceNear(s, moved + new Vec3d(12, 0, 2 + hgt), Vec3d.UnitZ);
        Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Ok(s.Call("sketch.create"), s);
        var id = s.ActiveSketchId!;
        Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Ok(s.Call("sketch.project"), s);
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        var centre = model.Curves.First(c => c.Type == SkCurveType.Circle && model.Point(c.PointIds[0]).IsReference).PointIds[0];
        var c0 = model.Point(centre);
        Ok(s.Call("sketch.circle", new { X = c0.X + 12, Y = c0.Y + 2, Radius = 1.5 }), s);
        var circle = model.Curves[^1];
        Ok(s.Call("sketch.dimension", A(("type", "HorizontalDistance"), ("entities", $"{centre},{circle.PointIds[0]}"), ("value", "r/2 + 2.5 mm"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "VerticalDistance"), ("entities", $"{centre},{circle.PointIds[0]}"), ("value", "2 mm"))), s);
        Ok(s.Call("sketch.dimension", A(("type", "Diameter"), ("entities", $"{circle.Id}"), ("value", "3 mm"))), s);
        Ok(s.Call("sketch.finish"), s);
        var regions = s.State.Sketches[id].Regions;
        int hole = Enumerable.Range(0, regions.Count).Single(i => regions[i].Outer.Segments is [CircleSeg2d c] && Math.Abs(c.Radius - 1.5) < 1e-9);
        Ok(s.Call("select.item", A(("kind", "Profile"), ("key", id), ("index", hole))), s);
        Ok(s.Call("feature.extrude", A(("extent", "ThroughAll"), ("operation", "Cut"), ("flip", true), ("name", "End hole"))), s);
        Good(s);
    }

    /// <summary>
    /// A sheet plate with holes drawn on its projected outline, and a tray built on it, then moved and resized further
    /// than a quarter of its size (the fold tests' small moves were all a sketch on a face could take before v193).
    /// </summary>
    [Test]
    public static void HolesInASheetPlateKeepToItWhenItMovesFar() => Kernels.ForEach((s, kernel) =>
    {
        foreach (var (ox, oy, w, h) in Moves)
        {
            string what = $"plate holes, tray, the plate moved to ({ox}, {oy}), {w} x {h}";
            s.New();
            ParamPlate(s, 10, 10, 100, 60);
            HolesInThePlate(s, 10, 10, 100, 60);
            Build(s, true, 10, 10, 100, 60);
            MoveTo(s, ox, oy, w, h);
            using var fresh = new CadSession(Fresh(kernel));
            ParamPlate(fresh, ox, oy, w, h);
            HolesInThePlate(fresh, ox, oy, w, h);
            Build(fresh, true, ox, oy, w, h);
            SameAs(s, fresh, kernel, what);
        }
    });

    /// <summary>
    /// Holes drawn on a sheet wall's projected outline (the far wall's outside face), then the plate under it moved by
    /// (8, 4) (where the fold tests found the wall's outline lost), moved far, resized, and taken back.
    /// </summary>
    [Test]
    public static void HolesInASheetWallKeepToIt() => Kernels.ForEach((s, kernel) =>
    {
        s.New();
        ParamPlate(s, 10, 10, 100, 60);
        Build(s, false, 10, 10, 100, 60);
        HolesInTheFarWall(s, 10, 10, 100, 60);
        foreach (var (ox, oy, w, h) in new[] { (18.0, 14.0, 100.0, 60.0), (50.0, 35.0, 100.0, 60.0), (10.0, 10.0, 140.0, 45.0), (130.0, 80.0, 100.0, 60.0), (10.0, 10.0, 100.0, 60.0) })
        {
            string what = $"far wall holes, the plate moved to ({ox}, {oy}), {w} x {h}";
            MoveTo(s, ox, oy, w, h);
            using var fresh = new CadSession(Fresh(kernel));
            ParamPlate(fresh, ox, oy, w, h);
            Build(fresh, false, ox, oy, w, h);
            HolesInTheFarWall(fresh, ox, oy, w, h);
            SameAs(s, fresh, kernel, what);
        }
    });

    /// <summary>
    /// What a sketch on a face is noted to stand on is saved with the design: saved, opened, then moved far, the holes
    /// keep to their face.
    /// </summary>
    [Test]
    public static void WhereASketchStandsIsSaved() => Kernels.ForEach((s, kernel) =>
    {
        ParamBlock(s, 10, 10, 100, 60, 20);
        HolesInTheTop(s, 10, 10, 100, 60, 20);
        string path = Path.Combine(Path.GetTempPath(), $"face_ref_{Guid.NewGuid():N}.apx");
        try { s.Save(path); s.Open(path); } finally { File.Delete(path); }
        SetParams(s, ("ox", 130), ("oy", 80), ("t", 45));
        using var fresh = new CadSession(Fresh(kernel));
        ParamBlock(fresh, 130, 80, 100, 60, 45);
        HolesInTheTop(fresh, 130, 80, 100, 60, 45);
        SameAs(s, fresh, kernel, "saved, opened and moved far");
    });

    /// <summary>
    /// A post standing over the block's back right corner, p high: 30 (above the block's top at 20), then 15 (below
    /// it). The block's top did not move, but the faces facing up changed order: the post's top was the uppermost and
    /// the block's top the next, now the other way round. The top holes stay on the block's top, and the projected
    /// outline on its edges (the post's corner edges are gone, so those projected lines stay with a warning), where the
    /// part built with the post at 15 has them; and back to 30.
    /// </summary>
    [Test]
    public static void ASketchStaysOnItsFaceWhenAnotherOvertakesIt() => Kernels.ForEach((s, kernel) =>
    {
        static void Post(CadSession c, double p)
        {
            Ok(c.Call("param.add", A(("name", "p"), ("expression", $"{p} mm"))), c);
            Ok(c.Call("sketch.create", new { Plane = "XY" }), c);
            Ok(c.Call("sketch.rectangle", new { X1 = 100.0, Y1 = 60.0, X2 = 125.0, Y2 = 85.0 }), c);
            var id = c.ActiveSketchId!;
            Ok(c.Call("sketch.finish"), c);
            Ok(c.Call("select.item", new { Kind = "Profile", Key = id, Index = 0 }), c);
            Ok(c.Call("feature.extrude", A(("distance", "p"), ("operation", "Join"), ("name", "Post"))), c);
            Good(c);
        }
        s.New();
        ParamBlock(s, 10, 10, 100, 60, 20);
        Post(s, 30);
        HolesInTheTop(s, 10, 10, 100, 60, 20);
        foreach (double p in new[] { 15.0, 30.0 })
        {
            SetParams(s, ("p", p));
            using var fresh = new CadSession(Fresh(kernel));
            ParamBlock(fresh, 10, 10, 100, 60, 20);
            Post(fresh, p);
            HolesInTheTop(fresh, 10, 10, 100, 60, 20);
            SameAs(s, fresh, kernel, $"block with a post {p} high and holes in its top");
        }
    });
}
