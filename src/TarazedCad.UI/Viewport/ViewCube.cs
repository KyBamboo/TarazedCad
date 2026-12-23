using TarazedCad.Mathematics;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Viewport;

/// <summary>What the user did with the ViewCube this frame.</summary>
public readonly record struct ViewCubeAction(Vec3d? EyeDir, Quatd? Rotation, Vec2f? Orbit, bool Home);

/// <summary>
/// Fusion's ViewCube in the viewport corner, drawn as a small shaded cube in perspective with the face names lying on
/// the faces. Faces, edges and corners are clickable (3×3 zones per face, bevelled edges) and turn the view to look
/// from there; dragging the cube orbits freely and dragging the ring around its base spins the view about Z. When the
/// view looks straight at a face, arrows step to the neighbouring faces and roll the view by 90°.
/// </summary>
/// <remarks>
/// The corner can show a small model instead of the cube (<see cref="Shape"/>: a car by default, see
/// <see cref="ViewCubeShapes"/>). The model turns with the view as the cube does. While the pointer is over the
/// corner the labelled cube comes up round it, see-through, and its 26 places are clicked exactly as on the cube
/// alone; it fades away when the pointer leaves (<see cref="BoxOnHover"/>). With that switched off, a click goes by
/// which way the clicked part of the model faces: the nearest of the 26 places. Shape = Box is the cube alone, drawn
/// by the same calls it always was.
/// </remarks>
public sealed class ViewCube
{
    // Each face: outward normal N (world axes, Z up, front = −Y as in Fusion), label, and the in-face directions U
    // (text right) and V (text up). Cube coordinates have half-size 1.
    private static readonly (Vec3d N, string Label, Vec3d U, Vec3d V)[] Faces =
    {
        (new Vec3d(0, -1, 0), "FRONT", new Vec3d(1, 0, 0), new Vec3d(0, 0, 1)),
        (new Vec3d(0, 1, 0), "BACK", new Vec3d(-1, 0, 0), new Vec3d(0, 0, 1)),
        (new Vec3d(1, 0, 0), "RIGHT", new Vec3d(0, 1, 0), new Vec3d(0, 0, 1)),
        (new Vec3d(-1, 0, 0), "LEFT", new Vec3d(0, -1, 0), new Vec3d(0, 0, 1)),
        (new Vec3d(0, 0, 1), "TOP", new Vec3d(1, 0, 0), new Vec3d(0, 1, 0)),
        (new Vec3d(0, 0, -1), "BOTTOM", new Vec3d(1, 0, 0), new Vec3d(0, -1, 0)),
    };

    /// <summary>Eye distance in cube half-sizes: a mild perspective, like Fusion's cube.</summary>
    internal const double EyeDistance = 6.5;
    /// <summary>Cube half-size on screen in pixels.</summary>
    private const float HalfSize = 31;
    /// <summary>
    /// The half-size when the corner shows a shape: a little larger than the box's, because a car or a dog is long and
    /// thin where a box is not, and would look small in the box's place. The box that comes up round a shape is this
    /// size too. (The ring still stays inside the corner: 78 pixels from the view's edge.)
    /// </summary>
    internal const float ShapeHalfSize = 36;
    /// <summary>
    /// The side of a shape's picture in the same pixels: wide enough for a model that fills the cube, whichever way
    /// it is turned (the cube's corner nearest the eye is drawn 1.36 times its distance from the centre, 1.73).
    /// </summary>
    internal const int PictureSize = 176;
    /// <summary>Spin ring under the cube: radius and width in cube half-sizes.</summary>
    private const double RingRadius = 1.75, RingWidth = 0.32;

