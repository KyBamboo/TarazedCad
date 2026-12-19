using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// A block joined onto a round body (a lug on the side of a cone, a ball, a ring) with straight edges of it
/// picked that end on the body's curved face, several of them meeting at the block's own corners. Each edge's
/// round is the edge's wedge taken off as far as the body's face; at a corner of the block where two picked
/// edges meet (the third not picked) both wedges go whole to the corner. The kernel makes them the exact way,
/// with each round's tool run on past the end of its edge and cut off by the body's own curved surface
/// (Blend.Ended), which it has had for a round post all along and takes for a cone, a ball and a ring since v151
/// where that was all that stopped it. What is made is held against <see cref="WedgesOff"/>, which has nothing
/// of the kernel in it.
/// </summary>
public static class LugTests
{
    // ------------------------------------------------------------------------------------------------------
    // The rule, summed without the kernel: the block by its two corners, the body by what it is.
    // ------------------------------------------------------------------------------------------------------

    /// <summary>A plain block.</summary>
    internal sealed class Block : BossTests.Thing
    {
        public readonly Vec3d Lo, Hi;
        public Block(Vec3d lo, Vec3d hi) { Lo = lo; Hi = hi; }
        public override bool Has(Vec3d p) => p.X >= Lo.X && p.X <= Hi.X && p.Y >= Lo.Y && p.Y <= Hi.Y && p.Z >= Lo.Z && p.Z <= Hi.Z;
        public override Vec3d Core(Vec3d p, double r) => new(Math.Max(Lo.X + r, Math.Min(Hi.X - r, p.X)), Math.Max(Lo.Y + r, Math.Min(Hi.Y - r, p.Y)), Math.Max(Lo.Z + r, Math.Min(Hi.Z - r, p.Z)));
        public override IEnumerable<BossTests.Rim> Rims() => Array.Empty<BossTests.Rim>();
    }

    /// <summary>
    /// A block with some of its edges rounded and the others left sharp, as it stands after the first go: each
    /// rounded edge for the whole of its length (where an edge was picked only as far as the body, the rest of
    /// it is inside the body and what is done to it there is nothing to the sum; ByTheRule looks that it is).
    /// Its Core is such that a place is r + (how far outside the thing it is) from it, which is what the rule
    /// asks of a thing. Where the nearest of the thing to a place is on a sharp edge of it, the block rounded
    /// all over answers instead and the place is counted (Edged): the rule's ball does not ride on an edge.
    /// </summary>
    internal sealed class Lug : BossTests.Thing
    {
        private readonly Block _block; private readonly List<Side> _sides; private readonly double _r;
        public int Edged;
        public Lug(Block block, IEnumerable<Side> sides, double r) { _block = block; _sides = sides.ToList(); _r = r; }
        public override bool Has(Vec3d p) => Far(p, out _) <= 0;
        public override IEnumerable<BossTests.Rim> Rims() => Array.Empty<BossTests.Rim>();
        // How far outside each face a place is (inside: less than nothing) and the way out there; a rounded
        // edge's face is asked only beyond its middle line both ways.
        private IEnumerable<(double D, Vec3d N)> Faces(Vec3d p)
        {
            yield return (_block.Lo.X - p.X, -Vec3d.UnitX); yield return (p.X - _block.Hi.X, Vec3d.UnitX);
            yield return (_block.Lo.Y - p.Y, -Vec3d.UnitY); yield return (p.Y - _block.Hi.Y, Vec3d.UnitY);
            yield return (_block.Lo.Z - p.Z, -Vec3d.UnitZ); yield return (p.Z - _block.Hi.Z, Vec3d.UnitZ);
            foreach (var s in _sides)
            {
                var q = s.From + (s.Into1 + s.Into2) * _r;
                double u1 = -Vec3d.Dot(s.Into1, p - q), u2 = -Vec3d.Dot(s.Into2, p - q);
                if (!(u1 > 0 && u2 > 0)) continue;
                double h = Math.Sqrt(u1 * u1 + u2 * u2);
                yield return (h - _r, (s.Into1 * -u1 + s.Into2 * -u2) / h);
            }
        }
        /// <summary>How far outside the thing a place is (inside: less than nothing), and the way out; no way where the nearest of it is on a sharp edge.</summary>
        private double Far(Vec3d p, out Vec3d? way)
        {
            var faces = Faces(p).ToList();
            var (most, out0) = faces.OrderByDescending(f => f.D).First();
            way = out0;
            if (most <= 0) return most;
            foreach (var (d, n) in faces.Where(f => f.D > 0).OrderByDescending(f => f.D))
            {
                var foot = p - n * d;
                if (Faces(foot).All(f => f.D <= 1e-9 * (1 + _r))) { way = n; return d; }
            }
            way = null;
            return most;
        }
        public override Vec3d Core(Vec3d p, double r)
        {
            double d = Far(p, out var way);
            if (way is not { } n) { Edged++; return _block.Core(p, r); }
            return p - n * (d + r);
        }
    }

