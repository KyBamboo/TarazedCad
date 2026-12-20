using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TarazedCad.Core.Rna;
using TarazedCad.Drafting;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.Drawings;

/// <summary>Paper sizes: ISO 216 A4–A0 and ANSI/ASME Y14.1 A–E.</summary>
public enum SheetSize { A4, A3, A2, A1, A0, AnsiA, AnsiB, AnsiC, AnsiD, AnsiE }
public enum SheetOrientation { Landscape, Portrait }
public enum DrawingViewKind { Base, Projected, Section, Detail }
public enum DrawingUnits { Millimeters, Inches }
/// <summary>
/// The unit a drawing is drawn in: the design's display unit (inches and feet give inches, every metric unit gives
/// millimetres), or one chosen for the drawing itself.
/// </summary>
public enum DrawingUnitsChoice
{
    [System.ComponentModel.DataAnnotations.Display(Name = "As the design")] Design,
    Millimeters,
    Inches,
}
public enum ToleranceKind { None, Symmetric, Deviation, Limits, Basic, Reference }
/// <summary>Fold: on a flat pattern, from a picked edge of the blank square across to a fold (bend) line (drawing.fold_dimensions).</summary>
public enum DimensionKind { Horizontal, Vertical, Aligned, Radius, Diameter, Angle, OrdinateX, OrdinateY, HoleCallout, Fold }
/// <summary>Bend: a flat pattern's bend line (Body = the flat body, Index = the bend's number in the flat pattern).</summary>
public enum DimRefKind { Vertex, Center, Edge, Silhouette, Point, Bend }
/// <summary>Section views (ASME Y14.3): full (one cutting plane), offset (a stepped cutting line through several features), half (half cut, half outside).</summary>
public enum SectionType { Full, Offset, Half }
/// <summary>Rows of a feature control frame: one; composite (one symbol over a pattern-locating and a feature-relating row); two single-segment frames stacked.</summary>
public enum FcfRows { Single, Composite, TwoSegment }

/// <summary>
/// Engineering drawings of the design (DNA, saved in the .apx): sheets with views, dimensions and notes, plus the title
/// block and drafting standard shared by all sheets. Views are regenerated from the model whenever it changes; dimensions
/// refer to view geometry by body key + topological index (+ a world hint), so they follow model edits.
/// </summary>
public sealed class DrawingData : IJsonOnDeserialized
{
    public DrawingData() { _settings = new DrawingSettings { Owner = this }; }

    /// <summary>The design this drawing belongs to (set by the document; not saved). Its display unit is the one a
    /// drawing that follows the design is drawn in.</summary>
    [JsonIgnore] public Data.Document? Owner { get; set; }

    public List<DrawingSheet> Sheets { get; set; } = new();
    public TitleBlockInfo TitleBlock { get; set; } = new();
    private DrawingSettings _settings;
    public DrawingSettings Settings { get => _settings; set { _settings = value ?? new DrawingSettings(); _settings.Owner = this; } }

    /// <summary>
    /// After a file is read: a file from before the drawing could follow the design has no UnitsChoice. Such a drawing
    /// keeps the unit it was drawn in (it reads as before) if it already had sheets or had been set to inches; one that
    /// was never drawn follows the design from now on.
    /// </summary>
    void IJsonOnDeserialized.OnDeserialized() => _settings.SettleOldFile(Sheets.Count > 0);
    /// <summary>General notes; {TOL}, {UNITS} and {BREAK} expand from the settings. Null = the defaults.</summary>
    public List<string>? Notes { get; set; }
    public int NextId { get; set; } = 1;

    public static readonly IReadOnlyList<string> DefaultNotes = new[]
    {
        "DIMENSIONS ARE IN {UNITS}.",
        "TOLERANCES UNLESS OTHERWISE SPECIFIED: {TOL}.",
        "BREAK ALL SHARP EDGES {BREAK} MAX. REMOVE ALL BURRS.",
        "INTERPRET DRAWING PER ASME Y14.5-2018.",
    };

    [JsonIgnore] public IReadOnlyList<string> EffectiveNotes => Notes ?? DefaultNotes;

    public string NewId(string prefix) => prefix + (NextId++).ToString(CultureInfo.InvariantCulture);

