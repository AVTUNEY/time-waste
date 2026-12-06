using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;

namespace Paramore.Brighter.RuntimeAsync.Benchmarks;

[MemoryDiagnoser]
public class ConfigureAwaitBenchmarks
{
    private const int Depth = 6;
    private static bool s_continueOnCapturedContext;

    [Benchmark(Baseline = true)]
    public Task<int> PlainAwait() => Plain(Depth);

    [Benchmark]
    public Task<int> ConfigureAwait_ConstantFalse() => ConstantFalse(Depth);

    [Benchmark]
    public Task<int> ConfigureAwait_FromField() => FromField(Depth);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<int> Plain(int depth)
        => depth == 0 ? 1000 : await Plain(depth - 1) + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<int> ConstantFalse(int depth)
        => depth == 0 ? 1000 : await ConstantFalse(depth - 1).ConfigureAwait(false) + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<int> FromField(int depth)
        => depth == 0 ? 1000 : await FromField(depth - 1).ConfigureAwait(s_continueOnCapturedContext) + 1;
}