    /// <summary>A ball about the origin.</summary>
    internal sealed class Ball : BossTests.Thing
    {
        private readonly double _r;
        public Ball(double radius) { _r = radius; }
        public override bool Has(Vec3d p) => p.Length <= _r;
        public override Vec3d Core(Vec3d p, double r) => p.Length <= _r - r ? p : p * ((_r - r) / p.Length);
        public override Vec3d Outward(Vec3d p) => p.Normalized();
        public override IEnumerable<BossTests.Rim> Rims() => Array.Empty<BossTests.Rim>();
    }

    /// <summary>A ring lying flat about the z axis: its tube's middle a circle of one radius, the tube of another.</summary>
    internal sealed class Ring : BossTests.Thing
    {
        private readonly double _big, _tube;
        public Ring(double big, double tube) { _big = big; _tube = tube; }
        private Vec3d Middle(Vec3d p) { double rho = Math.Sqrt(p.X * p.X + p.Y * p.Y); return rho > 0 ? new Vec3d(p.X / rho * _big, p.Y / rho * _big, 0) : new Vec3d(_big, 0, 0); }
        public override bool Has(Vec3d p) => Vec3d.Distance(p, Middle(p)) <= _tube;
        public override Vec3d Core(Vec3d p, double r) { var m = Middle(p); double d = Vec3d.Distance(p, m); return d <= _tube - r ? p : m + (p - m) * ((_tube - r) / d); }
        public override Vec3d Outward(Vec3d p) => (p - Middle(p)).Normalized();
        public override IEnumerable<BossTests.Rim> Rims() => Array.Empty<BossTests.Rim>();
    }

    /// <summary>One of a block's twelve edges: from one corner to another, and the two ways into the block along its two faces there.</summary>
    internal sealed record Side(Vec3d From, Vec3d To, Vec3d Into1, Vec3d Into2);

