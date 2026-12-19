namespace TarazedCad.UI.Toolkit;

/// <summary>
/// Vertical flow layout (Blender's UILayout): rows, column splits, labels, collapsible panels. Editors build
/// their content with it instead of computing rectangles by hand.
/// </summary>
public sealed class Layout
{
    // A Layout is made fresh every frame and only tracks the y of the next row: each Row() call returns the
    // rectangle for one line and moves Y down, so the code that builds a panel reads top to bottom like the panel.
    // After drawing, Y is the content bottom, which callers hand to Ui.EndScroll as the content height.

    /// <summary>
    /// Open/closed state of every collapsible panel and disclosure, by widget id. Static, so it outlives the per-frame
    /// Layout objects (for the session only; it is not saved).
    /// </summary>
    private static readonly Dictionary<uint, bool> PanelState = new();

    /// <param name="ui">Toolkit context.</param>
    /// <param name="area">Horizontal extent of the rows (only X and W are used).</param>
    /// <param name="y0">Screen y of the first row (already offset by any scrolling).</param>
    public Layout(Ui ui, Rect area, float y0)
    {
        Ui = ui; Area = area; Y = y0; RowH = ui.Theme.RowHeight;
    }

    public Ui Ui { get; }
    public Rect Area { get; }
    public float Y { get; set; }
    public float RowH { get; set; }
    public float Spacing { get; set; } = 4;
    public float Indent { get; set; }
    public float Width => Area.W - Indent;
    public float ContentBottom => Y;

    /// <summary>Allocates the next full-width row.</summary>
    public Rect Row(float? height = null)
    {
        var h = height ?? RowH;
        var r = new Rect(Area.X + Indent, Y, Area.W - Indent, h);
        Y += h + Spacing;
        return r;
    }

    /// <summary>Splits a rectangle horizontally by weights with a gap.</summary>
    public static Rect[] Split(Rect r, float gap, params float[] weights)
    {
        var total = weights.Sum();
        var avail = r.W - gap * (weights.Length - 1);
        var res = new Rect[weights.Length];
        float x = r.X;
        for (int i = 0; i < weights.Length; i++)
        {
            var w = avail * weights[i] / total;
            res[i] = new Rect(x, r.Y, w, r.H);
            x += w + gap;
        }
        return res;
    }

    public void Space(float h = 6) => Y += h;

    public void Separator()
    {
        Y += 3;
        Ui.P.FillRect(new Rect(Area.X + Indent, Y, Area.W - Indent, 1), Ui.Theme.Separator);
        Y += 5;
    }

    public void Label(string text, Col? color = null, FontSize size = FontSize.Normal, HAlign align = HAlign.Left) =>
        Ui.Label(Row(Math.Max(RowH, Ui.P.LineHeight(size) + 4)), text, color, align, size);

    public void Heading(string text) => Label(text, Ui.Theme.TextDim, FontSize.Small);

    public void Wrapped(string text, Col? color = null, FontSize size = FontSize.Small)
    {
        var h = Ui.P.TextWrapped(text, new Rect(Area.X + Indent, Y, Area.W - Indent, 1000), color ?? Ui.Theme.TextDim, size, draw: false);
        Ui.P.TextWrapped(text, new Rect(Area.X + Indent, Y, Area.W - Indent, h), color ?? Ui.Theme.TextDim, size);
        Y += h + Spacing;
    }

    /// <summary>Opens the collapsible panel with this id (as <see cref="Panel"/> names it) the next time it is drawn.</summary>
    public void OpenPanel(string id) => PanelState[Ui.Id("panel:" + id)] = true;

    /// <summary>Collapsible panel header (Blender panel). Returns whether its content should be drawn.</summary>
    /// <remarks>
    /// Typical use: <c>if (l.Panel("mass", "Physical Properties")) { ...rows... }</c>. Clicking the header flips the
    /// stored state; <paramref name="defaultOpen"/> only applies until the user first toggles it.
    /// </remarks>
    public bool Panel(string id, string title, bool defaultOpen = true, string? icon = null)
    {
        var uid = Ui.Id("panel:" + id);
        if (!PanelState.TryGetValue(uid, out var open)) open = defaultOpen;
        var r = Row(RowH + 2);
        var (hov, _, clicked) = Ui.Behavior(uid, r);
        if (clicked) open = !open;
        PanelState[uid] = open;
        Ui.P.FillRoundRect(r, Ui.Theme.Rounding, hov ? Ui.Theme.PanelHeader.Darken(0.04f) : Ui.Theme.PanelHeader);
        Icons.Draw(Ui.P, open ? "chevron_down" : "chevron_right", new Rect(r.X + 3, r.CenterY - 7, 14, 14), Ui.Theme.TextDim);
        float x = r.X + 20;
        if (icon != null) { Icons.Draw(Ui.P, icon, new Rect(x, r.CenterY - 8, 16, 16), Ui.Theme.IconColor); x += 20; }
        Ui.P.TextIn(title, new Rect(x, r.Y, r.Right - x, r.H), Ui.Theme.Text);
        return open;
    }

    /// <summary>
    /// A lighter collapsible sub-section inside a panel ("▸ Advanced"): a chevron and a title with a hairline, closed by
    /// default. Returns whether its content should be drawn.
    /// </summary>
    public bool Disclosure(string id, string title, bool defaultOpen = false)
    {
        var uid = Ui.Id("disclose:" + id);
        if (!PanelState.TryGetValue(uid, out var open)) open = defaultOpen;
        Space(2);
        var r = Row(RowH);
        var (hov, _, clicked) = Ui.Behavior(uid, r);
        if (clicked) open = !open;
        PanelState[uid] = open;
        var t = Ui.Theme;
        if (hov) Ui.P.FillRoundRect(r, t.Rounding, t.RowHover);
        Icons.Draw(Ui.P, open ? "chevron_down" : "chevron_right", new Rect(r.X + 2, r.CenterY - 7, 14, 14), t.TextDim);
        float w = Ui.P.MeasureText(title).X;
        Ui.P.TextIn(title, new Rect(r.X + 20, r.Y, w + 4, r.H), hov ? t.Text : t.TextDim);
        Ui.P.FillRect(new Rect(r.X + 28 + w, r.CenterY, Math.Max(0, r.Right - r.X - 32 - w), 1), t.PanelBorder);
        return open;
    }

    /// <summary>Label on the left, widget area on the right (Blender's property split).</summary>
    public (Rect Label, Rect Widget) PropRow(string label, float labelFraction = 0.42f, float? height = null)
    {
        var r = Row(height);
        var lw = r.W * labelFraction;
        var lr = new Rect(r.X, r.Y, lw - 6, r.H);
        Ui.P.TextIn(label, lr, Ui.Theme.TextDim, HAlign.Right);
        return (lr, new Rect(r.X + lw, r.Y, r.W - lw, r.H));
    }
}
