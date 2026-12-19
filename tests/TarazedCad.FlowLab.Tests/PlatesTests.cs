using TarazedCad.Flow;
using TarazedCad.Testing;

namespace TarazedCad.FlowLab.Tests;

public static class PlatesTests
{
    // Flow between two plates H cells apart, driven by an inlet at uniform speed U and an outlet. Far enough from
    // the inlet the speed across is the parabola 6 U s (1 - s), s = (y + 1/2) / H (walls halfway outside the first
    // and last cells), and the pressure falls 12 nu U / H^2 per cell (lattice units, p = rho / 3).
    internal static (double MaxErr, double GradErr) Plates(Collision collision, double tau, int h = 20, int steps = 0)
    {
        int nx = 120, ny = h, nz = 1;
        var g = new FlowGrid(nx, ny, nz, 0, 0, 0, 1);
        g.SetSide(GridSide.MinusX, FaceKind.Inlet);
        g.SetSide(GridSide.PlusX, FaceKind.Outlet);
        g.SetSide(GridSide.MinusY, FaceKind.Wall);
        g.SetSide(GridSide.PlusY, FaceKind.Wall);
        g.SetSide(GridSide.MinusZ, FaceKind.Periodic);
        g.SetSide(GridSide.PlusZ, FaceKind.Periodic);
        double u = 0.04;
        var s = new LbmSolver(g, new SolverSettings { Tau0 = tau, Smagorinsky = 0, Collision = collision, InletX = u });
        s.Initialise(u, 0, 0);
        double nu = (tau - 0.5) / 3;
        if (steps == 0) steps = (int)(6 * h * h / nu) + 4 * nx * 25;
        s.Step(steps);
        int xm = nx / 2;
        double maxErr = 0;
        for (int y = 0; y < ny; y++)
        {
            double sy = (y + 0.5) / h;
            double exact = 6 * u * sy * (1 - sy);
            var c = s.At(xm, y, 0);
            maxErr = Math.Max(maxErr, Math.Abs(c.Ux - exact) / (1.5 * u));
        }
        double grad = (s.LayerDensity(0, xm - 20) - s.LayerDensity(0, xm + 20)) / 3 / 40;
        double exactGrad = 12 * nu * u / (h * h);
        return (maxErr, Math.Abs(grad - exactGrad) / exactGrad);
    }

    [Test]
    public static void PlatesMatchTheParabola()
    {
        var (e, g) = Plates(Collision.Trt, 0.8);
        Console.WriteLine($"    TRT tau 0.8: profile {e:P2} off at worst, pressure gradient {g:P2} off");
        Assert.True(e <= 0.03 && g <= 0.03, $"profile {e:P2}, gradient {g:P2}");
    }
}

public static class CollisionChoiceTests
{
    // Why TRT: with one relaxation time the bounce-back wall drifts from halfway as the viscosity changes, so the
    // same channel gives a different profile at a different viscosity; TRT's magic 3/16 keeps it put.
    [Test]
    public static void TrtKeepsTheWallsWhereTheyAreAtAnyViscosity()
    {
        var rows = new List<string>();
        double worstTrt = 0, worstBgk = 0;
        foreach (var tau in new[] { 0.6, 1.4 })
        {
            var (et, _) = PlatesTests.Plates(Collision.Trt, tau, 10);
            var (eb, _) = PlatesTests.Plates(Collision.Bgk, tau, 10);
            rows.Add($"tau {tau}: TRT {et:P2}, BGK {eb:P2}");
            worstTrt = Math.Max(worstTrt, et); worstBgk = Math.Max(worstBgk, eb);
        }
        Console.WriteLine("    profile error, plates 10 cells apart: " + string.Join("; ", rows));
        Assert.True(worstTrt <= 0.01, $"TRT {worstTrt:P2}");
        Assert.True(worstBgk > 3 * worstTrt, $"BGK {worstBgk:P2} should be clearly worse than TRT {worstTrt:P2}");
    }
}

public static class SpeedTests
{
    [Test]
    public static void HowFast()
    {
        var g = new FlowGrid(96, 64, 64, 0, 0, 0, 1);
        g.SetSide(GridSide.MinusX, FaceKind.Inlet); g.SetSide(GridSide.PlusX, FaceKind.Outlet);
        for (int s = 2; s < 6; s++) g.SetSide((GridSide)s, FaceKind.Slip);
        var solver = new LbmSolver(g, new SolverSettings { Tau0 = 0.51, InletX = 0.05 });
        solver.Initialise(0.05, 0, 0);
        solver.Step(5);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        solver.Step(40);
        double mlups = 40.0 * g.N / sw.Elapsed.TotalSeconds / 1e6;
        Console.WriteLine($"    {g.N} cells ({solver.CarefulCells} careful), {mlups:0.0} million cell updates a second on {Environment.ProcessorCount} cores");
    }
}

public static class CoarseGridTests
{
    // Smooth flow on a grid too coarse for its Reynolds number: the modelled viscosity that keeps the run stable
    // raises the wall friction, by about its share of the fluid's own beside the walls. The result's note quotes
    // that share, so it must track the error.
    [Test]
    public static void TheModelledViscosityShareTracksTheErrorInSmoothFlow()
    {
        foreach (var (re, steps) in new[] { (100.0, 20000), (300.0, 30000) })
        {
            int h = 10; double u = 0.05;
            int nx = (int)(0.05 * re * h + 20 * h);
            var g = new FlowGrid(nx, h, 1, 0, 0, 0, 1);
            g.SetSide(GridSide.MinusX, FaceKind.Inlet); g.SetSide(GridSide.PlusX, FaceKind.Outlet);
            g.SetSide(GridSide.MinusY, FaceKind.Wall); g.SetSide(GridSide.PlusY, FaceKind.Wall);
            g.SetSide(GridSide.MinusZ, FaceKind.Periodic); g.SetSide(GridSide.PlusZ, FaceKind.Periodic);
            double nu = u * h / re;
            var s = new LbmSolver(g, new SolverSettings { Tau0 = 3 * nu + 0.5, InletX = u });
            s.Initialise(u, 0, 0);
            s.Step(steps);
            int x1 = nx - 12 * h, x2 = nx - 2 * h;
            double err = (s.LayerDensity(0, x1) - s.LayerDensity(0, x2)) / 3 / (x2 - x1) / (12 * nu * u / (h * h)) - 1;
            double share = s.WallEddyShare();
            Console.WriteLine($"    Re {re}, 10 cells across: pressure gradient {err:+0.0%;-0.0%} off, modelled viscosity beside the walls {share:P0} of the fluid's own");
            Assert.True(err > 0.4 * share && err < share + 0.02, $"error {err:P1}, share {share:P1}");
        }
    }
}
