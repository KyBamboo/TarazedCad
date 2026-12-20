using System.Globalization;
using TarazedCad.Core.Drawings;
using TarazedCad.Core.Rna;
using TarazedCad.Drafting;
using TarazedCad.Dxf;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Ops;

// Engineering-drawing commands (sheets, views, dimensions, annotations, export). Units and coordinates: sheet
// positions are paper millimetres with the origin at the sheet's lower-left corner and Y up; "model" or "world"
// points are design coordinates in mm. A view's scale ("1:2") maps model mm to paper mm. Views are computed by
// DrawingEngine (hidden-line removal of the bodies seen from the view direction); these operators only edit the
// drawing data in Document.Drawing and ask the engine where views landed when they need to.

/// <summary>Shared helpers of the drawing operators.</summary>
internal static class DrawingOpsUtil
{
    public static DrawingData D(OpContext ctx) => ctx.Doc.Drawing;

    /// <summary>The named sheet, else the sheet of <paramref name="viewHint"/>, else the first (created when there is none).</summary>
    public static DrawingSheet Sheet(OpContext ctx, string? name, string? viewHint = null)
    {
        var d = D(ctx);
        if (!string.IsNullOrWhiteSpace(name)) return d.FindSheet(name) ?? throw new ArgumentException($"No drawing sheet '{name}'.");
        if (!string.IsNullOrWhiteSpace(viewHint) && d.FindView(viewHint) is { } fv) return fv.Sheet;
        if (d.Sheets.Count == 0) d.Sheets.Add(new DrawingSheet { Id = d.NewId("sheet"), Name = "Sheet1" });
        return d.Sheets[0];
    }

    public static (DrawingSheet Sheet, DrawingView View) View(OpContext ctx, string idOrName)
    {
        var d = D(ctx);
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            var first = d.Sheets.SelectMany(s => s.Views.Select(v => (s, v))).FirstOrDefault();
            if (first.v != null) return first;
            throw new ArgumentException("No drawing view (create a base view first).");
        }
        return d.FindView(idOrName) ?? throw new ArgumentException($"No drawing view '{idOrName}'.");
    }

    /// <summary>
    /// Where every view of the sheet lands (position, scale, sheet bounds), keyed by view id. wait: true blocks until
    /// the view geometry is computed, since operators need real bounds.
    /// </summary>
    public static Dictionary<string, PlacedView> Place(OpContext ctx, DrawingSheet sheet) => DrawingEngine.For(ctx.Session).Place(D(ctx), sheet, wait: true);

    /// <summary>
    /// The drawing frame inside the paper edge, in sheet mm: a 10 mm margin all round, except a 20 mm left margin on
    /// ISO sheets (the filing margin).
    /// </summary>
    public static Box2d Frame(DrawingSheet sheet)
    {
        var (W, H) = sheet.Paper;
        double left = sheet.IsAnsi ? SheetComposer.Margin : 20;
        return new Box2d(new Vec2d(left, SheetComposer.Margin), new Vec2d(W - SheetComposer.Margin, H - SheetComposer.Margin));
    }

    /// <summary>Unit sheet direction from a name (right, left, top/up, bottom/down, iso / top-right ...).</summary>
    public static Vec2d? Direction(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "right" => new Vec2d(1, 0), "left" => new Vec2d(-1, 0), "top" or "up" or "above" => new Vec2d(0, 1), "bottom" or "down" or "below" => new Vec2d(0, -1),
        "iso" or "top-right" or "up-right" => new Vec2d(1, 1).Normalized(), "top-left" or "up-left" => new Vec2d(-1, 1).Normalized(),
        "bottom-right" or "down-right" => new Vec2d(1, -1).Normalized(), "bottom-left" or "down-left" => new Vec2d(-1, -1).Normalized(),
        _ => null,
    };

    /// <summary>Snaps a free sheet direction to the 8 placement directions.</summary>
    public static Vec2d Snap8(Vec2d d)
    {
        // Round the angle to the nearest multiple of 45° and rebuild a unit vector. cos/sin of 90° etc. are not
        // exactly zero in floating point, so tiny components are zeroed: callers test X != 0 / Y != 0 to tell
        // orthogonal from diagonal directions.
        double a = Math.Round(d.Angle / (Math.PI / 4)) * (Math.PI / 4);
        var v = Vec2d.FromAngle(a);
        return new Vec2d(Math.Abs(v.X) < 1e-9 ? 0 : v.X, Math.Abs(v.Y) < 1e-9 ? 0 : v.Y);
    }

    /// <summary>Moves a new child view so its bounds keep <paramref name="gap"/> mm from the parent's along <paramref name="dir"/>.</summary>
    public static void SpaceFromParent(OpContext ctx, DrawingSheet sheet, DrawingView child, PlacedView parent, Vec2d dir, double gap = 22)
    {
        var placed = Place(ctx, sheet);
        if (!placed.TryGetValue(child.Id, out var pc) || pc.SheetBounds.IsEmpty || parent.SheetBounds.IsEmpty) return;
        // Shift the child along each axis the direction has a real component in (|x|, |y| > 0.3 covers the
        // diagonals, whose components are ±0.707) so its near edge sits gap mm beyond the parent's far edge.
        var pb = parent.SheetBounds; var cb = pc.SheetBounds;
        var p = child.Position;
        if (dir.X > 0.3) p = new Vec2d(p.X + (pb.Max.X + gap - cb.Min.X), p.Y);
        if (dir.X < -0.3) p = new Vec2d(p.X - (cb.Max.X - (pb.Min.X - gap)), p.Y);
        if (dir.Y > 0.3) p = new Vec2d(p.X, p.Y + (pb.Max.Y + gap - cb.Min.Y));
        if (dir.Y < -0.3) p = new Vec2d(p.X, p.Y - (cb.Max.Y - (pb.Min.Y - gap)));
        child.Position = p;
    }

    /// <summary>A view name not used on any sheet (names address views in scripts).</summary>
    public static string Unique(DrawingData d, string baseName)
    {
        var views = d.Sheets.SelectMany(s => s.Views).ToList();
        if (views.All(v => !string.Equals(v.Name, baseName, StringComparison.OrdinalIgnoreCase))) return baseName;
        for (int i = 2; ; i++) if (views.All(v => !string.Equals(v.Name, $"{baseName} {i}", StringComparison.OrdinalIgnoreCase))) return $"{baseName} {i}";
    }

    /// <summary>
    /// Default view name from an orientation: "front" → "Front", "iso" → "Isometric", "view:Lid" → "Lid".
    /// </summary>
    public static string Title(string orientation) => orientation.Trim().ToLowerInvariant() switch
    {
        "iso" or "isometric" or "iso-right" => "Isometric", "iso-left" => "Isometric Left", var o when o.StartsWith("view:") => orientation[5..],
        var o => o.Length > 0 ? char.ToUpperInvariant(o[0]) + o[1..] : "View",
    };
}

[Operator("drawing.new_sheet", "New Sheet", Description = "Add a drawing sheet (ISO A4–A0 or ANSI A–E).", Icon = "drawing_sheet")]
public sealed class DrawingNewSheetOp : Operator
{
    [Prop("Size")] public SheetSize Size { get; set; } = SheetSize.AnsiB;
    [Prop("Orientation")] public SheetOrientation Orientation { get; set; } = SheetOrientation.Landscape;
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Title", Description = "This sheet's title (empty = the drawing's).")] public string Title { get; set; } = "";
    [Prop("Part Number", Description = "This sheet's drawing number (empty = the drawing's).")] public string PartNumber { get; set; } = "";
    /// <summary>Id of the sheet created.</summary>
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var name = string.IsNullOrWhiteSpace(Name) ? $"Sheet{d.Sheets.Count + 1}" : Name.Trim();
        if (d.FindSheet(name) != null) return Fail(ctx, $"A sheet named '{name}' exists.");
        var s = new DrawingSheet { Id = d.NewId("sheet"), Name = name, Size = Size, Orientation = Orientation, Title = Title, PartNumber = PartNumber };
        d.Sheets.Add(s);
        Created = s.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("drawing.edit_sheet", "Sheet Settings", Description = "Change a sheet's size, orientation, name or title-block scale.", Icon = "drawing_sheet")]
public sealed class DrawingEditSheetOp : Operator
{
    [Prop("Sheet")] public string Sheet { get; set; } = "";
    [Prop("Size")] public SheetSize? Size { get; set; }
    [Prop("Orientation")] public SheetOrientation? Orientation { get; set; }
    [Prop("Name")] public string? Name { get; set; }
    [Prop("Scale")] public string? Scale { get; set; }
    [Prop("Title Block")] public bool? TitleBlock { get; set; }
    [Prop("Title", Description = "This sheet's title (empty = the drawing's).")] public string? Title { get; set; }
    [Prop("Part Number", Description = "This sheet's drawing number (empty = the drawing's).")] public string? PartNumber { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = DrawingOpsUtil.Sheet(ctx, Sheet);
        if (Title != null) s.Title = Title;
        if (PartNumber != null) s.PartNumber = PartNumber;
        if (Size is { } sz) s.Size = sz;
        if (Orientation is { } o) s.Orientation = o;
        if (!string.IsNullOrWhiteSpace(Name)) s.Name = Name.Trim();
        if (Scale != null) s.Scale = Scale;
        if (TitleBlock is { } tb) s.TitleBlock = tb;
        return OpStatus.Finished;
    }
}

[Operator("drawing.delete_sheet", "Delete Sheet", Icon = "delete")]
public sealed class DrawingDeleteSheetOp : Operator
{
    [Prop("Sheet")] public string Sheet { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var s = d.FindSheet(Sheet) ?? (string.IsNullOrEmpty(Sheet) ? d.Sheets.LastOrDefault() : null);
        if (s == null) return Fail(ctx, $"No sheet '{Sheet}'.");
        d.Sheets.Remove(s);
        return OpStatus.Finished;
    }
}

