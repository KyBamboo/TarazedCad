using System.Numerics;
using TarazedCad.Testing;
using TarazedCad.UI.Host;

/// <summary>The 2D painter's polygon fill: convex outlines as a fan, concave ones by ear clipping.</summary>
public static class PolygonFillTests
{
    private static Vector2[] Pts(params float[] xy) => Enumerable.Range(0, xy.Length / 2).Select(i => new Vector2(xy[2 * i], xy[2 * i + 1])).ToArray();

    private static float Area(ReadOnlySpan<Vector2> p)
    {
        float a = 0;
        for (int i = 0; i < p.Length; i++) { var q = p[(i + 1) % p.Length]; a += p[i].X * q.Y - q.X * p[i].Y; }
        return a / 2;
    }

    private static bool Inside(Vector2[] poly, Vector2 q)
    {
        bool c = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
            if ((poly[i].Y > q.Y) != (poly[j].Y > q.Y) && q.X < (poly[j].X - poly[i].X) * (q.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) c = !c;
        return c;
    }

    /// <summary>Triangulates, then checks: n − 2 triangles, none turned over, areas adding up to the polygon's and every
    /// triangle's centre inside the polygon (a fan over a notch would put one outside).</summary>
    private static void CheckFill(Vector2[] p, string what)
    {
        var tris = new int[(p.Length - 2) * 3]; var work = new int[p.Length];
        int k = PolygonFill.Triangulate(p, tris, work);
        Assert.Equal((p.Length - 2) * 3, k, $"{what}: index count");
        float sum = 0;
        for (int t = 0; t < k; t += 3)
        {
            var (a, b, c) = (p[tris[t]], p[tris[t + 1]], p[tris[t + 2]]);
            var ta = ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
            Assert.True(ta >= -1e-4f, $"{what}: triangle {t / 3} turned over ({ta})");
            sum += ta;
            if (ta > 1e-3f) Assert.True(Inside(p, (a + b + c) / 3), $"{what}: triangle {t / 3} ({a}, {b}, {c}) lies outside");
        }
        Assert.Near(Area(p), sum, 1e-3, $"{what}: triangles cover the polygon once");
    }

    [Test]
    public static void ConvexOutlinesKeepTheFan()
    {
        Assert.True(PolygonFill.IsConvex(Pts(0, 0, 10, 0, 10, 10, 0, 10)));
        // Straight corners (points along an edge) are still convex.
        Assert.True(PolygonFill.IsConvex(Pts(0, 0, 5, 0, 10, 0, 10, 10, 5, 10, 0, 10)));
        Assert.True(PolygonFill.IsConvex(Pts(0, 0, 4, 0, 2, 3)));
        Assert.False(PolygonFill.IsConvex(Pts(0, 0, 10, 0, 10, 10, 5, 4, 0, 10)));
    }

    [Test]
    public static void ConcaveOutlinesFillWithoutTheirNotches()
    {
        // A plus sign (as in the flat-pattern icon), an arrow pointer (select icon) and a hand (pan icon), all with a
        // positive shoelace area as the painter passes them.
        var plus = Pts(5, 1.5f, 11, 1.5f, 11, 5, 14.5f, 5, 14.5f, 11, 11, 11, 11, 14.5f, 5, 14.5f, 5, 11, 1.5f, 11, 1.5f, 5, 5, 5);
        var arrow = Pts(3, 1, 3, 13, 6, 10, 8.5f, 15, 10.5f, 14, 8, 9, 12, 9);
        var hand = Pts(4, 14, 3, 7, 5, 6, 6, 9, 6, 3, 8, 2.5f, 8.5f, 8, 9, 2, 11, 2.5f, 11, 8, 12, 4, 13.5f, 4.5f, 13, 11, 11, 14.5f);
        foreach (var (name, poly) in new[] { ("plus", plus), ("arrow", arrow), ("hand", hand) })
        {
            var p = Area(poly) < 0 ? poly.Reverse().ToArray() : poly;
            Assert.False(PolygonFill.IsConvex(p), $"{name} is concave");
            CheckFill(p, name);
        }
        // An L with collinear points along its edges.
        CheckFill(Pts(0, 0, 5, 0, 10, 0, 10, 5, 5, 5, 5, 10, 0, 10, 0, 5), "L with straight corners");
    }

    [Test]
    public static void SelfCrossingOutlinesStillGetTriangles()
    {
        // A bow tie has no ears once the crossing is reached: the rest is filled as a fan, with the full index count.
        var p = Pts(0, 0, 10, 10, 10, 0, 0, 10);
        var tris = new int[6]; var work = new int[4];
        Assert.Equal(6, PolygonFill.Triangulate(p, tris, work));
    }
}
