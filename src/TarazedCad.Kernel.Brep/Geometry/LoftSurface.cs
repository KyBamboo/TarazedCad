using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// The surface through a row of curves (the sections of a loft): S(u, v) = Σ Lₖ(v)·Cₖ(u). Along u it follows the
/// curves, each from its own start to its own end as u goes from 0 to 1 at the curve's own even rate; along v it
/// passes from curve to curve, and at curve k's station (its value of v) the surface is that curve exactly.
/// </summary>
/// <remarks>
/// <para>
/// With two curves the blend is the straight line from each point of the first to the matching point of the second
/// (a ruled surface): L₀ = 1 − v, L₁ = v. With more, each Lₖ is the smooth spline in v that is 1 at station k and 0
/// at every other station, so the surface bends smoothly from section to section.
/// </para>
/// <para>
/// The curves are kept as they are (true lines, circles, ellipses, splines), so the surface's edges along the
/// sections are exact, and "matching points" means what it says: the same fraction of the way along each curve by
/// its own parameter (by angle, round an arc). Like every surface here it is closed under any affine map: mapping
/// the curves maps the surface.
/// </para>
/// <para>
/// Exchange formats have no such surface; <see cref="ToSpline"/> gives its B-spline form for them.
/// </para>
/// </remarks>
public sealed class LoftSurface : FreeSurface
{
    public IReadOnlyList<Curve3> Curves { get; }
    /// <summary>Each curve's parameter where u = 0 and where u = 1 (To below From: the surface runs backwards along that curve).</summary>
    public double[] From { get; }
    public double[] To { get; }
    /// <summary>The value of v at which the surface is each curve: 0 for the first, 1 for the last, increasing.</summary>
    public double[] Stations { get; }
    /// <summary>Degree of the blend in v: 1 between two curves, up to 3 through more.</summary>
    public int VDegree { get; }
    public override bool UClosed { get; }
    /// <summary>
    /// How the surface is carried from curve to curve where there are many of them. False: one spline through all
    /// of them, as smooth as a cubic spline can be (its second derivative unbroken), each stretch of it shaped a
    /// little by every curve. True: between each two curves a cubic that leaves each at the slope a quartic through
    /// the five nearest curves has there, so each stretch is shaped by six curves only and the surface is quick to
    /// work out however many there are (its second derivative jumps a little at each curve). A loft is made the
    /// first way; a round through hundreds of a rolling ball's arcs the second.
    /// </summary>
    public bool Local { get; }
    /// <summary>
    /// (The local kind only.) The curves at which the surface's bend along v changes at a stroke, by number: where
    /// the path the curves were taken along goes from curved to straight, or passes a knot of a spline. The slope at
    /// a curve is worked out from the curves round about, and across such a place those say nothing true about it:
    /// so it is worked out from curves on one side of the place only (at the place itself, from the side that has
    /// more of them). Without this the surface is right there only with its curves crowded together a thousand
    /// times closer than elsewhere.
    /// </summary>
    public IReadOnlyList<int> Kinks { get; }

    private readonly double[] _knots;
    /// <summary>For each control line, the first and last curve it is made of.</summary>
    private readonly int[] _first, _last;
    /// <summary>
    /// How the spline in v is made up: its control line j is Σ _blend[j, k]·Cₖ. (The inverse of the table of the
    /// spline's basis functions at the stations: with it the spline passes through curve k at station k.)
    /// </summary>
    private readonly double[,] _blend;

