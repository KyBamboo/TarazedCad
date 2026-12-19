using System.Globalization;
using System.Text;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Dxf;

/// <summary>
/// Output version. <see cref="R2000"/> (AC1015) is the default: it is the oldest version with LWPOLYLINE, SPLINE, ELLIPSE,
/// HATCH, lineweights and <c>$INSUNITS</c>, and it is read by every AutoCAD since 2000, LibreCAD (libdxfrw), QCAD, BricsCAD,
/// DraftSight, FreeCAD, Inkscape and the common laser/waterjet CAM packages (LightBurn, SheetCam, RDWorks, Fusion, Vectric),
/// several of which still do not read the newer R2004+ features; handles and owners are written so AutoCAD opens it without
/// recovery. <see cref="R12"/> (AC1009) is for legacy CAM/CNC readers that only know R12: ellipses and splines are written as
/// polylines (within <see cref="DxfWriter.ChordTolerance"/>), polylines as POLYLINE/VERTEX, hatches as lines or SOLID
/// triangles, and there is no units header or lineweight.
/// </summary>
public enum DxfVersion { R12, R2000 }

/// <summary>AutoCAD colour index constants.</summary>
public static class DxfColors
{
    public const int ByBlock = 0, Red = 1, Yellow = 2, Green = 3, Cyan = 4, Blue = 5, Magenta = 6, White = 7, Gray = 8, LightGray = 9, ByLayer = 256;
}

/// <summary>Lineweights in 1/100 mm (DXF code 370; R2000 only).</summary>
public static class DxfLineweights
{
    public const int ByLayer = -1, ByBlock = -2, Default = -3;
    public const int W013 = 13, W018 = 18, W025 = 25, W035 = 35, W050 = 50, W070 = 70, W100 = 100;
}

/// <summary>Standard linetypes (ISO/acadiso.lin definitions in mm, converted to the drawing units on output).</summary>
public static class DxfLinetypes
{
    public const string Continuous = "CONTINUOUS", Hidden = "HIDDEN", Hidden2 = "HIDDEN2", Dashed = "DASHED", Dashed2 = "DASHED2",
        Center = "CENTER", Center2 = "CENTER2", Phantom = "PHANTOM", Phantom2 = "PHANTOM2", DashDot = "DASHDOT";

    /// <summary>Name → (description, pattern in mm: positive = dash, negative = gap, 0 = dot).</summary>
    public static readonly IReadOnlyDictionary<string, (string Description, double[] Pattern)> Standard =
        new Dictionary<string, (string, double[])>(StringComparer.OrdinalIgnoreCase)
        {
            [Hidden] = ("Hidden __ __ __ __ __ __ __ __ __ __ __ __", new[] { 6.35, -3.175 }),
            [Hidden2] = ("Hidden (.5x) _ _ _ _ _ _ _ _ _ _ _ _ _ _ _", new[] { 3.175, -1.5875 }),
            [Dashed] = ("Dashed __ __ __ __ __ __ __ __ __ __ __ _", new[] { 12.7, -6.35 }),
            [Dashed2] = ("Dashed (.5x) _ _ _ _ _ _ _ _ _ _ _ _ _ _", new[] { 6.35, -3.175 }),
            [Center] = ("Center ____ _ ____ _ ____ _ ____ _ ____ _ ____", new[] { 31.75, -6.35, 6.35, -6.35 }),
            [Center2] = ("Center (.5x) ___ _ ___ _ ___ _ ___ _ ___ _ ___", new[] { 19.05, -3.175, 3.175, -3.175 }),
            [Phantom] = ("Phantom ______  __  __  ______  __  __  ______", new[] { 31.75, -6.35, 6.35, -6.35, 6.35, -6.35 }),
            [Phantom2] = ("Phantom (.5x) ___ _ _ ___ _ _ ___ _ _ ___", new[] { 15.875, -3.175, 3.175, -3.175, 3.175, -3.175 }),
            [DashDot] = ("Dash dot __ . __ . __ . __ . __ . __ . __", new[] { 12.7, -6.35, 0, -6.35 }),
        };
}

/// <summary>Text justification (DXF codes 72/73).</summary>
public enum DxfTextAlign
{
    BaselineLeft, BaselineCenter, BaselineRight, BottomLeft, BottomCenter, BottomRight,
    MiddleLeft, MiddleCenter, MiddleRight, TopLeft, TopCenter, TopRight,
}

/// <summary>
/// Per-entity attributes. Null members fall back to <see cref="DxfWriter.Current"/> (whose nulls mean layer "0" and colour,
/// linetype and lineweight BYLAYER).
/// </summary>
public readonly record struct DxfStyle(string? Layer = null, int? Color = null, string? Linetype = null, double? LinetypeScale = null, int? Lineweight = null)
{
    public static DxfStyle OnLayer(string layer) => new(Layer: layer);
    internal DxfStyle Over(DxfStyle b) => new(Layer ?? b.Layer, Color ?? b.Color, Linetype ?? b.Linetype, LinetypeScale ?? b.LinetypeScale, Lineweight ?? b.Lineweight);
}

/// <summary>Polyline vertex; <see cref="Bulge"/> = tan(arc sweep / 4) of the segment to the next vertex (positive = CCW).</summary>
public readonly record struct DxfVertex(Vec2d Position, double Bulge = 0);

/// <summary>One line family of a hatch pattern at scale 1 (pattern units = mm): lines through Base + k·Offset at Angle.</summary>
public sealed record DxfPatternLine(double AngleDeg, Vec2d Base, Vec2d Offset, double[]? Dashes = null);

/// <summary>Hatch fill: solid, a predefined ANSI pattern, or user-defined parallel lines.</summary>
public sealed record DxfHatchPattern(string Name, IReadOnlyList<DxfPatternLine> Lines, double AngleDeg = 0, double Scale = 1, bool IsSolid = false, bool UserDefined = false)
{
    public static DxfHatchPattern Solid { get; } = new("SOLID", Array.Empty<DxfPatternLine>(), IsSolid: true);
    /// <summary>ANSI31 (iron / general section): 45° lines 3.175 mm apart at scale 1.</summary>
    public static DxfHatchPattern Ansi31(double scale = 1, double angleDeg = 0) => new("ANSI31", new[] { new DxfPatternLine(45, Vec2d.Zero, new Vec2d(0, 3.175)) }, angleDeg, scale);
    /// <summary>ANSI32 (steel): pairs of 45° lines.</summary>
    public static DxfHatchPattern Ansi32(double scale = 1, double angleDeg = 0) => new("ANSI32", new[]
    {
        new DxfPatternLine(45, Vec2d.Zero, new Vec2d(0, 9.525)),
        new DxfPatternLine(45, new Vec2d(4.490128, 0), new Vec2d(0, 9.525)),
    }, angleDeg, scale);
    /// <summary>ANSI37 (lead, plastics, insulation): 45°/135° cross hatch.</summary>
    public static DxfHatchPattern Ansi37(double scale = 1, double angleDeg = 0) => new("ANSI37", new[]
    {
        new DxfPatternLine(45, Vec2d.Zero, new Vec2d(0, 3.175)),
        new DxfPatternLine(135, Vec2d.Zero, new Vec2d(0, 3.175)),
    }, angleDeg, scale);
    /// <summary>User-defined parallel lines at <paramref name="angleDeg"/>, <paramref name="spacing"/> apart (drawing units).</summary>
    public static DxfHatchPattern UserLines(double angleDeg, double spacing) => new("_USER", new[] { new DxfPatternLine(0, Vec2d.Zero, new Vec2d(0, spacing)) }, angleDeg, 1, UserDefined: true);
}

/// <summary>How <see cref="DxfWriter.Hatch"/> writes the fill.</summary>
public enum DxfHatchMode
{
    /// <summary>A HATCH entity (R2000; editable in CAD). R12 output always uses <see cref="Lines"/>/SOLID.</summary>
    Entity,
    /// <summary>Explicit LINE entities clipped to the boundary (readable by every DXF consumer; solid fills become SOLID triangles).</summary>
    Lines,
}

