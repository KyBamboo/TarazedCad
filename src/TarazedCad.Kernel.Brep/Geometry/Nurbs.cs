using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// The tools for building spline surfaces through curves: any edge curve as a spline over 0 … 1, several such
/// splines brought to one degree and one set of knots, and the surface that passes through them.
/// </summary>
/// <remarks>
/// All of it works on control points with their weights multiplied in (four numbers a point: w·x, w·y, w·z, w),
/// where a weighted spline is an ordinary one in four dimensions and every step below is a plain weighted average
/// of neighbouring control points.
/// </remarks>
internal static class Nurbs
{
    /// <summary>A control point with its weight multiplied in.</summary>
    public readonly record struct Pole(Vec3d Weighted, double W)
    {
        public Pole(Vec3d point) : this(point, 1) { }
        public Vec3d Point => Weighted / W;
        public static Pole Mix(Pole a, double fa, Pole b, double fb) => new(a.Weighted * fa + b.Weighted * fb, a.W * fa + b.W * fb);
    }

    /// <summary>A spline curve over 0 … 1.</summary>
    public sealed record Curve(int Degree, double[] Knots, Pole[] Poles);

    /// <summary>
    /// The piece of a curve from parameter <paramref name="from"/> to <paramref name="to"/> as a spline over 0 … 1
    /// (running backwards along the curve when to is less than from). Lines and splines keep their own rate: the
    /// point at u is the curve's point at from + u·(to − from). A circle or ellipse does not (its exact spline form
    /// turns faster in the middle of each piece than at its ends); <see cref="ArcRate"/> says where each point is.
    /// </summary>
    public static Curve Of(Curve3 curve, double from, double to)
    {
        double t0 = Math.Min(from, to), t1 = Math.Max(from, to);
        Curve made;
        switch (curve)
        {
            case Line3 l:
                made = new Curve(1, new double[] { 0, 0, 1, 1 }, new[] { new Pole(l.At(t0)), new Pole(l.At(t1)) });
                break;
            case Ellipse3 c:
                {
                    // Pieces of equal angle, each three control points: its two ends (weight 1) and the point where
                    // the tangents at the ends meet (weight cos of half the piece's angle).
                    double sweep = t1 - t0;
                    int n = ArcPieces(sweep);
                    double half = sweep / (2 * n), w = Math.Cos(half);
                    var poles = new List<Pole> { new(c.At(t0)) };
                    var knots = new List<double> { 0, 0, 0 };
                    for (int i = 0; i < n; i++)
                    {
                        double mid = t0 + half * (2 * i + 1);
                        poles.Add(new Pole(c.O * w + c.A * Math.Cos(mid) + c.B * Math.Sin(mid), w));
                        poles.Add(new Pole(c.At(i == n - 1 ? t1 : t0 + half * (2 * i + 2))));
                        double k = i == n - 1 ? 1 : (double)(i + 1) / n;
                        knots.Add(k); knots.Add(k);
                    }
                    knots.Add(1);
                    made = new Curve(2, knots.ToArray(), poles.ToArray());
                    break;
                }
            case BSpline3 b:
                {
                    double range = b.Last - b.First;
                    var poles = b.Poles.Select((p, i) => new Pole(p * (b.Weights?[i] ?? 1), b.Weights?[i] ?? 1)).ToArray();
                    if (Math.Abs(t0 - b.First) > 1e-12 * range || Math.Abs(t1 - b.Last) > 1e-12 * range)
                    {
                        // A part of the spline (or more than it): that stretch as a spline of its own.
                        if (Window(b.Degree, b.Knots, poles, t0, t1) is not { } part || part.Poles.Any(q => !(q.W > 1e-9)))
                            throw new KernelException("The Tarazed kernel cannot turn this part of a spline into a surface's edge.");
                        made = new Curve(b.Degree, part.Knots.Select(k => Math.Clamp((k - t0) / (t1 - t0), 0, 1)).ToArray(), part.Poles);
                        break;
                    }
                    made = new Curve(b.Degree, b.Knots.Select(k => Math.Clamp((k - b.First) / range, 0, 1)).ToArray(), poles);
                    break;
                }
            default: throw new KernelException("The Tarazed kernel has no spline form for this kind of curve yet.");
        }
        if (to > from) return made;
        // The other way along: the control points in reverse order, each knot k at 1 − k.
        return new Curve(made.Degree, made.Knots.Reverse().Select(k => 1 - k).ToArray(), made.Poles.Reverse().ToArray());
    }

