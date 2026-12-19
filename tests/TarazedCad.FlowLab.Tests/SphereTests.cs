using System.Diagnostics;
using TarazedCad.Flow;
using TarazedCad.Testing;

namespace TarazedCad.FlowLab.Tests;

public static class SphereTests
{
    /// <summary>Schiller–Naumann: the drag coefficient of a sphere for Reynolds numbers up to about 800.</summary>
    internal static double SchillerNaumann(double re) => 24 / re * (1 + 0.15 * Math.Pow(re, 0.687));

    // A quarter of a sphere (two mirror planes through its middle) in the tunnel; Cd from the whole sphere's force.
    internal static (double Cd, FlowRun Run, double Seconds) Sphere(double re, double cellsAcross, bool interpolated = true, Fluid? fluid = null, int budget = 0)
    {
        fluid ??= Fluid.Air;
        double d = 20;                                   // mm
        var setup = new WindTunnelSetup { Fluid = fluid, Speed = re * fluid.KinematicViscosity / (d / 1000) };
        setup.Meshes.Add(Shapes.Sphere(0, 0, 0, d / 2));
        setup.Symmetry.Add(FlowAxis.MinusY); setup.Symmetry.Add(FlowAxis.MinusZ);
        // Quarter tunnel: (2.5 + 1 + 5) x 3 x 3 sizes = 76.5 sizes³ of cells.
        setup.CellBudget = budget > 0 ? budget : (int)(76.5 * cellsAcross * cellsAcross * cellsAcross);
        var fc = FlowStudy.Prepare(setup);
        fc.Solver.InterpolatedWalls = interpolated;
        var run = new FlowRun(fc);
        var sw = Stopwatch.StartNew();
        run.RunToEnd();
        var r = run.Result();
        return (r.Number(FlowNumbers.DragCoefficient), run, sw.Elapsed.TotalSeconds);
    }

    [Test]
    public static void SphereDragAtReynolds20And100()
    {
        foreach (var re in new[] { 20.0, 100.0 })
        {
            var (cd, run, secs) = Sphere(re, 12);
            double known = SchillerNaumann(re);
            var fc = run.Case;
            Console.WriteLine($"    Re {re}: Cd {cd:0.000} vs {known:0.000} ({(cd - known) / known:+0.0%;-0.0%}), {run.State}, {run.Solver.Steps} steps, " +
                              $"{fc.Grid.Nx}x{fc.Grid.Ny}x{fc.Grid.Nz} (quarter), blockage {fc.Blockage:P1}, tau {fc.Solver.Tau0:0.000}, {secs:0.0} s");
            Assert.Equal(RunState.Settled, run.State, $"Re {re}");
            Assert.RelNear(known, cd, 0.10, $"Cd at Re {re}");
        }
    }
}
