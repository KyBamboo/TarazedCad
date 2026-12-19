using System.Globalization;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.IO.Kicad;

/// <summary>One coloured mesh of a VRML model (millimetres).</summary>
public sealed record VrmlPart(string Name, ShapeMesh Mesh, ColorRgba Color);

/// <summary>
/// Minimal VRML 2.0 (VRML97) reader for KiCad 3D models: Transform/Group/Shape nodes with IndexedFaceSet geometry and
/// Material colours, DEF/USE. Units follow KiCad's VRML plugin: legacy KiCad models are in 0.1 inch (×2.54 to mm)
/// unless the file has a top-level Transform with a non-unity scale (pcbnew exports), whose scale then applies as is.
/// </summary>
public static class VrmlReader
{
    private sealed class Node
    {
        public string Type = "";
        public readonly Dictionary<string, object> Fields = new(StringComparer.Ordinal);
        public List<double> Numbers(string f) => Fields.TryGetValue(f, out var v) && v is List<double> l ? l : new List<double>();
        public Node? Child(string f) => Fields.TryGetValue(f, out var v) ? v as Node ?? (v as List<Node>)?.FirstOrDefault() : null;
        public List<Node> Children(string f) => Fields.TryGetValue(f, out var v) ? v as List<Node> ?? (v is Node n ? new List<Node> { n } : new List<Node>()) : new List<Node>();
    }

    public static List<VrmlPart> Read(byte[] bytes, out List<string> warnings) => Read(System.Text.Encoding.UTF8.GetString(bytes), out warnings);

    public static List<VrmlPart> Read(string text, out List<string> warnings)
    {
        warnings = new List<string>();
        var header = text.Length > 64 ? text[..64] : text;
        if (header.StartsWith("#VRML V1.0", StringComparison.Ordinal))
            throw new InvalidDataException("VRML 1.0 models are not supported; use the model's STEP file.");
        if (!header.StartsWith("#VRML V2.0", StringComparison.Ordinal))
            warnings.Add("The file has no '#VRML V2.0' header; reading it as VRML 2.0.");
        var tokens = Tokenize(text);
        int pos = 0;
        var defs = new Dictionary<string, Node>(StringComparer.Ordinal);
        var roots = new List<Node>();
        while (pos < tokens.Count)
        {
            var n = ParseNode(tokens, ref pos, defs);
            if (n != null) roots.Add(n); else pos++;
        }
        // KiCad's legacy unit rule (plugins/3d/vrml: 1 unit = 0.1 inch unless a top-level Transform scales the model).
        bool scaled = roots.Any(r => r.Type == "Transform" && r.Numbers("scale") is { Count: 3 } s && s.Any(v => Math.Abs(v - 1) > 1e-9));
        var root = scaled ? Mat4d.Identity : Mat4d.Scale(2.54);
        var parts = new List<VrmlPart>();
        foreach (var r in roots) Walk(r, root, parts, 0);
        if (parts.Count == 0) warnings.Add("The VRML file has no IndexedFaceSet geometry.");
        return parts;
    }

