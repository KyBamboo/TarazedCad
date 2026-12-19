using TarazedCad.Kernel.Mesh;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Hole filling (MeshRepair) and the planar triangulator on loops that touch.</summary>
public static class RepairTests
{
    /// <summary>
    /// A 4 × 4 grid of unit squares on z = 0 (two triangles each, counter-clockwise seen from +Z) without the squares
    /// whose lower-left corners are listed.
    /// </summary>
    private static (List<Vec3d> Pts, List<int> Tris, List<int> Tf) GridWithout(params (int X, int Y)[] missing)
    {
        var pts = new List<Vec3d>();
        for (int j = 0; j <= 4; j++) for (int i = 0; i <= 4; i++) pts.Add(new Vec3d(i, j, 0));
        int V(int i, int j) => j * 5 + i;
        var tris = new List<int>(); var tf = new List<int>();
        for (int j = 0; j < 4; j++)
            for (int i = 0; i < 4; i++)
            {
                if (missing.Contains((i, j))) continue;
                tris.AddRange(new[] { V(i, j), V(i + 1, j), V(i + 1, j + 1) }); tf.Add(0);
                tris.AddRange(new[] { V(i, j), V(i + 1, j + 1), V(i, j + 1) }); tf.Add(0);
            }
        return (pts, tris, tf);
    }

    private static int OpenEdges(List<int> tris)
    {
        var half = new HashSet<(int, int)>();
        for (int t = 0; t < tris.Count; t += 3) for (int k = 0; k < 3; k++) half.Add((tris[t + k], tris[t + (k + 1) % 3]));
        return half.Count(h => !half.Contains((h.Item2, h.Item1)));
    }

    [Test]
    public static void HolesTouchingAtAVertexAreFilledSeparately()
    {
        // Two missing squares sharing only the corner (2, 2): two open boundaries pass through it, so the tracer has two
        // ways on there. Taking the first one could join both holes into one figure-of-eight loop and fill it wrong.
        // Each order of the triangles is tried, so whichever way comes first, the wrong one is offered at the corner.
        foreach (bool reversed in new[] { false, true })
            foreach (var missing in new[] { new[] { (1, 1), (2, 2) }, new[] { (2, 1), (1, 2) } })
            {
                var (pts, tris, tf) = GridWithout(missing);
                if (reversed)
                {
                    var t2 = new List<int>();
                    for (int t = tris.Count - 3; t >= 0; t -= 3) t2.AddRange(tris.GetRange(t, 3));
                    tris = t2;
                }
                int before = tf.Count;
                MeshRepair.FillHoles(pts, tris, tf, 8);
                string what = $"holes at {string.Join(" and ", missing)}{(reversed ? ", reversed order" : "")}";
                Assert.Equal(before + 4, tf.Count, $"{what}: two triangles per hole");
                // Only the outer 16-edge boundary (longer than the limit of 8) stays open.
                Assert.Equal(16, OpenEdges(tris), $"{what}: open edges");
                double area = 0;
                for (int t = 0; t < tris.Count; t += 3)
                {
                    var (a, b, c) = (pts[tris[t]], pts[tris[t + 1]], pts[tris[t + 2]]);
                    var cr = Vec3d.Cross(b - a, c - a);
                    Assert.True(cr.Z > 0, $"{what}: triangle {t / 3} faces +Z");
                    area += cr.Z / 2;
                }
                Assert.Near(16, area, 1e-12, $"{what}: area");
                // Every fill triangle lies within one of the two missing squares.
                for (int t = 3 * before; t < tris.Count; t += 3)
                {
                    var g = (pts[tris[t]] + pts[tris[t + 1]] + pts[tris[t + 2]]) / 3;
                    Assert.True(missing.Any(m => g.X > m.Item1 && g.X < m.Item1 + 1 && g.Y > m.Item2 && g.Y < m.Item2 + 1), $"{what}: fill triangle at {g}");
                }
            }
    }