/// <summary>
/// General 2D DXF writer: layers (colour, linetype, lineweight), standard linetypes, lines, arcs, circles, ellipses,
/// polylines with bulges, NURBS splines, points, single-line text, SOLID fills, hatches (HATCH entity or clipped lines)
/// and blocks. Coordinates are in drawing units (<see cref="Units"/>), angles in radians. Output passes ezdxf's audit.
/// <code>
/// var w = new DxfWriter();                                   // R2000, millimetres
/// w.AddLayer("VISIBLE", DxfColors.White, lineweight: DxfLineweights.W050);
/// w.AddLayer("HIDDEN", DxfColors.Yellow, DxfLinetypes.Hidden, DxfLineweights.W025);
/// w.Current = DxfStyle.OnLayer("VISIBLE");
/// w.Line(new Vec2d(0, 0), new Vec2d(100, 0));
/// w.Circle(new Vec2d(50, 25), 5, DxfStyle.OnLayer("HIDDEN"));
/// w.Text(new Vec2d(50, -10), "SECTION A-A", 3.5, align: DxfTextAlign.TopCenter);
/// w.Save("drawing.dxf");
/// </code>
/// </summary>
public sealed class DxfWriter
{
    public DxfWriter(DxfVersion version = DxfVersion.R2000, DxfUnit units = DxfUnit.Millimeters)
    {
        Version = version;
        Units = units;
        AddLayer("0");
    }

    public DxfVersion Version { get; }
    /// <summary>Drawing units written to <c>$INSUNITS</c>/<c>$MEASUREMENT</c> (R2000) and used to scale standard linetypes and patterns.</summary>
    public DxfUnit Units { get; set; }
    /// <summary>Global linetype scale (<c>$LTSCALE</c>).</summary>
    public double LinetypeScale { get; set; } = 1;
    /// <summary>Maximum deviation (drawing units) where a curve has to be approximated (R12 splines/ellipses, hatch boundaries and clipping).</summary>
    public double ChordTolerance { get; set; } = 0.005;
    /// <summary>Defaults for entities added without explicit attributes.</summary>
    public DxfStyle Current { get; set; }

    private bool R2000 => Version == DxfVersion.R2000;
    private double UnitScale => Units is DxfUnit.Unitless ? 1 : 1 / DxfUnits.ToMillimeters(Units);

    // ------------------------------------------------------------------ tables

    private sealed record LayerDef(string Name, int Color, string Linetype, int Lineweight, bool Plot);
    private sealed record LinetypeDef(string Name, string Description, double[] Pattern);
    private readonly List<LayerDef> _layers = new();
    private readonly List<LinetypeDef> _linetypes = new();

    /// <summary>Adds (or redefines) a layer. Colour is an ACI index 1..255; the linetype must be standard or added with <see cref="AddLinetype"/>.</summary>
    public DxfWriter AddLayer(string name, int color = DxfColors.White, string linetype = DxfLinetypes.Continuous, int lineweight = DxfLineweights.Default, bool plot = true)
    {
        ValidateName(name, "layer");
        if (color is < 1 or > 255) throw new ArgumentOutOfRangeException(nameof(color), "Layer colour must be an ACI index 1..255.");
        RequireLinetype(linetype);
        var i = _layers.FindIndex(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var def = new LayerDef(name, color, linetype.ToUpperInvariant(), lineweight, plot);
        if (i >= 0) _layers[i] = def; else _layers.Add(def);
        return this;
    }

    /// <summary>Defines a custom linetype; pattern in drawing units (dash &gt; 0, gap &lt; 0, dot = 0).</summary>
    public DxfWriter AddLinetype(string name, string description, params double[] pattern)
    {
        ValidateName(name, "linetype");
        if (pattern.Length == 0) throw new ArgumentException("A linetype pattern needs at least one element.");
        _linetypes.RemoveAll(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _linetypes.Add(new LinetypeDef(name.ToUpperInvariant(), description, pattern));
        return this;
    }

    public IReadOnlyList<string> LayerNames => _layers.Select(l => l.Name).ToList();

    private static void ValidateName(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException($"A {what} name cannot be empty.");
        if (name.IndexOfAny(new[] { '<', '>', '/', '\\', '"', ':', ';', '?', '*', '|', '=', '`', '\r', '\n' }) >= 0)
            throw new ArgumentException($"Invalid character in {what} name '{name}'.");
    }

    private bool KnownLinetype(string lt) =>
        lt.Equals("CONTINUOUS", StringComparison.OrdinalIgnoreCase) || lt.Equals("BYLAYER", StringComparison.OrdinalIgnoreCase) || lt.Equals("BYBLOCK", StringComparison.OrdinalIgnoreCase)
        || DxfLinetypes.Standard.ContainsKey(lt) || _linetypes.Any(l => l.Name.Equals(lt, StringComparison.OrdinalIgnoreCase));

    private void RequireLinetype(string? lt)
    {
        if (lt != null && !KnownLinetype(lt)) throw new ArgumentException($"Unknown linetype '{lt}'. Use DxfLinetypes or AddLinetype first.");
    }

    // ------------------------------------------------------------------ entity storage

    private sealed class Ent
    {
        public string Type = "";
        public DxfStyle Style;
        public readonly List<(int Code, string Value)> Body = new();
        public List<Ent>? Children; // R12 POLYLINE vertices
    }

    private sealed class Block
    {
        public string Name = "";
        public Vec2d Base;
        public readonly List<Ent> Entities = new();
    }

    private readonly List<Ent> _model = new();
    private readonly List<Block> _blocks = new();
    private Block? _openBlock;
    private Box2d _bounds = Box2d.Empty;

    /// <summary>Number of entities written so far (model space and blocks).</summary>
    public int EntityCount => _model.Count + _blocks.Sum(b => b.Entities.Count);

    /// <summary>Extents of the model-space geometry added so far.</summary>
    public Box2d Bounds => _bounds;

    private Ent New(string type, DxfStyle? style)
    {
        var st = (style ?? default).Over(Current);
        RequireLinetype(st.Linetype);
        if (st.Layer != null) ValidateName(st.Layer, "layer");
        if (st.Color is { } c && (c < 0 || c > 256)) throw new ArgumentOutOfRangeException(nameof(style), "Colour must be 0..256 (ACI, BYBLOCK = 0, BYLAYER = 256).");
        var e = new Ent { Type = type, Style = st };
        (_openBlock?.Entities ?? _model).Add(e);
        return e;
    }

    private void Grow(Vec2d p) { if (_openBlock == null) _bounds.Add(p); }
    private void Grow(Box2d b) { if (_openBlock == null) _bounds.Add(b); }

    private static void Check(Vec2d p, string what)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) throw new ArgumentException($"{what} is not a finite point.");
    }

    // Group 100 subclass markers ("AcDbLine", ...) say which C++ class the following codes belong to; they exist from
    // R13 on and would confuse R12 readers, so they are only written for R2000.
    private void Sub(Ent e, string marker) { if (R2000) e.Body.Add((100, marker)); }
    // A point is three tags: X at code, Y at code + 10, Z at code + 20 (always 0 here; P2 omits Z where DXF does).
    private static void P(Ent e, int code, Vec2d p) { e.Body.Add((code, F(p.X))); e.Body.Add((code + 10, F(p.Y))); e.Body.Add((code + 20, "0.0")); }
    private static void P2(Ent e, int code, Vec2d p) { e.Body.Add((code, F(p.X))); e.Body.Add((code + 10, F(p.Y))); }
    private static void D(Ent e, int code, double v) => e.Body.Add((code, F(v)));
    private static void I(Ent e, int code, int v) => e.Body.Add((code, v.ToString(CultureInfo.InvariantCulture)));
    private static void S(Ent e, int code, string v) => e.Body.Add((code, v));

    /// <summary>Invariant, round-trippable decimal without exponent (some CAM readers choke on "1E-05").</summary>
    public static string FormatNumber(double v) => F(v);

    internal static string F(double v)
    {
        if (!double.IsFinite(v)) throw new ArgumentException("Cannot write a non-finite number to DXF.");
        if (Math.Abs(v) < 1e-14) return "0.0";
        // "R" gives the shortest text that parses back to the same double; if that uses an exponent, fall back to
        // up to 18 fixed decimals. A trailing ".0" marks integers as reals for strict readers.
        var s = v.ToString("R", CultureInfo.InvariantCulture);
        if (s.Contains('E')) s = v.ToString("0.0#################", CultureInfo.InvariantCulture);
        if (!s.Contains('.')) s += ".0";
        return s;
    }

