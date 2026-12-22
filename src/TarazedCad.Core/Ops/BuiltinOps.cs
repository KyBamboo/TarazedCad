using TarazedCad.Core.Data;
using TarazedCad.Core.Eval;
using TarazedCad.Core.Features;
using TarazedCad.Core.IO;
using TarazedCad.Core.Rna;
using TarazedCad.Core.Serialization;
using TarazedCad.Core.Session;
using TarazedCad.Geometry;
using TarazedCad.Imaging;
using TarazedCad.Kernel;
using TarazedCad.Mathematics;
using TarazedCad.Util;

namespace TarazedCad.Core.Ops;

// The core command set: files, undo and history, timeline edits, parameters, bodies and components, import/export,
// inspection and selection. Each class is one operator (see Operator.cs); scripts call them as ops.<id>(...).
// Lengths are in mm and angles in radians unless a property says otherwise.

// ============================== files ==============================

/// <summary>Asks before an operator replaces a design with unsaved changes (interactive sessions only).</summary>
public static class DiscardGuard
{
    /// <summary>True when the design is saved, there is no interface to ask, or the user agrees to <paramref name="then"/>.</summary>
    public static bool Allows(OpContext ctx, string then) =>
        !ctx.Session.IsDirty || ctx.Session.Ui is not { } ui ||
        ui.Confirm("TarazedCad", $"Discard the unsaved changes to \"{(ctx.Doc.Name.Length > 0 ? ctx.Doc.Name : "Untitled")}\" and {then}?", "Discard");
}

[Operator("wm.new", "New Design", Description = "Start a new, empty design.", Icon = "new", Flags = OpFlags.Register, Shortcut = "Ctrl+N")]
public sealed class NewDesignOp : Operator
{
    public override OpStatus Execute(OpContext ctx)
    {
        // In a window with tabs a new design is a new tab: nothing is replaced, so nothing has to be asked.
        if (ctx.Session.Documents is { } tabs) { tabs.NewTab(); return OpStatus.Finished; }
        if (!DiscardGuard.Allows(ctx, "start a new design")) return OpStatus.Cancelled;
        ctx.Session.New();
        return OpStatus.Finished;
    }
}

[Operator("wm.open", "Open...", Description = "Open an TarazedCad design (.apx).", Icon = "open", Flags = OpFlags.Register, Shortcut = "Ctrl+O")]
public sealed class OpenDesignOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";

    // The usual Invoke pattern for file commands: ask for the path only when none was given, then do exactly what a
    // script would (Execute), so menu use and scripted use cannot drift apart.
    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Open Design", false, new[] { ("TarazedCad design", "*.apx"), ("STEP", "*.step;*.stp"), ("glTF", "*.glb;*.gltf"), ("Mesh", "*.stl;*.obj"), ("DXF drawing", "*.dxf"), ("KiCad board", "*.kicad_pcb") });
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (!File.Exists(FilePath)) return Fail(ctx, $"File not found: {FilePath}");
        var ext = Path.GetExtension(FilePath).ToLowerInvariant();
        bool exchange = ext is ".step" or ".stp" or ".stl" or ".obj" or ".glb" or ".gltf" or ".dxf" or ".kicad_pcb";
        if (ctx.Session.Documents is { } tabs) return OpenInTab(ctx, tabs, exchange);
        if (!DiscardGuard.Allows(ctx, $"open {Path.GetFileName(FilePath)}")) return OpStatus.Cancelled;
        if (exchange)
        {
            // Opening an exchange file starts a new design containing it (Fusion "Open" of a STEP).
            // The nested call records its own undo step and journal line (wm.open has no Undo flag).
            ctx.Session.New();
            ctx.Doc.Name = Path.GetFileNameWithoutExtension(FilePath);
            return ctx.Session.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = FilePath });
        }
        ctx.Session.Open(FilePath);
        ctx.Report(ReportLevel.Info, $"Opened {Path.GetFileName(FilePath)}");
        return OpStatus.Finished;
    }

    /// <summary>
    /// Opening in a window with tabs: a file that is open already comes to the front; otherwise it opens in a new tab,
    /// or in the tab in front when that is a new design nobody has touched. Nothing is replaced, so nothing is asked.
    /// </summary>
    private OpStatus OpenInTab(OpContext ctx, DocumentSet tabs, bool exchange)
    {
        if (tabs.FindByPath(FilePath) is { } open)
        {
            tabs.Activate(open);
            open.Session.Report(ReportLevel.Info, $"{Path.GetFileName(FilePath)} is already open: here it is.");
            return OpStatus.Finished;
        }
        var doc = tabs.TargetForOpen(out bool isNew);
        var s = doc.Session;
        if (exchange)
        {
            // An exchange file becomes a new design that contains it. The insert runs in the tab in front, as every
            // command a user starts does.
            tabs.Activate(doc);
            s.Doc.Name = Path.GetFileNameWithoutExtension(FilePath);
            var inserted = s.Call("insert.file", new Dictionary<string, object?> { ["file_path"] = FilePath });
            // A file that could not be read leaves no empty tab behind.
            if (inserted != OpStatus.Finished && isNew && s.Doc.Features.Count == 0) tabs.Close(doc, discard: true);
            return inserted;
        }
        try { s.Open(FilePath); }
        catch
        {
            // A file that cannot be read leaves no empty tab behind; the error is reported as for any failed command.
            if (isNew) tabs.Abandon(doc);
            throw;
        }
        tabs.Activate(doc);
        s.Report(ReportLevel.Info, $"Opened {Path.GetFileName(FilePath)}");
        return OpStatus.Finished;
    }
}

[Operator("wm.save", "Save", Description = "Save the design; each save records a version.", Icon = "save", Flags = OpFlags.Register, Shortcut = "Ctrl+S")]
public sealed class SaveDesignOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Version Comment")] public string Comment { get; set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath)) FilePath = ctx.Session.FilePath ?? "";
        // In a window with a library, a design that was never saved goes into it by name (Execute): no chooser.
        if (string.IsNullOrEmpty(FilePath) && ctx.Session.Documents?.Library == null)
        {
            var p = ctx.Ui?.PickFile("Save Design", true, new[] { ("TarazedCad design", "*.apx") }, ctx.Doc.Name + ApxArchive.Extension);
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        var path = string.IsNullOrEmpty(FilePath) ? ctx.Session.FilePath : FilePath;
        var set = ctx.Session.Documents;
        bool byName = false;
        // A design with no file yet, in a window with a library: <library>/<current folder>/<name>.apx, the name made
        // safe for a file and numbered when it is taken (" 2", " 3").
        if (string.IsNullOrEmpty(path) && set?.Library is { } lib)
        {
            path = lib.NewDesignPath(set.LibraryFolder, ctx.Doc.Name.Length > 0 ? ctx.Doc.Name : "Untitled");
            byName = true;
        }
        if (string.IsNullOrEmpty(path)) return Fail(ctx, "Choose a file name (wm.save_as).");
        if (!path.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase)) path += ApxArchive.Extension;
        var v = ctx.Session.Save(path, string.IsNullOrWhiteSpace(Comment) ? null : Comment);
        if (set?.Library is { } l && l.RelativeOf(path) is { } rel)
        {
            set.UseLibrary();
            var folder = Library.FolderOf(rel);
            ctx.Report(ReportLevel.Info, byName
                ? $"Saved {Path.GetFileName(path)} in the library{(folder.Length > 0 ? $", in {folder}" : "")} ({v.Version})"
                : $"Saved {Path.GetFileName(path)} ({v.Version})");
        }
        else ctx.Report(ReportLevel.Info, $"Saved {Path.GetFileName(path)} ({v.Version})");
        return OpStatus.Finished;
    }
}

[Operator("wm.save_as", "Save As...", Icon = "save", Flags = OpFlags.Register, Shortcut = "Ctrl+Shift+S")]
public sealed class SaveAsOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        // In a window with a library, Save As is Save a Copy in Library: a name typed in the Library panel, no dialog.
        // (Save Outside Library... is the command with the system's file chooser.)
        if (ctx.Session.Documents is { Library: not null } set && set.Of(ctx.Session) is { } doc && set.AskCopyName(doc)) return OpStatus.Finished;
        var p = ctx.Ui?.PickFile("Save Design As", true, new[] { ("TarazedCad design", "*.apx") }, ctx.Doc.Name + ApxArchive.Extension);
        if (p == null) return OpStatus.Cancelled;
        FilePath = p;
        return Execute(ctx);
    }
    // Save As always asks (unlike Save), then hands over to wm.save with the chosen path.
    public override OpStatus Execute(OpContext ctx) =>
        string.IsNullOrEmpty(FilePath) ? Fail(ctx, "No file path.") : ctx.Session.Call("wm.save", new Dictionary<string, object?> { ["file_path"] = FilePath });
}

// ============================== undo & history ==============================

// Undo, redo and jumping must not themselves be recorded as undo steps or journaled, hence OpFlags.None.
[Operator("ed.undo", "Undo", Icon = "undo", Flags = OpFlags.None, Shortcut = "Ctrl+Z")]
public sealed class UndoOp : Operator
{
    public override bool Poll(OpContext ctx) => ctx.Session.CanUndo || ctx.Session.ActiveEdit != null;
    public override OpStatus Execute(OpContext ctx) => ctx.Session.UndoStep() ? OpStatus.Finished : OpStatus.Cancelled;
}

