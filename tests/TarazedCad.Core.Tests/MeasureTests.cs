using TarazedCad.Core.Data;
using TarazedCad.Core.Inspect;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Measuring between two selected things (Measuring): the nearest point of each to the other, whatever the two are.
/// A 20 mm cube centred on the origin's Z axis and standing on z = 0, a post 10 mm across and 20 high whose axis is
/// at x = 30, and a ball of radius 6 at (0, 40, 6). Every distance asked has a figure that can be worked out by hand.
/// </summary>
public static class MeasureTests
{
    private const string Scene =
        "ops.feature.box(length=\"20 mm\", width=\"20 mm\", height=\"20 mm\", name=\"Cube\")\n" +
        "ops.feature.cylinder(x=\"30 mm\", diameter=\"10 mm\", height=\"20 mm\", name=\"Post\")\n" +
        "ops.feature.sphere(y=\"40 mm\", z=\"6 mm\", diameter=\"12 mm\", name=\"Ball\")\n";

    private static ShapeMesh Mesh(CadSession s, string body) => s.State.Body(body)!.Mesh(s.Kernel, s.Evaluator.Tessellation);

    /// <summary>The flat face of a body whose outward normal is the given one.</summary>
    private static SelItem Flat(CadSession s, string body, Vec3d normal)
    {
        var m = Mesh(s, body);
        for (int f = 0; f < m.Faces.Count; f++)
            if (m.Faces[f].Kind == SurfaceKind.Plane && Vec3d.Dot(m.FaceNormal(f), normal) > 0.999) return new SelItem(SelKind.Face, body, f);
        throw new AssertionException($"{body} has no flat face facing {normal}");
    }

    /// <summary>The face of a body that is not flat (the post's side, the ball).</summary>
    private static SelItem Round(CadSession s, string body)
    {
        var m = Mesh(s, body);
        for (int f = 0; f < m.Faces.Count; f++) if (m.Faces[f].Kind != SurfaceKind.Plane) return new SelItem(SelKind.Face, body, f);
        throw new AssertionException($"{body} has no round face");
    }

    /// <summary>The edge of a body whose drawn points all satisfy a condition (and that is not a seam).</summary>
    private static SelItem Edge(CadSession s, string body, Func<Vec3d, bool> on, string what)
    {
        var m = Mesh(s, body);
        for (int e = 0; e < m.Edges.Count; e++)
            if (!m.Edges[e].IsSeam && m.Edges[e].Points.Count > 1 && m.Edges[e].Points.All(on)) return new SelItem(SelKind.Edge, body, e);
        throw new AssertionException($"{body} has no edge {what}");
    }

    private static bool At(double a, double b) => Math.Abs(a - b) < 1e-6;

