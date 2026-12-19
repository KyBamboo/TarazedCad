using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

return TestRunner.Run(args);

public static class FoundationTests
{
    [Test]
    public static void MatrixInverseRoundTrip()
    {
        var m = Mat4d.Translate(3, -2, 7) * Mat4d.Rotate(new Vec3d(1, 2, 3), 0.7) * Mat4d.Scale(2.5);
        Assert.True((m * m.Inverse()).ApproxEquals(Mat4d.Identity, 1e-12));
        var p = new Vec3d(1, 2, 3);
        Assert.True(m.Inverse().TransformPoint(m.TransformPoint(p)).ApproxEquals(p, 1e-12));
    }

    /// <summary>
    /// An arc carried by a map that moves or mirrors it: the same arc there, run the other way round where the map
    /// mirrors. An arc of a whole turn too, which begins and ends at one point (given by its start, middle and end
    /// alone it is no arc, and used to come back as a line of no length).
    /// </summary>
    [Test]
    public static void AnArcOfAWholeTurnIsMovedAndMirroredAsAnArc()
    {
        foreach (double sweep in new[] { MathX.TwoPi, -MathX.TwoPi, 1.2, -4.0 })
        {
            var arc = new ArcSeg2d(new Vec2d(3, -2), 1.5, 0.4, sweep);
            foreach (var (what, map, mirrors) in new (string, Func<Vec2d, Vec2d>, bool)[]
            {
                ("moved", p => new Vec2d(p.X + 5, p.Y - 1), false), ("mirrored", p => new Vec2d(-p.X, p.Y), true),
                ("turned", p => new Vec2d(-p.Y, p.X), false),
            })
            {
                string name = $"an arc of {sweep:G4}, {what}";
                var there = arc.Transformed(map) as ArcSeg2d;
                Assert.True(there != null, name + ": still an arc");
                Assert.Near(1.5, there!.Radius, 1e-12, name + ": radius");
                Assert.Near(mirrors ? -sweep : sweep, there.Sweep, 1e-12, name + ": sweep");
                for (int i = 0; i <= 8; i++)
                    Assert.True(Vec2d.Distance(map(arc.PointAt(i / 8.0)), there.PointAt(i / 8.0)) < 1e-12, $"{name}: point {i} of 8");
            }
        }
    }

    [Test]
    public static void MirrorFlipsHandedness()
    {
        var m = Mat4d.Mirror(new Vec3d(5, 0, 0), Vec3d.UnitX);
        Assert.True(m.IsMirroring);
        Assert.True(m.TransformPoint(new Vec3d(7, 1, 1)).ApproxEquals(new Vec3d(3, 1, 1)));
    }

    [Test]
    public static void FrameFromNormalIsOrthonormal()
    {
        foreach (var n in new[] { Vec3d.UnitZ, -Vec3d.UnitZ, Vec3d.UnitX, -Vec3d.UnitY, new Vec3d(1, 1, 1) })
        {
            var f = Frame3d.FromNormal(new Vec3d(1, 2, 3), n);
            Assert.Near(0, Vec3d.Dot(f.XDir, f.YDir), 1e-12);
            Assert.True(f.ZDir.ApproxEquals(n.Normalized(), 1e-12), $"normal {n} -> {f.ZDir}");
            var p = new Vec2d(2.5, -1.25);
            Assert.True(f.ToLocal(f.PointAt(p)).ApproxEquals(p, 1e-12));
        }
    }

