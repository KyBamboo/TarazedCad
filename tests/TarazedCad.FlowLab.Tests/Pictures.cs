using System.Diagnostics;
using TarazedCad.Flow;
using TarazedCad.Imaging;
using TarazedCad.Text;

namespace TarazedCad.FlowLab.Tests;

/// <summary>
/// `pictures <folder> [sphere|airplane|channel]`: runs studies and writes slices coloured by speed (turbo: dark
/// blue slow, dark red fast), solids grey with the design's own outline, a legend in m/s and the numbers. The
/// airplane and channel need their STL files in <folder>/geo (made from the program by the commands in the log).
/// </summary>
internal static class Pictures
{
    private static string Collision(this FlowCase fc) => fc.Solver.Collision.ToString();

    public static int Run(string[] args)
    {
        string folder = args.Length > 1 ? args[1] : ".";
        string which = args.Length > 2 ? args[2] : "all";
        Directory.CreateDirectory(folder);
        if (which is "all" or "sphere") Sphere(folder);
        if (which is "all" or "airplane") Airplane(folder);
        if (which is "all" or "channel") Channel(folder);
        if (which is "channel-medium") Channel(folder, FlowResolution.Medium);
        if (which is "channel-series") ChannelSeries(folder, args.Skip(3).Select(int.Parse).ToArray());
        return 0;
    }

    private static FlowRun RunIt(FlowCase fc, string name)
    {
        var run = new FlowRun(fc);
        Console.WriteLine($"  {name}: {fc.Collision()} tau {fc.Solver.Tau0:0.######}, Reynolds {fc.Reynolds:0}, steps at least {fc.MinSteps}, at most {fc.MaxSteps}");
        foreach (var n in fc.Notes) Console.WriteLine("    " + n);
        var sw = Stopwatch.StartNew();
        long last = 0;
        run.RunToEnd(after: r =>
        {
            if (r.Solver.Steps - last >= 2000) { last = r.Solver.Steps; Console.WriteLine($"  {name}: {r.Solver.Steps} steps, {sw.Elapsed.TotalSeconds:0} s"); }
        });
        Console.WriteLine($"  {name}: {run.State} after {run.Solver.Steps} steps, {sw.Elapsed.TotalSeconds:0} s ({run.Solver.Steps * (double)run.Solver.FluidCells / sw.Elapsed.TotalSeconds / 1e6:0.0} million fluid-cell updates a second, {run.Solver.Layout} layout, {run.Solver.FluidCells} fluid cells)");
        return run;
    }

    private static void Sphere(string folder)
    {
        var fluid = Fluid.Air; double d = 100;
        var setup = new WindTunnelSetup { Fluid = fluid, Speed = 100 * fluid.KinematicViscosity / (d / 1000) };
        setup.Meshes.Add(Shapes.Sphere(0, 0, 0, d / 2));
        setup.Symmetry.Add(FlowAxis.MinusY);
        setup.CellBudget = (int)(8.5 * 6 * 3 * 16 * 16 * 16);
        var fc = FlowStudy.Prepare(setup);
        var run = RunIt(fc, "sphere");
        var r = run.Result();
        Slice(r, 1, fc.Grid.OriginY + 0.5 * fc.Grid.Dx, (-1.5 * d, 5 * d), (-1.5 * d, 1.5 * d), setup.Meshes,
            "Sphere, 100 mm, in air at Reynolds 100 — side slice through its middle",
            Summary(r, fc), Path.Combine(folder, "flow_sphere_re100.png"));
    }

    private static void Airplane(string folder)
    {
        var stl = Path.Combine(folder, "geo", "airplane.stl");
        var setup = new WindTunnelSetup { Speed = 30, Fluid = Fluid.Air, Ahead = 1, Beside = 1, Behind = 2, Resolution = FlowResolution.Medium };
        // One STL holds all thirteen bodies: split them, so overlaps (canopy on fuselage) stay solid.
        setup.Meshes.AddRange(Shapes.ReadStl(stl).SplitBodies());
        setup.Symmetry.Add(FlowAxis.MinusY);
        var fc = FlowStudy.Prepare(setup);
        var run = RunIt(fc, "airplane");
        var r = run.Result();
        Slice(r, 1, fc.Grid.OriginY + 0.5 * fc.Grid.Dx, (-450, 1500), (-450, 450), setup.Meshes,
            "Airplane sample, 30 m/s air, half model, Medium grid: side slice (wings too thin for this grid)",
            Summary(r, fc), Path.Combine(folder, "flow_airplane_30ms.png"));
    }