[Operator("ed.redo", "Redo", Icon = "redo", Flags = OpFlags.None, Shortcut = "Ctrl+Y")]
public sealed class RedoOp : Operator
{
    public override bool Poll(OpContext ctx) => ctx.Session.CanRedo;
    public override OpStatus Execute(OpContext ctx) => ctx.Session.RedoStep() ? OpStatus.Finished : OpStatus.Cancelled;
}

[Operator("ed.undo_history", "Undo History", Description = "Jump to an undo step.", Icon = "history", Flags = OpFlags.None)]
public sealed class UndoHistoryOp : Operator
{
    [Prop("Step")] public int Index { get; set; }
    public override OpStatus Execute(OpContext ctx) => ctx.Session.UndoJump(Index) ? OpStatus.Finished : OpStatus.Cancelled;
}

[Operator("ed.repeat_last", "Repeat Last", Icon = "repeat", Flags = OpFlags.None, Shortcut = "Shift+R")]
public sealed class RepeatLastOp : Operator
{
    public override bool Poll(OpContext ctx) => ctx.Session.LastCall != null;
    public override OpStatus Execute(OpContext ctx)
    {
        var last = ctx.Session.LastCall!;
        // Re-run with the current selection: drop recorded selection-type inputs.
        var args = last.Args.Where(kv => kv.Value is not System.Collections.IList).ToDictionary(kv => kv.Key, kv => kv.Value);
        // The name is dropped too, so the repeat gets its own default name (Extrude2 rather than a second Extrude1).
        args.Remove("name");
        return ctx.Session.Call(last.IdName, args);
    }
}

[Operator("history.restore", "Restore State", Description = "Restore any recorded state of the design (non-destructive).", Icon = "history", Flags = OpFlags.Register)]
public sealed class HistoryRestoreOp : Operator
{
    [Prop("State Id")] public long Id { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        ctx.Session.RestoreHistory(Id);
        ctx.Report(ReportLevel.Info, $"Restored state #{Id}");
        return OpStatus.Finished;
    }
}

[Operator("history.mark_version", "Mark Version", Description = "Name the current state as a version.", Icon = "version", Flags = OpFlags.Register)]
public sealed class MarkVersionOp : Operator
{
    [Prop("Comment")] public string Comment { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var e = ctx.Session.History.MarkVersion(Comment);
        ctx.Report(ReportLevel.Info, $"Marked {e.Version}");
        return OpStatus.Finished;
    }
}

// ============================== timeline ==============================

[Operator("timeline.edit_feature", "Edit Feature", Description = "Open the feature's dialog (rolls the timeline back to it).", Icon = "edit", Flags = OpFlags.None)]
public sealed class EditFeatureOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        var f = ctx.Doc.FindFeature(Feature) ?? ctx.Doc.Features.FirstOrDefault(x => string.Equals(x.Name, Feature, StringComparison.OrdinalIgnoreCase));
        if (f == null) return Fail(ctx, "Feature not found.");
        if (f is RetiredFeature r) return Fail(ctx, $"{f.Name} cannot be edited. {r.Reason}");
        if (f is SketchFeature) return ctx.Session.Call("sketch.edit", new Dictionary<string, object?> { ["sketch"] = f.Id });
        if (ctx.Ui == null) return Fail(ctx, "Use timeline.set_property in scripts.");
        // Opening the dialog is not an edit (no undo flag); the dialog records the undo step when OK is pressed.
        ctx.Session.BeginFeatureEdit(f, isNew: false);
        return OpStatus.Finished;
    }
    public override OpStatus Execute(OpContext ctx) => Invoke(ctx, null);
}

[Operator("timeline.set_property", "Set Feature Property", Description = "Change a feature input and recompute.", Icon = "edit")]
public sealed class SetFeaturePropertyOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    [Prop("Property")] public string Property { get; set; } = "";
    [Prop("Value")] public string Value { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var f = FindByIdOrName(ctx.Doc, Feature);
        if (f == null) return Fail(ctx, $"No feature '{Feature}'.");
        // Property by script identifier or C# name; the value text is converted like any console argument.
        // Feature.OnInputs before and after, as a dialog does on opening and on a change: a Combine that follows a
        // pattern sees its tool list changed by hand.
        // The feature of the open dialog: changed as the dialog changes it (its preview, worked out apart from the
        // window where the window asks for that, and its OnInputs).
        if (ctx.Session.ActiveEdit is { IsOpen: true } edit && ReferenceEquals(edit.Feature, f))
        {
            RnaStruct.For(f.GetType()).Get(Property).Set(f, Value);
            edit.Preview();
            return OpStatus.Finished;
        }
        EvalState? before = null;
        ctx.Session.Result?.Before.TryGetValue(f.Id, out before);
        if (before != null) f.OnInputs(ctx.Doc, before, InputsEvent.Opened);
        RnaStruct.For(f.GetType()).Get(Property).Set(f, Value);
        if (before != null) f.OnInputs(ctx.Doc, before, InputsEvent.Changed);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
    public override string UndoLabel => $"Edit {Feature}";
    internal static Feature? FindByIdOrName(Document doc, string key) =>
        doc.FindFeature(key) ?? doc.Features.FirstOrDefault(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase));
}

[Operator("timeline.delete_feature", "Delete Feature", Icon = "delete")]
public sealed class DeleteFeatureOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var f = SetFeaturePropertyOp.FindByIdOrName(ctx.Doc, Feature);
        if (f == null) return Fail(ctx, "Feature not found.");
        if (ctx.Session.ActiveSketchId == f.Id) { ctx.Session.ActiveSketchId = null; ctx.Ui?.ExitSketch(); }
        // Downstream features that used it are kept; the recompute marks them with errors, reported below.
        ctx.Doc.RemoveFeature(f.Id);
        // An inserted file, board or hardware takes the components it made along.
        ComponentTree.RemoveOwnedBy(ctx.Doc, f);
        ctx.Session.Recompute();
        var broken = ctx.Doc.Features.Count(x => x.Health == FeatureHealth.Error);
        if (broken > 0) ctx.Report(ReportLevel.Warning, $"Deleted {f.Name}; {broken} feature(s) now have errors.");
        return OpStatus.Finished;
    }
}

[Operator("timeline.suppress", "Suppress Feature", Description = "Skip a feature without deleting it.", Icon = "suppress")]
public sealed class SuppressFeatureOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    [Prop("Suppress")] public bool Suppress { get; set; } = true;
    public override OpStatus Execute(OpContext ctx)
    {
        var f = SetFeaturePropertyOp.FindByIdOrName(ctx.Doc, Feature);
        if (f == null) return Fail(ctx, "Feature not found.");
        f.Suppressed = Suppress;
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

[Operator("timeline.move_marker", "Move Timeline Marker", Description = "Roll the design back or forward in the timeline.", Icon = "marker")]
public sealed class MoveMarkerOp : Operator
{
    /// <summary>Number of active features; -1 or ≥ count rolls to the end.</summary>
    [Prop("Position")] public int Position { get; set; } = -1;
    public override OpStatus Execute(OpContext ctx)
    {
        ctx.Doc.Marker = Position < 0 || Position >= ctx.Doc.Features.Count ? -1 : Position;
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Move Marker";
}

[Operator("timeline.reorder", "Reorder Feature", Description = "Move a feature to another timeline position.", Icon = "reorder")]
public sealed class ReorderFeatureOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    [Prop("Index")] public int Index { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var doc = ctx.Doc;
        var i = doc.IndexOf(Feature);
        if (i < 0) return Fail(ctx, "Feature not found.");
        var f = doc.Features[i];
        // A feature stays in its own lane of the timeline (the design's, or an add-on workspace's).
        var (laneStart, laneCount) = doc.LaneRange(f.Lane);
        var target = Math.Clamp(Index, laneStart, laneStart + laneCount - 1);
        // A feature cannot move before features it references (e.g. an extrude before its sketch, a fillet before
        // the feature that made its body). Moving earlier checks the features it would jump over; moving later
        // checks whether any of those reference it.
        var refs = ReferencedIds(f);
        for (int k = target; k < i; k++)
            if (refs.Contains(doc.Features[k].Id)) return Fail(ctx, $"{f.Name} depends on {doc.Features[k].Name}.");
        for (int k = i + 1; k <= target; k++)
            if (ReferencedIds(doc.Features[k]).Contains(f.Id)) return Fail(ctx, $"{doc.Features[k].Name} depends on {f.Name}.");
        doc.Features.RemoveAt(i);
        doc.Features.Insert(target, f);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }

    /// <summary>
    /// Feature ids a feature's inputs may refer to. The test is textual, over every string in its serialised inputs:
    /// a string can be a feature id itself (sketch, plane), or a body key made of '/'-separated parts "&lt;feature
    /// id&gt;.&lt;n&gt;" (the body a feature made, then the pieces later features split off), whose features all count.
    /// Strings that are not ids add ids nobody has, which is harmless.
    /// </summary>
    private static HashSet<string> ReferencedIds(Feature f)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using var json = System.Text.Json.JsonDocument.Parse(Json.Serialize<Feature>(f, compact: true));
        void Walk(System.Text.Json.JsonElement e)
        {
            switch (e.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object: foreach (var p in e.EnumerateObject()) Walk(p.Value); break;
                case System.Text.Json.JsonValueKind.Array: foreach (var x in e.EnumerateArray()) Walk(x); break;
                case System.Text.Json.JsonValueKind.String:
                    var s = e.GetString()!;
                    ids.Add(s);
                    foreach (var part in s.Split('/'))
                    {
                        ids.Add(part);
                        var dot = part.IndexOf('.');
                        if (dot > 0) ids.Add(part[..dot]);
                    }
                    break;
            }
        }
        Walk(json.RootElement);
        // Its own id (serialised with it) is not a dependency.
        ids.Remove(f.Id);
        return ids;
    }
}

