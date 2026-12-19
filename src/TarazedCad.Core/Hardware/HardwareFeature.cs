using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Features;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Core.Threads;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Hardware;

public enum PemShankCode { Code0, Code1, Code2 }

/// <summary>Placement frames shared by hardware and panel cutouts.</summary>
public static class FacePlacement
{
    /// <summary>
    /// Frame on the plane through <paramref name="point"/> with outward <paramref name="normal"/>: origin = projection of the
    /// world origin, X = to the right when looking at the face from outside with world Z up (Z × n; world X for faces
    /// facing ±Z), Y = n × X. On a front face (normal −Y) X/Y are world X/Z.
    /// </summary>
    public static Frame3d FaceFrame(Vec3d point, Vec3d normal)
    {
        // Origin n·(point·n): the foot of the perpendicular from the world origin onto the plane.
        var n = normal.Normalized();
        var x = Vec3d.Cross(Vec3d.UnitZ, n);
        x = x.Length < 1e-6 ? Vec3d.UnitX : x.Normalized();
        var y = Vec3d.Cross(n, x);
        return new Frame3d(n * Vec3d.Dot(point, n), x, y);
    }

    /// <summary>World frame of a planar body face (see <see cref="FaceFrame"/>).</summary>
    public static Frame3d PlanarFace(EvalContext ctx, BodyTopoRef r)
    {
        var (body, mesh, idx) = ctx.ResolveTopo(r.BodyKey, r.Topo);
        var mf = mesh.Faces[idx];
        if (mf.Kind != SurfaceKind.Plane) throw new FeatureException($"Face {idx} of {ctx.BodyName(body)} is not planar.");
        var n = mf.Direction.IsZero() ? mesh.FaceNormal(idx) : mf.Direction.Normalized();
        var w = ctx.ComponentToWorld(body.ComponentId);
        return FaceFrame(w.TransformPoint(mesh.FaceCentroid(idx)), w.TransformNormal(n).Normalized());
    }
}

/// <summary>
/// A part from the hardware library (screws, nuts, washers, standoffs, PEM inserts, RF bulkhead connectors) built from
/// kernel geometry in its own component. Placement: on planar faces at an offset point, coaxial with a hole or shaft
/// (seated at its open end), at sketch points, or at the origin. Inserted with <c>insert.hardware</c>.
/// </summary>
[Feature("hardware", "Hardware", Category = "Insert", Icon = "hardware", Order = 10, Hidden = true, Description = "Parametric fastener, standoff, PEM insert or RF connector.")]
public sealed class HardwareFeature : Feature, IPropChoices, IDialogNote
{
    private HardwareCategory _category = HardwareCategory.Screws;
    private string _part = "Socket head cap screw ISO 4762";
    private string _size = "M3";

    [Prop("Category", Order = -60)]
    public HardwareCategory Category
    {
        get => _category;
        set
        {
            _category = value;
            if (HardwareCatalog.Find(_part)?.Category != value && HardwareCatalog.InCategory(value).FirstOrDefault() is { } first) SetPart(first);
        }
    }

    [Prop("Part", Order = -59, Description = "Part of the category (id or name).")]
    public string Part
    {
        get => _part;
        set
        {
            var p = HardwareCatalog.Find(value);
            if (p == null) { _part = value; return; }
            SetPart(p);
        }
    }