    // The bent channel at several fluid-cell budgets (one line each in <folder>/channel_series.tsv): how the pressure
    // drop moves as the cells across the bore go up, to estimate where it settles.
    private static void ChannelSeries(string folder, int[] budgets)
    {
        var stl = Path.Combine(folder, "geo", "channel.stl");
        var tsv = Path.Combine(folder, "channel_series.tsv");
        foreach (var budget in budgets)
        {
            var setup = new PipeFlowSetup { Fluid = Fluid.Water, Speed = 0.1, Inlet = new FlowOpening(FlowAxis.MinusX), Outlet = new FlowOpening(FlowAxis.PlusX), CellBudget = budget };
            setup.Meshes.AddRange(Shapes.ReadStl(stl).SplitBodies());
            var sw = Stopwatch.StartNew();
            var fc = FlowStudy.Prepare(setup);
            double prep = sw.Elapsed.TotalSeconds;
            var run = RunIt(fc, $"channel {budget}");
            var r = run.Result();
            double secs = sw.Elapsed.TotalSeconds - prep;
            var hist = r.History;
            // The averages over the last quarter and the quarter before (how much it still moves).
            int q = Math.Max(1, hist.Count / 4);
            double last = hist.Skip(hist.Count - q).Average(h => h.A), before = hist.Skip(hist.Count - 2 * q).Take(q).Average(h => h.A);
            string line = string.Join("\t", budget, run.Solver.FluidCells, fc.Grid.N, $"{fc.EquivalentDiameter / fc.Grid.Dx:0.0}", $"{fc.Grid.Dx:0.0000}",
                $"{r.Number(FlowNumbers.WallEddyShare):0.000}", $"{r.Number(FlowNumbers.PressureDrop):0.000}", $"{last:0.000}", $"{before:0.000}",
                $"{r.Number(FlowNumbers.Swing):0.000}", $"{r.Number(FlowNumbers.Drift):0.0000}", run.State, run.Solver.Steps, $"{prep:0}", $"{secs:0}",
                $"{run.Solver.Steps * (double)run.Solver.FluidCells / secs / 1e6:0.0}", fc.Solver.Collision, fc.Solver.Eddy, $"{fc.Solver.Tau0:0.00000}");
            File.AppendAllText(tsv, line + "\n");
            Console.WriteLine("  " + line);
            if (budget == budgets[^1])
                Slice(r, 1, 0, (-62, 62), (-2, 62), setup.Meshes,
                    $"Water through a 12 mm channel with four bends, {run.Solver.FluidCells / 1000} thousand fluid cells: slice along it",
                    Summary(r, fc), Path.Combine(folder, $"flow_channel_{budget / 1000}k.png"));
        }
    }

    private static void Channel(string folder, FlowResolution resolution = FlowResolution.Coarse)
    {
        var stl = Path.Combine(folder, "geo", "channel.stl");
        var setup = new PipeFlowSetup { Fluid = Fluid.Water, Speed = 0.1, Inlet = new FlowOpening(FlowAxis.MinusX), Outlet = new FlowOpening(FlowAxis.PlusX), Resolution = resolution };
        setup.Meshes.AddRange(Shapes.ReadStl(stl).SplitBodies());
        var fc = FlowStudy.Prepare(setup);
        var run = RunIt(fc, "channel");
        var r = run.Result();
        Slice(r, 1, 0, (-62, 62), (-2, 62), setup.Meshes,
            $"Water through a 12 mm channel with four bends (Route Pipe cut through a block), {resolution} grid: slice along it",
            Summary(r, fc), Path.Combine(folder, resolution == FlowResolution.Coarse ? "flow_channel_water.png" : "flow_channel_water_medium.png"));
        if (resolution != FlowResolution.Coarse) return;
        Cells(r, 1, 0, (-36, -4), (6, 42), setup.Meshes,
            "Channel cells at the first bend (blue fluid, grey solid) under the design's own outline",
            Path.Combine(folder, "flow_channel_cells.png"));
    }

