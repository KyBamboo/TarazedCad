using TarazedCad.Core.Threads;

namespace TarazedCad.Core.Hardware;

public enum HardwareCategory { Screws, Nuts, Washers, Standoffs, PemNuts, PemStuds, RfConnectors }

/// <summary>Builder kinds (one geometry recipe each).</summary>
public enum HardwareShape
{
    SocketHead, ButtonHead, PanHead, FlatHead, HexNut, FlatWasher, SplitLockWasher, StandoffMaleFemale, StandoffFemaleFemale,
    PemNut, PemStud, SmaBulkhead, NFlangeJack, NBulkhead, TncBulkhead,
}

/// <summary>One size row of a part. Dimensions are mm; their meaning depends on the part (see <see cref="HardwarePart.DimNames"/>).</summary>
public sealed record HardwareSize(string Name, string Thread, double[] D, double DefaultLength = 0, string? Note = null)
{
    public ThreadSize ThreadSize => ThreadTables.Find(Thread) ?? throw new InvalidOperationException($"Unknown thread {Thread}.");
}

/// <summary>A catalogue part: category, builder, the standard or drawing its dimensions come from, and its sizes.</summary>
public sealed record HardwarePart(string Id, HardwareCategory Category, HardwareShape Shape, string Name, string Standard, string Description,
    string[] DimNames, IReadOnlyList<HardwareSize> Sizes, bool HasLength)
{
    public HardwareSize? Size(string? name) => string.IsNullOrWhiteSpace(name) ? null
        : Sizes.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
          ?? Sizes.FirstOrDefault(s => string.Equals(s.Name.TrimStart('#'), name.Trim().TrimStart('#'), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The hardware catalogue. Every table cites where its numbers come from; values marked "estimate" are typical
/// manufacturer dimensions that were not found in a published table and only affect appearance, not fit.
/// </summary>
public static class HardwareCatalog
{
    private const double In = 25.4;
    private static double[] I(params double[] inches) => inches.Select(v => v * In).ToArray();

    private static HardwareSize M(string name, string thread, double defLen, params double[] d) => new(name, thread, d, defLen);
    private static HardwareSize U(string name, string thread, double defLenIn, params double[] dIn) => new(name, thread, I(dIn), defLenIn * In);

    // ------------------------------------------------------------------------------------------ screws
    // ISO 4762 socket head cap screws: dk max, k max (head), s (hex key), t min (key engagement).
    // dk, k and s: ISO 4762 table as reproduced by Engineers Edge "ISO Socket Head Screw Size Data" (fetched 2026-11;
    // s from its hex-width column). t: ISO 4762 key engagement minimum — from memory, not verified against a fetched table.
    private static readonly HardwareSize[] Iso4762 =
    {
        M("M1.6", "M1.6x0.35", 5, 3.0, 1.6, 1.5, 0.7), M("M2", "M2x0.4", 6, 3.8, 2.0, 1.5, 1.0), M("M2.5", "M2.5x0.45", 8, 4.5, 2.5, 2.0, 1.1),
        M("M3", "M3x0.5", 10, 5.5, 3.0, 2.5, 1.3), M("M4", "M4x0.7", 12, 7.0, 4.0, 3.0, 2.0), M("M5", "M5x0.8", 16, 8.5, 5.0, 4.0, 2.5),
        M("M6", "M6x1", 20, 10.0, 6.0, 5.0, 3.0), M("M8", "M8x1.25", 25, 13.0, 8.0, 6.0, 4.0), M("M10", "M10x1.5", 30, 16.0, 10.0, 8.0, 5.0),
        M("M12", "M12x1.75", 35, 18.0, 12.0, 10.0, 6.0), M("M14", "M14x2", 40, 21.0, 14.0, 12.0, 7.0), M("M16", "M16x2", 40, 24.0, 16.0, 14.0, 8.0),
        M("M20", "M20x2.5", 50, 30.0, 20.0, 17.0, 10.0), M("M24", "M24x3", 60, 36.0, 24.0, 19.0, 12.0),
    };

    // ASME B18.3 socket head cap screws (inch): A max, H max, J (hex key), T min. AFT Fasteners table "Socket Head Cap
    // Screw Dimensions ASME B18.3-2003" (fetched 2026-11).
    private static readonly HardwareSize[] B183Shcs =
    {
        U("#2-56", "#2-56", 0.25, 0.140, 0.086, 5 / 64.0, 0.038), U("#4-40", "#4-40", 0.375, 0.183, 0.112, 3 / 32.0, 0.051),
        U("#6-32", "#6-32", 0.375, 0.226, 0.138, 7 / 64.0, 0.064), U("#8-32", "#8-32", 0.5, 0.270, 0.164, 9 / 64.0, 0.077),
        U("#10-24", "#10-24", 0.5, 0.312, 0.190, 5 / 32.0, 0.090), U("#10-32", "#10-32", 0.5, 0.312, 0.190, 5 / 32.0, 0.090),
        U("1/4-20", "1/4-20", 0.75, 0.375, 0.250, 3 / 16.0, 0.120), U("1/4-28", "1/4-28", 0.75, 0.375, 0.250, 3 / 16.0, 0.120),
        U("5/16-18", "5/16-18", 1, 0.469, 0.312, 1 / 4.0, 0.151), U("3/8-16", "3/8-16", 1, 0.562, 0.375, 5 / 16.0, 0.182),
        U("7/16-14", "7/16-14", 1.25, 0.656, 0.438, 3 / 8.0, 0.213), U("1/2-13", "1/2-13", 1.5, 0.750, 0.500, 3 / 8.0, 0.245),
    };

    // ISO 7380-1 button head: dk, k, s. Engineers Edge "ISO Socket Button Head ISO 7380" (fetched 2026-11; s from the flat
    // width column). t (key engagement) is an estimate of 0.6·k.
    private static readonly HardwareSize[] Iso7380 =
    {
        M("M3", "M3x0.5", 8, 5.7, 1.65, 2, 0.99), M("M4", "M4x0.7", 10, 7.6, 2.2, 2.5, 1.32), M("M5", "M5x0.8", 12, 9.5, 2.75, 3, 1.65),
        M("M6", "M6x1", 16, 10.5, 3.3, 4, 1.98), M("M8", "M8x1.25", 20, 14.0, 4.4, 5, 2.64), M("M10", "M10x1.5", 25, 17.5, 5.5, 6, 3.3),
        M("M12", "M12x1.75", 30, 21.0, 6.6, 8, 3.96), M("M16", "M16x2", 40, 28.0, 8.8, 10, 5.28),
    };

    // ASME B18.3 button head socket cap screws (inch): A max, H, J. fasten.it "ASME B18.3 TABLE 3" (fetched 2026-11).
    // Key engagement estimate 0.6·H.
    private static readonly HardwareSize[] B183Button =
    {
        U("#2-56", "#2-56", 0.25, 0.164, 0.046, 0.050, 0.028), U("#4-40", "#4-40", 0.25, 0.213, 0.059, 0.062, 0.035),
        U("#6-32", "#6-32", 0.375, 0.262, 0.073, 0.078, 0.044), U("#8-32", "#8-32", 0.375, 0.312, 0.087, 0.094, 0.052),
        U("#10-24", "#10-24", 0.5, 0.361, 0.101, 0.125, 0.061), U("#10-32", "#10-32", 0.5, 0.361, 0.101, 0.125, 0.061),
        U("1/4-20", "1/4-20", 0.5, 0.437, 0.132, 0.156, 0.079), U("5/16-18", "5/16-18", 0.75, 0.547, 0.166, 0.188, 0.1),
        U("3/8-16", "3/8-16", 0.75, 0.656, 0.199, 0.219, 0.119), U("1/2-13", "1/2-13", 1, 0.875, 0.265, 0.312, 0.159),
    };

    // ISO 7045 pan head, cross recess type H: dk max, k max. Engineers Edge "ISO Phillips Pan Head Screw ISO 7045"
    // (fetched 2026-11). The recess is drawn as a plain cross (width 0.16·dk, depth 0.5·k: estimate).
    private static readonly HardwareSize[] Iso7045 =
    {
        M("M1.6", "M1.6x0.35", 4, 3.2, 1.3), M("M2", "M2x0.4", 5, 4.0, 1.6), M("M2.5", "M2.5x0.45", 6, 5.0, 2.1), M("M3", "M3x0.5", 8, 5.6, 2.4),
        M("M4", "M4x0.7", 10, 8.0, 3.1), M("M5", "M5x0.8", 12, 9.5, 3.7), M("M6", "M6x1", 16, 12.0, 4.6), M("M8", "M8x1.25", 20, 16.0, 6.0),
        M("M10", "M10x1.5", 25, 20.0, 7.5),
    };

    // ISO 10642 countersunk (90°) socket screws: dk theoretical max, k max, s, t min. Engineers Edge "BS EN ISO 10642"
    // (fetched 2026-11). Length is overall (head included), as in the standard.
    private static readonly HardwareSize[] Iso10642 =
    {
        M("M3", "M3x0.5", 10, 6.72, 1.86, 2, 1.1), M("M4", "M4x0.7", 12, 8.96, 2.48, 2.5, 1.5), M("M5", "M5x0.8", 16, 11.2, 3.1, 3, 1.9),
        M("M6", "M6x1", 20, 13.44, 3.72, 4, 2.2), M("M8", "M8x1.25", 25, 17.92, 4.96, 5, 3.0), M("M10", "M10x1.5", 30, 22.4, 6.2, 6, 3.6),
        M("M12", "M12x1.75", 35, 26.88, 7.44, 8, 4.3), M("M16", "M16x2", 40, 33.6, 8.8, 10, 4.8), M("M20", "M20x2.5", 50, 40.32, 10.16, 12, 5.6),
    };

    // ASME B18.3 flat countersunk (82°) socket cap screws: A theoretical sharp max, H ref, J, T min. Torqbolt
    // "ASME B18.3 Hexagon and Spline Socket Flat Countersunk Head Cap Screws" (fetched 2026-11). Overall length.
    private static readonly HardwareSize[] B183Flat =
    {
        U("#2-56", "#2-56", 0.25, 0.197, 0.064, 0.050, 0.038), U("#4-40", "#4-40", 0.375, 0.255, 0.083, 1 / 16.0, 0.055),
        U("#6-32", "#6-32", 0.375, 0.307, 0.097, 5 / 64.0, 0.066), U("#8-32", "#8-32", 0.5, 0.359, 0.112, 3 / 32.0, 0.076),
        U("#10-24", "#10-24", 0.5, 0.411, 0.127, 1 / 8.0, 0.087), U("#10-32", "#10-32", 0.5, 0.411, 0.127, 1 / 8.0, 0.087),
        U("1/4-20", "1/4-20", 0.75, 0.531, 0.161, 5 / 32.0, 0.111), U("5/16-18", "5/16-18", 1, 0.656, 0.198, 3 / 16.0, 0.135),
        U("3/8-16", "3/8-16", 1, 0.781, 0.234, 7 / 32.0, 0.159), U("1/2-13", "1/2-13", 1.25, 0.938, 0.251, 5 / 16.0, 0.172),
    };

    // ------------------------------------------------------------------------------------------ nuts
    // ISO 4032 hex nuts: s (across flats), m max. Torqbolt "ISO 4032 Hexagon Nuts" (fetched 2026-11).
    private static readonly HardwareSize[] Iso4032 =
    {
        M("M1.6", "M1.6x0.35", 0, 3.2, 1.3), M("M2", "M2x0.4", 0, 4, 1.6), M("M2.5", "M2.5x0.45", 0, 5, 2.0), M("M3", "M3x0.5", 0, 5.5, 2.4),
        M("M4", "M4x0.7", 0, 7, 3.2), M("M5", "M5x0.8", 0, 8, 4.7), M("M6", "M6x1", 0, 10, 5.2), M("M8", "M8x1.25", 0, 13, 6.8),
        M("M10", "M10x1.5", 0, 16, 8.4), M("M12", "M12x1.75", 0, 18, 10.8), M("M14", "M14x2", 0, 21, 12.8), M("M16", "M16x2", 0, 24, 14.8),
        M("M18", "M18x2.5", 0, 27, 15.8), M("M20", "M20x2.5", 0, 30, 18.0), M("M22", "M22x2.5", 0, 34, 19.4), M("M24", "M24x3", 0, 36, 21.5),
    };

    // ASME B18.6.3 hex machine screw nuts: F basic, H max. Torqbolt "ASME B18.6.3 Square and Hexagon Machine Screw
    // Nuts" (fetched 2026-11). 7/16 and 1/2 are ASME B18.2.2 finished hex nuts (11/16 × 3/8, 3/4 × 7/16 in) — from
    // memory, not verified.
    private static readonly HardwareSize[] B1863Nut =
    {
        U("#2-56", "#2-56", 0, 3 / 16.0, 0.066), U("#4-40", "#4-40", 0, 1 / 4.0, 0.098), U("#6-32", "#6-32", 0, 5 / 16.0, 0.114),
        U("#8-32", "#8-32", 0, 11 / 32.0, 0.130), U("#10-24", "#10-24", 0, 3 / 8.0, 0.130), U("#10-32", "#10-32", 0, 3 / 8.0, 0.130),
        U("1/4-20", "1/4-20", 0, 7 / 16.0, 0.193), U("5/16-18", "5/16-18", 0, 9 / 16.0, 0.225), U("3/8-16", "3/8-16", 0, 5 / 8.0, 0.257),
        U("7/16-14", "7/16-14", 0, 11 / 16.0, 0.375), U("1/2-13", "1/2-13", 0, 3 / 4.0, 0.4375),
    };

    // ------------------------------------------------------------------------------------------ washers
    // ISO 7089 plain washers, normal series: d1 min, d2 max, h nominal. Torqbolt "ISO 7089 Flat Washers 200HV"
    // (fetched 2026-11).
    private static readonly HardwareSize[] Iso7089 =
    {
        M("M1.6", "M1.6x0.35", 0, 1.7, 4.0, 0.3), M("M2", "M2x0.4", 0, 2.2, 5.0, 0.3), M("M2.5", "M2.5x0.45", 0, 2.7, 6.0, 0.5),
        M("M3", "M3x0.5", 0, 3.2, 7.0, 0.5), M("M3.5", "M3.5x0.6", 0, 3.7, 8.0, 0.5), M("M4", "M4x0.7", 0, 4.3, 9.0, 0.8),
        M("M5", "M5x0.8", 0, 5.3, 10.0, 1.0), M("M6", "M6x1", 0, 6.4, 12.0, 1.6), M("M8", "M8x1.25", 0, 8.4, 16.0, 1.6),
        M("M10", "M10x1.5", 0, 10.5, 20.0, 2.0), M("M12", "M12x1.75", 0, 13.0, 24.0, 2.5), M("M14", "M14x2", 0, 15.0, 28.0, 2.5),
        M("M16", "M16x2", 0, 17.0, 30.0, 3.0), M("M18", "M18x2.5", 0, 19.0, 34.0, 3.0), M("M20", "M20x2.5", 0, 21.0, 37.0, 3.0),
        M("M22", "M22x2.5", 0, 23.0, 39.0, 3.0), M("M24", "M24x3", 0, 25.0, 44.0, 4.0),
    };

    // ASME B18.22.1 type A plain washers, narrow series (ID, OD, thickness basic). Engineers Edge "Flat Plain ANSI Type
    // A Washer" (fetched 2026-11); #2 and #4 are that table's leading rows without a size label (0.094/0.250/0.020,
    // 0.125/0.312/0.032).
    private static readonly HardwareSize[] B1822Washer =
    {
        U("#2", "#2-56", 0, 0.094, 0.250, 0.020), U("#4", "#4-40", 0, 0.125, 0.312, 0.032), U("#6", "#6-32", 0, 0.156, 0.375, 0.049),
        U("#8", "#8-32", 0, 0.188, 0.438, 0.049), U("#10", "#10-24", 0, 0.219, 0.500, 0.049), U("1/4", "1/4-20", 0, 0.281, 0.625, 0.065),
        U("5/16", "5/16-18", 0, 0.344, 0.688, 0.065), U("3/8", "3/8-16", 0, 0.406, 0.812, 0.065), U("7/16", "7/16-14", 0, 0.469, 0.922, 0.065),
        U("1/2", "1/2-13", 0, 0.531, 1.062, 0.095),
    };

    // ASME B18.21.1 regular helical spring lock washers: ID max, OD max, mean section thickness min. AFT Fasteners
    // "Split Lock Washers: Dimensions & Specifications" (fetched 2026-11).
    private static readonly HardwareSize[] B1821Lock =
    {
        U("#2", "#2-56", 0, 0.094, 0.172, 0.020), U("#4", "#4-40", 0, 0.120, 0.209, 0.025), U("#6", "#6-32", 0, 0.148, 0.250, 0.031),
        U("#8", "#8-32", 0, 0.174, 0.293, 0.040), U("#10", "#10-24", 0, 0.200, 0.334, 0.047), U("1/4", "1/4-20", 0, 0.260, 0.487, 0.062),
        U("5/16", "5/16-18", 0, 0.322, 0.583, 0.078), U("3/8", "3/8-16", 0, 0.385, 0.680, 0.094), U("1/2", "1/2-13", 0, 0.512, 0.869, 0.125),
    };

    // DIN 127 B spring lock washers: d1, d2, s. From memory of DIN 127 B — not verified against a fetched table.
    private static readonly HardwareSize[] Din127 =
    {
        M("M2", "M2x0.4", 0, 2.1, 4.4, 0.5), M("M2.5", "M2.5x0.45", 0, 2.6, 5.1, 0.6), M("M3", "M3x0.5", 0, 3.1, 6.2, 0.8),
        M("M4", "M4x0.7", 0, 4.1, 7.6, 0.9), M("M5", "M5x0.8", 0, 5.1, 9.2, 1.2), M("M6", "M6x1", 0, 6.1, 11.8, 1.6), M("M8", "M8x1.25", 0, 8.2, 14.8, 2.0),
        M("M10", "M10x1.5", 0, 10.2, 18.1, 2.2), M("M12", "M12x1.75", 0, 12.2, 21.1, 2.5), M("M16", "M16x2", 0, 16.2, 27.4, 3.5),
        M("M20", "M20x2.5", 0, 20.2, 33.6, 4.0), M("M24", "M24x3", 0, 24.5, 40.0, 5.0),
    };

    // ------------------------------------------------------------------------------------------ standoffs
    // Hex standoffs: across flats, male stud length. M3: Würth 971070321 (5.5 mm AF, 6 mm stud; RS 176-8281, fetched
    // 2026-11). M2.5 (5 mm AF, 5 mm stud), M4 (7 mm AF, 8 mm stud), 4-40 (3/16 in AF, 1/4 in stud) and 6-32 (1/4 in AF,
    // 1/4 in stud) are typical catalogue values (estimate). Length = body length.
    private static readonly HardwareSize[] StandoffMf =
    {
        M("M2.5", "M2.5x0.45", 10, 5.0, 5.0), M("M3", "M3x0.5", 10, 5.5, 6.0), M("M4", "M4x0.7", 15, 7.0, 8.0),
        U("4-40", "#4-40", 0.5, 3 / 16.0, 0.25), U("6-32", "#6-32", 0.5, 1 / 4.0, 0.25),
    };

    // ------------------------------------------------------------------------------------------ PEM
    // PEM S / CLS self-clinching nuts: E (head Ø), T (head height), C (shank Ø max), hole in sheet, then A (shank length)
    // for shank codes 0 / 1 / 2. PennEngineering product pages S-M3-0ZI, CLS-M2.5-1, CLS-M4-0, CLS-440-0, S-632-1ZI
    // (fetched 2026-11) for E, T, C and the hole. A: code 0 inch 0.030 in verified (CLS-440-0); the other A values
    // (metric 0.77/0.97/1.38 mm, inch 0.038/0.054 in) are PEM catalogue values from memory, not verified.
    private static readonly HardwareSize[] PemS =
    {
        M("M2.5", "M2.5x0.45", 0, 6.35, 1.5, 4.2, 4.22, 0.77, 0.97, 1.38), M("M3", "M3x0.5", 0, 6.35, 1.5, 4.2, 4.22, 0.77, 0.97, 1.38),
        M("M4", "M4x0.7", 0, 7.87, 2.0, 5.38, 5.41, 0.77, 0.97, 1.38),
        U("4-40", "#4-40", 0, 0.250, 0.070, 0.165, 0.166, 0.030, 0.038, 0.054), U("6-32", "#6-32", 0, 0.280, 0.070, 0.187, 0.1875, 0.030, 0.038, 0.054),
    };

    // PEM FH self-clinching studs: H (head Ø), head thickness, hole in sheet. FH-M3-6ZC (H 4.6, hole 3.0), FH-M4-10ZI
    // (H 5.9, hole 4.0) PennEngineering pages; FH-440-8 (head 0.191 in, hole 0.111 in) McMaster-Carr (fetched 2026-11).
    // Head thickness (0.8 / 1.0 mm, 0.030 / 0.035 in) and FH-632 (head 0.219 in, hole 0.137 in) are estimates.
    private static readonly HardwareSize[] PemFh =
    {
        M("M3", "M3x0.5", 8, 4.6, 0.8, 3.0), M("M4", "M4x0.7", 10, 5.9, 1.0, 4.0),
        U("4-40", "#4-40", 0.5, 0.191, 0.030, 0.111), U("6-32", "#6-32", 0.5, 0.219, 0.035, 0.137),
    };

    // ------------------------------------------------------------------------------------------ RF connectors
    // SMA rear-mount bulkhead jack: thread 1/4-36 UNS-2A (Samtec SMA-J-C-X-ST-BR4 drawing; tejte SMA cutout guide);
    // 8.00 mm (5/16 in) hex nut and 3.80 mm max panel (Samtec SMA-J-C-X-ST-BH1 drawing). Dims: nut AF, nut thickness,
    // flange AF, flange thickness, barrel length from flange, center-to-flat of the D-flat, rear tail Ø, tail length.
    // Nut thickness 2.0, flange 9.5 AF × 2.0, barrel 9.5, flat at 2.75, tail Ø4 × 6 are estimates (typical drawings).
    private static readonly HardwareSize[] Sma = { M("SMA", "1/4-36", 0, 8.0, 2.0, 9.5, 2.0, 9.5, 2.75, 4.0, 6.0) };

    // N jack, 4-hole flange (Amphenol 82-97 drawing via chipdip DOC011605157): flange 1.00 in square × 0.080 in, holes
    // Ø0.125 in on 0.718 in, coupling thread 5/8-24 UNEF. Dims: flange square, flange thickness, hole Ø, hole spacing,
    // barrel length, rear body Ø, rear body length. Barrel 12.7 and rear body Ø15.9 × 10 are estimates.
    private static readonly HardwareSize[] NFlange = { M("N", "5/8-24", 0, 25.4, 2.03, 3.18, 18.24, 12.7, 15.9, 10.0) };

    // N jam-nut bulkhead jack: 5/8-24 UNEF mounting thread, 19 mm AF hex nut (Coax Connectors 100-039 "5/8 x 24 UNEF
    // 19mm AF hex nuts"). Dims as SMA. Nut thickness 3.2, flange 22 AF × 3.0, barrel 15, flat at 7.2, rear Ø12 × 12 are
    // estimates.
    private static readonly HardwareSize[] NBulk = { M("N", "5/8-24", 0, 19.0, 3.2, 22.0, 3.0, 15.0, 7.2, 12.0, 12.0) };

    // TNC jam-nut bulkhead jack: 7/16-28 UNEF-2A mounting thread, 13 mm hex nut, panel cutout Ø11.2 with the flat 4.8 mm
    // from the centre, panel 2–5 mm (JAE TNCK001D37 drawing via alldatasheet). Dims as SMA. Nut thickness 2.5, flange
    // 14 AF × 2.5, barrel 12, rear Ø9 × 10 are estimates.
    private static readonly HardwareSize[] Tnc = { M("TNC", "7/16-28", 0, 13.0, 2.5, 14.0, 2.5, 12.0, 4.7, 9.0, 10.0) };

    public static readonly IReadOnlyList<HardwarePart> Parts = new HardwarePart[]
    {
        new("shcs_iso4762", HardwareCategory.Screws, HardwareShape.SocketHead, "Socket head cap screw ISO 4762", "ISO 4762",
            "Hexagon socket head cap screw, metric. Length is under the head.", new[] { "dk", "k", "s", "t" }, Iso4762, true),
        new("shcs_b18_3", HardwareCategory.Screws, HardwareShape.SocketHead, "Socket head cap screw ASME B18.3", "ASME B18.3",
            "Hexagon socket head cap screw, inch (UNC/UNF). Length is under the head.", new[] { "A", "H", "J", "T" }, B183Shcs, true),
        new("button_iso7380", HardwareCategory.Screws, HardwareShape.ButtonHead, "Button head screw ISO 7380", "ISO 7380-1",
            "Hexagon socket button head screw, metric.", new[] { "dk", "k", "s", "t" }, Iso7380, true),
        new("button_b18_3", HardwareCategory.Screws, HardwareShape.ButtonHead, "Button head screw ASME B18.3", "ASME B18.3",
            "Hexagon socket button head cap screw, inch.", new[] { "A", "H", "J", "T" }, B183Button, true),
        new("pan_iso7045", HardwareCategory.Screws, HardwareShape.PanHead, "Pan head screw ISO 7045", "ISO 7045",
            "Cross-recessed pan head machine screw, metric.", new[] { "dk", "k" }, Iso7045, true),
        new("flat_iso10642", HardwareCategory.Screws, HardwareShape.FlatHead, "Countersunk screw ISO 10642", "ISO 10642",
            "Hexagon socket countersunk (90°) head screw, metric. Length is overall; the head sits flush in a countersink.", new[] { "dk", "k", "s", "t" }, Iso10642, true),
        new("flat_b18_3", HardwareCategory.Screws, HardwareShape.FlatHead, "Flat head screw 82° ASME B18.3", "ASME B18.3",
            "Hexagon socket flat countersunk (82°) head cap screw, inch. Length is overall.", new[] { "A", "H", "J", "T" }, B183Flat, true),
        new("nut_iso4032", HardwareCategory.Nuts, HardwareShape.HexNut, "Hex nut ISO 4032", "ISO 4032",
            "Hexagon nut, style 1, metric.", new[] { "s", "m" }, Iso4032, false),
        new("nut_b18_6_3", HardwareCategory.Nuts, HardwareShape.HexNut, "Hex machine screw nut ASME B18.6.3", "ASME B18.6.3",
            "Hexagon machine screw nut, inch.", new[] { "F", "H" }, B1863Nut, false),
        new("washer_iso7089", HardwareCategory.Washers, HardwareShape.FlatWasher, "Flat washer ISO 7089", "ISO 7089",
            "Plain washer, normal series, metric.", new[] { "d1", "d2", "h" }, Iso7089, false),
        new("washer_b18_22_1", HardwareCategory.Washers, HardwareShape.FlatWasher, "Flat washer ASME B18.22.1 type A N", "ASME B18.22.1",
            "Plain washer type A, narrow series, inch.", new[] { "ID", "OD", "t" }, B1822Washer, false),
        new("lock_din127", HardwareCategory.Washers, HardwareShape.SplitLockWasher, "Split lock washer DIN 127 B", "DIN 127 B",
            "Helical spring (split) lock washer, metric.", new[] { "d1", "d2", "s" }, Din127, false),
        new("lock_b18_21_1", HardwareCategory.Washers, HardwareShape.SplitLockWasher, "Split lock washer ASME B18.21.1", "ASME B18.21.1",
            "Regular helical spring (split) lock washer, inch.", new[] { "ID", "OD", "t" }, B1821Lock, false),
        new("standoff_mf", HardwareCategory.Standoffs, HardwareShape.StandoffMaleFemale, "Hex standoff male-female", "Würth / Keystone style",
            "Hexagon standoff with a male stud and a female thread. Length is the hex body.", new[] { "AF", "stud" }, StandoffMf, true),
        new("standoff_ff", HardwareCategory.Standoffs, HardwareShape.StandoffFemaleFemale, "Hex standoff female-female", "Würth / Keystone style",
            "Hexagon standoff threaded through. Length is the hex body.", new[] { "AF", "stud" }, StandoffMf, true),
        new("pem_s", HardwareCategory.PemNuts, HardwareShape.PemNut, "PEM self-clinching nut S/CLS", "PennEngineering S / CLS",
            "Self-clinching nut for sheet metal; the shank clinches into the hole, the body sits on the face.", new[] { "E", "T", "C", "hole", "A0", "A1", "A2" }, PemS, false),
        new("pem_fh", HardwareCategory.PemStuds, HardwareShape.PemStud, "PEM self-clinching stud FH", "PennEngineering FH",
            "Flush-head self-clinching stud. Place it on the head side: the head is flush with the face and the stud runs through the hole.", new[] { "H", "head", "hole" }, PemFh, true),
        new("sma_bulkhead", HardwareCategory.RfConnectors, HardwareShape.SmaBulkhead, "SMA bulkhead jack, rear mount", "1/4-36 UNS-2A; Samtec SMA BH1/BR4 drawings",
            "SMA female bulkhead, rear panel mount: flange behind the panel, D-flat 1/4-36 barrel through it, lock washer and 8 mm nut in front. Place it on the outer face.",
            new[] { "nut AF", "nut t", "flange AF", "flange t", "barrel", "flat", "tail Ø", "tail L" }, Sma, false),
        new("n_flange", HardwareCategory.RfConnectors, HardwareShape.NFlangeJack, "N jack, 4-hole flange", "Amphenol 82-97 drawing",
            "N female panel jack with a 1.00 in square 4-hole flange on the outer face; 5/8-24 coupling thread.",
            new[] { "flange", "flange t", "hole Ø", "hole spacing", "barrel", "rear Ø", "rear L" }, NFlange, false),
        new("n_bulkhead", HardwareCategory.RfConnectors, HardwareShape.NBulkhead, "N bulkhead jack, jam nut", "5/8-24 UNEF; 19 mm AF nut",
            "N female bulkhead, rear mount with a D-flat 5/8-24 barrel and a 19 mm jam nut in front.",
            new[] { "nut AF", "nut t", "flange AF", "flange t", "barrel", "flat", "rear Ø", "rear L" }, NBulk, false),
        new("tnc_bulkhead", HardwareCategory.RfConnectors, HardwareShape.TncBulkhead, "TNC bulkhead jack, jam nut", "7/16-28 UNEF; JAE TNCK001D37",
            "TNC female bulkhead, rear mount with a D-flat 7/16-28 barrel and a 13 mm jam nut in front.",
            new[] { "nut AF", "nut t", "flange AF", "flange t", "barrel", "flat", "rear Ø", "rear L" }, Tnc, false),
    };

    public static HardwarePart? Find(string? idOrName) => string.IsNullOrWhiteSpace(idOrName) ? null
        : Parts.FirstOrDefault(p => string.Equals(p.Id, idOrName.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, idOrName.Trim(), StringComparison.OrdinalIgnoreCase));

    public static IEnumerable<HardwarePart> InCategory(HardwareCategory c) => Parts.Where(p => p.Category == c);
}
