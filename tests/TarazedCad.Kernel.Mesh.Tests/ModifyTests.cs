using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Mesh;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

public static class EdgeBlendTests
{
    static Shape Box20() => T.K.Box(Frame3d.XY, 20, 20, 20);

    /// <summary>First straight edge whose points all satisfy the predicate.</summary>
    static int EdgeWhere(Shape s, Func<Vec3d, bool> pred)
    {
        var m = T.Mesh(s);
        for (int e = 0; e < m.Edges.Count; e++)
            if (m.Edges[e].Kind == CurveKind.Line && m.Edges[e].Points.All(pred)) return e;
        return -1;
    }

    [Test]
    public static void ChamferRemovesTriangularWedge()
    {
        var box = Box20();
        int edge = T.EdgeBetween(box, Vec3d.UnitZ, -Vec3d.UnitY);
        Assert.True(edge >= 0);
        var r = T.K.Chamfer(box, new[] { edge }, 3);
        T.Valid(r);
        Assert.Near(8000 - 3 * 3 / 2.0 * 20, T.Vol(r), 1e-6);
        Assert.Equal(7, T.K.FaceCount(r));
        // asymmetric chamfer: distance along the lower-numbered face, distance2 along the other
        var r2 = T.K.Chamfer(box, new[] { edge }, 3, 2);
        T.Valid(r2);
        Assert.Near(8000 - 3 * 2 / 2.0 * 20, T.Vol(r2), 1e-6);
        // the chamfer face is a plane tilted 45 degrees
        var m = T.Mesh(r);
        int tilted = m.Faces.Select((f, i) => (f, i)).Count(x => x.f.Kind == SurfaceKind.Plane && Math.Abs(Math.Abs(Vec3d.Dot(x.f.Direction, Vec3d.UnitZ)) - Math.Sqrt(0.5)) < 1e-6);
        Assert.Equal(1, tilted);
    }

    [Test]
    public static void FilletRemovesQuarterCircleSliver()
    {
        var box = Box20();
        int edge = T.EdgeBetween(box, Vec3d.UnitZ, Vec3d.UnitX);
        Assert.True(edge >= 0);
        double rad = 2;
        var r = T.K.Fillet(box, new[] { edge }, rad);
        T.Valid(r);
        double removed = (rad * rad - Math.PI * rad * rad / 4) * 20;
        Assert.RelNear(removed, 8000 - T.Vol(r), 0.01);
        Assert.Equal(7, T.K.FaceCount(r));
        var m = T.Mesh(r);
        Assert.Empty(m.Validate());
        var cyl = m.Faces.Where(f => f.Kind == SurfaceKind.Cylinder).ToList();
        Assert.Equal(1, cyl.Count);
        Assert.Near(rad, cyl[0].Radius, 1e-9);
        Assert.True(Math.Abs(Vec3d.Dot(cyl[0].Direction, Vec3d.UnitY)) > 1 - 1e-9);
        // the arcs on the end faces are recognised as circles of the fillet radius
        var circles = m.Edges.Where(e => e.Kind == CurveKind.Circle).ToList();
        Assert.Equal(2, circles.Count);
        foreach (var c in circles) Assert.Near(rad, c.Radius, 1e-6);
    }

    [Test]
    public static void FilletSeveralEdgesSequentially()
    {
        var box = Box20();
        var m = T.Mesh(box);
        // all four edges of the top face
        var top = T.FaceFacing(box, Vec3d.UnitZ);
        var edges = Enumerable.Range(0, m.Edges.Count).Where(e => m.Edges[e].FaceA == top || m.Edges[e].FaceB == top).ToList();
        Assert.Equal(4, edges.Count);
        var r = T.K.Fillet(box, edges, 2);
        T.Valid(r);
        double single = (4 - Math.PI) * 20;
        double removed = 8000 - T.Vol(r);
        Assert.True(removed < 4 * single * 1.01 && removed > 4 * single - 4.0, $"removed {removed}, expected about {4 * single}");
        Assert.Equal(6 + 4, T.K.FaceCount(r));
    }

