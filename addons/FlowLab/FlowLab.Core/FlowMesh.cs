namespace TarazedCad.Flow;

/// <summary>A closed triangle mesh in millimetres: corners as x, y, z triples, triangles as three corner numbers.</summary>
public sealed class FlowMesh
{
    public FlowMesh(string name, double[] positions, int[] triangles)
    {
        if (positions.Length % 3 != 0 || triangles.Length % 3 != 0) throw new ArgumentException("A mesh needs whole points and whole triangles.");
        Name = name; Positions = positions; Triangles = triangles;
    }

    public string Name { get; }
    public double[] Positions { get; }
    public int[] Triangles { get; }
    public int TriangleCount => Triangles.Length / 3;

    public (double X, double Y, double Z) Point(int k) => (Positions[3 * k], Positions[3 * k + 1], Positions[3 * k + 2]);

    /// <summary>The smallest box around the mesh (mm).</summary>
    public (double[] Min, double[] Max) Bounds()
    {
        var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
        var max = new[] { double.MinValue, double.MinValue, double.MinValue };
        for (int k = 0; k < Positions.Length; k += 3)
            for (int a = 0; a < 3; a++) { min[a] = Math.Min(min[a], Positions[k + a]); max[a] = Math.Max(max[a], Positions[k + a]); }
        return (min, max);
    }

    /// <summary>The volume inside (mm³), whichever way the triangles face.</summary>
    public double Volume()
    {
        double v = 0;
        for (int t = 0; t < Triangles.Length; t += 3)
        {
            var (ax, ay, az) = Point(Triangles[t]); var (bx, by, bz) = Point(Triangles[t + 1]); var (cx, cy, cz) = Point(Triangles[t + 2]);
            v += ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx);
        }
        return Math.Abs(v) / 6;
    }

    /// <summary>All meshes' boxes together.</summary>
    public static (double[] Min, double[] Max) Bounds(IEnumerable<FlowMesh> meshes)
    {
        var min = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
        var max = new[] { double.MinValue, double.MinValue, double.MinValue };
        foreach (var m in meshes)
        {
            var (a, b) = m.Bounds();
            for (int k = 0; k < 3; k++) { min[k] = Math.Min(min[k], a[k]); max[k] = Math.Max(max[k], b[k]); }
        }
        return (min, max);
    }

    /// <summary>
    /// Splits a mesh that holds several bodies (as one STL file does) into one mesh per body: corners at the same
    /// place (to a micrometre) are joined, and triangles that share corners are one body. Needed because a body is
    /// filled by counting crossings, and two bodies that overlap in one mesh would cancel where they overlap.
    /// </summary>
    public List<FlowMesh> SplitBodies()
    {
        var index = new Dictionary<(long, long, long), int>();
        var corner = new int[Positions.Length / 3];
        for (int k = 0; k < corner.Length; k++)
        {
            var key = ((long)Math.Round(Positions[3 * k] * 1000), (long)Math.Round(Positions[3 * k + 1] * 1000), (long)Math.Round(Positions[3 * k + 2] * 1000));
            if (!index.TryGetValue(key, out var id)) { id = index.Count; index[key] = id; }
            corner[k] = id;
        }
        var parent = Enumerable.Range(0, index.Count).ToArray();
        int Find(int a) { while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; }
        for (int t = 0; t < Triangles.Length; t += 3)
        {
            int a = Find(corner[Triangles[t]]), b = Find(corner[Triangles[t + 1]]), c = Find(corner[Triangles[t + 2]]);
            parent[a] = b; parent[Find(c)] = Find(b);
        }
        var groups = new Dictionary<int, List<int>>();
        for (int t = 0; t < Triangles.Length; t += 3)
        {
            int root = Find(corner[Triangles[t]]);
            if (!groups.TryGetValue(root, out var list)) groups[root] = list = new List<int>();
            list.Add(t);
        }
        var bodies = new List<FlowMesh>();
        foreach (var list in groups.Values)
        {
            var map = new Dictionary<int, int>();
            var pos = new List<double>(); var tri = new List<int>();
            foreach (var t in list)
                for (int v = 0; v < 3; v++)
                {
                    int old = Triangles[t + v];
                    if (!map.TryGetValue(old, out var nw)) { nw = map.Count; map[old] = nw; pos.Add(Positions[3 * old]); pos.Add(Positions[3 * old + 1]); pos.Add(Positions[3 * old + 2]); }
                    tri.Add(nw);
                }
            bodies.Add(new FlowMesh($"{Name} {bodies.Count + 1}", pos.ToArray(), tri.ToArray()));
        }
        return bodies;
    }
}
