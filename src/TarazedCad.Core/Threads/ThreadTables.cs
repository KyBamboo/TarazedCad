using System.Globalization;

namespace TarazedCad.Core.Threads;

/// <summary>Thread series offered by the Thread feature, tapped holes and hardware.</summary>
public enum ThreadStandard
{
    /// <summary>ISO metric coarse pitch (ISO 261 / ISO 262).</summary>
    MetricCoarse,
    /// <summary>ISO metric fine pitch (ISO 261).</summary>
    MetricFine,
    /// <summary>Unified National Coarse (ASME B1.1).</summary>
    UNC,
    /// <summary>Unified National Fine (ASME B1.1).</summary>
    UNF,
    /// <summary>Unified National Extra Fine — RF connector coupling and mounting threads (ASME B1.1).</summary>
    UNEF,
    /// <summary>Unified special pitch, e.g. 1/4-36 UNS for SMA bulkheads (ASME B1.1 UNS).</summary>
    UNS,
}

/// <summary>Clearance hole fit (ISO 273: fine / medium / coarse; ASME B18.2.8: close / normal / loose).</summary>
public enum ClearanceFit { Close, Normal, Loose }

/// <summary>
/// One thread size. Lengths are mm. Basic diameters follow the common 60° basic profile of ISO 68-1 and ASME B1.1:
/// fundamental triangle height H = (√3/2)·P, basic minor diameter D1 = D − 2·(5/8)·H = D − 1.082532·P and basic pitch
/// diameter D2 = D − 0.649519·P.
/// </summary>
public sealed record ThreadSize(ThreadStandard Standard, string Name, string Nominal, double MajorDiameter, double Pitch, double TapDrill, string TapDrillLabel, string TapDrillSource)
{
    public bool IsMetric => Standard is ThreadStandard.MetricCoarse or ThreadStandard.MetricFine;
    /// <summary>Threads per inch (unified threads); 0 for metric.</summary>
    public double Tpi => IsMetric ? 0 : Math.Round(25.4 / Pitch, 3);
    /// <summary>Fundamental triangle height H = 0.866025·P.</summary>
    public double H => 0.8660254037844386 * Pitch;
    public double BasicMinorDiameter => MajorDiameter - 1.0825317547305483 * Pitch;
    public double BasicPitchDiameter => MajorDiameter - 0.6495190528383290 * Pitch;
    public string Series => Standard switch
    {
        ThreadStandard.MetricCoarse => "ISO Metric",
        ThreadStandard.MetricFine => "ISO Metric Fine",
        _ => Standard.ToString(),
    };
    public override string ToString() => Name;
}

/// <summary>
/// Thread, tap drill and clearance hole tables. Every value carries its source in the comments; values marked
/// "estimate" are reasonable engineering values that were not found in a published table.
/// </summary>
public static class ThreadTables
{
    private const double In = 25.4;

    // ------------------------------------------------------------------------------------------ metric
    // Sizes and pitches: ISO 261 general-purpose series (coarse = first pitch column; fine pitches as listed there).
    // Tap drills: ISO 2306 recommended drills as tabulated by AMES "Metric Tap Drill Chart"
    // (https://amesweb.info/Screws/metric-tap-drill-chart.aspx, citing ISO 2306:1972 and ISO 68-1), which lists every
    // coarse size M1.6–M24 and the fine sizes from M8 up. For the small fine sizes the chart has no entry; those use
    // the ISO 2306 rule drill ≈ D − P (marked "D−P rule"); M2.5x0.35, M4x0.5 and M6x0.75 agree with the
    // Wikipedia "List of drill and tap sizes" table (2.15 / 3.5 / 5.2 mm).
    private static readonly (double D, double P, double Drill, string Src)[] MetricCoarseRows =
    {
        (1.6, 0.35, 1.25, "ISO 2306"), (2, 0.4, 1.60, "ISO 2306"), (2.5, 0.45, 2.05, "ISO 2306"), (3, 0.5, 2.50, "ISO 2306"),
        (3.5, 0.6, 2.90, "ISO 2306"), (4, 0.7, 3.30, "ISO 2306"), (5, 0.8, 4.20, "ISO 2306"), (6, 1.0, 5.00, "ISO 2306"),
        (8, 1.25, 6.80, "ISO 2306"), (10, 1.5, 8.50, "ISO 2306"), (12, 1.75, 10.20, "ISO 2306"), (14, 2.0, 12.00, "ISO 2306"),
        (16, 2.0, 14.00, "ISO 2306"), (18, 2.5, 15.50, "ISO 2306"), (20, 2.5, 17.50, "ISO 2306"), (22, 2.5, 19.50, "ISO 2306"),
        (24, 3.0, 21.00, "ISO 2306"),
    };

