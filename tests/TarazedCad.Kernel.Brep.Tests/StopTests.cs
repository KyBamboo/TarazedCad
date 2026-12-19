using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// A boss joined onto a body with part of it picked: its rim (an outside edge) and the curve where its side meets
/// the body (an inside edge), and not the curve where its top meets the body. The rim's round is made whole; the
/// inside round follows the arc that round leaves on the body and stops, with a flat end, at the corner where the
/// arc ends and the edge that was not picked begins (BrepKernel.RoundABoss, Rolling: End.Open). The faces there
/// are not flat, and the flat end is the round's own cross-section through the corner (the author's ruling for v150).
/// What is made is held against <see cref="ByTheRule"/>, which has nothing of the kernel in it.
/// </summary>
public static class StopTests
{
    // ------------------------------------------------------------------------------------------------------
    // The rule, summed without the kernel.
    //
    // The body is two simple things joined, A (not rounded here: none of its own rims is picked) and T, whose
    // top rim is rounded whole with a ball of radius r: that takes off the rim's wedge, less what of it lies
    // inside A. Call T so rounded T'. Then a ball is rolled along the inside corner between A and T', from the
    // one end of the arc the rim's round leaves on A to the other, round the foot of T. In each plane square to
    // the way the ball's centre goes (the plane of the ball's own arc) the piece between the ball, A and T' is
    // filled in. At each end the last such plane is the one that passes through the corner where the arc ends:
    // the point of A's skin, in the plane of T's top, on the line where the rim's round runs into the top. That
    // plane is the flat end.
    //
    // Assumed, and counted where it does not hold (Odd): the rim's wedge does not reach any other rim's; the
    // planes square to the spine do not run into each other within the filled piece. (They do where the ball
    // swings round a sharp rim of A; a caller that has such a rim asks how much hangs on it: see "against".)
    // ------------------------------------------------------------------------------------------------------

