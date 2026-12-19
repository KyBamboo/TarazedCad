using TarazedCad.Core.Features;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Move's Align list (face to face, hole to hole, point to point), its origin, and the older Rotate move. Each row is
/// held against arithmetic: the planes coincide and face the right way, the axes are one line, the points are one
/// point; rows combine in order; a row that cannot be met says so and moves nothing; and when the part that stays
/// changes, the moved part goes with it.
/// </summary>
public static class MoveAlignTests
{
    private static readonly Random Rng = new(20261219);
    private static Vec3d RandomUnit() { Vec3d v; do v = new Vec3d(Rng.NextDouble() * 2 - 1, Rng.NextDouble() * 2 - 1, Rng.NextDouble() * 2 - 1); while (v.Length < 0.2); return v.Normalized(); }
    private static Vec3d RandomPoint(double r) => new((Rng.NextDouble() * 2 - 1) * r, (Rng.NextDouble() * 2 - 1) * r, (Rng.NextDouble() * 2 - 1) * r);
    private static AlignElem Plane(Vec3d p, Vec3d n) => new(AlignShape.Plane, p, n);
    private static AlignElem Axis(Vec3d p, Vec3d d) => new(AlignShape.Axis, p, d);
    private static AlignElem Point(Vec3d p) => new(AlignShape.Point, p, Vec3d.UnitZ);

    private static (Rigid Rows, Rigid Final, AlignRowState[] States, MoveFreedom Freedom) Solve(params AlignRow[] rows) =>
        AlignSolver.Solve(rows, new string?[rows.Length], s => s, Vec3d.Zero, 100);

    private static void Near(Vec3d a, Vec3d b, double tol, string what) => Assert.True(a.ApproxEquals(b, tol), $"{what}: {a} vs {b}");

    /// <summary>Distance of point p from the line through a along d.</summary>
    private static double OffLine(Vec3d p, Vec3d a, Vec3d d) => Vec3d.Cross(p - a, d.Normalized()).Length;

    // ---------------- the solver alone ----------------

    [Test]
    public static void FaceToFace_PlanesCoincideAndFace()
    {
        for (int i = 0; i < 40; i++)
        {
            var m = Plane(RandomPoint(80), RandomUnit()); var f = Plane(RandomPoint(80), RandomUnit());
            // Exactly the wrong way round too (the case with no nearest way).
            if (i == 0) m = Plane(new Vec3d(3, 4, 5), -f.Dir);
            if (i == 1) m = Plane(new Vec3d(3, 4, 5), f.Dir);
            foreach (var flip in new[] { false, true })
            {
                double offset = i % 3 == 0 ? 0 : 2.5;
                var r = Solve(new AlignRow(AlignShape.Plane, m, f, flip, offset));
                Assert.True(r.States[0].Met, $"case {i} flip {flip}: {r.States[0].Message}");
                var n = r.Final.Dir(m.Dir); var p = r.Final.Point(m.Point);
                Near(n, flip ? f.Dir : -f.Dir, 1e-9, $"case {i}: against = normals opposed, flush = the same way");
                Assert.Near(offset, Vec3d.Dot(p - f.Point, f.Dir), 1e-7, $"case {i}: on the plane, out by the offset");
                Assert.Equal(2, r.Freedom.Slide.Count, "slides in the plane");
                Assert.True(r.Freedom.Slide.All(s => Math.Abs(Vec3d.Dot(s, f.Dir)) < 1e-7), "both slides lie in the plane");
                Assert.Equal(1, r.Freedom.Turns, "turns about the normal only");
                Assert.Near(1, Math.Abs(Vec3d.Dot(r.Freedom.TurnAxis, f.Dir)), 1e-7, "the turn's axis is the normal");
            }
        }
    }

    [Test]
    public static void FaceToFace_IsTheLeastMove()
    {
        // The first row turns the body about its own picked point by the least angle, and shifts it straight on to the plane.
        var m = Plane(new Vec3d(10, 0, 20), Vec3d.UnitX); var f = Plane(new Vec3d(0, 0, 0), Vec3d.UnitZ);
        var r = Solve(new AlignRow(AlignShape.Plane, m, f, false, 0));
        Near(r.Final.Point(m.Point), new Vec3d(10, 0, 0), 1e-7, "the picked point drops straight down on to the plane");
        // X goes to −Z about Y: a quarter turn, nothing about X or Z.
        Near(r.Final.Dir(Vec3d.UnitY), Vec3d.UnitY, 1e-9, "the turn is about Y alone");
    }