    [Prop("Size", Order = -58)] public string Size { get => _size; set => _size = value?.Trim() ?? ""; }
    [Prop("Length", Order = -57, Subtype = PropSubtype.Distance, ShowIf = "Category=Screws|Standoffs|PemStuds", Description = "Screws: under the head (countersunk: overall). Standoffs: hex body. Studs: under the head.")]
    public Expr Length { get; set; } = "10 mm";
    [Prop("Shank Code", Order = -56, ShowIf = "Category=PemNuts", Description = "PEM shank length code (0, 1, 2) for the sheet thickness.")]
    public PemShankCode ShankCode { get; set; } = PemShankCode.Code1;
    [Prop("Panel Thickness", Order = -55, Subtype = PropSubtype.Distance, ShowIf = "Category=RfConnectors")] public Expr PanelThickness { get; set; } = "1.6 mm";
    [Prop("Placement", Subtype = PropSubtype.TopoSelection, Order = -50, Description = "Planar faces (point by the offsets), holes or shafts (on the axis). Empty = origin.")]
    public List<BodyTopoRef> Placement { get; set; } = new();
    [Prop("Points", Subtype = PropSubtype.PointSelection, Order = -49, Description = "Sketch points: one part at each, along the sketch normal.")]
    public List<SketchPointRef> Points { get; set; } = new();
    [Prop("Offset X", Subtype = PropSubtype.Distance, Description = "Position on a planar face: right when looking at it.")] public Expr OffsetX { get; set; } = "0 mm";
    [Prop("Offset Y", Subtype = PropSubtype.Distance, Description = "Position on a planar face: up when looking at it.")] public Expr OffsetY { get; set; } = "0 mm";
    [Prop("Rotation", Subtype = PropSubtype.Angle, Description = "About the part axis (e.g. to align a connector D-flat).")] public Expr Rotation { get; set; } = "0 deg";
    [Prop("Elevation", Subtype = PropSubtype.Distance, Description = "Raise the part along its axis (e.g. a screw on a washer).")] public Expr Elevation { get; set; } = "0 mm";
    [Prop("Flip", Description = "Turn the part over on a face; on a hole or shaft, use the other end.")] public bool Flip { get; set; }

    private void SetPart(HardwarePart p)
    {
        _part = p.Name;
        _category = p.Category;
        if (p.Size(_size) == null) _size = DefaultSize(p, _size).Name;
    }

    /// <summary>The size of <paramref name="p"/> nearest a previous choice (keeps M3 when switching screw types).</summary>
    public static HardwareSize DefaultSize(HardwarePart p, string? previous)
    {
        if (p.Size(previous) is { } same) return same;
        var prev = ThreadTables.Find(previous);
        if (prev != null)
        {
            var near = p.Sizes.OrderBy(s => Math.Abs(s.ThreadSize.MajorDiameter - prev.MajorDiameter)).ThenBy(s => s.ThreadSize.IsMetric == prev.IsMetric ? 0 : 1).First();
            return near;
        }
        return p.Sizes.FirstOrDefault(s => s.Name is "M3" or "#4-40" or "4-40") ?? p.Sizes[p.Sizes.Count / 2];
    }

    public HardwarePart ResolvePart() => HardwareCatalog.Find(_part) ?? throw new FeatureException($"Unknown hardware part '{_part}'.");
    public HardwareSize ResolveSize() => ResolvePart().Size(_size) ?? throw new FeatureException($"{_part} has no size '{_size}'. Sizes: {string.Join(", ", ResolvePart().Sizes.Select(s => s.Name))}.");

    public IReadOnlyList<string>? ChoicesFor(string propertyName) => propertyName switch
    {
        nameof(Part) => HardwareCatalog.InCategory(Category).Select(p => p.Name).ToList(),
        nameof(Size) => HardwareCatalog.Find(_part)?.Sizes.Select(s => s.Name).ToList(),
        _ => null,
    };

    [JsonIgnore]
    public string? DialogNote
    {
        get
        {
            var p = HardwareCatalog.Find(_part);
            if (p == null) return $"Unknown part '{_part}'.";
            var s = p.Size(_size);
            var dims = s == null ? "" : " " + string.Join(", ", p.DimNames.Zip(s.D, (n, v) => $"{n} {v:0.###}")) + " mm.";
            return $"{p.Description} [{p.Standard}]{dims}";
        }
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Placement = selection.OfKind(SelKind.Face).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        Points = selection.OfKind(SelKind.SketchPoint).Select(s => new SketchPointRef(s.Key, s.Index)).ToList();
        // A planar face: start at its centre.
        if (Placement.FirstOrDefault() is { } f && state.Body(f.BodyKey) is { } b && !f.Topo.HintDir.IsZero() && b.CachedMesh is { } mesh
            && f.Topo.Index < mesh.Faces.Count && mesh.Faces[f.Topo.Index].Kind == SurfaceKind.Plane)
        {
            // The face where the evaluation shows it: joint placements included.
            var w = EvalContext.ComponentToWorld(doc, state, b.ComponentId);
            var frame = FacePlacement.FaceFrame(w.TransformPoint(f.Topo.Hint), w.TransformNormal(f.Topo.HintDir).Normalized());
            var uv = frame.ToLocal(w.TransformPoint(f.Topo.Hint));
            OffsetX = new Expr($"{Fmt(uv.X)} mm", OffsetX.ParamName);
            OffsetY = new Expr($"{Fmt(uv.Y)} mm", OffsetY.ParamName);
        }
        return Placement.Count > 0 || Points.Count > 0;
    }

