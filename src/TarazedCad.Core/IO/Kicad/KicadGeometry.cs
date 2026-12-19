using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.IO.Kicad;

public enum KicadHoleKind { Pad, Via, MountingHole }

/// <summary>A drilled hole in board (world) coordinates.</summary>
public sealed class KicadHole
{
    public required Loop2d Loop { get; init; }
    public Vec2d Center { get; init; }
    /// <summary>Round: the diameter. Slots: the slot width.</summary>
    public double Diameter { get; init; }
    /// <summary>Slot length (overall), 0 for round holes.</summary>
    public double SlotLength { get; init; }
    public bool Plated { get; init; }
    public KicadHoleKind Kind { get; init; }
    /// <summary>Owning footprint (null for vias).</summary>
    public KicadFootprint? Footprint { get; init; }
    public string Pad { get; init; } = "";
}

/// <summary>
/// Maps KiCad board coordinates (mm, Y down) to TarazedCad's board frame (mm, Y up, board bottom at Z = 0, top at Z =
/// thickness) and builds the board outline and drill holes in it. <see cref="Origin"/> is the KiCad point placed at
/// the world origin.
/// </summary>
public sealed class KicadGeometry
{
    public KicadGeometry(KicadBoard board, Vec2d origin) { Board = board; Origin = origin; }

    public KicadBoard Board { get; }
    public Vec2d Origin { get; }
    public double Thickness => Board.Thickness;

    /// <summary>KiCad board point → world XY (Y flipped).</summary>
    public Vec2d ToWorld(Vec2d k) => new(k.X - Origin.X, Origin.Y - k.Y);
    public Vec2d ToKicad(Vec2d w) => new(w.X + Origin.X, Origin.Y - w.Y);

    /// <summary>
    /// Footprint component placement in the board frame, as KiCad's 3D viewer and STEP exporter place footprints:
    /// T(x, −y, surface) · Rz(orientation) and, on the bottom side, · Rx(π) (KiCad: Ry(π)·Rz(π), the same matrix), so the
    /// component's local Z points away from the board on either side and its XY is the footprint as drawn in the library.
    /// </summary>
    public Mat4d FootprintPlacement(KicadFootprint fp)
    {
        var p = ToWorld(fp.Position);
        var m = Mat4d.Translate(p.X, p.Y, fp.Side == KicadSide.Top ? Thickness : 0) * Mat4d.Rotate(Vec3d.UnitZ, fp.Angle * Math.PI / 180);
        if (fp.Side == KicadSide.Bottom) m *= Mat4d.Rotate(Vec3d.UnitX, Math.PI);
        return Snap(m);
    }

    /// <summary>Footprint-local KiCad coordinates → the footprint component's XY (see <see cref="FootprintPlacement"/>).</summary>
    public static Vec2d LocalToComponent(KicadFootprint fp, Vec2d local) => new(local.X, fp.Side == KicadSide.Top ? -local.Y : local.Y);

    /// <summary>
    /// KiCad's 3D model matrix (3d_math.cpp CalcModelMatrix): T(offset) · Rz(−rz) · Ry(−ry) · Rx(−rx) · S(scale), offset in
    /// mm and angles in degrees, applied in the footprint component's frame.
    /// </summary>
    public static Mat4d ModelMatrix(KicadModelRef m)
    {
        const double d = Math.PI / 180;
        var r = Mat4d.Rotate(Vec3d.UnitZ, -m.Rotation.Z * d) * Mat4d.Rotate(Vec3d.UnitY, -m.Rotation.Y * d) * Mat4d.Rotate(Vec3d.UnitX, -m.Rotation.X * d);
        return Snap(Mat4d.Translate(m.Offset) * r * Mat4d.Scale(m.Scale));
    }

    /// <summary>Removes 1e-16 noise from quarter-turn rotations so placements compare exactly.</summary>
    public static Mat4d Snap(Mat4d m)
    {
        var a = m.ToRowMajor();
        for (int i = 0; i < 12; i++)
        {
            if (i % 4 == 3) continue;
            var r = Math.Round(a[i]);
            if (Math.Abs(a[i] - r) < 1e-12) a[i] = r;
        }
        return Mat4d.FromRowMajor(a);
    }

    // ------------------------------------------------------------------ outline