    /// <summary>What the corner shows. Preferences.ViewCube, handed over by the 3D view before each Draw.</summary>
    public ViewCubeShape Shape { get; set; } = ViewCubeShape.Car;
    /// <summary>Whether the labelled cube comes up round a shape while the pointer is over the corner (Preferences.ViewCubeBoxOnHover).</summary>
    public bool BoxOnHover { get; set; } = true;
    /// <summary>How far the cube round a shape is shown: 0 not at all, 1 fully (it fades over about a tenth of a second).</summary>
    internal float BoxShown { get; private set; }
    /// <summary>The cube round a shape is still fading in or out, or the shape's picture was made quickly and the fine
    /// one is still due: the view should be drawn again.</summary>
    internal bool Animating { get; private set; }
    /// <summary>The view the pointer is on ("Front", "Top Front Right"), or null: what the hint names and a click turns to.</summary>
    internal string? HoverView { get; private set; }
    /// <summary>Where the corner was drawn last: the cube's centre on the screen and its half-size there (for tests that point at it).</summary>
    internal (Vec2f Centre, float HalfSize) Drawn { get; private set; }
    private double _fadeClock = double.NaN;
    // The shape's picture: a texture, and what it was made for (drawn again only when one of these changes).
    private int _picture;
    private (ViewCubeShape Shape, Vec3d Right, Vec3d Up, int Px) _pictureOf;
    /// <summary>
    /// The picture shown was made quickly because the view was turning (the plain size, two samples a pixel): a finer
    /// one, at the screen's own resolution, is made once the view has stood still for a moment.
    /// </summary>
    internal bool QuickPicture { get; private set; }
    private double _turnedAt;
    /// <summary>How long the view must stand still before the quick picture is made again finely (seconds).</summary>
    internal const double SettleTime = 0.15;

    /// <summary>Eye direction of the zone hovered in the last frame (drawn highlighted).</summary>
    private Vec3d? _hoverDir;
    private Vec2f _pressAt;
    /// <summary>The press has moved more than 3 px: a drag (orbit or spin), no longer a click.</summary>
    private bool _dragged;
    private int _drag; // 0 none, 1 cube (orbit), 2 ring (spin)

    /// <summary>
    /// Draws the cube in the top-right corner of <paramref name="area"/> (toolkit pixels) and returns what the user
    /// did: an eye direction to turn to, a full rotation (arrows), an orbit drag delta, or Home.
    /// </summary>
    /// <summary>
    /// The corner the cube took when last drawn (cube, ring, arrows and home button), in toolkit pixels: dialogs and cards
    /// keep off it (<see cref="Rect.KeptOff"/>). Empty before the first frame.
    /// </summary>
    public Rect Corner { get; private set; }

