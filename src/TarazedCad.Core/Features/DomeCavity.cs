using System.Globalization;
using System.Text;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>
/// The cavity of a hollow oval dome for an exact (B-rep) kernel: a solid whose top is one smooth face on the inner wall
/// surface and whose bottom is the flat disc on the base plane. Cutting it out of the solid dome leaves a wall of
/// constant thickness with one smooth inner face, where a loft would leave ring edges.
/// </summary>
/// <remarks>
/// <para>
/// Why it is built here: the inner wall of an oval dome is the offset of an ellipsoid, p − t·n(p), which no kernel has as
/// a ready-made surface. OpenCascade's shell and offset refuse the ellipsoid (it is a scaled sphere, whose B-spline is
/// only C0 at its knots) and its smooth loft crashed on these sections. So the inner face is fitted here as a bicubic
/// B-spline surface and handed to the kernel as a ready B-rep, in OpenCascade's BRep text format (the format of
/// <see cref="Kernel.IGeometryKernel.Deserialize"/>).
/// </para>
/// <para>
/// The surface: u is the longitude (0 … 2π around the axis) and v the latitude (0 at the base … π/2 at the top), the
/// parametric angles of the ellipsoid. It passes exactly through a grid of points of the true offset surface and has the
/// true slope along v at the base (vertical, so the wall meets the base square) and at the top (level, so the top is
/// smooth, not a cone point). It is C2 everywhere, also across the seam at u = 0 (the fit is periodic in u). The grid
/// is refined until the surface is within <see cref="Tolerance"/> of the true offset halfway between grid points.
/// </para>
/// <para>
/// The solid's layout is that of a solid of revolution as OpenCascade writes it: the B-spline face bounded by its base
/// edge (v = 0), its seam (u = 0, used twice) and a degenerate edge at the top (v = π/2, where all the surface's top row
/// of control points is the one top point), and the planar base face bounded by the base edge.
/// </para>
/// </remarks>
public static class DomeCavity
{
    /// <summary>How far (mm) the inner face may stray from the true offset surface: 0.1 µm.</summary>
    public const double Tolerance = 1e-4;

    /// <summary>A fitted inner surface: control points [u, v], and the full knot vectors (end knots repeated 4 times).</summary>
    public sealed record Surface(Vec3d[,] Poles, double[] U, double[] V, double Error);

    /// <summary>
    /// Fits the inner wall of the dome with semi-axes a, b (base) and c (height) and wall t, or null when even the finest
    /// grid (512 × 256 cells) misses the tolerance (a wall close to the curvature limit).
    /// </summary>
    public static Surface? Fit(double a, double b, double c, double t)
    {
        int nu = 32, nv = 16;
        while (true)
        {
            var s = FitGrid(a, b, c, t, nu, nv);
            // The worst miss halfway between grid points, separately along u and along v, decides which way to refine.
            double eu = 0, ev = 0;
            for (int i = 0; i < nu; i++)
                for (int j = 0; j <= nv; j++)
                {
                    // u is the longitude, v the latitude; Offset takes the latitude first.
                    double lon = MathX.TwoPi * (i + 0.5) / nu, lat = Math.PI / 2 * j / nv;
                    eu = Math.Max(eu, (Eval(s, lon, lat) - DomeGeometry.Offset(a, b, c, t, lat, lon)).Length);
                    if (j < nv)
                    {
                        double lon2 = MathX.TwoPi * i / nu, lat2 = Math.PI / 2 * (j + 0.5) / nv;
                        ev = Math.Max(ev, (Eval(s, lon2, lat2) - DomeGeometry.Offset(a, b, c, t, lat2, lon2)).Length);
                        // The middle of the cell counts against both directions.
                        double em = (Eval(s, lon, lat2) - DomeGeometry.Offset(a, b, c, t, lat2, lon)).Length;
                        eu = Math.Max(eu, em); ev = Math.Max(ev, em);
                    }
                }
            if (eu <= Tolerance && ev <= Tolerance) return s with { Error = Math.Max(eu, ev) };
            if (eu > Tolerance) nu *= 2;
            if (ev > Tolerance) nv *= 2;
            if (nu > 512 || nv > 256) return null;
        }
    }