    public LoftSurface(IReadOnlyList<Curve3> curves, double[] from, double[] to, double[] stations, int vDegree, bool local = false, IReadOnlyList<int>? kinks = null)
    {
        int count = curves.Count;
        if (count < 2 || from.Length != count || to.Length != count || stations.Length != count) throw new ArgumentException("Loft surface: one range and one station for each of two or more curves.");
        if (vDegree < 1 || vDegree > count - 1) throw new ArgumentException("Loft surface: the degree must be at least 1 and less than the number of curves.");
        if (local && (vDegree != 3 || count < 5)) throw new ArgumentException("Loft surface: the local kind is cubic and needs five curves or more.");
        Curves = curves; From = from; To = to; Stations = stations; VDegree = vDegree; Local = local;
        Kinks = local && kinks != null ? kinks.Where(k => k > 0 && k < count - 1).Distinct().OrderBy(k => k).ToArray() : Array.Empty<int>();
        if (local)
        {
            // The slope at each curve: that of the quartic through the five nearest curves' stations (the sum of
            // the curves times the slopes there of the five polynomials that are 1 at one station and 0 at the
            // other four). Not across a kink: the five are then the nearest on the curve's own side of it, or as
            // many as there are on that side (two at least, and a polynomial of as high a degree as they allow).
            int n = count - 1;
            var slope = new double[count, count];
            for (int k = 0; k < count; k++)
            {
                // The stretch between kinks the curve is in (a kink itself: the longer of the two it is between).
                int low = 0, high = n;
                foreach (int kink in Kinks)
                {
                    if (kink < k) low = kink;
                    else if (kink > k) { high = kink; break; }
                }
                if (Kinks.Contains(k))
                {
                    if (k - low >= high - k) high = k; else low = k;
                }
                int points = Math.Min(5, high - low + 1), lo = Math.Clamp(k - 2, low, high - points + 1);
                for (int m = lo; m < lo + points; m++)
                {
                    double w;
                    if (m == k) { w = 0; for (int i = lo; i < lo + points; i++) if (i != k) w += 1 / (stations[k] - stations[i]); }
                    else
                    {
                        double over = 1, under = 1;
                        for (int i = lo; i < lo + points; i++)
                        {
                            if (i != m && i != k) over *= stations[k] - stations[i];
                            if (i != m) under *= stations[m] - stations[i];
                        }
                        w = over / under;
                    }
                    slope[k, m] = w;
                }
            }
            // As a cubic spline with every inner knot written twice: its control lines are each curve stepped a
            // third of the way to the next and to the last one along its slope, with the first and last curves
            // themselves at the ends.
            var knots = new List<double> { 0, 0, 0, 0 };
            for (int k = 1; k < n; k++) { knots.Add(stations[k]); knots.Add(stations[k]); }
            knots.AddRange(new double[] { 1, 1, 1, 1 });
            _knots = knots.ToArray();
            _blend = new double[2 * n + 2, count];
            _blend[0, 0] = 1; _blend[2 * n + 1, n] = 1;
            for (int k = 0; k <= n; k++)
            {
                if (k > 0)
                {
                    double h = (stations[k] - stations[k - 1]) / 3;
                    for (int m = 0; m < count; m++) _blend[2 * k, m] = (m == k ? 1 : 0) - h * slope[k, m];
                }
                if (k < n)
                {
                    double h = (stations[k + 1] - stations[k]) / 3;
                    for (int m = 0; m < count; m++) _blend[2 * k + 1, m] = (m == k ? 1 : 0) + h * slope[k, m];
                }
            }
        }
        else
        {
            _knots = Nurbs.KnotsThrough(stations, vDegree);
            // The basis functions at the stations, and that table's inverse (Gauss–Jordan; a handful of rows).
            var table = new double[count, 2 * count];
            Span<double> nb = stackalloc double[vDegree + 1], dn = stackalloc double[vDegree + 1];
            for (int k = 0; k < count; k++)
            {
                int span = Geo.FindSpan(_knots, vDegree, count, stations[k]);
                Geo.BasisAndDeriv(_knots, vDegree, span, stations[k], nb, dn);
                for (int i = 0; i <= vDegree; i++) table[k, span - vDegree + i] = nb[i];
                table[k, count + k] = 1;
            }
            for (int col = 0; col < count; col++)
            {
                int pivot = col;
                for (int r = col + 1; r < count; r++) if (Math.Abs(table[r, col]) > Math.Abs(table[pivot, col])) pivot = r;
                if (Math.Abs(table[pivot, col]) < 1e-14) throw new KernelException("Loft: the sections cannot be joined by one smooth surface.");
                for (int c = 0; c < 2 * count; c++) (table[col, c], table[pivot, c]) = (table[pivot, c], table[col, c]);
                double d = table[col, col];
                for (int c = 0; c < 2 * count; c++) table[col, c] /= d;
                for (int r = 0; r < count; r++)
                {
                    if (r == col || table[r, col] == 0) continue;
                    double f = table[r, col];
                    for (int c = 0; c < 2 * count; c++) table[r, c] -= f * table[col, c];
                }
            }
            // (Through many curves, each control line is made mostly of the few curves near it: the shares of the
            // others fall off by a factor of nearly four from each curve to the next, and below a
            // million-million-millionth they are left out.)
            _blend = new double[count, count];
            for (int j = 0; j < count; j++)
                for (int k = 0; k < count; k++) _blend[j, k] = Math.Abs(table[j, count + k]) < 1e-18 ? 0 : table[j, count + k];
            // Between two curves the blend is 1 − v and v, to the last digit.
            if (count == 2) { _blend[0, 0] = 1; _blend[0, 1] = 0; _blend[1, 0] = 0; _blend[1, 1] = 1; }
        }
        int lines = _blend.GetLength(0);
        _first = new int[lines]; _last = new int[lines];
        for (int j = 0; j < lines; j++)
        {
            _first[j] = count; _last[j] = -1;
            for (int k = 0; k < count; k++) if (_blend[j, k] != 0) { _first[j] = Math.Min(_first[j], k); _last[j] = k; }
        }

        double size = 0;
        for (int k = 0; k < count; k++) size = Math.Max(size, Vec3d.Distance(curves[k].At(from[k]), curves[k].At(0.5 * (from[k] + to[k]))) + Vec3d.Distance(curves[0].At(from[0]), curves[k].At(from[k])));
        bool closed = true;
        for (int k = 0; k < count && closed; k++) closed = Vec3d.Distance(curves[k].At(from[k]), curves[k].At(to[k])) <= 1e-10 * Math.Max(size, 1e-12);
        UClosed = closed;
    }

