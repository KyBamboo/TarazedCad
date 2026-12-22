using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Expressions;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Sheet;
using TarazedCad.Geometry;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Features;

// Sheet metal, the second set of tools: Contour Flange (a sheet from a side view), Hem (an edge folded right back),
// Bend (an existing plate folded along a sketch line), and Unfold / Refold (lay the part flat in the timeline, cut
// it, fold it back). They build on the same record as Flange and Edge Flange (Sheet/SheetModel.cs): plates are true
// planes, bends true cylinders, and every flat length comes from the bend allowance, angle x (R + K x thickness).

/// <summary>How far a contour flange runs from its sketch.</summary>
public enum SheetLengthMode
{
    /// <summary>All of the length to one side of the sketch.</summary>
    OneSide,
    /// <summary>Half of the length to each side.</summary>
    Symmetric,
}

[Feature("sheet_contour_flange", "Contour Flange", Category = "Sheet Metal", Icon = "sheet_contour_flange", Order = 15,
    Description = "A sheet metal part from its side view: an open chain of straight sketch lines, each line a plate and each corner a bend.")]
public sealed class SheetContourFlangeFeature : Feature, ISheetRuleUser, IPropChoices, IPropChoiceEditor
{
    [Prop("Side View", Subtype = PropSubtype.PathSelection, Order = -50, Description = "Straight sketch lines joined end to end, not closed: the part seen from the side. Each line is a plate, each corner a bend. The longest line is the plate the part lies on when it is laid flat.")]
    public PathRef Path { get; set; } = new();

    [Prop("Rule", Description = "The sheet metal rule this is made by (thickness, bend radius, K-factor): one of the design's rules. The button beside it opens the rules to change them. (In a script an empty name stands for the design's first rule.)")]
    public string Rule { get; set; } = "";

    // The Rule field is never empty and is a list: the design gets its starting rules the moment the tool is started,
    // and a tool that names no rule names the first. The names are noted each time the inputs are looked at, for the
    // dialog's list (which is asked without the design).
    private IReadOnlyList<string> _ruleNames = Array.Empty<string>();
    public IReadOnlyList<string>? ChoicesFor(string propertyName) => propertyName == nameof(Rule) && _ruleNames.Count > 0 ? _ruleNames : null;
    public (string Operator, string Argument, string Tip)? ChoiceEditor(string propertyName) => propertyName == nameof(Rule) ? ("sheet.rule", "name", "Sheet metal rules: change this rule, add or remove rules") : null;
    public override bool OnInputs(Document doc, EvalState before, InputsEvent what)
    {
        bool changed = SheetRules.Give(doc, this);
        _ruleNames = doc.SheetMetalRules.Select(r => r.Name).ToList();
        return changed;
    }

    [Prop("Length", Subtype = PropSubtype.Distance, Description = "How long the part is, square to the sketch.")]
    public Expr Length { get; set; } = "50 mm";

    [Prop("Direction", Description = "All of the length to one side of the sketch, or half to each side.")]
    [JsonConverter(typeof(LenientEnum<SheetLengthMode>))] public SheetLengthMode Extent { get; set; } = SheetLengthMode.OneSide;

    [Prop("Flip Direction", ShowIf = "Extent=OneSide", Description = "Run the length to the other side of the sketch.")]
    public bool FlipDirection { get; set; }

    [Prop("Thickness Side", Description = "Which side of the drawn lines the metal goes to. Side 1: the left of the chain, going from its first line to its last.")]
    [JsonConverter(typeof(LenientEnum<SheetSide>))] public SheetSide Side { get; set; } = SheetSide.Side1;

    [Prop("Rule's Bend Radius", Description = "Use the inside bend radius of the sheet metal rule at every corner.")] public bool RuleRadius { get; set; } = true;
    [Prop("Bend Radius", Subtype = PropSubtype.Distance, ShowIf = "!RuleRadius", Description = "The inside radius of every bend.")] public Expr BendRadius { get; set; } = "2 mm";

    /// <summary>Settings of older designs that are not used now, kept as read.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }

    public override string? MissingInput() => Path.SketchId == null || Path.CurveIds.Count == 0 ? "Select the sketch lines of the side view (an open chain of straight lines)." : null;

    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        SheetRules.Ensure(doc);
        if (Path.SketchId != null) doc.HiddenItems.Add(Path.SketchId);
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        if (SheetForm.PathFrom(selection, state) is { } path) Path = path;
        return Path.SketchId != null;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var rule = SheetRules.Resolve(SheetRules.Find(ctx.Doc, Rule), ctx.Parameters);
        if (Path.SketchId == null || Path.CurveIds.Count == 0) throw new FeatureException("Select the sketch lines of the side view.");
        var sk = ctx.Sketch(Path.SketchId);
        var curves = Path.CurveIds.Where(sk.Model.IsCurve).Select(id => sk.Model.ToCurve2d(id)).ToList();
        if (curves.Count == 0) throw new FeatureException("The side view's lines were deleted from their sketch.");
        if (curves.Any(c => c is not LineSeg2d))
            throw new FeatureException("A contour flange is drawn with straight lines only: each line is a plate and each corner becomes a bend of the rule's radius. (An arc in the side view is not taken: draw the two lines to their sharp corner.)");
        double T = rule.Thickness;
        double R = RuleRadius ? rule.BendRadius : ctx.Length(BendRadius, "Bend Radius");
        if (!(R > 0)) throw new FeatureException("The bend radius must be more than 0.");
        double length = ctx.Length(Length, "Length");
        if (!(length > 1e-6)) throw new FeatureException("The length must be more than 0.");

        // ---- the chain: its corner points in order ----
        var pts = SheetForm.Chain(curves.Cast<LineSeg2d>().ToList())
            ?? throw new FeatureException("The side view must be ONE chain of lines joined end to end (no branches, no gaps).");
        if (pts.Count >= 3 && Vec2d.Distance(pts[0], pts[^1]) < 1e-6)
            throw new FeatureException("The side view is a closed outline. A closed outline is a plate seen from above: use Flange. A contour flange is an open chain seen from the side.");
        // Two lines in one straight line are one plate.
        for (int i = pts.Count - 2; i >= 1; i--)
            if (Math.Abs(Vec2d.Cross((pts[i] - pts[i - 1]).Normalized(), (pts[i + 1] - pts[i]).Normalized())) < 1e-9 && Vec2d.Dot(pts[i] - pts[i - 1], pts[i + 1] - pts[i]) > 0) pts.RemoveAt(i);
        int n = pts.Count - 1;   // plates
        double s = Side == SheetSide.Side1 ? 1 : -1;   // the metal lies to the left (+1) or right (-1) of the chain
        var dir = new Vec2d[n];
        var len = new double[n];
        for (int i = 0; i < n; i++) { len[i] = Vec2d.Distance(pts[i], pts[i + 1]); dir[i] = (pts[i + 1] - pts[i]) / len[i]; }
        static Vec2d Left(Vec2d d) => new(-d.Y, d.X);
        // Each corner: how far it turns (left is positive), the radius of the drawn face there, and how much of each
        // line the bend takes. The drawn line is the OUTSIDE of a bend that turns toward the metal's side.
        var turn = new double[n + 1];
        var drawnRadius = new double[n + 1];
        var take = new double[n + 1];
        for (int j = 1; j < n; j++)
        {
            turn[j] = Math.Atan2(Vec2d.Cross(dir[j - 1], dir[j]), Vec2d.Dot(dir[j - 1], dir[j]));
            double a = Math.Abs(turn[j]);
            if (a > 179 * Math.PI / 180 + 1e-12) throw new FeatureException($"Corner {j} of the side view turns back by more than 179 degrees. (A fold right back on itself is a Hem.)");
            if (a < Math.PI / 180 - 1e-12) throw new FeatureException($"Corner {j} of the side view turns by less than 1 degree: draw the two lines as one.");
            drawnRadius[j] = s * Math.Sign(turn[j]) > 0 ? R + T : R;
            take[j] = drawnRadius[j] * Math.Tan(a / 2);
        }
        var flat = new double[n];
        for (int i = 0; i < n; i++)
        {
            flat[i] = len[i] - take[i] - take[i + 1];
            if (flat[i] < 1e-6)
                throw new FeatureException($"Line {i + 1} of the side view ({len[i]:0.###} mm) is too short for the bend{(take[i] > 0 && take[i + 1] > 0 ? "s" : "")} at its end{(take[i] > 0 && take[i + 1] > 0 ? "s" : "")} ({take[i] + take[i + 1]:0.###} mm at this radius and thickness). Make it longer or the bend radius smaller.");
        }