    private static readonly (double D, double P, double Drill, string Src)[] MetricFineRows =
    {
        (1.6, 0.2, 1.40, "D−P rule"), (2, 0.25, 1.75, "D−P rule"), (2.5, 0.35, 2.15, "Wikipedia drill table"), (3, 0.35, 2.65, "D−P rule"),
        (3.5, 0.35, 3.15, "D−P rule"), (4, 0.5, 3.50, "Wikipedia drill table"), (5, 0.5, 4.50, "D−P rule"), (6, 0.75, 5.20, "Wikipedia drill table"),
        (8, 1.0, 7.00, "ISO 2306"), (10, 1.0, 9.00, "ISO 2306"), (10, 1.25, 8.80, "ISO 2306"), (12, 1.25, 10.80, "ISO 2306"),
        (12, 1.5, 10.50, "ISO 2306"), (14, 1.5, 12.50, "ISO 2306"), (16, 1.5, 14.50, "ISO 2306"), (18, 1.5, 16.50, "ISO 2306"),
        (18, 2.0, 16.00, "D−P rule"), (20, 1.5, 18.50, "ISO 2306"), (20, 2.0, 18.00, "ISO 2306"), (22, 1.5, 20.50, "ISO 2306"),
        (22, 2.0, 20.00, "D−P rule"), (24, 2.0, 22.00, "ISO 2306"),
    };

    // ------------------------------------------------------------------------------------------ unified
    // Major diameters: ASME B1.1 (numbered sizes: 0.060 + 0.013·N in). TPI: ASME B1.1 UNC/UNF series.
    // Tap drills (≈75 % thread): Wikipedia "List of drill and tap sizes" (fetched 2026-11) for every size it lists;
    // #2-64, #3-56, #5-44, #8-36 and #12-28 are the usual drill-chart values (Machinery's Handbook series) that the
    // fetched table did not list — marked "drill chart (not verified)". 1/4-36 UNS: #2 drill (0.221 in) per McMaster-Carr
    // tap listing 2521A665. UNEF connector threads: nearest standard drill to the 75 % rule D − 0.0130·75/n in
    // (marked "75 % rule").
    private static readonly (string Name, string Nom, double Din, int Tpi, double DrillIn, string DrillLabel, string Src)[] UncRows =
    {
        ("#2-56", "#2", 0.0860, 56, 0.0700, "#50", "Wikipedia drill table"), ("#3-48", "#3", 0.0990, 48, 0.0785, "#47", "Wikipedia drill table"),
        ("#4-40", "#4", 0.1120, 40, 0.0890, "#43", "Wikipedia drill table"), ("#5-40", "#5", 0.1250, 40, 0.1015, "#38", "Wikipedia drill table"),
        ("#6-32", "#6", 0.1380, 32, 0.1065, "#36", "Wikipedia drill table"), ("#8-32", "#8", 0.1640, 32, 0.1360, "#29", "Wikipedia drill table"),
        ("#10-24", "#10", 0.1900, 24, 0.1495, "#25", "Wikipedia drill table"), ("#12-24", "#12", 0.2160, 24, 0.1770, "#16", "Wikipedia drill table"),
        ("1/4-20", "1/4", 0.2500, 20, 0.2010, "#7", "Wikipedia drill table"), ("5/16-18", "5/16", 0.3125, 18, 0.2570, "F", "Wikipedia drill table"),
        ("3/8-16", "3/8", 0.3750, 16, 0.3125, "5/16", "Wikipedia drill table"), ("7/16-14", "7/16", 0.4375, 14, 0.3680, "U", "Wikipedia drill table"),
        ("1/2-13", "1/2", 0.5000, 13, 0.4219, "27/64", "Wikipedia drill table"),
    };