    [Test]
    public static void ConcaveFilletAddsMaterial()
    {
        // L-shaped bar: a base plate with a wall; fillet the inner corner edge.
        var plate = T.K.Box(Frame3d.XY, 20, 20, 10);
        var wall = T.K.Box(Frame3d.XY, 20, 10, 20);
        var l = T.K.Boolean(BooleanOp.Union, plate, new[] { wall });
        T.Valid(l);
        Assert.Near(20 * 10 * 20 + 20 * 10 * 10, T.Vol(l), 1e-6);
        int edge = EdgeWhere(l, p => Math.Abs(p.Y - 10) < 1e-9 && Math.Abs(p.Z - 10) < 1e-9);
        Assert.True(edge >= 0, "inner corner edge not found");
        double rad = 3;
        var r = T.K.Fillet(l, new[] { edge }, rad);
        T.Valid(r);
        double added = (rad * rad - Math.PI * rad * rad / 4) * 20;
        Assert.RelNear(added, T.Vol(r) - T.Vol(l), 0.01);
        var m = T.Mesh(r);
        Assert.Equal(1, m.Faces.Count(f => f.Kind == SurfaceKind.Cylinder));
        // concave chamfer
        var c = T.K.Chamfer(l, new[] { edge }, 3);
        T.Valid(c);
        Assert.RelNear(4.5 * 20, T.Vol(c) - T.Vol(l), 1e-6);
    }

    [Test]
    public static void InvalidBlendsAreRejected()
    {
        // radius larger than the adjacent face
        var box = Box20();
        int edge = T.EdgeBetween(box, Vec3d.UnitZ, Vec3d.UnitX);
        Assert.Throws<KernelException>(() => T.K.Fillet(box, new[] { edge }, 25));
        Assert.Throws<KernelException>(() => T.K.Fillet(box, new[] { 99 }, 1));
        Assert.Throws<KernelException>(() => T.K.Fillet(box, new[] { edge }, -1));
        // a fillet as large as the cylinder's radius would consume the whole top face
        var cyl = T.K.Cylinder(Frame3d.XY, 5, 10);
        int circle = CurvedBlendTests.CircleEdgeAt(cyl, 10);
        var ex = Assert.Throws<KernelException>(() => T.K.Fillet(cyl, new[] { circle }, 5));
        Assert.True(ex.Message.Contains("too large"), ex.Message);
    }
}

public static class CutTests
{
    [Test]
    public static void SplitBoxVolumesSumToWhole()
    {
        var box = T.K.Box(Frame3d.XY, 20, 20, 20);
        var (pos, neg) = T.K.Split(box, new Plane3d(new Vec3d(5, 0, 0), Vec3d.UnitX));
        Assert.NotNull(pos); Assert.NotNull(neg);
        T.Valid(pos!); T.Valid(neg!);
        Assert.Near(15 * 400, T.Vol(pos!), 1e-6);
        Assert.Near(5 * 400, T.Vol(neg!), 1e-6);
        Assert.Near(8000, T.Vol(pos!) + T.Vol(neg!), 1e-6);
        Assert.Equal(6, T.K.FaceCount(pos!));
        Assert.Equal(6, T.K.FaceCount(neg!));
        // the cap faces outward on both parts
        Assert.True(T.FaceFacing(neg!, Vec3d.UnitX) >= 0);
        Assert.True(T.FaceFacing(pos!, -Vec3d.UnitX) >= 0);
        // a plane missing the shape
        var (p2, n2) = T.K.Split(box, new Plane3d(new Vec3d(50, 0, 0), Vec3d.UnitX));
        Assert.True(p2 == null && n2 != null);
        var (p3, n3) = T.K.Split(box, new Plane3d(new Vec3d(-50, 0, 0), Vec3d.UnitX));
        Assert.True(p3 != null && n3 == null);
    }