        // ---- the cross-section: along the drawn face, across the end, back along the other face ----
        var a0 = new Vec2d[n]; var b0 = new Vec2d[n]; var a1 = new Vec2d[n]; var b1 = new Vec2d[n];
        var centre = new Vec2d[n + 1];
        for (int i = 0; i < n; i++)
        {
            a0[i] = pts[i] + dir[i] * take[i]; b0[i] = pts[i + 1] - dir[i] * take[i + 1];
            a1[i] = a0[i] + Left(dir[i]) * (s * T); b1[i] = b0[i] + Left(dir[i]) * (s * T);
        }
        for (int j = 1; j < n; j++) centre[j] = b0[j - 1] + Left(dir[j - 1]) * (Math.Sign(turn[j]) * drawnRadius[j]);
        static double AngleOf(Vec2d v) => Math.Atan2(v.Y, v.X);
        var outline = new List<Curve2d>();
        for (int i = 0; i < n; i++)
        {
            outline.Add(new LineSeg2d(a0[i], b0[i]));
            if (i < n - 1) outline.Add(new ArcSeg2d(centre[i + 1], drawnRadius[i + 1], AngleOf(b0[i] - centre[i + 1]), turn[i + 1]));
        }
        outline.Add(new LineSeg2d(b0[n - 1], b1[n - 1]));
        for (int i = n - 1; i >= 0; i--)
        {
            outline.Add(new LineSeg2d(b1[i], a1[i]));
            if (i > 0) outline.Add(new ArcSeg2d(centre[i], drawnRadius[i] > R + T / 2 ? R : R + T, AngleOf(a1[i] - centre[i]), -turn[i]));
        }
        outline.Add(new LineSeg2d(a1[0], a0[0]));
        var loop = new Loop2d(outline);
        if (!loop.IsCounterClockwise) loop = loop.Reversed();

        double z0 = Extent == SheetLengthMode.Symmetric ? -length / 2 : FlipDirection ? -length : 0, z1 = z0 + length;
        var shape = ctx.Kernel.Extrude(new PlanarProfile(sk.Frame, new Region2d(loop)), z0, z1);
        var keys = ctx.ApplyOperation(shape, FeatureOperation.NewBody);
        if (keys.Count != 1) throw new FeatureException("The side view did not make one body (its plates run into each other: check the chain does not cross itself).");
        var body = ctx.Body(keys[0]);
        // No plate may run into another (a chain that crosses itself, or folds back through itself): the solid then
        // holds less metal than the outline has area.
        double want = (Enumerable.Range(0, n).Sum(i => flat[i]) * T + Enumerable.Range(1, Math.Max(0, n - 1)).Sum(j => Math.Abs(turn[j]) / 2 * ((R + T) * (R + T) - R * R))) * length;
        double got = ctx.Kernel.MassProperties(shape).Volume;
        if (Math.Abs(got - want) > (ctx.Kernel.Capabilities.HasFlag(KernelCaps.ExactBrep) ? 1e-6 : 2e-3) * Math.Max(1, want))
            throw new FeatureException("The side view runs into itself: its plates or bends overlap. Draw the chain so that it does not cross or touch itself.");

        // ---- the record: one plate for each line, one bend for each corner ----
        // The frames are kept in the body's own (component) coordinates, like its shape. A plate's top is the face
        // AWAY from the drawn line (the face the thickness was added to); it runs on through every bend.
        var toComponent = ctx.ComponentToWorld(body.ComponentId).Inverse();
        var frame = toComponent.IsIdentity ? sk.Frame : sk.Frame.Transformed(toComponent);
        Vec3d P3(Vec2d q, double z) => frame.PointAt(q) + frame.ZDir * z;
        // The first plate of the record is the one that stays where it is when the part is laid flat: the longest
        // line of the side view (a tray lies flat on its floor, not on a wall). The others are numbered outward
        // from it, and each bend is told from the plate nearer to it.
        int first = 0;
        for (int i = 1; i < n; i++) if (flat[i] > flat[first] + 1e-9) first = i;
        var number = new int[n];
        for (int i = first; i < n; i++) number[i] = i - first;
        for (int i = first - 1; i >= 0; i--) number[i] = n - 1 - i;
        var plates = new List<SheetPlate>();
        var bends = new List<SheetBend>();
        foreach (int i in Enumerable.Range(first, n - first).Concat(Enumerable.Range(0, first).Reverse()))
        {
            Vec3d x = frame.VectorAt(dir[i]), top = frame.VectorAt(Left(dir[i])) * s;
            // The frame's second direction is top × x, which is minus or plus the sketch's normal: the plate runs
            // that way from z0 by the length.
            var y = Vec3d.Cross(top, x);
            double along = Vec3d.Dot(y, frame.ZDir) * length;
            plates.Add(new SheetPlate(number[i], new Frame3d(P3(a1[i], z0), x, y),
                new Region2d(Loop2d.Rectangle(new Vec2d(0, Math.Min(0, along)), new Vec2d(flat[i], Math.Max(0, along)))), Id, Name));
        }
        void Bend(int j, bool forward)
        {
            // Corner j lies between lines j - 1 and j. Told from the line before it the bend leaves along that
            // line's direction; told from the line after it, against that one's. Its centre is to the same side
            // of both (the side the chain turns to).
            int from = forward ? j - 1 : j;
            Vec3d o = frame.VectorAt(dir[from]) * (forward ? 1 : -1), side = frame.VectorAt(Left(dir[from])) * Math.Sign(turn[j]);
            var axis = Vec3d.Cross(o, side);
            // The bend begins, along its axis, at whichever end of the length the axis points away from.
            double zStart = Vec3d.Dot(axis, frame.ZDir) > 0 ? z0 : z1;
            bends.Add(new SheetBend(bends.Count, number[from], number[forward ? j : j - 1], P3(centre[j], zStart), axis, o, side, R, Math.Abs(turn[j]), length, s * Math.Sign(turn[j]) > 0, Id, Name));
        }
        for (int j = first + 1; j < n; j++) Bend(j, true);
        for (int j = first; j >= 1; j--) Bend(j, false);
        ctx.State.Sheets[body.Key] = new SheetRecord(rule, plates, bends);
    }

    public override string Summary() => $"Contour Flange {Length.Text}";
}