    /// <summary>Into how many pieces of equal angle an arc of this sweep is cut for its spline form (none wider than a quarter turn).</summary>
    private static int ArcPieces(double sweep) => Math.Max(1, (int)Math.Ceiling(sweep / (Math.PI / 2) - 1e-9));

    /// <summary>
    /// Where along the spline form of an arc (see <see cref="Of"/>) the point lies that is the fraction
    /// <paramref name="u"/> of the way round the arc by angle. Within a piece of half angle α, the point at angle θ
    /// from the piece's start is at s = T / (sin α + T·(1 − cos α)) with T = tan(θ/2).
    /// </summary>
    public static double ArcRate(double sweep, double u)
    {
        sweep = Math.Abs(sweep);
        int n = ArcPieces(sweep);
        double half = sweep / (2 * n), x = Math.Clamp(u, 0, 1) * n;
        int piece = Math.Min((int)Math.Floor(x), n - 1);
        double tan = Math.Tan((x - piece) * half);
        return (piece + tan / (Math.Sin(half) + tan * (1 - Math.Cos(half)))) / n;
    }

    /// <summary>
    /// A curve's piece from <paramref name="from"/> to <paramref name="to"/> as an unweighted spline of degree
    /// five over 0 … 1 that keeps the curve's own rate and stays within <paramref name="tolerance"/> of it.
    /// </summary>
    /// <remarks>
    /// Even pieces, each matching the curve's position, direction and bend at both its ends (two-point Hermite
    /// interpolation: the error falls with the sixth power of the piece's length, so a few dozen pieces follow a
    /// circle to a hundred-millionth of its radius); more pieces until that is near enough. Pieces that agree in
    /// position, direction and bend where they join need only three control points to the joint, not five: the
    /// spline is written with each inner knot three times, and is smooth to the second derivative as a B-spline.
    /// </remarks>
    public static Curve Fitted(Curve3 curve, double from, double to, double tolerance)
    {
        Vec3d At(double u) => curve.At(from + u * (to - from));
        Vec3d Rate(double u) => curve.Deriv(from + u * (to - from)) * (to - from);
        Vec3d Bend(double u) => curve.Deriv2(from + u * (to - from)) * ((to - from) * (to - from));
        foreach (int n in new[] { 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256, 384, 512, 768, 1024 })
        {
            // Each piece as a Bézier curve of degree five: b0 … b5.
            var pieces = new Vec3d[n][];
            double worst = 0, h = 1.0 / n;
            for (int i = 0; i < n; i++)
            {
                double ua = i * h, ub = i == n - 1 ? 1 : (i + 1) * h;
                Vec3d p0 = At(ua), p1 = At(ub), d0 = Rate(ua), d1 = Rate(ub), e0 = Bend(ua), e1 = Bend(ub);
                var b = pieces[i] = new[] { p0, p0 + d0 * (h / 5), p0 + d0 * (2 * h / 5) + e0 * (h * h / 20), p1 - d1 * (2 * h / 5) + e1 * (h * h / 20), p1 - d1 * (h / 5), p1 };
                foreach (double f in new[] { 0.25, 0.5, 0.75 })
                {
                    double g = 1 - f;
                    var q = b[0] * (g * g * g * g * g) + b[1] * (5 * g * g * g * g * f) + b[2] * (10 * g * g * g * f * f) + b[3] * (10 * g * g * f * f * f) + b[4] * (5 * g * f * f * f * f) + b[5] * (f * f * f * f * f);
                    worst = Math.Max(worst, Vec3d.Distance(q, At(ua + f * (ub - ua))));
                }
            }
            if (worst > tolerance && n < 1024) continue;
            // As one B-spline: the first piece's b0 … b3, then at each joint the one control point 2·b4 − b3 of
            // the piece before it followed by b2 and b3 of the piece after, and at the end b4 and b5.
            var poles = new List<Pole> { new(pieces[0][0]), new(pieces[0][1]), new(pieces[0][2]), new(pieces[0][3]) };
            var knots = new List<double> { 0, 0, 0, 0, 0, 0 };
            for (int i = 1; i < n; i++)
            {
                poles.Add(new Pole(pieces[i - 1][4] * 2 - pieces[i - 1][3]));
                poles.Add(new Pole(pieces[i][2])); poles.Add(new Pole(pieces[i][3]));
                for (int k = 0; k < 3; k++) knots.Add(i * h);
            }
            poles.Add(new Pole(pieces[n - 1][4])); poles.Add(new Pole(pieces[n - 1][5]));
            for (int k = 0; k < 6; k++) knots.Add(1);
            return new Curve(5, knots.ToArray(), poles.ToArray());
        }
        throw new InvalidOperationException();
    }

