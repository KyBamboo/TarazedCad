using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Materials;
using TarazedCad.Mathematics;
using TarazedCad.Testing;

namespace TarazedCad.Rendering.Tests;

/// <summary>
/// The render worked in steps (PathTracer.BeginSteps / Step), which the browser version uses because a page has one
/// thread: it must give the very picture the render on threads gives, in slices as small as the caller likes.
/// </summary>
public static class StepsTests
{
    private static RenderScene Scene()
    {
        var scene = new RenderScene { Environment = PhotoBoxEnvironment.Create("Photo Booth") };
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(12, 48, 24), MaterialLibrary.Get("Brass"), Mat4d.Translate(-14, 0, 12)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Sphere(10, 48, 24), MaterialLibrary.Get("Glass - Clear"), Mat4d.Translate(14, -8, 10)));
        scene.Instances.Add(new RenderInstance(MeshBuilders.Cylinder(8, 20, 1.5, 48), MaterialLibrary.Get("Paint - Gloss Red"), Mat4d.Translate(2, 14, 0)));
        scene.Camera = RenderCamera.Frame(scene.Bounds(), new Vec3d(0.2, 1, -0.45), 0.5, 1.6, 1.2);
        return scene;
    }

    private static bool Same(Image a, Image b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        for (int i = 0; i < a.Pixels.Length; i++) if (a.Pixels[i] != b.Pixels[i]) return false;
        return true;
    }

    /// <summary>The render in steps to its end, with this budget for every step; returns the picture and the number of steps.</summary>
    private static (Image Image, int Steps) InSteps(RenderScene scene, RenderSettings st, double budget)
    {
        using var tr = new PathTracer(scene, st);
        tr.BeginSteps();
        int steps = 0;
        while (tr.Step(budget)) { steps++; Assert.True(steps < 1_000_000, "the render in steps never ends"); }
        Assert.True(tr.StepsFinished, "finished once Step says there is no more");
        Assert.Equal(1.0, tr.StepsFraction);
        return (tr.StepsImage!, steps + 1);
    }

    [Test]
    public static void TheSteppedPictureIsTheOneShotPicture()
    {
        var scene = Scene();
        // 70 x 44 is not a whole number of 16-pixel tiles; 11 samples are the passes 1, 1, 2, 4, 3.
        foreach (bool denoise in new[] { false, true })
            foreach (bool transparent in new[] { false, true })
            {
                var st = T.Small(70, 44, 11, denoise, threads: 2);
                st.Device = RenderDevice.Cpu; st.Seed = 5; st.TransparentBackground = transparent;
                var whole = T.Render(scene, st);
                var (tiny, n1) = InSteps(scene, st, 0);          // a row of a tile at a time
                var (some, n2) = InSteps(scene, st, 0.004);
                var (once, n3) = InSteps(scene, st, 1e9);        // all in one step (and one more for the noise)
                Assert.True(Same(whole, tiny), $"steps of one row differ from the render on threads (denoise={denoise}, transparent={transparent})");
                Assert.True(Same(whole, some), $"steps of 4 ms differ (denoise={denoise}, transparent={transparent})");
                Assert.True(Same(whole, once), $"one long step differs (denoise={denoise}, transparent={transparent})");
                Assert.True(n1 > n2 && n2 >= n3, $"smaller budgets take more steps ({n1}, {n2}, {n3})");
                Assert.Equal(denoise ? 2 : 1, n3);
            }
    }

    [Test]
    public static void AnIllustratedStyleStepsToTheSamePictureToo()
    {
        var scene = Scene();
        var st = T.Small(70, 44, 9, threads: 2);
        st.Device = RenderDevice.Cpu; st.Style = RenderStyle.Cartoon; st.Seed = 2;
        Assert.True(Same(T.Render(scene, st), InSteps(scene, st, 0).Image), "the Cartoon style in steps differs");
    }

    [Test]
    public static void AZeroBudgetStepMakesProgress()
    {
        var st = T.Small(48, 32, 4, threads: 1);
        st.Device = RenderDevice.Cpu;
        using var tr = new PathTracer(Scene(), st);
        tr.BeginSteps();
        double before = tr.StepsFraction;
        Assert.Equal(0.0, before);
        for (int i = 0; i < 40; i++)
        {
            Assert.True(tr.Step(0), "more to do after a few rows");
            Assert.True(tr.StepsFraction > before, $"step {i} got nowhere");
            before = tr.StepsFraction;
        }
        Assert.True(tr.StepsProgress.Rays > 0, "rays are counted");
        Assert.False(tr.StepsFinished);
        Assert.True(tr.StepsImage == null, "no finished picture yet");
    }

    [Test]
    public static void StoppedMidWayThePreviewIsAValidPartPicture()
    {
        var scene = Scene();
        var st = T.Small(64, 48, 8, denoise: true, threads: 1);
        st.Device = RenderDevice.Cpu;
        using var tr = new PathTracer(scene, st);
        tr.BeginSteps();
        // Half-way through the first pass: about half the picture is there (opaque), the rest is still see-through.
        while (tr.StepsFraction < 0.5 / 8) tr.Step(0);
        var early = tr.StepsPreview();
        Assert.Equal(64, early.Width); Assert.Equal(48, early.Height);
        Assert.Equal(1f, early.Pixels[4 * (2 * 64 + 5) + 3]);                 // a pixel of the first tile: traced
        int there = 0;
        for (int i = 0; i < 64 * 48; i++)
        {
            float a = early.Pixels[4 * i + 3];
            Assert.True(a == 0f || a == 1f, $"pixel {i} is neither there nor not");
            if (a == 1f) there++;
        }
        Assert.True(there > 64 * 48 * 0.4 && there < 64 * 48 * 0.6, $"{there} of {64 * 48} pixels are there at half of the first pass");
        Assert.True(early.Pixels.All(float.IsFinite), "finite everywhere");
        // In the middle of a later pass every pixel is there, and the preview is close to the finished picture
        // without being it (it has fewer samples and its noise is not taken out).
        while (tr.StepsFraction < 0.6) tr.Step(0);
        var mid = tr.StepsPreview();
        Assert.True(mid.Pixels.All(float.IsFinite), "finite everywhere");
        for (int i = 0; i < 64 * 48; i++) Assert.True(mid.Pixels[4 * i + 3] == 1f, $"pixel {i} is not opaque");
        double lum = 0; for (int i = 0; i < 64 * 48; i++) lum += mid.Pixels[4 * i] + mid.Pixels[4 * i + 1] + mid.Pixels[4 * i + 2];
        Assert.True(lum / (64 * 48) > 0.05, "the part picture is lit, not black");
        // Stopping is just not calling Step again: the tracer can be let go, or begun again from nothing.
        tr.BeginSteps();
        Assert.Equal(0.0, tr.StepsFraction);
        while (tr.Step(1e9)) { }
        Assert.True(Same(T.Render(scene, st), tr.StepsImage!), "begun again, it gives the whole picture");
        Assert.True(ReferenceEquals(tr.StepsImage, tr.StepsPreview()), "once finished, the preview is the picture");
    }
}