    [Test]
    public static void RegionWithHolesTriangulatesToCorrectArea()
    {
        var outer = Loop2d.Rectangle(new Vec2d(0, 0), new Vec2d(100, 50));
        var hole1 = Loop2d.Circle(new Vec2d(25, 25), 10);
        var hole2 = Loop2d.Rectangle(new Vec2d(60, 10), new Vec2d(90, 40));
        var region = new Region2d(outer, new() { hole1, hole2 });
        var (v, idx) = region.Triangulate(0.001);
        double area = 0;
        for (int i = 0; i < idx.Count; i += 3) area += Vec2d.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]) * 0.5;
        var expected = 100 * 50 - Math.PI * 100 - 30 * 30;
        Assert.RelNear(expected, area, 1e-3);
        Assert.RelNear(expected, region.Area(0.0001), 1e-4);
    }

    [Test]
    public static void ConcavePolygonEarClip()
    {
        // L-shape
        var poly = new List<Vec2d> { new(0, 0), new(10, 0), new(10, 3), new(3, 3), new(3, 10), new(0, 10) };
        var (v, idx) = Polygon2d.TriangulateWithHoles(poly, new());
        Assert.Equal(12, idx.Count);
        double area = 0;
        for (int i = 0; i < idx.Count; i += 3) area += Vec2d.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]) * 0.5;
        Assert.Near(51, area, 1e-9);
    }

    [Test]
    public static void TwoHolesBridgedThroughTheSameCorner()
    {
        // A plate with two round holes, one upper left and one lower right (and the mirror image). Both holes are
        // joined to the outline through the same corner; the second bridge has to leave from the right side of the
        // first, or the triangulation loses half the plate.
        foreach (double sy in new[] { 1.0, -1.0 })
            foreach (int n in new[] { 8, 16, 24 })
            {
                var outer = new List<Vec2d> { new(-40, -20), new(40, -20), new(40, 20), new(-40, 20) };
                List<Vec2d> Circle(double cx, double cy, double r) => Enumerable.Range(0, n).Select(i => new Vec2d(cx + r * Math.Cos(-2 * Math.PI * i / n), cy + r * Math.Sin(-2 * Math.PI * i / n))).ToList();
                var (v, idx) = Polygon2d.TriangulateWithHoles(outer, new() { Circle(-20, -8 * sy, 4), Circle(20, 8 * sy, 3) });
                // A polygon with n corners in all and h holes falls into n − 2 + 2h triangles.
                Assert.Equal(4 + 2 * n - 2 + 4, idx.Count / 3, $"triangles, {n} points per hole, mirrored {sy < 0}");
                double area = 0;
                for (int i = 0; i < idx.Count; i += 3) area += Vec2d.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]) * 0.5;
                double polygonOfCircle = 0.5 * n * Math.Sin(2 * Math.PI / n);
                Assert.Near(3200 - polygonOfCircle * (16 + 9), area, 1e-9);
            }
    }

    [Test]
    public static void AHoleThatTouchesTheOutlineAtCorners()
    {
        static double Area(List<Vec2d> v, List<int> idx)
        {
            double area = 0;
            for (int i = 0; i < idx.Count; i += 3) area += Vec2d.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]) * 0.5;
            return area;
        }
        // A 2 × 2 square with a diamond in it whose four tips are the middles of the sides (each also a corner of
        // the square's own ring). What is left is the four corner triangles, half a unit each: 2 in all. (A bridge
        // from the diamond to the square has nowhere to go: the hole used to be left out, and the area came to 4.)
        var square = new List<Vec2d> { new(0, 0), new(1, 0), new(2, 0), new(2, 1), new(2, 2), new(1, 2), new(0, 2), new(0, 1) };
        var diamond = new List<Vec2d> { new(1, 0), new(0, 1), new(1, 2), new(2, 1) };
        var (v, idx) = Polygon2d.TriangulateWithHoles(square, new() { diamond });
        Assert.Equal(4, idx.Count / 3, "the four corners of the square");
        Assert.Near(2, Area(v, idx), 1e-12, "the square less the diamond");

        // The inside of a ring with teeth: a circle of radius 10 drawn with 4 chords per tooth, and a hole of three
        // corners per tooth, the first on the circle and two at radius 9. Between the hole and the circle are as
        // many separate gaps as teeth. The area is the outline's less the hole's, each by its own corners.
        foreach (int teeth in new[] { 8, 110 })
        {
            var outer = new List<Vec2d>(); var hole = new List<Vec2d>();
            Vec2d At(double r, double turn) => new(r * Math.Cos(2 * Math.PI * turn), r * Math.Sin(2 * Math.PI * turn));
            for (int k = 0; k < teeth; k++)
            {
                for (int j = 0; j < 4; j++) outer.Add(At(10, (k + j / 4.0) / teeth));
                hole.Add(At(10, (double)k / teeth)); hole.Add(At(9, (k + 0.1) / teeth)); hole.Add(At(9, (k + 0.6) / teeth));
            }
            double expected = Polygon2d.SignedArea(outer) - Polygon2d.SignedArea(hole);
            hole.Reverse();
            (v, idx) = Polygon2d.TriangulateWithHoles(outer, new() { hole });
            Assert.Near(expected, Area(v, idx), 1e-9, $"{teeth} teeth: the outline less the hole");
            // Each gap has 5 corners on the circle and 2 of the hole's besides: 5 triangles.
            Assert.Equal(5 * teeth, idx.Count / 3, $"{teeth} teeth: triangles");
        }
    }

    /// <summary>
    /// A mesh edge's two corner numbers packed into one key, and a grid square's column and row likewise. Filed
    /// the way a table files a 64-bit number by default (top half XOR bottom half), the edges of a strip of
    /// triangles, each from one corner to the next, land in a handful of places; with the comparer every one gets
    /// a place of its own, as nearly as places go.
    /// </summary>
    [Test]
    public static void PackedPairsOfNumbersAreFiledApart()
    {
        const int count = 100_000;
        var edges = Enumerable.Range(0, count).Select(a => ((long)a << 32) | (uint)(a + 1)).ToList();
        var squares = Enumerable.Range(0, count).Select(i => ((long)(i % 317) << 32) ^ (uint)(i / 317)).ToList();
        int Places(List<long> keys, Func<long, int> file) => keys.Select(file).Distinct().Count();
        Assert.True(Places(edges, k => k.GetHashCode()) < 40, "left alone, a strip's edges are filed in a few dozen places at most");
        Assert.True(Places(squares, k => k.GetHashCode()) < 600, "and a grid's squares in a few hundred");
        Assert.True(Places(edges, LongComparer.Instance.GetHashCode) > 0.99 * count, "with the comparer: nearly every edge on its own");
        Assert.True(Places(squares, LongComparer.Instance.GetHashCode) > 0.99 * count, "with the comparer: nearly every square on its own");
        // Not only different numbers: different in the low bits, which is where a table of any size looks first.
        Assert.True(Places(edges, k => LongComparer.Instance.GetHashCode(k) & 0xFFFF) > 0.75 * 65536, "and spread over a table's rows");
        // A table gives its entries back in the order they were put in, whatever it files them under.
        var plain = new Dictionary<long, int>(); var mixed = new Dictionary<long, int>(LongComparer.Instance);
        for (int i = 0; i < 5000; i++) { plain[edges[(i * 7919) % count]] = i; mixed[edges[(i * 7919) % count]] = i; }
        for (int i = 0; i < 5000; i += 3) { plain.Remove(edges[(i * 7919) % count]); mixed.Remove(edges[(i * 7919) % count]); }
        for (int i = 0; i < 2000; i++) { plain[squares[i]] = -i; mixed[squares[i]] = -i; }
        Assert.True(plain.SequenceEqual(mixed), "the same entries in the same order with and without the comparer");
    }

    [Test]
    public static void ARingOfManyCornersIsCutUpTheSameWayFaster()
    {
        static double Area(List<Vec2d> v, List<int> idx)
        {
            double area = 0;
            for (int i = 0; i < idx.Count; i += 3) area += Vec2d.Cross(v[idx[i + 1]] - v[idx[i]], v[idx[i + 2]] - v[idx[i]]) * 0.5;
            return area;
        }
        // Stars with corners at uneven distances from the middle, half of them turning inward: the quick way of
        // cutting ears off (used from 400 corners up) gives the very triangles the plain way does, in its order.
        foreach (int corners in new[] { 401, 900, 2500 })
            foreach (int seed in new[] { 1, 2, 3 })
            {
                var random = new Random(seed * 7919 + corners);
                var star = Enumerable.Range(0, corners).Select(i => { double a = 2 * Math.PI * i / corners, r = 10 + 6 * random.NextDouble(); return new Vec2d(r * Math.Cos(a), r * Math.Sin(a)); }).ToList();
                var ring = Enumerable.Range(0, corners).ToList();
                var quick = Polygon2d.EarClip(star, ring);
                var plain = Polygon2d.EarClip(star, ring, plain: true);
                Assert.Equal(corners - 2, plain.Count / 3, $"{corners} corners, star {seed}: triangles");
                Assert.True(quick.SequenceEqual(plain), $"{corners} corners, star {seed}: the same triangles in the same order");
                Assert.RelNear(Polygon2d.SignedArea(star), Area(star, quick), 1e-12, $"{corners} corners, star {seed}: area");
            }

        // A plate 600 × 600 with 60 × 60 round holes of radius 3, each drawn with 12 corners: 43 204 corners in all.
        // Cut up the plain way this took most of a minute; it has to be done in a few seconds, with every corner
        // used: a polygon with n corners and h holes falls into n − 2 + 2h triangles.
        var plate = new List<Vec2d> { new(0, 0), new(600, 0), new(600, 600), new(0, 600) };
        var holes = new List<List<Vec2d>>();
        for (int i = 0; i < 60; i++)
            for (int j = 0; j < 60; j++)
                holes.Add(Enumerable.Range(0, 12).Select(k => new Vec2d(5 + 10 * i + 3 * Math.Cos(-2 * Math.PI * k / 12), 5 + 10 * j + 3 * Math.Sin(-2 * Math.PI * k / 12))).ToList());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (v, idx) = Polygon2d.TriangulateWithHoles(plate, holes);
        double took = clock.Elapsed.TotalSeconds;
        Assert.Equal(4 + 3600 * 12 - 2 + 2 * 3600, idx.Count / 3, "the plate's triangles");
        // (A twelve-cornered ring of radius 3 encloses 6·3²·sin 30° = 27.)
        Assert.RelNear(600.0 * 600 - 3600 * 27, Area(v, idx), 1e-9, "the plate less its holes");
        Assert.True(took < 8, $"the plate is cut up in a few seconds ({took:F1} s)");
    }

    [Test]
    public static void InteriorPointIsInsideAndOffTheBoundary()
    {
        var shapes = new List<List<Vec2d>>
        {
            new() { new(0, 0), new(10, 0), new(10, 10), new(0, 10) },
            // U shape: the lowest corner's triangle holds the notch, so its centroid would be outside.
            new() { new(0, 0), new(10, 0), new(10, 10), new(7, 10), new(7, 3), new(3, 3), new(3, 10), new(0, 10) },
            // Thin comb, clockwise.
            new() { new(0, 0), new(0, 1), new(1, 1), new(1, 0.1), new(2, 0.1), new(2, 1), new(3, 1), new(3, 0) },
            // Collinear vertices along the bottom edge.
            new() { new(0, 0), new(5, 0), new(10, 0), new(5, 5) },
        };
        foreach (var poly in shapes)
        {
            var p = Polygon2d.InteriorPoint(poly);
            Assert.True(Polygon2d.Contains(poly, p), $"{p} inside");
            double nearest = double.MaxValue;
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                var t = Math.Clamp(Vec2d.Dot(p - a, b - a) / (b - a).LengthSquared, 0, 1);
                nearest = Math.Min(nearest, Vec2d.Distance(p, a + (b - a) * t));
            }
            Assert.True(nearest > 1e-3, $"{p} is {nearest:G3} from the boundary");
        }
    }

    [Test]
    public static void SplineInterpolatesFitPoints()
    {
        var fit = new List<Vec2d> { new(0, 0), new(10, 5), new(20, -3), new(30, 8), new(40, 0) };
        var s = SplineSeg2d.Interpolate(fit);
        Assert.True(s.Start.ApproxEquals(fit[0], 1e-9));
        Assert.True(s.End.ApproxEquals(fit[^1], 1e-9));
        var pl = s.Polyline(0.001);
        foreach (var f in fit) Assert.True(pl.Min(p => Vec2d.Distance(p, f)) < 0.05, $"fit point {f} not on spline");
        var r = (SplineSeg2d)s.Reversed();
        Assert.True(r.Start.ApproxEquals(fit[^1], 1e-9) && r.PointAt(0.5).ApproxEquals(s.PointAt(0.5), 1e-6));
    }

    [Test]
    public static void LongSplinePolyline()
    {
        // 129 legs and more needed more than 8 per leg, past the 1024 cap: Math.Clamp threw (min > max). A long wavy
        // spline must come out with at least 8 points per leg and pass close to its curve everywhere.
        foreach (int count in new[] { 5, 129, 130, 400 })
        {
            var cps = Enumerable.Range(0, count).Select(i => new Vec2d(i * 2.0, i % 2 == 0 ? 0 : 3)).ToList();
            var s = new SplineSeg2d(cps);
            var pl = s.Polyline(0.01);
            Assert.True(pl.Count >= 8 * (count - 1) + 1, $"{count} control points: {pl.Count} polyline points");
            Assert.True(pl[0].ApproxEquals(s.Start, 1e-9) && pl[^1].ApproxEquals(s.End, 1e-9), "ends");
            // Midway between neighbouring samples the curve is within the tolerance of the chord (a smooth wave).
            for (int i = 1; i < pl.Count; i++)
            {
                var t = (i - 0.5) / (pl.Count - 1);
                var mid = (pl[i - 1] + pl[i]) * 0.5;
                Assert.True(Vec2d.Distance(s.PointAt(t), mid) < 0.05, $"{count} control points: chord {i} is {Vec2d.Distance(s.PointAt(t), mid):F4} off the curve");
            }
        }
        // A short, long-legged spline still gets the length-driven count (unchanged).
        var shortOne = new SplineSeg2d(new List<Vec2d> { new(0, 0), new(500, 400), new(1000, 0) }, 2);
        Assert.Equal(1025, shortOne.Polyline(0.001).Count);
        // Degree 1 is its own control polygon.
        var line = new SplineSeg2d(Enumerable.Range(0, 300).Select(i => new Vec2d(i, i % 3)).ToList(), 1);
        Assert.Equal(300, line.Polyline(0.01).Count);
    }

    [Test]
    public static void FlatNormalsKeepPerVertexChannels()
    {
        // A square of two triangles sharing an edge (4 vertices) splits into 6; UVs, UVs2 and colours follow their
        // corners, and a channel that was incomplete before is dropped rather than left at the old count.
        ShapeMesh Quad()
        {
            var m = new ShapeMesh();
            for (int i = 0; i < 4; i++)
            {
                var p = new Vec3d(i % 2, i / 2, 0);
                m.AddVertex(p, Vec3d.UnitZ);
                m.UVs.Add(new Vec2d(p.X, p.Y)); m.UVs2.Add(new Vec2d(10 + i, 0)); m.Colors.Add(new ColorRgba(i * 0.25f, 0, 0, 1));
            }
            m.AddTriangle(0, 1, 3); m.AddTriangle(0, 3, 2);
            return m;
        }
        var q = Quad();
        q.ComputeFlatNormals();
        Assert.Equal(6, q.Positions.Count);
        Assert.Equal(6, q.Normals.Count); Assert.Equal(6, q.UVs.Count); Assert.Equal(6, q.UVs2.Count); Assert.Equal(6, q.Colors.Count);
        Assert.Empty(q.Validate());
        var original = Quad();
        for (int c = 0; c < 6; c++)
        {
            int v = new[] { 0, 1, 3, 0, 3, 2 }[c];
            Assert.Equal(c, q.Indices[c]);
            Assert.True(q.Positions[c] == original.Positions[v] && q.UVs[c] == original.UVs[v] && q.UVs2[c] == original.UVs2[v] && q.Colors[c].Equals(original.Colors[v]), $"corner {c}");
            Assert.True(q.Normals[c].ApproxEquals(Vec3d.UnitZ, 1e-12));
        }
        var partial = Quad();
        partial.UVs2.RemoveAt(3);
        partial.ComputeFlatNormals();
        Assert.Equal(6, partial.UVs.Count); Assert.Equal(0, partial.UVs2.Count); Assert.Equal(6, partial.Colors.Count);
    }

    [Test]
    public static void ArcThreePoints()
    {
        var a = ArcSeg2d.FromThreePoints(new Vec2d(10, 0), new Vec2d(0, 10), new Vec2d(-10, 0))!;
        Assert.Near(10, a.Radius, 1e-12);
        Assert.True(a.Center.ApproxEquals(Vec2d.Zero));
        Assert.Near(Math.PI, a.Sweep, 1e-12);
        var cw = ArcSeg2d.FromThreePoints(new Vec2d(-10, 0), new Vec2d(0, 10), new Vec2d(10, 0))!;
        Assert.Near(-Math.PI, cw.Sweep, 1e-12);
    }

    [Test]
    public static void PngRoundTrip()
    {
        var w = 37; var h = 19;
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(i * 31 % 251);
        var png = PngCodec.Encode(px, w, h);
        var (dec, dw, dh) = PngCodec.Decode(png);
        Assert.Equal(w, dw); Assert.Equal(h, dh);
        Assert.True(dec.AsSpan().SequenceEqual(px));
    }

    [Test]
    public static void ColorHexRoundTrip()
    {
        var c = ColorRgba.FromHex("#3A7BD5");
        Assert.Equal("#3A7BD5", c.ToHex());
    }

    [Test]
    public static void ShapeMeshTransformMirrorKeepsVolumePositive()
    {
        var m = new ShapeMesh();
        // Tetrahedron, outward CCW.
        var a = m.AddVertex(new Vec3d(0, 0, 0), Vec3d.Zero); var b = m.AddVertex(new Vec3d(1, 0, 0), Vec3d.Zero);
        var c = m.AddVertex(new Vec3d(0, 1, 0), Vec3d.Zero); var d = m.AddVertex(new Vec3d(0, 0, 1), Vec3d.Zero);
        m.AddTriangle(a, c, b); m.AddTriangle(a, b, d); m.AddTriangle(a, d, c); m.AddTriangle(b, c, d);
        Assert.Near(1.0 / 6, m.Volume(), 1e-12);
        var mm = m.Transformed(Mat4d.Mirror(Vec3d.Zero, Vec3d.UnitX));
        Assert.Near(1.0 / 6, mm.Volume(), 1e-12);
        Assert.Empty(mm.Validate());
    }

    [Test]
    public static void RayHitsTriangle()
    {
        var r = new Ray3d(new Vec3d(0.2, 0.2, 5), -Vec3d.UnitZ);
        Assert.True(r.IntersectTriangle(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY, out var t, out _, out _));
        Assert.Near(5, t, 1e-12);
        var d = new Ray3d(Vec3d.Zero, Vec3d.UnitX).DistanceToSegment(new Vec3d(5, 1, -1), new Vec3d(5, 1, 1), out var tr, out var ss);
        Assert.Near(1, d, 1e-12); Assert.Near(5, tr, 1e-12); Assert.Near(0.5, ss, 1e-12);
    }

    [Test]
    public static void AgXIsMonotonicAndRollsOffHighlights()
    {
        float prev = -1;
        foreach (var v in new[] { 0f, 0.01f, 0.05f, 0.18f, 0.5f, 1f, 2f, 4f, 8f, 16f })
        {
            float r = v, g = v, b = v;
            Image.AgX(ref r, ref g, ref b, contrast: false);
            Assert.True(r > prev - 1e-6f, $"AgX not monotonic at {v}: {r} <= {prev}");
            Assert.True(r is >= 0 and <= 1, $"AgX out of range at {v}: {r}");
            Assert.Near(r, g, 1e-3); Assert.Near(r, b, 1e-3); // neutral stays neutral
            prev = r;
        }
        float mr = 0.18f, mg = 0.18f, mb = 0.18f;
        Image.AgX(ref mr, ref mg, ref mb, contrast: false);
        Assert.True(mr is > 0.35f and < 0.6f, $"middle grey maps to {mr}");
        // A saturated over-bright colour desaturates towards white instead of clipping to a hue.
        float sr = 8f, sg = 0.4f, sb = 0.1f;
        Image.AgX(ref sr, ref sg, ref sb, contrast: false);
        Assert.True(sg > 0.3f, $"bright red should bleach: {sr},{sg},{sb}");
    }

    private static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

    private static (double Mean, int Max) Diff(byte[] a, byte[] b)
    {
        double sum = 0; int max = 0, n = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (i % 4 == 3) continue;
            int d = Math.Abs(a[i] - b[i]); sum += d; max = Math.Max(max, d); n++;
        }
        return (sum / n, max);
    }

    [Test]
    public static void JpegDecodesBaselineProgressiveAndGrey()
    {
        foreach (var (name, meanTol) in new[] { ("baseline444", 1.5), ("grey", 1.5), ("baseline420", 2.5), ("progressive", 2.5), ("restart", 2.5) })
        {
            var (rgba, w, h) = JpegCodec.Decode(File.ReadAllBytes(DataFile(name + ".jpg")));
            var (refPx, rw, rh) = PngCodec.Decode(File.ReadAllBytes(DataFile(name + ".ref.png")));
            Assert.Equal(rw, w); Assert.Equal(rh, h);
            var (mean, max) = Diff(rgba, refPx);
            Assert.True(mean < meanTol, $"{name}: mean difference {mean:F2} vs reference decoder (max {max})");
        }
    }

    /// <summary>Offset of the first marker segment of type <paramref name="marker"/> (its 0xFF byte), or -1.</summary>
    private static int JpegSegment(byte[] jpg, int marker)
    {
        for (int p = 2; p + 3 < jpg.Length;)
        {
            if (jpg[p] != 0xFF) return -1;
            if (jpg[p + 1] == marker) return p;
            if (jpg[p + 1] == 0xDA) return -1; // entropy data follows; the tables and frame come before it
            p += 2 + ((jpg[p + 2] << 8) | jpg[p + 3]);
        }
        return -1;
    }

    /// <summary>A copy with the segment at <paramref name="at"/> given a new length field and the bytes after it cut.</summary>
    private static byte[] ShortenSegment(byte[] jpg, int at, int newLen)
    {
        int oldLen = (jpg[at + 2] << 8) | jpg[at + 3];
        var r = new List<byte>(jpg);
        r.RemoveRange(at + 2 + newLen, oldLen - newLen);
        r[at + 2] = (byte)(newLen >> 8); r[at + 3] = (byte)newLen;
        return r.ToArray();
    }

    [Test]
    public static void MalformedJpegThrowsInvalidData()
    {
        var baseline = File.ReadAllBytes(DataFile("baseline420.jpg"));
        var progressive = File.ReadAllBytes(DataFile("progressive.jpg"));
        var restart = File.ReadAllBytes(DataFile("restart.jpg"));
        void Bad(byte[] jpg, string what)
        {
            try { JpegCodec.Decode(jpg); throw new AssertionException($"{what}: decoded"); }
            catch (InvalidDataException) { }
            catch (Exception e) when (e is not AssertionException) { throw new AssertionException($"{what}: {e.GetType().Name} instead of InvalidDataException: {e.Message}"); }
        }
        byte[] With(byte[] src, int at, byte value) { var c = (byte[])src.Clone(); c[at] = value; return c; }

        int sof = JpegSegment(baseline, 0xC0), sos = JpegSegment(baseline, 0xDA);
        Assert.True(sof > 0 && sos > 0, "baseline sample has SOF0 and SOS");
        // Frame header shorter than its component list (3 components need 6 + 9 bytes).
        Bad(ShortenSegment(baseline, sof, 2 + 8), "SOF cut after one component");
        Bad(ShortenSegment(baseline, sof, 2 + 3), "SOF cut inside the size");
        Bad(With(baseline, sof + 4 + 5, 0), "SOF with no components");
        Bad(With(baseline, sof + 4 + 7, 0x51), "sampling factor 5");
        // Scan header: too short, Se past 63, a table id past 3, more components than the frame has.
        Bad(ShortenSegment(baseline, sos, 2 + 4), "SOS cut short");
        Bad(With(baseline, sos + 4 + 2, 0x44), "SOS with DC table 4");
        Bad(With(baseline, sos + 4, 9), "SOS with 9 components");
        int psos = Array.IndexOf(progressive, (byte)0xDA) - 1;
        // The first progressive scan is the DC scan of all components (Ss = Se = 0); find an AC scan and push Se past 63.
        int acScan = -1;
        for (int p = psos; p + 1 < progressive.Length; p++)
            if (progressive[p] == 0xFF && progressive[p + 1] == 0xDA && progressive[p + 4 + 1 + 2 * progressive[p + 4]] > 0) { acScan = p; break; }
        Assert.True(acScan > 0, "progressive sample has an AC scan");
        int ns = progressive[acScan + 4];
        Bad(With(progressive, acScan + 4 + 2 + 2 * ns, 64), "progressive Se = 64");
        Bad(With(progressive, acScan + 4 + 1 + 2 * ns, 200), "progressive Ss = 200 > Se");
        // Restart interval segment without its two bytes.
        int dri = JpegSegment(restart, 0xDD);
        Assert.True(dri > 0, "restart sample has DRI");
        Bad(ShortenSegment(restart, dri, 2), "empty DRI");
        // Quantisation and Huffman tables cut short or impossible.
        int dqt = JpegSegment(baseline, 0xDB), dht = JpegSegment(baseline, 0xC4);
        Bad(ShortenSegment(baseline, dqt, 2 + 30), "DQT cut inside a table");
        Bad(ShortenSegment(baseline, dht, 2 + 20), "DHT cut inside its values");
        Bad(With(baseline, dht + 4 + 1, 5), "DHT with five 1-bit codes");
        // Truncated anywhere in the headers, up to the end of the scan header (cut in the entropy-coded data, the rest
        // of the picture decodes as zeros, as in other decoders).
        int sosEnd = sos + 2 + ((baseline[sos + 2] << 8) | baseline[sos + 3]);
        for (int cut = 3; cut < sosEnd; cut++) Bad(baseline[..cut], $"cut at {cut}");
    }

    [Test]
    public static void JpegCorruptionNeverCrashes()
    {
        // Deterministic mutation fuzzing of the sample files: a decoded image, InvalidDataException or (for a mutated
        // marker that names an unsupported coding) NotSupportedException are the only acceptable outcomes.
        var rng = new Random(20261110);
        var samples = new[] { "baseline444", "grey", "baseline420", "progressive", "restart" }.Select(n => File.ReadAllBytes(DataFile(n + ".jpg"))).ToList();
        int decoded = 0, rejected = 0;
        for (int iter = 0; iter < 4000; iter++)
        {
            var src = samples[rng.Next(samples.Count)];
            var buf = src.ToList();
            int sos = Array.IndexOf(src, (byte)0xDA);
            for (int m = 1 + rng.Next(3); m > 0 && buf.Count > 3; m--)
            {
                // Mostly in the marker segments, where the lengths and table ids are.
                int pos = rng.Next(4) == 0 ? rng.Next(buf.Count) : rng.Next(2, Math.Min(buf.Count, sos + 16));
                switch (rng.Next(5))
                {
                    case 0: buf[pos] ^= (byte)(1 << rng.Next(8)); break;
                    case 1: buf[pos] = (byte)rng.Next(256); break;
                    case 2: buf.RemoveRange(pos, buf.Count - pos); break;
                    case 3: buf.Insert(pos, (byte)rng.Next(256)); break;
                    default: buf.RemoveAt(pos); break;
                }
            }
            var jpg = buf.ToArray();
            // Skip mutations that make a frame of millions of pixels (slow, not malformed).
            bool huge = false;
            for (int p = 0; p + 8 < jpg.Length; p++)
                if (jpg[p] == 0xFF && jpg[p + 1] is 0xC0 or 0xC1 or 0xC2 && (long)((jpg[p + 5] << 8) | jpg[p + 6]) * ((jpg[p + 7] << 8) | jpg[p + 8]) > 1_000_000) huge = true;
            if (huge) continue;
            try { JpegCodec.Decode(jpg); decoded++; }
            catch (InvalidDataException) { rejected++; }
            catch (NotSupportedException) { rejected++; }
            catch (Exception e) { throw new AssertionException($"iteration {iter}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
        }
        Assert.True(decoded > 0 && rejected > 0, $"{decoded} decoded, {rejected} rejected");
    }

    [Test]
    public static void PngDecodesInterlacedSixteenBitAndPalette()
    {
        var (plain, _, _) = PngCodec.Decode(File.ReadAllBytes(DataFile("plain.ref.png")));
        var (inter, _, _) = PngCodec.Decode(File.ReadAllBytes(DataFile("interlaced.png")));
        Assert.True(plain.AsSpan().SequenceEqual(inter), "Adam7 PNG differs from the plain one");
        var (deep, _, _) = PngCodec.Decode(File.ReadAllBytes(DataFile("rgb16.png")));
        Assert.True(plain.AsSpan().SequenceEqual(deep), "16-bit PNG differs from the 8-bit one");
        var (pal, _, _) = PngCodec.Decode(File.ReadAllBytes(DataFile("palette4.png")));
        var (palRef, _, _) = PngCodec.Decode(File.ReadAllBytes(DataFile("palette4.ref.png")));
        Assert.True(palRef.AsSpan().SequenceEqual(pal), "4-bit palette PNG decoded wrong");
    }

    [Test]
    public static void ImageTextureSamplesBilinearWithWrapModes()
    {
        // 2×1: black | white (sRGB). Centre of the image is halfway in linear light.
        var t = new ImageTexture(new byte[] { 0, 0, 0, 255, 255, 255, 255, 255 }, 2, 1, srgb: true) { WrapU = TextureWrap.Clamp };
        Assert.Near(0, t.Sample(0.25f, 0.5f).X, 1e-6);
        Assert.Near(1, t.Sample(0.75f, 0.5f).X, 1e-6);
        Assert.Near(0.5, t.Sample(0.5f, 0.5f).X, 1e-6);
        Assert.Near(0, t.Sample(-3f, 0.5f).X, 1e-6);              // clamp
        var r = t.With(srgb: false, TextureWrap.Repeat, TextureWrap.Repeat);
        Assert.Near(0.5, r.Sample(0f, 0.5f).X, 1e-6);             // repeat blends across the seam
        var srgbMid = new ImageTexture(new byte[] { 128, 128, 128, 255 }, 1, 1, srgb: true).Sample(0.5f, 0.5f).X;
        Assert.Near(ColorRgba.SrgbToLinear(128 / 255f), srgbMid, 1e-6);
    }
}
