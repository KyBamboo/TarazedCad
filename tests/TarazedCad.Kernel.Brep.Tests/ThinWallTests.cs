using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Kernel.Brep;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Shell on a body with a part too thin to hollow (ThinWalls): the thin part stays solid and the rest is hollowed
/// as if the thin part were not in the way. A tube 30 mm across and 40 long with a box on it; a block with a fin.
/// Each to its exact volume.
/// </summary>
public static class ThinWallTests
{
    private static Frame3d At(double x, double y, double z) => new(new Vec3d(x, y, z), Vec3d.UnitX, Vec3d.UnitY);

    /// <summary>The numbers of the faces that pass a test on (a point of the face, its outward direction there).</summary>
    private static List<int> Faces(Shape s, Func<Vec3d, Vec3d, bool> want)
    {
        var fs = ((BrepShape)s).Faces.ToList();
        var list = new List<int>();
        for (int i = 0; i < fs.Count; i++)
        {
            var c = fs[i].Loops[0].Coedges[0];
            var uv = c.Pcurve.At(0.5 * (c.Edge.T0 + c.Edge.T1));
            if (want(fs[i].Surface.At(uv.X, uv.Y), fs[i].Outward(uv.X, uv.Y).Normalized())) list.Add(i);
        }
        return list;
    }

    /// <summary>A tube standing on z = 0 about the Z axis: 30 across, 40 long, its wall as given.</summary>
    private static Shape Tube(double wall)
    {
        var b = K.Brep;
        return b.Boolean(BooleanOp.Subtract, b.Cylinder(At(0, 0, 0), 15, 40), new[] { b.Cylinder(At(0, 0, -5), 15 - wall, 50) });
    }

    private static double TubeVolume(double wall) => Math.PI * (15 * 15 - (15 - wall) * (15 - wall)) * 40;

    private static void Is(Shape made, double volume, string name)
    {
        var b = K.Brep;
        K.Check(made, name);
        Assert.RelNear(volume, b.MassProperties(made).Volume, 1e-9, name);
        Assert.Equal(1, b.Solids(made).Count, name + ": one body");
    }

    /// <summary>A box 40 x 40 x 12 on the tube's end, opened at its top. The tube's wall is thinner than twice the shell, or just twice.</summary>
    [Test]
    public static void ABoxOnTheEndOfATube()
    {
        var b = K.Brep;
        foreach (var (wall, t) in new[] { (2.0, 2.0), (2.0, 1.0), (1.0, 2.0), (3.0, 2.0) })
        {
            var body = b.Boolean(BooleanOp.Union, Tube(wall), new[] { b.Box(At(-20, -20, 40), 40, 40, 12) });
            var made = b.Shell(body, Faces(body, (p, n) => n.Z > 0.9 && p.Z > 51), t);
            // The box with walls and a floor of t, open above; the tube as it was.
            Is(made, TubeVolume(wall) + 40 * 40 * 12 - (40 - 2 * t) * (40 - 2 * t) * (12 - t), $"box on a tube's end, wall {wall}, shell {t}");
            // Closed: the hollow wholly inside the box.
            Is(b.Shell(body, Array.Empty<int>(), t), TubeVolume(wall) + 40 * 40 * 12 - (40 - 2 * t) * (40 - 2 * t) * (12 - 2 * t), $"box on a tube's end, wall {wall}, shell {t}, closed");
        }
        // With room in the tube's wall it is hollowed too, as it always was: nothing here is for that.
        var thick = b.Boolean(BooleanOp.Union, Tube(5), new[] { b.Box(At(-20, -20, 40), 40, 40, 12) });
        K.Check(b.Shell(thick, Faces(thick, (p, n) => n.Z > 0.9 && p.Z > 51), 2), "box on a thick tube");
    }

    /// <summary>The tube standing on a plate 50 x 50 x 12, the plate opened underneath.</summary>
    [Test]
    public static void ATubeOnAPlate()
    {
        var b = K.Brep;
        foreach (var (wall, t) in new[] { (2.0, 2.0), (2.0, 1.0), (1.0, 2.0) })
        {
            var body = b.Boolean(BooleanOp.Union, Tube(wall), new[] { b.Box(At(-25, -25, -12), 50, 50, 12) });
            var made = b.Shell(body, Faces(body, (p, n) => n.Z < -0.9 && p.Z < -11), t);
            Is(made, TubeVolume(wall) + 50 * 50 * 12 - (50 - 2 * t) * (50 - 2 * t) * (12 - t), $"tube on a plate, wall {wall}, shell {t}");
        }
    }

    /// <summary>
    /// A box joined on to the tube's side and the bore then drilled through both, the box opened at its far end.
    /// The tube stays a whole tube; the box is hollow up to where the tube's skin would have run through it, which
    /// is the shell's thickness from the bore when the tube's wall is as thick as the shell.
    /// </summary>
    [Test]
    public static void ABoxOnTheSideOfATube()
    {
        var b = K.Brep;
        // The box is 16 wide and 20 high, from inside the tube out to x = 35.
        double Outside(double half, double radius) => 2 * (35 * half - (half / 2 * Math.Sqrt(radius * radius - half * half) + radius * radius / 2 * Math.Asin(half / radius)));
        foreach (double low in new[] { 10.0, 20.0, 0.0 })
        {
            var solid = b.Boolean(BooleanOp.Union, b.Cylinder(At(0, 0, 0), 15, 40), new[] { b.Box(At(5, -8, low), 30, 16, low == 0 ? 40 : 20) });
            var body = b.Boolean(BooleanOp.Subtract, solid, new[] { b.Cylinder(At(0, 0, -5), 13, 50) });
            double height = low == 0 ? 40 : 20;
            double whole = TubeVolume(2) + Outside(8, 15) * height;
            Assert.RelNear(whole, b.MassProperties(body).Volume, 1e-9, "the body before");
            var made = b.Shell(body, Faces(body, (p, n) => n.X > 0.9), 2);
            // The hollow: the box drawn in by 2 all round (not at its open end), outside the tube's skin at r = 15.
            Is(made, whole - Outside(6, 15) * (height - 4), $"box on a tube's side from z = {low}");
        }
    }

    /// <summary>A block 40 x 30 x 20 with a fin 2 thick, 30 long and 15 high standing on it, opened underneath: the fin stays solid.</summary>
    [Test]
    public static void ABlockWithAFin()
    {
        var b = K.Brep;
        var body = b.Boolean(BooleanOp.Union, b.Box(At(0, 0, 0), 40, 30, 20), new[] { b.Box(At(19, 0, 20), 2, 30, 15) });
        var made = b.Shell(body, Faces(body, (p, n) => n.Z < -0.9), 2);
        Is(made, 40 * 30 * 20 - 36 * 26 * 18 + 2 * 30 * 15, "block with a fin");
    }

    /// <summary>A plate thinner than twice the shell all over has nothing to hollow, and that is what is said.</summary>
    [Test]
    public static void NothingToHollow()
    {
        var b = K.Brep;
        var plate = b.Box(At(0, 0, 0), 40, 40, 3);
        try { b.Shell(plate, Faces(plate, (p, n) => n.X > 0.9), 2); Assert.Fail("a plate 3 thick was shelled 2"); }
        catch (KernelException e) { Assert.True(e.Message.Contains("nothing to hollow"), e.Message); }
    }
}