    /// <summary>The grid's own cells in a slice (fluid light blue, solid grey) with the design's outline over them.</summary>
    internal static void Cells(FlowResult r, int normal, double at, (double Lo, double Hi) hr, (double Lo, double Hi) vr,
        IReadOnlyList<FlowMesh> meshes, string title, string path)
    {
        int ha = normal == 0 ? 1 : 0, va = normal == 2 ? 1 : 2;
        int fieldW = 900;
        double pxPerMm = fieldW / (hr.Hi - hr.Lo);
        int fieldH = (int)Math.Round((vr.Hi - vr.Lo) * pxPerMm);
        int left = 30, top = 70, width = left + fieldW + 30, height = top + fieldH + 50;
        var c = new Canvas(width, height);
        c.Fill(0, 0, width, height, 255, 255, 255);
        double[] origin = { r.OriginX, r.OriginY, r.OriginZ };
        int[] dims = { r.Nx, r.Ny, r.Nz };
        int layer = (int)Math.Floor((at - origin[normal]) / r.Dx);
        for (int y = 0; y < fieldH; y++)
            for (int x = 0; x < fieldW; x++)
            {
                double h = hr.Lo + (x + 0.5) / pxPerMm, v = vr.Hi - (y + 0.5) / pxPerMm;
                var cell = new int[3];
                cell[normal] = layer; cell[ha] = (int)Math.Floor((h - origin[ha]) / r.Dx); cell[va] = (int)Math.Floor((v - origin[va]) / r.Dx);
                if (cell[ha] < 0 || cell[va] < 0 || cell[ha] >= dims[ha] || cell[va] >= dims[va]) continue;
                bool solid = !r.IsFluid(cell[0], cell[1], cell[2]);
                if (solid) c.Set(left + x, top + y, 175, 177, 181); else c.Set(left + x, top + y, 190, 222, 255);
            }
        // Cell edges.
        for (double h = origin[ha] + Math.Ceiling((hr.Lo - origin[ha]) / r.Dx) * r.Dx; h < hr.Hi; h += r.Dx)
            c.Fill(left + (int)Math.Round((h - hr.Lo) * pxPerMm), top, 1, fieldH, 120, 120, 128);
        for (double v = origin[va] + Math.Ceiling((vr.Lo - origin[va]) / r.Dx) * r.Dx; v < vr.Hi; v += r.Dx)
            c.Fill(left, top + (int)Math.Round((vr.Hi - v) * pxPerMm), fieldW, 1, 120, 120, 128);
        foreach (var m in meshes)
        {
            var pos = m.Positions; var tri = m.Triangles;
            for (int k = 0; k < tri.Length; k += 3)
            {
                var pts = new List<(double H, double V)>();
                for (int e = 0; e < 3; e++)
                {
                    int i0 = 3 * tri[k + e], i1 = 3 * tri[k + (e + 1) % 3];
                    double d0 = pos[i0 + normal] - at, d1 = pos[i1 + normal] - at;
                    if ((d0 < 0) == (d1 < 0)) continue;
                    double t = d0 / (d0 - d1);
                    pts.Add((pos[i0 + ha] + t * (pos[i1 + ha] - pos[i0 + ha]), pos[i0 + va] + t * (pos[i1 + va] - pos[i0 + va])));
                }
                if (pts.Count != 2) continue;
                c.Line(left + (pts[0].H - hr.Lo) * pxPerMm, top + (vr.Hi - pts[0].V) * pxPerMm, left + (pts[1].H - hr.Lo) * pxPerMm, top + (vr.Hi - pts[1].V) * pxPerMm,
                    2.2, 20, 20, 20, left, top, left + fieldW, top + fieldH);
            }
        }
        c.Rect(left - 1, top - 1, fieldW + 2, fieldH + 2, 80, 80, 80);
        c.Text(title, left, 38, 15, 30, 30, 30);
        c.Text($"Cells of {r.Dx:0.###} mm; the slice is the layer of cells whose middles are {origin[normal] + (layer + 0.5) * r.Dx:0.##} mm from the plane's zero.", left, top + fieldH + 32, 12, 40, 40, 40);
        File.WriteAllBytes(path, PngCodec.Encode(c.Rgba, width, height));
        Console.WriteLine($"  wrote {path} ({width} x {height})");
    }

