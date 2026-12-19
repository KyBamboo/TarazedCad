namespace TarazedCad.Imaging;

/// <summary>
/// KTX 2.0 texture decoder for the textures glTF files carry under KHR_texture_basisu, plus plain 8-bit formats.
/// <list type="bullet">
/// <item>Basis Universal ETC1S (BasisLZ supercompression) and UASTC LDR 4×4 (none or Zstandard), decoded to RGBA8 bit
/// for bit like Basis Universal's own transcoder does for <c>cTFRGBA32</c>.</item>
/// <item>Uncompressed <c>R8</c>, <c>R8G8</c>, <c>R8G8B8</c>, <c>B8G8R8</c>, <c>R8G8B8A8</c> and <c>B8G8R8A8</c> in UNORM
/// and SRGB, with no supercompression, Zstandard or ZLIB. Missing channels are filled the way Vulkan/OpenGL sampling
/// does: green and blue 0, alpha 255 (so R8 → (R, 0, 0, 255) and R8G8 → (R, G, 0, 255)).</item>
/// </list>
/// Only the base mip level of the first layer and face is decoded. Rows are returned top first, honouring the
/// <c>KTXorientation</c> key ("ru"/"lu"/"ld" flip the stored rows/columns). Values are returned as stored: sRGB data stays
/// sRGB-encoded. Malformed files throw <see cref="InvalidDataException"/>; valid files using features outside the list
/// above (UASTC HDR, ASTC, BC/ETC2 block formats, 16/32-bit formats, 3D textures, unknown supercompression) throw
/// <see cref="NotSupportedException"/>.
/// </summary>
public static class Ktx2Codec
{
    /// <summary>True when the bytes start with the KTX 2.0 file identifier.</summary>
    public static bool IsKtx2(ReadOnlySpan<byte> data) => Ktx2Container.HasIdentifier(data);

    /// <summary>
    /// Base mip level (first layer/face) as RGBA8, row 0 = top (honours KTXorientation), values as stored (no
    /// colour-space conversion; sRGB data stays sRGB-encoded).
    /// </summary>
    public static (byte[] Rgba, int Width, int Height) Decode(byte[] data)
    {
        var (rgba, w, h, _) = DecodeWithInfo(data);
        return (rgba, w, h);
    }

    /// <summary>As <see cref="Decode"/>; <c>Srgb</c> is true when the DFD transfer function is sRGB.</summary>
    public static (byte[] Rgba, int Width, int Height, bool Srgb) DecodeWithInfo(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var ktx = new Ktx2Container(data);
        int w = ktx.Width, h = ktx.Height;
        if ((long)w * h * 4 > Array.MaxLength) throw new NotSupportedException($"A {w}x{h} KTX2 texture is too large to decode to RGBA8.");
        if (ktx.TransferFunction != 1 && ktx.TransferFunction != 2 && ktx.ColorModel is Ktx2ColorModel.Etc1s or Ktx2ColorModel.UastcLdr4x4)
            throw new InvalidDataException($"Basis Universal KTX2 file has DFD transfer function {ktx.TransferFunction} (must be linear or sRGB).");

        byte[] rgba;
        switch (ktx.ColorModel)
        {
            // The two Basis Universal modes: ETC1S is the small, lower-quality one (a subset of ETC1 4x4 blocks whose
            // colours and pixel patterns come from codebooks shared by the whole file, stored with BasisLZ); UASTC is
            // the high-quality one (a self-contained 16-byte block per 4x4 pixels, optionally Zstandard-compressed).
            case Ktx2ColorModel.Etc1s:
                if (ktx.Scheme != Ktx2Container.SchemeBasisLz) throw new InvalidDataException("ETC1S KTX2 data must use BasisLZ supercompression.");
                if (ktx.VkFormat != 0) throw new InvalidDataException("ETC1S KTX2 data must have vkFormat VK_FORMAT_UNDEFINED.");
                rgba = Etc1sDecoder.DecodeBaseImage(ktx);
                break;
            case Ktx2ColorModel.UastcLdr4x4:
            {
                if (ktx.Scheme is not (Ktx2Container.SchemeNone or Ktx2Container.SchemeZstd))
                    throw new InvalidDataException("UASTC KTX2 data must use no supercompression or Zstandard.");
                if (ktx.VkFormat != 0) throw new InvalidDataException("UASTC KTX2 data must have vkFormat VK_FORMAT_UNDEFINED.");
                long blocks = (long)((w + 3) >> 2) * ((h + 3) >> 2);
                var level = ktx.LevelData(0, blocks * UastcDecoder.BlockSize);
                rgba = new byte[w * h * 4];
                UastcDecoder.DecodeImage(level, w, h, rgba);
                break;
            }
            case Ktx2ColorModel.UastcHdr4x4:
                throw new NotSupportedException("UASTC HDR KTX2 textures are not supported.");
            case Ktx2ColorModel.Astc:
                throw new NotSupportedException("ASTC KTX2 textures are not supported.");
            default:
                if (ktx.Scheme == Ktx2Container.SchemeBasisLz) throw new InvalidDataException("BasisLZ supercompression requires the ETC1S colour model.");
                rgba = DecodeUncompressed(ktx);
                break;
        }

        ApplyOrientation(ktx.GetString("KTXorientation"), rgba, w, h);
        return (rgba, w, h, ktx.IsSrgb);
    }