    /// <summary>
    /// What rounding a stretch of a block's edge takes off: the edge's wedge (between its two faces and the ball)
    /// from where the stretch starts, less what of it lies inside the other thing. The stretch starts at a corner
    /// of the block and ends where the edge goes into the other thing; the wedge is followed on past that until
    /// all of it is inside (three radii at the most: counted as odd if some of it is still outside there).
    /// </summary>
    /// <param name="across">If given: only as far along the edge as the wedge of the edge that leaves the same corner this way reaches (what the two wedges have in common at the corner).</param>
    internal static double WedgeOff(Side side, double length, BossTests.Thing other, double r, int fine, int[] odd, Vec3d? across = null)
    {
        var along = (side.To - side.From).Normalized();
        double whole = Vec3d.Distance(side.From, side.To), far = across == null ? Math.Min(whole, length + 3 * r) : r;
        Vec3d d1 = side.Into1, d2 = side.Into2;
        var b = (d1 + d2).Normalized();
        double angle = Math.Acos(Math.Max(-1, Math.Min(1, Vec3d.Dot(d1, d2)))), half = (Math.PI - angle) / 2;
        var q = side.From + b * (r / Math.Sin(angle / 2));
        double total = 0;
        int cells = 4 * fine, steps = Math.Max(8, (int)Math.Ceiling(far / (r / (4.0 * fine))));
        foreach (bool first in new[] { true, false })
        {
            var d = first ? d1 : d2;
            var n = -(b - d * Vec3d.Dot(b, d)).Normalized();
            var m = (-b - n * Math.Cos(half)) / Math.Sin(half);
            for (int ci = 0; ci < cells; ci++)
                for (int cj = 0; cj < cells; cj++)
                    for (int i = 0; i < 6; i++)
                        for (int j = 0; j < 6; j++)
                        {
                            double psi = half * (ci + 0.5 * (1 + BossTests.GaussAt[i])) / cells, reach = r / Math.Cos(psi);
                            double rho = r + (reach - r) * (cj + 0.5 * (1 + BossTests.GaussAt[j])) / cells;
                            var p0 = q + (n * Math.Cos(psi) + m * Math.Sin(psi)) * rho;
                            double area = rho * (half / cells * 0.5 * BossTests.GaussBy[i]) * ((reach - r) / cells * 0.5 * BossTests.GaussBy[j]);
                            // (In common with the other edge's wedge: that edge runs along one of this one's two
                            // ways in, and its wedge at this height above their shared face goes so far from it.)
                            if (across is { } other2)
                            {
                                var third = Vec3d.Cross(along, other2).Normalized();
                                double c = Math.Abs(Vec3d.Dot(p0 - side.From, third));
                                far = c >= r ? 0 : r - Math.Sqrt(r * r - (c - r) * (c - r));
                                steps = Math.Max(4, 4 * fine);
                            }
                            // How much of the line through this place, along the edge, is outside the other thing.
                            double outside = 0;
                            bool was = !other.Has(p0);
                            for (int s = 0; s < steps; s++)
                            {
                                double from = far * s / steps, to = far * (s + 1) / steps;
                                bool now = !other.Has(p0 + along * to);
                                if (was && now) outside += to - from;
                                else if (was != now)
                                {
                                    double lo = from, hi = to;
                                    for (int it = 0; it < 50; it++) { double mid = 0.5 * (lo + hi); if (!other.Has(p0 + along * mid) == was) lo = mid; else hi = mid; }
                                    outside += was ? lo - from : to - hi;
                                }
                                was = now;
                            }
                            if (was && across == null && far < whole) odd[0]++;
                            total += area * outside;
                        }
        }
        return total;
    }

    /// <summary>What two wedges of radius r have in common at a block's corner where two rounded edges meet square, where nothing else is in the way: r cubed times (5/3 - pi/2). (The sum finds it place by place, less what lies inside the other thing; a test holds the two against each other.)</summary>
    internal static double Shared(double r) => r * r * r * (5.0 / 3 - Math.PI / 2);

    /// <summary>The survey's body with a number (a block joined onto a ball, a frustum or a ring), as its two things.</summary>
    internal static (BossTests.Thing A, Block T) Things(int body)
    {
        int target = body / 13;
        if ((body % 13 - 1) / 2 != 0) throw new ArgumentException("not a body with a block joined on");
        (BossTests.Thing a, Vec3d centre, Vec3d half) = target switch
        {
            1 => ((BossTests.Thing)new BossTests.Turned(0, 0, (0, -15), (10, -15), (10, 15), (0, 15)), Vec3d.Zero, new Vec3d(10, 10, 15)),
            2 => (new Ball(12), Vec3d.Zero, new Vec3d(12, 12, 12)),
            3 => (new BossTests.Turned(0, 0, (0, -12), (12, -12), (5, 13), (0, 13)), new Vec3d(0, 0, 0.5), new Vec3d(12, 12, 12.5)),
            4 => (new Ring(15, 5), Vec3d.Zero, new Vec3d(20, 20, 5)),
            _ => throw new ArgumentException("no such target here"),
        };
        var at = BossTests.Placed(target, 0, centre, half);
        return (a, new Block(at + new Vec3d(-6, -4, -9), at + new Vec3d(6, 4, 9)));
    }

