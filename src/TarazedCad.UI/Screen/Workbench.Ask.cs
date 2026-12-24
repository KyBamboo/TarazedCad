using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Screen;

/// <summary>
/// A question asked in the window itself, never in a box of the browser's or the system's (the author, 23 Dec 2026: "use
/// an inner dialog, not this kind"): a title, what it is about, and a button for each answer. While it is up nothing
/// behind it takes the mouse or the keys.
/// </summary>
/// <param name="Message">Read at every frame, so it may say how long something is taking.</param>
/// <param name="Answers">From left to right. The last is the one Enter gives, and is drawn as the main one.</param>
/// <param name="Escape">Which answer Escape gives; -1 for none.</param>
public sealed record InnerQuestion(string Title, Func<string> Message, IReadOnlyList<(string Label, Action Do)> Answers, int Escape = -1)
{
    /// <summary>The question stays up when this answer is given (a copy saved while deciding).</summary>
    public int StaysAfter { get; init; } = -1;
}

public sealed partial class Workbench
{
    private InnerQuestion? _question;
    /// <summary>The question that is up, or null.</summary>
    public InnerQuestion? Question => _question;
    /// <summary>Where its buttons were drawn (for the tests' clicks).</summary>
    internal IReadOnlyList<Rect> QuestionButtons { get; private set; } = Array.Empty<Rect>();

    /// <summary>Asks in the window; a question already up gives way to it (its answers are then never given).</summary>
    public void AskInside(InnerQuestion question) { _question = question; RequestRedraw(); Wake?.Invoke(); }
    /// <summary>Takes the question down without an answer.</summary>
    public void EndQuestion() { _question = null; RequestRedraw(); }

    private bool _questionEnter, _questionEscape;
    /// <summary>At a frame's start: the keys are the question's while one is up, before anything behind it can take them.</summary>
    private void KeysForQuestion()
    {
        _questionEnter = _questionEscape = false;
        if (_question == null) return;
        _questionEnter = Ui.In.TakeKey("Enter"); _questionEscape = Ui.In.TakeKey("Escape");
        Ui.In.Keys.Clear(); Ui.In.Text.Clear();
    }

    private void DrawQuestion(Rect screen)
    {
        if (_question is not { } q) { QuestionButtons = Array.Empty<Rect>(); return; }
        const float layer = 97;
        var t = Ui.Theme;
        float w = Math.Min(480, screen.W - 24);
        string text = q.Message();
        float words = Ui.P.TextWrapped(text, new Rect(0, 0, w - 40, 2000), t.Text, FontSize.Normal, draw: false);
        float h = Math.Min(44 + words + 24 + 48, screen.H - 24);
        var r = new Rect(screen.CenterX - w / 2, screen.CenterY - h / 2, w, h);
        var prev = Ui.Layer; Ui.Layer = (int)layer;
        Ui.P.FillRect(screen, Col.Black.WithAlpha(0.25f));
        Ui.Block(screen, (int)layer);
        ModalPanel(r, q.Title, opaque: true);
        Ui.P.TextWrapped(text, new Rect(r.X + 20, r.Y + 44, r.W - 40, r.H - 44 - 56), t.Text, FontSize.Normal);
        // The buttons from the right, the main one last on the line.
        int given = -1;
        float x = r.Right - 16;
        var at = new Rect[q.Answers.Count];
        for (int i = q.Answers.Count - 1; i >= 0; i--)
        {
            float bw = Math.Max(88, Ui.P.MeasureText(q.Answers[i].Label).X + 28);
            at[i] = new Rect(x - bw, r.Bottom - 44, bw, 30);
            x -= bw + 8;
            if (Ui.Button(at[i], q.Answers[i].Label, style: i == q.Answers.Count - 1 ? ButtonStyle.Primary : ButtonStyle.Normal, idOverride: "question." + i)) given = i;
        }
        QuestionButtons = at;
        if (given < 0 && _questionEnter) given = q.Answers.Count - 1;
        if (given < 0 && _questionEscape && q.Escape >= 0) given = q.Escape;
        Ui.Layer = prev;
        if (given < 0) return;
        if (given != q.StaysAfter) _question = null;
        RequestRedraw();
        q.Answers[given].Do();
    }
}