    [Test]
    public static void BetweenAnyTwoThings()
    {
        Kernels.ForEach((s, name) =>
        {
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(Scene);
            Assert.False(output.Contains("Error"), output);
            Assert.Equal(3, s.State.Bodies.Count);
            string cube = s.State.Bodies[0].Key, post = s.State.Bodies[1].Key, ball = s.State.Bodies[2].Key;
            // (On every kernel alike: the mesh kernel's facets too record the cylinder or ball they were cut from.)
            bool exact = true;
            double fine = 1e-9;
            void Is(double expected, SelItem a, SelItem b, string what, double? angle = null, bool? sure = null)
            {
                var m = Measuring.Between(s, a, b) ?? throw new AssertionException(what + ": not measured");
                Assert.Near(expected, m.Distance, fine, what);
                Assert.Near(m.Distance, Vec3d.Distance(m.A, m.B), 1e-9, what + ": the two points are that far apart");
                if (exact) Assert.Equal(sure ?? true, m.Exact, what + ": exact");
                if (angle is { } degrees) Assert.Near(degrees, MathX.Deg(m.Angle ?? double.NaN), 1e-6, what + ": angle");
                // The other way round it is the same distance, with the two points changed over.
                var back = Measuring.Between(s, b, a)!;
                Assert.Near(m.Distance, back.Distance, exact ? 1e-9 : 1e-6, what + ", the other way round");
            }
            var cubeRight = Flat(s, cube, Vec3d.UnitX); var cubeTop = Flat(s, cube, Vec3d.UnitZ);
            var postSide = Round(s, post); var postTop = Flat(s, post, Vec3d.UnitZ);
            var ballFace = Round(s, ball);
            // Face to face. The cube's right side is at x = 10, the post's skin at x = 25 where it is nearest.
            Is(15, cubeRight, postSide, "cube side to post side");
            Is(15, cubeTop, postTop, "two faces in one plane, apart sideways", angle: 0);
            Is(15, new SelItem(SelKind.Body, cube), new SelItem(SelKind.Body, post), "cube to post, as bodies");
            // Edge to face: the cube's upright edge at (10, 10) to the post, whose axis is 20 along and 10 across from it.
            var upright = Edge(s, cube, p => At(p.X, 10) && At(p.Y, 10), "upright at (10, 10)");
            Is(Math.Sqrt(500) - 5, upright, postSide, "cube's upright edge to post side");
            // Edge to edge: the cube's top edge along y at x = 10 to the post's top circle.
            var along = Edge(s, cube, p => At(p.X, 10) && At(p.Z, 20), "along y at the top right");
            var rim = Edge(s, post, p => At(p.Z, 20), "round the top");
            Is(15, along, rim, "cube's top edge to post's top rim");
            // To the ball: its centre is 40 from the Z axis and 6 up; the cube's back face is at y = 10.
            Is(40 - 10 - 6, Flat(s, cube, Vec3d.UnitY), ballFace, "cube's back to the ball");
            Is(Math.Sqrt(30 * 30 + 40 * 40) - 5 - 6, postSide, ballFace, "post to ball");
            Is(Math.Sqrt(30 * 30 + 40 * 40) - 5 - 6, new SelItem(SelKind.Body, post), new SelItem(SelKind.Body, ball), "post to ball, as bodies");
            // Planes and axes of the origin. The ball stands on z = 0 (touches it), and is 34 from the XZ plane.
            Is(0, ballFace, new SelItem(SelKind.OriginPlane, "XY"), "ball to the ground plane");
            Is(34, ballFace, new SelItem(SelKind.OriginPlane, "XZ"), "ball to the XZ plane");
            Is(25, postSide, new SelItem(SelKind.OriginAxis, "Z"), "post side to the Z axis", angle: 0);
            Is(20, cubeTop, new SelItem(SelKind.OriginPlane, "XY"), "cube top to the ground plane", angle: 0);
            Is(0, cubeRight, new SelItem(SelKind.OriginPlane, "XY"), "cube side to the ground plane it stands on", angle: 90);
            Is(10, cubeRight, new SelItem(SelKind.OriginAxis, "Z"), "cube side to the Z axis", angle: 0);
            Is(0, new SelItem(SelKind.OriginAxis, "X"), new SelItem(SelKind.OriginPlane, "YZ"), "X axis through the YZ plane", angle: 90);
            Is(0, new SelItem(SelKind.OriginAxis, "X"), new SelItem(SelKind.OriginAxis, "Y"), "two axes that meet", angle: 90);
            // Things that pass through each other are nought apart.
            Is(0, new SelItem(SelKind.Body, cube), new SelItem(SelKind.OriginPlane, "YZ"), "cube and a plane through it");

            // The operator says the same, in the document's unit, with how far apart along each axis.
            s.Selection.Set(cubeRight, postSide);
            string said = "";
            s.Reported += (_, message) => said = message;
            Kernels.Ok(s.Call("inspect.measure"), s);
            Assert.True(said.StartsWith(exact ? "Distance 15 mm" : "Distance ≈ "), said);
            Assert.True(said.Contains("Δx"), said);
        });
    }