    private static readonly (string Name, string Nom, double Din, int Tpi, double DrillIn, string DrillLabel, string Src)[] UnfRows =
    {
        ("#2-64", "#2", 0.0860, 64, 0.0700, "#50", "drill chart (not verified)"), ("#3-56", "#3", 0.0990, 56, 0.0820, "#45", "drill chart (not verified)"),
        ("#4-48", "#4", 0.1120, 48, 0.0935, "#42", "Wikipedia drill table"), ("#5-44", "#5", 0.1250, 44, 0.1040, "#37", "drill chart (not verified)"),
        ("#6-40", "#6", 0.1380, 40, 0.1130, "#33", "Wikipedia drill table"), ("#8-36", "#8", 0.1640, 36, 0.1360, "#29", "drill chart (not verified)"),
        ("#10-32", "#10", 0.1900, 32, 0.1590, "#21", "Wikipedia drill table"), ("#12-28", "#12", 0.2160, 28, 0.1820, "#14", "drill chart (not verified)"),
        ("1/4-28", "1/4", 0.2500, 28, 0.2130, "#3", "Wikipedia drill table"), ("5/16-24", "5/16", 0.3125, 24, 0.2720, "I", "Wikipedia drill table"),
        ("3/8-24", "3/8", 0.3750, 24, 0.3320, "Q", "Wikipedia drill table"), ("7/16-20", "7/16", 0.4375, 20, 0.3906, "25/64", "Wikipedia drill table"),
        ("1/2-20", "1/2", 0.5000, 20, 0.4531, "29/64", "Wikipedia drill table"),
    };

    private static readonly (string Name, string Nom, double Din, int Tpi, double DrillIn, string DrillLabel, string Src)[] UnefRows =
    {
        ("1/4-32", "1/4", 0.2500, 32, 0.2188, "7/32", "75 % rule"), ("3/8-32", "3/8", 0.3750, 32, 0.3438, "11/32", "75 % rule"),
        ("7/16-28", "7/16", 0.4375, 28, 0.4062, "13/32", "75 % rule"), ("1/2-28", "1/2", 0.5000, 28, 0.4688, "15/32", "75 % rule"),
        ("9/16-24", "9/16", 0.5625, 24, 0.5156, "33/64", "75 % rule"), ("5/8-24", "5/8", 0.6250, 24, 0.5781, "37/64", "75 % rule"),
    };

    private static readonly (string Name, string Nom, double Din, int Tpi, double DrillIn, string DrillLabel, string Src)[] UnsRows =
    {
        ("1/4-36", "1/4", 0.2500, 36, 0.2210, "#2", "McMaster-Carr 2521A665"),
    };

    private static readonly IReadOnlyList<ThreadSize> All = Build();

    private static List<ThreadSize> Build()
    {
        var list = new List<ThreadSize>();
        string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        foreach (var r in MetricCoarseRows)
            list.Add(new ThreadSize(ThreadStandard.MetricCoarse, $"M{F(r.D)}x{F(r.P)}", $"M{F(r.D)}", r.D, r.P, r.Drill, $"{F(r.Drill)} mm", r.Src));
        foreach (var r in MetricFineRows)
            list.Add(new ThreadSize(ThreadStandard.MetricFine, $"M{F(r.D)}x{F(r.P)}", $"M{F(r.D)}", r.D, r.P, r.Drill, $"{F(r.Drill)} mm", r.Src));
        void Unified(ThreadStandard s, IEnumerable<(string Name, string Nom, double Din, int Tpi, double DrillIn, string DrillLabel, string Src)> rows)
        {
            foreach (var r in rows)
                list.Add(new ThreadSize(s, r.Name, r.Nom, r.Din * In, In / r.Tpi, r.DrillIn * In, $"{r.DrillLabel} ({r.DrillIn.ToString("0.0000", CultureInfo.InvariantCulture)} in)", r.Src));
        }
        Unified(ThreadStandard.UNC, UncRows);
        Unified(ThreadStandard.UNF, UnfRows);
        Unified(ThreadStandard.UNEF, UnefRows);
        Unified(ThreadStandard.UNS, UnsRows);
        return list;
    }

    public static IReadOnlyList<ThreadSize> Sizes => All;
    public static IEnumerable<ThreadSize> Of(ThreadStandard s) => All.Where(t => t.Standard == s);

