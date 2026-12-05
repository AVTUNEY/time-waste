using System.Reflection;
using System.Runtime.CompilerServices;

namespace RuntimeAsyncBench;

/// <summary>
/// Sanity checks so you know what you're actually measuring.
/// Classic async methods carry [AsyncStateMachine] and have a generated state-machine type.
/// Runtime-async methods don't.
/// </summary>
internal static class Checks
{
    public static string DescribeCompileMode()
    {
        MethodInfo method = typeof(ChainBenchmarks).GetMethod(
            nameof(ChainBenchmarks.TaskChain), BindingFlags.Static | BindingFlags.NonPublic)!;

        bool hasStateMachine = method.GetCustomAttribute<AsyncStateMachineAttribute>() is not null;
        string flag =
#if RUNTIME_ASYNC
            "on";
#else
            "off";
#endif
        return $"Runtime {Environment.Version} | build flag runtime-async={flag} | " +
               $"state machine emitted: {(hasStateMachine ? "YES (classic async)" : "NO (runtime async)")} | " +
               $"impl flags: {method.MethodImplementationFlags}";
    }

    /// <summary>
    /// Runs the chains long enough for tiered compilation to produce Tier-1 code,
    /// so DOTNET_JitDisasm shows the same optimized code the benchmarks ran.
    /// </summary>
    public static async Task WarmAsync()
    {
        long sum = 0;
        for (int round = 0; round < 20; round++)
        {
            for (int i = 0; i < 50_000; i++)
                sum += await ChainBenchmarks.TaskChain(5);
            await Task.Delay(20); // give the tiering background thread time to recompile
        }
        Console.WriteLine($"{DescribeCompileMode()} | checksum {sum}");
    }

    public static void Run()
    {
        Console.WriteLine(DescribeCompileMode());
        Console.WriteLine();

        const int depth = 10;
        try
        {
            ChainBenchmarks.ThrowingChain(depth).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException ex)
        {
            string[] frames = (ex.StackTrace ?? "")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("at "))
                .ToArray();

            Console.WriteLine($"Exception through a {depth}-level async chain: {frames.Length} stack frames");
            Console.WriteLine();
            Console.WriteLine(ex.StackTrace);
        }

        // Live stack trace, captured while the innermost method is still running
        // (the scenario from the .NET docs: three nested async methods).
        Console.WriteLine();
        var live = LiveOuter().GetAwaiter().GetResult();
        Console.WriteLine($"Live stack trace inside 3 nested async methods: {live.FrameCount} frames");
        foreach (var frame in live.GetFrames())
        {
            var m = frame.GetMethod();
            Console.WriteLine($"   at {m?.DeclaringType?.Name}.{m?.Name}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<System.Diagnostics.StackTrace> LiveOuter() => await LiveMiddle();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<System.Diagnostics.StackTrace> LiveMiddle() => await LiveInner();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<System.Diagnostics.StackTrace> LiveInner()
    {
        await Task.CompletedTask;
        return new System.Diagnostics.StackTrace();
    }
}
