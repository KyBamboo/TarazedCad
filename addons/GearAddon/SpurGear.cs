using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Registry;
using TarazedCad.Core.Rna;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace GearAddon;

/// <summary>
/// Example add-on feature: an involute spur gear. This one class is all it takes to add a tool —
/// the registry gives it an operator (feature.spur_gear), a toolbar button, a dialog with live preview,
/// model parameters, a timeline entry, undo and journaling.
/// </summary>
[Feature("spur_gear", "Spur Gear", Category = "Create", Icon = "pattern_circ", Order = 90,
    Description = "Involute spur gear from module, tooth count and pressure angle.")]
public sealed class SpurGearFeature : Feature
{
    [Prop("Plane", Subtype = PropSubtype.PlaneSelection)] public PlaneRef Plane { get; set; } = PlaneRef.XY;
    [Prop("Module", Subtype = PropSubtype.Distance)] public Expr Module { get; set; } = "2 mm";
    [Prop("Teeth", Subtype = PropSubtype.Count)] public Expr Teeth { get; set; } = "24";
    [Prop("Pressure Angle", Subtype = PropSubtype.Angle)] public Expr PressureAngle { get; set; } = "20 deg";
    [Prop("Thickness", Subtype = PropSubtype.Distance)] public Expr Thickness { get; set; } = "8 mm";
    [Prop("Bore Diameter", Subtype = PropSubtype.Distance)] public Expr Bore { get; set; } = "8 mm";
    [Prop("Operation")] public FeatureOperation Operation { get; set; } = FeatureOperation.NewBody;

    public override void Evaluate(EvalContext ctx)
    {
        double m = ctx.Length(Module), alpha = ctx.Angle(PressureAngle), t = ctx.Length(Thickness), bore = ctx.Length(Bore);
        int z = ctx.Count(Teeth);
        if (z < 6) throw new FeatureException("A spur gear needs at least 6 teeth.");
        // Standard proportions (module m in mm, z teeth): pitch radius m·z/2, base radius rp·cos α (where the involute
        // starts), tip radius rp + m (addendum m), root radius rp − 1.25·m (dedendum 1.25 m), kept at least 0.6·rb.
        double rp = m * z / 2, rb = rp * Math.Cos(alpha), ra = rp + m, rf = Math.Max(rp - 1.25 * m, rb * 0.6);
        if (bore / 2 >= rf * 0.9) throw new FeatureException("Bore is larger than the root circle.");

        // One involute flank in polar form, mirrored for each tooth.
        double Inv(double a) => Math.Tan(a) - a;
        // inv α = tan α − α is the polar angle the involute gains between the base
        // circle and the radius where its pressure angle is α. A tooth spans π/z at the
        // pitch circle, so π/(2z) + inv α is the tooth's half-angle at the base circle.
        double halfToothAtPitch = Math.PI / (2 * z) + Inv(alpha);
        var flank = new List<Vec2d>();
        const int n = 10;
        for (int i = 0; i <= n; i++)
        {
            // Flank points from the base circle (or the root circle, if larger) to the tip: at radius r the pressure
            // angle is acos(rb / r), and the flank's polar angle is the base half-angle minus its involute function.
            var r = Math.Max(rb, rf) + (ra - Math.Max(rb, rf)) * i / n;
            var a = Math.Acos(Math.Clamp(rb / r, -1, 1));
            flank.Add(Vec2d.FromAngle(halfToothAtPitch - Inv(a), r));
        }
        var outline = new List<Vec2d>();
        for (int k = 0; k < z; k++)
        {
            var rot = k * 2 * Math.PI / z;
            // Per tooth, counter-clockwise: middle of the preceding gap on the root
            // circle, the root below the first flank, that flank up to the tip, the other
            // flank down, the root below it (root arcs are approximated by chords).
            var root0 = Vec2d.FromAngle(rot - Math.PI / z, rf);
            outline.Add(root0);
            outline.Add(Vec2d.FromAngle(rot - halfToothAtPitch, rf));
            foreach (var p in flank) outline.Add(new Vec2d(p.X, -p.Y).Rotate(rot));          // lower flank, base → tip
            foreach (var p in flank.AsEnumerable().Reverse()) outline.Add(p.Rotate(rot));       // upper flank, tip → base
            outline.Add(Vec2d.FromAngle(rot + halfToothAtPitch, rf));
        }
        var segs = new List<Curve2d>();
        for (int i = 0; i < outline.Count; i++)
        {
            var a = outline[i]; var b = outline[(i + 1) % outline.Count];
            if (!a.ApproxEquals(b, 1e-9)) segs.Add(new LineSeg2d(a, b));
        }
        // The bore is a hole loop (reversed, i.e. clockwise) of the gear's region.
        var holes = bore > 0 ? new List<Loop2d> { Loop2d.Circle(Vec2d.Zero, bore / 2).Reversed() } : new List<Loop2d>();
        var region = new Region2d(new Loop2d(segs), holes).Normalized();
        var profile = new PlanarProfile(ctx.ResolvePlane(Plane), region);
        ctx.ApplyOperation(ctx.Kernel.Extrude(profile, 0, t), Operation);
    }

    public override string Summary() => $"Spur gear z={Teeth.Text}, m={Module.Text}";
}

/// <summary>Add-on entry point: registers UI placement for the feature.</summary>
public sealed class GearAddonEntry : IAddon
{
    public string Name => "Spur Gear";
    public string Description => "Spur gears: an involute spur gear generator in CREATE.";

    public void Register(AddonContext context)
    {
        context.AddToolbarButton("Design", "CREATE", "feature.spur_gear");
        context.AddMenuItem("create", MenuItem.Op("feature.spur_gear"));
        context.AddShortcut("Shift+G", "feature.spur_gear");
    }
}

/// <summary>Example add-on operator (shows the plain operator API).</summary>
[Operator("gear.report", "Gear Report", Description = "Report pitch, base and tip diameters of every spur gear.", Flags = OpFlags.Register)]
public sealed class GearReportOp : Operator
{
    public override OpStatus Execute(OpContext ctx)
    {
        foreach (var g in ctx.Doc.Features.OfType<SpurGearFeature>())
        {
            var m = g.Module.Value; var z = g.Teeth.Value; var a = g.PressureAngle.Value;
            // Pitch Ø = m·z, base Ø = m·z·cos α, tip Ø = m·(z + 2).
            ctx.Report(ReportLevel.Info, $"{g.Name}: pitch Ø{m * z:F2} mm, base Ø{m * z * Math.Cos(a):F2} mm, tip Ø{m * (z + 2):F2} mm");
        }
        return OpStatus.Finished;
    }
}
