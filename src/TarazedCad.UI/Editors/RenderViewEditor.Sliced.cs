using TarazedCad.Core.Ops;
using TarazedCad.Imaging;
using TarazedCad.Rendering;
using TarazedCad.UI.Toolkit;

namespace TarazedCad.UI.Editors;

// The render where the program has one thread (PlatformLimits.OneThread: the browser version). The desktop hands a
// render to other threads (Start); here the same tracer is worked in slices of a few hundredths of a second, each
// asked for by the host when it has nothing else to do (WorkSlice), with frames drawn in between: the picture fills
// in and sharpens while the menus, the views and every other workspace stay in use. Leaving the Render workspace does
// not stop it. It always traces the scene as it stood when Render was pressed.
public sealed partial class RenderViewEditor
{
    /// <summary>The render in hand.</summary>
    private sealed class SlicedJob
    {
        public required PathTracer Tracer;
        public required RenderScene Scene;
        public required RenderSettings Asked;     // the settings Render was pressed with (the quick look renders fewer)
        public required string Key;               // size, samples and style: what the question is answered for
        public bool Quick;
        public double PreviewAt, StatusAt, PreviewCost;
        public double BaseSeconds = -1, BaseFraction;   // where the tracer stood after its first slice (the estimate starts there)
        public bool SaidFinishing;
        public int ShownPass = -1;
    }

    /// <summary>The question put before a long render: how long it will take, and the quick look offered in its place.</summary>
    private sealed record Question(double Seconds, RenderSettings Full, double QuickSeconds, RenderSettings? Quick);

    private SlicedJob? _job;
    private Question? _question;
    /// <summary>The status line of the picture made in slices: while it renders, when it is done, when it was stopped. Null on the desktop.</summary>
    private string? _slicedStatus;
    /// <summary>The picture on show was made in slices (it has a Close button, and stays when the workspace is come back to).</summary>
    private bool _slicedPicture;
    /// <summary>What the question was last answered for (<see cref="SlicedJob.Key"/>), and whether the answer was the quick look.</summary>
    private string? _answeredFor;
    private bool _answeredQuick;

    /// <summary>A render estimated to take longer than this is asked about first.</summary>
    internal static double AskAboveSeconds { get; set; } = 60;

    /// <summary>A render in slices is in hand (running, or waiting for the answer to its question).</summary>
    public bool IsSliced => _job != null;
    /// <summary>The picture on show stays when the Render workspace is come back to (see Workbench.OpenWorkspace).</summary>
    public bool KeepsPicture => _slicedPicture && (_job != null || (_lastImage != null && !_dirty));
    /// <summary>The question about a long render is on show (the render waits for its answer).</summary>
    public bool IsAsking => _question != null;
    /// <summary>How far the render in slices has got, 0 to 1.</summary>
    public double SlicedFraction => _job?.Tracer.StepsFraction ?? 0;

    private void StartSliced(RenderScene scene, RenderSettings settings, string key)
    {
        // A question already answered for this size and quality is not asked again (a light moved, Render pressed twice).
        bool quick = _answeredFor == key && _answeredQuick;
        Begin(scene, settings, key, quick);
    }

    private void Begin(RenderScene scene, RenderSettings asked, string key, bool quick)
    {
        var st = quick ? QuickLook(asked) ?? asked : asked;
        st = st.Clone();
        st.Device = RenderDevice.Cpu;
        st.Threads = 1;
        var tracer = new PathTracer(scene, st);
        tracer.BeginSteps();
        _job = new SlicedJob { Tracer = tracer, Scene = scene, Asked = asked, Key = key, Quick = quick && QuickLook(asked) != null };
        _question = null;
        _slicedPicture = true;
        _slicedStatus = "Preparing the picture…";
        _clock.Restart();
        Wb.RequestRedraw();
    }

    /// <summary>
    /// The quick look offered in place of a long render: the same picture with its longer side at most 640 pixels and
    /// at most 32 samples. Null when the settings are already that small.
    /// </summary>
    internal static RenderSettings? QuickLook(RenderSettings st)
    {
        double k = Math.Min(1.0, 640.0 / Math.Max(st.Width, st.Height));
        int samples = Math.Min(st.SamplesPerPixel, 32);
        if (k >= 1.0 && samples == st.SamplesPerPixel) return null;
        var q = st.Clone();
        q.Width = Math.Max(16, (int)Math.Round(st.Width * k));
        q.Height = Math.Max(16, (int)Math.Round(st.Height * k));
        q.SamplesPerPixel = samples;
        return q;
    }

