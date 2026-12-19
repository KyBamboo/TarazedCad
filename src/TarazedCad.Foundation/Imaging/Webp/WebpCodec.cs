// WebP container (RIFF, VP8X, ALPH, ANIM/ANMF) and alpha-plane decoding. Ported from libwebp (src/dec/webp_dec.c,
// src/dec/alpha_dec.c, src/dsp/filters.c, src/demux/demux.c): https://github.com/webmproject/libwebp
// Copyright (c) 2010, Google Inc. All rights reserved. BSD-3-Clause, see docs/notices/libwebp.txt.

using System.Buffers.Binary;

namespace TarazedCad.Imaging;

/// <summary>
/// WebP decoder (lossy VP8 key frames, lossless VP8L, ALPH alpha planes, extended VP8X files) for glTF textures
/// (EXT_texture_webp) and decal images. Output matches libwebp's RGBA decode (fancy upsampling, exact integer YUV→RGB).
/// Animated files decode to their first frame, placed on a transparent canvas. Metadata chunks (ICCP/EXIF/XMP) are ignored.
/// Malformed input throws <see cref="InvalidDataException"/>.
/// </summary>
public static class WebpCodec
{
    private const int MaxPixels = 1 << 28; // a 16384 × 16384 VP8L image
    private const uint MaxChunkPayload = ~0u - 8 - 1;
    private const uint AnimationFlag = 0x02;

    /// <summary>True when the bytes start with a RIFF header of type WEBP.</summary>
    public static bool IsWebp(ReadOnlySpan<byte> data) =>
        data.Length >= 12 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
        && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P';

