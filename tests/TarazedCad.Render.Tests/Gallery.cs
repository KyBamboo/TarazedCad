using System.Diagnostics;
using System.Globalization;
using TarazedCad.Mathematics;

namespace TarazedCad.Rendering.Tests;

/// <summary>
/// Renders the documentation images. Run with
/// <c>dotnet run --project tests/TarazedCad.Render.Tests -- --gallery &lt;out.png&gt; [--preset "Photo Booth"] [--w 1200] [--h 750] [--spp 96] [--seed 1] [--margin 1.0] [--no-denoise]</c>.
/// </summary>
public static class Gallery
{
    /// <summary>A handful of primitives in metal / plastic / glass / paint on the studio floor (z = 0).</summary>
    public static RenderScene BuildProductScene(string preset, double aspect)
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create(preset) };
        var lib = MaterialLibrary.Get;

        // brushed aluminium knob with filleted rims and a smaller black anodized cap on top
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(23, 24, 3.5), lib("Aluminum - Brushed"), Mat4d.Translate(-50, 28, 0), "Knob"));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(15, 6, 1.5), lib("Aluminum - Anodized Black"), Mat4d.Translate(-50, 28, 24), "Knob cap"));
        // black anodized enclosure block with a white ABS button
        scene.Instances.Add(new RenderInstance(MeshBuilders.RoundedBox(new Vec3d(-36, -22, 0), new Vec3d(36, 22, 21), 4.5), lib("Aluminum - Anodized Black"),
            Mat4d.Translate(45, 45, 0) * Mat4d.Rotate(Vec3d.UnitZ, 0.28), "Enclosure"));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(8, 4, 1.2), lib("ABS - White Glossy"), Mat4d.Translate(53, 43, 21), "Button"));
        // clear glass sphere in front
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(21, 96, 48), lib("Glass - Clear"), Mat4d.Translate(-12, -32, 21), "Glass ball"));
        // brass ring lying flat
        scene.Instances.Add(new RenderInstance(MeshBuilders.Torus(16, 5.2), lib("Brass"), Mat4d.Translate(98, 6, 5.2), "Brass ring"));
        // chrome ball
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(11, 72, 36), lib("Chrome"), Mat4d.Translate(52, -30, 11), "Chrome ball"));
        // glossy red paint cap, left front
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(13, 30, 2.5), lib("Paint - Gloss Red"), Mat4d.Translate(-95, -8, 0), "Red cap"));
        return scene;
    }

    public static int Run(string[] args)
    {
        string path = "render.png";
        string preset = "Photo Booth";
        int w = 1200, h = 750, spp = 96, seed = 1;
        bool denoise = true;
        float exposure = 1f;
        double fov = 0.5;
        double floor = -1, margin = 1.0;
        var view = new Vec3d(0.30, 1.0, -0.40);
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => args[++i];
            switch (args[i])
            {
                case "--gallery": if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) path = Next(); break;
                case "--preset": preset = Next(); break;
                case "--w": w = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--h": h = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--spp": spp = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--fov": fov = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--no-denoise": denoise = false; break;
                case "--margin": margin = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--floor": floor = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--exposure": exposure = float.Parse(Next(), CultureInfo.InvariantCulture); break;
            }
        }
        var scene = BuildProductScene(preset, w / (double)h);
        if (floor >= 0) scene.Environment.FloorReflectivity = floor;
        scene.Camera = RenderCamera.Frame(scene.Bounds(), view, fov, w / (double)h, margin);
        var settings = new RenderSettings { Width = w, Height = h, SamplesPerPixel = spp, Seed = seed, Denoise = denoise, MaxBounces = 8, Exposure = exposure };
        var sw = Stopwatch.StartNew();
        using var tracer = new PathTracer(scene, settings);
        Console.WriteLine($"scene built in {sw.Elapsed.TotalSeconds:F1}s ({tracer.TriangleCount} triangles)");
        double last = 0;
        var img = tracer.Render(default, new Progress<RenderProgress>(p =>
        {
            if (p.SecondsElapsed - last > 10) { last = p.SecondsElapsed; Console.WriteLine($"  pass {p.Pass}/{p.TotalPasses} {p.SamplesPerPixel} spp {p.RaysPerSecond / 1e6:F2} Mrays/s"); }
        }));
        sw.Stop();
        img.SavePng(path, settings.Exposure, settings.ToneMap);
        Console.WriteLine($"{path}: {w}x{h} {spp} spp {preset} denoise={denoise} total {sw.Elapsed.TotalSeconds:F1}s");
        return 0;
    }
}
