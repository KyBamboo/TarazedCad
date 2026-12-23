using System.Globalization;
using TarazedCad.Core.Session;
using TarazedCad.Core.Features;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Sketching;
using TarazedCad.Testing;

/// <summary>
/// Sketches, and primitives and planes, on faces of a part a Move turns (v193): a block turned by 30°, 90° and 180°
/// about X, Y and Z, with holes drawn on its top, its far side or its end, then the turn changed. Before, a face was
/// noted by which way it faced, so once the turn changed the note no longer fitted and the face was looked for where it
/// had been: lost, or another face taken. Now it is noted in the body's own frame and carried along with the body, and
/// what stands on it turns with it. Each case is checked against the same part built with the holes made at the first
/// angle and then turned on by a second Move (what keeping to the face means), and, where a sketch put on the face at
/// the new angle gets the same axes, against the part built at the new angle from scratch too (SameAs: volume, bounds
/// and, on the exact kernels, the common volume).
/// </summary>
public static partial class SheetMetalTests
{
    /// <summary>The middle of the block of 100 × 60 × 20 at (10, 10): what the Moves here turn it about.</summary>
    private static readonly Vec3d TurnPivot = new(60, 40, 10);
    private const string TurnOrigin = "60, 40, 10";

    /// <summary>Three faces of that block before it is turned: a point near the middle of each, and its normal.</summary>
    private static readonly (string Name, Vec3d At, Vec3d Normal)[] BlockFaces =
    {
        ("top", new Vec3d(60, 40, 20), Vec3d.UnitZ), ("far side", new Vec3d(60, 70, 10), Vec3d.UnitY), ("end", new Vec3d(110, 40, 10), Vec3d.UnitX),
    };

    /// <summary>The angle a block is first turned by, then what it is changed to in turn.</summary>
    private static readonly (double From, double[] To)[] TurnChanges = { (30, new[] { 90.0, 180, 30 }), (90, new[] { 180.0, 30 }), (180, new[] { 30.0, 90 }) };

    private static Vec3d AxisOf(char axis) => axis switch { 'X' => Vec3d.UnitX, 'Y' => Vec3d.UnitY, _ => Vec3d.UnitZ };

    /// <summary>A turn of <paramref name="deg"/> degrees about <paramref name="axis"/> through <paramref name="pivot"/>, as a Move makes it.</summary>
    private static Mat4d TurnBy(char axis, double deg, Vec3d pivot) => Mat4d.RotateAbout(pivot, AxisOf(axis), deg * Math.PI / 180);

    private static string Mm(double v) => v.ToString("R", CultureInfo.InvariantCulture) + " mm";
    private static string Deg(double deg) => deg.ToString("R", CultureInfo.InvariantCulture) + " deg";
    private static void AddDeg(CadSession s, string name, double deg) => Ok(s.Call("param.add", A(("name", name), ("expression", Deg(deg)), ("unit", "Angle"))), s);
    private static void SetDeg(CadSession s, string name, double deg) => Ok(s.Call("param.set", A(("name", name), ("expression", Deg(deg)))), s);
    private static List<string> Solids(CadSession s) => s.State.Bodies.Where(b => b.Shape != null).Select(b => b.Key).ToList();

    /// <summary>A Move turning bodies by <paramref name="angle"/> about <paramref name="axis"/> through <paramref name="origin"/> (and carrying them by dy); a copy if asked.</summary>
    private static void TurnMove(CadSession s, IEnumerable<string> keys, char axis, string angle, string origin, bool copy = false, string dy = "0 mm", string name = "Turn")
    {
        Ok(s.Call("feature.move", A(("bodies", keys.ToList()), ($"r{char.ToLowerInvariant(axis)}", angle), ("origin", origin), ("copy", copy), ("dy", dy), ("name", name))), s);
        Good(s);
    }

