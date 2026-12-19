using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Rounds on an inside edge and the outside edges it meets, picked together (BrepKernel.InTwoGoes; Rolling:
/// End.Stops). A block 40 by 40 by 20 with a lower block against its side, 20 long, 20 wide and 10 high, set in 10
/// from either side of the taller one. The lower block's top has four edges: the inside one along the taller block
/// and three outside ones. Until v84 the Tarazed kernel declined them together ("one outside edge and one inside edge
/// meet at a corner"); OpenCascade's fillet fails on them too.
///
/// What is right is worked out by hand. The outside rounds are the usual ones (made on their own here, to compare
/// with). The inside round then adds, for a radius r:
///  - along the straight part of the inside edge, between the two outside rounds, the corner piece a ball leaves,
///    (1 - pi/4) r squared, for the edge's length less r at each end that has an outside round;
///  - at each such end a quarter turn of that same corner piece about the outside round's middle line, where the
///    inside round follows the arc the outside round left on the taller block's side. The piece's middle is
///    (5/6 - pi/4) / (1 - pi/4) = 0.22336 r from the outside round's skin, so 1.22336 r from its middle line, and
///    turned a quarter of the way round that is (1 - pi/4) r squared times 1.22336 r times pi/2 = 0.41239 r cubed;
///  - nothing more: it stops there with a flat end, and the upright inside edge below, which was not picked, stays
///    sharp.
/// </summary>
public static class MixedCornerTests
{
    private static Shape Block(double x0, double x1, double y0, double y1, double z0, double z1) =>
        K.Brep.Box(new Frame3d(new Vec3d(x0, y0, z0), Vec3d.UnitX, Vec3d.UnitY), x1 - x0, y1 - y0, z1 - z0);
    private static Shape Body() => K.Brep.Boolean(BooleanOp.Union, Block(0, 40, 0, 40, 0, 20), new[] { Block(40, 60, 10, 30, 0, 10) });
    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-6;
    private static double Ring(double r) => (1 - Math.PI / 4) * r * r * (1 + (5.0 / 6 - Math.PI / 4) / (1 - Math.PI / 4)) * r * Math.PI / 2;

    /// <summary>
    /// That ring cut off level with a flat side that stands the radius from the outside round's middle line (see
    /// <see cref="FlushWithOneSide"/>): summed in small steps. It comes to 0.26167 r cubed.
    /// </summary>
    internal static double CutRing(double r)
    {
        const int n = 1500;
        double Out(double to)
        {
            double sum = 0, h = (to - r) / n;
            for (int i = 0; i < n; i++) { double rho = r + (i + 0.5) * h; sum += (r - Math.Sqrt(Math.Max(0, r * r - (rho - 2 * r) * (rho - 2 * r)))) * rho * h; }
            return sum;
        }
        double total = 0, step = Math.PI / 2 / n;
        for (int i = 0; i < n; i++) { double angle = Math.PI / 2 + (i + 0.5) * step; total += Out(Math.Min(2 * r, r / Math.Abs(Math.Cos(angle)))) * step; }
        return total;
    }

    [Test]
    public static void TheTopOfALowerBlockBesideATallerOne()
    {
        var b = K.Brep;
        var body = Body();
        // The lower block's top edges: inside (along x = 40), and outside (the two sides and the far end).
        var inside = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.X, 40) && Near(m.Y, 20));
        var sides = BlendCases.Pick(body, m => Near(m.Z, 10) && (Near(m.Y, 10) || Near(m.Y, 30)));
        var end = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.X, 60));
        Assert.Equal(1, inside.Count); Assert.Equal(2, sides.Count); Assert.Equal(1, end.Count);
        foreach (double r in new[] { 0.5, 2.0, 4.0 })
        {
            string what = $"all four edges of the lower top rounded {r}";
            double outside = b.MassProperties(b.Fillet(body, sides.Concat(end).ToList(), r)).Volume;
            var made = b.Fillet(body, inside.Concat(sides).Concat(end).ToList(), r);
            K.Check(made, what);
            Assert.Near(outside + (20 - 2 * r) * (1 - Math.PI / 4) * r * r + 2 * Ring(r), b.MassProperties(made).Volume, 1e-6, what + ": volume");
            // The inside round, a piece of a ring at each end and a flat end beyond each; the three outside rounds
            // and the two corner pieces between them as before.
            Assert.Equal(b.FaceCount(b.Fillet(body, sides.Concat(end).ToList(), r)) + 5, b.FaceCount(made), what + ": faces");
            if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
            using var closing = occ;
            var handed = occ.Deserialize(b.ToOpenCascade((BrepShape)made));
            Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the body ({problem})");
            Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-7, what + ": volume as OpenCascade measures it");
        }
    }

    /// <summary>The inside edge with only one of the outside edges it meets: a ring piece and a flat end at that end, a plain end at the other.</summary>
    [Test]
    public static void OneEndOnly()
    {
        var b = K.Brep;
        var body = Body();
        var inside = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.X, 40) && Near(m.Y, 20));
        var side = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.Y, 30));
        const double r = 2;
        double outside = b.MassProperties(b.Fillet(body, side, r)).Volume;
        var made = b.Fillet(body, inside.Concat(side).ToList(), r);
        K.Check(made, "the inside edge and one side");
        Assert.Near(outside + (20 - r) * (1 - Math.PI / 4) * r * r + Ring(r), b.MassProperties(made).Volume, 1e-6, "volume");
    }

    /// <summary>
    /// The lower block flush with one side of the taller one (BrepKernel.FlushCorners): its top's inside edge and
    /// the outside edge along the flush side. The outside round is the usual one, its whole 20 long. The inside
    /// round is the corner piece for the edge's length less r, and then the ring about the outside round's middle
    /// line as before, but cut off level with the flush side, beyond which it would hang out. By hand, in the
    /// ring's own measures (rho out from the middle line, the angle round it from straight up at a quarter turn
    /// to level at a half): at rho the ring is r - root(r squared - (rho - 2r) squared) thick along the line, from
    /// rho = r out to 2r; and the flush side cuts it off at rho = r / |cos angle|. That is summed here in small
    /// steps (it comes to 0.26167 r cubed, against 0.41239 r cubed for the whole ring).
    /// </summary>
    [Test]
    public static void FlushWithOneSide()
    {
        var b = K.Brep;
        var body = b.Boolean(BooleanOp.Union, Block(0, 40, 0, 40, 0, 20), new[] { Block(40, 60, 0, 20, 0, 10) });
        var inside = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.X, 40) && Near(m.Y, 10));
        var side = BlendCases.Pick(body, m => Near(m.Z, 10) && Near(m.Y, 0) && m.X > 40);
        Assert.Equal(1, inside.Count); Assert.Equal(1, side.Count);
        foreach (double r in new[] { 0.5, 2.0, 3.0 })
        {
            string what = $"the inside edge and the flush side's edge rounded {r}";
            Assert.Near(0.26167 * r * r * r, CutRing(r), 2e-5 * r * r * r, what + ": the sum");
            var made = b.Fillet(body, inside.Concat(side).ToList(), r);
            K.Check(made, what);
            double corner = (1 - Math.PI / 4) * r * r;
            Assert.Near(36000 - 20 * corner + (20 - r) * corner + CutRing(r), b.MassProperties(made).Volume, 2e-5 * r * r * r + 1e-9, what + ": volume");
            // The two rounds and the piece of ring; nothing sticks out of the flush side.
            Assert.Equal(b.FaceCount(body) + 3, b.FaceCount(made), what + ": faces");
            Assert.True(b.Bounds(made).Min.Y > -1e-9, what + ": nothing beyond the flush side");
            if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
            using var closing = occ;
            var handed = occ.Deserialize(b.ToOpenCascade((BrepShape)made));
            Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the body ({problem})");
            Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-6, what + ": volume as OpenCascade measures it");
        }
    }

    /// <summary>A block 40 by 30 by 20 with a slot cut into its side: 12 wide, 10 deep, its floor at a height of 8, open to the side y = 0 and to the top.</summary>
    private static Shape Slotted() => K.Brep.Boolean(BooleanOp.Subtract, Block(0, 40, 0, 30, 0, 20), new[] { Block(14, 26, 0, 10, 8, 20) });

    /// <summary>
    /// The floor of a slot cut into a block's side, all four of its edges: three inside edges along the slot's
    /// walls and one outside edge along the block's side. Each end of the outside edge is the corner of
    /// <see cref="FlushWithOneSide"/> (BrepKernel.FlushCorners), and it is made the same way: the outside round
    /// whole, and each wall's inside round following the arc that round leaves on the wall, as a ring cut off level
    /// with the side. The three inside rounds meet at the back of the slot as they do when picked alone (made on
    /// their own here, to compare with). By hand, from that body: the outside round takes the corner piece
    /// (1 - pi/4) r squared along all 12 of its edge; each wall's round is r shorter at the side, where the ring
    /// takes over, and the ring cut off level is 0.26167 r cubed (<see cref="CutRing"/>).
    /// (Until v135 these corners were made another way: the inside rounds first and the outside round stopped
    /// short of them with a flat end. One rule now: BrepKernel.InsideFirst is only what is fallen back on.)
    /// </summary>
    [Test]
    public static void TheFloorOfASlotCutIntoABlocksSide()
    {
        var b = K.Brep;
        var body = Slotted();
        var walls = BlendCases.Pick(body, m => Near(m.Z, 8) && (Near(m.X, 14) || Near(m.X, 26)));
        var back = BlendCases.Pick(body, m => Near(m.Z, 8) && Near(m.Y, 10));
        var side = BlendCases.Pick(body, m => Near(m.Z, 8) && Near(m.Y, 0));
        Assert.Equal(2, walls.Count); Assert.Equal(1, back.Count); Assert.Equal(1, side.Count);
        foreach (double r in new[] { 0.5, 2.0, 3.0 })
        {
            string what = $"all four edges of the slot's floor rounded {r}";
            var insideOnly = b.Fillet(body, walls.Concat(back).ToList(), r);
            var made = (BrepShape)b.Fillet(body, side.Concat(walls).Concat(back).ToList(), r);
            K.Check(made, what);
            double corner = (1 - Math.PI / 4) * r * r;
            Assert.Near(b.MassProperties(insideOnly).Volume - 12 * corner - 2 * r * corner + 2 * CutRing(r), b.MassProperties(made).Volume, 4e-5 * r * r * r + 1e-9, what + ": volume");
            // The outside round: about the line r in from the side and r below the floor, between the two rings
            // (each ring lies against it along the circle r in from its wall).
            var rounds = made.Faces.Where(f => f.Surface is CylinderSurface c && c.TryRound(out var axis, out double radius) && Math.Abs(axis.X) > 1 - 1e-9
                && Math.Abs(radius - r) < 1e-9 && Math.Abs(c.O.Y - r) < 1e-9 && Math.Abs(c.O.Z - (8 - r)) < 1e-9).ToList();
            Assert.Equal(1, rounds.Count, what + ": one round along the side");
            var corners = rounds[0].Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Edge.V0.P, c.Edge.V1.P }).ToList();
            Assert.Near(14 + r, corners.Min(p => p.X), 1e-9, what + ": where the round starts");
            Assert.Near(26 - r, corners.Max(p => p.X), 1e-9, what + ": where the round stops");
            // No flat end anywhere: no new face square to the outside edge.
            Assert.Equal(0, made.Faces.Count(f => f.Surface is PlaneSurface p && Math.Abs(Vec3d.Cross(p.X, p.Y).Normalized().X) > 1 - 1e-9 && p.O.X > 14 + 1e-6 && p.O.X < 26 - 1e-6), what + ": no flat end");
            // Nothing sticks out of the side, and the slot's upright edges on it are sharp from where the rings
            // leave the side: the root of three less one, times r, above the floor.
            Assert.True(b.Bounds(made).Min.Y > -1e-9, what + ": nothing beyond the side");
            foreach (double x in new[] { 14.0, 26.0 })
                Assert.True(made.Edges().Any(e => e.Curve is Line3 && Near(e.V0.P.X, x) && Near(e.V1.P.X, x) && Near(e.V0.P.Y, 0) && Near(e.V1.P.Y, 0)
                    && Near(Math.Min(e.V0.P.Z, e.V1.P.Z), 8 + (Math.Sqrt(3) - 1) * r) && Near(Math.Max(e.V0.P.Z, e.V1.P.Z), 20)), what + $": the upright edge at x = {x}");
            if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
            using var closing = occ;
            var handed = occ.Deserialize(b.ToOpenCascade(made));
            Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the body ({problem})");
            Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-7, what + ": volume as OpenCascade measures it");
        }
    }

    /// <summary>
    /// The same floor where the smooth corner cannot be made yet: a small block stands on the side next to each of
    /// the slot's upright edges, where the ring would be cut off level with the side (FlushCorners needs the side
    /// clear there). What is fallen back on is BrepKernel.InsideFirst: only what was picked is rounded, the inside
    /// rounds as when picked alone, and the outside round along what they leave of its edge, 12 - 2r, with a flat
    /// end square to the edge where it stops.
    /// </summary>
    [Test]
    public static void WhereTheSideIsNotClearTheOutsideRoundStopsShort()
    {
        var b = K.Brep;
        var body = b.Boolean(BooleanOp.Union, Slotted(), new[] { Block(11, 13, -3, 0, 6, 10), Block(27, 29, -3, 0, 6, 10) });
        var walls = BlendCases.Pick(body, m => Near(m.Z, 8) && (Near(m.X, 14) || Near(m.X, 26)));
        var back = BlendCases.Pick(body, m => Near(m.Z, 8) && Near(m.Y, 10));
        var side = BlendCases.Pick(body, m => Near(m.Z, 8) && Near(m.Y, 0) && m.X > 14 && m.X < 26);
        Assert.Equal(2, walls.Count); Assert.Equal(1, back.Count); Assert.Equal(1, side.Count);
        foreach (double r in new[] { 0.5, 1.0 })
        {
            string what = $"all four edges of the slot's floor rounded {r}, blocks on the side";
            var insideOnly = b.Fillet(body, walls.Concat(back).ToList(), r);
            var made = (BrepShape)b.Fillet(body, side.Concat(walls).Concat(back).ToList(), r);
            K.Check(made, what);
            Assert.Near(b.MassProperties(insideOnly).Volume - (12 - 2 * r) * (1 - Math.PI / 4) * r * r, b.MassProperties(made).Volume, 1e-6, what + ": volume");
            // The outside round and a flat end at each end of it.
            Assert.Equal(b.FaceCount(insideOnly) + 3, b.FaceCount(made), what + ": faces");
            var rounds = made.Faces.Where(f => f.Surface is CylinderSurface c && c.TryRound(out var axis, out double radius) && Math.Abs(axis.X) > 1 - 1e-9
                && Math.Abs(radius - r) < 1e-9 && Math.Abs(c.O.Y - r) < 1e-9 && Math.Abs(c.O.Z - (8 - r)) < 1e-9).ToList();
            Assert.Equal(1, rounds.Count, what + ": one round along the side");
            var corners = rounds[0].Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Edge.V0.P, c.Edge.V1.P }).ToList();
            Assert.Near(14 + r, corners.Min(p => p.X), 1e-9, what + ": where the round starts");
            Assert.Near(26 - r, corners.Max(p => p.X), 1e-9, what + ": where the round stops");
            // Its flat ends: square to the edge, three-sided (the round's arc, a line down the side, a line across
            // to where the round leaves the floor).
            foreach (double x in new[] { 14 + r, 26 - r })
                Assert.Equal(1, made.Faces.Count(f => f.Surface is PlaneSurface p && Math.Abs(Vec3d.Cross(p.X, p.Y).Normalized().X) > 1 - 1e-9 && Math.Abs(p.O.X - x) < 1e-9
                    && f.Loops.Sum(l => l.Coedges.Count) == 3), what + $": a flat end at x = {x}");
            // The slot's upright edges on the side are as sharp and as long as the inside rounds left them.
            foreach (double x in new[] { 14.0, 26.0 })
                Assert.True(made.Edges().Any(e => e.Curve is Line3 && Near(e.V0.P.X, x) && Near(e.V1.P.X, x) && Near(e.V0.P.Y, 0) && Near(e.V1.P.Y, 0)
                    && Near(Math.Min(e.V0.P.Z, e.V1.P.Z), 8 + r)), what + $": the upright edge at x = {x}");
        }
    }

    /// <summary>
    /// What an inside round adds at a corner where it follows the outside round it meets, the wall leaning, over
    /// what it would add run straight out through the side: for a radius of 1. Worked out with nothing of the
    /// kernel. The side is the plane y = 0 with the body behind it, the floor z = 0, the corner at the origin; the
    /// outside round's middle line runs along x at y = 1, z = -1; the wall is the upright plane through the corner
    /// whose way out is (root(1 - lean squared), lean, 0). The ball rolls along the foot of the wall on the floor
    /// until it is over the line y = 1 where the outside round leaves the floor, and from there with its centre 2
    /// from that round's middle line, at (x, 1 - 2 sin t, -1 + 2 cos t), x keeping it 1 in front of the wall, a
    /// quarter turn round.
    ///
    /// Summed in columns that run along x, each from the wall to where it first comes into a ball. A column
    /// counts where it stands in the open (above the floor's level, or where the outside round took the corner
    /// off, and behind the side) and where the place it comes into that ball lies between the two places the ball
    /// touches, seen from the ball's middle: under the round, not over it. Columns do not mind that the outside
    /// round, cut across at a slant, bulges into the round's cross-sections, nor the hollow the two rounds close
    /// in under the end of the straight round where the wall's foot crosses the line y = 1 first. (Summing along
    /// the ball's path, cross-section by cross-section, does mind: tried first, it was out by 0.0016 where the
    /// wall leans that way.) Done as far as y = 3, and the straight round's own corner piece along those 3 taken
    /// off. With no lean it is the cut ring less one more corner piece: 0.04707.
    /// </summary>
    internal static double Follows(double lean)
    {
        double nx = Math.Sqrt(1 - lean * lean), ny = lean;
        const double far = 3;
        // (The columns stand in rows across y; in each row they are spread evenly from the lowest place in the open
        // at that y, the outside round's skin or the floor, up to z = 1. So no column straddles that skin, across
        // which what a column counts drops from its full length to nothing at a stroke.)
        double Sum(int n)
        {
            var first = new double[n, n]; var under = new bool[n, n];
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) first[i, j] = double.MaxValue;
            double stepY = far / n;
            double Low(int i) { double y = (i + 0.5) * stepY; return y < 1 ? -1 + Math.Sqrt(1 - (y - 1) * (y - 1)) : 0; }
            void Ball(double cx, double cy, double cz, Vec3d toRound)
            {
                var toWall = new Vec3d(-nx, -ny, 0);
                double cross = Vec3d.Dot(toWall, toRound), det = 1 - cross * cross;
                for (int i = Math.Max(0, (int)((cy - 1) / stepY)); i < n && (i + 0.5) * stepY <= cy + 1; i++)
                {
                    double low = Low(i), stepZ = (1 - low) / n;
                    for (int j = Math.Max(0, (int)((cz - 1 - low) / stepZ)); j < n; j++)
                    {
                        double dy = (i + 0.5) * stepY - cy, dz = low + (j + 0.5) * stepZ - cz, h = 1 - dy * dy - dz * dz;
                        if (dz > 1) break;
                        if (h < 0) continue;
                        double x = cx - Math.Sqrt(h);
                        if (!(x < first[i, j])) continue;
                        var v = new Vec3d(x - cx, dy, dz);
                        double a = Vec3d.Dot(v, toWall), b = Vec3d.Dot(v, toRound);
                        first[i, j] = x; under[i, j] = (a - cross * b) / det >= -1e-9 && (b - cross * a) / det >= -1e-9;
                    }
                }
            }
            for (int k = 0; k <= 4 * n; k++)
            {
                double t = Math.PI / 2 * k / (4 * n), cy = 1 - 2 * Math.Sin(t);
                Ball((1 - ny * cy) / nx, cy, -1 + 2 * Math.Cos(t), new Vec3d(0, Math.Sin(t), -Math.Cos(t)));
            }
            for (int k = 0; k <= 4 * n; k++)
            {
                double s = (far + 2) / nx * k / (4 * n);
                Ball((1 - ny) / nx - s * ny, 1 + s * nx, 1, new Vec3d(0, 0, -1));
            }
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                double y = (i + 0.5) * stepY, row = 0;
                for (int j = 0; j < n; j++)
                    if (under[i, j] && first[i, j] < double.MaxValue) row += Math.Max(0, first[i, j] + ny / nx * y);
                sum += row * (1 - Low(i)) / n;
            }
            return sum * stepY;
        }
        // (Two finenesses, and what they point to: the sum comes nearer as the columns' width to the power one and
        // a half, their lengths starting off as square roots at the round's edges. With no lean that lands within
        // 0.000004 of the cut ring's own figure.)
        double coarse = Sum(240), fine = Sum(480), gain = Math.Pow(2, 1.5);
        return (gain * fine - coarse) / (gain - 1) - (1 - Math.PI / 4) * far / nx;
    }

    /// <summary>
    /// The same slot cut at a slant, from 15 degrees off square to the block's side to 35, either way. Declined
    /// until v135; made now as the square one is (BrepKernel.FlushCorners), the block that carries the wall on
    /// past the side being cut to the wall's lean. The outside round is whole: its edge is 12 over the cosine long
    /// between the two walls, which are parallel, so it takes its corner piece, (1 - pi/4) r squared, times that.
    /// Each wall's inside round, picked alone, ran straight out through the side; here it follows the outside
    /// round round to the side instead, which adds <see cref="Follows"/> times r cubed, one wall leaning the one
    /// way and one the other.
    /// (Until v136 no further than 20 degrees: at 25 the block left a sliver of itself in front of the wall. The
    /// slot is longer for the steeper slants, or its own far corner would come in through the side.)
    /// A slot 40 degrees off square is past what this has been held to, and is declined as before.
    /// </summary>
    [Test]
    public static void ASlotAtASlant()
    {
        var b = K.Brep;
        Shape Slanted(double degrees)
        {
            double turn = degrees * Math.PI / 180;
            Vec3d along = new Vec3d(Math.Cos(turn), Math.Sin(turn), 0), back = new Vec3d(-Math.Sin(turn), Math.Cos(turn), 0);
            var slot = Math.Abs(degrees) <= 20 ? b.Box(new Frame3d(new Vec3d(14, -5, 8), along, back), 12, 15, 12) : b.Box(new Frame3d(new Vec3d(14, 5, 8) - back * 15, along, back), 12, 25, 12);
            return b.Boolean(BooleanOp.Subtract, Block(0, 40, 0, 30, 0, 20), new[] { slot });
        }
        Assert.Near(CutRing(1) - (1 - Math.PI / 4), Follows(0), 1e-5, "with no lean, the cut ring less a corner piece");
        foreach (double degrees in new[] { 15.0, -20.0, 25.0, -30.0, 35.0 })
        {
            var body = (BrepShape)Slanted(degrees);
            var floor = BlendCases.Pick(body, m => Near(m.Z, 8));
            var side = BlendCases.Pick(body, m => Near(m.Z, 8) && Near(m.Y, 0));
            Assert.Equal(4, floor.Count); Assert.Equal(1, side.Count);
            double sine = Math.Sin(degrees * Math.PI / 180), cosine = Math.Cos(degrees * Math.PI / 180);
            var follows = new[] { Follows(sine), Follows(-sine) };
            foreach (double r in new[] { 0.5, 2.0 })
            {
                string what = $"all four edges of the floor of a slot {degrees} degrees off square rounded {r}";
                var insideOnly = b.Fillet(body, floor.Except(side).ToList(), r);
                var made = (BrepShape)b.Fillet(body, floor, r);
                K.Check(made, what);
                Assert.Null(BlendSurveyTests.Fault(body, made, r, true), what + ": the shape of the new faces");
                double corner = (1 - Math.PI / 4) * r * r;
                double byHand = b.MassProperties(insideOnly).Volume - corner * 12 / cosine + (follows[0] + follows[1]) * r * r * r;
                Assert.Near(byHand, b.MassProperties(made).Volume, 5e-5 * r * r * r, what + ": volume");
                Assert.True(b.Bounds(made).Min.Y > -1e-9, what + ": nothing beyond the side");
                if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
                using var closing = occ;
                var handed = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the body ({problem})");
                Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-7, what + ": volume as OpenCascade measures it");
            }
        }
        {
            var body = (BrepShape)Slanted(-40);
            var floor = BlendCases.Pick(body, m => Near(m.Z, 8));
            Assert.Equal(4, floor.Count);
            var declined = Assert.Throws<KernelException>(() => b.Fillet(body, floor, 0.5));
            Assert.True(declined.Message.Contains("one outside edge and one inside edge meet at a corner"), declined.Message);
        }
    }

    /// <summary>
    /// Chamfers on an inside edge and an outside edge that meet at a corner, picked together (BrepKernel.
    /// OutsideFirst). Declined until v136 ("one outside edge and one inside edge meet at a corner"). Such a corner
    /// has one shape: the outside chamfer is whole, a flat cut along all of its edge, and the inside chamfer ends
    /// on it, cut off by its plane.
    ///
    /// By hand, on three of the bodies above, for a distance d. A chamfer alone takes or adds d squared over 2
    /// along its edge; two inside chamfers that meet at the back of a slot have d cubed over 3 in common, and so
    /// have two outside ones at a corner of a block's top. At a corner where one of each meets, the inside chamfer
    /// would end flat, level with the side the outside edge runs along: at a height h above the floor it is d - h
    /// wide, and the outside chamfer's plane, carried on up through it, stands d + h in from the side there. So it
    /// loses the sum of (d - h)(d + h) over h from nothing to d, two thirds of d cubed. That gives
    ///  - the slot's floor, all four edges (inside 10, 12 and 10 long, outside 12): 10 d squared less 2 d cubed;
    ///  - the lower block's top, all four (inside 20, outside three of 20): less 20 d squared and 2/3 d cubed;
    ///  - the lower block flush with one side, the inside edge and the flush side's edge: less 2/3 d cubed.
    /// The slot is also held against <see cref="ChamfersAdd"/>, which has no formula in it.
    /// </summary>
    [Test]
    public static void AnInsideChamferEndsOnTheOutsideChamferItMeets()
    {
        var b = K.Brep;
        var slotted = (BrepShape)Slotted();
        var setIn = (BrepShape)Body();
        var flush = (BrepShape)b.Boolean(BooleanOp.Union, Block(0, 40, 0, 40, 0, 20), new[] { Block(40, 60, 0, 20, 0, 10) });
        foreach (double d in new[] { 0.5, 0.8, 2.0 })
        {
            double cube = d * d * d;
            var cases = new (string Name, BrepShape Body, List<int> Edges, double Volume)[]
            {
                ("all four edges of the slot's floor", slotted, BlendCases.Pick(slotted, m => Near(m.Z, 8)), 22560 + 10 * d * d - 2 * cube),
                ("all four edges of the lower block's top", setIn, BlendCases.Pick(setIn, m => Near(m.Z, 10) && m.Y > 10 - 1e-6 && m.Y < 30 + 1e-6), 36000 - 20 * d * d - 2 * cube / 3),
                ("the inside edge and the flush side's edge", flush, BlendCases.Pick(flush, m => Near(m.Z, 10) && ((Near(m.X, 40) && Near(m.Y, 10)) || (Near(m.Y, 0) && m.X > 40))), 36000 - 2 * cube / 3),
            };
            foreach (var (name, body, edges, volume) in cases)
            {
                string what = $"{name} chamfered {d}";
                Assert.Equal(name.StartsWith("all four") ? 4 : 2, edges.Count, what + ": edges picked");
                var made = (BrepShape)b.Chamfer(body, edges, d);
                K.Check(made, what);
                Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
                Assert.Near(volume, b.MassProperties(made).Volume, 1e-8, what + ": volume");
                var was = b.Bounds(body); var box = b.Bounds(made);
                Assert.True(Vec3d.Distance(was.Min, box.Min) < 1e-9 && Vec3d.Distance(was.Max, box.Max) < 1e-9, what + ": nothing beyond the body as it was");
                if (!OcctKernel.TryCreate(out var occ, out _) || occ == null) continue;
                using var closing = occ;
                var handed = occ.Deserialize(b.ToOpenCascade(made));
                Assert.True(occ.IsValid(handed, out var problem), $"{what}: OpenCascade finds fault with the body ({problem})");
                Assert.RelNear(b.MassProperties(made).Volume, occ.MassProperties(handed).Volume, 1e-9, what + ": volume as OpenCascade measures it");
            }
            {
                // The slot again. The outside chamfer is one face from wall to wall: six-sided, from the side at
                // d below the floor up over each wall's chamfer to the wall at d above it, 2d in from the side.
                string what = $"all four edges of the slot's floor chamfered {d}";
                var made = (BrepShape)b.Chamfer(slotted, cases[0].Edges, d);
                var slope = new Vec3d(0, -1, 1).Normalized();
                var whole = made.Faces.Where(f => f.Surface is PlaneSurface p && Vec3d.Cross(Vec3d.Cross(p.X, p.Y).Normalized(), slope).Length < 1e-9 && Math.Abs(Vec3d.Dot(p.O - new Vec3d(20, d, 8), slope)) < 1e-9).ToList();
                Assert.Equal(1, whole.Count, what + ": one face for the outside chamfer");
                var corners = whole[0].Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Edge.V0.P, c.Edge.V1.P }).ToList();
                Assert.Equal(6, whole[0].Loops.Sum(l => l.Coedges.Count), what + ": its sides");
                foreach (var corner in new[] { new Vec3d(14, 0, 8 - d), new Vec3d(26, 0, 8 - d), new Vec3d(26, 2 * d, 8 + d), new Vec3d(26 - d, d, 8), new Vec3d(14 + d, d, 8), new Vec3d(14, 2 * d, 8 + d) })
                    Assert.True(corners.Any(p => Vec3d.Distance(p, corner) < 1e-9), what + $": a corner of the outside chamfer at {corner}");
                Assert.Near(b.MassProperties(slotted).Volume + ChamfersAdd(new Vec3d(14, -5, 8), Vec3d.UnitX, Vec3d.UnitY, 15, d, 40), b.MassProperties(made).Volume, 1e-8, what + ": volume, summed in columns");
            }
        }
    }

    /// <summary>
    /// What chamfers of a distance d on all the edges of a slot's floor add to the body, the slot cut into the
    /// side y = 0 of the block 40 by 30 by 20 any way round. Worked out with nothing of the kernel, and with no
    /// formula for any of the pieces: only the rule, asked of one place after another.
    ///
    /// The slot is given by its own corner and its own two directions across and along the floor: 12 wide, as
    /// long as given, its far end the back, its near end out in front of the side (or inside the block, a fourth
    /// wall). Its two side walls may lean, each by its own angle off square to the floor (a wall that leans back
    /// makes the slot wider above). A place belongs to the chamfered body
    ///  - in the slot: if it is under one of the inside chamfers (its height above the floor and its distance
    ///    from a wall together less than d times the sine of the angle between that wall and the floor), and not
    ///    beyond the outside chamfer's plane;
    ///  - in the block as it was: unless it is under the floor's level between the walls' planes and beyond the
    ///    outside chamfer's plane.
    /// That plane lies d times the sine of the angle between floor and side in from the side at the floor's level
    /// and as much under the floor at the side. (An inside chamfer run out through the side alone would end level
    /// with the side; here it ends on the plane.) The plane cuts every inside chamfer it comes to: where a wall
    /// is short, the back's chamfer as well as the wall's. (A slot square to the side and less than 2d deep has
    /// a figure by hand to hold this to: the plane cuts the back's chamfer along all its length, a height h up
    /// the back's chamfer is all that is left of the floor's width, depth - d - h of it, so the three inside
    /// chamfers add 6 (depth - d) squared where the outside one takes 6 d squared. See
    /// <see cref="TheOutsideChamfersPlaneCutsEveryInsideChamferItReaches"/>.)
    ///
    /// Summed in columns that cross the floor at a slant, so that no face lies along them; what a column counts
    /// then changes evenly from one column to the next, and the sum comes nearer as the square of their spacing.
    /// Each column is cut at every plane it crosses and asked once between each two cuts.
    ///
    /// Without <paramref name="outside"/>: the three inside edges alone, each chamfer run out through the side.
    /// </summary>
    internal static double ChamfersAdd(Vec3d corner, Vec3d across, Vec3d along, double length, double d, int n, double lean0 = 0, double lean1 = 0, bool outside = true)
    {
        Vec3d up = Vec3d.Cross(across, along);
        double reach = d * Math.Sqrt(1 - up.Y * up.Y), step = d / n;
        double c0 = Math.Cos(lean0), s0 = Math.Sin(lean0), c1 = Math.Cos(lean1), s1 = Math.Sin(lean1);
        // The slant of the columns: across by a and along by b for each step up. Of a few, the one that crosses
        // every plane there is most steeply.
        double a = 0, b = 0, steepest = 0;
        foreach (double tryA in new[] { 0.5, -0.5, 0.3, -0.3 })
            foreach (double tryB in new[] { 1.6, 0.4, -0.5, 2.3, -1.4 })
            {
                double y = (across * tryA + along * tryB + up).Y;
                double least = new[] { tryA * c0 + s0, -tryA * c1 + s1, tryB, tryA * c0 + s0 + 1, -tryA * c1 + s1 + 1, tryB - 1, tryB + 1, y, y - 1 }.Min(Math.Abs);
                if (least > steepest) (steepest, a, b) = (least, tryA, tryB);
            }
        Vec3d slant = across * a + along * b + up;
        var cuts = new double[32];
        double margin = 3 + 1.5 * Math.Max(Math.Abs(a), Math.Abs(b)), total = 0;
        int rows = (int)Math.Ceiling((12 + 2 * margin * d) / step), columns = (int)Math.Ceiling((length + 2 * margin * d) / step);
        for (int i = 0; i < rows; i++)
            for (int j = 0; j < columns; j++)
            {
                double s = -margin * d + (i + 0.5) * step, t = -margin * d + (j + 0.5) * step;
                Vec3d foot = corner + across * s + along * t;
                // (Nothing changes along a column that keeps clear of the walls, the back and the side.)
                if (s > margin * d && s < 12 - margin * d && t > margin * d && t < length - margin * d && foot.Y > (2 + margin) * d) continue;
                int count = 0;
                void Cut(double at, double rate, double value) { if (Math.Abs(rate) > 1e-12 && Math.Abs((value - at) / rate) < 1.5 * d) cuts[count++] = (value - at) / rate; }
                cuts[count++] = -1.5 * d; cuts[count++] = 1.5 * d;
                Cut(0, 1, 0); Cut(0, 1, d);
                Cut(s * c0, a * c0 + s0, 0); Cut((12 - s) * c1, -a * c1 + s1, 0); Cut(t, b, 0); Cut(t, b, length);
                Cut(s * c0, a * c0 + s0 + 1, d * c0); Cut((12 - s) * c1, -a * c1 + s1 + 1, d * c1); Cut(t, b + 1, d); Cut(t, b - 1, length - d);
                Cut(foot.Y, slant.Y, 0); Cut(foot.Y, slant.Y - 1, reach);
                Array.Sort(cuts, 0, count);
                for (int k = 0; k + 1 < count; k++)
                {
                    double h = 0.5 * (cuts[k] + cuts[k + 1]), y = foot.Y + slant.Y * h;
                    if (!(y > 0)) continue;
                    double wall0 = (s + a * h) * c0 + h * s0, wall1 = (12 - s - a * h) * c1 + h * s1, front = t + b * h, back = length - front;
                    bool inSlot = wall0 > 0 && wall1 > 0 && front > 0 && back > 0 && h > 0;
                    bool beyond = outside && wall0 > 0 && wall1 > 0 && front > 0 && h < d && y - h < reach;
                    bool chamfered = inSlot && h < d && (wall0 + h < d * c0 || wall1 + h < d * c1 || front + h < d || back + h < d);
                    bool was = !inSlot, now = inSlot ? chamfered && !beyond : !(beyond && h < 0);
                    if (now != was) total += now ? cuts[k + 1] - cuts[k] : cuts[k] - cuts[k + 1];
                }
            }
        return total * step * step;
    }

    /// <summary>
    /// The block 40 by 30 by 20 with a slot 12 wide cut into its side y = 0, any way round: turned about the
    /// upright, its floor then sloped about its own way across, each wall leaning by its own angle (a wall that
    /// leans back makes the slot wider above). The slot's own corner, 15 back along the slot from (14, 5, 8), and
    /// its own two directions across and along the floor are given with it, and the numbers of the floor's edges.
    /// </summary>
    internal static (BrepShape Body, List<int> Floor, Vec3d Corner, Vec3d Across, Vec3d Along) Slot(double turn, double slope, double lean0, double lean1, double length = 25)
    {
        var b = K.Brep;
        Vec3d across = new Vec3d(Math.Cos(turn), Math.Sin(turn), 0), along = new Vec3d(-Math.Sin(turn), Math.Cos(turn), 0);
        Vec3d up = Vec3d.UnitZ * Math.Cos(slope) - along * Math.Sin(slope);
        along = along * Math.Cos(slope) + Vec3d.UnitZ * Math.Sin(slope);
        var corner = new Vec3d(14, 5, 8) - along * 15;
        // (A wider box, cut down to the two walls' own planes.)
        Shape slot = b.Box(new Frame3d(corner - across * 8, across, along), 28, length, 30);
        slot = b.Split(slot, new Plane3d(corner, across * Math.Cos(lean0) + up * Math.Sin(lean0))).Positive!;
        slot = b.Split(slot, new Plane3d(corner + across * 12, up * Math.Sin(lean1) - across * Math.Cos(lean1))).Positive!;
        var body = (BrepShape)b.Boolean(BooleanOp.Subtract, Block(0, 40, 0, 30, 0, 20), new[] { slot });
        return (body, BlendCases.Pick(body, m => Math.Abs(Vec3d.Dot(m - corner, up)) < 1e-6), corner, across, along);
    }

    /// <summary>
    /// The chamfers of <see cref="AnInsideChamferEndsOnTheOutsideChamferItMeets"/> where nothing stands square:
    /// the slot turned off square to the block's side, its floor sloping up or down towards the back, its walls
    /// leaning. Each held against <see cref="ChamfersAdd"/>, the sum in columns that knows only the rule. (Where
    /// only the slot is turned there is a figure by hand as well: over the cosine of the turn for the outside
    /// chamfer's length and for what each inside chamfer loses to it, which the two agree with.)
    /// </summary>
    [Test]
    public static void ChamfersOnTheFloorOfASlotAtASlant()
    {
        var b = K.Brep;
        const double length = 25;
        const double degree = Math.PI / 180;
        foreach (var (turn, slope, lean0, lean1) in new[] { (15.0, 0.0, 0.0, 0.0), (-30.0, 0, 0, 0), (0, -25.0, 0, 0), (0, 0, 10.0, -15.0), (12.0, 8.0, 8.0, -12.0), (20.0, 15.0, 20.0, -20.0) })
        {
            var (body, floor, corner, across, along) = Slot(turn * degree, slope * degree, lean0 * degree, lean1 * degree);
            Assert.Equal(4, floor.Count);
            foreach (double d in new[] { 0.8, 2.0 })
            {
                string what = $"the floor of a slot turned {turn}, sloping {slope}, its walls leaning {lean0} and {lean1}, chamfered {d}";
                var made = (BrepShape)b.Chamfer(body, floor, d);
                K.Check(made, what);
                Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
                double adds = b.MassProperties(made).Volume - b.MassProperties(body).Volume;
                Assert.Near(ChamfersAdd(corner, across, along, length, d, 160, lean0 * degree, lean1 * degree), adds, 2.5e-4 * d * d, what + ": what the chamfers add, summed in columns");
                if (slope == 0 && lean0 == 0 && lean1 == 0)
                {
                    // (The walls are 10 + 5 / cosine and 10 + (5 + 12 sine) / cosine long at the floor's own level.)
                    double cosine = Math.Cos(turn * degree), sine = Math.Sin(turn * degree);
                    Assert.Near(d * d / 2 * (32 + (10 + 12 * sine) / cosine) - 2 * d * d * d / 3 - d * d / 2 * 12 / cosine - 4 * d * d * d / 3 / cosine, adds, 1e-8, what + ": by hand");
                }
                Assert.True(b.Bounds(made).Min.Y > -1e-9, what + ": nothing beyond the side");
            }
        }
    }

    /// <summary>
    /// A wall of the slot so short that the outside chamfer's plane, carried on up past the end of that wall's
    /// chamfer, comes to the back's chamfer as well. Decided: the plane cuts that one too (left whole, it would
    /// stand out beyond the plane as a step). Declined until v137; the kernel makes it by the two goes as before
    /// and then takes off what is left beyond the plane (BrepKernel.OutsideFirst, Beyond).
    ///
    /// The first: the slot turned 45 degrees, its shorter wall 5.07 long, chamfered by 2 (the wall's chamfer
    /// reaches 5.66 back along it, past the back of the slot). The outside chamfer is one face of eight sides: up
    /// over the wall's chamfer to the line where the wall's and the back's chamfers meet, on across the back's
    /// chamfer to the back itself at the chamfer's full height, down the back to the upright edge in the corner
    /// and down the wall. There is a figure by hand for this one: turned 45 degrees with the back square to the
    /// walls, wall and back stand alike to the side, and at every height what the plane takes of the back's
    /// chamfer past the line where the two chamfers meet is as large as what it would have taken of the wall's
    /// chamfer behind the back, had the wall gone on. So the figure for a long wall holds, to the last digit,
    /// and the sum in columns has it too. (Before the limit was put in for v136 the kernel made 13.941619 of
    /// this one, the step; 13.924868 is right.)
    ///
    /// The others, turned, sloped and leaning, are each held against <see cref="ChamfersAdd"/>, which cuts every
    /// chamfer by the plane; in each of them the plane does come to the back's chamfer: the two have an edge in
    /// common, which they have not where the back's chamfer is left whole.
    ///
    /// Declined as before: the short wall again with the upright edge in the back corner picked as well: the
    /// plane would cut that edge's chamfer through from the floor up, which nobody has asked for. (A slot so
    /// shallow that the floor has no room for the outside chamfer and the back's side by side was declined here
    /// too until v138: see <see cref="AFloorWithNoRoomForTheChamfersOnBothSidesOfIt"/>.)
    /// </summary>
    [Test]
    public static void TheOutsideChamfersPlaneCutsEveryInsideChamferItReaches()
    {
        var b = K.Brep;
        const double degree = Math.PI / 180;
        // The sum itself, where the plane cuts the back's chamfer along all its length: by hand, see ChamfersAdd.
        foreach (double depth in new[] { 3.0, 3.5 })
            Assert.Near(6 * (depth - 2) * (depth - 2) - 24, ChamfersAdd(new Vec3d(14, -10, 8), Vec3d.UnitX, Vec3d.UnitY, 10 + depth, 2, 160), 1e-9, $"the sum in columns for a slot {depth} deep chamfered 2");
        foreach (var (turn, slope, lean0, lean1, length, d) in new[] { (-45.0, 0.0, 0.0, 0.0, 25.0, 2.0), (-40, 0, 15, 15, 23.5, 2), (-45, 0, -10, 12, 24.9, 2), (-45, 0, -10, 12, 21.9, 0.8), (-30, 0, -10, 12, 20.75, 2),
            (-20, 0, 15, 15, 18.25, 2), (-10, 8, 8, -12, 16.25, 2), (0, 10, 0, 0, 14.2, 2), (20, 8, 8, -12, 13.9, 2), (-45, 10, 0, 0, 24.9, 2) })
        {
            var (body, floor, corner, across, along) = Slot(turn * degree, slope * degree, lean0 * degree, lean1 * degree, length);
            Assert.Equal(4, floor.Count);
            string what = $"the floor of a slot {length} long turned {turn}, sloping {slope}, its walls leaning {lean0} and {lean1}, chamfered {d}";
            var made = (BrepShape)b.Chamfer(body, floor, d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            double adds = b.MassProperties(made).Volume - b.MassProperties(body).Volume;
            Assert.Near(ChamfersAdd(corner, across, along, length, d, 160, lean0 * degree, lean1 * degree), adds, 2.5e-4 * d * d, what + ": what the chamfers add, summed in columns");
            Assert.True(b.Bounds(made).Min.Y > -1e-9, what + ": nothing beyond the side");
            // The outside chamfer's plane: through the lines d from the floor's edge on the side, in the floor and
            // down the side. The back's chamfer: through the lines d from the back, in the floor and up the back.
            Vec3d up = Vec3d.Cross(across, along), edge = Vec3d.Cross(up, Vec3d.UnitY).Normalized();
            Vec3d inFloor = Vec3d.Cross(edge, up).Normalized(), downSide = Vec3d.Cross(edge, Vec3d.UnitY).Normalized();
            if (inFloor.Y < 0) inFloor = -inFloor;
            if (Vec3d.Dot(downSide, up) > 0) downSide = -downSide;
            // (A place on the floor's edge at the side: from the slot's corner along the floor to y = 0.)
            Vec3d onEdge = corner - inFloor * (corner.Y / inFloor.Y), outward = Vec3d.Cross(edge, inFloor - downSide).Normalized();
            if (Vec3d.Dot(outward, up - Vec3d.UnitY) < 0) outward = -outward;
            Vec3d onPlane = onEdge + inFloor * d, onBack = corner + along * (length - d), backs = (up - along).Normalized();
            bool In(Face f, Vec3d on, Vec3d normal) => f.Surface is PlaneSurface p && Vec3d.Cross(Vec3d.Cross(p.X, p.Y).Normalized(), normal).Length < 1e-9 && Math.Abs(Vec3d.Dot(p.O - on, normal)) < 1e-9;
            Assert.Equal(1, made.Faces.Count(f => In(f, onPlane, outward)), what + ": one face for the outside chamfer");
            Assert.True(made.Edges().Any(e => Rolling.Between(made, e) is { Count: 2 } sides && sides.Any(x => In(x.F, onPlane, outward)) && sides.Any(x => In(x.F, onBack, backs))),
                what + ": the outside chamfer and the back's chamfer have an edge in common");
            if (turn == -45 && slope == 0 && lean0 == 0 && lean1 == 0)
            {
                double cosine = Math.Cos(45 * degree);
                Assert.Near(d * d / 2 * (32 + (10 - 12 * cosine) / cosine) - 2 * d * d * d / 3 - d * d / 2 * 12 / cosine - 4 * d * d * d / 3 / cosine, adds, 1e-8, what + ": by hand");
                Assert.Near(13.924868, adds, 1e-6, what + ": the figure");
                var whole = made.Faces.Single(f => In(f, onPlane, outward));
                Assert.Equal(8, whole.Loops.Sum(l => l.Coedges.Count), what + ": the outside chamfer's sides");
                // (The back corner of the short wall, and the three places the plane passes near it.)
                Vec3d back = corner + across * 12 + along * length, wall = -along, alongBack = -across;
                var corners = whole.Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Edge.V0.P, c.Edge.V1.P }).ToList();
                double high = back.Y - d;
                foreach (var place in new[] { back + Vec3d.UnitZ * high, back + (wall + alongBack) * (d - high) + Vec3d.UnitZ * high, back + alongBack * ((2 * d - back.Y) / alongBack.Y) + Vec3d.UnitZ * d })
                    Assert.True(corners.Any(p => Vec3d.Distance(p, place) < 1e-9), what + $": a corner of the outside chamfer at {place}");
            }
        }
        {
            // A second slot beside the first, 2 away, its floor in the same plane: a floor of its own, with its
            // three inside edges picked and not its outside one. Its chamfers end level with the side, as they
            // do when picked alone; the first slot's plane, which lies across them too, is not theirs to end on
            // (what is cut off beyond a plane is cut off along that plane's own edge and no further).
            var (one, _, corner, across, along) = Slot(0, 10 * degree, 0, 0, 14.2);
            Vec3d up = Vec3d.Cross(across, along);
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, one, new[] { b.Box(new Frame3d(corner - across * 10, across, along), 8, 14.2, 30) });
            var floors = BlendCases.Pick(body, m => Math.Abs(Vec3d.Dot(m - corner, up)) < 1e-6);
            Assert.Equal(8, floors.Count, "the two floors' edges");
            var edges = body.Edges();
            Vec3d Middle(int i) => edges[i].At(0.5 * (edges[i].T0 + edges[i].T1));
            var first = floors.Where(i => Middle(i).X > 13).ToList();
            var second = floors.Where(i => Middle(i).X < 13 && Middle(i).Y > 1e-6).ToList();
            Assert.Equal(4, first.Count); Assert.Equal(3, second.Count);
            const double d = 2;
            string what = "two slots side by side, the floor of one chamfered all round and the other's inside edges";
            double alone = b.MassProperties(b.Chamfer(body, second, d)).Volume - b.MassProperties(body).Volume;
            var made = (BrepShape)b.Chamfer(body, first.Concat(second).ToList(), d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            Assert.Near(ChamfersAdd(corner, across, along, 14.2, d, 160) + alone, b.MassProperties(made).Volume - b.MassProperties(body).Volume, 2.5e-4 * d * d, what + ": what the chamfers add");
        }
        {
            // The slot turned 45 degrees is made at 0.8 as it was before, the wall being long enough for that.
            var (body, floor, _, _, _) = Slot(-45 * degree, 0, 0, 0);
            double cosine = Math.Cos(45 * degree), d = 0.8;
            Assert.Near(d * d / 2 * (32 + (10 - 12 * cosine) / cosine) - 2 * d * d * d / 3 - d * d / 2 * 12 / cosine - 4 * d * d * d / 3 / cosine,
                b.MassProperties(b.Chamfer(body, floor, d)).Volume - b.MassProperties(body).Volume, 1e-8, "a slot turned 45 degrees chamfered 0.8: by hand");
            // With the upright edge in the short wall's back corner as well: declined.
            var back = new Vec3d(14, 5, 8) + new Vec3d(Math.Cos(-45 * degree), Math.Sin(-45 * degree), 0) * 12 + new Vec3d(-Math.Sin(-45 * degree), Math.Cos(-45 * degree), 0) * 10;
            var upright = BlendCases.Pick(body, m => Math.Abs(m.X - back.X) < 1e-6 && Math.Abs(m.Y - back.Y) < 1e-6);
            Assert.Equal(1, upright.Count, "the upright edge in the back corner");
            var declined = Assert.Throws<KernelException>(() => b.Chamfer(body, floor.Concat(upright).ToList(), 2));
            Assert.True(declined.Message.Contains("one outside edge and one inside edge meet at a corner"), declined.Message);
        }
    }

    /// <summary>
    /// A slot so shallow that its floor has no room for the outside chamfer and the back's side by side: less
    /// than twice the distance deep. Declined until v138 (the kernel's second go, with the outside chamfer made,
    /// found no floor left to put the back's chamfer on). The shape the rule gives is there all the same: the
    /// outside chamfer whole, every inside chamfer cut off by its plane, and no floor between. It is made the
    /// other way about now: the inside chamfers on the body as it was, and all that is beyond the outside
    /// chamfer's plane cut from that with what the outside chamfer itself takes (BrepKernel.WhereNoFloorIsLeft).
    ///
    /// Cut in square there is a figure by hand. The back's chamfer lies along the outside chamfer's plane, the
    /// distance nearer the side, so the plane takes all of its face and runs from the side straight up to the
    /// back, which it meets at a height of the depth less the distance. Under it, above the floor's level, the
    /// slot is filled 12 wide: (depth - d) squared over 2. Below, the outside chamfer takes d squared over 2. So
    /// 6 (depth - d) squared less 6 d squared, which is less 18 for a slot 3 deep chamfered 2. The floor and
    /// all three inside chamfers are gone, and the body has ten faces: the block's six, the slot's two walls
    /// and back, and the plane, four-sided.
    ///
    /// Turned, sloping and with leaning walls, each is held against <see cref="ChamfersAdd"/>, the sum in
    /// columns that knows only the rule, and has one face for the outside chamfer. (Looked at once more widely
    /// and not kept as a test: 1,152 slots, turned -45 to 30 degrees, floors level and sloping 10 and -12
    /// degrees, walls leaning up to 15, at 2 and 0.8, the shorter wall 1.15 to 3 times the distance long. 1,056
    /// made, every one within 0.0001 d squared of the sum and none beyond the body as it was; 96 declined, the
    /// case below.)
    ///
    /// Declined as before: a wall that ends nearer the side than the outside chamfer reaches in over the floor
    /// (turned 45 degrees, the short wall 2.3 long, chamfered 2: its back corner is 1.63 in from the side). The
    /// outside chamfer then takes all of that wall's edge and ends on the back carried on downwards, under the
    /// floor; what the rule makes of that has not been asked. And an outside edge picked at the far end of the
    /// floor, which no inside edge comes to (the top of a lower block 3 long beside a taller one, all four of
    /// its edges, chamfered 2): its chamfer takes the floor from under the inside one just the same, and no
    /// figure has been worked out for it.
    /// </summary>
    [Test]
    public static void AFloorWithNoRoomForTheChamfersOnBothSidesOfIt()
    {
        var b = K.Brep;
        const double degree = Math.PI / 180;
        bool In(Face f, Vec3d on, Vec3d normal) => f.Surface is PlaneSurface p && Vec3d.Cross(Vec3d.Cross(p.X, p.Y).Normalized(), normal).Length < 1e-9 && Math.Abs(Vec3d.Dot(p.O - on, normal)) < 1e-9;
        foreach (var (depth, d) in new[] { (2.5, 2.0), (3.0, 2.0), (3.5, 2.0), (3.9, 2.0), (1.0, 0.8), (1.5, 0.8) })
        {
            var (body, floor, corner, across, along) = Slot(0, 0, 0, 0, 10 + depth);
            Assert.Equal(4, floor.Count);
            string what = $"the floor of a slot {depth} deep chamfered {d}";
            var made = (BrepShape)b.Chamfer(body, floor, d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            double adds = b.MassProperties(made).Volume - b.MassProperties(body).Volume;
            Assert.Near(6 * (depth - d) * (depth - d) - 6 * d * d, adds, 1e-8, what + ": by hand");
            Assert.Near(ChamfersAdd(corner, across, along, 10 + depth, d, 160), adds, 2.5e-4 * d * d, what + ": what the chamfers add, summed in columns");
            var was = b.Bounds(body); var box = b.Bounds(made);
            Assert.True(Vec3d.Distance(was.Min, box.Min) < 1e-9 && Vec3d.Distance(was.Max, box.Max) < 1e-9, what + ": nothing beyond the body as it was");
            Assert.Equal(10, made.Faces.Count(), what + ": faces");
            var whole = made.Faces.Where(f => In(f, new Vec3d(20, d, 8), new Vec3d(0, -1, 1).Normalized())).ToList();
            Assert.Equal(1, whole.Count, what + ": one face for the outside chamfer");
            Assert.Equal(4, whole[0].Loops.Sum(l => l.Coedges.Count), what + ": its sides");
            var corners = whole[0].Loops.SelectMany(l => l.Coedges).SelectMany(c => new[] { c.Edge.V0.P, c.Edge.V1.P }).ToList();
            foreach (var place in new[] { new Vec3d(14, 0, 8 - d), new Vec3d(26, 0, 8 - d), new Vec3d(26, depth, 8 + depth - d), new Vec3d(14, depth, 8 + depth - d) })
                Assert.True(corners.Any(p => Vec3d.Distance(p, place) < 1e-9), what + $": a corner of the outside chamfer at {place}");
        }
        foreach (var (turn, slope, lean0, lean1, length, d) in new[] { (-45.0, 10.0, 15.0, 15.0, 23.405, 2.0), (-30, -12, -10, 12, 18.9805, 2), (-20, 10, 15, 15, 16.332, 2), (-20, 0, 8, -12, 14.9668, 0.8),
            (-10, 10, -10, 12, 14.2931, 2), (0, 10, 0, 0, 12.2229, 2), (0, -12, 15, 15, 13.2883, 2), (10, 0, 8, -12, 11.2829, 0.8), (20, 10, 15, 15, 11.897, 2), (20, -12, 0, 0, 12.3602, 2),
            (30, 0, -10, 12, 12.0265, 2), (30, 10, 15, 15, 10.2574, 0.8) })
        {
            var (body, floor, corner, across, along) = Slot(turn * degree, slope * degree, lean0 * degree, lean1 * degree, length);
            Assert.Equal(4, floor.Count);
            string what = $"the floor of a slot {length} long turned {turn}, sloping {slope}, its walls leaning {lean0} and {lean1}, chamfered {d}";
            // (No room: the second go alone is what v137 had, and it declined every one of these.)
            var made = (BrepShape)b.Chamfer(body, floor, d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            double adds = b.MassProperties(made).Volume - b.MassProperties(body).Volume;
            Assert.Near(ChamfersAdd(corner, across, along, length, d, 160, lean0 * degree, lean1 * degree), adds, 2.5e-4 * d * d, what + ": what the chamfers add, summed in columns");
            var was = b.Bounds(body); var box = b.Bounds(made);
            Assert.True(Vec3d.Distance(was.Min, box.Min) < 1e-9 && Vec3d.Distance(was.Max, box.Max) < 1e-9, what + ": nothing beyond the body as it was");
            // The outside chamfer's plane, as in TheOutsideChamfersPlaneCutsEveryInsideChamferItReaches.
            Vec3d up = Vec3d.Cross(across, along), edge = Vec3d.Cross(up, Vec3d.UnitY).Normalized();
            Vec3d inFloor = Vec3d.Cross(edge, up).Normalized(), downSide = Vec3d.Cross(edge, Vec3d.UnitY).Normalized();
            if (inFloor.Y < 0) inFloor = -inFloor;
            if (Vec3d.Dot(downSide, up) > 0) downSide = -downSide;
            Vec3d onEdge = corner - inFloor * (corner.Y / inFloor.Y), outward = Vec3d.Cross(edge, inFloor - downSide).Normalized();
            Assert.Equal(1, made.Faces.Count(f => In(f, onEdge + inFloor * d, outward)), what + ": one face for the outside chamfer");
        }
        {
            var (body, floor, _, _, _) = Slot(-45 * degree, 0, 0, 0, 22.2289);
            Assert.Equal(4, floor.Count);
            var declined = Assert.Throws<KernelException>(() => b.Chamfer(body, floor, 2));
            Assert.True(declined.Message.Contains("one outside edge and one inside edge meet at a corner"), declined.Message);
        }
        {
            var body = (BrepShape)b.Boolean(BooleanOp.Union, Block(0, 40, 0, 40, 0, 20), new[] { Block(40, 43, 10, 30, 0, 10) });
            var top = BlendCases.Pick(body, m => Near(m.Z, 10) && m.Y > 10 - 1e-6 && m.Y < 30 + 1e-6);
            Assert.Equal(4, top.Count);
            var declined = Assert.Throws<KernelException>(() => b.Chamfer(body, top, 2));
            Assert.True(declined.Message.Contains("one outside edge and one inside edge meet at a corner"), declined.Message);
        }
    }

    /// <summary>
    /// The three inside edges of a slot's floor chamfered alone, where a wall of the slot is short and leans:
    /// the wall's chamfer and the back's are then not each other's mirror image, and each is made by a filling
    /// that runs on past the back corner into the body behind the other's wall. Behind a short wall the body
    /// ends at the block's side close by, and until v138 the back's filling came out through that side again
    /// and left a lump standing on it, 0.26 mm proud in the first of these and 0.012 mm3, in a body that was
    /// sound and that the survey's shape check passed. The filling is ended on the wall's own plane now where it
    /// would come out again (Blend.Straight). Held against <see cref="ChamfersAdd"/> without the outside
    /// chamfer, which is held in turn to a figure by hand where all is square: d squared over 2 along the three
    /// edges, less the d cubed over 3 two of them have in common at each back corner.
    /// </summary>
    [Test]
    public static void InsideChamfersAtTheBackOfASlotWhoseWallEndsCloseBy()
    {
        var b = K.Brep;
        const double degree = Math.PI / 180;
        Assert.Near(2.0 * 32 - 2 * 8.0 / 3, ChamfersAdd(new Vec3d(14, -10, 8), Vec3d.UnitX, Vec3d.UnitY, 20, 2, 160, 0, 0, false), 1e-4, "the sum in columns for the inside edges of a slot 10 deep chamfered 2");
        foreach (var (turn, slope, lean0, lean1, length, d) in new[] { (-20.0, 10.0, 15.0, 15.0, 16.332, 2.0), (-45, 10, 15, 15, 23.405, 2), (20, 10, 15, 15, 11.897, 2), (-20, 10, 15, 15, 25, 2) })
        {
            var (body, floor, corner, across, along) = Slot(turn * degree, slope * degree, lean0 * degree, lean1 * degree, length);
            var edges = body.Edges();
            var inside = floor.Where(i => edges[i].At(0.5 * (edges[i].T0 + edges[i].T1)).Y > 1e-6).ToList();
            Assert.Equal(3, inside.Count);
            string what = $"the inside edges of the floor of a slot {length} long turned {turn}, sloping {slope}, its walls leaning {lean0} and {lean1}, chamfered {d}";
            var made = (BrepShape)b.Chamfer(body, inside, d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            Assert.Near(ChamfersAdd(corner, across, along, length, d, 160, lean0 * degree, lean1 * degree, false), b.MassProperties(made).Volume - b.MassProperties(body).Volume, 2.5e-4 * d * d, what + ": what the chamfers add, summed in columns");
            var was = b.Bounds(body); var box = b.Bounds(made);
            Assert.True(Vec3d.Distance(was.Min, box.Min) < 1e-9 && Vec3d.Distance(was.Max, box.Max) < 1e-9, what + ": nothing beyond the body as it was");
        }
    }

    /// <summary>
    /// An inside edge with an outside chamfer at either end, so short that the two planes cross above it: the top
    /// of a lower block beside a taller one, the lower block narrow (BrepKernel.OutsideFirst; declined until
    /// v137, the edge being shorter than its two ends reach). The inside chamfer ends on both planes, and where
    /// they cross it comes to a point below its full height. By hand, for a block w wide chamfered d: the three
    /// outside chamfers take d squared over 2 along 40 + w, less the d cubed over 3 two of them have in common at
    /// each far corner; the inside chamfer is d - h wide at a height h, and what the two planes leave of its
    /// length there is w - 2(d + h), which is nothing from h = (w - 2d) / 2 up. Summed over h that is
    /// a squared (6d - a) / 24 with a = w - 2d, and for a block 4d wide or more the w d squared / 2 - 4/3 d cubed
    /// of <see cref="AnInsideChamferEndsOnTheOutsideChamferItMeets"/>.
    /// </summary>
    [Test]
    public static void AnInsideChamferBetweenTwoOutsideChamfersThatCross()
    {
        var b = K.Brep;
        foreach (var (wide, d) in new[] { (9.0, 2.0), (7.0, 2.0), (6.0, 2.0), (4.5, 2.0), (3.0, 0.8) })
        {
            string what = $"all four edges of the top of a lower block {wide} wide chamfered {d}";
            var body = (BrepShape)b.Boolean(BooleanOp.Union, Block(0, 40, 0, 40, 0, 20), new[] { Block(40, 60, 20 - wide / 2, 20 + wide / 2, 0, 10) });
            var top = BlendCases.Pick(body, m => Near(m.Z, 10) && m.X > 40 - 1e-6 && m.Y > 1 && m.Y < 39);
            Assert.Equal(4, top.Count, what + ": edges picked");
            var made = (BrepShape)b.Chamfer(body, top, d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            double a = wide - 2 * d, inside = wide >= 4 * d ? wide * d * d / 2 - 4 * d * d * d / 3 : a * a * (6 * d - a) / 24;
            Assert.Near(32000 + 200 * wide - d * d / 2 * (40 + wide) + 2 * d * d * d / 3 + inside, b.MassProperties(made).Volume, 1e-8, what + ": volume");
            var was = b.Bounds(body); var box = b.Bounds(made);
            Assert.True(Vec3d.Distance(was.Min, box.Min) < 1e-9 && Vec3d.Distance(was.Max, box.Max) < 1e-9, what + ": nothing beyond the body as it was");
        }
    }

    /// <summary>
    /// Chamfers where the outside edge is an arc: a pocket cut into a round post so that it breaks out through
    /// the post's side, the rim of its floor on the side picked with the floor's edges along one, two or all
    /// four of the pocket's walls (BrepKernel.AlongAnArc; declined until v137, "one outside edge and one inside
    /// edge meet at a corner", and OpenCascade's chamfer fails on such a pick). The same rule as on flat faces:
    /// the outside chamfer whole, here a piece of a cone, and each inside chamfer that runs into it ending on it,
    /// cut off by the cone carried on above the floor. On a cylinder and on cones that lean in and out, at three
    /// distances, each held against <see cref="PocketChamfersAdd"/>, the sum that knows only the rule: to
    /// 0.00002 d squared.
    ///
    /// The sum is held to figures of its own first, where there are any by hand: with walls that cut nothing
    /// off, the outside chamfer over a quarter turn is its three-cornered cross-section, d squared times the
    /// cosine of the lean over 2, carried round at the distance of its middle from the post's middle line,
    /// 10 - d (1 - sine) / 3; and a chamfer along a wall well inside the post is d squared over 2 times its
    /// length.
    ///
    /// The cone is the outside chamfer's only near its own edge. In the first pocket here the far end of the
    /// long wall's chamfer, 65 degrees round the post from the end of the arc, lies beyond the cone too if the
    /// cone is carried on all the way round: 0.00009 mm3 of it at 0.8. That is not cut; the sum made the other
    /// way differs by that much, and the kernel's body is the first.
    ///
    /// The blend survey's own case is among them, 15.3 (post less block, the arc and the floor's edges along two
    /// walls): 5.473725 mm3 added, 7735.371305 in all.
    ///
    /// Declined as before: a wall that the cone, at the height of the chamfer's top, never comes to (a pocket
    /// whose wall crosses the post nearer its side than twice the distance: 8.9 from the middle line of a post of
    /// 10, chamfered 0.8). The cone would run along the top of that wall's chamfer for as long as the wall is
    /// and on round the corner beyond it, which is what the rule says and has not been made. The survey's 41.2
    /// (frustum less block, all five edges of the floor) is that case.
    /// </summary>
    [Test]
    public static void AnInsideChamferEndsOnTheOutsideChamferOfAnArc()
    {
        var b = K.Brep;
        const double degree = Math.PI / 180;
        foreach (double lean in new[] { 0.0, 10 * degree, -8 * degree })
            foreach (double d in new[] { 0.8, 1.2 })
            {
                Assert.Near(-(Math.PI / 2) * (d * d * Math.Cos(lean) / 2) * (10 - d * (1 - Math.Sin(lean)) / 3), PocketChamfersAdd(10, lean, -1, 100, -1, 100, new bool[4], d), 1e-6, $"the sum: a quarter turn of the outside chamfer, lean {lean}, {d}");
                Assert.Near(5 * d * d / 2, PocketChamfersAdd(10, lean, -6, -1, -3, 3, new[] { false, false, true, false }, d, false), 1e-6, $"the sum: a chamfer 5 long, lean {lean}, {d}");
            }
        bool[] yb = { false, false, false, true }, xb = { false, true, false, false }, both = { false, true, false, true }, all = { true, true, true, true };
        foreach (var (lean, xa, xb1, ya, yb1, d, walls) in new[] {
            (0.0, -3.654, 8.346, -0.352, 7.648, 0.8, yb), (0, -3.654, 8.346, -0.352, 7.648, 0.8, xb), (0, -3.654, 8.346, -0.352, 7.648, 0.8, both), (0, -3.654, 8.346, -0.352, 7.648, 0.8, all),
            (0, -4, 8, -3, 7, 1.2, yb), (0, 1, 7.5, 1.5, 7.5, 0.5, all), (10, -3, 7, -2, 8, 0.8, all), (10, -2, 6.5, -1, 8.2, 0.5, both), (-8, 1, 7.5, 1.5, 7.5, 1.2, all), (-8, -3.654, 8.346, -0.352, 7.648, 0.8, both) })
        {
            var (body, floor, arc) = Pocketed(10, lean * degree, xa, xb1, ya, yb1);
            var edges = body.Edges();
            Vec3d Middle(int i) => edges[i].At(0.5 * (edges[i].T0 + edges[i].T1));
            var picked = floor.Where(i => i == arc || (walls[0] && Near(Middle(i).X, xa)) || (walls[1] && Near(Middle(i).X, xb1)) || (walls[2] && Near(Middle(i).Y, ya)) || (walls[3] && Near(Middle(i).Y, yb1))).ToList();
            string what = $"a pocket {xa} to {xb1} by {ya} to {yb1} in a post leaning {lean}, the rim and {picked.Count - 1} of the floor's other edges chamfered {d}";
            Assert.Equal(1 + walls.Count(w => w), picked.Count, what + ": edges picked");
            var made = (BrepShape)b.Chamfer(body, picked, d);
            K.Check(made, what);
            Assert.Null(BlendSurveyTests.Fault(body, made, d, false), what + ": the shape of the new faces");
            double adds = b.MassProperties(made).Volume - b.MassProperties(body).Volume, sum = PocketChamfersAdd(10, lean * degree, xa, xb1, ya, yb1, walls, d);
            Assert.Near(sum, adds, 2e-5 * d * d, what + ": what the chamfers add, by the sum");
            // The outside chamfer is one face, a cone (the post's side is another where the post leans).
            Assert.Equal(lean == 0 ? 1 : 2, made.Faces.Count(f => f.Surface is ConeSurface), what + ": cones");
            var was = b.Bounds(body); var box = b.Bounds(made);
            Assert.True(Vec3d.Distance(was.Min, box.Min) < 1e-9 && Vec3d.Distance(was.Max, box.Max) < 1e-9, what + ": nothing beyond the body as it was");
            if (lean == 0 && d == 0.8 && ReferenceEquals(walls, yb))
            {
                double allRound = PocketChamfersAdd(10, 0, xa, xb1, ya, yb1, walls, d, true, true);
                Assert.Near(-0.00009, allRound - sum, 0.00001, what + ": what the cone would take of the chamfer's far end, carried on all the way round");
                Assert.True(Math.Abs(adds - allRound) > 0.00007, what + ": the far end of the chamfer is left as it was");
            }
        }
        {
            // The survey's 15.3, with its own walls.
            var body = (BrepShape)BlendSurveyTests.Bodies()[15].Make();
            var pick = BlendSurveyTests.Picks(body, 1015)[3].Edges;
            Assert.Equal(3, pick.Count, "15.3: edges picked");
            var planes = body.Faces.Select(f => f.Surface).OfType<PlaneSurface>().ToList();
            double At(Func<Vec3d, double> of, bool most) => most ? planes.Max(p => Math.Abs(of(p.O)) < 14 ? of(p.O) : double.MinValue) : planes.Min(p => Math.Abs(of(p.O)) < 14 ? of(p.O) : double.MaxValue);
            var made = (BrepShape)b.Chamfer(body, pick, 0.8);
            K.Check(made, "15.3");
            Assert.Null(BlendSurveyTests.Fault(body, made, 0.8, false), "15.3: the shape of the new faces");
            double adds = b.MassProperties(made).Volume - b.MassProperties(body).Volume;
            Assert.Near(PocketChamfersAdd(10, 0, At(p => p.X, false), At(p => p.X, true), At(p => p.Y, false), At(p => p.Y, true), new[] { false, false, true, true }, 0.8), adds, 2e-5 * 0.64, "15.3: what the chamfers add, by the sum");
            Assert.Near(5.473725, adds, 2e-6, "15.3: the figure");
        }
        {
            var (body, floor, arc) = Pocketed(10, 0, -3, 8.9, -2, 7);
            var edges = body.Edges();
            var picked = floor.Where(i => i == arc || Near(edges[i].At(0.5 * (edges[i].T0 + edges[i].T1)).X, 8.9)).ToList();
            Assert.Equal(2, picked.Count);
            var declined = Assert.Throws<KernelException>(() => b.Chamfer(body, picked, 0.8));
            Assert.True(declined.Message.Contains("one outside edge and one inside edge meet at a corner"), declined.Message);
        }
    }

    /// <summary>
    /// A round post about the upright through the origin, 30 high, its radius 10 at the height of 0 and its side
    /// leaning in by an angle as it rises (none: a cylinder), with a pocket cut into it from above: square, from
    /// xa to xb and ya to yb, its floor at the height of 0. The pocket's corner at (xb, yb) lies outside the post,
    /// so the pocket breaks out through the post's side there: the floor's edge on the side is an arc, an outside
    /// edge, and its other edges run along the pocket's four walls. With it the numbers of the floor's edges, and
    /// of the arc among them.
    /// </summary>
    internal static (BrepShape Body, List<int> Floor, int Arc) Pocketed(double radius, double lean, double xa, double xb, double ya, double yb)
    {
        var b = K.Brep;
        double low = radius + 15 * Math.Tan(lean), high = radius - 15 * Math.Tan(lean);
        var frame = new Frame3d(new Vec3d(0, 0, -15), Vec3d.UnitX, Vec3d.UnitY);
        Shape post = lean == 0 ? b.Cylinder(frame, radius, 30) : b.Cone(frame, low, high, 30);
        var body = (BrepShape)b.Boolean(BooleanOp.Subtract, post, new[] { Block(xa, xb, ya, yb, 0, 20) });
        var floor = BlendCases.Pick(body, m => Math.Abs(m.Z) < 1e-6);
        var edges = body.Edges();
        return (body, floor, floor.Single(i => edges[i].Curve is not Line3));
    }

    /// <summary>
    /// What chamfers of a distance d add to the body of <see cref="Pocketed"/>: on the arc where the pocket's
    /// floor runs out through the post's side, and on the floor's edges along those of the four walls that are
    /// named (x = xa, x = xb, y = ya, y = yb). Worked out with nothing of the kernel, from the rule alone.
    ///
    /// The outside chamfer's face is a cone about the post's middle line: from the floor at d in from the edge to
    /// the post's side at d down it. A place under the floor is taken away if it is beyond that cone and in front
    /// of the two walls the arc ends on, carried on downwards (the outside chamfer ends flat in those). A place
    /// in the pocket is added if it is under one of the inside chamfers (its height and its distance from that
    /// wall together less than d) and inside the post, unless it is beyond the cone carried on upwards. The cone
    /// counts in the quarter of the post that the arc is in, and nowhere else: carried on all the way round it can
    /// pass through the far end of a wall's chamfer, a long way from any edge that was picked, and that is not
    /// the outside chamfer's to cut. (<paramref name="allRound"/> is for seeing that it makes a difference, or
    /// none.)
    ///
    /// Summed over the height and round the post's middle line in small steps; along a ray out from that line
    /// every bound is a place on the ray (a wall crosses it once, the cone and the post's side at their radius),
    /// and what a step counts is worked out exactly from where they lie. Nothing bends away to nothing along
    /// either of the two ways the steps run, so the sum comes nearer as the square of the step; two finenesses,
    /// and what they point to.
    /// </summary>
    internal static double PocketChamfersAdd(double radius, double lean, double xa, double xb, double ya, double yb, bool[] walls, double d, bool outside = true, bool allRound = false)
    {
        double slope = (1 + Math.Sin(lean)) / Math.Cos(lean), deep = d * Math.Cos(lean);
        var from = new double[4]; var to = new double[4];
        // The stretch of a ray on which a < (the ray's place along one way) < b, taken from the stretch given.
        static void Between(double a, double b, double rate, ref double low, ref double high)
        {
            if (rate > 1e-300) { low = Math.Max(low, a / rate); high = Math.Min(high, b / rate); }
            else if (rate < -1e-300) { low = Math.Max(low, b / rate); high = Math.Min(high, a / rate); }
            else if (!(a < 0 && b > 0)) high = -1;
        }
        double Sum(int n)
        {
            double total = 0;
            int turns = 400 * n;
            for (int j = 0; j < turns; j++)
            {
                double angle = (j + 0.5) * 2 * Math.PI / turns, cx = Math.Cos(angle), cy = Math.Sin(angle), row = 0;
                bool quarter = cx > 0 && cy > 0;
                for (int i = 0; i < n; i++)
                {
                    // In the pocket, at a height h above the floor: under a chamfer of one of the walls named.
                    double h = (i + 0.5) * d / n, e = d - h, post = radius - h * Math.Tan(lean), cone = radius - d - h * slope;
                    double limit = allRound || quarter ? Math.Min(post, cone) : post;
                    int count = 0;
                    for (int w = 0; w < 4; w++)
                    {
                        if (!walls[w]) continue;
                        double low = 0, high = limit;
                        Between(w == 0 ? xa : w == 1 ? xb - e : xa, w == 0 ? xa + e : xb, cx, ref low, ref high);
                        Between(w == 2 ? ya : w == 3 ? yb - e : ya, w == 2 ? ya + e : yb, cy, ref low, ref high);
                        if (high > low) { from[count] = low; to[count] = high; count++; }
                    }
                    // (Stretches under two chamfers at once are counted once.)
                    Array.Sort(from, to, 0, count);
                    double done = 0;
                    for (int k = 0; k < count; k++)
                    {
                        double start = Math.Max(from[k], done);
                        if (to[k] > start) { row += (to[k] * to[k] - start * start) / 2 * d / n; done = to[k]; }
                    }
                    if (!outside || !quarter) continue;
                    // Under the floor, at a depth u: beyond the cone, inside the post, in front of the walls x = xb and y = yb.
                    double u = (i + 0.5) * deep / n, inner = radius - d + u * slope, outer = Math.Min(radius + u * Math.Tan(lean), Math.Min(xb / cx, yb / cy));
                    if (outer > inner) row -= (outer * outer - inner * inner) / 2 * deep / n;
                }
                total += row;
            }
            return total * 2 * Math.PI / turns;
        }
        double coarse = Sum(100), fine = Sum(200);
        return (4 * fine - coarse) / 3;
    }

    /// <summary>
    /// What the two rounds add and take off at a corner on the round side of a post or of a cone, worked out with
    /// nothing of the kernel, from the rule alone. The body stands on the z axis; the floor of a pocket cut in
    /// from its side is the plane z = 0 with the body below it; the side's radius is R at the floor's level and
    /// grows by <paramref name="widens"/> for every unit further down (0 for a post); the pocket's wall is the
    /// plane y = c with the body behind it (y above c); the floor's rim on the side runs from that wall round to
    /// where <paramref name="rimStart"/> says (the angle about the axis at which it starts, for a given distance
    /// from the axis: where the pocket's other wall is).
    ///
    /// Off: the outside round along the rim is whole. It takes the corner piece between the floor, the side and a
    /// ring of radius r that touches both, all the way from the one wall to the other.
    ///
    /// On: the inside round along the foot of the wall, from x = from to the side. It is all of the open that no
    /// ball of radius r can reach which stays clear of the wall, carried on past the side, and of the body under
    /// it with its rim rounded off; and of that only what lies within the side. A ball clear of the wall has its
    /// middle at y = c - r or lower; clear of the body below, r or more from it. The body below is round all over,
    /// so a place in the open has one nearest point on it and one ball resting right over that; a place is then
    /// reached by a ball in one of three ways and no other: by that resting ball, if its middle is not past the
    /// wall's reach; by a ball with its middle on the line that the middles of the balls touching both the wall
    /// and the body below draw in the plane y = c - r (level at z = r as far as the rim's round, then 2r from the
    /// rim round's own middle circle, then r off the side and down along it); or, for a place nearer the wall
    /// than r, by a ball right in front of it in that plane, where one may be.
    ///
    /// Summed in columns along y on a grid over x and z, split at the floor's level, twice, and carried to the
    /// limit the two sums head for (they close in as the grid's step to the power one and a half: the columns
    /// shorten like a square root at the round's edge). Along a column the open, the side and the balls in the
    /// plane change at places that are known; the resting ball's say changes where it is looked for.
    /// </summary>
    internal static (double Off, double On) OnARoundSide(double R, double widens, double r, double c, double from, Func<double, double> rimStart, int fineness = 60)
    {
        double cos = 1 / Math.Sqrt(1 + widens * widens), sin = widens * cos;
        // The rim round's middle circle: radius ring, at z = -r. Where the round runs into the side: at z = seam.
        double ring = R + r * widens - r / cos, seam = -r * (1 - sin), most = Math.PI / 2 - Math.Atan(widens);
        // Off.
        double off = 0;
        {
            const int n = 200000;
            double to = ring + r * cos;
            for (int i = 0; i < n; i++)
            {
                double at = ring + (i + 0.5) * (to - ring) / n;
                double skin = -r + Math.Sqrt(Math.Max(0, r * r - (at - ring) * (at - ring)));
                double high = widens > 0 ? (at <= R ? 0 : -(at - R) / widens) - skin : widens < 0 ? -Math.Max(skin, (R - at) / widens) : -skin;
                if (high > 0) off += high * at * (Math.Asin(c / at) - rimStart(at)) * (to - ring) / n;
            }
        }
        // How far a place is from the body below (its rim rounded), by its distance from the axis and its height;
        // and how much of the way there is away from the axis.
        (double D, double Out) Below(double at, double z)
        {
            double dr = at - ring, dz = z + r;
            if (dr <= 0) return (z, 0);
            if (dr * sin - dz * cos > 0) return ((at - R + widens * z) * cos, cos);
            double far = Math.Sqrt(dr * dr + dz * dz);
            return (far - r, dr / far);
        }
        // On. The line the ball's middle draws in the plane y = yc: level, then round the rim, then down the side.
        double yc = c - r, xs = Math.Sqrt(ring * ring - yc * yc);
        (double X, double Z) Bend(double turn) { double rq = ring + 2 * r * Math.Sin(turn); return (Math.Sqrt(rq * rq - yc * yc), -r + 2 * r * Math.Cos(turn)); }
        double Down(double z) { double rq = R - widens * z + r / cos; return Math.Sqrt(rq * rq - yc * yc); }
        double zEnd = Bend(most).Z;
        static double Least(Func<double, double> f, double a, double b)
        {
            const int m = 64;
            int least = 0; double least2 = double.MaxValue;
            for (int k = 0; k <= m; k++) { double d = f(a + k * (b - a) / m); if (d < least2) { least2 = d; least = k; } }
            double lo = a + Math.Max(0, least - 1) * (b - a) / m, hi = a + Math.Min(m, least + 1) * (b - a) / m;
            for (int it = 0; it < 60; it++)
            {
                double p = lo + (hi - lo) / 3, q = hi - (hi - lo) / 3;
                if (f(p) < f(q)) hi = q; else lo = p;
            }
            return f(0.5 * (lo + hi));
        }
        double ToLine(double x, double z)
        {
            double best = x <= xs ? Math.Abs(r - z) : Math.Sqrt((x - xs) * (x - xs) + (z - r) * (z - r));
            best = Math.Min(best, Math.Sqrt(Least(turn => { var (bx, bz) = Bend(turn); return (bx - x) * (bx - x) + (bz - z) * (bz - z); }, 0, most)));
            return Math.Min(best, Math.Sqrt(Least(h => (Down(h) - x) * (Down(h) - x) + (h - z) * (h - z), zEnd - 4 * r, zEnd)));
        }
        double Column(double x, double z)
        {
            double side = R - widens * z, rim = z < 0 ? ring + Math.Sqrt(Math.Max(0, r * r - (z + r) * (z + r))) : 0;
            bool free = Below(Math.Sqrt(x * x + yc * yc), z).D >= r;
            double toLine = free ? 0 : ToLine(x, z);
            // Whether the place (x, y, z) is in the open, within the side, and reached by no ball.
            bool Counts(double y)
            {
                double at = Math.Sqrt(x * x + y * y);
                if (at >= side || (z < 0 && at <= rim)) return false;
                var (d, outward) = Below(at, z);
                double resting = y + (r - d) * outward * y / at;
                if (y <= yc) return d < r && resting > yc && toLine * toLine + (y - yc) * (y - yc) >= r * r;
                return !free && toLine * toLine + (y - yc) * (y - yc) >= r * r && !(d < r && resting <= yc);
            }
            // The places along the column where something known changes, and plain steps between them.
            double low = c - 2.5 * r;
            var marks = new List<double> { low, c, yc };
            if (toLine < r) { double reach = Math.Sqrt(r * r - toLine * toLine); marks.Add(yc - reach); marks.Add(yc + reach); }
            foreach (double round in new[] { side, rim })
                if (round > Math.Abs(x)) { double y = Math.Sqrt(round * round - x * x); marks.Add(y); marks.Add(-y); }
            const int steps = 48;
            for (int k = 1; k < steps; k++) marks.Add(low + k * (c - low) / steps);
            marks = marks.Where(y => y >= low && y <= c).Distinct().OrderBy(y => y).ToList();
            double sum = 0, before = 0; bool was = false;
            for (int k = 0; k + 1 < marks.Count; k++)
            {
                double mid = 0.5 * (marks[k] + marks[k + 1]);
                bool now = Counts(mid);
                if (now) sum += marks[k + 1] - marks[k];
                // (Where it changes between two steps: at the mark between them, or wherever it is found to.)
                if (k > 0 && now != was)
                {
                    double a = before, b = mid;
                    for (int it = 0; it < 50; it++) { double m = 0.5 * (a + b); if (Counts(m) == was) a = m; else b = m; }
                    sum += was ? 0.5 * (a + b) - marks[k] : marks[k] - 0.5 * (a + b);
                }
                was = now; before = mid;
            }
            return sum;
        }
        // (From a little before the rim's round or the bend of the ball's line can matter, on to where nothing
        // within the side is left.)
        double widest = Math.Max(Math.Abs(c), Math.Abs(c - 2.5 * r)), nearest = c > 0 && c - 2.5 * r < 0 ? 0 : Math.Min(Math.Abs(c), Math.Abs(c - 2.5 * r));
        double x0 = Math.Min(Math.Sqrt(ring * ring - widest * widest), xs - r) - 0.25 * r;
        double reachOut = Math.Max(R - widens * seam, R - widens * r), x1 = Math.Sqrt(reachOut * reachOut - nearest * nearest);
        double Sum(int n)
        {
            int nx = (int)Math.Ceiling((x1 - x0) / (r / n)), under = Math.Max(1, (int)Math.Round(n * -seam / r));
            double total = 0, stepX = (x1 - x0) / nx;
            for (int i = 0; i < nx; i++)
            {
                double x = x0 + (i + 0.5) * stepX;
                for (int j = 0; j < under; j++) total += Column(x, seam + (j + 0.5) * -seam / under) * -seam / under;
                for (int j = 0; j < n; j++) total += Column(x, (j + 0.5) * r / n) * r / n;
            }
            return total * stepX;
        }
        double coarse = Sum(fineness), fine = Sum(2 * fineness), gain = Math.Pow(2, 1.5);
        return (off, (1 - Math.PI / 4) * r * r * (x0 - from) + (gain * fine - coarse) / (gain - 1));
    }

    /// <summary>
    /// <see cref="OnARoundSide"/>'s rule where the pocket's wall is round: a round hole bored along the body's axis,
    /// off centre, that breaks out through the side. Nothing of the kernel in it. The body stands on the z axis, its
    /// side's radius R at the floor's level (z = 0, the body below) and more by <paramref name="widens"/> for every
    /// unit further down (below 0: the side leans in under the floor); the hole's axis is at x = <paramref name="d"/>,
    /// its radius <paramref name="rho"/>, and it is open on the +x side. The floor is all of z = 0 that is inside
    /// both; its rim on the side (outside edge) runs from one corner to the other across the opening, its edge with
    /// the hole's wall (inside edge) round the back.
    ///
    /// Off: the outside round whole, from the wall carried on to the wall carried on: the piece between the floor,
    /// the side and the ball that touches both, for as much of each circle about the axis as lies inside the hole.
    /// (Where the side leans in the ball touches it below its own middle, and the piece has a sliver under the ball
    /// as well.)
    ///
    /// On: the inside round, both corners and the whole edge between: every place inside the hole, outside the body
    /// below with its rim rounded, and within the side, that no ball of the radius reaches which stays inside the
    /// hole (its middle no further than rho - r from the hole's axis) and clear of that body (r or more from it). As
    /// with a flat wall a place is reached in one of four ways and no other: it may be a ball's middle itself; by the
    /// ball resting right over its nearest point of the body below; by the ball right in front of it on the wall;
    /// or by a ball whose middle is on the line where both hold (at the height r round the back, then 2 r from the
    /// rim round's own middle circle, then r off the side and down along it: a curve on the cylinder rho - r).
    /// Where the opening is too narrow for the ball to pass down the side that line runs from one corner straight
    /// across to the other, and is taken so.
    ///
    /// Summed in columns out from the hole's axis on a grid over the angle about it and the height, on the half
    /// y above 0, twice, and carried to the limit as in <see cref="OnARoundSide"/>; the edge's plain stretch round
    /// the back is known outright (the corner piece (1 - pi/4) r squared, swept about the hole's axis).
    /// </summary>
    internal static (double Off, double On, double Coarse, double Fine) OnARoundSideWithARoundWall(double R, double widens, double r, double d, double rho, int fineness = 40)
    {
        double cos = 1 / Math.Sqrt(1 + widens * widens), sin = widens * cos;
        double ring = R + r * widens - r / cos, seam = -r * (1 - sin), most = Math.PI / 2 - Math.Atan(widens), sIn = rho - r;
        if (!(rho > 3 * r) || !(d > 0) || !(d + rho > R) || !(ring > 0)) throw new ArgumentException("not a hole that breaks out through the side with room for the ball");
        // Off.
        double off = 0;
        {
            const int n = 400000;
            double touch = ring + r * cos, to = widens < 0 ? R : touch;
            for (int i = 0; i < n; i++)
            {
                double at = ring + (i + 0.5) * (to - ring) / n, across = at - ring;
                double half = across < r ? Math.Sqrt(r * r - across * across) : 0;
                double high;
                if (widens >= 0) high = (at <= R ? 0 : -(at - R) / widens) - (-r + half);
                else
                {
                    double cone = (R - at) / widens;
                    high = across >= r ? -cone : (r - half) + (at > touch ? (-r - half) - cone : 0);
                }
                double inside = (at * at + d * d - rho * rho) / (2 * at * d);
                if (high > 0 && inside < 1) off += high * at * 2 * Math.Acos(Math.Max(-1, inside)) * (to - ring) / n;
            }
        }
        (double D, double Out) Below(double at, double z)
        {
            double dr = at - ring, dz = z + r;
            if (dr <= 0) return (z, 0);
            if (dr * sin - dz * cos > 0) return ((at - R + widens * z) * cos, cos);
            double far = Math.Sqrt(dr * dr + dz * dz);
            return (far - r, dr / far);
        }
        // The line of the balls' middles, on the cylinder rho - r, by angle about the hole's axis and height; its
        // level stretch runs from the first of these round the back.
        var line = new List<(double Theta, double Z)>();
        double reachIn = d + sIn;
        bool across0 = false;
        {
            double Theta(double rq) => Math.Acos(Math.Clamp((rq * rq - d * d - sIn * sIn) / (2 * d * sIn), -1, 1));
            const int m = 600;
            for (int k = 0; k <= m && !across0; k++)
            {
                double turn = k * most / m, rq = ring + 2 * r * Math.Sin(turn);
                if (rq >= reachIn) { across0 = true; break; }
                line.Add((Theta(rq), -r + 2 * r * Math.Cos(turn)));
            }
            double zEnd = -r + 2 * r * Math.Cos(most);
            for (int k = 1; k <= m && !across0; k++)
            {
                double h = zEnd - k * 4 * r / m, rq = R - widens * h + r / cos;
                if (rq >= reachIn) { across0 = true; break; }
                if (rq <= Math.Abs(d - sIn)) break;
                line.Add((Theta(rq), h));
            }
            if (across0)
            {
                // (Across the opening: the last piece up to the middle plane, found by halving on the turn.)
                double lo = 0, hi = most;
                if (ring + 2 * r * Math.Sin(Math.Min(most, Math.PI / 2)) < reachIn) throw new ArgumentException("the ball's line crosses the opening on its way down the side: not summed");
                hi = Math.Min(most, Math.PI / 2);
                for (int it = 0; it < 60; it++) { double mid = 0.5 * (lo + hi); if (ring + 2 * r * Math.Sin(mid) < reachIn) lo = mid; else hi = mid; }
                line.Add((0, -r + 2 * r * Math.Cos(lo)));
            }
        }
        double thetaLevel = line[0].Theta;
        // (The same line as points, measured from the hole's axis.)
        (double X, double Y, double Z)[] points = line.Select(l => (sIn * Math.Cos(l.Theta), sIn * Math.Sin(l.Theta), l.Z)).ToArray();
        double ToLine2(double s, double theta, double px, double py, double z)
        {
            double best = theta >= thetaLevel ? (s - sIn) * (s - sIn) + (z - r) * (z - r) : double.MaxValue;
            int at = 0; double least = double.MaxValue;
            for (int i = 0; i < points.Length; i++)
            {
                double qx = points[i].X - px, qy = points[i].Y - py, qz = points[i].Z - z, far = qx * qx + qy * qy + qz * qz;
                if (far < least) { least = far; at = i; }
            }
            best = Math.Min(best, least);
            foreach (int i in new[] { at - 1, at })
            {
                if (i < 0 || i + 1 >= points.Length) continue;
                double ax = points[i].X, ay = points[i].Y, az = points[i].Z, bx = points[i + 1].X - ax, by = points[i + 1].Y - ay, bz = points[i + 1].Z - az;
                double t = Math.Clamp(((px - ax) * bx + (py - ay) * by + (z - az) * bz) / (bx * bx + by * by + bz * bz), 0, 1);
                double ex = ax + t * bx - px, ey = ay + t * by - py, ez = az + t * bz - z;
                best = Math.Min(best, ex * ex + ey * ey + ez * ez);
            }
            return best;
        }
        // One column out from the hole's axis, at an angle about it and a height: how much of it counts, weighted
        // by the distance from that axis.
        double Column(double theta, double z)
        {
            double ct = Math.Cos(theta), st = Math.Sin(theta);
            double side = R - widens * z, rim = z < 0 ? ring + Math.Sqrt(Math.Max(0, r * r - (z + r) * (z + r))) : 0;
            // (The ball right in front on the wall: its middle on the cylinder rho - r at this angle and height.)
            bool free = Below(Math.Sqrt(d * d + sIn * sIn + 2 * d * sIn * ct), z).D >= r;
            bool Counts(double s)
            {
                double x = d + s * ct, y = s * st, at = Math.Sqrt(x * x + y * y);
                if (at >= side || (z < 0 && at <= rim)) return false;
                var (below, outward) = Below(at, z);
                if (below <= 0) return false;
                if (s <= sIn && below >= r) return false;
                if (below < r)
                {
                    double qx = x + (r - below) * outward * x / at - d, qy = y + (r - below) * outward * y / at;
                    if (qx * qx + qy * qy <= sIn * sIn) return false;
                }
                if (s > sIn && free) return false;
                return ToLine2(s, theta, s * ct, s * st, z) > r * r;
            }
            // Asked at plain steps along the column and either side of the places where something known changes
            // (the cylinder rho - r, the side, the rim round's skin); between two answers that differ the place of
            // the change is found by halving.
            double s0 = rho - 2.5 * r, hair = 1e-9 * r;
            var asked = new List<double> { s0 + hair, rho - hair };
            void Mark(double at) { asked.Add(at - hair); asked.Add(at + hair); }
            Mark(sIn);
            foreach (double round in new[] { side, rim })
            {
                double under = round * round - d * d * st * st;
                if (round > 0 && under > 0) { Mark(-d * ct + Math.Sqrt(under)); Mark(-d * ct - Math.Sqrt(under)); }
            }
            const int steps = 100;
            for (int k = 1; k < steps; k++) asked.Add(s0 + k * 2.5 * r / steps);
            asked = asked.Where(s => s >= s0 + hair && s <= rho - hair).OrderBy(s => s).ToList();
            double sum = 0, from = s0; bool was = Counts(asked[0]);
            for (int k = 1; k < asked.Count; k++)
            {
                bool now = Counts(asked[k]);
                if (now == was) continue;
                double lo = asked[k - 1], hi = asked[k];
                for (int it = 0; it < 50 && hi - lo > 1e-14 * rho; it++) { double m = 0.5 * (lo + hi); if (Counts(m) == was) lo = m; else hi = m; }
                double edge = 0.5 * (lo + hi);
                if (was) sum += 0.5 * (edge * edge - from * from);
                from = edge; was = now;
            }
            if (was) sum += 0.5 * (rho * rho - from * from);
            return sum;
        }
        // From where nothing within the side is left (or the middle plane) round to where the edge is plain: every
        // place of the column inside the rim round's middle circle, and those within a radius of the wall more
        // than a radius inside it (no ball on the bend of the line reaches them, and the body below is flat there).
        double reachOut = Math.Max(R - widens * seam, R - widens * r), sLow = rho - 2.5 * r;
        // (Along a column the distance from the body's axis is least at one end or where the column passes
        // nearest the axis, and most at one end; both fall as the angle grows.)
        double At(double s, double theta) => Math.Sqrt(Math.Max(0, d * d + s * s + 2 * d * s * Math.Cos(theta)));
        double Least(double theta) => At(Math.Clamp(-d * Math.Cos(theta), sLow, rho), theta);
        double Most(double theta) => Math.Max(At(sLow, theta), At(rho, theta));
        double Where(Func<double, bool> past)
        {
            if (past(0)) return 0;
            if (!past(Math.PI)) return Math.PI;
            double lo = 0, hi = Math.PI;
            for (int it = 0; it < 60; it++) { double mid = 0.5 * (lo + hi); if (past(mid)) hi = mid; else lo = mid; }
            return 0.5 * (lo + hi);
        }
        double theta0 = Where(theta => Least(theta) < reachOut), theta1 = Where(theta => Most(theta) <= ring && Math.Max(At(sIn, theta), At(rho, theta)) <= ring - 1.05 * r);
        if (!(theta1 < Math.PI - 1e-6) || !(theta1 > theta0)) throw new ArgumentException("the two corners are not apart round the back: not summed");
        double Sum(int n)
        {
            int nt = (int)Math.Ceiling((theta1 - theta0) * rho / (r / n)), under = Math.Max(1, (int)Math.Round(n * -seam / r));
            double stepT = (theta1 - theta0) / nt;
            var rows = new double[nt];
            System.Threading.Tasks.Parallel.For(0, nt, i =>
            {
                double theta = theta0 + (i + 0.5) * stepT, part = 0;
                for (int j = 0; j < under; j++) part += Column(theta, seam + (j + 0.5) * -seam / under) * -seam / under;
                for (int j = 0; j < n; j++) part += Column(theta, (j + 0.5) * r / n) * r / n;
                rows[i] = part;
            });
            return rows.Sum() * stepT;
        }
        double coarse = Sum(fineness), fine = Sum(2 * fineness), gain = Math.Pow(2, 1.5);
        // (The plain stretch: the corner piece's area at its own distance from the hole's axis, round to the back.)
        double plain = (1 - Math.PI / 4) * r * r * (rho - r * (10 - 3 * Math.PI) / (3 * (4 - Math.PI))) * (Math.PI - theta1);
        return (off, 2 * (plain + (gain * fine - coarse) / (gain - 1)), 2 * (plain + coarse), 2 * (plain + fine));
    }

    /// <summary>
    /// How far a point of a body rounded as in <see cref="OnARoundSide"/> is from where the rule has it, or nothing
    /// for a point that is none of the inside round's own (one on the wall, on the floor or the outside round, on
    /// the side, or away from the corner). A point of the inside round's skin lies on a ball that touches the wall
    /// and the body below: r from the line those balls' middles draw (level at z = r, then round the rim's round,
    /// then down along the side). Nothing of the kernel is used.
    /// </summary>
    internal static double? OffTheBallsLine(double R, double widens, double r, double c, Vec3d p)
    {
        double cos = 1 / Math.Sqrt(1 + widens * widens), sin = widens * cos;
        double ring = R + r * widens - r / cos, seam = -r * (1 - sin), most = Math.PI / 2 - Math.Atan(widens), yc = c - r, xs = Math.Sqrt(ring * ring - yc * yc);
        const double hair = 1e-6;
        double at = Math.Sqrt(p.X * p.X + p.Y * p.Y);
        if (p.Y > c - hair || p.Y < c - 2.5 * r || p.Z > r + hair || p.Z < seam - hair || p.X < xs - r) return null;
        if (Math.Abs(at - (R - widens * p.Z)) < hair) return null;
        // (On the body below: the floor, or the outside round's own skin.)
        double dr = at - ring, dz = p.Z + r;
        double below = dr <= 0 ? p.Z : dr * sin - dz * cos > 0 ? (at - R + widens * p.Z) * cos : Math.Sqrt(dr * dr + dz * dz) - r;
        if (Math.Abs(below) < hair) return null;
        (double X, double Z) Bend(double turn) { double rq = ring + 2 * r * Math.Sin(turn); return (Math.Sqrt(rq * rq - yc * yc), -r + 2 * r * Math.Cos(turn)); }
        double Down(double z) { double rq = R - widens * z + r / cos; return Math.Sqrt(rq * rq - yc * yc); }
        double best = p.X <= xs ? Math.Abs(r - p.Z) : Math.Sqrt((p.X - xs) * (p.X - xs) + (p.Z - r) * (p.Z - r));
        const int m = 2000;
        for (int k = 0; k <= m; k++)
        {
            var (bx, bz) = Bend(k * most / m);
            best = Math.Min(best, Math.Sqrt((bx - p.X) * (bx - p.X) + (bz - p.Z) * (bz - p.Z)));
            double h = Bend(most).Z - k * 4 * r / m;
            best = Math.Min(best, Math.Sqrt((Down(h) - p.X) * (Down(h) - p.X) + (h - p.Z) * (h - p.Z)));
        }
        return Math.Sqrt(best * best + (p.Y - yc) * (p.Y - yc)) - r;
    }

    /// <summary>
    /// A pocket cut into the side of a post, the edge of its floor along the post's side rounded together with the
    /// edge along one wall: an outside edge and an inside edge that meet at a corner where the body's side is
    /// round. The rule is the flat side's (see <see cref="FlushWithOneSide"/>): the outside round whole, the
    /// inside round following the arc it leaves on the wall, and cut off level with the side, here the post's.
    /// Declined until v140 ("a round that does not cross the round of the next edge at the corner", or, with the
    /// wall nearer square to the side, "a round that does not run out cleanly through the face at the end of the
    /// edge": the kernel took the two for rounds of one kind that cross). Held against
    /// <see cref="OnARoundSide"/> for what is added and taken off, and against <see cref="OffTheBallsLine"/> for
    /// where the inside round's skin lies, with the notch between the wall's front and the post's side from 26
    /// degrees to 104 and radii from 0.3 to 0.8.
    /// </summary>
    [Test]
    public static void OnTheRoundSideOfAPost()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        const double R = 10, floor = -3.84;
        var post = b.Cylinder(new Frame3d(new Vec3d(0, 0, -15), Vec3d.UnitX, Vec3d.UnitY), R, 30);
        // The pocket's wall at y = c, its floor's rim on the post's side running round to the pocket's other wall:
        // either the wall x = 8.35 (the pocket comes in from the +x side and is 12 long), or the wall y = c - wide
        // (it comes in from the -x side, as far as x = 2; looked at in a mirror, the corner on the +x side).
        foreach (var (c, r, mirrored) in new[] { (7.65, 0.8, false), (7.65, 0.3, false), (9.0, 0.8, true), (7.5, 0.5, true), (5.0, 0.8, true), (0.0, 0.4, true), (-2.5, 0.8, true) })
        {
            double wide = c < 1 ? 4 : 8, from = mirrored ? -2 : -3.65;
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, post, new[] { mirrored ? Block(-30, 2, c - wide, c, floor, floor + 40) : Block(from, from + 12, c - wide, c, floor, floor + 18) });
            var rim = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(Math.Sqrt(m.X * m.X + m.Y * m.Y), R));
            var foot = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(m.Y, c));
            Assert.Equal(1, rim.Count); Assert.Equal(1, foot.Count);
            string what = $"a post's pocket, its wall at {c}{(mirrored ? " from the other side" : "")}, rounded {r}";
            var (off, on) = OnARoundSide(R, 0, r, c, from, at => mirrored ? Math.Asin((c - wide) / at) : Math.Acos(Math.Min(1, (from + 12) / at)));
            double before = Volume(body);
            Assert.Near(-off, Volume(b.Fillet(body, rim, r)) - before, 1e-6, $"{what}: the rim alone");
            var made = b.Fillet(body, rim.Concat(foot).ToList(), r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            Assert.Near(on - off, Volume(made) - before, 1.5e-4 * r * r * r, $"{what}: the two together");
            int skin = 0;
            foreach (var p in b.Tessellate(made, TessellationOptions.Default).Positions)
            {
                if (OffTheBallsLine(R, 0, r, c, new Vec3d(mirrored ? -p.X : p.X, p.Y, p.Z - floor)) is not { } by) continue;
                skin++;
                Assert.True(Math.Abs(by) < 1e-5, $"{what}: a point of the inside round's skin is {by} off the ball");
            }
            Assert.True(skin >= 10, $"{what}: {skin} points of the inside round's skin looked at");
        }
    }

    /// <summary>
    /// The same on the side of a cone that widens downward (a frustum 12 across at the foot, 5 at the top, 25
    /// high, with a pocket 12 by 8 cut into it): the floor's rim with the edge along the one wall, with the edge
    /// along the other, and all five edges of the floor together. The side leans, so the outside round runs into
    /// it lower than its own middle and the arc it leaves on a wall leans too; the inside round cannot stop with
    /// a flat end there as it does on a post, and ends on a foot put on for it instead (see
    /// BrepKernel.OnARoundSide). Held against <see cref="OnARoundSide"/> and <see cref="OffTheBallsLine"/>, the
    /// second wall with x and y changed over. The four straight edges of the floor are inside edges; where two of
    /// them meet their rounds cross, and have r cubed times (5/3 - pi/2) in common.
    /// </summary>
    [Test]
    public static void OnTheRoundSideOfACone()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        const double floor = -8.69, x0 = -2.27, y0 = 1.39, widens = 0.28, r = 0.8;
        double R = 12 - widens * (floor + 12), cy = y0 + 8, cx = x0 + 12;
        var body = (BrepShape)b.Boolean(BooleanOp.Subtract, b.Cone(new Frame3d(new Vec3d(0, 0, -12), Vec3d.UnitX, Vec3d.UnitY), 12, 5, 25), new[] { Block(x0, cx, y0, cy, floor, floor + 18) });
        var rim = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(Math.Sqrt(m.X * m.X + m.Y * m.Y), R));
        var alongY = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(m.Y, cy));
        var alongX = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(m.X, cx));
        var all = BlendCases.Pick(body, m => Near(m.Z, floor));
        Assert.Equal(1, rim.Count); Assert.Equal(1, alongY.Count); Assert.Equal(1, alongX.Count); Assert.Equal(5, all.Count);
        var (off, onY) = OnARoundSide(R, widens, r, cy, x0, at => Math.Acos(Math.Min(1, cx / at)));
        var (_, onX) = OnARoundSide(R, widens, r, cx, y0, at => Math.Acos(Math.Min(1, cy / at)));
        double before = Volume(body), piece = (1 - Math.PI / 4) * r * r, crossing = (5.0 / 3 - Math.PI / 2) * r * r * r;
        Assert.Near(-off, Volume(b.Fillet(body, rim, r)) - before, 1e-6, "a cone's pocket: the rim alone");
        foreach (var (picked, adds, what, swapped) in new[]
                 {
                     (rim.Concat(alongY).ToList(), onY - off, "a cone's pocket: the rim and the edge along the wall y", new bool?(false)),
                     (rim.Concat(alongX).ToList(), onX - off, "a cone's pocket: the rim and the edge along the wall x", new bool?(true)),
                     (all, onY + onX - off + piece * (8 + 12) - 3 * crossing, "a cone's pocket: all five edges of its floor", null),
                 })
        {
            var made = b.Fillet(body, picked, r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            Assert.Near(adds, Volume(made) - before, 1.5e-4 * r * r * r, what);
            if (swapped is not { } turned) continue;
            int skin = 0;
            foreach (var p in b.Tessellate(made, TessellationOptions.Default).Positions)
            {
                if (OffTheBallsLine(R, widens, r, turned ? cx : cy, turned ? new Vec3d(p.Y, p.X, p.Z - floor) : new Vec3d(p.X, p.Y, p.Z - floor)) is not { } by) continue;
                skin++;
                Assert.True(Math.Abs(by) < 1e-5, $"{what}: a point of the inside round's skin is {by} off the ball");
            }
            Assert.True(skin >= 10, $"{what}: {skin} points of the inside round's skin looked at");
        }
    }

    /// <summary>
    /// The same corner on a cone at radii and on cones where it was refused until v145 (of a panel of 71 such
    /// corners on cones 43 were made, since v145 63). Three things stood in the way, each cured only after the
    /// way that was there has failed (see BrepKernel.FlushCorners and OnARoundSide): the last cut, along the
    /// cone's own surface, which the inside round only touches where it ends; the last corner of the inside round,
    /// not as closely made as the rest of it; and, at the smaller radii, the foot, which the ball does not come
    /// to where the foot's top has an edge to end it on (now the ball is carried on down the block's own edge
    /// with the cone to a foot two radii lower). Held against <see cref="OnARoundSide"/> and
    /// <see cref="OffTheBallsLine"/> as in <see cref="OnTheRoundSideOfACone"/>.
    ///
    /// The frustum of that test with the edge along its wall x at radii 0.3 and 0.5 (the third way) and 1.0, and
    /// along its wall y at 0.4; then frustums that widen by 0.10, 0.28 and 0.60 a unit, the pocket's wall at
    /// y = c from the other side as in <see cref="OnTheRoundSideOfAPost"/>, the notch between the wall's front
    /// and the side from 26 degrees to 104. One that is still refused is held too: the third way needs four and
    /// a quarter radii of the body under the floor.
    /// </summary>
    [Test]
    public static void OnTheRoundSideOfAConeAtOtherRadiiAndOnOtherCones()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        const double floor = -8.69;
        void Held(BrepShape body, IReadOnlyList<int> rim, IReadOnlyList<int> foot, double R, double widens, double r, double c, double from, Func<double, double> rimStart, Func<Vec3d, Vec3d> seen, string what)
        {
            Assert.Equal(1, rim.Count); Assert.Equal(1, foot.Count);
            var (off, on) = OnARoundSide(R, widens, r, c, from, rimStart);
            var made = b.Fillet(body, rim.Concat(foot).ToList(), r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            Assert.Near(on - off, Volume(made) - Volume(body), 1.5e-4 * r * r * r, $"{what}: the two together");
            int skin = 0;
            foreach (var p in b.Tessellate(made, TessellationOptions.Default).Positions)
            {
                if (OffTheBallsLine(R, widens, r, c, seen(p)) is not { } by) continue;
                skin++;
                Assert.True(Math.Abs(by) < 1e-5, $"{what}: a point of the inside round's skin is {by} off the ball");
            }
            Assert.True(skin >= 10, $"{what}: {skin} points of the inside round's skin looked at");
        }
        // The frustum of OnTheRoundSideOfACone.
        {
            const double x0 = -2.27, y0 = 1.39, widens = 0.28;
            double R = 12 - widens * (floor + 12), cy = y0 + 8, cx = x0 + 12;
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, b.Cone(new Frame3d(new Vec3d(0, 0, -12), Vec3d.UnitX, Vec3d.UnitY), 12, 5, 25), new[] { Block(x0, cx, y0, cy, floor, floor + 18) });
            var rim = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(Math.Sqrt(m.X * m.X + m.Y * m.Y), R));
            var alongY = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(m.Y, cy));
            var alongX = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(m.X, cx));
            foreach (double r in new[] { 0.3, 0.5, 1.0 })
                Held(body, rim, alongX, R, widens, r, cx, y0, at => Math.Acos(Math.Min(1, cy / at)), p => new Vec3d(p.Y, p.X, p.Z - floor), $"a cone's pocket: the rim and the edge along the wall x, rounded {r}");
            Held(body, rim, alongY, R, widens, 0.4, cy, x0, at => Math.Acos(Math.Min(1, cx / at)), p => new Vec3d(p.X, p.Y, p.Z - floor), "a cone's pocket: the rim and the edge along the wall y, rounded 0.4");
        }
        // Other frustums, the notch by its angle.
        foreach (var (rBottom, rTop, notch, r, made) in new[]
                 {
                     (11.0, 8.5, 41, 0.4, true), (11.0, 8.5, 90, 0.8, true), (12.0, 5.0, 26, 0.4, true), (12.0, 5.0, 104, 0.8, true), (16.0, 1.0, 60, 0.8, true),
                     (12.0, 5.0, 26, 0.8, false),
                 })
        {
            double widens = (rBottom - rTop) / 25, R = rBottom - widens * (floor + 12);
            double c = Math.Round(R * Math.Cos(notch * Math.PI / 180), 2), wide = c < 1 ? 4 : 8;
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, b.Cone(new Frame3d(new Vec3d(0, 0, -12), Vec3d.UnitX, Vec3d.UnitY), rBottom, rTop, 25), new[] { Block(-30, 2, c - wide, c, floor, floor + 40) });
            var rim = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(Math.Sqrt(m.X * m.X + m.Y * m.Y), R));
            var foot = BlendCases.Pick(body, m => Near(m.Z, floor) && Near(m.Y, c));
            string what = $"a pocket in a cone that widens {widens:0.00}, the notch {notch} degrees, rounded {r}";
            if (made) Held(body, rim, foot, R, widens, r, c, -2, at => Math.Asin((c - wide) / at), p => new Vec3d(-p.X, p.Y, p.Z - floor), what);
            else Assert.Throws<KernelException>(() => b.Fillet(body, rim.Concat(foot).ToList(), r), what + ": no room under the floor");
        }
    }

    /// <summary>
    /// The two rounds of the blend survey's list that this made: 15.3 (post less block: the rim of the pocket's
    /// floor on the post's side, the edge along one wall, and the edge along the far wall, which stands alone)
    /// and 41.2 (frustum less block: all five edges of the pocket's floor). The bodies and the picks are the
    /// list's own; what each should add is put together from the body's own measures with
    /// <see cref="OnARoundSide"/>: what the rim's round takes off, what each inside round that meets it adds,
    /// a plain corner piece along each inside edge that does not, less what two inside rounds have in common
    /// where they cross. (OpenCascade makes both, with a corner of its own fitting: it adds 2.5454 and 3.9228.)
    ///
    /// Since v145 41.2 at the small radii too (0.3 to 0.5 were refused: "an edge that the round does not end
    /// on"; made the third way, see BrepKernel.OnARoundSide), here at 0.4. From 1.0 up it is still refused: the
    /// foot does not come out, and the third way needs four and a quarter radii of the body under the floor,
    /// where this frustum has 3.31 mm.
    /// </summary>
    [Test]
    public static void TheListsTwoCornersOnARoundSide()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        var bodies = BlendSurveyTests.Bodies();
        Assert.Throws<KernelException>(() => { var frustum = (BrepShape)bodies[41].Make(); b.Fillet(frustum, BlendSurveyTests.Picks(frustum, 1041)[2].Edges, 1.0); }, "41.2 at radius 1.0: no room under the floor");
        foreach (var (number, pick, widens, top, r, made0) in new[] { (15, 3, 0.0, 10.0, 0.8, 7732.651222), (41, 2, 0.28, 12.0, 0.8, 4890.663897), (41, 2, 0.28, 12.0, 0.4, double.NaN) })
        {
            var body = (BrepShape)bodies[number].Make();
            var edges = body.Edges();
            var picked = BlendSurveyTests.Picks(body, 1000 + number)[pick].Edges;
            var rim = picked.Select(i => edges[i]).Single(e => e.Curve is Ellipse3);
            var lines = picked.Select(i => edges[i]).Where(e => e.Curve is Line3).ToList();
            double floor = rim.V0.P.Z;
            // (The side's radius at the floor's level: the post's own, or the frustum's, 12 at z = -12 and less by 0.28 for every unit up.)
            double R = top - widens * (number == 41 ? floor + 12 : 0), expected = 0, off = 0;
            bool At(Vec3d p, Vec3d q) => Vec3d.Distance(p, q) < 1e-6;
            foreach (var line in lines)
            {
                var end = new[] { rim.V0.P, rim.V1.P }.Where(p => At(p, line.V0.P) || At(p, line.V1.P)).ToList();
                if (end.Count == 0) { expected += (1 - Math.PI / 4) * r * r * Vec3d.Distance(line.V0.P, line.V1.P); continue; }
                Vec3d corner = end[0], far = At(corner, line.V0.P) ? line.V1.P : line.V0.P, other = At(corner, rim.V0.P) ? rim.V1.P : rim.V0.P;
                // (A wall y = c, or a wall x = c with x and y changed over; the rim's other end on the other kind.)
                bool alongX = Math.Abs(far.Y - corner.Y) < 1e-9;
                var (takes, adds) = alongX ? OnARoundSide(R, widens, r, corner.Y, far.X, at => Math.Acos(Math.Min(1, other.X / at))) : OnARoundSide(R, widens, r, corner.X, far.Y, at => Math.Acos(Math.Min(1, other.Y / at)));
                expected += adds; off = takes;
            }
            for (int i = 0; i < lines.Count; i++)
                for (int j = i + 1; j < lines.Count; j++)
                    if (new[] { lines[i].V0.P, lines[i].V1.P }.Any(p => At(p, lines[j].V0.P) || At(p, lines[j].V1.P))) expected -= (5.0 / 3 - Math.PI / 2) * r * r * r;
            string what = $"{number}.{pick} of the list, radius {r}";
            var made = b.Fillet(body, picked, r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            Assert.Near(expected - off, Volume(made) - Volume(body), 1.5e-4 * r * r * r, $"{what}: what the rounds add");
            if (!double.IsNaN(made0)) Assert.Near(made0, Volume(made), 1e-5, $"{what}: as it was made in v140");
        }
    }
    /// <summary>
    /// The corner on a round side where the pocket's wall is round too (v152; the list's 43.2: a frustum with a round
    /// hole bored up along its axis, off centre, to a flat ceiling, the hole breaking out through the cone; the
    /// ceiling's rim on the cone picked with its edge round the hole). Declined until v152 ("a round that does not
    /// run out cleanly through the face at the end of the edge"): the wall had to be flat, and 43.2's cone leans in
    /// under the ceiling besides (the lip is 74 degrees), which was never let in. The rule is v140's unchanged: the
    /// rim's round whole, the inside round following its arc, cut off level with the cone.
    ///
    /// Held against <see cref="OnARoundSideWithARoundWall"/> (nothing of the kernel in it), run here at fineness
    /// 48, where it is within 0.00012 mm3 of itself at 96; at 96 the kernel's bodies are within 0.000014 mm3 of it
    /// on all twenty bodies of the panel it was held on (43.2's frustum, a post and a cone leaning out, with holes
    /// of 4.5 and 6 at several places, radii 0.3 to 0.8). What the rim's round takes off the sum has outright, and
    /// the kernel's agrees to six places. Three of them here: 43.2 itself at 0.8, a post with the notch at 54
    /// degrees and a cone leaning out with the notch at 100, the ends of what is let go. (OpenCascade makes 43.2
    /// with a corner of its own fitting: it takes off 0.544567 where the rule takes 0.716825.)
    ///
    /// Not held, and so refused by the kernel: a radius over 0.18 of the hole's (the sum cannot do a floor that
    /// narrow for the ball), here 1.2 in a hole of 4.5.
    /// </summary>
    [Test]
    public static void ARoundWallOnARoundSide()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        var upright = new Frame3d(new Vec3d(0, 0, -12), new Vec3d(1, 0, 0), new Vec3d(0, 1, 0));
        // A frustum or post 24 high from z = -12 with a round hole at x = d bored up from below to a ceiling.
        (BrepShape Body, List<int> Edges) Holed(double below, double above, double d, double rho, double ceiling)
        {
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, b.Cone(upright, below, above, 24), new[] { b.Cylinder(new Frame3d(new Vec3d(d, 0, -13), new Vec3d(1, 0, 0), new Vec3d(0, 1, 0)), rho, 13 + ceiling) });
            var all = body.Edges();
            var face = body.Faces.Single(f => f.Surface is PlaneSurface && Math.Abs(f.Loops.First().Coedges.First().Start.P.Z - ceiling) < 1e-9);
            return (body, face.Loops.SelectMany(l => l.Coedges).Select(c => all.FindIndex(e => ReferenceEquals(e, c.Edge))).Distinct().ToList());
        }
        var list = BlendSurveyTests.Case(43, 2);
        var cases = new (string What, BrepShape Body, IReadOnlyList<int> Edges, double R, double Widens, double D, double Rho, double Radius, double Made)[]
        {
            // (43.2: the hole's axis 6.605676 from the frustum's; the ceiling at z = 9.270764, where the cone's radius is 12 - 0.28 x 21.270764.)
            ("43.2 of the list, radius 0.8", list.Body, list.Edges, 12 - 0.28 * 21.270764, -0.28, 6.605676, 4.5, 0.8, 4978.190381),
            ("a post of 8 with a hole of 4.5 at 6.5, radius 0.5", Holed(8, 8, 6.5, 4.5, 6).Body, Holed(8, 8, 6.5, 4.5, 6).Edges, 8, 0, 6.5, 4.5, 0.5, double.NaN),
            ("a cone widening upwards with a hole of 6 at 13, radius 0.5", Holed(6, 12, 13, 6, 6).Body, Holed(6, 12, 13, 6, 6).Edges, 6 + 0.25 * 18, 0.25, 13, 6, 0.5, double.NaN),
        };
        foreach (var (what, body, edges, R, widens, d, rho, r, made0) in cases)
        {
            var made = b.Fillet(body, edges, r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            var (off, on, _, _) = OnARoundSideWithARoundWall(R, widens, r, d, rho, 48);
            Assert.Near(on - off, Volume(made) - Volume(body), 1.5e-4 * r * r * r, $"{what}: what the rounds add");
            if (!double.IsNaN(made0)) Assert.Near(made0, Volume(made), 1e-5, $"{what}: as it was made in v152");
            // (The rim's round by itself: what the sum has outright.)
            var all = body.Edges();
            var rim = edges.Where(i => Blend.Corner(all[i], Rolling.Between(body, all[i])).Convex).ToList();
            Assert.Near(-off, Volume(b.Fillet(body, rim, r)) - Volume(body), 2e-6, $"{what}: what the rim's round takes off");
        }
        var wide = Holed(8, 8, 8.56, 4.5, 6);
        Assert.Throws<KernelException>(() => b.Fillet(wide.Body, wide.Edges, 1.2), "a radius over 0.18 of the hole's: not held against the sum");
    }

    /// <summary>
    /// The mixed corner on a round side turned over, by the rule alone (nothing of the kernel in it). A cone about
    /// the z axis, of radius <paramref name="a"/> - <paramref name="k"/> z; a pocket in it with a wall y =
    /// <paramref name="c"/> (the body behind it, the pocket in front) and a ceiling z = <paramref name="top"/> (the
    /// body above it). The outside edge is where the wall meets the cone, a slanting curve that ends at the ceiling
    /// and, below, at a far wall x = <paramref name="x8"/>; the inside edge is where the wall meets the ceiling,
    /// from x = <paramref name="x7"/> to the cone.
    ///
    /// What is right (see the top of this file and BrepKernel.OnARoundSide): the outside round is whole and ends on
    /// the ceiling; the inside round follows the wall, then the arc the outside round left on the ceiling, and is
    /// cut off level with the cone's own surface. Said with balls of the radius <paramref name="r"/>:
    ///  - Off: every point of the wedge "inside the cone and behind the wall" that no ball lying in that wedge
    ///    reaches is taken off, below the ceiling and short of the far wall.
    ///  - On: every point under the ceiling and inside the cone that is not of the wedge so rounded, and that no
    ///    ball reaches which lies under the ceiling and clear of that rounded wedge, is added. (A ball may roll on
    ///    beyond the cone; what it leaves there is outside the cone and not counted: "cut off level with the side".)
    /// A ball lies in the wedge when its middle is in the wedge shrunk by r: behind the flat y = c - r and inside
    /// the cone of radius (a - r / cos) - k z. So a point is reached when it is within r of that shrunk wedge, and
    /// a ball is clear of the rounded wedge when its middle is 2 r or more from it.
    ///
    /// Both are summed along rays: Off along y, each ray's stretch found by halving; On along z, each ray's
    /// stretches found by stepping and then halving, in two lots either side of the wall's flat (the height filled
    /// jumps across it). The straight part of the inside round, well clear of the corner, is (1 - pi/4) r squared a
    /// unit of length. With the fineness 160 the sums are within about 0.00015 r cubed of where finer grids settle
    /// (at r = 0.8: Off 1.540797 for 1.540795, On 1.168725 for 1.16879).
    ///
    /// Since v145 also for the corner's siblings. With <paramref name="floor"/> the outside edge comes down to a
    /// floor z = floor before any far wall (x8 is then only where the rays are counted from, anywhere beyond the
    /// edge), and the outside round runs out through that floor. With k = 0 the side is a post's (what is taken
    /// off is then known outright, an area times the height). With k below 0 the cone widens upwards: that is the
    /// corner at a pocket's floor seen upside down (z for -z: the floor becomes the ceiling, top = -floor, and
    /// the ceiling the floor). For k not above 0 the piece of the track round the outside round's end is set out
    /// another way than for k above 0; run on 41.3 (k above 0) the two give the same figures to six places.
    /// </summary>
    internal static (double Off, double On) OnARoundSideTurnedOver(double a, double k, double c, double top, double x7, double x8, double r, int fineness = 160, double? floor = null)
    {
        double cos = 1 / Math.Sqrt(1 + k * k), sin = k * cos;
        double aIn = a - r / cos, yIn = c - r;
        double RhoIn(double z) => aIn - k * z;
        // The curve the shrunk wedge's two sides meet in, by its height.
        (double X, double Y, double Z) Spine(double z) => (Math.Sqrt(Math.Max(0, RhoIn(z) * RhoIn(z) - yIn * yIn)), yIn, z);
        // (The cone's point is above where it narrows upwards and below where it widens: the curve stops there.)
        double spineTop = k > 0 ? (aIn - Math.Abs(yIn)) / k : double.MaxValue, spineLow = k < 0 ? (aIn - Math.Abs(yIn)) / k : double.MinValue;
        // The nearest point of the shrunk wedge to a point, and how far it is.
        (double D, double X, double Y, double Z) Near(double x, double y, double z)
        {
            double rho = Math.Sqrt(x * x + y * y);
            bool inCone = rho <= RhoIn(z), behind = y <= yIn;
            if (inCone && behind) return (0, x, y, z);
            // Straight back onto the flat, if that is inside the cone; square onto the cone, if that is behind the
            // flat; else on the curve the two meet in (the nearest of its points, by its height).
            if (!behind && Math.Sqrt(x * x + yIn * yIn) <= RhoIn(z)) return (y - yIn, x, yIn, z);
            if (!inCone)
            {
                double d = (rho + k * z - aIn) * cos, fr = rho - d * cos, fz = z - d * sin;
                if (y * fr / rho <= yIn && fr >= 0) return (d, x * fr / rho, y * fr / rho, fz);
            }
            double Square(double zs) { var s = Spine(zs); return (x - s.X) * (x - s.X) + (y - s.Y) * (y - s.Y) + (z - s.Z) * (z - s.Z); }
            const double golden = 0.6180339887498949;
            double lo = Math.Max(z - 4 * r - 1, spineLow), hi = Math.Min(z + 4 * r + 1, spineTop);
            double p1 = hi - golden * (hi - lo), p2 = lo + golden * (hi - lo), f1 = Square(p1), f2 = Square(p2);
            for (int i = 0; i < 80; i++)
            {
                if (f1 < f2) { hi = p2; p2 = p1; f2 = f1; p1 = hi - golden * (hi - lo); f1 = Square(p1); }
                else { lo = p1; p1 = p2; f1 = f2; p2 = lo + golden * (hi - lo); f2 = Square(p2); }
            }
            var best = Spine(0.5 * (lo + hi));
            return (Math.Sqrt(Square(0.5 * (lo + hi))), best.X, best.Y, best.Z);
        }

        // ---- Off. Rays along y at each x and z near the edge: the stretch next to the wall or the cone, whichever
        // the ray comes to first, that no ball reaches.
        double off = 0;
        if (k == 0)
        {
            // On a post every height is the same, and the sum below would set every height's rays out alike from
            // the edge (see there: out by a thousandth). But here the area is known outright: between the wall's
            // line, the post's circle and the ball that touches both, from the height of the place where the ball
            // touches the circle up to the wall's line.
            double cy = c - r, cx = Math.Sqrt((a - r) * (a - r) - cy * cy), touch = cy * a / (a - r);
            double Under(double radius, double y) => 0.5 * (y * Math.Sqrt(Math.Max(0, radius * radius - y * y)) + radius * radius * Math.Asin(Math.Clamp(y / radius, -1, 1)));
            off = (Under(a, c) - Under(a, touch) - cx * (c - touch) - (Under(r, r) - Under(r, touch - cy))) * (top - (floor ?? throw new ArgumentException("a post's edge ends at a floor")));
        }
        else
        {
            // (Down to where the far wall has cut the whole of the round away: the edge meets that wall at a
            // slant, and the round is still there 3 r and more below where the edge itself ends.)
            // (Or down to the floor, where the edge comes to one before any far wall: the round runs out through it.)
            double z0 = floor ?? (a - Math.Sqrt(x8 * x8 + c * c)) / k - 3.6 * r;
            int nz = (int)Math.Ceiling((top - z0) / r * fineness / 4);
            double dz = (top - z0) / nz, dx = r * 4 / fineness;
            var rows = new double[nz];
            System.Threading.Tasks.Parallel.For(0, nz, j =>
            {
                double z = z0 + (j + 0.5) * dz, rad = a - k * z, part = 0;
                if (rad <= Math.Abs(c)) return;
                double edge = Math.Sqrt(rad * rad - c * c);
                double Stretch(double x)
                {
                    if (x >= rad) return 0;
                    double chord = Math.Sqrt(rad * rad - x * x), yMax = Math.Min(c, chord);
                    if (Near(x, yMax, z).D <= r) return 0;
                    // (Back from the wall or the cone until a ball reaches; never further than the chord goes.)
                    double lo = yMax, hi = yMax; bool found = false;
                    for (int back = 1; back <= 120 && !found; back++)
                    {
                        double y = yMax - 0.025 * r * back;
                        if (y <= -chord) break;
                        if (Near(x, y, z).D <= r) { lo = y; found = true; } else hi = y;
                    }
                    if (!found) return 0;
                    for (int it = 0; it < 50; it++) { double mid = 0.5 * (lo + hi); if (Near(x, mid, z).D > r) hi = mid; else lo = mid; }
                    return yMax - 0.5 * (lo + hi);
                }
                // (One grid of rays for every height, counted from the far wall: with each height's rays set out
                // from its own point of the edge instead, every row errs the same way and the sum is out by a
                // thousandth. Rays well clear of the edge are passed over unasked.)
                for (double x = x8 - 0.5 * dx; x > edge - 2.5 * r && x > 0; x -= dx)
                    if (x < edge + 0.6 * r) part += Stretch(x) * dx;
                rows[j] = part;
            });
            off = rows.Sum() * dz;
        }

        // ---- On. Where the middle of a ball can be that touches the ceiling and the rounded wedge: at the height
        // top - r, and 2 r from the shrunk wedge. A line along the wall, a piece round the outside round's end, a
        // circle round the cone.
        double level = top - r;
        var track = new List<(double X, double Y)>();
        {
            double xa = Spine(level).X;
            for (int i = 0; i <= 2000; i++) track.Add((xa - 6 * r + 6 * r * i / 2000.0, c + r));
            // Round the end: from each point of the curve, 2 r out between the flat's own way out and the cone's.
            const int n = 20000;
            for (int i = 1; i <= n && k > 0; i++)
            {
                double zs = level - 2 * r * sin * i / n;
                var s = Spine(zs);
                double phi = Math.Atan2(s.Y, s.X), want = (level - zs) / (2 * r), lo = 0, hi = 1, ux = 0, uy = 1, uz = 0, len = 1;
                for (int it = 0; it < 60; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    ux = mid * cos * Math.Cos(phi); uy = (1 - mid) + mid * cos * Math.Sin(phi); uz = mid * sin; len = Math.Sqrt(ux * ux + uy * uy + uz * uz);
                    if (uz / len < want) lo = mid; else hi = mid;
                }
                track.Add((s.X + 2 * r * ux / len, s.Y + 2 * r * uy / len));
            }
            // (A side that does not narrow upwards: the same piece, set out by how far the way out has turned from
            // the flat's to the side's rather than by the height on the curve, which on a post does not change and
            // on a cone that widens upwards runs the other way. The height on the curve follows from the way out.)
            for (int i = 1; i <= n && k <= 0; i++)
            {
                double mid = (double)i / n, zs = level, ux = 0, uy = 1, len = 1;
                for (int it = 0; it < 40; it++)
                {
                    var at = Spine(zs);
                    double phi = Math.Atan2(at.Y, at.X), uz = mid * sin;
                    ux = mid * cos * Math.Cos(phi); uy = (1 - mid) + mid * cos * Math.Sin(phi); len = Math.Sqrt(ux * ux + uy * uy + uz * uz);
                    zs = level - 2 * r * uz / len;
                }
                var s = Spine(zs);
                track.Add((s.X + 2 * r * ux / len, s.Y + 2 * r * uy / len));
            }
            double rhoOut = aIn - k * level + 2 * r / cos, from = Math.Atan2(track[^1].Y, track[^1].X);
            for (int i = 1; i <= 2000; i++) { double phi = from - 3 * r / rhoOut * i / 2000; track.Add((rhoOut * Math.Cos(phi), rhoOut * Math.Sin(phi))); }
        }
        double ToTrack(double x, double y)
        {
            double best = double.MaxValue; int at = 0;
            for (int i = 0; i < track.Count; i++) { double d = (track[i].X - x) * (track[i].X - x) + (track[i].Y - y) * (track[i].Y - y); if (d < best) { best = d; at = i; } }
            // (And the two pieces of line either side of the nearest point.)
            foreach (int i in new[] { at - 1, at })
            {
                if (i < 0 || i + 1 >= track.Count) continue;
                double ax = track[i].X, ay = track[i].Y, bx = track[i + 1].X - ax, by = track[i + 1].Y - ay;
                double t = Math.Clamp(((x - ax) * bx + (y - ay) * by) / (bx * bx + by * by), 0, 1);
                best = Math.Min(best, (ax + t * bx - x) * (ax + t * bx - x) + (ay + t * by - y) * (ay + t * by - y));
            }
            return Math.Sqrt(best);
        }
        // Whether a point under the ceiling is one the inside round fills.
        bool Filled(double x, double y, double z, double toTrack, double nearAtLevel)
        {
            var n = Near(x, y, z);
            if (n.D <= r) return false;                                   // of the rounded wedge itself
            if (z <= level) { if (n.D >= 2 * r) return false; }           // a ball's middle may be right here
            else if (nearAtLevel >= 2 * r) return false;                  // or straight below, touching the ceiling
            // Or straight out from the wedge until it is 2 r from the shrunk one, if that is not too high.
            if (n.D < 2 * r && n.Z + 2 * r * (z - n.Z) / n.D <= level) return false;
            // Or on the track.
            return toTrack * toTrack + (z - level) * (z - level) > r * r;
        }
        double xFrom = Spine(level).X - 1.25 * r, xTo = Math.Max(a - k * (top - 2.2 * r), a - k * top) + 0.05 * r, zLow = top - 2.2 * r, on = 0;
        int nx = (int)Math.Ceiling((xTo - xFrom) / r * fineness * 0.73), ny = fineness, samples = Math.Max(200, fineness);
        double step = (xTo - xFrom) / nx;
        foreach (var (y0, y1) in new[] { (c - 1.5 * r, c), (c, c + r) })
        {
            double dy = (y1 - y0) / ny;
            var rows = new double[nx];
            System.Threading.Tasks.Parallel.For(0, nx, i =>
            {
                double x = xFrom + (i + 0.5) * step, part = 0;
                for (int j = 0; j < ny; j++)
                {
                    double y = y0 + (j + 0.5) * dy, rho = Math.Sqrt(x * x + y * y);
                    // (Inside the cone: below the height at which the cone has this radius; above it, where the
                    // cone widens upwards; all the way, inside a post.)
                    double zTop = k > 0 ? Math.Min(top, (a - rho) / k) : top, zBase = k < 0 ? Math.Max(zLow, (a - rho) / k) : zLow;
                    if (zTop <= zBase || (k == 0 && rho >= a)) continue;
                    double toTrack = ToTrack(x, y), nearAtLevel = Near(x, y, level).D;
                    bool F(double z) => Filled(x, y, z, toTrack, nearAtLevel);
                    double dzs = (zTop - zBase) / samples, prev = zBase; bool was = F(prev);
                    for (int s = 1; s <= samples; s++)
                    {
                        double z = s == samples ? zTop - 1e-13 : zBase + s * dzs; bool now = F(z);
                        if (now == was) continue;
                        double lo = prev, hi = z;
                        for (int it = 0; it < 45; it++) { double mid = 0.5 * (lo + hi); if (F(mid) == was) lo = mid; else hi = mid; }
                        double edge = 0.5 * (lo + hi);
                        if (was) part += edge - prev;
                        prev = edge; was = now;
                    }
                    if (was) part += zTop - prev;
                }
                rows[i] = part;
            });
            on += rows.Sum() * step * dy;
        }
        return (off, on + (1 - Math.PI / 4) * r * r * (xFrom - x7));
    }

    /// <summary>
    /// The list's third corner on a round side, turned over (41.3: a frustum with a box-shaped pocket cut in from
    /// its side; the edge where a wall of the pocket meets the cone, the edge where that wall meets the pocket's
    /// ceiling, and, by itself, the rim of the pocket's floor on the cone). In 15.3 and 41.2 the face the two rounds
    /// share is square to the cone's axis; here it is along it, and the outside round is no ring. Until v144 it
    /// was refused in the old words (see BrepKernel.OnARoundSide for what stood in the way).
    ///
    /// Held against the rule's own sums (<see cref="OnARoundSideTurnedOver"/>; the floor's rim by
    /// <see cref="OnARoundSide"/>, as in 41.2), with the survey's own check of the new faces. In v144 it was made
    /// at three radii of ten from 0.3 to 1.2 (0.8, 1.0, 1.2): the last cut, where the round only touches the cone,
    /// came out at some and not at others, and at 0.4 the body was made and then refused by the kernel itself,
    /// the last corner of the inside round not as close as the rest (see BrepKernel.RolledTrue). Since v145 the
    /// cut is found another way where the first is refused, and a body found out by the measuring is made once
    /// more with the arcs at the rounds' ends kept apart: it is made at eight of the ten (0.4 and 0.6 held here).
    /// At 0.7 and 0.9 it is still refused, in the second go; that is held here too, so that a change is seen.
    /// </summary>
    [Test]
    public static void TheListsCornerOnARoundSideTurnedOver()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        var body = (BrepShape)BlendSurveyTests.Bodies()[41].Make();
        var edges = body.Edges();
        var picked = BlendSurveyTests.Picks(body, 1041)[3].Edges;
        var rim = picked.Select(i => edges[i]).Single(e => e.Curve is Ellipse3);
        var line = picked.Select(i => edges[i]).Single(e => e.Curve is Line3);
        var slant = picked.Select(i => edges[i]).Single(e => e.Curve is BSpline3);
        var pair = new[] { edges.IndexOf(slant), edges.IndexOf(line) };
        // (The frustum: radius 12 at z = -12, less by 0.28 for every unit up, so 8.64 - 0.28 z.)
        const double a = 8.64, k = 0.28;
        double c = line.V0.P.Y, top = line.V0.P.Z, x7 = Math.Min(line.V0.P.X, line.V1.P.X), x8 = Math.Max(slant.V0.P.X, slant.V1.P.X);
        // (The floor's rim, a round of its own: between the far wall x = x8 and the wall its other end is on.)
        double floor = rim.V0.P.Z, R = a - k * floor;
        Vec3d atFar = Math.Abs(rim.V0.P.X - x8) < 1e-6 ? rim.V0.P : rim.V1.P, other = Math.Abs(rim.V0.P.X - x8) < 1e-6 ? rim.V1.P : rim.V0.P;
        foreach (var (pick, r, made0) in new[] { (picked.ToArray(), 0.8, 4885.779182), (pair, 1.2, 4885.437457), (pair, 0.4, double.NaN), (pair, 0.6, double.NaN) })
        {
            string what = $"41.3 of the list, {pick.Length} edges, radius {r}";
            var (off, on) = OnARoundSideTurnedOver(a, k, c, top, x7, x8, r);
            double expected = on - off;
            if (pick.Length == 3) expected -= OnARoundSide(R, k, r, atFar.X, c, at => Math.Acos(Math.Min(1, other.Y / at))).Off;
            var made = b.Fillet(body, pick, r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            // (The sums are numeric: good to about 0.00015 r cubed at this fineness, see OnARoundSideTurnedOver.)
            Assert.Near(expected, Volume(made) - Volume(body), 3e-4 * r * r * r, $"{what}: what the rounds take off and add");
            if (!double.IsNaN(made0)) Assert.Near(made0, Volume(made), 1e-5, $"{what}: as it was made in v144");
        }
        // Not made: said so.
        Assert.Throws<KernelException>(() => b.Fillet(body, pair, 0.7), "radius 0.7: the inside round does not run out");
        Assert.Throws<KernelException>(() => b.Fillet(body, pair, 0.9), "radius 0.9: a corner the round would have to turn");
    }

    /// <summary>
    /// The turned corner's siblings (v145): on a post, on a frustum whose slanting edge comes down to the pocket's
    /// floor instead of to a far wall, and at the floor of each instead of at the ceiling. The pocket is cut in
    /// from the side and open to it: a wall y = c with the body behind it, a floor and a ceiling. Picked: the edge
    /// where that wall meets the side, with the edge where the wall meets the ceiling (or the floor).
    ///
    /// v144 made six of these eight with nothing to hold them against. Held here against the rule's own sums
    /// (<see cref="OnARoundSideTurnedOver"/>: with a floor, with k = 0 for the post, and upside down for the
    /// corner at the floor), with the survey's own check of the new faces.
    /// </summary>
    [Test]
    public static void TheTurnedCornerOnAPostAndAtAFloor()
    {
        var b = K.Brep;
        double Volume(Shape x) => b.MassProperties(x).Volume;
        foreach (var (cone, atFloor, r) in new[] { (false, false, 0.8), (false, true, 0.4), (true, false, 0.4), (true, false, 0.8), (true, true, 0.4), (true, true, 0.8) })
        {
            double c = cone ? 1.39 : 2, floor = cone ? -8.69 : -3.84, top = cone ? 9.31 : 10, a = cone ? 8.64 : 10, k = cone ? 0.28 : 0;
            var round = cone ? b.Cone(new Frame3d(new Vec3d(0, 0, -12), Vec3d.UnitX, Vec3d.UnitY), 12, 5, 25) : b.Cylinder(new Frame3d(new Vec3d(0, 0, -15), Vec3d.UnitX, Vec3d.UnitY), 10, 30);
            var body = (BrepShape)b.Boolean(BooleanOp.Subtract, round, new[] { Block(-2.27, 20, c, 20, floor, top) });
            var edges = body.Edges();
            // The edge where the wall y = c meets the side: both ends on that wall, one on the floor and one on the ceiling.
            var upright = Enumerable.Range(0, edges.Count).Where(i => edges[i].Curve != null && !edges[i].IsDegenerate && Near(edges[i].V0.P.Y, c) && Near(edges[i].V1.P.Y, c) && edges[i].V0.P.X > 5
                && Near(Math.Min(edges[i].V0.P.Z, edges[i].V1.P.Z), floor) && Near(Math.Max(edges[i].V0.P.Z, edges[i].V1.P.Z), top)).ToList();
            var flat = BlendCases.Pick(body, m => Near(m.Z, atFloor ? floor : top) && Near(m.Y, c));
            Assert.Equal(1, upright.Count); Assert.Equal(1, flat.Count);
            string what = $"a {(cone ? "cone" : "post")}'s pocket, the corner turned over at its {(atFloor ? "floor" : "ceiling")}, rounded {r}";
            // (Anywhere beyond the edge, for the rays to be counted from.)
            double beyond = Math.Sqrt(Math.Pow(a - k * floor, 2) - c * c) + r;
            var (off, on) = atFloor ? OnARoundSideTurnedOver(a, -k, c, -floor, -2.27, beyond, r, 160, -top) : OnARoundSideTurnedOver(a, k, c, top, -2.27, beyond, r, 160, floor);
            var made = b.Fillet(body, upright.Concat(flat).ToList(), r);
            K.Check(made, what);
            Assert.True(BlendSurveyTests.Fault(body, made, r, true) == null, $"{what}: {BlendSurveyTests.Fault(body, made, r, true)}");
            Assert.Near(on - off, Volume(made) - Volume(body), 3e-4 * r * r * r, $"{what}: what the rounds take off and add");
        }
    }
}
