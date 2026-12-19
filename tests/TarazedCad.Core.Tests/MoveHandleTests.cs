using TarazedCad.Core.Features;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

/// <summary>
/// Move/Copy Free Move: X/Y/Z angles turn about the bodies' centre (X, then the turned Y, then the body's own Z), each
/// handle ring changes only its own angle, and moves saved before Free Move still load as Rotate.
/// </summary>
public static class MoveHandleTests
{
    private static string Num(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    private static void SameRotation(Quatd a, Quatd b, string what)
    {
        foreach (var p in new[] { new Vec3d(1, 0, 0), new Vec3d(0, 2, 0), new Vec3d(0.3, -0.7, 1.9) })
            Assert.True(a.Rotate(p).ApproxEquals(b.Rotate(p), 1e-9), $"{what}: {a.Rotate(p)} vs {b.Rotate(p)}");
    }

    private static void Angles((double X, double Y, double Z) got, double x, double y, double z, string what) =>
        Assert.True(Math.Abs(MathX.Deg(got.X) - x) < 1e-9 && Math.Abs(MathX.Deg(got.Y) - y) < 1e-9 && Math.Abs(MathX.Deg(got.Z) - z) < 1e-9,
            $"{what}: ({MathX.Deg(got.X)}, {MathX.Deg(got.Y)}, {MathX.Deg(got.Z)}), expected ({x}, {y}, {z})");

    [Test]
    public static void AnglesReadBackFromTheRotation()
    {
        foreach (var (x, y, z) in new[] { (35.0, -50.0, 120.0), (0.0, 0.0, 0.0), (170.0, 80.0, -175.0), (270.0, 10.0, 0.0), (-30.0, 90.0, 0.0), (20.0, -90.0, 15.0) })
        {
            var q = MoveFeature.FreeRotation(MathX.Rad(x), MathX.Rad(y), MathX.Rad(z));
            var got = MoveFeature.FreeAngles(q, MathX.Rad(x), MathX.Rad(y), MathX.Rad(z));
            SameRotation(q, MoveFeature.FreeRotation(got.X, got.Y, got.Z), $"({x}, {y}, {z})");
            Angles(got, x, y, z, "nearest the previous values");
        }
    }

    [Test]
    public static void TurningTheRingsInTurnChangesOnlyTheirOwnAngle()
    {
        // The rings turn about the bodies' own axes: Z, then the turned Y, then the turned X adds to Z, Y and X alone.
        var q = Quatd.Identity; var prev = (X: 0.0, Y: 0.0, Z: 0.0);
        void Turn(int axis, double deg)
        {
            var e = axis == 0 ? Vec3d.UnitX : axis == 1 ? Vec3d.UnitY : Vec3d.UnitZ;
            q = q * Quatd.FromAxisAngle(e, MathX.Rad(deg));
            prev = MoveFeature.FreeAngles(q, prev.X, prev.Y, prev.Z);
        }
        Turn(2, 40); Angles(prev, 0, 0, 40, "Z ring");
        Turn(1, 25); Angles(prev, 0, 25, 40, "then Y ring");
        Turn(0, -30); Angles(prev, -30, 25, 40, "then X ring");
        Turn(0, -20); Angles(prev, -50, 25, 40, "X ring again");
        // Past half a turn the angle keeps counting (in the small steps of a drag).
        for (int i = 0; i < 30; i++) Turn(0, 10);
        Angles(prev, 250, 25, 40, "X ring past 180°");
        // Out of order the angles still describe the turned bodies.
        Turn(2, 33);
        SameRotation(q, MoveFeature.FreeRotation(prev.X, prev.Y, prev.Z), "Z ring after X");
    }

    [Test]
    public static void FreeMoveTurnsAboutThePivotThenTranslates()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        var body = s.State.Bodies.Single();
        var before = s.Kernel.MassProperties(body.Shape!).Centroid;
        var pivot = new Vec3d(3, 1, 5);
        var t = new Vec3d(12, -4, 2);
        var (x, y, z) = (30.0, 0.0, 90.0);
        s.Doc.InsertFeature(new MoveFeature
        {
            Bodies = { body.Key }, Dx = Num(t.X) + " mm", Dy = Num(t.Y) + " mm", Dz = Num(t.Z) + " mm",
            Rx = Num(x) + " deg", Ry = Num(y) + " deg", Rz = Num(z) + " deg", Pivot = pivot,
        });
        s.Recompute();
        var after = s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Centroid;
        var q = MoveFeature.FreeRotation(MathX.Rad(x), MathX.Rad(y), MathX.Rad(z));
        var expected = t + pivot + q.Rotate(before - pivot);
        Assert.True(after.ApproxEquals(expected, 1e-6), $"centroid {after}, expected {expected}");
    }

    [Test]
    public static void WithoutAPivotItTurnsAboutTheBodiesCentre()
    {
        using var s = new CadSession(KernelFactory.CreateMeshKernel());
        Kernels.Ok(s.Call("feature.box", new Dictionary<string, object?> { ["length"] = "40 mm", ["width"] = "20 mm", ["height"] = "10 mm" }), s);
        var body = s.State.Bodies.Single();
        var before = s.Kernel.MassProperties(body.Shape!).Centroid; // a box's centroid is its box centre
        Kernels.Ok(s.Call("feature.move", new Dictionary<string, object?> { ["bodies"] = new List<string> { body.Key }, ["dx"] = "5 mm", ["rx"] = "40 deg", ["rz"] = "15 deg" }), s);
        var mf = s.Doc.Features.OfType<MoveFeature>().Single();
        Assert.Equal(MoveType.FreeMove, mf.Type);
        var after = s.Kernel.MassProperties(s.State.Bodies.Single().Shape!).Centroid;
        Assert.True(after.ApproxEquals(before + new Vec3d(5, 0, 0), 1e-6), $"centroid {after}");
    }

    [Test]
    public static void MovesFromBeforeFreeMoveLoadAsRotate()
    {
        // Saved before Move Type existed: an angle about an axis.
        var old = Json.Deserialize<Feature>("{\"$type\":\"move\",\"id\":\"f1\",\"bodies\":[\"b\"],\"dx\":\"7 mm\",\"axis\":{\"kind\":\"OriginX\"},\"angle\":\"30 deg\"}");
        Assert.Equal(MoveType.Rotate, ((MoveFeature)old).Type);
        var plain = Json.Deserialize<Feature>("{\"$type\":\"move\",\"id\":\"f2\",\"bodies\":[\"b\"],\"dx\":\"7 mm\",\"angle\":\"0 deg\"}");
        Assert.Equal(MoveType.FreeMove, ((MoveFeature)plain).Type);
        // Saved now: the type is written and wins.
        var round = Json.Deserialize<Feature>(Json.Serialize<Feature>(new MoveFeature { Type = MoveType.FreeMove, Rz = "10 deg", Pivot = new Vec3d(1, 2, 3) }));
        var rm = (MoveFeature)round;
        Assert.Equal(MoveType.FreeMove, rm.Type);
        Assert.Equal("10 deg", rm.Rz.Text);
        Assert.True(rm.Pivot is { } p && p.ApproxEquals(new Vec3d(1, 2, 3), 1e-12), "pivot kept");
    }
}