    /// <summary>What the rule takes off (the rim's round) and puts on (the inside round between its two flat ends), and how many places the sum's assumptions did not hold at.</summary>
    /// <param name="ends">The two corners where the arcs end.</param>
    /// <param name="flats">If given: filled with one measure for each flat end, of how far a point is from lying in it (off its plane, inside the ball, inside either thing, or further from the ball than the corner is).</param>
    /// <param name="up">1 where the rim is T's top rim (the flat it runs into looks up), -1 where it is its bottom rim.</param>
    /// <param name="cut">Which plane each flat end is: 0 the plane of the ball's arc that passes through the corner (as built); 1 the plane through the corner square to the edge that was not picked; 2 the plane of the ball's arc where the ball comes to the end of the rim's round (touches the line where that round runs into the top).</param>
    /// <param name="rim">The rim whose wedge is taken off; null where that is summed elsewhere (a block's straight edges: LugTests.WedgesOff), and Off is then nothing.</param>
    /// <param name="followed">If given: called once the spine has been followed and both stops found on it, before anything is summed between them.</param>
    /// <param name="across">How many pieces each half of a cross-section is summed in (six places each). One, as it always was, where the piece's far side is one smooth curve on each thing; more where it has a corner in it (the rim of A that the ball swings round, see <paramref name="sharp"/>).</param>
    /// <param name="against">If given (two places): how much of the sum is counted against, below nothing, because a plane's piece reaches past the line about which the planes square to the spine turn there. What lies past that line is swept backwards, and the sum is signed: such places are passed through by other planes the right way round, and on balance each is counted once. In [0] where the ball swings round a sharp rim of A (see <paramref name="sharp"/>: there every plane passes through the rim's own line), in [1] everywhere else. Those places are then not counted in Odd: the caller says how much it allows.</param>
    /// <param name="sharp">If given: says of a point of A's skin whether it is on a sharp rim of A (the ball touching A there is swinging round the rim).</param>
    /// <param name="via">If given: a place near the inside edge between the two corners, where A does not stand upright about the z axis with T's rim level round it. The spine is looked for from there, and the stretch summed is the one that passes it.</param>
    internal static (double Off, double On, int Odd) ByTheRule(BossTests.Thing a, BossTests.Thing t, BossTests.Rim? rim, Vec3d[] ends, Vec3d[] heading, double up, double r, int fine, int cut = 0, List<Func<Vec3d, double>>? flats = null, Vec3d? via = null, Action? followed = null, int across = 1, Func<Vec3d, bool>? sharp = null, double[]? against = null)
    {
        var odd = new int[1];
        double off = rim == null ? 0 : BossTests.Wedge(rim, a, r, fine, odd);
        double DistA(Vec3d p) => Vec3d.Distance(p, a.Core(p, 0));
        double FarT(Vec3d p) => Vec3d.Distance(p, t.Core(p, r));
        Vec3d AwayA(Vec3d p) => (p - a.Core(p, 0)).Normalized();
        Vec3d AwayT(Vec3d p) => (p - t.Core(p, r)).Normalized();
        // Onto the spine from nearby: r from A, 2r from T's core.
        Vec3d? Onto(Vec3d p)
        {
            for (int it = 0; it < 60; it++)
            {
                double fa = DistA(p) - r, fb = FarT(p) - 2 * r;
                if (!(DistA(p) > 0.05 * r) || !(FarT(p) > 0.5 * r)) return null;
                if (Math.Abs(fa) < 1e-13 && Math.Abs(fb) < 1e-13) return p;
                Vec3d na = AwayA(p), nb = AwayT(p);
                double g = Vec3d.Dot(na, nb), det = 1 - g * g;
                if (!(det > 1e-9)) return null;
                p += na * ((-fa + g * fb) / det) + nb * ((-fb + g * fa) / det);
            }
            return null;
        }
        Vec3d Way(Vec3d c) => Vec3d.Cross(AwayA(c), AwayT(c)).Normalized();
        // Round the spine from near the first corner, until back.
        Vec3d? seed = via is { } nearby ? Onto(nearby) : null;
        foreach (double high in new[] { 0.7, 0.4, 1.0 })
            foreach (double outw in new[] { 0.7, 0.4, 1.0, 0.1 })
            {
                if (seed != null) break;
                // (Away from A there: A stands upright about the z axis.)
                var radial = new Vec3d(ends[0].X, ends[0].Y, 0).Normalized();
                seed = Onto(ends[0] + Vec3d.UnitZ * (up * high * r) + radial * (outw * r));
            }
        if (seed is not { } start) { odd[0] += 1000; return (off, 0, odd[0]); }
        double ds = r / (8.0 * fine);
        var path = new List<Vec3d> { start };
        var along = Way(start);
        bool closed = false;
        // (From a place between the two corners: each way along the spine until it has come past a corner and is
        // four radii from it again, and no further. What lies beyond is nothing to the sum, and a block's own
        // sharp edges are there.)
        List<Vec3d>? AsFarAsACorner(Vec3d first)
        {
            var list = new List<Vec3d>(); Vec3d at = start, dir = first; int past = -1;
            for (int step = 0; step < 400_000; step++)
            {
                // (No further either where the spine cannot be followed on: the ball has come to a sharp edge.)
                if (Onto(at + dir * ds) is not { } next || Vec3d.Dot(next - at, dir) < 0.5 * ds || Vec3d.Distance(next, at) > 2 * ds) return past >= 0 ? list : null;
                var onward = Way(next);
                if (Vec3d.Dot(onward, dir) < 0) onward = -onward;
                list.Add(next);
                if (past >= 0) { if (Vec3d.Distance(next, ends[past]) > 4 * r) return list; }
                else
                    for (int which = 0; which < 2; which++)
                        if (Vec3d.Distance(at, ends[which]) <= 4 * r && (Short(which, at, dir) < 0) != (Short(which, next, onward) < 0)) past = which;
                at = next; dir = onward;
            }
            return null;
        }
        if (via != null)
        {
            if (AsFarAsACorner(along) is { } onward && AsFarAsACorner(-along) is { } back)
            {
                back.Reverse();
                path = back.Append(start).Concat(onward).ToList();
                closed = true;
            }
        }
        else
        for (int step = 0; step < 4_000_000; step++)
        {
            if (Onto(path[^1] + along * ds) is not { } next) break;
            var onward = Way(next);
            if (Vec3d.Dot(onward, along) < 0) onward = -onward;
            if (step > 8 && Vec3d.Distance(next, start) < 0.75 * ds) { closed = true; break; }
            if (step > 8 && Vec3d.Distance(next, start) < 1.5 * ds && Vec3d.Dot(start - next, onward) < 0) { closed = true; break; }
            path.Add(next); along = onward;
        }
        if (!closed) { odd[0] += 1000; return (off, 0, odd[0]); }
        int n = path.Count;
        var ways = path.Select(Way).ToList();
        for (int k = 1; k < n; k++) if (Vec3d.Dot(ways[k], ways[k - 1]) < 0) ways[k] = -ways[k];
        // Where the last plane is, at each corner: how far the corner (or the ball's place) is from being there, along the spine.
        double Short(int which, Vec3d c, Vec3d w)
        {
            if (cut == 0) return Vec3d.Dot(ends[which] - c, w);
            if (cut == 1) return Vec3d.Dot(ends[which] - c, heading[which]) * Math.Sign(Vec3d.Dot(heading[which], w));
            // (2: the ball touches T' on the top's own level or above: its centre is r above the top, or more.)
            return up * (c.Z - ends[which].Z) - r;
        }
        var stops = new (int After, Vec3d C)[2];
        for (int which = 0; which < 2; which++)
        {
            int found = -1; double best = double.MaxValue;
            for (int k = 0; k < (via != null ? n - 1 : n); k++)
            {
                int k1 = (k + 1) % n;
                if (Vec3d.Distance(path[k], ends[which]) > (cut == 2 ? 12 : 4) * r) continue;
                double g0 = Short(which, path[k], ways[k]), g1 = Short(which, path[k1], ways[k1]);
                if ((g0 < 0) == (g1 < 0)) continue;
                double near = Vec3d.Distance(path[k], ends[which]);
                if (near < best) { best = near; found = k; }
            }
            if (found < 0) { odd[0] += 1000; return (off, 0, odd[0]); }
            Vec3d lo = path[found], hi = path[(found + 1) % n];
            double glo = Short(which, lo, ways[found]);
            for (int it = 0; it < 60; it++)
            {
                if (Onto((lo + hi) / 2) is not { } mid) break;
                var w = Way(mid); if (Vec3d.Dot(w, ways[found]) < 0) w = -w;
                if ((Short(which, mid, w) < 0) == (glo < 0)) lo = mid; else hi = mid;
            }
            stops[which] = (found, (lo + hi) / 2);
        }
        followed?.Invoke();
        if (flats != null)
            for (int which = 0; which < 2; which++)
            {
                Vec3d c = stops[which].C, w = Way(c), corner = ends[which];
                flats.Add(p =>
                {
                    double off = Math.Abs(Vec3d.Dot(p - corner, w));
                    off = Math.Max(off, r - Vec3d.Distance(p, c));
                    off = Math.Max(off, r - FarT(p));
                    off = Math.Max(off, Vec3d.Distance(p, c) - Vec3d.Distance(corner, c));
                    // (Not inside A: a hair further out from A, it is outside A.)
                    var outward = a.Outward(p);
                    if (a.Has(p + outward * 2e-5)) off = Math.Max(off, 1);
                    return off;
                });
            }
        // The stretch between the two stops that goes round the foot (through the lowest place of the spine).
        int lowest = via is { } by ? Enumerable.Range(0, n).OrderBy(k => Vec3d.Distance(path[k], by)).First() : Enumerable.Range(0, n).OrderBy(k => up * path[k].Z).First();
        List<Vec3d> Stretch(int from, int to)
        {
            var list = new List<Vec3d> { stops[from].C };
            for (int k = (stops[from].After + 1) % n; ; k = (k + 1) % n) { list.Add(path[k]); if (k == stops[to].After) break; if (list.Count > n + 2) break; }
            list.Add(stops[to].C);
            return list;
        }
        bool Holds(int from, int to) { for (int k = (stops[from].After + 1) % n; ; k = (k + 1) % n) { if (k == lowest) return true; if (k == stops[to].After) return false; } }
        var nodes = Holds(0, 1) ? Stretch(0, 1) : Stretch(1, 0);
        // (Nodes that fall on top of a stop: dropped.)
        for (int k = nodes.Count - 2; k >= 1; k--) if (Vec3d.Distance(nodes[k], nodes[0]) < 1e-9 * r || Vec3d.Distance(nodes[k], nodes[^1]) < 1e-9 * r) nodes.RemoveAt(k);
        int m = nodes.Count;
        var dirs = nodes.Select(Way).ToList();
        if (Vec3d.Dot(dirs[0], nodes[1] - nodes[0]) < 0) dirs[0] = -dirs[0];
        for (int k = 1; k < m; k++) if (Vec3d.Dot(dirs[k], dirs[k - 1]) < 0) dirs[k] = -dirs[k];
        // (What each plane's piece has past the line the planes turn about, which the sum counts against: see "against".)
        var past = new double[m];
        double Area(int k)
        {
            Vec3d c = nodes[k];
            int kb = Math.Max(0, k - 1), ka = Math.Min(m - 1, k + 1);
            double span = 0; for (int j = kb; j < ka; j++) span += Vec3d.Distance(nodes[j], nodes[j + 1]);
            var bend = (dirs[ka] - dirs[kb]) / span;
            Vec3d ea = -AwayA(c), eb = -AwayT(c);
            double open = Math.Acos(Math.Max(-1, Math.Min(1, Vec3d.Dot(ea, eb))));
            if (!(open > 1e-6)) { odd[0]++; return 0; }
            Vec3d Toward(double phi) => (ea * Math.Sin(open - phi) + eb * Math.Sin(phi)) / Math.Sin(open);
            (double Rho, bool OnA) Out(double phi)
            {
                var u = Toward(phi);
                double G(double rho) { var p = c + u * rho; return Math.Min(DistA(p), FarT(p) - r); }
                double from = r, to = r * 1.05;
                for (int grow = 0; grow < 40 && G(to) > 0; grow++) { from = to; to = r + (to - r) * 1.6; }
                for (int it = 0; it < 60; it++) { double mid = 0.5 * (from + to); if (G(mid) > 0) from = mid; else to = mid; }
                var hit = c + u * to;
                return (0.5 * (from + to), DistA(hit) <= FarT(hit) - r);
            }
            double turnAt;
            {
                double fromPhi = 0, toPhi = open;
                for (int it = 0; it < 30; it++) { double mid = 0.5 * (fromPhi + toPhi); if (Out(mid).OnA) fromPhi = mid; else toPhi = mid; }
                turnAt = 0.5 * (fromPhi + toPhi);
            }
            double area = 0;
            foreach (var (q0, q1) in new[] { (0.0, turnAt), (turnAt, open) })
              for (int part = 0; part < across; part++)
              {
                double p0 = q0 + (q1 - q0) * part / across, p1 = q0 + (q1 - q0) * (part + 1) / across;
                for (int g = 0; g < 6; g++)
                {
                    double phi = 0.5 * (p0 + p1) + 0.5 * (p1 - p0) * BossTests.GaussAt[g], rho = Out(phi).Rho, lean = Vec3d.Dot(bend, Toward(phi));
                    if (!(1 - lean * rho > -1e-9))
                    {
                        if (against == null) odd[0]++;
                        // (From where the ray passes that line, or from the ball where it has passed it already, to its end.)
                        double from = Math.Max(r, 1 / lean);
                        past[k] += 0.5 * (p1 - p0) * BossTests.GaussBy[g] * ((rho * rho - from * from) / 2 - lean * (rho * rho * rho - from * from * from) / 3);
                    }
                    area += 0.5 * (p1 - p0) * BossTests.GaussBy[g] * ((rho * rho - r * r) / 2 - lean * (rho * rho * rho - r * r * r) / 3);
                }
              }
            return area;
        }
        var areas = Enumerable.Range(0, m).Select(Area).ToList();
        double on = 0;
        for (int k = 0; k + 1 < m; k++) on += 0.5 * (areas[k] + areas[k + 1]) * Vec3d.Distance(nodes[k], nodes[k + 1]);
        if (against != null)
        {
            var swings = nodes.Select(c => sharp != null && sharp(a.Core(c, 0))).ToList();
            against[0] = against[1] = 0;
            for (int k = 0; k + 1 < m; k++)
            {
                double step = Vec3d.Distance(nodes[k], nodes[k + 1]);
                against[swings[k] ? 0 : 1] += 0.5 * past[k] * step;
                against[swings[k + 1] ? 0 : 1] += 0.5 * past[k + 1] * step;
            }
        }
        return (off, on, odd[0]);
    }

