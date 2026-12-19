using System.Text.Json.Serialization;
using TarazedCad.Text;

namespace TarazedCad.Sketching;

/// <summary>Horizontal placement of each text line inside the text frame (by the ink extents of the line).</summary>
public enum SkTextHAlign { Left, Center, Right }

/// <summary>
/// Vertical placement of the text block inside the frame, by font metrics so labels share baselines: Bottom puts the
/// last baseline on the frame's bottom edge, Top the first line's cap line on the top edge, Middle centres the block
/// between the first cap line and the last baseline. Descenders hang below the block.
/// </summary>
public enum SkTextVAlign { Bottom, Middle, Top }

/// <summary>
/// Sketch text (Fusion's Text): a parametric entity laid out inside a frame. The frame is a construction rectangle of
/// ordinary sketch points and lines (<see cref="PointIds"/> = bottom-left, bottom-right, top-right, top-left;
/// <see cref="CurveIds"/> = bottom, right, top, left edges, held rectangular by perpendicular/parallel constraints), so it
/// can be dragged, dimensioned and constrained like any geometry; the bottom edge gives the text direction (rotation).
/// The glyph geometry is generated from the properties (never stored): closed outline contours that take part in profile
/// detection for TrueType fonts, or open pen strokes for the single-line <see cref="FontCatalog.HersheySimplex"/> font.
/// </summary>
public sealed class SkText
{
    public int Id { get; set; }
    /// <summary>The text; '\n' separates lines.</summary>
    public string Text { get; set; } = "Text";
    /// <summary>Font family ("Arial", "DejaVu Sans", ...) or <see cref="FontCatalog.HersheySimplex"/> for single-stroke engraving.</summary>
    public string Font { get; set; } = FontCatalog.DefaultFamily;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    /// <summary>Cap height in mm (height of 'H'); the last evaluated value of <see cref="HeightExpression"/>.</summary>
    public double Height { get; set; } = 5;
    /// <summary>Parametric height ("5 mm", "label_h * 0.8"); null means the fixed <see cref="Height"/>.</summary>
    public string? HeightExpression { get; set; }
    /// <summary>Extra space added between characters, in percent of <see cref="Height"/> (negative tightens).</summary>
    public double LetterSpacing { get; set; }
    /// <summary>Distance between baselines in percent of the font's natural line pitch.</summary>
    public double LineSpacing { get; set; } = 100;
    public SkTextHAlign HAlign { get; set; }
    public SkTextVAlign VAlign { get; set; }
    /// <summary>Frame corners: bottom-left, bottom-right, top-right, top-left.</summary>
    public List<int> PointIds { get; set; } = new();
    /// <summary>Frame edges: bottom, right, top, left (construction lines).</summary>
    public List<int> CurveIds { get; set; } = new();
    /// <summary>Resize the frame to the text block whenever the text changes (keeping the alignment corner in place).</summary>
    public bool FitFrame { get; set; } = true;
    /// <summary>Construction (reference) text: drawn but ignored by profile detection.</summary>
    public bool Construction { get; set; }

    /// <summary>True for the single-stroke engraving font (open strokes, no profiles).</summary>
    [JsonIgnore] public bool IsStrokeFont => FontCatalog.IsHershey(Font);

    public SkText Clone() => new()
    {
        Id = Id, Text = Text, Font = Font, Bold = Bold, Italic = Italic, Height = Height, HeightExpression = HeightExpression,
        LetterSpacing = LetterSpacing, LineSpacing = LineSpacing, HAlign = HAlign, VAlign = VAlign,
        PointIds = new List<int>(PointIds), CurveIds = new List<int>(CurveIds), FitFrame = FitFrame, Construction = Construction,
    };

    public override string ToString() => $"Text#{Id}\"{(Text.Length > 24 ? Text[..24] + "…" : Text)}\" {Font} {Height:G4} mm";
}
