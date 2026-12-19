using System.Globalization;
using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.IO;

/// <summary>STL (binary/ASCII) and Wavefront OBJ reading and writing for ShapeMesh.</summary>
public static class MeshIO
{
    // ---------------- STL ----------------

    public static ShapeMesh ReadStl(byte[] data, double scaleToMm = 1.0)
    {
        var mesh = new ShapeMesh();
        mesh.Faces.Add(new MeshFace { Kind = SurfaceKind.Other, Name = "STL" });
        // Binary STL: 80-byte header, uint32 triangle count, then 50 bytes per triangle (normal, 3 vertices as 3 ×
        // float32 little-endian each, uint16 attribute). A file whose size matches that exactly is binary even if its
        // header starts with "solid" (many exporters write that); otherwise "solid" means ASCII.
        bool binary = data.Length >= 84 && 84 + 50L * BitConverter.ToUInt32(data, 80) == data.Length;
        if (!binary && data.Length >= 5 && Encoding.ASCII.GetString(data, 0, 5).Equals("solid", StringComparison.OrdinalIgnoreCase))
        {
            var verts = new List<Vec3d>();
            foreach (var raw in Encoding.ASCII.GetString(data).Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
                var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                verts.Add(new Vec3d(D(p[1]), D(p[2]), D(p[3])) * scaleToMm);
                if (verts.Count == 3) { AddTri(mesh, verts[0], verts[1], verts[2]); verts.Clear(); }
            }
        }
        else
        {
            if (data.Length < 84) throw new InvalidDataException("STL file is too short.");
            var n = BitConverter.ToUInt32(data, 80);
            int o = 84;
            for (int i = 0; i < n && o + 50 <= data.Length; i++, o += 50)
            {
                Vec3d V(int off) => new Vec3d(BitConverter.ToSingle(data, off), BitConverter.ToSingle(data, off + 4), BitConverter.ToSingle(data, off + 8)) * scaleToMm;
                AddTri(mesh, V(o + 12), V(o + 24), V(o + 36));
            }
        }
        if (mesh.TriangleCount == 0) throw new InvalidDataException("STL file contains no triangles.");
        return mesh;
    }

    // The stored STL normal is ignored: it is recomputed from the counter-clockwise vertex order, and degenerate
    // (zero-area) triangles are dropped. Vertices are not shared between triangles (flat shading).
    private static void AddTri(ShapeMesh m, Vec3d a, Vec3d b, Vec3d c)
    {
        var n = Vec3d.Cross(b - a, c - a).Normalized();
        if (n.IsZero()) return;
        int i = m.AddVertex(a, n), j = m.AddVertex(b, n), k = m.AddVertex(c, n);
        m.AddTriangle(i, j, k, 0);
    }

