using TarazedCad.Core.Features;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>
/// A hole or thread callout, keyed by body and world axis: the drawing attaches it to circles (and cylinders) of that body
/// lying on the axis whose radius is within [<see cref="MinRadius"/>, <see cref="MaxRadius"/>].
/// </summary>
public sealed record HoleCalloutRecord
{
    /// <summary>Body key, or null for any body (hole features cut whichever bodies they reach).</summary>
    public string? BodyKey { get; init; }
    public required Vec3d AxisOrigin { get; init; }
    public required Vec3d AxisDirection { get; init; }
    public double MinRadius { get; init; }
    public double MaxRadius { get; init; } = double.PositiveInfinity;
    /// <summary>Text of one hole, one entry per line, e.g. "Ø4.5 THRU", "⌴ Ø11.0 ↧ 6.0", "M3x0.5 - 6H ↧ 8.0".</summary>
    public required IReadOnlyList<string> Lines { get; init; }
    /// <summary>Holes this callout stands for ("4X"); 0 = count the matching records of the same group.</summary>
    public int Count { get; init; }
    /// <summary>Records of one group are counted together (e.g. a hole feature's id).</summary>
    public string? Group { get; init; }
    /// <summary>Higher wins when several sources describe the same hole (threads over plain holes).</summary>
    public int Priority { get; init; }
    public string Source { get; init; } = "";
}

/// <summary>
/// Supplies callouts for a design. Register more with <see cref="HoleCallouts.Register(IHoleCalloutSource)"/> (a thread
/// service maps each thread to a record: body key, axis, designation and depth, radius window from minor to major diameter).
/// </summary>
public interface IHoleCalloutSource
{
    IEnumerable<HoleCalloutRecord> Query(CadSession session, DrawingSettings settings);
}

public static class HoleCallouts
{
    private static readonly object Gate = new();
    private static readonly List<IHoleCalloutSource> Sources = new() { new HoleFeatureCallouts(), new ThreadCallouts() };

    public static void Register(IHoleCalloutSource source) { lock (Gate) if (!Sources.Contains(source)) Sources.Add(source); }

    /// <summary>Registers a delegate source, e.g. <c>HoleCallouts.Register(s => ThreadService.Query(s).Select(ToRecord))</c>.</summary>
    public static void Register(Func<CadSession, IEnumerable<HoleCalloutRecord>> source) => Register(new DelegateSource(source));

    private sealed class DelegateSource : IHoleCalloutSource
    {
        private readonly Func<CadSession, IEnumerable<HoleCalloutRecord>> _f;
        public DelegateSource(Func<CadSession, IEnumerable<HoleCalloutRecord>> f) { _f = f; }
        public IEnumerable<HoleCalloutRecord> Query(CadSession session, DrawingSettings settings) => _f(session);
    }

    /// <summary>Every record of every source (a failing source is skipped).</summary>
    public static List<HoleCalloutRecord> All(CadSession session, DrawingSettings settings)
    {
        List<IHoleCalloutSource> sources;
        lock (Gate) sources = Sources.ToList();
        var all = new List<HoleCalloutRecord>();
        foreach (var src in sources)
        {
            try { all.AddRange(src.Query(session, settings)); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException or NullReferenceException) { }
        }
        return all;
    }

    /// <summary>The best record for a circle of <paramref name="radius"/> on <paramref name="bodyKey"/> centred at <paramref name="center"/> with axis <paramref name="axis"/>.</summary>
    public static HoleCalloutRecord? Match(IReadOnlyList<HoleCalloutRecord> records, string bodyKey, Vec3d center, Vec3d axis, double radius)
    {
        var a = axis.Normalized();
        double tol = Math.Max(1e-3, radius * 1e-3);
        // Same body (or any), radius within the record's window, axis parallel (either way)
        // and the circle's centre on the record's axis line; the highest priority wins.
        return records.Where(r =>
                (r.BodyKey == null || r.BodyKey == bodyKey) &&
                radius >= r.MinRadius - tol && radius <= r.MaxRadius + tol &&
                Math.Abs(Math.Abs(Vec3d.Dot(r.AxisDirection.Normalized(), a)) - 1) < 1e-6 &&
                DistanceToAxis(center, r.AxisOrigin, r.AxisDirection.Normalized()) < Math.Max(1e-3, tol))
            .OrderByDescending(r => r.Priority).FirstOrDefault();
    }

    /// <summary>How many holes a record stands for.</summary>
    public static int CountOf(IReadOnlyList<HoleCalloutRecord> records, HoleCalloutRecord r)
    {
        if (r.Count > 0) return r.Count;
        if (r.Group == null) return 1;
        return Math.Max(1, records.Count(x => x.Group == r.Group && x.Lines.SequenceEqual(r.Lines)));
    }

    private static double DistanceToAxis(Vec3d p, Vec3d o, Vec3d d)
    {
        var w = p - o;
        return (w - d * Vec3d.Dot(w, d)).Length;
    }
}