    [Test]
    public static void HoleToHole_AxesAreOneLine()
    {
        for (int i = 0; i < 40; i++)
        {
            var m = Axis(RandomPoint(80), RandomUnit()); var f = Axis(RandomPoint(80), RandomUnit());
            foreach (var flip in new[] { false, true })
            {
                var r = Solve(new AlignRow(AlignShape.Axis, m, f, flip, 0));
                Assert.True(r.States[0].Met, $"case {i}: {r.States[0].Message}");
                var d = r.Final.Dir(m.Dir);
                // The nearer way round unless flipped.
                double nearer = Vec3d.Dot(m.Dir, f.Dir) >= 0 ? 1 : -1;
                Near(d, f.Dir * (flip ? -nearer : nearer), 1e-9, $"case {i}: the directions");
                Assert.Near(0, OffLine(r.Final.Point(m.Point), f.Point, f.Dir), 1e-7, $"case {i}: on the line");
                Assert.Equal(1, r.Freedom.Slide.Count, "slides along the axis only");
                Assert.Near(1, Math.Abs(Vec3d.Dot(r.Freedom.Slide[0], f.Dir)), 1e-7, "the slide is along the axis");
                Assert.Equal(1, r.Freedom.Turns, "turns about the axis only");
            }
        }
    }

    [Test]
    public static void PointToPoint_ThePointsMeet()
    {
        var m = Point(new Vec3d(4, -9, 30)); var f = Point(new Vec3d(-20, 3, 1));
        var r = Solve(new AlignRow(AlignShape.Point, m, f, false, 0));
        Assert.True(r.States[0].Met);
        Near(r.Final.Point(m.Point), f.Point, 1e-7, "the point is on the point");
        Near(r.Final.Dir(Vec3d.UnitX), Vec3d.UnitX, 1e-12, "and nothing was turned to get it there");
        Assert.Equal(0, r.Freedom.Slide.Count, "no slide left");
        Assert.Equal(3, r.Freedom.Turns, "every turn left (about the point)");
    }

    [Test]
    public static void RowsCombineInOrder()
    {
        // A bracket lying anyhow: its underside (normal nb), two holes through it (along nb) 30 apart.
        for (int i = 0; i < 25; i++)
        {
            var nb = RandomUnit(); var across = nb.AnyPerpendicular().Normalized();
            var c = RandomPoint(200);
            var under = Plane(c, nb);
            var hole1 = Axis(c - across * 15 + nb * 1.5, nb); var hole2 = Axis(c + across * 15 + nb * 1.5, nb);
            // The plate: its top z = 5, holes along Z at (20, 5) and 30 from it in a direction of its own.
            double ang = Rng.NextDouble() * 6.28;
            var p1 = new Vec3d(20, 5, 2.5); var p2 = p1 + new Vec3d(Math.Cos(ang), Math.Sin(ang), 0) * 30;
            var top = Plane(new Vec3d(0, 0, 5), Vec3d.UnitZ);
            var rows = new[]
            {
                new AlignRow(AlignShape.Plane, under, top, false, 0),
                new AlignRow(AlignShape.Axis, hole1, Axis(p1, Vec3d.UnitZ), false, 0),
                new AlignRow(AlignShape.Axis, hole2, Axis(p2, Vec3d.UnitZ), false, 0),
            };
            var one = Solve(rows[0]);
            var two = Solve(rows[0], rows[1]);
            var three = Solve(rows);
            Assert.True(three.States.All(s => s.Met), $"case {i}: {string.Join(" | ", three.States.Select(s => s.Message))}");
            // After two rows: in the plane no slide is left, the turn about the first hole is.
            Assert.Equal(0, two.Freedom.Slide.Count, $"case {i}: face + hole leave no slide");
            Assert.Equal(1, two.Freedom.Turns, $"case {i}: face + hole leave the turn about the hole");
            Assert.Equal(0, three.Freedom.Slide.Count + three.Freedom.Turns, $"case {i}: the second hole fixes the turn");
            var x = three.Final;
            Near(x.Dir(nb), -Vec3d.UnitZ, 1e-9, "the underside faces the top");
            Assert.Near(5, x.Point(c).Z, 1e-7, "and lies on it");
            Assert.Near(0, OffLine(x.Point(hole1.Point), p1, Vec3d.UnitZ), 1e-7, "first hole on first hole");
            Assert.Near(0, OffLine(x.Point(hole2.Point), p2, Vec3d.UnitZ), 1e-7, "second hole on second hole");
            // Each row kept what the one before had fixed: after two rows the face still holds.
            Near(two.Final.Dir(nb), -Vec3d.UnitZ, 1e-9, "two rows: the face still holds");
            Assert.Near(5, two.Final.Point(c).Z, 1e-7, "two rows: still on the top");
            Assert.Near(5, one.Final.Point(c).Z, 1e-7, "one row: on the top");
        }
    }