    private static string Fmt(double v) => Math.Round(v, 4).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public override IEnumerable<string> OwnedComponents() => ComponentId != "root" ? new[] { ComponentId } : Array.Empty<string>();

    /// <summary>Hardware goes into a new component of its own (the parent is the feature's component, normally the root).</summary>
    public override void OnInserted(Document doc)
    {
        base.OnInserted(doc);
        if (doc.Components.Any(c => c.Id == ComponentId && c.ParentId != null && c.Name.StartsWith("Hardware", StringComparison.Ordinal))) return;
        var parent = doc.FindComponent(ComponentId) ?? doc.Root;
        var c = new ComponentData { Id = IdGen.New("c"), Name = doc.NextName("Hardware"), ParentId = parent.Id };
        doc.Components.Add(c);
        ComponentId = c.Id;
    }

    /// <summary>Names the component after the part when the command is committed ("ISO 4762 M3x10").</summary>
    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        if (doc.FindComponent(ComponentId) is { } c && HardwareCatalog.Find(_part) is { } p)
        {
            var len = p.HasLength && !double.IsNaN(Length.Value) ? "x" + HardwareBuilder.FormatLength(Length.Value, p.Size(_size)?.ThreadSize.IsMetric ?? true) : "";
            var n = Placement.Count + Points.Count;
            // Fasteners by standard ("ISO 4762 M3x10"); standoffs, PEM parts and connectors by name.
            var label = p.Category is HardwareCategory.Screws or HardwareCategory.Nuts or HardwareCategory.Washers ? $"{p.Standard} {_size}{len}"
                : p.Category == HardwareCategory.RfConnectors ? p.Name.Split(',')[0] : $"{p.Name} {_size}{len}";
            c.Name = $"{(n > 1 ? $"{n}× " : "")}{label}";
        }
    }

    public override string Summary() => $"{_part} {_size}";

    /// <summary>World placement matrices (part Z = axis, z = 0 = seating plane).</summary>
    public List<Mat4d> Placements(EvalContext ctx)
    {
        var list = new List<Mat4d>();
        double rot = ctx.Angle(Rotation, "Rotation"), elev = ctx.Length(Elevation, "Elevation");
        // Part → world matrix: Z = the part axis, X = the hint made square to Z, Y = Z × X. In part coordinates the
        // part is first turned over if asked (half turn about X), raised by Elevation along Z, then turned by Rotation
        // about Z.
        Mat4d Finish(Vec3d origin, Vec3d x, Vec3d z, bool flipOver)
        {
            z = z.Normalized();
            x = (x - z * Vec3d.Dot(x, z)).Normalized();
            if (x.IsZero()) x = z.AnyPerpendicular().Normalized();
            var m = Mat4d.FromBasis(origin, x, Vec3d.Cross(z, x), z) * Mat4d.Rotate(Vec3d.UnitZ, rot) * Mat4d.Translate(0, 0, elev);
            return flipOver ? m * Mat4d.Rotate(Vec3d.UnitX, Math.PI) : m;
        }
        foreach (var r in Placement)
        {
            var body = ctx.Body(r.BodyKey);
            var mesh = ctx.MeshOf(body);
            var w = ctx.ComponentToWorld(body.ComponentId);
            var idx = TopoResolver.Resolve(mesh, r.Topo);
            if (idx >= 0 && idx < mesh.Faces.Count && mesh.Faces[idx].Kind == SurfaceKind.Plane)
            {
                var f = FacePlacement.PlanarFace(ctx, r);
                list.Add(Finish(f.PointAt(ctx.Length(OffsetX, "Offset X"), ctx.Length(OffsetY, "Offset Y")), f.XDir, f.ZDir, Flip));
                continue;
            }
            var ci = ThreadGeometry.ResolveCylinder(mesh, r.Topo);
            var cyl = ci >= 0 ? ThreadGeometry.Analyze(mesh, ci) : null;
            if (cyl == null) throw new FeatureException($"A placement face of {ctx.BodyName(body)} is neither planar nor cylindrical, or can no longer be found.");
            // Holes: seat at the open end (both open: the higher one). Shafts: at the base (the closed end), facing along the shaft.
            bool atMin;
            if (cyl.Internal)
                atMin = cyl.OpenAtMin != cyl.OpenAtMax ? cyl.OpenAtMin : HigherIsMin(w.TransformVector(cyl.AxisDir));
            else
                atMin = cyl.OpenAtMin != cyl.OpenAtMax ? !cyl.OpenAtMin : !HigherIsMin(w.TransformVector(cyl.AxisDir));
            if (Flip) atMin = !atMin;
            // Part Z points out of a hole at the seating end (the head sits outside), and along a shaft away from its
            // base (a nut or standoff threads onto it).
            var p = cyl.PointAt(atMin ? cyl.TMin : cyl.TMax);
            var outward = cyl.Internal ? (atMin ? -cyl.AxisDir : cyl.AxisDir) : (atMin ? cyl.AxisDir : -cyl.AxisDir);
            var zw = w.TransformVector(outward).Normalized();
            list.Add(Finish(w.TransformPoint(p), Vec3d.Cross(Vec3d.UnitZ, zw).IsZero(1e-6) ? Vec3d.UnitX : Vec3d.Cross(Vec3d.UnitZ, zw), zw, false));
        }
        foreach (var pt in Points)
        {
            var sk = ctx.Sketch(pt.SketchId);
            if (!sk.Model.Exists(pt.PointId)) throw new FeatureException("A placement point was deleted.");
            list.Add(Finish(sk.Frame.PointAt(sk.Model.Point(pt.PointId).Position), sk.Frame.XDir, sk.Frame.ZDir, Flip));
        }
        if (list.Count == 0) list.Add(Finish(Vec3d.Zero, Vec3d.UnitX, Vec3d.UnitZ, Flip));
        return list;
    }

    /// <summary>True when the min end of an axis with world direction <paramref name="d"/> is the higher one (+Z, then +Y, +X).</summary>
    private static bool HigherIsMin(Vec3d d)
    {
        var key = Math.Abs(d.Z) > 1e-6 ? d.Z : Math.Abs(d.Y) > 1e-6 ? d.Y : d.X;
        return key < 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var part = ResolvePart();
        var size = ResolveSize();
        double length = part.HasLength ? ctx.Length(Length, "Length") : 0;
        if (part.HasLength && length <= 0) throw new FeatureException("Length must be positive.");
        double panel = part.Category == HardwareCategory.RfConnectors ? ctx.Length(PanelThickness, "Panel thickness") : 0;
        if (part.Category == HardwareCategory.RfConnectors && panel <= 0) throw new FeatureException("Panel thickness must be positive.");
        // The part is built once in part coordinates, then copied to every placement (part → world → the hardware
        // component's coordinates); its cosmetic threads are recorded on the placed copies.
        var model = HardwareBuilder.Build(ctx.Kernel, part, size, length, (int)ShankCode, panel);
        var toLocal = ctx.ComponentToWorld(ComponentId).Inverse();
        foreach (var placement in Placements(ctx))
        {
            var m = toLocal * placement;
            var keys = new List<string>();
            foreach (var (shape, name, color) in model.Bodies)
                keys.Add(ctx.AddBody(m.IsIdentity ? shape : ctx.Kernel.Transform(shape, m), ComponentId, color: color, name: name).Key);
            foreach (var t in model.Threads)
                ctx.State.Threads.Add(new ThreadRecord
                {
                    BodyKey = keys[t.Body], FeatureId = Id, Size = t.Size, ThreadClass = ThreadTables.DefaultClass(t.Size.Standard, t.Internal),
                    Internal = t.Internal, Origin = m.TransformPoint(t.Origin), Direction = m.TransformVector(t.Direction).Normalized(),
                    Length = t.Length, FaceRadius = t.Radius,
                });
        }
    }
}