    public static void WriteStlBinary(Stream s, IEnumerable<ShapeMesh> meshes, string header = "TarazedCad")
    {
        var all = meshes.ToList();
        var count = all.Sum(m => m.TriangleCount);
        using var w = new BinaryWriter(s, Encoding.ASCII, leaveOpen: true);
        var h = new byte[80];
        Encoding.ASCII.GetBytes(header.Length > 79 ? header[..79] : header).CopyTo(h, 0);
        w.Write(h);
        w.Write((uint)count);
        foreach (var m in all)
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var (a, b, c) = m.Triangle(t);
                var n = Vec3d.Cross(b - a, c - a).Normalized();
                foreach (var v in new[] { n, a, b, c }) { w.Write((float)v.X); w.Write((float)v.Y); w.Write((float)v.Z); }
                w.Write((ushort)0);
            }
    }

    public static void WriteStlAscii(TextWriter w, IEnumerable<ShapeMesh> meshes, string name = "TarazedCad")
    {
        w.WriteLine($"solid {name}");
        foreach (var m in meshes)
            for (int t = 0; t < m.TriangleCount; t++)
            {
                var (a, b, c) = m.Triangle(t);
                var n = Vec3d.Cross(b - a, c - a).Normalized();
                w.WriteLine(FormattableString.Invariant($"  facet normal {n.X:E6} {n.Y:E6} {n.Z:E6}"));
                w.WriteLine("    outer loop");
                foreach (var v in new[] { a, b, c }) w.WriteLine(FormattableString.Invariant($"      vertex {v.X:E6} {v.Y:E6} {v.Z:E6}"));
                w.WriteLine("    endloop");
                w.WriteLine("  endfacet");
            }
        w.WriteLine($"endsolid {name}");
    }

    // ---------------- OBJ ----------------

    /// <summary>Reads an OBJ file (v/vn/f, groups → faces). Polygons are fan-triangulated.</summary>
    public static List<(string Name, ShapeMesh Mesh)> ReadObj(string text, double scaleToMm = 1.0)
    {
        var positions = new List<Vec3d>(); var normals = new List<Vec3d>();
        var result = new List<(string, ShapeMesh)>();
        ShapeMesh? cur = null; string curName = "Object";
        void Ensure() { if (cur == null) { cur = new ShapeMesh(); cur.Faces.Add(new MeshFace { Name = curName }); result.Add((curName, cur)); } }
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (p[0])
            {
                case "v": positions.Add(new Vec3d(D(p[1]), D(p[2]), D(p[3])) * scaleToMm); break;
                case "vn": normals.Add(new Vec3d(D(p[1]), D(p[2]), D(p[3])).Normalized()); break;
                case "o":
                case "g":
                    curName = p.Length > 1 ? string.Join(' ', p.Skip(1)) : "Object";
                    cur = null; break;
                case "f":
                    {
                        Ensure();
                        var idx = p.Skip(1).Select(tok =>
                        {
                            // Face tokens are v, v/vt, v//vn or v/vt/vn. OBJ indices are 1-based; negative ones count
                            // back from the most recent vertex (-1 = last). Converted to 0-based; texture coords
                            // ignored.
                            var parts = tok.Split('/');
                            int vi = int.Parse(parts[0], CultureInfo.InvariantCulture);
                            vi = vi < 0 ? positions.Count + vi : vi - 1;
                            int ni = parts.Length > 2 && parts[2].Length > 0 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : 0;
                            ni = ni < 0 ? normals.Count + ni : ni - 1;
                            return (vi, ni);
                        }).ToList();
                        for (int k = 1; k + 1 < idx.Count; k++)
                        {
                            var a = positions[idx[0].vi]; var b = positions[idx[k].vi]; var c = positions[idx[k + 1].vi];
                            var fn = Vec3d.Cross(b - a, c - a).Normalized();
                            if (fn.IsZero()) continue;
                            Vec3d N(int ni) => ni >= 0 && ni < normals.Count ? normals[ni] : fn;
                            int i0 = cur!.AddVertex(a, N(idx[0].ni)), i1 = cur.AddVertex(b, N(idx[k].ni)), i2 = cur.AddVertex(c, N(idx[k + 1].ni));
                            cur.AddTriangle(i0, i1, i2, 0);
                        }
                        break;
                    }
            }
        }
        result.RemoveAll(r => r.Item2.TriangleCount == 0);
        if (result.Count == 0) throw new InvalidDataException("OBJ file contains no faces.");
        return result;
    }

    /// <summary>Writes OBJ + MTL (one object per body, material colour per body).</summary>
    public static void WriteObj(string objPath, IEnumerable<(string Name, ShapeMesh Mesh, ColorRgba Color)> bodies)
    {
        var mtlPath = Path.ChangeExtension(objPath, ".mtl");
        using var obj = new StreamWriter(objPath, false, new UTF8Encoding(false));
        using var mtl = new StreamWriter(mtlPath, false, new UTF8Encoding(false));
        obj.WriteLine("# TarazedCad OBJ export (units: mm)");
        obj.WriteLine($"mtllib {Path.GetFileName(mtlPath)}");
        int vBase = 1, n = 0;
        foreach (var (name, mesh, color) in bodies)
        {
            var safe = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray());
            var mat = $"mat_{n++}_{safe}";
            var (r, g, b, _) = color.ToSrgb8();
            mtl.WriteLine($"newmtl {mat}");
            mtl.WriteLine(FormattableString.Invariant($"Kd {r / 255.0:F4} {g / 255.0:F4} {b / 255.0:F4}"));
            mtl.WriteLine("Ka 0 0 0");
            mtl.WriteLine();
            obj.WriteLine($"o {safe}");
            obj.WriteLine($"usemtl {mat}");
            foreach (var p in mesh.Positions) obj.WriteLine(FormattableString.Invariant($"v {p.X:R} {p.Y:R} {p.Z:R}"));
            foreach (var v in mesh.Normals) obj.WriteLine(FormattableString.Invariant($"vn {v.X:F6} {v.Y:F6} {v.Z:F6}"));
            // OBJ indices are 1-based and global across the file: offset by the vertices of the bodies written so far.
            for (int t = 0; t < mesh.TriangleCount; t++)
            {
                int a = mesh.Indices[3 * t] + vBase, b2 = mesh.Indices[3 * t + 1] + vBase, c = mesh.Indices[3 * t + 2] + vBase;
                obj.WriteLine($"f {a}//{a} {b2}//{b2} {c}//{c}");
            }
            vBase += mesh.Positions.Count;
        }
    }

    private static double D(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
}