    /// <summary>
    /// One slice of the render: the host calls this when it has nothing else to do, with the time it can spare.
    /// Returns whether there is something new to show (a frame is wanted). Does nothing when no render is in hand or
    /// its question is waiting for an answer.
    /// </summary>
    public bool WorkSlice(double budgetSeconds)
    {
        var job = _job;
        if (job == null || _question != null) return false;
        var tr = job.Tracer;
        bool more = tr.Step(budgetSeconds);
        double now = _clock.Elapsed.TotalSeconds;
        if (!more)
        {
            Show(tr.StepsImage!);
            _progress = tr.StepsProgress;
            var st = tr.Settings;
            _slicedStatus = $"Done · {st.Width} × {st.Height} · {st.SamplesPerPixel} samples · {Duration(now)}" + (job.Quick ? " · quick look" : "");
            tr.Dispose();
            _job = null;
            return true;
        }
        // The first second of work is a fair sample of the whole (the tiles are taken spread over the picture): a
        // render that will take long is held here and asked about, with the quick look offered in the same question.
        // The very first slice is left out of the sum: it also pays for whatever the program sets up on first use.
        if (job.BaseSeconds < 0) { job.BaseSeconds = tr.StepsSeconds; job.BaseFraction = tr.StepsFraction; }
        else if (_answeredFor != job.Key && tr.StepsSeconds - job.BaseSeconds >= 0.8 && tr.StepsFraction > job.BaseFraction)
        {
            double all = (tr.StepsSeconds - job.BaseSeconds) / (tr.StepsFraction - job.BaseFraction) * 1.15;
            if (all > AskAboveSeconds)
            {
                var quick = QuickLook(job.Asked);
                double share = quick == null ? 1 : (double)quick.Width * quick.Height * quick.SamplesPerPixel / ((double)job.Asked.Width * job.Asked.Height * job.Asked.SamplesPerPixel);
                _question = new Question(all, job.Asked, all * share, quick != null && share < 0.5 ? quick : null);
                _slicedStatus = "Waiting for your answer";
                return true;
            }
            _answeredFor = job.Key; _answeredQuick = false;     // short enough: no question for this size and quality
        }
        if (tr.StepsFinishing && !job.SaidFinishing)
        {
            // The next slice takes the noise out of the whole picture in one go: say so first.
            job.SaidFinishing = true;
            _slicedStatus = "Finishing: taking the noise out…";
            return true;
        }
        var p = tr.StepsProgress;
        // A new picture at the end of each pass, and during a pass about once a second, less often when making the
        // preview itself is slow (a large picture), so that showing the work never takes more than a tenth of it.
        if (p.Pass != job.ShownPass || now - job.PreviewAt >= Math.Max(1.0, 10 * job.PreviewCost))
        {
            double t0 = _clock.Elapsed.TotalSeconds;
            Show(tr.StepsPreview());
            job.PreviewCost = _clock.Elapsed.TotalSeconds - t0;
            job.PreviewAt = _clock.Elapsed.TotalSeconds; job.ShownPass = p.Pass;
            _progress = p;
            _slicedStatus = SlicedLine(tr, now);
            job.StatusAt = now;
            return true;
        }
        if (now - job.StatusAt >= 0.5) { job.StatusAt = now; _slicedStatus = SlicedLine(tr, now); return true; }
        return false;
    }

    /// <summary>"Rendering · 37 % · 12 of 32 samples · 1m 05s · about 2m 10s left".</summary>
    private static string SlicedLine(PathTracer tr, double elapsed)
    {
        double f = tr.StepsFraction;
        var st = tr.Settings;
        string line = $"Rendering · {f * 100:0} % · {(int)(f * st.SamplesPerPixel)} of {st.SamplesPerPixel} samples · {Duration(elapsed)}";
        if (f > 0.02) line += $" · about {Duration(elapsed * (1 - f) / f)} left";
        return line;
    }

    /// <summary>Hands a picture to the canvas (tone-mapped as the settings say) and keeps it for Save Image.</summary>
    private void Show(Image img)
    {
        var (exposure, tone) = _display;
        var bytes = img.ToSrgb8((float)exposure, tone);
        lock (_gate) { _pending = bytes; _pw = img.Width; _ph = img.Height; _lastImage = img; }
        _dirty = false;
        Wb.RequestRedraw();
    }

    /// <summary>Stops the render in slices: the picture so far stays on show and can be saved.</summary>
    private void StopSliced()
    {
        var job = _job;
        if (job == null) return;
        _job = null;
        bool asking = _question != null;
        _question = null;
        try
        {
            double f = job.Tracer.StepsFraction;
            if (!asking && f > 0)
            {
                Show(job.Tracer.StepsPreview());
                _slicedStatus = $"Stopped at {f * 100:0} % · {(int)(f * job.Tracer.Settings.SamplesPerPixel)} of {job.Tracer.Settings.SamplesPerPixel} samples";
            }
            else _slicedStatus = null;
        }
        finally { job.Tracer.Dispose(); }
        Wb.RequestRedraw();
    }

