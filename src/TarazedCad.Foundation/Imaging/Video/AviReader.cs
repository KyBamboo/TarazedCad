using System.Buffers.Binary;
using System.Text;

namespace TarazedCad.Imaging.Video;

/// <summary>
/// Minimal AVI parser: the RIFF/LIST structure, the main and first video stream headers, the AVI 1.0 <c>idx1</c> index
/// and the OpenDML <c>indx</c>/<c>ix##</c> indexes, and the positions of the video frames. Enough to check and read
/// back what <see cref="AviMjpegWriter"/> writes (and other single-video-stream MJPEG AVIs).
/// </summary>
public sealed class AviInfo
{
    public sealed record Riff(string Type, long Offset, uint Size);
    public sealed record Idx1Entry(string ChunkId, uint Flags, uint Offset, uint Size);
    public sealed record SuperIndexEntry(ulong Offset, uint Size, uint Duration);
    public sealed record StdIndex(string ChunkId, ulong BaseOffset, List<(uint Offset, uint Size)> Entries);

    public List<Riff> Riffs { get; } = new();
    public uint MicroSecPerFrame { get; private set; }
    public uint MaxBytesPerSec { get; private set; }
    public uint Flags { get; private set; }
    /// <summary>avih dwTotalFrames (frames of the first RIFF in OpenDML files).</summary>
    public uint TotalFramesMain { get; private set; }
    public uint Streams { get; private set; }
    public uint SuggestedBufferSize { get; private set; }
    public uint Width { get; private set; }
    public uint Height { get; private set; }
    public string StreamType { get; private set; } = "";
    public string Handler { get; private set; } = "";
    public uint Scale { get; private set; }
    public uint Rate { get; private set; }
    /// <summary>strh dwLength: frames of the stream.</summary>
    public uint Length { get; private set; }
    public string Compression { get; private set; } = "";
    public int BitmapWidth { get; private set; }
    public int BitmapHeight { get; private set; }
    public int BitCount { get; private set; }
    /// <summary>dmlh dwTotalFrames (OpenDML), or null without an odml list.</summary>
    public uint? TotalFramesOdml { get; private set; }
    /// <summary>Absolute offset of the 'movi' four-cc of the first RIFF (base of idx1 offsets).</summary>
    public long FirstMoviFourcc { get; private set; } = -1;
    public List<Idx1Entry> Idx1 { get; } = new();
    public List<SuperIndexEntry> SuperIndex { get; } = new();
    public List<StdIndex> StdIndexes { get; } = new();
    /// <summary>Video frame chunks ('00dc'/'00db') in file order: absolute offset of the data and its size.</summary>
    public List<(long Offset, int Size)> Frames { get; } = new();
    /// <summary>Software that wrote the file (INFO/ISFT), if present.</summary>
    public string? Software { get; private set; }

    public double FramesPerSecond => Scale == 0 ? 0 : Rate / (double)Scale;

    public static AviInfo Read(string path)
    {
        using var fs = File.OpenRead(path);
        return Read(fs);
    }

    // The file is one or more top-level RIFF chunks: the first of type "AVI ", any further ones "AVIX" (OpenDML
    // segments past the 1 GiB mark). Each chunk is four-cc + 32-bit little-endian size + data, padded to an even
    // length.
    public static AviInfo Read(Stream s)
    {
        var info = new AviInfo();
        long len = s.Length;
        s.Position = 0;
        while (s.Position + 12 <= len)
        {
            long at = s.Position;
            var (id, size) = Header(s);
            if (id != "RIFF") throw new InvalidDataException($"Expected RIFF at {at}, found '{id}'.");
            if (at + 8 + size > len) throw new InvalidDataException($"RIFF at {at} claims {size} bytes but the file ends at {len}.");
            var type = FourCc(s);
            if (info.Riffs.Count == 0 && type != "AVI ") throw new InvalidDataException($"Not an AVI file (RIFF type '{type}').");
            if (info.Riffs.Count > 0 && type != "AVIX") throw new InvalidDataException($"Unexpected RIFF type '{type}'.");
            info.Riffs.Add(new Riff(type, at, size));
            info.ReadList(s, at + 12, at + 8 + size, type);
            s.Position = at + 8 + size + (size & 1);
        }
        if (info.Riffs.Count == 0) throw new InvalidDataException("Empty file.");
        return info;
    }

    /// <summary>The bytes of frame <paramref name="index"/> (a JPEG for MJPEG files).</summary>
    public byte[] ReadFrame(Stream s, int index)
    {
        var (off, size) = Frames[index];
        var buf = new byte[size];
        s.Position = off;
        s.ReadExactly(buf);
        return buf;
    }

