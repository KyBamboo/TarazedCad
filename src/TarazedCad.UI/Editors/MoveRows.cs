using System.Globalization;
using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Mathematics;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

/// <summary>
/// What a Move's dialog has under its inputs (Bodies, Create Copy), in place of a row to each of its values:
/// one row of two small buttons, "Values" (opens the X/Y/Z distances and angles for typing; they are seldom typed,
/// the handles in the view are the tool) and "Origin" (while it is down the handles move the move's origin and not
/// the bodies, and a click on a corner, a hole or a face puts it there); and the Align list: a row to each thing
/// lined up (Face to Face, Hole to Hole, Point to Point) with its two picks, Flip, a gap, and a cross to take it out,
/// and "Add" under them.
/// </summary>
/// <remarks>
/// An Align row's picks are not selection inputs of the feature (those are one to a property): each is a box of its
/// own here, and while one is waiting the next click on a face or an edge in the view comes to
/// <see cref="TakePick"/> (Workbench.RowPick). The view shows the bodies where the move has put them, so a pick on a
/// moved body is taken back to the same face of the body as it was before the move, which is what the feature keeps.
/// An older move of the Rotate kind has none of this: its dialog is its plain inputs.
/// </remarks>
public static class MoveRows
{
    /// <summary>Whether the values are open. Kept for the session: opened once, they are open in the next Move too.</summary>
    public static bool ValuesOpen { get; set; }
    /// <summary>True while the handles move the origin (and a click snaps it) instead of moving the bodies.</summary>
    public static bool OriginMode { get; set; }
    /// <summary>The pick box that is waiting: the row and which of its two picks (0 = on the moving body, 1 = on what stays); null for none.</summary>
    public static (int Row, int Side)? Waiting { get; private set; }
    /// <summary>A word under a row about the last click that did not suit it.</summary>
    private static readonly Dictionary<int, string> Hints = new();
    private static string? _for;
    /// <summary>Where the boxes and buttons were drawn last ("values", "origin", "reset", "add", "pick0a", "pick0b", "flip0", "gap0", "del0"): for a test to click them.</summary>
    public static Dictionary<string, Rect> Drawn { get; } = new();

    private static readonly string[] ValueProps = { nameof(MoveFeature.Dx), nameof(MoveFeature.Dy), nameof(MoveFeature.Dz), nameof(MoveFeature.Rx), nameof(MoveFeature.Ry), nameof(MoveFeature.Rz) };

    /// <summary>True for the moves that get these rows: every one but an older Rotate.</summary>
    public static bool For(MoveFeature f) => f.Type == MoveType.FreeMove;

    /// <summary>True for the inputs the dialog leaves to these rows (the six values).</summary>
    public static bool Owns(MoveFeature f, RnaProperty p) => For(f) && Array.IndexOf(ValueProps, p.Name) >= 0;

    /// <summary>The dialog was closed: nothing is waiting any more.</summary>
    public static void Closed() { Waiting = null; OriginMode = false; Hints.Clear(); _for = null; }

    private static string? Message(MoveFeature f, int i)
    {
        if (Hints.TryGetValue(i, out var hint)) return hint;
        var row = f.AlignRows[i];
        if (row.Moving == null || row.Fixed == null) return null; // (the box that is waiting says what to do)
        return f.Solved is { } s && i < s.States.Count && !s.States[i].Met ? s.States[i].Message : null;
    }

    /// <summary>How many dialog rows <see cref="Draw"/> takes, for the dialog's height.</summary>
    public static int Rows(MoveFeature f) => 1 + (ValuesOpen ? ValueProps.Length : 0) + 1 + f.AlignRows.Select((_, i) => 2 + (Message(f, i) != null ? 1 : 0)).Sum() + 1;