[Operator("drawing.title_block", "Title Block", Description = "Fill in the title block (company, title, part number, revision, material, finish, drawn/checked).", Icon = "drawing_title")]
public sealed class DrawingTitleBlockOp : Operator
{
    [Prop("Company")] public string? Company { get; set; }
    [Prop("Title")] public string? Title { get; set; }
    [Prop("Part Number")] public string? PartNumber { get; set; }
    [Prop("Revision")] public string? Revision { get; set; }
    [Prop("Material")] public string? Material { get; set; }
    [Prop("Finish")] public string? Finish { get; set; }
    [Prop("Drawn By")] public string? DrawnBy { get; set; }
    [Prop("Date", Description = "Empty string keeps it blank; \"today\" inserts the date.")] public string? Date { get; set; }
    [Prop("Checked By")] public string? CheckedBy { get; set; }
    [Prop("Checked Date")] public string? CheckedDate { get; set; }
    [Prop("Weight")] public string? Weight { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var t = ctx.Doc.Drawing.TitleBlock;
        static string D(string v) => v.Equals("today", StringComparison.OrdinalIgnoreCase) ? DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : v;
        if (Company != null) t.Company = Company;
        if (Title != null) t.Title = Title;
        if (PartNumber != null) t.PartNumber = PartNumber;
        if (Revision != null) t.Revision = Revision;
        if (Material != null) t.Material = Material;
        if (Finish != null) t.Finish = Finish;
        if (DrawnBy != null) t.DrawnBy = DrawnBy;
        if (Date != null) t.Date = D(Date);
        if (CheckedBy != null) t.CheckedBy = CheckedBy;
        if (CheckedDate != null) t.CheckedDate = D(CheckedDate);
        if (Weight != null) t.Weight = Weight;
        return OpStatus.Finished;
    }
}

[Operator("drawing.settings", "Drafting Standard", Description = "Projection angle, units, decimals, general tolerances and the general notes.", Icon = "gear")]
public sealed class DrawingSettingsOp : Operator
{
    [Prop("Projection")] public ProjectionAngle? Projection { get; set; }
    [Prop("Units", Description = "design (follow the design's unit), millimeters or inches.")] public DrawingUnitsChoice? Units { get; set; }
    [Prop("Decimals")] public int? Decimals { get; set; }
    [Prop("Text Height")] public double? TextHeight { get; set; }
    [Prop("Tolerance .X")] public double? Tol1 { get; set; }
    [Prop("Tolerance .XX")] public double? Tol2 { get; set; }
    [Prop("Tolerance .XXX")] public double? Tol3 { get; set; }
    [Prop("Angle Tolerance")] public double? AngleTol { get; set; }
    [Prop("Notes", Description = "General notes, one per line (\\n); {TOL}, {UNITS} and {BREAK} (the edge break, 0.2-0.5 mm in the unit) expand. \"default\" restores the defaults.")] public string? Notes { get; set; }
    [Prop("Zones")] public bool? Zones { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        // Only the arguments given are changed (all are nullable); limits keep text and precision legible.
        var d = ctx.Doc.Drawing; var s = d.Settings;
        if (Projection is { } p) s.Projection = p;
        if (Units is { } u) s.UnitsChoice = u;
        // Decimals and the tolerances go to the unit the drawing is in now (each unit keeps its own).
        bool inch = s.Units == DrawingUnits.Inches;
        if (Decimals is { } dec) s.Decimals = Math.Clamp(dec, 0, 6);
        if (TextHeight is { } th) s.TextHeight = Math.Clamp(th, 1, 20);
        if (Tol1 is { } t1) s.Tol1 = t1;
        if (Tol2 is { } t2) { if (inch) s.InchTol2 = t2; else s.Tol2 = t2; }
        if (Tol3 is { } t3) { if (inch) s.InchTol3 = t3; else s.Tol3 = t3; }
        if (AngleTol is { } at) s.AngleTol = at;
        if (Zones is { } z) s.Zones = z;
        // Notes = null means "use the built-in default notes"; otherwise one note per non-empty line.
        if (Notes != null) d.Notes = Notes.Trim().Equals("default", StringComparison.OrdinalIgnoreCase) ? null : Notes.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        return OpStatus.Finished;
    }
}

[Operator("drawing.base_view", "Base View", Description = "Place a view of the model (or selected bodies) from a standard direction or named view.", Icon = "drawing_base")]
public sealed class DrawingBaseViewOp : Operator
{
    [Prop("Sheet")] public string Sheet { get; set; } = "";
    [Prop("Orientation", Description = "front, back, top, bottom, left, right, iso, iso-left, x,y,z or view:<named view>")] public string Orientation { get; set; } = "front";
    [Prop("Bodies", Subtype = PropSubtype.BodySelection, Description = "Empty = selected bodies, else every visible body.")] public List<string> Bodies { get; set; } = new();
    [Prop("Position", Description = "Sheet position (mm) of the view centre; empty = automatic.")] public Vec2d? Position { get; set; }
    [Prop("Scale", Description = "1:1, 1:2, 2:1 ... or auto (largest standard scale that leaves room for projected views).")] public string Scale { get; set; } = "auto";
    [Prop("Hidden Lines")] public bool HiddenLines { get; set; }
    [Prop("Tangent Edges")] public bool TangentEdges { get; set; } = true;
    [Prop("Name")] public string Name { get; set; } = "";
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (ViewFrame.Standard(Orientation) == null && !Orientation.StartsWith("view:", StringComparison.OrdinalIgnoreCase))
            return Fail(ctx, $"Unknown orientation '{Orientation}'.");
        var d = ctx.Doc.Drawing;
        var sheet = DrawingOpsUtil.Sheet(ctx, Sheet);
        var bodies = Bodies.Count > 0 ? Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList() : ctx.Selection.Items.Where(i => i.Kind is Data.SelKind.Body).Select(i => i.Key).Distinct().ToList();
        var v = new DrawingView
        {
            Id = d.NewId("view"), Kind = DrawingViewKind.Base, Orientation = Orientation.Trim().ToLowerInvariant(), Bodies = bodies,
            HiddenLines = HiddenLines, TangentEdges = TangentEdges, Name = DrawingOpsUtil.Unique(d, string.IsNullOrWhiteSpace(Name) ? DrawingOpsUtil.Title(Orientation) : Name),
        };
        var frame = DrawingOpsUtil.Frame(sheet);
        var engine = DrawingEngine.For(ctx.Session);
        sheet.Views.Add(v);
        if (Scale.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Scale))
        {
            // Projected size of the bodies at 1:1; leave room for two more views across and up.
            // Hlr = hidden-line removal result (the visible and hidden edges as 2D lines in the view plane).
            // The view may fill 40 % of the frame width and 45 % of the height above the title block; Fit rounds the
            // ratio down to a standard scale (1:2, 1:5, 2:1, ...). 100 mm is assumed when nothing is visible.
            var geo = engine.Geometry(d, sheet, v);
            var b = geo?.Hlr.Bounds ?? Box2d.Empty;
            double w = b.IsEmpty ? 100 : Math.Max(1e-3, b.Max.X - b.Min.X), h = b.IsEmpty ? 100 : Math.Max(1e-3, b.Max.Y - b.Min.Y);
            double fw = frame.Max.X - frame.Min.X, fh = frame.Max.Y - frame.Min.Y - SheetComposer.TitleHeight;
            v.Scale = DrawingScale.Format(DrawingScale.Fit(Math.Min(fw * 0.4 / w, fh * 0.45 / h)));
        }
        else v.Scale = DrawingScale.Format(DrawingScale.Parse(Scale));
        // Default position: lower-left part of the free area (28 % across, 32 % up above the title block), the
        // usual place of the front view, leaving room for projected views to its right and above.
        v.Position = Position ?? new Vec2d(frame.Min.X + (frame.Max.X - frame.Min.X) * 0.28, frame.Min.Y + SheetComposer.TitleHeight + (frame.Max.Y - frame.Min.Y - SheetComposer.TitleHeight) * 0.32);
        Created = v.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("drawing.projected_view", "Projected View", Description = "Project a view from a parent view (third or first angle); it stays aligned with the parent.", Icon = "drawing_projected")]
public sealed class DrawingProjectedViewOp : Operator
{
    [Prop("Parent")] public string Parent { get; set; } = "";
    [Prop("Direction", Description = "right, left, top, bottom (orthographic) or top-right, top-left ... (isometric); empty = from the position.")] public string Direction { get; set; } = "";
    [Prop("Position", Description = "Sheet position (mm); empty = automatic spacing.")] public Vec2d? Position { get; set; }
    [Prop("Scale", Description = "Empty = the parent's scale.")] public string Scale { get; set; } = "";
    [Prop("Hidden Lines")] public bool? HiddenLines { get; set; }
    [Prop("Name")] public string Name { get; set; } = "";
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, parent) = DrawingOpsUtil.View(ctx, Parent);
        if (parent.Kind == DrawingViewKind.Detail) return Fail(ctx, "Project from a base, projected or section view.");
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        var pp = placed[parent.Id];
        Vec2d dir;
        if (DrawingOpsUtil.Direction(Direction) is { } nd) dir = nd;
        else if (Position is { } pos && Vec2d.Distance(pos, pp.Position) > 1e-6) dir = DrawingOpsUtil.Snap8(pos - pp.Position);
        else return Fail(ctx, "Give a direction (right, top, ...) or a position.");
        dir = DrawingOpsUtil.Snap8(dir);
        bool diagonal = dir.X != 0 && dir.Y != 0;
        var engine = DrawingEngine.For(ctx.Session);
        var v = new DrawingView
        {
            Id = d.NewId("view"), Kind = DrawingViewKind.Projected, ParentId = parent.Id, ProjectDir = dir, Scale = Scale,
            HiddenLines = HiddenLines ?? (!diagonal && parent.HiddenLines), TangentEdges = parent.TangentEdges, Aligned = !diagonal,
            Position = Position ?? pp.Position + dir * 10,
        };
        var frame = engine.FrameOf(d, sheet, v);
        v.Name = DrawingOpsUtil.Unique(d, string.IsNullOrWhiteSpace(Name) ? NameOf(frame, diagonal) : Name);
        sheet.Views.Add(v);
        if (Position == null) DrawingOpsUtil.SpaceFromParent(ctx, sheet, v, pp, dir);
        Created = v.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }

    private static string NameOf(ViewFrame f, bool diagonal)
    {
        if (diagonal) return "Isometric";
        foreach (var n in new[] { "front", "back", "top", "bottom", "left", "right" })
            if (ViewFrame.Standard(n)!.Value.Toward.ApproxEquals(f.Toward, 1e-6)) return DrawingOpsUtil.Title(n);
        return "Projected";
    }
}

