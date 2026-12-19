using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// A round whose touching lines cross seams the edge does not meet (Rolling.Run; Seams). The body is the blend
/// survey's number 36, "ball less ring": a ball of radius 12 with a ring's tunnel in it (ring 7, tube 2.5, upright,
/// its middle at (1.58, 1.22, 3.74)) that breaks out through the ball's skin in one small window, 6 by 8 mm. The
/// window's rim is a knife edge: the ball's skin and the tunnel's wall meet there with 5 to 23 degrees of material
/// between them. A ball of 0.8 rolled inside so thin a lip touches the two faces 2 to 10 mm from the rim, across
/// the ball's own seam and both of the ring's, and the round opens the window into a long bent slot.
///   Until v142 declined ("a seam that the round does not cross near the edge's corner"). OpenCascade returns a
/// sound body with 79.3249 mm3 taken off, which is some other shape: the rule gives 72.4288.
/// </summary>
public static class SeamTests
{
    private static readonly Vec3d Ring = new(1.579538347003767, 1.2188605271367643, 3.7365171695763792);
    private const double RingRadius = 7, Tube = 2.5, Ball = 12;

    /// <summary>The survey's body and the three pieces of the window's rim (numbers among the body's edges).</summary>
    private static (BrepShape Body, List<int> Rim) Windowed()
    {
        var (body, _, _) = BlendSurveyTests.Case(36, 2);
        var all = body.Edges();
        var rim = Enumerable.Range(0, all.Count).Where(i => !all[i].IsDegenerate && Rolling.Between(body, all[i]) is { Count: 2 } beside && !ReferenceEquals(beside[0].F, beside[1].F)).ToList();
        Assert.Equal(3, rim.Count, "the window's rim is in three pieces");
        return (body, rim);
    }

    /// <summary>
    /// Turning the seams of the two faces beside the rim leaves the body what it was: sound, the same volume, the
    /// same rim edges, as many faces. Only the seams lie elsewhere: on the far side of each surface from the window.
    /// </summary>
    [Test]
    public static void TurningAFacesSeamLeavesTheBodyAsItWas()
    {
        var b = K.Brep;
        var (body, rim) = Windowed();
        var all = body.Edges();
        var turned = Seams.Away(b, body, all[rim[0]]);
        Assert.True(turned != null, "the ball's seam and the ring's can be turned");
        K.Check(turned!, "the body with its seams turned");
        Assert.RelNear(b.MassProperties(body).Volume, b.MassProperties(turned!).Volume, 1e-12, "its volume");
        Assert.Equal(body.Solids[0].Faces.Count, turned!.Solids[0].Faces.Count, "its faces");
        var now = turned.Edges();
        foreach (int i in rim) Assert.True(now.Any(e => ReferenceEquals(e, all[i])), "the rim's edges are the ones they were");
        // Each face's seam (the edge it has twice, along a side of its rectangle) is now more than a quarter turn
        // of the surface from every point of the rim.
        foreach (var f in turned.Solids[0].Faces)
        {
            var outline = f.Loops.SelectMany(l => l.Coedges).ToList();
            var seams = outline.Where(c => !c.Edge.IsDegenerate && c.Pcurve is Line2 { D.X: 0 } && outline.Count(x => ReferenceEquals(x.Edge, c.Edge)) == 2).ToList();
            Assert.Equal(2, seams.Count, "one seam, used twice");
            foreach (var c in outline.Where(c => rim.Any(i => ReferenceEquals(all[i], c.Edge))))
                for (int n = 0; n <= 8; n++)
                {
                    double u = c.Pcurve.At(c.Edge.T0 + (c.Edge.T1 - c.Edge.T0) * n / 8).X;
                    Assert.True(u > 0.5 * Math.PI && u < 1.5 * Math.PI, $"the rim lies across the middle of the face's rectangle (u = {u:F3})");
                }
        }
        // A face that has no such seam to turn is left alone: nothing to do on a block.
        var block = (BrepShape)b.Box(Frame3d.XY, 10, 20, 30);
        Assert.True(Seams.Away(b, block, block.Edges()[0]) == null, "a block has no seams to turn");
    }

