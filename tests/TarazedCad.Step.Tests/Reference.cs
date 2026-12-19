using System.Text.Json;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Step.Tests;

/// <summary>Reference data produced by tools/stepgen (OpenCascade 7.6).</summary>
public sealed class RefInstance
{
    public string Path = "";
    public double Volume, Area;
    public int Faces, Edges;
    public Vec3d Centroid;
    public double[] Matrix = Array.Empty<double>();
    public double[]? Color;
    public List<(Vec3d Centroid, double[] Color)> FaceColors = new();
}

public sealed class RefFile
{
    public string File = "", Unit = "", Schema = "";
    public List<RefInstance> Instances = new();
}

public static class Ref
{
    public static string RepoRoot
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !Directory.Exists(System.IO.Path.Combine(d.FullName, "testdata", "step"))) d = d.Parent;
            return d?.FullName ?? throw new DirectoryNotFoundException("testdata/step not found above " + AppContext.BaseDirectory);
        }
    }

    public static string DataDir => System.IO.Path.Combine(RepoRoot, "testdata", "step");
    public static string DataFile(string name) => System.IO.Path.Combine(DataDir, name);

    private static Dictionary<string, RefFile>? _cache;
    public static RefFile Get(string file)
    {
        _cache ??= Load();
        return _cache[file];
    }

    private static Dictionary<string, RefFile> Load()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(DataFile("expected.json")));
        var res = new Dictionary<string, RefFile>();
        foreach (var f in doc.RootElement.GetProperty("files").EnumerateArray())
        {
            var rf = new RefFile { File = f.GetProperty("file").GetString()!, Unit = f.GetProperty("unit").GetString()!, Schema = f.GetProperty("schema").GetString()! };
            foreach (var i in f.GetProperty("instances").EnumerateArray())
            {
                var c = i.GetProperty("centroid").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                var ri = new RefInstance
                {
                    Path = i.GetProperty("path").GetString()!,
                    Volume = i.GetProperty("volume").GetDouble(), Area = i.GetProperty("area").GetDouble(),
                    Faces = i.GetProperty("faces").GetInt32(), Edges = i.GetProperty("edges").GetInt32(),
                    Centroid = new Vec3d(c[0], c[1], c[2]),
                    Matrix = i.GetProperty("matrix").EnumerateArray().Select(x => x.GetDouble()).ToArray(),
                };
                var col = i.GetProperty("color");
                if (col.ValueKind == JsonValueKind.Array) ri.Color = col.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                foreach (var fc in i.GetProperty("faceColors").EnumerateArray())
                {
                    var cc = fc.GetProperty("centroid").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    ri.FaceColors.Add((new Vec3d(cc[0], cc[1], cc[2]), fc.GetProperty("color").EnumerateArray().Select(x => x.GetDouble()).ToArray()));
                }
                rf.Instances.Add(ri);
            }
            res[rf.File] = rf;
        }
        return res;
    }

    /// <summary>All bodies with their path ("Fixture/Peg/..."), world transform and mesh.</summary>
    public static List<(string Path, Mat4d World, ImportedBody Body)> Bodies(ImportedDocument doc)
    {
        var res = new List<(string, Mat4d, ImportedBody)>();
        void Rec(ImportedNode n, string path, Mat4d parent)
        {
            var world = parent * n.Transform;
            var p = path.Length == 0 ? n.Name : path + "/" + n.Name;
            foreach (var b in n.Bodies) res.Add((p, world, b));
            foreach (var c in n.Children) Rec(c, p, world);
        }
        foreach (var r in doc.Roots) Rec(r, "", Mat4d.Identity);
        return res;
    }

    public static (double R, double G, double B) Srgb(ColorRgba c) => (ColorRgba.LinearToSrgb(c.R), ColorRgba.LinearToSrgb(c.G), ColorRgba.LinearToSrgb(c.B));
}