[Operator("drawing.section_view", "Section View",
    Description = "Section along a cutting line through a parent view (hatched, labelled A-A, with a cutting-plane line): full (one plane), offset (a stepped line through several points) or half (half cut, half outside, divided by a centre line).",
    Icon = "drawing_section")]
public sealed class DrawingSectionViewOp : Operator
{
    [Prop("Parent")] public string Parent { get; set; } = "";
    [Prop("Type", Description = "Full: start/end or point. Offset: points= or model_points= the stepped cut passes through. Half: start = the axis, end = the outer end of the cut leg (or point= on the axis with orientation and leg).")]
    public SectionType Type { get; set; } = SectionType.Full;
    [Prop("Start", Description = "Cutting line start on the sheet (mm). Half: the axis point where the cut turns.")] public Vec2d? Start { get; set; }
    [Prop("End", Description = "Cutting line end on the sheet (mm). Half: the outer end of the cut leg.")] public Vec2d? End { get; set; }
    [Prop("Point", Description = "Alternative: a model point (world mm) the cut passes through (half: on the axis), with Orientation.")] public Vec3d? Point { get; set; }
    [Prop("Points", Description = "Offset: sheet points (mm) the stepped cut passes through (they snap to hole centres and vertices within 3 mm).")] public List<Vec2d> Points { get; set; } = new();
    [Prop("Model Points", Description = "Offset: world points (mm) the stepped cut passes through, e.g. hole centres.")] public List<Vec3d> ModelPoints { get; set; } = new();
    [Prop("Orientation", Description = "Cut direction on the parent: vertical or horizontal (empty: vertical; offset sections: along the points' larger spread).")] public string Orientation { get; set; } = "";
    [Prop("Leg", Description = "Half sections with Point: the half of the cutting line that is cut — up, down, left or right (default up / right).")] public string Leg { get; set; } = "";
    [Prop("Side", Description = "Where the section view goes: right, left, top, bottom; empty = from the position.")] public string Side { get; set; } = "";
    [Prop("Position", Description = "Sheet position (mm); empty = automatic.")] public Vec2d? Position { get; set; }
    [Prop("Label")] public string Label { get; set; } = "";
    [Prop("Scale")] public string Scale { get; set; } = "";
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, parent) = DrawingOpsUtil.View(ctx, Parent);
        if (parent.Kind == DrawingViewKind.Detail) return Fail(ctx, "Cut a base, projected or section view.");
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        var pp = placed[parent.Id];
        // The cutting line a→b is worked out in the parent's view-plane coordinates (model mm, not sheet mm):
        // pp.FromSheet converts picked sheet points, pp.Frame.Project converts world points.
        Vec2d a, b;
        var path = new List<Vec2d>();
        bool horizontal = Orientation.Trim().StartsWith("h", StringComparison.OrdinalIgnoreCase);
        if (Type == SectionType.Offset)
        {
            // Points the cut passes through, in the parent's view plane.
            var pts = new List<Vec2d>();
            foreach (var sp in Points) pts.Add(pp.FromSheet(DrawingSnap.Points(pp, sp, 3).FirstOrDefault()?.Sheet ?? sp));
            foreach (var mp in ModelPoints) pts.Add(pp.Frame.Project(mp));
            if (pts.Count < 2) return Fail(ctx, "An offset section needs at least two points to pass through (points= on the sheet or model_points=).");
            var box = Box2d.Empty; foreach (var q in pts) box.Add(q);
            // No orientation (or "auto"): run the cut along the points' larger spread. The stepped path visits the
            // points in order along e, so two points at the same position along e but apart across it cannot both be
            // reached by one staircase: reject that with a hint to turn the cut.
            if (Orientation.Trim().Length == 0 || Orientation.Trim().StartsWith("a", StringComparison.OrdinalIgnoreCase)) horizontal = box.Max.X - box.Min.X >= box.Max.Y - box.Min.Y;
            var e = horizontal ? new Vec2d(1, 0) : new Vec2d(0, 1);
            var sorted = pts.OrderBy(q => Vec2d.Dot(q, e)).ToList();
            for (int i = 1; i < sorted.Count; i++)
                if (Math.Abs(Vec2d.Dot(sorted[i] - sorted[i - 1], e)) < 1e-6 && Math.Abs(Vec2d.Dot(sorted[i] - sorted[i - 1], e.Perp())) > 1e-6)
                    return Fail(ctx, $"Two of the points lie on one line across a {(horizontal ? "horizontal" : "vertical")} cut; use orientation=\"{(horizontal ? "vertical" : "horizontal")}\".");
            path = SectionCuts.OffsetPath(pts, e);
            if (path.Count < 2) return Fail(ctx, "The points coincide.");
            // For an offset section a→b only gives the general cut direction (the stored path holds the steps).
            a = path[0]; b = path[0] + e * 10;
        }
        else if (Start is { } s0 && End is { } s1) { a = pp.FromSheet(s0); b = pp.FromSheet(s1); }
        else if (Point is { } p3)
        {
            var q = pp.Frame.Project(p3);
            var along = horizontal ? new Vec2d(1, 0) : new Vec2d(0, 1);
            if (Type == SectionType.Half)
            {
                var leg = Leg.Trim().ToLowerInvariant();
                double sign = leg is "down" or "bottom" or "left" or "-" ? -1 : 1;
                a = q; b = q + along * (sign * 10);
            }
            else { a = q - along * 10; b = q + along * 10; }
        }
        else return Fail(ctx, Type == SectionType.Half ? "Give the axis point and the outer end of the cut leg (start and end on the sheet), or a model point on the axis." : "Give the cutting line (start and end on the sheet) or a model point.");
        if (Vec2d.Distance(a, b) < 1e-6) return Fail(ctx, "The cutting line has no length.");
        // Snap nearly horizontal/vertical cuts so the section stays aligned.
        // (0.02 on a unit vector component is within about 1.1° of the axis.)
        var dl = (b - a).Normalized();
        if (Math.Abs(dl.X) < 0.02) b = new Vec2d(a.X, b.Y);
        if (Math.Abs(dl.Y) < 0.02) b = new Vec2d(b.X, a.Y);
        // n, perpendicular to the cut, is the viewing direction of the section and the side its view is placed
        // on; it is flipped to point toward the requested side (or position), else to the right or up.
        var n = (b - a).Normalized().Perp();
        Vec2d side;
        if (DrawingOpsUtil.Direction(Side) is { } sd) side = sd;
        else if (Position is { } pos) side = pos - pp.ToSheet((a + b) * 0.5);
        else side = Math.Abs(n.X) >= Math.Abs(n.Y) ? new Vec2d(1, 0) : new Vec2d(0, 1);
        if (Vec2d.Dot(n, side) < 0) n = -n;
        var label = string.IsNullOrWhiteSpace(Label) ? d.NextLabel() : Label.Trim().ToUpperInvariant();
        var v = new DrawingView
        {
            Id = d.NewId("view"), Kind = DrawingViewKind.Section, SectionType = Type, ParentId = parent.Id, ProjectDir = n, CutStart = a, CutEnd = b, CutPath = path, Label = label,
            Name = DrawingOpsUtil.Unique(d, $"Section {label}-{label}"), Scale = Scale, HiddenLines = false, TangentEdges = parent.TangentEdges,
            Position = Position ?? pp.Position + n * 10,
        };
        sheet.Views.Add(v);
        if (Position == null) DrawingOpsUtil.SpaceFromParent(ctx, sheet, v, pp, n);
        Created = v.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("drawing.detail_view", "Detail View", Description = "Magnified view of a circular area of a parent view, labelled with a letter.", Icon = "drawing_detail")]
public sealed class DrawingDetailViewOp : Operator
{
    [Prop("Parent")] public string Parent { get; set; } = "";
    [Prop("Center", Description = "Centre of the detail circle on the sheet (mm).")] public Vec2d? Center { get; set; }
    [Prop("Point", Description = "Alternative: model point (world mm) at the centre.")] public Vec3d? Point { get; set; }
    [Prop("Radius", Description = "Radius of the circle on the parent, sheet mm.")] public double Radius { get; set; } = 10;
    [Prop("Scale", Description = "Empty = twice the parent's.")] public string Scale { get; set; } = "";
    [Prop("Position")] public Vec2d? Position { get; set; }
    [Prop("Label")] public string Label { get; set; } = "";
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, parent) = DrawingOpsUtil.View(ctx, Parent);
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        var pp = placed[parent.Id];
        Vec2d c;
        if (Center is { } cs) c = pp.FromSheet(cs);
        else if (Point is { } p3) c = pp.Frame.Project(p3);
        else return Fail(ctx, "Give the detail centre (sheet) or a model point.");
        if (!(Radius > 0)) return Fail(ctx, "Radius must be positive.");
        var label = string.IsNullOrWhiteSpace(Label) ? d.NextLabel() : Label.Trim().ToUpperInvariant();
        double scale = string.IsNullOrWhiteSpace(Scale) ? pp.Scale * 2 : DrawingScale.Parse(Scale, pp.Scale * 2);
        // The circle is stored in view-plane units: Radius is sheet mm on the parent, so ÷ parent scale gives model mm.
        var v = new DrawingView
        {
            Id = d.NewId("view"), Kind = DrawingViewKind.Detail, ParentId = parent.Id, DetailCenter = c, DetailRadius = Radius / pp.Scale, Label = label,
            Name = DrawingOpsUtil.Unique(d, $"Detail {label}"), Scale = DrawingScale.Format(scale), CenterMarks = parent.CenterMarks,
        };
        if (Position is { } pos) v.Position = pos;
        else
        {
            // Default: to the right of the parent, 25 mm clear of it; r is the detail's radius on the sheet at its
            // own (magnified) scale.
            var b = pp.SheetBounds; double r = Radius / pp.Scale * scale;
            v.Position = new Vec2d(b.IsEmpty ? pp.Position.X + 80 : b.Max.X + 25 + r, pp.Position.Y);
        }
        sheet.Views.Add(v);
        Created = v.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("drawing.edit_view", "Edit View", Description = "Change a view's scale, orientation, line display, label or name.", Icon = "edit")]