/// <summary>The kinds of hem. Only the first two are built; the others are in the list so that it says so.</summary>
public enum SheetHemKind
{
    /// <summary>Folded right back, the return lying 0.1 mm off the plate.</summary>
    Closed,
    /// <summary>Folded right back with a gap between the return and the plate.</summary>
    Open,
    /// <summary>Not built.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "Teardrop (not built)")] Teardrop,
    /// <summary>Not built.</summary>
    [System.ComponentModel.DataAnnotations.Display(Name = "Rolled (not built)")] Rolled,
}

/// <summary>Where a hem's fold stands against the edge it was folded from.</summary>
public enum SheetHemPosition
{
    /// <summary>The plate is cut back by the fold, so the part keeps its size: the fold's outside lies on the old edge.</summary>
    MaterialInside,
    /// <summary>The fold begins at the old edge and stands outside it: the part grows by the fold.</summary>
    BendOutside,
}

[Feature("sheet_hem", "Hem", Category = "Sheet Metal", Icon = "sheet_hem", Order = 24,
    Description = "Fold the edge of a sheet metal plate right back on itself (180 degrees): a safe, stiff rim.")]
public sealed class SheetHemFeature : Feature
{
    /// <summary>The gap of a closed hem: a bend is a true arc and needs some radius, so "closed" is this small gap.</summary>
    public const double ClosedGap = 0.1;

    [Prop("Edges", Subtype = PropSubtype.TopoSelection, Order = -50, Description = "Straight edges where a plate's big face meets its side. The hem folds over the face the edge is on.")]
    public List<BodyTopoRef> Edges { get; set; } = new();

    /// <summary>Where each edge lay on its plate when it was picked, as for Edge Flange (v193).</summary>
    public List<SheetEdgeSide>? EdgeSides { get; set; }
    private List<BodyTopoRef>? _edgesSeen;
    public override bool OnInputs(Document doc, EvalState before, InputsEvent what)
    {
        var notes = EdgeSides;
        bool changed = SheetWalls.NoteSides(before, what, Edges, ref notes, ref _edgesSeen);
        EdgeSides = notes;
        return changed;
    }

    [Prop("Kind", Description = "Closed: folded flat, the return 0.1 mm off the plate (a bend is a true arc and needs some radius). Open: folded back with the gap given. Teardrop and Rolled are not built.")]
    [JsonConverter(typeof(LenientEnum<SheetHemKind>))] public SheetHemKind Type { get; set; } = SheetHemKind.Closed;

    [Prop("Gap", Subtype = PropSubtype.Distance, ShowIf = "Type=Open", Description = "The space between the plate and the return. The fold's inside radius is half of it.")]
    public Expr Gap { get; set; } = "2 mm";

    [Prop("Length", Subtype = PropSubtype.Distance, Description = "The flat return past the fold.")]
    public Expr Length { get; set; } = "8 mm";

    [Prop("Position", Description = "Material Inside: the plate is cut back by the fold, so the part keeps its size. Bend Outside: the fold begins at the edge and the part grows by it.")]
    [JsonConverter(typeof(LenientEnum<SheetHemPosition>))] public SheetHemPosition Position { get; set; } = SheetHemPosition.MaterialInside;

    [Prop("Flip Side", Description = "Fold over the other face of the plate.")] public bool Flip { get; set; }

    [Prop("Along the Edge", Description = "The whole edge, a width centred on it, or the edge less an offset at each end.")]
    [JsonConverter(typeof(LenientEnum<SheetFlangeWidth>))] public SheetFlangeWidth WidthMode { get; set; } = SheetFlangeWidth.FullEdge;
    [Prop("Offset at Start", Subtype = PropSubtype.Distance, ShowIf = "WidthMode=Offsets")] public Expr StartOffset { get; set; } = "0 mm";
    [Prop("Offset at End", Subtype = PropSubtype.Distance, ShowIf = "WidthMode=Offsets")] public Expr EndOffset { get; set; } = "0 mm";
    [Prop("Width", Subtype = PropSubtype.Distance, ShowIf = "WidthMode=Centered")] public Expr Width { get; set; } = "20 mm";

    [Prop("Corner Gap", Subtype = PropSubtype.Distance, Description = "Where two hemmed edges meet at a corner, each hem stops this far short of the other.")]
    public Expr CornerGap { get; set; } = "0.25 mm";

    /// <summary>Settings of older designs that are not used now, kept as read.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }

    public override string? MissingInput() => Edges.Count == 0 ? "Select a straight edge of a sheet metal plate." : null;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Edges = selection.OfKind(SelKind.Edge).Where(s => s.Topo != null).Select(s => new BodyTopoRef(s.Key, s.Topo!.Value)).ToList();
        return Edges.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        if (Type is SheetHemKind.Teardrop or SheetHemKind.Rolled)
            throw new FeatureException("Teardrop and rolled hems are not built. Choose Closed or Open.");
        double gap = Type == SheetHemKind.Closed ? ClosedGap : ctx.Length(Gap, "Gap");
        if (!(gap >= 0.02 - 1e-12)) throw new FeatureException("The gap of an open hem must be at least 0.02 mm. (For a hem folded flat choose Closed: its return lies 0.1 mm off the plate.)");
        double length = ctx.Length(Length, "Length"), cornerGap = ctx.Length(CornerGap, "Corner Gap");
        if (!(length > 1e-6)) throw new FeatureException("The hem's length (the flat return past the fold) must be more than 0.");
        if (cornerGap < 0) throw new FeatureException("The corner gap cannot be negative.");
        SheetWalls.Build(ctx, this, Edges, new WallAsk
        {
            Angle = Math.PI,
            Radius = _ => gap / 2,
            Wall = (_, _) => length,
            Setback = (rule, r) => Position == SheetHemPosition.MaterialInside ? r + rule.Thickness : 0,
            Flip = Flip,
            WidthMode = WidthMode,
            Width = () => ctx.Length(Width, "Width"),
            StartOffset = () => ctx.Length(StartOffset, "Offset at Start"),
            EndOffset = () => ctx.Length(EndOffset, "Offset at End"),
            Gap = cornerGap,
            Noun = "hem",
            Sides = EdgeSides,
        });
    }

    public override string Summary() => $"{(Type == SheetHemKind.Open ? "Open" : "Closed")} Hem {Length.Text}";
}

/// <summary>Where the sketch line sits in the bend made along it.</summary>
public enum SheetBendLine
{
    /// <summary>The line is the middle of the bend (of the strip of sheet the bend is made from).</summary>
    Centre,
    /// <summary>The bend begins at the line, on the side that stays.</summary>
    Start,
    /// <summary>The bend ends at the line.</summary>
    End,
}