    [Test]
    public static void ARowThatCannotBeMetSaysSoAndMovesNothing()
    {
        var under = Plane(new Vec3d(100, 50, 40), Vec3d.UnitX);
        var hole1 = Axis(new Vec3d(101, 35, 40), Vec3d.UnitX); var hole2 = Axis(new Vec3d(101, 65, 40), Vec3d.UnitX);
        var top = Plane(new Vec3d(0, 0, 5), Vec3d.UnitZ);
        var good = new[] { new AlignRow(AlignShape.Plane, under, top, false, 0), new AlignRow(AlignShape.Axis, hole1, Axis(new Vec3d(20, 5, 0), Vec3d.UnitZ), false, 0) };
        // The bracket's holes are 30 apart; this one of the plate's is 40 from the first.
        var bad = new AlignRow(AlignShape.Axis, hole2, Axis(new Vec3d(60, 5, 0), Vec3d.UnitZ), false, 0);
        var two = Solve(good); var three = Solve(good[0], good[1], bad);
        Assert.True(three.States[0].Met && three.States[1].Met && !three.States[2].Met, "the third row is the one that fails");
        Assert.True(three.States[2].Message!.Contains("Cannot be met"), three.States[2].Message);
        Near(three.Final.Point(new Vec3d(7, 8, 9)), two.Final.Point(new Vec3d(7, 8, 9)), 1e-9, "the body is where the first two rows put it");
        // A hole across the face it lies on can never line up with one through the plate.
        var across = new AlignRow(AlignShape.Axis, Axis(new Vec3d(101, 35, 40), Vec3d.UnitY), Axis(new Vec3d(20, 5, 0), Vec3d.UnitZ), false, 0);
        var r = Solve(good[0], across);
        Assert.True(r.States[0].Met && !r.States[1].Met, "an axis in the plane cannot become the plane's normal");
        // And a row after an unmet one still works in what the met ones leave.
        var after = Solve(good[0], across, good[1]);
        Assert.True(after.States[2].Met, "the row after the unmet one is met");
    }

    [Test]
    public static void ValuesMoveOnlyInWhatTheRowsLeave()
    {
        var under = Plane(new Vec3d(100, 50, 40), Vec3d.UnitX);
        var top = Plane(new Vec3d(0, 0, 5), Vec3d.UnitZ);
        var rows = new AlignRow?[] { new AlignRow(AlignShape.Plane, under, top, false, 0) };
        var plain = AlignSolver.Solve(rows, new string?[1], s => s, under.Point, 100);
        var shift = new Vec3d(7, 3, 9);
        var moved = AlignSolver.Solve(rows, new string?[1], s => Rigid.Shift(shift) * s, under.Point, 100);
        var probe = new Vec3d(90, 44, 31);
        Near(moved.Final.Point(probe) - plain.Final.Point(probe), new Vec3d(7, 3, 0), 1e-7, "x and y go through, z (off the plane) does not");
        var turn = Quatd.FromAxisAngle(Vec3d.UnitZ, MathX.Rad(30));
        var turned = AlignSolver.Solve(rows, new string?[1], s => Rigid.About(s.Point(under.Point), turn) * s, under.Point, 100);
        Near(turned.Final.Point(under.Point), plain.Final.Point(under.Point), 1e-7, "a turn about the normal through the origin leaves the origin where it was");
        Near(turned.Final.Dir(Vec3d.UnitX), -Vec3d.UnitZ, 1e-9, "and the face still faces the top");
        var d0 = plain.Final.Dir(Vec3d.UnitY); var d1 = turned.Final.Dir(Vec3d.UnitY);
        Assert.Near(30, MathX.Deg(Math.Atan2(Vec3d.Dot(Vec3d.Cross(d0, d1), Vec3d.UnitZ), Vec3d.Dot(d0, d1))), 1e-6, "by the 30° asked for");
    }

