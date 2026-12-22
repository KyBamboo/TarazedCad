using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds and chamfers on edges nobody chose. The bodies are the fourteen of the pair list (PairTests) and each of
/// them joined with, and cut by, each of the six tools standing in it: 182 bodies. On each, edges are picked by
/// lot (one, another one, all the edges of one face, three, every edge) and rounded and chamfered. Whatever the
/// kernel makes has to be a sound body with a closed display mesh, and its new faces have to be the shape asked
/// for, which is judged from the starting body alone (<see cref="Shaped"/>). What it cannot make it has to
/// decline, in words, and the combined kernel then hands the work to OpenCascade.
///
/// The tests here are cases out of that list that the kernel used to decline, each for the reason named in the
/// test. The whole list is <see cref="TheWholeList"/>, run by hand.
/// </summary>
public static class BlendSurveyTests
{
    internal static List<(string Name, Func<Shape> Make)> Bodies()
    {
        var list = new List<(string, Func<Shape>)>();
        for (int ti = 0; ti < PairTests.Targets.Length; ti++)
        {
            int t = ti;
            list.Add((PairTests.Targets[t].Name, PairTests.Targets[t].Make));
            for (int oi = 0; oi < PairTests.Tools.Length; oi++)
                foreach (var op in new[] { BooleanOp.Union, BooleanOp.Subtract })
                {
                    int o = oi; var how = op;
                    list.Add(($"{PairTests.Targets[t].Name} {(how == BooleanOp.Union ? "with" : "less")} {PairTests.Tools[o].Name}", () =>
                    {
                        // (The third of the pair list's four positions: the tool upright, off centre.)
                        var (_, x, y) = PairTests.Pair(1000, (t * 6 + o) * 4 + 2);
                        return K.Brep.Boolean(how, x, new[] { y });
                    }));
                }
        }
        return list;
    }

    /// <summary>The five picks on a body, drawn with a number: indices into the body's edges.</summary>
    internal static List<(string Name, List<int> Edges)> Picks(BrepShape body, int seed)
    {
        var edges = body.Edges();
        var faces = body.Solids.SelectMany(s => s.Faces).ToList();
        var lot = new Random(seed);
        var picks = new List<(string Name, List<int> Edges)>();
        picks.Add(("one edge", new List<int> { lot.Next(edges.Count) }));
        picks.Add(("another edge", new List<int> { lot.Next(edges.Count) }));
        {
            var f = faces[lot.Next(faces.Count)];
            picks.Add(("a face's edges", f.Loops.SelectMany(l => l.Coedges).Select(c => edges.FindIndex(e => ReferenceEquals(e, c.Edge))).Where(i => i >= 0).Distinct().ToList()));
        }
        picks.Add(("three edges", Enumerable.Range(0, 3).Select(_ => lot.Next(edges.Count)).Distinct().ToList()));
        picks.Add(("all edges", Enumerable.Range(0, edges.Count).ToList()));
        return picks;
    }

    private static string Reason(string m)
    {
        m = m.Split('\n')[0];
        m = System.Text.RegularExpressions.Regex.Replace(m, @"-?\d+(\.\d+)?([eE]-?\d+)?", "N");
        return m.Length > 170 ? m[..170] : m;
    }

    /// <summary>What is wrong with a body the kernel made by rounding or chamfering, or null: soundness, a closed display mesh, the shape of the new faces.</summary>
    internal static string? Fault(BrepShape body, Shape made, double size, bool round)
    {
        var b = K.Brep;
        string note = "";
        if (!b.IsValid(made, out var problem)) note += " INVALID(" + Reason(problem ?? "") + ")";
        var mesh = b.Tessellate(made, TessellationOptions.Default);
        int open = K.OpenEdges(mesh);
        if (open != 0) note += $" MESH({open})";
        if (Shaped(body, (BrepShape)made, size, round, mesh) is { } shaped) note += " SHAPE(" + shaped + ")";
        return note.Length == 0 ? null : note.Trim();
    }

    /// <summary>One case of the list, by its body's number and its pick's: the body, the edges, and the body's name with the pick's.</summary>
    internal static (BrepShape Body, List<int> Edges, string Name) Case(int body, int pick, int seed = 1000)
    {
        var bodies = Bodies();
        var made = (BrepShape)bodies[body].Make();
        var (name, edges) = Picks(made, seed + body)[pick];
        return (made, edges, $"{body}.{pick} {bodies[body].Name}, {name}");
    }