    /// <summary>
    /// The window's rim rounded, at 0.8 (the survey's cases 36.2 and 36.4) and at 0.3: sound, drawn closed, the new
    /// faces a rolled ball's, and the volume taken off what the rolling-ball rule gives when it is summed with
    /// nothing of the kernel in it (<see cref="ByTheRule"/>).
    /// </summary>
    [Test]
    public static void AKnifeEdgedWindowsRimIsRoundedAsTheRuleHasIt()
    {
        var b = K.Brep;
        var (body, rim) = Windowed();
        double whole = b.MassProperties(body).Volume;
        // The rule's sum is run coarsely here, to keep the test short, and allowed what that costs it:
        //                        kernel       this test's sum          a finer sum (240 directions, 24 points
        //                                                              a stretch, the path in 100,000 points)
        //   0.8                  72.428543    72.409916 (64 by 12)     72.428756
        //   0.3                  10.736559    10.736223 (48 by 10)     10.736535
        // (OpenCascade's body at 0.8 has 79.3249 taken off.)
        foreach (var (r, volume, directions, points, path, within) in new[] { (0.8, 6304.583227, 64, 12, 20000, 0.03), (0.3, 6366.275210, 48, 10, 12000, 0.002) })
        {
            var made = (BrepShape)b.Fillet(body, rim, r);
            string what = $"the window's rim rounded by {r}";
            Assert.Null(BlendSurveyTests.Fault(body, made, r, true), what);
            double taken = whole - b.MassProperties(made).Volume, rule = ByTheRule(r, directions, points, path);
            Assert.Near(rule, taken, within, what + ": what it takes off, against the rule");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-8, what + ": volume");
            // (Five faces: the ball's skin, the tunnel's wall, and the round in three stretches.)
            Assert.Equal(5, made.Solids[0].Faces.Count, what + ": faces");
        }
        // All nine edges picked, as the survey's 36.4 has it: the seams and poles have nothing to round, and the
        // body is the same one.
        var every = (BrepShape)b.Fillet(body, Enumerable.Range(0, body.Edges().Count).ToList(), 0.8);
        Assert.RelNear(6304.583227, b.MassProperties(every).Volume, 1e-8, "every edge picked: the same round");
    }

    /// <summary>
    /// What a ball of radius r rolled inside the window's rim takes off the body, from the rule alone.
    /// </summary>
    /// <remarks>
    /// The body is what lies inside the sphere and outside the ring's tube. A ball of radius r lies wholly in the
    /// body when its centre is in E: inside the sphere drawn in by r and outside the tube made fatter by r. A point
    /// of the body is taken off when no such ball covers it, that is when it is further than r from E. Near the
    /// window the distance to E is the least of: straight away from the tube's middle line to the fat tube (if that
    /// lands inside the drawn-in sphere), and the distance to the curve where the drawn-in sphere meets the fat
    /// tube, which is the path of the ball's centre. (Straight out to the drawn-in sphere never lands on E under
    /// the patch looked at.)
    ///   Summed along rays from the ball's middle: on each ray the stretches where the point is in the body and
    /// further than r from E, as shells of the sphere (their part of rho cubed over 3 per unit of solid angle).
    /// The rays cover the patch of the sphere inside the ball's touching line. That patch is long and bent (it
    /// follows the ring half way round), so it is laid out on the fat tube's own (u, v): its skin outside the
    /// drawn-in sphere, by direction about its middle and how far out; each direction is divided where the kind of
    /// stretch changes (the window's own end, where a ray first passes through the ball, where the round's surface
    /// comes down onto the tunnel's roof) and summed by Gauss's rule between.
    ///   (Not summed in the planes square to the centre's path, the usual way: round the window's tips that path
    /// bends with a radius of 1.15 mm while the lip it looks across is up to 10 mm wide, and the planes cross.)
    /// </remarks>
    internal static double ByTheRule(double r, int directions, int points, int pathPoints)
    {
        double sphere = Ball - r, fat = Tube + r;
        Vec3d Fat(double u, double v) => Ring + new Vec3d((RingRadius + fat * Math.Cos(v)) * Math.Cos(u), (RingRadius + fat * Math.Cos(v)) * Math.Sin(u), fat * Math.Sin(v));
        double Out(double u, double v) => Fat(u, v).Length - sphere;
        static double Root(Func<double, double> g, double a, double b)
        {
            double ga = g(a);
            for (int it = 0; it < 200 && b - a > 1e-15 * (1 + Math.Abs(a)); it++)
            {
                double m = 0.5 * (a + b), gm = g(m);
                if ((gm > 0) == (ga > 0)) { a = m; ga = gm; } else b = m;
            }
            return 0.5 * (a + b);
        }
        // The middle of the fat tube's patch outside the drawn-in sphere, and its edge by direction (u counted
        // double: the patch is longer that way).
        double u0 = 0, v0 = 0; int inside = 0;
        for (int i = 0; i <= 360; i++)
            for (int j = 0; j <= 360; j++)
            {
                double u = -Math.PI + i * Math.PI / 180, v = -Math.PI + j * Math.PI / 180;
                if (Out(u, v) > 0) { u0 += u; v0 += v; inside++; }
            }
        u0 /= inside; v0 /= inside;
        (double U, double V) Edge(double psi) { double t = Root(x => Out(u0 + 2 * x * Math.Cos(psi), v0 + 2 * x * Math.Sin(psi)), 0, 2); return (u0 + 2 * t * Math.Cos(psi), v0 + 2 * t * Math.Sin(psi)); }
        Vec3d Ray(double psi, double t) { var e = Edge(psi); return Fat(u0 + t * (e.U - u0), v0 + t * (e.V - v0)).Normalized(); }

        // The centre's path, closely sampled; the distance to it from the nearest of its little straight pieces.
        int n = pathPoints, coarse = Math.Max(1, (int)Math.Sqrt(n) / 2);
        Vec3d[] path = new Vec3d[n];
        for (int i = 0; i < n; i++) { var e = Edge(MathX.TwoPi * i / n); path[i] = Fat(e.U, e.V); }
        double ToPath(Vec3d p)
        {
            // (The nearest of every so-many-th point, and the two next nearest that are not its neighbours; then
            // every point round each of those.)
            int count = n / coarse;
            Span<int> best = stackalloc int[3]; Span<double> bestD = stackalloc double[3];
            for (int k = 0; k < 3; k++) { best[k] = -1; bestD[k] = double.MaxValue; }
            for (int c = 0; c < count; c++)
            {
                double d = (path[c * coarse] - p).LengthSquared;
                for (int k = 0; k < 3; k++)
                {
                    if (!(d < bestD[k])) continue;
                    for (int m = 2; m > k; m--) { best[m] = best[m - 1]; bestD[m] = bestD[m - 1]; }
                    best[k] = c; bestD[k] = d;
                    break;
                }
            }
            double least = double.MaxValue;
            for (int k = 0; k < 3; k++)
            {
                if (best[k] < 0) continue;
                for (int i = best[k] * coarse - coarse; i <= best[k] * coarse + coarse; i++)
                {
                    Vec3d a = path[((i % n) + n) % n], ab = path[(((i + 1) % n) + n) % n] - a;
                    double s = Math.Clamp(Vec3d.Dot(p - a, ab) / ab.LengthSquared, 0, 1);
                    least = Math.Min(least, (p - (a + ab * s)).LengthSquared);
                }
            }
            return Math.Sqrt(least);
        }
        // How far a point is from the ring's middle line, and that line's nearest point.
        (double Far, Vec3d On) FromLine(Vec3d p)
        {
            var q = p - Ring;
            double rho = Math.Sqrt(q.X * q.X + q.Y * q.Y);
            var on = Ring + new Vec3d(q.X / rho * RingRadius, q.Y / rho * RingRadius, 0);
            return ((p - on).Length, on);
        }
        // For a point of the body: its distance to E, less r.
        double Beyond(Vec3d p)
        {
            var (tau, on) = FromLine(p);
            if (p.Length <= sphere && tau >= fat) return -r;
            double d = ToPath(p);
            if ((on + (p - on) * (fat / tau)).Length <= sphere) d = Math.Min(d, Math.Abs(fat - tau));
            return d - r;
        }
        // For a point on the tube: how far beyond the drawn-in sphere the fat tube's point straight out from it is.
        double Past(Vec3d p) { var (tau, on) = FromLine(p); return (on + (p - on) * (fat / tau)).Length - sphere; }
        // The tunnel's roof along a ray, if it is within reach below the skin: where the body ends.
        double low = Ball - 2.2 * r;
        double? Roof(Vec3d w)
        {
            double a = Ball;
            for (int i = 1; i <= 60; i++)
            {
                double b = Ball + (low - Ball) * i / 60;
                if (FromLine(w * b).Far < Tube) return Root(x => FromLine(w * x).Far - Tube, b, a);
                a = b;
            }
            return null;
        }
        // The place on a ray between a depth and the skin nearest the centre's path, and how near.
        (double At, double Near) Nearest(Vec3d w, double from)
        {
            int at = 0; double least = double.MaxValue;
            for (int i = 0; i <= 40; i++) { double d = ToPath(w * (from + (Ball - from) * i / 40)); if (d < least) { least = d; at = i; } }
            double a = from + (Ball - from) * Math.Max(at - 1, 0) / 40, b = from + (Ball - from) * Math.Min(at + 1, 40) / 40;
            const double golden = 0.3819660112501051;
            double x1 = a + golden * (b - a), x2 = b - golden * (b - a), f1 = ToPath(w * x1), f2 = ToPath(w * x2);
            for (int it = 0; it < 60 && b - a > 1e-12; it++)
            {
                if (f1 < f2) { b = x2; x2 = x1; f2 = f1; x1 = a + golden * (b - a); f1 = ToPath(w * x1); }
                else { a = x1; x1 = x2; f1 = f2; x2 = b - golden * (b - a); f2 = ToPath(w * x2); }
            }
            double x = 0.5 * (a + b), f = ToPath(w * x);
            return f < least ? (x, f) : (from + (Ball - from) * at / 40, least);
        }
        // What is taken off along a ray, per unit of solid angle.
        double Taken(Vec3d w)
        {
            if (FromLine(w * Ball).Far < Tube) return 0;          // (the skin is not there: the old window)
            double from = Roof(w) ?? low;
            var places = Enumerable.Range(0, 25).Select(i => from + (Ball - from) * i / 24).Append(Nearest(w, from).At).OrderBy(x => x).ToList();
            var beyond = places.Select(x => Beyond(w * x)).ToList();
            double sum = 0;
            for (int i = 0; i + 1 < places.Count; i++)
            {
                double a = places[i], b = places[i + 1], fa = beyond[i], fb = beyond[i + 1];
                if (!(b > a)) continue;
                if (fa > 0 && fb > 0) sum += (b * b * b - a * a * a) / 3;
                else if (fa > 0 || fb > 0)
                {
                    // (One end exactly on the round's surface: by the middle. Else to where the distance is r.)
                    if (fa == 0 || fb == 0) { if (Beyond(w * (0.5 * (a + b))) > 0) sum += (b * b * b - a * a * a) / 3; continue; }
                    double c = Root(x => Beyond(w * x), a, b);
                    sum += fa > 0 ? (c * c * c - a * a * a) / 3 : (b * b * b - c * c * c) / 3;
                }
            }
            return sum;
        }
        // Gauss's points and weights on (-1, 1).
        var gx = new double[points]; var gw = new double[points];
        for (int i = 0; i < points; i++)
        {
            double x = Math.Cos(Math.PI * (i + 0.75) / (points + 0.5)), dp = 1;
            for (int it = 0; it < 100; it++)
            {
                double p0 = 1, p1 = x;
                for (int k = 2; k <= points; k++) (p0, p1) = (p1, ((2 * k - 1) * x * p1 - (k - 1) * p0) / k);
                dp = points * (x * p1 - p0) / (x * x - 1);
                double step = p1 / dp;
                x -= step;
                if (Math.Abs(step) < 1e-15) break;
            }
            gx[i] = x; gw[i] = 2 / ((1 - x * x) * dp * dp);
        }

        double total = 0;
        const double h = 1e-5;
        for (int i = 0; i < directions; i++)
        {
            double psi = MathX.TwoPi * i / directions;
            var cuts = new List<double> { 0, 1 };
            // Where the kind of stretch changes along this direction: each looked for between samples.
            void Changes(Func<double, double> g, double a, double b, int steps)
            {
                double x0 = a, g0 = g(a);
                for (int k = 1; k <= steps; k++)
                {
                    double x1 = a + (b - a) * k / steps, g1 = g(x1);
                    if ((g0 > 0) != (g1 > 0)) cuts.Add(Root(g, x0, x1));
                    (x0, g0) = (x1, g1);
                }
            }
            Changes(t => FromLine(Ray(psi, t) * Ball).Far - Tube, 0, 1, 200);
            double window = cuts.Max(x => x < 1 ? x : 0);
            Changes(t => { var w = Ray(psi, t); return Roof(w) is { } roof ? Past(w * roof) : -1; }, window + 1e-9, 1, 80);
            double lands = cuts.Where(x => x > window && x < 1).DefaultIfEmpty(1).Max();
            Changes(t => { var w = Ray(psi, t); return Roof(w) is { } roof ? Nearest(w, roof).Near - r : -1; }, window + 1e-9, lands - 1e-9, 40);
            cuts.Sort();
            for (int c = 0; c + 1 < cuts.Count; c++)
            {
                double a = cuts[c], b = cuts[c + 1];
                if (!(b - a > 1e-12)) continue;
                for (int k = 0; k < points; k++)
                {
                    double t = 0.5 * (a + b) + 0.5 * (b - a) * gx[k];
                    var w = Ray(psi, t);
                    Vec3d along = (Ray(psi, t + h) - Ray(psi, t - h)) / (2 * h), round = (Ray(psi + h, t) - Ray(psi - h, t)) / (2 * h);
                    total += Taken(w) * Math.Abs(Vec3d.Dot(w, Vec3d.Cross(round, along))) * 0.5 * (b - a) * gw[k] * MathX.TwoPi / directions;
                }
            }
        }
        return total;
    }
}