public sealed class DrawingEditViewOp : Operator
{
    [Prop("View")] public string View { get; set; } = "";
    [Prop("Scale")] public string? Scale { get; set; }
    [Prop("Orientation", Description = "Base views: the side shown (front, back, top, bottom, left, right, iso, iso-left), x,y,z toward the viewer, or view:<named view>.")] public string? Orientation { get; set; }
    [Prop("Turn", Description = "Base views: the picture's turn on the sheet in degrees anticlockwise (0, 90, 180, 270); +90 or -90 turns it from where it is.")] public string? Turn { get; set; }
    [Prop("Front Face", Description = "Base views: a sheet point (mm) on a flat face of the part; the view then looks straight at that face.")] public Vec2d? FrontFace { get; set; }
    [Prop("Hidden Lines")] public bool? HiddenLines { get; set; }
    [Prop("Tangent Edges")] public bool? TangentEdges { get; set; }
    [Prop("Center Marks")] public bool? CenterMarks { get; set; }
    [Prop("Center Lines")] public bool? CenterLines { get; set; }
    [Prop("Show Label")] public bool? ShowLabel { get; set; }
    [Prop("Label")] public string? Label { get; set; }
    [Prop("Name")] public string? Name { get; set; }
    [Prop("Aligned")] public bool? Aligned { get; set; }
    [Prop("Hatch Spacing")] public double? HatchSpacing { get; set; }
    [Prop("Hatch Angle")] public double? HatchAngle { get; set; }
    [Prop("Bodies", Subtype = PropSubtype.BodySelection)] public List<string>? Bodies { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var (_, v) = DrawingOpsUtil.View(ctx, View);
        // An empty scale on a child view means "follow the parent's scale".
        if (Scale != null) v.Scale = string.IsNullOrWhiteSpace(Scale) && v.IsChild ? "" : DrawingScale.Format(DrawingScale.Parse(Scale));
        if (Orientation != null || Turn != null || FrontFace != null)
        {
            if (v.Kind != DrawingViewKind.Base) return Fail(ctx, "Only base views have an orientation: the other views follow theirs.");
            var d = DrawingOpsUtil.D(ctx);
            var engine = DrawingEngine.For(ctx.Session);
            string orientation = v.Orientation; int turn = v.Turn;
            if (FrontFace is { } at)
            {
                // The face under the point, seen from the view as it is: the view will look straight at it, unturned.
                var sheet = d.Sheets.First(s => s.Views.Contains(v));
                var placed = DrawingOpsUtil.Place(ctx, sheet);
                if (!placed.TryGetValue(v.Id, out var pv)) return Fail(ctx, "The view is not on its sheet.");
                var (n, why) = engine.FlatFaceAt(d, sheet, v, pv.FromSheet(at));
                if (n is not { } normal) return Fail(ctx, why ?? "No face there.");
                orientation = SideOf(normal); turn = 0;
            }
            if (Orientation != null)
            {
                var o = Orientation.Trim().ToLowerInvariant();
                if (ViewFrame.Standard(o) == null && !o.StartsWith("view:", StringComparison.Ordinal)) return Fail(ctx, $"Unknown orientation '{Orientation}'.");
                orientation = o;
            }
            if (Turn != null)
            {
                var tt = Turn.Trim();
                if (!int.TryParse(tt.TrimStart('+'), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var deg) || deg % 90 != 0)
                    return Fail(ctx, $"Turn '{Turn}': a quarter turn is 0, 90, 180 or 270 (or +90 / -90 from where it is).");
                turn = ((((tt.StartsWith('+') || tt.StartsWith('-')) ? v.Turn + deg : deg) % 360) + 360) % 360;
            }
            // The views whose picture follows this one: it, and every view hanging on it (on any sheet).
            var follow = new List<(DrawingSheet Sheet, DrawingView View)>();
            void Add(DrawingView x)
            {
                var sh = d.Sheets.FirstOrDefault(s => s.Views.Contains(x));
                if (sh == null || follow.Any(f => f.View == x)) return;
                follow.Add((sh, x));
                foreach (var s in d.Sheets) foreach (var c in s.Views.Where(c => c.ParentId == x.Id)) Add(c);
            }
            Add(v);
            var before = follow.ToDictionary(f => f.View.Id, f => engine.FrameOf(d, f.Sheet, f.View));
            v.Orientation = orientation; v.Turn = turn;
            // Each dimension on them keeps measuring what it measured (or is marked lost when it cannot).
            foreach (var (sh, x) in follow)
            {
                var after = engine.FrameOf(d, sh, x);
                foreach (var dim in sh.Dimensions.Where(m => m.ViewId == x.Id)) DimensionAxes.Reframe(dim, before[x.Id], after);
            }
        }
        if (HiddenLines is { } h) v.HiddenLines = h;
        if (TangentEdges is { } t) v.TangentEdges = t;
        if (CenterMarks is { } cm) v.CenterMarks = cm;
        if (CenterLines is { } cl) v.CenterLines = cl;
        if (ShowLabel is { } sl) v.ShowLabel = sl;
        if (Label != null) v.Label = Label.Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(Name)) v.Name = Name.Trim();
        if (Aligned is { } al) v.Aligned = al;
        if (HatchSpacing is { } hs) v.HatchSpacing = Math.Clamp(hs, 0.5, 20);
        if (HatchAngle is { } ha) v.HatchAngle = ha;
        if (Bodies != null) v.Bodies = Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList();
        return OpStatus.Finished;
    }

    /// <summary>The orientation that looks straight at a face with this outward normal: one of the six sides when the
    /// face faces along an axis, otherwise the direction itself ("x,y,z").</summary>
    public static string SideOf(Vec3d normal)
    {
        foreach (var side in DrawingView.Sides)
            if (ViewFrame.Standard(side)!.Value.Toward.ApproxEquals(normal, 1e-6)) return side;
        return FormattableString.Invariant($"{normal.X:R},{normal.Y:R},{normal.Z:R}");
    }
}

[Operator("drawing.move", "Move Drawing Item", Description = "Move a view (aligned views slide along their alignment), a note, a dimension's text, a feature control frame (its upper left corner) or a datum symbol (its letter box).", Icon = "move")]
public sealed class DrawingMoveOp : Operator
{
    [Prop("Item", Description = "View, note, dimension, feature control frame or datum id (or view name).")] public string Item { get; set; } = "";
    [Prop("Position", Description = "New sheet position (mm). Dimensions: the point the dimension line / text should pass through. Frames: the upper left corner; datums: the letter box centre.")] public Vec2d Position { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        if (d.FindView(Item) is { } fv)
        {
            // Aligned children follow along their alignment axis at layout time; free views keep their place.
            fv.View.Position = Position;
            return OpStatus.Finished;
        }
        if (d.FindNote(Item) is { } fn) { fn.Note.Position = Position; return OpStatus.Finished; }
        if (d.FindFeatureControl(Item) is { } ff)
        {
            // The offset is kept relative to the attachment, so the frame follows its dimension or geometry.
            SheetComposer.Compose(ctx.Session, ff.Sheet, wait: true, out var layout);
            ff.Frame.Offset = Position - (layout.AnnotationBases.TryGetValue(ff.Frame.Id, out var b) ? b : Vec2d.Zero);
            return OpStatus.Finished;
        }
        if (d.FindDatum(Item) is { } fdt)
        {
            SheetComposer.Compose(ctx.Session, fdt.Sheet, wait: true, out var layout);
            fdt.Datum.Offset = Position - (layout.AnnotationBases.TryGetValue(fdt.Datum.Id, out var b) ? b : Vec2d.Zero);
            return OpStatus.Finished;
        }
        if (d.FindDimension(Item) is { } fd)
        {
            var placed = DrawingOpsUtil.Place(ctx, fd.Sheet);
            if (!placed.TryGetValue(fd.Dim.ViewId, out var pv)) return Fail(ctx, "The dimension's view is missing.");
            DimensionPlacement.MoveTo(pv, fd.Dim, Position);
            return OpStatus.Finished;
        }
        return Fail(ctx, $"No drawing item '{Item}'.");
    }
}

[Operator("drawing.delete", "Delete Drawing Items", Description = "Delete views (with their section/detail/projected children and dimensions), dimensions, notes, feature control frames, datum symbols and broken-out sections. GD&T attached to a deleted dimension or view stays where it was, unattached.", Icon = "delete")]
public sealed class DrawingDeleteOp : Operator
{
    [Prop("Items", Description = "Ids or view names.")] public List<string> Items { get; set; } = new();

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        int n = 0;
        // Where every frame and datum is now (to leave detached ones in place).
        var positions = new Dictionary<string, Vec2d>();
        foreach (var sh in d.Sheets.Where(x => x.FeatureControls.Count + x.Datums.Count > 0))
        {
            SheetComposer.Compose(ctx.Session, sh, wait: true, out var layout);
            foreach (var (k, v) in layout.AnnotationPositions) positions[k] = v;
        }
        void Detach(DrawingSheet sheet, Func<string?, string?, bool> lost)
        {
            foreach (var f in sheet.FeatureControls.Where(f => lost(f.DimensionId, f.ViewId)))
            { f.Offset = positions.TryGetValue(f.Id, out var p) ? p : f.Offset; f.DimensionId = null; f.ViewId = null; f.Target = null; }
            foreach (var x in sheet.Datums.Where(x => lost(x.DimensionId, x.ViewId)))
            { x.Offset = positions.TryGetValue(x.Id, out var p) ? p : x.Offset; x.DimensionId = null; x.ViewId = null; x.Target = null; }
        }
        foreach (var id in Items)
        {
            if (d.FindView(id) is { } fv)
            {
                // The view and every view derived from it, at any depth (fixed-point sweep over the parent links),
                // then their dimensions; notes pointing at them keep their text but lose their leader.
                var remove = new HashSet<string> { fv.View.Id };
                bool grew = true;
                while (grew) { grew = false; foreach (var v in fv.Sheet.Views) if (v.ParentId != null && remove.Contains(v.ParentId) && remove.Add(v.Id)) grew = true; }
                var dims = fv.Sheet.Dimensions.Where(x => remove.Contains(x.ViewId)).Select(x => x.Id).ToHashSet();
                Detach(fv.Sheet, (dim, view) => (dim != null && dims.Contains(dim)) || (view != null && remove.Contains(view)));
                n += fv.Sheet.Views.RemoveAll(v => remove.Contains(v.Id));
                fv.Sheet.Dimensions.RemoveAll(x => remove.Contains(x.ViewId));
                fv.Sheet.Notes.ForEach(x => { if (x.ViewId != null && remove.Contains(x.ViewId)) { x.ViewId = null; x.Leader = null; } });
                continue;
            }
            if (d.FindDimension(id) is { } fd) { Detach(fd.Sheet, (dim, _) => dim == fd.Dim.Id); fd.Sheet.Dimensions.Remove(fd.Dim); n++; continue; }
            if (d.FindNote(id) is { } fnote) { fnote.Sheet.Notes.Remove(fnote.Note); n++; continue; }
            if (d.FindFeatureControl(id) is { } ff) { ff.Sheet.FeatureControls.Remove(ff.Frame); n++; continue; }
            if (d.FindDatum(id) is { } fdt) { fdt.Sheet.Datums.Remove(fdt.Datum); n++; continue; }
            if (d.FindBreakOut(id) is { } fb) { fb.View.BreakOuts.Remove(fb.BreakOut); n++; continue; }
        }
        if (n == 0) return Fail(ctx, "Nothing to delete.");
        return OpStatus.Finished;
    }
}

