using System.Diagnostics;
using TarazedCad.Flow;
using TarazedCad.Testing;

namespace TarazedCad.FlowLab.Tests;

public static class PipeTests
{
    // A straight round pipe, bore 20 mm (20 cells), 120 mm long, water at Reynolds 20. Away from the ends the
    // pressure falls steadily; Hagen–Poiseuille gives the flow that gradient drives: Q = pi R^4 (dp/dx) / (8 mu).
    [Test]
    public static void RoundPipeMatchesHagenPoiseuille()
    {
        double r = 10, length = 120;
        var setup = new PipeFlowSetup { Fluid = Fluid.Water, CellSize = 1 };
        setup.Meshes.Add(Shapes.Tube(0, length, 0, 0, r, 12));
        setup.Speed = 20 * Fluid.Water.KinematicViscosity / (2 * r / 1000);
        var fc = FlowStudy.Prepare(setup);
        var run = new FlowRun(fc);
        var sw = Stopwatch.StartNew();
        run.RunToEnd();
        var res = run.Result();
        Assert.Equal(RunState.Settled, run.State);
        // Mean pressure over the bore at two stations away from both ends.
        double Station(double x)
        {
            int cx = (int)((x - res.OriginX) / res.Dx);
            double sum = 0; int n = 0;
            for (int z = 0; z < res.Nz; z++)
                for (int y = 0; y < res.Ny; y++)
                {
                    int id = res.Find(cx, y, z);
                    if (id >= 0) { sum += res.Pressure[id]; n++; }
                }
            return sum / n;
        }
        double x1 = 50, x2 = 90;
        double grad = (Station(x1) - Station(x2)) / ((x2 - x1) / 1000);          // Pa/m
        double rm = r / 1000;
        double predicted = Math.PI * Math.Pow(rm, 4) * grad / (8 * Fluid.Water.DynamicViscosity);
        double q = res.Number(FlowNumbers.FlowRate), qIn = res.Number(FlowNumbers.FlowRateIn);
        Console.WriteLine($"    flow {q * 6e4:0.0000} L/min, Hagen–Poiseuille for the gradient {predicted * 6e4:0.0000} L/min ({q / predicted - 1:+0.0%;-0.0%}); " +
                          $"in {qIn * 6e4:0.0000}, out {q * 6e4:0.0000} ({q / qIn - 1:+0.00%;-0.00%}); whole drop {res.Number(FlowNumbers.PressureDrop):0.000} Pa; " +
                          $"{run.Solver.Steps} steps, {fc.Grid.Nx}x{fc.Grid.Ny}x{fc.Grid.Nz}, {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.RelNear(predicted, q, 0.06, "flow rate");
        Assert.RelNear(qIn, q, 0.01, "flow in and out");
        Assert.RelNear(setup.Speed.Value * Math.PI * rm * rm, qIn, 0.03, "flow in = speed x bore area");
        // The pictures are drawn from the time-averaged field, over the same readings the numbers average: the field's
        // flow through the layer one cell in from the outlet is the flow-out number.
        int ox = res.Nx - 2;
        double field = 0, cell = res.Dx / 1000 * (res.Dx / 1000);
        for (int z = 0; z < res.Nz; z++)
            for (int y = 0; y < res.Ny; y++)
                if (res.Find(ox, y, z) is var id && id >= 0) field += res.Ux[id] * cell;
        Console.WriteLine($"    averaged field through the outlet layer {field * 6e4:0.00000} L/min against the flow-out number {q * 6e4:0.00000}");
        Assert.RelNear(q, field, 0.002, "the averaged field carries the averaged flow");
    }
}

public static class ConservationTests
{
    // A sphere in a full tunnel (no mirror planes): what flows in flows out, and a body the same all round has no lift
    // and no side force.
    [Test]
    public static void MassIsKeptAndASymmetricBodyHasNoLift()
    {
        var fluid = Fluid.Air; double d = 20;
        var setup = new WindTunnelSetup { Fluid = fluid, Speed = 50 * fluid.KinematicViscosity / (d / 1000), Ahead = 1.5, Beside = 1.5, Behind = 3 };
        setup.Meshes.Add(Shapes.Sphere(0, 0, 0, d / 2));
        setup.CellBudget = (int)(5.5 * 4 * 4 * 8 * 8 * 8);
        var fc = FlowStudy.Prepare(setup);
        var run = new FlowRun(fc);
        run.RunToEnd();
        var res = run.Result();
        double drag = res.Number(FlowNumbers.Drag), lift = res.Number(FlowNumbers.Lift), side = res.Number(FlowNumbers.SideForce);
        var (fin, _) = ((LbmSolver)run.Solver).LayerFlux(0, 1);
        var (fout, _) = ((LbmSolver)run.Solver).LayerFlux(0, fc.Grid.Nx - 2);
        Console.WriteLine($"    drag {drag:E3} N, lift {lift:E2} N ({lift / drag:P2} of drag), side {side:E2} N ({side / drag:P2}); flow in {fin:0.000}, out {fout:0.000} ({fout / fin - 1:+0.00%;-0.00%}); {run.State} after {run.Solver.Steps} steps");
        Assert.True(Math.Abs(lift) < 0.01 * drag && Math.Abs(side) < 0.01 * drag, "lift and side force");
        Assert.RelNear(fin, fout, 0.01, "flow in and out of the tunnel");
    }
}

public static class SimilarityTests
{
    // Air and water at the same Reynolds number are the same problem: the same drag coefficient.
    [Test]
    public static void AirAndWaterAtOneReynoldsNumberGiveOneDragCoefficient()
    {
        var (air, ra, _) = SphereTests.Sphere(50, 8, fluid: Fluid.Air);
        var (water, rw, _) = SphereTests.Sphere(50, 8, fluid: Fluid.Water);
        Console.WriteLine($"    Re 50: air Cd {air:0.00000} ({ra.Case.Speed:0.0000} m/s), water Cd {water:0.00000} ({rw.Case.Speed:0.00000} m/s); drag {ra.Result().Number(FlowNumbers.Drag):E3} N vs {rw.Result().Number(FlowNumbers.Drag):E3} N");
        Assert.RelNear(air, water, 1e-4, "Cd");
    }
}

public static class PathTests
{
    // The vector path (several plain cells at once) must give what the one-at-a-time path gives.
    [Test]
    public static void VectorPathMatchesOneAtATime()
    {
        FlowRun Make()
        {
            var setup = new WindTunnelSetup { Speed = 1, CellBudget = 90_000 };
            setup.Meshes.Add(Shapes.Sphere(0, 0, 0, 10));
            return new FlowRun(FlowStudy.Prepare(setup));
        }
        var wide = Make();
        LbmSolver.AllowVectors = false;
        FlowRun one;
        try { one = Make(); one.Advance(60); }
        finally { LbmSolver.AllowVectors = true; }
        wide.Advance(60);
        var a = wide.Result(); var b = one.Result();
        double worst = 0;
        for (int i = 0; i < a.Count; i++) worst = Math.Max(worst, Math.Abs(a.Ux[i] - b.Ux[i]) + Math.Abs(a.Pressure[i] - b.Pressure[i]));
        Console.WriteLine($"    largest difference after 60 steps: {worst:E2}");
        Assert.True(worst < 1e-6, $"{worst}");
    }
}

public static class ResultTests
{
    [Test]
    public static void AResultIsKeptAndReadBack()
    {
        var setup = new WindTunnelSetup { Speed = 1, CellBudget = 90_000 };
        setup.Meshes.Add(Shapes.Sphere(0, 0, 0, 10));
        var run = new FlowRun(FlowStudy.Prepare(setup));
        run.Advance(200);
        var a = run.Result();
        var ms = new MemoryStream();
        a.Write(ms);
        ms.Position = 0;
        var b = FlowResult.Read(ms);
        int box = a.Nx * a.Ny * a.Nz;
        Console.WriteLine($"    {a.Count} fluid cells (box {box}) kept in {ms.Length / 1024.0:0} kB ({ms.Length / (double)a.Count:0.0} bytes a fluid cell)");
        Same(a, b);
        Assert.Equal(a.History.Count, b.History.Count);
        // A result kept by the first version (the whole box) still reads, to the same cells and values.
        var old = new MemoryStream();
        a.WriteVersion1(old);
        old.Position = 0;
        var c = FlowResult.Read(old);
        Console.WriteLine($"    the same as version 1: {old.Length / 1024.0:0} kB; reads back to {c.Count} fluid cells");
        Same(a, c);
    }

    private static void Same(FlowResult a, FlowResult b)
    {
        Assert.Equal(a.Count, b.Count); Assert.Equal(a.Nx, b.Nx); Assert.Equal(a.Ny, b.Ny); Assert.Equal(a.Nz, b.Nz);
        Assert.Equal(a.Dx, b.Dx); Assert.Equal(a.State, b.State);
        Assert.Equal(a.Notes.Count, b.Notes.Count);
        Assert.Equal(a.Numbers[FlowNumbers.Drag], b.Numbers[FlowNumbers.Drag]);
        for (int z = 0; z < a.Nz; z++)
            for (int y = 0; y < a.Ny; y++)
                for (int x = 0; x < a.Nx; x++)
                    Assert.Equal(a.Find(x, y, z), b.Find(x, y, z));
        for (int i = 0; i < a.Count; i++)
        {
            Assert.Equal(a.Pressure[i], b.Pressure[i]);
            Assert.True(Math.Abs(a.Ux[i] - b.Ux[i]) <= 1e-3 * Math.Max(1, Math.Abs(a.Ux[i])), "speed to half precision");
        }
    }
}
