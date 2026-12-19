using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace TarazedCad.Step.Parsing;

/// <summary>Parsed Part 21 file: header entities plus the DATA section indexed by instance id.</summary>
internal sealed class StepFile
{
    // Instances are looked up by #id. Ids are usually dense (1..n), so an array indexed by id is used when the largest
    // id is at most about 4x the instance count; otherwise a dictionary.
    private StepEntity?[]? _arr;
    private Dictionary<long, StepEntity>? _dict;

    /// <summary>HEADER statements in file order (FILE_DESCRIPTION, FILE_NAME, FILE_SCHEMA).</summary>
    public List<(string Name, StepValue[] Args)> Header { get; } = new();
    public int Count { get; private set; }
    public List<string> Warnings { get; } = new();

    internal void SetEntities(List<StepEntity[]> blocks, long maxId, int count)
    {
        Count = count;
        if (maxId <= 4L * count + 4096 && maxId < int.MaxValue / 2)
        {
            _arr = new StepEntity?[maxId + 1];
            foreach (var b in blocks) foreach (var e in b) _arr[e.Id] = e;
        }
        else
        {
            _dict = new Dictionary<long, StepEntity>(count);
            foreach (var b in blocks) foreach (var e in b) _dict[e.Id] = e;
        }
    }

    public StepEntity? Get(long id)
    {
        if (_arr != null) return id > 0 && id < _arr.Length ? _arr[id] : null;
        return _dict != null && _dict.TryGetValue(id, out var e) ? e : null;
    }

    public StepEntity? Get(StepValue v) => v.IsRef ? Get(v.RefId) : null;

    /// <summary>Every instance, in ascending id order.</summary>
    public IEnumerable<StepEntity> All()
    {
        if (_arr != null) { foreach (var e in _arr) if (e != null) yield return e; }
        else if (_dict != null) { foreach (var e in _dict.Values.OrderBy(e => e.Id)) yield return e; }
    }

    /// <summary>Arguments of the first header statement with this name, or null.</summary>
    public StepValue[]? HeaderArgs(string name)
    {
        foreach (var (n, a) in Header) if (n == name) return a;
        return null;
    }
}

/// <summary>
/// ISO 10303-21 reader. One sequential pass finds statement boundaries (vectorised search for quote,
/// semicolon and comment bytes); statements are then parsed in parallel blocks.
/// </summary>
internal static class StepParser
{
    // The only bytes that matter when looking for a statement's end: the
    // quote (strings may contain ';'), ';' and '/' (start of a comment).
    private static readonly SearchValues<byte> StmtChars = SearchValues.Create("';/"u8);

