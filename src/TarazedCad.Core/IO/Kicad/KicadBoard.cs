using System.Globalization;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;

namespace TarazedCad.Core.IO.Kicad;

/// <summary>A board file TarazedCad cannot read (legacy KiCad format, not a board, malformed).</summary>
public sealed class KicadFormatException : Exception
{
    public KicadFormatException(string message) : base(message) { }
}

public enum KicadSide { Top, Bottom }

public enum KicadPadType { ThroughHole, Smd, Connect, NpThroughHole }

/// <summary>A footprint's 3D model entry: path as written (with ${VARIABLES}), offset (mm), scale and rotation (degrees).</summary>
public sealed class KicadModelRef
{
    public string Path { get; init; } = "";
    public Vec3d Offset { get; init; }
    public Vec3d Scale { get; init; } = new(1, 1, 1);
    public Vec3d Rotation { get; init; }
    public bool Hidden { get; init; }
    public double Opacity { get; init; } = 1;
}

/// <summary>A pad. <see cref="At"/> and <see cref="DrillOffset"/> are footprint-local KiCad coordinates (mm, Y down).</summary>
public sealed class KicadPad
{
    public string Number { get; init; } = "";
    public KicadPadType Type { get; init; }
    public string Shape { get; init; } = "";
    /// <summary>Position relative to the footprint origin, not rotated by the footprint orientation.</summary>
    public Vec2d At { get; init; }
    /// <summary>Absolute pad orientation in degrees (KiCad writes the footprint orientation plus the pad's own).</summary>
    public double Angle { get; init; }
    public Vec2d Size { get; init; }
    /// <summary>Drill size along the pad's X and Y (equal for round drills); zero when the pad has no hole.</summary>
    public Vec2d Drill { get; init; }
    public bool OvalDrill { get; init; }
    /// <summary>Drill offset from the pad centre in the pad's rotated frame.</summary>
    public Vec2d DrillOffset { get; init; }
    public List<string> Layers { get; init; } = new();
    public bool HasHole => Drill.X > 0 && Drill.Y > 0 && Type is KicadPadType.ThroughHole or KicadPadType.NpThroughHole;
}

/// <summary>A footprint on the board. Graphic and pad coordinates are local (footprint origin, unrotated, KiCad Y down).</summary>
public sealed class KicadFootprint
{
    public string LibId { get; init; } = "";
    public string Reference { get; set; } = "";
    public string Value { get; init; } = "";
    public string Uuid { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>Board position (KiCad coordinates, mm).</summary>
    public Vec2d Position { get; init; }
    /// <summary>Orientation in degrees, counter-clockwise as seen from the top.</summary>
    public double Angle { get; init; }
    public KicadSide Side { get; init; }
    public List<string> Attributes { get; init; } = new();
    public List<KicadPad> Pads { get; init; } = new();
    public List<KicadModelRef> Models { get; init; } = new();
    /// <summary>Courtyard outline (F.CrtYd / B.CrtYd), local coordinates.</summary>
    public List<Curve2d> Courtyard { get; init; } = new();
    /// <summary>Fabrication outline (F.Fab / B.Fab), local coordinates.</summary>
    public List<Curve2d> Fab { get; init; } = new();
    /// <summary>Edge.Cuts drawn inside the footprint (slots, board-edge connectors), local coordinates.</summary>
    public List<Curve2d> EdgeCuts { get; init; } = new();

    public bool IsMountingHole => LibId.Contains("MountingHole", StringComparison.OrdinalIgnoreCase);
    public bool BoardOnly => Attributes.Contains("board_only");
    public bool DoNotPopulate => Attributes.Contains("dnp");
    /// <summary>Identity used to follow the footprint through edits: its UUID, else the reference.</summary>
    public string Key => Uuid.Length > 0 ? Uuid : Reference;

    /// <summary>Footprint-local point → board (KiCad coordinates), applying the orientation like KiCad's RotatePoint.</summary>
    public Vec2d ToBoard(Vec2d local) => Position + KicadBoard.Rotate(local, Angle);

    public override string ToString() => $"{Reference} ({LibId}) at {Position} {Angle}° {Side}";
}

public sealed class KicadStackupLayer
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string? Color { get; init; }
    public string? Material { get; init; }
    public double Thickness { get; init; }
}