    // ---------------- in a design ----------------

    private static bool Exact(CadSession s) => (s.Kernel.Capabilities & KernelCaps.ExactBrep) != 0;

    /// <summary>A plate (100 × 60 × 5, top at z = 5) with two holes 30 apart, and a bracket (40 × 20 × 3) standing on end far off, with two holes 30 apart.</summary>
    private static bool PlateAndBracket(CadSession s, string moves = "")
    {
        var script = string.Join("\n", new[]
        {
            "ops.feature.box(length=\"100 mm\", width=\"60 mm\", height=\"5 mm\", name=\"Plate Block\")",
            "ops.body.rename(body=\"Body1\", name=\"Plate\")",
            "ops.feature.cylinder(x=\"20 mm\", y=\"5 mm\", diameter=\"6 mm\", height=\"5 mm\", operation=\"Cut\", name=\"Plate Hole 1\")",
            "ops.feature.cylinder(x=\"-10 mm\", y=\"5 mm\", diameter=\"6 mm\", height=\"5 mm\", operation=\"Cut\", name=\"Plate Hole 2\")",
            // The bracket: its 3 mm thickness runs along X (x = 200..203, y = 90..110, z = 30..70), so its underside faces −X.
            "ops.feature.box(x=\"200 mm\", y=\"100 mm\", z=\"50 mm\", axis=\"X\", length=\"20 mm\", width=\"40 mm\", height=\"3 mm\", name=\"Bracket Block\")",
            "ops.body.rename(body=\"Body2\", name=\"Bracket\")",
            "ops.feature.cylinder(x=\"200 mm\", y=\"100 mm\", z=\"35 mm\", axis=\"X\", diameter=\"6 mm\", height=\"3 mm\", operation=\"Cut\", name=\"Bracket Hole 1\")",
            "ops.feature.cylinder(x=\"200 mm\", y=\"100 mm\", z=\"65 mm\", axis=\"X\", diameter=\"6 mm\", height=\"3 mm\", operation=\"Cut\", name=\"Bracket Hole 2\")",
        });
        var output = new ConsoleInterpreter(s).ExecuteScript(script + "\n");
        Assert.False(output.Contains("Error"), output);
        // (A kernel that does not say which faces are round, the mesh one, has no holes to line up: the hole rows
        // are for the exact kernels.)
        bool round = s.State.Bodies.Any(b => b.Mesh(s.Kernel, s.Evaluator.Tessellation).Faces.Any(f => f.Kind == SurfaceKind.Cylinder));
        if (moves.Length > 0 && (round || !moves.Contains("hole")))
        {
            output = new ConsoleInterpreter(s).ExecuteScript(moves + "\n");
            Assert.False(output.Contains("Error"), output);
        }
        return round || !moves.Contains("hole");
    }

    private static EvalBodyInfo Body(CadSession s, string name)
    {
        var b = s.State.Bodies.Single(x => (s.Doc.Bodies.TryGetValue(x.Key, out var m) ? m.Name : null) == name);
        return new EvalBodyInfo(b.Key, b.Mesh(s.Kernel, s.Evaluator.Tessellation), s.Kernel.Bounds(b.Shape!));
    }
    private sealed record EvalBodyInfo(string Key, ShapeMesh Mesh, Box3d Box);

    /// <summary>The axes of a body's round holes: (point on axis, direction).</summary>
    private static List<(Vec3d P, Vec3d D)> Holes(EvalBodyInfo b) =>
        b.Mesh.Faces.Where(f => f.Kind == SurfaceKind.Cylinder).Select(f => (f.Origin, f.Direction.Normalized())).ToList();

