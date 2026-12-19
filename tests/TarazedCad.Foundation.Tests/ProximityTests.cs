using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// The nearest two points of two things made of points, segments and triangles (ProximitySet), against the plain
/// way of finding them: every piece of the one held against every piece of the other, and each two pieces against
/// a fine scatter of points over both.
/// </summary>
public static class ProximityTests
{
    private static Vec3d Any(Random r, double span) => new((r.NextDouble() - 0.5) * span, (r.NextDouble() - 0.5) * span, (r.NextDouble() - 0.5) * span);

    /// <summary>The least distance between two triangles by scattering points over both: never less than the true one, and near it.</summary>
    private static double Scattered(Vec3d[] a, Vec3d[] b, int n)
    {
        double best = double.MaxValue;
        var pa = new List<Vec3d>(); var pb = new List<Vec3d>();
        for (int i = 0; i <= n; i++)
            for (int j = 0; i + j <= n; j++)
            {
                double u = i / (double)n, v = j / (double)n;
                pa.Add(a[0] + (a[1] - a[0]) * u + (a[2] - a[0]) * v);
                pb.Add(b[0] + (b[1] - b[0]) * u + (b[2] - b[0]) * v);
            }
        foreach (var p in pa) foreach (var q in pb) best = Math.Min(best, Vec3d.Distance(p, q));
        return best;
    }

    [Test]
    public static void TwoSegments()
    {
        // Crossing at right angles one above the other; end to end; parallel and overlapping; one a point.
        var (d, p, q) = ProximitySet.Segments(new Vec3d(-1, 0, 0), new Vec3d(1, 0, 0), new Vec3d(0, -1, 3), new Vec3d(0, 1, 3));
        Assert.Near(3, d, 1e-12); Assert.True(p.ApproxEquals(Vec3d.Zero, 1e-12) && q.ApproxEquals(new Vec3d(0, 0, 3), 1e-12));
        Assert.Near(2, ProximitySet.Segments(new Vec3d(0, 0, 0), new Vec3d(1, 0, 0), new Vec3d(3, 0, 0), new Vec3d(5, 0, 0)).D, 1e-12);
        Assert.Near(1, ProximitySet.Segments(new Vec3d(0, 0, 0), new Vec3d(4, 0, 0), new Vec3d(1, 1, 0), new Vec3d(9, 1, 0)).D, 1e-12);
        Assert.Near(5, ProximitySet.Segments(new Vec3d(0, 0, 0), new Vec3d(0, 0, 0), new Vec3d(3, 4, -1), new Vec3d(3, 4, 1)).D, 1e-12);
        // And any two, against points set along both.
        var r = new Random(7);
        for (int k = 0; k < 200; k++)
        {
            Vec3d a = Any(r, 4), b = Any(r, 4), c = Any(r, 4), e = Any(r, 4);
            double scattered = double.MaxValue;
            for (int i = 0; i <= 200; i++) for (int j = 0; j <= 200; j++) scattered = Math.Min(scattered, Vec3d.Distance(Vec3d.Lerp(a, b, i / 200.0), Vec3d.Lerp(c, e, j / 200.0)));
            var found = ProximitySet.Segments(a, b, c, e);
            Assert.True(found.D <= scattered + 1e-12 && found.D >= scattered - 0.05, $"segments {k}: {found.D} against {scattered}");
            Assert.Near(found.D, Vec3d.Distance(found.P, found.Q), 1e-12);
        }
    }

    [Test]
    public static void TwoTriangles()
    {
        var r = new Random(11);
        int through = 0;
        for (int k = 0; k < 300; k++)
        {
            var a = new[] { Any(r, 3), Any(r, 3), Any(r, 3) };
            var shift = k % 3 == 0 ? Vec3d.Zero : Any(r, 6);
            var b = new[] { Any(r, 3) + shift, Any(r, 3) + shift, Any(r, 3) + shift };
            var one = new ProximitySet(); one.AddTriangle(a[0], a[1], a[2]);
            var two = new ProximitySet(); two.AddTriangle(b[0], b[1], b[2]);
            var found = ProximitySet.Closest(one, two)!.Value;
            double scattered = Scattered(a, b, 40);
            Assert.True(found.Distance <= scattered + 1e-12, $"triangles {k}: found {found.Distance}, points on them as near as {scattered}");
            Assert.True(found.Distance >= scattered - 0.25, $"triangles {k}: found {found.Distance}, points on them no nearer than {scattered}");
            Assert.Near(found.Distance, Vec3d.Distance(found.OnA, found.OnB), 1e-12);
            // The two points are on the two triangles.
            Assert.Near(0, Vec3d.Distance(found.OnA, ProximitySet.OnTriangle(found.OnA, a[0], a[1], a[2])), 1e-9);
            Assert.Near(0, Vec3d.Distance(found.OnB, ProximitySet.OnTriangle(found.OnB, b[0], b[1], b[2])), 1e-9);
            if (found.Distance == 0) through++;
        }
        Assert.True(through > 10, $"some of the triangles pass through each other ({through})");
    }

    /// <summary>Many pieces of all three kinds each side: the sorted way finds what holding every piece against every other finds.</summary>
    [Test]
    public static void ManyPieces()
    {
        var r = new Random(3);
        for (int round = 0; round < 6; round++)
        {
            var away = new Vec3d(round * 3, 0, 0);
            ProximitySet Make(Vec3d at, int n, List<ProximitySet> singles)
            {
                var set = new ProximitySet();
                for (int i = 0; i < n; i++)
                {
                    var one = new ProximitySet();
                    Vec3d p = Any(r, 10) + at, q = p + Any(r, 1), s = p + Any(r, 1);
                    switch (i % 3)
                    {
                        case 0: set.AddPoint(p, i); one.AddPoint(p, i); break;
                        case 1: set.AddSegment(p, q, i); one.AddSegment(p, q, i); break;
                        default: set.AddTriangle(p, q, s, i); one.AddTriangle(p, q, s, i); break;
                    }
                    singles.Add(one);
                }
                return set;
            }
            var la = new List<ProximitySet>(); var lb = new List<ProximitySet>();
            var a = Make(Vec3d.Zero, 400, la); var b = Make(away, 500, lb);
            double plain = double.MaxValue; int ta = -1, tb = -1;
            for (int i = 0; i < la.Count; i++)
                for (int j = 0; j < lb.Count; j++)
                {
                    double d = ProximitySet.Closest(la[i], lb[j])!.Value.Distance;
                    if (d < plain) { plain = d; ta = i; tb = j; }
                }
            var found = ProximitySet.Closest(a, b)!.Value;
            Assert.Near(plain, found.Distance, 1e-12, $"round {round}");
            if (plain > 0) { Assert.Equal(ta, found.TagA); Assert.Equal(tb, found.TagB); }
            // A point against the lot.
            var from = Any(r, 30);
            double nearest = lb.Min(x => { var one = new ProximitySet(); one.AddPoint(from); return ProximitySet.Closest(one, x)!.Value.Distance; });
            Assert.Near(nearest, b.Closest(from)!.Value.Distance, 1e-12);
        }
        Assert.Null(ProximitySet.Closest(new ProximitySet(), new ProximitySet()));
    }
}
