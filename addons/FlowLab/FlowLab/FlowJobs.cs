using System.Diagnostics;
using System.Runtime.CompilerServices;
using TarazedCad.Core.Ops;
using TarazedCad.Core.Session;
using TarazedCad.Flow;

namespace FlowLab;

/// <summary>
/// Runs flow studies in the background, one thread each, so the window stays free while the fluid is worked out
/// (seconds to many minutes). The thread only works out the fluid; everything that touches the design is handed to
/// the window's own thread (IUiHost.Post): twice a second how far along it is, every few seconds a preview of the
/// result, and the result at the end. Stop keeps what it has (marked as stopped before settling). A run whose design is
/// closed (its tab shut) stops by itself and hands nothing over.
/// </summary>
public static class FlowJobs
{
    /// <summary>How often a preview of the result is handed to the design while a study runs (seconds).</summary>
    public static double PreviewEvery { get; set; } = 4;

    public sealed class Job
    {
        public required CadSession Session { get; init; }
        public required string StudyId { get; init; }
        public required string Key { get; init; }
        public required FlowRun Run { get; init; }
        public CancellationTokenSource Cancel { get; } = new();
        public Thread? Thread { get; set; }
        public volatile bool Done;
        public double Progress;
        public long Steps;
        public double Seconds;
        /// <summary>Steps and time, in words, with a guess at the time left once there is enough to go on.</summary>
        public string Note => $"{Steps:N0} steps, {Time(Seconds)}" + (Progress is > 0.03 and < 0.99 && Seconds > 5 ? $", about {Time(Seconds * (1 - Progress) / Progress)} left" : "");
    }

    private static readonly ConditionalWeakTable<CadSession, Dictionary<string, Job>> Table = new();

    public static Job? Of(CadSession session, string studyId)
    {
        var jobs = Table.GetOrCreateValue(session);
        lock (jobs) return jobs.TryGetValue(studyId, out var j) && !j.Done ? j : null;
    }

    public static string Time(double s) => s < 60 ? $"{s:0} s" : s < 3600 ? $"{(int)(s / 60)} min {(int)(s % 60)} s" : $"{(int)(s / 3600)} h {(int)(s % 3600 / 60)} min";

    /// <summary>
    /// Starts a study. With <paramref name="wait"/> (or no window: a script, a test) it runs to the end here and
    /// stores the result before returning; otherwise in the background. Null when started, else why not.
    /// </summary>
    public static string? Start(OpContext ctx, FlowStudyFeature study, bool wait)
    {
        var session = ctx.Session;
        if (Of(session, study.Id) != null) return $"{study.Name} is already running.";
        if (study.Setup == null || study.CurrentKey == null)
        {
            session.Recompute();
            study = session.Doc.FindFeature(study.Id) as FlowStudyFeature ?? study;
            if (study.Setup == null || study.CurrentKey == null)
                return study.HealthMessage ?? study.MissingInput() ?? $"{study.Name} cannot be set up.";
        }
        FlowCase fc;
        try
        {
            fc = study.Setup switch
            {
                WindTunnelSetup w => FlowStudy.Prepare(w),
                PipeFlowSetup p => FlowStudy.Prepare(p),
                _ => throw new FlowRefusal("This study cannot be set up."),
            };
        }
        catch (FlowRefusal e) { return e.Message; }
        var run = new FlowRun(fc);
        var job = new Job { Session = session, StudyId = study.Id, Key = study.CurrentKey!, Run = run };
        var ui = ctx.Ui;
        if (wait || ui == null)
        {
            var sw = Stopwatch.StartNew();
            run.RunToEnd();
            job.Seconds = sw.Elapsed.TotalSeconds; job.Steps = run.Solver.Steps;
            var result = run.Result();
            Finish(session, job, FlowStore.Pack(job.Key, result), result);
            return null;
        }
        var jobs = Table.GetOrCreateValue(session);
        lock (jobs) jobs[study.Id] = job;
        study.Running = 0;
        study.RunningNote = $"{run.Solver.FluidCells:N0} fluid cells";
        ui.Redraw();
        if (SlicedWork.Required)
        {
            // No threads here (the browser version): the run is worked a slice at a time between frames instead.
            var worker = new Worker(job, ui);
            SlicedWork.Add(seconds => worker.Step(seconds));
            return null;
        }
        job.Thread = new Thread(() => Work(job, ui)) { IsBackground = true, Name = "Flow study " + study.Name, Priority = ThreadPriority.BelowNormal };
        job.Thread.Start();
        return null;
    }

    /// <summary>Asks a running study to stop; it keeps what it has. False when it was not running.</summary>
    public static bool Stop(CadSession session, string studyId)
    {
        var job = Of(session, studyId);
        if (job == null) return false;
        job.Cancel.Cancel();
        return true;
    }

    /// <summary>Waits for a study running in the background to end (tests).</summary>
    public static bool Wait(CadSession session, string studyId, TimeSpan timeout)
    {
        var jobs = Table.GetOrCreateValue(session);
        Job? job;
        lock (jobs) jobs.TryGetValue(studyId, out job);
        return job?.Thread == null || job.Thread.Join(timeout);
    }

    private static void Work(Job job, IUiHost ui)
    {
        var worker = new Worker(job, ui);
        while (worker.Step(0.25).More) { }
    }