    /// <summary>
    /// The straight outside edges of a pick on such a body, each as the edge of the block it is a stretch of (from
    /// the block's corner it starts at), with the stretch's length. Which edges were picked is read off the
    /// kernel's body; where they are and what they are is the block's own.
    /// </summary>
    internal static List<(Side Side, double Length)> Sides(Block t, BrepShape body, IEnumerable<int> edges)
    {
        var all = body.Edges();
        var list = new List<(Side, double)>();
        var corners = new List<Vec3d>();
        foreach (double x in new[] { t.Lo.X, t.Hi.X }) foreach (double y in new[] { t.Lo.Y, t.Hi.Y }) foreach (double z in new[] { t.Lo.Z, t.Hi.Z }) corners.Add(new Vec3d(x, y, z));
        var middle = (t.Lo + t.Hi) / 2;
        foreach (int i in edges.Distinct())
        {
            var e = all[i];
            if (e.Curve is not Line3) continue;
            Vec3d p0 = e.V0.P, p1 = e.V1.P;
            // (The end that is a corner of the block comes first.)
            if (!corners.Any(c => Vec3d.Distance(c, p0) < 1e-9)) (p0, p1) = (p1, p0);
            var from = corners.Single(c => Vec3d.Distance(c, p0) < 1e-9);
            var way = (p1 - p0).Normalized();
            var to = corners.Single(c => Vec3d.Distance(c, from) > 1e-9 && Vec3d.Cross(c - from, way).Length < 1e-9 && Vec3d.Dot(c - from, way) > 0);
            // The two ways into the block from the edge: toward the block's middle along each of the other two axes.
            var into = new List<Vec3d>();
            foreach (var axis in new[] { Vec3d.UnitX, Vec3d.UnitY, Vec3d.UnitZ })
                if (Math.Abs(Vec3d.Dot(axis, way)) < 0.5) into.Add(axis * Math.Sign(Vec3d.Dot(middle - from, axis)));
            list.Add((new Side(from, to, into[0], into[1]), Vec3d.Distance(p0, p1)));
        }
        return list;
    }

    /// <summary>What rounding the picked straight edges of the block takes off, by the rule alone, and how many places the sum's assumptions did not hold at.</summary>
    internal static (double Off, int Odd) WedgesOff(BossTests.Thing a, List<(Side Side, double Length)> sides, double r, int fine)
    {
        var odd = new int[1];
        double off = 0;
        foreach (var (side, length) in sides) off += WedgeOff(side, length, a, r, fine, odd);
        // Corners of the block where two of the stretches meet: their wedges' common part is counted once.
        bool Whole((Side Side, double Length) s) => s.Length > Vec3d.Distance(s.Side.From, s.Side.To) - 1e-9;
        var corners = new List<Vec3d>();
        foreach (var s in sides)
            foreach (var c in Whole(s) ? new[] { s.Side.From, s.Side.To } : new[] { s.Side.From })
                if (!corners.Any(x => Vec3d.Distance(x, c) < 1e-9)) corners.Add(c);
        foreach (var corner in corners)
        {
            var here = sides.Where(s => Vec3d.Distance(s.Side.From, corner) < 1e-9 || (Whole(s) && Vec3d.Distance(s.Side.To, corner) < 1e-9)).ToList();
            if (here.Count == 1) continue;
            if (here.Count > 2) { odd[0] += 1000; continue; }
            // (Each of the two taken from the corner: the one's wedge as far as the other's reaches.)
            Side From(Side x) => Vec3d.Distance(x.From, corner) < 1e-9 ? x : new Side(x.To, x.From, x.Into1, x.Into2);
            Side one = From(here[0].Side), two = From(here[1].Side);
            off -= WedgeOff(one, 0, a, r, fine, odd, (two.To - two.From).Normalized());
        }
        return (off, odd[0]);
    }