[Operator("timeline.rename", "Rename Feature", Icon = "rename")]
public sealed class RenameFeatureOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    [Prop("Name")] public string Name { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var f = ctx.Doc.FindFeature(Feature);
        if (f == null || string.IsNullOrWhiteSpace(Name)) return OpStatus.Cancelled;
        f.Name = Name.Trim();
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

// ============================== parameters ==============================

[Operator("param.add", "Add Parameter", Description = "Create a user parameter.", Icon = "param")]
public sealed class AddParamOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Expression")] public string Expression { get; set; } = "10 mm";
    [Prop("Unit")] public UnitKind Unit { get; set; } = UnitKind.Length;
    [Prop("Comment")] public string Comment { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var name = Name.Trim();
        if (!IsValidName(name)) return Fail(ctx, $"'{name}' is not a valid parameter name (letters, digits, underscore; start with a letter).");
        var table = ParameterTable.Build(ctx.Doc);
        if (table.Find(name) != null) return Fail(ctx, $"A parameter named '{name}' already exists.");
        ctx.Doc.Parameters.Add(new UserParameter { Name = name, Expression = Expression, Unit = Unit, Comment = Comment });
        ctx.Session.Recompute();
        var p = ctx.Doc.Parameters[^1];
        if (p.Error != null) ctx.Report(ReportLevel.Warning, $"{name}: {p.Error}");
        return OpStatus.Finished;
    }

    // An identifier the expression parser can read back: letter or underscore first, then letters, digits and
    // underscores; not a unit name ("mm", "in") and not "pi", which the parser would read as those instead.
    internal static bool IsValidName(string n) =>
        n.Length > 0 && (char.IsLetter(n[0]) || n[0] == '_') && n.All(c => char.IsLetterOrDigit(c) || c == '_')
        && !Units.TryGet(n, out _) && !n.Equals("pi", StringComparison.OrdinalIgnoreCase);
}

[Operator("param.set", "Set Parameter", Description = "Change the expression of a user or model parameter.", Icon = "param")]
public sealed class SetParamOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Expression")] public string Expression { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        var doc = ctx.Doc;
        // The parameter table holds both kinds: user parameters (Document.Parameters) and model parameters (d1, d2,
        // ... published by feature inputs and sketch dimensions). A user one is edited in place; a model one is
        // changed at the feature or dimension that owns it.
        var table = ParameterTable.Build(doc);
        if (table.Find(Name) == null) return Fail(ctx, $"No parameter '{Name}'.");
        if (table.WouldCycle(Name, Expression)) return Fail(ctx, $"'{Expression}' would make '{Name}' depend on itself.");
        var user = doc.Parameters.FirstOrDefault(p => string.Equals(p.Name, Name, StringComparison.OrdinalIgnoreCase));
        if (user != null) user.Expression = Expression;
        else if (!SetModelParam(doc, Name, Expression)) return Fail(ctx, $"Parameter '{Name}' cannot be edited.");
        ctx.Session.Recompute();
        var entry = ctx.Session.Result!.Parameters.Find(Name);
        if (entry?.Error != null) ctx.Report(ReportLevel.Warning, $"{Name}: {entry.Error}");
        return OpStatus.Finished;
    }

    public override string UndoLabel => $"Set {Name}";

    /// <summary>Updates the feature property or sketch dimension that owns a model parameter.</summary>
    internal static bool SetModelParam(Document doc, string name, string expression)
    {
        foreach (var f in doc.Features)
        {
            foreach (var p in RnaStruct.For(f.GetType()).Properties)
                if (p.IsExpr && p.Get(f) is Expressions.Expr e && string.Equals(e.ParamName, name, StringComparison.OrdinalIgnoreCase))
                {
                    // Set through reflection directly (not RnaProperty.Set) so no conversion or clamping applies;
                    // WithText keeps the parameter name.
                    p.Info.SetValue(f, e.WithText(expression));
                    return true;
                }
            if (f is SketchFeature sk)
                foreach (var (cid, pname) in sk.DimensionParams)
                    if (string.Equals(pname, name, StringComparison.OrdinalIgnoreCase) && sk.Model.Exists(cid))
                    {
                        if (sk.Model.TryText(cid) is { } text) text.HeightExpression = expression; // text height parameter
                        else sk.Model.Constraint(cid).Expression = expression;
                        return true;
                    }
        }
        return false;
    }
}

[Operator("param.delete", "Delete Parameter", Icon = "delete")]
public sealed class DeleteParamOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var table = ParameterTable.Build(ctx.Doc);
        var users = table.Dependents(Name).ToList();
        if (users.Count > 0) return Fail(ctx, $"'{Name}' is used by {string.Join(", ", users.Select(u => u.Name))}.");
        if (ctx.Doc.Parameters.RemoveAll(p => string.Equals(p.Name, Name, StringComparison.OrdinalIgnoreCase)) == 0) return Fail(ctx, $"No user parameter '{Name}'.");
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

// ============================== bodies & components ==============================