    /// <summary>The flat face of body <paramref name="key"/> nearest a point whose normal is the one given.</summary>
    private static int FaceOn(CadSession s, string key, Vec3d p, Vec3d normal)
    {
        var mesh = s.State.Body(key)!.Mesh(s.Kernel, s.Evaluator.Tessellation);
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
    /// Two holes near the middle of a rectangular face of body <paramref name="key"/>: a sketch on the face, the face
    /// projected, and two circles each held by its distances from two of the projected corners (the corner lowest in
    /// the sketch and the far end of its long side) and its diameter, so they are held the same whichever way the
    /// sketch's axes lie on the face. Cut through, as <paramref name="name"/>.
    /// </summary>
    private static void HolesInTheMiddle(CadSession s, string key, Vec3d near, Vec3d normal, string name)
    {
        int face = FaceOn(s, key, near, normal);
        Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Ok(s.Call("sketch.create"), s);
        var id = s.ActiveSketchId!;
        Ok(s.Call("select.item", new { Kind = "Face", Key = key, Index = face }), s);
        Ok(s.Call("sketch.project"), s);
        var model = ((SketchFeature)s.Doc.FindFeature(id)!).Model;
        // The face's corners (the projected lines' ends, each place once), from the lowest in the sketch.
        var corners = model.Curves.SelectMany(c => c.PointIds).Select(model.Point)
            .GroupBy(p => (Math.Round(p.X, 6), Math.Round(p.Y, 6))).Select(g => g.First()).OrderBy(p => p.X + p.Y).ToList();
        Assert.Equal(4, corners.Count, "the face's four corners were projected");
        Vec2d P(int i) => new(corners[i].X, corners[i].Y);
        // The lowest corner's neighbours: the nearer ends its short side, the farther its long side; the last one is opposite.
        var near2 = Enumerable.Range(1, 3).OrderBy(i => Vec2d.Distance(P(0), P(i))).ToList();
        int shortEnd = near2[0], longEnd = near2[1], opposite = near2[2];
        Vec2d mid = (P(0) + P(opposite)) * 0.5, u = (P(longEnd) - P(0)).Normalized(), v = (P(shortEnd) - P(0)).Normalized();
        foreach (var (du, dv, d) in new[] { (-14.0, 3.0, 5.0), (13.0, -2.5, 4.0) })
        {
            var at = mid + u * du + v * dv;
            Ok(s.Call("sketch.circle", new { X = at.X, Y = at.Y, Radius = d / 2 }), s);
            var circle = model.Curves[^1];
            Assert.True(circle.Type == SkCurveType.Circle, "the circle just drawn");
            foreach (int c in new[] { 0, longEnd })
                Ok(s.Call("sketch.dimension", A(("type", "Distance"), ("entities", $"{corners[c].Id},{circle.PointIds[0]}"), ("value", Mm(Vec2d.Distance(at, P(c)))))), s);
            Ok(s.Call("sketch.dimension", A(("type", "Diameter"), ("entities", $"{circle.Id}"), ("value", $"{d} mm"))), s);
        }
        Ok(s.Call("sketch.finish"), s);
        var regions = s.State.Sketches[id].Regions;
        var circles = Enumerable.Range(0, regions.Count).Where(i => regions[i].Outer.Segments is [CircleSeg2d]).ToList();
        Assert.Equal(2, circles.Count, "each circle is a profile of its own");
        for (int i = 0; i < circles.Count; i++)
            Ok(s.Call("select.item", A(("kind", "Profile"), ("key", id), ("index", circles[i]), ("extend", i > 0))), s);
        Ok(s.Call("feature.extrude", A(("extent", "ThroughAll"), ("operation", "Cut"), ("flip", true), ("name", name))), s);
        Good(s);
    }

    /// <summary>
    /// The block turned by the angle parameter a (first <paramref name="from"/>°) about <paramref name="axis"/> through
    /// its middle, with holes in one of its faces as turned; then, if asked, turned on by a second Move by
    /// <paramref name="then"/>°.
    /// </summary>
    private static void TurnedBlockWithHoles(CadSession s, char axis, (string Name, Vec3d At, Vec3d Normal) face, double from, double then)
    {
        ParamBlock(s, 10, 10, 100, 60, 20);
        AddDeg(s, "a", from);
        var key = Solids(s).Single();
        TurnMove(s, new[] { key }, axis, "a", TurnOrigin);
        var m = TurnBy(axis, from, TurnPivot);
        HolesInTheMiddle(s, key, m.TransformPoint(face.At), m.TransformNormal(face.Normal), $"Holes in the {face.Name}");
        if (then != 0) TurnMove(s, new[] { key }, axis, $"{then} deg", TurnOrigin, name: "Turned on");
    }

    /// <summary>
    /// Whether a sketch put on the face facing <paramref name="normal"/> (before the turn) of a block turned by
    /// <paramref name="to"/>° gets the axes a sketch put on it at <paramref name="from"/>° has once turned on with the
    /// block: then the holes come where the part built at the new angle from scratch has them. (A face's sketch axes
    /// are made from its normal, X along the design's X laid onto the face: about X they turn with the block; about Y
    /// or Z a face across the axis gets them otherwise past a quarter turn, and a face across the turn spins under them.)
    /// </summary>
    private static bool SketchAxesTurnAlong(char axis, Vec3d normal, double from, double to)
    {
        Vec3d XDir(double deg) => Frame3d.FromNormal(Vec3d.Zero, TurnBy(axis, deg, Vec3d.Zero).TransformNormal(normal)).XDir;
        return Vec3d.Distance(TurnBy(axis, to - from, Vec3d.Zero).TransformVector(XDir(from)), XDir(to)) < 1e-9;
    }

    /// <summary>
    /// Each body of a design against the same part built otherwise (in the same order): as <see cref="SameAs"/>, for
    /// designs of more than one body.
    /// </summary>
    private static void SameBodiesAs(CadSession s, CadSession fresh, string kernel, string what)
    {
        Good(s);
        Good(fresh);
        var mine = s.State.Bodies.Where(b => b.Shape != null).ToList();
        var theirs = fresh.State.Bodies.Where(b => b.Shape != null).ToList();
        Assert.Equal(theirs.Count, mine.Count, $"{what}: bodies");
        for (int i = 0; i < mine.Count; i++)
        {
            Shape a = mine[i].Shape!, b = theirs[i].Shape!;
            Assert.True(s.Kernel.IsValid(a, out var problem), $"{what}, body {i + 1}: not sound: {problem}");
            double va = s.Kernel.MassProperties(a).Volume, vb = fresh.Kernel.MassProperties(b).Volume;
            Assert.RelNear(vb, va, Tol(kernel), $"{what}, body {i + 1}: volume against the part built otherwise");
            var ba = s.Kernel.Bounds(a); var bb = fresh.Kernel.Bounds(b);
            double tol = kernel == "mesh" ? 5e-3 : 1e-7;
            Assert.True(Vec3d.Distance(ba.Min, bb.Min) < tol && Vec3d.Distance(ba.Max, bb.Max) < tol, $"{what}, body {i + 1}: bounds {ba.Min}..{ba.Max}, built otherwise {bb.Min}..{bb.Max}");
            if (kernel == "mesh") continue;
            var common = s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, a, new[] { s.Kernel.Deserialize(fresh.Kernel.Serialize(b)) })).Volume;
            Assert.RelNear(va, common, 1e-7, $"{what}, body {i + 1}: the two are one inside the other");
        }
    }

    /// <summary>
    /// A block turned by a Move by 30°, 90° or 180° about X, Y or Z, with holes drawn on its top, far side or end as
    /// turned, then the turn changed, and changed again. The holes keep to their face, where the part with the holes
    /// made at the first angle and then turned on has them; and, where a sketch put on the face at the new angle gets the
    /// axes it had turned on with the block (<see cref="SketchAxesTurnAlong"/>), where the part built at the new angle
    /// from scratch has them.
    /// </summary>
    [Test]
    public static void SketchesOnATurnedBlocksFacesKeepToThem() => Kernels.ForEach((s, kernel) => EveryTurnedBlock(s, kernel, 0));

    /// <summary>
    /// The same, every angle moved by a hair: 1e-13° up to 1e-7°, both ways. Through holes in the far side were made
    /// or refused by the last digits of the turn on the Tarazed kernel alone (v193, found when GitHub's Windows
    /// machine, whose sine and cosine round otherwise, refused one that Linux made): a test point of the disc cut out
    /// of the face came to rest on the hole's rim (the Tarazed kernel's PlaneSplit.Clear). Every
    /// case must now be made and come out as the part built otherwise. Asked for with TARAZEDCAD_TURN_NUDGES=1
    /// (eight times the plain test's time).
    /// </summary>
    [Test]
    public static void TurnedBlocksFacesKeepToThemByAHair()
    {
        if (Environment.GetEnvironmentVariable("TARAZEDCAD_TURN_NUDGES") != "1") { Assert.Skip("set TARAZEDCAD_TURN_NUDGES=1 (eight times the plain test)"); return; }
        Kernels.ForEach((s, kernel) =>
        {
            foreach (double nudge in new[] { 1e-13, -1e-13, 1e-11, -1e-11, 1e-9, -1e-9, 1e-7, -1e-7 })
                EveryTurnedBlock(s, kernel, nudge);
        });
    }

    /// <summary>Every axis, face and change of turn, each angle moved by <paramref name="nudge"/>° (see <see cref="SketchesOnATurnedBlocksFacesKeepToThem"/>).</summary>
    private static void EveryTurnedBlock(CadSession s, string kernel, double nudge)
    {
        foreach (char axis in "XYZ")
            foreach (var face in BlockFaces)
                foreach (var (from, changes) in TurnChanges)
                {
                    s.New();
                    TurnedBlockWithHoles(s, axis, face, from + nudge, 0);
                    foreach (double to in changes)
                    {
                        string what = $"holes in the {face.Name} of a block turned {from + nudge:R}° about {axis}, then {to + nudge:R}°";
                        SetDeg(s, "a", to + nudge);
                        using var fresh = new CadSession(Fresh(kernel));
                        TurnedBlockWithHoles(fresh, axis, face, from + nudge, to - from);
                        SameAs(s, fresh, kernel, what);
                        if (!SketchAxesTurnAlong(axis, face.Normal, from, to)) continue;
                        using var there = new CadSession(Fresh(kernel));
                        TurnedBlockWithHoles(there, axis, face, to + nudge, 0);
                        SameAs(s, there, kernel, what + ", against the block built at that angle");
                    }
                }
    }

    /// <summary>
    /// How the block had been turned when its far side was picked is saved with the design: saved, opened, then the turn
    /// changed, the holes keep to the far side.
    /// </summary>
    [Test]
    public static void WhereASketchOnATurnedBlockStandsIsSaved() => Kernels.ForEach((s, kernel) =>
    {
        var side = BlockFaces[1];
        TurnedBlockWithHoles(s, 'X', side, 30, 0);
        string path = Path.Combine(Path.GetTempPath(), $"turned_face_{Guid.NewGuid():N}.apx");
        try { s.Save(path); s.Open(path); } finally { File.Delete(path); }
        var sketch = s.Doc.Features.OfType<SketchFeature>().Single(f => f.Plane.FaceNote != null);
        Assert.True(sketch.Plane.FaceNote!.Placed is { } placed && placed.ApproxEquals(TurnBy('X', 30, TurnPivot), 1e-9), "the note keeps how the block had been turned");
        SetDeg(s, "a", 90);
        using var fresh = new CadSession(Fresh(kernel));
        TurnedBlockWithHoles(fresh, 'X', side, 30, 60);
        SameAs(s, fresh, kernel, "holes in the far side of a block turned 30°, saved, opened and turned to 90°");
    });

    /// <summary>
    /// Holes on the top of a block a Move then turns (after the holes, so they are cut before it turns: they always
    /// went with it), and on a block a Move is put in before afterwards (the timeline rolled back to just after the
    /// block), then that turn changed: the holes keep to the top, as on the block turned after the holes.
    /// </summary>
    [Test]
    public static void ASketchKeepsToItsFaceWhenAMoveIsPutInBeforeIt() => Kernels.ForEach((s, kernel) =>
    {
        var top = BlockFaces[0];
        foreach (char axis in "XZ")
        {
            void Reference(CadSession c, double deg)
            {
                ParamBlock(c, 10, 10, 100, 60, 20);
                HolesInTheMiddle(c, Solids(c).Single(), top.At, top.Normal, "Holes in the top");
                if (deg != 0) TurnMove(c, Solids(c), axis, $"{deg} deg", TurnOrigin);
            }
            // A Move after the holes.
            s.New();
            Reference(s, 0);
            AddDeg(s, "a", 30);
            TurnMove(s, Solids(s), axis, "a", TurnOrigin);
            foreach (double to in new[] { 90.0, 180 })
            {
                SetDeg(s, "a", to);
                using var fresh = new CadSession(Fresh(kernel));
                Reference(fresh, to);
                SameAs(s, fresh, kernel, $"holes in the top, then the block turned about {axis} by {to}°");
            }
            // A Move put in before the holes.
            s.New();
            Reference(s, 0);
            AddDeg(s, "a", 90);
            var block = s.Doc.Features.First(f => f.Name == "Block");
            Ok(s.Call("timeline.move_marker", A(("position", s.Doc.IndexOf(block.Id) + 1))), s);
            TurnMove(s, Solids(s), axis, "a", TurnOrigin);
            Ok(s.Call("timeline.move_marker", A(("position", -1))), s);
            foreach (double to in new[] { 90.0, 30, 180 })
            {
                SetDeg(s, "a", to);
                using var fresh = new CadSession(Fresh(kernel));
                Reference(fresh, to);
                SameAs(s, fresh, kernel, $"holes in the top, a turn of {to}° about {axis} put in before them");
            }
        }
    });

    /// <summary>
    /// A turned copy (a Move with Create Copy, carried 200 mm along Y) with holes in its top as turned, then the turn
    /// changed: the holes keep to the copy's top; the block it was copied from is left as it was.
    /// </summary>
    [Test]
    public static void HolesInATurnedCopysFaceKeepToIt() => Kernels.ForEach((s, kernel) =>
    {
        var top = BlockFaces[0];
        foreach (char axis in "XZ")
        {
            void Build(CadSession c, double from, double then)
            {
                ParamBlock(c, 10, 10, 100, 60, 20);
                AddDeg(c, "a", from);
                var block = Solids(c).Single();
                TurnMove(c, new[] { block }, axis, "a", TurnOrigin, copy: true, dy: "200 mm");
                var copy = Solids(c).Single(k => k != block);
                var m = Mat4d.Translate(0, 200, 0) * TurnBy(axis, from, TurnPivot);
                HolesInTheMiddle(c, copy, m.TransformPoint(top.At), m.TransformNormal(top.Normal), "Holes in the copy");
                if (then != 0) TurnMove(c, new[] { copy }, axis, $"{then} deg", "60, 240, 10", name: "Turned on");
            }
            s.New();
            Build(s, 30, 0);
            foreach (double to in new[] { 90.0, 180 })
            {
                SetDeg(s, "a", to);
                using var fresh = new CadSession(Fresh(kernel));
                Build(fresh, 30, to - 30);
                SameBodiesAs(s, fresh, kernel, $"holes in a copy turned 30° about {axis}, then {to}°");
            }
        }
    });

    /// <summary>
    /// Where a primitive put on a face of the block now turned by <paramref name="m"/> stands in the face's sketch axes:
    /// the face's middle, moved (du, dv) along them. The face's axes are made as the sketch plane makes them.
    /// </summary>
    private static (string X, string Y) OnFace(Mat4d m, Vec3d at, Vec3d normal, double du, double dv)
    {
        Vec3d n = m.TransformNormal(normal), c = m.TransformPoint(at);
        var frame = Frame3d.FromNormal(new Plane3d(c, n).Project(Vec3d.Zero), n);
        var local = frame.ToLocal(c);
        return (Mm(local.X + du), Mm(local.Y + dv));
    }

    /// <summary>
    /// A box put on the block's far side, in the middle of its height and 30 mm in from its left end (said by the
    /// block's parameters), joined to it; the block then moved, resized and moved clear of where it was. The box keeps
    /// to the side, where the part built there from scratch has it.
    /// </summary>
    [Test]
    public static void APrimitiveOnABlocksSideKeepsToIt() => Kernels.ForEach((s, kernel) =>
    {
        // The far side faces +Y: its sketch axes run along +X and -Z.
        static void Box(CadSession c, double ox, double oy, double w, double h, double t)
        {
            var key = Solids(c).Single();
            Ok(c.Call("select.item", new { Kind = "Face", Key = key, Index = FaceOn(c, key, new Vec3d(ox + w / 2, oy + h, t / 2), Vec3d.UnitY) }), c);
            Ok(c.Call("feature.box", A(("length", "12 mm"), ("width", "8 mm"), ("height", "6 mm"), ("center_x", "ox + 30 mm"), ("center_y", "0 mm - t / 2"), ("name", "Box"))), c);
            Good(c);
            Assert.Equal(1, Solids(c).Count, "the box is joined to the block");
        }
        s.New();
        ParamBlock(s, 10, 10, 100, 60, 20);
        Box(s, 10, 10, 100, 60, 20);
        foreach (var (ox, oy, w, h, t) in BlockMoves)
        {
            string what = $"a box on the block's side, the block moved to ({ox}, {oy}), {w} x {h} x {t}";
            SetParams(s, ("ox", ox), ("oy", oy), ("w", w), ("h", h), ("t", t));
            using var fresh = new CadSession(Fresh(kernel));
            ParamBlock(fresh, ox, oy, w, h, t);
            Box(fresh, ox, oy, w, h, t);
            SameAs(s, fresh, kernel, what);
        }
    });

    /// <summary>
    /// A box on the top, and a cylinder on the far side, of the block turned by a Move about X or Z (each put on the
    /// face as turned, off its middle), then the turn changed; and a cylinder on the top of a block a Move carries
    /// along X, then carried further. Each keeps to its face, where the part with it put there at the first angle (or
    /// place) and then turned (or carried) on has it.
    /// </summary>
    [Test]
    public static void APrimitiveOnAFaceOfATurnedBlockKeepsToIt() => Kernels.ForEach((s, kernel) =>
    {
        var (top, side) = (BlockFaces[0], BlockFaces[1]);
        foreach (char axis in "XZ")
            foreach (bool box in new[] { true, false })
            {
                var face = box ? top : side;
                void Build(CadSession c, double from, double then)
                {
                    ParamBlock(c, 10, 10, 100, 60, 20);
                    AddDeg(c, "a", from);
                    var key = Solids(c).Single();
                    TurnMove(c, new[] { key }, axis, "a", TurnOrigin);
                    var m = TurnBy(axis, from, TurnPivot);
                    var (x, y) = OnFace(m, face.At, face.Normal, 15, 4);
                    Ok(c.Call("select.item", new { Kind = "Face", Key = key, Index = FaceOn(c, key, m.TransformPoint(face.At), m.TransformNormal(face.Normal)) }), c);
                    Ok(box ? c.Call("feature.box", A(("length", "12 mm"), ("width", "8 mm"), ("height", "6 mm"), ("center_x", x), ("center_y", y), ("name", "Box")))
                        : c.Call("feature.cylinder", A(("diameter", "7 mm"), ("height", "5 mm"), ("center_x", x), ("center_y", y), ("name", "Cylinder"))), c);
                    Good(c);
                    Assert.Equal(1, Solids(c).Count, "the primitive is joined to the block");
                    if (then != 0) TurnMove(c, new[] { key }, axis, $"{then} deg", TurnOrigin, name: "Turned on");
                }
                s.New();
                Build(s, 30, 0);
                foreach (double to in new[] { 90.0, 180, 30 })
                {
                    SetDeg(s, "a", to);
                    using var fresh = new CadSession(Fresh(kernel));
                    Build(fresh, 30, to - 30);
                    SameAs(s, fresh, kernel, $"a {(box ? "box on the top" : "cylinder on the far side")} of a block turned 30° about {axis}, then {to}°");
                }
            }
        // Carried along X by a Move before the cylinder, then further.
        void Carried(CadSession c, double from, double then)
        {
            ParamBlock(c, 10, 10, 100, 60, 20);
            Ok(c.Call("param.add", A(("name", "d"), ("expression", Mm(from)))), c);
            var key = Solids(c).Single();
            Ok(c.Call("feature.move", A(("bodies", new List<string> { key }), ("dx", "d"), ("name", "Carry"))), c);
            var (x, y) = OnFace(Mat4d.Translate(from, 0, 0), top.At, top.Normal, -20, 6);
            Ok(c.Call("select.item", new { Kind = "Face", Key = key, Index = FaceOn(c, key, top.At + new Vec3d(from, 0, 0), top.Normal) }), c);
            Ok(c.Call("feature.cylinder", A(("diameter", "9 mm"), ("height", "4 mm"), ("center_x", x), ("center_y", y), ("name", "Cylinder"))), c);
            Good(c);
            if (then != 0) Ok(c.Call("feature.move", A(("bodies", new List<string> { key }), ("dx", Mm(then)), ("name", "Carried on"))), c);
            Good(c);
        }
        s.New();
        Carried(s, 0, 0);
        foreach (double d in new[] { 150.0, -80, 0 })
        {
            Ok(s.Call("param.set", A(("name", "d"), ("expression", Mm(d)))), s);
            using var fresh = new CadSession(Fresh(kernel));
            Carried(fresh, 0, d);
            SameAs(s, fresh, kernel, $"a cylinder on the top of a block a Move carries {d} mm along X");
        }
    });

    /// <summary>
    /// A construction plane 3 mm under the top of the block turned by a Move about X, and a box standing on it (a body
    /// of its own, 10 high: 7 above the top), then the turn changed: the plane keeps to the top, and the box with it.
    /// </summary>
    [Test]
    public static void APlaneOffAFaceOfATurnedBlockKeepsToIt() => Kernels.ForEach((s, kernel) =>
    {
        var top = BlockFaces[0];
        void Build(CadSession c, double from, double then)
        {
            ParamBlock(c, 10, 10, 100, 60, 20);
            AddDeg(c, "a", from);
            var key = Solids(c).Single();
            TurnMove(c, new[] { key }, 'X', "a", TurnOrigin);
            var m = TurnBy('X', from, TurnPivot);
            Ok(c.Call("select.item", new { Kind = "Face", Key = key, Index = FaceOn(c, key, m.TransformPoint(top.At), m.TransformNormal(top.Normal)) }), c);
            Ok(c.Call("feature.construction_plane", A(("distance", "-3 mm"), ("name", "Under the top"))), c);
            var plane = c.Doc.Features.Last().Id;
            var (x, y) = OnFace(m, top.At, top.Normal, -10, 5);
            Ok(c.Call("select.item", new { Kind = "ConstructionPlane", Key = plane }), c);
            Ok(c.Call("feature.box", A(("length", "12 mm"), ("width", "8 mm"), ("height", "10 mm"), ("center_x", x), ("center_y", y), ("name", "Box"))), c);
            Good(c);
            Assert.Equal(2, Solids(c).Count, "the box is a body of its own");
            if (then != 0) TurnMove(c, Solids(c), 'X', $"{then} deg", TurnOrigin, name: "Turned on");
        }
        s.New();
        Build(s, 30, 0);
        foreach (double to in new[] { 90.0, 180, 30 })
        {
            SetDeg(s, "a", to);
            using var fresh = new CadSession(Fresh(kernel));
            Build(fresh, 30, to - 30);
            SameBodiesAs(s, fresh, kernel, $"a box on a plane under the top of a block turned 30° about X, then {to}°");
        }
    });
}
