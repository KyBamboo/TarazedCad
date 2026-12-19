using System.Globalization;

namespace TarazedCad.Imaging.Video;

/// <summary>A sink for rendered animation frames (video file, image sequence, animated GIF).</summary>
public interface IFrameWriter : IDisposable
{
    int Width { get; }
    int Height { get; }
    double FramesPerSecond { get; }
    /// <summary>Frames written so far.</summary>
    int FrameCount { get; }
    /// <summary>File (or, for sequences, the file name pattern) being written.</summary>
    string Path { get; }
    /// <summary>Appends a frame of 8-bit RGBA pixels (row 0 = top), <see cref="Width"/> × <see cref="Height"/>.</summary>
    void WriteFrame(byte[] rgba);
    /// <summary>Completes the file (headers, index). Further frames are rejected. Dispose finishes too.</summary>
    void Finish();
}

/// <summary>Output kinds of an animation export.</summary>
public enum VideoFormat
{
    /// <summary>Motion-JPEG in an AVI (OpenDML) container.</summary>
    MjpegAvi,
    /// <summary>Numbered PNG files (lossless, keeps transparency).</summary>
    PngSequence,
    /// <summary>Numbered JPEG files.</summary>
    JpegSequence,
    /// <summary>Animated GIF (256 colours per frame, quick previews).</summary>
    Gif,
}

/// <summary>Options shared by the frame writers.</summary>
public sealed record FrameWriterOptions
{
    /// <summary>JPEG quality 1–100 (AVI and JPEG sequences).</summary>
    public int Quality { get; init; } = 90;
    public JpegSubsampling Subsampling { get; init; } = JpegSubsampling.Yuv420;
    /// <summary>First number of an image sequence.</summary>
    public int FirstNumber { get; init; }
    /// <summary>GIF: loop forever (otherwise play once).</summary>
    public bool Loop { get; init; } = true;
}

