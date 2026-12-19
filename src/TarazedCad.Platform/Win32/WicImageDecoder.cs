using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using TarazedCad.Imaging;

namespace TarazedCad.Platform.Win32;

/// <summary>Kind of an ISO base media file image (HEIF family), from the brands of its leading 'ftyp' box.</summary>
public enum HeifKind
{
    /// <summary>No 'ftyp' box, or brands of something else (MP4 video, CR3 raw, ...).</summary>
    None,
    /// <summary>AVIF: AV1-coded images (brands avif, avis, MA1A, MA1B, ...).</summary>
    Avif,
    /// <summary>HEIC: HEVC-coded images (brands heic, heix, heim, heis, hevc, hevx, ...).</summary>
    Heic,
    /// <summary>HEIF whose brands name no codec (only mif1, msf1, mif2 or miaf).</summary>
    Heif,
}

/// <summary>Recognises HEIF-family images (AVIF, HEIC) by their 'ftyp' brands. Pure; works on every platform.</summary>
public static class HeifBrands
{
    /// <summary>The kind of HEIF image <paramref name="data"/> starts with: a codec brand (major first, then the compatible
    /// brands) decides; a file with only generic HEIF brands is <see cref="HeifKind.Heif"/>.</summary>
    public static HeifKind Detect(ReadOnlySpan<byte> data)
    {
        // ISO base media file format (ISO/IEC 14496-12) box: 4-byte big-endian size, 4-byte type. The 'ftyp' box
        // holds the major brand, a 4-byte minor version, then compatible brands to the end of the box. Size 1 means a
        // 64-bit size follows the type.
        if (data.Length < 16 || !data.Slice(4, 4).SequenceEqual("ftyp"u8)) return HeifKind.None;
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(data);
        int header = 8;
        if (size == 1)
        {
            if (data.Length < 24) return HeifKind.None;
            size = BinaryPrimitives.ReadUInt64BigEndian(data[8..]);
            header = 16;
        }
        else if (size == 0) size = (ulong)data.Length; // box extends to the end of the file
        if (size < (ulong)header + 8) return HeifKind.None; // major_brand + minor_version at least
        int end = (int)Math.Min(size, (ulong)data.Length);
        var kind = Classify(data.Slice(header, 4));
        if (kind is HeifKind.Avif or HeifKind.Heic) return kind;
        bool heif = kind == HeifKind.Heif;
        // Compatible brands, 4 bytes each, after the major brand and minor version.
        for (int i = header + 8; i + 4 <= end; i += 4)
        {
            var k = Classify(data.Slice(i, 4));
            if (k is HeifKind.Avif or HeifKind.Heic) return k;
            heif |= k == HeifKind.Heif;
        }
        return heif ? HeifKind.Heif : HeifKind.None;
    }

    private static HeifKind Classify(ReadOnlySpan<byte> brand)
    {
        // A brand is a four-character code read as a big-endian number ('avif' = 0x61766966).
        uint b = BinaryPrimitives.ReadUInt32BigEndian(brand);
        return b switch
        {
            0x61766966 /* avif */ or 0x61766973 /* avis */ or 0x6176696F /* avio */ or 0x4D413141 /* MA1A */ or 0x4D413142 /* MA1B */ => HeifKind.Avif,
            0x68656963 /* heic */ or 0x68656978 /* heix */ or 0x6865696D /* heim */ or 0x68656973 /* heis */
                or 0x68657663 /* hevc */ or 0x68657678 /* hevx */ or 0x6865766D /* hevm */ or 0x68657673 /* hevs */ => HeifKind.Heic,
            0x6D696631 /* mif1 */ or 0x6D736631 /* msf1 */ or 0x6D696632 /* mif2 */ or 0x6D696166 /* miaf */ => HeifKind.Heif,
            _ => HeifKind.None,
        };
    }
}

/// <summary>
/// Decodes images with the Windows Imaging Component: AVIF (with the AV1 Video Extension from the Microsoft Store), HEIC
/// (HEIF Image Extensions + HEVC Video Extensions) and whatever other codecs are installed (BMP, GIF, TIFF, JPEG XR, ...).
/// <see cref="Register"/> adds it to <see cref="ImageTexture"/>, after the built-in codecs.
/// </summary>
/// <remarks>
/// COM is called through the vtables with unmanaged function pointers (no runtime COM marshalling, so it works trimmed,
/// ReadyToRun and NativeAOT). Every call initialises COM on its thread (multithreaded apartment, or the thread's existing
/// STA), creates its own factory and releases every object before returning, so decodes can run on any thread.
/// Failures are <see cref="NotSupportedException"/> (no codec for the format) or <see cref="InvalidDataException"/>.
/// </remarks>
[SupportedOSPlatform("windows")]
public static unsafe class WicImageDecoder
{
    private static int _registered;

