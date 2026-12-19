namespace TarazedCad.Compression.Draco;

/// <summary>
/// Records which coding features a decode used (connectivity method, entropy schemes, attribute decoders,
/// prediction schemes, transforms). Off unless a test installs a sink; used to check test-data coverage.
/// </summary>
internal static class DracoTrace
{
    [ThreadStatic] private static HashSet<string>? Sink;

    /// <summary>Starts recording on the calling thread (tests reach this through reflection).</summary>
    internal static HashSet<string> Start() => Sink = new HashSet<string>();
    internal static void Stop() => Sink = null;

    internal static void Note(string feature) => Sink?.Add(feature);
}