[Operator("body.rename", "Rename Body", Icon = "rename")]
public sealed class RenameBodyOp : Operator
{
    [Prop("Body")] public string Body { get; set; } = "";
    [Prop("Name")] public string Name { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrWhiteSpace(Name)) return OpStatus.Cancelled;
        // The body by its key, or by the name it shows in the Browser ("Body1"); with none given, the selected body.
        // (A script names a part right after making it, so that later lines can say "Bracket" and "Arm".)
        string key = Body.Trim().Length > 0 ? SelectItemOp.ResolveKey(ctx, Body.Trim()) : ctx.Selection.OfKind(SelKind.Body).Select(i => i.Key).FirstOrDefault() ?? "";
        if (!ctx.Session.State.HasBody(key)) return Fail(ctx, Body.Trim().Length > 0 ? $"No body '{Body}'." : "Select the body to rename.");
        ctx.Doc.Meta(key).Name = Name.Trim();
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("body.visibility", "Toggle Visibility", Icon = "eye", Shortcut = "V")]
public sealed class BodyVisibilityOp : Operator
{
    [Prop("Bodies")] public List<string> Bodies { get; set; } = new();
    [Prop("Toggle")] public bool Toggle { get; set; } = true;
    [Prop("Visible")] public bool Visible { get; set; } = true;
    public override OpStatus Execute(OpContext ctx)
    {
        // Bodies named in the call (ids or names), else the selected bodies. Toggle flips each body separately;
        // with toggle=False every body is set to Visible.
        var keys = Bodies.Count > 0 ? Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList() : ctx.Selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        if (keys.Count == 0) return Fail(ctx, "Select bodies.");
        foreach (var k in keys) { var m = ctx.Doc.Meta(k); m.Visible = Toggle ? !m.Visible : Visible; }
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Visibility";
}

[Operator("view.construction", "Construction Visibility", Description = "Show or hide construction planes, axes and points: the named ones (name or id), else all of them (the browser's eye icons).", Icon = "eye")]
public sealed class ConstructionVisibilityOp : Operator
{
    [Prop("Items", Description = "Construction features by name or id; empty = all.")] public List<string> Items { get; set; } = new();
    [Prop("Visible")] public bool Visible { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var doc = ctx.Doc;
        var cons = doc.Features.Where(f => f is ConstructionPlaneFeature or ConstructionAxisFeature or ConstructionPointFeature).ToList();
        var chosen = new List<Feature>();
        foreach (var name in Items)
        {
            var f = cons.FirstOrDefault(c => c.Id == name) ?? cons.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (f == null) return Fail(ctx, $"No construction plane, axis or point '{name}'.");
            chosen.Add(f);
        }
        if (Items.Count == 0) chosen = cons;
        foreach (var f in chosen)
            if (Visible) doc.HiddenItems.Remove(f.Id); else doc.HiddenItems.Add(f.Id);
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => Visible ? "Show Construction" : "Hide Construction";
}

[Operator("body.appearance", "Set Appearance", Description = "Assign a material from the library to bodies.", Icon = "appearance")]
public sealed class BodyAppearanceOp : Operator
{
    [Prop("Bodies")] public List<string> Bodies { get; set; } = new();
    [Prop("Material", Subtype = PropSubtype.Material)] public string Material { get; set; } = "Aluminum - Anodized Black";
    public override OpStatus Execute(OpContext ctx)
    {
        // Named bodies, else the bodies of selected bodies or faces (a face selection paints its whole body), else
        // every body in the design.
        var keys = Bodies.Count > 0 ? Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList() : ctx.Selection.OfKind(SelKind.Body, SelKind.Face).Select(s => s.Key).Distinct().ToList();
        if (keys.Count == 0) keys = ctx.Session.State.Bodies.Select(b => b.Key).ToList();
        if (Rendering.MaterialLibrary.All.All(m => m.Name != Material)) return Fail(ctx, $"Unknown material '{Material}'.");
        // (a plain colour set by body.color goes: the material is shown as itself)
        foreach (var k in keys) { var meta = ctx.Doc.Meta(k); meta.Material = Material; meta.Color = null; }
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
    public override string UndoLabel => "Appearance";
}

[Operator("body.delete", "Delete Bodies", Description = "Remove bodies (adds a Remove feature to the timeline).", Icon = "delete", Shortcut = "Delete")]
public sealed class DeleteBodiesOp : Operator
{
    [Prop("Bodies")] public List<string> Bodies { get; set; } = new();
    public override OpStatus Execute(OpContext ctx)
    {
        // Delete with components selected (in the browser) deletes them.
        if (Bodies.Count == 0 && ctx.Selection.OfKind(SelKind.Component).Any(c => ctx.Doc.FindComponent(c.Key) is { ParentId: not null }))
            return new DeleteComponentOp().Execute(ctx);
        var keys = Bodies.Count > 0 ? Bodies.Select(b => SelectItemOp.ResolveKey(ctx, b)).ToList() : ctx.Selection.OfKind(SelKind.Body).Select(s => s.Key).ToList();
        if (keys.Count == 0) return Fail(ctx, "Select bodies to delete.");
        // Parametric delete: bodies come from features, so deleting one adds a Remove feature at the marker rather
        // than editing the earlier features. Rolling back before it brings the bodies back.
        ctx.Doc.InsertFeature(new RemoveFeature { Bodies = keys });
        ctx.Selection.Clear();
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

/// <summary>
/// Deletes components with everything in them: an inserted file, board or hardware whose components all go is taken out
/// of the timeline; other bodies in them get a Remove feature.
/// </summary>
[Operator("component.delete", "Delete Component", Description = "Delete components with their bodies and the components below them.", Icon = "delete")]
public sealed class DeleteComponentOp : Operator
{
    [Prop("Components", Description = "Component ids or names; empty = the selected components.")] public List<string> Components { get; set; } = new();

    public override bool Poll(OpContext ctx) { PollMessage = "Finish the sketch first."; return ctx.Session.ActiveSketchId == null; }

    public override OpStatus Execute(OpContext ctx)
    {
        var doc = ctx.Doc;
        // Named components (id or name) or the selected ones; the root (no parent) is filtered out.
        var picked = (Components.Count > 0
                ? Components.Select(k => doc.FindComponent(k) ?? doc.Components.FirstOrDefault(c => string.Equals(c.Name, k, StringComparison.OrdinalIgnoreCase)))
                : ctx.Selection.OfKind(SelKind.Component).Select(s => doc.FindComponent(s.Key)))
            .Where(c => c is { ParentId: not null }).Select(c => c!).Distinct().ToList();
        if (picked.Count == 0) return Fail(ctx, "Select the components to delete (the root can't be deleted).");
        // Everything going: the picked components with all their descendants, and the bodies currently in them
        // (noted before any feature is removed, while they still exist in the evaluated state).
        var gone = picked.SelectMany(c => ComponentTree.Subtree(doc, c.Id)).ToHashSet();
        var bodies = ctx.Session.State.Bodies.Where(b => gone.Contains(b.ComponentId)).Select(b => b.Key).ToList();
        // Features all of whose components go are deleted with them; ones that keep some let go of the rest.
        var deleted = new List<Feature>();
        foreach (var f in doc.Features.ToList())
        {
            var owned = f.OwnedComponents().ToList();
            if (owned.Count == 0 || !owned.Any(gone.Contains)) continue;
            if (owned.All(gone.Contains)) { doc.RemoveFeature(f.Id); deleted.Add(f); }
            else f.ReleaseComponents(owned.Where(gone.Contains).ToHashSet());
        }
        // Components no remaining feature fills are removed; ones some feature still fills stay (their bodies are
        // taken out by the Remove feature below).
        var used = ComponentTree.Used(doc);
        ComponentTree.Remove(doc, gone.Where(id => !used.Contains(id)).ToHashSet());
        ctx.Selection.Clear();
        ctx.Session.Recompute();
        // Bodies that survived (made by features that were kept) are removed parametrically, as body.delete does.
        var left = bodies.Where(ctx.Session.State.HasBody).ToList();
        if (left.Count > 0)
        {
            doc.InsertFeature(new RemoveFeature { Bodies = left });
            ctx.Session.Recompute();
        }
        var broken = doc.Features.Count(x => x.Health == FeatureHealth.Error);
        if (broken > 0) ctx.Report(ReportLevel.Warning, $"Deleted {string.Join(", ", picked.Select(c => c.Name))}; {broken} feature(s) now have errors.");
        return OpStatus.Finished;
    }

    public override string UndoLabel => "Delete Component";
}

[Operator("component.rename", "Rename Component", Icon = "rename")]
public sealed class RenameComponentOp : Operator
{
    [Prop("Component")] public string Component { get; set; } = "";
    [Prop("Name")] public string Name { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        // By id (the Browser) or by its shown name (scripts): a name that is not there is said, not passed over.
        var c = ctx.Doc.FindComponent(Component) ?? Assemble.AssemblySolver.FindComponent(ctx.Doc, Component);
        if (c == null) return Component.Length == 0 ? OpStatus.Cancelled : Fail(ctx, $"No component '{Component}'.");
        if (string.IsNullOrWhiteSpace(Name)) return OpStatus.Cancelled;
        c.Name = Name.Trim();
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("component.visibility", "Component Visibility", Icon = "eye")]
public sealed class ComponentVisibilityOp : Operator
{
    [Prop("Component")] public string Component { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        var c = ctx.Doc.FindComponent(Component);
        if (c == null) return OpStatus.Cancelled;
        c.Visible = !c.Visible;
        ctx.Session.Ui?.Redraw();
        return OpStatus.Finished;
    }
}

[Operator("component.new", "New Component", Description = "Create an empty component; new features will add bodies to the active component.", Icon = "component")]
public sealed class NewComponentOp : Operator
{
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Parent")] public string Parent { get; set; } = "root";
    public override OpStatus Execute(OpContext ctx)
    {
        var parent = ctx.Doc.FindComponent(Parent) ?? ctx.Doc.Root;
        var c = new ComponentData { Id = IdGen.New("c"), Name = string.IsNullOrWhiteSpace(Name) ? ctx.Doc.NextName("Component") : Name, ParentId = parent.Id };
        ctx.Doc.Components.Add(c);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

[Operator("component.move", "Move Component", Description = "Reposition a component occurrence (translation in mm, rotation about its Z axis).", Icon = "move")]
public sealed class MoveComponentOp : Operator
{
    [Prop("Component")] public string Component { get; set; } = "";
    [Prop("X", Subtype = PropSubtype.Distance)] public double X { get; set; }
    [Prop("Y", Subtype = PropSubtype.Distance)] public double Y { get; set; }
    [Prop("Z", Subtype = PropSubtype.Distance)] public double Z { get; set; }
    [Prop("Angle", Subtype = PropSubtype.Angle)] public double Angle { get; set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var c = ctx.Doc.FindComponent(Component);
        if (c == null || c.ParentId == null) return Fail(ctx, "Select a (non-root) component.");
        // Column-vector order, read right to left: first turn by Angle (radians) about the component's own Z axis
        // through its own origin, then apply the existing placement, then shift by (X, Y, Z) mm in the parent's
        // coordinates. Relative move: the values add to where the component already is.
        c.Transform = Mat4d.Translate(X, Y, Z) * c.Transform * Mat4d.Rotate(Vec3d.UnitZ, Angle);
        ctx.Session.Recompute();
        return OpStatus.Finished;
    }
}

// ============================== insert / export ==============================

[Operator("insert.file", "Insert File...", Description = "Insert a STEP, glTF, STL or OBJ file into the design, a DXF drawing as a sketch, or a KiCad board (.kicad_pcb).", Icon = "import", Shortcut = "Ctrl+I")]
public sealed class InsertFileOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Mesh Units")] public string MeshUnit { get; set; } = "mm";

    public override bool Poll(OpContext ctx) { PollMessage = "Finish the sketch first."; return ctx.Session.ActiveSketchId == null; }

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Insert File", false, new[] { ("STEP / glTF / mesh / DXF / KiCad", "*.step;*.stp;*.glb;*.gltf;*.stl;*.obj;*.dxf;*.kicad_pcb"), ("DXF drawing (as a sketch)", "*.dxf"), ("KiCad board", "*.kicad_pcb") });
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (!File.Exists(FilePath)) return Fail(ctx, $"File not found: {FilePath}");
        var ext = Path.GetExtension(FilePath).ToLowerInvariant();
        // DXF drawings become a sketch on the selected plane/face (XY by default); see sketch.import_dxf for the options.
        if (ext == ".dxf") return new ImportDxfOp { FilePath = FilePath }.Execute(ctx);
        // KiCad boards become a board body, footprint components and enclosure references; see insert.kicad for the options.
        if (ext == ".kicad_pcb") return new InsertKicadOp { FilePath = FilePath }.Execute(ctx);
        var format = ext switch
        {
            ".step" or ".stp" or ".p21" => ImportFormat.Step, ".stl" => ImportFormat.Stl, ".obj" => ImportFormat.Obj, ".glb" or ".gltf" => ImportFormat.Gltf,
            _ => throw new NotSupportedException($"Unsupported file type '{ext}'."),
        };
        // The file's bytes are stored in the document as an attachment (saved inside the .apx), so the import
        // feature can be re-evaluated later without the original file.
        var bytes = File.ReadAllBytes(FilePath);
        if (format == ImportFormat.Gltf)
        {
            // Inline external buffers/images so the design stays self-contained.
            try { bytes = GltfReader.Embed(bytes, Path.GetDirectoryName(Path.GetFullPath(FilePath)) ?? "."); }
            catch (Exception e) when (e is FileNotFoundException or System.Text.Json.JsonException or InvalidDataException) { return Fail(ctx, $"Cannot read {Path.GetFileName(FilePath)}: {e.Message}"); }
        }
        var id = IdGen.New("a");
        ctx.Doc.Attachments[id] = bytes;
        var f = new ImportFeature { AttachmentId = id, FileName = Path.GetFileName(FilePath), Format = format, MeshUnit = MeshUnit };
        if (format == ImportFormat.Step)
        {
            // Parsed once here (and cached under the attachment id for the evaluator) so the components mirroring the
            // file's assembly tree exist before the feature is inserted.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var imported = ImportCache.Step(ctx.Session.Kernel, id, bytes, f.FileName, ctx.Session.Evaluator.Tessellation);
            f.CreateComponents(ctx.Doc, imported);
            ctx.Report(ReportLevel.Info, $"Read {f.FileName}: {imported.BodyCount} bodies in {sw.Elapsed.TotalSeconds:F1}s ({imported.SourceUnit}).");
        }
        else if (format == ImportFormat.Gltf)
        {
            ImportedDocument imported;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { imported = ImportCache.Gltf(id, bytes, f.FileName); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or System.Text.Json.JsonException or FormatException or KeyNotFoundException)
            {
                ctx.Doc.Attachments.Remove(id);
                return Fail(ctx, $"Cannot read {f.FileName}: {e.Message}");
            }
            // glTF meshes stay display meshes by default (they keep UVs and can be animated); converting is optional.
            f.ConvertMeshes = false;
            f.CreateComponents(ctx.Doc, imported);
            // The file's cameras become named views.
            foreach (var cam in imported.Cameras)
            {
                var name = cam.Name; int k = 2;
                while (ctx.Doc.Views.Any(v => v.Name == name)) name = $"{cam.Name} {k++}";
                ctx.Doc.Views.Add(new NamedView { Name = name, Eye = cam.Eye, Target = cam.Target, Up = cam.Up, FovY = cam.FovY, Orthographic = cam.Orthographic });
            }
            if (imported.Lights.Count > 0) ctx.Report(ReportLevel.Info, $"{f.FileName}: {imported.Lights.Count} light(s) — they light renders while Render Settings → Scene Lights is on.");
            foreach (var w in imported.Warnings.Take(4)) ctx.Report(ReportLevel.Warning, $"{f.FileName}: {w}");
            if (imported.Metadata.TryGetValue("Animations", out var anims)) ctx.Report(ReportLevel.Info, $"{f.FileName} animations: {anims} — pick one in the insert feature's Animation field to import that pose.");
            ctx.Report(ReportLevel.Info, $"Read {f.FileName}: {imported.BodyCount} meshes in {sw.Elapsed.TotalSeconds:F1}s.");
        }
        else f.CreateComponents(ctx.Doc, null); // STL/OBJ: the file's bodies go into a component named after it
        ctx.Doc.InsertFeature(f);
        ctx.Session.Recompute();
        if (f.Health == FeatureHealth.Error) return Fail(ctx, f.HealthMessage ?? "Import failed.");
        return OpStatus.Finished;
    }

    public override string UndoLabel => $"Insert {Path.GetFileName(FilePath)}";
}

public enum ExportFormat { Step, Stl, Obj }

[Operator("export.file", "Export...", Description = "Export visible (or selected) bodies to STEP, STL, OBJ or 3MF; a sketch or selected planar faces to DXF.", Icon = "export", Flags = OpFlags.Register, Shortcut = "Ctrl+E")]
public sealed class ExportOp : Operator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";
    [Prop("Selected Only")] public bool SelectedOnly { get; set; }
    [Prop("Binary STL")] public bool Binary { get; set; } = true;
    [Prop("Refinement", Description = "Mesh deviation for STL/OBJ/3MF in mm.", Min = 0.001, Max = 10)] public double Deviation { get; set; } = 0.02;

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            var p = ctx.Ui?.PickFile("Export", true, new[] { ("STEP", "*.step"), ("STL", "*.stl"), ("OBJ", "*.obj"), ("3MF (3D printing)", "*.3mf"), ("DXF (sketch or planar faces)", "*.dxf") }, ctx.Doc.Name + ".step");
            if (p == null) return OpStatus.Cancelled;
            FilePath = p;
        }
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        // DXF: selected planar faces or the active/selected sketch; see export.dxf for the options.
        if (Path.GetExtension(FilePath).Equals(".dxf", StringComparison.OrdinalIgnoreCase)) return new ExportDxfOp { FilePath = FilePath }.Execute(ctx);
        var s = ctx.Session;
        var selected = ctx.Selection.OfKind(SelKind.Body).Select(x => x.Key).ToHashSet();
        var bodies = s.State.Bodies.Where(b => (!SelectedOnly || selected.Contains(b.Key)) && BodyIsVisible(ctx.Doc, b)).ToList();
        if (bodies.Count == 0) return Fail(ctx, "Nothing to export.");
        var ext = Path.GetExtension(FilePath).ToLowerInvariant();
        // Tessellation (turning exact surfaces into triangles) for the mesh formats: LinearDeflection is the largest
        // allowed gap between a triangle and the true surface, in mm; AngularDeflection (radians, about 11.5°) caps
        // the angle between neighbouring triangles' normals on curved faces. STEP keeps exact geometry.
        var tess = new TessellationOptions { LinearDeflection = Deviation, AngularDeflection = 0.2 };
        var ctxEval = new EvalContext(s.Kernel, ctx.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, tess);
        switch (ext)
        {
            case ".step":
            case ".stp":
                {
                    // STEP carries B-rep solids only (Shape != null); reference meshes (e.g. glTF imports) have no
                    // kernel shape and are skipped.
                    var solids = bodies.Where(b => b.Shape != null).ToList();
                    if (solids.Count == 0) return Fail(ctx, "Only reference (mesh) bodies are visible; export them as STL/OBJ.");
                    s.Kernel.ExportStep(FilePath, ExportTree(ctx.Doc, ctxEval, solids, s.Evaluator.Tessellation));
                    break;
                }
            // The mesh formats have no assembly structure, so every body is written in world coordinates (mm).
            case ".stl":
                {
                    var meshes = bodies.Select(b => WorldMesh(s, ctxEval, b, tess)).ToList();
                    if (Binary) { using var fs = File.Create(FilePath); MeshIO.WriteStlBinary(fs, meshes, ctx.Doc.Name); }
                    else { using var w = new StreamWriter(FilePath); MeshIO.WriteStlAscii(w, meshes, ctx.Doc.Name); }
                    break;
                }
            case ".obj":
                MeshIO.WriteObj(FilePath, bodies.Select(b => (ctxEval.BodyName(b), WorldMesh(s, ctxEval, b, tess), AppearanceColor(ctx.Doc, b) ?? new ColorRgba(0.7f, 0.7f, 0.7f))));
                break;
            case ".3mf":
                ReportLeaky(ctx, ThreeMf.Write(FilePath, ThreeMfBodies(ctx.Doc, s, ctxEval, bodies, tess), ctx.Doc.Name));
                break;
            default:
                return Fail(ctx, $"Unsupported export format '{ext}'.");
        }
        ctx.Report(ReportLevel.Info, $"Exported {bodies.Count} bodies to {Path.GetFileName(FilePath)}");
        return OpStatus.Finished;
    }