    [Test]
    public static void SplitSlantedAndHollowShapes()
    {
        var box = T.K.Box(Frame3d.XY, 20, 20, 20);
        var (pos, neg) = T.K.Split(box, new Plane3d(new Vec3d(10, 10, 10), new Vec3d(1, 1, 1)));
        T.Valid(pos!); T.Valid(neg!);
        Assert.Near(8000, T.Vol(pos!) + T.Vol(neg!), 1e-6);
        Assert.Near(4000, T.Vol(pos!), 1e-6); // the plane passes through the centre
        // a box with a through hole: the cap has an inner loop
        var hole = T.K.Cylinder(new Frame3d(new Vec3d(10, 10, -1), Vec3d.UnitX, Vec3d.UnitY), 4, 22);
        var holed = T.K.Boolean(BooleanOp.Subtract, box, new[] { hole });
        var (up, down) = T.K.Split(holed, new Plane3d(new Vec3d(0, 0, 10), Vec3d.UnitZ));
        T.Valid(up!); T.Valid(down!);
        Assert.RelNear(T.Vol(holed) / 2, T.Vol(up!), 1e-6);
        Assert.RelNear(T.Vol(holed), T.Vol(up!) + T.Vol(down!), 1e-9);
        // a sphere through its centre: two hemispheres
        var sph = T.K.Sphere(Vec3d.Zero, 10);
        var (a, b) = T.K.Split(sph, new Plane3d(Vec3d.Zero, Vec3d.UnitZ));
        T.Valid(a!); T.Valid(b!);
        Assert.RelNear(T.Vol(sph) / 2, T.Vol(a!), 1e-3);
        Assert.RelNear(T.Vol(sph), T.Vol(a!) + T.Vol(b!), 1e-9);
    }

    [Test]
    public static void SplitOfLShapeAtItsStepFace()
    {
        // The cutting plane coincides with a face of the shape (the step of an L-shaped block).
        var lower = T.K.Box(Frame3d.XY, 20, 20, 10);
        var upper = T.K.Box(Frame3d.XY, 20, 10, 20);
        var l = T.K.Boolean(BooleanOp.Union, lower, new[] { upper });
        var (pos, neg) = T.K.Split(l, new Plane3d(new Vec3d(0, 0, 10), Vec3d.UnitZ));
        T.Valid(pos!); T.Valid(neg!);
        Assert.Near(20 * 10 * 10, T.Vol(pos!), 1e-6);
        Assert.Near(20 * 20 * 10, T.Vol(neg!), 1e-6);
        Assert.Equal(6, T.K.FaceCount(neg!));
    }

    [Test]
    public static void MirrorKeepsPositiveVolume()
    {
        var box = T.K.Box(new Frame3d(new Vec3d(3, 4, 5), Vec3d.UnitX, Vec3d.UnitY), 10, 20, 30);
        var cyl = T.K.Cylinder(new Frame3d(new Vec3d(8, 14, 4), Vec3d.UnitX, Vec3d.UnitY), 3, 40);
        var part = T.K.Boolean(BooleanOp.Subtract, box, new[] { cyl });
        var mirrored = T.K.Transform(part, Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitX));
        T.Valid(mirrored);
        Assert.RelNear(T.Vol(part), T.Vol(mirrored), 1e-12);
        var cb = T.K.MassProperties(part).Centroid; var cm = T.K.MassProperties(mirrored).Centroid;
        Assert.True(cm.ApproxEquals(new Vec3d(-cb.X, cb.Y, cb.Z), 1e-9));
        Assert.Equal(T.K.FaceCount(part), T.K.FaceCount(mirrored));
        // outward-facing planes after the mirror
        var m = T.Mesh(mirrored);
        Assert.Empty(m.Validate());
    }
}