    // ------------------------------------------------------------------------------------------------ plain formats

    private static byte[] DecodeUncompressed(Ktx2Container ktx)
    {
        // Channels per texel and whether the first and third are swapped (BGR orders).
        // The numbers are VkFormat enum values from the Vulkan specification.
        (int channels, bool bgr) = ktx.VkFormat switch
        {
            9 or 15 => (1, false),          // R8_UNORM, R8_SRGB
            16 or 22 => (2, false),         // R8G8_UNORM, R8G8_SRGB
            23 or 29 => (3, false),         // R8G8B8_UNORM, R8G8B8_SRGB
            30 or 36 => (3, true),          // B8G8R8_UNORM, B8G8R8_SRGB
            37 or 43 => (4, false),         // R8G8B8A8_UNORM, R8G8B8A8_SRGB
            44 or 50 => (4, true),          // B8G8R8A8_UNORM, B8G8R8A8_SRGB
            0 => throw new NotSupportedException("KTX2 file with VK_FORMAT_UNDEFINED and an unsupported colour model."),
            _ => throw new NotSupportedException($"KTX2 vkFormat {ktx.VkFormat} is not supported."),
        };
        if (ktx.TypeSize != 1) throw new InvalidDataException($"KTX2 typeSize {ktx.TypeSize} does not match an 8-bit format.");
        int n = ktx.Width * ktx.Height;          // ≤ Array.MaxLength / 4, checked by the caller
        var src = ktx.LevelData(0, (long)n * channels);
        var dst = new byte[n * 4];
        switch (channels)
        {
            case 1:
                for (int i = 0; i < n; i++) { dst[i * 4] = src[i]; dst[i * 4 + 3] = 255; }
                break;
            case 2:
                for (int i = 0; i < n; i++) { dst[i * 4] = src[i * 2]; dst[i * 4 + 1] = src[i * 2 + 1]; dst[i * 4 + 3] = 255; }
                break;
            case 3:
                for (int i = 0; i < n; i++)
                {
                    int s = i * 3, d = i * 4;
                    dst[d] = src[s]; dst[d + 1] = src[s + 1]; dst[d + 2] = src[s + 2]; dst[d + 3] = 255;
                }
                break;
            default:
                src[..(n * 4)].CopyTo(dst);
                break;
        }
        if (bgr)
            for (int i = 0; i < n; i++) (dst[i * 4], dst[i * 4 + 2]) = (dst[i * 4 + 2], dst[i * 4]);
        return dst;
    }

    // ------------------------------------------------------------------------------------------------ orientation

    /// <summary>Flips the image so that row 0 is the top and column 0 the left, per a KTXorientation value.</summary>
    private static void ApplyOrientation(string? orientation, byte[] rgba, int w, int h)
    {
        if (string.IsNullOrEmpty(orientation)) return;
        // KTXorientation: the first letter says which way x increases ('r' right, 'l' left), the second which way
        // rows run ('d' down = first row at the top, 'u' up = first row at the bottom).
        bool flipX = orientation[0] == 'l';
        bool flipY = orientation.Length > 1 && orientation[1] == 'u';
        var px = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(rgba.AsSpan());
        if (flipX)
            for (int y = 0; y < h; y++) px.Slice(y * w, w).Reverse();
        if (flipY)
        {
            var tmp = new uint[w];
            for (int y = 0; y < h / 2; y++)
            {
                var a = px.Slice(y * w, w);
                var b = px.Slice((h - 1 - y) * w, w);
                a.CopyTo(tmp);
                b.CopyTo(a);
                tmp.CopyTo(b);
            }
        }
    }
}
