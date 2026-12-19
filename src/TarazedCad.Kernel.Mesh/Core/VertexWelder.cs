using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Mesh;

/// <summary>
/// Merges points closer than a tolerance using a hashed uniform grid (cell size = tolerance, 27-cell
/// neighbourhood search). First point inserted wins, so welding is deterministic for a given order.
/// </summary>
internal sealed class VertexWelder
{
    private readonly double _tol, _tol2, _inv;
    private readonly Dictionary<long, int> _heads = new();
    private readonly List<int> _next = new();
    public readonly List<Vec3d> Points = new();

    public VertexWelder(double tolerance, int capacity = 0)
    {
        _tol = Math.Max(tolerance, 1e-12);
        _tol2 = _tol * _tol;
        _inv = 1.0 / _tol;
        if (capacity > 0) { Points.Capacity = capacity; _next.Capacity = capacity; _heads.EnsureCapacity(capacity); }
    }

    public double Tolerance => _tol;
    public int Count => Points.Count;

    private static long Key(long x, long y, long z) => unchecked((x * 73856093L) ^ (y * 19349663L) ^ (z * 83492791L));

    /// <summary>Returns the index of an existing point within tolerance, or -1.</summary>
    public int Find(Vec3d p)
    {
        long cx = (long)Math.Floor(p.X * _inv), cy = (long)Math.Floor(p.Y * _inv), cz = (long)Math.Floor(p.Z * _inv);
        int best = -1; double bd = double.MaxValue;
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                for (long dz = -1; dz <= 1; dz++)
                {
                    if (!_heads.TryGetValue(Key(cx + dx, cy + dy, cz + dz), out var i)) continue;
                    for (; i >= 0; i = _next[i])
                    {
                        var d = Vec3d.DistanceSquared(Points[i], p);
                        if (d <= _tol2 && d < bd) { bd = d; best = i; }
                    }
                }
        return best;
    }

    /// <summary>Adds the point (or returns the index of the point it welds to).</summary>
    public int Add(Vec3d p)
    {
        var f = Find(p);
        if (f >= 0) return f;
        return AddNew(p);
    }

    /// <summary>Adds the point without searching for an existing one.</summary>
    public int AddNew(Vec3d p)
    {
        long cx = (long)Math.Floor(p.X * _inv), cy = (long)Math.Floor(p.Y * _inv), cz = (long)Math.Floor(p.Z * _inv);
        var key = Key(cx, cy, cz);
        int idx = Points.Count;
        Points.Add(p);
        _next.Add(_heads.TryGetValue(key, out var h) ? h : -1);
        _heads[key] = idx;
        return idx;
    }
}
