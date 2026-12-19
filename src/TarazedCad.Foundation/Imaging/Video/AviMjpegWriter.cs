using System.Buffers.Binary;
using System.Text;

namespace TarazedCad.Imaging.Video;

/// <summary>
/// Motion-JPEG video in an AVI container, written frame by frame as the frames are rendered.
/// <para>
/// Why MJPEG in AVI: every frame is a self-contained baseline JPEG, so the format needs no patent-encumbered codec
/// (H.264/HEVC in MP4 need licensed encoders, which TarazedCad does not ship — it has no third-party dependencies or
/// external executables) and no inter-frame state: every frame is a key frame, so the file is trivially seekable and
/// frame-accurate in editors, and a cancelled render still leaves a valid file. VLC, Windows Media Player / Films &amp;
/// TV, QuickTime-era players, ffmpeg and video editors (DaVinci Resolve, Premiere, Shotcut, Clipchamp) read it. The cost is
/// size: roughly 5–10× an H.264 file of the same quality. For an MP4 to post or e-mail, import the AVI into any editor and
/// export H.264/MP4, or run <c>ffmpeg -i spin.avi -c:v libx264 -pix_fmt yuv420p -crf 18 spin.mp4</c>.
/// </para>
/// <para>
/// Layout (RIFF AVI 1.0 plus the OpenDML 1.02 extensions, as ffmpeg and VirtualDub write it):
/// <c>RIFF 'AVI ' { LIST 'hdrl' { avih, LIST 'strl' { strh, strf (BITMAPINFOHEADER 'MJPG'), indx }, LIST 'odml' { dmlh } },
/// LIST 'INFO' { ISFT }, LIST 'movi' { '00dc' frames…, ix00 }, idx1 }</c>, followed by <c>RIFF 'AVIX' { LIST 'movi' { … ix00 } }</c>
/// segments once a RIFF reaches 1 GiB. AVI 1.0 readers see the frames of the first segment through <c>idx1</c>; OpenDML
/// readers see all of them through the <c>indx</c> super index and the per-segment <c>ix00</c> standard indexes.
/// </para>
/// </summary>
public sealed class AviMjpegWriter : IFrameWriter
{
    /// <summary>Most RIFF segments stop near 1 GiB (the limit older AVI readers handle).</summary>
    public const long DefaultMaxRiffSize = 1L << 30;
    /// <summary>Slots reserved in the super index (each covers one RIFF segment).</summary>
    private const int SuperIndexSlots = 256;
    // avih flags AVIF_HASINDEX, AVIF_ISINTERLEAVED and AVIF_TRUSTCKTYPE (the set ffmpeg writes), and the idx1 entry
    // flag AVIIF_KEYFRAME.
    private const uint AvifHasIndex = 0x10, AvifIsInterleaved = 0x100, AvifTrustCkType = 0x800;
    private const uint AviifKeyframe = 0x10;

    private readonly Stream _s;
    private readonly bool _ownsStream;
    private readonly int _quality;
    private readonly JpegSubsampling _subsampling;
    private readonly uint _rate, _scale;
    private readonly long _maxRiff;
    private bool _finished;

    // Offsets of header fields patched at the end.
    private long _avihPos, _strhPos, _indxPos, _dmlhPos;
    // Current RIFF segment.
    private long _riffStart, _moviListStart, _moviFourcc;
    private readonly List<(long Offset, int Size)> _segmentFrames = new(); // offset of the chunk header relative to 'movi'
    private readonly List<(long Offset, int Size)> _firstSegmentFrames = new();
    private readonly List<(long Offset, int Size, int Frames)> _superIndex = new();
    private int _framesInFirstRiff = -1;
    private int _maxChunk;

    private AviMjpegWriter(Stream s, bool owns, string path, int width, int height, double fps, int quality, JpegSubsampling subsampling, long maxRiffSize)
    {
        if (!s.CanSeek || !s.CanWrite) throw new ArgumentException("AVI output needs a writable, seekable stream.", nameof(s));
        if (width < 1 || height < 1 || width > 65535 || height > 65535) throw new ArgumentOutOfRangeException(nameof(width), "Frame size must be 1–65535 pixels.");
        _s = s; _ownsStream = owns; Path = path;
        Width = width; Height = height; FramesPerSecond = fps;
        (_rate, _scale) = FrameWriters.Rational(fps);
        _quality = Math.Clamp(quality, 1, 100);
        _subsampling = subsampling;
        _maxRiff = Math.Max(64 * 1024, maxRiffSize);
        WriteHeaders();
        BeginMovi(first: true);
    }

