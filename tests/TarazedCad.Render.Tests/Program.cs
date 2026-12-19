using TarazedCad.Rendering.Tests;
using TarazedCad.Testing;

if (args.Contains("--gallery")) return Gallery.Run(args);
if (args.Contains("--bench")) return Bench.Run();
if (args.Contains("--gpu-bench")) return GpuBench.Run(args);
return TestRunner.Run(args);
