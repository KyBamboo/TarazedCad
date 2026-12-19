using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.IO;

/// <summary>One body for a 3MF file: its name, its triangles in world millimetres and its colour.</summary>
/// <param name="FaceColors">Colours of single faces (index into the mesh's Faces → colour) that differ from the body's: their
/// triangles are written with a base material of their own.</param>
public sealed record ThreeMfBody(string Name, ShapeMesh Mesh, ColorRgba? Color = null, IReadOnlyDictionary<int, ColorRgba>? FaceColors = null);

/// <summary>What <see cref="ThreeMf.Write"/> wrote: per body, the triangle count and how many edges are not shared by exactly two triangles.</summary>
public sealed record ThreeMfReport(IReadOnlyList<(string Name, int Triangles, int OpenEdges)> Bodies)
{
    /// <summary>Bodies whose mesh is not closed (a slicer has to repair them).</summary>
    public IEnumerable<string> Leaky => Bodies.Where(b => b.OpenEdges > 0).Select(b => b.Name);
}

/// <summary>
/// 3MF (3D Manufacturing Format, core specification 1.3) writer: the format slicers prefer to STL because it carries
/// units, one named object per body and colours. Each body becomes one mesh object in millimetres with its vertices
/// shared between triangles (CAD tessellations repeat the vertices along face edges; they are welded here so the mesh
/// is closed), and one build item. Colours go in a base-materials group as sRGB display colours.
/// </summary>
public static class ThreeMf
{
    public const string CoreNamespace = "http://schemas.microsoft.com/3dmanufacturing/core/2015/02";
    private const string ModelPath = "3D/3dmodel.model";
    private const string ModelRelType = "http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel";

    /// <summary>Vertices closer than this (mm) are one vertex.</summary>
    public const double WeldTolerance = 1e-4;

    public static ThreeMfReport Write(string path, IEnumerable<ThreeMfBody> bodies, string title)
    {
        using var fs = File.Create(path);
        return Write(fs, bodies, title);
    }