    /// <summary>Creates (or overwrites) an AVI file; missing directories are created.</summary>
    public static AviMjpegWriter Create(string path, int width, int height, double fps, int quality = 90, JpegSubsampling subsampling = JpegSubsampling.Yuv420)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        try { return new AviMjpegWriter(fs, true, path, width, height, fps, quality, subsampling, DefaultMaxRiffSize); }
        catch { fs.Dispose(); throw; }
    }

    /// <summary>Writes to a caller-owned seekable stream; <paramref name="maxRiffSize"/> exists for testing the OpenDML segments.</summary>
    public static AviMjpegWriter Create(Stream stream, int width, int height, double fps, int quality = 90, JpegSubsampling subsampling = JpegSubsampling.Yuv420, long maxRiffSize = DefaultMaxRiffSize)
        => new(stream, false, "", width, height, fps, quality, subsampling, maxRiffSize);

    public int Width { get; }
    public int Height { get; }
    public double FramesPerSecond { get; }
    public int FrameCount { get; private set; }
    public string Path { get; }
    /// <summary>Number of RIFF segments written (1 = plain AVI 1.0 size).</summary>
    public int RiffCount { get; private set; }

    /// <summary>Encodes 8-bit RGBA (row 0 = top) as a JPEG and appends it.</summary>
    public void WriteFrame(byte[] rgba)
    {
        FrameWriters.CheckFrame(rgba, Width, Height);
        WriteJpegFrame(JpegEncoder.Encode(rgba, Width, Height, _quality, _subsampling));
    }

    /// <summary>Appends an already encoded JPEG of this video's size.</summary>
    public void WriteJpegFrame(byte[] jpeg)
    {
        if (_finished) throw new InvalidOperationException("The AVI file is finished.");
        ArgumentNullException.ThrowIfNull(jpeg);
        long chunk = 8 + jpeg.Length + (jpeg.Length & 1);
        // Leave room for this segment's ix00 (and the idx1 of the first) before the RIFF limit.
        // ix00 takes a 32-byte header plus 8 bytes per frame; idx1 (first segment only) an 8-byte header plus 16 per
        // frame.
        long indexReserve = 32 + 8L * (_segmentFrames.Count + 1) + (RiffCount == 1 ? 8 + 16L * (_segmentFrames.Count + 1) : 0);
        if (_segmentFrames.Count > 0 && _s.Position - _riffStart + chunk + indexReserve > _maxRiff)
        {
            EndMovi();
            BeginMovi(first: false);
        }
        long pos = _s.Position;
        // Chunk id "00dc" = stream 00, compressed video. Offsets are kept relative to the 'movi' four-cc, as idx1
        // wants.
        WriteFourCc("00dc"); WriteU32((uint)jpeg.Length);
        _s.Write(jpeg);
        if ((jpeg.Length & 1) != 0) _s.WriteByte(0);
        _segmentFrames.Add((pos - _moviFourcc, jpeg.Length));
        _maxChunk = Math.Max(_maxChunk, jpeg.Length);
        FrameCount++;
    }

    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        EndMovi();
        PatchHeaders();
        _s.Flush();
        if (_ownsStream) _s.Dispose();
    }

    public void Dispose() => Finish();

    // ------------------------------------------------------------------------------------------------ writing

    private void WriteFourCc(string f) => _s.Write(Encoding.ASCII.GetBytes(f));
    private void WriteU32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); _s.Write(b); }
    private void WriteI32(int v) => WriteU32(unchecked((uint)v));
    private void WriteU16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); _s.Write(b); }
    private void WriteU64(ulong v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(b, v); _s.Write(b); }
    private void Zeros(int n) { Span<byte> z = stackalloc byte[256]; while (n > 0) { int k = Math.Min(n, z.Length); _s.Write(z[..k]); n -= k; } }

    private void PatchU32(long at, uint v)
    {
        long keep = _s.Position;
        _s.Position = at; WriteU32(v);
        _s.Position = keep;
    }

    // RIFF chunk: four-cc, 32-bit little-endian size of the data that follows (not counting these 8 bytes), the data,
    // and a pad byte when the size is odd. A LIST is a chunk whose data starts with a list-type four-cc.
    /// <summary>Starts a chunk or list; returns the position of its size field.</summary>
    private long Begin(string fourcc, string? listType = null)
    {
        WriteFourCc(fourcc);
        long sizePos = _s.Position;
        WriteU32(0);
        if (listType != null) WriteFourCc(listType);
        return sizePos;
    }

    private void End(long sizePos)
    {
        long size = _s.Position - sizePos - 4;
        PatchU32(sizePos, (uint)size);
        if ((size & 1) != 0) _s.WriteByte(0);
    }

    private void WriteHeaders()
    {
        _riffStart = _s.Position;
        long riff = Begin("RIFF", "AVI ");
        long hdrl = Begin("LIST", "hdrl");

        // MainAVIHeader (56 bytes); frame counts, buffer sizes and data rate are patched at the end.
        long avih = Begin("avih");
        _avihPos = _s.Position;
        WriteU32((uint)Math.Round(1e6 * _scale / _rate));   // dwMicroSecPerFrame
        WriteU32(0);                                         // dwMaxBytesPerSec
        WriteU32(0);                                         // dwPaddingGranularity
        WriteU32(AvifHasIndex | AvifIsInterleaved | AvifTrustCkType);
        WriteU32(0);                                         // dwTotalFrames (first RIFF)
        WriteU32(0);                                         // dwInitialFrames
        WriteU32(1);                                         // dwStreams
        WriteU32(0);                                         // dwSuggestedBufferSize
        WriteU32((uint)Width); WriteU32((uint)Height);
        Zeros(16);                                           // dwReserved[4]
        End(avih);

        long strl = Begin("LIST", "strl");
        // AVIStreamHeader (56 bytes).
        long strh = Begin("strh");
        _strhPos = _s.Position;
        WriteFourCc("vids"); WriteFourCc("MJPG");
        WriteU32(0);                                         // dwFlags
        WriteU16(0); WriteU16(0);                            // wPriority, wLanguage
        WriteU32(0);                                         // dwInitialFrames
        WriteU32(_scale); WriteU32(_rate);                   // dwScale, dwRate: rate/scale = frames per second
        WriteU32(0);                                         // dwStart
        WriteU32(0);                                         // dwLength (all frames)
        WriteU32(0);                                         // dwSuggestedBufferSize
        WriteU32(0xFFFFFFFF);                                // dwQuality (default)
        WriteU32(0);                                         // dwSampleSize (0 = variable-size frames)
        WriteU16(0); WriteU16(0); WriteU16((ushort)Width); WriteU16((ushort)Height); // rcFrame
        End(strh);
        // BITMAPINFOHEADER (40 bytes).
        long strf = Begin("strf");
        WriteU32(40); WriteI32(Width); WriteI32(Height);
        WriteU16(1); WriteU16(24);                           // biPlanes, biBitCount
        WriteFourCc("MJPG");                                 // biCompression
        WriteU32((uint)Math.Min(uint.MaxValue, (long)Width * Height * 3)); // biSizeImage
        WriteU32(0); WriteU32(0); WriteU32(0); WriteU32(0);
        End(strf);
        // OpenDML super index (AVISUPERINDEX) with reserved slots, filled at the end.
        long indx = Begin("indx");
        _indxPos = _s.Position;
        WriteU16(4); _s.WriteByte(0); _s.WriteByte(0);       // wLongsPerEntry, bIndexSubType, bIndexType = AVI_INDEX_OF_INDEXES
        WriteU32(0);                                         // nEntriesInUse
        WriteFourCc("00dc");
        Zeros(12);                                           // dwReserved[3]
        Zeros(16 * SuperIndexSlots);
        End(indx);
        End(strl);

        // OpenDML extended header: total frames of the whole file.
        long odml = Begin("LIST", "odml");
        long dmlh = Begin("dmlh");
        _dmlhPos = _s.Position;
        WriteU32(0);
        // dmlh is 248 bytes: dwTotalFrames, then reserved space (the size ffmpeg writes).
        Zeros(244);
        End(dmlh);
        End(odml);
        End(hdrl);

        long info = Begin("LIST", "INFO");
        long isft = Begin("ISFT");
        _s.Write("TarazedCad\0"u8);
        End(isft);
        End(info);
        _riffSizePos = riff;
        RiffCount = 1;
    }

    private long _riffSizePos;

    private void BeginMovi(bool first)
    {
        if (!first)
        {
            _riffStart = _s.Position;
            _riffSizePos = Begin("RIFF", "AVIX");
            RiffCount++;
        }
        _moviListStart = Begin("LIST", "movi");
        _moviFourcc = _moviListStart + 4;
        _segmentFrames.Clear();
    }

    private void EndMovi()
    {
        // Standard index (AVISTDINDEX) of this segment's frames, inside its movi list.
        if (_segmentFrames.Count > 0)
        {
            long ix = _s.Position;
            int cb = 24 + 8 * _segmentFrames.Count;
            WriteFourCc("ix00"); WriteU32((uint)cb);
            WriteU16(2); _s.WriteByte(0); _s.WriteByte(1);   // wLongsPerEntry, bIndexSubType, bIndexType = AVI_INDEX_OF_CHUNKS
            WriteU32((uint)_segmentFrames.Count);
            WriteFourCc("00dc");
            // Each entry: offset of the frame data from qwBaseOffset, then its size; bit 31 of the size set would
            // mean "not a key frame".
            WriteU64((ulong)_moviFourcc);                   // qwBaseOffset
            WriteU32(0);
            foreach (var (off, size) in _segmentFrames)
            {
                WriteU32((uint)(off + 8));                   // to the chunk data
                WriteU32((uint)size & 0x7FFFFFFF);           // bit 31 clear: key frame
            }
            _superIndex.Add((ix, 8 + cb, _segmentFrames.Count));
        }
        End(_moviListStart);
        if (RiffCount == 1)
        {
            // AVI 1.0 index of the first segment (offsets relative to the 'movi' four-cc).
            _framesInFirstRiff = _segmentFrames.Count;
            _firstSegmentFrames.AddRange(_segmentFrames);
            long idx1 = Begin("idx1");
            foreach (var (off, size) in _firstSegmentFrames)
            {
                WriteFourCc("00dc"); WriteU32(AviifKeyframe); WriteU32((uint)off); WriteU32((uint)size);
            }
            End(idx1);
        }
        End(_riffSizePos);
    }

    private void PatchHeaders()
    {
        // Patched fields (byte offsets within the chunk data): avih +4 dwMaxBytesPerSec, +16 dwTotalFrames, +28
        // dwSuggestedBufferSize; strh +32 dwLength, +36 dwSuggestedBufferSize; indx +4 nEntriesInUse, entries from
        // +24 (qwOffset of each ix00 chunk, its dwSize and its dwDuration in frames).
        uint buffer = (uint)(_maxChunk + 8);
        uint bytesPerSec = (uint)Math.Min(uint.MaxValue, Math.Ceiling((double)buffer * _rate / _scale));
        PatchU32(_avihPos + 4, bytesPerSec);
        PatchU32(_avihPos + 16, (uint)Math.Max(0, _framesInFirstRiff));
        PatchU32(_avihPos + 28, buffer);
        PatchU32(_strhPos + 32, (uint)FrameCount);
        PatchU32(_strhPos + 36, buffer);
        PatchU32(_dmlhPos, (uint)FrameCount);
        if (_superIndex.Count > SuperIndexSlots) throw new InvalidOperationException("AVI super index is full (more than 256 RIFF segments).");
        long keep = _s.Position;
        _s.Position = _indxPos + 4;
        WriteU32((uint)_superIndex.Count);
        _s.Position = _indxPos + 24;
        foreach (var (off, size, frames) in _superIndex) { WriteU64((ulong)off); WriteU32((uint)size); WriteU32((uint)frames); }
        _s.Position = keep;
    }
}