    public DrawingSheet? FindSheet(string idOrName) =>
        Sheets.FirstOrDefault(s => s.Id == idOrName) ?? Sheets.FirstOrDefault(s => string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    public (DrawingSheet Sheet, DrawingView View)? FindView(string idOrName)
    {
        foreach (var s in Sheets) foreach (var v in s.Views) if (v.Id == idOrName) return (s, v);
        foreach (var s in Sheets) foreach (var v in s.Views) if (string.Equals(v.Name, idOrName, StringComparison.OrdinalIgnoreCase)) return (s, v);
        return null;
    }

    public (DrawingSheet Sheet, DrawingDimension Dim)? FindDimension(string id)
    {
        foreach (var s in Sheets) foreach (var d in s.Dimensions) if (d.Id == id) return (s, d);
        return null;
    }

    public (DrawingSheet Sheet, DrawingNote Note)? FindNote(string id)
    {
        foreach (var s in Sheets) foreach (var n in s.Notes) if (n.Id == id) return (s, n);
        return null;
    }

    /// <summary>A dimension by id, or "last" for the most recently created one (scripts attaching GD&amp;T to it).</summary>
    public (DrawingSheet Sheet, DrawingDimension Dim)? FindDimensionOrLast(string idOrLast)
    {
        if (!idOrLast.Trim().Equals("last", StringComparison.OrdinalIgnoreCase)) return FindDimension(idOrLast.Trim());
        (DrawingSheet, DrawingDimension)? best = null; long bestN = -1;
        foreach (var s in Sheets)
            foreach (var d in s.Dimensions)
            {
                var digits = new string(d.Id.Where(char.IsDigit).ToArray());
                if (long.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > bestN) { bestN = n; best = (s, d); }
            }
        return best;
    }

    public (DrawingSheet Sheet, DrawingFeatureControl Frame)? FindFeatureControl(string id)
    {
        foreach (var s in Sheets) foreach (var f in s.FeatureControls) if (f.Id == id) return (s, f);
        return null;
    }

    public (DrawingSheet Sheet, DrawingDatum Datum)? FindDatum(string id)
    {
        foreach (var s in Sheets) foreach (var d in s.Datums) if (d.Id == id) return (s, d);
        return null;
    }

    public (DrawingSheet Sheet, DrawingView View, DrawingBreakOut BreakOut)? FindBreakOut(string id)
    {
        foreach (var s in Sheets) foreach (var v in s.Views) foreach (var b in v.BreakOuts) if (b.Id == id) return (s, v, b);
        return null;
    }

    /// <summary>Next datum feature letter not used on any sheet (I, O and Q are skipped per ASME Y14.5).</summary>
    public string NextDatumLetter()
    {
        var used = Sheets.SelectMany(s => s.Datums).Select(d => d.Letter.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        const string letters = "ABCDEFGHJKLMNPRSTUVWXYZ";
        foreach (var c in letters) if (!used.Contains(c.ToString())) return c.ToString();
        foreach (var a in letters) foreach (var b in letters) if (!used.Contains($"{a}{b}")) return $"{a}{b}";
        return "A";
    }

    /// <summary>Next free section/detail letter (I, O, Q, S, X, Z are skipped per ASME Y14.3).</summary>
    public string NextLabel()
    {
        var used = Sheets.SelectMany(s => s.Views).Select(v => v.Label).Where(l => !string.IsNullOrEmpty(l)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var c in "ABCDEFGHJKLMNPRTUVWY")
            if (!used.Contains(c.ToString())) return c.ToString();
        for (int i = 1; ; i++) foreach (var c in "ABCDEFGHJKLMNPRTUVWY") if (!used.Contains($"{c}{i}")) return $"{c}{i}";
    }
}

/// <summary>Drafting standard and annotation defaults.</summary>
public sealed class DrawingSettings
{
    [Prop("Projection", Description = "Third angle (ASME, US) or first angle (ISO).")] public ProjectionAngle Projection { get; set; } = ProjectionAngle.Third;
    /// <summary>The drawing this belongs to (not saved); through it the design's display unit.</summary>
    [JsonIgnore] public DrawingData? Owner { get; set; }

    // The unit. UnitsChoice is what is picked in the panel: "As the design" (the default for a new drawing) or a unit
    // chosen for the drawing. Units is the unit the sheet is drawn in, worked out from the choice and, when it follows
    // the design, from the design's display unit at the moment it is asked, so changing the design's unit redraws the
    // sheet in the new one. Units is also written to the file under its old name, so earlier versions read the unit the
    // drawing was last drawn in.
    private DrawingUnitsChoice _unitsChoice = DrawingUnitsChoice.Design;
    private bool _unitsChoiceRead;   // the file being read had a UnitsChoice (see SettleOldFile)

    [Prop("Units", Hidden = true)]
    public DrawingUnits Units
    {
        get => _unitsChoice switch
        {
            DrawingUnitsChoice.Inches => DrawingUnits.Inches,
            DrawingUnitsChoice.Millimeters => DrawingUnits.Millimeters,
            _ => FromDesignUnit(Owner?.Owner?.DisplayLengthUnit),
        };
        // Setting a unit chooses it (scripts, older code, and a file's "Units" until its UnitsChoice is read).
        set => _unitsChoice = value == DrawingUnits.Inches ? DrawingUnitsChoice.Inches : DrawingUnitsChoice.Millimeters;
    }

    [Prop("Units", Description = "As the design: the design's display unit (inches or feet give inches, millimetres for the metric units). Or a unit for this drawing alone.")]
    public DrawingUnitsChoice UnitsChoice { get => _unitsChoice; set { _unitsChoice = value; _unitsChoiceRead = true; } }

    /// <summary>The drawing unit for a design display unit: in and ft are drawn in inches, mm, cm and m in millimetres
    /// (a drawing in centimetres or metres is not a drafting practice; millimetres is the metric drawing unit).</summary>
    public static DrawingUnits FromDesignUnit(string? displayUnit) =>
        displayUnit is "in" or "ft" ? DrawingUnits.Inches : DrawingUnits.Millimeters;

    /// <summary>See <see cref="DrawingData"/>: a file from before the choice existed keeps its unit when it was drawn
    /// in (it had sheets) or was set to inches; otherwise it follows the design. A drawing kept in inches keeps the
    /// decimals and tolerances it had (they were its inch figures).</summary>
    internal void SettleOldFile(bool hadSheets)
    {
        if (_unitsChoiceRead) return;
        // _unitsChoice is the file's "Units" (Millimeters or Inches), or Design when the file had no unit at all.
        bool inches = _unitsChoice == DrawingUnitsChoice.Inches;
        if (hadSheets || inches)
        {
            if (_unitsChoice == DrawingUnitsChoice.Design) _unitsChoice = DrawingUnitsChoice.Millimeters;   // drawn in mm then
            if (inches) { InchPrecision = Precision; InchTol2 = Tol2; InchTol3 = Tol3; }
        }
        else _unitsChoice = DrawingUnitsChoice.Design;
    }

    // Decimals and general tolerances, kept for each unit: what an inch drawing shows (2.500, .XX ±.01) is not what a
    // millimetre one does (63.5, .X ±0.1). The panel shows the rows of the unit the drawing is in.
    [Prop("Decimals", Min = 0, Max = 6, Description = "Default decimal places of dimensions.", ShowIf = "Units=Millimeters")] public int Precision { get; set; } = 1;
    [Prop("Decimals", Min = 0, Max = 6, Description = "Default decimal places of dimensions.", ShowIf = "Units=Inches")] public int InchPrecision { get; set; } = 3;
    /// <summary>Default decimal places in the unit the drawing is in.</summary>
    [JsonIgnore] public int Decimals { get => Units == DrawingUnits.Inches ? InchPrecision : Precision; set { if (Units == DrawingUnits.Inches) InchPrecision = value; else Precision = value; } }
    [Prop("Trailing Zeros", Description = "Show trailing zeros (120.0) so the number of decimals selects the general tolerance.")] public bool TrailingZeros { get; set; } = true;
    [Prop("Text Height", Subtype = PropSubtype.Distance, Min = 1, Max = 20)] public double TextHeight { get; set; } = 3.0;
    [Prop("Label Height", Subtype = PropSubtype.Distance, Min = 1, Max = 20, Description = "View labels (SECTION A-A).")] public double LabelHeight { get; set; } = 4.0;
    [Prop("Arrow Size", Subtype = PropSubtype.Distance, Min = 0.5, Max = 10)] public double ArrowSize { get; set; } = 3.0;
    [Prop("Tolerance .X", Min = 0, Max = 100, ShowIf = "Units=Millimeters")] public double Tol1 { get; set; } = 0.1;
    [Prop("Tolerance .XX", Min = 0, Max = 100, ShowIf = "Units=Millimeters")] public double Tol2 { get; set; } = 0.05;
    [Prop("Tolerance .XXX", Min = 0, Max = 100, ShowIf = "Units=Millimeters")] public double Tol3 { get; set; } = 0.025;
    [Prop("Tolerance .XX", Min = 0, Max = 100, ShowIf = "Units=Inches")] public double InchTol2 { get; set; } = 0.01;
    [Prop("Tolerance .XXX", Min = 0, Max = 100, ShowIf = "Units=Inches")] public double InchTol3 { get; set; } = 0.005;
    [Prop("Angle Tolerance (deg)", Min = 0, Max = 90)] public double AngleTol { get; set; } = 0.5;
    [Prop("Zones", Description = "Zone letters and numbers in the sheet margins.")] public bool Zones { get; set; } = true;
    [Prop("Notes Block")] public bool NotesBlock { get; set; } = true;

    [JsonIgnore] public string UnitName => Units == DrawingUnits.Inches ? "INCHES" : "MILLIMETERS";
    /// <summary>The edge break of the default notes ({BREAK}): 0.2 to 0.5 mm, written in the drawing's unit.</summary>
    [JsonIgnore] public string EdgeBreak => Units == DrawingUnits.Inches ? ".008-.020" : "0.2-0.5";

    /// <summary>General tolerance text: ".X ±0.1  .XX ±0.05  .XXX ±0.025  ANGLES ±0.5°".</summary>
    public string ToleranceText()
    {
        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        var parts = new List<string>();
        if (Units == DrawingUnits.Inches)
        {
            parts.Add($".XX ±{N(InchTol2).TrimStart('0')}"); parts.Add($".XXX ±{N(InchTol3).TrimStart('0')}");
        }
        else { parts.Add($".X ±{N(Tol1)}"); parts.Add($".XX ±{N(Tol2)}"); }
        parts.Add($"ANGLES ±{N(AngleTol)}°");
        return string.Join("  ", parts);
    }
}

/// <summary>Title block fields (shared by all sheets).</summary>
public sealed class TitleBlockInfo
{
    [Prop("Company")] public string Company { get; set; } = "";
    [Prop("Title")] public string Title { get; set; } = "";
    [Prop("Part Number", Description = "Drawing / part number (DWG NO). Empty = the design's part number (Document properties, or the active configuration's); an active configuration's part number always wins. {partnumber}, {config}, {description} … expand.")] public string PartNumber { get; set; } = "";
    [Prop("Description", Description = "Second line of the title. Empty = the design's (or the active configuration's) description.")] public string Description { get; set; } = "";
    [Prop("Revision")] public string Revision { get; set; } = "A";
    [Prop("Material", Description = "Empty = the design's Material property; a configuration's Material column wins while it is active.")] public string Material { get; set; } = "";
    [Prop("Finish", Description = "Empty = the design's Finish property; a configuration's Finish column wins while it is active.")] public string Finish { get; set; } = "";
    [Prop("Drawn By")] public string DrawnBy { get; set; } = "";
    [Prop("Date")] public string Date { get; set; } = "";
    [Prop("Checked By")] public string CheckedBy { get; set; } = "";
    [Prop("Checked Date")] public string CheckedDate { get; set; } = "";
    [Prop("Weight")] public string Weight { get; set; } = "";
}

public sealed class DrawingSheet
{
    public string Id { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name)] public string Name { get; set; } = "Sheet1";
    [Prop("Size")] public SheetSize Size { get; set; } = SheetSize.AnsiB;
    [Prop("Orientation")] public SheetOrientation Orientation { get; set; } = SheetOrientation.Landscape;
    [Prop("Title Block")] public bool TitleBlock { get; set; } = true;
    [Prop("Scale", Description = "Scale shown in the title block, e.g. 1:2; empty = the first base view's.")] public string Scale { get; set; } = "";
    [Prop("Title", Description = "Overrides the drawing title on this sheet (a part of a multi-part drawing).")] public string Title { get; set; } = "";
    [Prop("Part Number", Description = "Overrides the drawing number on this sheet; {partnumber} stands for the design's (configuration's) part number, e.g. {partnumber}-1.")] public string PartNumber { get; set; } = "";
    public List<DrawingView> Views { get; set; } = new();
    public List<DrawingDimension> Dimensions { get; set; } = new();
    public List<DrawingNote> Notes { get; set; } = new();
    public List<DrawingFeatureControl> FeatureControls { get; set; } = new();
    public List<DrawingDatum> Datums { get; set; } = new();

    public DrawingView? View(string idOrName) => Views.FirstOrDefault(v => v.Id == idOrName) ?? Views.FirstOrDefault(v => string.Equals(v.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Paper size in mm (width × height for the orientation).</summary>
    [JsonIgnore] public (double W, double H) Paper
    {
        get
        {
            var (a, b) = PaperSize(Size);
            return Orientation == SheetOrientation.Landscape ? (Math.Max(a, b), Math.Min(a, b)) : (Math.Min(a, b), Math.Max(a, b));
        }
    }

    /// <summary>Landscape paper size in mm: ISO 216 A4–A0 and ANSI Y14.1 A–E (11 × 8.5 in to 44 × 34 in).</summary>
    public static (double W, double H) PaperSize(SheetSize s) => s switch
    {
        SheetSize.A4 => (297, 210), SheetSize.A3 => (420, 297), SheetSize.A2 => (594, 420), SheetSize.A1 => (841, 594), SheetSize.A0 => (1189, 841),
        SheetSize.AnsiA => (279.4, 215.9), SheetSize.AnsiB => (431.8, 279.4), SheetSize.AnsiC => (558.8, 431.8),
        SheetSize.AnsiD => (863.6, 558.8), _ => (1117.6, 863.6),
    };

    [JsonIgnore] public bool IsAnsi => Size >= SheetSize.AnsiA;
    [JsonIgnore] public string SizeLetter => Size switch { SheetSize.AnsiA => "A", SheetSize.AnsiB => "B", SheetSize.AnsiC => "C", SheetSize.AnsiD => "D", SheetSize.AnsiE => "E", _ => Size.ToString() };
}

/// <summary>
/// A drawing view. Base views look at the model from a standard direction or named view; projected views are rotated 90°
/// from their parent (third/first angle) and stay aligned with it; section views cut the parent's geometry with the plane
/// through the cutting line (offset: a stepped line; half: a quarter removed); detail views magnify a circle of their
/// parent. Base and projected views may carry broken-out sections.
/// </summary>
public sealed class DrawingView
{
    public string Id { get; set; } = "";
    [Prop("Name", Subtype = PropSubtype.Name)] public string Name { get; set; } = "";
    [Prop("Kind", ReadOnly = true)] public DrawingViewKind Kind { get; set; } = DrawingViewKind.Base;
    public string? ParentId { get; set; }
    // The side of the part a base view shows, and its turn on the sheet. Both are changed through drawing.edit_view (the
    // panel's Side Shown and Turn rows call it), which keeps the dimensions of this view and the views hanging on it
    // measuring what they measured; the panel therefore does not offer them as plain rows.
    [Prop("Orientation", Hidden = true, Description = "Base views: front, back, top, bottom, left, right, iso, iso-left, x,y,z (toward the viewer) or view:<named view>.", ShowIf = "Kind=Base")]
    public string Orientation { get; set; } = "front";
    /// <summary>Base views: the picture turned on the sheet, in degrees anticlockwise (0, 90, 180 or 270). The views
    /// projected from it turn with it, as third-angle projection has them.</summary>
    [Prop("Turn", Hidden = true, ShowIf = "Kind=Base")] public int Turn { get; set; }
    /// <summary>The six sides a base view can show, in the order the panel lists them.</summary>
    public static readonly IReadOnlyList<string> Sides = new[] { "front", "back", "top", "bottom", "left", "right" };
    /// <summary>Projected and section views: unit sheet direction from the parent to this view.</summary>
    public Vec2d ProjectDir { get; set; }
    /// <summary>Bodies shown (keys); empty = every visible body.</summary>
    public List<string> Bodies { get; set; } = new();
    [Prop("Scale", Description = "1:1, 1:2, 2:1 ... Projected and section views: empty = the parent's scale.")] public string Scale { get; set; } = "1:1";
    /// <summary>Sheet position (mm) of the view's reference point (the centre of the model's bounding box; detail views: the detail centre).</summary>
    public Vec2d Position { get; set; }
    [Prop("Hidden Lines")] public bool HiddenLines { get; set; }
    [Prop("Tangent Edges")] public bool TangentEdges { get; set; } = true;
    [Prop("Center Marks")] public bool CenterMarks { get; set; } = true;
    [Prop("Center Lines")] public bool CenterLines { get; set; } = true;
    [Prop("Aligned", Description = "Projected and section views stay aligned with their parent.", ShowIf = "Kind=Projected|Section")] public bool Aligned { get; set; } = true;
    [Prop("Label", Description = "Section / detail letter.", ShowIf = "Kind=Section|Detail")] public string Label { get; set; } = "";
    [Prop("Show Label")] public bool ShowLabel { get; set; } = true;
    [Prop("Section Type", ReadOnly = true, ShowIf = "Kind=Section")] public SectionType SectionType { get; set; }
    /// <summary>
    /// Section views: a segment of the cutting line in the parent's view-plane coordinates (model mm). Full: the line.
    /// Half: from the axis (where the cut turns along the line of sight) to the outer end of the cut leg. Offset: the
    /// first cutting segment's direction (the stepped line is <see cref="CutPath"/>).
    /// </summary>
    public Vec2d CutStart { get; set; }
    public Vec2d CutEnd { get; set; }
    /// <summary>Offset sections: the stepped cutting line (parent view-plane mm), cutting segments along the line joined by jogs across it.</summary>
    public List<Vec2d> CutPath { get; set; } = new();
    /// <summary>Broken-out sections of this view.</summary>
    public List<DrawingBreakOut> BreakOuts { get; set; } = new();
    [Prop("Hatch Spacing", Subtype = PropSubtype.Distance, Min = 0.5, Max = 20, ShowIf = "Kind=Section")] public double HatchSpacing { get; set; } = 2.5;
    [Prop("Hatch Angle", Min = 0, Max = 180, ShowIf = "Kind=Section")] public double HatchAngle { get; set; } = 45;
    /// <summary>Detail views: circle on the parent in its view-plane coordinates (model mm).</summary>
    public Vec2d DetailCenter { get; set; }
    public double DetailRadius { get; set; }

    [JsonIgnore] public bool IsChild => Kind != DrawingViewKind.Base;
}

/// <summary>
/// Broken-out section (ASME Y14.3): inside a closed boundary drawn on a view, material is removed from the front down to
/// a depth, the cut face is hatched and the boundary is a thin break line where it crosses material.
/// </summary>
public sealed class DrawingBreakOut
{
    public string Id { get; set; } = "";
    /// <summary>Boundary points in the view's view-plane coordinates (model mm).</summary>
    public List<Vec2d> Boundary { get; set; } = new();
    [Prop("Spline", Description = "Smooth closed spline through the points (else a polygon).")] public bool Spline { get; set; } = true;
    [Prop("Depth", Subtype = PropSubtype.Distance, Min = 0, Max = 10000, Description = "How deep material is removed, from the front of the view's bodies (model mm).")] public double Depth { get; set; } = 10;

    /// <summary>The boundary as a closed polygon (a centripetal Catmull–Rom spline sampled finely, or the points themselves).</summary>
    public List<Vec2d> Polygon()
    {
        var p = Boundary.Where((q, i) => i == 0 || Vec2d.Distance(q, Boundary[i - 1]) > 1e-9).ToList();
        if (p.Count > 2 && Vec2d.Distance(p[0], p[^1]) < 1e-9) p.RemoveAt(p.Count - 1);
        if (!Spline || p.Count < 3) return p;
        var r = new List<Vec2d>();
        int n = p.Count;
        for (int i = 0; i < n; i++)
        {
            var p0 = p[(i - 1 + n) % n]; var p1 = p[i]; var p2 = p[(i + 1) % n]; var p3 = p[(i + 2) % n];
            // Centripetal Catmull-Rom: knot spacing is the square root of the chord
            // length (no loops or cusps); each piece is evaluated with the Barry-Goldman
            // pyramid of linear interpolations, giving 16 points between p1 and p2.
            double t0 = 0, t1 = t0 + Math.Sqrt(Math.Max(1e-12, Vec2d.Distance(p0, p1))), t2 = t1 + Math.Sqrt(Math.Max(1e-12, Vec2d.Distance(p1, p2))), t3 = t2 + Math.Sqrt(Math.Max(1e-12, Vec2d.Distance(p2, p3)));
            const int steps = 16;
            for (int k = 0; k < steps; k++)
            {
                double t = t1 + (t2 - t1) * k / steps;
                var a1 = p0 * ((t1 - t) / (t1 - t0)) + p1 * ((t - t0) / (t1 - t0));
                var a2 = p1 * ((t2 - t) / (t2 - t1)) + p2 * ((t - t1) / (t2 - t1));
                var a3 = p2 * ((t3 - t) / (t3 - t2)) + p3 * ((t - t2) / (t3 - t2));
                var b1 = a1 * ((t2 - t) / (t2 - t0)) + a2 * ((t - t0) / (t2 - t0));
                var b2 = a2 * ((t3 - t) / (t3 - t1)) + a3 * ((t - t1) / (t3 - t1));
                r.Add(b1 * ((t2 - t) / (t2 - t1)) + b2 * ((t - t1) / (t2 - t1)));
            }
        }
        return r;
    }
}

/// <summary>Reference from a dimension to view geometry.</summary>
public sealed class DimRef
{
    public DimRefKind Kind { get; set; }
    public string Body { get; set; } = "";
    /// <summary>Edge index (vertex, centre, edge) or face index (silhouette).</summary>
    public int Index { get; set; } = -1;
    /// <summary>Vertex: 0 = edge start, 1 = edge end. Silhouette: side ±1.</summary>
    public int End { get; set; }
    /// <summary>World point at creation (vertex, circle centre, edge midpoint), used to re-find renumbered geometry.</summary>
    public Vec3d Hint { get; set; }
    public Vec3d HintDir { get; set; }
    /// <summary>
    /// The hint as a fraction of the view's bodies' bounding box at creation (0…1 per axis): re-finds geometry that moved
    /// with the part's size (a configuration with another length that also adds or suppresses features).
    /// </summary>
    public Vec3d? HintRel { get; set; }
    /// <summary>
    /// Circle and arc refs: the radius (mm) at creation, kept like the hint positions so a dimension that loses its
    /// circle still shows the value it had. 0 = not known (files from before it was stored).
    /// </summary>
    public double Radius { get; set; }

    /// <summary>Position of <paramref name="p"/> as fractions of <paramref name="box"/> (0.5 along a flat axis).</summary>
    public static Vec3d Relative(Box3d box, Vec3d p)
    {
        static double F(double v, double lo, double hi) => hi - lo > 1e-9 ? (v - lo) / (hi - lo) : 0.5;
        return new Vec3d(F(p.X, box.Min.X, box.Max.X), F(p.Y, box.Min.Y, box.Max.Y), F(p.Z, box.Min.Z, box.Max.Z));
    }

    /// <summary>Where a relative hint lies in <paramref name="box"/>.</summary>
    public static Vec3d Absolute(Box3d box, Vec3d rel) =>
        new(box.Min.X + rel.X * (box.Max.X - box.Min.X), box.Min.Y + rel.Y * (box.Max.Y - box.Min.Y), box.Min.Z + rel.Z * (box.Max.Z - box.Min.Z));
    /// <summary>Point refs: view-plane coordinates (model mm).</summary>
    public Vec2d Point { get; set; }

    public DimRef Clone() => (DimRef)MemberwiseClone();
    public override string ToString() => Kind == DimRefKind.Point ? $"Point{Point}" : $"{Kind} {Body}#{Index}{(Kind == DimRefKind.Vertex ? "." + End : "")}";
}

public sealed class DrawingDimension
{
    public string Id { get; set; } = "";
    public string ViewId { get; set; } = "";
    [Prop("Kind", ReadOnly = true)] public DimensionKind Kind { get; set; }
    public List<DimRef> Refs { get; set; } = new();
    /// <summary>
    /// The model direction this dimension measures along (horizontal, vertical, ordinates, aligned), and the direction its
    /// view looked from when it was made. Both are zero until the view first turns or changes side (drawing.edit_view
    /// records them from the view as it was): from then on a dimension measures across the sheet on whichever axis its
    /// direction now lies, and is lost (LOST REF) when the view no longer shows that direction across the sheet, rather
    /// than measuring something else.
    /// </summary>
    public Vec3d Along { get; set; }
    public Vec3d SeenFrom { get; set; }
    /// <summary>
    /// Placement (sheet mm). Linear: distance of the dimension line from the midpoint of the measured points along the
    /// normal. Radius, diameter, hole callout: leader length outside the circle. Angle: arc radius. Ordinate: baseline
    /// offset from the origin along the extension direction.
    /// </summary>
    [Prop("Offset", Subtype = PropSubtype.Distance, Min = -2000, Max = 2000)] public double Offset { get; set; } = 10;
    /// <summary>Linear: text shift along the dimension line (sheet mm). Leaders: direction (radians).</summary>
    public double TextShift { get; set; }
    public double LeaderAngle { get; set; } = Math.PI / 4;
    [Prop("Decimals", Min = -1, Max = 6, Description = "-1 = the drawing default.")] public int Precision { get; set; } = -1;
    [Prop("Tolerance")] public ToleranceKind Tolerance { get; set; }
    [Prop("Upper", Min = -1000, Max = 1000, ShowIf = "Tolerance=Symmetric|Deviation|Limits")] public double Upper { get; set; } = 0.1;
    [Prop("Lower", Min = -1000, Max = 1000, ShowIf = "Tolerance=Deviation|Limits", Description = "Magnitude below nominal.")] public double Lower { get; set; } = 0.1;
    [Prop("Prefix", Description = "e.g. 4X ")] public string Prefix { get; set; } = "";
    [Prop("Suffix")] public string Suffix { get; set; } = "";
    [Prop("Text", Description = "Override; <> stands for the measured value. Hole callouts: lines separated by \\n.")] public string Text { get; set; } = "";
}

public sealed class DrawingNote
{
    public string Id { get; set; } = "";
    [Prop("Text", Subtype = PropSubtype.Multiline)] public string Text { get; set; } = "";
    public Vec2d Position { get; set; }
    [Prop("Height", Subtype = PropSubtype.Distance, Min = 1, Max = 50)] public double Height { get; set; } = 3;
    /// <summary>Leader target: a view geometry reference (with <see cref="ViewId"/>) or a sheet point.</summary>
    public string? ViewId { get; set; }
    public DimRef? Leader { get; set; }
    public Vec2d? LeaderPoint { get; set; }
}

/// <summary>
/// Feature control frame (ASME Y14.5-2018 §6): geometric characteristic, tolerance (Ø for a cylindrical zone, MMC/LMC,
/// projected zone, free state, tangent plane) and up to three datum references with modifiers; a second row makes a
/// composite or two single-segment frame. It is attached to a dimension (placed under its text), to view geometry
/// (a leader with an arrow to an edge or circle), or free on the sheet.
/// </summary>
public sealed class DrawingFeatureControl
{
    public string Id { get; set; } = "";
    [Prop("Characteristic")] public GdtCharacteristic Characteristic { get; set; } = GdtCharacteristic.Position;
    [Prop("Diameter Zone", Description = "Ø before the tolerance: a cylindrical tolerance zone.")] public bool Diameter { get; set; }
    [Prop("Tolerance", Min = 0, Max = 1000, Precision = 4, Description = "Tolerance value in drawing units.")] public double Tolerance { get; set; } = 0.1;
    [Prop("Modifier", Description = "Material condition of the tolerance: MMC Ⓜ or LMC Ⓛ (none = regardless of feature size).")] public MaterialCondition Modifier { get; set; }
    [Prop("Projected Zone", Min = 0, Max = 10000, Description = "Ⓟ and the projected zone height (drawing units); 0 = none.")] public double ProjectedHeight { get; set; }
    [Prop("Free State", Description = "Ⓕ")] public bool FreeState { get; set; }
    [Prop("Tangent Plane", Description = "Ⓣ")] public bool TangentPlane { get; set; }
    [Prop("Primary Datum", Description = "Letter, e.g. A (A-B for a common datum).")] public string Datum1 { get; set; } = "";
    [Prop("Primary Modifier")] public MaterialCondition Datum1Modifier { get; set; }
    [Prop("Secondary Datum")] public string Datum2 { get; set; } = "";
    [Prop("Secondary Modifier")] public MaterialCondition Datum2Modifier { get; set; }
    [Prop("Tertiary Datum")] public string Datum3 { get; set; } = "";
    [Prop("Tertiary Modifier")] public MaterialCondition Datum3Modifier { get; set; }
    [Prop("Rows", Description = "Composite: one symbol over two rows (pattern-locating and feature-relating); Two Segment: two stacked single-segment frames.")] public FcfRows Rows { get; set; }
    [Prop("Row 2 Characteristic", ShowIf = "Rows=TwoSegment")] public GdtCharacteristic Characteristic2 { get; set; } = GdtCharacteristic.Position;
    [Prop("Row 2 Diameter Zone", ShowIf = "Rows=Composite|TwoSegment")] public bool Diameter2 { get; set; }
    [Prop("Row 2 Tolerance", Min = 0, Max = 1000, Precision = 4, ShowIf = "Rows=Composite|TwoSegment")] public double Tolerance2 { get; set; } = 0.05;
    [Prop("Row 2 Modifier", ShowIf = "Rows=Composite|TwoSegment")] public MaterialCondition Modifier2 { get; set; }
    [Prop("Row 2 Primary Datum", ShowIf = "Rows=Composite|TwoSegment")] public string Datum2_1 { get; set; } = "";
    [Prop("Row 2 Primary Modifier", ShowIf = "Rows=Composite|TwoSegment")] public MaterialCondition Datum2_1Modifier { get; set; }
    [Prop("Row 2 Secondary Datum", ShowIf = "Rows=Composite|TwoSegment")] public string Datum2_2 { get; set; } = "";
    [Prop("Row 2 Secondary Modifier", ShowIf = "Rows=Composite|TwoSegment")] public MaterialCondition Datum2_2Modifier { get; set; }
    [Prop("Row 2 Tertiary Datum", ShowIf = "Rows=Composite|TwoSegment")] public string Datum2_3 { get; set; } = "";
    [Prop("Row 2 Tertiary Modifier", ShowIf = "Rows=Composite|TwoSegment")] public MaterialCondition Datum2_3Modifier { get; set; }
    [Prop("Above", Description = "Text above the frame, e.g. 4X Ø6.5 THRU.")] public string Above { get; set; } = "";
    [Prop("Below", Description = "Text below the frame, e.g. UNIT BASIS.")] public string Below { get; set; } = "";

    /// <summary>Attachment to a dimension (the frame sits under its text).</summary>
    public string? DimensionId { get; set; }
    /// <summary>Attachment to view geometry: the view and the edge, silhouette, circle or point the leader points at.</summary>
    public string? ViewId { get; set; }
    public DimRef? Target { get; set; }
    /// <summary>Where on a straight edge the leader lands (0 = start, 1 = end).</summary>
    public double TargetT { get; set; } = 0.5;
    /// <summary>Sheet mm: the frame's upper left corner relative to the attachment (its arrow point, or under the dimension text); free frames: on the sheet.</summary>
    public Vec2d Offset { get; set; }

    /// <summary>Datum references of a row (1 or 2): letter and modifier, empty letters skipped.</summary>
    public List<(string Letter, MaterialCondition Modifier)> DatumsOf(int row)
    {
        var all = row == 1
            ? new[] { (Datum1, Datum1Modifier), (Datum2, Datum2Modifier), (Datum3, Datum3Modifier) }
            : new[] { (Datum2_1, Datum2_1Modifier), (Datum2_2, Datum2_2Modifier), (Datum2_3, Datum2_3Modifier) };
        return all.Where(d => !string.IsNullOrWhiteSpace(d.Item1)).Select(d => (d.Item1.Trim().ToUpperInvariant(), d.Item2)).ToList();
    }
}

/// <summary>
/// Datum feature symbol (ASME Y14.5-2018 §7): the datum letter in a square frame on a leader ending in a filled triangle
/// that sits on an edge (or its extension line), on a dimension line in line with a feature of size, or free.
/// </summary>
public sealed class DrawingDatum
{
    public string Id { get; set; } = "";
    [Prop("Letter", Description = "Datum feature letter (I, O and Q are not used).")] public string Letter { get; set; } = "A";
    /// <summary>Attachment to a dimension (a feature of size): the triangle sits on its dimension line or leader shoulder.</summary>
    public string? DimensionId { get; set; }
    public string? ViewId { get; set; }
    /// <summary>The edge (or silhouette) the triangle sits on, or a point.</summary>
    public DimRef? Target { get; set; }
    public double TargetT { get; set; } = 0.5;
    /// <summary>Sheet mm: the letter box's centre relative to the attachment point; free symbols: on the sheet.</summary>
    public Vec2d Offset { get; set; }
}

/// <summary>Drawing scale strings: "1:2", "2:1", "1/2", "0.5".</summary>
public static class DrawingScale
{
    public static readonly double[] Standard = { 50, 20, 10, 5, 4, 2, 1, 0.5, 0.25, 0.2, 0.1, 0.05, 0.02, 0.01 };

    /// <summary>
    /// Scale factor (sheet mm per model mm): "1:2" gives 0.5, "2:1" gives 2; <paramref name="fallback"/> otherwise.
    /// </summary>
    public static double Parse(string? s, double fallback = 1)
    {
        if (string.IsNullOrWhiteSpace(s)) return fallback;
        s = s.Trim();
        foreach (var sep in new[] { ':', '/' })
        {
            var i = s.IndexOf(sep);
            if (i > 0 && double.TryParse(s[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && double.TryParse(s[(i + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && a > 0 && b > 0)
                return a / b;
        }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;
    }

    public static string Format(double scale)
    {
        static string N(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);
        return scale >= 1 ? $"{N(scale)}:1" : $"1:{N(1 / scale)}";
    }

    /// <summary>Largest standard scale not above <paramref name="max"/>.</summary>
    public static double Fit(double max) => Standard.FirstOrDefault(s => s <= max * (1 + 1e-9), Standard[^1]);
}
