using System.IO.Compression;
using System.Text.Json;
using TarazedCad.Mathematics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// Saving and loading shapes of the exact kernel: one JSON document listing the vertices, curves, edges and surfaces
/// once each, and the solids' faces and loops referring to them by number (so what is shared stays shared). Numbers are
/// written so that they read back to exactly the same value. <see cref="BrepKernel.Serialize"/> gzips it.
/// </summary>
internal static class BrepFile
{
    private const int Version = 1;

    public static byte[] Write(BrepShape shape, bool compress)
    {
        var verts = new Dictionary<Vertex, int>(ReferenceEqualityComparer.Instance);
        var curves = new Dictionary<Curve3, int>(ReferenceEqualityComparer.Instance);
        var edges = new Dictionary<Edge, int>(ReferenceEqualityComparer.Instance);
        var surfs = new Dictionary<Surface, int>(ReferenceEqualityComparer.Instance);
        var vList = new List<Vertex>(); var cList = new List<Curve3>(); var eList = new List<Edge>(); var sList = new List<Surface>();
        int V(Vertex v) { if (!verts.TryGetValue(v, out var i)) { verts[v] = i = vList.Count; vList.Add(v); } return i; }
        int C(Curve3 c) { if (!curves.TryGetValue(c, out var i)) { curves[c] = i = cList.Count; cList.Add(c); } return i; }
        int E(Edge e) { if (!edges.TryGetValue(e, out var i)) { V(e.V0); V(e.V1); if (e.Curve != null) C(e.Curve); edges[e] = i = eList.Count; eList.Add(e); } return i; }
        int S(Surface s)
        {
            if (surfs.TryGetValue(s, out var i)) return i;
            // The curves a surface is built on are stored with the others.
            // (An offset surface is built on another surface: that one's curves.)
            var on = s is OffsetSurface off ? off.Basis : s;
            if (on is RevolutionSurface r) C(r.Gen);
            if (on is ExtrusionSurface x) C(x.Basis);
            if (on is LoftSurface l) foreach (var c in l.Curves) C(c);
            surfs[s] = i = sList.Count; sList.Add(s);
            return i;
        }
        foreach (var f in shape.Faces) { S(f.Surface); foreach (var l in f.Loops) foreach (var c in l.Coedges) E(c.Edge); }

        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("apexbrep", Version);
            w.WriteStartArray("vertices");
            foreach (var v in vList) Vec(w, null, v.P);
            w.WriteEndArray();
            w.WriteStartArray("curves");
            foreach (var c in cList) WriteCurve(w, c);
            w.WriteEndArray();
            w.WriteStartArray("edges");
            foreach (var e in eList)
            {
                w.WriteStartObject();
                w.WriteNumber("c", e.Curve == null ? -1 : curves[e.Curve]);
                w.WriteNumber("t0", e.T0); w.WriteNumber("t1", e.T1);
                w.WriteNumber("v0", verts[e.V0]); w.WriteNumber("v1", verts[e.V1]);
                // (Only an edge read from a file that was loose there has any: see Edge.Slack.)
                if (e.Slack > 0) w.WriteNumber("slack", e.Slack);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteStartArray("surfaces");
            foreach (var s in sList) WriteSurface(w, s, curves);
            w.WriteEndArray();
            w.WriteStartArray("solids");
            foreach (var solid in shape.Solids)
            {
                w.WriteStartArray();
                foreach (var f in solid.Faces)
                {
                    w.WriteStartObject();
                    w.WriteNumber("s", surfs[f.Surface]);
                    w.WriteBoolean("sense", f.Sense);
                    w.WriteStartArray("loops");
                    foreach (var l in f.Loops)
                    {
                        w.WriteStartArray();
                        foreach (var c in l.Coedges)
                        {
                            w.WriteStartObject();
                            w.WriteNumber("e", edges[c.Edge]);
                            w.WriteBoolean("f", c.Forward);
                            w.WritePropertyName("p");
                            WritePcurve(w, c.Pcurve);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        var json = ms.ToArray();
        if (!compress) return json;
        using var zipped = new MemoryStream();
        using (var gz = new GZipStream(zipped, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(json, 0, json.Length);
        return zipped.ToArray();
    }

    private static void Vec(Utf8JsonWriter w, string? name, Vec3d v)
    {
        if (name != null) w.WriteStartArray(name); else w.WriteStartArray();
        w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteNumberValue(v.Z);
        w.WriteEndArray();
    }

    private static void Vec(Utf8JsonWriter w, string name, Vec2d v)
    {
        w.WriteStartArray(name);
        w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y);
        w.WriteEndArray();
    }

    private static void Numbers(Utf8JsonWriter w, string name, IEnumerable<double> values)
    {
        w.WriteStartArray(name);
        foreach (var x in values) w.WriteNumberValue(x);
        w.WriteEndArray();
    }

    private static void WriteSpline(Utf8JsonWriter w, BSpline3 b, bool flat)
    {
        w.WriteString("t", "bspline");
        w.WriteNumber("deg", b.Degree);
        Numbers(w, "knots", b.Knots);
        Numbers(w, "poles", b.Poles.SelectMany(p => flat ? new[] { p.X, p.Y } : new[] { p.X, p.Y, p.Z }));
        if (b.Weights != null) Numbers(w, "weights", b.Weights);
    }

    private static void WriteCurve(Utf8JsonWriter w, Curve3 c)
    {
        w.WriteStartObject();
        switch (c)
        {
            case Line3 l: w.WriteString("t", "line"); Vec(w, "p", l.P); Vec(w, "d", l.D); break;
            case Ellipse3 e: w.WriteString("t", "ellipse"); Vec(w, "o", e.O); Vec(w, "a", e.A); Vec(w, "b", e.B); break;
            case BSpline3 b: WriteSpline(w, b, false); break;
            default: throw new KernelException($"Cannot save a curve of type {c.GetType().Name}.");
        }
        w.WriteEndObject();
    }

    private static void WritePcurve(Utf8JsonWriter w, Curve2 c)
    {
        w.WriteStartObject();
        switch (c)
        {
            case Line2 l: w.WriteString("t", "line"); Vec(w, "p", l.P); Vec(w, "d", l.D); break;
            case Ellipse2 e: w.WriteString("t", "ellipse"); Vec(w, "o", e.O); Vec(w, "a", e.A); Vec(w, "b", e.B); break;
            case BSpline2 b: WriteSpline(w, b.Curve, true); break;
            // Nothing of its own to save: it is worked out again from the face's surface and the edge's curve. Only
            // the (u, v) at its middle is kept, which says which turn of a closed surface it is on.
            case ProjectedCurve2 pr: w.WriteString("t", "projected"); Vec(w, "m", pr.Middle); break;
            default: throw new KernelException($"Cannot save a pcurve of type {c.GetType().Name}.");
        }
        w.WriteEndObject();
    }

    private static void WriteSurface(Utf8JsonWriter w, Surface s, Dictionary<Curve3, int> curves)
    {
        w.WriteStartObject();
        switch (s)
        {
            case PlaneSurface p: w.WriteString("t", "plane"); Vec(w, "o", p.O); Vec(w, "x", p.X); Vec(w, "y", p.Y); break;
            case CylinderSurface c: w.WriteString("t", "cylinder"); Vec(w, "o", c.O); Vec(w, "a", c.A); Vec(w, "b", c.B); Vec(w, "c", c.C); break;
            case ConeSurface c: w.WriteString("t", "cone"); Vec(w, "o", c.O); Vec(w, "a", c.A); Vec(w, "b", c.B); Vec(w, "c", c.C); w.WriteNumber("r0", c.R0); w.WriteNumber("dr", c.DR); break;
            case SphereSurface c: w.WriteString("t", "sphere"); Vec(w, "o", c.O); Vec(w, "a", c.A); Vec(w, "b", c.B); Vec(w, "c", c.C); break;
            case TorusSurface c: w.WriteString("t", "torus"); Vec(w, "o", c.O); Vec(w, "a", c.A); Vec(w, "b", c.B); Vec(w, "c", c.C); w.WriteNumber("R", c.R); w.WriteNumber("r", c.Rt); break;
            case RevolutionSurface r: w.WriteString("t", "revolution"); Numbers(w, "m", r.Local.ToRowMajor()); w.WriteNumber("g", curves[r.Gen]); break;
            case ExtrusionSurface x: w.WriteString("t", "extrusion"); w.WriteNumber("b", curves[x.Basis]); Vec(w, "d", x.D); break;
            case LoftSurface l:
                w.WriteString("t", "loft"); Numbers(w, "c", l.Curves.Select(c => (double)curves[c])); Numbers(w, "from", l.From); Numbers(w, "to", l.To);
                Numbers(w, "at", l.Stations); w.WriteNumber("deg", l.VDegree);
                if (l.Local) w.WriteBoolean("local", true);
                if (l.Kinks.Count > 0) Numbers(w, "kinks", l.Kinks.Select(k => (double)k));
                break;
            case BSplineSurface b:
                {
                    // Control points row by row (all of the first u, then the next), weights the same way.
                    w.WriteString("t", "bspline"); w.WriteNumber("du", b.UDegree); w.WriteNumber("dv", b.VDegree);
                    Numbers(w, "ku", b.UKnots); Numbers(w, "kv", b.VKnots);
                    Numbers(w, "poles", b.Poles.Cast<Vec3d>().SelectMany(q => new[] { q.X, q.Y, q.Z }));
                    if (b.Weights != null) Numbers(w, "weights", b.Weights.Cast<double>());
                    break;
                }
            case OffsetSurface o:
                // The basis written inside it, the distance, and the range it is used over.
                w.WriteString("t", "offset"); w.WriteNumber("d", o.D); Numbers(w, "r", new[] { o.UFirst, o.ULast, o.VFirst, o.VLast });
                w.WritePropertyName("b"); WriteSurface(w, o.Basis, curves);
                break;
            default: throw new KernelException($"Cannot save a surface of type {s.GetType().Name}.");
        }
        w.WriteEndObject();
    }

    // ------------------------------------------------------------------ reading

    public static BrepShape Read(BrepKernel kernel, byte[] data)
    {
        if (data == null || data.Length == 0) throw new KernelException("Deserialize: no data.");
        // 1F 8B is the gzip magic number: data from Serialize is compressed, plain JSON is accepted too.
        if (data.Length > 2 && data[0] == 0x1F && data[1] == 0x8B)
        {
            try
            {
                using var src = new MemoryStream(data);
                using var gz = new GZipStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                gz.CopyTo(dst);
                data = dst.ToArray();
            }
            catch (Exception e) when (e is InvalidDataException or IOException) { throw new KernelException("Deserialize: the data is corrupt (" + e.Message + ").", e); }
        }
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (!root.TryGetProperty("apexbrep", out var ver)) throw new KernelException("Deserialize: this is not a shape of the Tarazed kernel.");
            if (ver.GetInt32() > Version) throw new KernelException("Deserialize: the shape was saved by a newer version of TarazedCad.");
            var verts = root.GetProperty("vertices").EnumerateArray().Select(v => new Vertex(V3(v))).ToList();
            var curves = root.GetProperty("curves").EnumerateArray().Select(ReadCurve).ToList();
            var edges = root.GetProperty("edges").EnumerateArray().Select(e =>
            {
                int c = e.GetProperty("c").GetInt32();
                return new Edge(c < 0 ? null : curves[c], e.GetProperty("t0").GetDouble(), e.GetProperty("t1").GetDouble(), verts[e.GetProperty("v0").GetInt32()], verts[e.GetProperty("v1").GetInt32()],
                    e.TryGetProperty("slack", out var slack) ? slack.GetDouble() : 0);
            }).ToList();
            var surfs = root.GetProperty("surfaces").EnumerateArray().Select(s => ReadSurface(s, curves)).ToList();
            var solids = root.GetProperty("solids").EnumerateArray().Select(solid => new Solid(solid.EnumerateArray().Select(f =>
            {
                var surface = surfs[f.GetProperty("s").GetInt32()];
                return new Face(surface, f.GetProperty("sense").GetBoolean(),
                    f.GetProperty("loops").EnumerateArray().Select(l => new Loop(l.EnumerateArray().Select(c =>
                    {
                        var edge = edges[c.GetProperty("e").GetInt32()];
                        return new Coedge(edge, c.GetProperty("f").GetBoolean(), ReadPcurve(c.GetProperty("p"), surface, edge));
                    }).ToList())).ToList());
            }).ToList())).ToList();
            return new BrepShape(kernel, solids);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or FormatException)
        {
            throw new KernelException("Deserialize: the data is not a valid shape (" + e.Message + ").", e);
        }
    }

    private static Vec3d V3(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble());
    private static Vec3d V3(JsonElement e, string name) => V3(e.GetProperty(name));
    private static Vec2d V2(JsonElement e, string name) { var a = e.GetProperty(name); return new Vec2d(a[0].GetDouble(), a[1].GetDouble()); }
    private static double[] Doubles(JsonElement e, string name) => e.GetProperty(name).EnumerateArray().Select(x => x.GetDouble()).ToArray();

    private static BSpline3 ReadSpline(JsonElement e, bool flat)
    {
        var raw = Doubles(e, "poles");
        int dim = flat ? 2 : 3;
        var poles = new Vec3d[raw.Length / dim];
        for (int i = 0; i < poles.Length; i++) poles[i] = flat ? new Vec3d(raw[2 * i], raw[2 * i + 1], 0) : new Vec3d(raw[3 * i], raw[3 * i + 1], raw[3 * i + 2]);
        return new BSpline3(e.GetProperty("deg").GetInt32(), Doubles(e, "knots"), poles, e.TryGetProperty("weights", out _) ? Doubles(e, "weights") : null);
    }

    private static BSplineSurface ReadSplineSurface(JsonElement e)
    {
        int du = e.GetProperty("du").GetInt32(), dv = e.GetProperty("dv").GetInt32();
        double[] ku = Doubles(e, "ku"), kv = Doubles(e, "kv"), raw = Doubles(e, "poles");
        int nu = ku.Length - du - 1, nv = kv.Length - dv - 1;
        if (nu < 1 || nv < 1 || raw.Length != 3 * nu * nv) throw new KernelException("Deserialize: a spline surface's control points do not match its knots.");
        var poles = new Vec3d[nu, nv];
        for (int i = 0; i < nu; i++)
            for (int j = 0; j < nv; j++) { int at = 3 * (i * nv + j); poles[i, j] = new Vec3d(raw[at], raw[at + 1], raw[at + 2]); }
        double[,]? weights = null;
        if (e.TryGetProperty("weights", out _))
        {
            var w = Doubles(e, "weights");
            if (w.Length != nu * nv) throw new KernelException("Deserialize: a spline surface's weights do not match its control points.");
            weights = new double[nu, nv];
            for (int i = 0; i < nu; i++)
                for (int j = 0; j < nv; j++) weights[i, j] = w[i * nv + j];
        }
        return new BSplineSurface(du, dv, ku, kv, poles, weights);
    }

    private static Curve3 ReadCurve(JsonElement e) => e.GetProperty("t").GetString() switch
    {
        "line" => new Line3(V3(e, "p"), V3(e, "d")),
        "ellipse" => new Ellipse3(V3(e, "o"), V3(e, "a"), V3(e, "b")),
        "bspline" => ReadSpline(e, false),
        var t => throw new KernelException($"Deserialize: unknown curve type '{t}'."),
    };

    private static Curve2 ReadPcurve(JsonElement e, Surface surface, Edge edge) => e.GetProperty("t").GetString() switch
    {
        "projected" when edge.Curve != null => new ProjectedCurve2(surface, edge.Curve, edge.T0, edge.T1, V2(e, "m")),
        "line" => new Line2(V2(e, "p"), V2(e, "d")),
        "ellipse" => new Ellipse2(V2(e, "o"), V2(e, "a"), V2(e, "b")),
        "bspline" => new BSpline2(ReadSpline(e, true)),
        var t => throw new KernelException($"Deserialize: unknown pcurve type '{t}'."),
    };

    private static Surface ReadSurface(JsonElement e, List<Curve3> curves) => e.GetProperty("t").GetString() switch
    {
        "plane" => new PlaneSurface(V3(e, "o"), V3(e, "x"), V3(e, "y")),
        "cylinder" => new CylinderSurface(V3(e, "o"), V3(e, "a"), V3(e, "b"), V3(e, "c")),
        "cone" => new ConeSurface(V3(e, "o"), V3(e, "a"), V3(e, "b"), V3(e, "c"), e.GetProperty("r0").GetDouble(), e.GetProperty("dr").GetDouble()),
        "sphere" => new SphereSurface(V3(e, "o"), V3(e, "a"), V3(e, "b"), V3(e, "c")),
        "torus" => new TorusSurface(V3(e, "o"), V3(e, "a"), V3(e, "b"), V3(e, "c"), e.GetProperty("R").GetDouble(), e.GetProperty("r").GetDouble()),
        "revolution" => new RevolutionSurface(Mat4d.FromRowMajor(Doubles(e, "m")), curves[e.GetProperty("g").GetInt32()]),
        "extrusion" => new ExtrusionSurface(curves[e.GetProperty("b").GetInt32()], V3(e, "d")),
        "bspline" => ReadSplineSurface(e),
        "offset" => new OffsetSurface(ReadSurface(e.GetProperty("b"), curves), e.GetProperty("d").GetDouble(), Doubles(e, "r")[0], Doubles(e, "r")[1], Doubles(e, "r")[2], Doubles(e, "r")[3]),
        "loft" => new LoftSurface(Doubles(e, "c").Select(i => curves[(int)i]).ToList(), Doubles(e, "from"), Doubles(e, "to"), Doubles(e, "at"), e.GetProperty("deg").GetInt32(), e.TryGetProperty("local", out var local) && local.GetBoolean(),
            e.TryGetProperty("kinks", out _) ? Doubles(e, "kinks").Select(k => (int)k).ToArray() : null),
        var t => throw new KernelException($"Deserialize: unknown surface type '{t}'."),
    };
}