    /// <summary>Draws the rows; true when the feature was changed (it is then worked out again by the dialog).</summary>
    public static bool Draw(Workbench wb, Layout l, FeatureEditSession session, MoveFeature f, string id)
    {
        var ui = wb.Ui; var t = ui.Theme;
        if (_for != f.Id) { Closed(); _for = f.Id; }
        // A selection input made active (the Bodies box) took the view's clicks back.
        if (wb.RowPick == null && (Waiting != null || OriginMode) && wb.Props.ActiveSelectionProp != null) { Waiting = null; OriginMode = false; }
        bool changed = false;

        // ---- the two small buttons ----
        var tools = l.Row();
        const float gap = 4;
        float half = (tools.W - gap - (f.OriginSet ? tools.H + gap : 0)) / 2;
        var valuesR = new Rect(tools.X, tools.Y, half, tools.H);
        var originR = new Rect(valuesR.Right + gap, tools.Y, half, tools.H);
        Drawn["values"] = valuesR; Drawn["origin"] = originR;
        if (ui.Button(valuesR, "Values", ValuesOpen ? "chevron_down" : "chevron_right", selected: ValuesOpen, tooltip: "The distances and angles as numbers, to type. Dragging the handles in the view changes them whether they are shown or not.", idOverride: id + ":values"))
            ValuesOpen = !ValuesOpen;
        if (ui.Button(originR, "Origin", "point", selected: OriginMode, tooltip: "Move the origin: the point the handles sit at and the angles turn about. While this is down, drag the handles to move it (the bodies stay still), or click a corner, a hole, an edge or a face to put it there.", idOverride: id + ":origin"))
        {
            OriginMode = !OriginMode; Waiting = null;
            wb.SetRowPick(OriginMode ? (item, far) => TakePick(wb, session, f, item, far) : null);
        }
        if (f.OriginSet)
        {
            var resetR = new Rect(originR.Right + gap, tools.Y, tools.H, tools.H);
            Drawn["reset"] = resetR;
            if (ui.IconButton(resetR, "home", "Put the origin back at the centre of the bodies", id: id + ":reset"))
            {
                SetOrigin(wb, f, null);
                changed = true;
            }
        }
        if (ValuesOpen)
            foreach (var name in ValueProps)
                if (session.Rna.Find(name) is { } p) changed |= wb.Props.Draw(l, f, p, id);

        // ---- the Align list ----
        l.Label(f.AlignRows.Count == 0 ? "Align: nothing lined up" : "Align (taken in order)", t.TextDim, FontSize.Small);
        for (int i = 0; i < f.AlignRows.Count; i++)
        {
            var row = f.AlignRows[i];
            var state = f.Solved is { } s && i < s.States.Count ? s.States[i] : null;
            bool both = row.Moving != null && row.Fixed != null;
            var head = l.Row();
            const float number = 20, cross = 22, flipW = 46, gapW = 64;
            bool gapBox = row.Kind == AlignKind.FaceToFace;
            ui.Label(new Rect(head.X, head.Y, number, head.H), (i + 1).ToString(), t.TextDim, HAlign.Center);
            // A tick when the row holds, a warning mark when it does not.
            var mark = new Rect(head.X + number, head.CenterY - 8, 16, 16);
            if (both && state != null) Icons.Draw(ui.P, state.Met ? "check" : state.Lost ? "error" : "warning", mark, state.Met ? t.Accent : state.Lost ? t.Error : t.Warning);
            var delR = new Rect(head.Right - cross, head.Y, cross, head.H);
            var flipR = new Rect(delR.X - gap - flipW, head.Y, flipW, head.H);
            var gapR = new Rect(flipR.X - gap - gapW, head.Y, gapW, head.H);
            ui.Label(new Rect(mark.Right + 4, head.Y, (gapBox ? gapR.X : row.Kind == AlignKind.PointToPoint ? delR.X : flipR.X) - gap - mark.Right - 4, head.H), MoveAlign.Label(row.Kind));
            // For two flat faces: the gap between them.
            if (gapBox)
            {
                Drawn[$"gap{i}"] = gapR;
                double g = row.Offset;
                if (ui.NumberField(gapR, $"{id}:gap{i}", ref g, NumberFormat.Length(wb.Session.Doc.DisplayLengthUnit), "gap", liveDelay: wb.Props.LiveDelay) && g != row.Offset) { row.Offset = g; changed = true; }
            }
            if (row.Kind != AlignKind.PointToPoint)
            {
                Drawn[$"flip{i}"] = flipR;
                var tip = row.Kind == AlignKind.FaceToFace ? "Flush: the two faces level and facing the same way, instead of against each other" : "The other way round on the axis";
                if (ui.Button(flipR, "Flip", selected: row.Flip, tooltip: tip, idOverride: $"{id}:flip{i}")) { row.Flip = !row.Flip; changed = true; }
            }
            Drawn[$"del{i}"] = delR;
            if (ui.IconButton(delR, "close", "Take this row out", id: $"{id}:del{i}"))
            {
                f.AlignRows.RemoveAt(i);
                Hints.Clear(); Stop(wb);
                return true;
            }
            // The two picks.
            var picks = l.Row();
            float pickW = (picks.W - number - gap) / 2;
            float x = picks.X + number;
            for (int side = 0; side < 2; side++)
            {
                var r = new Rect(x, picks.Y, pickW, picks.H);
                Drawn[$"pick{i}{(side == 0 ? "a" : "b")}"] = r;
                var pick = side == 0 ? row.Moving : row.Fixed;
                bool waiting = Waiting == (i, side);
                var text = pick != null ? (side == 0 ? "Moves: " : "Stays: ") + What(wb, f, row, pick) : waiting ? (side == 0 ? "Click moving body" : "Click what stays") : side == 0 ? "Pick (moves)" : "Pick (stays)";
                var uid = ui.Id($"{id}:pick{i}:{side}");
                var (hov, _, clicked) = ui.Behavior(uid, r);
                ui.P.FillRoundRect(r, t.Rounding, waiting ? t.Accent : hov ? t.ButtonHover : t.Button);
                ui.P.StrokeRoundRect(r, t.Rounding, 1, waiting ? t.Accent : t.ButtonBorder);
                ui.P.TextIn(ui.P.Fit(text, r.W - 10, FontSize.Small), r.Inset(5, 0), waiting ? t.TextOnAccent : pick == null ? t.TextDim : t.Text, HAlign.Left, FontSize.Small);
                ui.SetTooltip(uid, side == 0 ? "Click, then pick on the body being moved: " + Wanted(row.Kind) : "Click, then pick on a body that stays: " + Wanted(row.Kind), r);
                if (clicked) { if (waiting) Stop(wb); else Wait(wb, session, f, i, side); }
                x += pickW + gap;
            }
            if (Message(f, i) is { } msg)
            {
                var m = l.Row();
                bool hint = Hints.ContainsKey(i);
                ui.P.TextIn(ui.P.Fit(msg, m.W - number, FontSize.Small), new Rect(m.X + number, m.Y, m.W - number, m.H), hint ? t.TextDim : state?.Lost == true ? t.Error : t.Warning, HAlign.Left, FontSize.Small);
            }
        }
        var add = l.Row();
        Drawn["add"] = add;
        if (ui.Button(add, "Add", "plus", tooltip: "Line something of the moving body up with something that stays", idOverride: id + ":add"))
        {
            var entries = new List<MenuEntry>
            {
                new("Face to Face", () => Add(wb, session, f, AlignKind.FaceToFace), "plane"),
                new("Hole to Hole (axis to axis)", () => Add(wb, session, f, AlignKind.HoleToHole), "axis"),
                new("Point to Point", () => Add(wb, session, f, AlignKind.PointToPoint), "point"),
            };
            ui.OpenMenu(id + ":addmenu", new Vec2f(add.X, add.Bottom), entries, minWidth: add.W);
        }
        return changed;
    }