    public override double UFirst => 0;
    public override double ULast => 1;
    public override double VFirst => 0;
    public override double VLast => 1;

    /// <summary>
    /// How much of each curve the surface is made of at v: the blend functions Lₖ(v) with first and second
    /// derivatives, and the first and last curve that have any share there.
    /// </summary>
    private void Blend(double v, bool second, Span<double> l, Span<double> dl, Span<double> ddl, out int first, out int last)
    {
        int q = VDegree;
        int span = Geo.FindSpan(_knots, q, _blend.GetLength(0), v);
        Span<double> n = stackalloc double[q + 1], d1 = stackalloc double[q + 1], d2 = stackalloc double[q + 1];
        if (second) Geo.BasisAndTwoDerivs(_knots, q, span, v, n, d1, d2);
        else { Geo.BasisAndDeriv(_knots, q, span, v, n, d1); d2.Clear(); }
        first = int.MaxValue; last = -1;
        for (int i = 0; i <= q; i++) { first = Math.Min(first, _first[span - q + i]); last = Math.Max(last, _last[span - q + i]); }
        for (int k = first; k <= last; k++) l[k] = dl[k] = ddl[k] = 0;
        for (int i = 0; i <= q; i++)
        {
            int j = span - q + i;
            for (int k = _first[j]; k <= _last[j]; k++)
            {
                double b = _blend[j, k];
                if (b == 0) continue;
                l[k] += n[i] * b; dl[k] += d1[i] * b; ddl[k] += d2[i] * b;
            }
        }
    }

    public override void Eval(double u, double v, bool second, out Vec3d p, out Vec3d su, out Vec3d sv, out Vec3d suu, out Vec3d suv, out Vec3d svv)
    {
        u = WrapU(u);
        int count = Curves.Count;
        Span<double> l = stackalloc double[count], dl = stackalloc double[count], ddl = stackalloc double[count];
        Blend(v, second, l, dl, ddl, out int first, out int last);
        p = su = sv = suu = suv = svv = Vec3d.Zero;
        for (int k = first; k <= last; k++)
        {
            if (l[k] == 0 && dl[k] == 0 && ddl[k] == 0) continue;
            // The curve at its own parameter for this u; its derivatives by u are those by its parameter times
            // the rate at which the parameter runs.
            double rate = To[k] - From[k], t = From[k] + u * rate;
            Curves[k].Eval(t, out var c, out var c1);
            c1 *= rate;
            p += c * l[k]; su += c1 * l[k]; sv += c * dl[k];
            if (!second) continue;
            suu += Curves[k].Deriv2(t) * (rate * rate * l[k]); suv += c1 * dl[k]; svv += c * ddl[k];
        }
    }