    /// <summary>Every Edge.Cuts curve (board level and inside footprints) in world coordinates.</summary>
    public List<Curve2d> EdgeCurves()
    {
        var list = new List<Curve2d>();
        foreach (var c in Board.EdgeCuts) list.Add(c.Transformed(ToWorld));
        foreach (var fp in Board.Footprints)
            foreach (var c in fp.EdgeCuts) list.Add(c.Transformed(p => ToWorld(fp.ToBoard(p))));
        return list;
    }

    /// <summary>
    /// Board regions: Edge.Cuts chained into closed loops (ends within <paramref name="tolerance"/> join), nested by
    /// containment — outer outlines, internal cut-outs as holes, islands inside cut-outs as further regions.
    /// </summary>
    public List<Region2d> Outline(out List<string> problems, double tolerance = 0.02)
    {
        problems = new List<string>();
        var loops = ChainLoops(EdgeCurves(), tolerance, problems);
        return Nest(loops);
    }

    public static List<Loop2d> ChainLoops(List<Curve2d> curves, double tol, List<string> problems)
    {
        var loops = new List<Loop2d>();
        var open = new List<Curve2d>();
        foreach (var c in curves)
        {
            if (c.IsClosed) loops.Add(new Loop2d(c));
            else open.Add(c);
        }
        var used = new bool[open.Count];
        // Spatial hash of curve ends.
        var grid = new Dictionary<(long, long), List<(int Index, bool AtStart)>>();
        double cell = Math.Max(tol * 4, 1e-6);
        (long, long) Cell(Vec2d p) => ((long)Math.Floor(p.X / cell), (long)Math.Floor(p.Y / cell));
        for (int i = 0; i < open.Count; i++)
        {
            foreach (var (p, atStart) in new[] { (open[i].Start, true), (open[i].End, false) })
            {
                var k = Cell(p);
                if (!grid.TryGetValue(k, out var l)) grid[k] = l = new();
                l.Add((i, atStart));
            }
        }
        (int Index, bool AtStart)? Near(Vec2d p)
        {
            var (cx, cy) = Cell(p);
            (int, bool)? best = null; double bestD = tol;
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (grid.TryGetValue((cx + dx, cy + dy), out var l))
                        foreach (var (idx, s) in l)
                        {
                            if (used[idx]) continue;
                            var q = s ? open[idx].Start : open[idx].End;
                            var d = Vec2d.Distance(p, q);
                            if (d <= bestD) { bestD = d; best = (idx, s); }
                        }
            return best;
        }
        for (int i = 0; i < open.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var chain = new List<Curve2d> { open[i] };
            var start = open[i].Start;
            bool closed = false;
            while (true)
            {
                var end = chain[^1].End;
                if (chain.Count > 1 && Vec2d.Distance(end, start) <= tol) { closed = true; break; }
                var next = Near(end);
                if (next == null)
                {
                    if (chain.Count == 1 && Vec2d.Distance(end, start) <= tol) closed = true;
                    break;
                }
                used[next.Value.Index] = true;
                var c = open[next.Value.Index];
                chain.Add(next.Value.AtStart ? c : c.Reversed());
            }
            if (!closed)
            {
                var gap = chain[^1].End;
                problems.Add($"The board outline is not closed near ({gap.X:0.###}, {gap.Y:0.###}) mm (Edge.Cuts gap larger than {tol} mm).");
                continue;
            }
            loops.Add(new Loop2d(Weld(chain)));
        }
        return loops;
    }

    /// <summary>Makes consecutive curves share exact end points (lines move to their neighbours; curved ends stay).</summary>
    private static List<Curve2d> Weld(List<Curve2d> chain)
    {
        int n = chain.Count;
        var result = new List<Curve2d>(chain);
        for (int i = 0; i < n; i++)
        {
            var a = result[i]; var b = result[(i + 1) % n];
            if (a.End.Equals(b.Start)) continue;
            if (b is LineSeg2d lb) result[(i + 1) % n] = new LineSeg2d(a.End, lb.B);
            else if (a is LineSeg2d la) result[i] = new LineSeg2d(la.A, b.Start);
        }
        return result;
    }