/// <summary>
/// Inserts a part from the hardware library: <c>ops.insert.hardware(part="shcs_iso4762", size="M3", length="12 mm")</c>.
/// Selected planar faces, holes, shafts or sketch points place it; otherwise it lands at the origin. Interactive use
/// opens the part browser (category → part → size with a description) as a feature dialog.
/// (An operator is a named, undoable command, as in Blender; Poll is its check whether it can run right now.)
/// </summary>
[Operator("insert.hardware", "Hardware...", Description = "Insert a screw, nut, washer, standoff, PEM insert or RF bulkhead connector from the hardware library onto the selected faces, holes or points.", Icon = "hardware")]
public sealed class InsertHardwareOp : Operator, IArgumentSink
{
    private Dictionary<string, object?> _args = new();
    private HardwareFeature? _created;

    public void ApplyArgs(IReadOnlyDictionary<string, object?> args) => _args = new Dictionary<string, object?>(args, StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, object?> RecordedArgs => _created != null ? Rna.Rna.Snapshot(_created) : _args;

    public override bool Poll(OpContext ctx) { PollMessage = "Finish the sketch first."; return ctx.Session.ActiveSketchId == null; }

    private HardwareFeature Make(OpContext ctx)
    {
        var f = new HardwareFeature();
        bool placed = _args.Keys.Any(k => k.Contains("placement", StringComparison.OrdinalIgnoreCase) || k.Contains("point", StringComparison.OrdinalIgnoreCase));
        if (!placed) f.InitFromSelection(ctx.Selection, ctx.Session.State, ctx.Doc);
        // Category, part and size first so the cascade does not overwrite the others.
        foreach (var key in new[] { "category", "part", "size" })
            if (_args.TryGetValue(key, out var v)) Rna.Rna.Apply(f, new Dictionary<string, object?> { [key] = v });
        var first = new HashSet<string>(new[] { "category", "part", "size" }, StringComparer.OrdinalIgnoreCase);
        Rna.Rna.Apply(f, _args.Where(kv => !first.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
        if (!_args.ContainsKey("length") && f.ResolvePart().Size(f.Size) is { DefaultLength: > 0 } s)
            f.Length = new Expr($"{Math.Round(s.DefaultLength, 4).ToString(System.Globalization.CultureInfo.InvariantCulture)} mm");
        return f;
    }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (ctx.Ui == null) return Execute(ctx);
        try { _created = Make(ctx); }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or FeatureException) { return Fail(ctx, e.Message); }
        ctx.Session.BeginFeatureEdit(_created, isNew: true);
        return OpStatus.RunningModal;
    }

    public override OpStatus Execute(OpContext ctx)
    {
        HardwareFeature f;
        try { f = _created ?? Make(ctx); }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or FeatureException) { return Fail(ctx, e.Message); }
        _created = f;
        ctx.Doc.InsertFeature(f);
        // The part's component is named after the part and its length ("ISO 4762 M3x10") when the command is
        // committed, so the length has to be a number by then. It used to get one from a recompute of the whole
        // design made only for that, before the recompute that counts; it is worked out here instead, from the
        // design's parameters as they stand, and the design is recomputed once.
        if (double.IsNaN(f.Length.Value) && ctx.Session.Result is { } result)
        {
            try { f.Length.Value = result.Parameters.Evaluate(f.Length.Text, UnitKind.Length); }
            catch (ExpressionException) { }   // the recompute reports it, with the feature's name
        }
        f.OnCreated(ctx.Doc);
        ctx.Session.Recompute();
        if (f.Health == FeatureHealth.Error) return Fail(ctx, $"{f.Name}: {f.HealthMessage}");
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Insert Hardware";
}