public static class ProfileExchangeTests
{
    [Test]
    public static void FaceProfileOfBoxFace()
    {
        var box = T.K.Box(Frame3d.XY, 10, 20, 30);
        int top = T.FaceFacing(box, Vec3d.UnitZ);
        var prof = T.K.FaceProfile(box, top);
        Assert.Equal(1, prof.Regions.Count);
        Assert.Near(200, prof.Area(), 1e-6);
        Assert.Equal(4, prof.Regions[0].Outer.Segments.Count);
        Assert.True(prof.Regions[0].Outer.Segments.All(s => s is LineSeg2d));
        Assert.Empty(prof.Regions[0].Holes);
        Assert.True(prof.Plane.ZDir.ApproxEquals(Vec3d.UnitZ, 1e-9));
        // all outer corners lift back onto the box top face
        foreach (var seg in prof.Regions[0].Outer.Segments)
        {
            var p = prof.Plane.PointAt(seg.Start);
            Assert.Near(30, p.Z, 1e-9);
            Assert.True(p.X > -1e-9 && p.X < 10 + 1e-9 && p.Y > -1e-9 && p.Y < 20 + 1e-9);
        }
        // a side face gets its own outward normal
        int side = T.FaceFacing(box, Vec3d.UnitX);
        var sp = T.K.FaceProfile(box, side);
        Assert.True(sp.Plane.ZDir.ApproxEquals(Vec3d.UnitX, 1e-9));
        Assert.Near(600, sp.Area(), 1e-6);
        Assert.Throws<KernelException>(() => T.K.FaceProfile(box, 99));
    }

    [Test]
    public static void FaceProfileWithHole()
    {
        var box = T.K.Box(Frame3d.XY, 20, 20, 10);
        var hole = T.K.Cylinder(new Frame3d(new Vec3d(10, 10, -1), Vec3d.UnitX, Vec3d.UnitY), 4, 12);
        var holed = T.K.Boolean(BooleanOp.Subtract, box, new[] { hole });
        var prof = T.K.FaceProfile(holed, T.FaceFacing(holed, Vec3d.UnitZ));
        Assert.Equal(1, prof.Regions.Count);
        Assert.Equal(1, prof.Regions[0].Holes.Count);
        double holeArea = Math.PI * 16;
        Assert.RelNear(400 - holeArea, prof.Regions.Sum(r => r.Area(0.0005)), 2e-3);
        var cylFace = T.Mesh(holed).Faces.FindIndex(f => f.Kind == SurfaceKind.Cylinder);
        Assert.Throws<KernelException>(() => T.K.FaceProfile(holed, cylFace));
    }

    [Test]
    public static void SerializeRoundTripIsExact()
    {
        var box = T.K.Box(Frame3d.XY, 20, 20, 20);
        var cyl = T.K.Cylinder(new Frame3d(new Vec3d(10, 10, -1), Vec3d.UnitX, Vec3d.UnitY), 4, 22);
        var s = T.K.Boolean(BooleanOp.Subtract, box, new[] { cyl });
        s = T.K.Boolean(BooleanOp.Union, s, new[] { T.K.Sphere(new Vec3d(10, 10, 20), 5) });
        var bytes = T.K.Serialize(s);
        var back = T.K.Deserialize(bytes);
        T.Valid(back);
        Assert.Equal(s.CacheKey, back.CacheKey);
        Assert.Equal(T.K.FaceCount(s), T.K.FaceCount(back));
        Assert.Equal(T.K.EdgeCount(s), T.K.EdgeCount(back));
        Assert.Equal(T.Vol(s), T.Vol(back));
        var bytes2 = T.K.Serialize(back);
        Assert.True(bytes.SequenceEqual(bytes2), "second serialisation differs");
        var m1 = T.Mesh(s); var m2 = T.Mesh(back);
        Assert.Equal(m1.Positions.Count, m2.Positions.Count);
        for (int i = 0; i < m1.Positions.Count; i++) Assert.True(m1.Positions[i] == m2.Positions[i]);
        for (int i = 0; i < m1.Faces.Count; i++)
        {
            Assert.True(m1.Faces[i].Kind == m2.Faces[i].Kind);
            Assert.Equal(m1.Faces[i].Radius, m2.Faces[i].Radius);
        }
        // corrupt input is reported, not thrown as something else
        Assert.Throws<KernelException>(() => T.K.Deserialize(new byte[] { 1, 2, 3 }));
        Assert.Throws<KernelException>(() => T.K.Deserialize(bytes.Take(bytes.Length / 2).ToArray()));
        var wrongVersion = (byte[])bytes.Clone(); wrongVersion[4] = 99;
        Assert.Throws<KernelException>(() => T.K.Deserialize(wrongVersion));
    }