    /// <summary>
    /// The corners where the inside round has to stop, found without the kernel: for each picked edge that ends
    /// on the body, the point of the body's skin on the line where that edge's round runs into its other face
    /// (the face that is not the one all the picked edges share): r in from the edge along that face.
    /// </summary>
    internal static List<Vec3d> Corners(BossTests.Thing a, List<(Side Side, double Length)> sides, double r, out Vec3d intoShared)
    {
        // The way into the block square to the face the picked edges share: the one way in that every edge has.
        var ways = new[] { sides[0].Side.Into1, sides[0].Side.Into2 };
        intoShared = ways.Single(w => sides.All(s => Vec3d.Distance(s.Side.Into1, w) < 1e-9 || Vec3d.Distance(s.Side.Into2, w) < 1e-9));
        var corners = new List<Vec3d>();
        foreach (var (side, length) in sides)
        {
            double whole = Vec3d.Distance(side.From, side.To);
            if (length > whole - 1e-9) continue;
            var along = (side.To - side.From) / whole;
            var start = side.From + intoShared * r;
            // (From where the edge's own end is, back or on, to where this line goes into the body.)
            double lo = 0, hi = Math.Min(whole, length + 3 * r);
            int steps = 400; double found = double.NaN;
            for (int k = 0; k < steps && double.IsNaN(found); k++)
            {
                double s0 = hi * k / steps, s1 = hi * (k + 1) / steps;
                if (a.Has(start + along * s0) || !a.Has(start + along * s1)) continue;
                for (int it = 0; it < 60; it++) { double mid = 0.5 * (s0 + s1); if (a.Has(start + along * mid)) s1 = mid; else s0 = mid; }
                found = 0.5 * (s0 + s1);
            }
            if (double.IsNaN(found)) throw new InvalidOperationException("the line where a round runs into its face does not go into the body");
            corners.Add(start + along * found);
            _ = lo;
        }
        return corners;
    }

    /// <summary>
    /// What the rule takes off and puts on for a face of the block picked whole: its straight outside edges
    /// rounded (see <see cref="WedgesOff"/>), and the inside round along the curve where the face meets the body,
    /// from the one flat end to the other (StopTests.ByTheRule: the ball rolled between the body and the block
    /// with its rims rounded, each flat end the plane of the ball's arc that passes through the corner).
    /// </summary>
    internal static (double Off, double On, int Odd) ByTheRule(BossTests.Thing a, Block t, List<(Side Side, double Length)> sides, double r, int fine, List<Func<Vec3d, double>>? flats = null)
    {
        var (off, odd) = WedgesOff(a, sides, r, fine);
        var corners = Corners(a, sides, r, out var into);
        if (corners.Count != 2) return (off, 0, odd + 1000);
        // A place near the middle of the inside edge, r out from the picked face and r out from the body: looked
        // for along the line between the two corners, pushed out of the body.
        Vec3d? via = null;
        foreach (double part in new[] { 0.5, 0.35, 0.65, 0.2, 0.8 })
        {
            var p = corners[0] + (corners[1] - corners[0]) * part - into * (2 * r);
            // (Out of the body, level with that place over the face, until just clear of it, and r further.)
            var outward = a.Outward(a.Has(p) ? p : a.Core(p, 0));
            outward = (outward - into * Vec3d.Dot(outward, into)).Normalized();
            double inside = 0, clear = 0;
            for (int k = 0; k < 400 && a.Has(p + outward * clear); k++) { inside = clear; clear += 0.25 * r; }
            if (a.Has(p + outward * clear)) continue;
            for (int it = 0; it < 50; it++) { double mid = 0.5 * (inside + clear); if (a.Has(p + outward * mid)) inside = mid; else clear = mid; }
            via = p + outward * (clear + r);
            break;
        }
        if (via == null) return (off, 0, odd + 1000);
        // (The rest of an edge picked only as far as the body: inside the body, along the edge itself and along
        // both lines where its round runs into its faces.)
        foreach (var (side, length) in sides)
        {
            double whole = Vec3d.Distance(side.From, side.To);
            var along = (side.To - side.From) / whole;
            for (int k = 1; k <= 200; k++)
            {
                double at = length + 3 * r + (whole - length - 3 * r) * k / 200;
                if (at <= length + 3 * r) break;
                foreach (var line in new[] { side.From, side.From + side.Into1 * r, side.From + side.Into2 * r })
                    if (!a.Has(line + along * at)) odd++;
            }
        }
        var lug = new Lug(t, sides.Select(x => x.Side), r);
        var (_, on, odd2) = StopTests.ByTheRule(a, lug, null, corners.ToArray(), new[] { Vec3d.UnitZ, Vec3d.UnitZ }, 1, r, fine, 0, flats, via, () => lug.Edged = 0);
        return (off, on, odd + odd2 + lug.Edged);
    }

