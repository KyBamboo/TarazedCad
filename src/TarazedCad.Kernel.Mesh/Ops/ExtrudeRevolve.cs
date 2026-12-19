using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    private static double ExtentOf(IEnumerable<LoopPoly> polys)
    {
        var box = Box2d.Empty;
        foreach (var p in polys) foreach (var q in p.Pts) box.Add(q);
        return box.IsEmpty ? 1 : Math.Max(box.Size.X, box.Size.Y);
    }

    private List<(List<LoopPoly> Loops, Region2d Region)> PolygonizeProfile(PlanarProfile profile)
    {
        var result = new List<(List<LoopPoly>, Region2d)>();
        foreach (var region in profile.Regions)
        {
            var rn = region.Normalized();
            var loops = new List<LoopPoly> { LoopPoly.Polygonize(rn.Outer, ChordTolerance) };
            foreach (var h in rn.Holes) loops.Add(LoopPoly.Polygonize(h, ChordTolerance));
            if (loops[0].Count < 3 || Math.Abs(loops[0].SignedArea()) < 1e-12) continue;
            loops.RemoveAll(l => l.Count < 3);
            result.Add((loops, rn));
        }
        if (result.Count == 0) throw new KernelException("The profile has no closed region.");
        return result;
    }

    // ------------------------------------------------------------------ extrude

    /// <summary>
    /// Extrudes the profile along its plane normal from offset <paramref name="start"/> to <paramref name="end"/> (mm).
    /// A taper (radians, positive narrows) offsets every loop inwards by distance × tan(taper): from the start to the
    /// far end, or, when the profile plane lies between the two ends, from the profile plane both ways (the same rule
    /// as the other kernels). The result is two stations (three, both ways) joined by side quads, with straight lines
    /// giving planes and arcs giving cylinders or, when tapered, cones.
    /// </summary>
    public Shape Extrude(PlanarProfile profile, double start, double end, double taperAngle = 0)
    {
        CheckFinite(start, end, taperAngle);
        if (!(end > start + 1e-9)) throw new KernelException("Extrude end offset must be greater than the start offset.");
        if (Math.Abs(taperAngle) >= MathX.Rad(89)) throw new KernelException("Taper angle must be less than 89 degrees.");
        var frame = profile.Plane;
        var z = frame.ZDir;
        var regions = PolygonizeProfile(profile);
        double extent = Math.Max(ExtentOf(regions.SelectMany(r => r.Loops)), end - start);
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(extent, extent, extent))));
        double k = Math.Tan(taperAngle);
        bool tapered = Math.Abs((end - start) * k) >= 1e-12;
        // The stations: where each is along the normal, and how far in its loops are drawn there. Whole at the
        // start, drawn in at the end; or drawn in at both ends and whole at the profile plane between them.
        bool bothWays = tapered && start < -1e-9 && end > 1e-9;
        double[] heights = bothWays ? new[] { start, 0, end } : new[] { start, end };
        double[] inward = bothWays ? new[] { -start * k, 0, end * k } : new[] { 0, (end - start) * k };
        foreach (var (loops, _) in regions)
        {
            var stations = new List<List<List<Vec2d>>>();
            foreach (double d in inward)
            {
                var drawn = new List<List<Vec2d>>();
                foreach (var l in loops) drawn.Add(Math.Abs(d) < 1e-12 ? l.Pts : l.Offset(d));
                stations.Add(drawn);
                if (Math.Abs(d) < 1e-12) continue;
                // An offset loop must stay valid: same orientation and non-vanishing area, every edge still
                // pointing the same way (an edge that reversed has been offset past zero length), and no self-crossings.
                for (int i = 0; i < loops.Count; i++)
                {
                    double a0 = loops[i].SignedArea(), a1 = Polygon2d.SignedArea(drawn[i]);
                    if (a1 * a0 <= 0 || Math.Abs(a1) < 1e-9 * Math.Abs(a0)) throw new KernelException("Taper collapses the profile; reduce the taper angle or extrude depth.");
                    var op = loops[i].Pts; var np = drawn[i];
                    for (int e = 0; e < op.Count; e++)
                    {
                        var oe = op[(e + 1) % op.Count] - op[e]; var ne = np[(e + 1) % np.Count] - np[e];
                        if (Vec2d.Dot(oe, ne) <= 0) throw new KernelException("Taper collapses an edge of the profile; reduce the taper angle or extrude depth.");
                    }
                }
                if (LoopPoly.SelfIntersects(drawn)) throw new KernelException("Taper makes the profile self-intersect; reduce the taper angle or extrude depth.");
            }
            var rs = new RingStack { Closed = false };
            rs.Rings = new Vec3d[heights.Length][][];
            for (int s = 0; s < heights.Length; s++)
                rs.Rings[s] = stations[s].Select(l => l.Select(p => frame.PointAt(p) + z * heights[s]).ToArray()).ToArray();
            rs.EdgeSeg = loops.Select(l => l.EdgeSeg.ToArray()).ToArray();
            rs.Cap0 = stations[0].Select(l => l.ToArray()).ToArray();
            rs.Cap1 = stations[^1].Select(l => l.ToArray()).ToArray();
            var loopsCopy = loops;
            if (bothWays)
            {
                // Two spans, each with faces of its own: below the profile plane the sides lean the other way.
                rs.SpanGroup = new[] { 0, 1 };
                rs.FaceFor = (li, seg, g, sp) => g == 0
                    ? ExtrudeFace(loopsCopy[li].Segs[seg], frame, 0, inward[0], -taperAngle, -start)
                    : ExtrudeFace(loopsCopy[li].Segs[seg], frame, 0, inward[2], taperAngle, end);
            }
            else rs.FaceFor = (li, seg, g, sp) => ExtrudeFace(loopsCopy[li].Segs[seg], frame, start, inward[1], taperAngle, end - start);
            StationBuilder.Add(b, rs);
        }
        return b.Build(this);
    }

    private static FaceInfo ExtrudeFace(Curve2d seg, Frame3d frame, double start, double d, double taper, double height)
    {
        var z = frame.ZDir;
        switch (seg)
        {
            case LineSeg2d ls:
                {
                    var dir = (ls.B - ls.A).Normalized();
                    return FaceInfo.Plane(frame.PointAt(ls.A) + z * start, frame.VectorAt(new Vec2d(dir.Y, -dir.X)));
                }
            case ArcSeg2d a:
                return RadialFace(frame.PointAt(a.Center) + z * start, z, a.Radius, a.Sweep >= 0, d, taper);
            case CircleSeg2d c:
                return RadialFace(frame.PointAt(c.Center) + z * start, z, c.Radius, !c.Clockwise, d, taper);
            default:
                return FaceInfo.Other();
        }
    }

    /// <summary>
    /// Side face of an arc or circle: a cylinder, or with a taper a cone. The loop is offset to its left, which is
    /// towards the centre for a counter-clockwise arc (the radius shrinks by d) and away from it for a clockwise one.
    /// </summary>
    private static FaceInfo RadialFace(Vec3d axisOrigin, Vec3d axis, double r, bool ccw, double d, double taper)
    {
        if (Math.Abs(d) < 1e-12) return FaceInfo.Cylinder(axisOrigin, axis, r);
        double rEnd = r - d * (ccw ? 1 : -1);
        if (rEnd <= 1e-9) throw new KernelException("Taper collapses a circular edge of the profile; reduce the taper angle or extrude depth.");
        return FaceInfo.Cone(axisOrigin, axis, r, -taper * (ccw ? 1 : -1));
    }

    // ------------------------------------------------------------------ revolve

    public Shape Revolve(PlanarProfile profile, Axis3d axis, double angle)
    {
        CheckFinite(angle);
        double aa = Math.Abs(angle);
        if (aa < 1e-9) throw new KernelException("Revolve angle must be non-zero.");
        if (aa > MathX.TwoPi + 1e-6) throw new KernelException("Revolve angle must not exceed 360 degrees.");
        bool full = aa >= MathX.TwoPi - 1e-9;
        // The axis in profile coordinates: a2 = its origin, d2 = its unit direction. Dist(p) is the signed distance of
        // a profile point from the axis (sides must not mix); its largest magnitude sets the facet count.
        var frame = profile.Plane;
        var a2 = frame.ToLocal(axis.Origin);
        var d2 = new Vec2d(Vec3d.Dot(axis.Direction, frame.XDir), Vec3d.Dot(axis.Direction, frame.YDir));
        if (d2.Length < 1e-6) throw new KernelException("The revolve axis must lie in (or be parallel to) the profile plane.");
        d2 = d2.Normalized();
        var o3 = frame.PointAt(a2); var d3 = frame.VectorAt(d2).Normalized();
        double Dist(Vec2d p) => Vec2d.Cross(d2, p - a2);
        var regions = PolygonizeProfile(profile);
        double extent = ExtentOf(regions.SelectMany(r => r.Loops)) + a2.Length;
        double tol = Math.Max(1e-9, extent * 1e-7);
        var b = new MeshBuilder(tol);
        foreach (var (loops, _) in regions)
        {
            double mn = double.MaxValue, mx = double.MinValue;
            foreach (var l in loops) foreach (var p in l.Pts) { var s = Dist(p); mn = Math.Min(mn, s); mx = Math.Max(mx, s); }
            if (mx > tol * 10 && mn < -tol * 10) throw new KernelException("The profile crosses the revolve axis; it must lie on one side of it.");
            double rmax = Math.Max(Math.Abs(mn), Math.Abs(mx));
            if (rmax < tol * 10) throw new KernelException("The profile lies on the revolve axis.");
            int steps = full ? Segments(rmax, MathX.TwoPi, 12) : Segments(rmax, aa, 2);
            int ns = full ? steps : steps + 1;
            var rs = new RingStack { Closed = full };
            rs.Rings = new Vec3d[ns][][];
            // Profile points snapped onto the axis when within tolerance.
            var base3 = loops.Select(l => l.Pts.Select(p =>
            {
                var q = frame.PointAt(p);
                if (Math.Abs(Dist(p)) < tol * 10) q = o3 + d3 * Vec3d.Dot(q - o3, d3);
                return q;
            }).ToArray()).ToArray();
            for (int k = 0; k < ns; k++)
            {
                double ang = angle * k / steps;
                rs.Rings[k] = base3.Select(ring => ring.Select(q => o3 + Vec3d.RotateAround(q - o3, d3, ang)).ToArray()).ToArray();
            }
            rs.EdgeSeg = loops.Select(l => l.EdgeSeg.ToArray()).ToArray();
            if (!full)
            {
                rs.Cap0 = loops.Select(l => l.Pts.ToArray()).ToArray();
                rs.Cap1 = rs.Cap0;
            }
            var lc = loops;
            rs.FaceFor = (li, seg, g, sp) => RevolveFace(lc[li].Segs[seg], frame, o3, d3, a2, d2, tol * 10);
            StationBuilder.Add(b, rs);
        }
        return b.Build(this);
    }

    /// <summary>
    /// Surface swept by one profile segment: a line parallel to the axis gives a cylinder, one perpendicular to it a
    /// plane, any other line a cone (semi-angle from its radius change over its axial length); an arc gives a sphere
    /// when its centre is on the axis, otherwise a torus. A line lying on the axis sweeps nothing (Other).
    /// </summary>
    private static FaceInfo RevolveFace(Curve2d seg, Frame3d frame, Vec3d o3, Vec3d d3, Vec2d a2, Vec2d d2, double tol)
    {
        double Dist(Vec2d p) => Math.Abs(Vec2d.Cross(d2, p - a2));
        double Axial(Vec2d p) => Vec2d.Dot(p - a2, d2);
        Vec3d AxisPt(double h) => o3 + d3 * h;
        switch (seg)
        {
            case LineSeg2d ls:
                {
                    double rP = Dist(ls.A), rQ = Dist(ls.B), hP = Axial(ls.A), hQ = Axial(ls.B);
                    if (rP < tol && rQ < tol) return FaceInfo.Other();
                    if (Math.Abs(rP - rQ) < tol) return FaceInfo.Cylinder(AxisPt(hP), d3, rP);
                    if (Math.Abs(hP - hQ) < tol) return FaceInfo.Plane(frame.PointAt(ls.A), d3);
                    return FaceInfo.Cone(AxisPt(hP), d3, rP, Math.Atan((rQ - rP) / (hQ - hP)));
                }
            case ArcSeg2d a:
                return Dist(a.Center) < tol ? FaceInfo.Sphere(frame.PointAt(a.Center), a.Radius)
                                            : FaceInfo.Torus(AxisPt(Axial(a.Center)), d3, Dist(a.Center), a.Radius);
            case CircleSeg2d c:
                return Dist(c.Center) < tol ? FaceInfo.Sphere(frame.PointAt(c.Center), c.Radius)
                                            : FaceInfo.Torus(AxisPt(Axial(c.Center)), d3, Dist(c.Center), c.Radius);
            default:
                return FaceInfo.Other();
        }
    }
}