    /// <summary>The surface through the grid of nu longitudes × (nv + 1) latitudes of the true offset surface.</summary>
    internal static Surface FitGrid(double a, double b, double c, double t, int nu, int nv)
    {
        double hu = MathX.TwoPi / nu, hv = Math.PI / 2 / nv;
        // Step 1, along v for each longitude: a clamped cubic through the nv + 1 points with the true end slopes.
        // The slopes are taken by central differences (the offset surface continues smoothly past both ends) and the
        // parts that are zero in theory are set to zero: at the base the wall is vertical, at the top level.
        var cols = new Vec3d[nu][];
        for (int i = 0; i < nu; i++)
        {
            double th = hu * i;
            var q = new Vec3d[nv + 1];
            for (int j = 0; j <= nv; j++) q[j] = DomeGeometry.Offset(a, b, c, t, hv * j, th);
            q[0] = new Vec3d(q[0].X, q[0].Y, 0);                    // exactly on the base plane
            q[nv] = new Vec3d(0, 0, c - t);                          // exactly the top point
            const double d = 1e-5;
            var d0 = (DomeGeometry.Offset(a, b, c, t, d, th) - DomeGeometry.Offset(a, b, c, t, -d, th)) / (2 * d);
            var d1 = (DomeGeometry.Offset(a, b, c, t, Math.PI / 2 + d, th) - DomeGeometry.Offset(a, b, c, t, Math.PI / 2 - d, th)) / (2 * d);
            cols[i] = ClampedThrough(q, new Vec3d(0, 0, d0.Z), new Vec3d(d1.X, d1.Y, 0), hv);
        }
        // Step 2, along u for each row of those control points: the periodic cubic through them, written as a clamped
        // B-spline over one period. Interpolating the rows again keeps the grid points on the surface (the product of
        // two interpolations), the top row stays the one top point and the base row stays on the base plane.
        int mv = nv + 3, mu = nu + 3;
        var poles = new Vec3d[mu, mv];
        for (int j = 0; j < mv; j++)
        {
            var row = new Vec3d[nu];
            for (int i = 0; i < nu; i++) row[i] = cols[i][j];
            var e = PeriodicThrough(row);
            for (int i = 0; i < mu; i++) poles[i, j] = e[i];
            poles[mu - 1, j] = poles[0, j]; // the seam: the same control points at both ends, bit for bit
        }
        // The top row is the top point itself, bit for bit (the edge there is degenerate).
        for (int i = 0; i < mu; i++) poles[i, mv - 1] = new Vec3d(0, 0, c - t);
        return new Surface(poles, Knots(nu, hu), Knots(nv, hv), double.NaN);
    }

    /// <summary>Clamped uniform cubic knot vector over n spans of width h: 0 four times, h … (n − 1)h, nh four times.</summary>
    public static double[] Knots(int n, double h)
    {
        var k = new double[n + 7];
        for (int i = 0; i < k.Length; i++) k[i] = h * Math.Clamp(i - 3, 0, n);
        k[^4] = k[^3] = k[^2] = k[^1] = h * n; // n·h exactly, not rounded differently from the sum of steps
        return k;
    }

    /// <summary>
    /// Control points of the clamped cubic B-spline (knots <see cref="Knots"/>) through q[0..n] at parameters 0, h, …, nh
    /// with slope d0 at the start and d1 at the end: n + 3 points. The end conditions fix the first two and last two
    /// control points (a clamped cubic leaves its end point along (P1 − P0)·3/h); the n − 1 inner points give a
    /// tridiagonal system, solved by the Thomas algorithm.
    /// </summary>
    public static Vec3d[] ClampedThrough(Vec3d[] q, Vec3d d0, Vec3d d1, double h)
    {
        int n = q.Length - 1;
        var p = new Vec3d[n + 3];
        p[0] = q[0]; p[1] = q[0] + d0 * (h / 3);
        p[n + 2] = q[n]; p[n + 1] = q[n] - d1 * (h / 3);
        if (n == 1) return p;
        var knots = Knots(n, h);
        // Row r (for q[r], r = 1 … n − 1) touches control points r, r + 1, r + 2; the outermost ones are known.
        int m = n - 1;
        var lo = new double[m]; var di = new double[m]; var up = new double[m]; var rhs = new Vec3d[m];
        var nb = new double[4];
        for (int r = 1; r <= n - 1; r++)
        {
            Basis(knots, r + 3, h * r, nb); // span of u = rh is [rh, (r+1)h): knot index r + 3
            // nb[0..3] are the weights of control points r … r + 3; at a knot the last one is zero.
            int k = r - 1;
            rhs[k] = q[r];
            double wl = nb[0], wd = nb[1], wu = nb[2];
            if (r == 1) rhs[k] -= p[1] * wl; else lo[k] = wl;
            di[k] = wd;
            if (r == n - 1) rhs[k] -= p[n + 1] * wu; else up[k] = wu;
        }
        // Thomas algorithm (the system is diagonally dominant: 2/3 or more on the diagonal against 1/6 on each side).
        for (int k = 1; k < m; k++)
        {
            double f = lo[k] / di[k - 1];
            di[k] -= f * up[k - 1];
            rhs[k] -= rhs[k - 1] * f;
        }
        p[m + 1] = rhs[m - 1] / di[m - 1];
        for (int k = m - 2; k >= 0; k--) p[k + 2] = (rhs[k] - p[k + 3] * up[k]) / di[k];
        return p;
    }