    /// <summary>Even-odd nesting of closed loops into normalised regions.</summary>
    public static List<Region2d> Nest(List<Loop2d> loops)
    {
        var polys = loops.Select(l => l.ToPolygon(0.01)).ToList();
        var areas = polys.Select(p => Math.Abs(Polygon2d.SignedArea(p))).ToList();
        var order = Enumerable.Range(0, loops.Count).Where(i => areas[i] > 1e-9).OrderByDescending(i => areas[i]).ToList();
        var parent = new Dictionary<int, int>();
        var depth = new Dictionary<int, int>();
        for (int a = 0; a < order.Count; a++)
        {
            int i = order[a];
            int best = -1;
            // Smallest larger loop containing a point of this one.
            for (int b = a - 1; b >= 0; b--)
            {
                int j = order[b];
                if (Polygon2d.Contains(polys[j], InteriorProbe(polys[i]))) { best = j; break; }
            }
            parent[i] = best;
            depth[i] = best < 0 ? 0 : depth[best] + 1;
        }
        var regions = new List<Region2d>();
        foreach (var i in order.Where(i => depth[i] % 2 == 0))
        {
            var holes = order.Where(j => parent[j] == i).Select(j => loops[j]).ToList();
            regions.Add(new Region2d(loops[i], holes).Normalized());
        }
        return regions;
    }

    /// <summary>A point on the loop (vertex midpoint) — nested loops do not touch, so any of its points decides containment.</summary>
    private static Vec2d InteriorProbe(List<Vec2d> poly) => poly.Count >= 2 ? (poly[0] + poly[1]) * 0.5 : poly[0];

    // ------------------------------------------------------------------ holes

    /// <summary>
    /// Drill holes in world coordinates: through-hole and NPTH pad drills whose smaller size is at least
    /// <paramref name="minDrill"/> (mounting-hole footprints always), and through vias when <paramref name="vias"/>.
    /// </summary>
    public List<KicadHole> Holes(double minDrill, bool vias)
    {
        var holes = new List<KicadHole>();
        foreach (var fp in Board.Footprints)
        {
            foreach (var pad in fp.Pads)
            {
                if (!pad.HasHole) continue;
                bool mounting = fp.IsMountingHole;
                if (!mounting && Math.Min(pad.Drill.X, pad.Drill.Y) < minDrill - 1e-9) continue;
                var center = fp.ToBoard(pad.At) + KicadBoard.Rotate(pad.DrillOffset, pad.Angle);
                holes.Add(MakeHole(ToWorld(center), pad.Drill, pad.Angle, pad.Type == KicadPadType.ThroughHole,
                    mounting ? KicadHoleKind.MountingHole : KicadHoleKind.Pad, fp, pad.Number));
            }
        }
        if (vias)
            foreach (var v in Board.Vias)
                if (v.Through && v.Drill > 0 && v.Drill >= Math.Min(minDrill, 0.15))
                    holes.Add(MakeHole(ToWorld(v.At), new Vec2d(v.Drill, v.Drill), 0, true, KicadHoleKind.Via, null, ""));
        return holes;
    }

    /// <summary>Round hole or slot (stadium) centred at a world point; the slot runs along the pad's X when that is longer.</summary>
    private static KicadHole MakeHole(Vec2d c, Vec2d size, double padAngle, bool plated, KicadHoleKind kind, KicadFootprint? fp, string pad)
    {
        double w = Math.Min(size.X, size.Y), len = Math.Max(size.X, size.Y);
        if (len - w < 1e-6)
            return new KicadHole { Loop = Loop2d.Circle(c, w / 2), Center = c, Diameter = w, Plated = plated, Kind = kind, Footprint = fp, Pad = pad };
        // Pad X axis in world: a KiCad (Y-down) angle is counter-clockwise on screen = counter-clockwise in world.
        double a = padAngle * Math.PI / 180 + (size.Y > size.X ? Math.PI / 2 : 0);
        var u = new Vec2d(Math.Cos(a), Math.Sin(a));
        var half = (len - w) / 2;
        var p1 = c - u * half; var p2 = c + u * half;
        double r = w / 2;
        var n = u.Perp();
        // CCW stadium: along +u on the −n side, round the p2 end, back on the +n side, round the p1 end.
        var loop = new Loop2d(
            new LineSeg2d(p1 - n * r, p2 - n * r),
            new ArcSeg2d(p2, r, Math.Atan2(-n.Y, -n.X), Math.PI),
            new LineSeg2d(p2 + n * r, p1 + n * r),
            new ArcSeg2d(p1, r, Math.Atan2(n.Y, n.X), Math.PI));
        return new KicadHole { Loop = loop, Center = c, Diameter = w, SlotLength = len, Plated = plated, Kind = kind, Footprint = fp, Pad = pad };
    }