[Operator("drawing.dimension", "Dimension", Description = "Dimension view geometry: horizontal, vertical, aligned, radius, diameter, angle, ordinate or hole callout. Points snap to vertices, circle centres and edges.", Icon = "dimension")]
public sealed class DrawingDimensionOp : Operator
{
    [Prop("View")] public string View { get; set; } = "";
    [Prop("Kind", Description = "auto, horizontal, vertical, aligned, radius, diameter, angle, ordinate_x, ordinate_y, hole_callout")] public string Kind { get; set; } = "auto";
    [Prop("Points", Description = "Sheet points (mm) picked on the view geometry.")] public List<Vec2d> Points { get; set; } = new();
    [Prop("Model Points", Description = "Alternative: world points (mm) of vertices, hole centres or points on edges.")] public List<Vec3d> ModelPoints { get; set; } = new();
    [Prop("Offset", Description = "Placement (sheet mm); empty = automatic outside the view.")] public double? Offset { get; set; }
    [Prop("Text Position", Description = "Sheet point the text should sit at (overrides offset).")] public Vec2d? TextPosition { get; set; }
    [Prop("Leader Angle", Description = "Radius, diameter, callout: leader direction in degrees.")] public double? LeaderAngle { get; set; }
    [Prop("Decimals")] public int Precision { get; set; } = -1;
    [Prop("Tolerance")] public ToleranceKind Tolerance { get; set; }
    [Prop("Upper")] public double Upper { get; set; } = 0.1;
    [Prop("Lower")] public double Lower { get; set; } = 0.1;
    [Prop("Prefix")] public string Prefix { get; set; } = "";
    [Prop("Suffix")] public string Suffix { get; set; } = "";
    [Prop("Text")] public string Text { get; set; } = "";
    [Prop("Snap", Description = "Snap radius for sheet points (mm).")] public double Snap { get; set; } = 3;
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, view) = DrawingOpsUtil.View(ctx, View);
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        var pv = placed[view.Id];
        if (pv.Geometry == null) return Fail(ctx, "The view has no geometry.");
        int count = Points.Count + ModelPoints.Count;
        if (count == 0) return Fail(ctx, "Pick points on the view (points= sheet mm, or model_points= world mm).");
        var kindText = Kind.Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "");
        // Pick i (sheet points first, then model points) snapped to the view's geometry: P = a point (vertex, circle
        // centre, point on an edge), C = a circle or arc, L = a straight edge. Each hit carries a reference to that
        // geometry, so the dimension follows the model when it changes.
        SnapHit? P(int i) => i < Points.Count ? DrawingSnap.Points(pv, Points[i], Snap).FirstOrDefault() : DrawingSnap.PointAt3d(pv, ModelPoints[i - Points.Count]);
        SnapHit? C(int i) => i < Points.Count ? DrawingSnap.Circle(pv, Points[i], Snap) : DrawingSnap.CircleAt3d(pv, ModelPoints[i - Points.Count]);
        SnapHit? L(int i) => i < Points.Count ? DrawingSnap.Line(pv, Points[i], Snap) : DrawingSnap.LineAt3d(pv, ModelPoints[i - Points.Count]);
        var dim = new DrawingDimension
        {
            Id = d.NewId("dim"), ViewId = view.Id, Precision = Precision, Tolerance = Tolerance, Upper = Upper, Lower = Lower, Prefix = Prefix, Suffix = Suffix, Text = Text,
        };
        Vec2d Sheet(SnapHit h) => h.Sheet;
        switch (kindText)
        {
            case "auto":
                {
                    // Auto: one pick on an arc → radius, on a circle → diameter, on a straight edge → its length
                    // (horizontal/vertical when the edge is, else aligned). Two picks: two vertices or centres (not
                    // mere points on edges) → horizontal or vertical by their larger separation; two edges → angle.
                    if (count == 1)
                    {
                        if (C(0) is { } c) { dim.Kind = c.Kind == "arc" ? DimensionKind.Radius : DimensionKind.Diameter; dim.Refs.Add(c.Ref); }
                        else if (L(0) is { } l)
                        {
                            dim.Refs.Add(l.Ref);
                            RefResolver.TryLine(pv, l.Ref, out var a, out var b);
                            var dd = b - a;
                            dim.Kind = Math.Abs(dd.Y) < 1e-6 * Math.Max(1, dd.Length) ? DimensionKind.Horizontal : Math.Abs(dd.X) < 1e-6 * Math.Max(1, dd.Length) ? DimensionKind.Vertical : DimensionKind.Aligned;
                        }
                        else return Fail(ctx, "Nothing to dimension there.");
                    }
                    else
                    {
                        var l0 = L(0); var l1 = L(1);
                        var p0 = P(0); var p1 = P(1);
                        if (p0 != null && p1 != null && p0.Ref.Kind != DimRefKind.Point && p1.Ref.Kind != DimRefKind.Point)
                        {
                            dim.Refs.Add(p0.Ref); dim.Refs.Add(p1.Ref);
                            var dd = Sheet(p1) - Sheet(p0);
                            dim.Kind = Math.Abs(dd.X) >= Math.Abs(dd.Y) ? DimensionKind.Horizontal : DimensionKind.Vertical;
                        }
                        else if (l0 != null && l1 != null) { dim.Kind = DimensionKind.Angle; dim.Refs.Add(l0.Ref); dim.Refs.Add(l1.Ref); }
                        else return Fail(ctx, "Pick two vertices / centres, or two edges.");
                    }
                    break;
                }
            case "horizontal": case "vertical": case "aligned":
                {
                    dim.Kind = kindText == "horizontal" ? DimensionKind.Horizontal : kindText == "vertical" ? DimensionKind.Vertical : DimensionKind.Aligned;
                    if (count == 1)
                    {
                        var l = L(0) ?? throw new ArgumentException("No straight edge at that point.");
                        dim.Refs.Add(l.Ref);
                    }
                    else
                    {
                        var p0 = P(0) ?? throw new ArgumentException("No vertex or centre at the first point.");
                        var p1 = P(1) ?? throw new ArgumentException("No vertex or centre at the second point.");
                        dim.Refs.Add(p0.Ref); dim.Refs.Add(p1.Ref);
                    }
                    break;
                }
            case "radius": case "diameter": case "holecallout": case "callout": case "hole":
                {
                    dim.Kind = kindText == "radius" ? DimensionKind.Radius : kindText == "diameter" ? DimensionKind.Diameter : DimensionKind.HoleCallout;
                    var c = C(0) ?? throw new ArgumentException("No circle or arc (seen along its axis) at that point.");
                    dim.Refs.Add(c.Ref);
                    break;
                }
            case "angle":
                {
                    if (count < 2) return Fail(ctx, "An angle needs two edges.");
                    dim.Kind = DimensionKind.Angle;
                    dim.Refs.Add((L(0) ?? throw new ArgumentException("No straight edge at the first point.")).Ref);
                    dim.Refs.Add((L(1) ?? throw new ArgumentException("No straight edge at the second point.")).Ref);
                    break;
                }
            case "ordinatex": case "ordinatey":
                {
                    if (count < 2) return Fail(ctx, "An ordinate needs an origin and a point.");
                    dim.Kind = kindText == "ordinatex" ? DimensionKind.OrdinateX : DimensionKind.OrdinateY;
                    dim.Refs.Add((P(0) ?? throw new ArgumentException("No vertex at the origin.")).Ref);
                    dim.Refs.Add((P(1) ?? throw new ArgumentException("No vertex at the point.")).Ref);
                    break;
                }
            default: return Fail(ctx, $"Unknown dimension kind '{Kind}'.");
        }
        // Automatic placement first; explicit offset, leader angle (degrees in, radians stored) and text position
        // then override it.
        DimensionPlacement.Auto(sheet, placed, pv, dim, settings: d.Settings);
        if (Offset is { } off) dim.Offset = off;
        if (LeaderAngle is { } la) dim.LeaderAngle = MathX.Rad(la);
        if (TextPosition is { } tp) DimensionPlacement.MoveTo(pv, dim, tp);
        sheet.Dimensions.Add(dim);
        Created = dim.Id;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("drawing.hole_callout", "Hole Callout", Description = "Leader with the hole's diameter, depth or THRU, counterbore/countersink (from the Hole feature) and count.", Icon = "drawing_callout")]