    public ViewCubeAction Draw(Ui ui, ViewCamera cam, Rect area)
    {
        var p = ui.P; var t = ui.Theme;
        var prevLayer = ui.Layer;
        ui.Layer = 30;
        var center = new Vec2f(area.Right - 78, area.Y + 80);
        // The cube alone, or a shape (drawn a little larger, with the cube coming up round it under the pointer).
        bool box = Shape == ViewCubeShape.Box;
        float hs = box ? HalfSize : ShapeHalfSize;
        Drawn = (center, hs);
        var right = cam.Right; var up = cam.Up; var back = cam.Back;
        // Cube points are taken into camera axes (right, up, back) and projected with a mild fixed perspective: scale
        // EyeDistance / (EyeDistance − depth). Screen y points down, hence the minus.
        Vec3d ToCam(Vec3d v) => new(Vec3d.Dot(v, right), Vec3d.Dot(v, up), Vec3d.Dot(v, back));
        Vec2f Proj(Vec3d v)
        {
            var c = ToCam(v);
            var s = EyeDistance / (EyeDistance - c.Z);
            return new Vec2f(center.X + (float)(c.X * s) * hs, center.Y - (float)(c.Y * s) * hs);
        }
        bool dark = t.Name == "Dark";
        var mouse = ui.In.Mouse;
        Vec3d? turnBack = null, turnUp = null;

        // ---- ring around the base (drag: spin about Z)
        int ringN = 64;
        var outer = new Vec2f[ringN]; var inner = new Vec2f[ringN];
        for (int i = 0; i < ringN; i++)
        {
            var a = i * Math.PI * 2 / ringN;
            var d = new Vec3d(Math.Cos(a), Math.Sin(a), 0);
            outer[i] = Proj(d * (RingRadius + RingWidth / 2) + new Vec3d(0, 0, -1));
            inner[i] = Proj(d * (RingRadius - RingWidth / 2) + new Vec3d(0, 0, -1));
        }
        var ringId = ui.Id("viewcube:ring");
        var ringBox = Bounds(outer).Inset(-2);
        bool overCube = false;

        // ---- cube faces (back to front)
        var light = new Vec3d(-0.35, 0.55, 0.75).Normalized();
        var faceQuads = new List<(Vec2f[] Quad, Vec3d Dir)>();
        // A face is visible when the cube's eye point (EyeDistance along the view) lies outside the face plane
        // (n·eye > 1). Faces are drawn back to front, so nearer faces paint over farther ones.
        var visible = Faces.Select(f => (f, n: ToCam(f.N))).Where(x => x.n.Z * EyeDistance - 1 > 1e-3).OrderBy(x => x.n.Z).ToList();
        foreach (var (f, n) in visible)
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    // 3×3 zones per face. A zone's eye direction is the face normal plus the normals of the faces it
                    // borders: edge zones look along an edge, corner zones from a corner. Map squeezes the edge and
                    // corner zones into narrow bevels.
                    double u0 = -1 + i * (2.0 / 3), u1 = u0 + 2.0 / 3, v0 = -1 + j * (2.0 / 3), v1 = v0 + 2.0 / 3;
                    var quad = new[]
                    {
                        Proj(f.N + f.U * Map(u0) + f.V * Map(v0)), Proj(f.N + f.U * Map(u1) + f.V * Map(v0)),
                        Proj(f.N + f.U * Map(u1) + f.V * Map(v1)), Proj(f.N + f.U * Map(u0) + f.V * Map(v1)),
                    };
                    var dir = f.N;
                    if (i == 0) dir -= f.U; else if (i == 2) dir += f.U;
                    if (j == 0) dir -= f.V; else if (j == 2) dir += f.V;
                    faceQuads.Add((quad, dir));
                }
        Vec3d? hover = null;
        // Another widget is holding the mouse: no hover on the cube.
        bool active = ui.Active != 0 && ui.Active != ui.Id("viewcube") && ui.Active != ringId;
        var quadsBox = Bounds(faceQuads.Select(q => q.Quad).SelectMany(q => q).ToArray());
        if (box || BoxOnHover)
        {
            if (!active && ui.IsMouseOver(quadsBox.Inset(-2)))
                for (int k = faceQuads.Count - 1; k >= 0; k--) // front-most first
                    if (PointInPolygon(mouse, faceQuads[k].Quad)) { hover = faceQuads[k].Dir; overCube = true; break; }
        }
        else if (!active && ui.IsMouseOver(quadsBox.Inset(-2)))
        {
            // A shape with no cube round it: the part of the model under the pointer says where to look from, by the
            // way it faces (the bonnet's front looks from the front, the roof from the top, a sloping screen from
            // between the two): the nearest of the cube's 26 places.
            var facing = ViewCubeRaster.Pick(ViewCubeShapes.Mesh(Shape), right, up, back, (mouse.X - center.X) / hs, -(mouse.Y - center.Y) / hs, EyeDistance);
            if (facing is { } way) { hover = ViewCubeRaster.Snap26(way); overCube = true; }
        }
        bool overRing = !overCube && !active && ui.IsMouseOver(ringBox) && PointInPolygon(mouse, outer) && !PointInPolygon(mouse, inner);
        // The corner as a whole (cube, ring, arrows, home button): the same rectangle that is kept from the view below.
        var cornerRect = Rect.FromLTRB(Math.Min(quadsBox.X, ringBox.X) - 26, Math.Min(quadsBox.Y, ringBox.Y) - 26,
                                   Math.Max(quadsBox.Right, ringBox.Right) + 26, Math.Max(quadsBox.Bottom, ringBox.Bottom) + 6);
        // The cube round a shape: wanted while the pointer is over the corner or the shape is being turned; it fades
        // in and out over about a tenth of a second, by the interface's clock.
        bool wanted = !box && BoxOnHover && ((!active && ui.IsMouseOver(cornerRect)) || _drag != 0);
        double now = ui.In.Time, dt = double.IsNaN(_fadeClock) ? 0 : Math.Clamp(now - _fadeClock, 0, 0.1);
        _fadeClock = now;
        float goal = wanted ? 1 : 0;
        if (BoxShown != goal) BoxShown = goal > BoxShown ? Math.Min(1, BoxShown + (float)(dt / 0.12)) : Math.Max(0, BoxShown - (float)(dt / 0.12));
        if (box || !BoxOnHover) BoxShown = 0;
        Animating = BoxShown != goal && !box && BoxOnHover;
        HoverView = hover is { } hv ? ViewCubeRaster.ViewName(hv) : null;