    [Test]
    public static void FromMeshRecoversPlanarFaces()
    {
        var box = T.K.Box(Frame3d.XY, 10, 20, 30);
        var m = T.Mesh(box);
        // strip the face information: the kernel must find the six planes again
        var bare = new ShapeMesh();
        foreach (var t in m.Indices) { }
        for (int i = 0; i < m.Positions.Count; i++) bare.AddVertex(m.Positions[i], m.Normals[i]);
        for (int t = 0; t < m.TriangleCount; t++) bare.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 1], m.Indices[3 * t + 2], 0);
        var shape = T.K.FromMesh(bare);
        T.Valid(shape);
        Assert.Near(6000, T.Vol(shape), 1e-6);
        Assert.Equal(6, T.K.FaceCount(shape));
        Assert.Equal(12, T.K.EdgeCount(shape));
        // inside-out input is repaired
        var flipped = new ShapeMesh();
        for (int i = 0; i < m.Positions.Count; i++) flipped.AddVertex(m.Positions[i], -m.Normals[i]);
        for (int t = 0; t < m.TriangleCount; t++) flipped.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 2], m.Indices[3 * t + 1], 0);
        var shape2 = T.K.FromMesh(flipped);
        T.Valid(shape2);
        Assert.Near(6000, T.Vol(shape2), 1e-6);
        // a missing triangle is repaired; random flips are fixed
        var oneMissing = new ShapeMesh();
        for (int i = 0; i < m.Positions.Count; i++) oneMissing.AddVertex(m.Positions[i], m.Normals[i]);
        for (int t = 1; t < m.TriangleCount; t++) oneMissing.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 1], m.Indices[3 * t + 2], 0);
        var repaired = T.K.FromMesh(oneMissing);
        T.Valid(repaired);
        Assert.Near(6000, T.Vol(repaired), 1e-6);
        var mixed = new ShapeMesh();
        for (int i = 0; i < m.Positions.Count; i++) mixed.AddVertex(m.Positions[i], m.Normals[i]);
        for (int t = 0; t < m.TriangleCount; t++)
        {
            if (t % 3 == 0) mixed.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 2], m.Indices[3 * t + 1], 0);
            else mixed.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 1], m.Indices[3 * t + 2], 0);
        }
        var fixedShape = T.K.FromMesh(mixed);
        T.Valid(fixedShape);
        Assert.Near(6000, T.Vol(fixedShape), 1e-6);
        // half a box is not a solid
        var half = new ShapeMesh();
        for (int i = 0; i < m.Positions.Count; i++) half.AddVertex(m.Positions[i], m.Normals[i]);
        for (int t = 0; t < m.TriangleCount / 2; t++) half.AddTriangle(m.Indices[3 * t], m.Indices[3 * t + 1], m.Indices[3 * t + 2], 0);
        Assert.Throws<KernelException>(() => T.K.FromMesh(half));
        Assert.Throws<KernelException>(() => T.K.FromMesh(new ShapeMesh()));
    }

    [Test]
    public static void StepDelegatesAreInjected()
    {
        var box = T.K.Box(Frame3d.XY, 10, 20, 30);
        var mesh = T.Mesh(box);
        string? importedPath = null; string? exportedPath = null; int exportedItems = 0;
        var k = new MeshKernel(
            (path, opts) =>
            {
                importedPath = path;
                var doc = new ImportedDocument { FileName = path };
                var node = new ImportedNode { Name = "root" };
                node.Bodies.Add(new ImportedBody { Name = "block", Mesh = mesh.Clone() });
                var child = new ImportedNode { Name = "child" };
                child.Bodies.Add(new ImportedBody { Name = "block2", Mesh = mesh.Clone() });
                node.Children.Add(child);
                doc.Roots.Add(node);
                return doc;
            },
            (path, items) => { exportedPath = path; exportedItems = items.Count; });
        Assert.True((k.Capabilities & KernelCaps.StepImport) != 0 && (k.Capabilities & KernelCaps.StepExport) != 0);
        var imported = k.ImportStep("part.step", TessellationOptions.Default);
        Assert.Equal("part.step", importedPath);
        Assert.Equal(2, imported.BodyCount);
        foreach (var (node, _) in imported.Walk())
            foreach (var body in node.Bodies)
            {
                Assert.NotNull(body.Shape);
                Assert.Near(6000, k.MassProperties(body.Shape!).Volume, 1e-6);
            }
        k.ExportStep("out.step", new[] { new ExportItem("a", imported.Roots[0].Bodies[0].Shape!, null, Mat4d.Identity) });
        Assert.Equal("out.step", exportedPath);
        Assert.Equal(1, exportedItems);
        // without delegates: no capability, clear errors
        Assert.True((T.K.Capabilities & KernelCaps.StepImport) == 0 && (T.K.Capabilities & KernelCaps.StepExport) == 0);
        Assert.Throws<KernelException>(() => T.K.ImportStep("x.step", TessellationOptions.Default));
        Assert.Throws<KernelException>(() => T.K.ExportStep("x.step", new[] { new ExportItem("a", box, null, Mat4d.Identity) }));
    }

    [Test]
    public static void CapabilitiesAreHonest()
    {
        var c = T.K.Capabilities;
        Assert.True((c & KernelCaps.ExactBrep) == 0);
        Assert.True((c & KernelCaps.FilletAny) == 0);
        Assert.True((c & KernelCaps.ChamferAny) == 0);
        Assert.True((c & KernelCaps.Offset) == 0);
        // no Offset capability: Offset Face says which kernel it needs
        var e = Assert.Throws<KernelException>(() => ((IGeometryKernel)T.K).OffsetFaces(T.K.Box(Frame3d.XY, 1, 1, 1), new[] { 0 }, 0.5));
        Assert.True(e.Message.Contains("Tarazed kernel"), e.Message);
        foreach (var f in new[] { KernelCaps.Primitives, KernelCaps.Extrude, KernelCaps.ExtrudeTaper, KernelCaps.Revolve, KernelCaps.Sweep, KernelCaps.Loft,
                     KernelCaps.Booleans, KernelCaps.FilletStraight, KernelCaps.ChamferStraight, KernelCaps.FilletCurved, KernelCaps.Shell, KernelCaps.Draft, KernelCaps.Split,
                     KernelCaps.FromMesh, KernelCaps.Serialize, KernelCaps.FaceProfile })
            Assert.True((c & f) != 0, f.ToString());
    }
}