    // VRML tokens: '#' starts a comment to the end of the line; commas count as whitespace; braces and brackets are
    // tokens of their own; quoted strings are kept with a leading '"' as a marker (no closing quote).
    private static List<string> Tokenize(string s)
    {
        var list = new List<string>();
        int i = 0, n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (c == '#') { while (i < n && s[i] != '\n') i++; continue; }
            if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
            if (c is '{' or '}' or '[' or ']') { list.Add(c.ToString()); i++; continue; }
            if (c == '"')
            {
                int start = ++i;
                while (i < n && s[i] != '"') { if (s[i] == '\\') i++; i++; }
                list.Add("\"" + s[start..Math.Min(i, n)]);
                i++;
                continue;
            }
            int b = i;
            while (i < n && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '[' or ']' or ',' or '#' or '"')) i++;
            list.Add(s[b..i]);
        }
        return list;
    }

    private static bool IsNumber(string t, out double v) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    private static Node? ParseNode(List<string> t, ref int p, Dictionary<string, Node> defs)
    {
        // DEF name Type { field value ... } registers the node under the name; USE name re-uses that same node
        // instance (an unknown name gives an empty "Null" node).
        if (p >= t.Count) return null;
        string? def = null;
        if (t[p] == "USE") { p += 2; return p - 1 < t.Count && defs.TryGetValue(t[p - 1], out var used) ? used : new Node { Type = "Null" }; }
        if (t[p] == "DEF" && p + 1 < t.Count) { def = t[p + 1]; p += 2; }
        if (p + 1 >= t.Count || t[p + 1] != "{") return null;
        var node = new Node { Type = t[p] };
        p += 2;
        if (def != null) defs[def] = node;
        while (p < t.Count && t[p] != "}")
        {
            var field = t[p++];
            if (p >= t.Count) break;
            if (field is "ROUTE" or "PROTO" or "EXTERNPROTO") { Skip(t, ref p); continue; }
            node.Fields[field] = ParseValue(t, ref p, defs);
        }
        p++; // '}'
        return node;
    }

    private static object ParseValue(List<string> t, ref int p, Dictionary<string, Node> defs)
    {
        if (t[p] == "[")
        {
            p++;
            var nums = new List<double>();
            var nodes = new List<Node>();
            var strings = new List<string>();
            while (p < t.Count && t[p] != "]")
            {
                if (IsNumber(t[p], out var v)) { nums.Add(v); p++; }
                else if (t[p].StartsWith('"')) { strings.Add(t[p][1..]); p++; }
                else if (ParseNode(t, ref p, defs) is { } n) nodes.Add(n);
                else p++;
            }
            p++;
            return nodes.Count > 0 ? nodes : strings.Count > 0 && nums.Count == 0 ? strings : nums;
        }
        if (t[p] is "DEF" or "USE" || (p + 1 < t.Count && t[p + 1] == "{" && !IsNumber(t[p], out _)))
            return (object?)ParseNode(t, ref p, defs) ?? new Node { Type = "Null" };
        if (t[p] == "NULL") { p++; return new Node { Type = "Null" }; }
        var list = new List<double>();
        while (p < t.Count && IsNumber(t[p], out var v)) { list.Add(v); p++; }
        if (list.Count > 0) return list;
        var word = t[p++];
        return word == "TRUE" ? new List<double> { 1 } : word == "FALSE" ? new List<double> { 0 } : word.TrimStart('"');
    }

    private static void Skip(List<string> t, ref int p)
    {
        int depth = 0;
        while (p < t.Count)
        {
            var s = t[p++];
            if (s is "{" or "[") depth++;
            else if (s is "}" or "]") { depth--; if (depth <= 0) return; }
        }
    }

    private static Mat4d Rotation(List<double> r) =>
        r.Count == 4 && Math.Abs(r[3]) > 1e-15 && new Vec3d(r[0], r[1], r[2]).LengthSquared > 1e-18 ? Mat4d.Rotate(new Vec3d(r[0], r[1], r[2]), r[3]) : Mat4d.Identity;

    private static void Walk(Node n, Mat4d m, List<VrmlPart> parts, int depth)
    {
        if (depth > 64) return;
        switch (n.Type)
        {
            case "Transform":
                {
                    var tr = n.Numbers("translation"); var c = n.Numbers("center"); var sc = n.Numbers("scale");
                    Vec3d T(List<double> v) => v.Count == 3 ? new Vec3d(v[0], v[1], v[2]) : Vec3d.Zero;
                    var s = sc.Count == 3 ? new Vec3d(sc[0], sc[1], sc[2]) : new Vec3d(1, 1, 1);
                    var so = Rotation(n.Numbers("scaleOrientation"));
                    // VRML97 Transform: P' = T · C · R · SR · S · SR⁻¹ · C⁻¹ · P (translation, centre, rotation, scale
                    // orientation, scale), as the VRML97 Transform node defines it.
                    var local = Mat4d.Translate(T(tr)) * Mat4d.Translate(T(c)) * Rotation(n.Numbers("rotation")) * so * Mat4d.Scale(s) * so.Inverse() * Mat4d.Translate(-T(c));
                    foreach (var ch in n.Children("children")) Walk(ch, m * local, parts, depth + 1);
                    break;
                }
            case "Group":
            case "Anchor":
            case "Collision":
            case "Billboard":
                foreach (var ch in n.Children("children")) Walk(ch, m, parts, depth + 1);
                break;
            case "Switch":
                {
                    var choice = n.Children("choice");
                    var w = n.Numbers("whichChoice");
                    int k = w.Count > 0 ? (int)w[0] : -1;
                    if (k >= 0 && k < choice.Count) Walk(choice[k], m, parts, depth + 1);
                    break;
                }
            case "Shape":
                {
                    var geo = n.Child("geometry");
                    if (geo?.Type != "IndexedFaceSet") break;
                    var mesh = FaceSet(geo, m);
                    if (mesh == null) break;
                    var mat = n.Child("appearance")?.Child("material");
                    var dc = mat?.Numbers("diffuseColor") ?? new List<double>();
                    var tr = mat?.Numbers("transparency") ?? new List<double>();
                    // VRML colours are display (sRGB) values: converted to linear; alpha = 1 − transparency.
                    var color = dc.Count == 3
                        ? new ColorRgba(ColorRgba.SrgbToLinear((float)dc[0]), ColorRgba.SrgbToLinear((float)dc[1]), ColorRgba.SrgbToLinear((float)dc[2]), tr.Count > 0 ? (float)(1 - tr[0]) : 1f)
                        : new ColorRgba(0.6f, 0.6f, 0.6f);
                    parts.Add(new VrmlPart($"Shape{parts.Count + 1}", mesh, color));
                    break;
                }
        }
    }

    /// <summary>Triangulated (fan) faces with normals smoothed within the set's crease angle.</summary>
    private static ShapeMesh? FaceSet(Node f, Mat4d m)
    {
        var coords = f.Child("coord")?.Numbers("point") ?? new List<double>();
        var index = f.Numbers("coordIndex");
        if (coords.Count < 9 || index.Count < 3) return null;
        var pts = new List<Vec3d>(coords.Count / 3);
        for (int i = 0; i + 2 < coords.Count; i += 3) pts.Add(m.TransformPoint(new Vec3d(coords[i], coords[i + 1], coords[i + 2])));
        var ccwField = f.Numbers("ccw");
        // coordIndex lists polygons separated by -1. Triangles are wound counter-clockwise: reversed when the file says
        // ccw FALSE, and again when the placement mirrors (negative determinant), since a mirror flips the winding.
        bool ccw = ccwField.Count == 0 || ccwField[0] != 0;
        bool flip = !ccw ^ (Det(m) < 0);
        var crease = f.Numbers("creaseAngle") is { Count: > 0 } ca ? ca[0] : 0;
        var tris = new List<(int A, int B, int C)>();
        var poly = new List<int>();
        void Flush()
        {
            for (int k = 1; k + 1 < poly.Count; k++)
                if (poly[0] < pts.Count && poly[k] < pts.Count && poly[k + 1] < pts.Count && poly[0] >= 0 && poly[k] >= 0 && poly[k + 1] >= 0)
                    tris.Add(flip ? (poly[0], poly[k + 1], poly[k]) : (poly[0], poly[k], poly[k + 1]));
            poly.Clear();
        }
        foreach (var v in index) { if (v < 0) Flush(); else poly.Add((int)v); }
        Flush();
        if (tris.Count == 0) return null;
        var faceN = tris.Select(t => Vec3d.Cross(pts[t.B] - pts[t.A], pts[t.C] - pts[t.A]).Normalized()).ToList();
        var incident = new List<int>[pts.Count];
        for (int t = 0; t < tris.Count; t++)
            foreach (var v in new[] { tris[t].A, tris[t].B, tris[t].C }) (incident[v] ??= new List<int>()).Add(t);
        double cosCrease = Math.Cos(Math.Clamp(crease, 0, Math.PI));
        var mesh = new ShapeMesh();
        mesh.Faces.Add(new MeshFace { Kind = SurfaceKind.Other, Name = "VRML" });
        for (int t = 0; t < tris.Count; t++)
        {
            var n0 = faceN[t];
            if (n0.IsZero()) continue;
            // Smooth shading within the crease angle: a corner's normal is the average of the normals of the faces
            // round that vertex that are within creaseAngle of this face; sharper neighbours are left out (VRML97
            // rule).
            int Vert(int v)
            {
                var n = n0;
                if (crease > 0)
                {
                    var sum = Vec3d.Zero;
                    foreach (var o in incident[v]) if (Vec3d.Dot(faceN[o], n0) >= cosCrease - 1e-9) sum += faceN[o];
                    if (!sum.IsZero()) n = sum.Normalized();
                }
                return mesh.AddVertex(pts[v], n);
            }
            mesh.AddTriangle(Vert(tris[t].A), Vert(tris[t].B), Vert(tris[t].C), 0);
        }
        return mesh.IsEmpty ? null : mesh;
    }

    private static double Det(Mat4d m) =>
        m.M00 * (m.M11 * m.M22 - m.M12 * m.M21) - m.M01 * (m.M10 * m.M22 - m.M12 * m.M20) + m.M02 * (m.M10 * m.M21 - m.M11 * m.M20);
}