    /// <summary>
    /// Parses a whole ISO 10303-21 ("Part 21") file: <c>ISO-10303-21; HEADER; ... ENDSEC; DATA; #1=...; ENDSEC;
    /// END-ISO-10303-21;</c>. Reports progress 0 to 0.3 of the import (boundary scan to 0.15, parsing to 0.3).
    /// Malformed statements are skipped and summarised in <see cref="StepFile.Warnings"/>.
    /// </summary>
    public static StepFile Parse(byte[] data, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var file = new StepFile();
        int len = data.Length;
        int pos = 0;

        // ---- header ----
        // Header statements are few and parsed one by one; a bad one is skipped with a warning.
        int headerAt = IndexOfKeyword(data, "HEADER", 0);
        int dataAt = -1;
        if (headerAt >= 0)
        {
            int p = headerAt + 6;
            p = SkipToAfter(data, p, (byte)';');
            var ranges = new List<(int, int)>();
            while (p < len)
            {
                p = SkipWs(data, p);
                if (p >= len) break;
                if (StartsWith(data, p, "ENDSEC")) { p = SkipToAfter(data, p, (byte)';'); break; }
                int s = p;
                int e = FindStatementEnd(data, p);
                if (e < 0) break;
                ranges.Add((s, e));
                p = e + 1;
            }
            var sp = new StmtParser(data);
            foreach (var (s, e) in ranges)
            {
                try
                {
                    var (name, args) = sp.ParseHeaderStatement(s, e);
                    if (name != null) file.Header.Add((name, args));
                }
                catch (Exception ex) { file.Warnings.Add("Header statement skipped: " + ex.Message); }
            }
            pos = p;
        }
        dataAt = IndexOfKeyword(data, "DATA", pos);
        if (dataAt < 0) throw new InvalidDataException("Not a STEP file: no DATA section found.");
        pos = SkipToAfter(data, dataAt + 4, (byte)';');

        // ---- statement boundaries ----
        // One sequential pass records the start and end (its ';') of every DATA statement, skipping whitespace and
        // /* */ comments between them; the parsing itself is then spread over threads.
        var starts = new int[1 << 16];
        var ends = new int[1 << 16];
        int n = 0;
        int lastReport = 0;
        while (pos < len)
        {
            pos = SkipWs(data, pos);
            if (pos >= len) break;
            if (data[pos] == (byte)'E' && StartsWith(data, pos, "ENDSEC")) break;
            int e = FindStatementEnd(data, pos);
            if (e < 0) { file.Warnings.Add("File ends inside an unterminated statement."); break; }
            if (n == starts.Length) { Array.Resize(ref starts, n * 2); Array.Resize(ref ends, n * 2); }
            starts[n] = pos; ends[n] = e; n++;
            pos = e + 1;
            if (progress != null && pos - lastReport > (1 << 22)) { lastReport = pos; progress.Report(0.15 * pos / len); ct.ThrowIfCancellationRequested(); }
        }

        // ---- parallel parse ----
        // Statements are parsed in blocks of 2048 on the thread pool. Each worker has its own StmtParser (scratch stack
        // and name table); results are stored per block, so the file order survives without locking.
        const int Block = 2048;
        int blocks = (n + Block - 1) / Block;
        var results = new StepEntity[blocks][];
        var errors = new int[blocks];
        var firstError = new string?[blocks];
        int done = 0;
        var po = new ParallelOptions { CancellationToken = ct };
        Parallel.For(0, blocks, po, () => new StmtParser(data), (b, _, sp) =>
        {
            int lo = b * Block, hi = Math.Min(n, lo + Block);
            var list = new List<StepEntity>(hi - lo);
            for (int i = lo; i < hi; i++)
            {
                try
                {
                    var ent = sp.ParseEntity(starts[i], ends[i]);
                    if (ent != null) list.Add(ent);
                }
                catch (Exception ex)
                {
                    errors[b]++;
                    firstError[b] ??= ex.Message;
                }
            }
            results[b] = list.ToArray();
            if (progress != null)
            {
                int d = Interlocked.Increment(ref done);
                if ((d & 63) == 0) progress.Report(0.15 + 0.15 * d / blocks);
            }
            return sp;
        }, _ => { });

        long maxId = 0; int count = 0; int bad = 0; string? err = null;
        for (int b = 0; b < blocks; b++)
        {
            bad += errors[b]; err ??= firstError[b];
            foreach (var e in results[b]) { if (e.Id > maxId) maxId = e.Id; count++; }
        }
        if (bad > 0) file.Warnings.Add($"{bad} malformed STEP statement(s) skipped (first: {err}).");
        file.SetEntities(results.ToList(), maxId, count);
        return file;
    }

    /// <summary>Keyword test, case-insensitive for letters: (byte &amp; 0xDF) folds a-z onto A-Z.</summary>
    private static bool StartsWith(byte[] d, int p, string s)
    {
        if (p + s.Length > d.Length) return false;
        for (int i = 0; i < s.Length; i++) if ((d[p + i] & 0xDF) != s[i]) return false;
        return true;
    }

    /// <summary>
    /// Position of a section keyword (HEADER, DATA) written as a statement: preceded by a non-identifier byte and
    /// followed by optional whitespace and ';'.
    /// </summary>
    private static int IndexOfKeyword(byte[] d, string kw, int from)
    {
        var span = d.AsSpan();
        int p = from;
        var kb = Encoding.ASCII.GetBytes(kw);
        while (p < d.Length)
        {
            int i = span.Slice(p).IndexOf(kb);
            if (i < 0) return -1;
            i += p;
            // must be followed by optional whitespace and ';' and preceded by non-identifier char
            int q = i + kb.Length;
            while (q < d.Length && d[q] <= 32) q++;
            bool before = i == 0 || !(char.IsLetterOrDigit((char)d[i - 1]) || d[i - 1] == '_');
            if (before && q < d.Length && d[q] == (byte)';') return i;
            p = i + kb.Length;
        }
        return -1;
    }