public sealed class DrawingHoleCalloutOp : Operator
{
    [Prop("View")] public string View { get; set; } = "";
    [Prop("Point", Description = "Sheet point on the hole's circle.")] public Vec2d? Point { get; set; }
    [Prop("Model Point", Description = "Alternative: world point on the hole axis (e.g. its centre).")] public Vec3d? ModelPoint { get; set; }
    [Prop("Leader Angle", Description = "Degrees; empty = automatic.")] public double? LeaderAngle { get; set; }
    [Prop("Offset", Description = "Leader length outside the circle (sheet mm).")] public double? Offset { get; set; }
    [Prop("Text", Description = "Override text (\\n between lines).")] public string Text { get; set; } = "";
    [Prop("Prefix")] public string Prefix { get; set; } = "";
    [Prop("Suffix", Description = "Appended to the last line, e.g. \" THRU WALL\".")] public string Suffix { get; set; } = "";
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var args = new Dictionary<string, object?> { ["view"] = View, ["kind"] = "hole_callout", ["text"] = Text, ["prefix"] = Prefix, ["suffix"] = Suffix };
        if (Point is { } p) args["points"] = new List<Vec2d> { p };
        if (ModelPoint is { } mp) args["model_points"] = new List<Vec3d> { mp };
        if (Point == null && ModelPoint == null) return Fail(ctx, "Give the hole (point on the sheet or model point).");
        // A hole callout is a drawing.dimension of kind hole_callout. The operator is run directly (not through
        // CadSession.Call) so this call makes one undo step and one journal entry, not two.
        var op = new DrawingDimensionOp { Info = OperatorRegistry.Find("drawing.dimension")! };
        Rna.Rna.Apply(op, args);
        if (LeaderAngle is { } la) op.LeaderAngle = la;
        if (Offset is { } o) op.Offset = o;
        var st = op.Execute(ctx);
        Created = op.Created;
        return st;
    }
}

/// <summary>
/// Fold dimensions on a flat pattern: pick a straight edge of the blank, and every fold (bend) line running along it is
/// dimensioned from that edge, square across, with UP or DOWN: the back gauge setting for each fold at the press brake,
/// measured from the edge that goes against the gauge. They are baseline dimensions (all from the same point on the
/// edge), one outside the other beyond the edge's end. A blank with folds two ways is done edge by edge. A fold already
/// measured from that edge is left as it is.
/// </summary>
[Operator("drawing.fold_dimensions", "Fold Dimensions", Description = "On a flat pattern seen straight on: pick an edge of the blank; every fold line along it is dimensioned from that edge (UP or DOWN), as set on the press brake's back gauge.", Icon = "dimension")]
public sealed class DrawingFoldDimensionsOp : Operator
{
    [Prop("View")] public string View { get; set; } = "";
    [Prop("Edge At", Description = "Sheet point (mm) on the edge of the blank to measure from.")] public Vec2d? EdgeAt { get; set; }
    [Prop("Edge Point", Description = "Alternative: a world point (mm) on that edge.")] public Vec3d? EdgePoint { get; set; }
    [Prop("Snap", Description = "Snap radius for the sheet point (mm).")] public double Snap { get; set; } = 3;
    public List<string> Created { get; } = new();

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, view) = DrawingOpsUtil.View(ctx, View);
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        if (!placed.TryGetValue(view.Id, out var pv) || pv.Geometry == null) return Fail(ctx, "The view has nothing drawn yet.");
        if (pv.Geometry.BendLines.Count == 0) return Fail(ctx, "This view shows no fold lines: a view looking straight at a flat pattern has them.");
        var hit = EdgeAt is { } at ? DrawingSnap.Line(pv, at, Snap) : EdgePoint is { } w ? DrawingSnap.LineAt3d(pv, w) : null;
        if (hit == null || hit.Ref.Kind != DimRefKind.Edge) return Fail(ctx, "Pick a straight edge of the blank to measure the folds from.");
        var edge = hit.Ref;
        if (!RefResolver.TryLine(pv, edge, out var a, out var b) || (b - a).Length < 1e-9) return Fail(ctx, "Pick a straight edge of the blank to measure the folds from.");
        var ed = (b - a).Normalized();
        // The folds running along the edge (within a degree), nearest the edge first; one per bend.
        var folds = pv.Geometry.BendLines
            .Where(l => (l.B - l.A).Length > 1e-12 && Math.Abs(Vec2d.Cross(ed, (l.B - l.A).Normalized())) < Math.Sin(Math.PI / 180))
            .GroupBy(l => (l.Body, l.Bend)).Select(g => g.First())
            .OrderBy(l => Math.Abs(Vec2d.Cross(ed, l.A - a))).ToList();
        if (folds.Count == 0) return Fail(ctx, "No fold lines run along that edge: pick an edge the folds run beside.");
        static bool SameEdge(DimRef x, DimRef y) => x.Kind == y.Kind && x.Body == y.Body && x.Index == y.Index;
        var done = sheet.Dimensions.Where(x => x.ViewId == view.Id && x.Kind == DimensionKind.Fold && x.Refs.Count == 2 && SameEdge(x.Refs[0], edge))
            .Select(x => (x.Refs[1].Body, x.Refs[1].Index)).ToHashSet();
        // The dimensions stack outward from the blank. The text stands upright, so across a dimension line it takes
        // its width (lines along the sheet's height) or its height (lines along the width). Each line goes far enough
        // out that its text clears the blank and the line inside it, and the old ones from this edge stay where they are.
        var st = d.Settings;
        double h = st.TextHeight, gap = Math.Max(7, 2.4 * h);
        double reach = 0;
        foreach (var x in sheet.Dimensions)
            if (x.ViewId == view.Id && x.Kind == DimensionKind.Fold && x.Refs.Count == 2 && SameEdge(x.Refs[0], edge)) reach = Math.Max(reach, Math.Abs(x.Offset));
        double lastAcross = 0;
        foreach (var f in folds)
        {
            if (done.Contains((f.Body, f.Bend))) continue;
            var dim = new DrawingDimension
            {
                Id = d.NewId("dim"), ViewId = view.Id, Kind = DimensionKind.Fold,
                Refs = { new DimRef { Kind = DimRefKind.Edge, Body = edge.Body, Index = edge.Index, Hint = edge.Hint, HintDir = edge.HintDir, HintRel = edge.HintRel },
                         new DimRef { Kind = DimRefKind.Bend, Body = f.Body, Index = f.Bend, Hint = f.Middle3, HintDir = f.Dir3 } },
            };
            // Outside the blank beyond the edge's start (the blank runs from the start toward the end), each a gap
            // further out. The dimension line sits along n = e.Perp() of its measuring direction e, so the sign of
            // the offset is the one that points away from the edge's end.
            RefResolver.TryFold(pv, dim, out var q1, out var q2, out _);
            var e = (q2 - q1).Length > 1e-12 ? (q2 - q1).Normalized() : new Vec2d(-ed.Y, ed.X);
            double side = Vec2d.Dot(e.Perp(), -ed) >= 0 ? 1 : -1;
            RefResolver.TryFold(pv, dim, out _, out _, out var up);
            var label = DimLabel.Value("", DimFormat.Length((q2 - q1).Length, st), up ? " UP" : " DOWN", ToleranceKind.None, 0, 0, 0, DimFormat.Decimals(st, -1), st, h);
            var n = e.Perp();
            double across = Math.Abs(label.Width * n.X) + Math.Abs(label.Height * n.Y) + 2 * DimGraphics.TextGap;
            double step = reach == 0 ? Math.Max(gap, across / 2 + 2) : Math.Max(gap, (lastAcross + across) / 2);
            reach += step;
            lastAcross = across;
            dim.Offset = side * reach;
            // A fold too close to the edge for its text between the arrows: the text goes beside the edge's arrow,
            // outside the blank, rather than beside the fold's arrow over the blank.
            double along = Math.Abs(label.Width * e.X) + Math.Abs(label.Height * e.Y) + 2 * DimGraphics.TextGap;
            double span = (q2 - q1).Length * pv.Scale;
            if (along > span) dim.TextShift = -(span / 2 + st.ArrowSize + 2 + along / 2);
            sheet.Dimensions.Add(dim);
            Created.Add(dim.Id);
        }
        if (Created.Count == 0) return Fail(ctx, "Every fold along that edge is already dimensioned from it.");
        return OpStatus.Finished;
    }
}

[Operator("drawing.edit_dimension", "Edit Dimension", Description = "Tolerance, decimals, prefix/suffix, text override and placement of a dimension.", Icon = "dimension")]
public sealed class DrawingEditDimensionOp : Operator
{
    [Prop("Dimension")] public string Dimension { get; set; } = "";
    [Prop("Offset")] public double? Offset { get; set; }
    [Prop("Text Shift")] public double? TextShift { get; set; }
    [Prop("Leader Angle", Description = "Degrees.")] public double? LeaderAngle { get; set; }
    [Prop("Decimals")] public int? Precision { get; set; }
    [Prop("Tolerance")] public ToleranceKind? Tolerance { get; set; }
    [Prop("Upper")] public double? Upper { get; set; }
    [Prop("Lower")] public double? Lower { get; set; }
    [Prop("Prefix")] public string? Prefix { get; set; }
    [Prop("Suffix")] public string? Suffix { get; set; }
    [Prop("Text")] public string? Text { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var fd = ctx.Doc.Drawing.FindDimension(Dimension);
        if (fd == null) return Fail(ctx, $"No dimension '{Dimension}'.");
        var dim = fd.Value.Dim;
        if (Offset is { } o) dim.Offset = o;
        if (TextShift is { } ts) dim.TextShift = ts;
        if (LeaderAngle is { } la) dim.LeaderAngle = MathX.Rad(la);
        if (Precision is { } p) dim.Precision = Math.Clamp(p, -1, 6);
        if (Tolerance is { } t) dim.Tolerance = t;
        if (Upper is { } u) dim.Upper = u;
        if (Lower is { } l) dim.Lower = l;
        if (Prefix != null) dim.Prefix = Prefix;
        if (Suffix != null) dim.Suffix = Suffix;
        if (Text != null) dim.Text = Text;
        return OpStatus.Finished;
    }
}

