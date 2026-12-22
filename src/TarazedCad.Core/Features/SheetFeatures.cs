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

// Sheet metal: parts folded from one flat sheet.
//
// A sheet body is an ordinary exact solid. Beside it, while the design is computed, the sheet features keep a record
// (Sheet/SheetModel.cs: the rule, the plates, the bends). Plates are true planes and bends true cylinders, and the
// flat pattern is worked out from the record by the bend allowance formula (Sheet/FlatPattern.cs), reading each
// plate's outline from the finished solid so that holes made by the ordinary features land where they belong.
//
// The three features here are the ones designs saved before sheet metal was removed (November 2026) used most, under
// the same type ids and property names, so those designs come back to life: Flange (the first plate), Edge Flange (a
// wall folded up from an edge) and Flat Pattern. The other six old kinds stay placeholders (RetiredFeatures.cs).

/// <summary>
/// Reads an enum saved as its name and takes the first value for a name it does not know, instead of failing: a
/// design saved by the sheet metal of before November 2026 may hold a setting this one does not have, and one
/// unknown word must not keep the whole design from opening.
/// </summary>
public sealed class LenientEnum<T> : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number) return (T)Enum.ToObject(typeof(T), reader.GetInt32());
        return Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var v) ? v : default;
    }
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
}

/// <summary>Which side of the sketch a plate's thickness goes to.</summary>
public enum SheetSide { Side1, Side2 }

[Feature("sheet_flange", "Flange", Category = "Sheet Metal", Icon = "sheet_flange", Order = 10,
    Description = "The first plate of a sheet metal part: a closed sketch outline given the rule's thickness.")]
public sealed class SheetFlangeFeature : Feature, ISheetRuleUser, IPropChoices, IPropChoiceEditor
{
    [Prop("Outline", Subtype = PropSubtype.ProfileSelection, Order = -50, Single = true, Description = "One closed sketch outline: the plate. Picking another takes its place.")]
    public List<ProfileRef> Profiles { get; set; } = new();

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

    [Prop("Side", Description = "Which side of the sketch the thickness goes to. Side 1: the side the sketch faces.")]
    [JsonConverter(typeof(LenientEnum<SheetSide>))] public SheetSide Side { get; set; } = SheetSide.Side1;

    public override string? MissingInput() => Profiles.Count == 0 ? "Select one closed sketch outline. (An open outline, the part seen from the side, is for Contour Flange.)" : null;

    public override void OnCreated(Document doc)
    {
        base.OnCreated(doc);
        SheetRules.Ensure(doc);
        foreach (var p in Profiles) doc.HiddenItems.Add(p.SketchId);
    }

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Profiles = selection.OfKind(SelKind.Profile).Where(s => s.Profile != null).Select(s => s.Profile!).ToList();
        return Profiles.Count > 0;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var rule = SheetRules.Resolve(SheetRules.Find(ctx.Doc, Rule), ctx.Parameters);
        var profiles = ctx.ResolveProfiles(Profiles);
        if (profiles.Count != 1 || profiles[0].Regions.Count != 1)
            throw new FeatureException("A flange is one plate: pick one closed outline. (An open outline, the part seen from the side, is for Contour Flange. Further plates are folded from the plate's edges with Edge Flange.)");
        var profile = profiles[0];
        double t = rule.Thickness;
        bool up = Side == SheetSide.Side1;
        var shape = ctx.Kernel.Extrude(profile, up ? 0 : -t, up ? t : 0);
        var keys = ctx.ApplyOperation(shape, FeatureOperation.NewBody);
        if (keys.Count != 1) throw new FeatureException("The outline did not make one plate.");
        var body = ctx.Body(keys[0]);
        // The plate's frame lies on its top face: the face on the side the thickness went to. It is kept in the body's
        // own (component) coordinates, like the body's shape.
        var world = new Frame3d(profile.Plane.Origin + (up ? profile.Plane.ZDir * t : Vec3d.Zero), profile.Plane.XDir, profile.Plane.YDir);
        var toComponent = ctx.ComponentToWorld(body.ComponentId).Inverse();
        var frame = toComponent.IsIdentity ? world : world.Transformed(toComponent);
        ctx.State.Sheets[body.Key] = new SheetRecord(rule, new[] { new SheetPlate(0, frame, profile.Regions[0].Normalized(), Id, Name) }, Array.Empty<SheetBend>());
    }

    public override string Summary() => $"Flange ({(Rule.Length > 0 ? Rule : "first rule")})";
}