    /// <summary>Decodes a WebP file to 8-bit RGBA: row 0 = top, straight (non-premultiplied) alpha.</summary>
    public static (byte[] Rgba, int Width, int Height) Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!IsWebp(data)) throw new InvalidDataException("Not a WebP file.");
        try
        {
            return DecodeFile(data);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            // Defence in depth: every read is bounds-checked by the decoders, this only guards against a missed case.
            throw new InvalidDataException("Corrupt WebP data.", e);
        }
    }

    private static InvalidDataException Bad(string msg) => new("Invalid WebP: " + msg);

    private readonly record struct Chunk(uint FourCC, int Offset, int Size);

    private static uint FourCC(string s) => (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));
    private static readonly uint TagVp8 = FourCC("VP8 "), TagVp8L = FourCC("VP8L"), TagVp8X = FourCC("VP8X"),
        TagAlph = FourCC("ALPH"), TagAnmf = FourCC("ANMF");

    /// <summary>Reads the chunk header at <paramref name="pos"/>; its payload must lie before <paramref name="end"/>.</summary>
    private static Chunk ReadChunk(byte[] data, int pos, int end)
    {
        if (end - pos < 8) throw Bad("truncated chunk header");
        uint fourcc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
        if (size > MaxChunkPayload || size > (uint)(end - pos - 8)) throw Bad("chunk size exceeds the file");
        return new Chunk(fourcc, pos + 8, (int)size);
    }

    private static int NextChunk(Chunk c) => c.Offset + c.Size + (c.Size & 1);

    private static (byte[] Rgba, int Width, int Height) DecodeFile(byte[] data)
    {
        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        if (riffSize < 4 + 8) throw Bad("RIFF size too small");
        if (riffSize > MaxChunkPayload) throw Bad("RIFF size too large");
        if (riffSize > (uint)(data.Length - 8)) throw Bad("truncated file");
        int end = 8 + (int)riffSize;

        // File layouts (WebP container specification): simple lossy = RIFF "WEBP" + one "VP8 " chunk; simple
        // lossless = one "VP8L" chunk; extended = a "VP8X" chunk first, then optional chunks (ICCP, ANIM, ALPH,
        // EXIF, XMP ...) and the image chunk, or ANMF frame chunks for an animation. Chunks are RIFF style: four-cc,
        // little-endian size, data padded to an even length.
        var first = ReadChunk(data, 12, end);
        if (first.FourCC == TagVp8 || first.FourCC == TagVp8L) return DecodeImage(data, null, first); // simple format
        if (first.FourCC != TagVp8X) throw Bad("unknown first chunk");
        if (first.Size != 10) throw Bad("bad VP8X chunk size");

        // VP8X payload: 32-bit flags (0x02 animation, 0x10 alpha, others for ICC/EXIF/XMP), then canvas width - 1 and
        // height - 1 as 24-bit little-endian numbers.
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(first.Offset));
        int canvasW = 1 + (data[first.Offset + 4] | (data[first.Offset + 5] << 8) | (data[first.Offset + 6] << 16));
        int canvasH = 1 + (data[first.Offset + 7] | (data[first.Offset + 8] << 8) | (data[first.Offset + 9] << 16));
        if ((long)canvasW * canvasH > MaxPixels) throw Bad("image too large");

        bool animated = (flags & AnimationFlag) != 0;
        Chunk? alpha = null;
        for (int pos = NextChunk(first); pos < end; )
        {
            var c = ReadChunk(data, pos, end);
            if (animated)
            {
                if (c.FourCC == TagAnmf) return DecodeFirstFrame(data, c, canvasW, canvasH);
            }
            else if (c.FourCC == TagVp8 || c.FourCC == TagVp8L)
            {
                var image = DecodeImage(data, alpha, c);
                if (image.Width != canvasW || image.Height != canvasH) throw Bad("image size differs from the VP8X canvas");
                return image;
            }
            else if (c.FourCC == TagAlph && alpha == null) alpha = c;
            pos = NextChunk(c);
        }
        throw Bad(animated ? "no animation frame" : "no image data");
    }

    /// <summary>ANMF: decodes the frame and copies it onto a fully transparent canvas (the first frame is a key frame).</summary>
    private static (byte[] Rgba, int Width, int Height) DecodeFirstFrame(byte[] data, Chunk anmf, int canvasW, int canvasH)
    {
        if (anmf.Size < 16 + 8) throw Bad("truncated ANMF chunk");
        int o = anmf.Offset, frameEnd = anmf.Offset + anmf.Size;
        // ANMF payload: frame X and Y offsets in units of 2 pixels, width - 1, height - 1 and duration (24 bits
        // each), a flags byte, then the frame's own ALPH/VP8/VP8L chunks from byte 16.
        int xOffset = 2 * (data[o] | (data[o + 1] << 8) | (data[o + 2] << 16));
        int yOffset = 2 * (data[o + 3] | (data[o + 4] << 8) | (data[o + 5] << 16));
        // Frame width/height (o + 6..11), duration and blend/dispose flags: the bitstream's size is authoritative.
        Chunk? alpha = null, image = null;
        for (int pos = o + 16; pos < frameEnd && image == null; )
        {
            var c = ReadChunk(data, pos, frameEnd);
            if (c.FourCC == TagAlph && alpha == null) alpha = c;
            else if (c.FourCC == TagVp8 || c.FourCC == TagVp8L)
            {
                if (c.FourCC == TagVp8L && alpha != null) throw Bad("VP8L frame with an ALPH chunk");
                image = c;
            }
            else break;
            pos = NextChunk(c);
        }
        if (image == null) throw Bad("animation frame has no image data");
        var (rgba, w, h) = DecodeImage(data, alpha, image.Value);
        if ((long)xOffset + w > canvasW || (long)yOffset + h > canvasH) throw Bad("animation frame exceeds the canvas");
        var canvas = new byte[canvasW * canvasH * 4];
        for (int y = 0; y < h; y++)
            Buffer.BlockCopy(rgba, y * w * 4, canvas, ((yOffset + y) * canvasW + xOffset) * 4, w * 4);
        return (canvas, canvasW, canvasH);
    }

    /// <summary>Decodes one VP8 (+ optional ALPH) or VP8L bitstream.</summary>
    private static (byte[] Rgba, int Width, int Height) DecodeImage(byte[] data, Chunk? alpha, Chunk image)
    {
        if (image.FourCC == TagVp8L)
        {
            var (w, h, _) = Vp8LDecoder.GetInfo(data, image.Offset, image.Size);
            if ((long)w * h > MaxPixels) throw Bad("image too large");
            var argb = Vp8LDecoder.Decode(data, image.Offset, image.Size, out w, out h);
            var rgba = new byte[argb.Length * 4];
            for (int i = 0, j = 0; i < argb.Length; i++, j += 4)
            {
                uint p = argb[i];
                // VP8L pixels are packed ARGB: alpha in bits 31-24, red 23-16, green 15-8, blue 7-0.
                rgba[j] = (byte)(p >> 16); rgba[j + 1] = (byte)(p >> 8); rgba[j + 2] = (byte)p; rgba[j + 3] = (byte)(p >> 24);
            }
            return (rgba, w, h);
        }
        else
        {
            Vp8Decoder.GetInfo(data, image.Offset, image.Size);
            var dec = Vp8Decoder.Decode(data, image.Offset, image.Size);
            var rgba = dec.ToRgba();
            if (alpha is { } a)
            {
                var plane = DecodeAlphaPlane(data, a.Offset, a.Size, dec.Width, dec.Height);
                for (int i = 0, j = 3; i < plane.Length; i++, j += 4) rgba[j] = plane[i];
            }
            return (rgba, dec.Width, dec.Height);
        }
    }

    /// <summary>ALPH chunk: header byte (compression, filter, pre-processing), raw or VP8L-coded values, then unfiltering.</summary>
    private static byte[] DecodeAlphaPlane(byte[] data, int offset, int size, int width, int height)
    {
        if (size <= 1) throw Bad("empty ALPH chunk");
        int header = data[offset];
        // ALPH header byte: bits 1-0 compression (0 raw, 1 VP8L-coded green channel), bits 3-2 prediction filter,
        // bits 5-4 pre-processing, bits 7-6 reserved.
        int method = header & 3, filter = (header >> 2) & 3, preProcessing = (header >> 4) & 3, reserved = (header >> 6) & 3;
        // Pre-processing (level quantization) only matters for optional dithering, which is off by default in libwebp.
        if (method > 1 || preProcessing > 1 || reserved != 0) throw Bad("bad ALPH header");
        byte[] plane;
        if (method == 0)
        {
            if (size - 1 < width * height) throw Bad("truncated ALPH data");
            plane = new byte[width * height];
            Buffer.BlockCopy(data, offset + 1, plane, 0, plane.Length);
        }
        else plane = Vp8LDecoder.DecodeAlpha(data, offset + 1, size - 1, width, height);
        if (filter != 0) Unfilter(plane, width, height, filter);
        return plane;
    }

    /// <summary>Inverse of the alpha prediction filters: 1 = horizontal, 2 = vertical, 3 = gradient (in place).</summary>
    private static void Unfilter(byte[] a, int width, int height, int filter)
    {
        // Row 0 always uses horizontal prediction, starting from 0.
        for (int x = 1; x < width; x++) a[x] += a[x - 1];
        for (int y = 1; y < height; y++)
        {
            int row = y * width, prev = row - width;
            switch (filter)
            {
                case 1:
                    a[row] += a[prev];
                    for (int x = 1; x < width; x++) a[row + x] += a[row + x - 1];
                    break;
                case 2:
                    for (int x = 0; x < width; x++) a[row + x] += a[prev + x];
                    break;
                default:
                    {
                        // Gradient: predict clamp(left + top - topLeft) to 0..255. At x = 0 left and top-left are
                        // both taken from the pixel above, so the prediction there is simply that pixel.
                        int left = a[prev], topLeft = a[prev];
                        for (int x = 0; x < width; x++)
                        {
                            int top = a[prev + x];
                            int g = left + top - topLeft;
                            int pred = (g & ~0xff) == 0 ? g : g < 0 ? 0 : 255;
                            left = (byte)(a[row + x] + pred);
                            a[row + x] = (byte)left;
                            topLeft = top;
                        }
                        break;
                    }
            }
        }
    }
}
