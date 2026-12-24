using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using TarazedCad.Core.Session;
using TarazedCad.UI.Screen;

namespace TarazedCad.Web;

/// <summary>
/// The design one was working on last is there again when the page is opened (v197; the author, 23 Dec 2026: "automatically
/// open last obj. put a watchdog on to it. Before showing it, open it up in the background and if there is a problem or a
/// run long, error. Then ask", and "use an inner dialog").
/// </summary>
/// <remarks>
/// <para>
/// What is opened: the autosave of a page that was closed with unsaved changes, or the design last saved or opened from
/// a file, whichever is newer. It is worked out while the loading card is still up (<see cref="DesignCheck"/>), and when it
/// comes out well it is the first thing shown; nothing is asked.
/// </para>
/// <para>
/// The watchdog, in three parts. A design with an error in it, or not worked out within <see cref="_patience"/> seconds:
/// the program starts with the sample and asks, in its own window. A single feature that holds the worker, which this
/// code then cannot see: the page looks at whether the worker still answers and offers to stop it (page.js). And a note
/// kept in the browser's storage from before the design is touched until it is up ("opening.txt"): one still there at a
/// start says that the last try took the page down with it, or was stopped, and then it is asked first.
/// </para>
/// </remarks>
public static partial class WebHost
{
    /// <summary>How long the last design may take to open before it is asked what to do (s).</summary>
    private static double _patience = 20;
    /// <summary>For the tests: another patience (s).</summary>
    [JSExport]
    internal static void OpeningPatience(double seconds) => _patience = seconds;

    private static string LastPath => Path.Combine(Autosave.DefaultDirectory, "last.apx");
    private static string LastNote => Path.Combine(Autosave.DefaultDirectory, "last.json");
    private static string OpeningNote => Path.Combine(Autosave.DefaultDirectory, "opening.txt");

    private sealed record LastDesign(string Archive, string Note, string Name, DateTime When, bool Unsaved)
    {
        public string Called => $"\"{(Name.Length > 0 ? Name : "Untitled")}\"";
    }
    private static LastDesign? _last;
    private static DesignCheck? _check;
    /// <summary>The last try to open it never came to an end (its note was still there).</summary>
    private static bool _neverOpened;