    /// <summary>
    /// The design as an export assembly, as the Browser shows it: a node per component (the root named after the design)
    /// with its placement in the parent component (joint-solved placements included), and the given bodies in their
    /// component's coordinates with their appearance colour and imported face colours. Components without any of the
    /// bodies are left out by the exporter.
    /// </summary>
    public static ExportNode ExportTree(Document doc, EvalContext ctx, IEnumerable<EvalBody> bodies, TessellationOptions displayTessellation)
    {
        // Two passes: make a node per component first, then link each to its parent, so the order of the component
        // list does not matter.
        var nodes = new Dictionary<string, ExportNode>();
        foreach (var c in doc.Components)
            nodes[c.Id] = new ExportNode
            {
                Name = c.ParentId == null ? doc.Name : c.Name,
                Transform = ctx.State.Placements.TryGetValue(c.Id, out var placed) ? placed : c.Transform,
            };
        var root = nodes[doc.Root.Id];
        foreach (var c in doc.Components)
        {
            if (c.ParentId == null) continue;
            // a component whose parent is missing (or that would close a cycle) hangs off the root
            var p = nodes.TryGetValue(c.ParentId, out var pn) && !IsBelow(doc, c.ParentId, c.Id) ? pn : root;
            p.Children.Add(nodes[c.Id]);
        }
        foreach (var b in bodies)
        {
            if (b.Shape == null) continue;
            var node = nodes.TryGetValue(b.ComponentId, out var n) ? n : root;
            // Identity transform: shapes are already in their component's coordinates; the node carries the placement.
            // Face colours of imported bodies are read off the display mesh, per face index.
            node.Bodies.Add(new ExportItem(ctx.BodyName(b), b.Shape, AppearanceColor(doc, b), Mat4d.Identity)
            {
                FaceColors = ExportFaceColors(doc, b, b.Mesh(ctx.Kernel, displayTessellation)),
            });
        }
        return root;
    }

