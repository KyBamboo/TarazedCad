using System.Diagnostics;
using TarazedCad.Flow;
using TarazedCad.Testing;

namespace TarazedCad.FlowLab.Tests;

/// <summary>
/// The sparse solver (fluid cells only) against the box solver: on the same grid they must give the same fluid,
/// step for step, whichever collision and eddy model the flow calls for.
/// </summary>
public static class SparseTests
{
    // A round pipe (bore 20 cells) at a Reynolds number of the caller's: low (TRT, Vreman) or high (regularized,
    // Smagorinsky). Run a few hundred steps on each layout and compare every fluid cell.
    private static (FlowResult Box, FlowResult Sparse, FlowCase Case, double BoxRate, double SparseRate) Pair(double reynolds, int steps)
    {
        FlowRun Make(GridLayout layout)
        {
            var setup = new PipeFlowSetup { Fluid = Fluid.Water, CellSize = 1, Layout = layout };
            setup.Meshes.Add(Shapes.Tube(0, 60, 0, 0, 10, 12));
            setup.Speed = reynolds * Fluid.Water.KinematicViscosity / 0.020;
            return new FlowRun(FlowStudy.Prepare(setup));
        }
        var box = Make(GridLayout.Box);
        var sparse = Make(GridLayout.Sparse);
        var sw = Stopwatch.StartNew();
        box.Advance(steps);
        double tb = sw.Elapsed.TotalSeconds;
        sw.Restart();
        sparse.Advance(steps);
        double ts = sw.Elapsed.TotalSeconds;
        double cells = box.Solver.FluidCells;
        return (box.Result(), sparse.Result(), box.Case, cells * steps / tb, cells * steps / ts);
    }

    private static double Worst(FlowResult a, FlowResult b)
    {
        Assert.Equal(a.Count, b.Count, "fluid cells");
        double worst = 0;
        for (int i = 0; i < a.Count; i++)
            worst = Math.Max(worst, Math.Abs(a.Ux[i] - b.Ux[i]) + Math.Abs(a.Uy[i] - b.Uy[i]) + Math.Abs(a.Uz[i] - b.Uz[i]) + Math.Abs(a.Pressure[i] - b.Pressure[i]));
        return worst;
    }

    [Test]
    public static void SparseMatchesBoxInSlowFlow()
    {
        var (box, sparse, fc, rb, rs) = Pair(20, 300);
        double worst = Worst(box, sparse);
        Console.WriteLine($"    Re 20 ({fc.Solver.Collision}, {fc.Solver.Eddy}, tau {fc.Solver.Tau0:0.0000}): {box.Count} fluid cells of {fc.Grid.N}; " +
                          $"largest difference after 300 steps {worst:E2}; box {rb / 1e6:0.0}, sparse {rs / 1e6:0.0} million fluid-cell updates a second");
        Assert.True(worst == 0, $"{worst}");
    }

    [Test]
    public static void SparseMatchesBoxInFastFlow()
    {
        var (box, sparse, fc, rb, rs) = Pair(5000, 300);
        double worst = Worst(box, sparse);
        Console.WriteLine($"    Re 5000 ({fc.Solver.Collision}, {fc.Solver.Eddy}, tau {fc.Solver.Tau0:0.0000}): largest difference after 300 steps {worst:E2}; " +
                          $"box {rb / 1e6:0.0}, sparse {rs / 1e6:0.0} million fluid-cell updates a second");
        Assert.True(worst == 0, $"{worst}");
    }

    // The gathered vector path (eight cells at once) against one cell at a time.
    [Test]
    public static void SparseVectorPathMatchesOneAtATime()
    {
        FlowRun Make()
        {
            var setup = new PipeFlowSetup { Fluid = Fluid.Water, CellSize = 1, Layout = GridLayout.Sparse, Speed = 0.001 };
            setup.Meshes.Add(Shapes.Tube(0, 40, 0, 0, 10, 12));
            return new FlowRun(FlowStudy.Prepare(setup));
        }
        var wide = Make();
        SparseLbmSolver.AllowVectors = false;
        FlowRun one;
        try { one = Make(); one.Advance(120); }
        finally { SparseLbmSolver.AllowVectors = true; }
        wide.Advance(120);
        double worst = Worst(wide.Result(), one.Result());
        Console.WriteLine($"    largest difference after 120 steps: {worst:E2}");
        Assert.True(worst == 0, $"{worst}");
    }

    // A pipe in a block: the budget counts fluid cells, so the bore gets many more cells than a whole-box budget gave.
    [Test]
    public static void ABudgetCountsFluidCells()
    {
        var setup = new PipeFlowSetup { Fluid = Fluid.Water, Speed = 0.01, CellBudget = 60_000 };
        // A 6 mm bore straight through a 60 x 40 x 40 block (about 1.8 % of the box is fluid).
        setup.Meshes.Add(Shapes.Tube(0, 60, 0, 0, 3, 20, 64));
        var fc = FlowStudy.Prepare(setup);
        int fluid = fc.Grid.N - fc.Grid.SolidCount();
        double across = fc.EquivalentDiameter / fc.Grid.Dx;
        double wholeBox = 6 / Math.Cbrt(60.0 * 40 * 40 / 60_000);
        Console.WriteLine($"    {fluid} fluid cells of {fc.Grid.N} ({fc.Layout}); the bore is {across:0.0} cells across (a whole-box budget gave {wholeBox:0.0})");
        Assert.Equal(GridLayout.Sparse, fc.Layout);
        Assert.RelNear(60_000, fluid, 0.3, "fluid cells near the budget");
        Assert.True(across > 3 * wholeBox, "the bore gets far more cells");
    }
}