    /// <summary>
    /// The same curve with one more knot at <paramref name="u"/> (Boehm's algorithm): the control points next to
    /// the new knot are replaced by weighted averages of their neighbours.
    /// </summary>
    private static Curve Insert(Curve c, double u)
    {
        int p = c.Degree, n = c.Poles.Length;
        int k = Geo.FindSpan(c.Knots, p, n, u);
        var poles = new Pole[n + 1];
        for (int i = 0; i <= k - p; i++) poles[i] = c.Poles[i];
        for (int i = k - p + 1; i <= k; i++)
        {
            double a = (u - c.Knots[i]) / (c.Knots[i + p] - c.Knots[i]);
            poles[i] = Pole.Mix(c.Poles[i - 1], 1 - a, c.Poles[i], a);
        }
        for (int i = k + 1; i <= n; i++) poles[i] = c.Poles[i - 1];
        var knots = new double[c.Knots.Length + 1];
        Array.Copy(c.Knots, knots, k + 1);
        knots[k + 1] = u;
        Array.Copy(c.Knots, k + 1, knots, k + 2, c.Knots.Length - k - 1);
        return new Curve(p, knots, poles);
    }

    /// <summary>Each knot strictly inside 0 … 1, once, with how many times it is written.</summary>
    private static List<(double K, int M)> Inner(Curve c)
    {
        var list = new List<(double K, int M)>();
        foreach (double k in c.Knots)
        {
            if (!(k > 0 && k < 1)) continue;
            if (list.Count > 0 && list[^1].K == k) list[^1] = (k, list[^1].M + 1);
            else list.Add((k, 1));
        }
        return list;
    }

    /// <summary>
    /// The same curve with its degree raised by one. Cut into its polynomial pieces (every inner knot written
    /// degree times, each piece then a Bézier curve), each piece raised by the Bézier rule (the new control points
    /// are weighted averages of consecutive old ones), and the pieces put together again, each inner knot
    /// written once more than it was.
    /// </summary>
    private static Curve Raised(Curve c)
    {
        int p = c.Degree;
        var written = Inner(c);
        var apart = RaisedApart(c);
        // Put together with each inner knot written once more than it was (which is all a degree more asks
        // for), where that is fewer times than the pieces' own form has it.
        if (written.Any(x => x.M < p) && Joined(apart, written.Select(x => (x.K, Math.Min(x.M + 1, p + 1))).ToList()) is { } joined) return joined;
        return apart;
    }