    // ------------------------------------------------------------------ primitives

    public void Line(Vec2d a, Vec2d b, DxfStyle? style = null)
    {
        Check(a, "Line start"); Check(b, "Line end");
        var e = New("LINE", style);
        Sub(e, "AcDbLine"); P(e, 10, a); P(e, 11, b);
        Grow(a); Grow(b);
    }

    public void Circle(Vec2d center, double radius, DxfStyle? style = null)
    {
        Check(center, "Circle centre");
        if (!(radius > 0)) throw new ArgumentException("Circle radius must be positive.");
        var e = New("CIRCLE", style);
        Sub(e, "AcDbCircle"); P(e, 10, center); D(e, 40, radius);
        Grow(new Box2d(center - new Vec2d(radius, radius), center + new Vec2d(radius, radius)));
    }

    /// <summary>Counter-clockwise arc from <paramref name="startAngle"/> to <paramref name="endAngle"/> (radians).</summary>
    public void Arc(Vec2d center, double radius, double startAngle, double endAngle, DxfStyle? style = null)
    {
        Check(center, "Arc centre");
        if (!(radius > 0)) throw new ArgumentException("Arc radius must be positive.");
        var e = New("ARC", style);
        Sub(e, "AcDbCircle"); P(e, 10, center); D(e, 40, radius);
        Sub(e, "AcDbArc"); D(e, 50, NormDeg(MathX.Deg(startAngle))); D(e, 51, NormDeg(MathX.Deg(endAngle)));
        var sweep = MathX.WrapAngle(endAngle - startAngle); if (sweep < 1e-12) sweep = MathX.TwoPi;
        Grow(new ArcSeg2d(center, radius, startAngle, sweep).Bounds());
    }

    private static double NormDeg(double d) { d %= 360; if (d < 0) d += 360; if (d >= 360 - 1e-12) d = 0; return d; }

    /// <summary>
    /// Writes an arc of either direction. DXF ARC always runs counter-clockwise from angle 50 to 51, so a clockwise arc
    /// is written as the same arc traced from its end back to its start.
    /// </summary>
    public void Arc(ArcSeg2d a, DxfStyle? style = null)
    {
        if (Math.Abs(a.Sweep) >= MathX.TwoPi - 1e-12) { Circle(a.Center, a.Radius, style); return; }
        if (a.Sweep >= 0) Arc(a.Center, a.Radius, a.StartAngle, a.StartAngle + a.Sweep, style);
        else Arc(a.Center, a.Radius, a.StartAngle + a.Sweep, a.StartAngle, style);
    }

    public void Ellipse(EllipseSeg2d el, DxfStyle? style = null)
    {
        if (!(el.MajorRadius > 0) || !(el.MinorRadius > 0)) throw new ArgumentException("Ellipse radii must be positive.");
        if (!R2000) { PolylineApprox(el, style); return; }
        double major = el.MajorRadius, minor = el.MinorRadius, rot = el.Rotation, t0 = el.StartParam, sweep = el.Sweep;
        // DXF ELLIPSE runs counter-clockwise (41 → 42, radians) and needs ratio 40 = minor/major ≤ 1. A clockwise arc
        // is written from its end; if the axes are the wrong way round, the major axis is turned 90° and the parameter
        // shifted by −90° to describe the same points. 11 = major-axis end point relative to the centre.
        if (sweep < 0) { t0 += sweep; sweep = -sweep; }
        if (minor > major) { (major, minor) = (minor, major); rot += MathX.HalfPi; t0 -= MathX.HalfPi; }
        bool full = sweep >= MathX.TwoPi - 1e-12;
        var e = New("ELLIPSE", style);
        Sub(e, "AcDbEllipse"); P(e, 10, el.Center); P(e, 11, Vec2d.FromAngle(rot, major));
        D(e, 210, 0); D(e, 220, 0); D(e, 230, 1);
        D(e, 40, Math.Min(1, minor / major));
        if (full) { D(e, 41, 0); D(e, 42, MathX.TwoPi); }
        else { var s = MathX.WrapAngle(t0); D(e, 41, s); D(e, 42, s + sweep); }
        Grow(el.Bounds());
    }

    /// <summary>Lightweight polyline (POLYLINE/VERTEX in R12). Bulges give exact arcs between vertices.</summary>
    public void Polyline(IReadOnlyList<DxfVertex> vertices, bool closed, DxfStyle? style = null)
    {
        if (vertices.Count < 2) throw new ArgumentException("A polyline needs at least two vertices.");
        foreach (var v in vertices) { Check(v.Position, "Polyline vertex"); if (!double.IsFinite(v.Bulge)) throw new ArgumentException("Bulge must be finite."); }
        // LWPOLYLINE: 90 vertex count, 70 bit 1 = closed, then 10/20 per vertex with an optional 42 bulge. R12 has only
        // the old POLYLINE: header with 66 = 1 ("vertices follow") and a dummy 10 point, VERTEX records, SEQEND.
        if (R2000)
        {
            var e = New("LWPOLYLINE", style);
            Sub(e, "AcDbPolyline"); I(e, 90, vertices.Count); I(e, 70, closed ? 1 : 0);
            foreach (var v in vertices)
            {
                P2(e, 10, v.Position);
                if (v.Bulge != 0) D(e, 42, v.Bulge);
            }
        }
        else
        {
            var e = New("POLYLINE", style);
            I(e, 66, 1); P(e, 10, Vec2d.Zero); I(e, 70, closed ? 1 : 0);
            e.Children = new List<Ent>();
            foreach (var v in vertices)
            {
                var ve = new Ent { Type = "VERTEX", Style = e.Style };
                P(ve, 10, v.Position);
                if (v.Bulge != 0) D(ve, 42, v.Bulge);
                e.Children.Add(ve);
            }
        }
        for (int i = 0; i < vertices.Count; i++)
        {
            Grow(vertices[i].Position);
            if (vertices[i].Bulge != 0 && (closed || i + 1 < vertices.Count) && DxfGeometry.BulgeSegment(vertices[i].Position, vertices[(i + 1) % vertices.Count].Position, vertices[i].Bulge) is { } seg)
                Grow(seg.Bounds());
        }
    }

    public void Polyline(IReadOnlyList<Vec2d> points, bool closed, DxfStyle? style = null) => Polyline(points.Select(p => new DxfVertex(p)).ToList(), closed, style);

    /// <summary>
    /// NURBS spline (control points, knots, weights written exactly). <paramref name="fitPoints"/> are stored as well when
    /// given (they do not define the curve). R12: approximated by a polyline.
    /// </summary>
    public void Spline(SplineSeg2d s, IReadOnlyList<Vec2d>? fitPoints = null, DxfStyle? style = null)
    {
        foreach (var p in s.ControlPoints) Check(p, "Spline control point");
        if (!R2000) { PolylineApprox(s, style); return; }
        bool rational = s.Weights.Count == s.ControlPoints.Count && s.Weights.Any(w => Math.Abs(w - s.Weights[0]) > 1e-15);
        var e = New("SPLINE", style);
        Sub(e, "AcDbSpline");
        // 70 flags: 8 = planar, 4 = rational. 71 degree; 72/73/74 = knot, control point and fit point counts;
        // 42/43/44 = knot, control point and fit tolerances.
        D(e, 210, 0); D(e, 220, 0); D(e, 230, 1);
        I(e, 70, 8 | (rational ? 4 : 0));
        I(e, 71, s.Degree); I(e, 72, s.Knots.Count); I(e, 73, s.ControlPoints.Count); I(e, 74, fitPoints?.Count ?? 0);
        D(e, 42, 1e-10); D(e, 43, 1e-10);
        if (fitPoints is { Count: > 0 }) D(e, 44, 1e-10);
        foreach (var k in s.Knots) D(e, 40, k);
        if (rational) foreach (var w in s.Weights) D(e, 41, w);
        foreach (var p in s.ControlPoints) P(e, 10, p);
        if (fitPoints != null) foreach (var p in fitPoints) P(e, 11, p);
        Grow(s.Bounds());
    }