        // ring: a translucent band under the cube
        var ringCol = dark ? Col.Hex("#8A9099") : Col.Hex("#9AA3AD");
        var ringFill = ringCol.WithAlpha((byte)(overRing || _drag == 2 ? 110 : 45));
        Span<Vec2f> seg = stackalloc Vec2f[4];
        for (int i = 0; i < ringN; i++)
        {
            int k = (i + 1) % ringN;
            seg[0] = outer[i]; seg[1] = outer[k]; seg[2] = inner[k]; seg[3] = inner[i];
            p.FillPolygon(seg, ringFill);
        }
        p.Polyline(outer, 1f, ringCol.WithAlpha((byte)140), closed: true);
        p.Polyline(inner, 1f, ringCol.WithAlpha((byte)90), closed: true);

        // soft shadow on the ring plane
        var shadow = new Vec2f[24];
        for (int i = 0; i < shadow.Length; i++)
        {
            var a = i * Math.PI * 2 / shadow.Length;
            shadow[i] = Proj(new Vec3d(Math.Cos(a) * 1.25, Math.Sin(a) * 1.25, -1.02));
        }
        p.FillPolygon(shadow, Col.Black.WithAlpha((byte)(dark ? 50 : 22)));

        var baseCol = dark ? Col.Hex("#5C6168") : Col.Hex("#F3F5F7");
        var edgeCol = dark ? Col.Hex("#2C2F33") : Col.Hex("#8E979F");
        int q2 = 0;
        if (!box)
        {
            float a = BoxShown;
            // The far faces of the see-through cube first (the three turned away from the eye), faintly: they are
            // behind the model.
            if (a > 0)
                foreach (var f in Faces)
                {
                    if (ToCam(f.N).Z * EyeDistance - 1 > 1e-3) continue;
                    var far = new[] { Proj(f.N - f.U - f.V), Proj(f.N + f.U - f.V), Proj(f.N + f.U + f.V), Proj(f.N - f.U + f.V) };
                    p.FillPolygon(far, baseCol.WithAlpha(0.16f * a));
                    p.Polyline(far, 1f, edgeCol.WithAlpha(0.35f * a), closed: true);
                }
            // The model: its picture is made on the processor at the screen's own resolution, and made again only when
            // the view has turned (or another shape is chosen). While the view is turning a picture is made every
            // frame, so those are made quickly: at the picture's plain size whatever the screen's density, two samples
            // a pixel (well under half the work, and on a phone's dense screen a small part of it). When the view has
            // stood still for a moment the fine one is made, once.
            int px = Math.Max(16, (int)MathF.Round(PictureSize * p.Scale));
            bool sameThing = _picture != 0 && _pictureOf.Shape == Shape && _pictureOf.Px == px;
            bool turned = sameThing && (!_pictureOf.Right.ApproxEquals(right, 1e-6) || !_pictureOf.Up.ApproxEquals(up, 1e-6));
            if (turned) _turnedAt = now;
            if (!sameThing || turned || (QuickPicture && now - _turnedAt >= SettleTime))
            {
                bool quick = turned;
                int size = quick ? Math.Min(px, PictureSize) : px;
                _picture = p.UpdateTexture(_picture, ViewCubeRaster.Render(ViewCubeShapes.Mesh(Shape), right, up, back, size, hs * (double)size / PictureSize, EyeDistance, quick ? 2 : 0), size, size);
                _pictureOf = (Shape, right, up, px);
                QuickPicture = quick;
            }
            // (Another frame is wanted until the fine picture is made.)
            Animating |= QuickPicture;
            p.Image(_picture, new Rect(center.X - PictureSize / 2f, center.Y - PictureSize / 2f, PictureSize, PictureSize), 0, 0, 1, 1, Col.White);
            // The near faces of the cube over the model: thin glass, the hovered place lit, the faces' names on them.
            if (a > 0)
                foreach (var (f, n) in visible)
                {
                    var lambert = Math.Max(0, Vec3d.Dot(n.Normalized(), light));
                    var shade = (float)(0.76 + 0.24 * lambert);
                    for (int z = 0; z < 9; z++, q2++)
                    {
                        var (quad, dir) = faceQuads[q2];
                        bool lit = _hoverDir is { } hd && hd.ApproxEquals(dir, 1e-6);
                        p.FillPolygon(quad, lit ? t.Accent.WithAlpha(0.55f * a) : baseCol.Mul(shade).WithAlpha(0.27f * a));
                    }
                    var outline = new[] { Proj(f.N - f.U - f.V), Proj(f.N + f.U - f.V), Proj(f.N + f.U + f.V), Proj(f.N - f.U + f.V) };
                    p.Polyline(outline, 1f, edgeCol.WithAlpha(0.78f * a), closed: true);
                    var facing = n.Normalized().Z;
                    if (facing > 0.18)
                    {
                        var size = p.MeasureText(f.Label, FontSize.Small);
                        var k = 1.0 / hs;
                        var fit = Math.Min(1.0, 1.55 / (size.X * k));
                        var ff = f;
                        var alpha = (float)Math.Clamp((facing - 0.18) * 3, 0, 1) * a;
                        p.TextWarped(f.Label, FontSize.Small, l =>
                        {
                            var x = (l.X - size.X / 2) * k * fit; var y = (size.Y / 2 - l.Y) * k * fit;
                            return Proj(ff.N * 1.001 + ff.U * x + ff.V * y);
                        }, (dark ? Col.Hex("#E4E7EA") : Col.Hex("#3A4148")).WithAlpha(alpha));
                    }
                }
        }
        else foreach (var (f, n) in visible)
        {
            // Flat shading by a light fixed in camera space; edge and corner zones a little darker, like bevels.
            var lambert = Math.Max(0, Vec3d.Dot(n.Normalized(), light));
            var shade = (float)(0.76 + 0.24 * lambert);
            for (int z = 0; z < 9; z++, q2++)
            {
                var (quad, dir) = faceQuads[q2];
                int i = z / 3, j = z % 3;
                bool centre = i == 1 && j == 1, corner = i != 1 && j != 1;
                var tone = shade * (centre ? 1f : corner ? 0.88f : 0.935f);
                var col = _hoverDir is { } hd && hd.ApproxEquals(dir, 1e-6) ? Col.Lerp(baseCol.Mul(tone), t.Accent, 0.55f) : baseCol.Mul(tone);
                p.FillPolygon(quad, col);
            }
            var outline = new[] { Proj(f.N - f.U - f.V), Proj(f.N + f.U - f.V), Proj(f.N + f.U + f.V), Proj(f.N - f.U + f.V) };
            p.Polyline(outline, 1f, edgeCol.WithAlpha((byte)200), closed: true);
            // the name lies on the face
            var facing = n.Normalized().Z;
            if (facing > 0.18)
            {
                var size = p.MeasureText(f.Label, FontSize.Small);
                var k = 1.0 / hs; // one text pixel = one screen pixel when the face is seen straight on
                var fit = Math.Min(1.0, 1.55 / (size.X * k));
                var ff = f;
                var alpha = (float)Math.Clamp((facing - 0.18) * 3, 0, 1);
                // TextWarped maps every glyph corner (text pixels, y down) onto the face plane through Proj, so the
                // label is drawn in perspective; it fades out as the face turns away (fully visible from facing 0.51,
                // gone at 0.18).
                p.TextWarped(f.Label, FontSize.Small, l =>
                {
                    var x = (l.X - size.X / 2) * k * fit; var y = (size.Y / 2 - l.Y) * k * fit;
                    return Proj(ff.N * 1.001 + ff.U * x + ff.V * y);
                }, (dark ? Col.Hex("#E4E7EA") : Col.Hex("#3A4148")).WithAlpha(alpha));
            }
        }
        _hoverDir = hover;