    /// <summary>The design to open: the newer of the newest autosave and the copy kept of the last design saved or opened.</summary>
    private static LastDesign? FindLast()
    {
        string dir = Autosave.DefaultDirectory;
        if (!Directory.Exists(dir)) return null;
        LastDesign? best = null;
        foreach (var note in Directory.GetFiles(dir, "autosave-*.json").Append(LastNote))
        {
            string archive = Path.ChangeExtension(note, ".apx");
            if (!File.Exists(note) || !File.Exists(archive)) continue;
            string name = ""; DateTime when = File.GetLastWriteTimeUtc(note);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(note));
                if (doc.RootElement.TryGetProperty("DocumentName", out var n)) name = n.GetString() ?? "";
                if (doc.RootElement.TryGetProperty("SavedAtUtc", out var t) && t.TryGetDateTime(out var at)) when = at;
            }
            catch (Exception e) when (e is JsonException or IOException) { continue; }
            if (best == null || when > best.When) best = new LastDesign(archive, note, name, when, note != LastNote);
        }
        return best;
    }

    /// <summary>
    /// Before the interface is made: whether there is a last design, and its name. "" none; "?" first when the last try
    /// never ended (it is then not tried again until the visitor says so). Otherwise the note is written, which the worker
    /// waits to see in the browser's storage before the first <see cref="OpeningStep"/>.
    /// </summary>
    [JSExport]
    internal static string OpeningBegin()
    {
        if (_session == null || (_last = FindLast()) == null) return "";
        if (File.Exists(OpeningNote)) { _neverOpened = true; return "?" + _last.Name; }
        File.WriteAllText(OpeningNote, _last.Name);
        Keep(0, atOnce: true);
        return _last.Name.Length > 0 ? _last.Name : "Untitled";
    }

    /// <summary>Some of the work of opening it: 1 there is more, 0 it came to an end (well or not), 2 it is taking long.</summary>
    [JSExport]
    internal static int OpeningStep()
    {
        if (_session == null || _last == null) return 0;
        _check ??= new DesignCheck(_session, _last.Archive) { Patience = _patience };
        if (_check.Step(0.05)) return _check.TakingLong ? 2 : 1;
        if (_check.Trouble == null) OpenLast();
        return 0;
    }

    /// <summary>Once the interface is up: asks, if there is something to ask. Returns what became of the design ("" there was none).</summary>
    [JSExport]
    internal static string OpeningEnd()
    {
        if (_last == null || _wb == null) return _opened;
        if (_neverOpened) AskNeverOpened();
        else if (_check is { Finished: true }) AskTrouble();
        else { AskLong(); WorkOn(); }
        RequestFrame();
        return "asked";
    }
    private static string _opened = "";

    /// <summary>The design as worked out (or, asked for all the same, with what is wrong with it) takes the sample's place.</summary>
    private static void OpenLast()
    {
        if (_session == null || _last is not { } last) return;
        try
        {
            _session.OpenChecked(last.Archive, last.Name, last.Unsaved);
            _touched = last.Unsaved;
            _opened = $"Opened {last.Called}, the design you had open last." + (last.Unsaved ? " It has unsaved changes." : "");
            // (Its autosave stays where it is: a page's autosave always has the one name, so this page's next one is
            // written over it, and saving the design takes it away.)
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _opened = $"Could not open {last.Called}: {e.Message}"; }
        _wb?.Report(Core.Ops.ReportLevel.Info, _opened);
        _wb?.HomeView();                                          // (opened after a question: the view was the sample's)
        EndOpening();
    }

    private static void EndOpening()
    {
        _check?.Dispose(); _check = null; _last = null; _neverOpened = false;
        TryDelete(OpeningNote);
        Keep(0, atOnce: true);                                    // (at once: the page may be reloaded the next moment)
        _wb?.RequestRedraw();
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    // ---------------------------------------------------------------- the questions

    private static string When(LastDesign l) => FormattableString.Invariant($"{(l.Unsaved ? "autosaved" : "saved")} {l.When.ToLocalTime():HH:mm} on {l.When.ToLocalTime():yyyy-MM-dd}");

    /// <summary>"Save a Copy": the file as it is goes to the visitor's computer, and the question stays.</summary>
    private static void CopyOut()
    {
        if (_last is not { } l) return;
        try { Deliver(0, (l.Name.Length > 0 ? Safe(l.Name) : "Untitled") + ".apx", File.ReadAllBytes(l.Archive)); }
        catch (IOException e) { Say("The copy could not be made: " + e.Message); }
    }

    /// <summary>"Start Without It": it is put with the designs turned down (the newest ten are kept) and not opened again.</summary>
    private static void Without()
    {
        if (_last is not { } l) return;
        Autosave.SetAside(new RecoveryFile(l.Archive, l.Note, l.Name, null, l.When, 0));
        EndOpening();
    }

    private static void Ask(string title, Func<string> message, string main, Action act, bool canOpen = true)
    {
        var answers = new List<(string, Action)> { ("Save a Copy", CopyOut), ("Start Without It", Without) };
        if (canOpen) answers.Add((main, act));
        _wb!.AskInside(new InnerQuestion(title, message, answers) { StaysAfter = 0 });
    }

    private static void AskTrouble()
    {
        var l = _last!; var check = _check!;
        Ask("Your last design has a problem", () => $"{l.Called} ({When(l)}) was not opened by itself.\n\n{check.Trouble}", "Open It Anyway", OpenLast, canOpen: !check.CannotOpen);
    }

    private static void AskLong()
    {
        var l = _last!; var check = _check!;
        Ask("Your last design is taking long to open", () => FormattableString.Invariant($"{l.Called} ({When(l)}) has been worked on for {check.Seconds:F0} seconds and is not done.\n\nIt opens by itself when it is."), "Keep Waiting", KeepWaiting);
    }

    // The question goes, and comes back only when there is an end to tell of; how long it has taken is said below meanwhile.
    private static void KeepWaiting()
    {
        var l = _last!; var check = _check!;
        _wb!.AskInside(new InnerQuestion("Opening your last design", () => FormattableString.Invariant($"{l.Called}: {check.Seconds:F0} seconds so far."),
            new[] { ("Save a Copy", (Action)CopyOut), ("Start Without It", Without) }) { StaysAfter = 0 });
    }

    private static void AskNeverOpened()
    {
        var l = _last!;
        Ask("Your last design did not open last time", () => $"{l.Called} ({When(l)}) was being opened when the page stopped or was closed, so it was not tried again by itself.", "Try Again", () =>
        {
            _neverOpened = false;
            File.WriteAllText(OpeningNote, l.Name);
            _check = new DesignCheck(_session!, l.Archive) { Patience = _patience };
            KeepWaiting();
            WorkOn();
        });
    }

    /// <summary>The rest of the work, between frames, with a question up; the design opens when it is done.</summary>
    private static void WorkOn()
    {
        var check = _check!;
        double said = 0;
        SlicedWork.Add(seconds =>
        {
            if (_check != check) { Beat(done: true); return (false, true); }      // turned down meanwhile
            Beat();
            if (check.Step(seconds))
            {
                bool show = check.Seconds - said >= 1;                          // the seconds in the question go on
                if (show) said = check.Seconds;
                return (true, show);
            }
            _wb!.EndQuestion();
            if (check.Trouble == null) OpenLast(); else AskTrouble();
            Beat(done: true);
            return (false, true);
        });
    }

    // ---------------------------------------------------------------- what is kept for next time

    /// <summary>From here on a copy is kept of the design last saved, or opened from a file.</summary>
    private static void KeepLast()
    {
        _session!.Saved += () => CopyLast(_session.FilePath);
        _session.DocumentReplaced += () => CopyLast(_session.FilePath);
    }

    private static void CopyLast(string? path)
    {
        if (path == null || _sweeping || _session == null || !path.StartsWith(FilesRoot + "/", StringComparison.Ordinal) || !path.EndsWith(".apx", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Directory.CreateDirectory(Autosave.DefaultDirectory);
            File.Copy(path, LastPath, overwrite: true);
            File.WriteAllText(LastNote, new System.Text.Json.Nodes.JsonObject { ["DocumentName"] = _session.Doc.Name, ["SavedAtUtc"] = DateTime.UtcNow }.ToJsonString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* (nothing is lost: the design is in its file) */ }
    }

    /// <summary>Tells the page that the worker still answers while a design is being opened (its own watch, page.js).</summary>
    [JSImport("beat", "tarazed-host")]
    private static partial void Beat(bool done = false);
}