    public void Point(Vec2d p, DxfStyle? style = null)
    {
        Check(p, "Point");
        var e = New("POINT", style);
        Sub(e, "AcDbPoint"); P(e, 10, p);
        Grow(p);
    }

    /// <summary>
    /// Single-line TEXT. <paramref name="position"/> is the alignment point for <paramref name="align"/>, height in drawing
    /// units, rotation in radians. °, ± and Ø become %%d, %%p and %%c; other non-ASCII characters \U+XXXX.
    /// </summary>
    public void Text(Vec2d position, string text, double height, double rotation = 0, DxfTextAlign align = DxfTextAlign.BaselineLeft, DxfStyle? style = null, double widthFactor = 1)
    {
        Check(position, "Text position");
        if (!(height > 0)) throw new ArgumentException("Text height must be positive.");
        int h = (int)align % 3, v = align switch
        {
            DxfTextAlign.BaselineLeft or DxfTextAlign.BaselineCenter or DxfTextAlign.BaselineRight => 0,
            DxfTextAlign.BottomLeft or DxfTextAlign.BottomCenter or DxfTextAlign.BottomRight => 1,
            DxfTextAlign.MiddleLeft or DxfTextAlign.MiddleCenter or DxfTextAlign.MiddleRight => 2,
            _ => 3,
        };
        // TEXT: 10 first alignment point, 40 height, 1 string, 50 rotation (degrees), 41 width factor, 7 text style,
        // 72 horizontal / 73 vertical justification. Any justification but baseline-left needs the 11 alignment point,
        // and R2000 places 73 after a second AcDbText marker.
        var e = New("TEXT", style);
        Sub(e, "AcDbText");
        P(e, 10, position); D(e, 40, height); S(e, 1, EncodeText(text));
        if (rotation != 0) D(e, 50, NormDeg(MathX.Deg(rotation)));
        if (widthFactor != 1) D(e, 41, widthFactor);
        S(e, 7, R2000 ? "Standard" : "STANDARD");
        if (h != 0) I(e, 72, h);
        if (h != 0 || v != 0) P(e, 11, position);
        Sub(e, "AcDbText");
        if (v != 0) I(e, 73, v);
        // Approximate extents for $EXTMIN/$EXTMAX.
        var w = height * 0.7 * Math.Max(1, text.Length) * widthFactor;
        Grow(position - new Vec2d(w, height)); Grow(position + new Vec2d(w, height));
    }

    /// <summary>Filled triangle or quadrilateral (points in boundary order), e.g. dimension arrowheads.</summary>
    public void Solid(Vec2d a, Vec2d b, Vec2d c, Vec2d? d = null, DxfStyle? style = null)
    {
        var e = New("SOLID", style);
        Sub(e, "AcDbTrace");
        // DXF SOLID vertex order is 1, 2, 4, 3 for a quad.
        P(e, 10, a); P(e, 11, b); P(e, 12, d ?? c); P(e, 13, c);
        Grow(a); Grow(b); Grow(c); if (d is { } dd) Grow(dd);
    }

    /// <summary>Any curve: lines, arcs, circles, ellipses and splines exactly; other types as polylines.</summary>
    public void Curve(Curve2d c, DxfStyle? style = null)
    {
        switch (c)
        {
            case LineSeg2d l: Line(l.A, l.B, style); break;
            case ArcSeg2d a: Arc(a, style); break;
            case CircleSeg2d ci: Circle(ci.Center, ci.Radius, style); break;
            case EllipseSeg2d el: Ellipse(el, style); break;
            case SplineSeg2d s: Spline(s, null, style); break;
            default: PolylineApprox(c, style); break;
        }
    }

    /// <summary>
    /// A closed loop. With <paramref name="asPolyline"/>, loops made only of lines and arcs become one closed (LW)POLYLINE
    /// with bulges (preferred by some CAM software); otherwise each segment is its own entity.
    /// </summary>
    public void Loop(Loop2d loop, DxfStyle? style = null, bool asPolyline = false)
    {
        if (asPolyline && loop.Segments.Count > 0 && loop.Segments.All(s => s is LineSeg2d or ArcSeg2d) && loop.IsClosedChain(Math.Max(1e-9, loop.Bounds().Size.Length * 1e-9)))
        {
            Polyline(loop.Segments.Select(s => new DxfVertex(s.Start, s is ArcSeg2d a ? DxfGeometry.Bulge(a.Sweep) : 0)).ToList(), true, style);
            return;
        }
        foreach (var s in loop.Segments) Curve(s, style);
    }

    /// <summary>Outer loop and holes of a region (holes on <paramref name="holeStyle"/> when given).</summary>
    public void Region(Region2d region, DxfStyle? style = null, DxfStyle? holeStyle = null, bool asPolyline = false)
    {
        Loop(region.Outer, style, asPolyline);
        foreach (var h in region.Holes) Loop(h, holeStyle ?? style, asPolyline);
    }

    private void PolylineApprox(Curve2d c, DxfStyle? style)
    {
        var pts = DxfGeometry.Flatten(c, Math.Max(ChordTolerance, 1e-9));
        bool closed = c.IsClosed && pts.Count > 3;
        if (closed) pts.RemoveAt(pts.Count - 1);
        if (pts.Count >= 2) Polyline(pts, closed, style);
    }

    // ------------------------------------------------------------------ hatch

    /// <summary>
    /// Fills the area bounded by <paramref name="boundary"/> (closed loops, even-odd: holes alternate). Boundaries are written
    /// as polyline paths with bulges (ellipses/splines approximated within <see cref="ChordTolerance"/>).
    /// </summary>
    public void Hatch(IReadOnlyList<Loop2d> boundary, DxfHatchPattern pattern, DxfStyle? style = null, DxfHatchMode mode = DxfHatchMode.Entity)
    {
        if (boundary.Count == 0) throw new ArgumentException("A hatch needs at least one boundary loop.");
        if (!R2000 || mode == DxfHatchMode.Lines) { HatchAsGeometry(boundary, pattern, style); return; }
        var paths = boundary.Select(BoundaryVertices).Where(v => v.Count >= 2).ToList();
        if (paths.Count == 0) throw new ArgumentException("Hatch boundary loops are empty.");
        // HATCH layout: 10 elevation point, 210 normal, 2 pattern name, 70 solid-fill flag, 71 associative (0 = no),
        // 91 number of boundary paths. Each path: 92 type flags (2 = polyline, 1 = external), 72 has-bulge, 73 closed,
        // 93 vertex count, the vertices, 97 number of source objects (none). Then 75 style (0 = odd parity, i.e.
        // even-odd), 76 pattern type (0 user-defined, 1 predefined), the pattern definition, and 98 seed point count.
        var e = New("HATCH", style);
        Sub(e, "AcDbHatch");
        P(e, 10, Vec2d.Zero); D(e, 210, 0); D(e, 220, 0); D(e, 230, 1);
        S(e, 2, pattern.Name); I(e, 70, pattern.IsSolid ? 1 : 0); I(e, 71, 0);
        I(e, 91, paths.Count);
        for (int i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            bool bulges = path.Any(v => v.Bulge != 0);
            I(e, 92, 2 | (i == 0 ? 1 : 0)); I(e, 72, bulges ? 1 : 0); I(e, 73, 1); I(e, 93, path.Count);
            foreach (var v in path) { P2(e, 10, v.Position); if (bulges) D(e, 42, v.Bulge); }
            I(e, 97, 0);
            foreach (var v in path) Grow(v.Position);
        }
        I(e, 75, 0); I(e, 76, pattern.IsSolid ? 1 : pattern.UserDefined ? 0 : 1);
        if (!pattern.IsSolid)
        {
            // 52 angle and 41 scale are informational (for editing); 78 lines follow, each already rotated and scaled
            // into drawing units: 53 angle, 43/44 base point, 45/46 offset to the next parallel line, 79 + 49 dashes.
            // Pattern definitions are in mm, hence UnitScale for other drawing units.
            double sc = pattern.UserDefined ? 1 : pattern.Scale * UnitScale;
            D(e, 52, NormDeg(pattern.AngleDeg)); D(e, 41, pattern.UserDefined ? 1 : pattern.Scale); I(e, 77, 0);
            I(e, 78, pattern.Lines.Count);
            foreach (var l in pattern.Lines)
            {
                double ang = l.AngleDeg + pattern.AngleDeg;
                var b = (l.Base * sc).Rotate(MathX.Rad(pattern.AngleDeg));
                var off = (l.Offset * sc).Rotate(MathX.Rad(ang));
                D(e, 53, NormDeg(ang)); D(e, 43, b.X); D(e, 44, b.Y); D(e, 45, off.X); D(e, 46, off.Y);
                var dashes = l.Dashes ?? Array.Empty<double>();
                I(e, 79, dashes.Length);
                foreach (var d in dashes) D(e, 49, d * sc);
            }
        }
        I(e, 98, 0);
    }