    public override Surface Transformed(Mat4d m) => new LoftSurface(Curves.Select(c => c.Transformed(m)).ToList(), From, To, Stations, VDegree, Local, Kinks);

    /// <summary>The surface's line at one value of u, a curve in v from the first section to the last: straight between two sections, a spline through more.</summary>
    public Curve3 LineAlongV(double u)
    {
        int count = Curves.Count;
        var at = new Vec3d[count];
        for (int k = 0; k < count; k++) at[k] = Curves[k].At(From[k] + u * (To[k] - From[k]));
        if (count == 2) return new Line3(at[0], at[1] - at[0]);
        var poles = new Vec3d[_blend.GetLength(0)];
        for (int j = 0; j < poles.Length; j++)
            for (int k = _first[j]; k <= _last[j]; k++) poles[j] += at[k] * _blend[j, k];
        // (It starts and ends at the first and last curves' points, to the last digit.)
        poles[0] = at[0]; poles[^1] = at[^1];
        return new BSpline3(VDegree, _knots, poles);
    }

    public override void Describe(MeshFace f, bool sense) { f.Kind = SurfaceKind.BSpline; }

    protected override (double[] U, double[] V) NetSteps()
    {
        // Along u: a step to every 22° of the widest arc, four to every span of the busiest spline, at least four.
        int nu = 4;
        for (int k = 0; k < Curves.Count; k++)
            nu = Math.Max(nu, Curves[k] switch
            {
                Ellipse3 => (int)Math.Ceiling(Math.Abs(To[k] - From[k]) / (Math.PI / 8)),
                BSpline3 b => 4 * Math.Max(1, b.Breaks(b.First, b.Last).Count() + 1),
                _ => 4,
            });
        nu = Math.Min(nu, 64);
        int nv = Math.Min(64, VDegree == 1 ? 2 : 4 * (Curves.Count - 1));
        return (Enumerable.Range(0, nu + 1).Select(i => (double)i / nu).ToArray(), Enumerable.Range(0, nv + 1).Select(j => (double)j / nv).ToArray());
    }

    // ---- integration ----

    /// <summary>Lines and unweighted splines are polynomials (one panel to the piece); arcs get a panel to every 45°, weighted splines four to the span.</summary>
    public override double UPanel => _uPanel ??= PanelAlongU();
    private double? _uPanel;
    /// <summary>
    /// Whether every section is a straight line: the surface is then straight along u all the way, as a flat-sided
    /// profile's side is however it is twisted, and what is added up along u there is a polynomial of low degree
    /// (but for the area's share, the root of one).
    /// </summary>
    public bool StraightAlongU => _straight ??= Curves.All(c => c is Line3);
    private bool? _straight;
    private double PanelAlongU()
    {
        {
            double panel = double.PositiveInfinity;
            for (int k = 0; k < Curves.Count; k++)
            {
                double rate = Math.Abs(To[k] - From[k]);
                if (Curves[k] is Ellipse3) panel = Math.Min(panel, Math.PI / 4 / rate);
                else if (Curves[k] is BSpline3 { Weights: not null } b)
                {
                    double last = b.First;
                    foreach (double knot in b.Breaks(b.First, b.Last).Append(b.Last)) { panel = Math.Min(panel, (knot - last) / rate / 4); last = knot; }
                }
            }
            return panel;
        }
    }