    // ------------------------------------------------------------------------------------------------------
    // The kernel, held against it.
    // ------------------------------------------------------------------------------------------------------

    private static string Said(Func<Shape> make)
    {
        try { make(); return "made"; }
        catch (KernelException e) { return e.Message; }
    }

    /// <summary>
    /// The survey's 40.2, 27.2 and 53.2 with only the straight outside edges of the picked face (three or four
    /// of the lug's edges, some of them meeting at its corners, the others running out through the cone, the
    /// ball, the ring). Each is sound, the survey's check finds no fault in it, and its change of volume is the
    /// wedges' summed without the kernel. On the ring a round of 1.0 or more is wider than the ring's side
    /// reaches under it: the wall does not take the whole tool in, the sum says the same (some of the wedge is
    /// still outside the ring three radii on), and the edge is refused in the words it had before.
    /// </summary>
    [Test]
    public static void ALugsOutsideEdgesEndOnTheBody()
    {
        foreach (var (body, r) in new[] { (40, 0.8), (40, 1.6), (27, 0.3), (27, 0.8), (53, 0.5), (53, 0.8) })
        {
            var (shape, edges, name) = BlendSurveyTests.Case(body, 2);
            string what = $"{name}, its outside edges rounded {r}";
            var (a, t) = Things(body);
            var sides = Sides(t, shape, edges);
            var outs = edges.Where(i => shape.Edges()[i].Curve is Line3).ToList();
            Assert.True(outs.Count >= 3 && outs.Count == sides.Count, what + ": the straight edges of the picked face");
            var made = (BrepShape)K.Brep.Fillet(shape, outs, r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(shape, made, r, true) is not { } fault, what + ": the survey's check finds a fault: " + BlendSurveyTests.Fault(shape, made, r, true));
            var (off, odd) = WedgesOff(a, sides, r, 2);
            Assert.Equal(0, odd, what + ": the sum holds where it is summed");
            // (The sum at this step is within 0.00002 of itself run four times as finely; the kernel agrees with the fine one to 0.000002.)
            Assert.Near(-off, K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(shape).Volume, 3e-5, what + ": the change of volume is the wedges'");
        }
        {
            var (shape, edges, name) = BlendSurveyTests.Case(53, 2);
            var (a, t) = Things(53);
            var outs = edges.Where(i => shape.Edges()[i].Curve is Line3).ToList();
            foreach (double r in new[] { 1.0, 1.6 })
            {
                Assert.Equal("The Tarazed kernel cannot round or chamfer here yet: the edge ends on a curved face.", Said(() => K.Brep.Fillet(shape, outs, r)), $"{name}, its outside edges rounded {r}");
                Assert.True(WedgesOff(a, Sides(t, shape, edges), r, 2).Odd > 0, $"{name} at {r}: the sum too finds the wedge still outside the ring past the end of the edge");
            }
        }
    }