        // ---- straight at a face: step to the neighbours and roll by 90°
        // Face-on: the eye direction is within about 1.8° of a cube axis (cos > 0.9995).
        var bs = Snap(back);
        bool faceOn = Vec3d.Dot(bs, back) > 0.9995;
        if (faceOn)
        {
            var us = Snap(up); var rs = Snap(right);
            // Each arrow gives the new (back, up) pair. The face above: look from the current up direction, with the
            // old view direction as the new up; below, left and right likewise.
            var arrows = new (Vec2f Tip, Vec2f Dir, Vec3d Back, Vec3d Up, string Tip2)[]
            {
                (new Vec2f(center.X, center.Y - hs * 1.62f), new Vec2f(0, -1), us, -bs, "View the face above"),
                (new Vec2f(center.X, center.Y + hs * 1.62f), new Vec2f(0, 1), -us, bs, "View the face below"),
                (new Vec2f(center.X - hs * 1.62f, center.Y), new Vec2f(-1, 0), -rs, us, "View the face on the left"),
                (new Vec2f(center.X + hs * 1.62f, center.Y), new Vec2f(1, 0), rs, us, "View the face on the right"),
            };
            for (int i = 0; i < arrows.Length; i++)
            {
                var (tip, d, nb, nu, tip2) = arrows[i];
                var nrm = new Vec2f(-d.Y, d.X);
                var a = tip; var b = tip - d * 9 + nrm * 7; var c = tip - d * 9 - nrm * 7;
                var r = Bounds(new[] { a, b, c }).Inset(-4);
                var id = ui.Id("viewcube:arrow" + i);
                var (hov, _, clicked) = ui.Behavior(id, r);
                p.FillTriangle(a, b, c, hov ? t.Accent : edgeCol.WithAlpha((byte)170));
                ui.SetTooltip(id, tip2, r);
                if (clicked) { turnBack = nb; turnUp = nu; }
            }
            // roll arrows above the cube's top-right corner
            for (int i = 0; i < 2; i++)
            {
                bool cw = i == 0;
                // a pair around the top-right corner, like Fusion's
                var c0 = cw ? new Vec2f(center.X + hs * 1.62f, center.Y - hs * 1.02f) : new Vec2f(center.X + hs * 1.02f, center.Y - hs * 1.62f);
                var r = new Rect(c0.X - 9, c0.Y - 9, 18, 18);
                var id = ui.Id("viewcube:roll" + i);
                var (hov, _, clicked) = ui.Behavior(id, r);
                var col = hov ? t.Accent : edgeCol.WithAlpha((byte)170);
                const float a0 = -2.7f, a1 = -0.45f; // upper arc (screen y points down)
                p.Arc(c0, 6, a0, a1, 1.6f, col);
                var end = cw ? a1 : a0;
                var tipPt = new Vec2f(c0.X + MathF.Cos(end) * 6, c0.Y + MathF.Sin(end) * 6);
                var tangent = cw ? new Vec2f(-MathF.Sin(end), MathF.Cos(end)) : new Vec2f(MathF.Sin(end), -MathF.Cos(end));
                var nn = new Vec2f(-tangent.Y, tangent.X);
                p.FillTriangle(tipPt + tangent * 4, tipPt - nn * 3.5f, tipPt + nn * 3.5f, col);
                ui.SetTooltip(id, cw ? "Rotate the view 90° clockwise" : "Rotate the view 90° counter-clockwise", r);
                // Roll by 90°: same view direction; the new up is the old left (clockwise) or the old right
                // (counter-clockwise).
                if (clicked) { turnBack = bs; turnUp = cw ? -rs : rs; }
            }
        }