/// <summary>Where a flange's height is measured from.</summary>
public enum SheetHeightDatum
{
    /// <summary>From the outside corner the plate and the wall would make if the bend were sharp (what a rule laid on
    /// the outside reads).</summary>
    Outer,
    /// <summary>From the inside corner.</summary>
    Inner,
    /// <summary>The flat wall alone, past the end of the bend.</summary>
    Bend,
}

/// <summary>Where a flange stands against the edge it was folded from.</summary>
public enum SheetFlangePosition
{
    /// <summary>The wall's outside face on the old edge: the plate is cut back and the part does not grow.</summary>
    MaterialInside,
    /// <summary>The wall's inside face on the old edge.</summary>
    MaterialOutside,
    /// <summary>The bend begins at the edge: the plate is not cut.</summary>
    BendOutside,
}

/// <summary>How much of the edge a flange takes.</summary>
public enum SheetFlangeWidth { FullEdge, Centered, Offsets }

[Feature("sheet_edge_flange", "Edge Flange", Category = "Sheet Metal", Icon = "sheet_edge_flange", Order = 20,
    Description = "Fold a wall up from a straight edge of a sheet metal plate: a true bend and a flat wall.")]
public sealed class SheetEdgeFlangeFeature : Feature, IDialogNote, IDialogNoteAction, IBuildState, IJsonOnDeserializing
{
    [Prop("Edges", Subtype = PropSubtype.TopoSelection, Order = -50, Description = "Straight edges where a plate's big face meets its side. The wall turns to the side of the face the edge is on.")]
    public List<BodyTopoRef> Edges { get; set; } = new();

    /// <summary>
    /// Where each edge lay on its plate when it was picked (the plate, the side of its outline, how far along): the
    /// flange finds its edges there, so that a plate moved or resized under it keeps its folds on the same sides
    /// (v193). None in designs saved before, and for an edge not along a plate's side: those are found by where they were.
    /// </summary>
    public List<SheetEdgeSide>? EdgeSides { get; set; }
    private List<BodyTopoRef>? _edgesSeen;
    public override bool OnInputs(Document doc, EvalState before, InputsEvent what)
    {
        var notes = EdgeSides;
        bool changed = SheetWalls.NoteSides(before, what, Edges, ref notes, ref _edgesSeen);
        EdgeSides = notes;
        return changed;
    }

    [Prop("Height", Subtype = PropSubtype.Distance)] public Expr Height { get; set; } = "20 mm";

    [Prop("Measured From", Description = "Outer: from the outside corner the plate and wall would make if the bend were sharp. Inner: from the inside corner. Bend: the flat wall alone, past the bend.")]
    [JsonConverter(typeof(LenientEnum<SheetHeightDatum>))] public SheetHeightDatum Datum { get; set; } = SheetHeightDatum.Outer;

    [Prop("Angle", Subtype = PropSubtype.Angle, Description = "How far the wall is turned out of the plate's plane: 90 stands square to it. 1 to 179 degrees.")]
    public Expr Angle { get; set; } = "90 deg";

    [Prop("Position", Description = "Material Inside: the wall's outside face on the old edge (the plate is cut back, the part does not grow). Material Outside: the wall's inside face on the old edge. Bend Outside: the bend begins at the edge.")]
    [JsonConverter(typeof(LenientEnum<SheetFlangePosition>))] public SheetFlangePosition Position { get; set; } = SheetFlangePosition.MaterialInside;

    [Prop("Flip Side", Description = "Turn the wall to the other face of the plate.")] public bool Flip { get; set; }

    [Prop("Along the Edge", Description = "The whole edge, a width centred on it, or the edge less an offset at each end.")]
    [JsonConverter(typeof(LenientEnum<SheetFlangeWidth>))] public SheetFlangeWidth WidthMode { get; set; } = SheetFlangeWidth.FullEdge;
    [Prop("Offset at Start", Subtype = PropSubtype.Distance, ShowIf = "WidthMode=Offsets")] public Expr StartOffset { get; set; } = "0 mm";
    [Prop("Offset at End", Subtype = PropSubtype.Distance, ShowIf = "WidthMode=Offsets")] public Expr EndOffset { get; set; } = "0 mm";
    [Prop("Width", Subtype = PropSubtype.Distance, ShowIf = "WidthMode=Centered")] public Expr Width { get; set; } = "20 mm";