    /// <summary>
    /// The survey's body with a number, as its two things (see <see cref="Things"/>), the rim of the joined-on thing
    /// that stands out of the other, and the two corners where the arcs of that rim's round end: the points of the
    /// other thing's skin, level with the joined-on thing's flat end, on the line where the rim's round runs into
    /// that flat.
    /// </summary>
    internal static (BossTests.Thing A, BossTests.Thing T, BossTests.Rim Rim, Vec3d[] Ends, Vec3d[] Heading, double Up) Boss(int body, double r)
    {
        var (a, t, lo, hi) = Things(body);
        var at = (lo + hi) / 2;
        double Reach(Func<double, bool> has, double from, double to) { for (int it = 0; it < 100; it++) { double mid = 0.5 * (from + to); if (has(mid)) from = mid; else to = mid; } return 0.5 * (from + to); }
        foreach (double up in new[] { 1.0, -1.0 })
        {
            double level = Reach(z => t.Has(new Vec3d(at.X, at.Y, at.Z + up * z)), 0, 40) * up + at.Z;
            if (!a.Has(new Vec3d(0, 0, level))) continue;
            double round = Reach(rho => a.Has(new Vec3d(rho, 0, level)), 0, 40);
            Vec3d On(double angle) => new(round * Math.Cos(angle), round * Math.Sin(angle), level);
            // (On the flat left by the rim's round: the thing drawn in by r has the place straight behind it.)
            bool Flat(double angle) { var q = On(angle); if (!t.Has(q - Vec3d.UnitZ * (up * 1e-9))) return false; var c = t.Core(q, r); return Math.Abs(c.X - q.X) + Math.Abs(c.Y - q.Y) < 1e-12; }
            var ends = new List<Vec3d>(); var heading = new List<Vec3d>();
            int steps = 3600;
            for (int k = 0; k < steps; k++)
            {
                double a0 = 2 * Math.PI * k / steps, a1 = 2 * Math.PI * (k + 1) / steps;
                if (Flat(a0) == Flat(a1)) continue;
                bool was = Flat(a0);
                for (int it = 0; it < 60; it++) { double mid = 0.5 * (a0 + a1); if (Flat(mid) == was) a0 = mid; else a1 = mid; }
                ends.Add(On(0.5 * (a0 + a1)));
                heading.Add(new Vec3d(-Math.Sin(0.5 * (a0 + a1)), Math.Cos(0.5 * (a0 + a1)), 0));
            }
            if (ends.Count != 2) continue;
            // (The rim on that level.)
            var rim = t.Rims().OrderBy(x => Math.Abs(x.At(0).Z - level)).First();
            return (a, t, rim, ends.ToArray(), heading.ToArray(), up);
        }
        throw new ArgumentException("no rim of the joined-on thing stands out of the other with two corners");
    }

