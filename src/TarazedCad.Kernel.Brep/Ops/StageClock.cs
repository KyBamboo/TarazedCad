using System.Diagnostics;

namespace TarazedCad.Kernel.Brep;

/// <summary>
/// A stopwatch for the last-resort ways that are made of many steps (WholeFaces, MitredFromPieces): where the time
/// of one round goes, stage by stage. Off unless a test turns it on (<see cref="Start"/>); nothing is decided by it.
/// </summary>
internal static class StageClock
{
    [ThreadStatic] private static List<(string Stage, double Ms)>? _log;
    [ThreadStatic] private static Stopwatch? _watch;

    /// <summary>Starts recording on this thread; <paramref name="deep"/>: the steps inside each combining of two bodies as well (their time then goes to them and not to the stage they are part of).</summary>
    internal static void Start(bool deep = false) { _log = new(); _watch = Stopwatch.StartNew(); _deep = deep; }
    [ThreadStatic] private static bool _deep;

    /// <summary>A mark inside a step that the stages are made of: kept only when recording deep.</summary>
    internal static void Inner(string stage) { KernelWork.Check(); if (_deep) Mark(stage); }

    /// <summary>The time since the last mark goes to this stage.</summary>
    /// <remarks>
    /// The marks stand between the steps of the long ways, so they are where such work stops when it is no longer
    /// wanted (a preview superseded by a newer change: KernelWork). Only work given a token stops; the window's never.
    /// </remarks>
    internal static void Mark(string stage)
    {
        KernelWork.Check();
        if (_log == null || _watch == null) return;
        _log.Add((stage, _watch.Elapsed.TotalMilliseconds));
        _watch.Restart();
    }

    /// <summary>Stops recording and gives what was recorded, the same stage's marks added up, in the order first seen.</summary>
    internal static List<(string Stage, double Ms)> Stop()
    {
        var all = _log ?? new();
        _log = null; _watch = null;
        var sums = new List<(string Stage, double Ms)>();
        foreach (var (stage, ms) in all)
        {
            int i = sums.FindIndex(x => x.Stage == stage);
            if (i < 0) sums.Add((stage, ms)); else sums[i] = (stage, sums[i].Ms + ms);
        }
        return sums;
    }
}
