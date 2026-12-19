namespace TarazedCad.Imaging.Video;

/// <summary>
/// Animated GIF (GIF89a) for quick previews that play in browsers, chat and e-mail: each frame gets its own 256-colour
/// palette (median cut over a 15-bit colour histogram) with a light 4×4 ordered dither (stable from frame to frame,
/// unlike error diffusion, so flat areas don't crawl), LZW coded, looping. GIF delays are whole centiseconds: frame
/// times are rounded with the error carried, and rates above 50 fps play at 50 (players slow shorter delays down).
/// </summary>
public sealed class GifWriter : IFrameWriter
{
    private readonly Stream _s;
    private readonly bool _owns;
    private bool _finished;
    private double _clock; // centiseconds written so far

    private GifWriter(Stream s, bool owns, string path, int width, int height, double fps, bool loop)
    {
        if (width < 1 || height < 1 || width > 65535 || height > 65535) throw new ArgumentOutOfRangeException(nameof(width));
        if (!(fps > 0)) throw new ArgumentOutOfRangeException(nameof(fps));
        _s = s; _owns = owns; Path = path; Width = width; Height = height; FramesPerSecond = fps;
        _s.Write("GIF89a"u8);
        // Logical screen descriptor (GIF89a specification section 18): width and height (little-endian), a packed
        // byte (bit 7 global colour table present, bits 6-4 colour resolution - 1, bit 3 sorted, bits 2-0 table
        // size), the background colour index and the pixel aspect ratio (0 = unspecified).
        U16(width); U16(height);
        _s.WriteByte(0x70);   // no global colour table, 8-bit colour resolution
        _s.WriteByte(0); _s.WriteByte(0);
        if (loop)
        {
            // NETSCAPE2.0 application extension: loop forever.
            _s.WriteByte(0x21); _s.WriteByte(0xFF); _s.WriteByte(11);
            _s.Write("NETSCAPE2.0"u8);
            // One 3-byte sub-block: sub-block id 1, then the loop count (0 = forever), then the block terminator.
            _s.WriteByte(3); _s.WriteByte(1); U16(0); _s.WriteByte(0);
        }
    }

