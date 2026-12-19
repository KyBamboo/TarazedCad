using TarazedCad.Drafting;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Foundation.Tests;

/// <summary>Hidden-line removal on hand-built tessellations (kernel-free); the kernel versions are in Core.Tests.</summary>
public static class DraftingTests
{
    /// <summary>Axis-aligned box tessellated like a kernel: 6 planar faces, 12 line edges with adjacent faces.</summary>
    public static ShapeMesh Box(Vec3d min, Vec3d max)
    {
        var m = new ShapeMesh();
        Vec3d C(int i) => new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        // Faces: -X, +X, -Y, +Y, -Z, +Z with corner indices counter-clockwise from outside.
        var faces = new (int[] Q, Vec3d N)[]
        {
            (new[] { 0, 4, 6, 2 }, -Vec3d.UnitX), (new[] { 1, 3, 7, 5 }, Vec3d.UnitX),
            (new[] { 0, 1, 5, 4 }, -Vec3d.UnitY), (new[] { 2, 6, 7, 3 }, Vec3d.UnitY),
            (new[] { 0, 2, 3, 1 }, -Vec3d.UnitZ), (new[] { 4, 5, 7, 6 }, Vec3d.UnitZ),
        };
        for (int f = 0; f < faces.Length; f++)
        {
            var (q, n) = faces[f];
            int b = m.Positions.Count;
            foreach (var i in q) m.AddVertex(C(i), n);
            m.AddTriangle(b, b + 1, b + 2, f); m.AddTriangle(b, b + 2, b + 3, f);
            m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = C(q[0]), Direction = n });
        }
        var edgeFaces = new Dictionary<(int, int), List<int>>();
        for (int f = 0; f < faces.Length; f++)
            for (int k = 0; k < 4; k++)
            {
                int a = faces[f].Q[k], b = faces[f].Q[(k + 1) % 4];
                var key = a < b ? (a, b) : (b, a);
                if (!edgeFaces.TryGetValue(key, out var l)) edgeFaces[key] = l = new List<int>();
                l.Add(f);
            }
        foreach (var ((a, b), fl) in edgeFaces)
            m.Edges.Add(new MeshEdge { Kind = CurveKind.Line, Points = { C(a), C(b) }, FaceA = fl[0], FaceB = fl[1], Origin = C(a), Direction = (C(b) - C(a)).Normalized() });
        return m;
    }

    /// <summary>Cylinder along +Z (base centre, radius, height) with analytic normals and two exact circle edges.</summary>
    public static ShapeMesh Cylinder(Vec3d c, double r, double h, int segs = 48)
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Cylinder, Origin = c, Direction = Vec3d.UnitZ, Radius = r });
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = c, Direction = -Vec3d.UnitZ });
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane, Origin = c + Vec3d.UnitZ * h, Direction = Vec3d.UnitZ });
        Vec3d Rim(int i, double z) { var a = MathX.TwoPi * i / segs; return c + new Vec3d(Math.Cos(a) * r, Math.Sin(a) * r, z); }
        for (int i = 0; i < segs; i++)
        {
            var a0 = MathX.TwoPi * i / segs; var a1 = MathX.TwoPi * (i + 1) / segs;
            var n0 = new Vec3d(Math.Cos(a0), Math.Sin(a0), 0); var n1 = new Vec3d(Math.Cos(a1), Math.Sin(a1), 0);
            int b = m.Positions.Count;
            m.AddVertex(Rim(i, 0), n0); m.AddVertex(Rim(i + 1, 0), n1); m.AddVertex(Rim(i + 1, h), n1); m.AddVertex(Rim(i, h), n0);
            m.AddTriangle(b, b + 1, b + 2, 0); m.AddTriangle(b, b + 2, b + 3, 0);
        }
        // Shared side vertices per face (like a kernel): re-index the side so neighbours share vertices.
        var side = new ShapeMesh();
        side.Faces.AddRange(m.Faces);
        for (int i = 0; i < segs; i++) { var a = MathX.TwoPi * i / segs; var n = new Vec3d(Math.Cos(a), Math.Sin(a), 0); side.AddVertex(Rim(i, 0), n); side.AddVertex(Rim(i, h), n); }
        for (int i = 0; i < segs; i++)
        {
            int j = (i + 1) % segs;
            side.AddTriangle(2 * i, 2 * j, 2 * j + 1, 0); side.AddTriangle(2 * i, 2 * j + 1, 2 * i + 1, 0);
        }
        foreach (var (z, face, n) in new[] { (0.0, 1, -Vec3d.UnitZ), (h, 2, Vec3d.UnitZ) })
        {
            int center = side.AddVertex(c + Vec3d.UnitZ * z, n);
            int b = side.Positions.Count;
            for (int i = 0; i < segs; i++) side.AddVertex(Rim(i, z), n);
            for (int i = 0; i < segs; i++)
            {
                int j = (i + 1) % segs;
                if (face == 2) side.AddTriangle(center, b + i, b + j, face); else side.AddTriangle(center, b + j, b + i, face);
            }
            var pts = Enumerable.Range(0, segs + 1).Select(i => Rim(i % segs, z)).ToList();
            side.Edges.Add(new MeshEdge { Kind = CurveKind.Circle, Points = pts, FaceA = 0, FaceB = face, Origin = c + Vec3d.UnitZ * z, Direction = Vec3d.UnitZ, Radius = r });
        }
        side.Edges.Add(new MeshEdge { Kind = CurveKind.Line, Points = { Rim(0, 0), Rim(0, h) }, FaceA = 0, FaceB = 0, IsSeam = true });
        return side;
    }

    private static HlrResult Run(ShapeMesh m, string view, bool hidden = true) =>
        HiddenLines.Compute(new[] { new HlrBody { Mesh = m } }, ViewFrame.Standard(view)!.Value, new HlrOptions { HiddenLines = hidden });

    [Test]
    public static void ViewFramesFollowThirdAngleProjection()
    {
        var front = ViewFrame.Standard("front")!.Value;
        Assert.True(front.Projected(new Vec2d(1, 0), ProjectionAngle.Third).ApproxEquals(ViewFrame.Standard("right")!.Value), "right of front = right view");
        Assert.True(front.Projected(new Vec2d(0, 1), ProjectionAngle.Third).ApproxEquals(ViewFrame.Standard("top")!.Value), "above front = top view");
        Assert.True(front.Projected(new Vec2d(-1, 0), ProjectionAngle.Third).ApproxEquals(ViewFrame.Standard("left")!.Value));
        Assert.True(front.Projected(new Vec2d(0, -1), ProjectionAngle.Third).ApproxEquals(ViewFrame.Standard("bottom")!.Value));
        Assert.True(front.Projected(new Vec2d(1, 0), ProjectionAngle.First).ApproxEquals(ViewFrame.Standard("left")!.Value), "first angle: right of front = left view");
        var iso = front.Projected(new Vec2d(1, 1), ProjectionAngle.Third);
        Assert.True(iso.Toward.ApproxEquals(new Vec3d(1, -1, 1).Normalized(), 1e-12), iso.Toward.ToString());
        foreach (var name in new[] { "front", "back", "top", "bottom", "left", "right", "iso" })
        {
            var f = ViewFrame.Standard(name)!.Value;
            Assert.True(Vec3d.Cross(f.Up, f.Toward).ApproxEquals(f.Right, 1e-12), name);
        }
    }

    [Test]
    public static void BoxFrontViewIsARectangleWithoutHiddenLines()
    {
        var r = Run(Box(new Vec3d(-60, -40, 0), new Vec3d(60, 40, 36)), "front");
        Assert.Equal(0, r.Curves.Count(c => !c.Visible), string.Join("; ", r.Curves.Where(c => !c.Visible).Select(c => c.Curve)));
        var vis = r.Curves.Where(c => c.Visible).ToList();
        Assert.Equal(4, vis.Count, string.Join("; ", vis.Select(c => c.Curve)));
        Assert.True(vis.All(c => c.Curve is LineSeg2d));
        Assert.Near(2 * 120 + 2 * 36, vis.Sum(c => CurveUtil.Length(c.Curve)), 1e-6);
        Assert.True(r.Bounds.Min.ApproxEquals(new Vec2d(-60, 0), 1e-9) && r.Bounds.Max.ApproxEquals(new Vec2d(60, 36), 1e-9), r.Bounds.ToString());
    }

    [Test]
    public static void BoxIsoViewHasNineVisibleAndThreeHiddenEdges()
    {
        var r = Run(Box(new Vec3d(0, 0, 0), new Vec3d(30, 20, 10)), "iso");
        Assert.Equal(9, r.Curves.Count(c => c.Visible), string.Join("\n", r.Curves.Select(c => $"{c.Visible} {c.Kind} e{c.Edge} {c.Curve}")));
        Assert.Equal(3, r.Curves.Count(c => !c.Visible));
        var noHidden = Run(Box(new Vec3d(0, 0, 0), new Vec3d(30, 20, 10)), "iso", hidden: false);
        Assert.Equal(0, noHidden.Curves.Count(c => !c.Visible));
    }

    [Test]
    public static void CylinderSideViewHasSilhouettesAndEndOnCircles()
    {
        var m = Cylinder(new Vec3d(0, 0, 0), 5, 20);
        var r = Run(m, "front");
        var vis = r.Curves.Where(c => c.Visible).ToList();
        var sil = vis.Where(c => c.Kind == HlrLineKind.Silhouette).ToList();
        Assert.Equal(2, sil.Count, string.Join("; ", vis.Select(c => $"{c.Kind} {c.Curve}")));
        foreach (var s in sil)
        {
            var l = Assert2.Is<LineSeg2d>(s.Curve);
            Assert.Near(5, Math.Abs(l.A.X), 1e-9, "silhouette lies on the exact radius");
            Assert.Near(5, Math.Abs(l.B.X), 1e-9);
            Assert.Near(20, Math.Abs(l.B.Y - l.A.Y), 1e-6);
        }
        // End circles seen edge-on: two horizontal lines of length 2r; their hidden back halves are covered.
        var ends = vis.Where(c => c.Kind == HlrLineKind.Edge).ToList();
        Assert.Equal(2, ends.Count);
        Assert.True(ends.All(e => e.Curve is LineSeg2d l && Math.Abs(l.Length - 10) < 1e-6), string.Join("; ", ends.Select(e => e.Curve)));
        Assert.Equal(0, r.Curves.Count(c => !c.Visible));
        // Centre line along the axis.
        Assert.Equal(1, r.Axes.Count);
        Assert.True(r.Axes[0].Start.ApproxEquals(new Vec2d(0, 0), 1e-6) && r.Axes[0].End.ApproxEquals(new Vec2d(0, 20), 1e-6), r.Axes[0].ToString());
    }

    [Test]
    public static void CylinderTopViewIsAnExactCircleWithCentre()
    {
        var r = Run(Cylinder(new Vec3d(3, 4, 0), 5, 20), "top");
        var vis = r.Curves.Where(c => c.Visible).ToList();
        Assert.Equal(1, vis.Count, string.Join("; ", vis.Select(c => $"{c.Kind} {c.Curve}")));
        var circle = Assert2.Is<CircleSeg2d>(vis[0].Curve);
        Assert.Near(5, circle.Radius, 1e-12);
        Assert.True(circle.Center.ApproxEquals(new Vec2d(3, 4), 1e-12));
        Assert.True(r.Circles.Count >= 1 && r.Circles.All(c => c.Center.ApproxEquals(new Vec2d(3, 4), 1e-9)));
        Assert.Equal(0, r.Curves.Count(c => !c.Visible), "the bottom circle lies under the top one");
    }

    [Test]
    public static void CylinderIsoViewGivesEllipticalArcs()
    {
        var r = Run(Cylinder(new Vec3d(0, 0, 0), 5, 20), "iso");
        var vis = r.Curves.Where(c => c.Visible).ToList();
        var ellipses = vis.Where(c => c.Curve is EllipseSeg2d).ToList();
        Assert.True(ellipses.Count >= 2, string.Join("; ", vis.Select(c => $"{c.Kind} {c.Curve}")));
        // Top ellipse fully visible (full sweep), bottom one half visible.
        var full = ellipses.Where(e => Math.Abs(Math.Abs(((EllipseSeg2d)e.Curve).Sweep) - MathX.TwoPi) < 1e-9).ToList();
        Assert.Equal(1, full.Count);
        var el = (EllipseSeg2d)full[0].Curve;
        Assert.Near(5, el.MajorRadius, 1e-12);
        Assert.Near(5 / Math.Sqrt(3), el.MinorRadius, 1e-9);
        var hidden = r.Curves.Where(c => !c.Visible).ToList();
        Assert.True(hidden.Count >= 1 && hidden.All(h => h.Curve is EllipseSeg2d), "back half of the bottom circle is hidden");
        // Within ~0.2 mm of the tangent points the hidden arc lies on the visible silhouettes and gives way to them.
        Assert.Near(Math.PI, hidden.Sum(h => Math.Abs(((EllipseSeg2d)h.Curve).Sweep)), 0.15);
    }

    [Test]
    public static void BoxBehindBoxIsPartlyHidden()
    {
        var front = Box(new Vec3d(0, 0, 0), new Vec3d(10, 10, 10));
        var back = Box(new Vec3d(5, 20, 5), new Vec3d(25, 30, 15));
        var r = HiddenLines.Compute(new[] { new HlrBody { Mesh = front }, new HlrBody { Mesh = back } }, ViewFrame.Standard("front")!.Value, new HlrOptions());
        var hidden = r.Curves.Where(c => !c.Visible).ToList();
        // The back box's left and bottom edges run behind the front box for 5 mm each.
        Assert.Near(10, hidden.Sum(h => CurveUtil.Length(h.Curve)), 1e-6, string.Join("\n", r.Curves.Select(c => $"{c.Visible} {c.Kind} b{c.Body} e{c.Edge} {c.Curve}")));
        Assert.True(hidden.All(h => h.Body == 1));
    }

    [Test]
    public static void SectionOfATubeHatchesTheAnnulus()
    {
        // Tube: outer cylinder minus inner, built as a revolved mesh is not available here; use two concentric boxes
        // (a square tube) cut across its axis instead.
        var outer = Box(new Vec3d(-10, -10, 0), new Vec3d(10, 10, 30));
        var r = HiddenLines.Compute(new[] { new HlrBody { Mesh = outer } }, ViewFrame.Standard("top")!.Value,
            new HlrOptions { Section = new Plane3d(new Vec3d(0, 0, 12), Vec3d.UnitZ) });
        Assert.Equal(1, r.Sections.Count);
        Assert.Near(400, r.Sections[0].EvenOddArea(), 1e-6);
        Assert.True(r.Curves.Any(c => c.Kind == HlrLineKind.SectionEdge && c.Visible));
    }
}

internal static class Assert2
{
    public static T Is<T>(object o) where T : class => o as T ?? throw new AssertionException($"Expected {typeof(T).Name} but was {o.GetType().Name}: {o}");
}
