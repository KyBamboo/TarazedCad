using TarazedCad.Core.Threads;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Hardware;

/// <summary>A cosmetic thread of a part, in part coordinates.</summary>
public sealed record PartThread(int Body, ThreadSize Size, bool Internal, Vec3d Origin, Vec3d Direction, double Length, double Radius);

/// <summary>Bodies and threads of one part instance, in part coordinates.</summary>
public sealed class HardwareModel
{
    public List<(Shape Shape, string Name, ColorRgba Color)> Bodies { get; } = new();
    public List<PartThread> Threads { get; } = new();
}

/// <summary>
/// Builds catalogue parts from kernel primitives. Part coordinates: Z is the part axis and z = 0 is the seating plane —
/// the bearing face under a screw head (head up, shank down −Z), the top of a countersunk head, the face a nut or washer
/// sits on, the base of a standoff, the outer panel face for bulkhead connectors (mating side up).
/// </summary>
public static class HardwareBuilder
{
    public static readonly ColorRgba Steel = ColorRgba.FromSrgb8(158, 161, 166);
    public static readonly ColorRgba Zinc = ColorRgba.FromSrgb8(190, 192, 196);
    public static readonly ColorRgba Gold = ColorRgba.FromSrgb8(212, 175, 72);
    public static readonly ColorRgba Nickel = ColorRgba.FromSrgb8(205, 206, 210);