    [Prop("Rule's Bend Radius", Description = "Use the inside bend radius of the body's sheet metal rule.")] public bool RuleRadius { get; set; } = true;
    [Prop("Bend Radius", Subtype = PropSubtype.Distance, ShowIf = "!RuleRadius", Description = "The inside radius of this bend.")] public Expr BendRadius { get; set; } = "2 mm";

    [Prop("Corner Gap", Subtype = PropSubtype.Distance, Description = "Where two flanged edges meet at a corner, how far apart the two walls stand (Butt: from the wall that runs through to the end of the other; Mitre: across the two cut faces). With Corner Type Open, how far each bend stops short of the other's.")]
    public Expr CornerGap { get; set; } = "0.25 mm";

    [Prop("Corner Type", Description = "How the walls meet at a corner. Butt: one wall runs to the corner and the other ends the corner gap short of it. Mitre: both walls are cut on the plane between them, the gap between the cuts. Open: the corner from before (each wall ends with its bend, so the walls stand the bend radius and the gap apart).")]
    [JsonConverter(typeof(LenientEnum<SheetCornerType>))] public SheetCornerType Corner { get; set; } = SheetCornerType.Butt;

    [Prop("Swap Which Overlaps", ShowIf = "Corner=Butt", Description = "At each corner one wall overlaps the other: it runs through to the corner, and the other ends the corner gap short of it. That is the wall on the longer edge (on edges of one length, the edge picked first). This swaps them.")]
    public bool FlipOverlap { get; set; }

    [Prop("Rule's Corner Relief", ShowIf = "Corner!=Open", Description = "Use the corner relief of the body's sheet metal rule.")]
    public bool RuleCornerRelief { get; set; } = true;

    [Prop("Corner Relief", ShowIf = "Corner!=Open & !RuleCornerRelief", Description = "What is cut from the plate where the two bends meet. Round or Square: the bends stop the relief size short of the corner point and a round or square of that size is cut into the plate there. Tear: the bends stop only the rule's tear width short (the tightest corner). Tear-drop: the bends stop the relief size short, as for Round, and a tear-drop is cut (straight sides along the bends' starting lines to where they stop, a round end touching both).")]
    [JsonConverter(typeof(LenientEnum<CornerReliefKind>))] public CornerReliefKind CornerRelief { get; set; } = CornerReliefKind.Round;

    [Prop("Relief Size", Subtype = PropSubtype.Distance, ShowIf = "Corner!=Open & !RuleCornerRelief & CornerRelief!=Tear", Description = "How far a round, square or tear-drop corner relief reaches from the corner point along the bends' starting lines (the round's radius, the square's side, the tear-drop's straight sides).")]
    public Expr CornerReliefSize { get; set; } = "3 mm";

    // A design saved before the corner could be closed (December 2026) has no Corner Type, or "Open" (designs from
    // before sheet metal was removed in November 2026 carry that word): it keeps the walls it was made with. A new
    // flange, from the dialog or a script, starts at Butt.
    void IJsonOnDeserializing.OnDeserializing() => Corner = SheetCornerType.Open;

    // What the corner comes to, said in the dialog. (Found using v185: with the rule's radius of 1.5 mm a Corner Gap
    // of 0, 0.25 or 0.5 left an open corner of 1.5, 1.75 or 2 mm, which looked as if the gap did nothing; v189 closes
    // the corner to the gap itself.)
    private sealed record CornerSaid(double Radius, double Gap, double Angle, int Edges, int Closed, int Kept, CornerReliefKind Relief, double Reach);
    private CornerSaid? _corner;
    // (Kept with the result: a result taken from the cache, after Undo or Cancel, did not build the flange again.)
    object? IBuildState.BuildState { get => _corner; set => _corner = value as CornerSaid; }
    [JsonIgnore]
    public string? DialogNote
    {
        get
        {
            if (_corner is not { } c) return null;
            if (Corner == SheetCornerType.Open)
            {
                string where = Math.Abs(c.Angle - Math.PI / 2) < 1e-9
                    ? $" At a square corner the two walls stand {c.Radius + c.Gap:0.###} mm apart (the bend radius {c.Radius:0.###} mm and the gap {c.Gap:0.###} mm)."
                    : "";
                return $"Corner Type Open (the corner from before): where two flanged edges meet, each wall's bend stops {c.Gap:0.###} mm short of the other's.{where} This flange keeps that corner as built. Choose Butt or Mitre for walls exactly the corner gap apart.";
            }
            if (c.Closed == 0)
                return c.Kept > 0 ? $"No corner here can be closed (an inside corner of the plate, or a flange that stops short of its corner keeps the corner from before)." : null;
            string how = Corner == SheetCornerType.Mitre ? "both walls cut on the plane between them" : FlipOverlap ? "the wall on the shorter edge runs through" : "the wall on the longer edge runs through";
            string relief = c.Relief == CornerReliefKind.Tear ? "the bends stop a tear width short of each other" : $"a {(c.Relief == CornerReliefKind.TearDrop ? "tear-drop" : c.Relief.ToString().ToLowerInvariant())} corner relief reaching {c.Reach:0.###} mm is cut into the plate";
            string kept = c.Kept > 0 ? $" {c.Kept} corner{(c.Kept == 1 ? " keeps" : "s keep")} the corner from before (an inside corner of the plate, or a flange that stops short of it)." : "";
            return $"{c.Closed} corner{(c.Closed == 1 ? "" : "s")}: the walls stand exactly {c.Gap:0.###} mm apart ({how}); {relief}.{kept}";
        }
    }

