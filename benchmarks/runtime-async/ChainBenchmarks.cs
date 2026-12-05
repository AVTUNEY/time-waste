using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace RuntimeAsyncBench;

/// <summary>
/// Pure user-code async chains, Depth levels deep.
/// Covers the three paths the community numbers talk about:
/// synchronous completion, real suspension, and exceptions through the chain.
/// </summary>
[MemoryDiagnoser]
public class ChainBenchmarks
{
    [Params(1, 5, 20)]
    public int Depth;

    [GlobalSetup]
    public void Setup() => Console.WriteLine($"// {Checks.DescribeCompileMode()}");

    // --- 1. Everything completes synchronously (no real suspension) ---

    [Benchmark]
    public Task<int> CompletedChain_Task() => TaskChain(Depth);

    [Benchmark]
    public ValueTask<int> CompletedChain_ValueTask() => ValueTaskChain(Depth);

    // --- 2. The bottom of the chain really suspends ---

    [Benchmark]
    public Task<int> YieldAtBottom() => YieldChain(Depth);

    // --- 3. Exception thrown at the bottom, caught at the top ---

    [Benchmark]
    public async Task<int> ExceptionThroughChain()
    {
        try
        {
            return await ThrowingChain(Depth);
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    // Results start at 1000 so Task<int> result caching for small values doesn't hide allocations.

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async Task<int> TaskChain(int depth)
        => depth == 0 ? 1000 : await TaskChain(depth - 1) + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async ValueTask<int> ValueTaskChain(int depth)
        => depth == 0 ? 1000 : await ValueTaskChain(depth - 1) + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async Task<int> YieldChain(int depth)
    {
        if (depth == 0)
        {
            await Task.Yield();
            return 1000;
        }
        return await YieldChain(depth - 1) + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async Task<int> ThrowingChain(int depth)
    {
        if (depth == 0)
            throw new InvalidOperationException("bottom of the chain");
        return await ThrowingChain(depth - 1) + 1;
    }
}
