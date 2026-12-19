using System.IO.Compression;
using System.Text;

namespace TarazedCad.Flow;

/// <summary>Names of the numbers a result carries (units in the comments).</summary>
public static class FlowNumbers
{
    public const string Speed = "speed";                 // m/s, the oncoming or mean inlet speed
    public const string Reynolds = "reynolds";
    public const string Steps = "steps";
    public const string FlowTime = "flow_time";          // s of flow worked out
    public const string CellSize = "cell_size";          // mm
    public const string Drag = "drag";                   // N, along the flow
    public const string Lift = "lift";                   // N, up
    public const string SideForce = "side_force";        // N
    public const string DragCoefficient = "cd";
    public const string LiftCoefficient = "cl";
    public const string FrontalArea = "frontal_area";    // m²
    public const string Swing = "swing";                 // share of the value, top to bottom within the last stretch
    public const string Drift = "drift";                 // share the averages still moved
    public const string PressureDrop = "pressure_drop";  // Pa, inlet minus outlet
    public const string FlowRateIn = "flow_rate_in";     // m³/s
    public const string FlowRate = "flow_rate";          // m³/s, out
    public const string MeanSpeed = "mean_speed";        // m/s at the inlet
    public const string MaxSpeed = "max_speed";          // m/s anywhere
    public const string WallEddyShare = "wall_eddy_share"; // modelled viscosity beside the walls, share of the fluid's own
}

/// <summary>
/// What a run found: speed (m/s) and pressure (Pa, measured from the outlet's) in every cell, which cells are solid,
/// the numbers (<see cref="FlowNumbers"/>) and plain notes. Small enough to keep in a design file
/// (<see cref="Write"/>: speeds as half floats, pressure as floats, packed).
/// </summary>
public sealed class FlowResult
{
    /// <summary>What the drag of the test sphere came out at against measurements (tests and log of stage 1).</summary>
    public const string SphereRecord =
        "the test sphere's drag came out 3–6 % high at Reynolds 20 to 100 (12 cells across), 11–16 % at 200–300, and at " +
        "10 thousand to 100 thousand 40–70 % high on the Coarse grid (9 cells across) and 10–30 % on Medium (15 cells)";
    /// <summary>What a straight channel's pressure drop came out at in smooth flow against the exact answer.</summary>
    public const string ChannelRecord =
        "a straight channel tested at Reynolds 100 to 1000 came out 6 % to 120 % high when that share was 9 % to 160 %";
    /// <summary>
    /// What a bent pipe's pressure drop came out at on four grids (stage 2 log, entry 4): a 12 mm channel with four
    /// bends, water at Reynolds 1200, against 22.3 Pa, the value the four grids point to (their error falls as the
    /// cell size squared).
    /// </summary>
    public const string BentChannelRecord =
        "a 12 mm channel with four bends at Reynolds 1200 came out 58 % high at a 111 % share (13 cells across the bore) " +
        "and 12 % high at a 37 % share (29 cells, the Coarse grid there)";

    public StudyKind Kind { get; init; }
    public RunState State { get; init; }
    public double OriginX { get; init; }
    public double OriginY { get; init; }
    public double OriginZ { get; init; }
    public double Dx { get; init; }
    /// <summary>The fluid cells; every value array below has one entry per fluid cell, in this order.</summary>
    public CellIndex Cells { get; init; } = CellIndex.All(1, 1, 1);
    public float[] Ux { get; init; } = Array.Empty<float>();
    public float[] Uy { get; init; } = Array.Empty<float>();
    public float[] Uz { get; init; } = Array.Empty<float>();
    public float[] Pressure { get; init; } = Array.Empty<float>();
    public Dictionary<string, double> Numbers { get; init; } = new();
    public List<string> Notes { get; init; } = new();
    /// <summary>The readings the run took (step; drag, lift, side force — or pressure drop, flow in, flow out).</summary>
    public List<MonitorSample> History { get; init; } = new();

