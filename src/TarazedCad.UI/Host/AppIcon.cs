using TarazedCad.Imaging;
using TarazedCad.Platform;

namespace TarazedCad.UI.Host;

/// <summary>
/// The application icon images embedded in this assembly (assets/icon, drawn by tools/make_icon.py): the window icon
/// on Linux and the logo in the app bar. On Windows the executable's icon resource (the same artwork, from
/// tarazedcad.ico) gives the Explorer, title-bar and taskbar icons.
/// </summary>
public static class AppIcon
{
    /// <summary>
    /// Icon sizes embedded as square PNG resources (TarazedCad.Icon.tarazedcad-&lt;size&gt;.png), in pixels.
    /// </summary>
    public static readonly int[] Sizes = { 16, 32, 48, 64, 128, 256 };
    private static IReadOnlyList<WindowIcon>? s_images;

    /// <summary>All sizes, smallest first (empty if the resources are missing).</summary>
    public static IReadOnlyList<WindowIcon> Images => s_images ??= Load();

    /// <summary>The smallest image at least <paramref name="pixels"/> wide (else the largest), or null.</summary>
    public static WindowIcon? AtLeast(float pixels) =>
        Images.FirstOrDefault(i => i.Width >= pixels) ?? Images.LastOrDefault();

    private static List<WindowIcon> Load()
    {
        var list = new List<WindowIcon>();
        var asm = typeof(AppIcon).Assembly;
        foreach (var size in Sizes)
        {
            using var stream = asm.GetManifestResourceStream($"TarazedCad.Icon.tarazedcad-{size}.png");
            if (stream == null) continue;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            try
            {
                var (rgba, w, h) = PngCodec.Decode(ms.ToArray());
                list.Add(new WindowIcon(w, h, rgba));
            }
            catch (InvalidDataException) { }
        }
        return list;
    }
}

/// <summary>
/// The Welcome dialog's banner (assets/welcome/banner.png, drawn by tools/make_welcome_banner.py at twice the size it
/// is shown at): the name, the motto and the rendered sample rocket on the light dialog colour. Read and decoded the
/// first time it is asked for (the dialog's first frame), never at start-up; null if the resource is missing.
/// </summary>
public static class WelcomeBanner
{
    /// <summary>The size it is meant to be shown at, in interface units: half its pixels.</summary>
    public const float ShownWidth = 640, ShownHeight = 170;
    private static bool s_tried;
    private static WindowIcon? s_image;

    /// <summary>True once the picture has been read (for the tests: nothing reads it before the dialog shows).</summary>
    public static bool Loaded => s_tried;

    public static WindowIcon? Image
    {
        get
        {
            if (s_tried) return s_image;
            s_tried = true;
            using var stream = typeof(WelcomeBanner).Assembly.GetManifestResourceStream("TarazedCad.Welcome.banner.png");
            if (stream == null) return null;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            try { var (rgba, w, h) = PngCodec.Decode(ms.ToArray()); s_image = new WindowIcon(w, h, rgba); }
            catch (InvalidDataException) { }
            return s_image;
        }
    }
}