    private List<DxfVertex> BoundaryVertices(Loop2d loop)
    {
        var verts = new List<DxfVertex>();
        foreach (var s in loop.Segments)
        {
            switch (s)
            {
                case LineSeg2d l: verts.Add(new DxfVertex(l.A)); break;
                case ArcSeg2d a: verts.Add(new DxfVertex(a.Start, DxfGeometry.Bulge(a.Sweep))); break;
                case CircleSeg2d c:
                    {
                        // Two half-circle bulges.
                        // (A half turn has bulge tan(π/4) = ±1.)
                        var sgn = c.Clockwise ? -1 : 1;
                        verts.Add(new DxfVertex(c.Start, sgn)); verts.Add(new DxfVertex(c.PointAt(0.5), sgn));
                        break;
                    }
                default:
                    {
                        var pl = DxfGeometry.Flatten(s, Math.Max(ChordTolerance, 1e-9));
                        for (int i = 0; i + 1 < pl.Count; i++) verts.Add(new DxfVertex(pl[i]));
                        break;
                    }
            }
        }
        // Drop a duplicated closing vertex.
        if (verts.Count > 2 && verts[0].Position.ApproxEquals(verts[^1].Position, 1e-12)) verts.RemoveAt(verts.Count - 1);
        return verts;
    }

    private void HatchAsGeometry(IReadOnlyList<Loop2d> boundary, DxfHatchPattern pattern, DxfStyle? style)
    {
        var polys = boundary.Select(LoopPolygon).Where(p => p.Count >= 3).ToList();
        if (polys.Count == 0) return;
        if (pattern.IsSolid)
        {
            // Solid fill as SOLID triangles, even-odd like the HATCH entity and the pattern lines: loops are nested by
            // containment, each loop inside an even number of others is an outline with the loops directly inside it
            // as holes (separate islands, and islands inside holes, are filled on their own).
            foreach (var (outer, holes) in Polygon2d.NestEvenOdd(polys))
            {
                var (v, idx) = Polygon2d.TriangulateWithHoles(new List<Vec2d>(outer), holes.Select(h => new List<Vec2d>(h)).ToList());
                for (int i = 0; i + 2 < idx.Count; i += 3) Solid(v[idx[i]], v[idx[i + 1]], v[idx[i + 2]], null, style);
            }
            return;
        }
        foreach (var seg in ClipPatternLines(polys, pattern)) Line(seg.A, seg.B, style);
    }

    private List<Vec2d> LoopPolygon(Loop2d loop)
    {
        var pts = new List<Vec2d>();
        foreach (var seg in loop.Segments)
        {
            var pl = DxfGeometry.Flatten(seg, Math.Max(ChordTolerance, 1e-9));
            for (int i = 0; i + 1 < pl.Count; i++)
                if (pts.Count == 0 || !pts[^1].ApproxEquals(pl[i], 1e-12)) pts.Add(pl[i]);
        }
        if (pts.Count > 1 && pts[0].ApproxEquals(pts[^1], 1e-12)) pts.RemoveAt(pts.Count - 1);
        return pts;
    }