[Feature("sheet_bend", "Bend", Category = "Sheet Metal", Icon = "sheet_bend", Order = 22,
    Description = "Fold a sheet metal plate along a straight sketch line that crosses it. The sheet is conserved: the flat pattern is the plate as it was.")]
public sealed class SheetBendFeature : Feature
{
    [Prop("Bend Line", Subtype = PropSubtype.PathSelection, Order = -50, Single = true, Description = "One straight sketch line drawn on a plate, running right across it from edge to edge. Picking another takes its place.")]
    public PathRef Line { get; set; } = new();

    [Prop("Angle", Subtype = PropSubtype.Angle, Description = "How far the moving side is turned out of the plate's plane: 90 stands square to it. 1 to 179 degrees.")]
    public Expr Angle { get; set; } = "90 deg";

    [Prop("Bend Up", Description = "Fold toward the plate's top face (the face its sketch faced). Off: toward the other face.")]
    public bool Up { get; set; } = true;

    [Prop("Flip Fixed Side", Description = "Seen from the plate's top, the side to the right of the line (going from its first point to its second) stays where it is. Ticked: the left side stays.")]
    public bool FlipFixed { get; set; }

    [Prop("Line Is", Description = "Where the line sits in the bend: its middle, where it begins (on the side that stays), or where it ends.")]
    [JsonConverter(typeof(LenientEnum<SheetBendLine>))] public SheetBendLine LinePosition { get; set; } = SheetBendLine.Centre;

    [Prop("Rule's Bend Radius", Description = "Use the inside bend radius of the body's sheet metal rule.")] public bool RuleRadius { get; set; } = true;
    [Prop("Bend Radius", Subtype = PropSubtype.Distance, ShowIf = "!RuleRadius", Description = "The inside radius of this bend.")] public Expr BendRadius { get; set; } = "2 mm";

    /// <summary>Settings of older designs that are not used now, kept as read.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }

