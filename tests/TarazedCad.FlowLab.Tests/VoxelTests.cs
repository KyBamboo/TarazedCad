using TarazedCad.Flow;
using TarazedCad.Testing;

namespace TarazedCad.FlowLab.Tests;

public static class VoxelTests
{
    private static FlowGrid Grid(int n, double half) => new(n, n, n, -half, -half, -half, 2 * half / n);

    [Test]
    public static void ASphereFillsItsVolume()
    {
        var g = Grid(36, 18);                       // 1 mm cells
        Voxelizer.Fill(g, new[] { Shapes.Sphere(0.3, -0.2, 0.1, 15) });
        double exact = 4.0 / 3 * Math.PI * 15 * 15 * 15;
        Console.WriteLine($"    sphere of radius 15 cells: {g.SolidCount()} cells, exact {exact:0} ({g.SolidCount() / exact - 1:+0.00%;-0.00%})");
        Assert.RelNear(exact, g.SolidCount(), 0.02);
    }

    [Test]
    public static void ATorusKeepsItsHole()
    {
        var g = Grid(40, 20);
        Voxelizer.Fill(g, new[] { Shapes.Torus(0, 0, 0, 12, 4) });
        int c = g.Nx / 2;
        Assert.False(g.IsSolid(c, c, c), "the middle of the hole");
        Assert.False(g.IsSolid(c - 4, c, c), "4 mm from the middle, still in the hole");
        Assert.True(g.IsSolid(c + 12, c, c), "in the ring");
        Assert.True(g.IsSolid(c, c - 12, c), "in the ring, the other way");
        double exact = 2 * Math.PI * Math.PI * 12 * 4 * 4;
        Console.WriteLine($"    torus: {g.SolidCount()} cells, exact {exact:0} ({g.SolidCount() / exact - 1:+0.0%;-0.0%})");
        Assert.RelNear(exact, g.SolidCount(), 0.05);
    }

    [Test]
    public static void TwoBodiesStaySeparateAndOverlapsStaySolid()
    {
        var g = Grid(40, 20);
        Voxelizer.Fill(g, new[] { Shapes.Box(-18, -5, -5, -8, 5, 5), Shapes.Box(8, -5, -5, 18, 5, 5), Shapes.Sphere(13, 0, 0, 4), Shapes.Box(12, -2, -2, 15, 2, 2) });
        int c = g.Nx / 2;
        Assert.True(g.IsSolid(c - 13, c, c), "first body");
        Assert.True(g.IsSolid(c + 13, c, c), "second body, where the sphere and a box overlap it too");
        Assert.False(g.IsSolid(c, c, c), "between them");
        Assert.Equal(2 * 10 * 10 * 10, g.SolidCount(), "two 10 mm cubes, the overlapping shapes inside one");
    }

    [Test]
    public static void OneMeshHoldingTwoOverlappingBodiesIsSplitBeforeFilling()
    {
        // Two cubes overlapping by half, written as one mesh (as one STL file holds a whole design).
        var a = Shapes.Box(-10, -5, -5, 0, 5, 5); var b = Shapes.Box(-5, -5, -5, 5, 5, 5);
        var both = new FlowMesh("both", a.Positions.Concat(b.Positions).ToArray(), a.Triangles.Concat(b.Triangles.Select(t => t + a.Positions.Length / 3)).ToArray());
        var g1 = Grid(40, 20); Voxelizer.Fill(g1, new[] { both });
        var parts = both.SplitBodies();
        var g2 = Grid(40, 20); Voxelizer.Fill(g2, parts);
        Console.WriteLine($"    as one mesh: {g1.SolidCount()} cells (the overlap cancels); split into {parts.Count}: {g2.SolidCount()} cells");
        Assert.Equal(2, parts.Count);
        Assert.Equal(15 * 10 * 10, g2.SolidCount(), "the union of the two cubes");
        Assert.True(g1.SolidCount() < g2.SolidCount(), "unsplit, the overlap is lost");
    }

    [Test]
    public static void WallCrossingsAreWhereTheSurfaceIs()
    {
        var g = Grid(40, 20);
        var plate = Shapes.Box(-30, -30, -30, 3.25, 30, 30);    // face at x = 3.25 mm: cell centres at 2.5 (solid) and 3.5 (fluid)
        Voxelizer.Fill(g, new[] { plate });
        Voxelizer.WallHits(g, new[] { plate });
        int x = (int)((3.5 + 20) / 1), y = 20, z = 20;            // the fluid cell whose centre is at x = 3.5
        Assert.False(g.IsSolid(x, y, z)); Assert.True(g.IsSolid(x - 1, y, z));
        // Population 1 (+x) arrives from the solid at x - 1; the wall is 0.25 of the way.
        Assert.True(g.WallHit.TryGetValue((long)g.Index(x, y, z) * 19 + 1, out var h), "a crossing on the +x link");
        Assert.Near(0.25, h, 1e-6);
    }
}

public static class RefusalTests
{
    [Test]
    public static void TooFastForThisSolver()
    {
        var setup = new WindTunnelSetup { Speed = 120 };
        setup.Meshes.Add(Shapes.Sphere(0, 0, 0, 10));
        var e = Assert.Throws<FlowRefusal>(() => FlowStudy.Prepare(setup));
        Console.WriteLine("    " + e.Message);
        Assert.True(e.Message.Contains("low-speed flow"), e.Message);
    }

    [Test]
    public static void APassageTooNarrowForTheGrid()
    {
        // A pipe whose bore narrows to a 2 mm neck in the middle, on a 1.5 mm grid.
        var setup = new PipeFlowSetup { Speed = 0.01, CellBudget = 8000 };
        setup.Meshes.Add(Shapes.Tube(0, 15, 0, 0, 6, 12));
        setup.Meshes.Add(Shapes.Tube(15, 25, 0, 0, 1, 12));
        setup.Meshes.Add(Shapes.Tube(25, 40, 0, 0, 6, 12));
        var e = Assert.Throws<FlowRefusal>(() => FlowStudy.Prepare(setup));
        Console.WriteLine("    " + e.Message);
        Assert.True(e.Message.Contains("under 3 cells") && e.Message.Contains("near (20,"), e.Message);
    }

    [Test]
    public static void NoWayThrough()
    {
        var setup = new PipeFlowSetup { Speed = 0.01, CellBudget = 30000 };
        setup.Meshes.Add(Shapes.Tube(0, 60, 0, 0, 8, 12));
        setup.Meshes.Add(Shapes.Box(28, -9, -9, 32, 9, 9));     // a plug across the bore
        var e = Assert.Throws<FlowRefusal>(() => FlowStudy.Prepare(setup));
        Console.WriteLine("    " + e.Message);
        Assert.True(e.Message.Contains("no way through"), e.Message);
    }
}