    /// <summary>
    /// Face number → colour for an export that carries a colour per face: the colours a body's faces came with from an
    /// imported file, with the paint on single faces (a feature's, then the user's) over them; null when there are none.
    /// <paramref name="mesh"/> is a tessellation of the body in its own coordinates.
    /// </summary>
    public static Dictionary<int, ColorRgba>? ExportFaceColors(Document doc, EvalBody b, ShapeMesh mesh)
    {
        var colors = b.SourceFaceColors != null ? b.FaceColors(mesh) : null;
        if (RenderBridge.FaceAppearance.For(doc, b, mesh) is { } painted)
        {
            colors ??= new Dictionary<int, ColorRgba>();
            foreach (var (face, color) in painted.Colors()) colors[face] = color;
        }
        return colors is { Count: > 0 } ? colors : null;
    }

    /// <summary>True when <paramref name="componentId"/> is <paramref name="ancestorId"/> or lies below it.</summary>
    private static bool IsBelow(Document doc, string componentId, string ancestorId)
    {
        var c = doc.FindComponent(componentId);
        for (int guard = 0; c != null && guard < 256; guard++)
        {
            if (c.Id == ancestorId) return true;
            c = c.ParentId != null ? doc.FindComponent(c.ParentId) : null;
        }
        return false;
    }

    /// <summary>The bodies as 3MF objects: name, world-space triangles (mm) and appearance colour.</summary>
    internal static List<ThreeMfBody> ThreeMfBodies(Document doc, CadSession s, EvalContext ctx, IEnumerable<EvalBody> bodies, TessellationOptions tess) =>
        bodies.Select(b =>
        {
            // The faces painted on their own are found on the tessellation in the body's own coordinates; placing it in
            // the world afterwards keeps the face numbers.
            var m = b.Shape != null ? s.Kernel.Tessellate(b.Shape, tess) : b.Mesh(s.Kernel, tess);
            var faceColors = ExportFaceColors(doc, b, m);
            var w = ctx.ComponentToWorld(b.ComponentId);
            return new ThreeMfBody(ctx.BodyName(b), w.IsIdentity ? m : m.Transformed(w), AppearanceColor(doc, b), faceColors);
        }).ToList();

    /// <summary>Warns about bodies whose triangles do not close (a slicer repairs them, but the user should know).</summary>
    internal static void ReportLeaky(OpContext ctx, ThreeMfReport report)
    {
        foreach (var b in report.Bodies.Where(b => b.OpenEdges > 0))
            ctx.Report(ReportLevel.Warning, $"{b.Name}: the mesh is not closed ({b.OpenEdges} open edges); the slicer will try to repair it.");
    }

    /// <summary>
    /// Triangles of a body in world coordinates: solids are tessellated with <paramref name="tess"/>, reference meshes
    /// used as they are; then the component-to-world placement is applied (skipped when it is the identity).
    /// </summary>
    internal static ShapeMesh WorldMesh(CadSession s, EvalContext ctx, EvalBody b, TessellationOptions tess)
    {
        var m = b.Shape != null ? s.Kernel.Tessellate(b.Shape, tess) : b.Mesh(s.Kernel, tess);
        var w = ctx.ComponentToWorld(b.ComponentId);
        return w.IsIdentity ? m : m.Transformed(w);
    }

    /// <summary>
    /// Visible when the body is not hidden and neither its component nor any ancestor component is (hiding an
    /// assembly hides everything in it). The 256-level guard stops a corrupt, cyclic parent chain.
    /// </summary>
    public static bool BodyIsVisible(Document doc, EvalBody b)
    {
        if (doc.Bodies.TryGetValue(b.Key, out var m) && !m.Visible) return false;
        // What an add-on workspace draws (Flow's section pictures and streamlines) is on show only while that
        // workspace is open: the design's own views, renders and exports hold the design alone.
        if (doc.ShownLane != null && doc.LaneOf(b) is { Length: > 0 } lane && lane != doc.ShownLane) return false;
        if (doc.FindFeature(b.CreatedBy) is { } maker && !maker.Shown(doc)) return false;
        var c = doc.FindComponent(b.ComponentId);
        int guard = 0;
        while (c != null && guard++ < 256) { if (!c.Visible) return false; c = c.ParentId != null ? doc.FindComponent(c.ParentId) : null; }
        return true;
    }

    /// <summary>
    /// Body colour for exports, by priority: the user's tint, the user's material, then the colour or material the
    /// body came with from an imported file; null = none (exporters use their default).
    /// </summary>
    public static ColorRgba? AppearanceColor(Document doc, EvalBody b)
    {
        if (doc.Bodies.TryGetValue(b.Key, out var m))
        {
            if (m.Color is { } c) return c;
            if (m.Material != null) return Rendering.MaterialLibrary.Get(m.Material).BaseColor;
        }
        return b.SourceColor ?? b.SourceMaterial?.BaseColor;
    }
}

// ============================== inspect & selection ==============================

[Operator("inspect.properties", "Properties", Description = "Show the selected body's properties (name, appearance, volume, area, centroid) in the Properties panel; scripts get the volume, area, mass and centroid as a report.", Icon = "inspect", Flags = OpFlags.Register)]
public sealed class InspectPropertiesOp : Operator
{
    [Prop("Density (g/cm³)", Min = 0)] public double Density { get; set; } = 2.70;
    public string LastReport { get; private set; } = "";
    /// <summary>Results of the last headless run: total volume (mm³) and combined centroid (world mm).</summary>
    public double Volume { get; private set; }
    public Vec3d Centroid { get; private set; }
    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var keys = ctx.Selection.OfKind(SelKind.Body).Select(x => x.Key).ToList();
        // With a UI the Properties panel shows them (and keeps up with the selection).
        if (s.Ui != null)
        {
            if (keys.Count == 0) ctx.Report(ReportLevel.Info, "Select a body to see its properties.");
            s.Ui.ShowProperties();
            return OpStatus.Finished;
        }
        var bodies = (keys.Count > 0 ? keys.Select(k => s.State.Body(k)).Where(b => b != null) : s.State.Bodies).Where(b => b!.Shape != null).ToList();
        if (bodies.Count == 0) return Fail(ctx, "No solid bodies.");
        // Combined centroid = volume-weighted average of the bodies' centroids (uniform density). The kernel works
        // on each body's shape in its own component's coordinates, so each centroid is taken to world coordinates
        // with its component's placement (joints included) before they are combined. Placements are rigid, so
        // volume and area need no change.
        double vol = 0, area = 0; Vec3d c = Vec3d.Zero;
        foreach (var b in bodies)
        {
            var mp = s.Kernel.MassProperties(b!.Shape!);
            var world = EvalContext.ComponentToWorld(ctx.Doc, s.State, b.ComponentId);
            vol += mp.Volume; area += mp.SurfaceArea; c += world.TransformPoint(mp.Centroid) * mp.Volume;
        }
        c = vol > 0 ? c / vol : c;
        Volume = vol; Centroid = c;
        // mm³ → cm³ (÷ 1000), times density in g/cm³, gives grams.
        var massG = vol / 1000.0 * Density;
        LastReport = $"{bodies.Count} body(ies): volume {vol:F3} mm³, area {area:F3} mm², mass {massG:F3} g @ {Density} g/cm³, centroid {c}";
        ctx.Report(ReportLevel.Info, LastReport);
        return OpStatus.Finished;
    }
}

[Operator("select.all", "Select All Bodies", Icon = "select", Flags = OpFlags.None, Shortcut = "Ctrl+A")]
public sealed class SelectAllOp : Operator
{
    public override OpStatus Execute(OpContext ctx)
    {
        ctx.Selection.Set(ctx.Session.State.Bodies.Where(b => ExportOp.BodyIsVisible(ctx.Doc, b)).Select(b => new SelItem(SelKind.Body, b.Key)).ToArray());
        return OpStatus.Finished;
    }
}

[Operator("select.none", "Deselect All", Icon = "select", Flags = OpFlags.None, Shortcut = "Escape")]
public sealed class SelectNoneOp : Operator
{
    public override OpStatus Execute(OpContext ctx) { ctx.Selection.Clear(); return OpStatus.Finished; }
}

[Operator("select.item", "Select", Description = "Select an item by kind, key and index (scripts).", Flags = OpFlags.None)]
public sealed class SelectItemOp : Operator
{
    [Prop("Kind")] public SelKind Kind { get; set; } = SelKind.Body;
    [Prop("Key")] public string Key { get; set; } = "";
    [Prop("Index")] public int Index { get; set; } = -1;
    [Prop("Extend")] public bool Extend { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        // Named references published by features (KiCad board "J1", "Outline Top") resolve for sketch/construction kinds.
        var key = (Kind is SelKind.Sketch or SelKind.Profile or SelKind.SketchPoint or SelKind.SketchCurve or SelKind.ConstructionPlane or SelKind.ConstructionAxis
            ? DerivedReferences.Resolve(s.State, ctx.Doc, Key) : null) ?? ResolveKey(ctx, Key);
        SelItem item;
        switch (Kind)
        {
            // Faces and edges are numbered as in the body's display mesh. The TopoRef stores that index plus a
            // position/direction hint, so features can find the same face again after upstream edits renumber them.
            case SelKind.Face:
            case SelKind.Edge:
                {
                    var b = s.State.Body(key) ?? throw new ArgumentException($"No body '{Key}'.");
                    var mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
                    var topo = Kind == SelKind.Face ? TopoRef.Face(mesh, Index) : TopoRef.Edge(mesh, Index);
                    item = new SelItem(Kind, key, Index, topo);
                    break;
                }
            case SelKind.Profile:
                {
                    var sk = s.State.Sketches.GetValueOrDefault(key) ?? throw new ArgumentException($"No sketch '{Key}'.");
                    if (Index < 0 || Index >= sk.Regions.Count) throw new ArgumentException($"Sketch has {sk.Regions.Count} profile(s).");
                    item = new SelItem(SelKind.Profile, key, Index, Profile: EvalContext.MakeProfileRef(key, sk.Regions, Index));
                    break;
                }
            default: item = new SelItem(Kind, key, Index); break;
        }
        if (Extend) ctx.Selection.Add(item); else ctx.Selection.Set(item);
        return OpStatus.Finished;
    }