    public static HardwareModel Build(IGeometryKernel k, HardwarePart part, HardwareSize size, double length, int shankCode = 1, double panelThickness = 1.6)
    {
        // size.D holds the table dimensions of the part (mm), in the order named by HardwarePart.DimNames. ch = chamfer
        // at the screw tip: one pitch, at most a quarter of the diameter.
        var t = size.ThreadSize;
        var d = size.D;
        var m = new HardwareModel();
        double dia = t.MajorDiameter, r = dia / 2, rMin = t.BasicMinorDiameter / 2, ch = Math.Min(t.Pitch, 0.25 * dia);
        // ISO 4762 reference thread length b = 2d + 12 (metric); ASME B18.3 LT = 2D + 0.50 in.
        double b = t.IsMetric ? 2 * dia + 12 : 2 * dia + 12.7;
        if (part.HasLength && !(length > 0)) throw new KernelException("The part length must be positive.");
        switch (part.Shape)
        {
            case HardwareShape.SocketHead:
                {
                    // ISO 4762 symbols: dk head Ø, k head height, s hex key across flats, t key depth. Half profile
                    // from the chamfered tip up the shank to a head with a small edge chamfer c; the hex socket is cut
                    // from the top.
                    double dk = d[0], kh = d[1], s = d[2], depth = d[3], c = 0.06 * dk;
                    var body = Rev(k, (0, -length), (r - ch, -length), (r, -length + ch), (r, 0), (dk / 2, 0), (dk / 2, kh - c), (dk / 2 - c, kh), (0, kh));
                    body = Sub(k, body, Hex(k, s, kh - depth, kh + 1));
                    Screw(m, body, part, size, length, t, r, ch, b, 0);
                    break;
                }
            case HardwareShape.ButtonHead:
            case HardwareShape.PanHead:
                {
                    double dk = d[0], kh = d[1];
                    double f = part.Shape == HardwareShape.ButtonHead ? 0.2 : 0.5;
                    var body = RevDome(k, length, r, ch, dk, kh, f);
                    if (part.Shape == HardwareShape.ButtonHead) body = Sub(k, body, Hex(k, d[2], kh - d[3], kh + 1));
                    else
                    {
                        // Pan head: a simple cross recess, two crossed slots 0.55·dk long, 0.16·dk wide, half the head
                        // deep.
                        double l = 0.55 * dk, w = 0.16 * dk, dep = 0.5 * kh;
                        body = Sub(k, body, k.Box(new Frame3d(new Vec3d(-l / 2, -w / 2, kh - dep), Vec3d.UnitX, Vec3d.UnitY), l, w, dep + 1),
                                            k.Box(new Frame3d(new Vec3d(-w / 2, -l / 2, kh - dep), Vec3d.UnitX, Vec3d.UnitY), w, l, dep + 1));
                    }
                    Screw(m, body, part, size, length, t, r, ch, b, 0);
                    break;
                }
            case HardwareShape.FlatHead:
                {
                    double dk = d[0], kh = d[1];
                    if (length <= kh + ch) throw new KernelException("A countersunk screw must be longer than its head.");
                    // Countersunk: the head top is z = 0 and the cone narrows from dk/2 to the shank radius at -kh; the
                    // nominal length includes the head, so the threaded shank is length - kh long, starting at z = -kh.
                    var body = Rev(k, (0, 0), (dk / 2, 0), (r, -kh), (r, -length + ch), (r - ch, -length), (0, -length));
                    body = Sub(k, body, Hex(k, d[2], -d[3], 1));
                    Screw(m, body, part, size, length - kh, t, r, ch, b, -kh);
                    break;
                }
            case HardwareShape.HexNut:
                {
                    // 30° chamfer on both faces (the cone meets the face at 0.95·s); the chamfer body extends past the faces
                    // so no face of it is coplanar with the prism's.
                    // s across flats, h height, e across corners (s / cos 30°); the nut is the hex prism intersected
                    // with a revolved double cone, which trims its corners.
                    double s = d[0], h = d[1], e = s / Math.Cos(Math.PI / 6), dw = 0.95 * s, R = e / 2 + 0.5;
                    double c = (R - dw / 2) * Math.Tan(Math.PI / 6), ex = Math.Min(0.5, 0.2 * dw * Math.Tan(Math.PI / 6)), rx = dw / 2 - ex / Math.Tan(Math.PI / 6);
                    var nut = k.Boolean(BooleanOp.Intersect, Hex(k, s, 0, h), new[] { Rev(k, (0, -ex), (rx, -ex), (R, c), (R, h - c), (rx, h + ex), (0, h + ex)) });
                    nut = Sub(k, nut, Cyl(k, rMin, -1, h + 1));
                    m.Bodies.Add((nut, $"{size.Name} nut", Steel));
                    m.Threads.Add(new PartThread(0, t, true, Vec3d.Zero, Vec3d.UnitZ, h, rMin));
                    break;
                }
            case HardwareShape.FlatWasher:
                m.Bodies.Add((Rev(k, (d[0] / 2, 0), (d[1] / 2, 0), (d[1] / 2, d[2]), (d[0] / 2, d[2])), $"{size.Name} washer", Steel));
                break;
            case HardwareShape.SplitLockWasher:
                {
                    double gap = Math.Max(0.6 * d[2], 0.2);
                    var ring = Rev(k, (d[0] / 2, 0), (d[1] / 2, 0), (d[1] / 2, d[2]), (d[0] / 2, d[2]));
                    ring = Sub(k, ring, k.Box(new Frame3d(new Vec3d(d[0] / 2 - 1, -gap / 2, -1), Vec3d.UnitX, Vec3d.UnitY), (d[1] - d[0]) / 2 + 2, gap, d[2] + 2));
                    m.Bodies.Add((ring, $"{size.Name} lock washer", Steel));
                    break;
                }
            case HardwareShape.StandoffMaleFemale:
            case HardwareShape.StandoffFemaleFemale:
                {
                    double af = d[0], stud = d[1];
                    var body = Hex(k, af, 0, length);
                    if (part.Shape == HardwareShape.StandoffMaleFemale)
                    {
                        body = k.Boolean(BooleanOp.Union, body, new[] { Rev(k, (0, -stud), (r - ch, -stud), (r, -stud + ch), (r, 0.5), (0, 0.5)) });
                        double depth = Math.Min(length - 0.5, Math.Max(stud, 1.5 * dia));
                        body = Sub(k, body, Cyl(k, rMin, length - depth, length + 1));
                        m.Bodies.Add((body, $"{size.Name} standoff", Zinc));
                        m.Threads.Add(new PartThread(0, t, false, new Vec3d(0, 0, -stud + ch), Vec3d.UnitZ, stud - ch, r));
                        m.Threads.Add(new PartThread(0, t, true, new Vec3d(0, 0, length), -Vec3d.UnitZ, depth, rMin));
                    }
                    else
                    {
                        body = Sub(k, body, Cyl(k, rMin, -1, length + 1));
                        m.Bodies.Add((body, $"{size.Name} standoff", Zinc));
                        m.Threads.Add(new PartThread(0, t, true, Vec3d.Zero, Vec3d.UnitZ, length, rMin));
                    }
                    break;
                }
            case HardwareShape.PemNut:
                {
                    // Self-clinching nut: head Ø e and height th above the sheet face; below it a shank of Ø c and
                    // length a (A0/A1/A2 by shank code) with a narrower clinch groove next to the head.
                    double e = d[0], th = d[1], c = d[2], a = d[4 + Math.Clamp(shankCode, 0, 2)];
                    var body = Rev(k, (rMin, -a), (c / 2, -a), (c / 2, -0.45 * a), (Math.Max(rMin + 0.1, 0.44 * c), -0.45 * a), (Math.Max(rMin + 0.1, 0.44 * c), 0), (e / 2, 0), (e / 2, th), (rMin, th));
                    m.Bodies.Add((body, $"PEM S-{size.Name}-{Math.Clamp(shankCode, 0, 2)}", Steel));
                    m.Threads.Add(new PartThread(0, t, true, new Vec3d(0, 0, -a), Vec3d.UnitZ, a + th, rMin));
                    break;
                }
            case HardwareShape.PemStud:
                {
                    double hd = d[0], hh = d[1];
                    var body = Rev(k, (0, 0), (hd / 2, 0), (hd / 2, -hh), (r, -hh), (r, -hh - length + ch), (r - ch, -hh - length), (0, -hh - length));
                    m.Bodies.Add((body, $"PEM FH-{size.Name}", Steel));
                    m.Threads.Add(new PartThread(0, t, false, new Vec3d(0, 0, -hh - length + ch), Vec3d.UnitZ, length - ch, r));
                    break;
                }
            case HardwareShape.SmaBulkhead:
            case HardwareShape.NBulkhead:
            case HardwareShape.TncBulkhead:
                Bulkhead(k, m, part, size, panelThickness);
                break;
            case HardwareShape.NFlangeJack:
                {
                    double sq = d[0], ft = d[1], hole = d[2], sp = d[3], barrel = d[4], rearD = d[5], rearL = d[6];
                    var flange = k.Box(new Frame3d(new Vec3d(-sq / 2, -sq / 2, 0), Vec3d.UnitX, Vec3d.UnitY), sq, sq, ft);
                    foreach (var (x, y) in new[] { (1, 1), (-1, 1), (-1, -1), (1, -1) })
                        flange = Sub(k, flange, k.Cylinder(new Frame3d(new Vec3d(x * sp / 2, y * sp / 2, -1), Vec3d.UnitX, Vec3d.UnitY), hole / 2, ft + 2));
                    var revolved = Rev(k, (0, -rearL), (rearD / 2, -rearL), (rearD / 2, 0.2), (r, 0.2), (r, ft + barrel), (0, ft + barrel));
                    var body = k.Boolean(BooleanOp.Union, flange, new[] { revolved });
                    body = Interface(k, body, ft + barrel, 0.66 * r, 0.11 * r, 0.6 * barrel);
                    m.Bodies.Add((body, "N jack (4-hole flange)", Nickel));
                    m.Threads.Add(new PartThread(0, t, false, new Vec3d(0, 0, ft), Vec3d.UnitZ, barrel, r));
                    break;
                }
        }
        return m;
    }

