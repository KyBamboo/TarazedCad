using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Flow;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;

namespace FlowLab;

/// <summary>
/// Keeps a study's result in the design (an attachment named after the study, so a run replaces the last one rather
/// than piling up), with the key of what it was worked out from. A result read once is kept in memory beside the
/// attachment's bytes, so drawing it again costs nothing.
/// </summary>
public static class FlowStore
{
    private static readonly byte[] Head = Encoding.ASCII.GetBytes("TZSTUDY1");
    private sealed class Holder { public (string Key, FlowResult Result)? Value; }
    private static readonly ConditionalWeakTable<byte[], Holder> Read = new();

    public static byte[] Pack(string key, FlowResult result)
    {
        var ms = new MemoryStream();
        ms.Write(Head);
        var k = Encoding.UTF8.GetBytes(key);
        ms.WriteByte((byte)k.Length);
        ms.Write(k);
        result.Write(ms);
        return ms.ToArray();
    }

    public static void Save(Document doc, string id, string key, FlowResult result)
    {
        var bytes = Pack(key, result);
        doc.Attachments[id] = bytes;
        Read.AddOrUpdate(bytes, new Holder { Value = (key, result) });
    }

    /// <summary>Stores bytes already packed (on another thread) with the result they hold, so it is not read back.</summary>
    public static void Put(Document doc, string id, byte[] bytes, string key, FlowResult result)
    {
        doc.Attachments[id] = bytes;
        Read.AddOrUpdate(bytes, new Holder { Value = (key, result) });
    }

    /// <summary>The stored result and its key, or null when there is none (or it cannot be read).</summary>
    public static (string Key, FlowResult Result)? Load(Document doc, string id)
    {
        if (!doc.Attachments.TryGetValue(id, out var bytes)) return null;
        return Read.GetValue(bytes, b => new Holder { Value = Unpack(b) }).Value;
    }

    /// <summary>Reads packed bytes (an attachment, or a result file shipped with a sample): the key and the result, or null.</summary>
    public static (string Key, FlowResult Result)? Unpack(byte[] b)
    {
        try
        {
            if (b.Length < Head.Length + 1 || !b.AsSpan(0, Head.Length).SequenceEqual(Head)) return null;
            int n = b[Head.Length];
            var key = Encoding.UTF8.GetString(b, Head.Length + 1, n);
            using var ms = new MemoryStream(b, Head.Length + 1 + n, b.Length - Head.Length - 1 - n);
            return (key, FlowResult.Read(ms));
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or IOException or ArgumentException) { return null; }
    }
}

/// <summary>The numbers of a result in words, as the panel, the dialog and the reports say them.</summary>
public static class FlowSummary
{
    public static string Force(double n)
    {
        if (double.IsNaN(n)) return "–";
        double a = Math.Abs(n);
        return a >= 1 ? $"{FlowText.Sig(n)} N" : a >= 1e-3 ? $"{FlowText.Sig(n * 1e3)} mN" : a >= 1e-6 ? $"{FlowText.Sig(n * 1e6)} µN" : a == 0 ? "0 N" : $"{n:0.##E0} N";
    }

    // Three significant figures, as the numbers are good to (and often less: see the notes).
    public static string Pressure(double pa) => double.IsNaN(pa) ? "–" : Math.Abs(pa) >= 1e4 ? $"{FlowText.Sig(pa / 1000)} kPa" : $"{FlowText.Sig(pa)} Pa";
    public static string Rate(double m3s) => double.IsNaN(m3s) ? "–" : $"{FlowText.Sig(m3s * 60000)} L/min";
    public static string Speed(double ms) => double.IsNaN(ms) ? "–" : $"{FlowText.Sig(ms)} m/s";
    public static string Coefficient(double c) => double.IsNaN(c) ? "–" : Math.Abs(c) < 0.0005 ? "0" : FlowText.Sig(c);