public static class ShellDraftTests
{
    static Shape Box20() => T.K.Box(Frame3d.XY, 20, 20, 20);

    [Test]
    public static void ClosedShellLeavesCavity()
    {
        var r = T.K.Shell(Box20(), Array.Empty<int>(), 2);
        T.Valid(r);
        Assert.Near(8000 - 16 * 16 * 16, T.Vol(r), 1e-6);
        Assert.Equal(1, T.K.Solids(r).Count);
        Assert.Equal(12, T.K.FaceCount(r));
        Assert.Near(2400 + 6 * 256, T.K.MassProperties(r).SurfaceArea, 1e-6);
    }

    [Test]
    public static void OpenTopBoxHasExactVolume()
    {
        var box = Box20();
        int top = T.FaceFacing(box, Vec3d.UnitZ);
        var r = T.K.Shell(box, new[] { top }, 2);
        T.Valid(r);
        Assert.Near(8000 - 16 * 16 * 18, T.Vol(r), 1e-6);
        Assert.Equal(1, T.K.Solids(r).Count);
        Assert.Equal(6 + 5, T.K.FaceCount(r)); // outer faces (top becomes the rim) + 4 inner walls + inner floor
        // wall thickness 2 everywhere: a probe through the middle of the floor
        var bounds = T.K.Bounds(r);
        Assert.True(bounds.Min.ApproxEquals(Vec3d.Zero, 1e-9) && bounds.Max.ApproxEquals(new Vec3d(20, 20, 20), 1e-9));
        Assert.Empty(T.Mesh(r).Validate());
    }