    private static void Screw(HardwareModel m, Shape body, HardwarePart part, HardwareSize size, double shank, ThreadSize t, double r, double ch, double b, double z0)
    {
        m.Bodies.Add((body, $"{size.Name}x{FormatLength(shank + (part.Shape == HardwareShape.FlatHead ? -z0 : 0), t.IsMetric)} {part.Standard}", Steel));
        var threadLen = Math.Min(shank - ch, b);
        m.Threads.Add(new PartThread(0, t, false, new Vec3d(0, 0, z0 - shank + ch), Vec3d.UnitZ, threadLen, r));
    }

    public static string FormatLength(double mm, bool metric) =>
        metric ? mm.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : (mm / 25.4).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "\"";

    /// <summary>
    /// Rear-mount bulkhead jack: hex flange behind the panel (z from −panel − flange t to −panel), threaded barrel with a
    /// D-flat through the panel to the mating end, a jam nut on the outer face (plus a lock washer for SMA) and a rear
    /// tail. Dims: nut AF, nut t, flange AF, flange t, barrel (from the flange face), centre-to-flat, rear Ø, rear L.
    /// </summary>
    private static void Bulkhead(IGeometryKernel k, HardwareModel m, HardwarePart part, HardwareSize size, double panel)
    {
        var t = size.ThreadSize;
        var d = size.D;
        double nutAf = d[0], nutT = d[1], flAf = d[2], flT = d[3], barrel = d[4], flat = d[5], tailD = d[6], tailL = d[7], r = t.MajorDiameter / 2;
        if (barrel <= panel + nutT + 0.5) throw new KernelException($"The panel is too thick for this connector (barrel {barrel:0.##} mm).");
        double z0 = -panel;
        var body = Hex(k, flAf, z0 - flT, z0);
        body = k.Boolean(BooleanOp.Union, body, new[] { Rev(k, (0, z0 - flT - tailL), (tailD / 2, z0 - flT - tailL), (tailD / 2, z0 - flT + 0.2), (r, z0 - flT + 0.2), (r, z0 + barrel), (0, z0 + barrel)) });
        // D-flat along the threaded barrel (keys the connector in the D-hole).
        body = Sub(k, body, k.Box(new Frame3d(new Vec3d(-r - 1, flat, z0 + 0.05), Vec3d.UnitX, Vec3d.UnitY), 2 * r + 2, r + 1, barrel + 1));
        body = Interface(k, body, z0 + barrel, part.Shape == HardwareShape.SmaBulkhead ? 2.3 : 0.66 * r, part.Shape == HardwareShape.SmaBulkhead ? 0.635 : 0.11 * r,
            part.Shape == HardwareShape.SmaBulkhead ? 1.5 : 0.5 * barrel);
        bool sma = part.Shape == HardwareShape.SmaBulkhead;
        m.Bodies.Add((body, part.Name.Split(',')[0], sma ? Gold : Nickel));
        m.Threads.Add(new PartThread(0, t, false, new Vec3d(0, 0, z0), Vec3d.UnitZ, barrel, r));
        double zNut = 0;
        if (sma)
        {
            // Internal-tooth lock washer (estimate: ID = thread, OD = nut across flats, 0.4 mm).
            m.Bodies.Add((Rev(k, (r + 0.05, 0), (nutAf / 2, 0), (nutAf / 2, 0.4), (r + 0.05, 0.4)), "Lock washer", Steel));
            zNut = 0.4;
        }
        var nut = Sub(k, Hex(k, nutAf, zNut, zNut + nutT), Cyl(k, r + 0.02, zNut - 1, zNut + nutT + 1));
        m.Bodies.Add((nut, "Jam nut", sma ? Gold : Nickel));
    }