    public override string? MissingInput() => Line.SketchId == null || Line.CurveIds.Count == 0 ? "Select the sketch line to bend along (one straight line across a sheet metal plate)." : null;

    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        if (Line.SketchId != null) doc.HiddenItems.Add(Line.SketchId);
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        if (SheetForm.PathFrom(selection, state) is { } line) Line = line;
        return Line.SketchId != null;
    }

    public override void Evaluate(EvalContext ctx)
    {
        SheetForm.NeedsExactFaces(ctx.Kernel, "Bend");
        double angle = ctx.Angle(Angle, "Angle");
        if (!(angle >= Math.PI / 180 - 1e-12 && angle <= 179 * Math.PI / 180 + 1e-12)) throw new FeatureException("The angle must lie between 1 and 179 degrees.");
        if (Line.SketchId == null || Line.CurveIds.Count == 0) throw new FeatureException("Select the sketch line to bend along.");
        var sk = ctx.Sketch(Line.SketchId);
        var curves = Line.CurveIds.Where(sk.Model.IsCurve).Select(id => sk.Model.ToCurve2d(id)).ToList();
        if (curves.Count == 0) throw new FeatureException("The bend line was deleted from its sketch.");
        if (curves.Count != 1 || curves[0] is not LineSeg2d line) throw new FeatureException("A bend is made along ONE straight sketch line. (For several bends make a Bend for each line.)");
        if (Vec2d.Distance(line.A, line.B) < 1e-6) throw new FeatureException("The bend line has no length.");
        Vec3d wa = sk.Frame.PointAt(line.A), wb = sk.Frame.PointAt(line.B);

        // ---- the plate the line lies on ----
        foreach (var body in ctx.SolidBodies.ToList())
        {
            if (body.Shape == null || !ctx.State.Sheets.TryGetValue(body.Key, out var rec)) continue;
            var toComponent = ctx.ComponentToWorld(body.ComponentId).Inverse();
            Vec3d a3 = toComponent.TransformPoint(wa), b3 = toComponent.TransformPoint(wb);
            double T = rec.Thickness, tol = 1e-6 * Math.Max(1, ctx.MeshOf(body).Bounds().Diagonal);
            foreach (var plate in rec.Plates)
            {
                double za = Vec3d.Dot(a3 - plate.Frame.Origin, plate.Frame.ZDir), zb = Vec3d.Dot(b3 - plate.Frame.Origin, plate.Frame.ZDir);
                bool onTop = Math.Abs(za) < tol && Math.Abs(zb) < tol, onBottom = Math.Abs(za + T) < tol && Math.Abs(zb + T) < tol;
                if (!onTop && !onBottom) continue;
                if (!plate.Outline.Bounds().Contains(plate.Frame.ToLocal((a3 + b3) * 0.5), tol)) continue;
                Fold(ctx, body, rec, plate, plate.Frame.ToLocal(a3), plate.Frame.ToLocal(b3), angle, tol);
                return;
            }
        }
        throw new FeatureException("The bend line does not lie on a plate of a sheet metal body. Draw it in a sketch on the plate's face (a sheet metal body starts with Flange or Contour Flange).");
    }

    private void Fold(EvalContext ctx, EvalBody body, SheetRecord rec, SheetPlate plate, Vec2d a2, Vec2d b2, double angle, double tol)
    {
        var k = ctx.Kernel;
        string name = ctx.BodyName(body);
        var rule = rec.Rule;
        double T = rule.Thickness;
        double r = RuleRadius ? rule.BendRadius : ctx.Length(BendRadius, "Bend Radius");
        if (!(r > 0)) throw new FeatureException("The bend radius must be more than 0.");
        double ba = rule.BendAllowance(angle, r);
        // The body as it is must be a sound sheet body; its plates' outlines (what goes through the sheet) are read
        // from it the way the flat pattern reads them.
        var mesh = ctx.MeshOf(body);
        var flat = SheetUnfold.Unfold(k, body.Shape!, mesh, rec, body.Key, name);
        var part = flat.Parts.First(p => p.PlateId == plate.Id);

        // ---- the directions, in the plate's own two directions and in space ----
        var dir2 = (b2 - a2).Normalized();
        var out2 = new Vec2d(-dir2.Y, dir2.X) * (FlipFixed ? -1 : 1);   // from the side that stays to the side that moves
        double w0 = LinePosition switch { SheetBendLine.Start => 0, SheetBendLine.End => -ba, _ => -ba / 2 };   // where the bend begins, measured from the line
        Vec3d z = plate.Frame.ZDir;
        Vec3d outDir = plate.Frame.VectorAt(out2), side = Up ? z : z * -1, axis = Vec3d.Cross(outDir, side);
        var axis2 = new Vec2d(Vec3d.Dot(axis, plate.Frame.XDir), Vec3d.Dot(axis, plate.Frame.YDir));
        var origin2 = a2 + out2 * w0;   // on the line where the bend begins, at the line's first point
        // The same strip where the plate lies in the flat pattern (the pattern's coordinates are the first plate's).
        Vec2d InFlat(Vec2d q) => flat.RootFrame.ToLocal(part.Move.TransformPoint(plate.Frame.PointAt(q)));
        Vec2d fo = InFlat(origin2), fAlong = InFlat(origin2 + axis2) - fo, fAcross = InFlat(origin2 + out2) - fo;
        var box = flat.Bounds;
        double far = 10 * (box.Size.X + box.Size.Y) + 1000;
        var stripLoop = new Loop2d(new LineSeg2d(fo - fAlong * far, fo + fAlong * far), new LineSeg2d(fo + fAlong * far, fo + fAlong * far + fAcross * ba),
            new LineSeg2d(fo + fAlong * far + fAcross * ba, fo - fAlong * far + fAcross * ba), new LineSeg2d(fo - fAlong * far + fAcross * ba, fo - fAlong * far));
        if (!stripLoop.IsCounterClockwise) stripLoop = stripLoop.Reversed();
        var inStrip = ExactRegionBoolean.Intersection(part.Regions, new[] { new Region2d(stripLoop) }, tol);
        var cells = SheetForm.Cells(inStrip, fo, fAlong, fAcross, tol)
            ?? throw new FeatureException($"An edge or a hole of {name} crosses the bend line at a slant or on a curve (a round hole on the line, a plate whose edge is not square to the line there). Folded, such an edge is no flat wall, so it is not built. Move the line or the hole, or make the edge square to the line where it crosses; a slot with straight sides square to the line can be bent across.");
        if (cells.Count == 0) throw new FeatureException($"The bend line does not cross the plate of {name}: there is no sheet under it.");
        double s0 = cells.Min(c => c.S0), s1 = cells.Max(c => c.S1);
        double la = Vec2d.Dot(a2 - origin2, axis2), lb = Vec2d.Dot(b2 - origin2, axis2);
        if (Math.Min(la, lb) > s0 + tol || Math.Max(la, lb) < s1 - tol)
            throw new FeatureException($"The bend line does not run right across the plate: the plate is {s1 - s0:0.###} mm wide there and the line covers {Math.Max(0, Math.Min(Math.Max(la, lb), s1) - Math.Max(Math.Min(la, lb), s0)):0.###} mm of it. Draw the line from edge to edge (it may run past the edges).");
        // Earlier bends on this plate must lie wholly on one side of the strip.
        var bendSide = new Dictionary<int, bool>();   // bend id -> on the moving side
        foreach (var b in rec.Bends.Where(b => b.PlateA == plate.Id || b.PlateB == plate.Id))
        {
            // Where the bend meets THIS plate: where it begins (plate A) or where it ends (plate B).
            Vec3d p0 = b.Center - b.Side * b.Radius, p1 = p0 + b.Axis * b.Length;
            if (b.PlateB == plate.Id)
            {
                var turnBack = Mat4d.RotateAbout(b.Center, b.Axis, b.Angle);
                p0 = turnBack.TransformPoint(p0); p1 = turnBack.TransformPoint(p1);
            }
            double q0 = Vec2d.Dot(plate.Frame.ToLocal(p0) - origin2, out2), q1 = Vec2d.Dot(plate.Frame.ToLocal(p1) - origin2, out2);
            if (q0 <= tol && q1 <= tol) bendSide[b.Id] = false;
            else if (q0 >= ba - tol && q1 >= ba - tol) bendSide[b.Id] = true;
            else throw new FeatureException($"The bend line runs through the bend made by '{b.FeatureName}', or closer to it than the new bend is wide ({ba:0.###} mm). Move the line clear of it.");
        }

        // ---- cut the body in three along the strip's two edges: what stays, the strip, what moves ----
        Vec3d start = plate.Frame.PointAt(origin2);   // on the plate's top plane
        var (beyond, stays) = k.Split(body.Shape!, new Plane3d(start, outDir));
        if (beyond == null) throw new FeatureException($"The bend line does not cut {name} in two.");
        if (stays == null)
            throw new FeatureException($"The bend at this place would use up the plate of {name} to its edge: no sheet is left on the side that stays. Move the line, or choose where the line sits in the bend.");
        var (moves, strip) = k.Split(beyond, new Plane3d(start + outDir * ba, outDir));
        if (strip == null) throw new FeatureException($"The bend line does not cut {name} in two.");
        if (moves == null)
            throw new FeatureException($"The bend at this place would use up the plate of {name} to its edge: no sheet is left on the side that moves. Move the line, or choose where the line sits in the bend.");
        if (k.Solids(stays).Count != 1 || k.Solids(moves).Count != 1)
            throw new FeatureException($"The bend line's plane cuts {name} into more than two pieces (another wall of the part reaches across the line, or the plate has arms on one side of it). Move the line, or bend before that wall is made.");
        bool exact = k.Capabilities.HasFlag(KernelCaps.ExactBrep);
        double slack = exact ? 1e-6 : 2e-3;
        double stripMetal = ExactRegionBoolean.Area(inStrip) * T, stripVolume = k.MassProperties(strip).Volume;
        if (Math.Abs(stripVolume - stripMetal) > slack * Math.Max(1, stripMetal))
            throw new FeatureException($"Something other than plain plate lies where the bend would be ({stripVolume:0.###} mm³ there against {stripMetal:0.###} mm³ of plate): a countersink, a pocket, or another wall of {name}. Move the line clear of it.");

        // ---- fold: the moving part is carried round the bend's axis; the strip becomes pieces of ring ----
        Vec3d faceStart = start + z * (Up ? 0 : -T);   // on the face the bend turns to
        var centre = faceStart + side * r;
        var fold = Mat4d.RotateAbout(centre, axis, angle) * Mat4d.Translate(outDir * -ba);
        var moved = k.Transform(moves, fold);
        var tools = new List<Shape>();
        double ringVolume = 0;
        foreach (var c in cells)
        {
            double t0 = c.W0 / ba * angle, t1 = c.W1 / ba * angle;
            tools.Add(SheetForm.RingPiece(k, centre, outDir, side, r, r + T, t0, t1, c.S0, c.S1));
            ringVolume += (t1 - t0) / 2 * ((r + T) * (r + T) - r * r) * (c.S1 - c.S0);
        }
        tools.Add(moved);
        double before = k.MassProperties(stays).Volume + k.MassProperties(moves).Volume + ringVolume;
        var shape = k.Boolean(BooleanOp.Union, stays, tools);
        double after = k.MassProperties(shape).Volume;
        if (before - after > slack * Math.Max(1, before))
            throw new FeatureException($"Folded this way the part runs into itself ({before - after:0.###} mm³ of it would lie inside metal that is already there). Bend the other way, by less, or fold the other side.");
        if (k.Solids(shape).Count != 1) throw new FeatureException("The bend did not leave the part in one piece.");

        // ---- the record ----
        // The plate becomes two: the piece on the side of the first plate (the root of the part) keeps its number, the
        // other piece is new. Everything that hangs on the moving side is carried by the same move.
        var ob = plate.Outline.Bounds();
        double reach = 10 * (ob.Size.X + ob.Size.Y) + 1000;
        Loop2d Half(double from, double to)
        {
            Vec2d p = origin2 + out2 * from, q = origin2 + out2 * to;
            var l = new Loop2d(new LineSeg2d(p - axis2 * reach, p + axis2 * reach), new LineSeg2d(p + axis2 * reach, q + axis2 * reach), new LineSeg2d(q + axis2 * reach, q - axis2 * reach), new LineSeg2d(q - axis2 * reach, p - axis2 * reach));
            return l.IsCounterClockwise ? l : l.Reversed();
        }
        var stayOutline = ExactRegionBoolean.Intersection(new[] { plate.Outline }, new[] { new Region2d(Half(-reach, 0)) }, tol);
        var moveOutline = ExactRegionBoolean.Intersection(new[] { plate.Outline }, new[] { new Region2d(Half(ba, reach)) }, tol);
        if (stayOutline.Count != 1 || moveOutline.Count != 1)
            throw new FeatureException("The bend line cuts the plate into more than two pieces (an outline with arms on one side of the line). Bend each arm with a line of its own.");
        // Which piece is on the root's side: the one the plate's own parent bend is on (the first plate has none: then
        // the side that stays).
        var parent = rec.Bends.FirstOrDefault(b => b.PlateB == plate.Id);
        bool rootMoves = parent != null && bendSide[parent.Id];
        int newId = rec.Plates.Max(p => p.Id) + 1;
        int stayId = rootMoves ? newId : plate.Id, moveId = rootMoves ? plate.Id : newId;
        // The plates on the side that stays: reached from the staying piece without crossing the new bend.
        var staying = new HashSet<int> { stayId };
        int PieceOf(SheetBend b) => bendSide.TryGetValue(b.Id, out bool m) ? (m ? moveId : stayId) : -1;
        var links = rec.Bends.Select(b => (A: b.PlateA == plate.Id ? PieceOf(b) : b.PlateA, B: b.PlateB == plate.Id ? PieceOf(b) : b.PlateB, Bend: b)).ToList();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var l in links)
                if (staying.Contains(l.A) != staying.Contains(l.B)) { staying.Add(l.A); staying.Add(l.B); grew = true; }
        }
        var plates = new List<SheetPlate>();
        foreach (var p in rec.Plates)
        {
            if (p.Id == plate.Id) continue;
            plates.Add(staying.Contains(p.Id) ? p : p with { Frame = p.Frame.Transformed(fold) });
        }
        plates.Add(new SheetPlate(stayId, plate.Frame, stayOutline[0], plate.FeatureId, plate.FeatureName));
        plates.Add(new SheetPlate(moveId, plate.Frame.Transformed(fold), moveOutline[0], rootMoves ? plate.FeatureId : Id, rootMoves ? plate.FeatureName : Name));
        // The first plate of the record is the part's root: keep the order by number.
        plates = plates.OrderBy(p => p.Id).ToList();
        var bends = new List<SheetBend>();
        foreach (var l in links)
        {
            var b = l.Bend with { PlateA = l.A, PlateB = l.B };
            bends.Add(staying.Contains(l.A) && staying.Contains(l.B) ? b
                : b with { Center = fold.TransformPoint(b.Center), Axis = fold.TransformVector(b.Axis), Out = fold.TransformVector(b.Out), Side = fold.TransformVector(b.Side) });
        }
        int bendId = bends.Count == 0 ? 0 : bends.Max(b => b.Id) + 1;
        // The new bend, told from its plate A (the piece on the root's side): Out points away from that piece.
        if (!rootMoves)
            bends.Add(new SheetBend(bendId, stayId, moveId, centre + axis * s0, axis, outDir, side, r, angle, s1 - s0, Up, Id, Name));
        else
        {
            Vec3d o = fold.TransformVector(outDir * -1), sd = fold.TransformVector(side), ax = Vec3d.Cross(o, sd);
            bends.Add(new SheetBend(bendId, moveId, stayId, centre + axis * s1, ax, o, sd, r, angle, s1 - s0, Up, Id, Name));
        }
        ctx.ReplaceBody(body, shape);
        ctx.State.Sheets[body.Key] = new SheetRecord(rule, plates, SheetForm.FromTheRoot(plates, bends));
    }

    public override string Summary() => $"Bend {Angle.Text} {(Up ? "up" : "down")}";
}