        // ---- home button
        bool home = ui.IconButton(new Rect(center.X - hs * 1.7f - 10, center.Y - hs * 1.7f - 10, 20, 20), "home", "Home view");

        // ---- axis triad at the cube's lower-left
        var origin = Proj(new Vec3d(-1.3, -1.3, -1.3));
        foreach (var (axis, col, lbl) in new[] { (Vec3d.UnitX, t.AxisX, "X"), (Vec3d.UnitY, t.AxisY, "Y"), (Vec3d.UnitZ, t.AxisZ, "Z") })
        {
            // The triad uses only the view rotation (no perspective), 17 px per axis.
            var e = new Vec2f(origin.X + (float)Vec3d.Dot(axis, right) * 17, origin.Y - (float)Vec3d.Dot(axis, up) * 17);
            p.Line(origin, e, 2, col);
            if ((e - origin).Length > 6) p.Text(lbl, e.X - 3, e.Y - 7, col, FontSize.Small);
        }

        // ---- cube and ring interaction: click a zone, drag to orbit or spin
        Vec2f? orbit = null;
        var cubeBox = quadsBox;
        var id3 = ui.Id("viewcube");
        var (_, held, cubeClicked) = ui.Behavior(id3, overCube || _drag == 1 ? cubeBox.Inset(-1) : Rect.Empty);
        var (_, ringHeld, _) = ui.Behavior(ringId, overRing || _drag == 2 ? ringBox : Rect.Empty);
        // A press on the cube or ring records where; moving more than 3 px makes it a drag. Cube drags orbit freely
        // (both deltas), ring drags only spin about Z (horizontal delta). A drag cancels the click.
        if ((held || ringHeld) && ui.In.Pressed[0]) { _pressAt = mouse; _dragged = false; _drag = held ? 1 : 2; }
        if ((held || ringHeld) && !_dragged && (mouse - _pressAt).Length > 3) _dragged = true;
        if (_dragged && (held || ringHeld) && (ui.In.MouseDelta.X != 0 || ui.In.MouseDelta.Y != 0))
            orbit = _drag == 2 ? new Vec2f(ui.In.MouseDelta.X, 0) : ui.In.MouseDelta;
        // While the cube or its ring is being dragged the cursor is hidden and held in place, so the view keeps
        // turning however far the mouse goes: it never reaches the edge of the screen.
        if (_dragged && (held || ringHeld)) ui.HoldMouseEndless();
        if (!held && !ringHeld) _drag = 0;
        if (_dragged) cubeClicked = false;
        if (overCube) ui.SetTooltip(id3, box || HoverView == null ? "Click a face, edge or corner to view from there; drag to orbit" : $"{HoverView} view: click to look from there; drag to orbit", cubeBox);
        if (overRing) ui.SetTooltip(ringId, "Drag to turn the view about the vertical axis", ringBox);
        // Block the cube's area (with the arrows and home button) at layer 30, so the viewport below ignores the mouse
        // there from the next frame on.
        ui.Block(cornerRect, 30);
        Corner = cornerRect;
        ui.Layer = prevLayer;