    /// <summary>
    /// Splits holes into those that can be part of the extruded profile (inside one region, clear of its boundary and of
    /// each other) and those that must be subtracted afterwards (they cross the outline or overlap another hole).
    /// </summary>
    public static (List<Region2d> Regions, List<KicadHole> Subtract) PlaceHoles(List<Region2d> regions, List<KicadHole> holes)
    {
        var outlinePolys = regions.Select(r => (Outer: r.Outer.ToPolygon(0.005), Holes: r.Holes.Select(h => h.ToPolygon(0.005)).ToList())).ToList();
        var extra = regions.Select(_ => new List<Loop2d>()).ToList();
        var subtract = new List<KicadHole>();
        var accepted = new List<(Vec2d C, double R)>();
        var grid = new Dictionary<(long, long), List<int>>();
        const double cell = 5;
        foreach (var h in holes)
        {
            double r = (h.SlotLength > 0 ? h.SlotLength : h.Diameter) / 2;
            int region = -1;
            for (int i = 0; i < regions.Count; i++)
            {
                var (outer, cutouts) = outlinePolys[i];
                if (!Polygon2d.Contains(outer, h.Center) || cutouts.Any(c => Polygon2d.Contains(c, h.Center))) continue;
                double d = DistanceToPolyline(outer, h.Center);
                foreach (var c in cutouts) d = Math.Min(d, DistanceToPolyline(c, h.Center));
                if (d > r + 0.01) region = i;
                break;
            }
            bool overlaps = false;
            var key = ((long)Math.Floor(h.Center.X / cell), (long)Math.Floor(h.Center.Y / cell));
            int reach = (int)Math.Ceiling((r + 10) / cell);
            if (region >= 0)
                for (long dx = -reach; dx <= reach && !overlaps; dx++)
                    for (long dy = -reach; dy <= reach && !overlaps; dy++)
                        if (grid.TryGetValue((key.Item1 + dx, key.Item2 + dy), out var l))
                            foreach (var k in l)
                                if (Vec2d.Distance(accepted[k].C, h.Center) < accepted[k].R + r + 0.01) { overlaps = true; break; }
            if (region < 0 || overlaps) { subtract.Add(h); continue; }
            extra[region].Add(h.Loop);
            accepted.Add((h.Center, r));
            if (!grid.TryGetValue(key, out var gl)) grid[key] = gl = new();
            gl.Add(accepted.Count - 1);
        }
        var result = regions.Select((r, i) => new Region2d(r.Outer, r.Holes.Concat(extra[i]).ToList()).Normalized()).ToList();
        return (result, subtract);
    }

    private static double DistanceToPolyline(List<Vec2d> poly, Vec2d p)
    {
        double best = double.MaxValue;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[j]; var b = poly[i];
            var ab = b - a;
            double t = ab.LengthSquared < 1e-18 ? 0 : Math.Clamp(Vec2d.Dot(p - a, ab) / ab.LengthSquared, 0, 1);
            best = Math.Min(best, Vec2d.Distance(p, a + ab * t));
        }
        return best;
    }

    /// <summary>Distance from a world point to the board outline and the outward normal there (null without an outline).</summary>
    public static (double Distance, Vec2d Normal, Vec2d Point)? NearestEdge(List<Region2d> regions, Vec2d p)
    {
        (double, Vec2d, Vec2d)? best = null;
        foreach (var r in regions)
            foreach (var loop in r.Holes.Prepend(r.Outer))
            {
                var poly = loop.ToPolygon(0.01);
                // Normalised regions: outer CCW, holes CW — the outward normal of the material is the right-hand normal of travel.
                for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                {
                    var a = poly[j]; var b = poly[i];
                    var ab = b - a;
                    if (ab.LengthSquared < 1e-18) continue;
                    double t = Math.Clamp(Vec2d.Dot(p - a, ab) / ab.LengthSquared, 0, 1);
                    var q = a + ab * t;
                    double d = Vec2d.Distance(p, q);
                    if (best == null || d < best.Value.Item1)
                    {
                        var dir = ab.Normalized();
                        var outward = new Vec2d(dir.Y, -dir.X);
                        best = (d, outward, q);
                    }
                }
            }
        return best;
    }
}
