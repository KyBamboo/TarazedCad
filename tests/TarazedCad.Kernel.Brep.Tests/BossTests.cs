using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Every edge rounded of a body that is one thing joined onto another (the blend survey's "with" bodies: a frustum
/// with an oval post through its side, a drilled block with a pin in its hole). Where the joined-on part's own rim
/// comes to the body, one outside edge (the rim) and two inside edges (the curves the part's side and its top
/// make with the body) meet at a corner, all picked. Until v147 declined in the words of a run-out; since then
/// made by the two goes (BrepKernel.RoundABoss): the rim's round whole, then the inside round along the one curve,
/// round the arc the rim's round leaves on the body, and on along the other.
///
/// What is made is held against <see cref="ByTheRule"/>, which has nothing of the kernel in it.
/// </summary>
public static class BossTests
{
    // ------------------------------------------------------------------------------------------------------
    // The rule, summed without the kernel.
    //
    // The body is two simple things joined, A and T, each with rims of its own (outside edges). Rounding every
    // edge with a ball of radius r:
    //   1. Each thing's own rims are rounded whole: the thing becomes what a ball rolled about inside it reaches,
    //      which is everything within r of its core (the thing drawn in by r all over). Call the two A' and T'.
    //      What that takes off the body is the part of each thing's rim wedges that is not inside the other thing.
    //   2. Then a ball is rolled about outside A' and T' together: wherever it cannot get, between the two, is
    //      filled in. The ball's centre keeps 2r from both cores along a closed path (the spine) round each place
    //      where the two meet; what is filled in is, in each plane square to the spine, the piece between the
    //      ball, A' and T'.
    // Both are sums over a curve (a rim, a spine) of an area in the plane square to it, with the factor by which
    // a curved path stretches what lies outside its bend and squeezes what lies inside.
    //
    // Assumed, and counted where it does not hold (Odd): a rim wedge of one thing does not reach into the other
    // thing's rim wedges; the spines close; the plane sections along a spine do not run into each other.
    // ------------------------------------------------------------------------------------------------------

    /// <summary>A rim of a thing: a closed curve, and at each place on it the two directions into the thing along its two faces there, square to the curve.</summary>
    internal sealed record Rim(Func<double, Vec3d> At, Func<double, Vec3d> Rate, Func<double, Vec3d> Bend, Func<double, Vec3d> Into1, Func<double, Vec3d> Into2);

    internal abstract class Thing
    {
        /// <summary>Whether a point is in the thing.</summary>
        public abstract bool Has(Vec3d p);
        /// <summary>The nearest point to p of the thing drawn in by r all over (its core).</summary>
        public abstract Vec3d Core(Vec3d p, double r);
        /// <summary>The rims whose wedges are summed along the rim.</summary>
        public abstract IEnumerable<Rim> Rims();
        /// <summary>What rounding takes off at rims not listed (a block's own edges and corners, by formula).</summary>
        public virtual double OffElsewhere(double r) => 0;
        /// <summary>The way out of the thing from a place on its skin (for a thing that stands upright about the z axis: away from the axis).</summary>
        public virtual Vec3d Outward(Vec3d p) => new Vec3d(p.X, p.Y, 0).Normalized();
    }

    /// <summary>A flat outline turned about an upright axis: a frustum, a post. The outline is given in (distance from the axis, height), anticlockwise from the axis at the bottom.</summary>
    internal sealed class Turned : Thing
    {
        private readonly double _x, _y;
        private readonly (double R, double Z)[] _o;
        public Turned(double x, double y, params (double R, double Z)[] outline) { _x = x; _y = y; _o = outline; }

        private static double Side((double R, double Z) a, (double R, double Z) b, double r, double z) => (b.R - a.R) * (z - a.Z) - (b.Z - a.Z) * (r - a.R);
        public override bool Has(Vec3d p)
        {
            double rho = Math.Sqrt((p.X - _x) * (p.X - _x) + (p.Y - _y) * (p.Y - _y));
            for (int i = 0; i < _o.Length; i++) if (Side(_o[i], _o[(i + 1) % _o.Length], rho, p.Z) < 0) return false;
            return true;
        }
        /// <summary>Away from its own axis (which need not be the z axis).</summary>
        public override Vec3d Outward(Vec3d p) => new Vec3d(p.X - _x, p.Y - _y, 0).Normalized();
        public override Vec3d Core(Vec3d p, double r)
        {
            int n = _o.Length;
            // The outline drawn in by r: each side but the axis moved in, and the corners where they now meet.
            var normal = new (double R, double Z)[n]; var at = new double[n];
            for (int i = 0; i < n; i++)
            {
                var (a, b) = (_o[i], _o[(i + 1) % n]);
                double len = Math.Sqrt((b.R - a.R) * (b.R - a.R) + (b.Z - a.Z) * (b.Z - a.Z));
                normal[i] = (-(b.Z - a.Z) / len, (b.R - a.R) / len);
                bool axis = a.R == 0 && b.R == 0;
                at[i] = normal[i].R * a.R + normal[i].Z * a.Z + (axis ? 0 : r);
            }
            var core = new (double R, double Z)[n];
            for (int i = 0; i < n; i++)
            {
                int j = (i + n - 1) % n;
                double det = normal[j].R * normal[i].Z - normal[j].Z * normal[i].R;
                core[i] = ((at[j] * normal[i].Z - at[i] * normal[j].Z) / det, (normal[j].R * at[i] - normal[i].R * at[j]) / det);
            }
            double dx = p.X - _x, dy = p.Y - _y, rho = Math.Sqrt(dx * dx + dy * dy);
            bool inside = true;
            for (int i = 0; i < n; i++) if (Side(core[i], core[(i + 1) % n], rho, p.Z) < 0) inside = false;
            if (inside) return p;
            double best = double.MaxValue; (double R, double Z) found = default;
            for (int i = 0; i < n; i++)
            {
                var (a, b) = (core[i], core[(i + 1) % n]);
                double er = b.R - a.R, ez = b.Z - a.Z, t = ((rho - a.R) * er + (p.Z - a.Z) * ez) / (er * er + ez * ez);
                t = Math.Max(0, Math.Min(1, t));
                double qr = a.R + t * er, qz = a.Z + t * ez, d = (qr - rho) * (qr - rho) + (qz - p.Z) * (qz - p.Z);
                if (d < best) { best = d; found = (qr, qz); }
            }
            double ux = rho > 0 ? dx / rho : 1, uy = rho > 0 ? dy / rho : 0;
            return new Vec3d(_x + found.R * ux, _y + found.R * uy, found.Z);
        }
        public override IEnumerable<Rim> Rims()
        {
            int n = _o.Length;
            for (int i = 0; i < n; i++)
            {
                if (!(_o[i].R > 0)) continue;
                var (v, before, after) = (_o[i], _o[(i + n - 1) % n], _o[(i + 1) % n]);
                (double R, double Z) Unit((double R, double Z) to) { double l = Math.Sqrt((to.R - v.R) * (to.R - v.R) + (to.Z - v.Z) * (to.Z - v.Z)); return ((to.R - v.R) / l, (to.Z - v.Z) / l); }
                var (d1, d2) = (Unit(before), Unit(after));
                Vec3d Out(double t) => new(Math.Cos(t), Math.Sin(t), 0);
                yield return new Rim(t => new Vec3d(_x, _y, v.Z) + Out(t) * v.R, t => new Vec3d(-Math.Sin(t), Math.Cos(t), 0) * v.R, t => Out(t) * (-1 / v.R),
                    t => Out(t) * d1.R + Vec3d.UnitZ * d1.Z, t => Out(t) * d2.R + Vec3d.UnitZ * d2.Z);
            }
        }
    }

    /// <summary>An upright post with an oval (an ellipse a by b) for its outline.</summary>
    internal sealed class OvalPost : Thing
    {
        private readonly double _x, _y, _a, _b, _z0, _z1;
        public OvalPost(double x, double y, double a, double b, double z0, double z1) { _x = x; _y = y; _a = a; _b = b; _z0 = z0; _z1 = z1; }
        public override bool Has(Vec3d p) => p.Z >= _z0 && p.Z <= _z1 && (p.X - _x) * (p.X - _x) / (_a * _a) + (p.Y - _y) * (p.Y - _y) / (_b * _b) <= 1;
        /// <summary>The point of the ellipse nearest (x, y), as its angle: where the line to (x, y) is square to the ellipse.</summary>
        private double Nearest(double x, double y)
        {
            double t = Math.Atan2(y / _b, x / _a);
            for (int it = 0; it < 60; it++)
            {
                double c = Math.Cos(t), s = Math.Sin(t);
                // (The point less (x, y), dotted with the ellipse's direction there, and how that changes with the angle.)
                double g = (_b * _b - _a * _a) * c * s + x * _a * s - y * _b * c;
                double dg = (_b * _b - _a * _a) * (c * c - s * s) + x * _a * c + y * _b * s;
                if (!(Math.Abs(dg) > 0)) break;
                double step = g / dg;
                t -= step;
                if (Math.Abs(step) < 1e-15) break;
            }
            return t;
        }
        public override Vec3d Core(Vec3d p, double r)
        {
            double x = p.X - _x, y = p.Y - _y, t = Nearest(x, y), c = Math.Cos(t), s = Math.Sin(t);
            // (Out of the ellipse at that point, and how far outside it (x, y) is: less than nothing when inside.)
            double nx = _b * c, ny = _a * s, nl = Math.Sqrt(nx * nx + ny * ny);
            nx /= nl; ny /= nl;
            double outside = (x - _a * c) * nx + (y - _b * s) * ny;
            double z = Math.Max(_z0 + r, Math.Min(_z1 - r, p.Z));
            return outside <= -r ? new Vec3d(p.X, p.Y, z) : new Vec3d(_x + _a * c - r * nx, _y + _b * s - r * ny, z);
        }
        public override IEnumerable<Rim> Rims()
        {
            foreach (bool top in new[] { false, true })
            {
                double z = top ? _z1 : _z0;
                Vec3d Out(double t) { var n = new Vec3d(_b * Math.Cos(t), _a * Math.Sin(t), 0); return n / n.Length; }
                double Curved(double t) { double q = _a * _a * Math.Sin(t) * Math.Sin(t) + _b * _b * Math.Cos(t) * Math.Cos(t); return _a * _b / (q * Math.Sqrt(q)); }
                yield return new Rim(t => new Vec3d(_x + _a * Math.Cos(t), _y + _b * Math.Sin(t), z), t => new Vec3d(-_a * Math.Sin(t), _b * Math.Cos(t), 0), t => Out(t) * -Curved(t),
                    t => Out(t) * -1, t => Vec3d.UnitZ * (top ? -1 : 1));
            }
        }
    }

    /// <summary>A block with an upright hole drilled through it. (The hole well away from the block's sides.)</summary>
    internal sealed class Drilled : Thing
    {
        private readonly Vec3d _lo, _hi; private readonly double _hx, _hy, _hole;
        public Drilled(Vec3d lo, Vec3d hi, double hx, double hy, double hole) { _lo = lo; _hi = hi; _hx = hx; _hy = hy; _hole = hole; }
        public override bool Has(Vec3d p) => p.X >= _lo.X && p.X <= _hi.X && p.Y >= _lo.Y && p.Y <= _hi.Y && p.Z >= _lo.Z && p.Z <= _hi.Z
            && (p.X - _hx) * (p.X - _hx) + (p.Y - _hy) * (p.Y - _hy) >= _hole * _hole;
        public override Vec3d Core(Vec3d p, double r)
        {
            double x = Math.Max(_lo.X + r, Math.Min(_hi.X - r, p.X)), y = Math.Max(_lo.Y + r, Math.Min(_hi.Y - r, p.Y)), z = Math.Max(_lo.Z + r, Math.Min(_hi.Z - r, p.Z));
            double dx = x - _hx, dy = y - _hy, rho = Math.Sqrt(dx * dx + dy * dy);
            if (rho < _hole + r)
            {
                double ux = rho > 0 ? dx / rho : 1, uy = rho > 0 ? dy / rho : 0;
                x = _hx + ux * (_hole + r); y = _hy + uy * (_hole + r);
            }
            return new Vec3d(x, y, z);
        }
        public override IEnumerable<Rim> Rims()
        {
            foreach (bool top in new[] { false, true })
            {
                double z = top ? _hi.Z : _lo.Z;
                Vec3d Out(double t) => new(Math.Cos(t), Math.Sin(t), 0);
                // (The body is outside the hole: along the flat away from the hole's axis, and along the hole's wall.)
                yield return new Rim(t => new Vec3d(_hx, _hy, z) + Out(t) * _hole, t => new Vec3d(-Math.Sin(t), Math.Cos(t), 0) * _hole, t => Out(t) * (-1 / _hole),
                    t => Out(t), t => Vec3d.UnitZ * (top ? -1 : 1));
            }
        }
        public override double OffElsewhere(double r)
        {
            // A block a by b by c with every edge rounded is its core (each side less 2r), a slab of r on each of
            // the core's faces, a quarter-round along each of its edges and an eighth of a ball at each corner.
            double a = _hi.X - _lo.X, b = _hi.Y - _lo.Y, c = _hi.Z - _lo.Z, a2 = a - 2 * r, b2 = b - 2 * r, c2 = c - 2 * r;
            return a * b * c - (a2 * b2 * c2 + 2 * r * (a2 * b2 + b2 * c2 + a2 * c2) + Math.PI * r * r * (a2 + b2 + c2) + 4.0 / 3 * Math.PI * r * r * r);
        }
    }

    /// <summary>
    /// A plate with a round end and an upright hole through it (the survey's slot plate): flat sides from x = lo.X
    /// to x = round, there a half circle of the plate's half width for its end; the hole well away from the
    /// outline, and so is whatever is joined on (the outline's own edges are taken off by formula).
    /// </summary>
    internal sealed class Slotted : Thing
    {
        private readonly Vec3d _lo; private readonly double _round, _half, _top, _hx, _hy, _hole;
        /// <param name="lo">The corner with the least x, y and z.</param>
        /// <param name="round">The x the round end is drawn about (its middle is at the plate's middle in y).</param>
        /// <param name="half">Half the plate's width in y, and the round end's radius.</param>
        public Slotted(Vec3d lo, double round, double half, double top, double hx, double hy, double hole) { _lo = lo; _round = round; _half = half; _top = top; _hx = hx; _hy = hy; _hole = hole; }
        private double MidY => _lo.Y + _half;
        public override bool Has(Vec3d p)
        {
            double y = p.Y - MidY;
            if (p.Z < _lo.Z || p.Z > _top || p.X < _lo.X || Math.Abs(y) > _half) return false;
            if (p.X > _round && (p.X - _round) * (p.X - _round) + y * y > _half * _half) return false;
            return (p.X - _hx) * (p.X - _hx) + (p.Y - _hy) * (p.Y - _hy) >= _hole * _hole;
        }
        public override Vec3d Core(Vec3d p, double r)
        {
            // The outline drawn in by r is still flat sides and a half circle (less r), and has no hollow: the
            // nearest place in it is found side by side. Then out of the hole made r wider, as for a drilled block.
            double x = p.X, y = p.Y - MidY, within = _half - r;
            if (x <= _round) { x = Math.Max(_lo.X + r, x); y = Math.Max(-within, Math.Min(within, y)); }
            else { double far = Math.Sqrt((x - _round) * (x - _round) + y * y); if (far > within) { x = _round + (x - _round) * within / far; y *= within / far; } }
            y += MidY;
            double z = Math.Max(_lo.Z + r, Math.Min(_top - r, p.Z));
            double dx = x - _hx, dy = y - _hy, rho = Math.Sqrt(dx * dx + dy * dy);
            if (rho < _hole + r)
            {
                double ux = rho > 0 ? dx / rho : 1, uy = rho > 0 ? dy / rho : 0;
                x = _hx + ux * (_hole + r); y = _hy + uy * (_hole + r);
            }
            return new Vec3d(x, y, z);
        }
        public override IEnumerable<Rim> Rims()
        {
            foreach (bool top in new[] { false, true })
            {
                double z = top ? _top : _lo.Z;
                Vec3d Out(double t) => new(Math.Cos(t), Math.Sin(t), 0);
                yield return new Rim(t => new Vec3d(_hx, _hy, z) + Out(t) * _hole, t => new Vec3d(-Math.Sin(t), Math.Cos(t), 0) * _hole, t => Out(t) * (-1 / _hole),
                    t => Out(t), t => Vec3d.UnitZ * (top ? -1 : 1));
            }
        }
        public override double OffElsewhere(double r)
        {
            // The plate without its hole has no hollow anywhere, and such a body with every edge rounded is its
            // core with a ball rolled all over it: the core, a slab of r on its skin, a quarter-round along its
            // rims (a quarter turn each: pi/2 a length, halved) and round its upright sides (one whole turn
            // between them, however it is shared out between the two square corners and the round end), and a
            // whole ball's worth at the corners.
            double Area(double inBy) => (_round - _lo.X - inBy) * 2 * (_half - inBy) + Math.PI * (_half - inBy) * (_half - inBy) / 2;
            double Around(double inBy) => 2 * (_round - _lo.X - inBy) + 2 * (_half - inBy) + Math.PI * (_half - inBy);
            double tall = _top - _lo.Z, tall2 = tall - 2 * r, a = Area(r), around = Around(r);
            return Area(0) * tall - (a * tall2 + r * (2 * a + around * tall2) + r * r * (Math.PI * tall2 + Math.PI / 2 * around) + 4.0 / 3 * Math.PI * r * r * r);
        }
    }

    internal static readonly double[] GaussAt = { -0.9324695142031521, -0.6612093864662645, -0.2386191860831969, 0.2386191860831969, 0.6612093864662645, 0.9324695142031521 };
    internal static readonly double[] GaussBy = { 0.1713244923791704, 0.3607615730481386, 0.4679139345726910, 0.4679139345726910, 0.3607615730481386, 0.1713244923791704 };

    /// <summary>What rounding a rim takes off, less what of it lies inside the other thing.</summary>
    internal static double Wedge(Rim rim, Thing other, double r, int fine, int[] odd)
    {
        int steps = 360 * fine;
        double total = 0, turn = 2 * Math.PI;
        foreach (bool first in new[] { true, false })
            for (int i = 0; i < 6; i++)
                for (int j = 0; j < 6; j++)
                {
                    int ii = i, jj = j;
                    // The place in the plane square to the rim at t, and what it counts for: its share of the
                    // wedge's area, times how fast the rim goes by, times the bend's stretch.
                    (Vec3d P, double Counts) Place(double t)
                    {
                        Vec3d c = rim.At(t), d1 = rim.Into1(t), d2 = rim.Into2(t);
                        double angle = Math.Acos(Math.Max(-1, Math.Min(1, Vec3d.Dot(d1, d2)))), half = (Math.PI - angle) / 2;
                        var b = (d1 + d2).Normalized();
                        var q = c + b * (r / Math.Sin(angle / 2));
                        var d = first ? d1 : d2;
                        var n = -(b - d * Vec3d.Dot(b, d)).Normalized();
                        var m = (-b - n * Math.Cos(half)) / Math.Sin(half);
                        double psi = half * 0.5 * (1 + GaussAt[ii]), reach = r / Math.Cos(psi), rho = r + (reach - r) * 0.5 * (1 + GaussAt[jj]);
                        var p = q + (n * Math.Cos(psi) + m * Math.Sin(psi)) * rho;
                        double area = rho * (half * 0.5 * GaussBy[ii]) * ((reach - r) * 0.5 * GaussBy[jj]);
                        return (p, area * rim.Rate(t).Length * (1 - Vec3d.Dot(rim.Bend(t), p - c)));
                    }
                    bool Counted(double t)
                    {
                        var p = Place(t).P;
                        if (!other.Has(p)) return true;
                        // (Inside the other thing: it must be inside that thing rounded, too.)
                        if (Vec3d.Distance(p, other.Core(p, r)) > r * (1 + 1e-9)) odd[0]++;
                        return false;
                    }
                    double Between(double from, double to)
                    {
                        double sum = 0, mid = 0.5 * (from + to), halfWidth = 0.5 * (to - from);
                        for (int g = 0; g < 6; g++) sum += GaussBy[g] * Place(mid + halfWidth * GaussAt[g]).Counts;
                        return sum * halfWidth;
                    }
                    bool was = Counted(0);
                    for (int s = 0; s < steps; s++)
                    {
                        double from = turn * s / steps, to = turn * (s + 1) / steps;
                        bool now = Counted(to);
                        if (was && now) total += Between(from, to);
                        else if (was != now)
                        {
                            double lo = from, hi = to;
                            for (int it = 0; it < 50; it++) { double mid = 0.5 * (lo + hi); if (Counted(mid) == was) lo = mid; else hi = mid; }
                            total += was ? Between(from, lo) : Between(hi, to);
                        }
                        was = now;
                    }
                }
        return total;
    }

    /// <summary>What a ball rolled round the outside of the two rounded things leaves filled in between them.</summary>
    /// <param name="across">How many pieces each half of a cross-section is summed in (six places a piece).</param>
    /// <param name="crossed">Takes what of the sum lies where the cross-sections have run into each other: counted against, as swept backwards.</param>
    /// <param name="through">
    /// A line out from the ball's middle may pass through a thin part of a thing and come out again into more of
    /// what is filled in (the corner of a hole's rounded rim, with the groove behind it). As a rule the sum takes
    /// such a line to end where it is found to (the far end if the search steps over the thin part, the near one
    /// if not). With this said every line is walked in steps of a fiftieth of the radius to where it enters a
    /// thing for good (a quarter of the radius deep), and only its stretches outside both things are counted;
    /// through[0] takes the number of lines that passed through something, through[1] the thickest such part.
    /// </param>
    private static double Fill(Thing a, Thing b, Vec3d lo, Vec3d hi, double r, int fine, int[] odd, int across = 1, double[]? crossed = null, double[]? through = null)
    {
        double Far(Thing x, Vec3d p) => Vec3d.Distance(p, x.Core(p, r));
        Vec3d Away(Thing x, Vec3d p) { var c = x.Core(p, r); return (p - c).Normalized(); }
        // Onto the spine from nearby: 2r from both cores.
        Vec3d? Onto(Vec3d p)
        {
            for (int it = 0; it < 40; it++)
            {
                double fa = Far(a, p) - 2 * r, fb = Far(b, p) - 2 * r;
                if (!(Far(a, p) > 0.5 * r) || !(Far(b, p) > 0.5 * r)) return null;
                if (Math.Abs(fa) < 1e-13 && Math.Abs(fb) < 1e-13) return p;
                Vec3d na = Away(a, p), nb = Away(b, p);
                double g = Vec3d.Dot(na, nb), det = 1 - g * g;
                if (!(det > 1e-9)) return null;
                p += na * ((-fa + g * fb) / det) + nb * ((-fb + g * fa) / det);
            }
            return null;
        }
        double ds = r / (8.0 * fine), look = Math.Max(r / 2, 0.25);
        var loops = new List<List<Vec3d>>();
        double total = 0;
        for (double x = lo.X; x <= hi.X; x += look)
            for (double y = lo.Y; y <= hi.Y; y += look)
                for (double z = lo.Z; z <= hi.Z; z += look)
                {
                    var start = new Vec3d(x, y, z);
                    if (Math.Abs(Far(a, start) - 2 * r) > look || Math.Abs(Far(b, start) - 2 * r) > look) continue;
                    if (Onto(start) is not { } seed || Vec3d.Distance(seed, start) > 3 * look) continue;
                    if (loops.Any(l => l.Any(q => Vec3d.Distance(q, seed) < 4 * ds))) continue;
                    // Round the spine from there, until back.
                    var path = new List<Vec3d> { seed };
                    var along = Vec3d.Cross(Away(a, seed), Away(b, seed)).Normalized();
                    bool closed = false;
                    for (int step = 0; step < 4_000_000; step++)
                    {
                        if (Onto(path[^1] + along * ds) is not { } next) break;
                        var onward = Vec3d.Cross(Away(a, next), Away(b, next)).Normalized();
                        if (Vec3d.Dot(onward, along) < 0) onward = -onward;
                        if (step > 8 && Vec3d.Distance(next, seed) < 0.75 * ds) { closed = true; break; }
                        if (step > 8 && Vec3d.Distance(next, seed) < 1.5 * ds && Vec3d.Dot(seed - next, onward) < 0) { closed = true; break; }
                        path.Add(next); along = onward;
                    }
                    loops.Add(path);
                    if (!closed) { odd[0]++; continue; }
                    int n = path.Count;
                    var ways = path.Select(p => { var w = Vec3d.Cross(Away(a, p), Away(b, p)).Normalized(); return w; }).ToList();
                    for (int k = 1; k < n; k++) if (Vec3d.Dot(ways[k], ways[k - 1]) < 0) ways[k] = -ways[k];
                    for (int k = 0; k < n; k++)
                    {
                        Vec3d c = path[k], before = path[(k + n - 1) % n], after = path[(k + 1) % n];
                        double l0 = Vec3d.Distance(c, before), l1 = Vec3d.Distance(c, after);
                        var bend = (ways[(k + 1) % n] - ways[(k + n - 1) % n]) / (l0 + l1);
                        Vec3d ea = -Away(a, c), eb = -Away(b, c);
                        double open = Math.Acos(Math.Max(-1, Math.Min(1, Vec3d.Dot(ea, eb))));
                        if (!(open > 1e-6)) { odd[0]++; continue; }
                        Vec3d Toward(double phi) => (ea * Math.Sin(open - phi) + eb * Math.Sin(phi)) / Math.Sin(open);
                        // How far out from the ball's centre the filled piece goes that way: to the nearer of the two rounded things.
                        (double Rho, bool OnA) Out(double phi)
                        {
                            var u = Toward(phi);
                            double G(double rho) { var p = c + u * rho; return Math.Min(Far(a, p), Far(b, p)) - r; }
                            double from = r, to = r * 1.05;
                            for (int grow = 0; grow < 40 && G(to) > 0; grow++) { from = to; to = r + (to - r) * 1.6; }
                            for (int it = 0; it < 60; it++) { double mid = 0.5 * (from + to); if (G(mid) > 0) from = mid; else to = mid; }
                            var hit = c + u * to;
                            return (0.5 * (from + to), Far(a, hit) <= Far(b, hit));
                        }
                        // (The same line walked through: its stretches outside both things, and which thing it ends in for good.)
                        (List<(double From, double To)> Free, bool OnA) Walked(double phi)
                        {
                            var u = Toward(phi);
                            double G(double rho) { var p = c + u * rho; return Math.Min(Far(a, p), Far(b, p)) - r; }
                            double step = r / 50, deep = r / 4, at = r, start = r, entered = r;
                            bool free = true;
                            var stretches = new List<(double From, double To)>();
                            for (int k = 0; k < 4000; k++)
                            {
                                double next = at + step;
                                if (G(next) > 0 != free)
                                {
                                    double from = at, to = next;
                                    for (int it = 0; it < 50; it++) { double mid = 0.5 * (from + to); if (G(mid) > 0 == free) from = mid; else to = mid; }
                                    double change = 0.5 * (from + to);
                                    if (free) { stretches.Add((start, change)); entered = change; }
                                    else { start = change; through![0]++; through[1] = Math.Max(through[1], change - entered); }
                                    free = !free;
                                }
                                else if (!free && next - entered > deep) break;
                                at = next;
                                if (k == 3999) odd[0]++;
                            }
                            var hit = c + u * (stretches.Count > 0 ? stretches[^1].To : r);
                            return (stretches, Far(a, hit) <= Far(b, hit));
                        }
                        // (Where what it comes to passes from the one thing to the other: the corner between them.)
                        double turnAt = 0.5 * open;
                        {
                            double fromPhi = 0, toPhi = open;
                            for (int it = 0; it < 30; it++) { double mid = 0.5 * (fromPhi + toPhi); if (through != null ? Walked(mid).OnA : Out(mid).OnA) fromPhi = mid; else toPhi = mid; }
                            turnAt = 0.5 * (fromPhi + toPhi);
                        }
                        double area = 0, back = 0;
                        foreach (var (h0, h1) in new[] { (0.0, turnAt), (turnAt, open) })
                            for (int piece = 0; piece < across; piece++)
                            {
                                double p0 = h0 + (h1 - h0) * piece / across, p1 = h0 + (h1 - h0) * (piece + 1) / across;
                                for (int g = 0; g < 6; g++)
                                {
                                    double phi = 0.5 * (p0 + p1) + 0.5 * (p1 - p0) * GaussAt[g], lean = Vec3d.Dot(bend, Toward(phi));
                                    if (through != null)
                                    {
                                        foreach (var (from, to) in Walked(phi).Free)
                                        {
                                            if (!(1 - lean * to > -1e-9))
                                            {
                                                odd[0]++;
                                                double mid = Math.Max(from, 1 / lean);
                                                back += 0.5 * (p1 - p0) * GaussBy[g] * ((to * to - mid * mid) / 2 - lean * (to * to * to - mid * mid * mid) / 3);
                                            }
                                            area += 0.5 * (p1 - p0) * GaussBy[g] * ((to * to - from * from) / 2 - lean * (to * to * to - from * from * from) / 3);
                                        }
                                        continue;
                                    }
                                    double rho = Out(phi).Rho;
                                    // (Not past the middle of the spine's bend, where the planes square to it cross. Just at it they meet in a point: the corner of a body's own edge, which the spine swings round.)
                                    if (!(1 - lean * rho > -1e-9))
                                    {
                                        odd[0]++;
                                        // (What lies past that middle is swept backwards and so counted against: from the middle, 1 / lean out, to the far end.)
                                        double mid = 1 / lean;
                                        back += 0.5 * (p1 - p0) * GaussBy[g] * ((rho * rho - mid * mid) / 2 - lean * (rho * rho * rho - mid * mid * mid) / 3);
                                    }
                                    area += 0.5 * (p1 - p0) * GaussBy[g] * ((rho * rho - r * r) / 2 - lean * (rho * rho * rho - r * r * r) / 3);
                                }
                            }
                        total += area * 0.5 * (l0 + l1);
                        if (crossed != null) crossed[0] += back * 0.5 * (l0 + l1);
                    }
                }
        if (loops.Count == 0) odd[0]++;
        return total;
    }

    /// <summary>
    /// What rounding every edge of two things joined takes off and puts on, by the rule alone (see the top of this
    /// file), and how many places the sum's own assumptions did not hold at.
    /// </summary>
    /// <param name="fine">How finely it is summed: 1 for a test, 4 and 8 to see what it is good for.</param>
    /// <param name="across">How many pieces each half of a cross-section of what is put on is summed in.</param>
    /// <param name="crossed">Takes what of the part put on lies where its cross-sections have run into each other (see <see cref="Fill"/>).</param>
    /// <param name="through">Said (two places), every line across what is put on is walked through thin parts of the things: see <see cref="Fill"/>.</param>
    internal static (double Off, double On, int Odd) ByTheRule(Thing a, Thing t, Vec3d lo, Vec3d hi, double r, int fine, int across = 1, double[]? crossed = null, double[]? through = null)
    {
        var odd = new int[1];
        double off = a.OffElsewhere(r) + t.OffElsewhere(r);
        foreach (var rim in a.Rims()) off += Wedge(rim, t, r, fine, odd);
        foreach (var rim in t.Rims()) off += Wedge(rim, a, r, fine, odd);
        double on = Fill(a, t, lo, hi, r, fine, odd, across, crossed, through);
        return (off, on, odd[0]);
    }

    // ------------------------------------------------------------------------------------------------------
    // The survey's bodies, as the two things each was joined from.
    // ------------------------------------------------------------------------------------------------------

    /// <summary>Where the survey puts a tool on a target ("upright, off centre"): drawn as PairTests.Pair draws it, from the target's box.</summary>
    internal static Vec3d Placed(int target, int tool, Vec3d centre, Vec3d half)
    {
        var lot = new Random(1000 + (target * 6 + tool) * 4 + 2);
        double R() => lot.NextDouble() * 2 - 1;
        double x = R(), y = R(), z = R();
        return centre + new Vec3d(x * half.X * 0.5, y * half.Y * 0.5, z * half.Z * 0.4);
    }

    /// <summary>The survey's body with a number, as two things, and a box that holds every place the two meet.</summary>
    internal static (Thing A, Thing T, Vec3d Lo, Vec3d Hi) Things(int body)
    {
        // (Targets: 3 the frustum, 5 the slot plate, 11 the drilled block. Tools: 1 the cylinder, 3 the cone, 5 the oval.)
        int target = body / 13, tool = (body % 13 - 1) / 2;
        Thing a; Vec3d at;
        // (The slot plate is SweepTests' Profiles.Slot, 12 thick, moved by (-22, -10, -6): flat sides from x = -22 to 18, the round end about (18, 0), the hole of 4 at (-10, 0). Its box is 50 by 20 by 12 about (3, 0, 0).)
        if (target == 5) { a = new Slotted(new Vec3d(-22, -10, -6), 18, 10, 6, -10, 0, 4); at = Placed(target, tool, new Vec3d(3, 0, 0), new Vec3d(25, 10, 6)); }
        else if (target == 3) { a = new Turned(0, 0, (0, -12), (12, -12), (5, 13), (0, 13)); at = Placed(target, tool, new Vec3d(0, 0, 0.5), new Vec3d(12, 12, 12.5)); }
        else if (target == 11) { a = new Drilled(new Vec3d(-20, -15, -10), new Vec3d(20, 15, 10), 3, 2, 6); at = Placed(target, tool, Vec3d.Zero, new Vec3d(20, 15, 10)); }
        else throw new ArgumentException("no such target here");
        Thing t = tool switch
        {
            1 => new Turned(at.X, at.Y, (0, at.Z - 11), (4.5, at.Z - 11), (4.5, at.Z + 11), (0, at.Z + 11)),
            3 => new Turned(at.X, at.Y, (0, at.Z - 10), (6, at.Z - 10), (2, at.Z + 10), (0, at.Z + 10)),
            5 => new OvalPost(at.X, at.Y, 6, 3.5, at.Z - 10, at.Z + 10),
            _ => throw new ArgumentException("no such tool here"),
        };
        return (a, t, at - new Vec3d(9, 9, 14), at + new Vec3d(9, 9, 14));
    }

    /// <summary>The survey's body with every edge rounded by the kernel: how its volume changes, and that it is sound.</summary>
    private static double Rounded(int body, double r, string what)
    {
        var (shape, edges, _) = BlendSurveyTests.Case(body, 4);
        var made = K.Brep.Fillet(shape, edges, r);
        K.Check(made, what);
        Assert.Null(BlendSurveyTests.Fault(shape, made, r, true), what + ": the shape of the new faces");
        return K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(shape).Volume;
    }

    /// <summary>
    /// By hand: the kinds of body here at a row of radii, each line the kernel's change of volume (or its refusal)
    /// and the rule's, summed as finely as said. TARAZED_BOSS=4 (how finely), TARAZED_BOSS_ONLY=50,146 (which bodies),
    /// TARAZED_BOSS_SIZES=0.3,0.8 (which radii), TARAZED_BOSS_ACROSS=4 (in how many pieces across each cross-section),
    /// TARAZED_BOSS_THROUGH=1 (every line across walked through thin parts of the things).
    /// </summary>
    [Test]
    public static void ThePanel()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_BOSS") is not { Length: > 0 } how) { Assert.Skip("set TARAZED_BOSS to how finely the rule is to be summed (TARAZED_BOSS=4)"); return; }
        var fines = how.Split(',').Select(int.Parse).ToArray();
        var bodies = (Environment.GetEnvironmentVariable("TARAZED_BOSS_ONLY") ?? "42,46,50,146,150,154").Split(',').Select(int.Parse).ToArray();
        var sizes = (Environment.GetEnvironmentVariable("TARAZED_BOSS_SIZES") ?? "0.3,0.4,0.5,0.6,0.7,0.8,0.9,1.0,1.2").Split(',').Select(double.Parse).ToArray();
        int across = int.Parse(Environment.GetEnvironmentVariable("TARAZED_BOSS_ACROSS") ?? "1");
        bool walked = Environment.GetEnvironmentVariable("TARAZED_BOSS_THROUGH") is { Length: > 0 };
        foreach (int body in bodies)
            foreach (double r in sizes)
            {
                string line = $"{body}.4 r {r}: ";
                try { line += $"made {Rounded(body, r, "the panel"):F6}"; }
                catch (Exception e) { Console.WriteLine(line + "refused: " + e.Message.Replace("The Tarazed kernel cannot round here yet: ", "")); continue; }
                var (a, t, lo, hi) = Things(body);
                foreach (int fine in fines)
                {
                    var crossed = new double[1];
                    var through = walked ? new double[2] : null;
                    var (off, on, odd) = ByTheRule(a, t, lo, hi, r, fine, across, crossed, through);
                    line += $" | rule x{fine} {on - off:F6} (off {off:F6} on {on:F6}{(odd > 0 ? $" ODD {odd}, crossed {crossed[0]:F6}" : "")}{(through != null ? $", {through[0]:F0} lines through, thickest {through[1]:F4}" : "")})";
                }
                Console.WriteLine(line);
            }
    }

    /// <summary>
    /// The list's own case (50.4: a frustum with an oval post through its side, every edge, 0.8), the same at other
    /// radii, and the other bodies of the kind that are made: each sound, without a fault from the survey's own
    /// check of the new faces, and its change of volume the rule's.
    ///
    /// How good the rule's sum is: summed as coarsely as here (1) and two and four times as fine, it gives for
    /// 50.4 at 0.8 -21.987780, -21.987776, -21.987776 and at 1.2 -49.007794, -49.007818, -49.007823; on the
    /// drilled block with a cone, where the filling lies in a narrow groove between the cone and the hole's wall,
    /// it closes in more slowly (at 0.6: -29.025996 twice as fine, -29.026108 four times; the kernel's is
    /// -29.026131). The kernel's figure is within 0.00003 of the finest sum everywhere but there.
    /// </summary>
    [Test]
    public static void EveryEdgeOfABodyWithSomethingJoinedOn()
    {
        foreach (var (body, r, within, name) in new[]
        {
            (50, 0.8, 1e-4, "a frustum with an oval post, 0.8"), (50, 0.3, 1e-4, "a frustum with an oval post, 0.3"), (50, 1.2, 2e-4, "a frustum with an oval post, 1.2"),
            (42, 0.3, 1e-4, "a frustum with a round post, 0.3"), (146, 0.4, 1e-4, "a drilled block with a pin, 0.4"),
            (150, 0.6, 2e-3, "a drilled block with a cone, 0.6"), (154, 0.5, 1e-4, "a drilled block with an oval post, 0.5"),
        })
        {
            var (a, t, lo, hi) = Things(body);
            var (off, on, odd) = ByTheRule(a, t, lo, hi, r, 1);
            Assert.Equal(0, odd, name + ": what the sum assumes holds");
            double change = Rounded(body, r, name);
            Assert.Near(on - off, change, within, name + $": the volume's change against the rule's (off {off:F6}, on {on:F6})");
        }
    }

    /// <summary>
    /// A cone joined onto a block or a plate where it passes through the wall of an upright hole, every edge
    /// (the list's 150.4 and 72.4). The inside round runs down a narrow groove between the cone and the hole's
    /// wall, and one stretch of its fitted surface was given up at 40 goes while it was still getting on: see
    /// Rolling's own account where the goes are counted. Since v154 the second go of rounds in two goes is allowed
    /// as many as a chamfer, and these are made: the two of the list at 0.8, and the three more that came out of
    /// the list at 0.3 and 0.5 (it is asked at 1.2 and 1.6 too, where neither is made).
    ///
    /// Each is held against the rule summed in four pieces across each half of a cross-section: the far side of a
    /// cross-section has a corner in it here, and six places do not sum across a corner (summed in one piece the
    /// sum settles 0.00004 from the kernel on 150.4 at 0.8 and 0.0002 on 72.4; in four, 0.000004 and 0.00002; in
    /// sixteen, 0.000004 and 0.000003). As coarsely as a test can afford the sum is good for what is allowed
    /// below; summed sixteen times as fine as here, kernel and sum stand: 150.4 at 0.5 -20.176707 and -20.176705,
    /// at 0.8 -51.459212 and -51.459208; 72.4 at 0.3 -5.457169 and -5.457169, at 0.5 -14.965777 and -14.965775,
    /// at 0.8 -37.387049 and -37.387046.
    ///
    /// On the slot plate one thing the sum assumes does not hold, and is counted (Odd): where the ball swings
    /// round the hole's lower rim inside the groove, the groove's corner lies beyond the middle of the swing, so
    /// the cross-sections there run into each other. The sum takes what lies beyond with its sign (swept
    /// backwards, counted against): 0.0003 mm3 at 0.3, 0.026 at 0.8. That the signed count is the right one shows
    /// in the agreement: were it not, kernel and sum would differ by that much or twice it.
    ///
    /// From 0.9 on the slot plate the sum can no longer hold the body: lines across its cross-sections then pass
    /// through the plate's rounded corner and come out again (through 0.07 mm of it at 0.8, at one place; through
    /// 1.8 mm at 0.9), the sum moves with how such a line is ended (by 0.00008 at 1.0, by 0.001 at 1.2), and it
    /// stands 0.00003, 0.00009 and 0.0005 to 0.0013 from the kernel's figures at 0.9, 1.0 and 1.2. Nothing was
    /// found wrong with those bodies, but a body is only handed out where it is held: the kernel keeps them back
    /// (Rolling, where what the more goes fit is held back), and they are refused in the words they had.
    /// </summary>
    [Test]
    public static void TheInsideRoundThatNeededMoreGoes()
    {
        foreach (var (body, r, fine, within, name) in new[]
        {
            (150, 0.8, 2, 7e-4, "a drilled block with a cone, 0.8"), (150, 0.5, 1, 6e-4, "a drilled block with a cone, 0.5"),
            (72, 0.8, 2, 1.3e-3, "a slot plate with a cone, 0.8"), (72, 0.3, 1, 2e-4, "a slot plate with a cone, 0.3"),
            (72, 0.5, 1, 1e-3, "a slot plate with a cone, 0.5"),
        })
        {
            var (a, t, lo, hi) = Things(body);
            var crossed = new double[1];
            var (off, on, _) = ByTheRule(a, t, lo, hi, r, fine, 4, crossed);
            double change = Rounded(body, r, name);
            Assert.Near(on - off, change, within, name + $": the volume's change against the rule's (off {off:F6}, on {on:F6})");
            // (The drilled block's cross-sections keep clear of each other but for a tip of a few millionths.)
            if (body == 150) Assert.True(-crossed[0] < 1e-5, name + $": no cross-sections of the sum run into each other ({crossed[0]:F6})");
            // (And on the slot plate, where it is large enough to show: far more hangs on the signed count than is allowed between kernel and sum.)
            else if (r > 0.7) Assert.True(-crossed[0] > 10 * within, name + $": what the sum counts against, where its cross-sections cross, is far more than what is allowed ({crossed[0]:F6})");
        }
        // Where the sum cannot hold the body it is not handed out.
        var (plate, all, _) = BlendSurveyTests.Case(72, 4);
        foreach (double r in new[] { 0.9, 1.2 })
        {
            var e = Assert.Throws<KernelException>(() => K.Brep.Fillet(plate, all, r), $"a slot plate with a cone, every edge, {r}");
            Assert.True(e.Message.Contains("does not run out"), $"at {r}, in the words it had: " + e.Message);
        }
    }

    /// <summary>
    /// What is not of this kind is left as it was. Where the third edge at such a corner was not picked, the
    /// inside round has to stop where the unpicked edge takes over; that is made since v150 where it was held
    /// against the rule (StopTests: 50.2, which stood here as refused until then; since v153 also 150.2, a cone on
    /// a drilled block, a face's edges, which stood here after it), and nowhere else: where the flat between the
    /// two picked edges is narrower than the ball (20.3: a cone on a post, the edges of the cone's flat end) it is
    /// refused in the words it had. And a
    /// round that does not fit is still not made (42.4 at 0.8:
    /// the round post stands 0.73 mm below the frustum's base, and a round at its foot there and one on its own
    /// rim are 1.6 mm).
    /// </summary>
    [Test]
    public static void WhatIsNotOfTheKindIsLeftAsItWas()
    {
        var (block, some, _) = BlendSurveyTests.Case(20, 3);
        var e = Assert.Throws<KernelException>(() => K.Brep.Fillet(block, some, 0.8), "a cone on a post, the edges of its flat end: the flat left between the two rounds is narrower than the ball");
        Assert.True(e.Message.Contains("does not run out"), "in the words it had: " + e.Message);
        var (post, all, _) = BlendSurveyTests.Case(42, 4);
        e = Assert.Throws<KernelException>(() => K.Brep.Fillet(post, all, 0.8), "a frustum with a round post, every edge, 0.8");
        Assert.True(e.Message.Contains("runs out over the edge of a face beside it"), "in the words it had: " + e.Message);
    }
}