    /// <summary>Accepts ids, feature names ("Sketch1") or body names ("Body2").</summary>
    // Order: an exact id (feature, body or component) wins; then a feature name, a body display name, a component
    // name (all case-insensitive). Unresolved text is returned unchanged so the caller reports it.
    internal static string ResolveKey(OpContext ctx, string key)
    {
        if (ctx.Doc.FindFeature(key) != null || ctx.Session.State.HasBody(key) || ctx.Doc.FindComponent(key) != null) return key;
        var f = ctx.Doc.Features.FirstOrDefault(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase));
        if (f != null) return f.Id;
        var ec = new EvalContext(ctx.Session.Kernel, ctx.Doc, ctx.Session.State, new RemoveFeature(), ctx.Session.Result!.Parameters, ctx.Session.Evaluator.Tessellation);
        var b = ctx.Session.State.Bodies.FirstOrDefault(x => string.Equals(ec.BodyName(x), key, StringComparison.OrdinalIgnoreCase));
        if (b != null) return b.Key;
        var c = ctx.Doc.Components.FirstOrDefault(x => string.Equals(x.Name, key, StringComparison.OrdinalIgnoreCase));
        return c?.Id ?? key;
    }
}

[Operator("select.bodies", "Select Bodies", Description = "Select bodies created or derived by a feature (e.g. every copy of a pattern), or by display name prefix (scripts).", Icon = "select", Flags = OpFlags.None)]
public sealed class SelectBodiesOp : Operator
{
    [Prop("Feature")] public string Feature { get; set; } = "";
    [Prop("Name")] public string Name { get; set; } = "";
    [Prop("Extend")] public bool Extend { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        string? fid = null;
        if (Feature.Length > 0)
        {
            fid = SelectItemOp.ResolveKey(ctx, Feature);
            if (ctx.Doc.FindFeature(fid) == null) return Fail(ctx, $"No feature '{Feature}'.");
        }
        var ec = new EvalContext(s.Kernel, ctx.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        // Body keys are "<featureId>.<n>"; when a later feature leaves a body in several pieces, each piece is keyed
        // "<old key>/<featureId>.<n>". A body matches when any '/'-separated segment is the feature id or begins
        // with the id followed by a dot.
        var bodies = s.State.Bodies.Where(b =>
            (fid == null || b.Key.Split('/').Any(seg => seg.StartsWith(fid + ".", StringComparison.Ordinal) || seg == fid)) &&
            (Name.Length == 0 || ec.BodyName(b).StartsWith(Name, StringComparison.OrdinalIgnoreCase))).ToList();
        if (bodies.Count == 0) return Fail(ctx, "No matching bodies.");
        if (!Extend) ctx.Selection.Clear();
        foreach (var b in bodies) ctx.Selection.Add(new SelItem(SelKind.Body, b.Key, -1));
        return OpStatus.Finished;
    }
}

[Operator("select.edges", "Select Edges by Geometry", Description = "Select edges of a body: direction X/Y/Z (straight edges parallel to it), 'circular', or 'all'; optional plane height filter.", Icon = "select", Flags = OpFlags.None)]
public sealed class SelectEdgesOp : Operator
{
    [Prop("Body")] public string Body { get; set; } = "";
    /// <summary>X, Y, Z, circular, all.</summary>
    [Prop("Kind")] public string Kind { get; set; } = "all";
    /// <summary>Only edges whose midpoint Z is near the body's top ("top"), bottom ("bottom") or any ("").</summary>
    [Prop("Where")] public string Where { get; set; } = "";
    /// <summary>"x, y, z": of the matching edges keep only the one whose midpoint is nearest this point (scripts).</summary>
    [Prop("Near")] public string Near { get; set; } = "";
    [Prop("Extend")] public bool Extend { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var key = SelectItemOp.ResolveKey(ctx, Body.Length > 0 ? Body : s.State.Bodies.FirstOrDefault()?.Key ?? "");
        var b = s.State.Body(key);
        if (b == null) return Fail(ctx, $"No body '{Body}'.");
        var mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
        var box = mesh.Bounds();
        // "On the top/bottom face" tolerance: 1/10 000 of the body's bounding-box diagonal (mm), at least 1e-6 mm.
        var tol = Math.Max(1e-6, box.Diagonal * 1e-4);
        var items = new List<SelItem>();
        for (int i = 0; i < mesh.Edges.Count; i++)
        {
            var e = mesh.Edges[i];
            // Seams (where a closed surface such as a cylinder meets itself) are not real edges and are skipped.
            if (e.IsSeam || e.Points.Count < 2) continue;
            // Direction of a straight edge from its end points; "parallel to X" means |cos| > 0.999,
            // i.e. within about 2.6°.
            var d = (e.Points[^1] - e.Points[0]).Normalized();
            bool ok = Kind.ToLowerInvariant() switch
            {
                "x" => e.Kind == CurveKind.Line && Math.Abs(d.X) > 0.999,
                "y" => e.Kind == CurveKind.Line && Math.Abs(d.Y) > 0.999,
                "z" => e.Kind == CurveKind.Line && Math.Abs(d.Z) > 0.999,
                "circular" => e.Kind == CurveKind.Circle,
                "line" or "straight" => e.Kind == CurveKind.Line,
                _ => true,
            };
            // "top"/"bottom": the whole edge lies at the body's highest/lowest Z (body coordinates).
            var mz = e.Midpoint().Z;
            if (ok && Where == "top") ok = Math.Abs(mz - box.Max.Z) < tol && e.Points.All(p => Math.Abs(p.Z - box.Max.Z) < tol);
            if (ok && Where == "bottom") ok = Math.Abs(mz - box.Min.Z) < tol && e.Points.All(p => Math.Abs(p.Z - box.Min.Z) < tol);
            if (ok) items.Add(new SelItem(SelKind.Edge, key, i, TopoRef.Edge(mesh, i)));
        }
        if (items.Count == 0) return Fail(ctx, "No matching edges.");
        if (Near.Length > 0)
        {
            // Each coordinate may carry a unit ("10 mm", "0.5 in"); bare numbers are mm.
            var c = Near.Trim('(', ')', ' ').Split(',', StringSplitOptions.TrimEntries).Select(x => Rna.Rna.ParseNumberWithUnit(x, Util.UnitKind.Length)).ToArray();
            if (c.Length != 3) return Fail(ctx, "Near takes three coordinates: x, y, z.");
            var p = new Vec3d(c[0], c[1], c[2]);
            items = new List<SelItem> { items.OrderBy(it => Vec3d.Distance(mesh.Edges[it.Index].Midpoint(), p)).First() };
        }
        if (Extend) foreach (var it in items) ctx.Selection.Add(it); else ctx.Selection.Set(items.ToArray());
        return OpStatus.Finished;
    }
}

[Operator("select.faces", "Select Faces by Geometry", Description = "Select planar faces of a body by outward normal (+X, -X, +Y, -Y, +Z, -Z) or all cylindrical faces ('cylinder') or all ball-shaped ones ('sphere'); with Near = 'x, y, z', the one such face nearest that point (a hole's wall).", Icon = "select", Flags = OpFlags.None)]
public sealed class SelectFacesOp : Operator
{
    [Prop("Body")] public string Body { get; set; } = "";
    [Prop("Normal")] public string Normal { get; set; } = "+Z";
    /// <summary>"x, y, z" (the body's own coordinates): of the matching faces keep only the one nearest this point,
    /// e.g. the wall of one hole among a body's round faces (scripts).</summary>
    [Prop("Near")] public string Near { get; set; } = "";
    [Prop("Extend")] public bool Extend { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var key = SelectItemOp.ResolveKey(ctx, Body.Length > 0 ? Body : s.State.Bodies.FirstOrDefault()?.Key ?? "");
        var b = s.State.Body(key);
        if (b == null) return Fail(ctx, $"No body '{Body}'.");
        var mesh = b.Mesh(s.Kernel, s.Evaluator.Tessellation);
        if (Near.Length > 0)
        {
            // Each coordinate may carry a unit ("10 mm", "0.5 in"); bare numbers are mm.
            var c = Near.Trim('(', ')', ' ').Split(',', StringSplitOptions.TrimEntries).Select(x => Rna.Rna.ParseNumberWithUnit(x, Util.UnitKind.Length)).ToArray();
            if (c.Length != 3) return Fail(ctx, "Near takes three coordinates: x, y, z.");
            var p = new Vec3d(c[0], c[1], c[2]);
            Vec3d? facing = Normal.ToUpperInvariant() switch
            {
                "+X" or "X" => Vec3d.UnitX, "-X" => -Vec3d.UnitX, "+Y" or "Y" => Vec3d.UnitY, "-Y" => -Vec3d.UnitY,
                "+Z" or "Z" or "TOP" => Vec3d.UnitZ, "-Z" or "BOTTOM" => -Vec3d.UnitZ, _ => null,
            };
            int pick = -1;
            double nearest = double.MaxValue;
            for (int i = 0; i < mesh.Faces.Count; i++)
            {
                var f = mesh.Faces[i];
                bool ok = facing is { } w ? f.Kind == SurfaceKind.Plane && Vec3d.Dot(mesh.FaceNormal(i), w) >= 0.999
                    : Normal.Equals("cylinder", StringComparison.OrdinalIgnoreCase) ? f.Kind == SurfaceKind.Cylinder
                    : Normal.Equals("sphere", StringComparison.OrdinalIgnoreCase) && f.Kind == SurfaceKind.Sphere;
                if (!ok) continue;
                double d = mesh.DistanceToFace(i, p);
                if (d < nearest) { nearest = d; pick = i; }
            }
            if (pick < 0) return Fail(ctx, "No matching faces.");
            var one = new SelItem(SelKind.Face, key, pick, TopoRef.Face(mesh, pick));
            if (Extend) ctx.Selection.Add(one); else ctx.Selection.Set(one);
            return OpStatus.Finished;
        }
        Vec3d? want = Normal.ToUpperInvariant() switch
        {
            "+X" or "X" => Vec3d.UnitX, "-X" => -Vec3d.UnitX, "+Y" or "Y" => Vec3d.UnitY, "-Y" => -Vec3d.UnitY,
            "+Z" or "Z" or "TOP" => Vec3d.UnitZ, "-Z" or "BOTTOM" => -Vec3d.UnitZ, _ => null,
        };
        var items = new List<SelItem>();
        // Planar faces facing the direction; for every direction only the extreme one(s) are kept.
        var candidates = new List<(int Face, double Height)>();
        for (int i = 0; i < mesh.Faces.Count; i++)
        {
            var f = mesh.Faces[i];
            if (want is { } w)
            {
                // Outward normal within about 2.6° of the wanted direction; Height = how far the face's centroid is
                // along that direction, so the outermost face(s) can be kept below.
                if (f.Kind != SurfaceKind.Plane || Vec3d.Dot(mesh.FaceNormal(i), w) < 0.999) continue;
                candidates.Add((i, Vec3d.Dot(mesh.FaceCentroid(i), w)));
            }
            else if (Normal.Equals("cylinder", StringComparison.OrdinalIgnoreCase) && f.Kind == SurfaceKind.Cylinder) candidates.Add((i, 0));
            else if (Normal.Equals("sphere", StringComparison.OrdinalIgnoreCase) && f.Kind == SurfaceKind.Sphere) candidates.Add((i, 0));
        }
        if (candidates.Count == 0) return Fail(ctx, "No matching faces.");
        // Only the faces at the extreme height are kept (relative tolerance 1e-6, absolute 1e-6 mm near zero);
        // cylinder and sphere modes keep all candidates.
        var best = candidates.Max(c => c.Height);
        foreach (var (face, h) in candidates)
            if (want == null || Math.Abs(h - best) < 1e-6 * Math.Max(1, Math.Abs(best)))
                items.Add(new SelItem(SelKind.Face, key, face, TopoRef.Face(mesh, face)));
        if (Extend) foreach (var it in items) ctx.Selection.Add(it); else ctx.Selection.Set(items.ToArray());
        return OpStatus.Finished;
    }
}

[Operator("inspect.measure", "Measure", Description = "Shortest distance (and the angle between flat faces and straight lines) between two selected items: bodies, faces, edges, sketch points and curves, planes or axes.", Icon = "inspect", Flags = OpFlags.Register, Shortcut = "I")]
public sealed class InspectMeasureOp : Operator
{
    public string LastReport { get; private set; } = "";
    /// <summary>What the last run measured (the nearest point of each item, the distance, the angle), or null.</summary>
    public Inspect.Measurement? Last { get; private set; }