    [Test]
    public static void ShellOfFilletedBoxWithOpenTop()
    {
        // The enclosure sample: vertical edges filleted, then hollowed with the top left open. Seam vertices along the
        // fillets lie within one wall thickness of the floor and the opening; they must not fold the inner skin.
        var box = T.K.Box(Frame3d.XY, 120, 80, 36);
        var m = T.Mesh(box);
        var vertical = Enumerable.Range(0, m.Edges.Count).Where(e =>
        {
            var pts = m.Edges[e].Points;
            return pts.Count >= 2 && Math.Abs(pts[0].X - pts[^1].X) < 1e-9 && Math.Abs(pts[0].Y - pts[^1].Y) < 1e-9;
        }).ToList();
        Assert.Equal(4, vertical.Count);
        var rounded = T.K.Fillet(box, vertical, 8);
        int top = T.FaceFacing(rounded, Vec3d.UnitZ);
        var r = T.K.Shell(rounded, new[] { top }, 2.5);
        T.Valid(r);
        double Area(double w, double h, double rad) => w * h - 4 * (rad * rad - Math.PI * rad * rad / 4);
        double expected = Area(120, 80, 8) * 36 - Area(115, 75, 5.5) * 33.5;
        Assert.RelNear(expected, T.Vol(r), 2e-3);
        Assert.Equal(1, T.K.Solids(r).Count);
    }

    [Test]
    public static void TwoAdjacentOpenFaces()
    {
        var box = Box20();
        var open = new[] { T.FaceFacing(box, Vec3d.UnitZ), T.FaceFacing(box, Vec3d.UnitX) };
        var r = T.K.Shell(box, open, 2);
        T.Valid(r);
        // cavity inside the box: [2,18]x[2,18]x[2,20] plus the slot through the +X wall [18,20]x[2,18]x[2,20]
        Assert.Near(8000 - (16 * 16 * 18 + 2 * 16 * 18), T.Vol(r), 1e-6);
    }

    [Test]
    public static void ShellOfCurvedSolidsIsApproximatelyOffset()
    {
        var sph = T.K.Sphere(Vec3d.Zero, 10);
        var r = T.K.Shell(sph, Array.Empty<int>(), 1);
        T.Valid(r);
        Assert.RelNear(T.Vol(sph) * (1 - 0.9 * 0.9 * 0.9), T.Vol(r), 1e-9);
        var hollow = T.Mesh(r).Faces.Where(f => f.Kind == SurfaceKind.Sphere).Select(f => f.Radius).OrderBy(x => x).ToList();
        Assert.Equal(2, hollow.Count);
        Assert.Near(9, hollow[0], 1e-9);
        Assert.Near(10, hollow[1], 1e-9);

        var cyl = T.K.Cylinder(Frame3d.XY, 10, 20);
        int top = T.FaceFacing(cyl, Vec3d.UnitZ);
        var cup = T.K.Shell(cyl, new[] { top }, 2);
        T.Valid(cup);
        Assert.RelNear(T.Vol(cyl) * (1 - 0.64 * 18 / 20), T.Vol(cup), 1e-6);
        Assert.Equal(1, T.K.Solids(cup).Count);
    }

