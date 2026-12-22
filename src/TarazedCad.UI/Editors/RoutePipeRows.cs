using TarazedCad.Core.Features;
using TarazedCad.Mathematics;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// The points of a Route Pipe as rows in its dialog, in place of the one line of text they are kept as: a row to
/// each point with its number (click it to pick the point, which is the one that gets the handles in the view), its
/// x, y and z, how the pipe arrives there, and a cross to take it out. The picked point has a second row under it:
/// two arrows that move it earlier or later in the route, an arc's height and angle, the twist, and the size (with
/// Keep Girth off). "Add point" puts a new one after the
/// picked point, 10 mm on the way the pipe was going.
/// </summary>
/// <remarks>
/// The text stays what is kept and what a script writes (<see cref="RoutePipeFeature.Points"/>): every change here
/// is the list read from it, changed, and written back with <see cref="RoutePipeFeature.Format"/>.
/// </remarks>
public static class RoutePipeRows
{
    /// <summary>The picked point (0 is the first), shared with the view; -1 for none.</summary>
    public static int Selected { get; set; } = -1;
    /// <summary>
    /// True while a value typed or dragged in the boxes has changed the route and the pipe has not been worked out
    /// for it yet. Working it out takes far longer than a frame, so it is not done at every step of a drag across a
    /// box or at every key (that made the box stick fast under the mouse): the lines in the view follow at once, and
    /// the pipe is worked out when the mouse button is up and the values have been left alone for a moment.
    /// </summary>
    public static bool Behind { get; private set; }
    private static double _changedAt;
    /// <summary>How long the values must be left alone before the pipe is worked out (seconds).</summary>
    public const double Rest = 0.3;
    /// <summary>How long the last whole update of the model took, in milliseconds (the pipe, the cut and everything after it).</summary>
    public static double WholeMs { get; set; }
    private static string? _for;
    /// <summary>Where the buttons were drawn last ("pick0", "del1", "add"): for a test to click them.</summary>
    public static Dictionary<string, Rect> Drawn { get; } = new();
    private static readonly string[] Ways = { "straight", "tangent", "arc" };

    private static List<RoutePipeFeature.RoutePoint>? Read(RoutePipeFeature f)
    {
        try { return RoutePipeFeature.Parse(f.Points); } catch (FeatureException) { return null; }
    }

    /// <summary>How many dialog rows <see cref="Draw"/> takes, for the dialog's height.</summary>
    public static int Rows(RoutePipeFeature f)
    {
        var points = Read(f);
        if (points == null) return 1;
        return 1 + points.Count + (Selected >= 0 && Selected < points.Count ? 1 : 0) + 2;
    }