    /// <summary>
    /// Where a straight line meets a surface of straight lines between two curves (its parameters on the line), and
    /// null for any other loft. Not a formula, but a search along one parameter where the general one has two.
    /// </summary>
    /// <remarks>
    /// The surface is made of rulings, one for each u, from the first curve's point to the second's. A line meets a
    /// ruling when the two lie in one plane and cross within the ruling: so the u of every meeting is a zero of
    /// (P − A(u)) · (D × (B(u) − A(u))), a function of u alone that costs two curve points to work out. (Asking
    /// instead how far each point of the line is from the surface costs a search of the whole surface for each.)
    /// A line that lies along a ruling, or only touches the surface, is not reported.
    /// </remarks>
    public List<double>? RulingRoots(Line3 line)
    {
        if (VDegree != 1 || Curves.Count != 2) return null;
        Vec3d A(double u) => Curves[0].At(From[0] + u * (To[0] - From[0]));
        Vec3d B(double u) => Curves[1].At(From[1] + u * (To[1] - From[1]));
        double InOnePlane(double u) { var a = A(u); return Vec3d.Dot(line.P - a, Vec3d.Cross(line.D, B(u) - a)); }
        // Steps fine enough to tell two meetings apart: eight between knots, and never fewer than 48 in all.
        var marks = new List<double> { 0 }; marks.AddRange(UBreaks(0, 1)); marks.Add(1);
        int each = Math.Max(8, (int)Math.Ceiling(48.0 / (marks.Count - 1)));
        var steps = new List<double> { 0 };
        for (int i = 0; i + 1 < marks.Count; i++)
            for (int k = 1; k <= each; k++) steps.Add(k == each ? marks[i + 1] : marks[i] + (marks[i + 1] - marks[i]) * k / each);
        var found = new List<double>();
        foreach (double u in Geo.Roots(steps, InOnePlane))
        {
            // Where on the line and on the ruling: P + t·D = A + v·W, solved in the plane the two lie in.
            Vec3d a = A(u), w = B(u) - a, to = a - line.P;
            double dd = Vec3d.Dot(line.D, line.D), dw = Vec3d.Dot(line.D, w), ww = Vec3d.Dot(w, w), det = dw * dw - dd * ww;
            if (Math.Abs(det) <= 1e-12 * dd * ww) continue;
            double td = Vec3d.Dot(to, line.D), tw = Vec3d.Dot(to, w);
            double t = (dw * tw - ww * td) / det, v = (dd * tw - dw * td) / det;
            if (v < -1e-9 || v > 1 + 1e-9) continue;
            if (Vec3d.Distance(line.P + line.D * t, a + w * v) > 1e-9 * (1 + w.Length + Math.Abs(t) * Math.Sqrt(dd))) continue;
            found.Add(t);
        }
        found.Sort();
        return found;
    }

    public override IEnumerable<double> UBreaks(double a, double b)
    {
        // The knots of every spline among the curves, each at the u where the surface reaches it (and again a
        // whole turn on, where the surface is closed and the stretch asked for runs past its seam).
        var found = new SortedSet<double>();
        for (int k = 0; k < Curves.Count; k++)
        {
            if (Curves[k] is not BSpline3 spline) continue;
            double rate = To[k] - From[k];
            foreach (double knot in spline.Breaks(spline.First, spline.Last))
            {
                double u = (knot - From[k]) / rate;
                if (!UClosed) { if (u > a + 1e-12 && u < b - 1e-12) found.Add(u); continue; }
                for (double turn = Math.Floor(a - u); u + turn < b; turn++)
                    if (u + turn > a + 1e-12 && u + turn < b - 1e-12) found.Add(u + turn);
            }
        }
        return found;
    }

    public override IEnumerable<double> VBreaks(double a, double b)
    {
        double last = double.NaN;
        for (int i = VDegree; i <= _blend.GetLength(0); i++)
        {
            double k = _knots[i];
            if (k > a + 1e-12 && k < b - 1e-12 && k != last) { last = k; yield return k; }
        }
    }

    // ---- as a B-spline surface ----