[Feature("sheet_unfold", "Unfold", Category = "Sheet Metal", Icon = "sheet_unfold", Order = 26,
    Description = "Lay a sheet metal body flat in the timeline, where its first plate lies, so that ordinary features can cut it flat. Refold folds it back with those cuts.")]
public sealed class SheetUnfoldFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Description = "Sheet metal bodies to lay flat. Empty: every sheet metal body that has a bend. All of a body's bends are laid flat (choosing only some is not built).")]
    public List<string> Bodies { get; set; } = new();

    /// <summary>Settings of older designs that are not used now, kept as read.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).Distinct().ToList();
        return true;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var sources = Bodies.Count > 0 ? Bodies.Select(ctx.Body).ToList()
            : ctx.SolidBodies.Where(b => ctx.State.Sheets.TryGetValue(b.Key, out var r) && r.Bends.Count > 0 && !ctx.State.Unfolded.ContainsKey(b.Key)).ToList();
        SheetForm.NeedsExactFaces(ctx.Kernel, "Unfold");
        if (sources.Count == 0) throw new FeatureException("There is no folded sheet metal body to unfold.");
        foreach (var body in sources)
        {
            string name = ctx.BodyName(body);
            if (body.Shape == null) throw new FeatureException($"{name} is a reference body.");
            if (ctx.State.Unfolded.ContainsKey(body.Key)) throw new FeatureException($"{name} is already unfolded. Refold it first.");
            if (!ctx.State.Sheets.TryGetValue(body.Key, out var rec))
                throw new FeatureException($"{name} is not a sheet metal body, so it cannot be unfolded. (A sheet metal body starts with Flange or Contour Flange.)");
            var flat = SheetUnfold.Unfold(ctx.Kernel, body.Shape, ctx.MeshOf(body), rec, body.Key, name);
            if (flat.Regions.Count != 1) throw new FeatureException($"{name} laid flat is not one piece of sheet.");
            var root = flat.RootFrame;
            var shape = ctx.Kernel.Extrude(new PlanarProfile(root, flat.Regions), -flat.Thickness, 0);
            ctx.State.Unfolded[body.Key] = new UnfoldedSheet(body.Shape, rec, flat, Name);
            ctx.ReplaceBody(body, shape);
            // Flat, it is a sheet body of one plate and no bend: its flat pattern is itself.
            ctx.State.Sheets[body.Key] = new SheetRecord(rec.Rule, new[] { new SheetPlate(0, root, flat.Regions[0], Id, Name) }, Array.Empty<SheetBend>());
            foreach (var note in flat.Notes) ctx.Warning($"{note} (They are in the folded body all the same, and come back with Refold.)");
        }
    }

    public override string Summary() => "Unfold";
}

[Feature("sheet_refold", "Refold", Category = "Sheet Metal", Icon = "sheet_refold", Order = 27,
    Description = "Fold an unfolded sheet metal body back, carrying along what was cut while it lay flat.")]
