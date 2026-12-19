using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Mesh;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Randomised (fixed-seed) booleans between boxes, cylinders and spheres: every result must be a valid closed solid and
/// the three operations must agree with inclusion-exclusion: V(A ∪ B) = V(A) + V(B) - V(A ∩ B), V(A - B) = V(A) - V(A ∩ B).
/// </summary>
public static class BooleanConsistencyTests
{
    static Shape RandomSolid(Random rng, int kind)
    {
        Vec3d R(double s) => new((rng.NextDouble() - 0.5) * s, (rng.NextDouble() - 0.5) * s, (rng.NextDouble() - 0.5) * s);
        var axis = R(2).Normalized();
        if (axis.IsZero()) axis = Vec3d.UnitZ;
        var frame = Frame3d.FromNormal(R(6), axis);
        return kind switch
        {
            0 => T.K.Box(frame, 3 + rng.NextDouble() * 5, 3 + rng.NextDouble() * 5, 3 + rng.NextDouble() * 5),
            1 => T.K.Cylinder(frame, 1 + rng.NextDouble() * 3, 3 + rng.NextDouble() * 6),
            _ => T.K.Sphere(R(4), 1.5 + rng.NextDouble() * 3),
        };
    }

    [Test]
    public static void RandomBooleansAreConsistent()
    {
        var rng = new Random(20261028);
        int checkedCases = 0;
        for (int i = 0; i < 40; i++)
        {
            var a = RandomSolid(rng, i % 3);
            var b = RandomSolid(rng, (i / 3) % 3);
            double va = T.Vol(a), vb = T.Vol(b);
            Shape u, d, n;
            try
            {
                n = T.K.Boolean(BooleanOp.Intersect, a, new[] { b });
            }
            catch (KernelException e) when (e.Message.Contains("do not intersect")) { continue; }
            u = T.K.Boolean(BooleanOp.Union, a, new[] { b });
            d = T.K.Boolean(BooleanOp.Subtract, a, new[] { b });
            T.Valid(u, $"case {i} union"); T.Valid(d, $"case {i} subtract"); T.Valid(n, $"case {i} intersect");
            double vu = T.Vol(u), vd = T.Vol(d), vn = T.Vol(n);
            double tol = 1e-6 * (va + vb);
            Assert.True(Math.Abs(vu - (va + vb - vn)) <= tol, $"case {i}: union {vu} vs {va} + {vb} - {vn}");
            Assert.True(Math.Abs(vd - (va - vn)) <= tol, $"case {i}: subtract {vd} vs {va} - {vn}");
            Assert.True(vn >= -tol && vn <= Math.Min(va, vb) + tol, $"case {i}: intersect {vn}");
            checkedCases++;
        }
        Assert.True(checkedCases >= 20, $"only {checkedCases} intersecting cases");
    }

    [Test]
    public static void CorefinementAgreesWithBsp()
    {
        var bspOnly = new MeshKernel { UseCorefinement = false };
        var rng = new Random(7);
        int compared = 0;
        for (int i = 0; i < 24; i++)
        {
            var a = RandomSolid(rng, i % 3);
            var b = RandomSolid(rng, (i + 1) % 3);
            foreach (var op in new[] { BooleanOp.Union, BooleanOp.Subtract, BooleanOp.Intersect })
            {
                Shape r1, r2;
                try { r1 = T.K.Boolean(op, a, new[] { b }); } catch (KernelException) { continue; }
                try
                {
                    var a2 = bspOnly.Deserialize(T.K.Serialize(a)); var b2 = bspOnly.Deserialize(T.K.Serialize(b));
                    r2 = bspOnly.Boolean(op, a2, new[] { b2 });
                }
                catch (KernelException) { continue; } // the old algorithm failing is not a regression
                double v1 = T.Vol(r1), v2 = bspOnly.MassProperties(r2).Volume;
                Assert.True(Math.Abs(v1 - v2) <= 1e-6 * Math.Max(1, Math.Abs(v2)), $"case {i} {op}: corefinement {v1} vs BSP {v2}");
                compared++;
            }
        }
        Assert.True(compared >= 20, $"only {compared} comparisons");
    }

    [Test]
    public static void CoplanarGridBooleansAreConsistent()
    {
        // axis-aligned boxes on an integer grid: shared and partly overlapping coplanar faces everywhere
        var rng = new Random(42);
        Shape Box() => T.K.Box(new Frame3d(new Vec3d(rng.Next(0, 4), rng.Next(0, 4), rng.Next(0, 3)), Vec3d.UnitX, Vec3d.UnitY),
                               rng.Next(1, 5), rng.Next(1, 5), rng.Next(1, 4));
        int checkedCases = 0;
        for (int i = 0; i < 80; i++)
        {
            var a = Box(); var b = Box();
            double va = T.Vol(a), vb = T.Vol(b);
            Shape n;
            try { n = T.K.Boolean(BooleanOp.Intersect, a, new[] { b }); }
            catch (KernelException e) when (e.Message.Contains("do not intersect") || e.Message.Contains("empty")) { continue; }
            var u = T.K.Boolean(BooleanOp.Union, a, new[] { b });
            Shape d;
            try { d = T.K.Boolean(BooleanOp.Subtract, a, new[] { b }); }
            catch (KernelException e) when (e.Message.Contains("nothing would remain") || e.Message.Contains("empty")) { d = null!; }
            T.Valid(u, $"case {i} union"); T.Valid(n, $"case {i} intersect");
            double vn = T.Vol(n);
            Assert.Near(va + vb - vn, T.Vol(u), 1e-6, $"case {i} union");
            if (d != null) { T.Valid(d, $"case {i} subtract"); Assert.Near(va - vn, T.Vol(d), 1e-6, $"case {i} subtract"); }
            checkedCases++;
        }
        Assert.True(checkedCases >= 20, $"only {checkedCases} intersecting cases");
    }
}
