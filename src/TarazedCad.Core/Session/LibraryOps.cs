using System.Diagnostics;
using TarazedCad.Core.IO;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Rna;

namespace TarazedCad.Core.Session;

// The library's commands: the same for the Library panel, the menus and scripts. They work on the window's library
// (DocumentSet.Library); where there is none (the browser page, a script run, a test without a window) they are
// refused with the reason.

public abstract class LibraryOperator : Operator
{
    protected const string NoLibrary = "The library belongs to the desktop window: this session has no library.";

    /// <summary>The window's set of designs and its library, or null where there is no library.</summary>
    protected static (DocumentSet Set, Library Lib)? Lib(OpContext ctx) =>
        ctx.Session.Documents is { Library: { } lib } set ? (set, lib) : null;

    protected OpStatus NoLib(OpContext ctx) => Fail(ctx, NoLibrary);

    /// <summary>
    /// Not available where there is no library: left out of the command search and menus there, and a script that
    /// calls one is told why.
    /// </summary>
    public override bool Poll(OpContext ctx)
    {
        if (NeedsLibrary ? Lib(ctx) != null : ctx.Session.Documents != null) return true;
        PollMessage = NoLibrary;
        return false;
    }

    /// <summary>False for a command that works on the window's set without a library yet (wm.library_root).</summary>
    protected virtual bool NeedsLibrary => true;

    /// <summary>Runs a change to the library's files; a refusal or a file error becomes the command's message.</summary>
    protected OpStatus Try(OpContext ctx, Func<OpStatus> change)
    {
        try
        {
            var done = change();
            // A design moved, renamed, trashed or restored may be the source of a linked model: the marks follow.
            if (done == OpStatus.Finished) { LinkStatus.Forget(); ctx.Session.Documents?.RefreshLinks(); }
            return done;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Fail(ctx, e.Message); }
    }

    /// <summary>How a library path is said in a message: "Brackets/Hinge", or "the library" for its top.</summary>
    protected static string Say(string relativePath) => relativePath.Length == 0 ? "the library" : relativePath.EndsWith(ApxArchive.Extension, StringComparison.OrdinalIgnoreCase) ? relativePath[..^ApxArchive.Extension.Length] : relativePath;
}

[Operator("wm.library_root", "Library Folder", Description = "Say which folder is the library, or choose another (nothing is moved: designs in the old folder stay there).", Icon = "folder", Flags = OpFlags.Register)]
public sealed class LibraryRootOp : LibraryOperator
{
    protected override bool NeedsLibrary => false;

