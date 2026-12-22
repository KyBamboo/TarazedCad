namespace TarazedCad.UI.Toolkit;

/// <summary>
/// Procedural vector icons (no image assets — scale-independent like Blender's icon geometry). Each icon is
/// drawn into a 16×16 design box mapped onto the target rectangle. Toolbar icons use a two-tone style:
/// a tinted solid in the Fusion colour family plus a darker outline.
/// </summary>
public static class Icons
{
    public static readonly Col Orange = Col.Hex("#F08A24");
    public static readonly Col Blue = Col.Hex("#2F86D6");
    public static readonly Col Teal = Col.Hex("#2AA198");
    public static readonly Col Green = Col.Hex("#4C9A2A");
    public static readonly Col Purple = Col.Hex("#8A5CD0");
    public static readonly Col Red = Col.Hex("#D04040");
    public static readonly Col Grey = Col.Hex("#7A7A7A");
    public static readonly Col Gold = Col.Hex("#D9A520");
    public static readonly Col Steel = Col.Hex("#5E8CB5");

    /// <summary>
    /// Drawing helper in icon design units: (0, 0) is the top-left and (16, 16) the bottom-right of the largest square
    /// centred in the target rectangle, y downwards. Line widths given to <see cref="L"/> are in design units too; the
    /// default stroke <see cref="W"/> is 1.15 units but never thinner than 1.1 px, so small icons stay legible.
    /// Arc angles are radians from +x, increasing clockwise on screen (because y points down).
    /// </summary>
    private sealed class Pen
    {
        private readonly IPainter _p; private readonly Rect _r; private readonly float _s;
        public readonly Col Ink; public readonly Col Tint; public readonly float W;
        public Pen(IPainter p, Rect r, Col ink, Col tint)
        {
            _p = p; var side = Math.Min(r.W, r.H); _r = new Rect(r.CenterX - side / 2, r.CenterY - side / 2, side, side); _s = side / 16f;
            Ink = ink; Tint = tint; W = Math.Max(1.1f, _s * 1.15f);
        }
        /// <summary>Design point to screen point.</summary>
        public Vec2f P(float x, float y) => new(_r.X + x * _s, _r.Y + y * _s);
        /// <summary>Design length to screen pixels.</summary>
        public float S(float v) => v * _s;
        public void L(float x0, float y0, float x1, float y1, Col? c = null, float w = -1) => _p.Line(P(x0, y0), P(x1, y1), w < 0 ? W : S(w), c ?? Ink);
        /// <summary>Filled polygon from x, y pairs in design units (concave outlines such as arrows fill correctly).</summary>
        public void Poly(Col c, params float[] xy)
        {
            Span<Vec2f> pts = stackalloc Vec2f[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = P(xy[2 * i], xy[2 * i + 1]);
            _p.FillPolygon(pts, c);
        }
        public void Outline(Col c, bool closed, params float[] xy)
        {
            Span<Vec2f> pts = stackalloc Vec2f[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = P(xy[2 * i], xy[2 * i + 1]);
            _p.Polyline(pts, W, c, closed);
        }
        public void Circle(float x, float y, float r, Col? fill = null, Col? stroke = null)
        {
            if (fill is { } f) _p.FillCircle(P(x, y), S(r), f);
            if (stroke is { } s) _p.StrokeCircle(P(x, y), S(r), W, s);
        }
        public void Arc(float x, float y, float r, float a0, float a1, Col? c = null) => _p.Arc(P(x, y), S(r), a0, a1, W, c ?? Ink);
        public void Rect(float x, float y, float w, float h, Col? fill = null, Col? stroke = null, float round = 0)
        {
            var rr = new Rect(P(x, y).X, P(x, y).Y, S(w), S(h));
            if (fill is { } f) _p.FillRoundRect(rr, S(round), f);
            if (stroke is { } s) _p.StrokeRoundRect(rr, S(round), W, s);
        }
        public void Dot(float x, float y, float r = 1.3f, Col? c = null) => _p.FillCircle(P(x, y), S(r), c ?? Ink);
        public void Text(string t, float x, float y, Col c, FontSize size = FontSize.Small)
        {
            var m = _p.MeasureText(t, size);
            var pp = P(x, y);
            _p.Text(t, pp.X - m.X / 2, pp.Y - _p.LineHeight(size) / 2, c, size);
        }
    }

    /// <summary>Draws the named icon. Unknown names draw a neutral placeholder square.</summary>
    public static void Draw(IPainter p, string name, Rect r, Col ink, bool disabled = false)
    {
        if (disabled) ink = ink.WithAlpha(90);
        var pen = new Pen(p, r, ink, ink);
        // T = the tint at full strength, LT = a lighter tint for lit faces; both fade out for a disabled icon.
        // "ink" is the caller's colour (theme icon colour) used for outlines.
        Col T(Col c) => disabled ? c.WithAlpha(70) : c;
        Col LT(Col c) => disabled ? c.Lighten(0.5f).WithAlpha(60) : c.Lighten(0.45f);
        // The names are the icon strings used by operators ([Operator(Icon = ...)]), menus and editors.
        switch (name)
        {
            // ---------------- create ----------------
            // Solids in blue, lighter on top and darker on the sides; orange shows the profile, axis or direction of the
            // command (the Sketch icon itself is orange).
            case "sketch":
                pen.Rect(2, 3, 11, 9, LT(Orange), T(Orange.Darken(0.25f)), 1);
                pen.L(4, 10, 7, 6, T(Orange.Darken(0.3f))); pen.L(7, 6, 11, 9, T(Orange.Darken(0.3f)));
                pen.L(11, 13.5f, 14.5f, 4.5f, ink); pen.Poly(ink, 10.3f, 13.8f, 11.6f, 14.4f, 10.7f, 15.4f);
                break;
            case "extrude":
                pen.Poly(LT(Blue), 3, 11, 9, 13, 13, 10, 7, 8); pen.Poly(T(Blue), 3, 11, 3, 6, 9, 8, 9, 13); pen.Poly(T(Blue.Darken(0.2f)), 9, 13, 9, 8, 13, 5, 13, 10);
                pen.Outline(ink, true, 3, 6, 7, 3, 13, 5, 9, 8);
                pen.L(8, 5, 8, 0.8f, T(Orange)); pen.Poly(T(Orange), 6.4f, 2.6f, 9.6f, 2.6f, 8, 0.4f);
                break;
            case "revolve":
                pen.Arc(8, 9, 6, 3.6f, 8.8f, T(Blue)); pen.Rect(6.5f, 2, 3, 10, LT(Blue), T(Blue.Darken(0.2f)), 0.5f);
                pen.L(8, 0.8f, 8, 15.2f, T(Orange), 0.8f); pen.Poly(T(Blue), 13.8f, 8, 15.4f, 11, 12, 11);
                break;
            case "sweep":
                pen.Arc(3, 14, 10, 4.71f, 6.28f, T(Orange)); pen.Rect(1.5f, 2.5f, 4, 4, LT(Blue), T(Blue.Darken(0.2f)), 0.5f);
                pen.Rect(10.5f, 10.5f, 4, 4, T(Blue), ink, 0.5f);
                break;
            case "loft":
                pen.Outline(T(Blue.Darken(0.2f)), true, 2, 12, 7, 14, 12, 12, 7, 10); pen.Circle(8, 4.5f, 3, LT(Blue), T(Blue.Darken(0.2f)));
                pen.L(2, 12, 5, 4.5f, ink, 0.8f); pen.L(12, 12, 11, 4.5f, ink, 0.8f);
                break;
            case "hole":
                pen.Poly(LT(Blue), 2, 9, 8, 12, 14, 9, 8, 6); pen.Poly(T(Blue), 2, 9, 2, 12, 8, 15, 8, 12); pen.Poly(T(Blue.Darken(0.2f)), 8, 12, 8, 15, 14, 12, 14, 9);
                pen.Circle(8, 9, 2.5f, T(Col.Hex("#203040")), ink); pen.L(8, 1, 8, 6, T(Orange)); pen.Poly(T(Orange), 6.5f, 4.5f, 9.5f, 4.5f, 8, 6.7f);
                break;
            case "box":
                pen.Poly(LT(Blue), 2, 5, 8, 2, 14, 5, 8, 8); pen.Poly(T(Blue), 2, 5, 8, 8, 8, 14.5f, 2, 11.5f); pen.Poly(T(Blue.Darken(0.25f)), 8, 8, 14, 5, 14, 11.5f, 8, 14.5f);
                pen.Outline(ink, true, 2, 5, 8, 2, 14, 5, 14, 11.5f, 8, 14.5f, 2, 11.5f);
                break;
            case "cylinder":
                pen.Rect(3, 4, 10, 9, T(Blue), null); pen.Circle(8, 13, 5, T(Blue.Darken(0.15f))); pen.Circle(8, 4, 5, LT(Blue));
                pen.Rect(3, 4, 10, 9, T(Blue)); pen.Poly(LT(Blue), 3, 4, 13, 4, 13, 4.1f, 3, 4.1f);
                pen.L(3, 4, 3, 13, ink); pen.L(13, 4, 13, 13, ink); pen.Arc(8, 4, 5, 0, 6.29f, ink); pen.Arc(8, 13, 5, 0, 3.14f, ink);
                break;
            case "sphere":
                pen.Circle(8, 8, 6.2f, T(Blue), ink); pen.Circle(6, 6, 2.2f, LT(Blue).Lighten(0.4f)); pen.Arc(8, 8, 6.2f, 0.2f, 2.9f, ink);
                break;
            case "dome":
            case "oval_dome":
                {
                    // Half of a sphere (or a wider, flatter half-ellipsoid) standing on its base, the rim seen slightly from
                    // above as an ellipse.
                    bool oval = name == "oval_dome";
                    float cx = 8, cy = 12, rx = oval ? 7.2f : 6.2f, ry = oval ? 5f : 6.2f, rim = oval ? 2.2f : 1.9f;
                    var top = new float[2 * 17];
                    for (int i = 0; i <= 16; i++) { var a = MathF.PI + MathF.PI * i / 16; top[2 * i] = cx + rx * MathF.Cos(a); top[2 * i + 1] = cy + ry * MathF.Sin(a); }
                    var front = new float[2 * 17];
                    for (int i = 0; i <= 16; i++) { var a = MathF.PI * i / 16; front[2 * i] = cx + rx * MathF.Cos(a); front[2 * i + 1] = cy + rim * MathF.Sin(a); }
                    pen.Poly(T(Blue), top); pen.Poly(T(Blue.Darken(0.15f)), front);
                    pen.Circle(cx - rx * 0.35f, cy - ry * 0.55f, oval ? 1.6f : 1.9f, LT(Blue).Lighten(0.4f));
                    pen.Outline(ink, false, top); pen.Outline(ink, false, front);
                    break;
                }
            case "torus":
                pen.Circle(8, 8, 6.5f, T(Blue), ink); pen.Circle(8, 8, 2.5f, T(Col.White), ink); pen.Arc(8, 8, 4.5f, 3.5f, 5.9f, LT(Blue));
                break;
            case "polyhedron":
                // A twenty-sided die seen on a point: a six-cornered outline, a triangle in the middle, lines to the corners.
                pen.Poly(T(Blue), 8, 1.5f, 13.6f, 4.75f, 13.6f, 11.25f, 8, 14.5f, 2.4f, 11.25f, 2.4f, 4.75f);
                pen.Poly(LT(Blue).Lighten(0.25f), 8, 4.6f, 11.6f, 10.4f, 4.4f, 10.4f);
                pen.Outline(ink, true, 8, 1.5f, 13.6f, 4.75f, 13.6f, 11.25f, 8, 14.5f, 2.4f, 11.25f, 2.4f, 4.75f);
                pen.Outline(ink, true, 8, 4.6f, 11.6f, 10.4f, 4.4f, 10.4f);
                pen.L(8, 1.5f, 8, 4.6f, ink); pen.L(13.6f, 4.75f, 8, 4.6f, ink); pen.L(2.4f, 4.75f, 8, 4.6f, ink);
                pen.L(13.6f, 4.75f, 11.6f, 10.4f, ink); pen.L(13.6f, 11.25f, 11.6f, 10.4f, ink); pen.L(8, 14.5f, 11.6f, 10.4f, ink);
                pen.L(8, 14.5f, 4.4f, 10.4f, ink); pen.L(2.4f, 11.25f, 4.4f, 10.4f, ink); pen.L(2.4f, 4.75f, 4.4f, 10.4f, ink);
                break;
            case "cone":
                pen.Poly(T(Blue), 8, 2, 13.5f, 12.5f, 2.5f, 12.5f); pen.Circle(8, 12.5f, 5.5f, T(Blue.Darken(0.15f)));
                pen.L(8, 2, 13.5f, 12.5f, ink); pen.L(8, 2, 2.5f, 12.5f, ink); pen.Arc(8, 12.5f, 5.5f, 0, 3.14f, ink);
                break;
            case "mirror":
                pen.L(8, 1, 8, 15, T(Orange), 0.9f); pen.Poly(T(Blue), 2, 4, 6, 6, 6, 12, 2, 12); pen.Poly(LT(Blue), 14, 4, 10, 6, 10, 12, 14, 12);
                pen.Outline(ink, true, 2, 4, 6, 6, 6, 12, 2, 12); pen.Outline(ink, true, 14, 4, 10, 6, 10, 12, 14, 12);
                break;
            case "pattern_rect":
                for (int i = 0; i < 3; i++) for (int j = 0; j < 2; j++) pen.Rect(1.5f + i * 4.8f, 4 + j * 5, 3.6f, 3.6f, i + j == 0 ? T(Blue) : LT(Blue), ink, 0.5f);
                break;
            case "pattern_circ":
                for (int i = 0; i < 6; i++) { var a = i * MathF.PI / 3; pen.Circle(8 + 5.2f * MathF.Cos(a), 8 + 5.2f * MathF.Sin(a), 1.8f, i == 0 ? T(Blue) : LT(Blue), ink); }
                pen.Dot(8, 8, 1, T(Orange));
                break;

            // ---------------- modify ----------------
            // Mostly green solids; orange picks out the edge, face or plane the command works on.
            case "presspull":
                pen.Poly(LT(Green), 2, 9, 8, 12, 14, 9, 8, 6); pen.Poly(T(Green), 2, 9, 2, 13, 8, 16, 8, 12); pen.Poly(T(Green.Darken(0.2f)), 8, 12, 8, 16, 14, 13, 14, 9);
                pen.L(8, 9, 8, 1.5f, ink); pen.Poly(ink, 6.3f, 3.6f, 9.7f, 3.6f, 8, 1);
                break;
            case "offset_face":
                pen.Poly(T(Green), 2, 9, 11, 9, 11, 15, 2, 15); pen.Poly(T(Green.Darken(0.2f)), 11, 9, 14, 6.5f, 14, 12.5f, 11, 15);
                pen.Poly(LT(Green), 2, 9, 5, 6.5f, 14, 6.5f, 11, 9);
                pen.Outline(T(Orange), true, 2, 5, 5, 2.5f, 14, 2.5f, 11, 5);
                pen.L(8, 7.8f, 8, 4.3f, ink, 0.8f); pen.Poly(ink, 6.8f, 5.4f, 9.2f, 5.4f, 8, 3.6f);
                break;
            case "fillet":
                pen.Poly(LT(Green), 2, 14, 2, 2, 7, 2, 7, 4, 14, 4, 14, 14); pen.Arc(7, 9, 5, 3.14f, 4.71f, T(Orange));
                pen.Outline(ink, false, 2, 14, 2, 9); pen.Outline(ink, false, 7, 4, 14, 4, 14, 14, 2, 14);
                break;
            case "chamfer":
                pen.Poly(LT(Green), 2, 14, 2, 7, 7, 2, 14, 2, 14, 14); pen.L(2, 7, 7, 2, T(Orange)); pen.Outline(ink, false, 7, 2, 14, 2, 14, 14, 2, 14, 2, 7);
                break;
            case "shell":
                pen.Poly(T(Green), 2, 4, 14, 4, 14, 14, 2, 14); pen.Poly(Col.Hex("#FFFFFF"), 4, 4, 12, 4, 12, 12, 4, 12); pen.Outline(ink, false, 4, 4, 4, 12, 12, 12, 12, 4);
                pen.Outline(ink, false, 2, 4, 2, 14, 14, 14, 14, 4);
                break;
            case "sheet_rule":
                // A sheet seen on edge, and what the rule fixes: its thickness (the two ticks) and its bend radius (the arc).
                pen.Rect(1.5f, 9.5f, 9.5f, 3, LT(Green), ink, 0);
                pen.L(13.5f, 9.5f, 13.5f, 12.5f, T(Orange), 1); pen.L(12.2f, 9.5f, 14.8f, 9.5f, T(Orange), 1); pen.L(12.2f, 12.5f, 14.8f, 12.5f, T(Orange), 1);
                pen.Arc(5.5f, 7.5f, 4, 3.14f, 4.71f, T(Blue)); pen.Dot(5.5f, 7.5f, 0.9f, T(Blue));
                break;
            case "sheet_flange":
                // A flat plate seen from above at an angle, with its thin edge: the first piece of a sheet metal part.
                pen.Poly(LT(Green), 1.5f, 9, 6, 4, 14.5f, 4, 10, 9); pen.Poly(T(Green), 1.5f, 9, 10, 9, 10, 11, 1.5f, 11); pen.Poly(T(Green), 10, 9, 14.5f, 4, 14.5f, 6, 10, 11);
                pen.Outline(ink, true, 1.5f, 9, 6, 4, 14.5f, 4, 10, 9); pen.Outline(ink, false, 1.5f, 9, 1.5f, 11, 10, 11, 14.5f, 6, 14.5f, 4); pen.L(10, 9, 10, 11, ink);
                break;
            case "sheet_edge_flange":
                // A plate seen on edge (green) with a wall bent up at its end (orange): the bend and the wall are what is added.
                pen.Poly(LT(Green), 1.5f, 11, 9, 11, 9, 13.5f, 1.5f, 13.5f);
                pen.Poly(T(Orange), 9, 11, 10.5f, 10.6f, 11.8f, 13, 9, 13.5f); pen.Poly(T(Orange), 10.5f, 10.6f, 11.6f, 9.5f, 13.8f, 11.2f, 11.8f, 13);
                pen.Poly(T(Orange), 11.6f, 9.5f, 12, 8, 14.5f, 8.5f, 13.8f, 11.2f); pen.Poly(T(Orange), 12, 2, 14.5f, 2, 14.5f, 8.5f, 12, 8);
                pen.Outline(ink, true, 1.5f, 11, 9, 11, 10.5f, 10.6f, 11.6f, 9.5f, 12, 8, 12, 2, 14.5f, 2, 14.5f, 8.5f, 13.8f, 11.2f, 11.8f, 13, 9, 13.5f, 1.5f, 13.5f);
                break;
            case "sheet_contour_flange":
                // The side view (the blue line with its corner points) and the sheet it becomes, running back from it.
                pen.Poly(LT(Green), 2, 12, 6, 12, 6, 6, 10, 6, 14, 2.5f, 10, 2.5f, 6, 2.5f, 2, 8.5f); pen.Outline(ink, true, 2, 12, 6, 12, 6, 6, 10, 6, 14, 2.5f, 6, 2.5f, 2, 8.5f);
                pen.L(2, 12.5f, 6.5f, 12.5f, T(Blue), 1.6f); pen.L(6.5f, 12.5f, 6.5f, 6.5f, T(Blue), 1.6f); pen.L(6.5f, 6.5f, 10.5f, 6.5f, T(Blue), 1.6f);
                pen.Dot(2, 12.5f, 1, T(Blue)); pen.Dot(6.5f, 12.5f, 1, T(Blue)); pen.Dot(6.5f, 6.5f, 1, T(Blue)); pen.Dot(10.5f, 6.5f, 1, T(Blue));
                break;
            case "sheet_bend":
                // A plate seen from above with the bend line across it (dashed), and the far side turned up (orange).
                pen.Poly(LT(Green), 1.5f, 13, 8, 13, 8, 6, 1.5f, 6); pen.Poly(T(Orange), 8, 13, 13.5f, 9, 13.5f, 2, 8, 6);
                pen.Outline(ink, true, 1.5f, 13, 8, 13, 13.5f, 9, 13.5f, 2, 8, 6, 1.5f, 6);
                for (float y = 6.6f; y < 12.6f; y += 2.4f) pen.L(8, y, 8, Math.Min(y + 1.4f, 13), ink, 1);
                break;
            case "sheet_hem":
                // A plate seen on edge (green) with its end folded right back over itself (orange).
                pen.Poly(LT(Green), 1.5f, 9.5f, 11, 9.5f, 11, 12, 1.5f, 12);
                pen.Poly(T(Orange), 11, 12, 13.6f, 10.8f, 14.4f, 8.6f, 13.2f, 6.4f, 11, 5.8f, 5, 5.8f, 5, 8, 11, 8, 11.8f, 8.6f, 11, 9.5f);
                pen.Outline(ink, true, 1.5f, 9.5f, 11, 9.5f, 11.8f, 8.6f, 11, 8, 5, 8, 5, 5.8f, 11, 5.8f, 13.2f, 6.4f, 14.4f, 8.6f, 13.6f, 10.8f, 11, 12, 1.5f, 12);
                break;
            case "sheet_unfold":
                // A bent part seen on edge (faint) and the same sheet laid flat under it, with the arrow that lays it down.
                pen.L(2, 12.5f, 14, 12.5f, T(Green), 2.4f); pen.L(2, 12.5f, 8, 12.5f, ink, 1);
                pen.L(8, 11, 8, 3, LT(Green), 2.4f);
                pen.Arc(8, 11.5f, 6, 4.9f, 6.1f, T(Orange)); pen.Poly(T(Orange), 14.6f, 9.2f, 12.4f, 9.6f, 14.2f, 11.4f);
                break;
            case "sheet_refold":
                // The flat sheet (faint) and the wall folded back up from it, with the arrow that folds it.
                pen.L(2, 12.5f, 8, 12.5f, T(Green), 2.4f); pen.L(8, 12.5f, 14, 12.5f, LT(Green), 2.4f);
                pen.L(8, 12.5f, 8, 3, T(Green), 2.4f);
                pen.Arc(8, 11.5f, 6, 4.9f, 6.1f, T(Orange)); pen.Poly(T(Orange), 9.2f, 4.4f, 11.4f, 4.4f, 10, 6.4f);
                break;
            case "sheet_flat_pattern":
                // The part laid flat: its outline, a hole, and the bend line across it (dashed).
                pen.Rect(2, 2.5f, 12, 11, LT(Green), ink, 0); pen.Circle(6, 10.3f, 1.6f, Col.Hex("#FFFFFF"), ink);
                for (float x = 2.8f; x < 13; x += 3) pen.L(x, 6.5f, Math.Min(x + 1.8f, 13.6f), 6.5f, T(Orange), 1);
                break;
            case "infill":
                // A wall seen from the front, with three small cells in it that all point the same way.
                pen.Rect(2, 3, 12, 10, LT(Green), ink, 1);
                pen.Poly(Col.Hex("#FFFFFF"), 4, 5, 7, 6.5f, 4, 8); pen.Poly(Col.Hex("#FFFFFF"), 9, 5, 12, 6.5f, 9, 8); pen.Poly(Col.Hex("#FFFFFF"), 6.5f, 8.5f, 9.5f, 10, 6.5f, 11.5f);
                pen.Outline(ink, true, 4, 5, 7, 6.5f, 4, 8); pen.Outline(ink, true, 9, 5, 12, 6.5f, 9, 8); pen.Outline(ink, true, 6.5f, 8.5f, 9.5f, 10, 6.5f, 11.5f);
                break;
            case "draft":
                pen.Poly(LT(Green), 3, 14, 5, 3, 11, 3, 13, 14); pen.Outline(ink, true, 3, 14, 5, 3, 11, 3, 13, 14); pen.L(8, 1, 8, 15, T(Orange), 0.7f);
                break;
            case "combine":
                pen.Rect(2, 5, 8, 8, LT(Green), ink, 1); pen.Circle(10, 7, 4.5f, T(Green), ink);
                break;
            case "split":
                pen.Poly(LT(Green), 2, 4, 7, 4, 7, 13, 2, 13); pen.Poly(T(Green), 9, 4, 14, 4, 14, 13, 9, 13); pen.L(8, 1, 8, 15, T(Orange), 0.8f);
                break;
            case "move":
                pen.L(8, 1.5f, 8, 14.5f); pen.L(1.5f, 8, 14.5f, 8);
                pen.Poly(ink, 8, 0.5f, 6, 3.2f, 10, 3.2f); pen.Poly(ink, 8, 15.5f, 6, 12.8f, 10, 12.8f);
                pen.Poly(ink, 0.5f, 8, 3.2f, 6, 3.2f, 10); pen.Poly(ink, 15.5f, 8, 12.8f, 6, 12.8f, 10);
                break;
            case "scale":
                pen.Rect(2, 7, 7, 7, LT(Green), ink); pen.Rect(2, 2, 12, 12, null, T(Green)); pen.L(8, 8, 13, 3); pen.Poly(ink, 14, 2, 10, 2.8f, 13.2f, 6);
                break;
            case "appearance":
                pen.Circle(8, 8, 6.5f, T(Col.Hex("#E9E2D0")), ink);
                pen.Circle(5.5f, 6, 1.5f, T(Red)); pen.Circle(9.5f, 4.8f, 1.5f, T(Blue)); pen.Circle(11.5f, 8.5f, 1.5f, T(Gold)); pen.Circle(6.5f, 10.5f, 1.8f, T(Col.White), ink);
                break;
            case "delete":
            case "remove":
                pen.Rect(4, 4.5f, 8, 10, LT(Red), ink, 1); pen.L(2.5f, 4, 13.5f, 4); pen.L(6, 2, 10, 2); pen.L(6.5f, 7, 6.5f, 12.5f); pen.L(9.5f, 7, 9.5f, 12.5f);
                break;

            // ---------------- construct / inspect / insert ----------------
            // Construction geometry in orange (as in the viewport), import/export in purple with an arrow in or out.
            case "plane":
                pen.Poly(LT(Orange), 1, 11, 6, 4, 15, 4, 10, 11); pen.Outline(T(Orange.Darken(0.3f)), true, 1, 11, 6, 4, 15, 4, 10, 11);
                break;
            case "axis":
                pen.L(2, 14, 14, 2, T(Orange), 1.4f); pen.Dot(2, 14, 1.6f, ink); pen.Dot(14, 2, 1.6f, ink);
                break;
            case "point":
                pen.L(8, 2, 8, 14, T(Orange), 0.7f); pen.L(2, 8, 14, 8, T(Orange), 0.7f); pen.Dot(8, 8, 2.2f, ink);
                break;
            case "section":
                pen.Rect(2.5f, 3.5f, 11, 9, LT(Blue), ink, 1);
                pen.L(8, 12.5f, 13.5f, 7, ink, 0.6f); pen.L(8, 8.5f, 13, 3.5f, ink, 0.6f); pen.L(10.5f, 12.5f, 13.5f, 9.5f, ink, 0.6f); pen.L(8, 4.5f, 9, 3.5f, ink, 0.6f);
                pen.L(8, 1.5f, 8, 14.5f, ink, 1.4f);
                break;
            case "inspect":
                pen.Rect(1, 9, 14, 5, LT(Gold), ink, 0.5f); for (int i = 0; i < 6; i++) pen.L(2.5f + i * 2.2f, 9, 2.5f + i * 2.2f, i % 2 == 0 ? 11.5f : 10.5f, ink, 0.7f);
                pen.Circle(9.5f, 4.5f, 3.2f, null, ink); pen.L(7, 7, 5.5f, 8.5f);
                break;
            case "decal":
                pen.Poly(LT(Purple), 2, 3, 11, 3, 14, 6, 14, 13, 2, 13); pen.Outline(ink, true, 2, 3, 11, 3, 14, 6, 14, 13, 2, 13);
                pen.Poly(T(Purple), 11, 3, 11, 6, 14, 6);
                pen.L(4.5f, 6.5f, 9.5f, 6.5f, ink, 1.1f); pen.L(7, 6.5f, 7, 11.2f, ink, 1.1f);
                break;
            case "text":
                // A serif "T" in its dashed text frame.
                pen.L(3.5f, 3.5f, 12.5f, 3.5f, T(Blue), 1.8f); pen.L(8, 3.5f, 8, 12.5f, T(Blue), 1.8f);
                pen.L(3.5f, 3.5f, 3.5f, 5.2f, T(Blue), 1.2f); pen.L(12.5f, 3.5f, 12.5f, 5.2f, T(Blue), 1.2f); pen.L(6.3f, 12.5f, 9.7f, 12.5f, T(Blue), 1.2f);
                pen.L(1, 1, 3, 1, ink, 0.8f); pen.L(1, 1, 1, 3, ink, 0.8f); pen.L(15, 15, 13, 15, ink, 0.8f); pen.L(15, 15, 15, 13, ink, 0.8f);
                break;
            case "emboss":
                // A plate with a raised letter standing on it.
                pen.Poly(LT(Grey), 1, 11, 10, 11, 15, 7.5f, 6, 7.5f); pen.Poly(T(Grey), 1, 11, 10, 11, 10, 14, 1, 14); pen.Poly(T(Grey).Darken(0.15f), 10, 11, 15, 7.5f, 15, 10.5f, 10, 14);
                pen.Poly(T(Blue), 5.2f, 9.6f, 7.4f, 2.5f, 9.2f, 2.5f, 11.4f, 9.6f, 9.8f, 9.6f, 9.3f, 8, 7.3f, 8, 6.8f, 9.6f);
                pen.Poly(LT(Grey), 7.7f, 6.6f, 8.9f, 6.6f, 8.3f, 4.6f);
                break;
            case "import":
                pen.Rect(2, 2, 9, 12, LT(Purple), ink, 1); pen.L(15, 8, 8, 8, T(Purple)); pen.Poly(T(Purple), 7, 8, 10, 5.6f, 10, 10.4f);
                break;
            case "export":
                pen.Rect(2, 2, 9, 12, LT(Purple), ink, 1); pen.L(6, 8, 13.5f, 8, T(Purple)); pen.Poly(T(Purple), 15, 8, 12, 5.6f, 12, 10.4f);
                break;
            case "print3d":
                // A printer gantry: frame, print head with its nozzle, and a part growing in layers on the bed.
                pen.L(2, 2.5f, 2, 14.5f, ink, 0.9f); pen.L(14, 2.5f, 14, 14.5f, ink, 0.9f); pen.L(1.5f, 2.5f, 14.5f, 2.5f, ink, 0.9f);
                pen.L(1, 14.5f, 15, 14.5f, ink, 1.1f);
                pen.Rect(5.8f, 3.3f, 4.4f, 3.2f, T(Steel), ink, 0.6f); pen.Poly(T(Grey), 7, 6.5f, 9, 6.5f, 8, 8.4f);
                pen.Rect(4.5f, 10, 7, 4.2f, T(Orange), ink, 0.4f);
                pen.L(4.8f, 11.4f, 11.2f, 11.4f, LT(Orange), 0.6f); pen.L(4.8f, 12.8f, 11.2f, 12.8f, LT(Orange), 0.6f);
                break;
            case "dxf_import":
            case "dxf_export":
                // A drawing sheet with a cut profile (plate with a hole), arrow in or out.
                pen.Rect(1.5f, 2, 10, 12, LT(Grey), ink, 1);
                pen.Outline(T(Blue), true, 3.5f, 5, 8.5f, 5, 8.5f, 11, 3.5f, 11); pen.Circle(6, 8, 1.3f, null, T(Blue));
                if (name == "dxf_import") { pen.L(15.5f, 8, 11.5f, 8, T(Purple)); pen.Poly(T(Purple), 10, 8, 12.6f, 5.8f, 12.6f, 10.2f); }
                else { pen.L(9.5f, 8, 13.5f, 8, T(Purple)); pen.Poly(T(Purple), 15.6f, 8, 13, 5.8f, 13, 10.2f); }
                break;
            // ---------------- drawings ----------------
            // White sheets and blue views; red marks a cutting line, the letter A stands for a view or datum label.
            case "drawing_sheet":
            case "drawing_title":
                // A sheet with a title block in its lower right corner.
                pen.Rect(1.5f, 2.5f, 13, 11, Col.White, ink, 0.5f);
                pen.Rect(8.5f, 10, 6, 3.5f, name == "drawing_title" ? T(Gold) : LT(Grey), ink);
                if (name == "drawing_sheet") { pen.Rect(3.5f, 4.5f, 4, 3.5f, null, T(Blue)); pen.L(9.5f, 6, 13, 6, T(Blue), 0.7f); }
                else { pen.L(3, 5, 12, 5, ink, 0.6f); pen.L(3, 7, 10, 7, ink, 0.6f); }
                break;
            case "drawing_base":
                pen.Rect(1.5f, 2.5f, 13, 11, Col.White, ink, 0.5f);
                pen.Rect(4, 6.5f, 8, 4.5f, LT(Blue), T(Blue.Darken(0.2f))); pen.Circle(8, 8.75f, 1.2f, Col.White, ink);
                break;
            case "drawing_projected":
                pen.Rect(1.5f, 7, 6, 6, LT(Blue), T(Blue.Darken(0.2f))); pen.Rect(9.5f, 7, 4, 6, T(Blue), ink); pen.Rect(1.5f, 1.5f, 6, 4, T(Blue), ink);
                pen.L(7.5f, 10, 9.5f, 10, T(Orange), 0.6f);
                break;
            case "drawing_section":
                pen.Rect(2, 3, 12, 10, LT(Blue), ink, 0.5f);
                for (int i = 0; i < 4; i++) pen.L(2.5f + i * 3, 12.5f, 5.5f + i * 3, 3.5f, T(Blue.Darken(0.3f)), 0.6f);
                pen.L(1, 8, 15, 8, T(Red), 1.2f); pen.Poly(T(Red), 1, 8, 2.8f, 5.5f, 2.8f, 10.5f);
                break;
            case "drawing_offset_section":
                // A part with two holes and a stepped (offset) cutting line through both.
                pen.Rect(1.5f, 3, 13, 10, LT(Blue), ink, 0.5f);
                pen.Circle(5, 10, 1.4f, Col.White, ink); pen.Circle(11, 6, 1.4f, Col.White, ink);
                pen.Outline(T(Red), false, 0.5f, 10, 8, 10, 8, 6, 15.5f, 6);
                break;
            case "drawing_half_section":
                // Half hatched, half plain, a centre line between.
                pen.Rect(2, 3, 12, 10, LT(Blue), ink, 0.5f);
                for (int i = 0; i < 3; i++) pen.L(8.5f + i * 2, 12.5f, 10.5f + i * 2, 3.5f, T(Blue.Darken(0.3f)), 0.6f);
                pen.L(8, 1.5f, 8, 14.5f, T(Red), 0.7f);
                break;
            case "drawing_broken_out":
                // A view with a freehand pocket broken out and hatched.
                pen.Rect(1.5f, 3, 13, 10, LT(Blue), ink, 0.5f);
                pen.Outline(ink, true, 5, 5, 9, 4.5f, 11.5f, 7, 10.5f, 11, 6, 11.5f, 4, 8.5f);
                for (int i = 0; i < 3; i++) pen.L(5.5f + i * 2, 11, 7.5f + i * 2, 5, T(Blue.Darken(0.3f)), 0.6f);
                break;
            case "drawing_fcf":
                // Feature control frame: position symbol | tolerance | datum.
                pen.Rect(0.5f, 5, 15, 6, Col.White, ink);
                pen.L(5, 5, 5, 11, ink, 0.6f); pen.L(11, 5, 11, 11, ink, 0.6f);
                pen.Circle(2.75f, 8, 1.2f, null, T(Blue)); pen.L(0.9f, 8, 4.6f, 8, T(Blue), 0.6f); pen.L(2.75f, 6.2f, 2.75f, 9.8f, T(Blue), 0.6f);
                pen.L(6.2f, 8, 9.8f, 8, ink, 0.8f); pen.Text("A", 13.2f, 8, ink);
                break;
            case "drawing_datum":
                // Datum feature symbol: letter box on a leader to a filled triangle on a surface.
                pen.L(1, 14.5f, 15, 14.5f, ink);
                pen.Poly(ink, 5.5f, 14.5f, 10.5f, 14.5f, 8, 11);
                pen.L(8, 11, 8, 8.5f, ink, 0.6f);
                pen.Rect(4.5f, 1.5f, 7, 7, Col.White, ink);
                pen.Text("A", 8, 5, T(Blue));
                break;
            case "drawing_detail":
                pen.Circle(6, 9, 4, LT(Blue), T(Blue.Darken(0.2f))); pen.Circle(12, 4, 3, Col.White, ink); pen.L(8.8f, 6.2f, 10, 5.5f, ink, 0.6f);
                pen.Text("A", 12, 4, ink);
                break;
            case "drawing_note":
                pen.Rect(5, 1.5f, 10, 7, Col.White, ink, 1); pen.L(6.5f, 3.8f, 13.5f, 3.8f, ink, 0.6f); pen.L(6.5f, 6, 11.5f, 6, ink, 0.6f);
                pen.L(5, 7, 2, 13.5f, ink); pen.Poly(ink, 1.2f, 15, 1.8f, 11.6f, 3.6f, 12.6f);
                break;
            case "drawing_callout":
                pen.Circle(5, 11, 3.2f, LT(Blue), ink); pen.L(7.3f, 8.7f, 10, 5); pen.L(10, 5, 15, 5); pen.Text("Ø", 12.5f, 2.6f, T(Blue), FontSize.Small);
                break;
            case "drawing_pdf":
                pen.Outline(ink, true, 3, 1.5f, 10, 1.5f, 13, 4.5f, 13, 14.5f, 3, 14.5f); pen.Rect(1.5f, 7.5f, 10, 5, T(Red), null, 0.8f);
                pen.Text("PDF", 6.5f, 10, Col.White, FontSize.Small);
                break;
            case "component":
                pen.Poly(LT(Teal), 8, 1.5f, 14, 4.5f, 8, 7.5f, 2, 4.5f); pen.Poly(T(Teal), 2, 4.5f, 8, 7.5f, 8, 14.5f, 2, 11.5f); pen.Poly(T(Teal.Darken(0.2f)), 8, 7.5f, 14, 4.5f, 14, 11.5f, 8, 14.5f);
                break;
            case "body":
                pen.Poly(LT(Grey), 2, 5, 8, 2, 14, 5, 8, 8); pen.Poly(T(Grey), 2, 5, 8, 8, 8, 14.5f, 2, 11.5f); pen.Poly(T(Grey.Darken(0.2f)), 8, 8, 14, 5, 14, 11.5f, 8, 14.5f);
                break;
            case "feature":
                pen.Rect(3, 3, 10, 10, LT(Blue), ink, 2);
                break;

            // ---------------- sketch tools ----------------
            // Blue sketch curves with dots at their defining points.
            case "line": pen.L(2.5f, 13.5f, 13.5f, 2.5f, T(Blue)); pen.Dot(2.5f, 13.5f, 1.5f); pen.Dot(13.5f, 2.5f, 1.5f); break;
            case "rectangle": pen.Rect(2, 4, 12, 8, null, T(Blue)); pen.Dot(2, 4, 1.4f); pen.Dot(14, 12, 1.4f); break;
            case "center_rectangle": pen.Rect(2, 4, 12, 8, null, T(Blue)); pen.Dot(8, 8, 1.4f); pen.Dot(14, 12, 1.4f); break;
            case "circle": pen.Circle(8, 8, 6, null, T(Blue)); pen.Dot(8, 8, 1.3f); break;
            case "arc": pen.Arc(8, 11, 6.5f, 3.4f, 6.0f, T(Blue)); pen.Dot(1.8f, 9.4f, 1.3f); pen.Dot(14.4f, 9.4f, 1.3f); pen.Dot(8, 4.5f, 1.3f); break;
            case "polygon": pen.Outline(T(Blue), true, 8, 2, 13.5f, 5, 13.5f, 11, 8, 14, 2.5f, 11, 2.5f, 5); pen.Dot(8, 8, 1.2f); break;
            case "slot": pen.Arc(5, 8, 4, 1.57f, 4.71f, T(Blue)); pen.Arc(11, 8, 4, -1.57f, 1.57f, T(Blue)); pen.L(5, 4, 11, 4, T(Blue)); pen.L(5, 12, 11, 12, T(Blue)); break;
            case "spline":
                pen.Outline(T(Blue), false, 1.5f, 12, 3, 9, 5, 7, 7, 7.5f, 9, 9.5f, 11, 9.5f, 13, 6, 14.5f, 3);
                pen.Dot(1.5f, 12, 1.2f); pen.Dot(7, 7.5f, 1.2f); pen.Dot(14.5f, 3, 1.2f);
                break;
            case "trim": pen.L(2, 13, 13, 2, T(Blue)); pen.L(2, 4, 14, 12, T(Red), 0.9f); pen.Circle(4, 13, 1.6f, null, ink); pen.Circle(7, 13.5f, 1.6f, null, ink); break;
            case "extend": pen.L(2, 12, 9, 7, T(Blue)); pen.L(9, 7, 13, 4.2f, T(Blue).WithAlpha(110)); pen.L(14, 1, 14, 15, ink); break;
            case "offset": pen.Rect(2, 2, 12, 12, null, T(Blue), 1); pen.Rect(5, 5, 6, 6, null, ink, 1); break;
            case "project": pen.Poly(LT(Grey), 3, 3, 13, 3, 11, 8, 5, 8); pen.L(8, 8, 8, 13, ink); pen.Poly(ink, 6.5f, 11, 9.5f, 11, 8, 13.5f); pen.L(2, 14, 14, 14, T(Purple)); break;
            case "construction": pen.L(2, 14, 4.5f, 11.5f, T(Orange)); pen.L(6, 10, 8.5f, 7.5f, T(Orange)); pen.L(10, 6, 12.5f, 3.5f, T(Orange)); break;
            case "dimension":
                pen.L(2, 4, 2, 13, ink, 0.7f); pen.L(14, 4, 14, 13, ink, 0.7f); pen.L(2.5f, 9, 13.5f, 9);
                pen.Poly(ink, 2, 9, 4.5f, 7.6f, 4.5f, 10.4f); pen.Poly(ink, 14, 9, 11.5f, 7.6f, 11.5f, 10.4f); pen.Text("10", 8, 5, ink);
                break;

            // ---------------- constraints ----------------
            // Blue geometry with the constraint's own mark in green (the colour of constraint glyphs in the sketch).
            case "constraint_coincident": pen.L(3, 13, 8, 8, T(Blue)); pen.L(8, 8, 13, 12, T(Blue)); pen.Circle(8, 8, 2.2f, Col.White, T(Green)); break;
            case "constraint_pointoncurve": pen.Arc(8, 14, 9, 3.6f, 5.8f, T(Blue)); pen.Circle(8, 5, 2, Col.White, T(Green)); break;
            case "constraint_horizontal": pen.L(2, 8, 14, 8, T(Blue)); pen.Text("H", 8, 4, T(Green)); break;
            case "constraint_vertical": pen.L(3, 2, 3, 14, T(Blue)); pen.Text("V", 9.5f, 8, T(Green)); break;
            case "constraint_parallel": pen.L(3, 12, 10, 3, T(Blue)); pen.L(6, 14, 13, 5, T(Blue)); break;
            case "constraint_perpendicular": pen.L(3, 13, 13, 13, T(Blue)); pen.L(8, 13, 8, 3, T(Blue)); pen.Outline(T(Green), false, 8, 10.5f, 10.5f, 10.5f, 10.5f, 13); break;
            case "constraint_tangent": pen.Circle(7, 9, 4.5f, null, T(Blue)); pen.L(1.5f, 4.5f, 14.5f, 4.5f, T(Blue)); break;
            case "constraint_equal": pen.L(3, 6, 13, 6, T(Green), 1.4f); pen.L(3, 10, 13, 10, T(Green), 1.4f); break;
            case "constraint_concentric": pen.Circle(8, 8, 6, null, T(Blue)); pen.Circle(8, 8, 3, null, T(Blue)); pen.Dot(8, 8, 1, T(Green)); break;
            case "constraint_midpoint": pen.L(2, 12, 14, 4, T(Blue)); pen.Poly(T(Green), 8, 5.5f, 10, 9, 6, 9); break;
            case "constraint_collinear": pen.L(1.5f, 13, 6.5f, 9.5f, T(Blue)); pen.L(9.5f, 7.5f, 14.5f, 4, T(Blue)); pen.L(6.5f, 9.5f, 9.5f, 7.5f, T(Green), 0.7f); break;
            case "constraint_symmetric": pen.L(8, 1.5f, 8, 14.5f, T(Orange), 0.7f); pen.Text("[ ]", 8, 8, T(Green)); break;
            case "constraint_fix": pen.Rect(5, 7, 6, 6, T(Red), ink, 1); pen.Arc(8, 7, 2.5f, 3.14f, 6.28f, ink); break;

            // ---------------- general ----------------
            // Mostly single-colour glyphs in the caller's ink: file commands, navigation, playback, chevrons, status.
            case "new": pen.Rect(3, 1.5f, 10, 13, Col.White, ink, 1); pen.L(8, 5, 8, 11, T(Blue)); pen.L(5, 8, 11, 8, T(Blue)); break;
            // A plain cup with a handle and two curls of steam (the Welcome dialog's "Buy me a coffee"; nobody's logo).
            case "coffee":
                pen.Poly(Col.White, 2.5f, 7, 10.5f, 7, 9.7f, 13.5f, 3.3f, 13.5f); pen.Poly(LT(Orange), 2.5f, 7, 10.5f, 7, 10.3f, 8.6f, 2.7f, 8.6f);
                pen.Outline(ink, true, 2.5f, 7, 10.5f, 7, 9.7f, 13.5f, 3.3f, 13.5f);
                pen.Arc(10.6f, 9.8f, 2.2f, -1.45f, 1.45f, ink);
                pen.Outline(T(Orange), false, 5, 5.2f, 5.7f, 4.2f, 5, 3.2f, 5.7f, 2.2f); pen.Outline(T(Orange), false, 8, 5.2f, 8.7f, 4.2f, 8, 3.2f, 8.7f, 2.2f);
                break;
            // Install as an app: an arrow coming down into a tray (the Welcome dialog's and the Help menu's; nobody's logo).
            case "install":
                pen.L(8, 1.8f, 8, 8.6f, T(Blue), 1.6f); pen.Poly(T(Blue), 8, 11, 4.6f, 7.2f, 11.4f, 7.2f);
                pen.Outline(ink, false, 2.5f, 10.2f, 2.5f, 13.6f, 13.5f, 13.6f, 13.5f, 10.2f);
                break;
            // A game pad: a plain outline with a cross and two buttons (the Welcome dialog's "Try our games"; nobody's logo).
            case "gamepad":
                pen.Rect(1.5f, 4.5f, 13, 7.5f, Col.White, ink, 3.4f);
                pen.L(5, 6.5f, 5, 10, T(Blue), 1.4f); pen.L(3.25f, 8.25f, 6.75f, 8.25f, T(Blue), 1.4f);
                pen.Dot(10.1f, 9.3f, 1, T(Orange)); pen.Dot(12.1f, 7.3f, 1, T(Orange));
                break;
            // Source code: two angle brackets and a slash (the Welcome dialog's "GitHub"; nobody's logo).
            case "code": pen.Outline(ink, false, 5, 4.5f, 1.5f, 8, 5, 11.5f); pen.Outline(ink, false, 11, 4.5f, 14.5f, 8, 11, 11.5f); pen.L(9.4f, 3, 6.6f, 13, T(Blue)); break;
            case "open": case "folder": pen.Poly(LT(Gold), 1.5f, 4, 6, 4, 7.5f, 5.5f, 14.5f, 5.5f, 14.5f, 13, 1.5f, 13); pen.Outline(ink, true, 1.5f, 4, 6, 4, 7.5f, 5.5f, 14.5f, 5.5f, 14.5f, 13, 1.5f, 13); break;
            case "save":
                pen.Rect(2, 2, 12, 12, LT(Blue), ink, 1); pen.Rect(4.5f, 2, 7, 4, Col.White, ink); pen.Rect(4, 9, 8, 5, T(Col.White), ink);
                break;
            case "file": pen.Outline(ink, true, 3, 1.5f, 10, 1.5f, 13, 4.5f, 13, 14.5f, 3, 14.5f); pen.L(10, 1.5f, 10, 4.5f); pen.L(10, 4.5f, 13, 4.5f); break;
            case "undo": pen.Arc(8.5f, 9, 4.5f, -1.4f, 2.2f); pen.Poly(ink, 2.5f, 6.5f, 7.5f, 3, 7.5f, 9.5f); break;
            case "redo": pen.Arc(7.5f, 9, 4.5f, 0.94f, 4.5f); pen.Poly(ink, 13.5f, 6.5f, 8.5f, 3, 8.5f, 9.5f); break;
            case "history": pen.Circle(8, 8, 6, null, ink); pen.L(8, 8, 8, 4); pen.L(8, 8, 11, 9.5f); pen.Poly(ink, 0.5f, 5, 3.5f, 5.5f, 2, 8.5f); break;
            case "version": pen.Rect(2, 3, 9, 11, Col.White, ink, 1); pen.Rect(5, 1.5f, 9, 11, LT(Blue), ink, 1); pen.Text("v", 9.5f, 7, ink); break;
            case "repeat": pen.Arc(8, 8, 5, 0.5f, 5.5f); pen.Poly(ink, 13.5f, 7.5f, 11, 3.5f, 15.5f, 3.5f); break;
            case "edit": pen.L(3, 13, 12, 4, ink, 2); pen.Poly(T(Orange), 2, 14, 2.5f, 11.2f, 4.8f, 13.5f); break;
            case "rename": pen.Rect(1.5f, 5, 13, 6, Col.White, ink, 1); pen.L(10, 3, 10, 13); pen.L(8.5f, 3, 11.5f, 3); pen.L(8.5f, 13, 11.5f, 13); break;
            case "suppress": pen.Circle(8, 8, 6, null, T(Red)); pen.L(3.8f, 12.2f, 12.2f, 3.8f, T(Red)); break;
            case "marker": pen.Poly(T(Accent), 4, 2, 12, 2, 12, 6, 8, 9, 4, 6); pen.L(8, 9, 8, 15); break;
            case "reorder": pen.L(5, 2, 5, 14); pen.Poly(ink, 5, 1, 2.5f, 4, 7.5f, 4); pen.L(11, 2, 11, 14); pen.Poly(ink, 11, 15, 8.5f, 12, 13.5f, 12); break;
            case "param": pen.Text("fx", 8, 8, T(Blue), FontSize.Normal); break;
            case "eye":
                pen.Outline(ink, true, 1, 8, 4, 4.5f, 8, 3.5f, 12, 4.5f, 15, 8, 12, 11.5f, 8, 12.5f, 4, 11.5f); pen.Circle(8, 8, 2.4f, ink);
                break;
            case "eye_off":
                pen.Outline(ink.WithAlpha(110), true, 1, 8, 4, 4.5f, 8, 3.5f, 12, 4.5f, 15, 8, 12, 11.5f, 8, 12.5f, 4, 11.5f); pen.L(2, 14, 14, 2);
                break;
            case "select": pen.Poly(Col.White, 3, 1, 3, 13, 6, 10, 8.5f, 15, 10.5f, 14, 8, 9, 12, 9); pen.Outline(ink, true, 3, 1, 3, 13, 6, 10, 8.5f, 15, 10.5f, 14, 8, 9, 12, 9); break;
            case "check": pen.Outline(T(Success), false, 2.5f, 8.5f, 6.5f, 12.5f, 13.5f, 3.5f); break;
            case "close": pen.L(3.5f, 3.5f, 12.5f, 12.5f); pen.L(12.5f, 3.5f, 3.5f, 12.5f); break;
            case "render": case "camera":
                pen.Rect(1.5f, 4.5f, 13, 9, LT(Grey), ink, 1.5f); pen.Circle(8, 9, 3, Col.White, ink); pen.Rect(5, 2.5f, 5, 2, ink); pen.Dot(12.5f, 6.5f, 0.8f, T(Red));
                break;
            case "light": pen.Circle(8, 7, 4.5f, T(Gold).Lighten(0.3f), ink); pen.Rect(6, 11.5f, 4, 3, LT(Grey), ink); break;
            case "render_style":
                // A ball in two looks: smooth light on the left, a hard toon shadow band on the right, ink outline.
                pen.Circle(8, 8, 6.2f, T(Blue).Lighten(0.45f));
                pen.Poly(T(Blue), 8, 1.8f, 11.2f, 2.7f, 13.4f, 5.2f, 14.2f, 8f, 13.4f, 10.8f, 11.2f, 13.3f, 8, 14.2f);
                pen.Dot(5.5f, 5.6f, 1.4f, Col.White);
                pen.Circle(8, 8, 6.2f, null, ink);
                break;
            case "gear":
                for (int i = 0; i < 8; i++) { var a = i * MathF.PI / 4; pen.L(8 + 4.5f * MathF.Cos(a), 8 + 4.5f * MathF.Sin(a), 8 + 7 * MathF.Cos(a), 8 + 7 * MathF.Sin(a), ink, 2.2f); }
                pen.Circle(8, 8, 4.8f, LT(Grey), ink); pen.Circle(8, 8, 1.8f, Col.White, ink);
                break;
            case "search": pen.Circle(6.5f, 6.5f, 4.5f, null, ink); pen.L(10, 10, 14.5f, 14.5f, ink, 1.8f); break;
            case "console": pen.Rect(1.5f, 2.5f, 13, 11, Col.Hex("#262626"), ink, 1); pen.Outline(Col.Hex("#7CD07C"), false, 4, 6, 6.5f, 8, 4, 10); pen.L(8, 10.5f, 12, 10.5f, Col.Hex("#7CD07C")); break;
            case "info": pen.Circle(8, 8, 6.5f, T(Blue), null); pen.Dot(8, 4.8f, 1.1f, Col.White); pen.L(8, 7.3f, 8, 12, Col.White, 1.6f); break;
            // A preview being worked out apart from the window (FeatureDialog): a clock face.
            case "clock": pen.Circle(8, 8, 6.5f, T(Blue), null); pen.L(8, 8, 8, 3.8f, Col.White, 1.6f); pen.L(8, 8, 11, 9.8f, Col.White, 1.6f); break;
            case "warning": pen.Poly(T(Gold), 8, 1.5f, 15, 14, 1, 14); pen.L(8, 5.5f, 8, 10, Col.Black, 1.4f); pen.Dot(8, 12, 0.9f, Col.Black); break;
            case "error": pen.Circle(8, 8, 6.5f, T(Red)); pen.L(5.5f, 5.5f, 10.5f, 10.5f, Col.White, 1.6f); pen.L(10.5f, 5.5f, 5.5f, 10.5f, Col.White, 1.6f); break;
            case "timeline": pen.L(1, 8, 15, 8); for (int i = 0; i < 4; i++) pen.Rect(1.5f + i * 3.6f, 5.5f, 2.6f, 5, LT(Blue), ink, 0.5f); break;
            case "home": pen.Poly(LT(Blue), 2, 8, 8, 2.5f, 14, 8, 12.5f, 8, 12.5f, 14, 3.5f, 14, 3.5f, 8); pen.Outline(ink, true, 2, 8, 8, 2.5f, 14, 8, 12.5f, 8, 12.5f, 14, 3.5f, 14, 3.5f, 8); break;
            case "fit": pen.Outline(ink, false, 1.5f, 5, 1.5f, 1.5f, 5, 1.5f); pen.Outline(ink, false, 11, 1.5f, 14.5f, 1.5f, 14.5f, 5); pen.Outline(ink, false, 14.5f, 11, 14.5f, 14.5f, 11, 14.5f); pen.Outline(ink, false, 5, 14.5f, 1.5f, 14.5f, 1.5f, 11); pen.Rect(5, 5, 6, 6, LT(Blue), ink); break;
            case "orbit": pen.Arc(8, 8, 6, 0.6f, 5.8f); pen.Poly(ink, 14.5f, 9, 12, 6, 15.5f, 5.5f); pen.Dot(8, 8, 1.6f); break;
            case "pan": pen.Poly(LT(Col.Hex("#E8C9A0")), 4, 14, 3, 7, 5, 6, 6, 9, 6, 3, 8, 2.5f, 8.5f, 8, 9, 2, 11, 2.5f, 11, 8, 12, 4, 13.5f, 4.5f, 13, 11, 11, 14.5f); pen.Outline(ink, true, 4, 14, 3, 7, 5, 6, 6, 9, 6, 3, 8, 2.5f, 8.5f, 8, 9, 2, 11, 2.5f, 11, 8, 12, 4, 13.5f, 4.5f, 13, 11, 11, 14.5f); break;
            case "zoom": pen.Circle(6.5f, 6.5f, 4.5f, null, ink); pen.L(10, 10, 14.5f, 14.5f, ink, 1.8f); pen.L(4.5f, 6.5f, 8.5f, 6.5f); pen.L(6.5f, 4.5f, 6.5f, 8.5f); break;
            case "display": pen.Poly(LT(Blue), 2, 5, 8, 2, 14, 5, 8, 8); pen.Poly(T(Blue), 2, 5, 8, 8, 8, 14.5f, 2, 11.5f); pen.Outline(ink, true, 8, 8, 14, 5, 14, 11.5f, 8, 14.5f); break;
            case "grid": for (int i = 0; i < 4; i++) { pen.L(2 + i * 4, 2, 2 + i * 4, 14, ink, 0.6f); pen.L(2, 2 + i * 4, 14, 2 + i * 4, ink, 0.6f); } break;
            case "play": pen.Poly(ink, 4, 2.5f, 13, 8, 4, 13.5f); break;
            case "pause": pen.Rect(3.5f, 2.5f, 3, 11, ink, ink, 0.5f); pen.Rect(9.5f, 2.5f, 3, 11, ink, ink, 0.5f); break;
            case "prev": pen.Poly(ink, 12, 2.5f, 3, 8, 12, 13.5f); break;
            case "next": pen.Poly(ink, 4, 2.5f, 13, 8, 4, 13.5f); break;
            case "first": pen.Poly(ink, 13, 2.5f, 5, 8, 13, 13.5f); pen.L(3.5f, 2.5f, 3.5f, 13.5f, ink, 1.6f); break;
            case "last": pen.Poly(ink, 3, 2.5f, 11, 8, 3, 13.5f); pen.L(12.5f, 2.5f, 12.5f, 13.5f, ink, 1.6f); break;
            case "plus": pen.L(8, 3, 8, 13, ink, 1.6f); pen.L(3, 8, 13, 8, ink, 1.6f); break;
            case "minus": pen.L(3, 8, 13, 8, ink, 1.6f); break;
            case "chevron_down": pen.Outline(ink, false, 4, 6, 8, 10, 12, 6); break;
            case "chevron_right": pen.Outline(ink, false, 6, 4, 10, 8, 6, 12); break;
            case "chevron_left": pen.Outline(ink, false, 10, 4, 6, 8, 10, 12); break;
            case "menu": pen.L(2.5f, 4, 13.5f, 4); pen.L(2.5f, 8, 13.5f, 8); pen.L(2.5f, 12, 13.5f, 12); break;
            case "dot": pen.Dot(8, 8, 2.5f); break;
            case "lock": pen.Rect(3.5f, 7, 9, 7.5f, LT(Gold), ink, 1); pen.Arc(8, 7, 3, 3.14f, 6.28f); break;
            case "units": pen.Text("mm", 8, 8, ink); break;

            // ---------------- assemble ----------------
            // Components in teal, joints as an orange circle where two parts meet, motion and explode as orange arrows.
            case "component_new":
                pen.Poly(LT(Teal), 6, 2.5f, 11, 5, 6, 7.5f, 1, 5); pen.Poly(T(Teal), 1, 5, 6, 7.5f, 6, 13.5f, 1, 11); pen.Poly(T(Teal.Darken(0.2f)), 6, 7.5f, 11, 5, 11, 11, 6, 13.5f);
                pen.Circle(12, 12, 3.6f, Col.White, T(Green)); pen.L(12, 10, 12, 14, T(Green), 1.2f); pen.L(10, 12, 14, 12, T(Green), 1.2f);
                break;
            case "joint":
                pen.Rect(1.5f, 8, 7, 6, LT(Teal), ink, 0.8f); pen.Rect(7.5f, 2, 7, 6, T(Teal), ink, 0.8f);
                pen.Circle(8, 8, 3, Col.White, T(Orange)); pen.Dot(8, 8, 1.2f, T(Orange));
                break;
            case "joint_asbuilt":
                pen.Rect(1.5f, 8, 7, 6, LT(Teal), ink, 0.8f); pen.Rect(7.5f, 2, 7, 6, T(Teal), ink, 0.8f);
                pen.Circle(8, 8, 3, Col.White, T(Orange)); pen.L(6.6f, 8.1f, 7.7f, 9.3f, T(Green), 1.1f); pen.L(7.7f, 9.3f, 9.6f, 6.8f, T(Green), 1.1f);
                break;
            case "joint_drive":
                pen.Arc(8, 8, 5.5f, 0.6f, 5.4f, T(Orange)); pen.Poly(T(Orange), 12.7f, 3.4f, 14.6f, 7.4f, 10.4f, 6.6f);
                pen.Circle(8, 8, 2.2f, LT(Teal), ink);
                break;
            case "motion":
                pen.Arc(8, 8, 6, 3.6f, 8.6f, T(Orange)); pen.Poly(T(Orange), 2.2f, 4.6f, 1.2f, 9, 5, 7.4f);
                pen.Poly(ink, 6.5f, 5, 11.5f, 8, 6.5f, 11);
                break;
            case "ground":
                pen.Rect(4, 2, 8, 7, LT(Teal), ink, 0.8f); pen.L(8, 9, 8, 12, ink);
                pen.L(2, 12.5f, 14, 12.5f, ink, 1.4f);
                for (int i = 0; i < 4; i++) pen.L(3 + i * 3, 15, 5 + i * 3, 12.5f, ink, 0.8f);
                break;
            case "explode":
                pen.Rect(2.5f, 11.5f, 9, 3, T(Blue), ink, 0.6f); pen.Rect(3.5f, 7, 7, 2.2f, LT(Blue), ink, 0.6f); pen.Rect(4.5f, 2.5f, 5, 2.2f, LT(Blue), ink, 0.6f);
                pen.L(13.5f, 12, 13.5f, 3.5f, T(Orange)); pen.Poly(T(Orange), 11.8f, 4.8f, 15.2f, 4.8f, 13.5f, 1.5f);
                break;
            case "auto_explode":
                pen.Rect(2.5f, 11.5f, 9, 3, T(Blue), ink, 0.6f); pen.Rect(3.5f, 7, 7, 2.2f, LT(Blue), ink, 0.6f); pen.Rect(4.5f, 2.5f, 5, 2.2f, LT(Blue), ink, 0.6f);
                pen.Text("A", 13, 6, T(Orange));
                break;
            case "explode_reset":
                pen.Rect(3, 9.5f, 10, 4.5f, T(Blue), ink, 0.6f); pen.Rect(4, 6.8f, 8, 2.7f, LT(Blue), ink, 0.6f);
                pen.Arc(8, 6, 4, 3.4f, 6.0f, T(Orange)); pen.Poly(T(Orange), 2.2f, 4.2f, 5.2f, 3.4f, 3.6f, 6.6f);
                break;
            case "trail":
                for (int i = 0; i < 4; i++) pen.L(2.5f + i * 3, 13.5f - i * 3, 4 + i * 3, 12 - i * 3, ink, 1.1f);
                pen.Dot(2.5f, 13.5f, 1.4f, T(Orange)); pen.Rect(10.5f, 1.5f, 4, 4, LT(Blue), ink, 0.5f);
                break;
            // ---------------- threads / hardware / cutouts ----------------
            // Threads and fasteners drawn with slanted thread lines; also the PCB, refresh, cutout and configuration icons.
            case "thread":
                pen.Rect(5, 1.5f, 6, 13, LT(Blue), T(Blue.Darken(0.2f)), 0.5f);
                for (float y = 3; y < 14; y += 2.2f) pen.L(4, y + 1.1f, 12, y, ink, 0.9f);
                pen.L(8, 0.5f, 8, 15.5f, T(Orange), 0.6f);
                break;
            case "hardware":
                pen.Poly(LT(Grey), 2, 3.5f, 5, 1.5f, 11, 1.5f, 14, 3.5f, 11, 5.5f, 5, 5.5f);
                pen.Outline(ink, true, 2, 3.5f, 5, 1.5f, 11, 1.5f, 14, 3.5f, 11, 5.5f, 5, 5.5f);
                pen.Rect(6, 5.5f, 4, 9.5f, T(Grey), ink, 0.3f);
                for (float y = 7; y < 14.5f; y += 1.8f) pen.L(6, y + 0.9f, 10, y, ink, 0.7f);
                break;
            case "pcb":
                // A green board with a chip, pads along its edge and a mounting hole.
                pen.Rect(1, 3, 14, 10, LT(Green), T(Green.Darken(0.35f)), 1);
                pen.Rect(5.5f, 5.5f, 5, 5, T(Col.Hex("#2A2A2E")));
                for (int i = 0; i < 3; i++) { pen.L(6.5f + i * 1.5f, 4.2f, 6.5f + i * 1.5f, 5.5f, T(Gold), 0.8f); pen.L(6.5f + i * 1.5f, 10.5f, 6.5f + i * 1.5f, 11.8f, T(Gold), 0.8f); }
                pen.Circle(3, 5, 0.9f, Col.White, T(Gold)); pen.Circle(13, 11, 0.9f, Col.White, T(Gold));
                break;
            case "refresh":
                pen.Arc(8, 8, 5, 0.6f, 3.6f, T(Blue)); pen.Poly(T(Blue), 2.2f, 4.6f, 3.6f, 9.4f, 7, 6.6f);
                pen.Arc(8, 8, 5, 3.74f, 6.74f, T(Blue)); pen.Poly(T(Blue), 13.8f, 11.4f, 12.4f, 6.6f, 9, 9.4f);
                break;
            // Linked models: a chain of two links (blue, teal); broken apart for Break Link; a blue up-arrow for "a newer
            // version of the source" (the mark on a link's timeline entry and Browser row).
            case "link":
                pen.Rect(1.5f, 5, 8.5f, 6, null, T(Blue), 3); pen.Rect(6, 5, 8.5f, 6, null, T(Teal), 3);
                break;
            case "unlink":
                pen.Rect(0.8f, 5, 6.2f, 6, null, T(Blue), 3); pen.Rect(9, 5, 6.2f, 6, null, T(Teal), 3);
                pen.L(8, 2, 8, 4, T(Red), 1.2f); pen.L(8, 12, 8, 14, T(Red), 1.2f);
                break;
            case "link_update":
                pen.Circle(8, 8, 7, T(Blue));
                pen.Poly(Col.White, 8, 2.8f, 12.2f, 7.4f, 9.4f, 7.4f, 9.4f, 12.6f, 6.6f, 12.6f, 6.6f, 7.4f, 3.8f, 7.4f);
                break;
            case "cutout":
                pen.Rect(1.5f, 2, 13, 12, LT(Blue), T(Blue.Darken(0.2f)), 1);
                pen.Poly(T(Col.Hex("#203040")), 4, 5.5f, 12, 5.5f, 11, 10.5f, 5, 10.5f);
                pen.Circle(2.9f, 8, 0.9f, T(Col.Hex("#203040"))); pen.Circle(13.1f, 8, 0.9f, T(Col.Hex("#203040")));
                break;
            case "config":
                // Configuration table: header band, the active row highlighted, a variant diamond.
                pen.Rect(1.5f, 2.5f, 13, 11, LT(Grey).Lighten(0.4f), ink, 1);
                pen.Rect(1.5f, 2.5f, 13, 3, T(Blue), null, 1);
                pen.Rect(2, 8.2f, 12, 2.4f, LT(Orange), null);
                pen.L(6, 5.5f, 6, 13.5f, ink, 0.6f); pen.L(1.5f, 8, 14.5f, 8, ink, 0.6f); pen.L(1.5f, 10.8f, 14.5f, 10.8f, ink, 0.6f);
                pen.Poly(T(Orange.Darken(0.15f)), 3.8f, 8.3f, 5.1f, 9.4f, 3.8f, 10.5f, 2.5f, 9.4f);
                break;
            // ---------------- flow (FlowLab add-on) ----------------
            case "flow_tunnel":
                // A body in a stream: three lines of flow bending round a rounded shape.
                pen.Rect(6, 6, 6, 4.5f, LT(Blue), T(Blue.Darken(0.2f)), 2.2f);
                pen.Outline(T(Teal), false, 0.8f, 3, 5, 3, 8, 4.2f, 15.2f, 4.2f);
                pen.L(0.8f, 8.25f, 5, 8.25f, T(Teal)); pen.L(13, 8.25f, 15.2f, 8.25f, T(Teal));
                pen.Outline(T(Teal), false, 0.8f, 13.5f, 5, 13.5f, 8, 12.3f, 15.2f, 12.3f);
                break;
            case "flow_pipe":
                // A bent pipe with the flow going through it.
                pen.Outline(T(Steel.Darken(0.1f)), false, 1, 5, 7, 5, 11, 9, 11, 15);
                pen.Outline(T(Steel.Darken(0.1f)), false, 1, 10, 5, 10, 6, 11, 6, 15);
                pen.Outline(T(Teal), false, 1.5f, 7.5f, 6, 7.5f, 8.5f, 10, 8.5f, 13);
                pen.Poly(T(Teal), 8.5f, 12, 10.5f, 12, 9.5f, 14.5f);
                break;
            case "flow_run":
                pen.Poly(T(Green), 4, 2.5f, 13.5f, 8, 4, 13.5f);
                break;
            case "flow_stop":
                pen.Rect(3.5f, 3.5f, 9, 9, T(Red), null, 1);
                break;
            case "flow_section":
                // A plane coloured from blue to red through a body.
                pen.Poly(T(Col.Hex("#3B4CC0")), 2, 11, 6, 13, 6, 6, 2, 4);
                pen.Poly(T(Col.Hex("#4CC08A")), 6, 13, 10, 15, 10, 8, 6, 6);
                pen.Poly(T(Col.Hex("#D04040")), 10, 15, 14, 13, 14, 6, 10, 8);
                pen.Outline(ink, true, 2, 11, 10, 15, 14, 13, 14, 6, 10, 8, 2, 4);
                break;
            case "flow_streamlines":
                pen.Outline(T(Teal), false, 1, 4, 5, 4, 8, 6, 15, 6);
                pen.Outline(T(Col.Hex("#E0A030")), false, 1, 8, 5, 8, 9, 9.5f, 15, 9.5f);
                pen.Outline(T(Red), false, 1, 12, 5, 12, 9, 13, 15, 13);
                break;
            case "flow_surface":
                pen.Circle(8, 8, 6, LT(Col.Hex("#E0A030")), ink);
                pen.Arc(8, 8, 6, 2.4f, 3.9f, T(Red)); pen.Arc(8, 8, 4.5f, 2.6f, 3.7f, T(Red));
                pen.L(0.5f, 8, 2, 8, T(Teal));
                break;
            case "flow_colour":
                pen.Rect(2, 3, 3, 10, T(Col.Hex("#3B4CC0")), null); pen.Rect(5, 3, 3, 10, T(Col.Hex("#4CC08A")), null);
                pen.Rect(8, 3, 3, 10, T(Col.Hex("#E0C030")), null); pen.Rect(11, 3, 3, 10, T(Red), null);
                pen.Rect(2, 3, 12, 10, null, ink);
                break;
            case "flow_results":
                pen.Rect(2, 2, 12, 12, LT(Grey), ink, 1);
                pen.L(4, 5, 12, 5, ink); pen.L(4, 8, 10, 8, ink); pen.L(4, 11, 11, 11, ink);
                break;
            case "flow_stale":
                // Out of date: a small clock-like ring with a return arrow (run again).
                pen.Circle(8, 8, 7, T(Orange));
                pen.Arc(8, 8, 4, 0.6f, 5.4f, Col.White);
                pen.Poly(Col.White, 11.8f, 6.6f, 12.6f, 9.8f, 9.8f, 8.8f);
                break;
            default:
                pen.Rect(3, 3, 10, 10, null, ink.WithAlpha(120), 2);
                break;
        }
    }

    // Fixed colours of the "marker" and "check" icons (independent of the theme).
    private static Col Accent => Col.Hex("#0696D7");
    private static Col Success => Col.Hex("#3E9E44");
}
