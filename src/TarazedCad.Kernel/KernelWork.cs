namespace TarazedCad.Kernel;

/// <summary>
/// Whether the kernel work going on in this thread is still wanted. A dialog's preview is worked out apart from the
/// window (Core's BackgroundRecompute); when a newer change comes, the older work is no longer wanted, and the
/// evaluator sets this token for the feature it is working out. A kernel looks at it between its stages and in its
/// long loops (<see cref="Check"/>) and stops there with OperationCanceledException, so a long join or fillet is not
/// carried through for nothing.
/// </summary>
/// <remarks>
/// It belongs to the thread: the window's own work never has a token set and never stops. A stop that a kernel turns
/// into a modelling failure on its way out is no harm: the evaluator never keeps what a stopped feature came to.
/// </remarks>
public static class KernelWork
{
    [ThreadStatic] private static CancellationToken _token;

    /// <summary>The token of the work in this thread (none: never cancelled).</summary>
    public static CancellationToken Token { get => _token; set => _token = value; }

    /// <summary>Stops the work in this thread, with OperationCanceledException, when it is no longer wanted.</summary>
    public static void Check() => _token.ThrowIfCancellationRequested();
}