    [Test]
    public static void CubeHolesTouchingAtACornerAreFilledSeparately()
    {
        // A unit cube of 12 triangles with two of them removed that share only a vertex (on the same face or on faces
        // meeting at an edge or a corner): each must come back as it was, leaving a closed cube of volume 1.
        var pts = new List<Vec3d>();
        for (int k = 0; k < 8; k++) pts.Add(new Vec3d(k & 1, (k >> 1) & 1, (k >> 2) & 1));
        var cube = new[]
        {
            0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, // z = 0, z = 1
            0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, // y = 0, y = 1
            0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5, // x = 0, x = 1
        };
        int pairs = 0;
        for (int a = 0; a < 12; a++)
            for (int b = a + 1; b < 12; b++)
            {
                var sa = cube.Skip(3 * a).Take(3).ToHashSet(); var sb = cube.Skip(3 * b).Take(3).ToHashSet();
                if (sa.Intersect(sb).Count() != 1) continue;
                pairs++;
                var tris = new List<int>(); var tf = new List<int>();
                for (int t = 0; t < 12; t++) if (t != a && t != b) { tris.AddRange(cube.Skip(3 * t).Take(3)); tf.Add(t / 2); }
                MeshRepair.FillHoles(pts, tris, tf, 8);
                Assert.Equal(0, OpenEdges(tris), $"triangles {a} and {b}: closed again");
                Assert.Equal(12, tf.Count, $"triangles {a} and {b}: one fill triangle per hole");
                double vol = 0;
                for (int t = 0; t < tris.Count; t += 3) vol += Vec3d.Dot(pts[tris[t]], Vec3d.Cross(pts[tris[t + 1]], pts[tris[t + 2]])) / 6;
                Assert.Near(1, vol, 1e-12, $"triangles {a} and {b}: volume");
            }
        Assert.True(pairs > 10, $"{pairs} pairs touching at one vertex");
    }

    private static List<PolyVertex> Loop(int firstId, params (double X, double Y)[] pts) =>
        pts.Select((p, i) => new PolyVertex(new Vec2d(p.X, p.Y), firstId + i)).ToList();

    private static double Area(IReadOnlyList<PolyVertex> loop) => Triangulator.SignedArea(loop);

    [Test]
    public static void HoleTouchingTheOutlineIsTriangulated()
    {
        // A 10 × 10 outline and a triangular hole (clockwise) touching it: at a point of an outline edge, at an outline
        // vertex (with its own id or the outline's), or along part of an edge (a notch). The hole's owner was found by
        // testing the middle of the hole's first edge, which lies on the hole and can lie on the outline too, where the
        // containment test goes either way; and the cut from the hole's rightmost vertex could not pass a touching
        // point, nor ear clipping cope with a hole vertex lying on an outline edge. Every rotation of the hole is tried,
        // so each of its edges comes first.
        var square = Loop(0, (0, 0), (10, 0), (10, 10), (0, 10));
        // The same outline with vertices at the middle of each side.
        var octagon = Loop(0, (0, 0), (5, 0), (10, 0), (10, 5), (10, 10), (5, 10), (0, 10), (0, 5));
        var cases = new List<(string Name, List<PolyVertex> Outer, (double, double)[] Hole, bool SharedId)>
        {
            ("inside", square, new[] { (4.0, 4.0), (5.0, 6.0), (6.0, 4.0) }, false),
            ("outline corner", square, new[] { (10.0, 0.0), (7.0, 1.0), (9.0, 3.0) }, false),
            ("outline corner, same id", square, new[] { (10.0, 0.0), (7.0, 1.0), (9.0, 3.0) }, true),
        };
        var touches = new (string Side, (double, double)[] Point, (double, double)[] Edge)[]
        {
            ("right", new[] { (10.0, 5.0), (7.0, 4.0), (7.0, 6.0) }, new[] { (10.0, 7.0), (10.0, 3.0), (8.0, 5.0) }),
            ("top", new[] { (5.0, 10.0), (6.0, 7.0), (4.0, 7.0) }, new[] { (3.0, 10.0), (7.0, 10.0), (5.0, 8.0) }),
            ("left", new[] { (0.0, 5.0), (3.0, 6.0), (3.0, 4.0) }, new[] { (0.0, 3.0), (0.0, 7.0), (2.0, 5.0) }),
            ("bottom", new[] { (5.0, 0.0), (4.0, 3.0), (6.0, 3.0) }, new[] { (7.0, 0.0), (3.0, 0.0), (5.0, 2.0) }),
        };
        foreach (var (side, point, edge) in touches)
        {
            cases.Add(($"corner on the {side} side", square, point, false));
            cases.Add(($"corner on the {side} outline vertex", octagon, point, false));
            cases.Add(($"corner on the {side} outline vertex, same id", octagon, point, true));
            cases.Add(($"edge along the {side} side", square, edge, false));
        }
        foreach (var (name, outer, pts, sharedId) in cases)
            for (int r = 0; r < pts.Length; r++)
            {
                var hole = Loop(100, pts.Skip(r).Concat(pts.Take(r)).ToArray());
                if (sharedId) hole = hole.Select(v => outer.Any(o => o.P == v.P) ? new PolyVertex(v.P, outer.First(o => o.P == v.P).Id) : v).ToList();
                Assert.True(Area(hole) < 0, $"{name}: hole is clockwise");
                var tris = new List<int>();
                Assert.True(Triangulator.TryTriangulate(new IReadOnlyList<PolyVertex>[] { outer, hole }, tris), $"{name}, rotation {r}: triangulated");
                var pos = new Dictionary<int, Vec2d>();
                foreach (var v in outer.Concat(hole)) pos[v.Id] = v.P;
                double area = 0;
                for (int t = 0; t < tris.Count; t += 3) area += Vec2d.Cross(pos[tris[t + 1]] - pos[tris[t]], pos[tris[t + 2]] - pos[tris[t]]) / 2;
                Assert.Near(100 + Area(hole), area, 1e-9, $"{name}, rotation {r}: area");
            }
    }

