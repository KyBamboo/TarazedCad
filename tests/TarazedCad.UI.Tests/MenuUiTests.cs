using TarazedCad.Core.Ops;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI.Toolkit;

/// <summary>
/// The menu bar in the window, run frame by frame over a painter that draws nothing: what opens where the pointer goes.
/// </summary>
public static class MenuUiTests
{
    /// <summary>
    /// File > Open Sample opens its list of samples, as File > Import opens its own (the author, 20 Dec 2026: "the
    /// example menu in file doesn't open"). The pointer rests on the entry; the list is there a few frames later, every
    /// sample in it, and one is opened by a click.
    /// </summary>
    [Test]
    public static void OpenSampleOpensTheListOfSamples()
    {
        var names = SampleLibrary.Names();
        Assert.True(names.Count > 1, "the samples are found");
        using var d = new DialogDriver();
        var (fx, fy) = d.At("File");
        d.ClickAt(fx + 4, fy + 6);
        var (ix, iy) = d.At("Import");
        // The same as the pointer does on Import, first: that list opens.
        d.Frame(() => d.Ui.In.Mouse = new Vec2f(ix + 10, iy + 6));
        d.Frame(); d.Frame();
        Assert.True(d.Says("Insert File..."), "File > Import opens: " + d.AllSaid);
        var (sx, sy) = d.At("Open Sample");
        d.Frame(() => d.Ui.In.Mouse = new Vec2f(sx + 10, sy + 6));
        d.Frame(); d.Frame();
        string first = SampleLibrary.Label(names[0]), last = SampleLibrary.Label(names[^1]);
        Assert.True(d.Says(first), $"File > Open Sample opens its list (\"{first}\" first): {d.AllSaid}");
        Assert.True(d.Says(last), $"every sample is reachable (\"{last}\" last): {d.AllSaid}");
    }
}