    /// <summary>
    /// The closed C2 cubic through q[0..n−1] at parameters 0, h, …, (n − 1)h with period nh, as n + 3 control points of a
    /// clamped B-spline over one period (knots <see cref="Knots"/>). The periodic control points d solve
    /// (d[i−1] + 4 d[i] + d[i+1]) / 6 = q[i]; making the curve start and end at parameter 0 (inserting that knot until it
    /// is clamped) gives (d[−1] + 4 d[0] + d[1]) / 6, (2 d[0] + d[1]) / 3, d[1] … d[n−1], (d[n−1] + 2 d[0]) / 3 and the
    /// first point again.
    /// </summary>
    public static Vec3d[] PeriodicThrough(Vec3d[] q)
    {
        int n = q.Length;
        var d = (Vec3d[])q.Clone();
        // Gauss–Seidel: each sweep at least halves the error (4 on the diagonal against 1 + 1), so 80 sweeps reach
        // rounding.
        for (int it = 0; it < 80; it++)
            for (int i = 0; i < n; i++) d[i] = (q[i] * 6 - d[(i + n - 1) % n] - d[(i + 1) % n]) / 4;
        var e = new Vec3d[n + 3];
        e[0] = (d[n - 1] + d[0] * 4 + d[1]) / 6;
        e[1] = (d[0] * 2 + d[1]) / 3;
        for (int i = 1; i < n; i++) e[i + 1] = d[i];
        e[n + 1] = (d[n - 1] + d[0] * 2) / 3;
        e[n + 2] = e[0];
        return e;
    }

    /// <summary>The four nonzero cubic B-spline basis values at u in the span starting at knots[span] (Cox–de Boor).</summary>
    internal static void Basis(double[] knots, int span, double u, double[] n)
    {
        Span<double> left = stackalloc double[4], right = stackalloc double[4];
        n[0] = 1;
        for (int j = 1; j <= 3; j++)
        {
            left[j] = u - knots[span + 1 - j];
            right[j] = knots[span + j] - u;
            double saved = 0;
            for (int r = 0; r < j; r++)
            {
                double tmp = n[r] / (right[r + 1] + left[j - r]);
                n[r] = saved + right[r + 1] * tmp;
                saved = left[j - r] * tmp;
            }
            n[j] = saved;
        }
    }