/// <summary>Callouts from Hole features: diameter, THRU or depth, counterbore and countersink.</summary>
internal sealed class HoleFeatureCallouts : IHoleCalloutSource
{
    public IEnumerable<HoleCalloutRecord> Query(CadSession session, DrawingSettings settings)
    {
        var doc = session.Doc;
        var state = session.State;
        for (int i = 0; i < doc.ActiveCount; i++)
        {
            if (doc.Features[i] is not HoleFeature h || h.Suppressed || h.Health is FeatureHealth.Error or FeatureHealth.Suppressed) continue;
            double d;
            try { d = h.TapDiameter() ?? h.Diameter.Value; } catch (FeatureException) { continue; } // clearance/tap drill from the tables
            if (!(d > 0)) continue;
            // Hole positions: the free (unused, non-reference) points of the point
            // sketch plus explicitly picked points; holes go along the sketch's −Z.
            var placements = new List<(Vec3d O, Vec3d D)>();
            if (!string.IsNullOrEmpty(h.PointSketch))
            {
                var skf = doc.FindFeature(h.PointSketch) ?? doc.Features.FirstOrDefault(f => string.Equals(f.Name, h.PointSketch, StringComparison.OrdinalIgnoreCase));
                if (skf != null && state.Sketches.TryGetValue(skf.Id, out var sk))
                {
                    var used = sk.Model.Curves.SelectMany(c => c.PointIds).ToHashSet();
                    foreach (var pt in sk.Model.Points.Where(p => !used.Contains(p.Id) && !p.IsReference))
                        placements.Add((sk.Frame.PointAt(pt.Position), -sk.Frame.ZDir));
                }
            }
            foreach (var p in h.Points)
                if (state.Sketches.TryGetValue(p.SketchId, out var sk) && sk.Model.Exists(p.PointId))
                    placements.Add((sk.Frame.PointAt(sk.Model.Point(p.PointId).Position), -sk.Frame.ZDir));
            if (placements.Count == 0) continue;

            var lines = new List<string>();
            string first = "Ø" + DimFormat.Length(d, settings);
            first += h.Extent == HoleExtent.ThroughAll ? " THRU" : $" {DraftingSymbols.Depth}{DimFormat.Length(h.Depth.Value, settings)}";
            lines.Add(first);
            double maxR = d / 2;
            if (h.Type == HoleType.Counterbore && h.CounterboreDiameter.Value > 0)
            {
                lines.Add($"{DraftingSymbols.Counterbore} Ø{DimFormat.Length(h.CounterboreDiameter.Value, settings)} {DraftingSymbols.Depth}{DimFormat.Length(h.CounterboreDepth.Value, settings)}");
                maxR = Math.Max(maxR, h.CounterboreDiameter.Value / 2);
            }
            else if (h.Type == HoleType.Countersink && h.CountersinkDiameter.Value > 0)
            {
                lines.Add($"{DraftingSymbols.Countersink} Ø{DimFormat.Length(h.CountersinkDiameter.Value, settings)} X {DimFormat.Angle(h.CountersinkAngle.Value, settings)}");
                maxR = Math.Max(maxR, h.CountersinkDiameter.Value / 2);
            }
            foreach (var (o, dir) in placements)
                yield return new HoleCalloutRecord
                {
                    AxisOrigin = o, AxisDirection = dir, MinRadius = d / 2, MaxRadius = maxR, Lines = lines,
                    Count = placements.Count, Group = h.Id, Priority = 10, Source = h.Name,
                };
        }
    }
}

/// <summary>Drafting symbols drawn as strokes (see <see cref="TarazedCad.Drafting.DraftFont"/>).</summary>
public static class DraftingSymbols
{
    public const char Counterbore = TarazedCad.Drafting.DraftFont.Counterbore;
    public const char Countersink = TarazedCad.Drafting.DraftFont.Countersink;
    public const char Depth = TarazedCad.Drafting.DraftFont.Depth;
    public const char Diameter = 'Ø';
}


/// <summary>
/// Thread callouts ("M3x0.5 - 6H ↧ 8.0", "1/4-36 UNS-2B ↧ 6.0") for internal threads — from the Thread feature and
/// tapped holes — keyed by body and thread axis; they win over the plain hole callout of the same hole.
/// </summary>
internal sealed class ThreadCallouts : IHoleCalloutSource
{
    public IEnumerable<HoleCalloutRecord> Query(CadSession session, DrawingSettings settings)
    {
        foreach (var t in Threads.ThreadService.Query(session))
        {
            // Internal threads only. The radius window (minor to major diameter, with
            // margin) catches the tap-drill circle as well as a modelled thread.
            if (!t.Internal) continue;
            yield return new HoleCalloutRecord
            {
                BodyKey = t.BodyKey, AxisOrigin = t.WorldStart, AxisDirection = t.WorldDirection,
                MinRadius = t.MinorDiameter / 2 * 0.9, MaxRadius = t.MajorDiameter / 2 * 1.05,
                Lines = new[] { $"{t.Designation} {DraftingSymbols.Depth}{DimFormat.Length(t.Length, settings)}" },
                Group = t.FeatureId + "|" + t.Designation, Priority = 20, Source = t.Designation,
            };
        }
    }
}
