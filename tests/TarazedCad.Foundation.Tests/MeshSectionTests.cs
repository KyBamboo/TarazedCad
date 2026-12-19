using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Foundation.Tests;

public static class MeshSectionTests
{
    /// <summary>Closed prism over a polygon with holes, split per face like kernel tessellations (duplicated vertices).</summary>
    private static ShapeMesh Prism(List<Vec2d> outer, List<List<Vec2d>> holes, double height)
    {
        var m = new ShapeMesh();
        var (verts, tris) = Polygon2d.TriangulateWithHoles(outer, holes);
        foreach (var (z, up) in new[] { (0.0, false), (height, true) })
        {
            int b = m.Positions.Count;
            foreach (var v in verts) m.AddVertex(new Vec3d(v.X, v.Y, z), up ? Vec3d.UnitZ : -Vec3d.UnitZ);
            for (int k = 0; k < tris.Count; k += 3)
                if (up) m.AddTriangle(b + tris[k], b + tris[k + 1], b + tris[k + 2], up ? 1 : 0);
                else m.AddTriangle(b + tris[k], b + tris[k + 2], b + tris[k + 1], 0);
        }
        void Walls(List<Vec2d> ring, bool hole)
        {
            var r = new List<Vec2d>(ring);
            if ((Polygon2d.SignedArea(r) > 0) == hole) r.Reverse();
            for (int i = 0; i < r.Count; i++)
            {
                var a = r[i]; var c = r[(i + 1) % r.Count];
                int b = m.Positions.Count;
                var n = new Vec3d(c.Y - a.Y, a.X - c.X, 0).Normalized();
                m.AddVertex(new Vec3d(a.X, a.Y, 0), n); m.AddVertex(new Vec3d(c.X, c.Y, 0), n);
                m.AddVertex(new Vec3d(c.X, c.Y, height), n); m.AddVertex(new Vec3d(a.X, a.Y, height), n);
                m.AddTriangle(b, b + 1, b + 2, 2); m.AddTriangle(b, b + 2, b + 3, 2);
            }
        }
        Walls(outer, false);
        foreach (var h in holes) Walls(h, true);
        return m;
    }

    private static List<Vec2d> Rect(double x0, double y0, double x1, double y1) => new() { new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1) };

    private static double CapArea(ShapeMesh cap)
    {
        double a = 0;
        for (int t = 0; t < cap.TriangleCount; t++) { var (p, q, r) = cap.Triangle(t); a += Vec3d.Cross(q - p, r - p).Length / 2; }
        return a;
    }

    [Test]
    public static void SliceAndCapOfATubeHaveTheRightArea()
    {
        // 40 × 30 frame with a 20 × 10 window, 12 high; cut half-way up.
        var tube = Prism(Rect(0, 0, 40, 30), new() { Rect(10, 10, 30, 20) }, 12);
        Assert.Near(12 * (40 * 30 - 20 * 10), tube.Volume(), 1e-6);
        var plane = new Plane3d(new Vec3d(0, 0, 5), Vec3d.UnitZ);
        var loops = MeshSection.Slice(tube, Mat4d.Identity, plane);
        Assert.Equal(2, loops.Count);
        Assert.True(loops.SelectMany(l => l).All(p => Math.Abs(p.Z - 5) < 1e-9), "loops lie on the plane");
        var cap = MeshSection.Cap(loops, plane);
        Assert.Near(40 * 30 - 20 * 10, CapArea(cap), 1e-6);
        Assert.True(Enumerable.Range(0, cap.VertexCount).All(i => cap.Normals[i].ApproxEquals(Vec3d.UnitZ, 1e-12)), "caps face the removed side");

        // Clipped part + cap is a closed solid with the lower 5 mm of the volume.
        var kept = MeshSection.Clip(tube, plane);
        Assert.True(kept.Positions.All(p => p.Z <= 5 + 1e-9), "nothing above the cut");
        kept.Append(cap);
        Assert.Near(5 * (40 * 30 - 20 * 10), kept.Volume(), 1e-6);
    }

    [Test]
    public static void SliceFollowsPlacementAndVerticesOnThePlane()
    {
        var box = Prism(Rect(-5, -5, 5, 5), new(), 10);
        // Placed 100 mm along X and rotated 90° about X: the box's height now runs along −Y.
        var world = Mat4d.Translate(new Vec3d(100, 0, 0)) * Mat4d.Rotate(Vec3d.UnitX, Math.PI / 2);
        var plane = new Plane3d(new Vec3d(0, -4, 0), -Vec3d.UnitY);
        var loops = MeshSection.Slice(box, world, plane);
        Assert.Equal(1, loops.Count);
        Assert.Near(100, CapArea(MeshSection.Cap(loops, plane)), 1e-6);
        Assert.True(loops[0].All(p => Math.Abs(p.X - 100) <= 5 + 1e-9), "placed by the world transform");
        // A plane through the top face's vertices: they count as removed, so the cap coincides with the top face.
        var flush = new Plane3d(new Vec3d(0, 0, 10), Vec3d.UnitZ);
        var flushLoops = MeshSection.Slice(box, Mat4d.Identity, flush);
        Assert.Equal(1, flushLoops.Count);
        Assert.Near(100, CapArea(MeshSection.Cap(flushLoops, flush)), 1e-9);
        // A plane beyond the body cuts nothing and keeps everything.
        var away = new Plane3d(new Vec3d(0, 0, 20), Vec3d.UnitZ);
        Assert.Equal(0, MeshSection.Slice(box, Mat4d.Identity, away).Count);
        Assert.Equal(box.TriangleCount, MeshSection.Clip(box, away).TriangleCount);
    }
}
