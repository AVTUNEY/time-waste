using System.Runtime.CompilerServices;
using System.Threading.Channels;
using BenchmarkDotNet.Attributes;

namespace RuntimeAsyncBench;

/// <summary>
/// User code (a few async levels deep) awaiting real framework async APIs.
/// One community test reported that classic user code on top of a runtime-async BCL
/// (the net11-classic job) was slower than .NET 10. These benchmarks check that.
/// All of these complete synchronously, so they measure async overhead, not I/O.
/// </summary>
[MemoryDiagnoser]
public class BclAsyncBenchmarks
{
    private const int UserDepth = 3;

    private readonly byte[] _source = new byte[4096];
    private readonly byte[] _buffer = new byte[4096];
    private MemoryStream _stream = null!;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly Channel<int> _channel = Channel.CreateUnbounded<int>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    [GlobalSetup]
    public void Setup()
    {
        Console.WriteLine($"// {Checks.DescribeCompileMode()}");
        _stream = new MemoryStream(_source, writable: false);
    }

    [Benchmark]
    public Task<int> MemoryStream_ReadAsync() => ReadThroughLayers(UserDepth);

    [Benchmark]
    public Task<int> SemaphoreSlim_WaitAsync() => LockThroughLayers(UserDepth);

    [Benchmark]
    public Task<int> Channel_ReadAsync() => ChannelThroughLayers(UserDepth);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<int> ReadThroughLayers(int depth)
    {
        if (depth == 0)
        {
            _stream.Position = 0;
            return await _stream.ReadAsync(_buffer.AsMemory());
        }
        return await ReadThroughLayers(depth - 1) + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<int> LockThroughLayers(int depth)
    {
        if (depth == 0)
        {
            await _semaphore.WaitAsync();
            try { return 1000; }
            finally { _semaphore.Release(); }
        }
        return await LockThroughLayers(depth - 1) + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<int> ChannelThroughLayers(int depth)
    {
        if (depth == 0)
        {
            _channel.Writer.TryWrite(1000);
            return await _channel.Reader.ReadAsync();
        }
        return await ChannelThroughLayers(depth - 1) + 1;
    }
}