    internal static List<string> Summary(FlowResult r, FlowCase fc)
    {
        var lines = new List<string>();
        if (fc.Kind == StudyKind.WindTunnel)
            lines.Add($"{fc.Speed:0.###} m/s, Reynolds {FlowText.Count(fc.Reynolds)}: drag {Newtons(r.Number(FlowNumbers.Drag))}, lift {Newtons(Math.Abs(r.Number(FlowNumbers.Lift)) < 1e-6 * Math.Abs(r.Number(FlowNumbers.Drag)) ? 0 : r.Number(FlowNumbers.Lift))}, Cd {r.Number(FlowNumbers.DragCoefficient):0.000}, Cl {r.Number(FlowNumbers.LiftCoefficient) + 0.0:0.000;-0.000;0.000}, frontal area {r.Number(FlowNumbers.FrontalArea) * 1e4:0.#} cm²");
        else
            lines.Add($"{fc.Speed:0.###} m/s in, Reynolds {FlowText.Count(fc.Reynolds)}: pressure drop {r.Number(FlowNumbers.PressureDrop):0.#} Pa, flow {r.Number(FlowNumbers.FlowRate) * 6e4:0.###} L/min, fastest {r.Number(FlowNumbers.MaxSpeed):0.###} m/s");
        lines.AddRange(r.Notes);
        return lines;
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>A slice of the result through the plane `normal` = `at` (mm), coloured by speed.</summary>
    internal static void Slice(FlowResult r, int normal, double at, (double Lo, double Hi) hr, (double Lo, double Hi) vr,
        IReadOnlyList<FlowMesh> meshes, string title, IReadOnlyList<string> lines, string path)
    {
        int ha = normal == 0 ? 1 : 0, va = normal == 2 ? 1 : 2;
        int fieldW = 1300;
        double pxPerMm = fieldW / (hr.Hi - hr.Lo);
        int fieldH = (int)Math.Round((vr.Hi - vr.Lo) * pxPerMm);
        int left = 30, top = 70, legendW = 150;
        var wrapped = lines.SelectMany(l => Wrap(l, 128)).ToList();
        int width = left + fieldW + legendW, height = top + fieldH + 30 + 22 * wrapped.Count + 20;
        var c = new Canvas(width, height);
        c.Fill(0, 0, width, height, 255, 255, 255);
        double[] P(double h, double v) { var p = new double[3]; p[normal] = at; p[ha] = h; p[va] = v; return p; }
        double X(double h) => (h - hr.Lo) * pxPerMm;
        double Y(double v) => (vr.Hi - v) * pxPerMm;
        // Where the plane cuts each mesh: segments (pixel coordinates) of the design's own outline.
        var outlines = new List<List<(double X0, double Y0, double X1, double Y1)>>();
        foreach (var m in meshes)
        {
            var segs = new List<(double, double, double, double)>();
            var pos = m.Positions; var tri = m.Triangles;
            for (int k = 0; k < tri.Length; k += 3)
            {
                var pts = new List<(double H, double V)>();
                for (int e = 0; e < 3; e++)
                {
                    int i0 = 3 * tri[k + e], i1 = 3 * tri[k + (e + 1) % 3];
                    double d0 = pos[i0 + normal] - at, d1 = pos[i1 + normal] - at;
                    if ((d0 < 0) == (d1 < 0)) continue;
                    double t = d0 / (d0 - d1);
                    pts.Add((pos[i0 + ha] + t * (pos[i1 + ha] - pos[i0 + ha]), pos[i0 + va] + t * (pos[i1 + va] - pos[i0 + va])));
                }
                if (pts.Count == 2) segs.Add((X(pts[0].H), Y(pts[0].V), X(pts[1].H), Y(pts[1].V)));
            }
            outlines.Add(segs);
        }
        // Inside the design (grey): the outline crossed an odd number of times along the pixel row, for any mesh.
        var inside = new bool[fieldW * fieldH];
        foreach (var segs in outlines)
            for (int y = 0; y < fieldH; y++)
            {
                double py = y + 0.5;
                var xs = new List<double>();
                foreach (var (x0, y0, x1, y1) in segs)
                    if ((y0 <= py) != (y1 <= py)) xs.Add(x0 + (py - y0) / (y1 - y0) * (x1 - x0));
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                    for (int x = Math.Max(0, (int)Math.Ceiling(xs[k] - 0.5)); x <= Math.Min(fieldW - 1, (int)Math.Floor(xs[k + 1] - 0.5)); x++)
                        inside[x + fieldW * y] = true;
            }
        // The top of the colour scale: the 99.5th percentile of the speeds in the slice (a few cells at a sharp edge
        // would otherwise take the whole scale).
        var speeds = new List<double>();
        var px = new double[fieldW * fieldH];
        for (int y = 0; y < fieldH; y++)
            for (int x = 0; x < fieldW; x++)
            {
                px[x + fieldW * y] = double.NaN;
                if (inside[x + fieldW * y]) continue;
                double h = hr.Lo + (x + 0.5) / pxPerMm, v = vr.Hi - (y + 0.5) / pxPerMm;
                var p = P(h, v);
                double fx = (p[0] - r.OriginX) / r.Dx - 0.5, fy = (p[1] - r.OriginY) / r.Dx - 0.5, fz = (p[2] - r.OriginZ) / r.Dx - 0.5;
                if (fx < -0.5 || fy < -0.5 || fz < -0.5 || fx > r.Nx - 0.5 || fy > r.Ny - 0.5 || fz > r.Nz - 0.5) continue;
                // No fluid near (all eight cells round the point shut): not part of the flow.
                int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy), z0 = (int)Math.Floor(fz);
                bool any = false;
                for (int k = 0; k < 8 && !any; k++)
                {
                    int cx = Math.Clamp(x0 + (k & 1), 0, r.Nx - 1), cy = Math.Clamp(y0 + ((k >> 1) & 1), 0, r.Ny - 1), cz = Math.Clamp(z0 + ((k >> 2) & 1), 0, r.Nz - 1);
                    any = r.IsFluid(cx, cy, cz);
                }
                if (!any) { px[x + fieldW * y] = -1; continue; }
                var u = r.Sample(p[0], p[1], p[2]);
                double sp = Math.Sqrt(u.Ux * u.Ux + u.Uy * u.Uy + u.Uz * u.Uz);
                speeds.Add(sp);
                px[x + fieldW * y] = sp;
            }
        speeds.Sort();
        double vmax = speeds.Count > 0 ? speeds[(int)(0.995 * (speeds.Count - 1))] : 1;
        if (!(vmax > 0)) vmax = 1;
        for (int y = 0; y < fieldH; y++)
            for (int x = 0; x < fieldW; x++)
            {
                double sp = px[x + fieldW * y];
                if (inside[x + fieldW * y]) c.Set(left + x, top + y, 168, 170, 174);
                else if (double.IsNaN(sp) || sp < 0) c.Set(left + x, top + y, 232, 232, 232);
                else { var (cr, cg, cb) = FlowColors.Turbo(sp / vmax); c.Set(left + x, top + y, cr, cg, cb); }
            }
        foreach (var segs in outlines)
            foreach (var (x0, y0, x1, y1) in segs)
                c.Line(left + x0, top + y0, left + x1, top + y1, 1.6, 40, 40, 48, left, top, left + fieldW, top + fieldH);
        c.Rect(left - 1, top - 1, fieldW + 2, fieldH + 2, 80, 80, 80);
        c.Text(title, left, 38, 17, 30, 30, 30);
        // Legend.
        int lx = left + fieldW + 30, ly = top + 20, lh = Math.Max(120, fieldH - 60);
        for (int y = 0; y < lh; y++)
        {
            var (cr, cg, cb) = FlowColors.Turbo(1 - y / (double)(lh - 1));
            c.Fill(lx, ly + y, 26, 1, cr, cg, cb);
        }
        c.Rect(lx - 1, ly - 1, 28, lh + 2, 80, 80, 80);
        c.Text("m/s", lx, ly - 18, 12, 30, 30, 30);
        // Round steps (1, 2 or 5 times a power of ten), as many as fit under the top.
        double raw = vmax / 4, mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = raw / mag < 1.5 ? mag : raw / mag < 3.5 ? 2 * mag : raw / mag < 7.5 ? 5 * mag : 10 * mag;
        for (double val = 0; val <= vmax * 1.0001; val += step)
        {
            int yy = ly + (int)Math.Round((1 - val / vmax) * (lh - 1));
            c.Fill(lx + 26, yy, 6, 1, 60, 60, 60);
            c.Text(Fmt(val, step), lx + 36, yy + 5, 12, 30, 30, 30);
        }
        int ty = top + fieldH + 30;
        foreach (var l in wrapped) { c.Text(l, left, ty, 12, 40, 40, 40); ty += 22; }
        File.WriteAllBytes(path, PngCodec.Encode(c.Rgba, width, height));
        Console.WriteLine($"  wrote {path} ({width} x {height}), scale 0 .. {vmax:0.###} m/s");
    }