    private static string Wanted(AlignKind k) => k switch
    {
        AlignKind.FaceToFace => "a flat face (or, for both, a round one)",
        AlignKind.HoleToHole => "a hole, a round face, a round edge or a straight edge",
        _ => "a corner (click an edge near its end), the middle of an edge, a round edge's centre, or a face",
    };

    /// <summary>A pick in a few letters for its box: what it is.</summary>
    private static string What(Workbench wb, MoveFeature f, MoveAlign row, AlignPick pick)
    {
        if (pick.Topo is not { } topo) return pick.Spec ?? "?";
        if (row.Kind == AlignKind.PointToPoint)
            return topo.Kind == TopoKind.Face ? "face centre" : pick.At == AlignAt.Middle ? "edge middle" : "corner";
        try
        {
            var body = wb.Session.InputState.Body(pick.Body);
            if (body == null) return "lost";
            var mesh = body.Mesh(wb.Session.Kernel, wb.Session.Evaluator.Tessellation);
            int idx = TopoResolver.Resolve(mesh, topo);
            if (idx < 0) return "lost";
            if (topo.Kind == TopoKind.Edge) return mesh.Edges[idx].Kind is CurveKind.Circle or CurveKind.Ellipse ? "round edge" : "edge";
            return mesh.Faces[idx].Kind == SurfaceKind.Plane ? "flat face" : mesh.Faces[idx].Kind is SurfaceKind.Cylinder or SurfaceKind.Cone ? "round face" : "face";
        }
        catch (Kernel.KernelException) { return "?"; }
    }

