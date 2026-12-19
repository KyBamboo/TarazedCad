using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Kernel.Brep.Tests;

/// <summary>
/// A chamfer of edges that fall into groups with no corner in common, where the exact way stops at one group
/// (an arc that ends on a wall) and the rolled way, which makes that group by itself, was not tried because
/// two edges of another group share a corner. Since v156 the groups are made one after another
/// (BrepKernel.GroupByGroup), and only where what they take off together is what each takes off alone, added up.
/// The bodies and picks are the blend survey's own. Each body made is held against the chamfers' flats summed
/// from the bodies' own dimensions, with no kernel in the sum.
/// </summary>
public static class ApartTests
{
    /// <summary>The area under max(0, d - min(a, t)) for t from 0 to v: what a chamfer of d takes over a strip, a being how far the other edge's chamfer line is.</summary>
    private static double Under(double d, double a, double v)
    {
        if (v <= 0) return 0;
        if (a >= d) { double w = Math.Min(v, d); return d * w - w * w / 2; }
        double u = Math.Min(v, a), area = d * u - u * u / 2;
        return v > a ? area + (d - a) * (v - a) : area;
    }

    /// <summary>
    /// What a chamfer of d takes off the list's body 144 at its pick 3, summed without the kernel. The body: a
    /// block 40 by 30 by 20 with a hole of radius 6 through it at (3, 2), and a block 12 by 8 by 18 joined on with
    /// its middle at <paramref name="tool"/>, one corner of it standing in the hole. The pick: the two edges of
    /// the joined block's lower end that meet at that corner, and the hole's rim on the top face.
    /// </summary>
    private static double Rule144(Vec3d tool, double d, int steps = 400000)
    {
        const double cx = 3, cy = 2, radius = 6;
        double x0 = tool.X - 6, x1 = tool.X + 6, y0 = tool.Y - 4, y1 = tool.Y + 4;
        // The two edges of the joined block's lower end, inside the hole (beyond the hole's wall they are inside
        // the big block, where there is no edge). Seen from below: over each place of the end's face, the chamfers
        // take a height of d less the distance to the nearer of the two edges. Strips along x, each summed exactly.
        double lower = 0, from = Math.Max(x0, cx - radius), wide = (x1 - from) / steps;
        for (int i = 0; i < steps; i++)
        {
            double x = from + (i + 0.5) * wide, a = x1 - x, half = Math.Sqrt(Math.Max(0, radius * radius - (x - cx) * (x - cx)));
            double low = Math.Max(y0, cy - half), high = Math.Min(y1, cy + half);
            if (high > low) lower += Under(d, a, y1 - low) - Under(d, a, y1 - high);
        }
        lower *= wide;
        // The rim: a ring 6 to 6 + d round the hole on the top face, of height d at the hole falling to nothing
        // at 6 + d, less what lies under the joined block (which stands through the top face). Rays from the
        // hole's middle, each summed exactly: the height times the ring's width at r is (d + 6 - r) r.
        double Ring(double r) => (d + radius) * r * r / 2 - r * r * r / 3;
        double rim = 0, turn = 2 * Math.PI / steps;
        for (int i = 0; i < steps; i++)
        {
            double angle = (i + 0.5) * turn, c = Math.Cos(angle), s = Math.Sin(angle), a0 = radius, a1 = radius + d;
            // (The stretch of the ray inside the joined block's outline.)
            foreach (var (lo, hi, dir, at) in new[] { (x0, x1, c, cx), (y0, y1, s, cy) })
            {
                if (Math.Abs(dir) < 1e-300) { if (at < lo || at > hi) a1 = a0 - 1; continue; }
                double t0 = (lo - at) / dir, t1 = (hi - at) / dir;
                a0 = Math.Max(a0, Math.Min(t0, t1)); a1 = Math.Min(a1, Math.Max(t0, t1));
            }
            rim += Ring(radius + d) - Ring(radius) - (a1 > a0 ? Ring(a1) - Ring(a0) : 0);
        }
        rim *= turn;
        return lower + rim;
    }

    /// <summary>
    /// What a chamfer of d does to the list's body 42 at its pick 3, summed without the kernel: what it adds less
    /// what it takes. The body: a frustum (radius 12 at z = -12 to 5 at z = 13) with an upright cylinder of
    /// radius 4.5 and height 22 joined on, its middle at <paramref name="tool"/>: its top stands out of the
    /// frustum's side and its foot through the frustum's flat bottom. The pick: the part of the top's rim that is
    /// outside the frustum (taken off), and the circle where the cylinder leaves the bottom (an inside edge:
    /// filled in, a ring of d by d all the way round).
    /// </summary>
    private static double Rule42(Vec3d tool, double d, int steps = 3000)
    {
        const double radius = 4.5;
        double top = tool.Z + 11, taken = 0, turn = 2 * Math.PI / steps, wide = d / steps;
        for (int i = 0; i < steps; i++)
        {
            double angle = (i + 0.5) * turn, c = Math.Cos(angle), s = Math.Sin(angle);
            for (int j = 0; j < steps; j++)
            {
                // A place on the top, r from the cylinder's axis: the chamfer takes a height of d - (4.5 - r) below
                // it, as far down as the frustum's side lets it (inside the frustum nothing is taken).
                double r = radius - d + (j + 0.5) * wide, x = tool.X + r * c, y = tool.Y + r * s, height = d - (radius - r);
                double side = -12 + 25 * (12 - Math.Sqrt(x * x + y * y)) / 7;   // where the frustum's side is, at this distance from its axis
                taken += Math.Max(0, top - Math.Max(top - height, Math.Min(side, 13))) * r;
            }
        }
        taken *= turn * wide;
        double added = 2 * Math.PI * (d * d * radius / 2 + d * d * d / 6);
        return added - taken;
    }