    /// <summary>
    /// The curve on thinner knots (its own ends, and the inner knots given, each with how often it is written),
    /// if it is a spline on those: found by asking for the spline on them that passes through the curve at each
    /// control point's own place, and looking whether that is the curve everywhere. Null if it is not.
    /// </summary>
    /// <remarks>
    /// A curve raised a degree piece by piece comes out with every inner knot written as often as the new degree,
    /// which says "a corner may be here" at joins that are as smooth as they were. Other programs go by the
    /// knots: they cut a surface in two at such a knot, or (OpenCascade, of an offset surface's basis) refuse it.
    /// </remarks>
    private static Curve? Joined(Curve c, List<(double K, int M)> inner)
    {
        int q = c.Degree;
        var list = new List<double>();
        for (int i = 0; i <= q; i++) list.Add(0);
        foreach (var (k, m) in inner) for (int i = 0; i < m; i++) list.Add(k);
        for (int i = 0; i <= q; i++) list.Add(1);
        var knots = list.ToArray();
        int n = knots.Length - q - 1;
        Pole At(Curve from, double u)
        {
            int span = Geo.FindSpan(from.Knots, from.Degree, from.Poles.Length, u);
            Span<double> basis = stackalloc double[from.Degree + 1], slope = stackalloc double[from.Degree + 1];
            Geo.BasisAndDeriv(from.Knots, from.Degree, span, u, basis, slope);
            Vec3d sum = Vec3d.Zero; double w = 0;
            for (int k = 0; k <= from.Degree; k++) { var pole = from.Poles[span - from.Degree + k]; sum += pole.Weighted * basis[k]; w += pole.W * basis[k]; }
            return new Pole(sum, w);
        }
        // Each row has entries only within the degree of the diagonal, and rows of this kind need no reordering.
        var a = new double[n, n]; var rhs = new Pole[n];
        Span<double> nb = stackalloc double[q + 1], dn = stackalloc double[q + 1];
        for (int i = 0; i < n; i++)
        {
            double u = 0;
            for (int k = 1; k <= q; k++) u += knots[i + k];
            u /= q;
            int span = Geo.FindSpan(knots, q, n, u);
            Geo.BasisAndDeriv(knots, q, span, u, nb, dn);
            for (int k = 0; k <= q; k++) a[i, span - q + k] = nb[k];
            rhs[i] = At(c, u);
        }
        for (int col = 0; col < n; col++)
        {
            if (!(Math.Abs(a[col, col]) > 1e-12)) return null;
            int reach = Math.Min(n - 1, col + q);
            for (int r = col + 1; r <= reach; r++)
            {
                double f = a[r, col] / a[col, col];
                if (f == 0) continue;
                for (int k = col; k <= reach; k++) a[r, k] -= f * a[col, k];
                rhs[r] = new Pole(rhs[r].Weighted - rhs[col].Weighted * f, rhs[r].W - rhs[col].W * f);
            }
        }
        var poles = new Pole[n];
        for (int r = n - 1; r >= 0; r--)
        {
            Vec3d sum = rhs[r].Weighted; double w = rhs[r].W;
            for (int k = r + 1; k <= Math.Min(n - 1, r + q); k++) { sum -= poles[k].Weighted * a[r, k]; w -= poles[k].W * a[r, k]; }
            poles[r] = new Pole(sum / a[r, r], w / a[r, r]);
        }
        // (The ends to the last digit.)
        poles[0] = c.Poles[0]; poles[n - 1] = c.Poles[^1];
        var made = new Curve(q, knots, poles);
        var box = Box3d.Empty;
        foreach (var pole in c.Poles) box.Add(pole.Point);
        double within = 1e-12 * Math.Max(box.Diagonal, 1e-9);
        var cuts = new List<double> { 0 };
        cuts.AddRange(inner.Select(x => x.K));
        cuts.Add(1);
        for (int s = 0; s + 1 < cuts.Count; s++)
            for (int k = 0; k <= 6; k++)
            {
                double u = cuts[s] + (cuts[s + 1] - cuts[s]) * k / 6;
                Pole was = At(c, u), now = At(made, u);
                if (!(now.W > 1e-9) || Vec3d.Distance(was.Point, now.Point) > within || Math.Abs(was.W - now.W) > 1e-12 * Math.Abs(was.W)) return null;
            }
        return made;
    }

