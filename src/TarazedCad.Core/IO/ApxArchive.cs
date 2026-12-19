using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TarazedCad.Core.Data;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;

namespace TarazedCad.Core.IO;

/// <summary>
/// The .apx design file: a zip archive containing
/// <list type="bullet">
/// <item>manifest.json — format version, app version, timestamps</item>
/// <item>document.json — the current design (timeline, parameters, components, appearances)</item>
/// <item>history/index.json + history/NNNNNN.json.gz — every recorded state (complete modification history), each a
/// gzip-compressed document JSON</item>
/// <item>journal.jsonl — operator log</item>
/// <item>attachments/&lt;id&gt; — embedded files (inserted STEP/STL/OBJ)</item>
/// <item>thumbnail.png — optional preview</item>
/// </list>
/// The manifest also carries a stamp of the save (<c>versionId</c>, new for every save, and <c>contentHash</c>, the
/// SHA-256 of the design's content), which <see cref="ReadStamp"/> reads without loading the design. Older builds
/// ignore the two keys; files from before them get their hash worked out from document.json on the spot.
/// Everything is plain JSON so designs can be diffed and inspected outside the app.
/// </summary>
public static class ApxArchive
{
    public const string Extension = ".apx";
    public const int ArchiveVersion = 1;

    public sealed class Contents
    {
        public required Document Document { get; init; }
        public required List<HistoryEntry> History { get; init; }
        public long HistoryHead { get; init; }
        public required List<JournalEntry> Journal { get; init; }
        public byte[]? Thumbnail { get; init; }
        public Dictionary<string, string> Manifest { get; init; } = new();
        /// <summary>
        /// Features nothing here knows the kind of (an add-on's, read where the add-on is not: the browser version has
        /// no add-ons), by name and kind. They are kept in <see cref="Document.Kept"/> and written back unchanged.
        /// </summary>
        public List<(string Name, string Kind)> LeftOut { get; init; } = new();
    }

    private sealed class HistoryIndex
    {
        public long Head { get; set; }
        public List<HistoryEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// What a design file says about the save that wrote it, read without loading the design: the save's own id
    /// (null in a file from before the stamps), the hash of the design's content, and when it was saved.
    /// </summary>
    public readonly record struct Stamp(string? VersionId, string ContentHash, DateTime? SavedUtc);

    /// <summary>
    /// The SHA-256 (hex) of a design's content: document.json as written, then each attachment by id. The same
    /// design saved twice has the same hash; the version id tells the saves apart.
    /// </summary>
    public static string ContentHash(byte[] documentJson, IEnumerable<KeyValuePair<string, byte[]>> attachments)
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        sha.AppendData(documentJson);
        foreach (var (id, bytes) in attachments.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes("\n" + id + "\n"));
            sha.AppendData(bytes);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>
    /// Reads the stamp of a design file: only its manifest (and, for a file from before the stamps, its document.json
    /// and attachments, to work the hash out). The design is not loaded. Throws as reading any file does.
    /// </summary>
    public static Stamp ReadStamp(string path)
    {
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var manifest = zip.GetEntry("manifest.json") is { } me ? JsonSerializer.Deserialize<Dictionary<string, string>>(ReadText(me)) ?? new() : new();
        if (manifest.TryGetValue("format", out var fmt) && fmt != "apexcad-design" && fmt != "tarazedcad-design") throw new InvalidDataException($"{Path.GetFileName(path)} is not a TarazedCad design.");
        DateTime? saved = manifest.TryGetValue("saved", out var st) && DateTime.TryParse(st, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when) ? when.ToUniversalTime() : null;
        manifest.TryGetValue("versionId", out var version);
        if (manifest.TryGetValue("contentHash", out var hash) && !string.IsNullOrEmpty(hash)) return new Stamp(version, hash, saved);
        var docEntry = zip.GetEntry("document.json") ?? throw new InvalidDataException("Design file has no document.json.");
        var attachments = zip.Entries.Where(e => e.FullName.StartsWith("attachments/", StringComparison.Ordinal) && e.Name.Length > 0)
            .Select(e => new KeyValuePair<string, byte[]>(e.Name, ReadBytes(e)));
        return new Stamp(version, ContentHash(ReadBytes(docEntry), attachments), saved);
    }