    [Test]
    public static void HoleOwnerIsFoundFromAPointInsideIt()
    {
        // An outline, a square hole in it and a small island outside the hole touching the hole's right side. Outlines are
        // tried smallest first, and the middle of the hole's first edge lies on the island's edge, which counted as inside
        // the island: the hole was given to the island and the triangulation failed.
        var outer = Loop(0, (0, 0), (10, 0), (10, 10), (0, 10));
        var hole = Loop(10, (8, 8), (8, 2), (2, 2), (2, 8));
        var island = Loop(20, (8, 4), (9, 4), (9, 6), (8, 6));
        var tris = new List<int>();
        Assert.True(Triangulator.TryTriangulate(new IReadOnlyList<PolyVertex>[] { outer, hole, island }, tris), "triangulated");
        var pos = outer.Concat(hole).Concat(island).ToDictionary(v => v.Id, v => v.P);
        double area = 0;
        for (int t = 0; t < tris.Count; t += 3) area += Vec2d.Cross(pos[tris[t + 1]] - pos[tris[t]], pos[tris[t + 2]] - pos[tris[t]]) / 2;
        Assert.Near(100 - 36 + 2, area, 1e-9, "area");
    }

    [Test]
    public static void FoldedLoopIsNotHalfFilled()
    {
        // Three sides of a box in a U (x = 0, y = 0, x = 10): one open loop of 8 edges round the missing half. Seen along
        // its mean normal, vertices of the loop fall on top of each other, so the triangulator merges them and its two
        // triangles would leave most loop edges open (later passes then patched the mess into a wrong closed shape).
        // The loop is left open instead.
        var pts = new List<Vec3d>
        {
            new(0, 0, 0), new(0, 0, 30), new(0, 20, 30), new(0, 20, 0), new(10, 0, 0), new(10, 20, 0), new(10, 20, 30), new(10, 0, 30),
        };
        var tris = new List<int> { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7, 0, 4, 7, 0, 7, 1 };
        var tf = new List<int> { 0, 0, 1, 1, 2, 2 };
        MeshRepair.FillHoles(pts, tris, tf, 64);
        Assert.Equal(6, tf.Count, "no fill triangles");
        Assert.Equal(8, OpenEdges(tris));
    }
}