[Operator("drawing.note", "Note", Description = "Text note on a sheet, optionally with a leader to view geometry or a sheet point.", Icon = "drawing_note")]
public sealed class DrawingNoteOp : Operator
{
    [Prop("Sheet")] public string Sheet { get; set; } = "";
    [Prop("Text", Subtype = PropSubtype.Multiline)] public string Text { get; set; } = "NOTE";
    [Prop("Position")] public Vec2d Position { get; set; }
    [Prop("Height")] public double Height { get; set; } = 3;
    [Prop("Leader", Description = "Sheet point the leader points at (snaps to view geometry within 3 mm).")] public Vec2d? Leader { get; set; }
    public string? Created { get; private set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var sheet = DrawingOpsUtil.Sheet(ctx, Sheet);
        if (string.IsNullOrWhiteSpace(Text)) return Fail(ctx, "A note needs text.");
        var n = new DrawingNote { Id = d.NewId("note"), Text = Text, Position = Position, Height = Math.Clamp(Height, 1, 50) };
        if (Leader is { } lp)
        {
            var placed = DrawingOpsUtil.Place(ctx, sheet);
            var pv = DrawingSnap.ViewAt(placed.Values, lp);
            var hit = pv != null ? (DrawingSnap.Points(pv, lp, 3).FirstOrDefault() ?? DrawingSnap.Line(pv, lp, 3)) : null;
            if (pv != null && hit != null)
            {
                n.ViewId = pv.View.Id;
                // A leader to an edge points at the picked spot on it: keep a point reference there.
                n.Leader = hit.Ref.Kind is DimRefKind.Vertex or DimRefKind.Center ? hit.Ref : new DimRef { Kind = DimRefKind.Point, Point = pv.FromSheet(lp), Hint = pv.Frame.Unproject(pv.FromSheet(lp)) };
            }
            else n.LeaderPoint = lp;
        }
        sheet.Notes.Add(n);
        Created = n.Id;
        return OpStatus.Finished;
    }
}

[Operator("drawing.auto_dimension", "Overall Dimensions", Description = "Add overall horizontal and vertical dimensions to a view.", Icon = "dimension")]
public sealed class DrawingAutoDimensionOp : Operator
{
    [Prop("View")] public string View { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var d = ctx.Doc.Drawing;
        var (sheet, view) = DrawingOpsUtil.View(ctx, View);
        var placed = DrawingOpsUtil.Place(ctx, sheet);
        var pv = placed[view.Id];
        if (pv.Geometry == null) return Fail(ctx, "The view has no geometry.");
        var verts = new List<(HlrEdgeInfo E, int End, Vec2d P)>();
        foreach (var e in pv.Geometry.Hlr.Edges.Where(e => e.AnyDrawn && !e.Closed))
        { verts.Add((e, 0, e.Start)); verts.Add((e, 1, e.End)); }
        if (verts.Count < 2) return Fail(ctx, "No vertices to dimension.");
        // Extreme vertices of the visible outline (end points of open edges; ties broken by the other coordinate so
        // the choice is repeatable): leftmost to rightmost gives the overall width, lowest to highest the height.
        DimRef R((HlrEdgeInfo E, int End, Vec2d P) v) => DrawingSnap.VertexRef(pv, v.E, v.End);
        var minX = verts.OrderBy(v => v.P.X).ThenBy(v => v.P.Y).First(); var maxX = verts.OrderByDescending(v => v.P.X).ThenBy(v => v.P.Y).First();
        var minY = verts.OrderBy(v => v.P.Y).ThenBy(v => v.P.X).First(); var maxY = verts.OrderByDescending(v => v.P.Y).ThenBy(v => v.P.X).First();
        foreach (var (kind, a, b) in new[] { (DimensionKind.Horizontal, minX, maxX), (DimensionKind.Vertical, minY, maxY) })
        {
            var dim = new DrawingDimension { Id = d.NewId("dim"), ViewId = view.Id, Kind = kind, Refs = { R(a), R(b) } };
            DimensionPlacement.Auto(sheet, placed, pv, dim, preferLow: true, settings: d.Settings);
            sheet.Dimensions.Add(dim);
        }
        return OpStatus.Finished;
    }
}