    /// <summary>
    /// The render in slices has failed (the host caught what a slice threw): it is given up, the reason is said, and
    /// the program carries on.
    /// </summary>
    public void GiveUpSliced(string why)
    {
        var job = _job;
        _job = null; _question = null;
        job?.Tracer.Dispose();
        _slicedStatus = "The render stopped: " + why;
        Wb.Session.Report(ReportLevel.Error, _slicedStatus);
        Wb.RequestRedraw();
    }

    /// <summary>The answer to the question: render as asked (true) or the quick look (false).</summary>
    internal void Answer(bool asAsked)
    {
        var job = _job; var q = _question;
        if (job == null || q == null) return;
        _answeredFor = job.Key; _answeredQuick = !asAsked;
        _question = null;
        if (asAsked) { _slicedStatus = "Rendering…"; Wb.RequestRedraw(); return; }    // the job goes on from where it was held
        job.Tracer.Dispose();
        _job = null;
        Begin(job.Scene, job.Asked, job.Key, quick: true);
    }

    /// <summary>The question dismissed: nothing is rendered.</summary>
    internal void AnswerCancel()
    {
        var job = _job;
        _job = null; _question = null;
        job?.Tracer.Dispose();
        _slicedStatus = null;
        _dirty = true;
        Wb.RequestRedraw();
    }

    /// <summary>What the question says, for the card and for the tests.</summary>
    internal (string Line, string Full, string? Quick)? QuestionText => _question is not { } q ? null :
        ($"This picture will take about {Duration(q.Seconds)} here.",
         $"Render it ({q.Full.Width} × {q.Full.Height}, {q.Full.SamplesPerPixel} samples)",
         q.Quick == null ? null : $"Quick look, about {Duration(q.QuickSeconds)} ({q.Quick.Width} × {q.Quick.Height}, {q.Quick.SamplesPerPixel} samples)");

    /// <summary>Over the picture made in slices: how far it is, and Stop; afterwards Close, which puts the picture away.</summary>
    private void DrawSlicedOverlay(Rect image)
    {
        if (!_slicedPicture || IsAnimating) return;
        if (_job != null)
        {
            var track = new Rect(image.X, image.Bottom + 4, image.W, 3);
            P.FillRect(track, Col.White.WithAlpha(0.25f));
            P.FillRect(new Rect(track.X, track.Y, (float)(track.W * SlicedFraction), 3), T.Accent);
        }
        if (_question != null) return;
        var button = new Rect(image.Right - 90, image.Y - 24, 90, 22);
        var prev = Ui.Layer; Ui.Layer = 50;
        Ui.Block(button, 50);
        if (_job != null)
        {
            if (Ui.Button(button, "Stop", "close", ButtonStyle.Normal, true, "Stop here; the picture so far stays and can be saved", idOverride: "sliced:stop")) Stop();
        }
        else if (Ui.Button(button, "Close", "close", ButtonStyle.Normal, true, "Put the picture away and go back to the view (Save Image first to keep it)", idOverride: "sliced:close"))
            MarkDirty();
        Ui.Layer = prev;
    }

    /// <summary>The question about a long render, as a card in the middle of the canvas.</summary>
    private void DrawSlicedQuestion(Rect r)
    {
        if (QuestionText is not { } text) return;
        float w = Math.Min(460, r.W - 16), h = text.Quick != null ? 196 : 162;
        var card = new Rect(r.CenterX - w / 2, r.CenterY - h / 2, w, h);
        var prev = Ui.Layer; Ui.Layer = 50;
        Ui.Block(card, 50);
        P.Shadow(card, 6, 16, T.Shadow);
        P.FillRoundRect(card, 6, T.Panel);
        var body = card.Inset(16, 12);
        P.TextIn(text.Line, new Rect(body.X, body.Y, body.W, 24), T.Text, HAlign.Left, FontSize.Normal);
        P.TextWrapped("A page works on one processor thread; the desktop app is several times faster. You can carry on working while it renders, and stop it at any time: the picture so far is kept.",
            new Rect(body.X, body.Y + 28, body.W, 54), T.TextDim, FontSize.Small);
        float y = body.Y + 88;
        if (Ui.Button(new Rect(body.X, y, body.W, 28), text.Full, "render", ButtonStyle.Primary, idOverride: "sliced:full")) Answer(asAsked: true);
        y += 34;
        if (text.Quick != null)
        {
            if (Ui.Button(new Rect(body.X, y, body.W, 28), text.Quick, "render", idOverride: "sliced:quick")) Answer(asAsked: false);
            y += 34;
        }
        if (Ui.Button(new Rect(body.Right - 90, y, 90, 26), "Cancel", idOverride: "sliced:cancel") || Ui.In.TakeKey("Escape")) AnswerCancel();
        Ui.Layer = prev;
    }
}