    /// <summary>Adds a row of a kind; its first pick is then waiting.</summary>
    public static void Add(Workbench wb, FeatureEditSession session, MoveFeature f, AlignKind kind)
    {
        f.AlignRows.Add(new MoveAlign { Kind = kind });
        Hints.Clear();
        Wait(wb, session, f, f.AlignRows.Count - 1, 0);
        wb.RequestRedraw();
    }

    private static void Wait(Workbench wb, FeatureEditSession session, MoveFeature f, int row, int side)
    {
        Waiting = (row, side); OriginMode = false;
        wb.SetRowPick((item, far) => TakePick(wb, session, f, item, far));
    }

    private static void Stop(Workbench wb) { Waiting = null; OriginMode = false; wb.SetRowPick(null); }

    /// <summary>A context to look the feature's inputs up in, as they are before it.</summary>
    private static EvalContext Before(Workbench wb, MoveFeature f)
    {
        var s = wb.Session;
        return new EvalContext(s.Kernel, s.Doc, s.InputState, f, s.Result?.Parameters ?? ParameterTable.Build(s.Doc), s.Evaluator.Tessellation);
    }

    /// <summary>
    /// A click in the view on a face or an edge while a pick box (or the Origin button) is waiting.
    /// <paramref name="far"/> tells how many pixels a world point is from the click.
    /// </summary>
    public static void TakePick(Workbench wb, FeatureEditSession session, MoveFeature f, SelItem item, Func<Vec3d, double> far)
    {
        if (item.Topo is not { } topo || item.Kind is not (SelKind.Face or SelKind.Edge)) return;
        var s = wb.Session;
        var whole = f.Solved?.Transform ?? Mat4d.Identity;
        // Whose face it is: a body this move moves (shown where the move put it), a copy the move made, or a body
        // that stays. The pick is kept on the body as it is before the move.
        int copyOf = CopyIndex(f, item.Key);
        bool moves = f.Bodies.Contains(item.Key) || copyOf >= 0;
        bool shownMoved = copyOf >= 0 || (f.Bodies.Contains(item.Key) && !f.Copy);
        string key = copyOf >= 0 ? f.Bodies[copyOf] : item.Key;
        var before = s.InputState.Body(key);
        if (before == null) return;
        if (shownMoved)
        {
            // Back to the same face of the body before the move: its remembered point and direction taken back
            // through the move (in the body's component's coordinates), and found on that body.
            var w = EvalContext.ComponentToWorld(s.Doc, s.InputState, before.ComponentId);
            var back = (w.Inverse() * whole * w).Inverse();
            var mesh = before.Mesh(s.Kernel, s.Evaluator.Tessellation);
            var asked = new TopoRef(topo.Kind, topo.Index, back.TransformPoint(topo.Hint), back.TransformVector(topo.HintDir));
            int idx = TopoResolver.Resolve(mesh, asked);
            if (idx < 0) return;
            topo = topo.Kind == TopoKind.Face ? TopoRef.Face(mesh, idx) : TopoRef.Edge(mesh, idx);
        }
        var ctx = Before(wb, f);
        // Where the click was on a straight edge: its nearer end, or its middle.
        AlignAt At(AlignKind kind)
        {
            if (kind != AlignKind.PointToPoint || topo.Kind != TopoKind.Edge) return AlignAt.Middle;
            var best = AlignAt.Middle; double bestD = double.MaxValue;
            foreach (var at in new[] { AlignAt.Middle, AlignAt.Start, AlignAt.End })
            {
                if (AlignGeometry.Resolve(ctx, new AlignPick { Body = key, Topo = topo, At = at }, AlignKind.PointToPoint, out _) is not { } e) continue;
                var d = far(shownMoved ? whole.TransformPoint(e.Point) : e.Point);
                if (d < bestD - 1e-9) { bestD = d; best = at; }
            }
            return best;
        }
        try
        {
            if (OriginMode)
            {
                // The origin on the picked thing: kept as the point before the move that the move brings there.
                var pick = new AlignPick { Body = key, Topo = topo, At = At(AlignKind.PointToPoint) };
                if (AlignGeometry.Resolve(ctx, pick, AlignKind.PointToPoint, out _) is not { } e) return;
                SetOrigin(wb, f, shownMoved ? e.Point : whole.Inverse().TransformPoint(e.Point));
                Stop(wb);
                session.Preview();
                return;
            }
            if (Waiting is not { } slot || slot.Row >= f.AlignRows.Count) { Stop(wb); return; }
            var row = f.AlignRows[slot.Row];
            if (slot.Side == 0 && !moves) { Hints[slot.Row] = "Pick on the body being moved."; return; }
            if (slot.Side == 1 && moves) { Hints[slot.Row] = "Pick on a body that stays."; return; }
            var made = new AlignPick { Body = key, Topo = topo, At = At(row.Kind) };
            if (AlignGeometry.Resolve(ctx, made, row.Kind, out var problem) is not { } elem)
            {
                Hints[slot.Row] = Sentence(problem ?? "that does not suit this row");
                return;
            }
            // (Two picks of a row must be of a kind: two flat faces, or two round ones.)
            var other = slot.Side == 0 ? row.Fixed : row.Moving;
            if (other != null && AlignGeometry.Resolve(ctx, other, row.Kind, out _) is { } oe && oe.Shape != elem.Shape)
            {
                Hints[slot.Row] = oe.Shape == AlignShape.Plane ? "The other pick is flat: pick a flat face." : "The other pick is round: pick a round face.";
                return;
            }
            Hints.Remove(slot.Row);
            if (slot.Side == 0) row.Moving = made; else row.Fixed = made;
            // On to the row's other pick if it is still empty.
            if (slot.Side == 0 && row.Fixed == null) Wait(wb, session, f, slot.Row, 1);
            else if (slot.Side == 1 && row.Moving == null) Wait(wb, session, f, slot.Row, 0);
            else Stop(wb);
            session.Preview();
        }
        catch (FeatureException ex) { if (Waiting is { } w2) Hints[w2.Row] = Sentence(ex.Message); }
    }