    [Test]
    public static void ShellRejectsImpossibleRequests()
    {
        var box = Box20();
        Assert.Throws<KernelException>(() => T.K.Shell(box, Array.Empty<int>(), 11));
        Assert.Throws<KernelException>(() => T.K.Shell(box, Array.Empty<int>(), 0));
        Assert.Throws<KernelException>(() => T.K.Shell(box, Array.Empty<int>(), -1));
        Assert.Throws<KernelException>(() => T.K.Shell(box, new[] { 42 }, 1));
        var cyl = T.K.Cylinder(Frame3d.XY, 10, 20);
        Assert.Throws<KernelException>(() => T.K.Shell(cyl, new[] { 0 }, 1)); // the side wall is curved
    }

    [Test]
    public static void DraftBuildsFrustum()
    {
        var box = T.K.Box(Frame3d.XY, 10, 10, 10);
        var sides = new[] { T.FaceFacing(box, Vec3d.UnitX), T.FaceFacing(box, -Vec3d.UnitX), T.FaceFacing(box, Vec3d.UnitY), T.FaceFacing(box, -Vec3d.UnitY) };
        double a = MathX.Rad(5);
        var r = T.K.Draft(box, sides, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), a);
        T.Valid(r);
        double top = 10 - 2 * 10 * Math.Tan(a);
        double expected = 10.0 / 3 * (100 + top * top + 10 * top);
        Assert.Near(expected, T.Vol(r), 1e-6);
        Assert.Equal(6, T.K.FaceCount(r));
        var b = T.K.Bounds(r);
        Assert.True(b.Min.ApproxEquals(Vec3d.Zero, 1e-9) && b.Max.ApproxEquals(new Vec3d(10, 10, 10), 1e-9));
        // negative angle widens the part towards +pull
        var w = T.K.Draft(box, sides, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), -a);
        T.Valid(w);
        double topW = 10 + 2 * 10 * Math.Tan(a);
        Assert.Near(10.0 / 3 * (100 + topW * topW + 10 * topW), T.Vol(w), 1e-6);
        // pulling along -Z flips the sense
        var rev = T.K.Draft(box, sides, -Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), a);
        Assert.Near(10.0 / 3 * (100 + topW * topW + 10 * topW), T.Vol(rev), 1e-6);
    }

    [Test]
    public static void DraftOfSingleFaceAndErrors()
    {
        var box = T.K.Box(Frame3d.XY, 10, 10, 10);
        int px = T.FaceFacing(box, Vec3d.UnitX);
        double a = MathX.Rad(10);
        var r = T.K.Draft(box, new[] { px }, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), a);
        T.Valid(r);
        Assert.Near(1000 - 500 * Math.Tan(a), T.Vol(r), 1e-6);
        // the neutral plane stays: bottom outline unchanged
        Assert.Near(10, T.K.Bounds(r).Max.X, 1e-9);
        // neutral plane in the middle: the lower half grows, the upper half shrinks
        var mid = T.K.Draft(box, new[] { px }, Vec3d.UnitZ, new Plane3d(new Vec3d(0, 0, 5), Vec3d.UnitZ), a);
        T.Valid(mid);
        Assert.Near(1000, T.Vol(mid), 1e-6);
        // the top face (perpendicular to the pull direction) cannot be drafted
        int top = T.FaceFacing(box, Vec3d.UnitZ);
        Assert.Throws<KernelException>(() => T.K.Draft(box, new[] { top }, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), a));
        Assert.Throws<KernelException>(() => T.K.Draft(box, new[] { 77 }, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), a));
        Assert.Throws<KernelException>(() => T.K.Draft(T.K.Cylinder(Frame3d.XY, 5, 10), new[] { 1 }, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), a));
        Assert.Throws<KernelException>(() => T.K.Draft(box, new[] { px }, Vec3d.UnitZ, new Plane3d(Vec3d.Zero, Vec3d.UnitZ), MathX.Rad(80)));
    }
}