    public static void Write(string path, Document doc, HistoryStore history, Journal journal, byte[]? thumbnail)
    {
        // The content as it goes into the file, and its hash for the manifest.
        var docJson = new UTF8Encoding(false).GetBytes(PutBackKept(Json.Serialize(doc), doc.Kept));
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        // Written to a temporary file and moved over the target at the end, so a failed save never leaves a
        // half-written design in place of the old one.
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            WriteText(zip, "manifest.json", JsonSerializer.Serialize(new Dictionary<string, string>
            {
                // (The format's name is from when the program was called ApexCad. It is part of the file format and
                // stays, so that every build reads every .apx.)
                ["format"] = "apexcad-design",
                ["archiveVersion"] = ArchiveVersion.ToString(),
                ["documentVersion"] = Document.CurrentFormatVersion.ToString(),
                ["app"] = "TarazedCad " + typeof(ApxArchive).Assembly.GetName().Version,
                ["saved"] = DateTime.UtcNow.ToString("O"),
                ["name"] = doc.Name,
                ["versionId"] = Guid.NewGuid().ToString("N"),
                ["contentHash"] = ContentHash(docJson, doc.Attachments),
            }, new JsonSerializerOptions { WriteIndented = true }));
            WriteBytes(zip, "document.json", docJson);
            var index = new HistoryIndex { Head = history.HeadId, Entries = history.Entries.ToList() };
            WriteText(zip, "history/index.json", Json.Serialize(index));
            foreach (var e in history.Entries)
            {
                // Already gzip-compressed in memory: stored as is (zipping again would gain nothing).
                var entry = zip.CreateEntry($"history/{e.Id:D6}.json.gz", CompressionLevel.NoCompression);
                using var s = entry.Open();
                s.Write(e.Data);
            }
            var sb = new StringBuilder();
            foreach (var j in journal.Entries) sb.AppendLine(Json.Serialize(j, compact: true));
            WriteText(zip, "journal.jsonl", sb.ToString());
            foreach (var (id, bytes) in doc.Attachments)
            {
                var entry = zip.CreateEntry($"attachments/{id}", CompressionLevel.Optimal);
                using var s = entry.Open();
                s.Write(bytes);
            }
            if (thumbnail is { Length: > 0 })
            {
                var entry = zip.CreateEntry("thumbnail.png", CompressionLevel.NoCompression);
                using var s = entry.Open();
                s.Write(thumbnail);
            }
        }
        File.Move(tmp, path, overwrite: true);
    }