    /// <summary>
    /// The survey's 40.2 (a lug on a frustum) and 27.2 (on a ball) as the survey picks them: a face of the lug
    /// with all its edges, the straight outside ones and the curve where the face meets the body. The outside
    /// edges are rounded first, then the inside round follows the curve and the arcs the outside rounds leave on
    /// the body, and stops with a flat end at each side face of the lug (their curves with the body were not
    /// picked). Each is sound; its change of volume is the rule's (the wedges off, and on what a ball rolled
    /// between the body and the lug as it stands after the first go leaves filled, between the two flat ends);
    /// every point of its two flat ends lies in the rule's own flat end; the survey's check finds no fault.
    /// On the frustum one stop is beside a face of the lug that stands square to the cone's axis and the other
    /// beside one that stands along it; at 1.6 the inside round's foot is where the lug's own two rounds meet
    /// in a mitre (a sum rolled against the lug rounded all over is 0.04 out there).
    /// </summary>
    [Test]
    public static void AFaceOfALugPickedWholeStopsWithFlatEnds()
    {
        foreach (var (body, r, within) in new[] { (40, 0.8, 5e-5), (40, 1.6, 3e-4), (27, 0.8, 2e-5), (27, 0.3, 2e-5) })
        {
            var (shape, edges, name) = BlendSurveyTests.Case(body, 2);
            string what = $"{name}, rounded {r}";
            var made = (BrepShape)K.Brep.Fillet(shape, edges, r);
            K.Check(made, what);
            var (a, t) = Things(body);
            var flats = new List<Func<Vec3d, double>>();
            var (off, on, odd) = ByTheRule(a, t, Sides(t, shape, edges), r, 2, flats);
            Assert.Equal(0, odd, what + ": the rule's sum holds where it is summed");
            // (The sum at this step against itself twice as fine: 0.000013 at 0.8 and 0.00011 at 1.6 on the frustum, 0.000002 on the ball; the kernel agrees with the finer one to 0.000003, 0.00004 and 0.000002.)
            Assert.Near(on - off, K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(shape).Volume, within, what + ": the change of volume is the rule's");
            Assert.True(on > 20 * within, what + ": what the inside round puts on is many times what the two may differ by");
            // The flat ends: the new flat faces. Every point of their display mesh lies in one of the rule's two.
            var planes = shape.Solids.SelectMany(s => s.Faces).Select(f => f.Surface).OfType<PlaneSurface>().ToList();
            bool Old(PlaneSurface p) => planes.Any(q => Vec3d.Cross(Vec3d.Cross(p.X, p.Y).Normalized(), Vec3d.Cross(q.X, q.Y).Normalized()).Length < 1e-9 && Math.Abs(Vec3d.Dot(p.O - q.O, Vec3d.Cross(q.X, q.Y).Normalized())) < 1e-9);
            var faces = made.Solids.SelectMany(s => s.Faces).ToList();
            var mesh = K.Brep.Tessellate(made, TessellationOptions.Default);
            var onEnds = new HashSet<int>();
            for (int tri = 0; tri < mesh.TriangleCount; tri++)
                if (faces[mesh.TriangleFace[tri]].Surface is PlaneSurface flat && !Old(flat))
                    for (int k = 0; k < 3; k++) onEnds.Add(mesh.Indices[3 * tri + k]);
            Assert.True(faces.Count(f => f.Surface is PlaneSurface flat && !Old(flat)) == 2, what + ": two flat ends");
            foreach (int i in onEnds)
                Assert.True(flats.Min(f => f(mesh.Positions[i])) < 2e-5, $"{what}: a point of a flat end, {mesh.Positions[i]}, is {flats.Min(f => f(mesh.Positions[i])):G3} from the rule's");
            Assert.True(BlendSurveyTests.Fault(shape, made, r, true) is not { } fault, what + ": the survey's check finds a fault: " + BlendSurveyTests.Fault(shape, made, r, true));
        }
    }