    /// <summary>
    /// The list's 144.3 (the hole's rim and two edges of the part joined on: OpenCascade makes it, the Tarazed kernel
    /// declined it until v156), made at four sizes and held against the rule. And a body of the same make-up
    /// that the kernel made before v156, 42.3 at 0.3 and 0.5 (the cylinder's rim and the circle at its foot: at
    /// those sizes the exact way takes it), held the same way now that there is a sum for it.
    /// </summary>
    [Test]
    public static void ByTheRule()
    {
        var b = K.Brep;
        var block = b.Bounds(PairTests.Pair(1000, (11 * 6 + 0) * 4 + 2).Tool).Center;
        var (body, edges, name) = BlendSurveyTests.Case(144, 3);
        double before = b.MassProperties(body).Volume;
        foreach (double d in new[] { 0.3, 0.5, 0.8, 1.2 })
        {
            var made = (BrepShape)b.Chamfer(body, edges, d);
            Assert.True(b.IsValid(made, out string? problem), $"{name} by {d}: {problem}");
            Assert.True(BlendSurveyTests.Fault(body, made, d, false) == null, $"{name} by {d}: " + BlendSurveyTests.Fault(body, made, d, false));
            Assert.Near(Rule144(block, d), before - b.MassProperties(made).Volume, 2e-5, $"{name} by {d}: what the chamfers take, against the rule");
        }
        var cylinder = b.Bounds(PairTests.Pair(1000, (3 * 6 + 1) * 4 + 2).Tool).Center;
        (body, edges, name) = BlendSurveyTests.Case(42, 3);
        before = b.MassProperties(body).Volume;
        foreach (double d in new[] { 0.3, 0.5 })
        {
            var made = (BrepShape)b.Chamfer(body, edges, d);
            Assert.True(b.IsValid(made, out string? problem), $"{name} by {d}: {problem}");
            Assert.True(BlendSurveyTests.Fault(body, made, d, false) == null, $"{name} by {d}: " + BlendSurveyTests.Fault(body, made, d, false));
            Assert.Near(Rule42(cylinder, d), b.MassProperties(made).Volume - before, 2e-5, $"{name} by {d}: what the chamfers add less what they take, against the rule");
        }
    }

    /// <summary>
    /// What is not of the kind stays as it was. A group that cannot be made by itself: 42.3 by 0.8, where the
    /// cylinder stands only 0.73 through the frustum's bottom, is refused in the words it had. An edge too short
    /// for its chamfer is still told that it does not fit (144.3 by 1.6). And the two parts of 144.3 by 0.8,
    /// each made by itself, take off what the whole takes.
    /// </summary>
    [Test]
    public static void WhatIsNotOfTheKindIsLeftAsItWas()
    {
        var b = K.Brep;
        var (body, edges, _) = BlendSurveyTests.Case(42, 3);
        string said = Assert.Throws<KernelException>(() => b.Chamfer(body, edges, 0.8)).Message;
        Assert.True(said.Contains("cannot round or chamfer here yet: a round edge ends at a corner where it does not carry on smoothly as another"), "42.3 by 0.8: " + said);
        (body, edges, _) = BlendSurveyTests.Case(144, 3);
        said = Assert.Throws<KernelException>(() => b.Chamfer(body, edges, 1.6)).Message;
        Assert.True(said.StartsWith("The chamfer does not fit: the edge is shorter than what is taken off at its ends."), "144.3 by 1.6: " + said);
        // (The rim is the one round edge of the three picked; the other two are straight.)
        var all = body.Edges();
        var rim = edges.Where(i => all[i].Curve is not Line3).ToList(); var corner = edges.Where(i => all[i].Curve is Line3).ToList();
        Assert.True(rim.Count == 1 && corner.Count == 2, "144.3: one arc and two straight edges picked");
        double before = b.MassProperties(body).Volume;
        double whole = before - b.MassProperties(b.Chamfer(body, edges, 0.8)).Volume;
        double parts = before - b.MassProperties(b.Chamfer(body, rim, 0.8)).Volume + before - b.MassProperties(b.Chamfer(body, corner, 0.8)).Volume;
        Assert.Near(parts, whole, 1e-6, "144.3 by 0.8: the two groups alone, added up, against the whole");
    }
}