    /// <summary>Pattern line segments inside the even-odd area of the polygons (dashes are drawn as continuous lines).</summary>
    public List<(Vec2d A, Vec2d B)> ClipPatternLines(IReadOnlyList<List<Vec2d>> polys, DxfHatchPattern pattern)
    {
        var result = new List<(Vec2d, Vec2d)>();
        var box = Box2d.Empty; foreach (var p in polys) foreach (var q in p) box.Add(q);
        if (box.IsEmpty) return result;
        double sc = pattern.UserDefined ? 1 : pattern.Scale * UnitScale;
        foreach (var l in pattern.Lines)
        {
            double ang = MathX.Rad(l.AngleDeg + pattern.AngleDeg);
            var dir = Vec2d.FromAngle(ang); var nrm = dir.Perp();
            var off = (l.Offset * sc).Rotate(ang);
            var basePt = (l.Base * sc).Rotate(MathX.Rad(pattern.AngleDeg));
            // Only the offset's component across the lines sets the spacing; its along-line part shifts dash phase,
            // which does not matter for continuous lines.
            double spacing = Math.Abs(Vec2d.Dot(off, nrm));
            if (!(spacing > 1e-12)) continue;
            // Range of line offsets covering the box.
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var c in new[] { box.Min, box.Max, new Vec2d(box.Min.X, box.Max.Y), new Vec2d(box.Max.X, box.Min.Y) })
            { var d = Vec2d.Dot(c - basePt, nrm); lo = Math.Min(lo, d); hi = Math.Max(hi, d); }
            long k0 = (long)Math.Floor(lo / spacing), k1 = (long)Math.Ceiling(hi / spacing);
            if (k1 - k0 > 20000) throw new ArgumentException("Hatch pattern spacing is too small for the boundary (more than 20000 lines).");
            double sgn = Vec2d.Dot(off, nrm) >= 0 ? 1 : -1;
            for (long k = k0; k <= k1; k++)
            {
                var origin = basePt + nrm * (sgn * k * spacing);
                var ts = new List<double>();
                foreach (var poly in polys)
                    for (int i = 0; i < poly.Count; i++)
                    {
                        var a = poly[i]; var b = poly[(i + 1) % poly.Count];
                        double da = Vec2d.Dot(a - origin, nrm), db = Vec2d.Dot(b - origin, nrm);
                        if ((da > 0) == (db > 0)) continue; // half-open rule avoids double counting vertices
                        double t = da / (da - db);
                        var x = a + (b - a) * t;
                        ts.Add(Vec2d.Dot(x - origin, dir));
                    }
                ts.Sort();
                for (int i = 0; i + 1 < ts.Count; i += 2)
                    if (ts[i + 1] - ts[i] > 1e-9) result.Add((origin + dir * ts[i], origin + dir * ts[i + 1]));
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ blocks

    /// <summary>Starts a block definition; entities go into it until <see cref="EndBlock"/>.</summary>
    public void BeginBlock(string name, Vec2d basePoint = default)
    {
        if (_openBlock != null) throw new InvalidOperationException("Blocks cannot be nested; call EndBlock first.");
        ValidateName(name, "block");
        if (name.StartsWith('*') || _blocks.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"Block '{name}' already exists or is reserved.");
        _openBlock = new Block { Name = name, Base = basePoint };
        _blocks.Add(_openBlock);
    }

    public void EndBlock()
    {
        if (_openBlock == null) throw new InvalidOperationException("No block is open.");
        _openBlock = null;
    }

    /// <summary>Block reference (scale may be negative to mirror; rotation in radians).</summary>
    public void Insert(string blockName, Vec2d position, double scaleX = 1, double scaleY = 1, double rotation = 0, DxfStyle? style = null)
    {
        var b = _blocks.FirstOrDefault(x => x.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"Block '{blockName}' is not defined.");
        if (ReferenceEquals(b, _openBlock)) throw new InvalidOperationException("A block cannot insert itself.");
        var e = New("INSERT", style);
        Sub(e, "AcDbBlockReference"); S(e, 2, b.Name); P(e, 10, position);
        if (scaleX != 1) D(e, 41, scaleX);
        if (scaleY != 1) D(e, 42, scaleY);
        if (rotation != 0) D(e, 50, NormDeg(MathX.Deg(rotation)));
        Grow(position);
    }

    // ------------------------------------------------------------------ text encoding

    internal static string EncodeText(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '°': sb.Append("%%d"); continue;
                case '±': sb.Append("%%p"); continue;
                case 'Ø': case '⌀': case 'ø': sb.Append("%%c"); continue;
                case '\r': continue;
                case '\n': sb.Append(' '); continue;
            }
            if (ch < 32) continue;
            if (ch < 127) sb.Append(ch);
            else sb.Append("\\U+").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static string EncodeName(string s) => EncodeText(s);

    // ------------------------------------------------------------------ output

    public void Save(string path)
    {
        var bytes = ToBytes();
        File.WriteAllBytes(path, bytes);
    }

    public byte[] ToBytes() => Encoding.ASCII.GetBytes(ToDxfString());

    public void Write(TextWriter w) => w.Write(ToDxfString());

    public string ToDxfString()
    {
        if (_openBlock != null) throw new InvalidOperationException($"Block '{_openBlock.Name}' is still open; call EndBlock.");
        var o = new Out();
        // Layers and linetypes referenced by entities.
        var layers = new List<LayerDef>(_layers);
        void UseLayer(string? name)
        {
            if (name == null || layers.Any(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return;
            layers.Add(new LayerDef(name, DxfColors.White, DxfLinetypes.Continuous, DxfLineweights.Default, true));
        }
        foreach (var e in _model) UseLayer(e.Style.Layer);
        foreach (var b in _blocks) foreach (var e in b.Entities) UseLayer(e.Style.Layer);
        var usedLt = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in layers) usedLt.Add(l.Linetype);
        foreach (var e in _model.Concat(_blocks.SelectMany(b => b.Entities))) if (e.Style.Linetype != null) usedLt.Add(e.Style.Linetype);
        usedLt.RemoveWhere(n => n is "CONTINUOUS" or "BYLAYER" or "BYBLOCK" || n.Equals("Continuous", StringComparison.OrdinalIgnoreCase) || n.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) || n.Equals("ByBlock", StringComparison.OrdinalIgnoreCase));
        var ltDefs = usedLt.Select(n =>
        {
            var custom = _linetypes.FirstOrDefault(l => l.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (custom != null) return custom;
            var (desc, pat) = DxfLinetypes.Standard[n];
            return new LinetypeDef(n.ToUpperInvariant(), desc, pat.Select(x => x * UnitScale).ToArray());
        }).ToList();
        if (R2000) WriteR2000(o, layers, ltDefs); else WriteR12(o, layers, ltDefs);
        return o.ToString();
    }

    private sealed class Out
    {
        private readonly StringBuilder _sb = new(1 << 16);
        // One group: code right-aligned in 3 characters, then the value, each on its own CRLF line as AutoCAD writes.
        public void T(int code, string value)
        {
            _sb.Append(code.ToString(CultureInfo.InvariantCulture).PadLeft(3)).Append("\r\n").Append(value).Append("\r\n");
        }
        public void T(int code, int value) => T(code, value.ToString(CultureInfo.InvariantCulture));
        public void T(int code, double value) => T(code, F(value));
        public void Pt(int code, Vec2d p) { T(code, p.X); T(code + 10, p.Y); T(code + 20, 0.0); }
        public override string ToString() => _sb.ToString();
    }

    private (Vec2d Min, Vec2d Max) Extents()
    {
        if (_bounds.IsEmpty) return (Vec2d.Zero, Vec2d.Zero);
        return (_bounds.Min, _bounds.Max);
    }

    private void Header(Out o, string acadver, int handseed)
    {
        o.T(0, "SECTION"); o.T(2, "HEADER");
        o.T(9, "$ACADVER"); o.T(1, acadver);
        if (R2000) { o.T(9, "$ACADMAINTVER"); o.T(70, 6); }
        o.T(9, "$DWGCODEPAGE"); o.T(3, "ANSI_1252");
        var (mn, mx) = Extents();
        o.T(9, "$INSBASE"); o.Pt(10, Vec2d.Zero);
        o.T(9, "$EXTMIN"); o.Pt(10, mn);
        o.T(9, "$EXTMAX"); o.Pt(10, mx);
        o.T(9, "$LIMMIN"); o.T(10, mn.X); o.T(20, mn.Y);
        o.T(9, "$LIMMAX"); o.T(10, mx.X); o.T(20, mx.Y);
        o.T(9, "$LTSCALE"); o.T(40, LinetypeScale);
        o.T(9, "$TEXTSTYLE"); o.T(7, R2000 ? "Standard" : "STANDARD");
        o.T(9, "$CLAYER"); o.T(8, "0");
        o.T(9, "$CELTYPE"); o.T(6, R2000 ? "ByLayer" : "BYLAYER");
        o.T(9, "$CECOLOR"); o.T(62, 256);
        // Display settings: decimal lengths with 4 places, angles in decimal degrees. $HANDSEED (below) must be
        // larger than every handle in the file.
        o.T(9, "$LUNITS"); o.T(70, 2);
        o.T(9, "$LUPREC"); o.T(70, 4);
        o.T(9, "$AUNITS"); o.T(70, 0);
        o.T(9, "$PDMODE"); o.T(70, 0);
        if (R2000)
        {
            o.T(9, "$HANDSEED"); o.T(5, handseed.ToString("X", CultureInfo.InvariantCulture));
            o.T(9, "$PSLTSCALE"); o.T(70, 1);
            o.T(9, "$MEASUREMENT"); o.T(70, Units is DxfUnit.Inches or DxfUnit.Feet or DxfUnit.Mils or DxfUnit.Yards or DxfUnit.Miles or DxfUnit.Microinches ? 0 : 1);
            o.T(9, "$CELWEIGHT"); o.T(370, -1);
            o.T(9, "$LWDISPLAY"); o.T(290, 1);
            o.T(9, "$INSUNITS"); o.T(70, (int)Units);
            o.T(9, "$PSTYLEMODE"); o.T(290, 1);
        }
        else { o.T(9, "$HANDLING"); o.T(70, 0); }
        o.T(0, "ENDSEC");
    }

    private void Style(Out o, DxfStyle st)
    {
        o.T(8, EncodeName(st.Layer ?? "0"));
        if (st.Linetype != null) o.T(6, LtName(st.Linetype));
        if (st.Color is { } c && c != DxfColors.ByLayer) o.T(62, c);
        if (R2000 && st.Lineweight is { } lw && lw != DxfLineweights.ByLayer) o.T(370, lw);
        if (st.LinetypeScale is { } s && s != 1) o.T(48, s);
    }

    /// <summary>Linetype reference as AutoCAD spells it in each version.</summary>
    private string LtName(string lt) => lt.ToUpperInvariant() switch
    {
        "CONTINUOUS" => R2000 ? "Continuous" : "CONTINUOUS",
        "BYLAYER" => R2000 ? "ByLayer" : "BYLAYER",
        "BYBLOCK" => R2000 ? "ByBlock" : "BYBLOCK",
        var u => u,
    };

    // LTYPE body: 3 description, 72 alignment (always 65 = 'A'), 73 element count, 40 total pattern length,
    // 49 per element (dash > 0, gap < 0, dot 0).
    private static void LinetypeBody(Out o, LinetypeDef d)
    {
        o.T(3, d.Description); o.T(72, 65); o.T(73, d.Pattern.Length);
        o.T(40, d.Pattern.Sum(Math.Abs));
        foreach (var x in d.Pattern) { o.T(49, x); }
    }

    // ---- R12

    private void WriteR12(Out o, List<LayerDef> layers, List<LinetypeDef> lts)
    {
        Header(o, "AC1009", 0);
        o.T(0, "SECTION"); o.T(2, "TABLES");
        o.T(0, "TABLE"); o.T(2, "LTYPE"); o.T(70, lts.Count + 1);
        o.T(0, "LTYPE"); o.T(2, "CONTINUOUS"); o.T(70, 0); o.T(3, "Solid line"); o.T(72, 65); o.T(73, 0); o.T(40, 0.0);
        foreach (var d in lts) { o.T(0, "LTYPE"); o.T(2, d.Name); o.T(70, 0); LinetypeBody(o, d); }
        o.T(0, "ENDTAB");
        o.T(0, "TABLE"); o.T(2, "LAYER"); o.T(70, layers.Count);
        foreach (var l in layers) { o.T(0, "LAYER"); o.T(2, EncodeName(l.Name)); o.T(70, 0); o.T(62, l.Color); o.T(6, LtName(l.Linetype)); }
        o.T(0, "ENDTAB");
        o.T(0, "TABLE"); o.T(2, "STYLE"); o.T(70, 1);
        o.T(0, "STYLE"); o.T(2, "STANDARD"); o.T(70, 0); o.T(40, 0.0); o.T(41, 1.0); o.T(50, 0.0); o.T(71, 0); o.T(42, 2.5); o.T(3, "txt"); o.T(4, "");
        o.T(0, "ENDTAB");
        o.T(0, "TABLE"); o.T(2, "VIEW"); o.T(70, 0); o.T(0, "ENDTAB");
        o.T(0, "TABLE"); o.T(2, "UCS"); o.T(70, 0); o.T(0, "ENDTAB");
        o.T(0, "TABLE"); o.T(2, "APPID"); o.T(70, 1); o.T(0, "APPID"); o.T(2, "ACAD"); o.T(70, 0); o.T(0, "ENDTAB");
        o.T(0, "ENDSEC");
        o.T(0, "SECTION"); o.T(2, "BLOCKS");
        foreach (var b in _blocks)
        {
            o.T(0, "BLOCK"); o.T(8, "0"); o.T(2, EncodeName(b.Name)); o.T(70, 0); o.Pt(10, b.Base); o.T(3, EncodeName(b.Name)); o.T(1, "");
            foreach (var e in b.Entities) WriteEntityR12(o, e);
            o.T(0, "ENDBLK"); o.T(8, "0");
        }
        o.T(0, "ENDSEC");
        o.T(0, "SECTION"); o.T(2, "ENTITIES");
        foreach (var e in _model) WriteEntityR12(o, e);
        o.T(0, "ENDSEC");
        o.T(0, "EOF");
    }

    private void WriteEntityR12(Out o, Ent e)
    {
        o.T(0, e.Type);
        Style(o, e.Style);
        foreach (var (c, v) in e.Body) o.T(c, v);
        if (e.Children != null)
        {
            foreach (var v in e.Children) { o.T(0, v.Type); Style(o, e.Style); foreach (var (c, val) in v.Body) o.T(c, val); }
            o.T(0, "SEQEND"); Style(o, e.Style);
        }
    }

    // ---- R2000

    // R2000 files are an object database: every table, record, block, entity and object carries a unique hex handle
    // (group 5, 105 for DIMSTYLE) and names its owner's handle (330). AutoCAD opens the file without "recovery" only
    // when the minimum set of tables, block records, layouts and dictionaries below exists and the links agree.
    private void WriteR2000(Out o, List<LayerDef> layers, List<LinetypeDef> lts)
    {
        int next = 1;
        string H() => (next++).ToString("X", CultureInfo.InvariantCulture);
        // Fixed objects.
        string tVport = H(), tLtype = H(), tLayer = H(), tStyle = H(), tView = H(), tUcs = H(), tAppid = H(), tDimstyle = H(), tBlockRec = H();
        string dRoot = H(), dGroup = H(), dLayout = H(), dMline = H(), dPlotSet = H(), dPlotStyle = H(), placeholder = H(), mlineStd = H();
        string brModel = H(), brPaper = H(), layoutModel = H(), layoutPaper = H();
        string blkModel = H(), endModel = H(), blkPaper = H(), endPaper = H();
        string vpActive = H(), ltByBlock = H(), ltByLayer = H(), ltCont = H(), styleStd = H(), appAcad = H(), dimStd = H();
        var ltHandles = lts.Select(_ => H()).ToList();
        var layerHandles = layers.Select(_ => H()).ToList();
        var blockRecs = _blocks.Select(_ => (Rec: H(), Begin: H(), End: H())).ToList();
        // Entity handles are allocated while writing; the seed is known after counting.
        int entityCount = _model.Sum(e => 1) + _blocks.Sum(b => b.Entities.Count);
        int handseed = next + entityCount + 1;
        Header(o, "AC1015", handseed);

        o.T(0, "SECTION"); o.T(2, "CLASSES");
        void Class(string dxf, string cpp) { o.T(0, "CLASS"); o.T(1, dxf); o.T(2, cpp); o.T(3, "ObjectDBX Classes"); o.T(90, 0); o.T(280, 0); o.T(281, 0); }
        Class("ACDBDICTIONARYWDFLT", "AcDbDictionaryWithDefault");
        Class("ACDBPLACEHOLDER", "AcDbPlaceHolder");
        Class("LAYOUT", "AcDbLayout");
        o.T(0, "ENDSEC");

        o.T(0, "SECTION"); o.T(2, "TABLES");
        void Table(string name, string h, int count) { o.T(0, "TABLE"); o.T(2, name); o.T(5, h); o.T(330, "0"); o.T(100, "AcDbSymbolTable"); o.T(70, count); }
        void Rec(string type, string h, string owner, string sub) { o.T(0, type); o.T(5, h); o.T(330, owner); o.T(100, "AcDbSymbolTableRecord"); o.T(100, sub); }
        // VPORT: *Active zoomed to the extents.
        Table("VPORT", tVport, 1);
        {
            Rec("VPORT", vpActive, tVport, "AcDbViewportTableRecord");
            var (mn, mx) = Extents();
            var c = (mn + mx) * 0.5; var size = mx - mn;
            double height = Math.Max(1, Math.Max(size.Y, size.X / 1.6) * 1.1);
            o.T(2, "*Active"); o.T(70, 0);
            o.T(10, 0.0); o.T(20, 0.0); o.T(11, 1.0); o.T(21, 1.0); o.T(12, c.X); o.T(22, c.Y); o.T(13, 0.0); o.T(23, 0.0);
            o.T(14, 10.0); o.T(24, 10.0); o.T(15, 10.0); o.T(25, 10.0); o.T(16, 0.0); o.T(26, 0.0); o.T(36, 1.0); o.T(17, 0.0); o.T(27, 0.0); o.T(37, 0.0);
            o.T(40, height); o.T(41, 1.6); o.T(42, 50.0); o.T(43, 0.0); o.T(44, 0.0); o.T(50, 0.0); o.T(51, 0.0);
            o.T(71, 0); o.T(72, 1000); o.T(73, 1); o.T(74, 3); o.T(75, 0); o.T(76, 0); o.T(77, 0); o.T(78, 0);
        }
        o.T(0, "ENDTAB");
        Table("LTYPE", tLtype, 3 + lts.Count);
        foreach (var (name, h) in new[] { ("ByBlock", ltByBlock), ("ByLayer", ltByLayer), ("Continuous", ltCont) })
        {
            Rec("LTYPE", h, tLtype, "AcDbLinetypeTableRecord");
            o.T(2, name); o.T(70, 0); o.T(3, name == "Continuous" ? "Solid line" : ""); o.T(72, 65); o.T(73, 0); o.T(40, 0.0);
        }
        for (int i = 0; i < lts.Count; i++)
        {
            // Same body as LinetypeBody, plus a 74 = 0 (plain dash, no embedded shape or text) after each element.
            Rec("LTYPE", ltHandles[i], tLtype, "AcDbLinetypeTableRecord");
            o.T(2, lts[i].Name); o.T(70, 0);
            o.T(3, lts[i].Description); o.T(72, 65); o.T(73, lts[i].Pattern.Length); o.T(40, lts[i].Pattern.Sum(Math.Abs));
            foreach (var x in lts[i].Pattern) { o.T(49, x); o.T(74, 0); }
        }
        o.T(0, "ENDTAB");
        Table("LAYER", tLayer, layers.Count);
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            Rec("LAYER", layerHandles[i], tLayer, "AcDbLayerTableRecord");
            o.T(2, EncodeName(l.Name)); o.T(70, 0); o.T(62, l.Color); o.T(6, LtName(l.Linetype));
            // 290 = plot flag, 370 = lineweight, 390 = handle of the plot style (the "Normal" placeholder object).
            if (!l.Plot) o.T(290, 0);
            o.T(370, l.Lineweight); o.T(390, placeholder);
        }
        o.T(0, "ENDTAB");
        Table("STYLE", tStyle, 1);
        Rec("STYLE", styleStd, tStyle, "AcDbTextStyleTableRecord");
        o.T(2, "Standard"); o.T(70, 0); o.T(40, 0.0); o.T(41, 1.0); o.T(50, 0.0); o.T(71, 0); o.T(42, 2.5); o.T(3, "txt"); o.T(4, "");
        o.T(0, "ENDTAB");
        Table("VIEW", tView, 0); o.T(0, "ENDTAB");
        Table("UCS", tUcs, 0); o.T(0, "ENDTAB");
        Table("APPID", tAppid, 1);
        Rec("APPID", appAcad, tAppid, "AcDbRegAppTableRecord"); o.T(2, "ACAD"); o.T(70, 0);
        o.T(0, "ENDTAB");
        Table("DIMSTYLE", tDimstyle, 1); o.T(100, "AcDbDimStyleTable");
        o.T(0, "DIMSTYLE"); o.T(105, dimStd); o.T(330, tDimstyle); o.T(100, "AcDbSymbolTableRecord"); o.T(100, "AcDbDimStyleTableRecord");
        o.T(2, "Standard"); o.T(70, 0);
        o.T(0, "ENDTAB");
        Table("BLOCK_RECORD", tBlockRec, 2 + _blocks.Count);
        Rec("BLOCK_RECORD", brModel, tBlockRec, "AcDbBlockTableRecord"); o.T(2, "*Model_Space"); o.T(340, layoutModel);
        Rec("BLOCK_RECORD", brPaper, tBlockRec, "AcDbBlockTableRecord"); o.T(2, "*Paper_Space"); o.T(340, layoutPaper);
        for (int i = 0; i < _blocks.Count; i++) { Rec("BLOCK_RECORD", blockRecs[i].Rec, tBlockRec, "AcDbBlockTableRecord"); o.T(2, EncodeName(_blocks[i].Name)); o.T(340, "0"); }
        o.T(0, "ENDTAB");
        o.T(0, "ENDSEC");

        // BLOCKS
        o.T(0, "SECTION"); o.T(2, "BLOCKS");
        void BlockBegin(string h, string rec, string name, Vec2d basePt)
        {
            o.T(0, "BLOCK"); o.T(5, h); o.T(330, rec); o.T(100, "AcDbEntity"); o.T(8, "0"); o.T(100, "AcDbBlockBegin");
            o.T(2, name); o.T(70, 0); o.Pt(10, basePt); o.T(3, name); o.T(1, "");
        }
        void BlockEnd(string h, string rec) { o.T(0, "ENDBLK"); o.T(5, h); o.T(330, rec); o.T(100, "AcDbEntity"); o.T(8, "0"); o.T(100, "AcDbBlockEnd"); }
        BlockBegin(blkModel, brModel, "*Model_Space", Vec2d.Zero); BlockEnd(endModel, brModel);
        BlockBegin(blkPaper, brPaper, "*Paper_Space", Vec2d.Zero); BlockEnd(endPaper, brPaper);
        for (int i = 0; i < _blocks.Count; i++)
        {
            var b = _blocks[i];
            BlockBegin(blockRecs[i].Begin, blockRecs[i].Rec, EncodeName(b.Name), b.Base);
            foreach (var e in b.Entities) WriteEntityR2000(o, e, H(), blockRecs[i].Rec);
            BlockEnd(blockRecs[i].End, blockRecs[i].Rec);
        }
        o.T(0, "ENDSEC");

        o.T(0, "SECTION"); o.T(2, "ENTITIES");
        foreach (var e in _model) WriteEntityR2000(o, e, H(), brModel);
        o.T(0, "ENDSEC");

        // OBJECTS
        o.T(0, "SECTION"); o.T(2, "OBJECTS");
        void Dict(string h, string owner, params (string Name, string Handle)[] entries)
        {
            o.T(0, "DICTIONARY"); o.T(5, h); o.T(330, owner); o.T(100, "AcDbDictionary"); o.T(281, 1);
            foreach (var (n, eh) in entries) { o.T(3, n); o.T(350, eh); }
        }
        Dict(dRoot, "0", ("ACAD_GROUP", dGroup), ("ACAD_LAYOUT", dLayout), ("ACAD_MLINESTYLE", dMline), ("ACAD_PLOTSETTINGS", dPlotSet), ("ACAD_PLOTSTYLENAME", dPlotStyle));
        Dict(dGroup, dRoot);
        Dict(dLayout, dRoot, ("Model", layoutModel), ("Layout1", layoutPaper));
        Dict(dMline, dRoot, ("Standard", mlineStd));
        Dict(dPlotSet, dRoot);
        o.T(0, "ACDBDICTIONARYWDFLT"); o.T(5, dPlotStyle); o.T(330, dRoot); o.T(100, "AcDbDictionary"); o.T(281, 1);
        o.T(3, "Normal"); o.T(350, placeholder); o.T(100, "AcDbDictionaryWithDefault"); o.T(340, placeholder);
        o.T(0, "ACDBPLACEHOLDER"); o.T(5, placeholder); o.T(330, dPlotStyle);
        o.T(0, "MLINESTYLE"); o.T(5, mlineStd); o.T(102, "{ACAD_REACTORS"); o.T(330, dMline); o.T(102, "}"); o.T(330, dMline); o.T(100, "AcDbMlineStyle");
        o.T(2, "Standard"); o.T(70, 0); o.T(3, ""); o.T(62, 256); o.T(51, 90.0); o.T(52, 90.0); o.T(71, 2);
        o.T(49, 0.5); o.T(62, 256); o.T(6, "BYLAYER"); o.T(49, -0.5); o.T(62, 256); o.T(6, "BYLAYER");
        void Layout(string h, string name, int tab, string blockRec, bool model)
        {
            o.T(0, "LAYOUT"); o.T(5, h); o.T(102, "{ACAD_REACTORS"); o.T(330, dLayout); o.T(102, "}"); o.T(330, dLayout);
            o.T(100, "AcDbPlotSettings"); o.T(1, ""); o.T(4, "A3"); o.T(6, "");
            o.T(40, 7.5); o.T(41, 20.0); o.T(42, 7.5); o.T(43, 20.0); o.T(44, 420.0); o.T(45, 297.0); o.T(46, 0.0); o.T(47, 0.0); o.T(48, 0.0); o.T(49, 0.0);
            o.T(140, 0.0); o.T(141, 0.0); o.T(142, 1.0); o.T(143, 1.0); o.T(70, model ? 1024 : 0); o.T(72, 1); o.T(73, 0); o.T(74, 5); o.T(7, ""); o.T(75, 16); o.T(147, 1.0); o.T(148, 0.0); o.T(149, 0.0);
            o.T(100, "AcDbLayout"); o.T(1, name); o.T(70, 1); o.T(71, tab);
            o.T(10, 0.0); o.T(20, 0.0); o.T(11, 420.0); o.T(21, 297.0); o.T(12, 0.0); o.T(22, 0.0); o.T(32, 0.0);
            o.T(14, "1e+20"); o.T(24, "1e+20"); o.T(34, "1e+20"); o.T(15, "-1e+20"); o.T(25, "-1e+20"); o.T(35, "-1e+20");
            o.T(146, 0.0); o.T(13, 0.0); o.T(23, 0.0); o.T(33, 0.0); o.T(16, 1.0); o.T(26, 0.0); o.T(36, 0.0); o.T(17, 0.0); o.T(27, 1.0); o.T(37, 0.0);
            o.T(76, 1); o.T(330, blockRec);
        }
        Layout(layoutModel, "Model", 0, brModel, true);
        Layout(layoutPaper, "Layout1", 1, brPaper, false);
        o.T(0, "ENDSEC");
        o.T(0, "EOF");
    }

    private void WriteEntityR2000(Out o, Ent e, string handle, string owner)
    {
        o.T(0, e.Type); o.T(5, handle); o.T(330, owner); o.T(100, "AcDbEntity");
        Style(o, e.Style);
        foreach (var (c, v) in e.Body) o.T(c, v);
    }
}