    /// <summary>Index of the knot span holding u (the last span for the end of the range).</summary>
    internal static int Span(double[] knots, double u)
    {
        int last = knots.Length - 5; // the last span starts at knots[count of control points − 1]
        if (u >= knots[last + 1]) return last;
        if (u <= knots[3]) return 3;
        // Binary search for knots[s] <= u < knots[s + 1].
        int lo = 3, hi = last + 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (u < knots[mid]) hi = mid; else lo = mid;
        }
        return lo;
    }

    /// <summary>Point of the fitted surface at (u, v).</summary>
    public static Vec3d Eval(Surface s, double u, double v)
    {
        var nu = new double[4]; var nv = new double[4];
        int su = Span(s.U, u), sv = Span(s.V, v);
        Basis(s.U, su, u, nu); Basis(s.V, sv, v, nv);
        var p = Vec3d.Zero;
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++) p += s.Poles[su - 3 + i, sv - 3 + j] * (nu[i] * nv[j]);
        return p;
    }

    // ------------------------------------------------------------------ BRep text

    /// <summary>
    /// The cavity solid in OpenCascade's BRep text format (version 3, as the kernel itself writes it). Shapes are listed
    /// leaves first and referred to by their number counted from the end of the list (the solid is 1).
    /// </summary>
    public static string Brep(Surface s)
    {
        int mu = s.Poles.GetLength(0), mv = s.Poles.GetLength(1);
        double umax = s.U[^1], vmax = s.V[^1];
        var row0 = Enumerable.Range(0, mu).Select(i => s.Poles[i, 0]).ToArray();   // the base edge
        var col0 = Enumerable.Range(0, mv).Select(j => s.Poles[0, j]).ToArray();   // the seam
        var top = s.Poles[0, mv - 1];
        var w = new StringBuilder();
        void L(string line) => w.Append(line).Append('\n');
        L("");
        L("CASCADE Topology V3, (c) Open Cascade");
        L("Locations 0");
        // 2D curves: 1 the base edge on the base plane, 2 the base edge on the B-spline (v = 0), 3 the top (v = vmax),
        // 4 and 5 the seam at u = umax and u = 0.
        L("Curve2ds 5");
        // The base plane's axes are X' = −X, Y' = Y (left-handed, so its normal points down, out of the cavity); a point
        // (x, y, 0) is (−x, y) on it.
        L($"7 0 0  3 {mu} {KnotCount(s.U)}  " + string.Join("  ", row0.Select(p => $"{N(-p.X)} {N(p.Y)}")) + " ");
        L(" " + KnotLine(s.U));
        L("1 0 0 1 0 ");
        L($"1 0 {N(vmax)} 1 0 ");
        L($"1 {N(umax)} 0 0 1 ");
        L("1 0 0 0 1 ");
        // 3D curves: 1 the base edge, 2 the seam (the first row and the first column of control points: the surface is
        // clamped at both).
        L("Curves 2");
        L($"7 0 0  3 {mu} {KnotCount(s.U)}  " + string.Join("  ", row0.Select(P)) + " ");
        L(" " + KnotLine(s.U));
        L($"7 0 0  3 {mv} {KnotCount(s.V)}  " + string.Join("  ", col0.Select(P)) + " ");
        L(" " + KnotLine(s.V));
        L("Polygon3D 0");
        L("PolygonOnTriangulations 0");
        // Surfaces: 1 the base plane, 2 the inner wall (bicubic, not rational, not periodic).
        L("Surfaces 2");
        L("1 0 0 0 0 0 1 -1 -0 0 -0 1 0 ");
        L($"9 0 0 0 0 3 3 {mu} {mv} {KnotCount(s.U)} {KnotCount(s.V)} ");
        for (int i = 0; i < mu; i++)
            L(string.Join("  ", Enumerable.Range(0, mv).Select(j => P(s.Poles[i, j]))) + " ");
        L("");
        foreach (var (k, m) in Distinct(s.U)) L($"{N(k)} {m}");
        L("");
        foreach (var (k, m) in Distinct(s.V)) L($"{N(k)} {m}");
        L("Triangulations 0");
        L("");
        L("TShapes 11");
        // 11: the vertex where the base edge and the seam meet.
        Vertex(row0[0]);
        // 10: the base edge (closed): 3D curve 1; on the plane 2D curve 1; on the wall 2D curve 2.
        L("Ed");
        L($" 1e-07 1 1 0");
        L($"1  1 0 0 {N(umax)}");
        L($"2  1 1 0 0 {N(umax)}");
        L($"2  2 2 0 0 {N(umax)}");
        L("0");
        L(""); L("0101000"); L("+11 0 -11 0 *");
        // 9, 8: the base face's wire and the base face (plane, surface 1).
        L("Wi"); L(""); L("0101100"); L("-10 0 *");
        L("Fa"); L("0  1e-07 1 0"); L(""); L("0101000"); L("+9 0 *");
        // 7: the top point.
        Vertex(top);
        // 6: the degenerate edge at the top (2D curve 3 on the wall).
        L("Ed");
        L(" 1e-07 1 1 1");
        L($"2  3 2 0 0 {N(umax)}");
        L("0");
        L(""); L("0101000"); L("+7 0 -7 0 *");
        // 5: the seam: 3D curve 2, 2D curves 4 (u = umax) and 5 (u = 0) on the wall, C2 across it.
        L("Ed");
        L(" 1e-07 1 1 0");
        L($"1  2 0 0 {N(vmax)}");
        L($"3  4 5C2 2 0 0 {N(vmax)}");
        L("0");
        L(""); L("0101000"); L("+11 0 -7 0 *");
        // 4, 3: the wall's wire (base edge, top, seam both ways) and the wall face (surface 2).
        L("Wi"); L(""); L("0101100"); L("+10 0 -6 0 -5 0 +5 0 *");
        L("Fa"); L("0  1e-07 2 0"); L(""); L("0101000"); L("+4 0 *");
        // 2, 1: the shell and the solid.
        L("Sh"); L(""); L("0101100"); L("+8 0 +3 0 *");
        L("So"); L(""); L("1100000"); L("+2 0 *");
        L("");
        L("+1 0");
        return w.ToString();

        void Vertex(Vec3d p)
        {
            L("Ve"); L("1e-07"); L(P(p)); L("0 0"); L(""); L("0101101"); L("*");
        }
    }

    private static string N(double v) => (v + 0.0).ToString("R", CultureInfo.InvariantCulture);
    private static string P(Vec3d p) => $"{N(p.X)} {N(p.Y)} {N(p.Z)}";

    /// <summary>Distinct knots with their multiplicities.</summary>
    private static List<(double Knot, int Mult)> Distinct(double[] k)
    {
        var r = new List<(double, int)>();
        foreach (var x in k)
            if (r.Count > 0 && r[^1].Item1 == x) r[^1] = (x, r[^1].Item2 + 1);
            else r.Add((x, 1));
        return r;
    }

    private static int KnotCount(double[] k) => Distinct(k).Count;

    /// <summary>Knots and multiplicities on one line, as a B-spline curve record has them.</summary>
    private static string KnotLine(double[] k) => string.Join(" ", Distinct(k).Select(km => $"{N(km.Knot)} {km.Mult}"));
}
