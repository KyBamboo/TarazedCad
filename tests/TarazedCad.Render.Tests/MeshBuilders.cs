using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering.Tests;

/// <summary>Small procedural mesh generators (outward CCW triangles with per-vertex normals) for tests and the gallery.</summary>
public static class MeshBuilders
{
    /// <summary>Profile point of a lathe: radius, height and the surface normal there (nr, nz).</summary>
    public readonly record struct ProfilePoint(double R, double Z, double Nr, double Nz);

    /// <summary>
    /// Surface of revolution about +Z. The profile must run from the bottom of the axis, outward and up the outside, back to
    /// the axis at the top (so that φ-direction × profile-tangent points outward). Repeat a point with different normals for a crease.
    /// </summary>
    public static ShapeMesh Lathe(IReadOnlyList<ProfilePoint> profile, int segments)
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Other });
        int rings = profile.Count;
        for (int i = 0; i < rings; i++)
        {
            var p = profile[i];
            for (int j = 0; j <= segments; j++)
            {
                double a = 2 * Math.PI * j / segments;
                double c = Math.Cos(a), s = Math.Sin(a);
                m.AddVertex(new Vec3d(p.R * c, p.R * s, p.Z), new Vec3d(p.Nr * c, p.Nr * s, p.Nz).Normalized());
            }
        }
        int stride = segments + 1;
        for (int i = 0; i + 1 < rings; i++)
            for (int j = 0; j < segments; j++)
            {
                int a = i * stride + j, b = a + 1, c = a + stride + 1, d = a + stride;
                AddIfValid(m, a, b, c);
                AddIfValid(m, a, c, d);
            }
        return m;
    }

    private static void AddIfValid(ShapeMesh m, int a, int b, int c)
    {
        var cr = Vec3d.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]);
        if (cr.LengthSquared > 1e-18) m.AddTriangle(a, b, c, 0);
    }

    public static ShapeMesh Sphere(double radius, int segments = 64, int rings = 32)
    {
        var prof = new List<ProfilePoint>();
        for (int i = 0; i <= rings; i++)
        {
            double th = Math.PI * i / rings;
            double sn = Math.Sin(th), cs = -Math.Cos(th);
            prof.Add(new ProfilePoint(radius * sn, radius * cs, sn, cs));
        }
        return Lathe(prof, segments);
    }

    /// <summary>Cylinder (axis +Z, base on z = 0) with flat caps and filleted rims of radius <paramref name="fillet"/>.</summary>
    public static ShapeMesh Cylinder(double radius, double height, double fillet = 0, int segments = 96, int arc = 8)
    {
        var prof = new List<ProfilePoint> { new(0, 0, 0, -1) };
        fillet = Math.Min(fillet, Math.Min(radius, height * 0.5));
        if (fillet <= 0)
        {
            prof.Add(new(radius, 0, 0, -1));
            prof.Add(new(radius, 0, 1, 0));
            prof.Add(new(radius, height, 1, 0));
            prof.Add(new(radius, height, 0, 1));
        }
        else
        {
            prof.Add(new(radius - fillet, 0, 0, -1));
            for (int i = 0; i <= arc; i++)
            {
                double a = -Math.PI / 2 + Math.PI / 2 * i / arc;
                prof.Add(new(radius - fillet + fillet * Math.Cos(a), fillet + fillet * Math.Sin(a), Math.Cos(a), Math.Sin(a)));
            }
            for (int i = 0; i <= arc; i++)
            {
                double a = Math.PI / 2 * i / arc;
                prof.Add(new(radius - fillet + fillet * Math.Cos(a), height - fillet + fillet * Math.Sin(a), Math.Cos(a), Math.Sin(a)));
            }
            prof.Add(new(radius - fillet, height, 0, 1));
        }
        prof.Add(new(0, height, 0, 1));
        return Lathe(prof, segments);
    }

    /// <summary>Torus around +Z centred at the origin.</summary>
    public static ShapeMesh Torus(double major, double minor, int segments = 96, int tube = 32)
    {
        var prof = new List<ProfilePoint>();
        for (int i = 0; i <= tube; i++)
        {
            double a = 2 * Math.PI * i / tube;
            prof.Add(new(major + minor * Math.Cos(a), minor * Math.Sin(a), Math.Cos(a), Math.Sin(a)));
        }
        return Lathe(prof, segments);
    }

    /// <summary>Axis-aligned box [min, max] with flat faces and rounded edges of radius <paramref name="radius"/> (0 = sharp).</summary>
    public static ShapeMesh RoundedBox(Vec3d min, Vec3d max, double radius, int arc = 8)
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Other });
        var c = (min + max) * 0.5;
        var h = (max - min) * 0.5;
        double r = Math.Min(radius, Math.Min(h.X, Math.Min(h.Y, h.Z)));
        var inner = new Vec3d(h.X - r, h.Y - r, h.Z - r);
        List<double> Coords(double half, double inn)
        {
            var l = new List<double>();
            if (r <= 0) { l.Add(-half); l.Add(half); return l; }
            for (int i = 0; i <= arc; i++) l.Add(-inn - r * Math.Tan(Math.PI / 4 * (arc - i) / arc));
            for (int i = 0; i <= arc; i++) l.Add(inn + r * Math.Tan(Math.PI / 4 * i / arc));
            // remove duplicate middle if inn == 0
            for (int i = l.Count - 1; i > 0; i--) if (Math.Abs(l[i] - l[i - 1]) < 1e-12) l.RemoveAt(i);
            return l;
        }
        for (int axis = 0; axis < 3; axis++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                int ua = (axis + 1) % 3, va = (axis + 2) % 3;
                var us = Coords(h[ua], inner[ua]); var vs = Coords(h[va], inner[va]);
                int baseIdx = m.Positions.Count;
                foreach (var v in vs)
                    foreach (var u in us)
                    {
                        var q = new double[3];
                        q[axis] = sign * h[axis]; q[ua] = u; q[va] = v;
                        var cl = new Vec3d(Math.Clamp(q[0], -inner.X, inner.X), Math.Clamp(q[1], -inner.Y, inner.Y), Math.Clamp(q[2], -inner.Z, inner.Z));
                        var n = (new Vec3d(q[0], q[1], q[2]) - cl).Normalized();
                        m.AddVertex(c + (r > 0 ? cl + n * r : new Vec3d(q[0], q[1], q[2])), n);
                    }
                int nu = us.Count;
                for (int j = 0; j + 1 < vs.Count; j++)
                    for (int i = 0; i + 1 < nu; i++)
                    {
                        int a = baseIdx + j * nu + i, b = a + 1, d = a + nu, e = d + 1;
                        Oriented(m, a, b, e); Oriented(m, a, e, d);
                    }
            }
        return m;
    }

    private static void Oriented(ShapeMesh m, int a, int b, int c)
    {
        var cr = Vec3d.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]);
        if (cr.LengthSquared < 1e-20) return;
        var ns = m.Normals[a] + m.Normals[b] + m.Normals[c];
        if (Vec3d.Dot(cr, ns) < 0) m.AddTriangle(a, c, b, 0); else m.AddTriangle(a, b, c, 0);
    }

    /// <summary>Finite flat rectangle in the XY plane at height z, facing +Z.</summary>
    public static ShapeMesh Plane(double x0, double y0, double x1, double y1, double z = 0)
    {
        var m = new ShapeMesh();
        m.Faces.Add(new MeshFace { Kind = SurfaceKind.Plane });
        var n = Vec3d.UnitZ;
        int a = m.AddVertex(new Vec3d(x0, y0, z), n), b = m.AddVertex(new Vec3d(x1, y0, z), n), c = m.AddVertex(new Vec3d(x1, y1, z), n), d = m.AddVertex(new Vec3d(x0, y1, z), n);
        m.AddTriangle(a, b, c, 0); m.AddTriangle(a, c, d, 0);
        return m;
    }
}
