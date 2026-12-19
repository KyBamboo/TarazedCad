using System.Globalization;
using TarazedCad.Core.Features;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// The inner walls of a hollow Cylinder or Dome as rows in its dialog, in place of the one line of text they are kept
/// as: a row to each wall with its number (1 is the one next inside the outer wall), its gap (the clear space to the
/// wall outside it), its thickness, and a cross to take it out; and "Add inner wall" under them.
/// </summary>
/// <remarks>
/// The text stays what is kept and what a script writes (<see cref="IInnerWalls.InnerWalls"/>, read and written by
/// <see cref="InnerWallList"/>): every change here is the list read from it, changed, and written back. The same way
/// as a Route Pipe's points (<see cref="RoutePipeRows"/>).
/// </remarks>
public static class WallRows
{
    /// <summary>Where the boxes and buttons were drawn last ("gap0", "thickness0", "del0", "add"): for a test to click them.</summary>
    public static Dictionary<string, Rect> Drawn { get; } = new();

    private static List<InnerWall>? Read(IInnerWalls f)
    {
        try { return InnerWallList.Parse(f.InnerWalls); } catch (FeatureException) { return null; }
    }

    /// <summary>How many dialog rows <see cref="Draw"/> takes, for the dialog's height.</summary>
    public static int Rows(IInnerWalls f) => Read(f) is { } walls ? walls.Count + 2 : 1;

    /// <summary>Draws the rows; true when a wall was changed, added or taken out (the text is already written back).</summary>
    public static bool Draw(Ui ui, Layout l, IInnerWalls f, string id, double liveDelay = 0)
    {
        Drawn.Clear();
        var walls = Read(f);
        if (walls == null)
        {
            // Text that cannot be read (typed in a script, say): shown as it is, to be put right as text.
            var (_, w) = l.PropRow("Inner Walls");
            var text = f.InnerWalls;
            if (ui.TextField(w, id + ":text", ref text) && text != f.InnerWalls) { f.InnerWalls = text; return true; }
            return false;
        }
        l.Label(walls.Count == 0 ? "Inner walls: none" : "Inner walls (mm): gap outside, thickness", ui.Theme.TextDim, FontSize.Small);
        var length = NumberFormat.Plain(3, 0.5) with { Min = 0 };
        bool changed = false;
        for (int i = 0; i < walls.Count; i++)
        {
            var r = l.Row();
            const float gap = 3, number = 22, cross = 22;
            float field = (r.W - number - cross - 3 * gap) / 2;
            float x = r.X;
            ui.Label(new Rect(x, r.Y, number, r.H), (i + 1).ToString(), ui.Theme.TextDim, HAlign.Center);
            x += number + gap;
            double g = walls[i].Gap, t = walls[i].Thickness;
            Drawn[$"gap{i}"] = new Rect(x, r.Y, field, r.H);
            bool edited = ui.NumberField(new Rect(x, r.Y, field, r.H), $"{id}:gap{i}", ref g, length, "gap", liveDelay: liveDelay); x += field + gap;
            Drawn[$"thickness{i}"] = new Rect(x, r.Y, field, r.H);
            edited |= ui.NumberField(new Rect(x, r.Y, field, r.H), $"{id}:thickness{i}", ref t, length, "thickness", liveDelay: liveDelay); x += field + gap;
            if (edited) { walls[i] = new InnerWall(g, t); changed = true; }
            Drawn[$"del{i}"] = new Rect(x, r.Y, cross, r.H);
            if (ui.IconButton(new Rect(x, r.Y, cross, r.H), "close", "Take this wall out", id: $"{id}:del{i}"))
            {
                walls.RemoveAt(i);
                f.InnerWalls = InnerWallList.Format(walls);
                return true;
            }
        }
        var add = l.Row();
        Drawn["add"] = add;
        if (ui.Button(add, "Add inner wall", "plus", tooltip: "One more wall inside the innermost one: a body of its own", idOverride: id + ":add"))
        {
            // Like the wall before it; the first one as thick as the outer wall, with as much clear space.
            walls.Add(walls.Count > 0 ? walls[^1] : new InnerWall(OuterWall(f), OuterWall(f)));
            changed = true;
        }
        if (changed) f.InnerWalls = InnerWallList.Format(walls);
        return changed;
    }

    /// <summary>The outer wall's thickness where it is a plain number of millimetres ("2 mm"), else 1.</summary>
    private static double OuterWall(IInnerWalls f)
    {
        var text = f.WallThickness.Text.Trim();
        if (text.EndsWith("mm", StringComparison.OrdinalIgnoreCase)) text = text[..^2].Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && double.IsFinite(v) ? v : 1;
    }
}
