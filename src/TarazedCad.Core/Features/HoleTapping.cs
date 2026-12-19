using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Threads;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

/// <summary>Fusion's "Hole Tap Type": plain diameter, fastener clearance hole or tapped hole.</summary>
public enum HoleTap { Simple, Clearance, Tapped }

/// <summary>
/// Tapped and clearance holes. Tapped: the hole is drilled at the tap drill of the chosen thread (ISO 2306 / unified
/// drill tables) and gets a cosmetic or modelled internal thread. Clearance: the diameter comes from ISO 273
/// (metric) or ASME B18.2.8 (inch) for the chosen fit.
/// </summary>
public sealed partial class HoleFeature : IPropChoices, IDialogNote
{
    [Prop("Hole Tap Type", Order = -20)] public HoleTap Tap { get; set; } = HoleTap.Simple;
    [Prop("Thread Type", Order = -19, ShowIf = "Tap=Clearance|Tapped")] public ThreadStandard ThreadStandard { get; set; } = ThreadStandard.MetricCoarse;
    [Prop("Size", Order = -18, ShowIf = "Tap=Clearance|Tapped", Description = "Fastener / thread size, e.g. M3x0.5, #4-40, 1/4-36.")]
    public string TapSize { get; set; } = "M3x0.5";
    [Prop("Fit", Order = -17, ShowIf = "Tap=Clearance", Description = "ISO 273 fine/medium/coarse; ASME B18.2.8 close/normal/loose.")]
    public ClearanceFit Fit { get; set; } = ClearanceFit.Normal;
    [Prop("Class", Order = -16, ShowIf = "Tap=Tapped")] public string ThreadClass { get; set; } = ThreadFeature.Auto;
    [Prop("Modeled Thread", Order = 1, ShowIf = "Tap=Tapped", Description = "Cut true helical thread geometry instead of a cosmetic thread.")]
    public bool ThreadModeled { get; set; }
    [Prop("Full Thread Depth", Order = 2, ShowIf = "Tap=Tapped")] public bool ThreadFullDepth { get; set; } = true;
    [Prop("Thread Depth", Order = 3, Subtype = PropSubtype.Distance, ShowIf = "Tap=Tapped&!ThreadFullDepth")] public Expr ThreadDepth { get; set; } = "6 mm";

    /// <summary>The thread size of a tapped or clearance hole.</summary>
    public ThreadSize? TapThreadSize() => Tap == HoleTap.Simple ? null : ThreadTables.Find(TapSize, ThreadStandard) ?? ThreadTables.Find(TapSize);

    /// <summary>Drill diameter from the tables (tap drill or clearance), or null for a simple hole.</summary>
    public double? TapDiameter()
    {
        if (Tap == HoleTap.Simple) return null;
        var size = TapThreadSize() ?? throw new FeatureException($"Unknown {ThreadStandard} size '{TapSize}'.");
        if (Tap == HoleTap.Tapped) return size.TapDrill;
        return ThreadTables.ClearanceHole(size, Fit) ?? throw new FeatureException($"There is no clearance hole table entry for {size.Name}.");
    }

    public IReadOnlyList<string>? ChoicesFor(string propertyName) => propertyName switch
    {
        nameof(TapSize) => ThreadTables.Names(ThreadStandard),
        nameof(ThreadClass) => ThreadTables.Classes(ThreadStandard, true).Prepend(ThreadFeature.Auto).ToList(),
        _ => null,
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string? DialogNote
    {
        get
        {
            if (Tap == HoleTap.Simple) return null;
            var s = TapThreadSize();
            if (s == null) return $"Unknown {ThreadStandard} size '{TapSize}'.";
            if (Tap == HoleTap.Tapped) return $"{ThreadTables.Designation(s, ThreadClass == ThreadFeature.Auto ? null : ThreadClass, true)}: tap drill {s.TapDrillLabel} ({s.TapDrillSource}).";
            var c = ThreadTables.ClearanceHole(s, Fit);
            return c is { } v ? $"{s.Nominal} {Fit.ToString().ToLowerInvariant()} clearance hole Ø{v:0.###} mm ({(s.IsMetric ? "ISO 273" : "ASME B18.2.8")})." : $"No clearance hole entry for {s.Name}.";
        }
    }

    /// <summary>Adds the thread of a tapped hole to the cylindrical face each placement drilled.</summary>
    private void ApplyTapping(EvalContext ctx, IReadOnlyList<string> cutBodies, IReadOnlyList<(Vec3d Origin, Vec3d Dir)> placements, double drill)
    {
        if (Tap != HoleTap.Tapped) return;
        var size = TapThreadSize()!;
        double depth = ThreadFullDepth ? 0 : ctx.Length(ThreadDepth, "Thread depth");
        if (!ThreadFullDepth && depth <= 0) throw new FeatureException("Thread depth must be positive.");
        var cls = string.IsNullOrWhiteSpace(ThreadClass) || ThreadClass == ThreadFeature.Auto ? null : ThreadClass;
        int missing = 0;
        foreach (var (origin, dir) in placements)
        {
            bool done = false;
            // Find the drilled bore in the cut body's new tessellation: a cylinder of the drill radius (relative
            // tolerance 1e-3) whose axis is parallel to the drilling direction and passes within 1e-3·drill of the hole
            // centre; of several (e.g. coaxial counterbore steps of equal radius) the one nearest the centre.
            foreach (var key in cutBodies.Distinct())
            {
                var body = ctx.State.Body(key);
                if (body?.Shape == null) continue;
                var toLocal = ctx.ComponentToWorld(body.ComponentId).Inverse();
                var o = toLocal.TransformPoint(origin);
                var d = toLocal.TransformVector(dir).Normalized();
                var mesh = ctx.MeshOf(body);
                int face = -1; double best = double.MaxValue;
                for (int f = 0; f < mesh.Faces.Count; f++)
                {
                    var mf = mesh.Faces[f];
                    if (mf.Kind != SurfaceKind.Cylinder || Math.Abs(mf.Radius - drill / 2) > 1e-3 * Math.Max(1, drill)) continue;
                    if (Math.Abs(Math.Abs(Vec3d.Dot(mf.Direction.Normalized(), d)) - 1) > 1e-6) continue;
                    var off = o - mf.Origin;
                    var axial = Vec3d.Dot(off, d);
                    if ((off - d * axial).Length > 1e-3 * Math.Max(1, drill)) continue;
                    var dist = Vec3d.Distance(mesh.FaceCentroid(f), o);
                    if (dist < best) { best = dist; face = f; }
                }
                if (face < 0) continue;
                var cyl = ThreadGeometry.Analyze(mesh, face);
                if (cyl == null) continue;
                // StartNear = the hole's entry point (component coordinates), so the thread starts at the top of the
                // hole.
                ThreadGeometry.Apply(ctx, key, cyl, new ThreadRequest
                {
                    Size = size, ThreadClass = cls, Internal = true, Modeled = ThreadModeled,
                    FullLength = ThreadFullDepth, Length = depth, StartNear = o,
                });
                done = true;
                break;
            }
            if (!done) missing++;
        }
        if (missing > 0) ctx.Warning($"{missing} tapped hole(s) did not cut any body; no thread was added there.");
    }
}