    /// <summary>Registers the decoder with <see cref="ImageTexture"/> (once; later calls do nothing).</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 0) ImageTexture.RegisterDecoder(CanDecode, Decode);
    }

    /// <summary>True when the Windows Imaging Component can be created on this machine.</summary>
    public static bool IsAvailable
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var com = ComScope.Enter();
                void* factory = null;
                int hr = CreateFactory(&factory);
                Release(factory);
                return hr >= 0;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
    }

    /// <summary>
    /// True for HEIF-family data (AVIF, HEIC: <see cref="Decode"/> then reports a missing codec clearly) and for data some
    /// installed WIC decoder recognises. Never throws.
    /// </summary>
    public static bool CanDecode(ReadOnlySpan<byte> data)
    {
        if (!OperatingSystem.IsWindows() || data.IsEmpty) return false;
        if (HeifBrands.Detect(data) != HeifKind.None) return true;
        try
        {
            using var com = ComScope.Enter();
            void* factory = null, stream = null, decoder = null;
            try
            {
                if (CreateFactory(&factory) < 0) return false;
                fixed (byte* p = data) stream = SHCreateMemStream(p, (uint)data.Length);
                return stream != null && CreateDecoderFromStream(factory, stream, &decoder) >= 0;
            }
            finally { Release(decoder); Release(stream); Release(factory); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>Decodes the first frame to 8-bit RGBA (straight alpha, row 0 = top).</summary>
    /// <exception cref="NotSupportedException">No installed codec handles the data (e.g. AVIF without the AV1 Video Extension).</exception>
    /// <exception cref="InvalidDataException">The data is corrupt.</exception>
    public static (byte[] Rgba, int Width, int Height) Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The Windows Imaging Component is only available on Windows.");
        if (data.Length == 0) throw new InvalidDataException("The image is empty.");
        var kind = HeifBrands.Detect(data);
        try
        {
            using var com = ComScope.Enter();
            void* factory = null, stream = null, decoder = null, frame = null, converter = null;
            try
            {
                int hr = CreateFactory(&factory);
                if (hr < 0) throw new NotSupportedException($"The Windows Imaging Component is not available (HRESULT 0x{hr:X8}).");
                // The memory stream owns a copy of the data, so no WIC object can outlive a pinned managed buffer.
                fixed (byte* p = data) stream = SHCreateMemStream(p, (uint)data.Length);
                if (stream == null) throw new InvalidDataException("Out of memory creating the image stream.");
                Check(CreateDecoderFromStream(factory, stream, &decoder), factory, kind, "CreateDecoderFromStream");
                // COM calls go through the vtable: the object's first field points to a table of method pointers in
                // interface declaration order, where IUnknown's QueryInterface, AddRef and Release take slots 0-2.
                // Every method returns an HRESULT, negative on failure.
                Check(((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Vtbl(decoder)[13 /* IWICBitmapDecoder::GetFrame */])(decoder, 0, &frame), factory, kind, "GetFrame");
                uint w, h;
                Check(((delegate* unmanaged[Stdcall]<void*, uint*, uint*, int>)Vtbl(frame)[3 /* IWICBitmapSource::GetSize */])(frame, &w, &h), factory, kind, "GetSize");
                if (w == 0 || h == 0) throw new InvalidDataException($"{FormatName(kind)} image has no pixels ({w} × {h}).");
                long size = (long)w * h * 4;
                if (size > Array.MaxLength) throw new NotSupportedException($"{FormatName(kind)} image is too large to decode ({w} × {h}).");

                // Straight-alpha RGBA directly (a native WIC format since Windows 8); BGRA plus a channel swap otherwise.
                bool bgra = false;
                hr = CreateConverter(factory, frame, PixelFormat32bppRGBA, &converter);
                if (hr < 0)
                {
                    bgra = true;
                    hr = CreateConverter(factory, frame, PixelFormat32bppBGRA, &converter);
                }
                Check(hr, factory, kind, "IWICFormatConverter::Initialize");

                var rgba = GC.AllocateUninitializedArray<byte>((int)size);
                // Stride w · 4 bytes per row; a null rectangle copies the whole image.
                fixed (byte* px = rgba)
                    Check(((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, byte*, int>)Vtbl(converter)[7 /* IWICBitmapSource::CopyPixels */])(
                        converter, null /* whole image */, w * 4, (uint)size, px), factory, kind, "CopyPixels");
                // BGRA to RGBA: swap the blue and red bytes of each pixel.
                if (bgra)
                    for (int i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
                return (rgba, (int)w, (int)h);
            }
            finally
            {
                Release(converter); Release(frame); Release(decoder); Release(stream); Release(factory);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new NotSupportedException("The Windows Imaging Component is not available: " + e.Message, e);
        }
    }

    /// <summary>
    /// True when Windows can decode images of <paramref name="kind"/>: WIC has a HEIF decoder (HEIF Image Extensions) and,
    /// for AVIF and HEIC, Media Foundation has the video decoder it uses (<see cref="IsVideoDecoderInstalled"/>).
    /// </summary>
    public static bool IsCodecInstalled(HeifKind kind)
    {
        if (!OperatingSystem.IsWindows() || kind == HeifKind.None) return false;
        try
        {
            using var com = ComScope.Enter();
            void* factory = null;
            try { return CreateFactory(&factory) >= 0 && CodecInstalled(factory, kind); }
            finally { Release(factory); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private static bool CodecInstalled(void* factory, HeifKind kind)
    {
        Guid heif = GUID_ContainerFormatHeif;
        void* decoder = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, Guid*, Guid*, void**, int>)Vtbl(factory)[7 /* IWICImagingFactory::CreateDecoder */])(
            factory, &heif, null, &decoder);
        Release(decoder);
        return hr >= 0 && (kind == HeifKind.Heif || IsVideoDecoderInstalled(kind));
    }

    /// <summary>
    /// True when Media Foundation lists a video decoder for the codec of <paramref name="kind"/> (AV1 for AVIF, HEVC for
    /// HEIC), which the HEIF Image Extensions use; false for the other kinds. The Store extensions register such decoders,
    /// as do GPU drivers with hardware decoding.
    /// </summary>
    public static bool IsVideoDecoderInstalled(HeifKind kind)
    {
        if (!OperatingSystem.IsWindows()) return false;
        Guid subtype;
        if (kind == HeifKind.Avif) subtype = MFVideoFormat_AV1;
        else if (kind == HeifKind.Heic) subtype = MFVideoFormat_HEVC;
        else return false;
        int started = -1;
        using var com = ComScope.Enter();
        try
        {
            started = MFStartup(MF_VERSION, MFSTARTUP_LITE);
            var input = new MFT_REGISTER_TYPE_INFO { guidMajorType = MFMediaType_Video, guidSubtype = subtype };
            void** activates = null;
            uint count = 0;
            // Count every registered decoder for the subtype: software (sync and async) and hardware ones, with the
            // system's preferred order and blocked decoders filtered out.
            int hr = MFTEnumEx(MFT_CATEGORY_VIDEO_DECODER, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
                &input, null, &activates, &count);
            if (activates != null)
            {
                for (uint i = 0; i < count; i++) Release(activates[i]);
                Marshal.FreeCoTaskMem((IntPtr)activates);
            }
            return hr >= 0 && count > 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; } // e.g. N editions without Media Foundation
        finally { if (started >= 0) MFShutdown(); }
    }

    private static void Check(int hr, void* factory, HeifKind kind, string step)
    {
        if (hr < 0) throw Failure(hr, factory, kind, step);
    }

    /// <summary>NotSupportedException when the codec is missing, InvalidDataException when the data is corrupt.</summary>
    private static Exception Failure(int hr, void* factory, HeifKind kind, string step)
    {
        var code = $"{step} failed with HRESULT 0x{hr:X8}";
        bool loadFailed = (uint)hr is WINCODEC_ERR_COMPONENTINITIALIZEFAILURE or REGDB_E_CLASSNOTREG or MF_E_TOPO_CODEC_NOT_FOUND or HRESULT_ERROR_MOD_NOT_FOUND;
        bool noDecoder = (uint)hr is WINCODEC_ERR_COMPONENTNOTFOUND or WINCODEC_ERR_UNKNOWNIMAGEFORMAT;
        // HEIF data: WIC also answers "no decoder" when the HEIF decoder rejects corrupt data, and the HEIF decoder can be
        // installed without the video decoder it needs (no documented error code for that), so ask what is installed.
        bool missing = kind == HeifKind.None ? noDecoder || loadFailed : loadFailed || !CodecInstalled(factory, kind);
        return missing
            ? new NotSupportedException($"{MissingCodecMessage(kind)} ({code}).")
            : new InvalidDataException($"{FormatName(kind)} data could not be decoded by Windows ({code}).");
    }

    private static string MissingCodecMessage(HeifKind kind) => kind switch
    {
        HeifKind.Avif => "AVIF needs the AV1 Video Extension (and the HEIF Image Extensions) from the Microsoft Store",
        HeifKind.Heic => "HEIC needs the HEIF Image Extensions and the HEVC Video Extensions from the Microsoft Store",
        HeifKind.Heif => "HEIF needs the HEIF Image Extensions from the Microsoft Store, plus the video extension of its codec",
        _ => "Windows has no decoder for this image format",
    };

    private static string FormatName(HeifKind kind) => kind switch
    {
        HeifKind.Avif => "AVIF", HeifKind.Heic => "HEIC", HeifKind.Heif => "HEIF", _ => "Image",
    };

    // ---- COM plumbing

    /// <summary>Joins the multithreaded apartment for the call; a thread that already is an STA (RPC_E_CHANGED_MODE) is used
    /// as it is. Only a successful initialisation (S_OK or S_FALSE) is balanced with CoUninitialize.</summary>
    private readonly ref struct ComScope
    {
        private readonly bool _initialized;
        private ComScope(bool initialized) => _initialized = initialized;
        // COINIT_DISABLE_OLE1DDE turns off the obsolete OLE 1 DDE support, as Microsoft recommends for new code.
        public static ComScope Enter() => new(CoInitializeEx(null, COINIT_MULTITHREADED | COINIT_DISABLE_OLE1DDE) >= 0);
        public void Dispose() { if (_initialized) CoUninitialize(); }
    }

    private static int CreateFactory(void** factory)
    {
        Guid iid = IID_IWICImagingFactory, clsid = CLSID_WICImagingFactory2;
        // CLSCTX_INPROC_SERVER: the factory is a DLL loaded into this process, not a separate server.
        int hr = CoCreateInstance(&clsid, null, CLSCTX_INPROC_SERVER, &iid, factory);
        if (hr >= 0) return hr;
        clsid = CLSID_WICImagingFactory1; // pre-Windows 8 factory, same interface
        return CoCreateInstance(&clsid, null, CLSCTX_INPROC_SERVER, &iid, factory);
    }

    // CreateDecoderFromStream(stream, no preferred vendor, metadata parsed only when asked for, out decoder).
    private static int CreateDecoderFromStream(void* factory, void* stream, void** decoder) =>
        ((delegate* unmanaged[Stdcall]<void*, void*, Guid*, int, void**, int>)Vtbl(factory)[4 /* IWICImagingFactory::CreateDecoderFromStream */])(
            factory, stream, null, WICDecodeMetadataCacheOnDemand, decoder);

    /// <summary>A format converter from <paramref name="source"/> to <paramref name="format"/>; null and the error when that
    /// conversion is not available.</summary>
    private static int CreateConverter(void* factory, void* source, Guid format, void** converter)
    {
        void* c = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, void**, int>)Vtbl(factory)[10 /* IWICImagingFactory::CreateFormatConverter */])(factory, &c);
        // Initialize(source, target format, no dithering, no palette, alpha threshold 0, custom palette type).
        if (hr >= 0)
            hr = ((delegate* unmanaged[Stdcall]<void*, void*, Guid*, int, void*, double, int, int>)Vtbl(c)[8 /* IWICFormatConverter::Initialize */])(
                c, source, &format, WICBitmapDitherTypeNone, null, 0.0, WICBitmapPaletteTypeCustom);
        if (hr < 0) { Release(c); c = null; }
        *converter = c;
        return hr;
    }

    /// <summary>The vtable of a COM object: its methods in declaration order, IUnknown's three first.</summary>
    private static void** Vtbl(void* obj) => *(void***)obj;

    private static uint Release(void* unknown) =>
        unknown == null ? 0 : ((delegate* unmanaged[Stdcall]<void*, uint>)Vtbl(unknown)[2 /* IUnknown::Release */])(unknown);

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_REGISTER_TYPE_INFO { public Guid guidMajorType, guidSubtype; }

    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int CoInitializeEx(void* reserved, uint coInit);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern void CoUninitialize();
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int CoCreateInstance(Guid* clsid, void* outer, uint context, Guid* iid, void** ppv);
    [DllImport("shlwapi.dll", ExactSpelling = true)] private static extern void* SHCreateMemStream(byte* init, uint size);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFTEnumEx(Guid category, uint flags, MFT_REGISTER_TYPE_INFO* input, MFT_REGISTER_TYPE_INFO* output, void*** activates, uint* count);

    // Flag values and HRESULT error codes from the Windows SDK headers (wincodec.h, mferror.h, winerror.h).
    private const uint COINIT_MULTITHREADED = 0x0, COINIT_DISABLE_OLE1DDE = 0x4, CLSCTX_INPROC_SERVER = 0x1;
    private const int WICDecodeMetadataCacheOnDemand = 0, WICBitmapDitherTypeNone = 0, WICBitmapPaletteTypeCustom = 0;
    // MF_VERSION = (MF_SDK_VERSION << 16) | MF_API_VERSION; MFSTARTUP_LITE starts Media Foundation without its
    // network (sockets) support.
    private const uint MF_VERSION = 0x00020070, MFSTARTUP_LITE = 0x1;
    private const uint MFT_ENUM_FLAG_SYNCMFT = 0x1, MFT_ENUM_FLAG_ASYNCMFT = 0x2, MFT_ENUM_FLAG_HARDWARE = 0x4, MFT_ENUM_FLAG_SORTANDFILTER = 0x40;
    private const uint WINCODEC_ERR_COMPONENTNOTFOUND = 0x88982F50, WINCODEC_ERR_COMPONENTINITIALIZEFAILURE = 0x88982F8B,
        WINCODEC_ERR_UNKNOWNIMAGEFORMAT = 0x88982F07, REGDB_E_CLASSNOTREG = 0x80040154, MF_E_TOPO_CODEC_NOT_FOUND = 0xC00D5212,
        HRESULT_ERROR_MOD_NOT_FOUND = 0x8007007E;

    private static readonly Guid CLSID_WICImagingFactory1 = new(0xcacaf262, 0x9370, 0x4615, 0xa1, 0x3b, 0x9f, 0x55, 0x39, 0xda, 0x4c, 0x0a);
    private static readonly Guid CLSID_WICImagingFactory2 = new(0x317d06e8, 0x5f24, 0x433d, 0xbd, 0xf7, 0x79, 0xce, 0x68, 0xd8, 0xab, 0xc2);
    private static readonly Guid IID_IWICImagingFactory = new(0xec5ec8a9, 0xc395, 0x4314, 0x9c, 0x77, 0x54, 0xd7, 0xa9, 0x35, 0xff, 0x70);
    private static readonly Guid GUID_ContainerFormatHeif = new(0xe1e62521, 0x6787, 0x405b, 0xa3, 0x39, 0x50, 0x07, 0x15, 0xb5, 0x76, 0x3f);
    private static readonly Guid PixelFormat32bppRGBA = new(0xf5c7ad2d, 0x6a8d, 0x43dd, 0xa7, 0xa8, 0xa2, 0x99, 0x35, 0x26, 0x1a, 0xe9);
    private static readonly Guid PixelFormat32bppBGRA = new(0x6fddc324, 0x4e03, 0x4bfe, 0xb1, 0x85, 0x3d, 0x77, 0x76, 0x8d, 0xc9, 0x0f);
    private static readonly Guid MFT_CATEGORY_VIDEO_DECODER = new(0xd6c02d4b, 0x6833, 0x45b4, 0x97, 0x1a, 0x05, 0xa4, 0xb0, 0x4b, 0xab, 0x91);
    // Media Foundation media type GUIDs are a four-character code followed by the fixed base
    // -0000-0010-8000-00AA00389B71 ('vids' for video, 'AV01', 'HEVC').
    private static readonly Guid MFMediaType_Video = new(0x73646976, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    private static readonly Guid MFVideoFormat_AV1 = new(0x31305641 /* 'AV01' */, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
    private static readonly Guid MFVideoFormat_HEVC = new(0x43564548 /* 'HEVC' */, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);
}