[Operator("drawing.export_pdf", "Export Drawing PDF...", Description = "Vector PDF of the drawing sheets at 1:1 paper size (line weights, dash patterns, selectable text); with configurations=, the sheets of every listed configuration, each with its own part number.", Icon = "drawing_pdf", Flags = OpFlags.Register)]
public sealed class DrawingExportPdfOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Sheets", Description = "Sheet names or ids separated by commas; empty = all.")] public string Sheets { get; set; } = "";
    [Prop("Configurations", Description = "Empty = the design as it is; \"all\" = every configuration; or names separated by commas (\"Default\" = the base design). Each configuration's sheets follow each other.")] public string Configurations { get; set; } = "";

    public override bool Poll(OpContext ctx) { PollMessage = "The design has no drawing sheets."; return ctx.Doc.Drawing.Sheets.Count > 0; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Export Drawing PDF", true, new[] { ("PDF document", "*.pdf") }, ctx.Doc.Name + ".pdf");
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        if (!FilePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) FilePath += ".pdf";
        var sheets = DrawingExport.Select(ctx.Doc.Drawing, Sheets);
        if (sheets.Count == 0) return Fail(ctx, "No sheets to export.");
        byte[] bytes; List<string> problems; int pages;
        // With configurations: each listed variant is evaluated in turn and its sheets composed, then all pages go
        // into one PDF. Without: the sheets of the design as it is now.
        if (Configurations.Trim().Length > 0)
        {
            var graphics = DrawingExport.ComposeConfigurations(ctx.Session, Sheets, Configurations, out problems);
            var tv = TitleFields.Resolve(ctx.Doc);
            bytes = SheetPdf.Render(graphics, tv.Title, ctx.Doc.Drawing.TitleBlock.DrawnBy, "Engineering drawing");
            pages = graphics.Count;
        }
        else { bytes = DrawingExport.Pdf(ctx.Session, sheets, out problems); pages = sheets.Count; }
        var dir = Path.GetDirectoryName(Path.GetFullPath(FilePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(FilePath, bytes);
        foreach (var p in problems.Take(5)) ctx.Report(ReportLevel.Warning, p);
        ctx.Report(ReportLevel.Info, $"Exported {pages} sheet{(pages == 1 ? "" : "s")} to {Path.GetFileName(FilePath)}");
        return OpStatus.Finished;
    }
}

public enum DrawingDxfMode { PerFile, Combined }

[Operator("drawing.export_dxf", "Export Drawing DXF...", Description = "DXF of the drawing sheets (1:1 paper mm): layers VISIBLE, HIDDEN, CENTER, DIM, HATCH, TEXT, BORDER. One file per sheet, or all sheets side by side.", Icon = "dxf_export", Flags = OpFlags.Register)]
public sealed class DrawingExportDxfOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Sheets", Description = "Sheet names or ids separated by commas; empty = all.")] public string Sheets { get; set; } = "";
    [Prop("Mode", Description = "PerFile: one DXF per sheet (name-Sheet2.dxf ...); Combined: every sheet in one model space, side by side.")] public DrawingDxfMode Mode { get; set; } = DrawingDxfMode.PerFile;
    [Prop("Version")] public DxfVersion Version { get; set; } = DxfVersion.R2000;
    [Prop("Configurations", Description = "Empty = the design as it is; \"all\" = every configuration; or names separated by commas (\"Default\" = the base design).")] public string Configurations { get; set; } = "";
    public List<string> Written { get; } = new();

    public override bool Poll(OpContext ctx) { PollMessage = "The design has no drawing sheets."; return ctx.Doc.Drawing.Sheets.Count > 0; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Export Drawing DXF", true, new[] { ("DXF drawing", "*.dxf") }, ctx.Doc.Name + ".dxf");
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        if (!FilePath.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase)) FilePath += ".dxf";
        var sheets = DrawingExport.Select(ctx.Doc.Drawing, Sheets);
        if (sheets.Count == 0) return Fail(ctx, "No sheets to export.");
        var dir = Path.GetDirectoryName(Path.GetFullPath(FilePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Written.Clear();
        var files = Configurations.Trim().Length > 0
            ? DrawingExport.Dxf(DrawingExport.ComposeConfigurations(ctx.Session, Sheets, Configurations, out _), FilePath, Mode == DrawingDxfMode.Combined, Version)
            : DrawingExport.Dxf(ctx.Session, sheets, FilePath, Mode == DrawingDxfMode.Combined, Version);
        foreach (var (path, bytes) in files)
        {
            File.WriteAllBytes(path, bytes);
            Written.Add(path);
        }
        ctx.Report(ReportLevel.Info, $"Exported {string.Join(", ", Written.Select(Path.GetFileName))}");
        return OpStatus.Finished;
    }
}

/// <summary>Automatic and interactive placement of dimensions.</summary>
public static class DimensionPlacement
{
    // Sheet mm: the first dimension line sits 10 mm outside the view's bounds; each further stacked line 8 mm on
    // (more when the text needs it).
    private const double FirstGap = 10, Step = 8;

    /// <summary>
    /// Puts a new dimension outside its view on the side of its points (ties: below / left), stacked beyond existing
    /// parallel dimensions whose extent overlaps it; chained dimensions (touching end to end) share a line.
    /// </summary>
    public static void Auto(DrawingSheet sheet, Dictionary<string, PlacedView> placed, PlacedView pv, DrawingDimension dim, bool? preferLow = null, DrawingSettings? settings = null)
    {
        var b = pv.SheetBounds;
        if (b.IsEmpty) return;
        settings ??= new DrawingSettings();
        switch (dim.Kind)
        {
            case DimensionKind.Horizontal:
            case DimensionKind.Vertical:
            case DimensionKind.Aligned:
                {
                    // e = direction being measured, n = perpendicular (the direction the dimension line is offset in).
                    // Positions along n are "levels"; lo..hi is the view's extent along n.
                    if (!Points(pv, dim, out var p1, out var p2)) return;
                    var e = dim.Kind switch { DimensionKind.Horizontal => new Vec2d(1, 0), DimensionKind.Vertical => new Vec2d(0, 1), _ => (p2 - p1).Normalized() };
                    var n = e.Perp();
                    var mid = (p1 + p2) * 0.5;
                    double size = Math.Max(1, Math.Abs(Vec2d.Dot(b.Max - b.Min, n)));
                    double rel = Vec2d.Dot(mid - b.Center, n);
                    // Side: away from the view centre; points near the middle go below (horizontal) or left (vertical).
                    double side = Math.Abs(rel) < 0.02 * size ? (n.Y > 0.5 ? -1 : 1) : Math.Sign(rel);
                    if (preferLow == true) side = n.Y > 0.5 ? -1 : n.X < -0.5 ? 1 : side;
                    double lo = double.MaxValue, hi = double.MinValue;
                    foreach (var c in new[] { b.Min, b.Max, new Vec2d(b.Min.X, b.Max.Y), new Vec2d(b.Max.X, b.Min.Y) })
                    { var t = Vec2d.Dot(c, n); lo = Math.Min(lo, t); hi = Math.Max(hi, t); }
                    // Horizontal text across a vertical dimension line needs room for its width.
                    double LabelAcross(DrawingDimension x, Vec2d a, Vec2d c)
                    {
                        var text = x.Prefix + DimFormat.Length(Math.Abs(Vec2d.Dot(c - a, e)) / pv.Scale, settings, x.Precision) + x.Suffix;
                        double w = DraftFont.Width(text, settings.TextHeight), h = settings.TextHeight;
                        return Math.Abs(w * n.X) + Math.Abs(h * n.Y);
                    }
                    double step = Math.Max(Step, LabelAcross(dim, p1, p2) + 4);
                    double level = side > 0 ? hi + FirstGap + Math.Max(0, LabelAcross(dim, p1, p2) / 2 - 3) : lo - FirstGap - Math.Max(0, LabelAcross(dim, p1, p2) / 2 - 3);
                    // Extent along the line, including text that does not fit between the arrows (it goes past the far end).
                    (double A, double B) Span(DrawingDimension x, Vec2d a, Vec2d c)
                    {
                        double s0 = Math.Min(Vec2d.Dot(a, e), Vec2d.Dot(c, e)), s1 = Math.Max(Vec2d.Dot(a, e), Vec2d.Dot(c, e));
                        var text = x.Prefix + DimFormat.Length((s1 - s0) / pv.Scale, settings, x.Precision) + x.Suffix;
                        double along = Math.Abs(DraftFont.Width(text, settings.TextHeight) * e.X) + Math.Abs(settings.TextHeight * e.Y) + 2 * DimGraphics.TextGap;
                        if (s1 - s0 < along + 2 * settings.ArrowSize + 1) s1 += settings.ArrowSize + 2 + along;
                        return (s0, s1);
                    }
                    // Levels already used by parallel dimensions of the same view whose spans overlap this one (with
                    // the half-width their text needs); step outward until this dimension's level clears them all.
                    var (a0, a1) = Span(dim, p1, p2);
                    var taken = new List<(double Level, double Half)>();
                    foreach (var o in sheet.Dimensions.Where(x => x.ViewId == dim.ViewId && x.Kind == dim.Kind && x.Id != dim.Id))
                        if (Points(pv, o, out var q1, out var q2))
                        {
                            var oe = o.Kind == DimensionKind.Aligned ? (q2 - q1).Normalized() : e;
                            if (Math.Abs(Vec2d.Cross(oe, e)) > 1e-6) continue;
                            var (b0, b1) = Span(o, q1, q2);
                            if (Math.Min(a1, b1) - Math.Max(a0, b0) < 0.5) continue; // end to end: may share the line
                            taken.Add((Vec2d.Dot((q1 + q2) * 0.5, n) + o.Offset, LabelAcross(o, q1, q2) / 2));
                        }
                    double half = LabelAcross(dim, p1, p2) / 2;
                    while (taken.Any(t => Math.Abs(t.Level - level) < Math.Max(Step, t.Half + half + 3) - 0.5)) level += side * step;
                    // Stored relative to the measured points' midpoint, so the dimension moves with the geometry.
                    dim.Offset = level - Vec2d.Dot(mid, n);
                    break;
                }
            case DimensionKind.Radius:
            case DimensionKind.Diameter:
            case DimensionKind.HoleCallout:
                {
                    if (dim.Refs.Count == 0 || !RefResolver.TryCircle(pv, dim.Refs[0], out var circle)) return;
                    var c = pv.ToSheet(circle.Center); double r = circle.Radius * pv.Scale;
                    var away = c - b.Center;
                    double ang = away.Length < 1e-6 ? Math.PI / 4 : Math.Atan2(away.Y, away.X);
                    // Quadrant diagonals read best.
                    // (The leader points away from the view centre, snapped to 45°, 135°, 225° or 315°.)
                    ang = Math.Floor(ang / (Math.PI / 2)) * (Math.PI / 2) + Math.PI / 4;
                    dim.LeaderAngle = ang;
                    var u = Vec2d.FromAngle(ang);
                    // Leader long enough to leave the view.
                    double exit = RayExit(b, c, u);
                    dim.Offset = Math.Max(6, exit - r + 6);
                    break;
                }
            case DimensionKind.Angle:
                dim.Offset = 15;
                break;
            case DimensionKind.OrdinateX:
            case DimensionKind.OrdinateY:
                {
                    if (!Points(pv, dim, out var o, out _)) return;
                    dim.Offset = dim.Kind == DimensionKind.OrdinateX ? b.Max.Y + 8 - o.Y : b.Max.X + 8 - o.X;
                    break;
                }
        }
    }

    /// <summary>Distance along u from p to where it leaves the box.</summary>
    // Slab method for a point inside the box: for each axis the ray moves along, the distance to the wall it heads
    // for; the nearest wall is where it leaves.
    private static double RayExit(Box2d b, Vec2d p, Vec2d u)
    {
        double t = double.MaxValue;
        if (u.X > 1e-9) t = Math.Min(t, (b.Max.X - p.X) / u.X);
        if (u.X < -1e-9) t = Math.Min(t, (b.Min.X - p.X) / u.X);
        if (u.Y > 1e-9) t = Math.Min(t, (b.Max.Y - p.Y) / u.Y);
        if (u.Y < -1e-9) t = Math.Min(t, (b.Min.Y - p.Y) / u.Y);
        return double.IsFinite(t) ? Math.Max(0, t) : 0;
    }

    /// <summary>Sheet points of a linear or ordinate dimension.</summary>
    public static bool Points(PlacedView pv, DrawingDimension dim, out Vec2d p1, out Vec2d p2)
    {
        p1 = p2 = default;
        if (dim.Kind == DimensionKind.Fold)
        {
            bool fine = RefResolver.TryFold(pv, dim, out var f1, out var f2, out _);
            p1 = pv.ToSheet(f1); p2 = pv.ToSheet(f2);
            return fine;
        }
        if (dim.Refs.Count == 1)
        {
            if (!RefResolver.TryLine(pv, dim.Refs[0], out var a, out var b)) return false;
            p1 = pv.ToSheet(a); p2 = pv.ToSheet(b); return true;
        }
        if (dim.Refs.Count < 2) return false;
        // Non-short-circuit '&': both TryPoint calls must run so both out variables are assigned.
        bool ok = RefResolver.TryPoint(pv, dim.Refs[0], out var q1) & RefResolver.TryPoint(pv, dim.Refs[1], out var q2);
        p1 = pv.ToSheet(q1); p2 = pv.ToSheet(q2);
        return ok;
    }

    /// <summary>Moves a dimension so its line (linear), leader end (radial) or arc (angle) passes through a sheet point.</summary>
    public static void MoveTo(PlacedView pv, DrawingDimension dim, Vec2d p)
    {
        switch (dim.Kind)
        {
            case DimensionKind.Horizontal:
            case DimensionKind.Vertical:
            case DimensionKind.Aligned:
            case DimensionKind.Fold:
                {
                    if (!Points(pv, dim, out var p1, out var p2)) return;
                    var e = dim.Kind switch { DimensionKind.Horizontal => new Vec2d(1, 0), DimensionKind.Vertical => new Vec2d(0, 1), _ => (p2 - p1).Normalized() };
                    var n = e.Perp(); var mid = (p1 + p2) * 0.5;
                    dim.Offset = Vec2d.Dot(p - mid, n);
                    double along = Vec2d.Dot(p - mid, e);
                    double half = Math.Abs(Vec2d.Dot(p2 - p1, e)) / 2;
                    // Text stays centred unless dragged well off centre.
                    dim.TextShift = Math.Abs(along) < half * 0.6 ? 0 : along;
                    break;
                }
            case DimensionKind.Radius:
            case DimensionKind.Diameter:
            case DimensionKind.HoleCallout:
                {
                    if (dim.Refs.Count == 0 || !RefResolver.TryCircle(pv, dim.Refs[0], out var circle)) return;
                    var c = pv.ToSheet(circle.Center); double r = circle.Radius * pv.Scale;
                    var w = p - c;
                    if (w.Length < 1e-9) return;
                    dim.LeaderAngle = w.Angle;
                    dim.Offset = Math.Max(2, w.Length - r);
                    break;
                }
            case DimensionKind.Angle:
                {
                    if (dim.Refs.Count < 2 || !RefResolver.TryLine(pv, dim.Refs[0], out var a0, out var a1) || !RefResolver.TryLine(pv, dim.Refs[1], out var b0, out var b1)) return;
                    var A0 = pv.ToSheet(a0); var A1 = pv.ToSheet(a1); var B0 = pv.ToSheet(b0); var B1 = pv.ToSheet(b1);
                    var d1 = (A1 - A0).Normalized(); var d2 = (B1 - B0).Normalized();
                    // Vertex of the angle = intersection of the two edge lines (2D line-line intersection with cross
                    // products; parallel lines have no vertex). The offset is the arc radius through p.
                    double cr = Vec2d.Cross(d1, d2);
                    if (Math.Abs(cr) < 1e-9) return;
                    var v = A0 + d1 * (Vec2d.Cross(B0 - A0, d2) / cr);
                    dim.Offset = Vec2d.Distance(p, v);
                    break;
                }
            case DimensionKind.OrdinateX:
            case DimensionKind.OrdinateY:
                {
                    if (!Points(pv, dim, out var o, out _)) return;
                    dim.Offset = dim.Kind == DimensionKind.OrdinateX ? p.Y - o.Y : p.X - o.X;
                    break;
                }
        }
    }
}