    private static int SkipToAfter(byte[] d, int p, byte c)
    {
        int i = d.AsSpan(p).IndexOf(c);
        return i < 0 ? d.Length : p + i + 1;
    }

    /// <summary>Skips whitespace (any byte up to 32, which covers CR/LF and tabs) and /* */ comments.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int SkipWs(byte[] d, int p)
    {
        while (p < d.Length)
        {
            byte c = d[p];
            if (c <= 32) { p++; continue; }
            if (c == (byte)'/' && p + 1 < d.Length && d[p + 1] == (byte)'*')
            {
                int e = d.AsSpan(p + 2).IndexOf("*/"u8);
                if (e < 0) return d.Length;
                p += e + 4;
                continue;
            }
            break;
        }
        return p;
    }

    /// <summary>Returns the index of the terminating ';' of the statement starting at <paramref name="p"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int FindStatementEnd(byte[] d, int p)
    {
        var span = d.AsSpan();
        while (p < d.Length)
        {
            int i = span.Slice(p).IndexOfAny(StmtChars);
            if (i < 0) return -1;
            p += i;
            byte c = d[p];
            if (c == (byte)';') return p;
            if (c == (byte)'\'')
            {
                p++;
                while (true)
                {
                    // Closing quote, unless it is doubled ('' stands for one quote inside a string).
                    int q = span.Slice(p).IndexOf((byte)'\'');
                    if (q < 0) return -1;
                    p += q + 1;
                    if (p < d.Length && d[p] == (byte)'\'') { p++; continue; }
                    break;
                }
            }
            else // '/'
            {
                if (p + 1 < d.Length && d[p + 1] == (byte)'*')
                {
                    int e = span.Slice(p + 2).IndexOf("*/"u8);
                    if (e < 0) return -1;
                    p += e + 4;
                }
                else p++;
            }
        }
        return -1;
    }
}

/// <summary>Statement-level parser; one instance per worker thread (owns the name intern table).</summary>
internal sealed class StmtParser
{
    private readonly byte[] _d;
    private int _p, _end;
    // Entity type names are interned per worker in a 4096-slot open-addressing table (FNV-1a hash, up to 8 linear
    // probes), so the millions of CARTESIAN_POINTs of a big file share one string object.
    private readonly string?[] _intern = new string?[4096];
    // Exact powers of ten up to 1e22, the largest one a double represents exactly (fast number path below).
    private static readonly double[] Pow10 = { 1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22 };

    public StmtParser(byte[] data) { _d = data; }

    public (string? Name, StepValue[] Args) ParseHeaderStatement(int start, int end)
    {
        _p = start; _end = end; _sp = 0;
        SkipWs();
        if (_p >= _end) return (null, Array.Empty<StepValue>());
        var name = ReadName();
        SkipWs();
        var args = _p < _end && _d[_p] == (byte)'(' ? ParseArgs() : Array.Empty<StepValue>();
        return (name, args);
    }

    // Scratch stack for the values of nested parameter lists; each list is copied out as an array when it closes.
    private StepValue[] _stk = new StepValue[256];
    private int _sp;