    private static string Newtons(double f)
    {
        double a = Math.Abs(f);
        if (a == 0) return "0 N";
        return a >= 1 ? $"{f:0.###} N" : a >= 1e-3 ? $"{f * 1e3:0.###} mN" : a >= 1e-6 ? $"{f * 1e6:0.###} µN" : $"{f:0.###E+0} N";
    }

    private static string Fmt(double v, double step)
    {
        int places = Math.Max(0, (int)Math.Ceiling(-Math.Log10(step) - 1e-9));
        return v.ToString("F" + places, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IEnumerable<string> Wrap(string s, int max)
    {
        var words = s.Split(' '); var line = "";
        foreach (var w in words)
        {
            if (line.Length + w.Length + 1 > max && line.Length > 0) { yield return line; line = ""; }
            line = line.Length == 0 ? w : line + " " + w;
        }
        if (line.Length > 0) yield return line;
    }

    /// <summary>An RGBA picture with lines and stroke text (the Hershey font) drawn into it.</summary>
    private sealed class Canvas
    {
        public readonly int W, H;
        public readonly byte[] Rgba;
        public Canvas(int w, int h) { W = w; H = h; Rgba = new byte[w * h * 4]; }
        public void Set(int x, int y, byte r, byte g, byte b)
        {
            if (x < 0 || y < 0 || x >= W || y >= H) return;
            int o = 4 * (x + W * y); Rgba[o] = r; Rgba[o + 1] = g; Rgba[o + 2] = b; Rgba[o + 3] = 255;
        }
        private void Blend(int x, int y, double a, byte r, byte g, byte b)
        {
            if (x < 0 || y < 0 || x >= W || y >= H || a <= 0) return;
            a = Math.Min(1, a);
            int o = 4 * (x + W * y);
            Rgba[o] = (byte)(Rgba[o] * (1 - a) + r * a); Rgba[o + 1] = (byte)(Rgba[o + 1] * (1 - a) + g * a); Rgba[o + 2] = (byte)(Rgba[o + 2] * (1 - a) + b * a); Rgba[o + 3] = 255;
        }
        public void Fill(int x, int y, int w, int h, byte r, byte g, byte b)
        { for (int j = y; j < y + h; j++) for (int i = x; i < x + w; i++) Set(i, j, r, g, b); }
        public void Rect(int x, int y, int w, int h, byte r, byte g, byte b)
        { Fill(x, y, w, 1, r, g, b); Fill(x, y + h - 1, w, 1, r, g, b); Fill(x, y, 1, h, r, g, b); Fill(x + w - 1, y, 1, h, r, g, b); }
        /// <summary>A line of the given width, edges softened, kept inside the clip box.</summary>
        public void Line(double x0, double y0, double x1, double y1, double width, byte r, byte g, byte b,
            int cx0 = 0, int cy0 = 0, int cx1 = int.MaxValue, int cy1 = int.MaxValue)
        {
            int lo_x = (int)Math.Floor(Math.Min(x0, x1) - width), hi_x = (int)Math.Ceiling(Math.Max(x0, x1) + width);
            int lo_y = (int)Math.Floor(Math.Min(y0, y1) - width), hi_y = (int)Math.Ceiling(Math.Max(y0, y1) + width);
            double dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy;
            for (int y = Math.Max(lo_y, cy0); y <= Math.Min(hi_y, cy1 - 1); y++)
                for (int x = Math.Max(lo_x, cx0); x <= Math.Min(hi_x, cx1 - 1); x++)
                {
                    double px = x + 0.5, py = y + 0.5;
                    double t = len2 > 0 ? Math.Clamp(((px - x0) * dx + (py - y0) * dy) / len2, 0, 1) : 0;
                    double ex = x0 + t * dx - px, ey = y0 + t * dy - py;
                    double dist = Math.Sqrt(ex * ex + ey * ey);
                    Blend(x, y, width / 2 + 0.5 - dist, r, g, b);
                }
        }
        /// <summary>Text with its baseline at y, capitals `size` pixels tall.</summary>
        public void Text(string s, double x, double y, double size, byte r, byte g, byte b)
        {
            double k = size / HersheyFont.CapHeight;
            foreach (var ch in s)
            {
                var glyph = HersheyFont.Get(ch == '²' ? '2' : ch == '°' ? 'o' : ch == '—' ? '-' : ch == '–' ? '-' : ch == '³' ? '3' : ch == 'µ' ? 'u' : ch);
                foreach (var stroke in glyph.Strokes)
                    for (int i = 1; i < stroke.Count; i++)
                        Line(x + stroke[i - 1].X * k, y - stroke[i - 1].Y * k, x + stroke[i].X * k, y - stroke[i].Y * k, Math.Max(1.1, size / 11), r, g, b);
                x += glyph.Advance * k;
            }
        }
    }
}