    /// <summary>The headline numbers in one line.</summary>
    public static string Numbers(FlowResult r) => r.Kind == StudyKind.WindTunnel
        ? $"Drag {Force(r.Number(FlowNumbers.Drag))}, lift {Force(r.Number(FlowNumbers.Lift))}; Cd {Coefficient(r.Number(FlowNumbers.DragCoefficient))}, Cl {Coefficient(r.Number(FlowNumbers.LiftCoefficient))}; Reynolds {FlowText.Count(r.Number(FlowNumbers.Reynolds))}."
        : $"Pressure drop {Pressure(r.Number(FlowNumbers.PressureDrop))}, flow {Rate(r.Number(FlowNumbers.FlowRate))}, fastest {Speed(r.Number(FlowNumbers.MaxSpeed))}; Reynolds {FlowText.Count(r.Number(FlowNumbers.Reynolds))}.";

    public static string State(FlowResult r) => r.State switch
    {
        RunState.Settled => r.Number(FlowNumbers.Swing) >= 0.02 ? "settled (its averages; the flow keeps swinging)" : "settled",
        RunState.StepLimit => "stopped at its step limit before settling",
        RunState.Unstable => "broke down",
        RunState.Stopped => "stopped before settling",
        _ => "preview (still running)",
    };
}

/// <summary>
/// What a study draws from its result, as display-only bodies of the Flow workspace: a section plane coloured by
/// speed or pressure, streamlines from a rake of starting points, and the pressure on the design's surface.
/// </summary>
public static class FlowPicture
{
    private sealed class Ranges { public double SpeedTop; public double PLow, PHigh; }
    private static readonly ConditionalWeakTable<FlowResult, Ranges> RangeCache = new();

    // Colour scale ends: speed from 0 to the 99.5th percentile, pressure between the 0.5th and 99.5th (the few cells
    // at a sharp corner would otherwise take the whole scale).
    private static Ranges RangesOf(FlowResult r) => RangeCache.GetValue(r, res =>
    {
        int n = res.Count;
        if (n == 0) return new Ranges { SpeedTop = 1, PLow = -1, PHigh = 1 };
        int stride = Math.Max(1, n / 200_000);
        var sp = new List<double>(); var pr = new List<double>();
        for (int i = 0; i < n; i += stride) { sp.Add(res.SpeedAt(i)); pr.Add(res.Pressure[i]); }
        sp.Sort(); pr.Sort();
        double P(List<double> l, double q) => l[(int)Math.Round(q * (l.Count - 1))];
        double top = P(sp, 0.995), lo = P(pr, 0.005), hi = P(pr, 0.995);
        if (!(top > 0)) top = Math.Max(1e-12, sp[^1]);
        if (!(hi > lo)) { hi = lo + 1e-9; }
        return new Ranges { SpeedTop = top, PLow = lo, PHigh = hi };
    });

    // The pictures' material: their vertex colours as they are, unlit, so a colour on screen is the legend's value.
    private static readonly PbrMaterial DataMaterial = new() { Name = "Flow picture", BaseColor = ColorRgba.White, Roughness = 1, Unlit = true };

    public static void Draw(EvalContext ctx, FlowStudyFeature study, FlowResult r, List<FlowMesh> meshes)
    {
        var rg = RangesOf(r);
        bool bySpeed = study.ColourBy == FlowColour.Speed;
        double lo = bySpeed ? 0 : rg.PLow, hi = bySpeed ? rg.SpeedTop : rg.PHigh;
        study.Scale = (bySpeed ? "speed" : "pressure", lo, hi, bySpeed ? "m/s" : "Pa");
        ColorRgba Col(double v) { var (cr, cg, cb) = FlowColors.Turbo((v - lo) / (hi - lo)); return ColorRgba.FromSrgb8(cr, cg, cb); }
        double Value(double ux, double uy, double uz, double p) => bySpeed ? Math.Sqrt(ux * ux + uy * uy + uz * uz) : p;
        var (blo, bhi) = FlowMesh.Bounds(meshes);
        string what = bySpeed ? "speed" : "pressure";
        string comp = study.ComponentId;
        var box = PictureBox(study, blo, bhi);

        if (study.ShowSection && Section(ctx, study, r, blo, bhi, box, Col, Value) is { } section)
            ctx.AddReferenceBody(section, comp, ColorRgba.White, $"{study.Name}: section ({what})", DataMaterial);
        if (study.ShowStreamlines && Streamlines(study, r, blo, bhi, box, Col, Value) is { } lines)
            ctx.AddReferenceBody(lines, comp, ColorRgba.White, $"{study.Name}: streamlines ({what})", DataMaterial);
        if (study.ShowSurface && Surface(r, meshes, Col, Value) is { } surface)
            ctx.AddReferenceBody(surface, comp, ColorRgba.White, $"{study.Name}: surface ({what})", DataMaterial);
    }