    // Takes out of the document's features list any whose kind is not registered here, keeping each one's JSON as it
    // is and the id of the feature before it, so saving puts it back unchanged in its place.
    private static string LeaveOutUnknown(string docText, List<KeptFeature> kept, IReadOnlyCollection<string>? unknown = null)
    {
        // (Retired kinds are known: the reader turns them into placeholders that say what became of them.)
        bool Known(string kind) => Features.FeatureRegistry.KnowsTag(kind) && (unknown == null || !unknown.Contains(kind));
        bool any = false;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(docText, "\"\\$type\"\\s*:\\s*\"([A-Za-z0-9_]+)\""))
            if (!Known(m.Groups[1].Value)) { any = true; break; }
        if (!any) return docText;
        if (System.Text.Json.Nodes.JsonNode.Parse(docText) is not System.Text.Json.Nodes.JsonObject root || root["Features"] is not System.Text.Json.Nodes.JsonArray features) return docText;
        string? before = null;
        var keep = new List<System.Text.Json.Nodes.JsonNode?>();
        foreach (var node in features)
        {
            var f = node as System.Text.Json.Nodes.JsonObject;
            var id = f?["Id"]?.GetValue<string>();
            if (f != null && f["$type"]?.GetValue<string>() is { } kind && !Known(kind))
            {
                var name = f["Name"]?.GetValue<string>() is { Length: > 0 } n ? n : kind;
                kept.Add(new KeptFeature(before, f.ToJsonString(), name, kind));
            }
            else keep.Add(node?.DeepClone());
            before = id ?? before;
        }
        if (kept.Count == 0) return docText;
        features.Clear();
        foreach (var node in keep) features.Add(node);
        return root.ToJsonString();
    }

    // Puts the kept features back into a document's JSON, each after the feature it came after (at the end of the list
    // when that one is gone, as the first when it was the first).
    private static string PutBackKept(string docJson, IReadOnlyList<KeptFeature> kept)
    {
        if (kept.Count == 0) return docJson;
        if (System.Text.Json.Nodes.JsonNode.Parse(docJson) is not System.Text.Json.Nodes.JsonObject root || root["Features"] is not System.Text.Json.Nodes.JsonArray features) return docJson;
        foreach (var k in kept)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(k.Json);
            int at = features.Count;
            if (k.After == null) at = 0;
            else
                for (int i = 0; i < features.Count; i++)
                    if (features[i] is System.Text.Json.Nodes.JsonObject o && o["Id"]?.GetValue<string>() == k.After) { at = i + 1; break; }
            features.Insert(at, node);
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static Contents Read(string path) => Read(path, null);

    /// <summary>
    /// Reads a design as a program that does not know these feature kinds would (the browser version, which has no
    /// add-ons): for tests of what such a program opens.
    /// </summary>
    public static Contents ReadWithout(string path, IReadOnlyCollection<string> unknownKinds) => Read(path, unknownKinds);

    private static Contents Read(string path, IReadOnlyCollection<string>? unknown)
    {
        using var fs = File.OpenRead(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var manifest = zip.GetEntry("manifest.json") is { } me ? JsonSerializer.Deserialize<Dictionary<string, string>>(ReadText(me)) ?? new() : new();
        if (manifest.TryGetValue("format", out var fmt) && fmt != "apexcad-design" && fmt != "tarazedcad-design") throw new InvalidDataException($"{Path.GetFileName(path)} is not a TarazedCad design.");
        var docEntry = zip.GetEntry("document.json") ?? throw new InvalidDataException("Design file has no document.json.");
        var docText = ReadText(docEntry);
        // A feature type nobody has registered: if an add-on that is switched off (and so was not loaded) brings it,
        // the add-on is loaded now. It stays off (its tools stay hidden), but the design cannot be read without it.
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(docText, "\"\\$type\"\\s*:\\s*\"([A-Za-z0-9_]+)\""))
            if (Features.FeatureRegistry.Find(m.Groups[1].Value) == null) Registry.FeatureSets.LoadFor(m.Groups[1].Value);
        // Still unknown (no such add-on here at all): those features are left out and the rest opens.
        var kept = new List<KeptFeature>();
        docText = LeaveOutUnknown(docText, kept, unknown);
        var doc = Json.Deserialize<Document>(docText);
        doc.Kept = kept;
        var leftOut = kept.Select(k => (k.Name, k.Kind)).ToList();
        if (kept.Count > 0 && doc.Marker >= doc.Features.Count) doc.Marker = -1;
        if (doc.FormatVersion > Document.CurrentFormatVersion)
            throw new InvalidDataException($"This design was saved by a newer TarazedCad (format {doc.FormatVersion}).");
        doc.Attachments = new Dictionary<string, byte[]>();
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("attachments/", StringComparison.Ordinal) && e.Name.Length > 0))
            doc.Attachments[e.Name] = ReadBytes(e);

        var history = new List<HistoryEntry>();
        long head = 0;
        if (zip.GetEntry("history/index.json") is { } hi)
        {
            var index = Json.Deserialize<HistoryIndex>(ReadText(hi));
            head = index.Head;
            foreach (var e in index.Entries)
            {
                var data = zip.GetEntry($"history/{e.Id:D6}.json.gz");
                if (data == null) continue;
                e.Data = ReadBytes(data);
                history.Add(e);
            }
        }
        var journal = new List<JournalEntry>();
        if (zip.GetEntry("journal.jsonl") is { } je)
            foreach (var line in ReadText(je).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                // One JSON object per line (JSON Lines); an unreadable line is skipped rather than failing the open.
                try { journal.Add(Json.Deserialize<JournalEntry>(line)); } catch (JsonException) { }
        var thumb = zip.GetEntry("thumbnail.png") is { } te ? ReadBytes(te) : null;
        return new Contents { Document = doc, History = history, HistoryHead = head, Journal = journal, Thumbnail = thumb, Manifest = manifest, LeftOut = leftOut };
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = new StreamWriter(e.Open(), new UTF8Encoding(false));
        s.Write(text);
    }

    private static void WriteBytes(ZipArchive zip, string name, byte[] bytes)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = e.Open();
        s.Write(bytes);
    }

    private static string ReadText(ZipArchiveEntry e)
    {
        using var r = new StreamReader(e.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static byte[] ReadBytes(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
