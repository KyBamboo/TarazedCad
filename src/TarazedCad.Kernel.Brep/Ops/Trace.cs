using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Follows the curve in which two surfaces meet, when one of them is swept by a family of simple curves (the rulings
/// of a cylinder or cone, the tube circles of a ring) each of which meets the other surface in two points or none.
/// </summary>
/// <remarks>
/// <para>
/// Where every curve of the family reaches the other surface, the meeting is two closed curves, one through all the
/// first points and one through all the second, and they run by the family's own parameter s.
/// </para>
/// <para>
/// Where only a stretch of the family reaches it, the meeting is one closed curve per stretch: up along the second
/// points and back along the first. At the two ends of a stretch the family's curve only touches the other surface
/// and the meeting curve turns back, so it cannot run by s. It runs by an angle θ instead, with
/// s = middle + half-width·cos θ: the far end of the stretch at θ = 0, the near end at θ = π, second points for θ
/// below π and first points above. In θ the curve is smooth all the way round.
/// </para>
/// <para>
/// Either way the result is a cubic spline through exact points, refined until it stays on both surfaces to within
/// the tolerance between them.
/// </para>
/// </remarks>
internal static class Trace
{
    /// <param name="roots">For the family's curve at s: its two parameters where it meets the other surface, the
    /// first point's first, both changing smoothly with s; empty when it does not reach it; null when the count is
    /// neither (which this method does not handle).</param>
    /// <param name="at">The point of the family's curve s at its parameter v.</param>
    /// <param name="period">The family comes round to itself after this much of s.</param>
    /// <param name="off">How far a point is from lying on both surfaces.</param>
    /// <param name="whole">What to do when every curve of the family reaches the other surface: trace the two
    /// closed curves (true), or leave that case to the caller (false: null is returned).</param>
    /// <returns>The curves; an empty list when the surfaces do not meet; null when it does not work out.</returns>
    /// <param name="turn">When the family's curves are closed and their parameter is an angle: one turn of it
    /// (the two parameters may then be given a turn apart from where they lie closest together). Else 0.</param>
    /// <param name="pinches">Filled with the points where the meeting crosses itself (see the remarks), if a list is given.</param>
    /// <remarks>
    /// A pinch. Where one curve of the family only touches the other surface while those on both sides of it pass
    /// through, the two points run together there and part again: the meeting crosses itself at that point, like
    /// the middle of a figure eight (a ring cut by a plane that touches the inside of its hole; a cylinder through
    /// another that it also touches). The stretch is then divided there: each side gives a closed curve of its own
    /// that begins and ends at the pinch with a corner. Running by θ as above, such a curve comes to rest at the
    /// pinch (s changes as the square of θ there), which is how a smooth spline can have a corner. The pinch points
    /// are reported, so that whoever uses the curves can end the pieces there.
    /// </remarks>
    /// <param name="looks">How many curves of the family are looked at to find the stretches that reach the other
    /// surface: 720 unless that surface is thin enough to stand between two of them (see Booleans.Looks).</param>
    public static List<Curve3>? Closed(Func<double, double[]?> roots, Func<double, double, Vec3d> at, double period, Func<Vec3d, double> off, double tol, bool whole, double turn = 0,
        List<Vec3d>? pinches = null, int looks = 720)
    {
        int n0 = Math.Max(720, looks);
        var counts = new int[n0];
        double[]? Roots(double s) => roots(s - Math.Floor(s / period) * period);
        // How far apart the two points are on the family's curve at s (on a closed curve, the shorter way); nothing
        // when it does not reach the other surface.
        double Gap(double s)
        {
            if (Roots(s) is not { Length: 2 } r) return double.NaN;
            double apart = r[1] - r[0];
            if (turn > 0) apart -= Math.Round(apart / turn) * turn;
            return Math.Abs(apart);
        }
        // The middle between the two points, as a parameter of the family's curve. (On a closed curve: the middle
        // of the shorter way from one to the other, which is where they run together at the ends of a stretch.)
        double Mid(double s)
        {
            if (Roots(s) is not { Length: 2 } r) return double.NaN;
            double apart = r[1] - r[0];
            if (turn > 0) apart -= Math.Round(apart / turn) * turn;
            return r[0] + 0.5 * apart;
        }
        var gaps = new double[n0];
        for (int i = 0; i < n0; i++)
        {
            var r = roots(period * i / n0);
            if (r == null || r.Length > 2) return null;
            counts[i] = r.Length;
            gaps[i] = r.Length == 2 ? Gap(period * i / n0) : 0;
        }
        // One point only: the family's curve touches the surface there. Alone between samples that pass through,
        // that is a sample fallen on a pinch (looked into below); anything else is not this method's case.
        for (int i = 0; i < n0; i++)
        {
            if (counts[i] != 1) continue;
            if (counts[(i + n0 - 1) % n0] != 2 || counts[(i + 1) % n0] != 2) return null;
            counts[i] = 0;
        }
        var curves = new List<Curve3>();
        if (counts.All(c => c == 0)) return curves;

        // Pinches: where the gap between the two points comes down to nothing and goes up again, with points on
        // both sides. The square of the gap is smooth there (the gap itself has a corner), so its lowest place is
        // found from three values at a time, closer together each round. A sample that happens to fall on the pinch
        // itself may find no points at all (the two are one, and rounding decides); it counts as a gap of nothing.
        double widest = gaps.Max();
        var pinchAt = new List<double>();
        for (int i = 0; i < n0 && widest > 0; i++)
        {
            int before = (i + n0 - 1) % n0, after = (i + 1) % n0;
            if (counts[before] != 2 || counts[after] != 2 || gaps[i] > gaps[before] || gaps[i] > gaps[after] || gaps[i] > 0.05 * widest) continue;
            double Squared(double s) { double g = Gap(s); return double.IsNaN(g) ? 0 : g * g; }
            double s0 = period * i / n0, h = period / n0, lowest = double.MaxValue;
            for (int round = 0; round < 2; round++, h /= 30)
            {
                double lo = Squared(s0 - h), mid = Squared(s0), hi = Squared(s0 + h), bend = lo - 2 * mid + hi;
                if (!(bend > 0)) break;
                double shift = Math.Clamp(-0.5 * h * (hi - lo) / bend, -h, h);
                s0 += shift;
                lowest = mid - 0.125 * (hi - lo) * (hi - lo) / bend;
            }
            // A pinch only if the gap really closes (not a narrow waist) and closes the way a pinch does: in
            // proportion to the distance from it, so that its square is four times as much at twice the distance.
            // (Where a narrow stretch of the family does not reach the surface at all, the points run together at
            // both its ends as a square root does, and the square of the gap only doubles.) Looked at on both sides
            // and at two distances, well clear of the pinch itself, where the points are too close to be found.
            if (lowest > 1e-12 * widest * widest) continue;
            bool closes = true;
            foreach (double side in new[] { -1.0, 1.0 })
                foreach (double far in new[] { 1e-4 * period, 1e-3 * period })
                {
                    double ratio = Squared(s0 + side * 2 * far) / Squared(s0 + side * far);
                    if (!(ratio > 3.6 && ratio < 4.4)) closes = false;
                }
            if (!closes) continue;
            // Placed exactly. The gap, counted as negative on one side of the pinch, passes through nothing there
            // as a smooth curve does (it has its corner only because it is counted positive on both sides). So the
            // pinch is where the curve through four of its values, two either side and well clear of the pinch,
            // comes to nothing; done twice, the second time about the first answer.
            for (int round = 0; round < 2; round++)
            {
                double e = 1e-4 * period;
                var offsets = new[] { -2 * e, -e, e, 2 * e };
                var values = offsets.Select(d => Math.Sign(d) * Gap(s0 + d)).ToArray();
                if (values.Any(double.IsNaN)) break;
                // (The offset at which the value is nothing, from the four offsets as a curve by value.)
                double zero = 0;
                for (int a = 0; a < 4; a++)
                {
                    double weight = 1;
                    for (int c = 0; c < 4; c++) if (c != a) weight *= (0 - values[c]) / (values[a] - values[c]);
                    zero += weight * offsets[a];
                }
                if (double.IsNaN(zero) || Math.Abs(zero) > e) break;
                s0 += zero;
            }
            if (pinchAt.Any(x => Math.Abs(x - s0) < 1e-6 * period || Math.Abs(Math.Abs(x - s0) - period) < 1e-6 * period)) continue;
            pinchAt.Add(s0);
            if (pinches != null)
            {
                // The pinch itself: on the family's curve there, at the middle between the two points, which
                // changes smoothly through it (taken from both sides, a little way off, twice).
                double d = 1e-3 * period / MathX.TwoPi;
                double once = 0.5 * (Mid(s0 - d) + Mid(s0 + d)), twice = 0.5 * (Mid(s0 - 2 * d) + Mid(s0 + 2 * d));
                pinches.Add(at(s0, (4 * once - twice) / 3));
            }
            // The sample on the pinch counts as reaching the surface, whatever rounding made of it.
            counts[i] = 2;
        }
        pinchAt.Sort();
        // The two points on the family's curve at s. Right next to a pinch they lie too close together to be found
        // well (the roots of a number that is all rounding there); they are then worked out from a little further
        // off on the same side: the middle between them carried on in a straight line, and the gap between them
        // shrunk in proportion to the distance from the pinch.
        double[]? Pair(double s)
        {
            double guard = 1e-5 * period;
            foreach (double x in pinchAt)
            {
                double away = s - x;
                away -= Math.Round(away / period) * period;
                if (Math.Abs(away) >= guard) continue;
                double side = away >= 0 ? 1 : -1, s1 = x + side * 2 * guard, s2 = x + side * 4 * guard;
                if (Roots(s1) is not { Length: 2 } r1) return Roots(s);
                double middle = Mid(s1) + (Mid(s2) - Mid(s1)) * (x + away - s1) / (s2 - s1), apart = r1[1] - r1[0];
                if (turn > 0) apart -= Math.Round(apart / turn) * turn;
                double half = 0.5 * apart * Math.Abs(away) / (2 * guard);
                return new[] { middle - half, middle + half };
            }
            return Roots(s);
        }

        if (counts.All(c => c == 2) && pinchAt.Count == 0)
        {
            if (!whole) return null;
            for (int which = 0; which < 2; which++)
            {
                int w = which;
                Vec3d Point(double s) => Roots(s) is { Length: 2 } r ? at(s, r[w]) : new Vec3d(double.NaN, double.NaN, double.NaN);
                if (Fit(Point, period, off, tol) is not { } curve) return null;
                curves.Add(curve);
            }
            return curves;
        }
        if (counts.All(c => c == 2) && pinchAt.Count == 1)
        {
            // Every curve of the family reaches the surface and one of them only touches it: the first points all
            // the way round from the pinch back to it are one closed curve with its corner there, the second points
            // another. Each runs by an angle τ that comes to rest at the pinch: s = pinch + period·sin²(τ/4).
            if (!whole) return null;
            double pinch = pinchAt[0], step = 1e-5 * period;
            for (int which = 0; which < 2; which++)
            {
                int w = which;
                Vec3d Point(double tau)
                {
                    double part = Math.Sin(tau / 4); part *= part;
                    if (part < 1e-18 || part > 1 - 1e-18) return at(pinch, 2 * Mid(pinch + step) - Mid(pinch + 2 * step));
                    double s = pinch + period * part;
                    return Pair(s) is { Length: 2 } r ? at(s, r[w]) : new Vec3d(double.NaN, double.NaN, double.NaN);
                }
                if (Fit(Point, MathX.TwoPi, off, tol) is not { } curve) return null;
                curves.Add(curve);
            }
            return curves;
        }

        bool Reaches(double s) => Roots(s) is { Length: 2 };
        // The parameter between two samples where the two points appear or vanish.
        double Edge(double inside, double outside)
        {
            for (int it = 0; it < 80; it++)
            {
                double mid = 0.5 * (inside + outside);
                if (Reaches(mid)) inside = mid; else outside = mid;
            }
            return inside;
        }
        // The stretches: from where the points appear (or from a pinch) to where they vanish (or to the next pinch).
        var stretches = new List<(double From, double To)>();
        if (counts.All(c => c == 2))
            for (int k = 0; k < pinchAt.Count; k++) stretches.Add((pinchAt[k], k + 1 < pinchAt.Count ? pinchAt[k + 1] : pinchAt[0] + period));
        else
            for (int i = 0; i < n0; i++)
            {
                // A run of samples that reach the surface starts where the sample before does not.
                if (counts[i] != 2 || counts[(i + n0 - 1) % n0] != 0) continue;
                int j = i;
                while (counts[(j + 1) % n0] == 2) j++;
                double from = Edge(period * i / n0, period * (i - 1) / n0), to = Edge(period * j / n0, period * (j + 1) / n0);
                // Divided at the pinches that lie in it.
                var inside = new List<double>();
                foreach (double x in pinchAt)
                    foreach (double turned in new[] { x, x + period, x - period })
                        if (turned > from && turned < to) inside.Add(turned);
                inside.Sort();
                double last = from;
                foreach (double x in inside) { stretches.Add((last, x)); last = x; }
                stretches.Add((last, to));
            }
        foreach (var (sa, sb) in stretches)
        {
            double middle = 0.5 * (sa + sb), half = 0.5 * (sb - sa);
            // A stretch too short to follow: the two surfaces touch at a point there, or one dips into the other
            // by less than the tolerance between them. No curve comes of it.
            if (half < 1e-5 * period) continue;
            Vec3d Point(double theta)
            {
                theta -= Math.Floor(theta / MathX.TwoPi) * MathX.TwoPi;
                // At the very ends of the stretch the two points have run together and are found badly (as the
                // root of a number that should be exactly nothing): the point there is carried on from the middle
                // between the two points a little way inside.
                if (theta < 1e-9 || Math.Abs(theta - Math.PI) < 1e-9 || theta > MathX.TwoPi - 1e-9)
                {
                    double end = Math.Abs(theta - Math.PI) < 1e-9 ? sa : sb, step = (end == sa ? 1 : -1) * 1e-5 * half;
                    return at(end, 2 * Mid(end + step) - Mid(end + 2 * step));
                }
                double s = middle + half * Math.Cos(theta);
                return Pair(s) is { Length: 2 } r ? at(s, theta < Math.PI ? r[1] : r[0]) : new Vec3d(double.NaN, double.NaN, double.NaN);
            }
            if (Fit(Point, MathX.TwoPi, off, tol) is not { } curve) return null;
            curves.Add(curve);
        }
        return curves;
    }

    /// <summary>
    /// A closed cubic spline through the points of a smooth closed curve given by its parameter (from 0 to
    /// <paramref name="round"/>), with the curve's own directions at those points, in as many pieces as it takes to
    /// stay within the tolerance of both surfaces between them. Null if 1024 pieces are not enough.
    /// </summary>
    private static BSpline3? Fit(Func<double, Vec3d> point, double round, Func<Vec3d, double> off, double tol)
    {
        if (Closely(point, round, off, tol) is { } close) return close;
        // Not followed that closely: then to what the caller has asked curves to be kept to this time, if that
        // is less than the tolerance and can be had (Booleans.FitWithin: a result much smaller than what it is
        // made of, being made again). Where it cannot be had, the curve's own points are not known that well,
        // and it is kept to the tolerance as before.
        double closer = Math.Min(tol, Booleans.FitWithin);
        // The direction by the parameter: from the two points a little before and after.
        double small = 1e-5 * round;
        Vec3d Direction(double t) => (point(t + small) - point(t - small)) / (2 * small);
        foreach (double within in closer < tol ? new[] { closer, tol } : new[] { tol })
            for (int n = 64; n <= 1024; n *= 2)
            {
                var knots = new List<double> { 0, 0, 0, 0 }; var poles = new List<Vec3d>();
                Vec3d first = point(0), firstDir = Direction(0), p0 = first, d0 = firstDir;
                poles.Add(p0);
                double h = round / n;
                for (int k = 1; k <= n; k++)
                {
                    double tb = k == n ? round : h * k;
                    var (p1, d1) = k == n ? (first, firstDir) : (point(tb), Direction(tb));
                    poles.Add(p0 + d0 * (h / 3)); poles.Add(p1 - d1 * (h / 3)); poles.Add(p1);
                    for (int m = 0; m < (k == n ? 4 : 3); m++) knots.Add(tb);
                    p0 = p1; d0 = d1;
                }
                if (poles.Any(x => double.IsNaN(x.X))) return null;
                var spline = new BSpline3(3, knots.ToArray(), poles.ToArray());
                bool ok = true;
                // (Looked at in the middle of each piece too: that is where such a piece is furthest out.)
                for (int k = 0; k < 4 * n && ok; k++) if (k % 4 != 0) ok = off(spline.At(h * k / 4)) <= within;
                if (ok) return spline;
            }
        return null;
    }

    /// <summary>
    /// The same closed curve followed a thousand times more closely, by a spline of the fifth degree that takes the
    /// curve's bend at each joint as well as its direction: within a millionth of a millionth of a metre or so,
    /// whatever the size of the bodies. Null when the curve cannot be followed that closely (its points are not
    /// known that well everywhere: next to a place where two of them run together they are carried on from a
    /// little further off); the cubic fit to the bodies' tolerance is then made as before.
    /// </summary>
    /// <remarks>
    /// Why it matters: the tolerance two bodies are combined to goes by their size, and so does the tolerance a
    /// body is checked to afterwards. What is common to a large ring and a large block can be a small body, and an
    /// edge of it that was followed to the large bodies' tolerance was not good enough for the small one. (Found
    /// with a ring of 40 mm and a block: their common part, 5 mm across, had an edge 0.0000007 mm off the ring,
    /// allowed 0.000006 where it was made and 0.0000005 where it was checked.)
    /// </remarks>
    private static BSpline3? Closely(Func<double, Vec3d> point, double round, Func<Vec3d, double> off, double tol)
    {
        // Every point is asked for more than once (by the pieces either side of it, by the slopes of its
        // neighbours, and again when there are twice as many pieces): each is worked out once.
        var points = new Dictionary<double, Vec3d>();
        Vec3d At(double t) { if (!points.TryGetValue(t, out var p)) points[t] = p = point(t); return p; }
        // The direction and the bend by the parameter at t: those of the curve of the fourth degree through five
        // of the curve's points, two either side of t. (The curves fitted here are smooth through their ends as
        // well: they come round to themselves, or run back along themselves from a place where they rest.)
        double step = 3e-4 * round;
        var slopes = new Dictionary<double, (Vec3d Rate, Vec3d Bend)>();
        (Vec3d Rate, Vec3d Bend) Slopes(double t)
        {
            if (slopes.TryGetValue(t, out var have)) return have;
            Vec3d a = point(t - 2 * step), b = point(t - step), c = At(t), d = point(t + step), e = point(t + 2 * step);
            return slopes[t] = ((a - e + (d - b) * 8) / (12 * step), ((b + d) * 16 - a - e - c * 30) / (12 * step * step));
        }
        // (Two millionths of a micrometre. The curve's own points are good to about one: they come from angles
        // whose cosines are known, which near a quarter turn loses half the digits.)
        const double Close = 2e-9;
        double before = double.MaxValue;
        for (int n = 64; n <= 256; n *= 2)
        {
            // Each piece as a Bézier curve of degree five that has the curve's point, direction and bend at both
            // its ends (as in Nurbs.Fitted), and how far it is from the curve at three places between.
            var pieces = new Vec3d[n][];
            double worst = 0, h = round / n;
            for (int i = 0; i < n; i++)
            {
                double ta = i * h, tb = i == n - 1 ? round : (i + 1) * h;
                Vec3d p0 = At(ta), p1 = i == n - 1 ? At(0) : At(tb);
                var (d0, e0) = Slopes(ta); var (d1, e1) = Slopes(tb);
                var b = pieces[i] = new[] { p0, p0 + d0 * (h / 5), p0 + d0 * (2 * h / 5) + e0 * (h * h / 20), p1 - d1 * (2 * h / 5) + e1 * (h * h / 20), p1 - d1 * (h / 5), p1 };
                foreach (double f in new[] { 0.25, 0.5, 0.75 })
                {
                    double g = 1 - f;
                    var q = b[0] * (g * g * g * g * g) + b[1] * (5 * g * g * g * g * f) + b[2] * (10 * g * g * g * f * f) + b[3] * (10 * g * g * f * f * f) + b[4] * (5 * g * f * f * f * f) + b[5] * (f * f * f * f * f);
                    worst = Math.Max(worst, Vec3d.Distance(q, At(ta + f * (tb - ta))));
                }
            }
            if (double.IsNaN(worst)) return null;
            if (worst > Close)
            {
                // Twice the pieces should bring it sixty-four times closer. Where they hardly bring it closer at
                // all, the curve's points are not known as well as that, and more pieces will not help.
                if (worst > 0.25 * before) return null;
                before = worst;
                continue;
            }
            // As one spline: pieces that agree in point, direction and bend where they join need three control
            // points to the joint, and each inner knot three times.
            var poles = new List<Vec3d> { pieces[0][0], pieces[0][1], pieces[0][2], pieces[0][3] };
            var knots = new List<double> { 0, 0, 0, 0, 0, 0 };
            for (int i = 1; i < n; i++)
            {
                poles.Add(pieces[i - 1][4] * 2 - pieces[i - 1][3]); poles.Add(pieces[i][2]); poles.Add(pieces[i][3]);
                for (int k = 0; k < 3; k++) knots.Add(i * h);
            }
            poles.Add(pieces[n - 1][4]); poles.Add(pieces[n - 1][5]);
            for (int k = 0; k < 6; k++) knots.Add(round);
            var spline = new BSpline3(5, knots.ToArray(), poles.ToArray());
            for (int k = 0; k < 4 * n; k++) if (!(off(spline.At(h * (k + 0.5) / 4)) <= tol)) return null;
            return spline;
        }
        return null;
    }
}
