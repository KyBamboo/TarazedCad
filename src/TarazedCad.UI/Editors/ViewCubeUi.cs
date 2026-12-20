using TarazedCad.Mathematics;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

namespace TarazedCad.UI.Editors;

/// <summary>
/// Preferences > View Cube: the eleven things the 3D view's corner can show, each with a small picture, and whether the
/// labelled box comes up round a shape under the pointer. A click calls prefs.view_cube, as a script would.
/// </summary>
internal static class ViewCubeUi
{
    /// <summary>Where each clickable thing was drawn last ("shape:Car", "box-on-hover"): a test clicks there.</summary>
    internal static readonly Dictionary<string, Rect> Drawn = new();
    /// <summary>The small pictures: a texture a shape, made once for a size.</summary>
    private static readonly Dictionary<ViewCubeShape, int> Pictures = new();
    private static int _picturesPx;

    /// <summary>A cell of the list: the picture's side and the cell's height with the name under it (toolkit pixels).</summary>
    private const float Cell = 46, CellHeight = 64;

    public static void Draw(Layout l, Workbench wb)
    {
        var ui = l.Ui; var t = ui.Theme; var p = ui.P;
        Drawn.Clear();
        // (What the corner shows now: at Christmas the sleigh, where no shape was ever chosen.)
        var now = ViewCubeShapes.Shown(wb.Prefs.ViewCube, wb.Prefs.ViewCubeChosen);
        bool seasonal = !wb.Prefs.ViewCubeChosen && now != ViewCubeShapes.Parse(wb.Prefs.ViewCube);
        // The pictures are drawn on the processor at the screen's resolution, each from the home view.
        int px = Math.Max(16, (int)MathF.Round(Cell * p.Scale));
        if (px != _picturesPx) { Pictures.Clear(); _picturesPx = px; }
        var iso = ViewCamera.IsoRotation();
        Vec3d right = iso.Rotate(Vec3d.UnitX), up = iso.Rotate(Vec3d.UnitY), back = iso.Rotate(Vec3d.UnitZ);

        // Five to a row when the panel is wide enough, else as many as fit.
        var first = l.Row(0);
        int perRow = Math.Clamp((int)(first.W / (Cell + 10)), 2, 5);
        float step = first.W / perRow;
        for (int i = 0; i < ViewCubeShapes.All.Length; i += perRow)
        {
            var row = l.Row(CellHeight);
            for (int j = 0; j < perRow && i + j < ViewCubeShapes.All.Length; j++)
            {
                var (shape, name) = ViewCubeShapes.All[i + j];
                var cell = new Rect(row.X + j * step, row.Y, step - 2, CellHeight - 2);
                var id = ui.Id("pref:viewcube:" + name);
                var (hov, _, clicked) = ui.Behavior(id, cell);
                Drawn["shape:" + name] = cell;
                if (shape == now) { p.FillRoundRect(cell, 5, t.Accent.WithAlpha(0.16f)); p.StrokeRoundRect(cell, 5, 1.5f, t.Accent); }
                else if (hov) p.FillRoundRect(cell, 5, t.Accent.WithAlpha(0.07f));
                if (!Pictures.TryGetValue(shape, out var tex))
                    Pictures[shape] = tex = p.UpdateTexture(0, ViewCubeRaster.Render(ViewCubeShapes.Mesh(shape), right, up, back, px, px / 2.0 / 1.42, ViewCube.EyeDistance), px, px);
                p.Image(tex, new Rect(cell.X + (cell.W - Cell) / 2, cell.Y + 1, Cell, Cell), 0, 0, 1, 1, Col.White);
                p.TextIn(name, new Rect(cell.X, cell.Y + Cell, cell.W, CellHeight - Cell - 2), shape == now ? t.Text : t.TextDim, HAlign.Center, FontSize.Small);
                ui.SetTooltip(id, shape == ViewCubeShape.Box ? "The labelled box alone" : shape == ViewCubeShape.Sleigh ? "Santa's sleigh in the 3D view's corner"
                    : $"A {name.ToLowerInvariant()} in the 3D view's corner", cell);
                // (A click on the seasonal sleigh chooses it too, so that it stays after the season.)
                if (clicked && (shape != now || seasonal)) wb.Call("prefs.view_cube", new() { ["shape"] = name });
            }
        }
        bool onHover = wb.Prefs.ViewCubeBoxOnHover;
        var check = l.Row();
        Drawn["box-on-hover"] = check;
        bool was = onHover;
        // The whole sentence where the panel is wide enough for it, a shorter one where it would be cut off.
        string label = "Show the box when the pointer is over it";
        if (p.MeasureText(label).X > check.W - 22) label = "Box under the pointer";
        ui.Checkbox(check, label, ref onHover,
            "Show the box when the pointer is over it: with a shape in the corner, the labelled box comes up round it under the pointer, so that its faces, edges and corners can be clicked", enabled: now != ViewCubeShape.Box);
        if (onHover != was) wb.Call("prefs.view_cube", new() { ["box_on_hover"] = onHover });
        if (seasonal) l.Wrapped($"Santa's sleigh is here for Christmas ({Season.Span}), standing in for the car. Choose a shape and it stays all year.", t.TextDim);
        l.Wrapped(now == ViewCubeShape.Box ? "The box's faces, edges and corners are clicked to look from there."
            : onHover ? "The shape's nose points to the front and its roof to the top. Move the pointer over it and the box comes up: click a face, an edge or a corner to look from there."
            : "The shape's nose points to the front and its roof to the top. Click a part of it to look from the way that part faces.", t.TextDim);
    }
}