    private static ShapeMesh New(string name)
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Other, Name = name });
        return m;
    }

    private static double Get(Vec3d p, int a) => a == 0 ? p.X : a == 1 ? p.Y : p.Z;

    /// <summary>
    /// The box the section and streamlines keep to (mm), or null for the whole grid. A wind tunnel drawn Around the
    /// Design: a length of the design ahead of it, three behind (the wake), and the design's own size, or half its
    /// length if that is more, above, below and beside. The tunnel itself is far larger (it needs the room for the
    /// flow to be right), and drawn whole it is mostly a wall of the speed the air comes in at.
    /// </summary>
    public static (double[] Lo, double[] Hi)? PictureBox(FlowStudyFeature study, double[] blo, double[] bhi)
    {
        if (study is not WindTunnelFeature { PictureSize: PictureExtent.AroundDesign } wt) return null;
        int a = wt.Axis.Index(), sign = wt.Axis.Sign();
        double len = Math.Max(bhi[a] - blo[a], 1e-6);
        var lo = new double[3]; var hi = new double[3];
        for (int k = 0; k < 3; k++)
        {
            if (k == a) { lo[k] = blo[k] - (sign > 0 ? 1 : 3) * len; hi[k] = bhi[k] + (sign > 0 ? 3 : 1) * len; continue; }
            double m = Math.Max(bhi[k] - blo[k], 0.5 * len);
            lo[k] = blo[k] - m; hi[k] = bhi[k] + m;
        }
        return (lo, hi);
    }

    private static bool Inside((double[] Lo, double[] Hi)? box, double x, double y, double z) =>
        box is not { } bx || (x >= bx.Lo[0] && x <= bx.Hi[0] && y >= bx.Lo[1] && y <= bx.Hi[1] && z >= bx.Lo[2] && z <= bx.Hi[2]);

    /// <summary>Which axis the section is across: as set, or for Auto the side view of a tunnel / the thinnest way through a pipe's box.</summary>
    public static int SectionAxisOf(FlowStudyFeature study, FlowResult r)
    {
        if (study.SectionAxis != SectionAxis.Auto) return (int)study.SectionAxis - 1;
        if (study is WindTunnelFeature wt)
        {
            int flow = wt.Axis.Index(), up = flow == 2 ? 1 : 2;
            return 3 - flow - up;
        }
        int[] n = { r.Nx, r.Ny, r.Nz };
        return n[0] <= n[1] && n[0] <= n[2] ? 0 : n[1] <= n[2] ? 1 : 2;
    }

    // The plane through the fluid: a vertex at each cell centre of the layer (blended with the next layer by where the
    // plane is between them), a square between four fluid cells; both sides drawn.
    private static ShapeMesh? Section(EvalContext ctx, FlowStudyFeature study, FlowResult r, double[] blo, double[] bhi,
        (double[] Lo, double[] Hi)? box, Func<double, ColorRgba> col, Func<double, double, double, double, double> value)
    {
        int a = SectionAxisOf(study, r), b = (a + 1) % 3, c = (a + 2) % 3;
        int[] n = { r.Nx, r.Ny, r.Nz };
        double[] o = { r.OriginX, r.OriginY, r.OriginZ };
        double mid = (blo[a] + bhi[a]) / 2;
        double at = mid + ctx.Length(study.SectionOffset, "Section Offset");
        double lowEnd = o[a] + 0.5 * r.Dx, highEnd = o[a] + (n[a] - 0.5) * r.Dx;
        at = Math.Clamp(at, lowEnd, highEnd);
        var centre = new double[3];
        centre[a] = at; centre[b] = (blo[b] + bhi[b]) / 2; centre[c] = (blo[c] + bhi[c]) / 2;
        // A wind tunnel's section cut round the design has its handle at the section's top (or far side) edge over the
        // design, not in its middle: there it would stand on the design itself.
        if (box is { } bx && study is WindTunnelFeature wt)
            foreach (int k in new[] { b, c })
                if (k != wt.Axis.Index()) centre[k] = Math.Min(bx.Hi[k], o[k] + (n[k] - 0.5) * r.Dx);
        study.SectionAt = (new Vec3d(centre[0], centre[1], centre[2]), a);
        double f = (at - o[a]) / r.Dx - 0.5;
        int k0 = Math.Clamp((int)Math.Floor(f), 0, n[a] - 1), k1 = Math.Min(k0 + 1, n[a] - 1);
        double t = Math.Clamp(f - k0, 0, 1);
        int nb = n[b], nc = n[c];
        var idx = new int[nb * nc];
        var pos = new List<Vec3d>(); var cols = new List<ColorRgba>();
        int Cell(int k, int jb, int jc) { var x = new int[3]; x[a] = k; x[b] = jb; x[c] = jc; return r.Find(x[0], x[1], x[2]); }
        for (int jc = 0; jc < nc; jc++)
            for (int jb = 0; jb < nb; jb++)
            {
                int i0 = Cell(k0, jb, jc), i1 = Cell(k1, jb, jc);
                var q = new double[3];
                q[a] = at; q[b] = o[b] + (jb + 0.5) * r.Dx; q[c] = o[c] + (jc + 0.5) * r.Dx;
                if ((i0 < 0 && i1 < 0) || !Inside(box, q[0], q[1], q[2])) { idx[jb + nb * jc] = -1; continue; }
                double w0 = i0 < 0 ? 0 : i1 < 0 ? 1 : 1 - t, w1 = 1 - w0;
                double V(int i, Func<int, double> get) => i < 0 ? 0 : get(i);
                double ux = w0 * V(i0, i => r.Ux[i]) + w1 * V(i1, i => r.Ux[i]);
                double uy = w0 * V(i0, i => r.Uy[i]) + w1 * V(i1, i => r.Uy[i]);
                double uz = w0 * V(i0, i => r.Uz[i]) + w1 * V(i1, i => r.Uz[i]);
                double p = w0 * V(i0, i => r.Pressure[i]) + w1 * V(i1, i => r.Pressure[i]);
                idx[jb + nb * jc] = pos.Count;
                pos.Add(new Vec3d(q[0], q[1], q[2]));
                cols.Add(col(value(ux, uy, uz, p)));
            }
        var m = New("section");
        var normal = new double[3]; normal[a] = 1;
        var nrm = new Vec3d(normal[0], normal[1], normal[2]);
        int count = pos.Count;
        for (int side = 0; side < 2; side++)
            for (int i = 0; i < count; i++) { m.AddVertex(pos[i], side == 0 ? nrm : -nrm); m.Colors.Add(cols[i]); }
        int tris = 0;
        for (int jc = 0; jc + 1 < nc; jc++)
            for (int jb = 0; jb + 1 < nb; jb++)
            {
                int p00 = idx[jb + nb * jc], p10 = idx[jb + 1 + nb * jc], p01 = idx[jb + nb * (jc + 1)], p11 = idx[jb + 1 + nb * (jc + 1)];
                if (p00 < 0 || p10 < 0 || p01 < 0 || p11 < 0) continue;
                m.AddTriangle(p00, p10, p11, 0); m.AddTriangle(p00, p11, p01, 0);
                m.AddTriangle(count + p00, count + p11, count + p10, 0); m.AddTriangle(count + p00, count + p01, count + p11, 0);
                tris += 4;
            }
        return tris > 0 ? m : null;
    }

    /// <summary>Where the streamlines start: across the inlet (pipe flow), or a rake ahead of the design (wind tunnel).</summary>
    public static List<Vec3d> Seeds(FlowStudyFeature study, FlowResult r, double[] blo, double[] bhi)
    {
        int want = Math.Max(1, study.StreamlineCount);
        var seeds = new List<Vec3d>();
        int[] n = { r.Nx, r.Ny, r.Nz };
        double[] o = { r.OriginX, r.OriginY, r.OriginZ };
        if (study is WindTunnelFeature wt)
        {
            int a = wt.Axis.Index(), sign = wt.Axis.Sign(), b = (a + 1) % 3, c = (a + 2) % 3;
            double len = bhi[a] - blo[a];
            double plane = sign > 0 ? blo[a] - 0.3 * Math.Max(len, 1) : bhi[a] + 0.3 * Math.Max(len, 1);
            plane = Math.Clamp(plane, o[a] + r.Dx, o[a] + (n[a] - 1) * r.Dx);
            int sa = SectionAxisOf(study, r);
            if (wt.StreamlinesStart == StreamlineStart.OnSection && sa != a)
            {
                // A row up the section plane: just off it (0.6 of a cell), on the side the grid has fluid (the half
                // worked out, for a mirrored design; else the side the home view looks from), across the design's
                // own size along the plane's other way and a quarter more each side.
                int u = 3 - a - sa;
                double at = study.SectionAt is { } sec && sec.Axis == sa ? Get(sec.Centre, sa) : (blo[sa] + bhi[sa]) / 2;
                double towards = sa == 1 ? -1 : 1;
                int Probe(double off) { var q = new double[3]; q[a] = plane; q[u] = (blo[u] + bhi[u]) / 2; q[sa] = at + off; return r.FindAt(q[0], q[1], q[2]); }
                double off = 0.6 * r.Dx * towards;
                if (Probe(off) < 0) off = -off;
                double ext = bhi[u] - blo[u], from = blo[u] - 0.25 * ext, to = bhi[u] + 0.25 * ext;
                for (int i = 0; i < want; i++)
                {
                    var q = new double[3];
                    q[a] = plane; q[sa] = at + off; q[u] = from + (to - from) * (i + 0.5) / want;
                    var p = new Vec3d(q[0], q[1], q[2]);
                    if (r.FindAt(p.X, p.Y, p.Z) >= 0) seeds.Add(p);
                }
                return seeds;
            }
            int side = Math.Max(1, (int)Math.Round(Math.Sqrt(want)));
            int across = Math.Max(1, (int)Math.Ceiling(want / (double)side));
            double sb = (bhi[b] - blo[b]) * 0.1, sc = (bhi[c] - blo[c]) * 0.1;
            for (int i = 0; i < side; i++)
                for (int j = 0; j < across && seeds.Count < want; j++)
                {
                    var q = new double[3];
                    q[a] = plane;
                    q[b] = blo[b] - sb + (bhi[b] - blo[b] + 2 * sb) * (i + 0.5) / side;
                    q[c] = blo[c] - sc + (bhi[c] - blo[c] + 2 * sc) * (j + 0.5) / across;
                    var p = new Vec3d(q[0], q[1], q[2]);
                    if (r.FindAt(p.X, p.Y, p.Z) >= 0) seeds.Add(p);
                }
            return seeds;
        }
        // Pipe flow: the fluid cells one layer in from the inlet's side, nearest the inlet's place.
        if (study is not PipeFlowFeature pf || pf.Openings is not { } op) return seeds;
        int ax = op.In.Side.Index(), sgn = op.In.Side.Sign();
        int layer = sgn > 0 ? n[ax] - 2 : 1;
        int ub = (ax + 1) % 3, uc = (ax + 2) % 3;
        var cells = new List<(int B, int C)>();
        for (int jc = 0; jc < n[uc]; jc++)
            for (int jb = 0; jb < n[ub]; jb++)
            {
                var x = new int[3]; x[ax] = layer; x[ub] = jb; x[uc] = jc;
                if (r.Find(x[0], x[1], x[2]) >= 0) cells.Add((jb, jc));
            }
        if (cells.Count == 0) return seeds;
        // Keep the patch joined to the cell nearest the inlet's place (other openings on the same side stay out).
        (int B, int C) start = cells[0];
        if (op.In.NearX.HasValue || op.In.NearY.HasValue || op.In.NearZ.HasValue)
        {
            double[] near = { op.In.NearX ?? 0, op.In.NearY ?? 0, op.In.NearZ ?? 0 };
            start = cells.OrderBy(cb => Math.Pow(o[ub] + (cb.B + 0.5) * r.Dx - near[ub], 2) + Math.Pow(o[uc] + (cb.C + 0.5) * r.Dx - near[uc], 2)).First();
        }
        var set = cells.ToHashSet();
        var patch = new HashSet<(int, int)> { start };
        var queue = new Queue<(int B, int C)>(); queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var (pb, pc) = queue.Dequeue();
            foreach (var d in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                var nxt = (pb + d.Item1, pc + d.Item2);
                if (set.Contains(nxt) && patch.Add(nxt)) queue.Enqueue(nxt);
            }
        }
        var list = patch.OrderBy(p => p.Item2).ThenBy(p => p.Item1).ToList();
        int minB = list.Min(p => p.Item1), maxB = list.Max(p => p.Item1), minC = list.Min(p => p.Item2), maxC = list.Max(p => p.Item2);
        int sideN = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(want * (double)(maxB - minB + 1) * (maxC - minC + 1) / list.Count)));
        for (int i = 0; i < sideN; i++)
            for (int j = 0; j < sideN; j++)
            {
                double fb = minB + (maxB - minB + 1) * (i + 0.5) / sideN - 0.5, fc = minC + (maxC - minC + 1) * (j + 0.5) / sideN - 0.5;
                if (!patch.Contains(((int)Math.Round(fb), (int)Math.Round(fc)))) continue;
                var q = new double[3];
                q[ax] = o[ax] + (layer + 0.5) * r.Dx; q[ub] = o[ub] + (fb + 0.5) * r.Dx; q[uc] = o[uc] + (fc + 0.5) * r.Dx;
                seeds.Add(new Vec3d(q[0], q[1], q[2]));
            }
        return seeds;
    }

    /// <summary>
    /// One streamline from a seed: steps of half a cell along the flow (midpoint rule) until it stops, meets a wall, or
    /// leaves the grid or the picture's box (when one is given).
    /// </summary>
    public static List<(Vec3d P, double V)> Trace(FlowResult r, Vec3d seed, Func<double, double, double, double, double> value, double slow,
        (double[] Lo, double[] Hi)? box = null)
    {
        var pts = new List<(Vec3d, double)>();
        double h = 0.5 * r.Dx;
        int max = 6 * (r.Nx + r.Ny + r.Nz);
        var p = seed;
        for (int k = 0; k < max; k++)
        {
            if (r.FindAt(p.X, p.Y, p.Z) < 0 || !Inside(box, p.X, p.Y, p.Z)) break;
            var s = r.Sample(p.X, p.Y, p.Z);
            double sp = Math.Sqrt(s.Ux * s.Ux + s.Uy * s.Uy + s.Uz * s.Uz);
            pts.Add((p, value(s.Ux, s.Uy, s.Uz, s.P)));
            if (sp < slow) break;
            var mid = p + new Vec3d(s.Ux, s.Uy, s.Uz) * (0.5 * h / sp);
            if (r.FindAt(mid.X, mid.Y, mid.Z) < 0) break;
            var sm = r.Sample(mid.X, mid.Y, mid.Z);
            double spm = Math.Sqrt(sm.Ux * sm.Ux + sm.Uy * sm.Uy + sm.Uz * sm.Uz);
            if (spm < slow) break;
            p += new Vec3d(sm.Ux, sm.Uy, sm.Uz) * (h / spm);
        }
        return pts;
    }

    private static ShapeMesh? Streamlines(FlowStudyFeature study, FlowResult r, double[] blo, double[] bhi,
        (double[] Lo, double[] Hi)? box, Func<double, ColorRgba> col, Func<double, double, double, double, double> value)
    {
        var seeds = Seeds(study, r, blo, bhi);
        if (seeds.Count == 0) return null;
        double size = Math.Max(bhi[0] - blo[0], Math.Max(bhi[1] - blo[1], bhi[2] - blo[2]));
        double radius = Math.Max(0.15 * r.Dx, size / 400);
        double slow = 1e-3 * Math.Max(1e-12, RangesOf(r).SpeedTop);
        var m = New("streamlines");
        const int sides = 6;
        foreach (var seed in seeds)
        {
            var pts = Trace(r, seed, value, slow, box);
            if (pts.Count < 2) continue;
            // A tube along the line: a ring of six round each point, turned with the line (each ring's frame is the last
            // one's, set square to the new direction).
            Vec3d prevU = Vec3d.Zero;
            int first = m.Positions.Count;
            for (int i = 0; i < pts.Count; i++)
            {
                var dir = (i + 1 < pts.Count ? pts[i + 1].P : pts[i].P) - (i > 0 ? pts[i - 1].P : pts[i].P);
                if (dir.IsZero()) dir = Vec3d.UnitX;
                dir = dir.Normalized();
                var u = prevU.IsZero() ? dir.AnyPerpendicular().Normalized() : (prevU - dir * Vec3d.Dot(prevU, dir));
                if (u.IsZero()) u = dir.AnyPerpendicular();
                u = u.Normalized();
                var v = Vec3d.Cross(dir, u);
                prevU = u;
                var c = col(pts[i].V);
                for (int k = 0; k < sides; k++)
                {
                    double ang = 2 * Math.PI * k / sides;
                    var nrm = u * Math.Cos(ang) + v * Math.Sin(ang);
                    m.AddVertex(pts[i].P + nrm * radius, nrm);
                    m.Colors.Add(c);
                }
            }
            for (int i = 0; i + 1 < pts.Count; i++)
                for (int k = 0; k < sides; k++)
                {
                    int a0 = first + i * sides + k, a1 = first + i * sides + (k + 1) % sides;
                    int b0 = a0 + sides, b1 = a1 + sides;
                    m.AddTriangle(a0, a1, b1, 0); m.AddTriangle(a0, b1, b0, 0);
                }
        }
        return m.IsEmpty ? null : m;
    }

    // The design's own triangles, each corner coloured by what the fluid does just off the surface there (half a
    // cell out, on the side that is fluid), lifted a hair off the surface so it shows over the body.
    private static ShapeMesh? Surface(FlowResult r, List<FlowMesh> meshes, Func<double, ColorRgba> col, Func<double, double, double, double, double> value)
    {
        var m = New("surface");
        foreach (var fm in meshes)
        {
            int nv = fm.Positions.Length / 3, first = m.Positions.Count;
            var normals = new Vec3d[nv];
            for (int t = 0; t < fm.Triangles.Length; t += 3)
            {
                var (ax, ay, az) = fm.Point(fm.Triangles[t]); var (bx, by, bz) = fm.Point(fm.Triangles[t + 1]); var (cx, cy, cz) = fm.Point(fm.Triangles[t + 2]);
                var nn = Vec3d.Cross(new Vec3d(bx - ax, by - ay, bz - az), new Vec3d(cx - ax, cy - ay, cz - az));
                for (int k = 0; k < 3; k++) normals[fm.Triangles[t + k]] += nn;
            }
            for (int i = 0; i < nv; i++)
            {
                var (px, py, pz) = fm.Point(i);
                var p = new Vec3d(px, py, pz);
                var nrm = normals[i].IsZero() ? Vec3d.UnitZ : normals[i].Normalized();
                var outP = p + nrm * (0.75 * r.Dx);
                var inP = p - nrm * (0.75 * r.Dx);
                bool outside = r.FindAt(outP.X, outP.Y, outP.Z) >= 0;
                var probe = outside ? outP : r.FindAt(inP.X, inP.Y, inP.Z) >= 0 ? inP : outP;
                var s = r.Sample(probe.X, probe.Y, probe.Z);
                var lift = (outside ? nrm : -nrm) * (0.02 * r.Dx);
                m.AddVertex(p + lift, outside ? nrm : -nrm);
                m.Colors.Add(col(value(s.Ux, s.Uy, s.Uz, s.P)));
            }
            for (int t = 0; t < fm.Triangles.Length; t += 3)
                m.AddTriangle(first + fm.Triangles[t], first + fm.Triangles[t + 1], first + fm.Triangles[t + 2], 0);
        }
        return m.IsEmpty ? null : m;
    }

    /// <summary>The legend: colours from the top of the scale to the bottom, with the value at each.</summary>
    public static List<(ColorRgba Color, string Text)> Legend(FlowStudyFeature study, int steps = 7)
    {
        var list = new List<(ColorRgba, string)>();
        if (study.Scale is not { } s) return list;
        for (int k = steps - 1; k >= 0; k--)
        {
            double x = k / (double)(steps - 1);
            double v = s.Low + x * (s.High - s.Low);
            var (cr, cg, cb) = FlowColors.Turbo(x);
            list.Add((ColorRgba.FromSrgb8(cr, cg, cb), s.Unit == "Pa" ? FlowSummary.Pressure(v) : FlowSummary.Speed(v)));
        }
        return list;
    }

    internal static string Invariant(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