    /// <summary>Default size of a series (M3, #4-40 ...).</summary>
    public static ThreadSize Default(ThreadStandard s) => s switch
    {
        ThreadStandard.MetricCoarse => Find("M3x0.5", s)!,
        ThreadStandard.MetricFine => Find("M8x1", s)!,
        ThreadStandard.UNC => Find("#4-40", s)!,
        ThreadStandard.UNF => Find("#4-48", s)!,
        ThreadStandard.UNEF => Find("1/4-32", s)!,
        _ => Find("1/4-36", s)!,
    };

    /// <summary>
    /// Finds a size by name: "M3x0.5", "M3" (coarse), "M10x1.25", "#4-40", "4-40", "No. 4-40", "1/4-20", "1/4-36 UNS",
    /// "#10-32 UNF-2B" (series and class suffixes are ignored). With <paramref name="standard"/> only that series is searched.
    /// </summary>
    public static ThreadSize? Find(string? text, ThreadStandard? standard = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().Replace("No. ", "#").Replace("no. ", "#");
        // Strip a class / series suffix: "M3x0.5 - 6H", "1/4-36 UNS-2B".
        var cut = t.IndexOf(' ');
        if (cut > 0) t = t[..cut];
        t = t.Replace("×", "x").Replace("X", "x").Replace("No.", "#").Replace("no.", "#").TrimEnd('-');
        IEnumerable<ThreadSize> pool = standard is { } s ? Of(s) : All;
        bool metric = t.StartsWith('M') || t.StartsWith('m');
        if (metric)
        {
            var body = t[1..];
            var x = body.IndexOf('x');
            if (!double.TryParse(x < 0 ? body : body[..x], NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return null;
            if (x < 0)
                return pool.FirstOrDefault(z => z.IsMetric && Math.Abs(z.MajorDiameter - d) < 1e-6 && z.Standard == ThreadStandard.MetricCoarse)
                       ?? pool.FirstOrDefault(z => z.IsMetric && Math.Abs(z.MajorDiameter - d) < 1e-6);
            if (!double.TryParse(body[(x + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return null;
            return pool.FirstOrDefault(z => z.IsMetric && Math.Abs(z.MajorDiameter - d) < 1e-6 && Math.Abs(z.Pitch - p) < 1e-6);
        }
        if (char.IsDigit(t[0]) && !t.Contains('/') && t.Contains('-')) t = "#" + t; // "4-40" → "#4-40"
        return pool.FirstOrDefault(z => !z.IsMetric && string.Equals(z.Name, t, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The size whose major diameter is closest to <paramref name="majorDiameter"/> (external threads on a shaft).</summary>
    public static ThreadSize ClosestByMajor(ThreadStandard s, double majorDiameter) =>
        Of(s).OrderBy(z => Math.Abs(z.MajorDiameter - majorDiameter)).ThenByDescending(z => z.Pitch).First();

    /// <summary>
    /// The size best matching a hole of <paramref name="holeDiameter"/> (internal threads): the one whose tap drill is
    /// nearest, preferring sizes whose basic minor ≤ hole &lt; major.
    /// </summary>
    public static ThreadSize ClosestByHole(ThreadStandard s, double holeDiameter) =>
        Of(s).OrderBy(z => holeDiameter >= z.BasicMinorDiameter - 0.05 * z.Pitch && holeDiameter < z.MajorDiameter ? 0 : 1)
             .ThenBy(z => Math.Abs(z.TapDrill - holeDiameter)).First();

    // ------------------------------------------------------------------------------------------ classes
    /// <summary>Tolerance classes offered per series and side; the first entry is the default (6H/6g, 2B/2A).</summary>
    public static IReadOnlyList<string> Classes(ThreadStandard s, bool internalThread) => s is ThreadStandard.MetricCoarse or ThreadStandard.MetricFine
        ? internalThread ? new[] { "6H", "4H", "5H", "7H", "6G" } : new[] { "6g", "4h", "6h", "6e", "8g" }
        : internalThread ? new[] { "2B", "1B", "3B" } : new[] { "2A", "1A", "3A" };

    public static string DefaultClass(ThreadStandard s, bool internalThread) => Classes(s, internalThread)[0];

    /// <summary>
    /// Thread callout. Metric (ISO 965-1 style with the pitch always written): "M3x0.5 - 6H"; unified (ASME B1.1):
    /// "1/4-36 UNS-2B", "#4-40 UNC-2A". Left-hand threads get " LH".
    /// </summary>
    public static string Designation(ThreadSize size, string? threadClass, bool internalThread, bool leftHanded = false)
    {
        var cls = string.IsNullOrWhiteSpace(threadClass) ? DefaultClass(size.Standard, internalThread) : threadClass.Trim();
        var lh = leftHanded ? " LH" : "";
        return size.IsMetric ? $"{size.Name} - {cls}{lh}" : $"{size.Name} {size.Standard}-{cls}{lh}";
    }

    // ------------------------------------------------------------------------------------------ clearance holes
    // Metric: ISO 273 fine / medium / coarse series. Values M1.6–M24 except M3.5, M18, M22 match the ASME B18.2.8 /
    // ISO 273 table on amesweb.info "Metric Clearance Hole Chart" and MechaniCalc "Fastener Size Tables"
    // (fetched 2026-11). M3.5 (3.7/3.9/4.2), M18 (19/20/21) and M22 (23/24/26) are the ISO 273 series values
    // (not in the fetched tables — not verified).
    private static readonly (string Nom, double Close, double Normal, double Loose)[] MetricClearance =
    {
        ("M1.6", 1.7, 1.8, 2.0), ("M2", 2.2, 2.4, 2.6), ("M2.5", 2.7, 2.9, 3.1), ("M3", 3.2, 3.4, 3.6), ("M3.5", 3.7, 3.9, 4.2),
        ("M4", 4.3, 4.5, 4.8), ("M5", 5.3, 5.5, 5.8), ("M6", 6.4, 6.6, 7.0), ("M8", 8.4, 9.0, 10.0), ("M10", 10.5, 11.0, 12.0),
        ("M12", 13.0, 13.5, 14.5), ("M14", 15.0, 15.5, 16.5), ("M16", 17.0, 17.5, 18.5), ("M18", 19.0, 20.0, 21.0),
        ("M20", 21.0, 22.0, 24.0), ("M22", 23.0, 24.0, 26.0), ("M24", 25.0, 26.0, 28.0),
    };

    // Inch: ASME B18.2.8 close / normal / loose, as adapted by MechaniCalc "Fastener Size Tables" (inches, fetched
    // 2026-11). #3 and #12 are not in that table: their values (#3: 0.104/0.116/0.128, #12: 0.228/0.250/0.266) are
    // estimates from the neighbouring sizes and standard drills.
    private static readonly (string Nom, double Close, double Normal, double Loose)[] InchClearance =
    {
        ("#0", 0.067, 0.076, 0.094), ("#2", 0.094, 0.102, 0.116), ("#3", 0.104, 0.116, 0.128), ("#4", 0.120, 0.128, 0.144),
        ("#5", 0.141, 0.156, 0.172), ("#6", 0.154, 0.170, 0.185), ("#8", 0.180, 0.196, 0.213), ("#10", 0.206, 0.221, 0.238),
        ("#12", 0.228, 0.250, 0.266), ("1/4", 0.266, 0.281, 0.297), ("5/16", 0.328, 0.344, 0.359), ("3/8", 0.391, 0.406, 0.422),
        ("7/16", 0.453, 0.469, 0.484), ("1/2", 0.531, 0.562, 0.609),
    };

    /// <summary>Clearance hole diameter (mm) for a fastener size, or null when the size has no entry (e.g. UNEF connector threads above 1/2).</summary>
    public static double? ClearanceHole(ThreadSize size, ClearanceFit fit)
    {
        if (size.IsMetric)
        {
            foreach (var r in MetricClearance)
                if (string.Equals(r.Nom, size.Nominal, StringComparison.OrdinalIgnoreCase)) return fit switch { ClearanceFit.Close => r.Close, ClearanceFit.Loose => r.Loose, _ => r.Normal };
            return null;
        }
        foreach (var r in InchClearance)
            if (string.Equals(r.Nom, size.Nominal, StringComparison.OrdinalIgnoreCase)) return In * (fit switch { ClearanceFit.Close => r.Close, ClearanceFit.Loose => r.Loose, _ => r.Normal });
        return null;
    }

    /// <summary>Names of every size of a series (for drop-downs).</summary>
    public static IReadOnlyList<string> Names(ThreadStandard s) => Of(s).Select(z => z.Name).ToList();
}