    /// <summary>
    /// Rounds or chamfers one case of the list by 0.8 and checks what comes out: sound, drawn closed, the new faces
    /// the shape asked for, the volume the one given (as the kernel made it when the test was written; the shape
    /// check is what says that it is right).
    /// </summary>
    private static BrepShape Does(int body, int pick, bool round, double volume)
    {
        var b = K.Brep;
        var (from, edges, name) = Case(body, pick);
        string what = $"{name}, {(round ? "round" : "chamfer")}";
        var made = (BrepShape)(round ? b.Fillet(from, edges, 0.8) : b.Chamfer(from, edges, 0.8));
        Assert.Null(Fault(from, made, 0.8, round), what);
        Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-7, what + ": volume");
        return made;
    }

    /// <summary>
    /// A flat wall of a slot or pocket cut into four of the list's bodies, every edge of it picked: inside edges
    /// where it meets the other walls and one or two outside edges where the slot comes out through a flat side.
    /// Declined until v134 ("one outside edge and one inside edge meet at a corner"). Each corner where one of
    /// each meets is made as MixedCornerTests.FlushWithOneSide has it (BrepKernel.FlushCorners): the outside round
    /// whole, and the inside round following the arc that round leaves on the wall, as a ring cut off level with
    /// the side. By hand, from the body with only the inside edges rounded: each outside round takes the corner
    /// piece a ball leaves, (1 - pi/4) of 0.8 squared, along the whole of its edge; and at each such corner the
    /// inside round is 0.8 shorter and has the cut ring instead (MixedCornerTests.CutRing, 0.26167 of 0.8 cubed).
    /// (v134 made these with the outside round stopped short at a flat end; one rule since v135.
    /// OpenCascade puts a three-sided patch of its own fitting at each such corner, which takes 0.8 off the edge
    /// beside it that was not picked where the rolled ring takes 0.586: its bodies are 0.023 mm3 larger for each
    /// corner on the two blocks, and it fails on the tapered oval.)
    /// </summary>
    [Test]
    public static void AnInsideRoundFollowsTheOutsideRoundItMeets()
    {
        var b = K.Brep;
        const double r = 0.8;
        foreach (var (bodyNumber, pick, volume) in new[] { (80, 2, 2970.425758), (93, 2, 4406.991891), (106, 2, 21859.420335), (119, 2, 22200.340172) })
        {
            var (body, edges, name) = Case(bodyNumber, pick);
            var all = body.Edges();
            var inside = edges.Where(i => !Blend.Corner(all[i], Rolling.Between(body, all[i])).Convex).ToList();
            double byHand = b.MassProperties(b.Fillet(body, inside, r)).Volume, piece = (1 - Math.PI / 4) * r * r;
            foreach (int i in edges.Except(inside))
            {
                int corners = new[] { all[i].V0, all[i].V1 }.Count(v => inside.Any(j => ReferenceEquals(all[j].V0, v) || ReferenceEquals(all[j].V1, v)));
                byHand += -piece * Vec3d.Distance(all[i].V0.P, all[i].V1.P) + corners * (MixedCornerTests.CutRing(r) - piece * r);
            }
            var made = Does(bodyNumber, pick, true, volume);
            Assert.Near(byHand, b.MassProperties(made).Volume, 2e-5, name + ": volume by hand");
            // (No flat end: every flat face lies in the plane of one of the body's own.)
            static (Vec3d N, double D) PlaneOf(PlaneSurface p) { var n = Vec3d.Cross(p.X, p.Y).Normalized(); return (n, Vec3d.Dot(n, p.O)); }
            var old = body.Faces.Select(f => f.Surface).OfType<PlaneSurface>().Select(PlaneOf).ToList();
            Assert.Equal(0, made.Faces.Select(f => f.Surface).OfType<PlaneSurface>().Select(PlaneOf)
                .Count(x => !old.Any(y => (Vec3d.Distance(x.N, y.N) < 1e-9 && Math.Abs(x.D - y.D) < 1e-7) || (Vec3d.Distance(x.N, -y.N) < 1e-9 && Math.Abs(x.D + y.D) < 1e-7))), name + ": no flat end");
        }
    }

    /// <summary>
    /// The list's chamfers where one outside edge and one inside edge meet at a corner, all the edges straight and
    /// the faces flat: a wall of a slot or pocket with every edge of it picked (80.2, 93.2, 106.2, 119.2), the
    /// mouth edge of a hole through a plate with the upright edge it meets (171.3), and a side of a block that
    /// stands on another body, its foot and its three other edges (79.2). Declined until v136. Made as
    /// MixedCornerTests.AnInsideChamferEndsOnTheOutsideChamferItMeets has it (BrepKernel.OutsideFirst): the
    /// outside chamfer whole, the inside chamfer ending on its plane.
    ///
    /// By hand, from the body itself, every corner here being square: a chamfer adds, or takes, 0.8 squared over
    /// 2 along its edge; two of a kind that meet have 0.8 cubed over 3 in common; and where one of each meets,
    /// the inside one loses two thirds of 0.8 cubed to the outside one's plane. (OpenCascade's bodies are not this
    /// shape: on 106.2 it adds 11.1311 where this adds 10.4176, and on 79.2 and 80.2 its own check rejects what
    /// it makes.)
    ///
    /// 66.2 is the same pick on a block 0.756 high: its upright edges are shorter than the chamfer, which is said
    /// now ("does not fit") where it was "not yet" before.
    /// </summary>
    [Test]
    public static void AnInsideChamferEndsOnTheOutsideChamferItMeets()
    {
        var b = K.Brep;
        const double d = 0.8;
        foreach (var (bodyNumber, pick, volume) in new[] { (79, 2, 4692.103953), (80, 2, 2974.941286), (93, 2, 4406.991393), (106, 2, 21864.977116), (119, 2, 22205.241475), (171, 3, 15080.688675) })
        {
            var (body, edges, name) = Case(bodyNumber, pick);
            var all = body.Edges();
            var outside = edges.Where(i => Blend.Corner(all[i], Rolling.Between(body, all[i])).Convex).ToHashSet();
            double byHand = b.MassProperties(body).Volume;
            foreach (int i in edges) byHand += (outside.Contains(i) ? -1 : 1) * d * d / 2 * Vec3d.Distance(all[i].V0.P, all[i].V1.P);
            int mixed = 0;
            foreach (var corner in edges.SelectMany(i => new[] { all[i].V0, all[i].V1 }).Distinct<Vertex>(ReferenceEqualityComparer.Instance))
            {
                var here = edges.Where(i => ReferenceEquals(all[i].V0, corner) || ReferenceEquals(all[i].V1, corner)).ToList();
                if (here.Count < 2) continue;
                Assert.Equal(2, here.Count, name + ": two picked edges at a corner");
                int outer = here.Count(outside.Contains);
                byHand += outer == 2 ? d * d * d / 3 : outer == 0 ? -d * d * d / 3 : -2 * d * d * d / 3;
                if (outer == 1) mixed++;
            }
            Assert.True(mixed > 0, name + ": a corner where one of each meets");
            var made = Does(bodyNumber, pick, false, volume);
            Assert.Near(byHand, b.MassProperties(made).Volume, 1e-6, name + ": volume by hand");
        }
        {
            var (body, edges, name) = Case(66, 2);
            var declined = Assert.Throws<KernelException>(() => b.Chamfer(body, edges, d));
            Assert.True(declined.Message.Contains("The chamfer does not fit"), name + ": " + declined.Message);
        }
    }

    /// <summary>
    /// Rounds on the rims of an oval hollow in a round post (25.3: the hollow's upper rim and the post's own top
    /// rim; 25.4: every edge, which is both rims of each). Declined until v135 for a curve that could not be
    /// followed, and made since then with nothing but OpenCascade's volumes to compare with. Here they are held
    /// against a sum worked out with nothing of the kernel.
    ///
    /// The post is 10 in radius and 30 high; the hollow is an upright oval, 6 by 3.5 and 20 high, closed all
    /// round: its ceiling is 0.0865 under the post's top. A round along a flat rim, where an upright wall meets a
    /// level face, is the same in every section square to the rim: the corner piece a ball of 0.8 leaves. So it
    /// is summed along the rim and, at each place, inwards from the wall: at a distance e from the wall the piece
    /// is 0.8 - root(e (1.6 - e)) high, and the strip at that distance is shorter than the rim itself by the
    /// rim's bend there times e. (Summed over the angle the ball's own radius makes, so that the steps are even
    /// where the piece's height falls away steeply at the wall.) The post's rim loses that, the hollow's rim
    /// gains it: 8.475445 and 4.016158.
    ///
    /// The four rounds do not come near one another. Where the hollow comes nearest the post's side, 0.539 from
    /// it, the top rim's round has taken 0.044 of the 0.0865 above the hollow's ceiling.
    /// </summary>
    [Test]
    public static void RoundsOnTheRimsOfAnOvalHollowInAPost()
    {
        var b = K.Brep;
        const double r = 0.8, post = 10, a = 6, c = 3.5;
        // (What a round takes or adds along a rim that is an oval a by c: a circle when the two are the same.)
        static double Along(double a, double c, double r)
        {
            const int n = 2000;
            double total = 0;
            for (int i = 0; i < n; i++)
            {
                double t = 2 * Math.PI * (i + 0.5) / n, speed = Math.Sqrt(a * a * Math.Sin(t) * Math.Sin(t) + c * c * Math.Cos(t) * Math.Cos(t)), bend = a * c / (speed * speed * speed);
                double section = 0;
                for (int j = 0; j < n; j++)
                {
                    double turn = Math.PI / 2 * (j + 0.5) / n, e = r * (1 - Math.Cos(turn));
                    section += r * (1 - Math.Sin(turn)) * (1 - bend * e) * r * Math.Sin(turn);
                }
                total += section * (Math.PI / 2 / n) * speed;
            }
            return total * (2 * Math.PI / n);
        }
        double outer = Along(post, post, r), inner = Along(a, c, r);
        Assert.Near(8.475445, outer, 1e-6, "the post's rim, summed");
        Assert.Near(4.016158, inner, 1e-6, "the hollow's rim, summed");
        foreach (var (pick, volume, rims) in new[] { (3, 8100.849759, 1), (4, 8096.390471, 2) })
        {
            var (body, edges, name) = Case(25, pick);
            // (The body is what it is taken to be: the post less the hollow, the hollow's rims 6 by 3.5.)
            double whole = Math.PI * post * post * 30 - Math.PI * a * c * 20;
            Assert.Near(whole, b.MassProperties(body).Volume, 1e-6, name + ": the body's volume");
            var ovals = body.Edges().Select(e => e.Curve).OfType<Ellipse3>().Where(e => !e.IsCircle(out _)).ToList();
            Assert.Equal(2, ovals.Count, name + ": the hollow's two rims");
            Assert.True(ovals.All(e => Math.Abs(Math.Max(e.A.Length, e.B.Length) - a) < 1e-9 && Math.Abs(Math.Min(e.A.Length, e.B.Length) - c) < 1e-9), name + ": the hollow's rims are 6 by 3.5");
            var made = Does(25, pick, true, volume);
            Assert.Near(whole - rims * outer + rims * inner, b.MassProperties(made).Volume, 2e-5, name + ": volume, summed by hand");
        }
    }

    /// <summary>
    /// A round whose end comes to an edge that is a fitted curve (167.1). An oval post stands through the bead of
    /// the knob and out of the knob's round post below it; the upright inside edge between the two posts is
    /// rounded. At the top the round runs into the bead, and its end comes to the edge the oval has with the
    /// bead, a curve fitted to that cut within the bodies' tolerance. The end was held to lie on that edge more
    /// closely than the edge itself lies on the cut, was taken to be off the bead's face, and the round was
    /// declined ("does not run out cleanly"). By hand: both posts are upright, so the round is the same in every
    /// level section, the piece between the round post, the oval and a circle of 0.8 touching both; it starts
    /// flat, level with the oval's bottom, and ends under the bead, whose height above the knob's shoulder at a
    /// distance d from the axis is 6 - root(36 - (d - 8) squared). That is summed here along rays from the
    /// circle's centre. (OpenCascade's own round adds 0.0609 where this adds 0.0603; its ends are its own.)
    /// </summary>
    [Test]
    public static void ARoundEndsOnAnEdgeFittedToACut()
    {
        var b = K.Brep;
        const double r = 0.8;
        var (body, edges, name) = Case(167, 1);
        var edge = body.Edges()[edges[0]];
        var oval = Rolling.Between(body, edge).Select(x => x.F.Surface).OfType<CylinderSurface>().Single(c => !c.TryRound(out _, out _));
        double bottom = Math.Min(edge.V0.P.Z, edge.V1.P.Z), a = oval.A.Length, across = oval.B.Length;
        Vec2d corner = new(edge.V0.P.X, edge.V0.P.Y), middle = new(oval.O.X, oval.O.Y), ea = new Vec2d(oval.A.X, oval.A.Y) / a, eb = new Vec2d(oval.B.X, oval.B.Y) / across;
        Vec2d OnOval(double t) => middle + ea * (a * Math.Cos(t)) + eb * (across * Math.Sin(t));
        // (How far a point is outside the oval, and the oval's nearest point.)
        (double Far, Vec2d Foot) FromOval(Vec2d p)
        {
            double best = 0, least = double.MaxValue;
            for (int k = 0; k < 3600; k++) { double t = k * Math.PI / 1800, d = (p - OnOval(t)).Length; if (d < least) { least = d; best = t; } }
            double low = best - Math.PI / 1800, high = best + Math.PI / 1800;
            for (int it = 0; it < 200; it++) { double m1 = low + (high - low) * 0.381966, m2 = low + (high - low) * 0.618034; if ((p - OnOval(m1)).Length < (p - OnOval(m2)).Length) high = m2; else low = m1; }
            return ((p - OnOval(0.5 * (low + high))).Length, OnOval(0.5 * (low + high)));
        }
        // The circle's centre: 8.8 from the knob's axis and 0.8 from the oval, on the side of the corner where the two posts part.
        Vec2d Centre(double angle) => new Vec2d(Math.Cos(angle), Math.Sin(angle)) * (8 + r);
        double at = Math.Atan2(corner.Y, corner.X), way = FromOval(Centre(at + 0.05)).Far > FromOval(Centre(at - 0.05)).Far ? 1 : -1, near = at, far = at + way * 0.4;
        Assert.True(FromOval(Centre(near)).Far < r && FromOval(Centre(far)).Far > r, name + ": the circle's centre lies between");
        for (int it = 0; it < 200; it++) { double m = 0.5 * (near + far); if (FromOval(Centre(m)).Far < r) near = m; else far = m; }
        Vec2d centre = Centre(0.5 * (near + far)), onPost = centre * (8 / (8 + r)), onOval = FromOval(centre).Foot;
        double from = Math.Atan2(onPost.Y - centre.Y, onPost.X - centre.X), sweep = MathX.WrapAngle(Math.Atan2(onOval.Y - centre.Y, onOval.X - centre.X) - from);
        if (sweep > Math.PI) sweep -= MathX.TwoPi;
        double byHand = 0;
        const int rays = 4000, steps = 400;
        for (int i = 0; i < rays; i++)
        {
            double angle = from + sweep * (i + 0.5) / rays;
            var d = new Vec2d(Math.Cos(angle), Math.Sin(angle));
            // Out from the circle to the round post or the oval, whichever the ray comes to first.
            double half = Vec2d.Dot(centre, d), toPost = -half - Math.Sqrt(half * half - (Vec2d.Dot(centre, centre) - 64));
            double ux = Vec2d.Dot(centre - middle, ea) / a, uy = Vec2d.Dot(centre - middle, eb) / across, dx = Vec2d.Dot(d, ea) / a, dy = Vec2d.Dot(d, eb) / across;
            double qa = dx * dx + dy * dy, qb = ux * dx + uy * dy, toOval = (-qb - Math.Sqrt(qb * qb - qa * (ux * ux + uy * uy - 1))) / qa;
            double reach = Math.Min(double.IsNaN(toPost) ? double.MaxValue : toPost, double.IsNaN(toOval) ? double.MaxValue : toOval), sum = 0;
            Assert.True(reach >= r && reach < 2 * r, name + ": a ray from the circle's centre ends on one of the posts");
            for (int j = 0; j < steps; j++)
            {
                double t = r + (reach - r) * (j + 0.5) / steps, out_ = (centre + d * t).Length - 8;
                sum += (6 - Math.Sqrt(36 - out_ * out_) - bottom) * t;
            }
            byHand += sum * (reach - r) / steps;
        }
        byHand *= Math.Abs(sweep) / rays;
        var made = Does(167, 1, true, 8446.827523);
        Assert.Near(byHand, b.MassProperties(made).Volume - b.MassProperties(body).Volume, 2e-6, name + ": what the round adds, by hand");
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
        using var closing = occ;
        var handed = occ.Deserialize(b.ToOpenCascade(made));
        Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the body ({problem})");
        Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-7, name + ": volume as OpenCascade measures it");
    }

    /// <summary>
    /// A round whose end lies on the floor of a thread's groove (131.1). A block stands in the side of the threaded
    /// shaft, one corner of it out through a flank of the thread; the short inside edge between that flank and
    /// the block's side is rounded. At one end the round runs into the shaft, on the floor of the groove. That
    /// floor winds round the shaft, and its outline is drawn two turns on from where the shaft's surface answers
    /// for a place on it; looked for one turn either way only, every place of the round's end was taken to lie
    /// off the floor, the flat top of the block, 13 mm away, was taken in as the face it had passed onto, and
    /// the round was declined ("does not run out cleanly"). At the other end the block's side stops at the
    /// block's upright edge, and the round is cut off level with the block's other side.
    ///
    /// By hand, with nothing of the rolling: the ball's centre is put down at 800 places, 0.8 in front of the
    /// block's side and 0.8 from the flank; at each, what the round adds lies in the plane square to the centre's
    /// path, between the two directions to where the ball touches, from the ball out to the block's side or the
    /// flank. Summed along rays from the centre, each only where it is outside the shaft and behind the block's
    /// other side, and each little piece counted for as far as it moves when the centre does. That comes to
    /// 0.18340 (to a few hundred-thousandths, by its own fineness); the round adds 0.183406. OpenCascade's own
    /// adds 0.1827: its ends are its own.
    /// </summary>
    [Test]
    public static void ARoundEndsOnTheFloorOfAThreadsGroove()
    {
        var b = K.Brep;
        const double r = 0.8;
        var (body, edges, name) = Case(131, 1);
        var edge = body.Edges()[edges[0]];
        var between = Rolling.Between(body, edge);
        var flank = between.Select(x => x.F).Single(f => f.Surface is not PlaneSurface);
        var side = between.Select(x => x.F).Single(f => f.Surface is PlaneSurface);
        double x0 = edge.V0.P.X, y1 = Math.Min(edge.V0.P.Y, edge.V1.P.Y), shaft = Math.Sqrt(edge.V0.P.X * edge.V0.P.X + Math.Max(edge.V0.P.Y, edge.V1.P.Y) * Math.Max(edge.V0.P.Y, edge.V1.P.Y));
        const int ns = 800, nphi = 120;
        var s0 = flank.Surface;
        // How far a point is from the flank (in the open: more than nothing), and the nearest place of the flank.
        (double D, Vec3d Foot, Vec2d Uv) From(Vec3d p, Vec2d guess)
        {
            var uv = s0.Inverse(p, guess);
            for (int it = 0; it < 20; it++)
            {
                s0.Eval(uv.X, uv.Y, out var q, out var su, out var sv);
                double a = Vec3d.Dot(su, su), bb = Vec3d.Dot(su, sv), c = Vec3d.Dot(sv, sv), f = Vec3d.Dot(p - q, su), g = Vec3d.Dot(p - q, sv), det = a * c - bb * bb;
                if (!(Math.Abs(det) > 1e-14 * a * c)) break;
                var step = new Vec2d((f * c - g * bb) / det, (g * a - f * bb) / det);
                uv = new Vec2d(uv.X + step.X, uv.Y + step.Y);
                if (Math.Abs(step.X) + Math.Abs(step.Y) < 1e-14) break;
            }
            var foot = s0.At(uv.X, uv.Y);
            var n = flank.Outward(uv.X, uv.Y).Normalized();
            return (Vec3d.Dot(p - foot, n), foot, uv);
        }
        var mid = edge.At(0.5 * (edge.T0 + edge.T1));
        var uv0 = s0.Inverse(mid, new Vec2d(double.NaN, double.NaN));
        double xc = x0 - r;
        // The ball's centre at a given y: r in front of the block's side, and at the height that puts it r from the flank.
        double zGuess = mid.Z + r;
        (Vec3d C, Vec3d A, Vec2d Uv)? Centre(double y, ref double z, ref Vec2d uv)
        {
            double za = z, fa = From(new Vec3d(xc, y, za), uv).D - r, zb = z + 1e-3, fb = From(new Vec3d(xc, y, zb), uv).D - r;
            for (int it = 0; it < 60 && Math.Abs(fb) > 1e-13; it++)
            {
                if (fb == fa) return null;
                double zn = zb - fb * (zb - za) / (fb - fa);
                (za, fa) = (zb, fb); zb = zn; fb = From(new Vec3d(xc, y, zb), uv).D - r;
            }
            if (!(Math.Abs(fb) < 1e-10)) return null;
            z = zb;
            var got = From(new Vec3d(xc, y, zb), uv);
            uv = got.Uv;
            return (new Vec3d(xc, y, zb), got.Foot, got.Uv);
        }
        double ya = -4.9, yb = y1 - 0.7, h = (yb - ya) / ns;
        // Centres at every half step, walked out from the middle of the edge both ways.
        var cs = new (Vec3d C, Vec3d A, Vec2d Uv)?[2 * ns + 1];
        int start = (int)Math.Round((mid.Y - ya) / (h / 2));
        { double z = zGuess; var uv = uv0; for (int i = start; i <= 2 * ns; i++) { cs[i] = Centre(ya + i * h / 2, ref z, ref uv); if (cs[i] == null) break; } }
        { double z = zGuess; var uv = uv0; for (int i = start; i >= 0; i--) { cs[i] = Centre(ya + i * h / 2, ref z, ref uv); if (cs[i] == null) break; } }
        double total = 0;
        for (int k = 0; k < ns; k++)
        {
            int i = 2 * k + 1;
            if (cs[i] is not { } here || cs[i - 1] is not { } before || cs[i + 1] is not { } after) continue;
            Vec3d c = here.C, d1 = (after.C - before.C) / h, d2 = (after.C - c * 2 + before.C) / (h * h / 4);
            double speed = d1.Length;
            Vec3d T = d1 / speed, kappa = (d2 - T * Vec3d.Dot(d2, T)) / (speed * speed);
            Vec3d da = (here.A - c) / r, db = new Vec3d(1, 0, 0);
            da = (da - T * Vec3d.Dot(da, T)).Normalized(); db = (db - T * Vec3d.Dot(db, T)).Normalized();
            double psi = Math.Acos(Math.Clamp(Vec3d.Dot(da, db), -1, 1)), sum = 0;
            for (int j = 0; j < nphi; j++)
            {
                double phi = psi * (j + 0.5) / nphi;
                Vec3d d = (da * Math.Sin(psi - phi) + db * Math.Sin(phi)) / Math.Sin(psi);
                double top = d.X > 1e-12 ? r / d.X : double.MaxValue;
                // Out to the block's side, or to the flank, whichever the ray comes to first.
                double ra = r / Math.Max(1e-9, Vec3d.Dot(d, da)), rb = ra * 1.001;
                var uv = here.Uv;
                double fa = From(c + d * ra, uv).D, fb = From(c + d * rb, uv).D;
                for (int it = 0; it < 40 && Math.Abs(fb) > 1e-13 && fb != fa; it++) { double rn = rb - fb * (rb - ra) / (fb - fa); (ra, fa) = (rb, fb); rb = rn; fb = From(c + d * rb, uv).D; }
                if (Math.Abs(fb) < 1e-9 && rb > r) top = Math.Min(top, rb);
                if (top == double.MaxValue) continue;
                // Of that, what is outside the shaft and behind the block's other side.
                var cuts = new List<double> { r, top };
                if (Math.Abs(d.Y) > 1e-14) cuts.Add((y1 - c.Y) / d.Y);
                double qa = d.X * d.X + d.Y * d.Y, qb = c.X * d.X + c.Y * d.Y, qc = c.X * c.X + c.Y * c.Y - shaft * shaft, disc = qb * qb - qa * qc;
                if (qa > 1e-14 && disc > 0) { cuts.Add((-qb - Math.Sqrt(disc)) / qa); cuts.Add((-qb + Math.Sqrt(disc)) / qa); }
                cuts = cuts.Where(x => x >= r && x <= top).Distinct().OrderBy(x => x).ToList();
                double kd = Vec3d.Dot(kappa, d);
                for (int m = 0; m + 1 < cuts.Count; m++)
                {
                    double lo = cuts[m], hi = cuts[m + 1], at = 0.5 * (lo + hi);
                    var q = c + d * at;
                    if (!(q.Y > y1) || !(q.X * q.X + q.Y * q.Y > shaft * shaft)) continue;
                    sum += (hi * hi - lo * lo) / 2 - kd * (hi * hi * hi - lo * lo * lo) / 3;
                }
            }
            total += sum * psi / nphi * speed * Math.Abs(h);
        }
        var made = Does(131, 1, true, 8113.073293);
        Assert.Near(total, b.MassProperties(made).Volume - b.MassProperties(body).Volume, 5e-5, name + ": what the round adds, by hand");
        if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) return;
        using var closing = occ;
        var handed = occ.Deserialize(b.ToOpenCascade(made));
        Assert.True(occ.IsValid(handed, out var problem), $"{name}: OpenCascade finds fault with the body ({problem})");
        Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-7, name + ": volume as OpenCascade measures it");
    }

    [Test]
    public static void EdgesWithNoCornerAreLeftOutOfWhatWasPicked()
    {
        var b = K.Brep;
        // Every edge of a block with a round hole through it: the hole's seam is among them, and has nothing to
        // round. So is, on a slot plate, each edge where a flat side runs into a round end.
        Does(4, 3, true, 22886.162598); Does(4, 3, false, 22877.029857);
        Does(12, 4, true, 22824.766842); Does(12, 4, false, 22760.292168);
        // Picked alone, such an edge is nothing to do, and that is what is said.
        var (plate, _, _) = Case(65, 0);
        var all = plate.Edges();
        int smooth = all.FindIndex(e => e.Curve is Line3 && Rolling.Between(plate, e) is { Count: 2 } two && two.Any(x => x.F.Surface is CylinderSurface) && two.Any(x => x.F.Surface is PlaneSurface)
            && Math.Abs(Vec3d.Dot(two[0].F.Surface.Normal(two[0].C.Pcurve.At(e.T0).X, two[0].C.Pcurve.At(e.T0).Y).Normalized(), two[1].F.Surface.Normal(two[1].C.Pcurve.At(e.T0).X, two[1].C.Pcurve.At(e.T0).Y).Normalized())) > 1 - 1e-12);
        Assert.True(smooth >= 0, "the slot plate has an edge where a flat side runs into a round end");
        var nothing = Assert.Throws<KernelException>(() => b.Fillet(plate, new[] { smooth }, 0.8));
        Assert.True(nothing.Message.Contains("nothing to do"), nothing.Message);
        nothing = Assert.Throws<KernelException>(() => b.Chamfer(plate, new[] { smooth }, 0.8));
        Assert.True(nothing.Message.Contains("nothing to do"), nothing.Message);
        // With an edge that does have a corner, it is as if that edge had been picked alone.
        int sharp = all.FindIndex(e => e.Curve is Line3 && Rolling.Between(plate, e) is { Count: 2 } two && two.All(x => x.F.Surface is PlaneSurface));
        Assert.True(sharp >= 0);
        Assert.RelNear(b.MassProperties(b.Fillet(plate, new[] { sharp }, 0.8)).Volume, b.MassProperties(b.Fillet(plate, new[] { smooth, sharp }, 0.8)).Volume, 1e-12);
    }

    /// <summary>
    /// Along a chain of edges the run passes from one face to the next on a side, and the line the ball leaves on
    /// that side crosses the edge between the two faces. Where that edge lies in the plane of the ball's arc (the
    /// upright edges of an extruded outline) it is crossed at the corner itself. The flank of a thread is made in
    /// pieces that join along straight lines through the axis; the ball rolled along the thread's edge leans with
    /// the thread and touches such a line a hundredth of a millimetre along the run from the corner. Each side is
    /// now divided where its own edge is crossed, a ball between the corner and that place is taken to touch the
    /// face it does touch, and two divisions a few thousandths of a millimetre apart (the flank's and the groove
    /// floor's, at the bottom of the thread) leave a short stretch of round between them.
    /// </summary>
    [Test]
    public static void ARoundPassesFromFaceToFaceAlongAThread()
    {
        var b = K.Brep;
        // The thread's outer edge, all seven turns of it (one edge picked: the rest of the chain runs on smoothly).
        var round = Does(130, 0, true, 7964.285960);
        var chamfer = Does(130, 0, false, 7957.768582);
        // (OpenCascade's volumes for the two: within a hundred-thousandth, which is how closely it follows a thread.)
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                var (shaft, edges, name) = Case(130, 0);
                var theirs = occ.Deserialize(b.ToOpenCascade(shaft));
                Assert.RelNear(occ.MassProperties(occ.Fillet(theirs, edges, 0.8)).Volume, b.MassProperties(round).Volume, 5e-6, name + ", round");
                Assert.RelNear(occ.MassProperties(occ.Chamfer(theirs, edges, 0.8)).Volume, b.MassProperties(chamfer).Volume, 5e-6, name + ", chamfer");
            }
        // The edges of a face of the thread, at the groove's floor among them: two divisions close together.
        Does(130, 2, false, 8067.839438);
        // The same along curves fitted to a cut: a ring joined to a ring, a block with a ring cut out of a hole in it.
        Does(61, 2, true, 7921.437062);
        Does(153, 3, true, 21153.991356); Does(153, 3, false, 21144.043178);
        // A corner on an edge that is itself a fitted curve lies as close to it as the curve lies to the cut.
        Does(163, 1, true, 8517.840912); Does(163, 1, false, 8526.196059);
    }

    /// <summary>
    /// A round is made in stretches, divided at each corner along its run and where its line on a face crosses
    /// that face's seam, and the curve in which it runs out through the face across its end was looked for on the
    /// last stretch alone. A post standing through a ball near the ball's pole, rounded where the two meet: the
    /// edge comes up to the post's flat end almost along it, the round leaves the body there at a slant, and that
    /// curve reaches back past the last division. The division is then taken out and the round's face there is one
    /// stretch (with a corner part way along its side, where a seam or the edge between two faces has to end).
    /// </summary>
    [Test]
    public static void ARoundRunsOutPastADivisionNearItsEnd()
    {
        var b = K.Brep;
        var round = Does(29, 0, true, 7360.099571);
        Does(29, 0, false, 7364.438281);
        // (OpenCascade's round is a fitted surface up to 0.0006 mm off the ball's: its volume agrees to that.)
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                var (ball, edges, name) = Case(29, 0);
                Assert.RelNear(occ.MassProperties(occ.Fillet(occ.Deserialize(b.ToOpenCascade(ball)), edges, 0.8)).Volume, b.MassProperties(round).Volume, 1e-6, name);
            }
        // (One face for the whole round, where there were two stretches.)
        Assert.Equal(1, round.Faces.Count(f => f.Surface is LoftSurface), "the round's faces");
    }

    /// <summary>
    /// The exact way's tool has to run on past the face across an edge's end and be clear of it: where it is not,
    /// that is said of the tool, not of the body, and the rolled way is tried as it is for what the exact way
    /// cannot do at all. A chamfer along the foot of a cone standing in a hollow block, with two other edges.
    /// </summary>
    [Test]
    public static void AChamferTheExactToolIsTooLargeForIsRolled()
    {
        var b = K.Brep;
        var made = Does(176, 3, false, 16254.180637);
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                var (block, edges, name) = Case(176, 3);
                Assert.RelNear(occ.MassProperties(occ.Chamfer(occ.Deserialize(b.ToOpenCascade(block)), edges, 0.8)).Volume, b.MassProperties(made).Volume, 1e-8, name);
            }
    }

    /// <summary>
    /// A knob with a flat top and a bead round it (a ring's tube, touching the top along a circle), and a tapered
    /// hole up through both: the hole's rim runs along the top, onto the bead and back. The top and the bead have
    /// the one tangent plane where they join but bend differently beyond it, and the join crosses the rim at a
    /// slant: a ball rolled round the rim passes from the one to the other a tenth of a millimetre after the
    /// corner at one end and before the corner at the other. In between it is on one edge and touches the face
    /// beside the next. It is followed there (the join is cut back to where the ball touches it), and the round, or
    /// the chamfer, is one closed band round the rim.
    /// </summary>
    [Test]
    public static void ARoundPassesOntoAFaceThatBendsDifferently()
    {
        var b = K.Brep;
        var round = Does(164, 3, true, 7411.172929);
        Does(164, 3, false, 7403.293405);
        // (Three stretches: divided where each of the two joins is met and where the hole's seam is crossed.)
        Assert.Equal(3, round.Faces.Count(f => f.Surface is LoftSurface), "the round's faces");
        // (No edge is left ending at the rim's old corners: the join between the top and the bead ends on the round.)
        var (knob, edges, name) = Case(164, 3);
        var rim = edges.Select(i => knob.Edges()[i]).ToList();
        foreach (var corner in rim.SelectMany(e => new[] { e.V0.P, e.V1.P }))
            Assert.True(round.Edges().All(e => Vec3d.Distance(e.V0.P, corner) > 1e-3 && Vec3d.Distance(e.V1.P, corner) > 1e-3), name + ": an edge still ends at the rim");
        // The same rim picked with the rest of the top's outline.
        round = Does(163, 2, true, 8513.210203);
        Does(163, 2, false, 8514.599893);
        // OpenCascade's round there is a fitted surface up to 0.0003 mm off the ball's. Its body is measured here by
        // the Tarazed kernel, read back from a STEP file: OpenCascade's own figure for the volume of a body with such
        // faces is out in the fifth place (0.15 cubic millimetres here, and by another amount once read back).
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                (knob, edges, name) = Case(163, 2);
                string path = Path.Combine(Path.GetTempPath(), $"tarazed-blend-{Guid.NewGuid():N}.step");
                try
                {
                    occ.ExportStep(path, new[] { new ExportItem("made", occ.Fillet(occ.Deserialize(b.ToOpenCascade(knob)), edges, 0.8), null, Mat4d.Identity) });
                    var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                    Assert.True(read.Count == 1 && read[0].Shape is BrepShape, name + ": OpenCascade's round read back");
                    Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(round).Volume, 1e-6, name);
                }
                finally { File.Delete(path); }
            }
    }

    /// <summary>
    /// The third round of a corner, made after the other two. A block whose four top edges were rounded has at
    /// each top corner the line in which two of those rounds meet: it carries on from the block's upright edge and
    /// ends on the top face as no corner at all. With every edge picked, each upright edge and its line are rolled
    /// as one run (the exact way has no form for the line), out through the bottom face. Then the bottom edges,
    /// each as what is left of it. The first to come to a corner crosses the upright round there, in a line across
    /// the corner. The second finds two rounds in its corner, one for each of its faces to run into: it ends on
    /// the ball that lies in the corner, the two other rounds are cut back to the arcs in which that ball lies in
    /// them, and the corner is a piece of the ball (until v113 this was refused as an edge that ends where its
    /// two faces run into each other smoothly, for all eleven bodies made of this block).
    ///
    /// Checked on the block by itself: four pieces of a ball of the round's size, each centred where the three
    /// edges' balls are one and with three sides; the volume is that of the same block with only the upright runs
    /// rounded, less what rounding the bottom takes from it, (1 - π/4) r² along each straight stretch and π r³/12
    /// at each corner; and OpenCascade's body, measured by the Tarazed kernel, has that volume to 3 parts in ten
    /// million (its narrowing rounds are fitted surfaces up to 0.002 mm off the ball's). Then two of the other
    /// ten, by their volumes.
    /// </summary>
    [Test]
    public static void TheThirdRoundOfACornerEndsOnTheBallInIt()
    {
        var b = K.Brep;
        const double r = 0.8;
        var made = Does(117, 4, true, 23710.676259);
        var balls = made.Faces.Where(f => f.Surface is SphereSurface).ToList();
        Assert.Equal(4, balls.Count, "pieces of a ball");
        foreach (var ball in balls)
        {
            var surface = (SphereSurface)ball.Surface;
            Assert.True(surface.TryRound(out double radius) && Math.Abs(radius - r) < 1e-9, "a ball of the round's size");
            Assert.True(Math.Abs(Math.Abs(surface.O.X) - (20 - r)) < 1e-9 && Math.Abs(Math.Abs(surface.O.Y) - (15 - r)) < 1e-9 && Math.Abs(surface.O.Z - (-10 + r)) < 1e-9, $"the ball's centre, {surface.O}");
            Assert.Equal(3, ball.Loops.Sum(l => l.Coedges.Count), "sides of a piece of the ball");
        }
        var (block, edges, name) = Case(117, 4);
        var uprights = b.Fillet(block, BlendCases.Pick(block, m => Math.Abs(Math.Abs(m.X) - 20) < 1e-6 && Math.Abs(Math.Abs(m.Y) - 15) < 1e-6), r);
        double bottom = (1 - Math.PI / 4) * r * r * (2 * (40 - 2 * r) + 2 * (30 - 2 * r)) + 4 * Math.PI * r * r * r / 12;
        Assert.Near(b.MassProperties(uprights).Volume - bottom, b.MassProperties(made).Volume, 1e-6, name + ": volume");
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                string path = Path.Combine(Path.GetTempPath(), $"tarazed-blend-{Guid.NewGuid():N}.step");
                try
                {
                    occ.ExportStep(path, new[] { new ExportItem("made", occ.Fillet(occ.Deserialize(b.ToOpenCascade(block)), edges, r), null, Mat4d.Identity) });
                    var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                    Assert.True(read.Count == 1 && read[0].Shape is BrepShape, name + ": OpenCascade's round read back");
                    Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, 1e-6, name);
                }
                finally { File.Delete(path); }
            }
        // With a block joined on (its own corners are balls of the exact way's) and with a ring cut out.
        Assert.Equal(8, Does(118, 4, true, 23893.948169).Faces.Count(f => f.Surface is SphereSurface), "pieces of a ball, with a block joined on");
        Does(126, 4, true, 23713.564400);
    }

    /// <summary>
    /// The corners of two bores that overlap: a plate drilled twice, every edge rounded (147.4). At each end of the
    /// straight ridge between the bores two rims and the ridge meet, three outside edges at a corner whose faces (the
    /// plate's face and the two bores' walls) are not square to one another: 57 degrees between the walls at the
    /// ridge. The corner is a piece of the ball that touches all three faces, three-sided, as a block's corner is
    /// (TheThirdRoundOfACornerEndsOnTheBallInIt): rolled one after another, the ridge's round comes last and ends on
    /// that ball. (Rolled as soon as the first rim's round had cut it back, the ridge's round ran out through the
    /// plate's face across the second rim short of where the first rim's round comes to it, and the second rim's
    /// round then found no way out: refused until v191.)
    ///
    /// Held to a figure worked out without the kernel. Every edge of the plate is an outside edge, so its rounds of
    /// radius r are the plate opened by a ball of r: every ball of that size that fits in it. The balls' centres
    /// fill the plate's outline eroded by r (the rectangle 2r smaller each way less the two discs grown by r) between
    /// the levels r inside the faces, so each level of the rounded plate is that outline grown by the radius of the
    /// ball's section there. Grown by p, a region with one hole has area A + L·p (Steiner's formula: the corners'
    /// and the arcs' p² terms add up to the boundary's whole turning, once round the outside and once back round the
    /// hole, nothing). So the volume is 2(h − r)(A + L·r) + 2(A·r + L·π r²/4), A and L the eroded outline's area and
    /// boundary length. OpenCascade's body has the same volume to the four places it is recorded with (20474.2154).
    /// </summary>
    [Test]
    public static void TheCornerOfTwoOverlappingBoresAndTheirRidgeIsAPieceOfTheBall()
    {
        const double r = 0.8, h = 10;
        var (plate, _, name) = Case(147, 4);
        var bores = plate.Faces.Select(f => f.Surface).OfType<CylinderSurface>().ToList();
        Assert.Equal(2, bores.Count, name + ": two bores");
        var (c1, r1) = (new Vec2d(bores[0].O.X, bores[0].O.Y), bores[0].A.Length);
        var (c2, r2) = (new Vec2d(bores[1].O.X, bores[1].O.Y), bores[1].A.Length);
        // The eroded outline: a 38.4 by 28.4 rectangle less the union of the discs grown by r.
        double d = (c1 - c2).Length, g1 = r1 + r, g2 = r2 + r;
        double a1 = Math.Acos((d * d + g1 * g1 - g2 * g2) / (2 * d * g1)), a2 = Math.Acos((d * d + g2 * g2 - g1 * g1) / (2 * d * g2));
        double lens = g1 * g1 * (a1 - Math.Sin(2 * a1) / 2) + g2 * g2 * (a2 - Math.Sin(2 * a2) / 2);
        double w = 40 - 2 * r, l = 30 - 2 * r;
        double area = w * l - (Math.PI * (g1 * g1 + g2 * g2) - lens), length = 2 * (w + l) + g1 * (2 * Math.PI - 2 * a1) + g2 * (2 * Math.PI - 2 * a2);
        double figure = 2 * (h - r) * (area + length * r) + 2 * (area * r + length * Math.PI * r * r / 4);
        var made = Does(147, 4, true, figure);
        Assert.RelNear(figure, K.Brep.MassProperties(made).Volume, 1e-9, name + ": the plate opened by the ball");
        // The four corners at the ridges' ends: each a three-sided piece of a ball of the round's size whose centre
        // is r inside the plate's face and r out from each bore's wall.
        var corners = made.Faces.Where(f => f.Surface is SphereSurface && f.Loops.Sum(x => x.Coedges.Count) == 3).ToList();
        Assert.Equal(4, corners.Count, name + ": three-sided pieces of a ball");
        foreach (var corner in corners)
        {
            var ball = (SphereSurface)corner.Surface;
            Assert.True(ball.TryRound(out double radius) && Math.Abs(radius - r) < 1e-9, "a ball of the round's size");
            var o = new Vec2d(ball.O.X, ball.O.Y);
            Assert.True(Math.Abs(Math.Abs(ball.O.Z) - (h - r)) < 1e-9 && Math.Abs((o - c1).Length - g1) < 1e-9 && Math.Abs((o - c2).Length - g2) < 1e-9, $"{name}: the ball touches the face and both bores, {ball.O}");
        }
    }

    /// <summary>
    /// A round between two faces that meet at a sharp angle lies far out on them: a post with a hole cut through
    /// it near its side, the upright edge where the hole's wall comes out through the post's, 23 degrees between
    /// them. A ball of 0.8 touches each wall 4 mm from that edge. Where the round runs out through the flat end of
    /// the cut, its end comes to the post's rim there 4 mm before the rim's own corner, on the rim carried on
    /// past it. An edge was let run on four times the radius at most, 3.2 mm, and this was refused as an edge
    /// that the round does not end on; it is let run on four times as far as the round reaches from its edge.
    /// OpenCascade's body, measured by the Tarazed kernel, has the same volume.
    /// </summary>
    [Test]
    public static void ARoundBetweenFacesAtASharpAngleRunsOutAsFarAsItReaches()
    {
        var b = K.Brep;
        var made = Does(17, 3, true, 7946.548627);
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                var (post, edges, name) = Case(17, 3);
                string path = Path.Combine(Path.GetTempPath(), $"tarazed-blend-{Guid.NewGuid():N}.step");
                try
                {
                    occ.ExportStep(path, new[] { new ExportItem("made", occ.Fillet(occ.Deserialize(b.ToOpenCascade(post)), edges, 0.8), null, Mat4d.Identity) });
                    var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                    Assert.True(read.Count == 1 && read[0].Shape is BrepShape, name + ": OpenCascade's round read back");
                    Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, 1e-7, name);
                }
                finally { File.Delete(path); }
            }
    }

    /// <summary>
    /// The edges of a corner rounded one after another, each as a feature of its own with the same radius, come to
    /// what rounding them together gives. The first round leaves an arc of its own radius on each face it ends on;
    /// the next edge carries on along that arc into the third edge, so the second round takes all three, and along
    /// the arc it reaches the arc's own middle exactly: a piece of a ball. (Refused until v114 as reaching the
    /// middle of the round face.) Tried from each of the corner's three edges, and with the third edge asked for
    /// after the second, when nothing is left of it to pick.
    /// </summary>
    [Test]
    public static void ACornersEdgesRoundedOneAfterAnotherComeToTheSameBall()
    {
        var b = K.Brep;
        var block = b.Box(new Frame3d(new Vec3d(-20, -15, -10), Vec3d.UnitX, Vec3d.UnitY), 40, 30, 20);
        bool Near(double x, double y) => Math.Abs(x - y) < 1e-6;
        Func<Vec3d, bool> upright = m => Near(m.X, -20) && Near(m.Y, -15), along = m => Near(m.Y, -15) && Near(m.Z, -10), across = m => Near(m.X, -20) && Near(m.Z, -10);
        var together = b.Fillet(block, BlendCases.Pick(block, m => upright(m) || along(m) || across(m)), 2);
        double volume = K.Check(together, "three edges of a corner, together").Volume;
        // (The block less three quarter-round strips and what the ball leaves of the corner's cube.)
        Assert.Near(40 * 30 * 20 - (1 - Math.PI / 4) * 4 * (38 + 28 + 18) - (8 - Math.PI * 8 / 6), volume, 1e-6, "three edges of a corner, together: volume");
        foreach (var (first, second, name) in new[] { (upright, along, "the upright edge, then one along the bottom"), (along, across, "one along the bottom, then the other"), (across, upright, "one along the bottom, then the upright edge") })
        {
            var one = b.Fillet(block, BlendCases.Pick(block, first), 2);
            var two = (BrepShape)b.Fillet(one, BlendCases.Pick(one, second), 2);
            Assert.Near(volume, K.Check(two, name).Volume, 1e-9, name + ": volume");
            Assert.Equal(1, two.Faces.Count(f => f.Surface is SphereSurface), name + ": pieces of a ball");
            Assert.Equal(((BrepShape)together).Faces.Count(), two.Faces.Count(), name + ": faces");
        }
        // A larger round first: the arc it leaves is rounded as before, a piece of a ring.
        var wide = b.Fillet(block, BlendCases.Pick(block, upright), 3);
        var then = (BrepShape)b.Fillet(wide, BlendCases.Pick(wide, along), 2);
        K.Check(then, "a round of 3, then one of 2 into it");
        Assert.Equal(1, then.Faces.Count(f => f.Surface is TorusSurface), "a piece of a ring");
    }

    /// <summary>
    /// Chamfers at a corner where an outside edge meets inside edges: a block standing on a block (the upright
    /// edge of the upper one comes down on the two edges round its foot), a block cut out of a block (the other
    /// way about), every edge chamfered. The chamfer of the one edge is made first; then the corner gets its
    /// facet, a flat face through the corner point square to the middle direction of the three faces; then the
    /// two other chamfers, which end on it. That is the corner OpenCascade makes, and until v114 these were left
    /// to it: the body has OpenCascade's volume to a millionth of a cubic millimetre and its 51 faces, four of
    /// them four-sided facets leaning equally to all three axes.
    /// </summary>
    [Test]
    public static void AChamferWhereAnOutsideEdgeMeetsInsideEdgesHasAFacetThroughTheCorner()
    {
        var b = K.Brep;
        OcctKernel? occ = OcctKernel.TryCreate(out var loaded, out _) ? loaded : null;
        try
        {
            foreach (var (body, volume) in new[] { (1, 24055.686516), (2, 22349.361183), (106, 21793.726165) })
            {
                var made = Does(body, 4, false, volume);
                var (block, edges, name) = Case(body, 4);
                Assert.Equal(51, made.Faces.Count(), name + ": faces");
                int facets = made.Faces.Count(f => f.Surface is PlaneSurface && f.Loops.Sum(l => l.Coedges.Count) == 4 && f.Outward(0, 0).Normalized() is var n
                    && Math.Abs(Math.Abs(n.X) - Math.Sqrt(1.0 / 3)) < 1e-9 && Math.Abs(Math.Abs(n.Y) - Math.Sqrt(1.0 / 3)) < 1e-9 && Math.Abs(Math.Abs(n.Z) - Math.Sqrt(1.0 / 3)) < 1e-9);
                Assert.Equal(4, facets, name + ": four-sided facets through a corner");
                if (occ != null) Assert.Near(occ.MassProperties(occ.Chamfer(occ.Deserialize(b.ToOpenCascade(block)), edges, 0.8)).Volume, b.MassProperties(made).Volume, 1e-6, name + ": OpenCascade's volume");
            }
        }
        finally { occ?.Dispose(); }
    }

    /// <summary>
    /// Two chamfers that were given up as "could not be followed closely enough".
    ///
    /// Along the cut between a ring and an oval hole through it: the edge is a curve fitted to the cut, within a
    /// ten-millionth of a millimetre of it and weaving about it. A chamfer's sides are measured out from the
    /// edge's point, so they wove too, and the surface through the cross-sections never came within 2e-8 mm of
    /// them however many were put in. The sides are now measured from the cut itself (the point of both faces
    /// in the plane square to the edge), and a chamfer along such an edge is held to 6e-8 mm, the curve's
    /// direction wavering as it does. OpenCascade's body, measured by the Tarazed kernel, has the volume to one
    /// part in ten million.
    ///
    /// Along 5 mm of the rim of a knob's bead: the cross-sections had to stand closer than the first go put
    /// them all along it, each later go added one at either end of those already close enough, and the 40 goes
    /// allowed ran out with a third of the way still to do.
    /// </summary>
    [Test]
    public static void AChamferAlongAFittedEdgeIsMeasuredFromTheCutItself()
    {
        var b = K.Brep;
        var made = Does(64, 0, false, 7179.984780);
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                var (ring, edges, name) = Case(64, 0);
                string path = Path.Combine(Path.GetTempPath(), $"tarazed-blend-{Guid.NewGuid():N}.step");
                try
                {
                    occ.ExportStep(path, new[] { new ExportItem("made", occ.Chamfer(occ.Deserialize(b.ToOpenCascade(ring)), edges, 0.8), null, Mat4d.Identity) });
                    var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                    Assert.True(read.Count == 1 && read[0].Shape is BrepShape, name + ": OpenCascade's chamfer read back");
                    Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, 1e-7, name);
                }
                finally { File.Delete(path); }
            }
        Does(161, 3, false, 8559.049768);
        // (And one that was made before and is the same body still: a chamfer on the bead of a knob with a ring.)
        Does(165, 1, false, 8580.464957);
    }

    /// <summary>
    /// What the combined kernel makes of a round or chamfer that the Tarazed kernel declines. An edge with nothing to
    /// round is not passed on at all. Passed on, a body that OpenCascade's own check finds faults in is not taken
    /// for the result; and where OpenCascade cannot either, the Tarazed kernel's reason is given if it says what does
    /// not fit.
    /// </summary>
    [Test]
    public static void WhatOpenCascadeMakesOfADeclinedRoundIsChecked()
    {
        if (!OcctKernel.TryCreate(out var occ, out var why) || occ == null) { Assert.Skip("OpenCascade is not available: " + why); return; }
        using var k = new HybridKernel(occ);
        Shape Own(BrepShape body) => new HybridShape(k, body, null);
        // Nothing to do: the Tarazed kernel's words, not OpenCascade's "no suitable edges".
        var (plate, _, _) = Case(65, 0);
        int smooth = plate.Edges().FindIndex(e => e.Curve is Line3 && Rolling.Between(plate, e) is { Count: 2 } two && two.Any(x => x.F.Surface is CylinderSurface) && two.Any(x => x.F.Surface is PlaneSurface)
            && Math.Abs(Vec3d.Dot(two[0].F.Surface.Normal(two[0].C.Pcurve.At(e.T0).X, two[0].C.Pcurve.At(e.T0).Y).Normalized(), two[1].F.Surface.Normal(two[1].C.Pcurve.At(e.T0).X, two[1].C.Pcurve.At(e.T0).Y).Normalized())) > 1 - 1e-12);
        var said = Assert.Throws<KernelException>(() => k.Fillet(Own(plate), new[] { smooth }, 0.8));
        Assert.True(said.Message.Contains("nothing to do"), said.Message);
        // A chamfer larger than the bend of a ring's edge: OpenCascade returns a body with faults. The reason given
        // is the Tarazed kernel's, which says what does not fit.
        var (ring, edges, name) = Case(58, 2);
        Assert.True(!occ.IsValid(occ.Chamfer(occ.Deserialize(K.Brep.ToOpenCascade(ring)), edges, 0.8), out _), name + ": OpenCascade's own chamfer has faults");
        said = Assert.Throws<KernelException>(() => k.Chamfer(Own(ring), edges, 0.8));
        Assert.True(said.Message.Contains("does not fit: it is larger than the bend of the edge"), name + ": " + said.Message);
        // A round the Tarazed kernel cannot make yet, of which OpenCascade makes a body with faults: said as that.
        // (Three edges of a post with a cone joined on: an outside and an inside edge meeting where a face is round.
        // Until v113 this was a post with a cone cut out, which the Tarazed kernel now rounds itself; until v148 the
        // bead of a knob with a ring round it, which is now told what does not fit: DoesNotFitTests holds that.)
        (var knob, edges, name) = Case(20, 3);
        said = Assert.Throws<KernelException>(() => k.Fillet(Own(knob), edges, 0.8));
        Assert.True(said.Message.Contains("OpenCascade's result did not come out right"), name + ": " + said.Message);
        // A chamfer that does not fit, which OpenCascade fails at too: the Tarazed kernel's reason.
        (var body, edges, name) = Case(46, 3);
        said = Assert.Throws<KernelException>(() => k.Chamfer(Own(body), edges, 0.8));
        Assert.True(said.Message.Contains("The chamfer does not fit"), name + ": " + said.Message);
        // A round that does not fit, of which OpenCascade hands back faces that do not close (it measures them and
        // calls them valid all the same): the Tarazed kernel's reason. And a chamfer the Tarazed kernel cannot make yet,
        // the same: said as that.
        (body, edges, name) = Case(14, 2);
        Assert.Equal(0, occ.SolidCount(occ.Fillet(occ.Deserialize(K.Brep.ToOpenCascade(body)), edges, 0.8)), name + ": solids in OpenCascade's own round");
        said = Assert.Throws<KernelException>(() => k.Fillet(Own(body), edges, 0.8));
        Assert.True(said.Message.Contains("The fillet does not fit"), name + ": " + said.Message);
        (body, edges, name) = Case(29, 4);
        said = Assert.Throws<KernelException>(() => k.Chamfer(Own(body), edges, 0.8));
        Assert.True(said.Message.Contains("its faces do not close into a body"), name + ": " + said.Message);
        // And what OpenCascade makes soundly is still taken: a knob with a cone, the cone's foot on the knob's side
        // (the face across each end of it is narrower than the chamfer, which the Tarazed kernel does not make yet).
        // (Until v115 this was the foot of a block on a frustum, in v115 the drilled block with a post cut out
        // through the hole, in v116 the same with a cone cut out, from then until v156 a drilled block with another
        // block joined on, three of its edges, early in v192 a tapered oval with a ring-shaped groove cut in it,
        // every edge, and then a slot plate with a ball, every edge: all of which the Tarazed kernel now chamfers
        // itself.)
        (body, edges, name) = Case(163, 0);
        var made = k.Chamfer(Own(body), edges, 0.8);
        Assert.False(((HybridShape)made).IsNative, name + ": made by OpenCascade");
        Assert.True(k.MassProperties(made).Volume < K.Brep.MassProperties(body).Volume, name);
    }

    [Test]
    public static void ARoundAlongAFittedCurveHasArcsEnoughForItsSurface()
    {
        // Along a curve fitted to a cut (a post through a ring, a ball; a round hole through a ring) the round used
        // to be left with three arcs or fewer to be put through, and no surface goes through so few.
        Does(22, 0, true, 9679.569030); Does(22, 0, false, 9688.517528);
        Does(18, 3, true, 9546.877565);
        Does(56, 1, true, 7371.814594); Does(56, 1, false, 7367.082218);
    }

    [Test]
    public static void ARoundCrossesTheSeamOfAClosedSplineSideAndOfARing()
    {
        // The rim of a closed spline pulled out straight: its side face closes on itself along a seam, as a
        // cylinder's does, but by the spline's length and not by a turn.
        Does(78, 0, true, 4369.688239); Does(78, 0, false, 4359.343296);
        // A ring has a second seam, round its axis: a line of constant v.
        Does(74, 0, false, 11079.150260);
        Does(36, 2, false, 6374.236038);
    }

    [Test]
    public static void ARoundEndsAtACornerWhereOneFaceGoesOnAndTheOtherStops()
    {
        var b = K.Brep;
        // The foot of a block that stands out of a round post: at the block's corner the post goes on and the
        // block's side does not, so an outside edge and an inside edge come in there. The face across the end
        // still cuts the round off; the edge it has with the post runs on a little to meet it.
        var arc = Does(14, 0, true, 9458.234766);
        Does(14, 0, false, 9458.618829);
        var line = Does(14, 1, true, 9457.988525);
        Does(14, 1, false, 9460.798705);
        // (OpenCascade ends them the same way: its volumes for these two rounds.)
        if (OcctKernel.TryCreate(out var occ, out _) && occ != null)
            using (occ)
            {
                var (post, edges, name) = Case(14, 0);
                Assert.RelNear(occ.MassProperties(occ.Fillet(occ.Deserialize(b.ToOpenCascade(post)), edges, 0.8)).Volume, b.MassProperties(arc).Volume, 2e-9, name);
                (post, edges, name) = Case(14, 1);
                Assert.RelNear(occ.MassProperties(occ.Fillet(occ.Deserialize(b.ToOpenCascade(post)), edges, 0.8)).Volume, b.MassProperties(line).Volume, 2e-9, name);
            }
        // Along a fitted curve, with a fitted curve run on at the end (a cone through a post; a cylinder through a cone).
        Does(20, 0, true, 9440.488217); Does(20, 0, false, 9441.675174);
        Does(42, 1, true, 6379.104802); Does(42, 1, false, 6381.227245);
        // The mouth of a square notch in a ring, one side of it: the round ends against the notch's next wall, and
        // its end leaves the corner along the very edge it touches (which the display mesh has to draw finely
        // enough there: Tessellator).
        Does(54, 0, true, 6941.410744); Does(54, 0, false, 6939.642587);
    }

    [Test]
    public static void AStandAloneEdgeTheExactWayHasNoFormForIsRolled()
    {
        // A straight edge between two flat faces that ends on a ball, a cone, a ring.
        Does(28, 0, true, 5670.263892); Does(28, 0, false, 5670.959140);
        Does(41, 0, true, 4887.713808); Does(41, 0, false, 4889.260065);
        Does(53, 0, true, 8669.772592);
    }

    [Test]
    public static void ARoundThatRunsOutOverAFaceEdgeIsDeclined()
    {
        var b = K.Brep;
        // The notch of a block in the flat top of a spline-sided body, rounded along its bottom: at the notch's
        // corner the round's line on the top would run on past the top's own outline. That was made, with the
        // top's outline crossing itself; it is declined now.
        var (body, edges, name) = Case(79, 3);
        var declined = Assert.Throws<KernelException>(() => b.Fillet(body, edges, 0.8));
        Assert.True(declined.Message.Contains("cannot round"), name + ": " + declined.Message);
        declined = Assert.Throws<KernelException>(() => b.Chamfer(body, edges, 0.8));
        Assert.True(declined.Message.Contains("cannot") && !declined.Message.Contains("fillet"), name + ": " + declined.Message);
    }

    /// <summary>
    /// 29.2, the ball's face where an upright cylinder stands out of it near both its ends, chamfered by 0.8: at each
    /// end a Sphere/Plane arc and a Sphere/Cylinder cut, inside edges both, meeting where the cylinder's rim (an
    /// outside edge, not picked) comes down to the ball. Kind 2 of "an edge that the round does not end on" (v157).
    /// The shape: each chamfer carried on past the rim and the two cut by each other in a mitre, as a skirting
    /// board goes round an outside corner. Its figure, worked out without either kernel (chamfer_mitre_29_2.py,
    /// beside this file, with the cross-section Rolling uses): the Sphere/Plane chamfers alone (a cone, kept inside
    /// the cylinder) 1.0212330712 and 0.9995021777; the Sphere/Cylinder chamfers alone (kept above the plane)
    /// 4.9465240233 and 4.9866385678; the four corner pieces where the two chamfers carried on overlap
    /// 2 x 0.0855845483 and 2 x 0.0843390393: 12.2937450 added in all, 7371.785509. The kernel makes each set of
    /// edges alone and is held to the figure here (the cone to 2e-7, the chamfer of the fitted cut to 1e-5); the
    /// whole pick it declines until it can carry the first chamfer on (the hand-over record, kind 2), and a body made for
    /// it is held to the figure. (OpenCascade: 7371.784082, its chamfers of the cut 0.0016 smaller than this
    /// cross-section gives, its corners within 1 %.)
    /// </summary>
    [Test]
    public static void TwoInsideChamfersMeetInAMitreAtAnUnpickedRim()
    {
        var b = K.Brep;
        var (body, edges, name) = Case(29, 2);
        double before = b.MassProperties(body).Volume;
        var all = body.Edges();
        var faces = body.Solids.SelectMany(s => s.Faces).ToList();
        // The picked edges by the faces either side: the ball and the cylinder's side, or the ball and an end;
        // at the bottom or at the top.
        List<int> Of(Func<Surface, bool> other, bool top) => edges.Where(i =>
        {
            var e = all[i];
            if (e.IsDegenerate || e.Curve == null) return false;
            var by = faces.Where(f => f.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, e)))).Select(f => f.Surface).ToList();
            return by.Any(s => s is SphereSurface) && by.Any(other) && e.Curve.At(0.5 * (e.T0 + e.T1)).Z > 0 == top;
        }).ToList();
        foreach (var (pick, count, figure, slack, what) in new[]
        {
            (Of(s => s is PlaneSurface, false), 1, 1.0212330712, 2e-7, "the arc at the bottom"),
            (Of(s => s is PlaneSurface, true), 1, 0.9995021777, 2e-7, "the arc at the top"),
            (Of(s => s is CylinderSurface, false), 2, 4.9465240233, 1e-5, "the cut at the bottom"),
            (Of(s => s is CylinderSurface, true), 2, 4.9866385678, 1e-5, "the cut at the top"),
        })
        {
            Assert.Equal(count, pick.Count, $"{name}: {what}");
            var made = (BrepShape)b.Chamfer(body, pick, 0.8);
            Assert.Null(Fault(body, made, 0.8, false), $"{name}: {what}");
            Assert.Near(figure, b.MassProperties(made).Volume - before, slack, $"{name}: {what}");
        }
        // The whole pick: declined today; a body made for it is the figure's.
        BrepShape whole;
        try { whole = (BrepShape)b.Chamfer(body, edges, 0.8); }
        catch (KernelException declined) { Assert.True(declined.Message.Contains("an edge that the round does not end on"), name + ": " + declined.Message); return; }
        Assert.Null(Fault(body, whole, 0.8, false), name);
        Assert.Near(12.2937450, b.MassProperties(whole).Volume - before, 3e-5, name);
    }

    /// <summary>
    /// A block standing on a curved floor, every edge chamfered. At each corner of the block's foot two inside
    /// edges (the foot, along the floor) meet an outside one (the block's upright edge), and one of the three
    /// faces is curved, so there is no flat facet through the corner to join the three chamfers with. It is done
    /// in two goes. First everything but the foot: the upright edge's chamfer runs down to the floor, ends on it
    /// exactly (cut off by the floor's own surface taken whole: a ball, a cone, a post, a ring), and has cut the
    /// corner off. Then the foot, all the way round as one run: where it comes to the foot of an upright chamfer
    /// its cut is carried across to the next edge, which makes the four-sided patch between the two foot chamfers
    /// under the upright one. OpenCascade makes the same faces, and the same volume to a millionth.
    /// </summary>
    [Test]
    public static void ABlocksFootIsChamferedRoundItsChamferedCorners()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        foreach (var (what, floor, at, wide, faces, volume) in new (string, Func<Shape>, double, double, int, double)[]
        {
            ("on a ball", () => b.Sphere(Vec3d.Zero, 10), -2, 5, 27, 4368.739324),
            ("on a cone", () => b.Cone(new Frame3d(new Vec3d(0, 0, -4), Vec3d.UnitX, Vec3d.UnitY), 14, 4, 12), 6, 4, 32, 3636.440199),
            ("on a post", () => b.Cylinder(new Frame3d(new Vec3d(-20, 0, 0), Vec3d.UnitY, Vec3d.UnitZ), 9, 40), -2, 5, 30, 10349.505725),
            ("on a ring", () => b.Torus(new Frame3d(new Vec3d(0, 0, 2), Vec3d.UnitX, Vec3d.UnitY), 8, 5), 5, 5, 28, 4212.318914),
        })
        {
            var block = b.Box(new Frame3d(new Vec3d(at, -3, 0), Vec3d.UnitX, Vec3d.UnitY), wide, 6, 16);
            var body = (BrepShape)b.Boolean(BooleanOp.Union, floor(), new[] { block });
            var every = Enumerable.Range(0, body.Edges().Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, 0.8);
            Assert.Null(Fault(body, made, 0.8, false), what);
            Assert.Equal(faces, made.Faces.Count(), what + ": faces");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-7, what + ": volume");
            // (Four patches, one at each corner of the foot: four-sided, two of the sides the straight cuts the
            // foot's chamfers end with.)
            int patches = made.Faces.Count(f => f.Surface is LoftSurface && f.Loops.Sum(l => l.Coedges.Count) == 4 && f.Loops.SelectMany(l => l.Coedges).Count(c => c.Edge.Curve is Line3) == 2
                && f.Loops.SelectMany(l => l.Coedges).All(c => Vec3d.Distance(c.Edge.V0.P, c.Edge.V1.P) < 3));
            Assert.True(patches >= 4, what + $": {patches} patches");
            if (occ != null) Assert.RelNear(occ.MassProperties(occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, 0.8)).Volume, b.MassProperties(made).Volume, 1e-6, what + ": OpenCascade's");
        }
    }

    /// <summary>
    /// The same in the list: a block through a cone's side (six corners, one of them where the block's edge meets
    /// the floor at sixteen degrees, so that the patch there is six millimetres long), through a ring, a hollow
    /// block with a cone cut from it (two outside edges and an inside one), and four where the odd edge is an arc
    /// and its chamfer a curved face: round a hole, a cone on a plate, an oval post. Each has OpenCascade's
    /// volume, measured by the Tarazed kernel, to a thousandth of a cubic millimetre, but for the oval post, whose
    /// patch lies partly on a face the two kernels fit differently (a hundredth).
    /// </summary>
    [Test]
    public static void TheListsCornersWithACurvedFaceAreChamferedOnAllThreeEdges()
    {
        Assert.Equal(36, Does(40, 4, false, 6571.140582).Faces.Count());
        Assert.Equal(44, Does(53, 4, false, 8650.676084).Faces.Count());
        Assert.Equal(64, Does(177, 4, false, 15118.443843).Faces.Count());
        Does(72, 4, false, 11470.188132);
        Does(150, 4, false, 22283.102610);
        Does(50, 4, false, 6138.495688);
        Does(51, 4, false, 4819.645056);
    }

    /// <summary>
    /// A corner of three faces, one of them curved, where all three edges are bent the one way and all three are
    /// chamfered: the end of a flat on a post, a bore that breaks out through a block's side, a round pocket at a
    /// block's corner. The exact tools have no form for it. There are two forms, and which one a corner gets is
    /// told from where each chamfer's two side lines are crossed by the other two chamfers' (CornerFacet.Foot):
    /// a flat three-sided facet through the three crossing points, where every edge is crossed at about the same
    /// place on both its faces (the bore, the pocket: there the corner is first cut back to the facet's plane and
    /// the three chamfers then run out through it); or two of the chamfers joined by a four-sided patch across
    /// the end of the third (the post's flat, the cone's: the third is made first, and the other two are carried
    /// across its foot as one run). OpenCascade makes the same choice on each of these and the same body, to a
    /// thousandth of a cubic millimetre, read back and measured here.
    /// </summary>
    [Test]
    public static void ACornerOfThreeChamfersWithACurvedFaceHasItsFacetOrItsPatch()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        Shape Post(double x, double y, double z, double r, double h) => b.Cylinder(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), r, h);
        Shape Block(double x, double y, double z, double lx, double ly, double lz) => b.Box(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), lx, ly, lz);
        foreach (var (what, make, faces, facets, volume) in new (string, Func<Shape>, int, int, double)[]
        {
            ("a post with a flat", () => b.Boolean(BooleanOp.Subtract, Post(0, 0, 0, 10, 30), new[] { Block(6, -20, -5, 20, 40, 40) }), 14, 0, 8029.722363),
            ("a post with two flats", () => b.Boolean(BooleanOp.Subtract, Post(0, 0, 0, 10, 30), new[] { Block(6, -20, -5, 20, 40, 40), Block(-26, -20, -5, 20, 40, 40) }), 26, 0, 6673.806831),
            ("a block with a bore through its side", () => b.Boolean(BooleanOp.Subtract, Block(0, 0, 0, 30, 20, 12), new[] { Post(15, 2, -5, 6, 30) }), 38, 12, 6148.489787),
            ("a cone with a flat", () => b.Boolean(BooleanOp.Subtract, b.Cone(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), 12, 7, 20), new[] { Block(5, -20, -5, 20, 40, 40) }), 14, 0, 4660.481747),
            ("a ball with two flats", () => b.Boolean(BooleanOp.Subtract, b.Sphere(Vec3d.Zero, 10), new[] { Block(5, -20, -20, 20, 40, 40), Block(-20, -20, 4, 40, 40, 20) }), 9, 1, 2706.827912),
            ("a block with a round pocket at its corner", () => b.Boolean(BooleanOp.Subtract, Block(0, 0, 0, 30, 20, 12), new[] { Post(0, 0, 4, 8, 30) }), 38, 11, 6719.557444),
        })
        {
            var body = (BrepShape)make();
            var every = Enumerable.Range(0, body.Edges().Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, 0.8);
            Assert.Null(Fault(body, made, 0.8, false), what);
            Assert.Equal(faces, made.Faces.Count(), what + ": faces");
            Assert.Equal(facets, made.Faces.Count(f => f.Surface is PlaneSurface && f.Loops.Sum(l => l.Coedges.Count) == 3), what + ": flat three-sided faces");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-7, what + ": volume");
            if (occ == null) continue;
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-corner-{Guid.NewGuid():N}.step");
            try
            {
                occ.ExportStep(path, new[] { new ExportItem("made", occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, 0.8), null, Mat4d.Identity) });
                var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.True(read.Count == 1 && read[0].Shape is BrepShape, what + ": OpenCascade's chamfer read back");
                Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, 5e-7, what + ": OpenCascade's");
                Assert.Equal(((BrepShape)read[0].Shape!).Faces.Count(), made.Faces.Count(), what + ": as many faces as OpenCascade's");
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>
    /// A bore that breaks out through a block's side at a sharp angle, every edge chamfered: at each of the four
    /// corners where the bore's wall, the block's side and its top or bottom meet, two chamfers are joined by a
    /// patch across the third. OpenCascade joins across the bore's rim at one end of the breakout and across the
    /// block's edge at the other, top and bottom the other way round, so that done in turns (the third chamfer
    /// first, the other two rolled across its foot) each corner waits for the next: a ring, with no order to do
    /// them in. Until v121 one corner was then joined across its other edge, which is another body (0.003 to
    /// 0.014 mm3 off OpenCascade's at these places; with the bore 5.5 in, no patch at all and 0.1 off).
    /// Now each corner is taken out of the ring (BrepKernel.CornerPiece): a cell is cut out of the body round
    /// it, in which it is alone and is done in turns; what that took away is the corner's piece, with its patch;
    /// the four pieces are taken off the body, and what is left of every edge ends on a flat wall and is
    /// chamfered like any other. An edge between two such corners is shared out between their pieces at its
    /// middle, and the two halves of its chamfer are one face again (a cone round each rim).
    /// Looked for: the four patches, each four-sided; one cone for each rim; OpenCascade's number of faces; and
    /// its volume to a thousandth of a cubic millimetre or better (the patch itself is not quite OpenCascade's
    /// surface where a side of it is curved: known since v117, and it grows with the sharpness of the corner).
    /// </summary>
    [Test]
    public static void ABoreThatBreaksOutAtASharpAngleHasItsFourPatches()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        Shape Bore(double at) => b.Boolean(BooleanOp.Subtract, b.Box(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), 30, 20, 12), new[] { b.Cylinder(new Frame3d(new Vec3d(15, at, -5), Vec3d.UnitX, Vec3d.UnitY), 6, 30) });
        foreach (var (centre, size, volume, near) in new[]
        {
            (3.5, 0.8, 5955.087249, 3e-4),
            (4.5, 0.8, 5846.541200, 8e-4),
            (5.5, 0.8, 5766.200775, 1.2e-3),
            (3.5, 0.4, 6024.072626, 5e-5),
            (4.5, 1.2, 5732.918146, 2.5e-3),
        })
        {
            string what = $"a bore centred {centre} inside the block's side, chamfer {size}";
            var body = (BrepShape)Bore(centre);
            var every = Enumerable.Range(0, body.Edges().Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, size);
            Assert.Null(Fault(body, made, size, false), what);
            Assert.Equal(38, made.Faces.Count(), what + ": faces");
            Assert.Equal(4, made.Faces.Count(f => f.Surface is LoftSurface && f.Loops.Count == 1 && f.Loops[0].Coedges.Count == 4), what + ": four-sided patches");
            Assert.Equal(4, made.Faces.Count(f => f.Surface is LoftSurface), what + ": faces on fitted surfaces (the patches and no other)");
            Assert.Equal(2, made.Faces.Count(f => f.Surface is ConeSurface), what + ": cones (one round each rim)");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-7, what + ": volume");
            if (occ == null) continue;
            var theirs = occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, size);
            Assert.Equal(occ.FaceCount(theirs), made.Faces.Count(), what + ": OpenCascade's number of faces");
            Assert.Near(occ.MassProperties(theirs).Volume, b.MassProperties(made).Volume, near, what + ": OpenCascade's volume");
        }
    }

    /// <summary>
    /// The patch at a corner beside a tilted top. A block's top is cut off at a slant and a bore goes through it
    /// by the side face, so that the bore's wall, the side and the top meet in two corners at the top. At one of
    /// them the chamfers on the bore's upright edge and on its rim are joined by a four-sided patch across the
    /// chamfer on the top's straight edge (CornerFacet.Feet: 0.002 of the chamfer's size decides it), and that
    /// patch was not made: a flat three-sided facet came instead, a sound body 0.022 mm3 from OpenCascade's.
    /// Why not: the two joined edges are chamfered as one run across the third chamfer's foot, and at its far
    /// end, where the rim ends on the facet of the next corner, the ball has to be rolled on past the end until
    /// it is clear of that facet. It stood still there (Rolling: On, the place past the end of an edge that
    /// starts beside a foot), so it never came clear, and the run was declined.
    /// </summary>
    [Test]
    public static void APatchBesideATiltedTop()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        var (_, under) = b.Split(b.Box(new Frame3d(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitY), 30, 20, 16), new Plane3d(new Vec3d(15, 0, 12), new Vec3d(-0.1994782026854708, -0.32574698409333214, 1)));
        var body = (BrepShape)b.Boolean(BooleanOp.Subtract, under!, new[] { b.Cylinder(new Frame3d(new Vec3d(15, -1.2225403293140884, -5), Vec3d.UnitX, Vec3d.UnitY), 6, 40) });
        var all = body.Edges();
        var corner = all.SelectMany(e => new[] { e.V0, e.V1 }).First(v => Vec3d.Distance(v.P, new Vec3d(9.126, 0, 10.828)) < 1e-2);
        var here = all.Where(e => e.Curve != null && !e.IsDegenerate && (ReferenceEquals(e.V0, corner) || ReferenceEquals(e.V1, corner))).ToList();
        Assert.Equal(3, here.Count, "edges at the corner");
        var feet = CornerFacet.Feet(body, corner, here, 0.8);
        Assert.True(feet.Count == 1 && feet[0].Curve is Line3, "the patch goes across the top's straight edge");
        var every = Enumerable.Range(0, all.Count).ToList();
        var made = (BrepShape)b.Chamfer(body, every, 0.8);
        Assert.True(b.IsValid(made, out var problem), "the chamfered body: " + problem);
        Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), "drawn closed");
        Assert.Equal(44, made.Faces.Count(), "faces");
        // The four-sided patch at that corner, and no flat three-sided face there.
        bool At(Face f, int sides) => f.Loops.Count == 1 && f.Loops[0].Coedges.Count == sides && f.Loops[0].Coedges.All(c => Vec3d.Distance(c.Start.P, corner.P) < 2.5 * 0.8);
        Assert.Equal(1, made.Faces.Count(f => f.Surface is LoftSurface && At(f, 4)), "a four-sided patch at the corner");
        Assert.Equal(0, made.Faces.Count(f => f.Surface is PlaneSurface && At(f, 3)), "no facet at the corner");
        // Its four corners where OpenCascade's patch has them (read back from a file of its body, on record).
        // (The survey's own check of a chamfer's form is not asked here: it wants every point of a new face's
        // outline at the chamfer's size from an edge, and the middle of this patch's side on the bore's wall is
        // 0.0006 mm from that, in OpenCascade's body as in this one.)
        var patch = made.Faces.First(f => f.Surface is LoftSurface && At(f, 4));
        foreach (var want in new[] { new Vec3d(8.32587, 0, 9.85290), new Vec3d(9.34073, 0.77061, 9.85290), new Vec3d(9.34114, 0.77179, 10.26915), new Vec3d(8.49944, 0.76206, 10.95152) })
            Assert.True(patch.Loops[0].Coedges.Any(c => Vec3d.Distance(c.Start.P, want) < 3e-5), $"a corner of the patch at {want}");
        Assert.RelNear(8102.701902, b.MassProperties(made).Volume, 5e-8, "OpenCascade's volume, on record");
        if (occ == null) return;
        var theirs = occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, 0.8);
        Assert.Equal(occ.FaceCount(theirs), made.Faces.Count(), "OpenCascade's number of faces");
        Assert.Near(occ.MassProperties(theirs).Volume, b.MassProperties(made).Volume, 2e-4, "OpenCascade's volume");
    }

    /// <summary>
    /// Two things about OpenCascade's corners that v120 left open, each settled on a body.
    /// A dovetail with a top 4 wide, chamfered by 2: the two chamfers along the top use the top up exactly, and
    /// the chamfers of its two short edges with it; three faces shrink to nothing at once. OpenCascade makes no
    /// body there. The Tarazed kernel makes one of 23 faces (26 less those three), and it is the right one: its
    /// volume is where OpenCascade's own volumes are heading as the chamfer comes up to 2 from below (at 1.999
    /// and 1.9999 the two kernels agree to the sixth decimal, and a straight line through those two gives the
    /// volume at 2 to a hundred-thousandth of a cubic millimetre, half of which is the line's own bend).
    /// And a corner where no edge will do for a patch, each of the three being crossed from behind by one of the
    /// others: it takes three reaches nearly alike, each a little short of the next, which between flat faces
    /// cannot be, and with a curved face is rare (2 of 6,000 corners of a bore under a tilted top, drawn at
    /// random, with a chamfer of 0.8; 35 with one of 3). OpenCascade's source says it then takes the first edge
    /// all the same and asks whether the patch's fourth side is long enough; CornerFacet.Feet asks the same
    /// since v121. On every such corner found the answer is the facet, and the facet is what OpenCascade's body
    /// has there.
    /// </summary>
    [Test]
    public static void ADovetailsTopUsedUpAndACornerWhereNoEdgeWillDo()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        Shape Slab(double x, double y, double z, double lx, double ly, double lz) => b.Box(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), lx, ly, lz);
        {
            var dovetail = (BrepShape)Less(b, Less(b, Slab(-15, 0, 0, 30, 20, 12), new Vec3d(8, 0, 0), new Vec3d(1, 0, 0.5)), new Vec3d(-8, 0, 0), new Vec3d(-1, 0, 0.5));
            var every = Enumerable.Range(0, dovetail.Edges().Count).ToList();
            double At(double size) => b.MassProperties(b.Chamfer(dovetail, every, size)).Volume;
            var made = (BrepShape)b.Chamfer(dovetail, every, 2);
            Assert.True(b.IsValid(made, out var problem), "a dovetail chamfered until its top is used up: " + problem);
            Assert.Equal(0, K.OpenEdges(b.Tessellate(made, TessellationOptions.Default)), "a dovetail chamfered until its top is used up: drawn closed");
            Assert.Equal(23, made.Faces.Count(), "a dovetail chamfered until its top is used up: faces");
            Assert.RelNear(2108.500736, b.MassProperties(made).Volume, 1e-7, "a dovetail chamfered until its top is used up: volume");
            double just = At(1.9999), before = At(1.999);
            Assert.RelNear(2108.527939, just, 1e-7, "a dovetail chamfered by 1.9999: volume");
            Assert.Near(just + (just - before) / 0.0009 * 0.0001, b.MassProperties(made).Volume, 1e-5, "a dovetail chamfered until its top is used up: where the volumes just below it are heading");
            if (occ != null)
            {
                var theirs = occ.Deserialize(b.ToOpenCascade(dovetail));
                Assert.Near(occ.MassProperties(occ.Chamfer(theirs, every, 1.9999)).Volume, just, 2e-6, "a dovetail chamfered by 1.9999: OpenCascade's volume");
                Assert.Near(occ.MassProperties(occ.Chamfer(theirs, every, 1.999)).Volume, before, 2e-6, "a dovetail chamfered by 1.999: OpenCascade's volume");
            }
        }
        foreach (var (centre, tx, ty, where, near) in new[]
        {
            (-0.2787379200005615, 0.10013641319244, -0.14262990464578842, new Vec3d(9.006, 0, 12.600), 4e-4),
            (-0.4247596615109406, 0.15751604901511032, -0.19015356786090581, new Vec3d(9.015, 0, 12.943), 4e-4),
        })
        {
            string what = $"a bore centred {centre:F3} from the side under a top tilted by {tx:F3}, {ty:F3}";
            var (_, under) = b.Split(Slab(0, 0, 0, 30, 20, 16), new Plane3d(new Vec3d(15, 0, 12), new Vec3d(tx, ty, 1)));
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, under!, new[] { b.Cylinder(new Frame3d(new Vec3d(15, centre, -5), Vec3d.UnitX, Vec3d.UnitY), 6, 40) });
            var all = body.Edges();
            var corner = all.SelectMany(e => new[] { e.V0, e.V1 }).First(v => Vec3d.Distance(v.P, where) < 1e-2);
            var here = all.Where(e => e.Curve != null && !e.IsDegenerate && (ReferenceEquals(e.V0, corner) || ReferenceEquals(e.V1, corner))).ToList();
            Assert.Equal(3, here.Count, what + ": edges at the corner");
            // No edge will do: each is crossed from behind by one of the other two.
            Assert.True(CornerFacet.Reaches(body, corner, here, 0.8) is { } reach && Enumerable.Range(0, 3).All(f => Math.Min(reach.Far[(f + 1) % 3, f] - reach.Far[(f + 1) % 3, (f + 2) % 3], reach.Far[(f + 2) % 3, f] - reach.Far[(f + 2) % 3, (f + 1) % 3]) < -1e-6 * 0.8), what + ": no edge will do");
            Assert.Equal(0, CornerFacet.Feet(body, corner, here, 0.8).Count, what + ": the facet, by the first edge's measure");
            var every = Enumerable.Range(0, all.Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, 0.8);
            Assert.Null(Fault(body, made, 0.8, false), what);
            // The flat three-sided face at that corner.
            bool Facet(Face f) => f.Surface is PlaneSurface && f.Loops.Count == 1 && f.Loops[0].Coedges.Count == 3 && f.Loops[0].Coedges.All(c => Vec3d.Distance(c.Start.P, corner.P) < 2.5 * 0.8);
            Assert.Equal(1, made.Faces.Count(Facet), what + ": a facet at the corner");
            if (occ == null) continue;
            var theirs = occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, 0.8);
            Assert.Equal(occ.FaceCount(theirs), made.Faces.Count(), what + ": OpenCascade's number of faces");
            Assert.Near(occ.MassProperties(theirs).Volume, b.MassProperties(made).Volume, near, what + ": OpenCascade's volume");
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-nopivot-{Guid.NewGuid():N}.step");
            try
            {
                occ.ExportStep(path, new[] { new ExportItem("made", theirs, null, Mat4d.Identity) });
                var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.True(read.Count == 1 && read[0].Shape is BrepShape, what + ": OpenCascade's chamfer read back");
                Assert.Equal(1, ((BrepShape)read[0].Shape!).Faces.Count(Facet), what + ": OpenCascade's facet at the corner");
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>
    /// Where the corner of three like chamfers changes from the flat facet to the patch: at OpenCascade's own
    /// place (CornerFacet.Foot: the patch's fourth side three tenths of its longer diagonal), which was found by
    /// moving a flat along a post, and a bore in and out of a block's side, until its body changed form. Each
    /// pair here is the last place with the facet and the first with the patch; a flat three-sided face is a
    /// facet. On a post the change comes at another place for every size of chamfer (the rim's bend counts for
    /// more as the chamfer grows), which is what a rule in angles could not give. The bore that comes out at a
    /// sharp angle has two edges that would do at each end, and OpenCascade takes the first in the body's order
    /// of edges: the patch comes at two of its four corners first (2.7), at the other two later (3), where the
    /// four then wait for one another in a ring (until v121 one corner was joined across its other edge
    /// instead, 0.003 mm3 off OpenCascade's body; see ABoreThatBreaksOutAtASharpAngleHasItsFourPatches for how
    /// they are made now). And a pocket that reaches the block's side: the upright edge there is the
    /// third at its top corner and one of the two at the pocket's floor, done between the floor's edge and the
    /// top's (BrepKernel.Turns).
    /// </summary>
    [Test]
    public static void TheFacetGivesWayToThePatchWhereOpenCascadesDoes()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        Shape Post(double x, double y, double z, double r, double h) => b.Cylinder(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), r, h);
        Shape Block(double x, double y, double z, double lx, double ly, double lz) => b.Box(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), lx, ly, lz);
        Shape Flat(double at) => b.Boolean(BooleanOp.Subtract, Post(0, 0, 0, 10, 30), new[] { Block(at, -20, -5, 20, 40, 40) });
        Shape Bore(double at) => b.Boolean(BooleanOp.Subtract, Block(0, 0, 0, 30, 20, 12), new[] { Post(15, at, -5, 6, 30) });
        foreach (var (what, make, size, faces, facets, volume, near) in new (string, Func<Shape>, double, int, int, double, double)[]
        {
            ("a post with its flat at 4.13", () => Flat(4.13), 0.8, 14, 4, 7064.527534, 5e-7),
            ("a post with its flat at 4.14", () => Flat(4.14), 0.8, 14, 0, 7069.859052, 5e-7),
            ("a post with its flat at 3.65, chamfer 0.2", () => Flat(3.65), 0.2, 14, 4, 6849.342396, 5e-7),
            ("a post with its flat at 3.7, chamfer 0.2", () => Flat(3.7), 0.2, 14, 0, 6877.240583, 5e-7),
            ("a post with its flat at 5.02, chamfer 2", () => Flat(5.02), 2.0, 14, 4, 7269.808794, 5e-7),
            ("a post with its flat at 5.04, chamfer 2", () => Flat(5.04), 2.0, 14, 0, 7278.122545, 5e-7),
            ("a bore centred 1.52 outside the block's side", () => Bore(-1.52), 0.8, 38, 12, 6652.229877, 5e-7),
            ("a bore centred 1.53 outside the block's side", () => Bore(-1.53), 0.8, 38, 8, 6653.509909, 5e-7),
            ("a bore centred 2.6 inside the block's side", () => Bore(2.6), 0.8, 38, 12, 6067.902328, 5e-7),
            ("a bore centred 2.7 inside the block's side", () => Bore(2.7), 0.8, 38, 10, 6054.808098, 5e-7),
            ("a bore centred 3 inside the block's side", () => Bore(3), 0.8, 38, 8, 6016.331217, 5e-7),
            ("a round pocket that reaches the block's side", () => b.Boolean(BooleanOp.Subtract, Block(0, 0, 0, 30, 20, 12), new[] { Post(-3, 0, 4, 8, 30) }), 0.8, 38, 10, 6907.254149, 5e-7),
        })
        {
            var body = (BrepShape)make();
            var every = Enumerable.Range(0, body.Edges().Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, size);
            Assert.Null(Fault(body, made, size, false), what);
            Assert.Equal(faces, made.Faces.Count(), what + ": faces");
            Assert.Equal(facets, made.Faces.Count(f => f.Surface is PlaneSurface && f.Loops.Sum(l => l.Coedges.Count) == 3), what + ": flat three-sided faces");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-7, what + ": volume");
            if (occ == null) continue;
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-corner-{Guid.NewGuid():N}.step");
            try
            {
                occ.ExportStep(path, new[] { new ExportItem("made", occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, size), null, Mat4d.Identity) });
                var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.True(read.Count == 1 && read[0].Shape is BrepShape, what + ": OpenCascade's chamfer read back");
                Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, near, what + ": OpenCascade's");
                Assert.Equal(((BrepShape)read[0].Shape!).Faces.Count(), made.Faces.Count(), what + ": as many faces as OpenCascade's");
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>
    /// A flat on a post about a tenth of the radius from the axis, every edge chamfered. The facet at each end of
    /// the flat then lies in a plane that passes close by the tip of the cone the rim's chamfer is part of (0.1
    /// away at 1 from the axis, through it near 0.8), and the cut of that cone by that plane was left out as
    /// often as not (see SplitTests.AConeCutCloseByItsTip): the chamfer after the facets did not close, and the
    /// body was made the ordinary way with points for corners, 0.17 mm3 too large. Of 27 places between 0.6 and
    /// 1.12 that was so at 14. Four of those 14 here: four facets, and OpenCascade's volume.
    /// </summary>
    [Test]
    public static void AFlatOnAPostNearItsAxisHasItsFacets()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        foreach (var (at, volume) in new[] { (0.62, 5032.917645), (0.8, 5140.433866), (1.0, 5259.723639), (1.02, 5271.640836) })
        {
            string what = $"a post with its flat at {at}";
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, b.Cylinder(Frame3d.XY, 10, 30), new[] { b.Box(new Frame3d(new Vec3d(at, -20, -5), Vec3d.UnitX, Vec3d.UnitY), 20, 40, 40) });
            var every = Enumerable.Range(0, body.Edges().Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, 0.8);
            Assert.Null(Fault(body, made, 0.8, false), what);
            Assert.Equal(14, made.Faces.Count(), what + ": faces");
            Assert.Equal(4, made.Faces.Count(f => f.Surface is PlaneSurface && f.Loops.Sum(l => l.Coedges.Count) == 3), what + ": flat three-sided faces");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-7, what + ": volume");
            if (occ == null) continue;
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-corner-{Guid.NewGuid():N}.step");
            try
            {
                occ.ExportStep(path, new[] { new ExportItem("made", occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, 0.8), null, Mat4d.Identity) });
                var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.True(read.Count == 1 && read[0].Shape is BrepShape, what + ": OpenCascade's chamfer read back");
                Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, 5e-8, what + ": OpenCascade's");
                Assert.Equal(((BrepShape)read[0].Shape!).Faces.Count(), made.Faces.Count(), what + ": as many faces as OpenCascade's");
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>What is on the outer side of a plane (through a point, with its normal pointing out), taken off a body.</summary>
    private static Shape Less(IGeometryKernel b, Shape body, Vec3d through, Vec3d outward)
    {
        var n = outward.Normalized();
        var u = n.AnyPerpendicular().Normalized();
        var w = Vec3d.Cross(n, u);
        return b.Boolean(BooleanOp.Subtract, body, new[] { b.Box(new Frame3d(through - u * 200 - w * 200, u, w), 400, 400, 200) });
    }

    /// <summary>
    /// A chamfer on all three edges of a corner between flat faces that do not stand square to one another: every
    /// corner of a prism that is not a box, of a tapered block, of a pocket with slanted or more than four walls.
    /// Until v119 these were declined outright. They follow the rule found for corners with a curved face
    /// (CornerFacet.Foot): the flat three-sided facet through the three crossing points of the chamfers' side
    /// lines, or two of the chamfers joined across the third by a patch of four sides, which is flat where its four
    /// corners lie in a plane (a hexagon's corner) and twisted where they do not (a triangle's).
    /// The bodies: prisms of five, six, eight and three sides; a wedge of 115 degrees, with a patch at its blunt
    /// corner and at its sharp one; blocks with leaning sides, square and six-sided; a tetrahedron; pockets of six
    /// and three sides and a five-sided boss, where the corners at the mouth and at the foot have an outside edge
    /// and inside ones; a boss with leaning sides; a six-sided nut; a dovetail and a dovetail slot; a block with
    /// two faces askew, no two of its angles alike. Each has OpenCascade's volume to a thousand-millionth and its
    /// number of faces.
    /// Since v120 the patch is made with a piece cut out of the corner before any edge is chamfered
    /// (CornerFacet.Patch), which waits for no other corner. Until then two of these were declined, their sharp
    /// corners each waiting for the next one's chamfers in a ring: the prism on a right-angled triangle and the one
    /// on a rhombus. A sharper wedge still (30 degrees) is here with them.
    /// </summary>
    [Test]
    public static void CornersBetweenFlatFacesThatAreNotSquareAreChamfered()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        Shape Slab(double x, double y, double z, double lx, double ly, double lz) => b.Box(new Frame3d(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY), lx, ly, lz);
        // A prism of n sides, r from its axis to each side, 12 high; with a lean its sides tip inwards (or outwards).
        Shape Prism(int n, double r, double lean = 0)
        {
            var s = Slab(-50, -50, 0, 100, 100, 12);
            for (int i = 0; i < n; i++) { double a = 2 * Math.PI * i / n; var dir = new Vec3d(Math.Cos(a), Math.Sin(a), 0); s = Less(b, s, dir * r, dir + Vec3d.UnitZ * lean); }
            return s;
        }
        Shape Wedge(double degrees) { double t = (180 - degrees) * Math.PI / 180; return Less(b, Slab(0, 0, 0, 30, 20, 12), new Vec3d(20, 0, 0), new Vec3d(Math.Sin(t), -Math.Cos(t), 0)); }
        Shape Tetrahedron()
        {
            var s = Slab(-50, -50, -50, 100, 100, 100);
            foreach (var n in new[] { new Vec3d(1, 1, 1), new Vec3d(1, -1, -1), new Vec3d(-1, 1, -1), new Vec3d(-1, -1, 1) }) s = Less(b, s, n.Normalized() * 5, n);
            return s;
        }
        Shape Dovetail(double half, double length, double from) => Less(b, Less(b, Slab(-15, from, 0, 30, length, 12), new Vec3d(half, 0, 0), new Vec3d(1, 0, 0.5)), new Vec3d(-half, 0, 0), new Vec3d(-1, 0, 0.5));
        Shape Raised(Shape tool, double by) => b.Transform(tool, Mat4d.Translate(new Vec3d(0, 0, by)));
        foreach (var (what, make, faces, volume) in new (string, Func<Shape>, int, double)[]
        {
            ("a five-sided prism", () => Prism(5, 10), 32, 4297.359263),
            ("a six-sided prism", () => Prism(6, 10), 38, 4095.051022),
            ("an eight-sided prism", () => Prism(8, 10), 50, 3914.477537),
            ("a three-sided prism", () => Prism(3, 6), 20, 2197.352916),
            ("a wedge of 115 degrees", () => Wedge(115), 26, 5848.622670),
            ("a block with steeply leaning sides", () => Prism(4, 10, 0.6), 26, 2128.237320),
            ("a six-sided block with leaning sides", () => Prism(6, 10, 0.3), 38, 2787.145700),
            ("a tetrahedron", Tetrahedron, 14, 1690.311484),
            ("a six-sided pocket", () => b.Boolean(BooleanOp.Subtract, Slab(-20, -20, 0, 40, 40, 12), new[] { Raised(Prism(6, 8), 4) }), 63, 17323.765980),
            ("a three-sided pocket", () => b.Boolean(BooleanOp.Subtract, Slab(-20, -20, 0, 40, 40, 12), new[] { Raised(Prism(3, 5), 4) }), 45, 18052.072488),
            ("a five-sided boss", () => b.Boolean(BooleanOp.Union, Slab(-20, -20, -6, 40, 40, 6), new[] { Prism(5, 8) }), 57, 12265.266566),
            ("a boss with leaning sides", () => b.Boolean(BooleanOp.Union, Slab(-20, -20, -6, 40, 40, 6), new[] { Prism(4, 8, 0.25) }), 51, 11547.760985),
            ("a six-sided nut", () => b.Boolean(BooleanOp.Subtract, Prism(6, 10), new[] { b.Cylinder(new Frame3d(new Vec3d(0, 0, -5), Vec3d.UnitX, Vec3d.UnitY), 5, 30) }), 41, 3131.394703),
            ("a dovetail", () => Dovetail(8, 20, 0), 26, 2349.621844),
            ("a dovetail slot", () => b.Boolean(BooleanOp.Subtract, Slab(-20, -20, 0, 40, 40, 12), new[] { Raised(Dovetail(6, 60, -30), 5) }), 50, 16693.270562),
            ("a block with two faces askew", () => Less(b, Less(b, Slab(0, 0, 0, 30, 20, 12), new Vec3d(22, 0, 0), new Vec3d(1, -0.3, 0.2)), new Vec3d(0, 16, 0), new Vec3d(0.2, 1, 0.35)), 26, 3066.966070),
            ("a prism on a right-angled triangle", () => Wedge(45), 20, 2349.670308),
            ("a prism on a triangle with a corner of 30 degrees", () => Wedge(30), 20, 1344.428208),
            ("a prism on a rhombus", () => Less(b, Less(b, Slab(-30, 0, 0, 60, 15, 12), new Vec3d(15, 0, 0), new Vec3d(Math.Sin(Math.PI / 3), -Math.Cos(Math.PI / 3), 0)), new Vec3d(-15, 0, 0), new Vec3d(-Math.Sin(Math.PI / 3), Math.Cos(Math.PI / 3), 0)), 26, 5328.600624),
        })
        {
            var body = (BrepShape)make();
            var every = Enumerable.Range(0, body.Edges().Count).ToList();
            var made = (BrepShape)b.Chamfer(body, every, 0.8);
            Assert.Null(Fault(body, made, 0.8, false), what);
            Assert.Equal(faces, made.Faces.Count(), what + ": faces");
            Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-9, what + ": volume");
            if (occ == null) continue;
            string path = Path.Combine(Path.GetTempPath(), $"tarazed-corner-{Guid.NewGuid():N}.step");
            try
            {
                occ.ExportStep(path, new[] { new ExportItem("made", occ.Chamfer(occ.Deserialize(b.ToOpenCascade(body)), every, 0.8), null, Mat4d.Identity) });
                var read = b.ImportStep(path, TessellationOptions.Default).Walk().SelectMany(n => n.Node.Bodies).ToList();
                Assert.True(read.Count == 1 && read[0].Shape is BrepShape, what + ": OpenCascade's chamfer read back");
                Assert.RelNear(b.MassProperties(read[0].Shape!).Volume, b.MassProperties(made).Volume, 1e-9, what + ": OpenCascade's");
                Assert.Equal(((BrepShape)read[0].Shape!).Faces.Count(), made.Faces.Count(), what + ": as many faces as OpenCascade's");
            }
            finally { File.Delete(path); }
        }
    }

    /// <summary>
    /// The same in the list. A block with a hole drilled in it and a post cut out through the hole: where the two
    /// rims and the line between the two round walls meet, four flat facets, OpenCascade's body to the last digit
    /// given. A slotted plate with a cone cut through the slot's round end: there two rims are joined across the
    /// end of the chamfer along the ridge between the two walls, OpenCascade's body to a ten-thousandth. And a
    /// block with a hole and a pocket cut into the hole: two flat facets at the top of the hole's wall, where
    /// OpenCascade has one facet and one patch (its body is 0.03 mm3 smaller). Since v117 also the drilled block
    /// with a cone cut out through the hole: 41 faces as OpenCascade's, and its volume to a thousandth (its
    /// corners' edges are done in turns there, see BrepKernel.Turns).
    /// </summary>
    [Test]
    public static void TheListsCornersOfThreeLikeChamfersWithACurvedFaceAreMade()
    {
        Assert.Equal(38, Does(147, 4, false, 20389.360727).Faces.Count());
        Assert.Equal(32, Does(73, 4, false, 10360.369396).Faces.Count());
        Assert.Equal(58, Does(145, 4, false, 19960.618016).Faces.Count());
        Assert.Equal(41, Does(151, 4, false, 21174.242458).Faces.Count());
    }

    /// <summary>
    /// Every body of the list with every pick, rounded and chamfered, one line each. TARAZED_BLENDS=1000 (the numbers
    /// the picks are drawn with), TARAZED_BLENDS_SIZES=0.8, TARAZED_BLENDS_PART=0/2 to share the list between processes,
    /// TARAZED_BLENDS_ONLY=14,22.0 for some bodies or cases only, TARAZED_BLENDS_OCC=1 to have OpenCascade's outcome
    /// written after each case the kernel declines (2: and whether what it made is the shape asked for; with
    /// TARAZED_BLENDS_KEEP=folder the STEP files of those that could not be read back are kept there). Fails if
    /// anything the kernel made has a fault.
    /// </summary>
    [Test]
    public static void TheWholeList()
    {
        if (Environment.GetEnvironmentVariable("TARAZED_BLENDS") is not { Length: > 0 } seeds) { Assert.Skip("set TARAZED_BLENDS to the numbers to draw the picks with (TARAZED_BLENDS=1000)"); return; }
        var b = K.Brep;
        var bodies = Bodies();
        var part = (Environment.GetEnvironmentVariable("TARAZED_BLENDS_PART") ?? "0/1").Split('/').Select(int.Parse).ToArray();
        string only = Environment.GetEnvironmentVariable("TARAZED_BLENDS_ONLY") ?? "";
        var sizes = (Environment.GetEnvironmentVariable("TARAZED_BLENDS_SIZES") ?? "0.8").Split(',').Select(double.Parse).ToArray();
        int made = 0, declined = 0; var faulty = new List<string>();
        // TARAZED_BLENDS_OCC=1: what OpenCascade makes of each one the kernel declines, after the kernel's own words.
        OcctKernel? occ = null;
        if (Environment.GetEnvironmentVariable("TARAZED_BLENDS_OCC") is { Length: > 0 }) OcctKernel.TryCreate(out occ, out _);
        using var closing = occ;
        foreach (int seed in seeds.Split(',').Select(int.Parse))
            for (int bi = 0; bi < bodies.Count; bi++)
            {
                if (bi % part[1] != part[0]) continue;
                if (only.Length > 0 && !only.Split(',').Select(x => x.Split('.')[0]).Contains(bi.ToString())) continue;
                BrepShape body;
                try { body = (BrepShape)bodies[bi].Make(); }
                catch (Exception e) { Console.WriteLine($"{bi}: {bodies[bi].Name} :: BODY NOT MADE [{Reason(e.Message)}]"); continue; }
                var edges = body.Edges();
                Console.WriteLine($"BASE {bi} {b.MassProperties(body).Volume:F6}");
                var picks = Picks(body, seed + bi);
                for (int pi = 0; pi < picks.Count; pi++)
                    foreach (double size in sizes)
                    {
                        if (only.Length > 0 && !only.Split(',').Any(x => x == bi.ToString() || x == $"{bi}.{pi}")) continue;
                        var line = new System.Text.StringBuilder($"{bi}.{pi}: {bodies[bi].Name} / {picks[pi].Name} ({picks[pi].Edges.Count} of {edges.Count}: {string.Join(",", picks[pi].Edges.Take(6).Select(i => edges[i].Curve is BSpline3 sp ? "S" + sp.Degree : edges[i].Curve is Line3 ? "L" : edges[i].Curve is Ellipse3 ? "E" : "-"))}) / {size} ::");
                        foreach (bool round in new[] { true, false })
                        {
                            var clock = System.Diagnostics.Stopwatch.StartNew();
                            string name = round ? "round" : "chamfer";
                            try
                            {
                                var result = round ? b.Fillet(body, picks[pi].Edges, size) : b.Chamfer(body, picks[pi].Edges, size);
                                long took = clock.ElapsedMilliseconds;
                                string? fault = Fault(body, result, size, round);
                                if (fault != null) faulty.Add($"{seed}/{bi}.{pi} {name} {size}: {fault}");
                                made++;
                                line.Append($" {name} ok {took}ms{(fault == null ? "" : " " + fault)} v={b.MassProperties(result).Volume:F6} |");
                            }
                            catch (KernelException e) { declined++; line.Append($" {name} {(e.Message.Contains("does not fit") ? "NOFIT" : "DECLINED")} {clock.ElapsedMilliseconds}ms [{Reason(e.Message)}] |"); if (occ != null) line.Append(" " + Theirs(occ, b, body, picks[pi].Edges, size, round)); }
                            catch (Exception e) { faulty.Add($"{seed}/{bi}.{pi} {name} {size}: {e.GetType().Name}"); line.Append($" {name} CRASHED {clock.ElapsedMilliseconds}ms [{e.GetType().Name}: {Reason(e.Message)}] |"); }
                        }
                        Console.WriteLine(line.ToString()); Console.Out.Flush();
                    }
            }
        Console.WriteLine($"  {made + declined} rounds and chamfers: {made} made, {declined} declined, {faulty.Count} made with a fault");
        Assert.True(faulty.Count == 0, $"{faulty.Count} made with a fault: " + string.Join("; ", faulty.Take(5)));
    }

    /// <summary>
    /// What OpenCascade makes of a round or chamfer: "occ ok" with the volume and whether its own check passes the
    /// body, and whether the volume changed at all from the body's; or "occ FAILED" with what it said.
    /// </summary>
    private static string Theirs(OcctKernel occ, BrepKernel b, BrepShape body, IReadOnlyList<int> edges, double size, bool round)
    {
        try
        {
            var theirs = occ.Deserialize(b.ToOpenCascade(body));
            double before = occ.MassProperties(theirs).Volume;
            var made = round ? occ.Fillet(theirs, edges, size) : occ.Chamfer(theirs, edges, size);
            double after = occ.MassProperties(made).Volume;
            bool valid = occ.IsValid(made, out _);
            string shape = "";
            // TARAZED_BLENDS_OCC=2: and whether the body it made is the shape asked for, by the same test the
            // kernel's own bodies are put to (Shaped), on OpenCascade's body written to a STEP file and read back.
            // OpenCascade's rounds are fitted surfaces a few ten-thousandths of a millimetre off the ball's, so
            // the test's own "off by" is what to read: thousandths are a round, tenths are something else.
            if (valid && Environment.GetEnvironmentVariable("TARAZED_BLENDS_OCC") == "2")
            {
                string path = Path.Combine(Path.GetTempPath(), $"tarazed-blend-{Guid.NewGuid():N}.step");
                try
                {
                    occ.ExportStep(path, new[] { new ExportItem("made", made, null, Mat4d.Identity) });
                    var document = b.ImportStep(path, TessellationOptions.Default);
                    var read = document.Walk().SelectMany(n => n.Node.Bodies).ToList();
                    // (Not read back as one exact body: with the reader's own reason. TARAZED_BLENDS_KEEP=folder keeps the file.)
                    if (read.Count != 1 || read[0].Shape is not BrepShape back)
                    {
                        shape = $" shape ? ({read.Count} bodies, {read.Count(x => x.Shape != null)} read exactly: {Reason(document.Warnings.FirstOrDefault(w => w.Contains("mesh only")) ?? "")})";
                        if (Environment.GetEnvironmentVariable("TARAZED_BLENDS_KEEP") is { Length: > 0 } keep) File.Copy(path, Path.Combine(keep, $"occ-{(round ? "round" : "chamfer")}-{edges.Count}-{Math.Abs(after):F3}.step"), true);
                    }
                    else shape = " shape " + (Shaped(body, back, size, round, b.Tessellate(back, TessellationOptions.Default)) ?? "ok");
                }
                catch (Exception e) { shape = " shape ? (" + Reason(e.Message) + ")"; }
                finally { File.Delete(path); }
            }
            // (And how many solids it is: OpenCascade's blend can come back as a skin that is not closed, which it
            // still measures and calls valid.)
            int solids = occ.SolidCount(made);
            return $"{{occ ok {(valid ? "valid" : "INVALID")} {(solids == 1 ? "" : $"SOLIDS={solids} ")}{(Math.Abs(after - before) <= 1e-9 * Math.Abs(before) ? "UNCHANGED" : $"dv={after - before:F4}")}{shape}}}";
        }
        catch (Exception e) { return $"{{occ FAILED {Reason(e.Message)}}}"; }
    }

    /// <summary>
    /// Whether the new faces of a rounded or chamfered body are the shape asked for, judged from the body it was made
    /// from alone (nothing of how the kernel made them is used). A point of a round's face is where a ball of the
    /// round's radius lies against the body: its centre, the radius away along the face's normal, is the radius away
    /// from two of the body's own surfaces (or from one and from an edge, where the ball swings round a corner). A
    /// round that stops has a flat end, which lies in the corner it would have gone on to round (see FlatEnd), or,
    /// where the faces there are not flat, is the round's own cross-section through that corner (see CrossSection). A
    /// chamfer's face ends, on each of the old faces, at most the chamfer's size from a picked edge; except the
    /// side of the patch that joins two chamfers under a third at a corner of three, which by the author's ruling (v158)
    /// is the right shape there and has a rule of its own to meet (see PatchSide). Both rules are asked of the
    /// points the new faces are drawn from and, since v158, of seven places along every edge of a new face that
    /// lies on one of the body's own surfaces (a straight edge on a flat face is drawn with its two ends and
    /// nothing between). Null when all is as it should be, a few words on what is not otherwise. What each
    /// side that was asked the patch's rule is, or lacks, goes into <paramref name="notes"/> when given.
    /// </summary>
    internal static string? Shaped(BrepShape body, BrepShape made, double size, bool round, ShapeMesh mesh, List<string>? notes = null)
    {
        // (A place to look from is given, any: at a pole a surface answers with the longitude it was given.)
        var none = new Vec2d(0, 0);
        var surfaces = body.Solids.SelectMany(s => s.Faces).Select(f => f.Surface).Distinct().ToList();
        List<Edge> edges = body.Edges().Where(e => !e.IsDegenerate && e.Curve != null).ToList();
        // How far a point is from a surface: from the surface's own answer for where the point is (which for a point
        // off a cone is the place at the point's height, not the nearest), a few steps to the place where the line
        // to the point stands square to the surface.
        double Far(Surface s, Vec3d p)
        {
            var uv = s.Inverse(p, none);
            double best = Vec3d.Distance(p, s.At(uv.X, uv.Y));
            for (int it = 0; it < 12; it++)
            {
                s.Eval(uv.X, uv.Y, out var q, out var su, out var sv);
                double a = Vec3d.Dot(su, su), b = Vec3d.Dot(su, sv), c = Vec3d.Dot(sv, sv), f = Vec3d.Dot(p - q, su), g = Vec3d.Dot(p - q, sv), det = a * c - b * b;
                if (!(Math.Abs(det) > 1e-14 * a * c) || !(a * c > 0)) break;
                var next = new Vec2d(uv.X + (f * c - g * b) / det, uv.Y + (g * a - f * b) / det);
                double d = Vec3d.Distance(p, s.At(next.X, next.Y));
                if (!(d < best)) break;
                (uv, best) = (next, d);
            }
            return best;
        }
        // (The nearest place of an edge: looked for from the nearest of a row of places along it, since a long edge
        // that curls round has several places that are nearest for a little way either side.)
        (double Far, bool AtEnd) Nearest(Edge e, Vec3d p, bool carriedOn = false) { var (far, _, atEnd) = NearestAt(e, p, carriedOn); return (far, atEnd); }
        (double Far, double T, bool AtEnd) NearestAt(Edge e, Vec3d p, bool carriedOn = false)
        {
            // (Carried on: along the edge's curve a little past its two ends as well, as far as the curve goes.)
            double from = e.T0, to = e.T1;
            if (carriedOn)
            {
                double more = 3 * size / Math.Max(e.Curve!.Deriv(e.T0).Length, 1e-9);
                from -= more; to += more;
                if (e.Curve is BSpline3 spline) { from = Math.Max(from, spline.First); to = Math.Min(to, spline.Last); }
            }
            double best = e.T0, least = double.MaxValue;
            for (int k = 0; k <= 96; k++) { double t = from + (to - from) * k / 96, d = Vec3d.Distance(p, e.Curve!.At(t)); if (d < least) { least = d; best = t; } }
            // (Then to the place where the line to the point stands square to the edge. Not by the curve's own
            // answer for where the point is: for a point off an ellipse that is the place at the point's angle.)
            for (int it = 0; it < 12; it++)
            {
                Vec3d q = e.Curve!.At(best), d1 = e.Curve!.Deriv(best), d2 = e.Curve.Deriv2(best);
                double slope = Vec3d.Dot(q - p, d1), bend = Vec3d.Dot(d1, d1) + Vec3d.Dot(q - p, d2);
                if (!(bend > 0)) break;
                double next = Math.Clamp(best - slope / bend, from, to), d = Vec3d.Distance(p, e.Curve.At(next));
                if (!(d < least)) break;
                (best, least) = (next, d);
            }
            return (least, best, best <= e.T0 + 1e-9 * (e.T1 - e.T0) || best >= e.T1 - 1e-9 * (e.T1 - e.T0));
        }
        // Whether a point lies on one of the body's faces: on its surface and within its outline (a turn of the
        // surface on or back where it closes on itself), or within a hair of an edge of it.
        var outlines = body.Solids.SelectMany(s => s.Faces).Select(f => (F: f, Polygon: f.Loops.SelectMany(l => TarazedCad.Kernel.Brep.PlaneSplit.Polygon(l)).ToList())).ToList();
        bool OnAFace(Vec3d p)
        {
            if (edges.Any(e => Nearest(e, p).Far < 1e-4)) return true;
            foreach (var (f, polygon) in outlines)
            {
                if (!(Far(f.Surface, p) < 1e-6)) continue;
                var uv = f.Surface.Inverse(p, none);
                for (int i = -1; i <= 1; i++)
                    for (int j = -1; j <= 1; j++)
                    {
                        if ((i != 0 && !(f.Surface.UPeriod > 0)) || (j != 0 && !(f.Surface.VPeriod > 0))) continue;
                        if (TarazedCad.Kernel.Brep.PlaneSplit.Inside(polygon, new Vec2d(uv.X + i * f.Surface.UPeriod, uv.Y + j * f.Surface.VPeriod))) return true;
                    }
            }
            return false;
        }
        // The flat end of a round that stops part of the way along a run (where the edge beyond was not picked): a
        // new flat face square to one of the body's straight edges between flat faces, at a place along it, every
        // point of it in the corner piece a ball of the round's radius leaves there: between the edge's two faces,
        // on the edge's side of the line through the two places where the ball touches them, and not inside the ball.
        bool FlatEnd(PlaneSurface end, List<Vec3d> points)
        {
            var normal = Vec3d.Cross(end.X, end.Y).Normalized();
            foreach (var e in edges)
            {
                if (e.Curve is not Line3) continue;
                Vec3d along = (e.V1.P - e.V0.P).Normalized();
                if (Math.Abs(Vec3d.Dot(normal, along)) < 1 - 1e-9) continue;
                double at = Vec3d.Dot(end.O - e.V0.P, along);
                if (at < -1e-6 || at > Vec3d.Distance(e.V0.P, e.V1.P) + 1e-6) continue;
                var between = Rolling.Between(body, e);
                if (between.Count != 2 || ReferenceEquals(between[0].F, between[1].F) || !between.All(x => x.F.Surface is PlaneSurface)) continue;
                Vec3d into1, into2;
                try { (_, into1, into2, _) = Blend.Corner(e, between); } catch (KernelException) { continue; }
                double half = 0.5 * Math.Acos(Math.Clamp(Vec3d.Dot(into1, into2), -1, 1)), reach = size / Math.Tan(half);
                Vec3d corner = e.V0.P + along * at, middle = (into1 + into2).Normalized(), centre = corner + middle * (size / Math.Sin(half));
                // (Between the faces: on the inner side of each face's line, as seen from the other.)
                Vec3d across1 = (into2 - into1 * Vec3d.Dot(into1, into2)).Normalized(), across2 = (into1 - into2 * Vec3d.Dot(into1, into2)).Normalized();
                if (points.All(p => Math.Abs(Vec3d.Dot(p - corner, along)) < 1e-6 && Vec3d.Dot(p - corner, across1) > -2e-5 && Vec3d.Dot(p - corner, across2) > -2e-5
                    && Vec3d.Dot(p - corner, middle) < reach * Math.Cos(half) + 2e-5 && Vec3d.Distance(p, centre) > size - 2e-5)) return true;
            }
            return false;
        }
        // The mesh's points, face by face, and a few places in the middle of each face (the middles of triangles).
        var byFace = new Dictionary<int, HashSet<int>>();
        var middles = new Dictionary<int, List<Vec3d>>();
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int f = mesh.TriangleFace[t];
            if (!byFace.TryGetValue(f, out var set)) { byFace[f] = set = new HashSet<int>(); middles[f] = new List<Vec3d>(); }
            for (int k = 0; k < 3; k++) set.Add(mesh.Indices[3 * t + k]);
            middles[f].Add((mesh.Positions[mesh.Indices[3 * t]] + mesh.Positions[mesh.Indices[3 * t + 1]] + mesh.Positions[mesh.Indices[3 * t + 2]]) / 3);
        }
        // (The mesh numbers the faces as the body has them.)
        List<Face> faces = made.Faces.ToList();
        if (mesh.Faces.Count != faces.Count) return "the mesh's faces are not the body's";
        // (The surfaces of the made body that are not the starting body's own.)
        var others = faces.Select(f => f.Surface).Distinct().Where(x => !surfaces.Any(y => ReferenceEquals(x, y))).ToList();
        // The flat end of a round that stops where its faces are not flat (the edge beyond was not picked; decided
        // by the author for v150): the round's own cross-section through the corner. Judged from the two bodies alone:
        //  1. a flat face with one outline of three sides, exactly one of them an arc of the radius asked, in the plane;
        //  2. that arc is also a side of one other face, a new one that is not flat: the round that stops;
        //  3. each other side runs from an end of the arc to one and the same corner, in the plane and on the face
        //     beside it, and the ball touches that face at the arc's end (the line from the ball's centre to it
        //     stands square to the face); one of the two faces at least is the body's own, the other the body's
        //     own or a new face that is neither flat nor the round that stops;
        //  4. the plane is square to the way the ball's centre goes: it holds the centre and both touching lines,
        //     which are not one line (what 1 and 3 already come to; asked outright all the same);
        //  5. the corner is on one of the body's own edges, and that edge is still there beyond it: an edge of
        //     the made body other than the three sides starts at the corner and runs along it;
        //  6. every point of the face is in the plane, not inside the ball, on the corner's side of the line
        //     through the two touching places, and on the ball's side of both faces.
        // (A place on a face is looked for from where the made body's own outline has it and then measured: the
        // start is the kernel's, the measure is not.)
        var madeEdges = made.Edges();
        Vec2d Foot(Surface s, Vec3d p, Vec2d from)
        {
            var uv = s.Inverse(p, from);
            double best = Vec3d.Distance(p, s.At(uv.X, uv.Y));
            for (int it = 0; it < 12; it++)
            {
                s.Eval(uv.X, uv.Y, out var q, out var su, out var sv);
                double a = Vec3d.Dot(su, su), b = Vec3d.Dot(su, sv), c = Vec3d.Dot(sv, sv), f = Vec3d.Dot(p - q, su), g = Vec3d.Dot(p - q, sv), det = a * c - b * b;
                if (!(Math.Abs(det) > 1e-14 * a * c) || !(a * c > 0)) break;
                var next = new Vec2d(uv.X + (f * c - g * b) / det, uv.Y + (g * a - f * b) / det);
                double d = Vec3d.Distance(p, s.At(next.X, next.Y));
                if (!(d < best)) break;
                (uv, best) = (next, d);
            }
            return uv;
        }
        bool CrossSection(Face face, PlaneSurface end, List<Vec3d> points)
        {
            var normal = Vec3d.Cross(end.X, end.Y).Normalized();
            double Off(Vec3d p) => Math.Abs(Vec3d.Dot(p - end.O, normal));
            // 1.
            if (face.Loops.Count != 1 || face.Loops[0].Coedges.Count != 3) return false;
            var sides = face.Loops[0].Coedges.Select(c => c.Edge).ToList();
            if (sides.Any(e => e.Curve == null || e.IsDegenerate) || sides.Distinct<Edge>(ReferenceEqualityComparer.Instance).Count() != 3) return false;
            Edge? arc = null; Vec3d centre = default;
            foreach (var e in sides)
            {
                // (The centre of the circle through the side's two ends and its middle.)
                Vec3d a = e.Curve!.At(e.T0), m = e.Curve.At(0.5 * (e.T0 + e.T1)), ab = e.Curve.At(e.T1) - a, am = m - a, up = Vec3d.Cross(ab, am);
                if (!(up.Length > 1e-9 * size * size)) continue;
                var c = a + (Vec3d.Cross(up, ab) * Vec3d.Dot(am, am) + Vec3d.Cross(am, up) * Vec3d.Dot(ab, ab)) / (2 * Vec3d.Dot(up, up));
                bool isArc = true;
                for (int k = 0; k <= 8 && isArc; k++) { var q = e.Curve.At(e.T0 + (e.T1 - e.T0) * k / 8); isArc = Math.Abs(Vec3d.Distance(q, c) - size) < 1e-6 && Off(q) < 1e-6; }
                if (!isArc) continue;
                if (arc != null) return false;
                (arc, centre) = (e, c);
            }
            if (arc == null || Off(centre) > 1e-6) return false;
            // 2.
            var stopped = faces.Where(g => !ReferenceEquals(g, face) && g.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, arc)))).ToList();
            if (stopped.Count != 1 || stopped[0].Surface is PlaneSurface || !others.Any(x => ReferenceEquals(x, stopped[0].Surface))) return false;
            // 3.
            Vec3d? corner = null;
            var touched = new List<(Surface S, bool Old, Vec3d Line, Vec2d At)>();
            foreach (var e in sides.Where(x => !ReferenceEquals(x, arc)))
            {
                bool Ends(Vec3d p) => Vec3d.Distance(p, arc.V0.P) < 1e-6 || Vec3d.Distance(p, arc.V1.P) < 1e-6;
                bool from0 = Ends(e.V0.P);
                if (from0 == Ends(e.V1.P)) return false;
                Vec3d q = from0 ? e.V0.P : e.V1.P, k = from0 ? e.V1.P : e.V0.P;
                if (corner is { } first && Vec3d.Distance(first, k) > 1e-6) return false;
                corner = k;
                var beside = faces.Where(g => !ReferenceEquals(g, face)).SelectMany(g => g.Loops.SelectMany(l => l.Coedges).Where(c => ReferenceEquals(c.Edge, e)).Select(c => (Face: g, Co: c))).ToList();
                if (beside.Count != 1) return false;
                var s = beside[0].Face.Surface;
                bool old = surfaces.Any(x => ReferenceEquals(x, s));
                if (!old && (s is PlaneSurface || ReferenceEquals(s, stopped[0].Surface) || !others.Any(x => ReferenceEquals(x, s)))) return false;
                for (int j = 0; j <= 8; j++)
                {
                    double t = e.T0 + (e.T1 - e.T0) * j / 8;
                    var p = e.Curve!.At(t);
                    var uv = Foot(s, p, beside[0].Co.Pcurve.At(t));
                    if (Off(p) > 1e-6 || Vec3d.Distance(s.At(uv.X, uv.Y), p) > 2e-5) return false;
                }
                var at = Foot(s, q, beside[0].Co.Pcurve.At(from0 ? e.T0 : e.T1));
                if (Vec3d.Distance(s.At(at.X, at.Y), q) > 1e-6 || Math.Abs(Vec3d.Distance(q, centre) - size) > 1e-6) return false;
                s.Eval(at.X, at.Y, out _, out var su, out var sv);
                var square = Vec3d.Cross(su, sv);
                if (!(square.Length > 1e-6 * su.Length * sv.Length)) return false;
                var line = (q - centre).Normalized();
                if (Vec3d.Cross(line, square.Normalized()).Length > 1e-5) return false;
                touched.Add((s, old, line, at));
            }
            if (touched.Count != 2 || corner is not { } end0 || !touched.Any(t => t.Old) || ReferenceEquals(touched[0].S, touched[1].S)) return false;
            // 4.
            var way = Vec3d.Cross(touched[0].Line, touched[1].Line);
            if (!(way.Length > 0.05) || Vec3d.Cross(way.Normalized(), normal).Length > 1e-5) return false;
            // 5.
            var under = edges.Where(e => Nearest(e, end0).Far < 1e-6).ToList();
            if (!madeEdges.Any(e => e.Curve != null && !e.IsDegenerate && !sides.Any(x => ReferenceEquals(x, e))
                && (Vec3d.Distance(e.V0.P, end0) < 1e-6 || Vec3d.Distance(e.V1.P, end0) < 1e-6)
                && under.Any(b => Nearest(b, e.Curve.At(e.T0 + 0.25 * (e.T1 - e.T0))).Far < 1e-6 && Nearest(b, e.Curve.At(0.5 * (e.T0 + e.T1))).Far < 1e-6 && Nearest(b, e.Curve.At(e.T0 + 0.75 * (e.T1 - e.T0))).Far < 1e-6))) return false;
            // 6.
            Vec3d q1 = centre + touched[0].Line * size, q2 = centre + touched[1].Line * size, along = (q2 - q1).Normalized();
            var toCorner = end0 - q1 - along * Vec3d.Dot(end0 - q1, along);
            if (!(toCorner.Length > 1e-6 * size)) return false;
            toCorner = toCorner.Normalized();
            foreach (var p in points)
            {
                if (Off(p) > 1e-6 || Vec3d.Distance(p, centre) < size - 2e-5 || Vec3d.Dot(p - q1, toCorner) < -2e-5) return false;
                foreach (var (s, _, line, at) in touched)
                {
                    // (On the ball's side of the face: measured along the face's own upright at the place under
                    // the point, the same way the ball's centre is from its touching place.)
                    var uv = Foot(s, p, at);
                    s.Eval(uv.X, uv.Y, out var under0, out var su, out var sv);
                    var up = Vec3d.Cross(su, sv);
                    if (!(up.Length > 1e-6 * su.Length * sv.Length)) return false;
                    s.Eval(at.X, at.Y, out _, out var tu, out var tv);
                    double side = Vec3d.Dot(p - under0, up.Normalized()) * Math.Sign(-Vec3d.Dot(line, Vec3d.Cross(tu, tv)));
                    if (side < -2e-5) return false;
                }
            }
            return true;
        }
        // The side of a patch (ruled by the author, v158: "the patch is the rule"). Where three chamfers meet at a corner
        // of the body, two of them along edges of one face (the shared face) and the third along the edge that
        // comes down to that face's corner, the two are joined under the third by a four-sided patch. Each of the
        // two runs along its edge, its cut square to the edge, as far as the cut whose end on the OTHER face
        // beside that edge reaches the third chamfer's side line; from the one cut to the other the patch is
        // carried straight across. So the patch's side on the shared face is not the chamfer's size from an edge
        // all the way: between its ends it cuts off the corner where the two chamfers' side lines would have met.
        // That side is right, and only right, when all of this holds, each asked of the two bodies alone:
        //  1. the new face has one outline of four sides, the side in question between corners P1 and P2, the
        //     sides next to it going from P1 to Y1 and from P2 to Y2;
        //  2. the side lies on ONE of the body's own surfaces and is straight on it: on a flat face the straight
        //     line from P1 to P2; on a cylinder, a cone or a ring the line whose two measures on that surface
        //     (the angle round the axis, and the height along it or the angle round the tube) change in step; on a
        //     ball the line whose longitude and latitude round the ball's axis, as the body's surface carries it,
        //     change in step (the author's ruling, 21 Dec 2026). On a fitted surface "straight in the face's own
        //     measure" says nothing that can be asked without the kernel: no rule, and the side stays a fault;
        //  3. P1 is the chamfer's size from one of the body's edges on that surface, P2 from another, and the two
        //     edges meet at a corner of the body;
        //  4. Y1 is on the other face beside the first edge, in the cut through P1 (square to the edge at the
        //     same place of it), the chamfer's size from that edge and the chamfer's size from a third edge that
        //     ends at the same corner; Y2 the same beside the second edge, with the same third edge;
        //  5. the fourth side, from Y1 to Y2 over the third chamfer's face, is the straight line between them where
        //     that face is flat (where it is not, nothing can be asked of it without the kernel, and nothing is).
        // Null when it is such a side; otherwise what is missing.
        string kindOfShared = "";
        string? PatchSide(Face n, Coedge co)
        {
            var e = co.Edge;
            if (n.Loops.Count != 1 || n.Loops[0].Coedges.Count != 4) return "the face is not four-sided";
            var sides = n.Loops[0].Coedges.Select(c => c.Edge).Where(x => !ReferenceEquals(x, e)).ToList();
            if (sides.Count != 3 || sides.Any(x => x.Curve == null || x.IsDegenerate)) return "the face is not four-sided";
            Vec3d p1 = e.V0.P, p2 = e.V1.P;
            bool At(Vec3d a, Vec3d b) => Vec3d.Distance(a, b) < 1e-6;
            Vec3d? OtherEnd(Vec3d corner)
            {
                var from = sides.Where(x => At(x.V0.P, corner) != At(x.V1.P, corner)).ToList();
                return from.Count == 1 ? (At(from[0].V0.P, corner) ? from[0].V1.P : from[0].V0.P) : null;
            }
            if (OtherEnd(p1) is not { } y1 || OtherEnd(p2) is not { } y2 || At(y1, y2) || At(p1, p2)) return "the face's corners are not four";
            var places = Enumerable.Range(0, 9).Select(k => e.Curve!.At(e.T0 + (e.T1 - e.T0) * k / 8)).ToList();
            string why = "the side is not on one of the body's surfaces";
            foreach (var shared in surfaces.Where(x => places.All(q => Far(x, q) < 1e-6)))
            {
                // 2.
                double bent = 0;
                if (shared is PlaneSurface)
                {
                    var along = (p2 - p1).Normalized();
                    bent = places.Max(q => (q - p1 - along * Vec3d.Dot(q - p1, along)).Length);
                }
                else if (shared is CylinderSurface or ConeSurface or TorusSurface or SphereSurface)
                {
                    var uvs = new List<Vec2d>();
                    foreach (var q in places)
                    {
                        var uv = shared.Inverse(q, uvs.Count > 0 ? uvs[^1] : none);
                        if (uvs.Count > 0)
                        {
                            if (shared.UPeriod > 0) uv = new Vec2d(uv.X - shared.UPeriod * Math.Round((uv.X - uvs[^1].X) / shared.UPeriod), uv.Y);
                            if (shared.VPeriod > 0) uv = new Vec2d(uv.X, uv.Y - shared.VPeriod * Math.Round((uv.Y - uvs[^1].Y) / shared.VPeriod));
                        }
                        uvs.Add(uv);
                    }
                    Vec2d d = uvs[^1] - uvs[0];
                    double dd = d.X * d.X + d.Y * d.Y;
                    if (!(dd > 0)) { why = "the side has no length in the face's measure"; continue; }
                    for (int k = 0; k < places.Count; k++)
                    {
                        double part = ((uvs[k].X - uvs[0].X) * d.X + (uvs[k].Y - uvs[0].Y) * d.Y) / dd;
                        bent = Math.Max(bent, Vec3d.Distance(places[k], shared.At(uvs[0].X + part * d.X, uvs[0].Y + part * d.Y)));
                    }
                }
                else { why = $"no rule for a patch's side on a {shared.GetType().Name.Replace("Surface", "").ToLowerInvariant()} face"; continue; }
                if (bent > 2e-5) { why = $"the side is not straight on its face (off by {bent:G3})"; continue; }
                // 3.
                var onShared = edges.Where(x => Far(shared, x.Curve!.At(x.T0)) < 1e-6 && Far(shared, x.Curve.At(0.5 * (x.T0 + x.T1))) < 1e-6 && Far(shared, x.Curve.At(x.T1)) < 1e-6).ToList();
                if (onShared.Count < 2) { why = "the face has not two edges of the body"; continue; }
                var e1 = onShared.MinBy(x => Math.Abs(NearestAt(x, p1).Far - size))!;
                var e2 = onShared.Where(x => !ReferenceEquals(x, e1)).MinBy(x => Math.Abs(NearestAt(x, p2).Far - size))!;
                var (far1, t1, end1) = NearestAt(e1, p1);
                var (far2, t2, end2) = NearestAt(e2, p2);
                if (Math.Abs(far1 - size) > 2e-5 || Math.Abs(far2 - size) > 2e-5 || end1 || end2) { why = $"its ends are not the chamfer's size from two edges of the face ({far1:G6}, {far2:G6})"; continue; }
                // (Two edges may meet at both their ends, the two halves of a rim: the corner is whichever of the
                // two has what follows.)
                var corners = new List<Vec3d>();
                foreach (var a in new[] { e1.V0.P, e1.V1.P }) foreach (var b in new[] { e2.V0.P, e2.V1.P }) if (At(a, b) && !corners.Any(c => At(c, a))) corners.Add(a);
                if (corners.Count == 0) { why = "the two edges do not meet at a corner"; continue; }
                // 4.
                string? lacks = null;
                foreach (var v in corners)
                {
                var thirds = edges.Where(x => !ReferenceEquals(x, e1) && !ReferenceEquals(x, e2) && (At(x.V0.P, v) || At(x.V1.P, v))).ToList();
                string? Beside(Edge edge, double t, Vec3d p, Vec3d y, out List<Edge> third)
                {
                    third = new List<Edge>();
                    Vec3d middle = edge.Curve!.At(0.5 * (edge.T0 + edge.T1));
                    if (!surfaces.Any(x => !ReferenceEquals(x, shared) && Far(x, y) < 1e-6 && Far(x, middle) < 1e-6 && Far(x, edge.Curve.At(t)) < 1e-6)) return "the corner beside it is not on the edge's other face";
                    var (far, ty, _) = NearestAt(edge, y);
                    if (Math.Abs(far - size) > 2e-5) return $"the corner beside it is not the chamfer's size from the edge ({far:G6})";
                    double apart = Vec3d.Distance(edge.Curve.At(t), edge.Curve.At(ty));
                    if (apart > 2e-5) return $"the corner beside it is not in the same cut (off by {apart:G3} along the edge)";
                    third = thirds.Where(x => Math.Abs(NearestAt(x, y).Far - size) <= 2e-5).ToList();
                    return third.Count > 0 ? null : $"the corner beside it is not on the third chamfer's side line ({string.Join(", ", thirds.Select(x => NearestAt(x, y).Far.ToString("G6")))})";
                }
                if (Beside(e1, t1, p1, y1, out var third1) is { } no1) { lacks = no1; continue; }
                if (Beside(e2, t2, p2, y2, out var third2) is { } no2) { lacks = no2; continue; }
                if (!third1.Any(x => third2.Any(z => ReferenceEquals(x, z)))) { lacks = "the two corners beside it are not on one third chamfer's side lines"; continue; }
                // 5.
                var upper = sides.Single(x => (At(x.V0.P, y1) && At(x.V1.P, y2)) || (At(x.V0.P, y2) && At(x.V1.P, y1)));
                var over = faces.Where(g => !ReferenceEquals(g, n) && g.Loops.Any(l => l.Coedges.Any(c => ReferenceEquals(c.Edge, upper)))).ToList();
                if (over.Count == 1 && over[0].Surface is PlaneSurface)
                {
                    var along = (y2 - y1).Normalized();
                    double bow = Enumerable.Range(0, 9).Select(k => upper.Curve!.At(upper.T0 + (upper.T1 - upper.T0) * k / 8)).Max(q => (q - y1 - along * Vec3d.Dot(q - y1, along)).Length);
                    if (bow > 2e-5) { lacks = $"its upper side is not straight on the third chamfer's flat face (off by {bow:G3})"; continue; }
                }
                kindOfShared = shared.GetType().Name.Replace("Surface", "").ToLowerInvariant();
                return null;
                }
                why = lacks ?? why;
            }
            return why;
        }
        // (Asked once for each side; what it lacks, if it is none, goes into the notes for whoever wants to know.)
        var patchSides = new Dictionary<Edge, string?>(ReferenceEqualityComparer.Instance);
        bool IsPatchSide(Face n, Coedge co)
        {
            if (!patchSides.TryGetValue(co.Edge, out var lacks))
            {
                patchSides[co.Edge] = lacks = PatchSide(n, co);
                Vec3d m = co.Edge.Curve!.At(0.5 * (co.Edge.T0 + co.Edge.T1));
                notes?.Add($"{m.X:F3},{m.Y:F3},{m.Z:F3}: {(lacks == null ? $"a patch's side on a {kindOfShared} face" : "no patch's side: " + lacks)}");
            }
            return lacks == null;
        }
        int tried = 0, wrong = 0, news = 0; double worst = 0; string where = "";
        // (And the places asked along the edges of the new faces, counted apart: see below.)
        int triedAlong = 0, wrongAlong = 0; double worstAlong = 0; string whereAlong = "";
        // The two rules, each for one place. A round: how far the ball that lies against the face at the place is
        // from lying against the body (see the summary). A chamfer: how much farther than the chamfer's size the
        // place is from the nearest edge of the body.
        double RoundOff(Vec3d p, Vec3d n, Surface own)
        {
            double least = double.MaxValue;
            foreach (var c in new[] { p - n * size, p + n * size })
            {
                var offs = surfaces.Select(s => Math.Abs(Far(s, c) - size)).OrderBy(x => x).ToList();
                double second = offs.Count > 1 ? offs[1] : double.MaxValue;
                if (offs.Count > 0 && offs[0] < 2e-5) second = Math.Min(second, edges.Min(e => Math.Abs(Nearest(e, c).Far - size)));
                // (Or against one of the body's surfaces and one of the other new faces: the round of one edge
                // rolled along the round of another, where every edge of a corner was picked.)
                if (offs.Count > 0 && offs[0] < 2e-5 && second > 2e-5) second = Math.Min(second, others.Where(x => !ReferenceEquals(x, own)).Select(x => Math.Abs(Far(x, c) - size)).DefaultIfEmpty(double.MaxValue).Min());
                least = Math.Min(least, Math.Max(offs.Count > 0 ? offs[0] : double.MaxValue, second));
            }
            return least;
        }
        double ChamferOff(Vec3d p)
        {
            // (From any edge of the body: a chamfer carries on along the edges that a picked one runs smoothly into.)
            // (Nearest an edge's end the side may be farther off: where two chamfers meet at a corner of a
            // face, where a chamfer runs out through a face that stands at a slant across the edge's end.)
            var nearest = edges.Select(e => Nearest(e, p)).MinBy(x => x.Far);
            double far = nearest.Far - size * (nearest.AtEnd ? 2.5 : 1);
            // (Or the chamfer's size from an edge carried on: its side where it runs out past the edge's end.)
            if (far > 2e-5) far = Math.Min(far, edges.Min(e => Nearest(e, p, carriedOn: true).Far) - size);
            return far;
        }
        foreach (var (face, set) in byFace)
        {
            var points = set.ToList();
            var own = faces[face].Surface;
            // An old face: it lies on one of the body's surfaces. Asked of places in the middle of the face, put
            // down on its own surface, and not of its outline: a flat face that ends on a ring all round has
            // every point of its outline on the ring.
            if (surfaces.Any(s => ReferenceEquals(s, own))) continue;
            var inner = middles[face].Where((_, i) => i % Math.Max(1, middles[face].Count / 12) == 0).Select(m => { var uv = own.Inverse(m, none); return own.At(uv.X, uv.Y); }).ToList();
            if (surfaces.Any(s => inner.All(q => Far(s, q) < 1e-6))) continue;
            news++;
            if (round && own is PlaneSurface flat && (FlatEnd(flat, points.Select(i => mesh.Positions[i]).ToList()) || CrossSection(faces[face], flat, points.Select(i => mesh.Positions[i]).ToList()))) continue;
            var found = new List<Vec2d>();
            foreach (int i in points.Where((_, i) => i % Math.Max(1, points.Count / 40) == 0))
            {
                Vec3d p = mesh.Positions[i], n = mesh.Normals[i].Normalized();
                // The normal from the face's own surface (the mesh's normals are for shading), at the point's own
                // place on it. A fitted surface is asked for that place from near by: from the places found for
                // the face's other points, whichever puts this one closest. (Asked from anywhere, it may answer
                // with a place off its far end.)
                {
                    var uv = own.Inverse(p, found.Count > 0 ? found[^1] : none);
                    double off = Vec3d.Distance(own.At(uv.X, uv.Y), p);
                    for (int k = 0; off > 1e-6 && k < found.Count; k += Math.Max(1, found.Count / 16))
                    {
                        var other = own.Inverse(p, found[k]);
                        double d = Vec3d.Distance(own.At(other.X, other.Y), p);
                        if (d < off) (uv, off) = (other, d);
                    }
                    if (off <= 1e-6) found.Add(uv);
                    else if (off > 1e-4) { wrong++; if (off > worst) { worst = off; where = $"{p.X:F3},{p.Y:F3},{p.Z:F3} (off its own face)"; } continue; }
                    // (Not where the surface comes to a point and has no normal: the piece a round turns a
                    // square corner with is part of a ring whose tube reaches its own axis, on the corner's edge.)
                    own.Eval(uv.X, uv.Y, out _, out var su, out var sv);
                    var exact = Vec3d.Cross(su, sv);
                    if (!(exact.Length > 1e-6 * su.Length * sv.Length)) continue;
                    exact = own.Normal(uv.X, uv.Y);
                    if (exact.Length > 1e-12) n = exact.Normalized();
                }
                if (round)
                {
                    tried++;
                    double least = RoundOff(p, n, own);
                    if (least > 2e-5) { wrong++; if (least > worst) { worst = least; where = $"{p.X:F3},{p.Y:F3},{p.Z:F3}"; } }
                }
                else
                {
                    if (!surfaces.Any(s => Far(s, p) < 1e-6)) continue;
                    // Asked of a point on one of the body's own faces. A point of an old face's surface beyond that
                    // face's outline is on skin another chamfer has laid bare (the floor under the corner of a
                    // block whose upright edge was chamfered too, where the floor's chamfers are joined across
                    // that corner): the edges it would be measured from are no longer there.
                    if (!OnAFace(p)) continue;
                    tried++;
                    double far = ChamferOff(p);
                    // (A point of the side of a patch has the patch's rule to meet, not this one: see PatchSide.)
                    if (far > 2e-5 && faces[face].Loops.SelectMany(l => l.Coedges).Any(c => c.Edge.Curve != null && !c.Edge.IsDegenerate && Nearest(c.Edge, p).Far < 1e-6 && IsPatchSide(faces[face], c))) continue;
                    if (far > 2e-5) { wrong++; if (far > worst) { worst = far; where = $"{p.X:F3},{p.Y:F3},{p.Z:F3}"; } }
                }
            }
            // Along the edges (v158). The mesh's points are where the face is drawn from, and a straight edge on a
            // flat face is drawn with its two ends and nothing between: a side of a new face that runs straight
            // across an old flat face was asked nothing but at its ends. So every edge of the new face that lies
            // on one of the body's own surfaces is asked the same rule at seven places between its ends.
            foreach (var co in faces[face].Loops.SelectMany(l => l.Coedges))
            {
                var e = co.Edge;
                if (e.Curve == null || e.IsDegenerate) continue;
                // (A chamfer's side that is farther than its size from an edge somewhere between its ends is asked,
                // once, whether it is the side of a patch; if it is, that is its rule and it has met it.)
                for (int k = 1; k <= 7; k++)
                {
                    double t = e.T0 + (e.T1 - e.T0) * k / 8;
                    var p = e.Curve.At(t);
                    if (!surfaces.Any(s => Far(s, p) < 1e-6)) continue;
                    double off;
                    if (round)
                    {
                        // (The face's own normal at the place, from where the edge has it on the face.)
                        var uv = Foot(own, p, co.Pcurve.At(t));
                        if (Vec3d.Distance(own.At(uv.X, uv.Y), p) > 1e-6) continue;
                        own.Eval(uv.X, uv.Y, out _, out var su, out var sv);
                        var exact = Vec3d.Cross(su, sv);
                        if (!(exact.Length > 1e-6 * su.Length * sv.Length)) continue;
                        exact = own.Normal(uv.X, uv.Y);
                        if (!(exact.Length > 1e-12)) continue;
                        off = RoundOff(p, exact.Normalized(), own);
                    }
                    else
                    {
                        if (!OnAFace(p)) continue;
                        off = ChamferOff(p);
                    }
                    triedAlong++;
                    if (off > 2e-5 && !round && IsPatchSide(faces[face], co)) continue;
                    if (off > 2e-5) { wrongAlong++; if (off > worstAlong) { worstAlong = off; whereAlong = $"{p.X:F3},{p.Y:F3},{p.Z:F3}"; } }
                }
            }
        }
        if (news == 0) return "no new face";
        string? points0 = wrong == 0 ? null : $"{wrong} of {tried} points off, by up to {worst:G3} at {where}";
        if (wrongAlong == 0) return points0;
        return (points0 == null ? "" : points0 + "; ") + $"{wrongAlong} of {triedAlong} places along edges off, by up to {worstAlong:G3} at {whereAlong}";
    }
}