    /// <summary>Sketch points and curves: a point, a line and a circle on the ground plane against each other and against a body above them.</summary>
    [Test]
    public static void SketchPointsAndCurves()
    {
        Kernels.ForEach((s, name) =>
        {
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript(
                "ops.feature.box(z=\"5 mm\", length=\"20 mm\", width=\"20 mm\", height=\"20 mm\", name=\"Cube\")\n" +
                "ops.sketch.create(plane=\"XY\")\n" +
                "ops.sketch.line(x1=30, y1=-10, x2=30, y2=10)\n" +
                "ops.sketch.circle(x=0, y=50, radius=8)\n" +
                "ops.sketch.finish()\n");
            Assert.False(output.Contains("Error"), output);
            string cube = s.State.Bodies[0].Key, sketch = s.State.Sketches.Keys.Single();
            var model = s.State.Sketches[sketch].Model;
            var line = new SelItem(SelKind.SketchCurve, sketch, model.Curves.Single(c => c.Type == TarazedCad.Sketching.SkCurveType.Line).Id);
            var circle = new SelItem(SelKind.SketchCurve, sketch, model.Curves.Single(c => c.Type == TarazedCad.Sketching.SkCurveType.Circle).Id);
            var end = new SelItem(SelKind.SketchPoint, sketch, model.Curves.Single(c => c.Type == TarazedCad.Sketching.SkCurveType.Line).PointIds[0]);
            double D(SelItem a, SelItem b) => Measuring.Between(s, a, b)!.Distance;
            // The line is at x = 30, the circle's nearest point to it at (8 cos t, 50 + 8 sin t) towards the line's end (30, 10).
            Assert.Near(Math.Sqrt(30 * 30 + 40 * 40) - 8, D(line, circle), 1e-9, "line to circle");
            Assert.Near(Math.Sqrt(30 * 30 + 60 * 60) - 8, D(end, circle), 1e-9, "the line's first end to the circle");
            Assert.Near(0, D(end, line), 1e-12, "an end of the line to the line");
            // To the cube above: its bottom face is 5 up, its side at x = 10; the line is 20 out from that side and 5 below.
            Assert.Near(Math.Sqrt(20 * 20 + 5 * 5), D(line, new SelItem(SelKind.Body, cube)), 1e-9, "line to cube");
            Assert.Near(Math.Sqrt(32 * 32 + 5 * 5), D(circle, new SelItem(SelKind.Body, cube)), 1e-9, "circle to cube");
            Assert.Near(0, D(circle, new SelItem(SelKind.OriginPlane, "XY")), 1e-12, "a circle on the ground plane");
        });
    }
    /// <summary>
    /// A face the display mesh has no formula for (a ring): measured to its triangles, which is as good as the mesh
    /// the body is drawn with, and said to be so ("≈").
    /// </summary>
    [Test]
    public static void WithoutAFormulaItIsAsGoodAsTheMesh()
    {
        Kernels.ForEach((s, name) =>
        {
            var output = new TarazedCad.Core.Scripting.ConsoleInterpreter(s).ExecuteScript("ops.feature.torus(y=\"100 mm\", name=\"Ring\")\n");
            Assert.False(output.Contains("Error"), output);
            var ring = s.State.Bodies[0];
            double nearest = s.Kernel.Bounds(ring.Shape!).Min.Y;
            var m = Measuring.Between(s, new SelItem(SelKind.Body, ring.Key), new SelItem(SelKind.OriginPlane, "XZ"))!;
            Assert.Near(nearest, m.Distance, 0.1, "ring to the XZ plane");
            Assert.False(m.Exact, "a ring is measured by its mesh");
            Assert.True(Measuring.Describe(m, "mm").StartsWith("Distance ≈ "), Measuring.Describe(m, "mm"));
        });
    }
}
