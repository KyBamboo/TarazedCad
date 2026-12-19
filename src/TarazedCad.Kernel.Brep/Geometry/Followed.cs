using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

// Splines that follow a curve there is no formula of the kernel's own for: an outline moved in (the top edge of a
// tapered extrude), an outline wrapped round a cylinder (the edges of an emboss). The curve is given by its points
// and its rate (and how the rate changes, where that is known), and the spline is fitted to it stretch by stretch.

/// <summary>Quintic splines fitted to curves given by their points and rates.</summary>
internal static class Followed
{
    /// <summary>
    /// One smooth stretch of a curve, given by its points and its rate (for fitting a spline to), and by how the
    /// rate changes if that is known; otherwise that is taken from the rate a little to each side.
    /// </summary>
    /// <remarks>
    /// The stretch ends where the curve's bend may change at a stroke (a spline's knot), and there the rate of a
    /// curve made from it (moved in, wrapped) may change at a stroke with it, and how the rate changes certainly
    /// does. Asked right at such an end, a spline answers for the stretch that starts there, which at this stretch's
    /// far end is the next one's. So neither is ever asked for at an end itself, but a hair inside it (a
    /// million-millionth of the stretch: they change by that part of themselves over it at most, far less than
    /// anything here is good to).
    /// </remarks>
    private sealed class Traced : Curve3
    {
        private readonly Func<double, Vec3d> _at, _rate;
        private readonly Func<double, Vec3d>? _bend;
        private readonly double _low, _high;
        public Traced(Func<double, Vec3d> at, Func<double, Vec3d> rate, Func<double, Vec3d>? bend, double low, double high) { _at = at; _rate = rate; _bend = bend; _low = low; _high = high; }
        private double Inside(double t) { double hair = 1e-12 * (_high - _low); return Math.Clamp(t, _low + hair, _high - hair); }
        private Vec3d Rate(double t) => _rate(Inside(t));
        public override Vec3d At(double t) => _at(t);
        public override Vec3d Deriv(double t) => Rate(t);
        // How the rate changes: as given, or from the rate a little to each side (on the one side there is, at an end).
        public override Vec3d Deriv2(double t)
        {
            if (_bend != null) return _bend(Inside(t));
            double h = 1e-5 * (_high - _low);
            if (t - h < _low) return (Rate(t + h) * 4 - Rate(t + 2 * h) - Rate(t) * 3) / (2 * h);
            if (t + h > _high) return (Rate(t) * 3 - Rate(t - h) * 4 + Rate(t - 2 * h)) / (2 * h);
            return (Rate(t + h) - Rate(t - h)) / (2 * h);
        }
        public override Curve3 Transformed(Mat4d m) => throw new NotSupportedException();
        public override List<double> Sample(double a, double b, double defl, double ang) => throw new NotSupportedException();
        public override void Describe(MeshEdge e) => throw new NotSupportedException();
        public override double ParamOf(Vec3d p, double near) => throw new NotSupportedException();
        public override List<double> PlaneRoots(Vec3d n, double d, double a, double b) => throw new NotSupportedException();
    }

    /// <summary>
    /// An unweighted spline of the fifth degree that follows a curve from a to b at the curve's own rate, within the
    /// tolerance. It is fitted stretch by stretch between the places where the curve's bend may change at a stroke
    /// (a spline's knots, the ends of a spline carried on): across such a place no smooth piece follows it.
    /// </summary>
    /// <param name="bend">How the rate changes (the second derivative), if there is a formula for it.</param>
    /// <param name="refusal">What to say when the curve cannot be followed that closely.</param>
    public static BSpline3 Spline(Func<double, Vec3d> at, Func<double, Vec3d> rate, Func<double, Vec3d>? bend, double a, double b, IEnumerable<double> breaks, double tolerance, Func<KernelException> refusal)
    {
        var cuts = new List<double> { a };
        cuts.AddRange(breaks.Where(x => x > a + 1e-9 * (b - a) && x < b - 1e-9 * (b - a)).OrderBy(x => x));
        cuts.Add(b);
        var knots = new List<double>(); var poles = new List<Vec3d>();
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            double lo = cuts[i], hi = cuts[i + 1];
            var piece = Nurbs.Fitted(new Traced(at, rate, bend, lo, hi), lo, hi, tolerance);
            var own = piece.Knots.Select(x => lo + x * (hi - lo)).ToArray();
            var part = new BSpline3(piece.Degree, own, piece.Poles.Select(x => x.Point).ToArray());
            // (Looked at again at 41 places, which are never where two of the spline's pieces join: there it
            // would agree with the curve however badly it followed it in between.)
            for (int j = 0; j < 41; j++)
            {
                double u = lo + (hi - lo) * (j + 0.5) / 41;
                if (Vec3d.Distance(part.At(u), at(u)) > 10 * tolerance) throw refusal();
            }
            // The stretches joined end to end: one curve, with a knot as deep as its degree at each join.
            int d = piece.Degree;
            if (i == 0) { knots.AddRange(own.Take(own.Length - d - 1)); poles.AddRange(part.Poles); }
            else { knots.AddRange(Enumerable.Repeat(lo, d)); knots.AddRange(own.Skip(d + 1).Take(own.Length - 2 * (d + 1))); poles.AddRange(part.Poles.Skip(1)); }
            if (i + 2 == cuts.Count) knots.AddRange(Enumerable.Repeat(hi, d + 1));
        }
        return new BSpline3(5, knots.ToArray(), poles.ToArray());
    }
}