    /// <summary>The curve with its degree raised by one, as its pieces: every inner knot written as often as the new degree.</summary>
    private static Curve RaisedApart(Curve c)
    {
        int p = c.Degree;
        foreach (var (k, m) in Inner(c))
            for (int i = m; i < p; i++) c = Insert(c, k);
        var cuts = new List<double> { 0 };
        cuts.AddRange(Inner(c).Select(x => x.K));
        cuts.Add(1);
        int pieces = cuts.Count - 1;
        var poles = new List<Pole>();
        for (int s = 0; s < pieces; s++)
        {
            for (int i = s == 0 ? 0 : 1; i <= p + 1; i++)
            {
                if (i == 0) { poles.Add(c.Poles[s * p]); continue; }
                if (i == p + 1) { poles.Add(c.Poles[s * p + p]); continue; }
                double f = (double)i / (p + 1);
                poles.Add(Pole.Mix(c.Poles[s * p + i - 1], f, c.Poles[s * p + i], 1 - f));
            }
        }
        var knots = new List<double>();
        for (int i = 0; i < cuts.Count; i++)
            for (int m = 0; m < (i == 0 || i == cuts.Count - 1 ? p + 2 : p + 1); m++) knots.Add(cuts[i]);
        return new Curve(p + 1, knots.ToArray(), poles.ToArray());
    }

    /// <summary>
    /// The curves brought to one degree (the highest among them) and one set of knots (every knot any of them has),
    /// without changing any of them as a curve: what a surface through them needs, since its control points form
    /// one net with the same number in every row.
    /// </summary>
    public static List<Curve> Alike(IReadOnlyList<Curve> curves)
    {
        int degree = curves.Max(c => c.Degree);
        var raised = curves.Select(c => { while (c.Degree < degree) c = Raised(c); return c; }).ToList();
        // Every inner knot of any curve, as often as the curve that writes it most often does. Knots that agree
        // to within rounding are one knot (thirds from one curve, thirds from another).
        var all = new List<(double K, int M)>();
        foreach (var c in raised)
            foreach (var (k, m) in Inner(c))
            {
                int at = all.FindIndex(x => Math.Abs(x.K - k) <= 1e-12);
                if (at < 0) all.Add((k, m));
                else if (m > all[at].M) all[at] = (all[at].K, m);
            }
        all.Sort((a, b) => a.K.CompareTo(b.K));
        var result = new List<Curve>();
        foreach (var start in raised)
        {
            var c = start;
            foreach (var (k, m) in all)
            {
                int has = c.Knots.Count(x => Math.Abs(x - k) <= 1e-12);
                for (int i = has; i < m; i++) c = Insert(c, k);
            }
            result.Add(c);
        }
        // The very same numbers in every curve's knots (one curve's thirds, not each its own).
        var knots = new List<double>();
        for (int i = 0; i <= degree; i++) knots.Add(0);
        foreach (var (k, m) in all) for (int i = 0; i < m; i++) knots.Add(k);
        for (int i = 0; i <= degree; i++) knots.Add(1);
        var shared = knots.ToArray();
        return result.Select(c => c.Knots.Length == shared.Length ? new Curve(c.Degree, shared, c.Poles) : throw new KernelException("The Tarazed kernel could not bring these outlines to one form.")).ToList();
    }

    /// <summary>The knots (in v) of a surface of the given degree through sections at the given stations (The NURBS Book, equation 9.8: each inner knot the average of degree consecutive stations).</summary>
    public static double[] KnotsThrough(double[] stations, int degree)
    {
        int n = stations.Length - 1;
        var knots = new List<double>();
        for (int i = 0; i <= degree; i++) knots.Add(0);
        for (int j = 1; j <= n - degree; j++)
        {
            double sum = 0;
            for (int i = j; i < j + degree; i++) sum += stations[i];
            knots.Add(sum / degree);
        }
        for (int i = 0; i <= degree; i++) knots.Add(1);
        return knots.ToArray();
    }

    /// <summary>
    /// The B-spline surface whose control lines along u are given mixtures of curves that are alike (see
    /// <see cref="Alike"/>): line j is Σ blend[j, k]·curve k, control point by control point, and the lines are the
    /// control points of a spline in v with the given knots. (How a loft surface, which is such a mixture of its
    /// curves at every v, is written when its curves are splines.)
    /// </summary>
    public static BSplineSurface Blended(IReadOnlyList<Curve> curves, double[,] blend, double[] vKnots, int vDegree)
    {
        int lines = blend.GetLength(0), m = curves[0].Poles.Length;
        var poles = new Vec3d[m, lines];
        var weights = new double[m, lines];
        for (int i = 0; i < m; i++)
            for (int j = 0; j < lines; j++)
            {
                Vec3d sum = Vec3d.Zero; double w = 0;
                for (int k = 0; k < curves.Count; k++)
                {
                    double b = blend[j, k];
                    if (b == 0) continue;
                    sum += curves[k].Poles[i].Weighted * b; w += curves[k].Poles[i].W * b;
                }
                if (!(w > 1e-9)) throw new KernelException("A loft surface has no spline form here (a weight between its curves comes out as nothing).");
                weights[i, j] = w; poles[i, j] = sum / w;
            }
        return new BSplineSurface(curves[0].Degree, vDegree, curves[0].Knots, vKnots, poles, weights);
    }

