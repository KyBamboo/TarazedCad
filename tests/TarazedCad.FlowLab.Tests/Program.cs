using TarazedCad.Testing;

// Tests of the flow solver (addons/FlowLab/FlowLab.Core) against answers known from theory and experiment:
// flow between plates and in a round pipe, the drag of a sphere, mass kept, the grid made from meshes, and the
// refusals. `pictures` (as the filter) also writes the pictures of a run into the folder given after it.
if (args.Length > 0 && args[0] == "pictures") return TarazedCad.FlowLab.Tests.Pictures.Run(args);
// `show <file.flow>…`: a stored result's state, numbers and notes (the Flow samples' results).
if (args.Length > 0 && args[0] == "show")
{
    foreach (var file in args.Skip(1))
    {
        var stored = FlowLab.FlowStore.Unpack(File.ReadAllBytes(file));
        if (stored == null) { Console.WriteLine($"{file}: not a flow result"); continue; }
        var r = stored.Value.Result;
        Console.WriteLine($"{file}: key {stored.Value.Key}, {new FileInfo(file).Length / 1024} KB");
        Console.WriteLine($"  {FlowLab.FlowSummary.State(r)}. {FlowLab.FlowSummary.Numbers(r)}");
        foreach (var n in r.Notes) Console.WriteLine("  - " + n);
    }
    return 0;
}
return TestRunner.Run(args);