public sealed class SheetRefoldFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Description = "Unfolded sheet metal bodies to fold back. Empty: every unfolded body.")]
    public List<string> Bodies { get; set; } = new();

    /// <summary>Settings of older designs that are not used now, kept as read.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).Distinct().ToList();
        return true;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var sources = Bodies.Count > 0 ? Bodies.Select(ctx.Body).ToList() : ctx.SolidBodies.Where(b => ctx.State.Unfolded.ContainsKey(b.Key)).ToList();
        SheetForm.NeedsExactFaces(ctx.Kernel, "Refold");
        if (sources.Count == 0) throw new FeatureException("There is no unfolded sheet metal body to fold back. (Unfold lays one flat.)");
        var k = ctx.Kernel;
        foreach (var body in sources)
        {
            string name = ctx.BodyName(body);
            if (body.Shape == null) throw new FeatureException($"{name} is a reference body.");
            if (!ctx.State.Unfolded.TryGetValue(body.Key, out var was)) throw new FeatureException($"{name} is not unfolded. (Unfold lays a sheet metal body flat; Refold folds it back.)");
            if (!ctx.State.Sheets.TryGetValue(body.Key, out var flatRec) || flatRec.Plates.Count != 1 || flatRec.Bends.Count != 0)
                throw new FeatureException($"{name} was changed while it lay flat in a way that cannot be folded back (it is no longer one flat sheet: it was mirrored, scaled, or folded again). Take that feature out, or put it after Refold.");
            var root = was.Flat.RootFrame;
            var now = flatRec.Plates[0].Frame;
            if (Vec3d.Distance(now.Origin, root.Origin) > 1e-9 || Vec3d.Distance(now.XDir, root.XDir) > 1e-12 || Vec3d.Distance(now.YDir, root.YDir) > 1e-12)
                throw new FeatureException($"{name} was moved while it lay flat. Move it after Refold (or before Unfold): folding back needs it where it was laid.");
            double T = was.Record.Thickness;
            double tol = 1e-6 * Math.Max(1, ctx.MeshOf(body).Bounds().Diagonal);

            // ---- what the flat sheet is now, read as a flat pattern reads it ----
            FlatPattern flatNow;
            try { flatNow = SheetUnfold.Unfold(k, body.Shape, ctx.MeshOf(body), flatRec, body.Key, name); }
            catch (FeatureException e)
            {
                throw new FeatureException($"{name} was changed while it lay flat into something that is no flat sheet: {e.Message} Refold carries back only what was cut right through the sheet. Make that feature after Refold (a tab is an Edge Flange).");
            }
            if (flatNow.Notes.Count > 0)
                throw new FeatureException($"Something was cut only part way into {name} while it lay flat (a countersink, a counterbore, a pocket, a bevel): {flatNow.Notes[0]} Folding back carries only what is cut right through. Make such a feature after Refold, on the folded part.");
            bool exact = k.Capabilities.HasFlag(KernelCaps.ExactBrep);
            double slack = exact ? 1e-6 : 2e-3;
            double areaNow = ExactRegionBoolean.Area(flatNow.Regions), volumeNow = k.MassProperties(body.Shape).Volume;
            if (Math.Abs(volumeNow - areaNow * T) > slack * Math.Max(1, areaNow * T))
                throw new FeatureException($"{name} is no longer a plain flat sheet (its volume is {volumeNow:0.###} mm³ where its outline times its thickness is {areaNow * T:0.###} mm³): something was joined onto it or cut part way into it while it lay flat. Make such a feature after Refold.");
            var added = ExactRegionBoolean.Difference(flatNow.Regions, was.Flat.Regions, tol);
            double addedArea = ExactRegionBoolean.Area(added);
            if (addedArea > 1e-9 * Math.Max(1, areaNow))
                throw new FeatureException($"Metal was added to {name} while it lay flat ({addedArea:0.###} mm² of new sheet). Refold carries cuts back, not added sheet. Add it before Unfold or after Refold (a tab is an Edge Flange).");
            var cut = ExactRegionBoolean.Difference(was.Flat.Regions, flatNow.Regions, tol);

            // ---- carry the cut back: plate by plate as it is, bend by bend as pieces of ring ----
            var shape = was.Folded;
            double margin = 0.02 * Math.Min(1, T);
            var tools = new List<Shape>();
            double taken = 0;
            if (ExactRegionBoolean.Area(cut) > 1e-12)
                foreach (var part in was.Flat.Parts)
                {
                    var here = ExactRegionBoolean.Intersection(cut, part.Regions, tol);
                    double area = ExactRegionBoolean.Area(here);
                    if (area < 1e-10) continue;
                    if (part.PlateId >= 0)
                    {
                        // The pattern lies in the first plate's top plane with the sheet under it; the move that laid
                        // this plate flat, turned round, puts the cut back in the folded plate.
                        var tool = k.Extrude(new PlanarProfile(root, here), -T - margin, margin);
                        tools.Add(k.Transform(tool, part.Move.Inverse()));
                        taken += area * T;
                    }
                    else
                    {
                        var b = was.Record.Bends.First(x => x.Id == part.BendId);
                        double ba = was.Record.Rule.BendAllowance(b.Angle, b.Radius);
                        var cells = SheetForm.Cells(here, part.Origin, part.Along, part.Across, tol)
                            ?? throw new FeatureException($"A cut made while {name} lay flat crosses the bend made by '{b.FeatureName}' with a side that is neither square to the bend line nor along it (a round hole, a slanted or curved cut). Such a cut cannot be folded exactly. Move it off the bend, or make it a slot with straight sides square to the bend line.");
                        double inner = Math.Max(b.Radius / 2, b.Radius - margin);
                        foreach (var c in cells)
                        {
                            double t0 = c.W0 / ba * b.Angle, t1 = c.W1 / ba * b.Angle;
                            tools.Add(SheetForm.RingPiece(k, b.Center, b.Out, b.Side, inner, b.Radius + T + margin, t0, t1, c.S0, c.S1));
                            taken += (t1 - t0) / 2 * ((b.Radius + T) * (b.Radius + T) - b.Radius * b.Radius) * (c.S1 - c.S0);
                        }
                    }
                }
            if (tools.Count > 0)
            {
                double whole = k.MassProperties(shape).Volume;
                shape = k.Boolean(BooleanOp.Subtract, shape, tools);
                double gone = whole - k.MassProperties(shape).Volume;
                // What comes off the folded part is what the cuts hold of its thickness: plate area times thickness,
                // and the bends' pieces of ring. Anything else is a cut gone wrong (or a cut that reached a wall
                // lying close over the plate), and a body made from it would look sound and not be the part.
                if (Math.Abs(gone - taken) > slack * Math.Max(1, whole))
                    throw new FeatureException($"Folding the cuts back into {name} went wrong: {gone:0.###} mm³ came off where {taken:0.###} mm³ should. (A cut may lie where another wall of the part folds close over it.) The body is left unfolded.");
                if (k.Solids(shape).Count != 1) throw new FeatureException($"With the cuts made while it lay flat, {name} folded back falls into more than one piece.");
            }
            ctx.ReplaceBody(body, shape);
            ctx.State.Sheets[body.Key] = was.Record;
            ctx.State.Unfolded.Remove(body.Key);
        }
    }

    public override string Summary() => "Refold";
}

/// <summary>Small pieces of geometry the sheet metal features share.</summary>
internal static class SheetForm
{
    /// <summary>Bend, Unfold and Refold read the part's faces as they are, which a kernel of triangles cannot give.</summary>
    public static void NeedsExactFaces(IGeometryKernel kernel, string tool)
    {
        if (!kernel.Capabilities.HasFlag(KernelCaps.ExactBrep) || !kernel.Capabilities.HasFlag(KernelCaps.FaceProfile))
            throw new FeatureException($"{tool} needs exact faces to read the sheet from; the {kernel.Name} has triangles only.");
    }

