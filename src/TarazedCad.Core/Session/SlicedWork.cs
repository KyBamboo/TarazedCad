namespace TarazedCad.Core.Session;

/// <summary>
/// Long work in a program that cannot start threads (the browser version runs on one). Such work is handed here
/// instead of to a thread of its own, and the host runs it a slice at a time between everything else it does:
/// a few hundredths of a second, then input and frames get their turn, then the next slice. The desktop, which has
/// threads, never uses this (<see cref="Required"/> stays false there).
/// </summary>
public static class SlicedWork
{
    /// <summary>
    /// One piece of work: given about this many seconds, does that much and says whether there is more to do and
    /// whether it has something new to show (the host then draws a frame).
    /// </summary>
    public delegate (bool More, bool Show) Job(double seconds);

    private static readonly List<Job> Jobs = new();

    /// <summary>True in a host without threads: long work must be handed to <see cref="Add"/>, not to a thread.</summary>
    public static bool Required { get; set; }

    /// <summary>Raised when work is handed over, so a host that has stopped asking for slices starts again.</summary>
    public static event Action? Started;

    public static void Add(Job job)
    {
        lock (Jobs) Jobs.Add(job);
        Started?.Invoke();
    }

    /// <summary>Whether any work is waiting.</summary>
    public static bool Any { get { lock (Jobs) return Jobs.Count > 0; } }

    /// <summary>
    /// Works every job for its share of about <paramref name="seconds"/>, and drops those that are done. Returns
    /// whether any remain and whether any had something new to show. A job that throws is dropped (it says why itself).
    /// </summary>
    public static (bool More, bool Show) Slice(double seconds)
    {
        Job[] now;
        lock (Jobs) now = Jobs.ToArray();
        if (now.Length == 0) return (false, false);
        bool show = false;
        double each = seconds / now.Length;
        foreach (var job in now)
        {
            bool more;
            try { var r = job(each); more = r.More; show |= r.Show; }
            catch (Exception e) when (e is not OutOfMemoryException) { Console.Error.WriteLine("Sliced work given up: " + e); more = false; show = true; }
            if (!more) lock (Jobs) Jobs.Remove(job);
        }
        return (Any, show);
    }
}