    private static (string Id, uint Size) Header(Stream s)
    {
        Span<byte> b = stackalloc byte[8];
        s.ReadExactly(b);
        return (Encoding.ASCII.GetString(b[..4]), BinaryPrimitives.ReadUInt32LittleEndian(b[4..]));
    }

    private static string FourCc(Stream s)
    {
        Span<byte> b = stackalloc byte[4];
        s.ReadExactly(b);
        return Encoding.ASCII.GetString(b);
    }

    private static byte[] Data(Stream s, uint size)
    {
        var d = new byte[size];
        s.ReadExactly(d);
        return d;
    }

    private void ReadList(Stream s, long start, long end, string listType)
    {
        s.Position = start;
        while (s.Position + 8 <= end)
        {
            long at = s.Position;
            var (id, size) = Header(s);
            long dataEnd = at + 8 + size;
            if (dataEnd > end) throw new InvalidDataException($"Chunk '{id}' at {at} ({size} bytes) runs past its parent (ends {end}).");
            if (id == "LIST")
            {
                var type = FourCc(s);
                if (type == "movi" && FirstMoviFourcc < 0) FirstMoviFourcc = at + 8;
                ReadList(s, at + 12, dataEnd, type);
            }
            else Chunk(s, id, size, at, listType);
            s.Position = dataEnd + (size & 1);
        }
    }

    private void Chunk(Stream s, string id, uint size, long at, string list)
    {
        switch (id)
        {
            // Field offsets follow the Windows structures: MainAVIHeader, AVIStreamHeader and BITMAPINFOHEADER.
            case "avih" when size >= 40:
                {
                    var d = Data(s, size);
                    MicroSecPerFrame = U32(d, 0); MaxBytesPerSec = U32(d, 4); Flags = U32(d, 12); TotalFramesMain = U32(d, 16);
                    Streams = U32(d, 24); SuggestedBufferSize = U32(d, 28); Width = U32(d, 32); Height = U32(d, 36);
                    break;
                }
            case "strh" when size >= 48 && StreamType.Length == 0:
                {
                    var d = Data(s, size);
                    StreamType = Encoding.ASCII.GetString(d, 0, 4); Handler = Encoding.ASCII.GetString(d, 4, 4);
                    Scale = U32(d, 20); Rate = U32(d, 24); Length = U32(d, 32);
                    break;
                }
            case "strf" when size >= 40 && Compression.Length == 0:
                {
                    var d = Data(s, size);
                    BitmapWidth = (int)U32(d, 4); BitmapHeight = (int)U32(d, 8);
                    BitCount = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(14));
                    Compression = Encoding.ASCII.GetString(d, 16, 4);
                    break;
                }
            case "dmlh" when size >= 4:
                TotalFramesOdml = U32(Data(s, size), 0);
                break;
            case "ISFT":
                Software = Encoding.ASCII.GetString(Data(s, size)).TrimEnd('\0');
                break;
            case "indx" when size >= 24:
                {
                    var d = Data(s, size);
                    int longs = BinaryPrimitives.ReadUInt16LittleEndian(d);
                    // bIndexType: 0 = AVI_INDEX_OF_INDEXES (a super index, listing ix## chunks),
                    // 1 = AVI_INDEX_OF_CHUNKS.
                    int type = d[3];
                    uint n = U32(d, 4);
                    if (type != 0 || longs != 4) break; // only super indexes live in strl
                    if (24 + 16L * n > size) throw new InvalidDataException("indx entry count exceeds the chunk.");
                    for (int i = 0; i < n; i++)
                        SuperIndex.Add(new SuperIndexEntry(BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(24 + 16 * i)), U32(d, 32 + 16 * i), U32(d, 36 + 16 * i)));
                    break;
                }
            case "idx1":
                {
                    var d = Data(s, size);
                    for (int i = 0; i + 16 <= d.Length; i += 16)
                        Idx1.Add(new Idx1Entry(Encoding.ASCII.GetString(d, i, 4), U32(d, i + 4), U32(d, i + 8), U32(d, i + 12)));
                    break;
                }
            default:
                if (id.StartsWith("ix", StringComparison.Ordinal) && size >= 24)
                {
                    var d = Data(s, size);
                    uint n = U32(d, 4);
                    if (d[3] != 1 || 24 + 8L * n > size) throw new InvalidDataException($"Bad standard index '{id}' at {at}.");
                    var entries = new List<(uint, uint)>();
                    for (int i = 0; i < n; i++) entries.Add((U32(d, 24 + 8 * i), U32(d, 28 + 8 * i)));
                    StdIndexes.Add(new StdIndex(Encoding.ASCII.GetString(d, 8, 4), BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(12)), entries));
                }
                // Stream 00 video: "dc" = compressed frame, "db" = uncompressed DIB.
                else if (list == "movi" && (id == "00dc" || id == "00db"))
                    Frames.Add((at + 8, (int)size));
                break;
        }
    }

    private static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o));
}
