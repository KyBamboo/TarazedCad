using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// A curve drawn as straight stretches, each with how far the curve stands off it at its middle: a point within
/// <c>slack</c> of the curve is in the box of one of the stretches, widened by twice that and a fiftieth of the
/// stretch's length. (A stretch that turns by a third of a radian at the most, as these are drawn, is furthest
/// from its chord at or near its middle, and nowhere half as far again.)
/// </summary>
internal readonly struct Stretches
{
    private readonly Vec3d[] _at;
    private readonly double[] _off;
    public Stretches(Curve3 curve, double t0, double t1, double size)
    {
        var ts = curve.Sample(t0, t1, 0.01 * Math.Max(size, 1e-9), 0.3);
        _at = new Vec3d[ts.Count]; _off = new double[Math.Max(0, ts.Count - 1)];
        for (int i = 0; i < ts.Count; i++) _at[i] = curve.At(ts[i]);
        for (int i = 0; i + 1 < ts.Count; i++)
            _off[i] = 2 * Vec3d.Distance(curve.At(0.5 * (ts[i] + ts[i + 1])), (_at[i] + _at[i + 1]) * 0.5) + 0.02 * Vec3d.Distance(_at[i], _at[i + 1]);
    }
    public bool Near(Vec3d p, double slack)
    {
        for (int k = 0; k + 1 < _at.Length; k++)
        {
            Vec3d a = _at[k], b = _at[k + 1];
            double pad = _off[k] + slack;
            if (p.X < Math.Min(a.X, b.X) - pad || p.X > Math.Max(a.X, b.X) + pad) continue;
            if (p.Y < Math.Min(a.Y, b.Y) - pad || p.Y > Math.Max(a.Y, b.Y) + pad) continue;
            if (p.Z < Math.Min(a.Z, b.Z) - pad || p.Z > Math.Max(a.Z, b.Z) + pad) continue;
            return true;
        }
        return false;
    }
}