    public static ThreeMfReport Write(Stream stream, IEnumerable<ThreeMfBody> bodies, string title)
    {
        var list = bodies.ToList();
        var report = new List<(string, int, int)>();
        // A 3MF file is an OPC package (the zip container of Office files): a content-types list, a root relationship
        // pointing at the model part, and the model XML itself.
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        Text(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            " <Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>\n" +
            " <Default Extension=\"model\" ContentType=\"application/vnd.ms-package.3dmanufacturing-3dmodel+xml\"/>\n" +
            "</Types>\n");
        Text(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">\n" +
            $" <Relationship Target=\"/{ModelPath}\" Id=\"rel0\" Type=\"{ModelRelType}\"/>\n" +
            "</Relationships>\n");

        var entry = zip.CreateEntry(ModelPath, CompressionLevel.Optimal);
        using (var es = entry.Open())
        using (var x = XmlWriter.Create(es, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, IndentChars = " " }))
        {
            x.WriteStartDocument();
            x.WriteStartElement("model", CoreNamespace);
            x.WriteAttributeString("unit", "millimeter");
            x.WriteAttributeString("xml", "lang", null, "en-US");
            Meta(x, "Title", title);
            Meta(x, "Application", "TarazedCad");
            Meta(x, "CreationDate", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            x.WriteStartElement("resources");
            // Base materials: one per body, so each object can carry its display colour.
            const int materialsId = 1;
            x.WriteStartElement("basematerials");
            x.WriteAttributeString("id", materialsId.ToString(CultureInfo.InvariantCulture));
            foreach (var b in list)
            {
                x.WriteStartElement("base");
                x.WriteAttributeString("name", b.Name);
                x.WriteAttributeString("displaycolor", (b.Color ?? new ColorRgba(0.7f, 0.7f, 0.7f)).ToHex());
                x.WriteEndElement();
            }
            // After the bodies' own: one base material per colour painted on single faces (shared by all bodies that
            // use that colour). A triangle of such a face names its material itself (pid, p1); the others take the
            // object's.
            var faceMaterial = new Dictionary<string, int>();
            foreach (var b in list)
                if (b.FaceColors != null)
                    foreach (var c in b.FaceColors.OrderBy(kv => kv.Key).Select(kv => kv.Value.ToHex()))
                        if (!faceMaterial.ContainsKey(c))
                        {
                            faceMaterial[c] = list.Count + faceMaterial.Count;
                            x.WriteStartElement("base");
                            x.WriteAttributeString("name", "Face " + c);
                            x.WriteAttributeString("displaycolor", c);
                            x.WriteEndElement();
                        }
            x.WriteEndElement();
            for (int i = 0; i < list.Count; i++)
            {
                var (verts, tris) = Weld(list[i].Mesh, WeldTolerance, out var source);
                report.Add((list[i].Name, tris.Count, OpenEdges(tris)));
                // Resource ids share one number space: 1 is the materials group, objects are 2, 3, ...; pid/pindex
                // give the object its base material (entry i of group 1).
                x.WriteStartElement("object");
                x.WriteAttributeString("id", (i + 2).ToString(CultureInfo.InvariantCulture));
                x.WriteAttributeString("type", "model");
                x.WriteAttributeString("name", list[i].Name);
                x.WriteAttributeString("pid", materialsId.ToString(CultureInfo.InvariantCulture));
                x.WriteAttributeString("pindex", i.ToString(CultureInfo.InvariantCulture));
                x.WriteStartElement("mesh");
                x.WriteStartElement("vertices");
                foreach (var v in verts)
                {
                    x.WriteStartElement("vertex");
                    x.WriteAttributeString("x", N(v.X)); x.WriteAttributeString("y", N(v.Y)); x.WriteAttributeString("z", N(v.Z));
                    x.WriteEndElement();
                }
                x.WriteEndElement();
                x.WriteStartElement("triangles");
                var mesh = list[i].Mesh;
                var painted = list[i].FaceColors;
                for (int t = 0; t < tris.Count; t++)
                {
                    var (a, b, c) = tris[t];
                    x.WriteStartElement("triangle");
                    x.WriteAttributeString("v1", a.ToString(CultureInfo.InvariantCulture));
                    x.WriteAttributeString("v2", b.ToString(CultureInfo.InvariantCulture));
                    x.WriteAttributeString("v3", c.ToString(CultureInfo.InvariantCulture));
                    // The triangle's face (by the triangle it came from in the body's mesh): painted on its own?
                    if (painted != null && source[t] < mesh.TriangleFace.Count && painted.TryGetValue(mesh.TriangleFace[source[t]], out var fc))
                    {
                        x.WriteAttributeString("pid", materialsId.ToString(CultureInfo.InvariantCulture));
                        x.WriteAttributeString("p1", faceMaterial[fc.ToHex()].ToString(CultureInfo.InvariantCulture));
                    }
                    x.WriteEndElement();
                }
                x.WriteEndElement();
                x.WriteEndElement(); // mesh
                x.WriteEndElement(); // object
            }
            x.WriteEndElement(); // resources
            x.WriteStartElement("build");
            for (int i = 0; i < list.Count; i++)
            {
                x.WriteStartElement("item");
                x.WriteAttributeString("objectid", (i + 2).ToString(CultureInfo.InvariantCulture));
                x.WriteEndElement();
            }
            x.WriteEndElement();
            x.WriteEndElement(); // model
            x.WriteEndDocument();
        }
        return new ThreeMfReport(report);
    }

    /// <summary>
    /// Shares vertices between triangles: positions within <paramref name="tolerance"/> become one vertex (a hash grid
    /// with cells of the tolerance, searching the neighbouring cells), and triangles that collapse are dropped.
    /// Triangle winding is kept (counter-clockwise seen from outside, as in <see cref="ShapeMesh"/> and 3MF).
    /// </summary>
    public static (List<Vec3d> Vertices, List<(int A, int B, int C)> Triangles) Weld(ShapeMesh mesh, double tolerance) => Weld(mesh, tolerance, out _);