    /// <summary>Mating face: a bore of radius <paramref name="boreR"/> and depth <paramref name="depth"/> with a centre contact of radius <paramref name="pinR"/>.</summary>
    private static Shape Interface(IGeometryKernel k, Shape body, double top, double boreR, double pinR, double depth)
    {
        body = Sub(k, body, Cyl(k, boreR, top - depth, top + 1));
        return k.Boolean(BooleanOp.Union, body, new[] { Cyl(k, pinR, top - depth - 0.2, top - 0.3 * depth) });
    }

    // ------------------------------------------------------------------------------------------ primitives

    /// <summary>Solid of revolution about Z from a closed (r, z) polygon (points on the axis allowed).</summary>
    public static Shape Rev(IGeometryKernel k, params (double R, double Z)[] pts)
    {
        // The polygon is drawn on the XZ plane (local u = world X = radius, v = world Z = height) and revolved a full
        // turn about Z. Zero-length segments (repeated points) are dropped.
        var segs = new List<Curve2d>();
        for (int i = 0; i < pts.Length; i++)
        {
            var a = new Vec2d(pts[i].R, pts[i].Z); var b = new Vec2d(pts[(i + 1) % pts.Length].R, pts[(i + 1) % pts.Length].Z);
            if (Vec2d.Distance(a, b) > 1e-9) segs.Add(new LineSeg2d(a, b));
        }
        return k.Revolve(new PlanarProfile(Frame3d.XZ, new Region2d(new Loop2d(segs)).Normalized()), Axis3d.Z, MathX.TwoPi);
    }

