// The spike: the same program built for the desktop and for WebAssembly. It runs sample scripts and one heavy
// design on the Tarazed kernel alone (no OpenCascade, no window) and prints, for each, the time taken, the number of
// bodies, their volume added up and the number of triangles they are drawn with. The figures must be the same
// on both; the times are what the spike is for.
using System.Diagnostics;
using System.Reflection;
using TarazedCad.Core.Scripting;
using TarazedCad.Core.Session;
using TarazedCad.Kernel;

public static class Spike
{
    public static int Main(string[] args)
    {
        var asm = Assembly.GetExecutingAssembly();
        string dir = Path.Combine(Path.GetTempPath(), "tarazed-spike");
        Directory.CreateDirectory(dir);
        var names = asm.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal).ToList();
        Console.WriteLine($"runtime {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier} {Environment.Version}");
        var all = Stopwatch.StartNew();
        foreach (string name in names)
        {
            string file = name[(name.IndexOf("res.", StringComparison.Ordinal) + 4)..];
            string path = Path.Combine(dir, file);
            using (var from = asm.GetManifestResourceStream(name)!)
            using (var to = File.Create(path)) from.CopyTo(to);
            try
            {
                var clock = Stopwatch.StartNew();
                using var session = new CadSession(KernelFactory.Create(KernelChoice.TarazedOnly, out _));
                string said = "";
                if (file.EndsWith(".apx", StringComparison.Ordinal)) session.Open(path);
                else said = new ConsoleInterpreter(session).ExecuteScript(File.ReadAllText(path));
                var result = session.Result ?? session.Recompute();
                int failed = result.Statuses.Count(s => s.Health == TarazedCad.Core.Features.FeatureHealth.Error);
                double built = clock.Elapsed.TotalSeconds;
                double volume = 0; int triangles = 0, bodies = 0;
                foreach (var body in session.State.Bodies)
                {
                    if (body.Shape == null) continue;
                    bodies++;
                    volume += session.Kernel.MassProperties(body.Shape).Volume;
                    triangles += session.Kernel.Tessellate(body.Shape, TessellationOptions.Default).TriangleCount;
                }
                bool errors = said.Split('\n').Any(l => l.StartsWith("Error", StringComparison.Ordinal));
                Console.WriteLine($"{file,-24} {built,7:F2}s build {clock.Elapsed.TotalSeconds - built,6:F2}s measure+mesh | features {session.Doc.Features.Count} failed {failed}{(errors ? " SCRIPT ERRORS" : "")} | bodies {bodies} volume {volume:F4} triangles {triangles}");
            }
            catch (Exception e) { Console.WriteLine($"{file,-24} THREW {e.GetType().Name}: {e.Message.Split('\n')[0]}"); }
        }
        Console.WriteLine($"total {all.Elapsed.TotalSeconds:F2}s");
        return 0;
    }
}