    /// <summary>The survey's bodies used here, as the two things each was joined from, the first of them upright about the z axis: 20 a post with a cone, 50 a frustum with an oval post (BossTests has that one too).</summary>
    internal static (BossTests.Thing A, BossTests.Thing T, Vec3d Lo, Vec3d Hi) Things(int body)
    {
        if (body != 20) return BossTests.Things(body);
        // (The post: Cylinder(At(0, 0, -15), 10, 30). The cone: Cone(At(0, 0, -10), 6, 2, 20), put "upright, off centre" by the lot.)
        int target = 1, tool = 3;
        var lot = new Random(1000 + (target * 6 + tool) * 4 + 2);
        double R() => lot.NextDouble() * 2 - 1;
        double x = R(), y = R(), z = R();
        var at = new Vec3d(x * 10 * 0.5, y * 10 * 0.5, z * 15 * 0.4);
        return (new BossTests.Turned(0, 0, (0, -15), (10, -15), (10, 15), (0, 15)), new BossTests.Turned(at.X, at.Y, (0, at.Z - 10), (6, at.Z - 10), (2, at.Z + 10), (0, at.Z + 10)), at - new Vec3d(9, 9, 14), at + new Vec3d(9, 9, 14));
    }

    /// <summary>
    /// The survey's 50.2 (a frustum with an oval post through its side: the post's top rim and the curve where its
    /// side meets the frustum) and 20.2 (a post with a cone through its side: the cone's base rim and the curve
    /// where its side meets the post). Each is sound; its change of volume is the rule's; every point of its two
    /// flat ends lies in the rule's own flat end (the plane of the ball's arc that passes through the corner,
    /// between the ball and the two things); and the survey's own check of a round's shape finds no fault in it.
    /// </summary>
    [Test]
    public static void ABossPartlyPickedStopsWithAFlatEnd()
    {
        {
            foreach (var (number, r) in new[] { (50, 0.8), (50, 0.3), (20, 0.8), (20, 0.5) })
            {
                var (body, edges, name) = BlendSurveyTests.Case(number, 2);
                string what = $"{name}, rounded {r}";
                var made = (BrepShape)K.Brep.Fillet(body, edges, r);
                K.Check(made, what);
                var (a, t, rim, ends, heading, up) = Boss(number, r);
                var flats = new List<Func<Vec3d, double>>();
                var (off, on, odd) = ByTheRule(a, t, rim, ends, heading, up, r, 1, 0, flats);
                Assert.Equal(0, odd, what + ": the rule's sum holds where it is summed");
                // (The sum run coarsely is within 0.00004 of itself run finely at these radii; the kernel agrees with the fine one to 0.00001.)
                Assert.Near(on - off, K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(body).Volume, 1e-4, what + ": the change of volume is the rule's");
                // The flat ends: the new flat faces. Every point of their display mesh lies in one of the rule's two.
                var planes = body.Solids.SelectMany(s => s.Faces).Select(f => f.Surface).OfType<PlaneSurface>().ToList();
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
                // The survey's check: sound, the mesh closed, and every new face the shape asked for, the two flat
                // ends among them (since v150 it knows a round's cross-section through the corner for a flat end:
                // see TheSurveysCheckTakesThisFlatEndAndNoOther for what it does not take).
                Assert.True(BlendSurveyTests.Fault(body, made, r, true) is not { } fault, what + ": the survey's check finds a fault: " + BlendSurveyTests.Fault(body, made, r, true));
            }
        }
    }