    /// <summary>
    /// What of the whole pick is not held against the rule is refused, in the words these picks always had:
    /// - on the ball at 1.2, the round on the lug's far edge is so wide that the ball shows through it, and the
    ///   inside edge is left in two runs that do not meet. The two goes rolled the one they found first and left
    ///   the other sharp, in a sound body (0.3 short of the rule): no sum here holds two runs, and it is not made;
    /// - on the frustum at 2.0, the last radius before the inside round runs out over the edge of the round
    ///   beside it, the body is the rule's but its display mesh has a hole: not handed out;
    /// - on the ring the two goes do not come out at any radius.
    /// </summary>
    [Test]
    public static void WhatOfALugIsNotHeldAgainstTheRuleStaysRefused()
    {
        const string words = "The Tarazed kernel cannot round here yet: a round that does not run out through the face at the end of the edge.";
        foreach (var (body, r) in new[] { (27, 1.2), (40, 2.0), (53, 0.8), (53, 0.3) })
        {
            var (shape, edges, name) = BlendSurveyTests.Case(body, 2);
            Assert.Equal(words, Said(() => K.Brep.Fillet(shape, edges, r)), $"{name}, rounded {r}");
        }
    }

    /// <summary>
    /// By hand: the three bodies' outside edges at a row of radii, the kernel's change of volume and the rule's.
    /// TARAZED_LUG=2,4 (how finely), TARAZED_LUG_SIZES=0.3,0.8.
    /// </summary>
    [Test]
    public static void ThePanel()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_LUG") is not { Length: > 0 } how) { Assert.Skip("set TARAZED_LUG to how finely the rule is to be summed (TARAZED_LUG=2,4)"); return; }
        var fines = how.Split(',').Select(int.Parse).ToArray();
        var sizes = (Environment.GetEnvironmentVariable("TARAZED_LUG_SIZES") ?? "0.3,0.5,0.8,1.0,1.2").Split(',').Select(double.Parse).ToArray();
        foreach (int body in (Environment.GetEnvironmentVariable("TARAZED_LUG_ONLY") ?? "40,27,53").Split(',').Select(int.Parse))
            foreach (double r in sizes)
            {
                var (shape, edges, _) = BlendSurveyTests.Case(body, 2);
                var (a, t) = Things(body);
                var sides = Sides(t, shape, edges);
                var outs = edges.Where(i => shape.Edges()[i].Curve is Line3).ToList();
                string line = $"{body}.2 outside edges ({outs.Count}) r {r}: ";
                try
                {
                    var made = K.Brep.Fillet(shape, outs, r);
                    K.Check(made, "the panel");
                    string? fault = BlendSurveyTests.Fault(shape, made, r, true);
                    line += $"made {K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(shape).Volume:F6}{(fault == null ? "" : " FAULT " + fault)}";
                }
                catch (Exception e) { line += "refused: " + e.Message.Replace("The Tarazed kernel cannot round here yet: ", "").Split('\n')[0]; }
                foreach (int fine in fines)
                {
                    var (off, odd) = WedgesOff(a, sides, r, fine);
                    line += $" | rule x{fine} {-off:F6}{(odd > 0 ? $" ODD {odd}" : "")}";
                }
                Console.WriteLine(line);
                if (Environment.GetEnvironmentVariable("TARAZED_LUG_WHOLE") == null) continue;
                line = $"{body}.2 the whole pick r {r}: ";
                try
                {
                    var made = K.Brep.Fillet(shape, edges, r);
                    K.Check(made, "the panel");
                    string? fault = BlendSurveyTests.Fault(shape, made, r, true);
                    line += $"made {K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(shape).Volume:F6}{(fault == null ? "" : " FAULT " + fault)}";
                }
                catch (Exception e) { line += "refused: " + e.Message.Replace("The Tarazed kernel cannot round here yet: ", "").Split('\n')[0]; }
                foreach (int fine in fines)
                {
                    try { var (off, on, odd) = ByTheRule(a, t, sides, r, fine); line += $" | rule x{fine} {on - off:F6} (off {off:F6} on {on:F6}{(odd > 0 ? $" ODD {odd}" : "")})"; }
                    catch (Exception e) { line += $" | rule x{fine}: {e.Message}"; }
                }
                Console.WriteLine(line);
            }
    }
}