    public override bool Poll(OpContext ctx) { PollMessage = "Select two items to measure."; return ctx.Selection.Count >= 2; }

    public override OpStatus Execute(OpContext ctx)
    {
        // The last two things selected, wherever on each the nearest point is (see Measuring): the same that the
        // 3D view shows in its corner while two things are selected.
        var items = ctx.Selection.Items.TakeLast(2).ToList();
        foreach (var it in items)
            if (!Inspect.Measuring.CanMeasure(it)) throw new ArgumentException($"{it} is not measurable.");
        Last = Inspect.Measuring.Between(ctx.Session, items[0], items[1]) ?? throw new ArgumentException("These two items cannot be measured.");
        LastReport = Inspect.Measuring.Describe(Last, ctx.Doc.DisplayLengthUnit, deltas: true);
        ctx.Report(ReportLevel.Info, LastReport);
        return OpStatus.Finished;
    }

    /// <summary>The point of triangle abc closest to <paramref name="p"/>.</summary>
    public static Vec3d ClosestOnTriangle(Vec3d p, Vec3d a, Vec3d b, Vec3d c) => TarazedCad.Geometry.ProximitySet.OnTriangle(p, a, b, c);
}

[Operator("inspect.interference", "Interference", Description = "Report overlapping volume between every pair of visible solid bodies.", Icon = "inspect", Flags = OpFlags.Register)]
public sealed class InspectInterferenceOp : Operator
{
    public List<(string A, string B, double Volume)> Results { get; } = new();

    public override OpStatus Execute(OpContext ctx)
    {
        var s = ctx.Session;
        var ec = new EvalContext(s.Kernel, ctx.Doc, s.State, new RemoveFeature(), s.Result!.Parameters, s.Evaluator.Tessellation);
        var bodies = s.State.Bodies.Where(b => b.Shape != null && ExportOp.BodyIsVisible(ctx.Doc, b)).ToList();
        for (int i = 0; i < bodies.Count; i++)
            for (int j = i + 1; j < bodies.Count; j++)
            {
                // Every pair once (j > i). Cheap bounding-box test first; only overlapping boxes get the exact
                // boolean intersection, done in world coordinates because the bodies may sit in different components.
                var a = bodies[i]; var b = bodies[j];
                if (!ec.WorldBounds(a).Overlaps(ec.WorldBounds(b), 1e-9)) continue;
                var wa = ec.ComponentToWorld(a.ComponentId); var wb = ec.ComponentToWorld(b.ComponentId);
                var sa = wa.IsIdentity ? a.Shape! : s.Kernel.Transform(a.Shape!, wa);
                var sb = wb.IsIdentity ? b.Shape! : s.Kernel.Transform(b.Shape!, wb);
                double v;
                try { v = s.Kernel.MassProperties(s.Kernel.Boolean(BooleanOp.Intersect, sa, new[] { sb })).Volume; }
                catch (KernelException) { v = 0; }
                // An overlap under 1e-6 mm³ counts as touching, not interfering. A failed boolean counts as none.
                if (v > 1e-6) Results.Add((ec.BodyName(a), ec.BodyName(b), v));
            }
        ctx.Report(ReportLevel.Info, Results.Count == 0 ? "No interference." : string.Join("; ", Results.Select(r => $"{r.A} ∩ {r.B}: {r.Volume:F3} mm³")));
        return OpStatus.Finished;
    }
}