    /// <summary>As <see cref="Weld(ShapeMesh, double)"/>; <paramref name="source"/> gives, for each triangle kept, the
    /// triangle of <paramref name="mesh"/> it came from (collapsed ones are dropped, so the numbers shift).</summary>
    public static (List<Vec3d> Vertices, List<(int A, int B, int C)> Triangles) Weld(ShapeMesh mesh, double tolerance, out List<int> source)
    {
        source = new List<int>(mesh.TriangleCount);
        var verts = new List<Vec3d>();
        var grid = new Dictionary<(long, long, long), List<int>>();
        var map = new int[mesh.Positions.Count];
        double tol2 = tolerance * tolerance;
        for (int i = 0; i < mesh.Positions.Count; i++)
        {
            var p = mesh.Positions[i];
            var cell = ((long)Math.Floor(p.X / tolerance), (long)Math.Floor(p.Y / tolerance), (long)Math.Floor(p.Z / tolerance));
            int found = -1;
            for (long dx = -1; dx <= 1 && found < 0; dx++)
                for (long dy = -1; dy <= 1 && found < 0; dy++)
                    for (long dz = -1; dz <= 1 && found < 0; dz++)
                        if (grid.TryGetValue((cell.Item1 + dx, cell.Item2 + dy, cell.Item3 + dz), out var ids))
                            foreach (var id in ids)
                                if ((verts[id] - p).LengthSquared <= tol2) { found = id; break; }
            if (found < 0)
            {
                found = verts.Count;
                verts.Add(p);
                if (!grid.TryGetValue(cell, out var bucket)) grid[cell] = bucket = new List<int>();
                bucket.Add(found);
            }
            map[i] = found;
        }
        var tris = new List<(int, int, int)>(mesh.TriangleCount);
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            int a = map[mesh.Indices[3 * t]], b = map[mesh.Indices[3 * t + 1]], c = map[mesh.Indices[3 * t + 2]];
            if (a != b && b != c && a != c) { tris.Add((a, b, c)); source.Add(t); }
        }
        // Vertices only used by dropped triangles are left out (3MF readers may reject unused vertices as non-manifold).
        var used = new int[verts.Count];
        Array.Fill(used, -1);
        var outVerts = new List<Vec3d>();
        int Remap(int v) { if (used[v] < 0) { used[v] = outVerts.Count; outVerts.Add(verts[v]); } return used[v]; }
        for (int t = 0; t < tris.Count; t++) { var (a, b, c) = tris[t]; tris[t] = (Remap(a), Remap(b), Remap(c)); }
        return (outVerts, tris);
    }

    /// <summary>Edges not shared by exactly one triangle each way round (0 for a closed, consistently wound mesh).</summary>
    public static int OpenEdges(IReadOnlyList<(int A, int B, int C)> tris)
    {
        var count = new Dictionary<(int, int), int>();
        void Add(int u, int v) => count[(u, v)] = count.GetValueOrDefault((u, v)) + 1;
        foreach (var (a, b, c) in tris) { Add(a, b); Add(b, c); Add(c, a); }
        int open = 0;
        // Directed edge counts: in a closed, consistently wound mesh every edge u→v appears once and its reverse v→u
        // once (the neighbouring triangle).
        foreach (var ((u, v), n) in count)
            if (n != 1 || count.GetValueOrDefault((v, u)) != 1) open++;
        return open;
    }

    // Up to 6 decimals (1 nm); adding 0.0 turns -0 into 0 so "-0" is never written.
    private static string N(double v) => (Math.Round(v, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture);

    private static void Meta(XmlWriter x, string name, string value)
    {
        x.WriteStartElement("metadata");
        x.WriteAttributeString("name", name);
        x.WriteString(value);
        x.WriteEndElement();
    }

    private static void Text(ZipArchive zip, string name, string text)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = e.Open();
        var bytes = new UTF8Encoding(false).GetBytes(text);
        s.Write(bytes, 0, bytes.Length);
    }
}