    /// <summary>Screw with a domed head (button, pan): shank to z = −length, head from 0 to k with a spherical cap starting at f·k.</summary>
    private static Shape RevDome(IGeometryKernel k, double length, double r, double ch, double dk, double kh, double f)
    {
        double R = dk / 2, zs = f * kh;
        double c = (kh * kh - zs * zs - R * R) / (2 * (kh - zs)); // centre on the axis: R² + (zs − c)² = (kh − c)²
        // The cap arc runs from the head rim (R, zs) at angle a0 up to the top of the axis (0, kh) at 90°.
        double rad = kh - c, a0 = Math.Atan2(zs - c, R);
        var segs = new List<Curve2d>
        {
            new LineSeg2d(new Vec2d(0, -length), new Vec2d(r - ch, -length)), new LineSeg2d(new Vec2d(r - ch, -length), new Vec2d(r, -length + ch)),
            new LineSeg2d(new Vec2d(r, -length + ch), new Vec2d(r, 0)), new LineSeg2d(new Vec2d(r, 0), new Vec2d(R, 0)),
            new LineSeg2d(new Vec2d(R, 0), new Vec2d(R, zs)), new ArcSeg2d(new Vec2d(0, c), rad, a0, Math.PI / 2 - a0),
            new LineSeg2d(new Vec2d(0, kh), new Vec2d(0, -length)),
        };
        return k.Revolve(new PlanarProfile(Frame3d.XZ, new Region2d(new Loop2d(segs)).Normalized()), Axis3d.Z, MathX.TwoPi);
    }

    /// <summary>Hexagonal prism (across flats <paramref name="af"/>, two flats parallel to Y) from z0 to z1.</summary>
    // Circumradius af/√3 (= (af/2) / cos 30°); first vertex at 30°, so there are vertices on ±Y and flats at x = ±af/2.
    public static Shape Hex(IGeometryKernel k, double af, double z0, double z1) =>
        k.Extrude(new PlanarProfile(Frame3d.XY, new Region2d(Loop2d.RegularPolygon(Vec2d.Zero, af / Math.Sqrt(3), 6, Math.PI / 6)).Normalized()), z0, z1);

    public static Shape Cyl(IGeometryKernel k, double r, double z0, double z1) =>
        k.Cylinder(new Frame3d(new Vec3d(0, 0, z0), Vec3d.UnitX, Vec3d.UnitY), r, z1 - z0);

    private static Shape Sub(IGeometryKernel k, Shape a, params Shape[] tools) => k.Boolean(BooleanOp.Subtract, a, tools);
}