    public static GifWriter Create(string path, int width, int height, double fps, bool loop = true)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        try { return new GifWriter(fs, true, path, width, height, fps, loop); }
        catch { fs.Dispose(); throw; }
    }

    public static GifWriter Create(Stream stream, int width, int height, double fps, bool loop = true) => new(stream, false, "", width, height, fps, loop);

    public int Width { get; }
    public int Height { get; }
    public double FramesPerSecond { get; }
    public int FrameCount { get; private set; }
    public string Path { get; }

    private void U16(int v) { _s.WriteByte((byte)v); _s.WriteByte((byte)(v >> 8)); }

    public void WriteFrame(byte[] rgba)
    {
        if (_finished) throw new InvalidOperationException("The GIF is finished.");
        FrameWriters.CheckFrame(rgba, Width, Height);
        var (palette, indices) = Quantize(rgba, Width, Height);
        // Delay: centiseconds, rounded so the total stays on the real clock.
        double step = Math.Max(2, 100.0 / FramesPerSecond);
        int delay = (int)Math.Round(_clock + step) - (int)Math.Round(_clock);
        _clock += step;
        // Graphic control extension: no disposal (frames are full size), no transparency.
        _s.WriteByte(0x21); _s.WriteByte(0xF9); _s.WriteByte(4);
        // Packed byte 0x04 = disposal method 1 ("leave the frame in place"), no user input, no transparent colour;
        // then the delay, the (unused) transparent colour index and the block terminator.
        _s.WriteByte(0x04); U16(delay); _s.WriteByte(0); _s.WriteByte(0);
        // Image descriptor with a 256-entry local colour table.
        _s.WriteByte(0x2C); U16(0); U16(0); U16(Width); U16(Height);
        // Packed byte: bit 7 local colour table present, bits 2-0 = 7, meaning a table of 2^(7 + 1) = 256 RGB
        // entries.
        _s.WriteByte(0x87);
        _s.Write(palette);
        Lzw(_s, indices, 8);
        FrameCount++;
    }

    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        _s.WriteByte(0x3B);
        _s.Flush();
        if (_owns) _s.Dispose();
    }

    public void Dispose() => Finish();

    // ------------------------------------------------------------------------------------------------ palette

    // 4x4 Bayer ordered-dither matrix: thresholds 0-15 arranged so that neighbouring cells differ as much as
    // possible.
    private static readonly int[] Bayer4 = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

    /// <summary>Median-cut palette (768 bytes RGB) and per-pixel indices of an RGBA image (alpha ignored).</summary>
    public static (byte[] Palette, byte[] Indices) Quantize(byte[] rgba, int width, int height)
    {
        int n = width * height;
        // At most 256 distinct colours (flat shading, previews of drawings): an exact palette.
        var exact = new Dictionary<int, byte>();
        for (int i = 0; i < n && exact.Count <= 256; i++)
        {
            int c = (rgba[4 * i] << 16) | (rgba[4 * i + 1] << 8) | rgba[4 * i + 2];
            if (!exact.ContainsKey(c) && exact.Count < 257) exact[c] = (byte)Math.Min(255, exact.Count);
        }
        if (exact.Count <= 256)
        {
            var p = new byte[768];
            foreach (var (c, k) in exact) { p[3 * k] = (byte)(c >> 16); p[3 * k + 1] = (byte)(c >> 8); p[3 * k + 2] = (byte)c; }
            var ix = new byte[n];
            for (int i = 0; i < n; i++) ix[i] = exact[(rgba[4 * i] << 16) | (rgba[4 * i + 1] << 8) | rgba[4 * i + 2]];
            return (p, ix);
        }
        var hist = new int[32768];
        for (int i = 0; i < n; i++) hist[Bin(rgba[4 * i], rgba[4 * i + 1], rgba[4 * i + 2])]++;
        var colors = new List<int>();
        for (int b = 0; b < hist.Length; b++) if (hist[b] > 0) colors.Add(b);
        var pal = new byte[768];
        var lookup = new byte[32768];
        int count;
        if (colors.Count <= 256)
        {
            count = colors.Count;
            for (int k = 0; k < colors.Count; k++)
            {
                var (r, g, b) = Unbin(colors[k]);
                pal[3 * k] = r; pal[3 * k + 1] = g; pal[3 * k + 2] = b;
            }
        }
        else
        {
            // Median cut: repeatedly split the box with the largest (pixel-weighted) extent at its weighted median.
            var boxes = new List<(int Start, int End)> { (0, colors.Count) };
            var arr = colors.ToArray();
            while (boxes.Count < 256)
            {
                int best = -1; long bestScore = 0; int bestAxis = 0;
                for (int k = 0; k < boxes.Count; k++)
                {
                    var (s0, e0) = boxes[k];
                    if (e0 - s0 < 2) continue;
                    var (axis, range, weight) = Extent(arr, s0, e0, hist);
                    // Split priority: the squared (weighted) channel extent times the square root of the box's pixel
                    // count, so large colour spreads are split first but heavily used regions still get extra
                    // entries.
                    long score = (long)range * range * (long)Math.Sqrt(weight);
                    if (score > bestScore) { bestScore = score; best = k; bestAxis = axis; }
                }
                if (best < 0) break;
                var (s, e) = boxes[best];
                int sh = 10 - 5 * bestAxis;
                Array.Sort(arr, s, e - s, Comparer<int>.Create((a, b) => ((a >> sh) & 31).CompareTo((b >> sh) & 31)));
                long total = 0; for (int i = s; i < e; i++) total += hist[arr[i]];
                long acc = 0; int mid = s + 1;
                for (int i = s; i < e - 1; i++) { acc += hist[arr[i]]; if (acc * 2 >= total) { mid = i + 1; break; } mid = i + 2; }
                mid = Math.Clamp(mid, s + 1, e - 1);
                boxes[best] = (s, mid);
                boxes.Add((mid, e));
            }
            count = boxes.Count;
            for (int k = 0; k < boxes.Count; k++)
            {
                var (s, e) = boxes[k];
                double r = 0, g = 0, b = 0, w = 0;
                for (int i = s; i < e; i++)
                {
                    var (cr, cg, cb) = Unbin(arr[i]); double h = hist[arr[i]];
                    r += cr * h; g += cg * h; b += cb * h; w += h;
                }
                pal[3 * k] = (byte)Math.Round(r / w); pal[3 * k + 1] = (byte)Math.Round(g / w); pal[3 * k + 2] = (byte)Math.Round(b / w);
            }
        }
        // Nearest palette entry for every 15-bit colour that can occur once dithered (computed lazily).
        var known = new bool[32768];
        int Nearest(int bin)
        {
            if (known[bin]) return lookup[bin];
            var (r, g, b) = Unbin(bin);
            int best = 0, bestD = int.MaxValue;
            for (int k = 0; k < count; k++)
            {
                int dr = pal[3 * k] - r, dg = pal[3 * k + 1] - g, db = pal[3 * k + 2] - b;
                // Squared distance with the same 3:4:2 channel weights as the box extents.
                int d = 3 * dr * dr + 4 * dg * dg + 2 * db * db;
                if (d < bestD) { bestD = d; best = k; }
            }
            known[bin] = true; lookup[bin] = (byte)best;
            return best;
        }
        var idx = new byte[n];
        bool dither = colors.Count > 256;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                int r = rgba[4 * i], g = rgba[4 * i + 1], b = rgba[4 * i + 2];
                if (dither)
                {
                    int d = Bayer4[(y & 3) * 4 + (x & 3)] - 8; // −8 … 7, about ±1 histogram step
                    r = Math.Clamp(r + d, 0, 255); g = Math.Clamp(g + d, 0, 255); b = Math.Clamp(b + d, 0, 255);
                }
                idx[i] = (byte)Nearest(Bin((byte)r, (byte)g, (byte)b));
            }
        return (pal, idx);
    }

    // 15-bit colour: the top 5 bits of each channel, red in bits 14-10. Unbin expands back to 8 bits by repeating the
    // top bits in the low ones, so 31 maps to 255.
    private static int Bin(byte r, byte g, byte b) => ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
    private static (byte R, byte G, byte B) Unbin(int bin)
    {
        int r = (bin >> 10) & 31, g = (bin >> 5) & 31, b = bin & 31;
        return ((byte)((r << 3) | (r >> 2)), (byte)((g << 3) | (g >> 2)), (byte)((b << 3) | (b >> 2)));
    }

    private static (int Axis, int Range, long Weight) Extent(int[] arr, int s, int e, int[] hist)
    {
        Span<int> lo = stackalloc int[3] { 31, 31, 31 };
        Span<int> hi = stackalloc int[3] { 0, 0, 0 };
        long w = 0;
        for (int i = s; i < e; i++)
        {
            int c = arr[i]; w += hist[c];
            for (int a = 0; a < 3; a++) { int v = (c >> (10 - 5 * a)) & 31; lo[a] = Math.Min(lo[a], v); hi[a] = Math.Max(hi[a], v); }
        }
        // Green differences count most to the eye, blue least.
        int r0 = (hi[0] - lo[0]) * 3, r1 = (hi[1] - lo[1]) * 4, r2 = (hi[2] - lo[2]) * 2;
        return r1 >= r0 && r1 >= r2 ? (1, r1, w) : r0 >= r2 ? (0, r0, w) : (2, r2, w);
    }

    // ------------------------------------------------------------------------------------------------ LZW

    /// <summary>Writes a GIF image data block: the LZW minimum code size, then variable-width codes (up to 12 bits) packed LSB first into ≤ 255-byte sub-blocks, and the terminator.</summary>
    public static void Lzw(Stream s, byte[] indices, int minCodeSize)
    {
        // GIF's LZW variant (GIF89a appendix F): codes start minCodeSize + 1 bits wide and grow to at most 12; code
        // 2^minCodeSize clears the table and the next one marks the end of the data. The dictionary maps (prefix
        // code, next index) to a code; when all 4096 codes are taken the encoder emits a clear code and starts over.
        s.WriteByte((byte)minCodeSize);
        int clear = 1 << minCodeSize, eoi = clear + 1;
        int codeSize = minCodeSize + 1, next = eoi + 1;
        var dict = new Dictionary<int, int>(4096);
        var block = new byte[255];
        int blockLen = 0;
        uint acc = 0; int bits = 0;
        void Emit(int code, int size)
        {
            acc |= (uint)code << bits;
            bits += size;
            while (bits >= 8)
            {
                block[blockLen++] = (byte)acc;
                acc >>= 8; bits -= 8;
                if (blockLen == 255) { s.WriteByte(255); s.Write(block, 0, 255); blockLen = 0; }
            }
        }
        Emit(clear, codeSize);
        if (indices.Length > 0)
        {
            int prefix = indices[0];
            for (int i = 1; i < indices.Length; i++)
            {
                int k = indices[i];
                int key = (prefix << 8) | k;
                if (dict.TryGetValue(key, out var code)) { prefix = code; continue; }
                Emit(prefix, codeSize);
                if (next < 4096)
                {
                    dict[key] = next++;
                    // Widen once the code just added (next - 1) needs another bit. The decoder adds each entry one
                    // code later than the encoder, and this is exactly the code at which it widens too.
                    if (next > (1 << codeSize) && codeSize < 12) codeSize++;
                }
                else
                {
                    Emit(clear, codeSize);
                    dict.Clear();
                    codeSize = minCodeSize + 1; next = eoi + 1;
                }
                prefix = k;
            }
            Emit(prefix, codeSize);
            // The decoder adds one more entry on reading that last code: it may then read EOI one bit wider.
            if (next == (1 << codeSize) && codeSize < 12) codeSize++;
        }
        Emit(eoi, codeSize);
        if (bits > 0) { block[blockLen++] = (byte)acc; acc = 0; bits = 0; if (blockLen == 255) { s.WriteByte(255); s.Write(block, 0, 255); blockLen = 0; } }
        if (blockLen > 0) { s.WriteByte((byte)blockLen); s.Write(block, 0, blockLen); }
        s.WriteByte(0);
    }
}