    // A flange with the corner from before (a design saved before v189) offers to close its corners at one click: Butt,
    // as a new flange starts. OK keeps it as one undo step; Cancel leaves the corner as it was.
    [JsonIgnore]
    public (string Label, string Property, string Value)? NoteAction =>
        Corner == SheetCornerType.Open && _corner != null ? ("Close the corners (Butt)", nameof(Corner), nameof(SheetCornerType.Butt)) : null;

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
        double angle = ctx.Angle(Angle, "Angle");
        if (!(angle >= Math.PI / 180 - 1e-12 && angle <= 179 * Math.PI / 180 + 1e-12)) throw new FeatureException("The angle must lie between 1 and 179 degrees.");
        double height = ctx.Length(Height, "Height"), gap = ctx.Length(CornerGap, "Corner Gap");
        if (gap < 0) throw new FeatureException("The corner gap cannot be negative.");
        double half = Math.Tan(angle / 2);
        SheetWalls.Build(ctx, this, Edges, new WallAsk
        {
            Angle = angle,
            Radius = rule => RuleRadius ? rule.BendRadius : ctx.Length(BendRadius, "Bend Radius"),
            // The flat wall past the bend, from the height and where it is measured from.
            Wall = (rule, r) =>
            {
                double t = rule.Thickness;
                double wall = Datum switch { SheetHeightDatum.Outer => height - (r + t) * half, SheetHeightDatum.Inner => height - r * half, _ => height };
                if (wall < -1e-9)
                    throw new FeatureException($"A height of {height:0.###} mm is less than the bend itself takes ({(Datum == SheetHeightDatum.Outer ? (r + t) * half : r * half):0.###} mm at this angle, radius and thickness). Give more height, or measure it from the bend.");
                if (wall < 1e-6)
                    throw new FeatureException("That height leaves no flat wall past the bend. Give more height (a bend with no wall after it is not a flange).");
                return wall;
            },
            // How far the bend's beginning is set back from the old edge into the plate.
            Setback = (rule, r) => Position switch { SheetFlangePosition.MaterialInside => (r + rule.Thickness) * half, SheetFlangePosition.MaterialOutside => r * half, _ => 0 },
            Flip = Flip,
            WidthMode = WidthMode,
            Width = () => ctx.Length(Width, "Width"),
            StartOffset = () => ctx.Length(StartOffset, "Offset at Start"),
            EndOffset = () => ctx.Length(EndOffset, "Offset at End"),
            Gap = gap,
            Corner = Corner,
            FlipOverlap = FlipOverlap,
            Relief = rule => RuleCornerRelief ? (rule.CornerRelief, rule.CornerReliefSize) : (CornerRelief, CornerRelief == CornerReliefKind.Tear ? rule.TearWidth : ctx.Length(CornerReliefSize, "Corner Relief Size")),
            // (For the dialog's note; not part of what is made.)
            Corners = (closed, kept, radius, kind, reach) => _corner = new CornerSaid(radius, gap, angle, Edges.Count, closed, kept, kind, reach),
            Sides = EdgeSides,
        });
    }

    public override string Summary() => $"Edge Flange {Height.Text}, {Angle.Text}";
}

/// <summary>Where a flat pattern's body is put.</summary>
public enum SheetFlatPlacement
{
    /// <summary>Beside the folded part, in the plane of its first plate, clear of every other body and blank.</summary>
    Beside,
    /// <summary>Under the first plate, where it lies before folding.</summary>
    InPlace,
}

[Feature("sheet_flat_pattern", "Flat Pattern", Category = "Sheet Metal", Icon = "sheet_flat_pattern", Order = 30,
    Description = "Lay a sheet metal body flat by the bend allowance formula: a flat body beside the part, its size, its bend lines.")]