    [Test]
    public static void InADesign_FaceThenTwoHoles_FromAScript() => Kernels.ForEach((s, kernel) =>
    {
        if (!PlateAndBracket(s, "ops.select.item(kind=\"Body\", key=\"Bracket\")\nops.feature.move(align=\"face Bracket: -X to Plate: +Z; hole Bracket: hole near 201,100,35 to Plate: hole near 20,5,2; hole Bracket: hole near 201,100,65 to Plate: hole near -10,5,2\", name=\"Bracket On\")")) return;
        var mf = s.Doc.Features.OfType<MoveFeature>().Single();
        Assert.Equal(FeatureHealth.Ok, mf.Health, $"[{kernel}] {mf.HealthMessage}");
        Assert.True(mf.Solved!.States.All(x => x.Met), string.Join(" | ", mf.Solved.States.Select(x => x.Message)));
        var bracket = Body(s, "Bracket");
        double tol = Exact(s) ? 1e-6 : 1e-4;
        Assert.Near(5, bracket.Box.Min.Z, tol, "the bracket's underside is on the plate's top");
        Assert.Near(8, bracket.Box.Max.Z, tol, "and its 3 mm stands on it");
        var holes = Holes(bracket);
        if (holes.Count > 0)
        {
            Assert.True(holes.All(h => Math.Abs(Math.Abs(h.D.Z) - 1) < 1e-7), "the bracket's holes now run along Z");
            Assert.True(holes.Any(h => OffLine(h.P, new Vec3d(20, 5, 0), Vec3d.UnitZ) < tol), "one on the plate's first hole");
            Assert.True(holes.Any(h => OffLine(h.P, new Vec3d(-10, 5, 0), Vec3d.UnitZ) < tol), "one on the plate's second hole");
        }
        Assert.Equal(0, mf.Solved.Freedom.Slide.Count + mf.Solved.Freedom.Turns, "nothing is left free");
        // The rows read back as a script would write them, and read in again give the same rows.
        var again = AlignGeometry.ParseRows(mf.Align);
        Assert.Equal(3, again.Count);
        Assert.Equal(mf.Align, AlignGeometry.FormatRows(again, k => k));
    });