    /// <summary>
    /// The surface as a B-spline surface, for the exchange formats. v is the same on both; so is u, unless
    /// <paramref name="exactArcs"/> is asked for and <paramref name="arcSweep"/> comes back other than 0.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lines and unweighted splines are B-splines already, at their own rate: exact, same u. Any other curve has no
    /// B-spline form at its own even rate (a circle's exact form is a weighted spline that turns faster in the
    /// middle of each piece than at its ends): it is replaced by a spline that follows it, at its rate, to within
    /// <paramref name="tolerance"/>. The surface then has the same (u, v) as this one everywhere, to that tolerance.
    /// </para>
    /// <para>
    /// With <paramref name="exactArcs"/>: where the curves are all arcs of one sweep, their exact weighted forms
    /// (which all run at the same uneven rate) are used instead. The surface is then exact, and the point at u here
    /// is at <see cref="Nurbs.ArcRate"/>(arcSweep, u) there. Neither exchange format is given that form, exact
    /// as it is: OpenCascade's volume and area integrals come out wrong by up to a percent on it (measured: 0.8 %
    /// on a cone between two circles off centre, 1.3 % on a vase through three), where on the smooth unweighted
    /// form they are right to a part in a hundred million. So a body handed to OpenCascade gets the first form,
    /// and so does a STEP file, which is as likely as not to be read by a program built on OpenCascade.
    /// </para>
    /// </remarks>
    public BSplineSurface ToSpline(double tolerance, bool exactArcs, out double arcSweep)
    {
        int count = Curves.Count;
        arcSweep = 0;
        bool Polynomial(Curve3 c) => c is Line3 || c is BSpline3 { Weights: null };
        List<Nurbs.Curve> rows;
        if (exactArcs && Curves.All(c => c is Ellipse3) && Enumerable.Range(0, count).All(k => Math.Abs(Math.Abs(To[k] - From[k]) - Math.Abs(To[0] - From[0])) <= 1e-12))
        {
            arcSweep = Math.Abs(To[0] - From[0]);
            rows = Enumerable.Range(0, count).Select(k => Nurbs.Of(Curves[k], From[k], To[k])).ToList();
        }
        else
            rows = Enumerable.Range(0, count).Select(k => Polynomial(Curves[k]) ? Nurbs.Of(Curves[k], From[k], To[k]) : Nurbs.Fitted(Curves[k], From[k], To[k], tolerance)).ToList();
        return Nurbs.Blended(Nurbs.Alike(rows), _blend, _knots, VDegree);
    }

    /// <summary>
    /// The B-spline form (arcs followed, as <see cref="ToSpline(double, bool, out double)"/> gives it without
    /// exact arcs) reaching from u0 to u1 and from v0 to v1 where that is past this surface's own 0 … 1: the same
    /// (u, v), and beyond the loft's last lines what this surface itself gives there. Null where there is no such
    /// form: past the ends of a loft that closes in u.
    /// </summary>
    /// <remarks>
    /// Past its ends this surface is its curves carried on by their own formulas (a circle round its circle, a
    /// line along its line, a spline as its end pieces) and the blend between them carried on as the polynomial
    /// its end pieces are. The plain spline form is not that: an arc's spline follows the arc only between the
    /// arc's ends. So the form is made again over the longer stretch, each curve asked as far as u reaches; along
    /// v the form is the blend itself, and is carried on exactly (<see cref="BSplineSurface.Extended"/>).
    /// </remarks>
    public BSplineSurface? ToSpline(double tolerance, double u0, double u1, double v0, double v1)
    {
        u0 = Math.Min(u0, 0); u1 = Math.Max(u1, 1); v0 = Math.Min(v0, 0); v1 = Math.Max(v1, 1);
        BSplineSurface made;
        if (u0 == 0 && u1 == 1) made = ToSpline(tolerance, false, out _);
        else
        {
            if (UClosed) return null;
            var rows = new List<Nurbs.Curve>();
            for (int k = 0; k < Curves.Count; k++)
            {
                double rate = To[k] - From[k], from = From[k] + u0 * rate, to = From[k] + u1 * rate;
                switch (Curves[k])
                {
                    case Line3 line: rows.Add(Nurbs.Of(line, from, to)); break;
                    case BSpline3 { Weights: null } spline: rows.Add(Nurbs.Of(spline, from, to)); break;
                    default: rows.Add(Nurbs.Fitted(Curves[k], from, to, tolerance)); break;
                }
            }
            var net = Nurbs.Blended(Nurbs.Alike(rows), _blend, _knots, VDegree);
            // (Its u ran from 0 to 1 over the longer stretch: the knots are put back to this surface's own u.)
            double a = u0, b = u1;
            made = new BSplineSurface(net.UDegree, net.VDegree, net.UKnots.Select(x => x == 0 ? a : x == 1 ? b : a + x * (b - a)).ToArray(), net.VKnots, net.Poles, net.Weights);
        }
        return made.Extended(made.UFirst, made.ULast, v0, v1);
    }
}