    [Prop("Folder", Description = "The folder to use as the library (made if missing). Empty = say which it is.")]
    public string Path { get; set; } = "";
    [Prop("Ask", Description = "Show the first-start line again: \"Your library: ... [Use this] [Choose another folder...]\".")]
    public bool Ask { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (ctx.Session.Documents is not { } set) return NoLib(ctx);
        if (Ask)
        {
            if (!set.AskLibraryRoot()) return Fail(ctx, "There is no window to show the choice in.");
            return OpStatus.Finished;
        }
        if (string.IsNullOrWhiteSpace(Path))
        {
            ctx.Report(ReportLevel.Info, set.Library is { } l ? $"Library: {l.Root}" : NoLibrary);
            return OpStatus.Finished;
        }
        return Try(ctx, () =>
        {
            var lib = set.ChooseLibrary(Path);
            ctx.Report(ReportLevel.Info, $"Library: {lib.Root}. Nothing was moved: designs saved elsewhere stay where they are.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.list", "List Library", Description = "Say what a folder of the library holds, or what is in its trash.", Icon = "folder", Flags = OpFlags.Register)]
public sealed class LibraryListOp : LibraryOperator
{
    [Prop("Folder", Description = "A folder of the library ('/' between folders); empty = the library's top.")] public string Folder { get; set; } = "";
    [Prop("Trash", Description = "List the trash instead.")] public bool Trash { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (_, var lib)) return NoLib(ctx);
        if (Trash)
        {
            var t = lib.TrashItems();
            ctx.Report(ReportLevel.Info, t.Count == 0 ? "The library's trash is empty." :
                "Trash: " + string.Join(", ", t.Select(e => $"{e.Name} (from {Say(e.From)})")));
            return OpStatus.Finished;
        }
        var folder = Library.Normalize(Folder);
        if (!lib.FolderExists(folder)) return Fail(ctx, $"There is no folder \"{folder}\" in the library.");
        var items = lib.List(folder);
        ctx.Report(ReportLevel.Info, items.Count == 0 ? $"{Say(folder)}: empty." :
            $"{Say(folder)}: " + string.Join(", ", items.Select(e => e.IsFolder ? e.Name + "/" : e.Name)));
        return OpStatus.Finished;
    }
}

[Operator("library.folder", "Current Library Folder", Description = "The folder of the library that new designs are saved into (as choosing it in the Library panel).", Icon = "folder", Flags = OpFlags.Register)]
public sealed class LibraryFolderOp : LibraryOperator
{
    [Prop("Folder", Description = "A folder of the library; empty = the library's top.")] public string Folder { get; set; } = "";
    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        var folder = Library.Normalize(Folder);
        if (!lib.FolderExists(folder)) return Fail(ctx, $"There is no folder \"{folder}\" in the library.");
        set.LibraryFolder = folder;
        ctx.Report(ReportLevel.Info, $"New designs are saved in {Say(folder)}.");
        return OpStatus.Finished;
    }
}

[Operator("library.new_folder", "New Folder", Description = "Make a folder in the library.", Icon = "folder", Flags = OpFlags.Register)]
public sealed class LibraryNewFolderOp : LibraryOperator
{
    [Prop("In", Description = "The folder to make it in; empty = the current library folder.")] public string Parent { get; set; } = "";
    [Prop("Name")] public string Name { get; set; } = "New Folder";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        return Try(ctx, () =>
        {
            set.UseLibrary();
            var made = lib.NewFolder(Parent.Length > 0 ? Parent : set.LibraryFolder, Name);
            ctx.Report(ReportLevel.Info, $"Made the folder {Say(made)}.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.rename", "Rename in Library", Description = "Give a design or folder of the library another name. An open design follows: its next save goes to the new name.", Icon = "rename", Flags = OpFlags.Register)]
public sealed class LibraryRenameOp : LibraryOperator
{
    [Prop("Path", Description = "The design or folder, relative to the library (\"Brackets/Hinge.apx\").")] public string Path { get; set; } = "";
    [Prop("Name", Description = "The new name (a design keeps its .apx).")] public string Name { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        if (string.IsNullOrWhiteSpace(Name)) return Fail(ctx, "Give the new name.");
        return Try(ctx, () =>
        {
            var from = Library.Normalize(Path);
            var to = lib.Rename(from, Name);
            set.Repoint(from, to);
            ctx.Report(ReportLevel.Info, $"Renamed {Say(from)} to {Library.NameOf(to)}.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.move", "Move in Library", Description = "Move a design or folder into another folder of the library. An open design follows: its next save goes to the new place.", Icon = "move", Flags = OpFlags.Register)]
public sealed class LibraryMoveOp : LibraryOperator
{
    [Prop("Path", Description = "The design or folder, relative to the library.")] public string Path { get; set; } = "";
    [Prop("Folder", Description = "The folder to move it into; empty = the library's top.")] public string Folder { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        return Try(ctx, () =>
        {
            var from = Library.Normalize(Path);
            var to = lib.Move(from, Folder);
            set.Repoint(from, to);
            ctx.Report(ReportLevel.Info, to == from ? $"{Say(from)} is in that folder already." : $"Moved {Library.NameOf(from)} to {Say(Library.FolderOf(to))}.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.trash", "Move to Trash", Description = "Put a design or folder of the library in the library's trash. Nothing is deleted: Restore brings it back.", Icon = "delete", Flags = OpFlags.Register)]
public sealed class LibraryTrashOp : LibraryOperator
{
    [Prop("Path", Description = "The design or folder, relative to the library.")] public string Path { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        var rel = Library.Normalize(Path);
        // An open design keeps its file: the trash would take the file from under it, and its next save would make
        // the file again where it was.
        if (set.OpenIn(rel) is { } open)
            return Fail(ctx, open.LibraryPath == rel ? $"{open.Title} is open: close its tab first." : $"{open.Title} in {Say(rel)} is open: close its tab first.");
        return Try(ctx, () =>
        {
            var name = lib.Trash(rel);
            ctx.Report(ReportLevel.Info, $"Moved {Say(rel)} to the trash. Restore brings it back.");
            _ = name;
            return OpStatus.Finished;
        });
    }
}

[Operator("library.restore", "Restore from Trash", Description = "Bring a design or folder back from the library's trash to the folder it came from.", Icon = "undo", Flags = OpFlags.Register)]
public sealed class LibraryRestoreOp : LibraryOperator
{
    [Prop("Name", Description = "Its name in the trash (library.list trash=True).")] public string Name { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (_, var lib)) return NoLib(ctx);
        return Try(ctx, () =>
        {
            var back = lib.Restore(Name);
            ctx.Report(ReportLevel.Info, $"Restored {Library.NameOf(back)} to {Say(Library.FolderOf(back))}.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.open", "Open from Library", Description = "Open a design of the library (one that is open already comes to the front).", Icon = "open", Flags = OpFlags.Register)]
public sealed class LibraryOpenOp : LibraryOperator
{
    [Prop("Path", Description = "The design, relative to the library.")] public string Path { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (_, var lib)) return NoLib(ctx);
        string full;
        try { full = lib.FullPath(Path); } catch (ArgumentException e) { return Fail(ctx, e.Message); }
        if (!File.Exists(full)) return Fail(ctx, $"{Say(Library.Normalize(Path))} is not in the library any more.");
        return ctx.Session.Call("wm.open", new Dictionary<string, object?> { ["file_path"] = full });
    }
}

[Operator("library.save_outside", "Save Outside Library...", Description = "Save the design to a file of your choice outside the library, with the system's file chooser.", Icon = "save", Flags = OpFlags.Register)]
public sealed class LibrarySaveOutsideOp : LibraryOperator
{
    [Prop("File Path", Subtype = PropSubtype.FilePath)] public string FilePath { get; set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (Lib(ctx) == null) return NoLib(ctx);
        var p = ctx.Ui?.PickFile("Save Outside Library", true, new[] { ("TarazedCad design", "*.apx") }, ctx.Doc.Name + ApxArchive.Extension);
        if (p == null) return OpStatus.Cancelled;
        FilePath = p;
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) == null) return NoLib(ctx);
        if (string.IsNullOrEmpty(FilePath)) return Fail(ctx, "No file path.");
        return ctx.Session.Call("wm.save", new Dictionary<string, object?> { ["file_path"] = FilePath });
    }
}

[Operator("library.save_copy", "Save a Copy in Library...", Description = "Save a copy of the design in the library under another name. The tab keeps its own file (a design with no file yet becomes the copy).", Icon = "save", Flags = OpFlags.Register)]
public sealed class LibrarySaveCopyOp : LibraryOperator
{
    [Prop("Name", Description = "The copy's name; empty = ask for it in the Library panel.")] public string Name { get; set; } = "";
    [Prop("Folder", Description = "The library folder for the copy; empty = the current library folder.")] public string Folder { get; set; } = "";

    public override OpStatus Invoke(OpContext ctx, OpEvent? ev)
    {
        if (Lib(ctx) is not (var set, _)) return NoLib(ctx);
        if (string.IsNullOrWhiteSpace(Name) && set.Of(ctx.Session) is { } doc && set.AskCopyName(doc)) return OpStatus.Finished;
        return Execute(ctx);
    }

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        if (string.IsNullOrWhiteSpace(Name)) return Fail(ctx, "Give the copy a name.");
        return Try(ctx, () =>
        {
            var folder = Folder.Length > 0 ? Library.Normalize(Folder) : set.LibraryFolder;
            if (!lib.FolderExists(folder) && folder.Length > 0) return Fail(ctx, $"There is no folder \"{folder}\" in the library.");
            set.UseLibrary();
            var path = lib.NewDesignPath(folder, Name);
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (ctx.Session.FilePath == null)
            {
                // Nothing to copy from: the design itself is saved under the name given, and its tab is that file.
                ctx.Doc.Name = name;
                return ctx.Session.Call("wm.save", new Dictionary<string, object?> { ["file_path"] = path });
            }
            ctx.Session.SaveCopy(path, name);
            ctx.Report(ReportLevel.Info, $"Saved a copy, {name}, in {Say(folder)}. This tab is still {ctx.Doc.Name}.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.move_into", "Move into Library", Description = "Move the design's file into the library (the current library folder). The tab stays open and goes on with the file in its new place.", Icon = "folder", Flags = OpFlags.Register)]
public sealed class LibraryMoveIntoOp : LibraryOperator
{
    [Prop("Folder", Description = "The library folder; empty = the current library folder.")] public string Folder { get; set; } = "";

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (var set, var lib)) return NoLib(ctx);
        if (ctx.Session.FilePath is not { } from) return Fail(ctx, "This design has no file yet: Save puts it in the library.");
        if (lib.RelativeOf(from) != null) return Fail(ctx, $"{System.IO.Path.GetFileName(from)} is in the library already.");
        if (!File.Exists(from)) return Fail(ctx, $"{from} is not there any more: Save puts the design in the library.");
        return Try(ctx, () =>
        {
            var folder = Folder.Length > 0 ? Library.Normalize(Folder) : set.LibraryFolder;
            set.UseLibrary();
            var rel = lib.MoveIn(from, folder);
            ctx.Session.MovedTo(lib.FullPath(rel));
            ctx.Report(ReportLevel.Info, $"Moved {System.IO.Path.GetFileName(from)} into {Say(Library.FolderOf(rel))}.");
            return OpStatus.Finished;
        });
    }
}

[Operator("library.reveal", "Show in File Manager", Description = "Show a design or folder of the library in the system's file manager.", Icon = "folder", Flags = OpFlags.Register)]
public sealed class LibraryRevealOp : LibraryOperator
{
    [Prop("Path", Description = "The design or folder, relative to the library; empty = the library's folder.")] public string Path { get; set; } = "";

    /// <summary>For tests: what is shown instead of starting the file manager.</summary>
    public static Action<string>? Shown { get; set; }

    public override OpStatus Execute(OpContext ctx)
    {
        if (Lib(ctx) is not (_, var lib)) return NoLib(ctx);
        string full;
        try { full = lib.FullPath(Path); } catch (ArgumentException e) { return Fail(ctx, e.Message); }
        if (!File.Exists(full) && !Directory.Exists(full)) return Fail(ctx, $"{Say(Library.Normalize(Path))} is not in the library any more.");
        if (Shown is { } shown) { shown(full); return OpStatus.Finished; }
        try
        {
            bool file = File.Exists(full);
            ProcessStartInfo psi;
            if (OperatingSystem.IsWindows())
            {
                psi = new ProcessStartInfo("explorer.exe");
                psi.ArgumentList.Add(file ? "/select," + full : full);
            }
            else if (OperatingSystem.IsMacOS())
            {
                psi = new ProcessStartInfo("open");
                if (file) psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(full);
            }
            else
            {
                // (No common way to select a file on Linux: its folder is opened.)
                psi = new ProcessStartInfo("xdg-open");
                psi.ArgumentList.Add(file ? System.IO.Path.GetDirectoryName(full)! : full);
            }
            psi.UseShellExecute = false;
            Process.Start(psi)?.Dispose();
            return OpStatus.Finished;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Fail(ctx, $"No file manager could be started: the folder is {System.IO.Path.GetDirectoryName(full)}.");
        }
    }
}
