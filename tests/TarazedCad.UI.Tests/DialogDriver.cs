using TarazedCad.Kernel;
using TarazedCad.Core.Session;
using TarazedCad.Mathematics;
using TarazedCad.Testing;
using TarazedCad.UI;
using TarazedCad.UI.Screen;
using TarazedCad.UI.Toolkit;
using TarazedCad.UI.Viewport;

/// <summary>
/// A window with no screen, driven the way a hand drives it: a row of the open dialog is found by its label, and its
/// field is read, clicked, typed into, dragged, or (a list) picked from. Tests of dialogs use it so that what they
/// prove is what the mouse and keyboard do, not what setting a property does.
/// </summary>
internal sealed class DialogDriver : IDisposable
{
    public readonly AddonWorkspaceTests.NoPainter Painter = new() { Said = new List<string>(), Placed = new List<(string, float, float)>() };
    public readonly Ui Ui;
    public readonly CadSession Session;
    public readonly Workbench Wb;
    public readonly View3DEditor View;
    public readonly Rect Screen = new(0, 0, 1440, 900);

    /// <param name="exact">The exact kernel (for what a mesh cannot do, such as laying sheet metal flat), else the mesh one.</param>
    /// <param name="screen">The window's size, if not 1440 × 900.</param>
    public DialogDriver(bool exact = false, IGeometryKernel? kernel = null, Rect? screen = null)
    {
        if (screen is { } sized) Screen = sized;
        Ui = new Ui(Painter, Theme.Light);
        Session = new CadSession(kernel ?? (exact ? KernelFactory.Create(KernelChoice.Auto, out _) : KernelFactory.CreateMeshKernel()));
        View = new View3DEditor(null, new RoutePipeDialogTests.NoGpu());
        Wb = new Workbench(Session, Ui, new AddonWorkspaceTests.NoPlatform(), View);
        Frame(); Frame();
    }

    public void Dispose() => Session.Dispose();

    public void Frame(Action? input = null)
    {
        Painter.Said!.Clear(); Painter.Placed!.Clear();
        Ui.In.BeginFrame(); Ui.In.Time += 0.016;
        input?.Invoke();
        Ui.BeginFrame(); Wb.Frame(Screen); Ui.EndFrame();
    }

    public void ClickAt(float x, float y)
    {
        Frame(() => { Ui.In.Mouse = new Vec2f(x, y); });
        Frame(() => { Ui.In.Pressed[0] = true; Ui.In.Down[0] = true; });
        Frame(() => { Ui.In.Down[0] = false; Ui.In.Released[0] = true; });
        Frame();
    }

    /// <summary>The pointer put on the dialog's title, where it hovers no field (a hovered number field draws its arrows).</summary>
    public void Park()
    {
        var r = Wb.Dialog.Rect;
        Frame(() => { Ui.In.Mouse = new Vec2f(r.X + 120, r.Y + 12); });
        Frame();
    }

    /// <summary>True when the window drew this text this frame (a whole string as drawn).</summary>
    public bool Says(string text) => Painter.Said!.Contains(text);
    /// <summary>Everything the window drew this frame, as one text (a wrapped note is several strings).</summary>
    public string AllSaid => string.Join(" ", Painter.Said!);

    /// <summary>Where a text was last drawn this frame.</summary>
    public (float X, float Y) At(string text)
    {
        Assert.True(Painter.Placed!.Any(t => t.Text == text), $"the window shows \"{text}\": {string.Join(" | ", Painter.Said!.Where(t => t.Length < 40))}");
        var at = Painter.Placed!.Last(t => t.Text == text);
        return (at.X, at.Y);
    }

    // The dialog's rows: the label takes 42% of the row (Layout.PropRow), the field the rest.
    private float FieldLeft => Wb.Dialog.Rect.X + 12 + (Wb.Dialog.Rect.W - 24) * 0.42f;
    /// <summary>A point inside the field of the dialog row with this label.</summary>
    public (float X, float Y) Field(string label) => (FieldLeft + 30, At(label).Y + 4);
    /// <summary>What is written in the field of the dialog row with this label.</summary>
    public string Shown(string label)
    {
        // (Only what was drawn after the label: the dialog floats over the view, whose own words lie under it.)
        float y = At(label).Y, x0 = FieldLeft;
        int from = Painter.Placed!.FindLastIndex(t => t.Text == label);
        return string.Join("", Painter.Placed!.Skip(from + 1).Where(t => Math.Abs(t.Y - y) < 6 && t.X >= x0 && t.X < Wb.Dialog.Rect.Right && t.Text != label).Select(t => t.Text));
    }

    /// <summary>Clicks the row's field, takes all of its text, types (empty: deletes it), and leaves by clicking another row's field.</summary>
    public void Type(string label, string text, string leaveBy)
    {
        var (x, y) = Field(label);
        ClickAt(x, y);
        Assert.True(Ui.IsEditingText, $"{label} has the keyboard");
        Frame(() => { Ui.In.Mods = Mods.Ctrl; Ui.In.Keys.Add(new KeyPress("A", Mods.Ctrl, false)); });
        Ui.In.Mods = Mods.None;
        if (text.Length == 0) Frame(() => Ui.In.Keys.Add(new KeyPress("Backspace", Mods.None, false)));
        else Frame(() => Ui.In.Text.Append(text));
        var (lx, ly) = Field(leaveBy);
        ClickAt(lx, ly);
        // (The field clicked to leave by has the keyboard now; Escape gives it back without a change.)
        if (Ui.IsEditingText) Frame(() => Ui.In.Keys.Add(new KeyPress("Tab", Mods.None, false)));
        Frame(); Park();
    }

    /// <summary>Opens the row's list and clicks the entry with this name.</summary>
    public void Pick(string label, string entry)
    {
        var (x, y) = Field(label);
        ClickAt(x, y);
        Assert.True(Ui.HasPopups, $"{label}: its list is open");
        var at = Painter.Placed!.Last(t => t.Text == entry);
        ClickAt(at.X + 8, at.Y + 5);
        Frame(); Park();
    }

    /// <summary>Presses in the row's field and drags sideways, a step of pixels a frame; what is done after each frame's step is the caller's.</summary>
    public void DragField(string label, float pixelsAFrame, int frames, Action? eachFrame = null)
    {
        var (x, y) = Field(label);
        Frame(() => { Ui.In.Mouse = new Vec2f(x, y); });
        Frame(() => { Ui.In.Pressed[0] = true; Ui.In.Down[0] = true; });
        for (int k = 0; k < frames; k++)
        {
            Frame(() => { Ui.In.Down[0] = true; Ui.In.MouseDelta = new Vec2f(pixelsAFrame, 0); });
            eachFrame?.Invoke();
        }
        Frame(() => { Ui.In.Down[0] = false; Ui.In.Released[0] = true; });
        Frame(); Park();
    }
}
