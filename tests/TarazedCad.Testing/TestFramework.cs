using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace TarazedCad.Testing;

/// <summary>Marks a public static or instance method (no parameters) as a test.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute
{
    public string? Skip { get; init; }
}

public sealed class AssertionException : Exception
{
    public AssertionException(string message) : base(message) { }
}

/// <summary>Thrown by <see cref="Assert.Skip"/>: the test cannot run here (e.g. no GPU); reported as skipped, not failed.</summary>
public sealed class SkipException : Exception
{
    public SkipException(string message) : base(message) { }
}

/// <summary>Tiny assertion library (the repo builds with zero NuGet packages, so no xUnit).</summary>
public static class Assert
{
    public static void True(bool cond, string? msg = null, [CallerArgumentExpression(nameof(cond))] string? expr = null)
    { if (!cond) throw new AssertionException(msg ?? $"Expected true: {expr}"); }
    public static void False(bool cond, string? msg = null, [CallerArgumentExpression(nameof(cond))] string? expr = null)
    { if (cond) throw new AssertionException(msg ?? $"Expected false: {expr}"); }
    public static void Equal<T>(T expected, T actual, string? msg = null)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new AssertionException((msg == null ? "" : msg + ": ") + $"Expected <{expected}> but was <{actual}>"); }
    public static void NotEqual<T>(T a, T b, string? msg = null)
    { if (EqualityComparer<T>.Default.Equals(a, b)) throw new AssertionException(msg ?? $"Expected values to differ: <{a}>"); }
    public static void Near(double expected, double actual, double tol, string? msg = null)
    { if (!(Math.Abs(expected - actual) <= tol)) throw new AssertionException((msg == null ? "" : msg + ": ") + $"Expected {expected} ± {tol} but was {actual} (Δ={actual - expected:G4})"); }
    public static void RelNear(double expected, double actual, double relTol, string? msg = null)
    { if (!(Math.Abs(expected - actual) <= relTol * Math.Max(Math.Abs(expected), 1e-12))) throw new AssertionException((msg == null ? "" : msg + ": ") + $"Expected {expected:R} (±{relTol:G3} of it) but was {actual:R} ({(actual - expected) / expected:G3} of it off)"); }
    public static void NotNull(object? o, string? msg = null, [CallerArgumentExpression(nameof(o))] string? expr = null)
    { if (o is null) throw new AssertionException(msg ?? $"Expected non-null: {expr}"); }
    public static void Null(object? o, string? msg = null) { if (o is not null) throw new AssertionException(msg ?? $"Expected null but was {o}"); }
    public static T Throws<T>(Action a, string? msg = null) where T : Exception
    {
        try { a(); }
        catch (T e) { return e; }
        catch (Exception e) { throw new AssertionException(msg ?? $"Expected {typeof(T).Name} but got {e.GetType().Name}: {e.Message}"); }
        throw new AssertionException(msg ?? $"Expected {typeof(T).Name} but nothing was thrown");
    }
    public static void Empty<T>(IEnumerable<T> items, string? msg = null)
    { var l = items.ToList(); if (l.Count != 0) throw new AssertionException(msg ?? $"Expected empty but had {l.Count}: {string.Join("; ", l.Take(5))}"); }
    public static void Fail(string msg) => throw new AssertionException(msg);
    /// <summary>Ends the test as skipped with <paramref name="reason"/> (for requirements only known at run time).</summary>
    public static void Skip(string reason) => throw new SkipException(reason);
}

/// <summary>Discovers [Test] methods in the calling assembly and runs them. Usage: return TestRunner.Run(args);</summary>
public static class TestRunner
{
    public static int Run(string[] args, Assembly? assembly = null)
    {
        assembly ??= Assembly.GetCallingAssembly();
        var filter = args.FirstOrDefault(a => !a.StartsWith('-'));
        var tests = assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
                .Select(m => (Type: t, Method: m)))
            .Where(x => filter == null || $"{x.Type.Name}.{x.Method.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Type.FullName).ThenBy(x => x.Method.MetadataToken)
            .ToList();
        int pass = 0, fail = 0, skip = 0;
        var total = Stopwatch.StartNew();
        foreach (var (type, method) in tests)
        {
            var name = $"{type.Name}.{method.Name}";
            var attr = method.GetCustomAttribute<TestAttribute>()!;
            if (attr.Skip != null) { skip++; Console.WriteLine($"  SKIP {name}: {attr.Skip}"); continue; }
            var sw = Stopwatch.StartNew();
            try
            {
                var target = method.IsStatic ? null : Activator.CreateInstance(type);
                var r = method.Invoke(target, null);
                if (r is Task task) task.GetAwaiter().GetResult();
                (target as IDisposable)?.Dispose();
                pass++;
                Console.WriteLine($"  PASS {name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (TargetInvocationException tie) when (tie.InnerException is SkipException se)
            {
                skip++;
                Console.WriteLine($"  SKIP {name}: {se.Message}");
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                fail++;
                Report(name, tie.InnerException);
            }
            catch (SkipException se)
            {
                skip++;
                Console.WriteLine($"  SKIP {name}: {se.Message}");
            }
            catch (Exception e)
            {
                fail++;
                Report(name, e);
            }
        }
        Console.WriteLine($"\n{pass} passed, {fail} failed, {skip} skipped in {total.Elapsed.TotalSeconds:F1}s");
        return fail == 0 ? 0 : 1;
    }

    private static void Report(string name, Exception e)
    {
        Console.WriteLine($"  FAIL {name}: {e.GetType().Name}: {e.Message}");
        var st = e.StackTrace?.Split('\n').Take(6);
        if (st != null) foreach (var l in st) Console.WriteLine("       " + l.Trim());
    }
}