    /// <summary>
    /// The same spline reaching further: its first knot moved back to <paramref name="a"/> and its last on to
    /// <paramref name="b"/>, and the control points at each end worked out again so that every polynomial piece
    /// is the one it was. Past its old ends the spline is then what its end pieces were when carried on. Null
    /// for a spline whose ends are not written the usual way (the end knot degree + 1 times).
    /// </summary>
    /// <remarks>
    /// A control point of a spline is its polynomial piece's blossom at the knots that follow it: the piece, as a
    /// function of as many separate arguments as its degree, each of which it is linear in, that gives the piece
    /// itself when all are equal. So the control points for other end knots are the same end pieces' blossoms at
    /// the new knots, and a blossom is worked out as a point of the spline is (de Boor's weighted averages), with
    /// a different argument at each round. Only as many control points as the degree change at either end.
    /// </remarks>
    public static (double[] Knots, Pole[] Poles)? Reclamped(int degree, double[] knots, Pole[] poles, double a, double b) =>
        Window(degree, knots, poles, Math.Min(a, knots[0]), Math.Max(b, knots[^1]));

    /// <summary>
    /// The spline between any two parameters as a spline of its own, from <paramref name="a"/> to
    /// <paramref name="b"/>: a part of it, the whole of it, or more than it (past its ends, its end pieces
    /// carried on). Every polynomial piece is the one it was; the knots are a and b, each degree + 1 times, and
    /// the old knots that lie between them. Null for a spline whose ends are not written the usual way.
    /// </summary>
    /// <remarks>
    /// Each new control point is the blossom, at the new knots that follow it, of the old piece that covers a
    /// stretch the control point bears on (see <see cref="Reclamped"/> for what a blossom is and how it is worked
    /// out).
    /// </remarks>
    public static (double[] Knots, Pole[] Poles)? Window(int degree, double[] knots, Pole[] poles, double a, double b)
    {
        int p = degree, n = poles.Length;
        if (p < 1 || n < p + 1 || !(b > a)) return null;
        for (int i = 1; i <= p; i++)
            if (knots[i] != knots[0] || knots[n + i] != knots[n]) return null;
        var list = new List<double>();
        for (int i = 0; i <= p; i++) list.Add(a);
        for (int i = p + 1; i < n; i++) if (knots[i] > a && knots[i] < b) list.Add(knots[i]);
        for (int i = 0; i <= p; i++) list.Add(b);
        var t = list.ToArray();
        int count = t.Length - p - 1;
        var made = new Pole[count];
        var d = new Pole[p + 1];
        for (int i = 0; i < count; i++)
        {
            // A stretch of the new spline that this control point bears on (one with some length), and the old
            // piece that covers it.
            int m = Math.Max(i, p), last = Math.Min(i + p, count - 1);
            while (m < last && !(t[m + 1] > t[m])) m++;
            int span = Geo.FindSpan(knots, p, n, 0.5 * (t[m] + t[m + 1]));
            for (int k = 0; k <= p; k++) d[k] = poles[span - p + k];
            for (int r = 1; r <= p; r++)
                for (int k = p; k >= r; k--)
                {
                    int at = span - p + k;
                    double alpha = (t[i + r] - knots[at]) / (knots[at + p - r + 1] - knots[at]);
                    d[k] = Pole.Mix(d[k - 1], 1 - alpha, d[k], alpha);
                }
            made[i] = d[p];
        }
        return (t, made);
    }
}