public sealed class KicadVia
{
    public Vec2d At { get; init; }
    public double Size { get; init; }
    public double Drill { get; init; }
    /// <summary>Through via (blind and micro vias do not go through the board).</summary>
    public bool Through { get; init; } = true;
}

/// <summary>
/// The parts of a .kicad_pcb file that matter for mechanical design: thickness, stackup, origins, Edge.Cuts, footprints
/// (pads, courtyards, 3D models) and vias. All coordinates are KiCad's: millimetres, X right, Y down.
/// File format: https://dev-docs.kicad.org/en/file-formats/sexpr-pcb/ (KiCad 6 and newer).
/// </summary>
public sealed class KicadBoard
{
    /// <summary>First format version written by KiCad 6 nightlies; KiCad 5.1 writes 20171130, KiCad 4 writes 4.</summary>
    public const int MinVersion = 20200000;
    /// <summary>Newest format version this reader was checked against (KiCad 10).</summary>
    public const int KnownVersion = 20260206;

    public int Version { get; init; }
    public string Generator { get; init; } = "";
    public string GeneratorVersion { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>Overall board thickness (general section; stackup sum when that is missing).</summary>
    public double Thickness { get; init; } = 1.6;
    public List<KicadStackupLayer> Stackup { get; init; } = new();
    public Vec2d AuxOrigin { get; init; }
    public Vec2d GridOrigin { get; init; }
    /// <summary>Board-level Edge.Cuts graphics (KiCad coordinates).</summary>
    public List<Curve2d> EdgeCuts { get; init; } = new();
    public List<KicadFootprint> Footprints { get; init; } = new();
    public List<KicadVia> Vias { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    /// <summary>Solder-mask colour of a side from the stackup ("Green", "#RRGGBBAA", ...), or null.</summary>
    public string? MaskColor(KicadSide side) =>
        Stackup.FirstOrDefault(l => l.Name == (side == KicadSide.Top ? "F.Mask" : "B.Mask"))?.Color;

    /// <summary>KiCad's RotatePoint: rotates a Y-down vector by <paramref name="degrees"/> counter-clockwise as seen on screen.</summary>
    public static Vec2d Rotate(Vec2d v, double degrees)
    {
        if (degrees == 0) return v;
        double a = degrees * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        // Exact quarter turns (most footprints) avoid 1e-16 noise.
        if (Math.Abs(degrees % 90) < 1e-12) { c = Math.Round(c); s = Math.Round(s); }
        return new Vec2d(v.X * c + v.Y * s, -v.X * s + v.Y * c);
    }

    public static KicadBoard Read(byte[] bytes) => Read(System.Text.Encoding.UTF8.GetString(bytes));

    public static KicadBoard Read(string text)
    {
        var head = text.TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (head.StartsWith("PCBNEW-BOARD", StringComparison.Ordinal))
            throw new KicadFormatException("This is a legacy KiCad board (KiCad 3 or older, 'PCBNEW-BOARD' format). Open it in KiCad 6 or newer, save it, and insert it again.");
        if (head.StartsWith("(module", StringComparison.Ordinal) || head.StartsWith("(footprint", StringComparison.Ordinal))
            throw new KicadFormatException("This is a KiCad footprint (.kicad_mod), not a board. Insert the .kicad_pcb file.");
        SExpr root;
        try { root = SExpr.Parse(text); }
        catch (SExprFormatException e) { throw new KicadFormatException($"Not a readable KiCad board: {e.Message}"); }
        if (root.Head != "kicad_pcb") throw new KicadFormatException($"Not a KiCad board file (it starts with '({root.Head}' instead of '(kicad_pcb').");
        int version = (int)(root["version"]?.Num(1) ?? 0);
        if (version < MinVersion)
        {
            var host = root["host"];
            var by = host != null ? $"{host.Atom(1)} {host.Atom(2)}".Trim() : version <= 4 ? "KiCad 4" : "KiCad 5";
            throw new KicadFormatException($"This board was saved by {by} (file format version {version}). TarazedCad reads KiCad 6 and newer boards: open it in KiCad 6 or newer, save it, and insert it again.");
        }
        var warnings = new List<string>();
        if (version > KnownVersion) warnings.Add($"File format version {version} is newer than the newest one TarazedCad was checked against ({KnownVersion}); reading it anyway.");

        var setup = root["setup"];
        var stackup = new List<KicadStackupLayer>();
        if (setup?["stackup"] is { } st)
            foreach (var l in st.All("layer"))
                stackup.Add(new KicadStackupLayer
                {
                    Name = l.Atom(1) ?? "", Type = l.Str("type") ?? "", Color = l.Str("color"), Material = l.Str("material"),
                    Thickness = l["thickness"]?.Num(1) ?? 0,
                });
        double thickness = root["general"]?["thickness"]?.Num(1, 0) ?? 0;
        if (thickness <= 0) thickness = stackup.Sum(l => l.Thickness);
        if (thickness <= 0) { thickness = 1.6; warnings.Add("The file gives no board thickness; using 1.6 mm."); }

        var board = new KicadBoard
        {
            Version = version,
            Generator = root.Str("generator") ?? root["host"]?.Atom(1) ?? "",
            GeneratorVersion = root.Str("generator_version") ?? "",
            Title = root["title_block"]?.Str("title") ?? "",
            Thickness = thickness,
            Stackup = stackup,
            AuxOrigin = setup?["aux_axis_origin"] is { } ao ? new Vec2d(ao.Num(1), ao.Num(2)) : Vec2d.Zero,
            GridOrigin = setup?["grid_origin"] is { } go ? new Vec2d(go.Num(1), go.Num(2)) : Vec2d.Zero,
            Warnings = warnings,
        };

        foreach (var item in root.Lists)
        {
            switch (item.Head)
            {
                case "gr_line": case "gr_arc": case "gr_circle": case "gr_rect": case "gr_poly": case "gr_curve":
                    if (item.Str("layer") == "Edge.Cuts") board.EdgeCuts.AddRange(ReadShape(item, warnings));
                    break;
                case "footprint":
                case "module":
                    board.Footprints.Add(ReadFootprint(item, warnings));
                    break;
                case "via":
                    {
                        var at = item["at"];
                        if (at == null) break;
                        var drill = item["drill"]?.Num(1) ?? 0;
                        board.Vias.Add(new KicadVia
                        {
                            At = new Vec2d(at.Num(1), at.Num(2)), Size = item["size"]?.Num(1) ?? 0, Drill = drill,
                            Through = !item.HasAtom("blind") && !item.HasAtom("micro") && item.Str("type") is null or "through",
                        });
                        break;
                    }
            }
        }
        // Duplicate references (several "REF**" logos, copied footprints) get a suffix so every footprint has a unique name.
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var fp in board.Footprints)
        {
            if (string.IsNullOrWhiteSpace(fp.Reference)) fp.Reference = "FP";
            if (seen.TryGetValue(fp.Reference, out var n)) { seen[fp.Reference] = n + 1; fp.Reference = $"{fp.Reference}_{n + 1}"; }
            else seen[fp.Reference] = 1;
        }
        return board;
    }

    private static Vec2d Xy(SExpr? e) => e == null ? Vec2d.Zero : new Vec2d(e.Num(1), e.Num(2));

    /// <summary>Graphic item (gr_* or fp_*) as curves in its container's coordinates.</summary>
    internal static List<Curve2d> ReadShape(SExpr e, List<string> warnings)
    {
        var result = new List<Curve2d>();
        var kind = e.Head[(e.Head.IndexOf('_') + 1)..];
        try
        {
            switch (kind)
            {
                case "line":
                    {
                        var a = Xy(e["start"]); var b = Xy(e["end"]);
                        if (!a.ApproxEquals(b, 1e-9)) result.Add(new LineSeg2d(a, b));
                        break;
                    }
                case "arc":
                    {
                        if (e["mid"] != null)
                        {
                            var arc = ArcSeg2d.FromThreePoints(Xy(e["start"]), Xy(e["mid"]), Xy(e["end"]));
                            if (arc != null) result.Add(arc); else result.Add(new LineSeg2d(Xy(e["start"]), Xy(e["end"])));
                        }
                        else
                        {
                            // KiCad 5 form: start = centre, end = arc start, angle = sweep in degrees (the end is the start
                            // rotated by −angle with KiCad's RotatePoint, i.e. clockwise on screen for positive angles).
                            var c = Xy(e["start"]); var s = Xy(e["end"]); var angle = e["angle"]?.Num(1) ?? 0;
                            if (Math.Abs(angle) < 1e-9) break;
                            if (Math.Abs(angle) >= 360 - 1e-9) { result.Add(new CircleSeg2d(c, Vec2d.Distance(c, s))); break; }
                            var end = c + Rotate(s - c, -angle); var mid = c + Rotate(s - c, -angle / 2);
                            if (ArcSeg2d.FromThreePoints(s, mid, end) is { } arc) result.Add(arc);
                        }
                        break;
                    }
                case "circle":
                    {
                        var c = Xy(e["center"]); var r = Vec2d.Distance(c, Xy(e["end"]));
                        if (r > 1e-9) result.Add(new CircleSeg2d(c, r));
                        break;
                    }
                case "rect":
                    {
                        var a = Xy(e["start"]); var b = Xy(e["end"]);
                        if (Math.Abs(a.X - b.X) < 1e-9 || Math.Abs(a.Y - b.Y) < 1e-9) break;
                        var p = new[] { a, new Vec2d(b.X, a.Y), b, new Vec2d(a.X, b.Y) };
                        for (int i = 0; i < 4; i++) result.Add(new LineSeg2d(p[i], p[(i + 1) % 4]));
                        break;
                    }
                case "poly":
                    {
                        var pts = e["pts"];
                        if (pts == null) break;
                        // Vertices and arcs (KiCad 7+ polygons may contain (arc (start) (mid) (end)) entries); closed.
                        var segs = new List<Curve2d>();
                        Vec2d? first = null, last = null;
                        foreach (var p in pts.Lists)
                        {
                            if (p.Head == "xy")
                            {
                                var v = new Vec2d(p.Num(1), p.Num(2));
                                if (last is { } l && !l.ApproxEquals(v, 1e-9)) segs.Add(new LineSeg2d(l, v));
                                first ??= v; last = v;
                            }
                            else if (p.Head == "arc")
                            {
                                var s = Xy(p["start"]); var m = Xy(p["mid"]); var en = Xy(p["end"]);
                                if (last is { } l && !l.ApproxEquals(s, 1e-9)) segs.Add(new LineSeg2d(l, s));
                                if (ArcSeg2d.FromThreePoints(s, m, en) is { } arc) segs.Add(arc); else segs.Add(new LineSeg2d(s, en));
                                first ??= s; last = en;
                            }
                        }
                        if (first is { } f0 && last is { } l0 && !l0.ApproxEquals(f0, 1e-9)) segs.Add(new LineSeg2d(l0, f0));
                        result.AddRange(segs);
                        break;
                    }
                case "curve":
                    {
                        var pts = e["pts"]?.All("xy").Select(p => new Vec2d(p.Num(1), p.Num(2))).ToList();
                        if (pts is not { Count: 4 }) { warnings.Add($"Skipped a {e.Head} without four points."); break; }
                        // Cubic Bézier = clamped cubic B-spline with knots 0,0,0,0,1,1,1,1 (exact).
                        result.Add(new SplineSeg2d(pts, 3, new List<double> { 0, 0, 0, 0, 1, 1, 1, 1 }));
                        break;
                    }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            warnings.Add($"Skipped a malformed {e.Head}: {ex.Message}");
        }
        return result;
    }

    private static KicadFootprint ReadFootprint(SExpr e, List<string> warnings)
    {
        var at = e["at"];
        var layer = e.Str("layer") ?? "F.Cu";
        string reference = "", value = "";
        foreach (var p in e.All("property"))
        {
            if (p.Atom(1) == "Reference") reference = p.Atom(2) ?? "";
            else if (p.Atom(1) == "Value") value = p.Atom(2) ?? "";
        }
        foreach (var t in e.All("fp_text"))
        {
            if (t.Atom(1) == "reference" && reference.Length == 0) reference = t.Atom(2) ?? "";
            else if (t.Atom(1) == "value" && value.Length == 0) value = t.Atom(2) ?? "";
        }
        var fp = new KicadFootprint
        {
            LibId = e.Atom(1) ?? "",
            Reference = reference,
            Value = value,
            Uuid = e.Str("uuid") ?? e.Str("tstamp") ?? "",
            Description = e.Str("descr") ?? "",
            Position = at != null ? new Vec2d(at.Num(1), at.Num(2)) : Vec2d.Zero,
            Angle = at?.Num(3, 0) ?? 0,
            Side = layer.StartsWith("B.", StringComparison.Ordinal) ? KicadSide.Bottom : KicadSide.Top,
            Attributes = e["attr"]?.Items!.Skip(1).Where(x => !x.IsList).Select(x => x.Value!).ToList() ?? new List<string>(),
        };
        foreach (var item in e.Lists)
        {
            switch (item.Head)
            {
                case "fp_line": case "fp_arc": case "fp_circle": case "fp_rect": case "fp_poly": case "fp_curve":
                    {
                        var l = item.Str("layer");
                        if (l == "Edge.Cuts") fp.EdgeCuts.AddRange(ReadShape(item, warnings));
                        else if (l is "F.CrtYd" or "B.CrtYd") fp.Courtyard.AddRange(ReadShape(item, warnings));
                        else if (l is "F.Fab" or "B.Fab") fp.Fab.AddRange(ReadShape(item, warnings));
                        break;
                    }
                case "pad":
                    fp.Pads.Add(ReadPad(item));
                    break;
                case "model":
                    {
                        var path = item.Atom(1) ?? "";
                        if (path.Length == 0) break;
                        var offset = item["offset"]?["xyz"];
                        var legacyAt = item["at"]?["xyz"]; // KiCad 5: inches
                        var scale = item["scale"]?["xyz"];
                        var rot = item["rotate"]?["xyz"];
                        fp.Models.Add(new KicadModelRef
                        {
                            Path = path,
                            Offset = offset != null ? new Vec3d(offset.Num(1), offset.Num(2), offset.Num(3))
                                : legacyAt != null ? new Vec3d(legacyAt.Num(1), legacyAt.Num(2), legacyAt.Num(3)) * 25.4 : Vec3d.Zero,
                            Scale = scale != null ? new Vec3d(scale.Num(1, 1), scale.Num(2, 1), scale.Num(3, 1)) : new Vec3d(1, 1, 1),
                            Rotation = rot != null ? new Vec3d(rot.Num(1), rot.Num(2), rot.Num(3)) : Vec3d.Zero,
                            Hidden = item.HasAtom("hide") || (item["hide"] is { } h && h.Atom(1) is null or "yes"),
                            Opacity = item["opacity"]?.Num(1, 1) ?? 1,
                        });
                        break;
                    }
            }
        }
        return fp;
    }

    private static KicadPad ReadPad(SExpr p)
    {
        var at = p["at"];
        var size = p["size"];
        var type = p.Atom(2) switch
        {
            "thru_hole" => KicadPadType.ThroughHole,
            "np_thru_hole" => KicadPadType.NpThroughHole,
            "connect" => KicadPadType.Connect,
            _ => KicadPadType.Smd,
        };
        Vec2d drill = Vec2d.Zero, offset = Vec2d.Zero;
        bool oval = false;
        if (p["drill"] is { } d)
        {
            int k = 1;
            if (d.Atom(1) == "oval") { oval = true; k = 2; }
            double dx = d.Num(k, 0);
            double dy = double.TryParse(d.Atom(k + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : dx;
            drill = new Vec2d(dx, oval ? dy : dx);
            if (d["offset"] is { } o) offset = new Vec2d(o.Num(1), o.Num(2));
        }
        return new KicadPad
        {
            Number = p.Atom(1) ?? "",
            Type = type,
            Shape = p.Atom(3) ?? "",
            At = at != null ? new Vec2d(at.Num(1), at.Num(2)) : Vec2d.Zero,
            Angle = at?.Num(3, 0) ?? 0,
            Size = size != null ? new Vec2d(size.Num(1), size.Num(2, size.Num(1))) : Vec2d.Zero,
            Drill = drill,
            OvalDrill = oval,
            DrillOffset = offset,
            Layers = p["layers"]?.Items!.Skip(1).Where(x => !x.IsList).Select(x => x.Value!).ToList() ?? new List<string>(),
        };
    }
}