    [Test]
    public static void InADesign_WhenThePlateChangesTheBracketGoesWithIt() => Kernels.ForEach((s, kernel) =>
    {
        if (!PlateAndBracket(s, "# hole")) return;
        var plate = Body(s, "Plate"); var bracket = Body(s, "Bracket");
        // Picked as the view picks: references to the faces themselves.
        AlignPick Face(EvalBodyInfo b, Func<int, bool> which) => new() { Body = b.Key, Topo = TopoRef.Face(b.Mesh, Enumerable.Range(0, b.Mesh.Faces.Count).First(which)) };
        bool PlaneFacing(EvalBodyInfo b, int i, Vec3d n) => b.Mesh.Faces[i].Kind == SurfaceKind.Plane && Vec3d.Dot(b.Mesh.FaceNormal(i), n) > 0.999;
        bool HoleAt(EvalBodyInfo b, int i, Vec3d on, Vec3d along) => b.Mesh.Faces[i].Kind == SurfaceKind.Cylinder && OffLine(b.Mesh.Faces[i].Origin, on, along) < 1e-3;
        var move = new MoveFeature
        {
            Bodies = { bracket.Key },
            AlignRows =
            {
                new MoveAlign { Kind = AlignKind.FaceToFace, Moving = Face(bracket, i => PlaneFacing(bracket, i, -Vec3d.UnitX)), Fixed = Face(plate, i => PlaneFacing(plate, i, Vec3d.UnitZ)) },
                new MoveAlign { Kind = AlignKind.HoleToHole, Moving = Face(bracket, i => HoleAt(bracket, i, new Vec3d(200, 100, 35), Vec3d.UnitX)), Fixed = Face(plate, i => HoleAt(plate, i, new Vec3d(20, 5, 0), Vec3d.UnitZ)) },
                new MoveAlign { Kind = AlignKind.HoleToHole, Moving = Face(bracket, i => HoleAt(bracket, i, new Vec3d(200, 100, 65), Vec3d.UnitX)), Fixed = Face(plate, i => HoleAt(plate, i, new Vec3d(-10, 5, 0), Vec3d.UnitZ)) },
            },
        };
        s.Doc.InsertFeature(move);
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, move.Health, $"[{kernel}] {move.HealthMessage}");
        double tol = Exact(s) ? 1e-6 : 1e-4;
        var before = Holes(Body(s, "Bracket"));
        Assert.True(before.Any(h => OffLine(h.P, new Vec3d(20, 5, 0), Vec3d.UnitZ) < tol) && before.Any(h => OffLine(h.P, new Vec3d(-10, 5, 0), Vec3d.UnitZ) < tol), "on the two holes to begin with");
        // Both of the plate's holes go 4 mm along X and 3 along Y, and the plate grows 2 mm thicker.
        foreach (var f in s.Doc.Features.OfType<CylinderFeature>().Where(f => f.Name.StartsWith("Plate Hole")))
        {
            f.X = f.Name.EndsWith("1") ? "24 mm" : "-6 mm"; f.Y = "8 mm"; f.Height = "7 mm";
        }
        s.Doc.Features.OfType<BoxFeature>().First().Height = "7 mm";
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, move.Health, $"[{kernel}] after the change: {move.HealthMessage}");
        var after = Body(s, "Bracket");
        Assert.Near(7, after.Box.Min.Z, tol, "the bracket rose with the plate's top");
        var holes = Holes(after);
        Assert.True(holes.Any(h => OffLine(h.P, new Vec3d(24, 8, 0), Vec3d.UnitZ) < tol), "and followed the first hole");
        Assert.True(holes.Any(h => OffLine(h.P, new Vec3d(-6, 8, 0), Vec3d.UnitZ) < tol), "and the second");
        // Saved and opened again: the same rows, the same place.
        var copy = (MoveFeature)Json.Deserialize<Feature>(Json.Serialize<Feature>(move));
        Assert.Equal(3, copy.AlignRows.Count);
        Assert.True(copy.AlignRows[1].Kind == AlignKind.HoleToHole && copy.AlignRows[1].Moving!.Topo != null && copy.AlignRows[1].Fixed!.Body == plate.Key, "the picks are kept");
    });

    [Test]
    public static void InADesign_AnUnmetRowWarnsAndALostPickFails() => Kernels.ForEach((s, kernel) =>
    {
        // The second hole of the row list is asked on to a place 40 from the first: the bracket's are 30 apart.
        if (!PlateAndBracket(s, "ops.feature.cylinder(x=\"-20 mm\", y=\"5 mm\", diameter=\"6 mm\", height=\"5 mm\", operation=\"Cut\", name=\"Plate Hole 3\")\n" +
            "ops.select.item(kind=\"Body\", key=\"Bracket\")\nops.feature.move(align=\"face Bracket: -X to Plate: +Z; hole Bracket: hole near 201,100,35 to Plate: hole near 20,5,2; hole Bracket: hole near 201,100,65 to Plate: hole near -20,5,2\")")) return;
        var mf = s.Doc.Features.OfType<MoveFeature>().Single();
        Assert.Equal(FeatureHealth.Warning, mf.Health, $"[{kernel}] {mf.HealthMessage}");
        Assert.True(mf.HealthMessage!.Contains("Align 3"), mf.HealthMessage);
        Assert.True(mf.Solved!.States[0].Met && mf.Solved.States[1].Met && !mf.Solved.States[2].Met);
        double tol = Exact(s) ? 1e-6 : 1e-4;
        Assert.Near(5, Body(s, "Bracket").Box.Min.Z, tol, "the first two rows still hold");
        // A pick whose body is gone: the row is marked and the feature fails, like any lost reference.
        mf.AlignRows[1].Fixed = new AlignPick { Body = "No Such Body", Spec = "hole" };
        s.Recompute();
        Assert.Equal(FeatureHealth.Error, mf.Health);
        Assert.True(mf.HealthMessage!.Contains("Align 2") && mf.Solved!.States[1].Lost, mf.HealthMessage);
    });

    [Test]
    public static void InADesign_PointToPointAndFlushWithAGap() => Kernels.ForEach((s, kernel) =>
    {
        // Flush: the bracket's outer face level with the plate's top, 2 mm proud of it; then a corner on a corner.
        PlateAndBracket(s, "ops.select.item(kind=\"Body\", key=\"Bracket\")\nops.feature.move(align=\"face Bracket: +X to Plate: +Z flip offset 2 mm\")");
        var mf = s.Doc.Features.OfType<MoveFeature>().Single();
        Assert.Equal(FeatureHealth.Ok, mf.Health, $"[{kernel}] {mf.HealthMessage}");
        double tol = Exact(s) ? 1e-6 : 1e-4;
        Assert.Near(7, Body(s, "Bracket").Box.Max.Z, tol, "its face is 2 mm above the plate's top, facing the same way");
        Assert.Near(4, Body(s, "Bracket").Box.Min.Z, tol, "so the bracket hangs below it");
        mf.Align = "point Bracket: edge near 201,90,70 start to Plate: edge near -50,-30,2.5 end";
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, mf.Health, $"[{kernel}] {mf.HealthMessage}");
        var m = mf.Solved!.Transform;
        // The bracket's edge along X at y = 90, z = 70 runs x = 200..203: its start is (200, 90, 70). The plate's
        // edge along Z at (−50, −30) runs z = 0..5: its end is (−50, −30, 5).
        Near(m.TransformPoint(new Vec3d(200, 90, 70)), new Vec3d(-50, -30, 5), 1e-6, "the corner is on the corner");
    });

    // ---------------- the origin, and the older Rotate ----------------

    [Test]
    public static void TheOriginIsKeptAndTurnedAbout() => Kernels.ForEach((s, kernel) =>
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        var body = s.State.Bodies.Single();
        var before = s.Kernel.MassProperties(body.Shape!).Centroid;
        Kernels.Ok(s.Call("feature.move", new Dictionary<string, object?> { ["bodies"] = new List<string> { body.Key }, ["origin"] = "20, 10, 0", ["rz"] = "90 deg" }), s);
        var mf = s.Doc.Features.OfType<MoveFeature>().Single();
        Assert.True(mf.OriginSet && mf.Pivot is { } p && p.ApproxEquals(new Vec3d(20, 10, 0), 1e-12), "the origin given is the origin kept");
        var after = s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Centroid;
        var expected = new Vec3d(20, 10, 0) + Quatd.FromAxisAngle(Vec3d.UnitZ, Math.PI / 2).Rotate(before - new Vec3d(20, 10, 0));
        Near(after, expected, 1e-6, "turned about the corner, not the centre");
        var round = (MoveFeature)Json.Deserialize<Feature>(Json.Serialize<Feature>(mf));
        Assert.True(round.OriginSet && round.Pivot is { } rp && rp.ApproxEquals(new Vec3d(20, 10, 0), 1e-12), "saved and read back");
        Assert.Equal("20, 10, 0", round.Origin);
        // Emptied, it is the centre of the bodies again.
        mf.Origin = "";
        s.Recompute();
        Near(s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Centroid, before, 1e-6, "about the centre: the centre stays");
    });

    [Test]
    public static void AnOlderRotateMoveComesOutAsItDid() => Kernels.ForEach((s, kernel) =>
    {
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["x"] = "30 mm", ["length"] = "40 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        var body = s.State.Bodies.Single();
        var before = s.Kernel.MassProperties(body.Shape!).Centroid;
        // As a file from before Free Move holds it: an axis and an angle, no type.
        var old = (MoveFeature)Json.Deserialize<Feature>("{\"$type\":\"move\",\"id\":\"old1\",\"name\":\"Old Turn\",\"bodies\":[\"" + body.Key + "\"],\"dx\":\"7 mm\",\"axis\":{\"kind\":\"OriginY\"},\"angle\":\"30 deg\"}");
        Assert.Equal(MoveType.Rotate, old.Type);
        s.Doc.InsertFeature(old);
        s.Recompute();
        Assert.Equal(FeatureHealth.Ok, old.Health, old.HealthMessage ?? "");
        var expected = new Vec3d(7, 0, 0) + Quatd.FromAxisAngle(Vec3d.UnitY, MathX.Rad(30)).Rotate(before);
        Near(s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Centroid, expected, 1e-6, "the turn about Y through the origin, then 7 mm along X");
        Assert.True(old.DialogNote != null, "its dialog says what it is");
        // A script may still ask for one by name; rows are not for it.
        Kernels.Ok(s.Call("feature.move", new Dictionary<string, object?> { ["bodies"] = new List<string> { body.Key }, ["type"] = "Rotate", ["axis"] = "Z", ["angle"] = "90 deg" }), s);
        Assert.Equal(MoveType.Rotate, s.Doc.Features.OfType<MoveFeature>().Last().Type);
        // And a plain new move is a free one, with no note.
        var fresh = new MoveFeature();
        Assert.True(fresh.Type == MoveType.FreeMove && fresh.DialogNote == null);
    });
}