    /// <summary>
    /// What the blend survey's check of a round's shape takes for the flat end of a round that stops between faces
    /// that are not flat, and what it does not (the author's ruling for v150: it may learn this one flat end, narrowly).
    /// It takes the round's own cross-section through the corner, as made. It is then shown ends that are wrong,
    /// each the made body with one of its two flat ends put elsewhere (the face, its three sides and its mesh
    /// points moved together, so that everything about the end in itself still holds: flat, three sides, an arc of
    /// the right radius, a round beside it) and must fault exactly that end's points each time:
    /// - the end turned about the corner into the plane square to the edge that was not picked (the other reading
    ///   of "a flat end at the corner", 4 to 9 degrees off);
    /// - the end tilted by a hundredth and by a thousandth of a degree, and spun by a hundredth in its own plane;
    /// - the end moved a hundredth of a millimetre along the run (a cross-section, all but, yet not at the corner);
    /// - the true end with one of its points pushed into the ball, through the body's face, or off the plane;
    /// - the true end with the round beside its arc called one of the body's own faces (no round stops there).
    /// And a flat that is no round's end at all (a chamfer's face, asked about as a round) is faulted as it was.
    /// </summary>
    [Test]
    public static void TheSurveysCheckTakesThisFlatEndAndNoOther()
    {
        foreach (var (number, r) in new[] { (50, 0.8), (20, 0.8) })
        {
            var (body, edges, name) = BlendSurveyTests.Case(number, 2);
            var made = (BrepShape)K.Brep.Fillet(body, edges, r);
            var mesh = K.Brep.Tessellate(made, TessellationOptions.Default);
            Assert.True(BlendSurveyTests.Shaped(body, made, r, true, mesh) is not { } wrong, $"{name}: as made, the check finds: " + BlendSurveyTests.Shaped(body, made, r, true, mesh));
            var old = body.Solids.SelectMany(s => s.Faces).Select(f => f.Surface).Distinct().ToList();
            var faces = made.Solids.SelectMany(s => s.Faces).ToList();
            var bodyEdges = body.Edges().Where(e => e.Curve != null && !e.IsDegenerate).ToList();
            var ends = Enumerable.Range(0, faces.Count).Where(i => faces[i].Surface is PlaneSurface && !old.Any(s => ReferenceEquals(s, faces[i].Surface))).ToList();
            Assert.Equal(2, ends.Count, name + ": two flat ends");
            foreach (int at in ends)
            {
                var face = faces[at];
                var plane = (PlaneSurface)face.Surface;
                var normal = Vec3d.Cross(plane.X, plane.Y).Normalized();
                var sides = face.Loops.Single().Coedges.Select(c => c.Edge).ToList();
                var arc = sides.Single(e => e.Curve is Ellipse3);
                // (The corner: the end the two other sides share. The mesh's points of this face, which no other face uses.)
                var corner = sides.Where(e => !ReferenceEquals(e, arc)).SelectMany(e => new[] { e.V0, e.V1 }).GroupBy(v => v, (IEqualityComparer<Vertex>)ReferenceEqualityComparer.Instance).Single(g => g.Count() == 2).Key.P;
                var own = new HashSet<int>(); var elsewhere = new HashSet<int>();
                for (int t = 0; t < mesh.TriangleCount; t++)
                    for (int k = 0; k < 3; k++) (mesh.TriangleFace[t] == at ? own : elsewhere).Add(mesh.Indices[3 * t + k]);
                Assert.True(!own.Overlaps(elsewhere), name + ": the flat end's mesh points are its own");
                string what = $"{name}, the flat end at {corner.X:F3},{corner.Y:F3},{corner.Z:F3}";

                // The same body with that end moved: the face's plane, its three sides (in the faces beside it
                // too) and its mesh points, all by one movement.
                (BrepShape, ShapeMesh) Moved(Mat4d m)
                {
                    var corners = new Dictionary<Vertex, Vertex>(ReferenceEqualityComparer.Instance);
                    Vertex V(Vertex v) => corners.TryGetValue(v, out var w) ? w : corners[v] = new Vertex(m.TransformPoint(v.P));
                    var moved = sides.ToDictionary(e => e, e => new Edge(e.Curve!.Transformed(m), e.T0, e.T1, V(e.V0), V(e.V1)), (IEqualityComparer<Edge>)ReferenceEqualityComparer.Instance);
                    var all = faces.Select(f => new Face(
                        ReferenceEquals(f, face) ? new PlaneSurface(m.TransformPoint(plane.O), m.TransformVector(plane.X), m.TransformVector(plane.Y)) : f.Surface, f.Sense,
                        f.Loops.Select(l => new Loop(l.Coedges.Select(c => moved.TryGetValue(c.Edge, out var e) ? new Coedge(e, c.Forward, c.Pcurve) : c))))).ToList();
                    var positions = mesh.Positions.ToList();
                    foreach (int i in own) positions[i] = m.TransformPoint(positions[i]);
                    return (new BrepShape(K.Brep, new[] { new Solid(all) }), new ShapeMesh { Positions = positions, Normals = mesh.Normals, Indices = mesh.Indices, TriangleFace = mesh.TriangleFace, Faces = mesh.Faces });
                }
                // Faulted, and at this end's points only (every other face is as it was made).
                void Faulted(string how, BrepShape shape, ShapeMesh points)
                {
                    string? said = BlendSurveyTests.Shaped(body, shape, r, true, points);
                    var counted = System.Text.RegularExpressions.Regex.Match(said ?? "", @"^(\d+) of \d+ points off");
                    Assert.True(counted.Success, $"{what}, {how}: the check takes it");
                    Assert.Equal(own.Count, int.Parse(counted.Groups[1].Value), $"{what}, {how}: the points called off are that end's ({said})");
                }
                // (Nothing moved: taken, so the moving itself is not what is faulted below.)
                var (same, samePoints) = Moved(Mat4d.Translate(0, 0, 0));
                Assert.True(BlendSurveyTests.Shaped(body, same, r, true, samePoints) == null, what + ": rebuilt without moving, the check finds: " + BlendSurveyTests.Shaped(body, same, r, true, samePoints));

                // The other reading: the plane through the corner square to the body's edge there.
                var under = bodyEdges.OrderBy(e => Vec3d.Distance(e.Curve!.At(e.Curve.ParamOf(corner, 0.5 * (e.T0 + e.T1))), corner)).First();
                double on = under.Curve!.ParamOf(corner, 0.5 * (under.T0 + under.T1));
                Assert.True(Vec3d.Distance(under.Curve.At(on), corner) < 1e-9, what + ": the corner is on an edge of the body");
                var heading = under.Curve.Deriv(on).Normalized();
                if (Vec3d.Dot(heading, normal) < 0) heading = -heading;
                double apart = Math.Acos(Math.Clamp(Vec3d.Dot(heading, normal), -1, 1));
                Assert.True(apart > 3 * Math.PI / 180 && apart < 10 * Math.PI / 180, $"{what}: the two readings' planes are {apart * 180 / Math.PI:F2} degrees apart");
                var (other, otherPoints) = Moved(Mat4d.RotateAbout(corner, Vec3d.Cross(normal, heading).Normalized(), apart));
                var turned = (PlaneSurface)other.Solids[0].Faces[at].Surface;
                Assert.True(Vec3d.Cross(Vec3d.Cross(turned.X, turned.Y).Normalized(), heading).Length < 1e-9, what + ": turned square to the edge");
                Faulted($"turned into the plane square to the edge that was not picked ({apart * 180 / Math.PI:F2} degrees)", other, otherPoints);

                // Tilted a little about a line in the plane through the corner; spun a little in its own plane.
                var across = Vec3d.Cross(normal, (arc.Curve!.At(0.5 * (arc.T0 + arc.T1)) - corner).Normalized()).Normalized();
                foreach (double degrees in new[] { 0.01, 0.001 })
                {
                    var (tilted, tiltedPoints) = Moved(Mat4d.RotateAbout(corner, across, degrees * Math.PI / 180));
                    Faulted($"tilted {degrees} of a degree", tilted, tiltedPoints);
                }
                var (spun, spunPoints) = Moved(Mat4d.RotateAbout(corner, normal, 0.01 * Math.PI / 180));
                Faulted("spun 0.01 of a degree in its own plane", spun, spunPoints);

                // Moved along the run: still flat, still square to the run all but, no longer at the corner.
                foreach (double along in new[] { 0.01, -0.01 })
                {
                    var (shifted, shiftedPoints) = Moved(Mat4d.Translate(normal * along));
                    Faulted($"moved {along} along the run", shifted, shiftedPoints);
                }

                // The true end, one point of its mesh put wrong: into the ball, through the body's face, off the plane.
                var centre = ((Ellipse3)arc.Curve).O;
                int inner = own.OrderBy(i => Vec3d.Distance(mesh.Positions[i], corner)).First();
                foreach (var (how, to) in new[]
                {
                    ("a point 0.01 inside the ball", centre + (mesh.Positions[own.OrderBy(i => Vec3d.Distance(mesh.Positions[i], centre)).First()] - centre).Normalized() * (r - 0.01)),
                    ("a point 0.01 beyond the corner, outside both faces", corner + (corner - centre).Normalized() * 0.01),
                    ("a point 0.0001 off the plane", mesh.Positions[inner] + normal * 1e-4),
                })
                {
                    var positions = mesh.Positions.ToList();
                    positions[how.Contains("inside the ball") ? own.OrderBy(i => Vec3d.Distance(mesh.Positions[i], centre)).First() : inner] = to;
                    Faulted(how, made, new ShapeMesh { Positions = positions, Normals = mesh.Normals, Indices = mesh.Indices, TriangleFace = mesh.TriangleFace, Faces = mesh.Faces });
                }

                // The true end, with the face beside its arc on one of the body's own surfaces: no round stops there.
                var beside = faces.Single(f => !ReferenceEquals(f, face) && f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, arc))));
                var bare = new BrepShape(K.Brep, new[] { new Solid(faces.Select(f => ReferenceEquals(f, beside) ? new Face(old.First(s => s is not PlaneSurface), f.Sense, f.Loops) : f)) });
                Faulted("no round beside its arc", bare, mesh);
            }
        }
        // A flat that is no round's end: a block with one edge chamfered, asked about as if it had been rounded.
        var block = (BrepShape)K.Brep.Box(Frame3d.XY, 10, 20, 30);
        var cut = (BrepShape)K.Brep.Chamfer(block, new[] { 0 }, 0.8);
        Assert.True(BlendSurveyTests.Shaped(block, cut, 0.8, true, K.Brep.Tessellate(cut, TessellationOptions.Default)) != null, "a chamfer's flat taken for a round's end");
    }

    /// <summary>
    /// The survey's 150.2: a block with a hole through it and a cone standing in the hole and out through the
    /// block's bottom; picked, the seven edges of the hole's wall (its two rims, and where it meets the cone: up
    /// one side of the cone, over the cone's flat top, down the other side). At the block's bottom the hole's rim
    /// (picked, an outside edge), the wall's edge with the cone (picked, an inside edge) and the bottom's edge
    /// with the cone (not picked) meet, twice. The inside round follows the arc the rim's round leaves on the
    /// cone and has to stop at the corner where that arc ends. Here the ball leaves the rim's round before it
    /// gets there: its touching point comes to the line where the rim's round runs into the flat bottom about a
    /// quarter of the arc before the corner (0.8), and from there it is rolled on the flat bottom and the cone
    /// (Rolling: End.Landed). The flat end is still the plane of the ball's arc through the corner: the plane
    /// through the corner and the cone's axis. On its way the run swings twice over the cone's sharp top rim.
    ///
    /// Held against the rule, summed without the kernel: the cone is the thing left as it is (with its sharp top
    /// rim), the block the thing whose rims are rounded, the hole's two rims' wedges come off (the bottom one
    /// less what lies in the cone), and the ball is rolled from one corner to the other. The sum at fineness 4 is
    /// within 0.00015 of the body's change of volume at 0.8 and at 8 within 0.00005 (at 16, 0.00001, by hand);
    /// carried on from those two to its limit it is within 0.00002. Every point of the two flat ends lies in the
    /// rule's own, and the survey's check finds no fault.
    /// </summary>
    [Test]
    public static void TheStopIsComeToOnTheFlatWhereTheBallHasLeftTheRimsRound()
    {
        var (block, cone, _, _) = BossTests.Things(150);
        // (Where the cone stands, as the survey puts it; its radius at a height; the two places at a height where
        // its skin is a given distance from the hole's axis.)
        var at = BossTests.Placed(11, 3, Vec3d.Zero, new Vec3d(20, 15, 10));
        double top = at.Z + 10;
        double Radius(double z) => 6 - 4 * (z - (at.Z - 10)) / 20;
        Vec3d[] Meet(double z, double far)
        {
            Vec3d k = new(at.X, at.Y, z), h = new(3, 2, z);
            double d = Vec3d.Distance(k, h), rc = Radius(z), along = (rc * rc - far * far + d * d) / (2 * d), aside = Math.Sqrt(rc * rc - along * along);
            Vec3d u = (h - k) / d, n = new(-u.Y, u.X, 0);
            return new[] { k + u * along + n * aside, k + u * along - n * aside };
        }
        var rims = block.Rims().OrderBy(x => x.At(0).Z).ToList();
        foreach (double r in new[] { 0.8, 0.3 })
        {
            var (body, edges, name) = BlendSurveyTests.Case(150, 2);
            string what = $"{name}, rounded {r}";
            var made = (BrepShape)K.Brep.Fillet(body, edges, r);
            K.Check(made, what);
            double change = K.Brep.MassProperties(made).Volume - K.Brep.MassProperties(body).Volume;
            // The corners: on the cone's skin, level with the block's bottom, on the line where the rim's round
            // runs into the bottom (r from the hole's wall). A place to look for the spine from: beside the edge
            // of the hole's wall with the cone, half way up.
            var ends = Meet(-10, 6 + r);
            var heading = ends.Select(e => Vec3d.Cross(Vec3d.UnitZ, new Vec3d(e.X - at.X, e.Y - at.Y, 0).Normalized())).ToArray();
            var beside = Meet(0, 6)[0];
            var via = beside + new Vec3d(beside.X - at.X, beside.Y - at.Y, 0).Normalized() * (0.5 * r) + new Vec3d(3 - beside.X, 2 - beside.Y, 0).Normalized() * (0.5 * r);
            bool OnTheTopRim(Vec3d q) => Math.Abs(q.Z - top) < 1e-9 && Math.Abs(Math.Sqrt((q.X - at.X) * (q.X - at.X) + (q.Y - at.Y) * (q.Y - at.Y)) - 2) < 1e-9;
            var sums = new double[2];
            var flats = new List<Func<Vec3d, double>>();
            for (int n = 0; n < 2; n++)
            {
                var against = new double[2]; var other = new int[1];
                var (off, on, odd) = ByTheRule(cone, block, rims[0], ends, heading, -1, r, n == 0 ? 4 : 8, 0, n == 0 ? flats : null, via, null, 4, OnTheTopRim, against);
                double offTop = BossTests.Wedge(rims[1], cone, r, 4, other);
                Assert.Equal(0, odd + other[0], what + ": the rule's sum holds where it is summed");
                // (Where the planes square to the spine cross within the piece they hold: at the two swings over
                // the cone's top rim, where the sum is signed and what it counts against is a thousandth of a
                // cubic millimetre at 0.8; and at the far tip of the piece next to each stop, where the ball
                // rolls over the rim's round, by less than a hundred-thousandth.)
                Assert.True(against[0] < 0 && against[0] > -2e-3, $"{what}: the ball swings over the cone's top rim on its way ({against[0]:G3} counted against there)");
                Assert.True(against[1] <= 0 && against[1] > -1e-5, $"{what}: nothing to speak of is counted against anywhere else ({against[1]:G3})");
                sums[n] = on - off - offTop;
            }
            Assert.Near(sums[0], change, 2.5e-4, what + ": the change of volume is the rule's, summed coarsely");
            Assert.Near(sums[1], change, 1e-4, what + ": the change of volume is the rule's, summed finely");
            Assert.Near((4 * sums[1] - sums[0]) / 3, change, 2e-5, what + ": the change of volume is the rule's, the two sums carried on to their limit");
            // The flat ends: the new flat faces. Every point of their display mesh lies in one of the rule's two.
            var planes = body.Solids.SelectMany(s => s.Faces).Select(f => f.Surface).OfType<PlaneSurface>().ToList();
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
            // (Each flat end holds the cone's axis: the ball there is between the flat bottom and the cone.)
            foreach (var end in faces.Where(f => f.Surface is PlaneSurface flat && !Old(flat)).Select(f => (PlaneSurface)f.Surface))
                Assert.True(Math.Abs(Vec3d.Dot(new Vec3d(at.X, at.Y, -10) - end.O, Vec3d.Cross(end.X, end.Y).Normalized())) < 1e-7 && Math.Abs(Vec3d.Cross(end.X, end.Y).Normalized().Z) < 1e-9, what + ": a flat end is the plane through the corner and the cone's axis");
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) is not { } fault, what + ": the survey's check finds a fault: " + BlendSurveyTests.Fault(body, made, r, true));
        }
    }

    /// <summary>
    /// What was not held against the rule is declined in the words it always had: a boss on a ball (70.2); 150.2
    /// at 0.5, where one of the run's swings over the cone's top rim does not come out (the stop is not what is in
    /// the way there: at 0.8 and 0.3 it is made, see above); and 20.3, where the flat between the two picked
    /// edges is narrower than the ball. (Until v150 the stop between faces that are not flat was behind a switch,
    /// off, and this test also held 50.2 and 20.2 as declined; until v153, 150.2 at 0.8.)
    /// </summary>
    [Test]
    public static void WhatWasNotHeldAgainstTheRuleStaysDeclined()
    {
        string Said(int number, double r, int pick = 2)
        {
            var (body, edges, name) = BlendSurveyTests.Case(number, pick);
            try { K.Brep.Fillet(body, edges, r); return name + ": made"; }
            catch (KernelException e) { return e.Message; }
        }
        Assert.Equal("The Tarazed kernel cannot round here yet: a round that does not run out cleanly through the face at the end of the edge.", Said(70, 0.3), "70.2 at 0.3");
        Assert.Equal("The Tarazed kernel cannot round here yet: a round that does not run out cleanly through the face at the end of the edge.", Said(150, 0.5), "150.2 at 0.5");
        Assert.Equal("The Tarazed kernel cannot round here yet: a round that does not run out through the face at the end of the edge.", Said(20, 0.8, 3), "20.3");
    }

    /// <summary>The panel, printed: by hand, with TARAZED_STOP set to how finely the rule is summed.</summary>
    [Test]
    public static void ThePanel()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("TARAZED_STOP"), out int fine)) { Assert.Skip("by hand: TARAZED_STOP=<fineness>"); return; }
        {
            foreach (int number in new[] { 50, 20 })
                foreach (double r in new[] { 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.2 })
                {
                    var (body, edges, name) = BlendSurveyTests.Case(number, 2);
                    double before = K.Brep.MassProperties(body).Volume;
                    string kernel;
                    try
                    {
                        var made = K.Brep.Fillet(body, edges, r);
                        K.Check(made, name);
                        kernel = (K.Brep.MassProperties(made).Volume - before).ToString("F6");
                    }
                    catch (KernelException e) { kernel = "refused: " + e.Message; }
                    var line = new System.Text.StringBuilder($"  {name} r {r}: kernel {kernel} | rule");
                    BossTests.Thing a, t; BossTests.Rim rim; Vec3d[] ends, heading; double up;
                    try { (a, t, rim, ends, heading, up) = Boss(number, r); }
                    catch (ArgumentException e) { Console.WriteLine(line + ": " + e.Message); continue; }
                    foreach (int f in new[] { fine, 2 * fine })
                    {
                        var (off, on, odd) = ByTheRule(a, t, rim, ends, heading, up, r, f);
                        line.Append($" {on - off:F6}{(odd > 0 ? $" (odd {odd})" : "")}");
                    }
                    if (r is 0.8 or 0.3)
                        foreach (int cut in new[] { 1, 2 })
                        {
                            var (off, on, odd) = ByTheRule(a, t, rim, ends, heading, up, r, 2 * fine, cut);
                            line.Append($" | reading {cut + 1}: {on - off:F6}{(odd > 0 ? $" (odd {odd})" : "")}");
                        }
                    Console.WriteLine(line);
                }
        }
    }
}
