using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

public sealed partial class MeshKernel
{
    // ------------------------------------------------------------------ helical (screw) sweep

    /// <summary>
    /// Screw-sweeps the profile about <paramref name="axis"/>: station k is the profile rotated by θ_k about the axis
    /// and moved pitch·θ_k/2π along it, so the section keeps its exact angle to the axis (a rotation-minimising sweep
    /// along a helix would twist it). The side faces are faceted helicoids; the caps are the planar start and end
    /// sections.
    /// </summary>
    public Shape HelicalSweep(PlanarProfile profile, Axis3d axis, double pitch, double turns, bool leftHanded = false)
    {
        CheckFinite(pitch, turns);
        if (!(pitch > 1e-9)) throw new KernelException("Helical sweep: the pitch must be positive.");
        if (!(turns > 1e-9) || turns > 10000) throw new KernelException("Helical sweep: the number of turns must be positive.");
        var d = axis.Direction.Normalized();
        if (d.IsZero()) throw new KernelException("Helical sweep: the axis direction is zero.");
        var frame = profile.Plane;
        if (Math.Abs(Vec3d.Dot(frame.ZDir, d)) > 1e-6) throw new KernelException("Helical sweep: the profile plane must contain the axis.");
        var o = axis.Origin;
        var regions = PolygonizeProfile(profile);
        double rmin = double.MaxValue, rmax = 0, zmin = double.MaxValue, zmax = double.MinValue;
        foreach (var (loops, _) in regions)
            foreach (var l in loops)
                foreach (var p2 in l.Pts)
                {
                    var v = frame.PointAt(p2) - o;
                    var z = Vec3d.Dot(v, d);
                    var r = (v - d * z).Length;
                    rmin = Math.Min(rmin, r); rmax = Math.Max(rmax, r);
                    zmin = Math.Min(zmin, z); zmax = Math.Max(zmax, z);
                }
        if (rmin < 1e-6 * Math.Max(1, rmax)) throw new KernelException("Helical sweep: the profile touches the axis.");
        if (zmax - zmin >= pitch * (1 - 1e-9)) throw new KernelException("Helical sweep: the profile is longer along the axis than the pitch, so the turns would overlap.");
        // Stations: at least one every 5° (MaxArcStep) and within the chord tolerance at the outer radius.
        int perTurn = Segments(rmax, MathX.TwoPi, 12);
        int n = Math.Max(2, (int)Math.Ceiling(turns * perTurn));
        double sgn = leftHanded ? -1 : 1;
        double extent = rmax * 2 + pitch * turns;
        var b = new MeshBuilder(WeldTol(new Box3d(Vec3d.Zero, new Vec3d(extent, extent, extent))));
        foreach (var (loops, _) in regions)
        {
            var base3 = loops.Select(l => l.Pts.Select(p => frame.PointAt(p) - o).ToArray()).ToArray();
            var rs = new RingStack { Closed = false };
            rs.Rings = new Vec3d[n + 1][][];
            for (int k = 0; k <= n; k++)
            {
                double t = turns * k / n;
                double ang = sgn * t * MathX.TwoPi;
                var shift = d * (pitch * t);
                rs.Rings[k] = base3.Select(ring => ring.Select(q => o + Vec3d.RotateAround(q, d, ang) + shift).ToArray()).ToArray();
            }
            rs.EdgeSeg = loops.Select(l => l.EdgeSeg.ToArray()).ToArray();
            rs.Cap0 = loops.Select(l => l.Pts.ToArray()).ToArray();
            rs.Cap1 = rs.Cap0;
            rs.FaceFor = (li, seg, g, sp) => FaceInfo.Other();
            StationBuilder.Add(b, rs);
        }
        return b.Build(this, detectPlanes: false);
    }
}