    /// <summary>Draws the rows; true when a point was changed, added or taken out.</summary>
    public static bool Draw(Ui ui, Layout l, RoutePipeFeature f, string id)
    {
        if (_for != f.Id) { _for = f.Id; Selected = -1; }
        var points = Read(f);
        if (points == null)
        {
            // Text that cannot be read (typed in a script, say): shown as it is, to be put right as text.
            var (_, w) = l.PropRow("Points");
            var text = f.Points;
            if (ui.TextField(w, id + ":text", ref text) && text != f.Points) { f.Points = text; return true; }
            return false;
        }
        bool changed = false, values = false;
        Drawn.Clear();
        l.Label("Points (mm)", ui.Theme.TextDim, FontSize.Small);
        var length = NumberFormat.Plain(3, 1);
        var angle = NumberFormat.Plain(2, 5);
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            var r = l.Row();
            const float gap = 3, pick = 22, way = 78, cross = 22;
            float field = (r.W - pick - way - cross - 5 * gap) / 3;
            float x = r.X;
            Drawn[$"pick{i}"] = new Rect(x, r.Y, pick, r.H);
            if (ui.Button(new Rect(x, r.Y, pick, r.H), (i + 1).ToString(), selected: i == Selected, tooltip: "Pick this point: its handles show in the view", idOverride: $"{id}:pick{i}"))
            Selected = i == Selected ? -1 : i;
            x += pick + gap;
            double px = p.P.X, py = p.P.Y, pz = p.P.Z;
            bool moved = ui.NumberField(new Rect(x, r.Y, field, r.H), $"{id}:x{i}", ref px, length, "x"); x += field + gap;
            moved |= ui.NumberField(new Rect(x, r.Y, field, r.H), $"{id}:y{i}", ref py, length, "y"); x += field + gap;
            moved |= ui.NumberField(new Rect(x, r.Y, field, r.H), $"{id}:z{i}", ref pz, length, "z"); x += field + gap;
            if (moved) { points[i] = p with { P = new Vec3d(px, py, pz) }; values = true; }
            int was = Math.Max(0, Array.IndexOf(Ways, p.Arrives));
            int now = ui.Dropdown(new Rect(x, r.Y, way, r.H), $"{id}:way{i}", was, Ways, "How the pipe arrives at this point from the one before", enabled: i > 0);
            if (now != was && now >= 0)
            {
                // (An arc needs a height to be an arc: a tenth of the way between the two points to start with.)
                double height = now == 2 && Math.Abs(p.Height) < 1e-9 ? Math.Round(0.1 * Vec3d.Distance(points[i - 1].P, p.P), 3) : p.Height;
                points[i] = points[i] with { Arrives = Ways[now], Height = height }; changed = true;
            }
            x += way + gap;
            Drawn[$"del{i}"] = new Rect(x, r.Y, cross, r.H);
            if (ui.IconButton(new Rect(x, r.Y, cross, r.H), "close", "Take this point out", enabled: points.Count > 2, id: $"{id}:del{i}"))
            {
                points.RemoveAt(i);
                if (Selected >= points.Count || Selected == i) Selected = -1; else if (Selected > i) Selected--;
                f.Points = RoutePipeFeature.Format(points);
                return true;
            }
            if (i != Selected) continue;
            // The picked point's own row.
            p = points[i];
            var d = l.Row();
            // Two buttons to move the point earlier or later in the route, then its own numbers.
            float part = (d.W - 2 * pick - 5 * gap) / 4;
            x = d.X;
            Drawn["earlier"] = new Rect(x, d.Y, pick, d.H);
            bool earlier = ui.IconButton(new Rect(x, d.Y, pick, d.H), "chevron_left", "Move this point earlier in the route", enabled: i > 0, id: $"{id}:earlier"); x += pick + gap;
            Drawn["later"] = new Rect(x, d.Y, pick, d.H);
            bool later = ui.IconButton(new Rect(x, d.Y, pick, d.H), "chevron_right", "Move this point later in the route", enabled: i + 1 < points.Count, id: $"{id}:later"); x += pick + gap;
            if (earlier || later)
            {
                int other = earlier ? i - 1 : i + 1;
                (points[i], points[other]) = (points[other], points[i]);
                Selected = other;
                f.Points = RoutePipeFeature.Format(points);
                return true;
            }
            bool arc = p.Arrives == "arc" && i > 0;
            double h = p.Height, a = p.Angle, twist = p.Twist, size = p.Size ?? f.ShownSize;
            bool edited = ui.NumberField(new Rect(x, d.Y, part, d.H), $"{id}:h{i}", ref h, length, "arc", enabled: arc); x += part + gap;
            edited |= ui.NumberField(new Rect(x, d.Y, part, d.H), $"{id}:a{i}", ref a, angle, "turn", enabled: arc); x += part + gap;
            edited |= ui.NumberField(new Rect(x, d.Y, part, d.H), $"{id}:t{i}", ref twist, angle, "twist", enabled: i > 0 && f.Sides != 0); x += part + gap;
            bool sized = ui.NumberField(new Rect(x, d.Y, part, d.H), $"{id}:s{i}", ref size, length, "size", enabled: !f.KeepGirth);
            if (edited || sized)
            {
                points[i] = p with { Height = h, Angle = a, Twist = twist, Size = sized ? Math.Max(size, 0.001) : p.Size };
                values = true;
            }
        }
        var add = l.Row();
        Drawn["add"] = add;
        if (ui.Button(new Rect(add.X, add.Y, add.W, add.H), Selected >= 0 && Selected < points.Count - 1 ? $"Add point after {Selected + 1}" : "Add point", "plus", idOverride: id + ":add"))
        {
            int after = Selected >= 0 && Selected < points.Count ? Selected : points.Count - 1;
            Vec3d here = points[after].P;
            // Half way to the next point where there is one; else 10 mm on the way the pipe was going.
            Vec3d at = after + 1 < points.Count ? (here + points[after + 1].P) * 0.5
                : here + (after > 0 && Vec3d.Distance(here, points[after - 1].P) > 1e-9 ? (here - points[after - 1].P).Normalized() : Vec3d.UnitX) * 10;
            points.Insert(after + 1, new RoutePipeFeature.RoutePoint(new Vec3d(Math.Round(at.X, 3), Math.Round(at.Y, 3), Math.Round(at.Z, 3)), "straight", 0, 0, null));
            Selected = after + 1;
            changed = true;
        }
        // Where the time went the last time the pipe was worked out (small, under the rows).
        l.Label(Behind || values ? "working the pipe out when you let go…" : $"last update {WholeMs:0} ms  (pipe {f.SolidMs:0} · {(f.Operation == FeatureOperation.Cut ? "cut" : "add")} {f.ApplyMs:0})", ui.Theme.TextDim, FontSize.Small);
        if (changed || values) f.Points = RoutePipeFeature.Format(points);
        if (values) { Behind = true; _changedAt = ui.In.Time; }
        if (changed) { Behind = false; return true; }
        if (Behind && !ui.In.Down[0] && ui.In.Time - _changedAt >= Rest) { Behind = false; return true; }
        return false;
    }
}