    /// <summary>
    /// Parses one DATA statement: a simple instance <c>#12=NAME(args)</c> or a complex instance
    /// <c>#12=(A(args) B(args) ...)</c>, which lists the partial values of several entity types that together make one
    /// instance (e.g. LENGTH_UNIT() NAMED_UNIT(*) SI_UNIT(.MILLI.,.METRE.) for millimetres).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public StepEntity? ParseEntity(int start, int end)
    {
        _p = start; _end = end; _sp = 0;
        SkipWs();
        if (_p >= _end) return null;
        if (_d[_p] != (byte)'#') throw new FormatException("expected '#'");
        _p++;
        long id = 0;
        while (_p < _end && _d[_p] >= '0' && _d[_p] <= '9') id = id * 10 + (_d[_p++] - '0');
        SkipWs();
        if (_p >= _end || _d[_p] != (byte)'=') throw new FormatException($"expected '=' after #{id}");
        _p++;
        SkipWs();
        if (_p < _end && _d[_p] == (byte)'(')
        {
            // complex instance
            _p++;
            var parts = new List<StepPart>(4);
            while (true)
            {
                SkipWs();
                if (_p >= _end) throw new FormatException("unterminated complex instance");
                if (_d[_p] == (byte)')') { _p++; break; }
                var tn = ReadName();
                SkipWs();
                var args = _p < _end && _d[_p] == (byte)'(' ? ParseArgs() : Array.Empty<StepValue>();
                parts.Add(new StepPart(tn, args));
            }
            return new StepEntity(id, parts.ToArray());
        }
        else
        {
            var tn = ReadName();
            SkipWs();
            var args = _p < _end && _d[_p] == (byte)'(' ? ParseArgs() : Array.Empty<StepValue>();
            return new StepEntity(id, tn, args);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SkipWs()
    {
        while (_p < _end)
        {
            byte c = _d[_p];
            if (c <= 32) { _p++; continue; }
            if (c == (byte)'/' && _p + 1 < _end && _d[_p + 1] == (byte)'*')
            {
                int e = _d.AsSpan(_p + 2, _end - _p - 2).IndexOf("*/"u8);
                if (e < 0) { _p = _end; return; }
                _p += e + 4;
                continue;
            }
            break;
        }
    }

    /// <summary>Reads an identifier, upper-cased, and returns the interned string (hashing as it reads).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private string ReadName()
    {
        int s = _p;
        uint h = 2166136261;
        while (_p < _end)
        {
            byte c = _d[_p];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_') { }
            else if (c >= 'a' && c <= 'z') { c = (byte)(c - 32); }
            else break;
            h = (h ^ c) * 16777619;
            _p++;
        }
        if (_p == s) throw new FormatException($"expected entity name at offset {s}");
        int slot = (int)(h & 4095);
        for (int probe = 0; probe < 8; probe++, slot = (slot + 1) & 4095)
        {
            var cand = _intern[slot];
            if (cand == null) break;
            if (cand.Length == _p - s && EqualsUpper(cand, s)) return cand;
        }
        var str = string.Create(_p - s, (_d, s), static (span, st) =>
        {
            for (int i = 0; i < span.Length; i++) { byte c = st._d[st.s + i]; span[i] = (char)(c >= 'a' && c <= 'z' ? c - 32 : c); }
        });
        slot = (int)(h & 4095);
        for (int probe = 0; probe < 8; probe++, slot = (slot + 1) & 4095)
            if (_intern[slot] == null) { _intern[slot] = str; break; }
        return str;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool EqualsUpper(string s, int at)
    {
        for (int i = 0; i < s.Length; i++)
        {
            byte c = _d[at + i];
            if (c >= 'a' && c <= 'z') c -= 32;
            if (s[i] != c) return false;
        }
        return true;
    }

    /// <summary>Parses '(' value, value ... ')' and returns the values.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private StepValue[] ParseArgs()
    {
        _p++; // '('
        SkipWs();
        if (_p < _end && _d[_p] == (byte)')') { _p++; return Array.Empty<StepValue>(); }
        int baseSp = _sp;
        while (true)
        {
            var v = ParseValue();
            if (_sp == _stk.Length) Array.Resize(ref _stk, _stk.Length * 2);
            _stk[_sp++] = v;
            SkipWs();
            if (_p >= _end) throw new FormatException("unterminated parameter list");
            byte c = _d[_p];
            if (c == (byte)',') { _p++; continue; }
            if (c == (byte)')') { _p++; break; }
            throw new FormatException($"unexpected '{(char)c}' in parameter list");
        }
        var arr = _stk.AsSpan(baseSp, _sp - baseSp).ToArray();
        _sp = baseSp;
        return arr;
    }

    /// <summary>
    /// One parameter: $ (unset), * (derived), #id, (list), 'string', "binary",
    /// .ENUM., a number, or a typed parameter such as LENGTH_MEASURE(1.0).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private StepValue ParseValue()
    {
        SkipWs();
        if (_p >= _end) throw new FormatException("missing value");
        byte c = _d[_p];
        switch (c)
        {
            case (byte)'$': _p++; return StepValue.Missing;
            case (byte)'*': _p++; return StepValue.DerivedValue;
            case (byte)'#':
            {
                _p++;
                long id = 0;
                while (_p < _end && _d[_p] >= '0' && _d[_p] <= '9') id = id * 10 + (_d[_p++] - '0');
                return StepValue.FromRef(id);
            }
            case (byte)'(': return StepValue.FromList(ParseArgs());
            case (byte)'\'': return StepValue.FromString(ParseString());
            case (byte)'"':
            {
                int s = ++_p;
                while (_p < _end && _d[_p] != (byte)'"') _p++;
                var hex = Encoding.ASCII.GetString(_d, s, _p - s);
                _p++;
                return StepValue.FromBinary(hex);
            }
            case (byte)'.':
            {
                // enumeration .T. / .MILLI.  (a real never starts with '.')
                int s = ++_p;
                while (_p < _end && _d[_p] != (byte)'.') _p++;
                var e = Encoding.ASCII.GetString(_d, s, _p - s).ToUpperInvariant();
                _p++;
                return StepValue.FromEnum(e);
            }
        }
        if (c == '-' || c == '+' || (c >= '0' && c <= '9')) return ParseNumber();
        if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_')
        {
            var name = ReadName();
            SkipWs();
            var args = _p < _end && _d[_p] == (byte)'(' ? ParseArgs() : Array.Empty<StepValue>();
            return StepValue.FromTyped(new StepTyped(name, args));
        }
        throw new FormatException($"unexpected character '{(char)c}'");
    }

    /// <summary>
    /// Integer or real. Fast path: up to 18 significant digits accumulate in a ulong and the decimal exponent is
    /// applied with one exact power of ten, which rounds correctly when the mantissa is below 2^53 and |exponent| is at
    /// most 22 (Clinger's fast path). Anything else is parsed from the text with double.Parse.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private StepValue ParseNumber()
    {
        int s = _p;
        bool neg = false;
        if (_d[_p] == '-') { neg = true; _p++; } else if (_d[_p] == '+') _p++;
        ulong mant = 0; int digits = 0; int exp10 = 0; bool real = false; bool overflow = false;
        while (_p < _end && _d[_p] >= '0' && _d[_p] <= '9')
        {
            // Leading zeros are not significant digits; integer digits beyond 18 only scale the exponent.
            if (digits < 18) { mant = mant * 10 + (ulong)(_d[_p] - '0'); if (mant != 0) digits++; }
            else { exp10++; overflow = true; }
            _p++;
        }
        if (_p < _end && _d[_p] == (byte)'.')
        {
            real = true; _p++;
            while (_p < _end && _d[_p] >= '0' && _d[_p] <= '9')
            {
                if (digits < 18) { mant = mant * 10 + (ulong)(_d[_p] - '0'); if (mant != 0) digits++; exp10--; }
                else overflow = true;
                _p++;
            }
        }
        if (_p < _end && (_d[_p] == (byte)'E' || _d[_p] == (byte)'e'))
        {
            real = true; _p++;
            bool eneg = false;
            if (_p < _end && _d[_p] == '-') { eneg = true; _p++; } else if (_p < _end && _d[_p] == '+') _p++;
            int ev = 0;
            while (_p < _end && _d[_p] >= '0' && _d[_p] <= '9') { if (ev < 10000) ev = ev * 10 + (_d[_p] - '0'); _p++; }
            exp10 += eneg ? -ev : ev;
        }
        if (!real)
        {
            if (!overflow) return StepValue.FromInteger(neg ? -(long)mant : (long)mant);
            return StepValue.FromReal(double.Parse(Encoding.ASCII.GetString(_d, s, _p - s), CultureInfo.InvariantCulture));
        }
        double v;
        if (mant == 0) v = 0;
        else if (!overflow && mant < (1UL << 53) && exp10 >= -22 && exp10 <= 22)
            v = exp10 < 0 ? mant / Pow10[-exp10] : mant * Pow10[exp10];
        else
        {
            var txt = Encoding.ASCII.GetString(_d, s, _p - s);
            if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) v = 0;
            return StepValue.FromReal(v);
        }
        return StepValue.FromReal(neg ? -v : v);
    }

    /// <summary>
    /// A quoted string; plain ASCII without escapes is returned directly, anything else goes through DecodeString.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private string ParseString()
    {
        _p++; // opening quote
        int s = _p;
        bool special = false;
        while (true)
        {
            if (_p >= _end) throw new FormatException("unterminated string");
            byte c = _d[_p];
            if (c == (byte)'\'')
            {
                if (_p + 1 < _end && _d[_p + 1] == (byte)'\'') { special = true; _p += 2; continue; }
                break;
            }
            if (c == (byte)'\\' || c >= 0x80) special = true;
            _p++;
        }
        int e = _p;
        _p++; // closing quote
        if (!special) return Encoding.ASCII.GetString(_d, s, e - s);
        return DecodeString(_d.AsSpan(s, e - s));
    }

    /// <summary>Decodes ISO 10303-21 string escapes (\X2\..\X0\, \X4\, \X\hh, \S\c, \P?\, \\ and doubled quotes).</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static string DecodeString(ReadOnlySpan<byte> raw)
    {
        // Raw bytes: UTF-8 if valid, otherwise Latin-1.
        bool high = false;
        foreach (var b in raw) if (b >= 0x80) { high = true; break; }
        string text;
        if (high)
        {
            try { text = new UTF8Encoding(false, true).GetString(raw); }
            catch { text = Encoding.Latin1.GetString(raw); }
        }
        else text = Encoding.ASCII.GetString(raw);
        if (text.IndexOf('\\') < 0 && text.IndexOf("''", StringComparison.Ordinal) < 0) return text;

        // Part 21 escapes: \X2\hhhh...\X0\ UTF-16 code units (4 hex digits each),
        // \X4\hhhhhhhh...\X0\ code points (8 digits), \X\hh one ISO 8859-1 byte, \S\c the
        // character c + 128, \P?\ a code-page switch (ignored), \\ a backslash and '' a quote.
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\'' && i + 1 < text.Length && text[i + 1] == '\'') { sb.Append('\''); i++; continue; }
            if (c != '\\') { sb.Append(c); continue; }
            if (i + 1 < text.Length && text[i + 1] == '\\') { sb.Append('\\'); i++; continue; }
            if (i + 3 < text.Length + 0 && text[i + 1] == 'X' && text[i + 2] == '2' && text[i + 3] == '\\')
            {
                int j = i + 4;
                while (j + 3 < text.Length + 0 && !(text[j] == '\\'))
                {
                    if (TryHex(text, j, 4, out int cp)) { sb.Append((char)cp); j += 4; } else break;
                }
                // skip \X0\
                if (j + 3 <= text.Length && text.AsSpan(j).StartsWith("\\X0\\")) j += 4;
                i = j - 1; continue;
            }
            if (i + 3 < text.Length && text[i + 1] == 'X' && text[i + 2] == '4' && text[i + 3] == '\\')
            {
                int j = i + 4;
                while (j + 7 < text.Length && text[j] != '\\')
                {
                    if (TryHex(text, j, 8, out int cp)) { sb.Append(char.ConvertFromUtf32(cp)); j += 8; } else break;
                }
                if (j + 3 <= text.Length && text.AsSpan(j).StartsWith("\\X0\\")) j += 4;
                i = j - 1; continue;
            }
            if (i + 4 < text.Length && text[i + 1] == 'X' && text[i + 2] == '\\' && TryHex(text, i + 3, 2, out int x))
            { sb.Append((char)x); i += 4; continue; }
            if (i + 3 < text.Length && text[i + 1] == 'S' && text[i + 2] == '\\')
            { sb.Append((char)(text[i + 3] + 128)); i += 3; continue; }
            if (i + 3 < text.Length && text[i + 1] == 'P' && text[i + 3] == '\\') { i += 3; continue; }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool TryHex(string s, int at, int n, out int value)
    {
        value = 0;
        if (at + n > s.Length) return false;
        for (int i = 0; i < n; i++)
        {
            char c = s[at + i]; int d;
            if (c >= '0' && c <= '9') d = c - '0';
            else if (c >= 'A' && c <= 'F') d = c - 'A' + 10;
            else if (c >= 'a' && c <= 'f') d = c - 'a' + 10;
            else return false;
            value = value * 16 + d;
        }
        return true;
    }
}