    public int Nx => Cells.Nx;
    public int Ny => Cells.Ny;
    public int Nz => Cells.Nz;
    /// <summary>How many fluid cells (the length of the value arrays).</summary>
    public int Count => Cells.Count;
    /// <summary>The fluid cell at (x, y, z), or -1 where the cell is solid or outside the grid.</summary>
    public int Find(int x, int y, int z) => Cells.Find(x, y, z);
    public bool IsFluid(int x, int y, int z) => Cells.Find(x, y, z) >= 0;
    public double Number(string key) => Numbers.TryGetValue(key, out var v) ? v : double.NaN;
    /// <summary>Speed (m/s) of a fluid cell.</summary>
    public double SpeedAt(int id) => Math.Sqrt(Ux[id] * Ux[id] + Uy[id] * Uy[id] + Uz[id] * Uz[id]);
    /// <summary>The fluid cell that holds a point (mm), or -1.</summary>
    public int FindAt(double x, double y, double z) =>
        Cells.Find((int)Math.Floor((x - OriginX) / Dx), (int)Math.Floor((y - OriginY) / Dx), (int)Math.Floor((z - OriginZ) / Dx));

    /// <summary>
    /// Speed (m/s, three parts) and pressure (Pa) at a point (mm), blended from the eight nearest cells (solid cells
    /// count as still, and give no pressure).
    /// </summary>
    public (double Ux, double Uy, double Uz, double P) Sample(double x, double y, double z)
    {
        double fx = (x - OriginX) / Dx - 0.5, fy = (y - OriginY) / Dx - 0.5, fz = (z - OriginZ) / Dx - 0.5;
        int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy), z0 = (int)Math.Floor(fz);
        double tx = fx - x0, ty = fy - y0, tz = fz - z0;
        double ux = 0, uy = 0, uz = 0, p = 0, wsum = 0;
        for (int k = 0; k < 8; k++)
        {
            int cx = Math.Clamp(x0 + (k & 1), 0, Nx - 1), cy = Math.Clamp(y0 + ((k >> 1) & 1), 0, Ny - 1), cz = Math.Clamp(z0 + ((k >> 2) & 1), 0, Nz - 1);
            double w = ((k & 1) == 1 ? tx : 1 - tx) * (((k >> 1) & 1) == 1 ? ty : 1 - ty) * (((k >> 2) & 1) == 1 ? tz : 1 - tz);
            int id = Cells.Find(cx, cy, cz);
            if (id < 0) continue;
            ux += w * Ux[id]; uy += w * Uy[id]; uz += w * Uz[id];
            p += w * Pressure[id]; wsum += w;
        }
        return (ux, uy, uz, wsum > 0 ? p / wsum : 0);
    }

    internal static FlowResult From(FlowRun run)
    {
        var fc = run.Case; var g = fc.Grid; var s = run.Solver;
        var cells = s.Cells;
        int n = cells.Count;
        var rho = new float[n]; var ux = new float[n]; var uy = new float[n]; var uz = new float[n];
        // The numbers are averages over the last stretch of readings (the last two when the flow swings); the fields
        // are averaged over the very same readings (whole stretches back from the newest, so at least that many), so
        // the pictures show what the numbers say. Before the first reading: the fields as they stand.
        var samples = run.Samples;
        int w = run.Window;
        bool swings = run.Swing >= 0.02;
        int take = Math.Min(samples.Count, swings ? 2 * w : w);
        int averaged = run.FieldWindow(take, rho, ux, uy, uz);
        if (averaged == 0) s.FluidFields(rho, ux, uy, uz);
        else take = Math.Min(samples.Count, averaged);
        float vs = (float)fc.VelocityScale, ps = (float)fc.PressureScale;
        var p = new float[n];
        double top = 0;
        for (int i = 0; i < n; i++)
        {
            ux[i] *= vs; uy[i] *= vs; uz[i] *= vs;
            p[i] = (rho[i] - 1) * ps;
            top = Math.Max(top, ux[i] * ux[i] + uy[i] * uy[i] + uz[i] * uz[i]);
        }
        var numbers = new Dictionary<string, double>
        {
            [FlowNumbers.Speed] = fc.Speed,
            [FlowNumbers.Reynolds] = fc.Reynolds,
            [FlowNumbers.Steps] = s.Steps,
            [FlowNumbers.FlowTime] = s.Steps * fc.StepSeconds,
            [FlowNumbers.CellSize] = g.Dx,
            [FlowNumbers.MaxSpeed] = Math.Sqrt(top),
            [FlowNumbers.Swing] = run.Swing,
            [FlowNumbers.Drift] = run.Drift,
        };
        var notes = new List<string>(fc.Notes);
        // Averages over the readings the fields were averaged over (above).
        var tail = samples.Skip(samples.Count - take).ToList();
        if (tail.Count > 0)
        {
            double a = tail.Average(t => t.A), b = tail.Average(t => t.B), c = tail.Average(t => t.C);
            if (fc.Kind == StudyKind.WindTunnel)
            {
                double q = 0.5 * fc.Fluid.Density * fc.Speed * fc.Speed * fc.FrontalArea;
                numbers[FlowNumbers.Drag] = a; numbers[FlowNumbers.Lift] = b; numbers[FlowNumbers.SideForce] = c;
                numbers[FlowNumbers.FrontalArea] = fc.FrontalArea;
                numbers[FlowNumbers.DragCoefficient] = a / q; numbers[FlowNumbers.LiftCoefficient] = b / q;
            }
            else
            {
                numbers[FlowNumbers.PressureDrop] = a; numbers[FlowNumbers.FlowRateIn] = b; numbers[FlowNumbers.FlowRate] = c;
                numbers[FlowNumbers.MeanSpeed] = b / fc.InletArea;
                double gap = (b - c) / Math.Max(Math.Abs(b), 1e-30);
                if (Math.Abs(gap) > 0.005 && run.State != RunState.Running)
                    notes.Add($"Flow in and flow out differ by {Math.Abs(gap):P1} over the stretch the numbers are averaged over ({(gap > 0 ? "less leaves than comes in" : "more leaves than comes in")}); the flow rate given is what leaves.");
            }
        }
        double tau0 = fc.Solver.Tau0;
        string stretch = $"{take * run.SampleEvery * fc.StepSeconds:0.###} s";
        notes.Add(run.State switch
        {
            RunState.Settled when swings && !double.IsNaN(run.LongDrift) => $"The flow does not settle to one state: the readings keep swinging by {run.Swing:P0} top to bottom. Its averages have settled: over the last quarter of the run's {s.Steps} steps against the quarter before they agree to {run.LongDrift:P1}. The numbers and the pictures are averages over the last {stretch} of flow; averages over stretches that long wander by about {run.Drift:P1}.",
            RunState.Settled when swings => $"The flow does not settle to one state: the readings keep swinging by {run.Swing:P0} top to bottom, and the swing is not dying away. The numbers and the pictures are averages over the last {stretch} of flow; those averages agree to {run.Drift:P1}.",
            RunState.Settled when !double.IsNaN(run.LongDrift) => $"The flow settled slowly: after {s.Steps} steps the average over the last quarter of the run against the quarter before agree to {run.LongDrift:P1}. The numbers and the pictures are averages over the last {stretch} of flow.",
            RunState.Settled => $"The flow settled after {s.Steps} steps ({s.Steps * fc.StepSeconds:0.###} s of flow); the numbers moved less than {Math.Max(run.Drift, 0.0001):P1} over the last stretch. The numbers and the pictures are averages over the last {stretch} of flow.",
            RunState.StepLimit => $"The flow had not settled when the run reached its limit of {s.Steps} steps (still moving {run.Drift:P1} between stretches, swinging {run.Swing:P0}): treat the numbers as rough.",
            RunState.Unstable => "The run broke down (speeds grew without limit); the numbers are not to be used. A finer resolution or a lower speed usually cures it.",
            RunState.Stopped => $"Stopped after {s.Steps} steps, before the flow settled: the numbers are a preview.",
            _ => $"Still running ({s.Steps} steps): the numbers are a preview.",
        });
        // What the grid does: where it is too coarse for the flow, a modelled (eddy) viscosity is added to keep the run
        // stable. Its share of the fluid's own viscosity beside the walls says how much it adds to the wall friction.
        double share = s.WallEddyShare();
        numbers[FlowNumbers.WallEddyShare] = share;
        bool turbulent = fc.Kind == StudyKind.PipeFlow ? fc.Reynolds > 2300 : fc.Reynolds > 1000;
        if (fc.Kind == StudyKind.PipeFlow)
        {
            if (turbulent)
                notes.Add($"At Reynolds {FlowText.Count(fc.Reynolds)} flow in a pipe is turbulent. The grid cannot show the thin layer at the wall where most of the loss is made; it is modelled (an added viscosity, {FlowText.Share(share, "the fluid's own")} beside the walls), so the pressure drop is an estimate, not yet checked against measured pipe friction.");
            else if (share > 0.05)
                notes.Add($"The flow is smooth (laminar) at Reynolds {FlowText.Count(fc.Reynolds)}, but the grid is coarse for it: to keep the run stable a modelled viscosity is added, and beside the walls it comes to {FlowText.Share(share, "the fluid's own")}. That raises the pressure drop by a third to all of that share: {ChannelRecord}; {BentChannelRecord}. A finer resolution lowers it.");
        }
        else
        {
            if (share > 0.05 || turbulent)
                notes.Add($"At Reynolds {FlowText.Count(fc.Reynolds)} the grid is coarse for this flow: {(turbulent ? "the eddies in it are far smaller than a cell and are " : "the thinnest layers are ")}modelled by an added viscosity ({FlowText.Share(share, "the fluid's own")} beside the walls), so forces are an estimate — {SphereRecord}. Read them as rough, and the flow's pattern as a guide.");
        }
        return new FlowResult
        {
            Kind = fc.Kind, State = run.State,
            OriginX = g.OriginX, OriginY = g.OriginY, OriginZ = g.OriginZ, Dx = g.Dx,
            Cells = cells, Ux = ux, Uy = uy, Uz = uz, Pressure = p,
            Numbers = numbers, Notes = notes, History = run.Samples.ToList(),
        };
    }

    // ------------------------------------------------------------------ keeping

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("TZFLOW");
    /// <summary>1: every cell of the box, solid ones as bits. 2: the fluid cells only (runs along x), and the readings.</summary>
    private const byte Version = 2;

    /// <summary>
    /// Writes the result: "TZFLOW", a version byte, then (deflated) the grid, the numbers, the notes, the fluid cells
    /// (as runs along each row), the speeds of the fluid cells as half floats, their pressures as floats, the readings.
    /// </summary>
    public void Write(Stream stream)
    {
        stream.Write(Magic);
        stream.WriteByte(Version);
        using var z = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true);
        using var w = new BinaryWriter(z, Encoding.UTF8, leaveOpen: true);
        w.Write((byte)Kind); w.Write((byte)State);
        w.Write(OriginX); w.Write(OriginY); w.Write(OriginZ); w.Write(Dx);
        w.Write(Numbers.Count);
        foreach (var (k, v) in Numbers) { w.Write(k); w.Write(v); }
        w.Write(Notes.Count);
        foreach (var note in Notes) w.Write(note);
        Cells.Write(w);
        int n = Count;
        foreach (var arr in new[] { Ux, Uy, Uz })
            for (int i = 0; i < n; i++) w.Write((Half)arr[i]);
        for (int i = 0; i < n; i++) w.Write(Pressure[i]);
        w.Write(History.Count);
        foreach (var h in History) { w.Write(h.Step); w.Write(h.A); w.Write(h.B); w.Write(h.C); }
    }

    public static FlowResult Read(Stream stream)
    {
        var head = new byte[Magic.Length + 1];
        stream.ReadExactly(head);
        if (!head.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException("Not a flow result.");
        byte version = head[^1];
        if (version > Version) throw new InvalidDataException($"A flow result of version {version}, newer than this program reads.");
        using var z = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
        using var r = new BinaryReader(z, Encoding.UTF8, leaveOpen: true);
        var kind = (StudyKind)r.ReadByte(); var state = (RunState)r.ReadByte();
        int nx = 0, ny = 0, nz = 0;
        if (version == 1) { nx = r.ReadInt32(); ny = r.ReadInt32(); nz = r.ReadInt32(); }
        double ox = r.ReadDouble(), oy = r.ReadDouble(), oz = r.ReadDouble(), dx = r.ReadDouble();
        var numbers = new Dictionary<string, double>();
        for (int k = r.ReadInt32(); k > 0; k--) { var key = r.ReadString(); numbers[key] = r.ReadDouble(); }
        var notes = new List<string>();
        for (int k = r.ReadInt32(); k > 0; k--) notes.Add(r.ReadString());
        if (version == 1)
        {
            // Every cell of the box: the solid ones as bits, then values for all cells (solid ones at rest).
            int boxN = nx * ny * nz;
            var bits = r.ReadBytes((boxN + 7) / 8);
            var solid = new byte[boxN];
            for (int i = 0; i < boxN; i++) solid[i] = (byte)((bits[i >> 3] >> (i & 7)) & 1);
            var cells1 = CellIndex.FromMask(solid, nx, ny, nz);
            var box = cells1.BoxIndices();
            float[] Box(Func<float> read) { var all = new float[boxN]; for (int i = 0; i < boxN; i++) all[i] = read(); var a = new float[box.Length]; for (int k = 0; k < box.Length; k++) a[k] = all[box[k]]; return a; }
            var ux1 = Box(() => (float)r.ReadHalf()); var uy1 = Box(() => (float)r.ReadHalf()); var uz1 = Box(() => (float)r.ReadHalf());
            var p1 = Box(r.ReadSingle);
            return new FlowResult
            {
                Kind = kind, State = state, OriginX = ox, OriginY = oy, OriginZ = oz, Dx = dx,
                Cells = cells1, Ux = ux1, Uy = uy1, Uz = uz1, Pressure = p1, Numbers = numbers, Notes = notes,
            };
        }
        var cells = CellIndex.Read(r);
        int n = cells.Count;
        float[] Halves() { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = (float)r.ReadHalf(); return a; }
        var ux = Halves(); var uy = Halves(); var uz = Halves();
        var p = new float[n];
        for (int i = 0; i < n; i++) p[i] = r.ReadSingle();
        var history = new List<MonitorSample>();
        for (int k = r.ReadInt32(); k > 0; k--) history.Add(new MonitorSample(r.ReadInt64(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble()));
        return new FlowResult
        {
            Kind = kind, State = state, OriginX = ox, OriginY = oy, OriginZ = oz, Dx = dx,
            Cells = cells, Ux = ux, Uy = uy, Uz = uz, Pressure = p, Numbers = numbers, Notes = notes, History = history,
        };
    }

    /// <summary>Writes the result as version 1 (the whole box) — kept so a test can show old results still read.</summary>
    internal void WriteVersion1(Stream stream)
    {
        stream.Write(Magic);
        stream.WriteByte(1);
        using var z = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true);
        using var w = new BinaryWriter(z, Encoding.UTF8, leaveOpen: true);
        w.Write((byte)Kind); w.Write((byte)State);
        w.Write(Nx); w.Write(Ny); w.Write(Nz);
        w.Write(OriginX); w.Write(OriginY); w.Write(OriginZ); w.Write(Dx);
        w.Write(Numbers.Count);
        foreach (var (k, v) in Numbers) { w.Write(k); w.Write(v); }
        w.Write(Notes.Count);
        foreach (var note in Notes) w.Write(note);
        int boxN = Nx * Ny * Nz;
        var at = new int[boxN];
        Array.Fill(at, -1);
        var box = Cells.BoxIndices();
        for (int k = 0; k < box.Length; k++) at[box[k]] = k;
        var bits = new byte[(boxN + 7) / 8];
        for (int i = 0; i < boxN; i++) if (at[i] < 0) bits[i >> 3] |= (byte)(1 << (i & 7));
        w.Write(bits);
        foreach (var arr in new[] { Ux, Uy, Uz })
            for (int i = 0; i < boxN; i++) w.Write((Half)(at[i] < 0 ? 0f : arr[at[i]]));
        for (int i = 0; i < boxN; i++) w.Write(at[i] < 0 ? 0f : Pressure[at[i]]);
    }
}