    /// <summary>
    /// Works a run a stretch at a time: on its own thread (the desktop), or a slice between frames where there are no
    /// threads (the browser version). Everything that touches the design is posted to the window's thread.
    /// </summary>
    private sealed class Worker
    {
        private readonly Job _job;
        private readonly IUiHost _ui;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _lastTick = -1, _lastPreview, _stepSeconds;
        private bool _ended;

        public Worker(Job job, IUiHost ui) { _job = job; _ui = ui; }

        /// <summary>Works for about this many seconds. More: the run goes on; Show: something was handed to the window.</summary>
        public (bool More, bool Show) Step(double seconds)
        {
            if (_ended) return (false, false);
            var job = _job; var run = job.Run; var ui = _ui;
            bool show = false;
            try
            {
                double until = _clock.Elapsed.TotalSeconds + seconds;
                // A preview means working the whole result out and packing it: where it holds up the window (no
                // threads), it is done less often.
                double previewEvery = SlicedWork.Required ? Math.Max(PreviewEvery, 10) : PreviewEvery;
                while (run.State == RunState.Running)
                {
                    if (job.Cancel.IsCancellationRequested || job.Session.IsClosed) { run.Stop(); break; }
                    // As many steps as fit in about half the time given (at least one): a step of a large grid can
                    // take a good part of a slice on its own.
                    int n = _stepSeconds > 0 ? (int)Math.Clamp(seconds * 0.5 / _stepSeconds, 1, 2000) : 1;
                    double t0 = _clock.Elapsed.TotalSeconds;
                    run.Advance(n);
                    double t = _clock.Elapsed.TotalSeconds;
                    _stepSeconds = (t - t0) / n;
                    job.Progress = run.Progress; job.Steps = run.Solver.Steps; job.Seconds = t;
                    if (t - _lastTick >= 0.5) { _lastTick = t; ui.Post(() => Tick(job, ui)); show = true; }
                    if (t - _lastPreview >= previewEvery && run.State == RunState.Running)
                    {
                        _lastPreview = t;
                        var preview = run.Result();
                        var bytes = FlowStore.Pack(job.Key, preview);
                        ui.Post(() => Hand(job, bytes, preview));
                        show = true;
                    }
                    if (t >= until && run.State == RunState.Running) return (true, show);
                }
                End();
                return (false, true);
            }
            catch (Exception e)
            {
                _ended = true;
                ui.Post(() =>
                {
                    job.Done = true;
                    if (job.Session.IsClosed) return;
                    if (job.Session.Doc.FindFeature(job.StudyId) is FlowStudyFeature s) { s.Running = null; s.RunningNote = null; }
                    job.Session.Report(ReportLevel.Error, $"The flow run failed: {e.Message}");
                    ui.Redraw();
                });
                return (false, true);
            }
        }

        // The run is over (settled, at its limit, stopped, or its design closed): the result goes to the window.
        private void End()
        {
            if (_ended) return;
            _ended = true;
            var job = _job; var run = job.Run; var ui = _ui;
            job.Steps = run.Solver.Steps; job.Seconds = _clock.Elapsed.TotalSeconds;
            if (job.Session.IsClosed) { job.Done = true; return; }
            var result = run.Result();
            var final = FlowStore.Pack(job.Key, result);
            ui.Post(() => { job.Done = true; Finish(job.Session, job, final, result); });
        }
    }

    // On the window's thread: how far along (the timeline's bar, the panel, the status line now and then).
    private static void Tick(Job job, IUiHost ui)
    {
        if (job.Done || job.Session.IsClosed) return;
        if (job.Session.Doc.FindFeature(job.StudyId) is not FlowStudyFeature s) return;
        s.Running = job.Progress;
        s.RunningNote = job.Note;
        ui.Redraw();
    }

    // On the window's thread: a preview of the result, drawn as it stands.
    private static void Hand(Job job, byte[] bytes, FlowResult preview)
    {
        if (job.Done || job.Session.IsClosed) return;
        if (job.Session.Doc.FindFeature(job.StudyId) is not FlowStudyFeature s) return;
        FlowStore.Put(job.Session.Doc, s.AttachmentId, bytes, job.Key, preview);
        s.ResultStamp = $"{job.Key}:{job.Steps}";
        job.Session.Recompute();
        job.Session.Report(ReportLevel.Info, $"{s.Name}: {job.Progress:P0} ({job.Note}) — {FlowSummary.Numbers(preview)}");
    }

    // The result: stored in the design (which then needs saving), drawn, and said in the status line.
    private static void Finish(CadSession session, Job job, byte[] bytes, FlowResult result)
    {
        var jobs = Table.GetOrCreateValue(session);
        lock (jobs) jobs.Remove(job.StudyId);
        if (session.IsClosed) return;
        if (session.Doc.FindFeature(job.StudyId) is not FlowStudyFeature s) return;
        FlowStore.Put(session.Doc, s.AttachmentId, bytes, job.Key, result);
        s.ResultStamp = $"{job.Key}:{job.Steps}:done";
        s.Running = null; s.RunningNote = null;
        session.Recompute();
        session.MarkDirty();
        session.Report(result.State == RunState.Unstable ? ReportLevel.Warning : ReportLevel.Info,
            $"{s.Name}: {FlowSummary.State(result)} after {job.Note}. {FlowSummary.Numbers(result)}");
    }
}