public sealed class SheetFlatPatternFeature : Feature
{
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Description = "Sheet metal bodies to lay flat. Empty: every sheet metal body.")]
    public List<string> Bodies { get; set; } = new();

    [Prop("Placement", Description = "Beside the folded part, clear of the other parts and of blanks laid out before, or in place under its first plate.")]
    [JsonConverter(typeof(LenientEnum<SheetFlatPlacement>))] public SheetFlatPlacement Placement { get; set; } = SheetFlatPlacement.Beside;

    public override bool InitFromSelection(Selection selection, EvalState state, Document doc)
    {
        Bodies = selection.OfKind(SelKind.Body).Select(s => s.Key).Distinct().ToList();
        return true;
    }

    public override void Evaluate(EvalContext ctx)
    {
        var sources = Bodies.Count > 0 ? Bodies.Select(ctx.Body).ToList() : ctx.SolidBodies.Where(b => ctx.State.Sheets.ContainsKey(b.Key)).ToList();
        if (sources.Count == 0) throw new FeatureException("There is no sheet metal body to lay flat. (A sheet metal body starts with Flange.)");
        int n = 0;
        foreach (var body in sources)
        {
            string name = ctx.BodyName(body);
            if (body.Shape == null) throw new FeatureException($"{name} is a reference body.");
            if (!ctx.State.Sheets.TryGetValue(body.Key, out var rec))
                throw new FeatureException($"{name} is not a sheet metal body, so it has no flat pattern. (A sheet metal body starts with Flange. A body that was mirrored or scaled afterwards is no longer one.)");
            var mesh = ctx.MeshOf(body);
            var flat = SheetUnfold.Unfold(ctx.Kernel, body.Shape, mesh, rec, body.Key, name);
            // The flat body: the outline given the sheet's thickness, its top face in the first plate's top plane.
            var root = flat.RootFrame;
            var shift = Vec2d.Zero;
            if (Placement == SheetFlatPlacement.Beside)
            {
                var folded = Box2d.Empty;
                foreach (var p in mesh.Positions) folded.Add(root.ToLocal(p));
                double space = Math.Max(10, 0.1 * Math.Max(flat.Bounds.Size.X, flat.Bounds.Size.Y));
                shift = new Vec2d(folded.Max.X + space - flat.Bounds.Min.X, folded.Min.Y - flat.Bounds.Min.Y);
                // Not on top of anything, seen square on to the pattern: another part that stands beside this one, or a
                // blank laid out before it (two parts of one design, one above the other, would otherwise get their
                // blanks stacked). Whatever is in the way, the blank goes on past it, the same space clear.
                var toComponent = ctx.ComponentToWorld(body.ComponentId).Inverse();
                var taken = new List<Box2d>();
                foreach (var other in ctx.State.Bodies)
                {
                    if (other.Key == body.Key) continue;
                    var w = ctx.WorldBounds(other);
                    if (w.IsEmpty) continue;
                    var foot = Box2d.Empty;
                    for (int c = 0; c < 8; c++)
                        foot.Add(root.ToLocal(toComponent.TransformPoint(new Vec3d((c & 1) == 0 ? w.Min.X : w.Max.X, (c & 2) == 0 ? w.Min.Y : w.Max.Y, (c & 4) == 0 ? w.Min.Z : w.Max.Z))));
                    taken.Add(foot);
                }
                for (int guard = 0; guard <= taken.Count; guard++)
                {
                    var place = new Box2d(flat.Bounds.Min + shift, flat.Bounds.Max + shift);
                    var inTheWay = taken.Where(t => t.Overlaps(place, space - 1e-6)).ToList();
                    if (inTheWay.Count == 0) break;
                    shift = new Vec2d(inTheWay.Max(t => t.Max.X) + space - flat.Bounds.Min.X, shift.Y);
                }
            }
            var plane = new Frame3d(root.PointAt(shift), root.XDir, root.YDir);
            var shape = ctx.Kernel.Extrude(new PlanarProfile(plane, flat.Regions), -flat.Thickness, 0);
            var flatBody = ctx.AddBody(shape, body.ComponentId, name: $"{name} flat");
            ctx.State.FlatPatterns[n == 0 ? Id : $"{Id}.{n}"] = flat with { FlatBodyKey = flatBody.Key, Placed = plane };
            n++;
            foreach (var note in flat.Notes) ctx.Warning(note);
        }
    }
}
