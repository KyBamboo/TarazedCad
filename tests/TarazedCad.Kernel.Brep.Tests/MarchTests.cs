using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Kernel.Occt;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>Booleans between surfaces whose curve of intersection has no formula: followed step by step (Ops/March.cs).</summary>
public static class MarchTests
{
    /// <summary>A frame at a point with its z along a direction.</summary>
    private static Frame3d Along(Vec3d o, Vec3d z)
    {
        var x = Vec3d.Cross(Math.Abs(z.X) < 0.9 ? Vec3d.UnitX : Vec3d.UnitY, z).Normalized();
        return new Frame3d(o, x, Vec3d.Cross(z.Normalized(), x));
    }

    [Test]
    public static void CurvedPairsWithNoFormulaAreFollowedStepByStep()
    {
        var b = K.Brep;
        OcctKernel.TryCreate(out var occ, out _);
        using var closing = occ;
        var ring = b.Torus(Frame3d.XY, 12, 3);
        var pairs = new (string Name, Shape A, Shape B)[]
        {
            ("ring, upright pin off the tube's middle", ring, b.Cylinder(BlendCases.At(13.5, 1, -8), 2, 16)),
            ("ring, slanted rod", ring, b.Cylinder(Along(new Vec3d(4, -9, -9), new Vec3d(1, 1.2, 1.5)), 1.8, 30)),
            ("ring, ball off centre", ring, b.Sphere(new Vec3d(12, 1, 2), 4)),
            ("ring, cone point down into the tube", ring, b.Cone(Along(new Vec3d(11, 0, -6), Vec3d.UnitZ), 4, 0, 12)),
            ("two rings through each other", ring, b.Torus(Along(new Vec3d(15, 0, 0), Vec3d.UnitY), 5, 2)),
            ("two cones across each other", b.Cone(Frame3d.XY, 8, 0, 16), b.Cone(Along(new Vec3d(-10, 0, 6), Vec3d.UnitX), 5, 1, 20)),
            ("ball and cone off axis", b.Sphere(new Vec3d(0, 0, 0), 8), b.Cone(Along(new Vec3d(3, 1, -2), new Vec3d(0.3, 0.2, 1)), 5, 1, 14)),
        };
        foreach (var (name, A, B) in pairs)
        {
            double va = b.MassProperties(A).Volume, vb = b.MassProperties(B).Volume;
            var joined = b.Boolean(BooleanOp.Union, A, new[] { B });
            var common = b.Boolean(BooleanOp.Intersect, A, new[] { B });
            var cut = b.Boolean(BooleanOp.Subtract, A, new[] { B });
            double vu = b.MassProperties(joined).Volume, vn = b.MassProperties(common).Volume, vd = b.MassProperties(cut).Volume;
            Assert.True(vn > 1e-3 * Math.Min(va, vb) && vn < Math.Min(va, vb) * (1 - 1e-3), name + ": the two really pass through each other");
            // The three results account for all the material, to what the fitted curves allow.
            Assert.True(Math.Abs(va + vb - vu - vn) <= 2e-8 * (va + vb), $"{name}: joined and common add up ({va + vb - vu - vn:E2})");
            Assert.True(Math.Abs(va - vn - vd) <= 2e-8 * va, $"{name}: cut and common add up ({va - vn - vd:E2})");
            foreach (var (what, made) in new[] { ("joined", joined), ("common", common), ("cut", cut) })
            {
                foreach (var part in b.Solids(made)) K.Check(part, $"{name}, {what}", null, 0.03);
                if (occ == null) continue;
                Assert.True(occ.IsValid(occ.Deserialize(b.ToOpenCascade(made)), out var problem), $"{name}, {what}: OpenCascade finds fault with it ({problem})");
            }
            if (occ == null) continue;
            // OpenCascade's own answer, as closely as it measures bodies with such edges.
            var theirs = occ.Boolean(BooleanOp.Intersect, occ.Deserialize(b.ToOpenCascade(A)), new[] { occ.Deserialize(b.ToOpenCascade(B)) });
            Assert.RelNear(occ.MassProperties(theirs).Volume, vn, 5e-3, name + ": common volume against OpenCascade's");
        }
    }
}
