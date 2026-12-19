using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel;

/// <summary>
/// Puts loft sections into correspondence for every kernel: each section must have the same number of regions and, per
/// region, the same number of holes. Regions and holes are reordered so that each one follows the nearest one (by
/// centroid, in 3D) of the previous section; loops are normalised (outer counter-clockwise, holes clockwise).
/// </summary>
public static class LoftSections
{
    public static List<PlanarProfile> Match(IReadOnlyList<PlanarProfile> sections)
    {
        if (sections.Count < 2) throw new KernelException("Loft needs at least two sections.");
        var result = new List<PlanarProfile>(sections.Count);
        for (int i = 0; i < sections.Count; i++)
        {
            var sec = sections[i];
            var regions = sec.Regions.Select(r => r.Normalized()).Where(r => r.Outer.Segments.Count > 0).ToList();
            if (regions.Count == 0) throw new KernelException($"Loft section {i + 1} has no closed region.");
            if (i > 0)
            {
                var prev = result[i - 1];
                if (regions.Count != prev.Regions.Count)
                    throw new KernelException($"Loft sections need the same number of regions (section 1 has {result[0].Regions.Count}, section {i + 1} has {regions.Count}).");
                var ordered = new List<Region2d>();
                var pool = new List<Region2d>(regions);
                foreach (var pr in prev.Regions)
                {
                    var target = Centroid3(prev.Plane, pr.Outer);
                    var best = pool.MinBy(r => Vec3d.DistanceSquared(Centroid3(sec.Plane, r.Outer), target))!;
                    pool.Remove(best);
                    if (best.Holes.Count != pr.Holes.Count)
                        throw new KernelException($"Loft sections need the same number of holes (section {i} has {pr.Holes.Count}, section {i + 1} has {best.Holes.Count}).");
                    var holes = new List<Loop2d>();
                    var hpool = new List<Loop2d>(best.Holes);
                    foreach (var ph in pr.Holes)
                    {
                        var ht = Centroid3(prev.Plane, ph);
                        var hb = hpool.MinBy(h => Vec3d.DistanceSquared(Centroid3(sec.Plane, h), ht))!;
                        hpool.Remove(hb);
                        holes.Add(hb);
                    }
                    ordered.Add(new Region2d(best.Outer, holes));
                }
                regions = ordered;
            }
            result.Add(new PlanarProfile(sec.Plane, regions));
        }
        return result;
    }

    /// <summary>Area centroid of a loop, placed on its section plane.</summary>
    public static Vec3d Centroid3(Frame3d plane, Loop2d loop)
    {
        var poly = loop.ToPolygon(0.01);
        double a = 0, cx = 0, cy = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var p = poly[i]; var q = poly[(i + 1) % poly.Count];
            // Shoelace formula: a accumulates twice the signed area,
            // cx and cy the first moments (centroid = moment / 3a).
            double c = p.X * q.Y - q.X * p.Y;
            a += c; cx += (p.X + q.X) * c; cy += (p.Y + q.Y) * c;
        }
        if (Math.Abs(a) < 1e-300)
        {
            var m = poly.Aggregate(Vec2d.Zero, (s, p) => s + p) / Math.Max(1, poly.Count);
            return plane.PointAt(m);
        }
        return plane.PointAt(new Vec2d(cx / (3 * a), cy / (3 * a)));
    }
}