        Quatd? rotation = turnBack is { } tb && turnUp is { } tu ? ViewCamera.LookRotation(tb, tu) : null;
        Vec3d? eye = cubeClicked && hover is { } dirClicked ? dirClicked.Normalized() : null;
        return new ViewCubeAction(eye, rotation, orbit, home);
    }

    /// <summary>Zone layout: narrow bevelled edges and corners around a large centre, like Fusion's cube.</summary>
    private static double Map(double x) => Math.Sign(x) * (Math.Abs(x) < 0.34 ? Math.Abs(x) * (0.66 / 0.34) : 0.66 + (Math.Abs(x) - 0.34) * (0.34 / 0.66));

    /// <summary>The coordinate axis closest to a direction.</summary>
    private static Vec3d Snap(Vec3d v)
    {
        double ax = Math.Abs(v.X), ay = Math.Abs(v.Y), az = Math.Abs(v.Z);
        if (ax >= ay && ax >= az) return new Vec3d(Math.Sign(v.X), 0, 0);
        if (ay >= az) return new Vec3d(0, Math.Sign(v.Y), 0);
        return new Vec3d(0, 0, Math.Sign(v.Z));
    }

    private static Rect Bounds(Vec2f[] pts)
    {
        if (pts.Length == 0) return Rect.Empty;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var q in pts) { x0 = Math.Min(x0, q.X); y0 = Math.Min(y0, q.Y); x1 = Math.Max(x1, q.X); y1 = Math.Max(y1, q.Y); }
        return Rect.FromLTRB(x0, y0, x1, y1);
    }

    /// <summary>Even-odd test: counts crossings of a horizontal ray from the point with the polygon's edges.</summary>
    private static bool PointInPolygon(Vec2f m, Vec2f[] q)
    {
        bool inside = false;
        for (int i = 0, j = q.Length - 1; i < q.Length; j = i++)
            if ((q[i].Y > m.Y) != (q[j].Y > m.Y) && m.X < (q[j].X - q[i].X) * (m.Y - q[i].Y) / (q[j].Y - q[i].Y) + q[i].X) inside = !inside;
        return inside;
    }

    /// <summary>Camera rotation for an eye direction picked on the cube (top/bottom keep +Y up on screen).</summary>
    public static Quatd RotationFor(Vec3d eyeDir)
    {
        var up = Math.Abs(eyeDir.Normalized().Z) > 0.99 ? (eyeDir.Z > 0 ? Vec3d.UnitY : -Vec3d.UnitY) : Vec3d.UnitZ;
        return ViewCamera.LookRotation(eyeDir, up);
    }
}