/// <summary>Picks the writer for an output path and expands image-sequence patterns.</summary>
public static class FrameWriters
{
    /// <summary>
    /// The format an output path asks for: .avi → MJPEG AVI, .gif → animated GIF, .png / .jpg → numbered image sequence
    /// (a path ending in a directory separator or naming an existing directory → PNG files in it). Null when unsupported.
    /// </summary>
    public static VideoFormat? FormatFor(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (path.EndsWith('/') || path.EndsWith('\\') || Directory.Exists(path)) return VideoFormat.PngSequence;
        return System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".avi" => VideoFormat.MjpegAvi,
            ".gif" => VideoFormat.Gif,
            ".png" => VideoFormat.PngSequence,
            ".jpg" or ".jpeg" => VideoFormat.JpegSequence,
            _ => null,
        };
    }

    /// <summary>Why a path cannot be written (unsupported extension), with what to do instead; null when it can.</summary>
    public static string? Unsupported(string path)
    {
        if (FormatFor(path) != null) return null;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return ext is ".mp4" or ".mov" or ".mkv" or ".webm" or ".m4v"
            ? $"{ext} needs a patent-encumbered or external codec, which TarazedCad does not ship. Write .avi (Motion-JPEG, plays everywhere) and re-encode it to MP4 in any video editor (Clipchamp, DaVinci Resolve, Premiere, Shotcut, HandBrake) or with ffmpeg -i in.avi -c:v libx264 -pix_fmt yuv420p out.mp4."
            : $"Unsupported animation file '{System.IO.Path.GetFileName(path)}': use .avi (video), .gif (preview), or a .png/.jpg pattern such as frames/%04d.png (image sequence).";
    }

    /// <summary>Creates the writer for <paramref name="path"/> (see <see cref="FormatFor"/>). Missing directories are created.</summary>
    public static IFrameWriter Create(string path, int width, int height, double fps, FrameWriterOptions? options = null)
    {
        options ??= new FrameWriterOptions();
        var format = FormatFor(path) ?? throw new ArgumentException(Unsupported(path), nameof(path));
        switch (format)
        {
            case VideoFormat.MjpegAvi:
                return AviMjpegWriter.Create(path, width, height, fps, options.Quality, options.Subsampling);
            case VideoFormat.Gif:
                return GifWriter.Create(path, width, height, fps, options.Loop);
            default:
                var pattern = SequencePattern(path, format == VideoFormat.JpegSequence ? ".jpg" : ".png");
                return new ImageSequenceWriter(pattern, width, height, fps, format == VideoFormat.JpegSequence, options);
        }
    }

    /// <summary>
    /// The numbered-file pattern for an image-sequence path: kept when it has a printf placeholder (%d, %04d) or a run of
    /// '#' (frame_####.png); "name.png" becomes "name_%04d.png"; a directory becomes "dir/frame_%04d.png".
    /// </summary>
    public static string SequencePattern(string path, string defaultExtension = ".png")
    {
        if (path.EndsWith('/') || path.EndsWith('\\') || Directory.Exists(path)) return System.IO.Path.Combine(path, "frame_%04d" + defaultExtension);
        if (TryParsePattern(path, out _, out _, out _)) return path;
        var dir = System.IO.Path.GetDirectoryName(path);
        var name = System.IO.Path.GetFileNameWithoutExtension(path) + "_%04d" + System.IO.Path.GetExtension(path);
        return string.IsNullOrEmpty(dir) ? name : System.IO.Path.Combine(dir, name);
    }

    /// <summary>The file name of frame <paramref name="number"/> in a sequence pattern.</summary>
    public static string SequenceFile(string pattern, int number)
    {
        if (!TryParsePattern(pattern, out var start, out var length, out var digits)) throw new ArgumentException($"'{pattern}' has no frame number placeholder (%04d or ####).", nameof(pattern));
        var n = number.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        if (number < 0) n = "-" + Math.Abs(number).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
        return pattern[..start] + n + pattern[(start + length)..];
    }

    /// <summary>Finds the last %d / %0Nd or #### placeholder in the file-name part of a pattern.</summary>
    private static bool TryParsePattern(string pattern, out int start, out int length, out int digits)
    {
        start = length = digits = 0;
        int nameStart = Math.Max(pattern.LastIndexOf('/'), pattern.LastIndexOf('\\')) + 1;
        // Scan backwards so the last placeholder wins; directory names are never searched.
        for (int i = pattern.Length - 1; i >= nameStart; i--)
        {
            if (pattern[i] == 'd' && i > nameStart)
            {
                int j = i - 1;
                while (j >= nameStart && char.IsDigit(pattern[j])) j--;
                if (j >= nameStart && pattern[j] == '%')
                {
                    var spec = pattern.Substring(j + 1, i - j - 1);
                    digits = spec.Length == 0 ? 1 : int.Parse(spec, CultureInfo.InvariantCulture);
                    if (digits > 12) return false;
                    start = j; length = i - j + 1;
                    return true;
                }
            }
            if (pattern[i] == '#')
            {
                int j = i;
                while (j - 1 >= nameStart && pattern[j - 1] == '#') j--;
                start = j; length = i - j + 1; digits = length;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A frame rate as the integer ratio rate/scale of AVI headers: whole numbers exactly, NTSC rates (23.976, 29.97,
    /// 59.94 …) as N·1000/1001, anything else to 1/1000 fps.
    /// </summary>
    public static (uint Rate, uint Scale) Rational(double fps)
    {
        if (!(fps > 0) || !double.IsFinite(fps)) throw new ArgumentOutOfRangeException(nameof(fps), "Frame rate must be positive.");
        var whole = Math.Round(fps);
        if (whole >= 1 && Math.Abs(fps - whole) < 1e-6) return ((uint)whole, 1);
        // NTSC-family rates are N * 1000 / 1001 (29.97 = 30000 / 1001): recognise them so the header stores the exact
        // ratio.
        var ntsc = Math.Round(fps * 1.001);
        if (ntsc >= 1 && Math.Abs(fps - ntsc * 1000 / 1001) < 1e-4) return ((uint)(ntsc * 1000), 1001);
        ulong rate = (ulong)Math.Max(1, Math.Round(fps * 1000)), scale = 1000;
        ulong g = Gcd(rate, scale);
        return ((uint)(rate / g), (uint)(scale / g));
    }

    private static ulong Gcd(ulong a, ulong b) { while (b != 0) (a, b) = (b, a % b); return a; }

    internal static void CheckFrame(byte[] rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (rgba.Length != width * height * 4) throw new ArgumentException($"Frame must be {width}×{height} RGBA ({width * height * 4} bytes), got {rgba.Length} bytes.", nameof(rgba));
    }
}

/// <summary>Writes each frame as its own numbered PNG (lossless, with alpha) or JPEG file.</summary>
public sealed class ImageSequenceWriter : IFrameWriter
{
    private readonly bool _jpeg;
    private readonly FrameWriterOptions _options;
    private bool _finished;

    public ImageSequenceWriter(string pattern, int width, int height, double fps, bool jpeg, FrameWriterOptions? options = null)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        Path = pattern; Width = width; Height = height; FramesPerSecond = fps; _jpeg = jpeg;
        _options = options ?? new FrameWriterOptions();
        FrameWriters.SequenceFile(pattern, 0); // validates the placeholder
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(FrameWriters.SequenceFile(pattern, 0)));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public int Width { get; }
    public int Height { get; }
    public double FramesPerSecond { get; }
    public int FrameCount { get; private set; }
    public string Path { get; }
    /// <summary>Files written so far.</summary>
    public List<string> Files { get; } = new();

    public void WriteFrame(byte[] rgba)
    {
        if (_finished) throw new InvalidOperationException("The sequence is finished.");
        FrameWriters.CheckFrame(rgba, Width, Height);
        var file = FrameWriters.SequenceFile(Path, _options.FirstNumber + FrameCount);
        File.WriteAllBytes(file, _jpeg ? JpegEncoder.Encode(rgba, Width, Height, _options.Quality, _options.Subsampling) : PngCodec.Encode(rgba, Width, Height));
        Files.Add(file);
        FrameCount++;
    }

    public void Finish() => _finished = true;
    public void Dispose() => Finish();
}