    /// <summary>
    /// The bends numbered outward from the first plate, so that each bend's first plate is reached before the bend
    /// (laying flat walks them in that order). A bend made across a plate that already carries walls would
    /// otherwise come after the bends that now hang on its far piece.
    /// </summary>
    public static List<SheetBend> FromTheRoot(IReadOnlyList<SheetPlate> plates, IReadOnlyList<SheetBend> bends)
    {
        var reached = new HashSet<int> { plates[0].Id };
        var left = bends.ToList();
        var ordered = new List<SheetBend>();
        while (left.Count > 0)
        {
            var next = left.Where(b => reached.Contains(b.PlateA)).OrderBy(b => b.Id).ToList();
            if (next.Count == 0) throw new FeatureException("The part's plates are no longer all joined to its first plate through its bends.");
            foreach (var b in next) { reached.Add(b.PlateB); left.Remove(b); ordered.Add(b with { Id = ordered.Count }); }
        }
        return ordered;
    }

    /// <summary>
    /// The sketch lines of a selection: the curves picked, or a whole sketch's (a script knows a sketch by its name,
    /// not its curves by their numbers), less its construction lines.
    /// </summary>
    public static PathRef? PathFrom(Selection selection, EvalState state)
    {
        var curves = selection.OfKind(SelKind.SketchCurve).ToList();
        if (curves.Count > 0) return new PathRef { SketchId = curves[0].Key, CurveIds = curves.Where(c => c.Key == curves[0].Key).Select(c => c.Index).ToList() };
        if (selection.OfKind(SelKind.Sketch).FirstOrDefault() is { } whole && state.Sketches.GetValueOrDefault(whole.Key) is { } sketch)
            return new PathRef { SketchId = whole.Key, CurveIds = sketch.Model.Curves.Where(c => !c.Construction).Select(c => c.Id).ToList() };
        return null;
    }

    /// <summary>The corner points of lines joined end to end, in order; null when they are not one chain.</summary>
    public static List<Vec2d>? Chain(List<LineSeg2d> lines)
    {
        const double tol = 1e-6;
        var left = lines.ToList();
        var pts = new List<Vec2d> { left[0].A, left[0].B };
        left.RemoveAt(0);
        while (left.Count > 0)
        {
            int i = left.FindIndex(l => Vec2d.Distance(l.A, pts[^1]) < tol || Vec2d.Distance(l.B, pts[^1]) < tol);
            if (i >= 0) { var l = left[i]; left.RemoveAt(i); pts.Add(Vec2d.Distance(l.A, pts[^1]) < tol ? l.B : l.A); continue; }
            i = left.FindIndex(l => Vec2d.Distance(l.A, pts[0]) < tol || Vec2d.Distance(l.B, pts[0]) < tol);
            if (i >= 0) { var l = left[i]; left.RemoveAt(i); pts.Insert(0, Vec2d.Distance(l.B, pts[0]) < tol ? l.A : l.B); continue; }
            return null;
        }
        // A branch: a point that three lines share shows as a point met twice.
        for (int i = 0; i < pts.Count; i++)
            for (int j = i + 1; j < pts.Count; j++)
                if (Vec2d.Distance(pts[i], pts[j]) < tol && !(i == 0 && j == pts.Count - 1)) return null;
        return pts;
    }

    /// <summary>
    /// The rectangles a region is made of, in a strip's two directions: s along it (from <paramref name="origin"/>
    /// along <paramref name="along"/>), w across it. Null when a side of the region is neither along the strip nor
    /// square to it (then it is not made of such rectangles, and laid round a bend its edge would not be an arc at
    /// one place or a line at one angle). Rectangles side by side along the strip come back as one.
    /// </summary>
    public static List<(double S0, double S1, double W0, double W1)>? Cells(IReadOnlyList<Region2d> regions, Vec2d origin, Vec2d along, Vec2d across, double tol)
    {
        var ss = new List<double>(); var ws = new List<double>();
        foreach (var loop in regions.SelectMany(r => r.Holes.Prepend(r.Outer)))
            foreach (var seg in loop.Segments)
            {
                if (seg is not LineSeg2d l) return null;
                var d = l.B - l.A;
                double len = d.Length;
                if (len < tol) continue;
                if (Math.Abs(Vec2d.Dot(d, along)) > 1e-7 * len && Math.Abs(Vec2d.Dot(d, across)) > 1e-7 * len) return null;
                foreach (var p in new[] { l.A, l.B }) { ss.Add(Vec2d.Dot(p - origin, along)); ws.Add(Vec2d.Dot(p - origin, across)); }
            }
        static List<double> Distinct(List<double> values, double tol)
        {
            var keep = new List<double>();
            foreach (double v in values.OrderBy(v => v)) if (keep.Count == 0 || v - keep[^1] > tol) keep.Add(v);
            return keep;
        }
        ss = Distinct(ss, tol); ws = Distinct(ws, tol);
        var cells = new List<(double, double, double, double)>();
        for (int j = 0; j < ws.Count - 1; j++)
            for (int i = 0; i < ss.Count - 1; i++)
            {
                bool In(int at) => ExactRegionBoolean.Contains(regions, origin + along * ((ss[at] + ss[at + 1]) / 2) + across * ((ws[j] + ws[j + 1]) / 2), tol * 1e-3);
                if (!In(i)) continue;
                int k = i;
                while (k + 1 < ss.Count - 1 && In(k + 1)) k++;
                cells.Add((ss[i], ss[k + 1], ws[j], ws[j + 1]));
                i = k;
            }
        return cells;
    }

    /// <summary>
    /// A piece of a hollow cylinder: the ring between two radii round a bend's axis, from angle <paramref name="t0"/>
    /// to <paramref name="t1"/> round the bend (0 is where the bend begins) and from <paramref name="s0"/> to
    /// <paramref name="s1"/> along the axis. <paramref name="centre"/> is on the axis where s is 0;
    /// <paramref name="outDir"/> points out of the plate the bend begins on, <paramref name="side"/> from that plate's
    /// face to the centre. A point of the bend at angle t and radius r is centre + (outDir sin t - side cos t) r.
    /// </summary>
    public static Shape RingPiece(IGeometryKernel k, Vec3d centre, Vec3d outDir, Vec3d side, double inner, double outer, double t0, double t1, double s0, double s1)
    {
        // In the plane square to the axis, with outDir and side as its two directions, that point is
        // (r sin t, -r cos t): the angle t - 90 degrees.
        double from = t0 - Math.PI / 2, sweep = t1 - t0;
        static Vec2d At(double r, double a) => new(r * Math.Cos(a), r * Math.Sin(a));
        var loop = new Loop2d(
            new ArcSeg2d(Vec2d.Zero, outer, from, sweep),
            new LineSeg2d(At(outer, from + sweep), At(inner, from + sweep)),
            new ArcSeg2d(Vec2d.Zero, inner, from + sweep, -sweep),
            new LineSeg2d(At(inner, from), At(outer, from)));
        return k.Extrude(new PlanarProfile(new Frame3d(centre, outDir, side), new Region2d(loop)), s0, s1);
    }
}