    private static string Sentence(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..] + (s.EndsWith('.') ? "" : ".");

    /// <summary>Which of the move's bodies a copy made by it is of ("&lt;feature id&gt;.&lt;n&gt;"), or -1.</summary>
    private static int CopyIndex(MoveFeature f, string key)
    {
        if (!f.Copy || !key.StartsWith(f.Id + ".", StringComparison.Ordinal)) return -1;
        return int.TryParse(key[(f.Id.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < f.Bodies.Count ? n : -1;
    }

    /// <summary>
    /// Puts the origin at a world point (as before the move), or back at the bodies' centre (null), and changes the
    /// distances by what keeps the bodies exactly where they are: turning about another point shifts them, and the
    /// shift is taken out again.
    /// </summary>
    public static void SetOrigin(Workbench wb, MoveFeature f, Vec3d? to)
    {
        var ctx = Before(wb, f);
        Vec3d old, now;
        try { old = f.Pivot ?? f.DefaultPivot(ctx); now = to ?? f.DefaultPivot(ctx); }
        catch (FeatureException) { return; }
        static double Val(Core.Expressions.Expr e) => double.IsNaN(e.Value) ? 0 : e.Value;
        var turn = MoveFeature.FreeRotation(Val(f.Rx), Val(f.Ry), Val(f.Rz));
        // With rows the turn is about the origin where the rows have put it.
        var rows = f.Solved?.Rows ?? Mat4d.Identity;
        var d = rows.TransformPoint(old) - rows.TransformPoint(now);
        var shift = d - turn.Rotate(d);
        if (shift.Length > 1e-9)
        {
            f.Dx = WithMm(f.Dx, Val(f.Dx) + shift.X); f.Dy = WithMm(f.Dy, Val(f.Dy) + shift.Y); f.Dz = WithMm(f.Dz, Val(f.Dz) + shift.Z);
        }
        f.Pivot = to; f.OriginSet = to != null;
    }

    private static Core.Expressions.Expr WithMm(Core.Expressions.Expr e, double mm)
    {
        var r = Math.Round(mm, 6);
        if (r == 0) r = 0;
        var ne = e.WithText(r.ToString("0.######", CultureInfo.InvariantCulture) + " mm");
        ne.Value = mm;
        return ne;
    }
}
