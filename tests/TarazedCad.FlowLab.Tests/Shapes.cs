using TarazedCad.Flow;

namespace TarazedCad.FlowLab.Tests;

/// <summary>Meshes for the tests: sphere, box, torus, tube (pipe wall), all closed, in mm.</summary>
internal static class Shapes
{
    public static FlowMesh Sphere(double cx, double cy, double cz, double r, int rings = 48, int segments = 96)
    {
        var p = new List<double>(); var t = new List<int>();
        p.AddRange(new[] { cx, cy, cz + r });
        for (int i = 1; i < rings; i++)
        {
            double th = Math.PI * i / rings;
            for (int j = 0; j < segments; j++)
            {
                double ph = 2 * Math.PI * j / segments;
                p.AddRange(new[] { cx + r * Math.Sin(th) * Math.Cos(ph), cy + r * Math.Sin(th) * Math.Sin(ph), cz + r * Math.Cos(th) });
            }
        }
        p.AddRange(new[] { cx, cy, cz - r });
        int last = p.Count / 3 - 1;
        int V(int ring, int seg) => 1 + (ring - 1) * segments + (seg % segments);
        for (int j = 0; j < segments; j++) t.AddRange(new[] { 0, V(1, j), V(1, j + 1) });
        for (int i = 1; i < rings - 1; i++)
            for (int j = 0; j < segments; j++)
            {
                t.AddRange(new[] { V(i, j), V(i + 1, j), V(i + 1, j + 1) });
                t.AddRange(new[] { V(i, j), V(i + 1, j + 1), V(i, j + 1) });
            }
        for (int j = 0; j < segments; j++) t.AddRange(new[] { last, V(rings - 1, j + 1), V(rings - 1, j) });
        return new FlowMesh("sphere", p.ToArray(), t.ToArray());
    }

    public static FlowMesh Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        var p = new double[]
        {
            x0, y0, z0, x1, y0, z0, x1, y1, z0, x0, y1, z0,
            x0, y0, z1, x1, y0, z1, x1, y1, z1, x0, y1, z1,
        };
        var t = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
        return new FlowMesh("box", p, t);
    }

    /// <summary>A ring round the z axis through (cx, cy, cz): R from the axis to the tube's middle, r the tube's.</summary>
    public static FlowMesh Torus(double cx, double cy, double cz, double big, double small, int nu = 96, int nv = 32)
    {
        var p = new List<double>(); var t = new List<int>();
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++)
            {
                double u = 2 * Math.PI * i / nu, v = 2 * Math.PI * j / nv;
                double rr = big + small * Math.Cos(v);
                p.AddRange(new[] { cx + rr * Math.Cos(u), cy + rr * Math.Sin(u), cz + small * Math.Sin(v) });
            }
        int V(int i, int j) => (i % nu) * nv + (j % nv);
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++)
            {
                t.AddRange(new[] { V(i, j), V(i + 1, j), V(i + 1, j + 1) });
                t.AddRange(new[] { V(i, j), V(i + 1, j + 1), V(i, j + 1) });
            }
        return new FlowMesh("torus", p.ToArray(), t.ToArray());
    }

    /// <summary>A straight pipe wall along x from x0 to x1: bore radius `inner`, outside radius `outer`.</summary>
    public static FlowMesh Tube(double x0, double x1, double cy, double cz, double inner, double outer, int segments = 96)
    {
        var p = new List<double>(); var t = new List<int>();
        // Rings: outer at x0, outer at x1, inner at x1, inner at x0.
        foreach (var (x, r) in new[] { (x0, outer), (x1, outer), (x1, inner), (x0, inner) })
            for (int j = 0; j < segments; j++)
            {
                double a = 2 * Math.PI * j / segments;
                p.AddRange(new[] { x, cy + r * Math.Cos(a), cz + r * Math.Sin(a) });
            }
        int V(int ring, int j) => ring * segments + (j % segments);
        for (int ring = 0; ring < 4; ring++)
        {
            int next = (ring + 1) % 4;
            for (int j = 0; j < segments; j++)
            {
                t.AddRange(new[] { V(ring, j), V(next, j), V(next, j + 1) });
                t.AddRange(new[] { V(ring, j), V(next, j + 1), V(ring, j + 1) });
            }
        }
        return new FlowMesh("tube", p.ToArray(), t.ToArray());
    }

    /// <summary>Reads a binary STL (as the program's own export writes).</summary>
    public static FlowMesh ReadStl(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int count = BitConverter.ToInt32(bytes, 80);
        var p = new double[count * 9]; var t = new int[count * 3];
        for (int k = 0; k < count; k++)
        {
            int o = 84 + k * 50 + 12;
            for (int v = 0; v < 9; v++) p[k * 9 + v] = BitConverter.ToSingle(bytes, o + 4 * v);
            t[3 * k] = 3 * k; t[3 * k + 1] = 3 * k + 1; t[3 * k + 2] = 3 * k + 2;
        }
        return new FlowMesh(Path.GetFileNameWithoutExtension(path), p, t);
    }
}
