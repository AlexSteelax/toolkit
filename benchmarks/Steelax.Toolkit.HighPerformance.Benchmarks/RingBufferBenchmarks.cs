using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using Steelax.Toolkit.HighPerformance.Primitives;

namespace Steelax.Toolkit.HighPerformance.Benchmarks;

/// <summary>
///     Single-element enqueue + dequeue interleaved: the array-backed <see cref="RingBuffer{TElement}" />
///     vs the inline-storage <see cref="SingleSlot{TElement}" /> at capacity 1.
/// </summary>
[MemoryDiagnoser]
[DisassemblyDiagnoser(
    maxDepth: 3,
    printSource: true,
    printInstructionAddresses: true,
    exportCombinedDisassemblyReport: true,
    exportDiff: true)]
[Config(typeof(RingBufferBenchmarks.Config))]
public class RingBufferEnqueueDequeueBenchmarks
{
    private const int Capacity = 1;

    [Params(1_000_000)]
    public int Iterations { get; set; }

    private long _check;

    private int[] _buffer = null!;

    [GlobalSetup]
    public void Setup() => _buffer = new int[Capacity];

    [Benchmark(Baseline = true)]
    public void RingBuffer()
    {
        var ring = new RingBuffer<int>(_buffer);
        var check = 0L;

        for (var i = 0; i < Iterations; i++)
        {
            check += ring.TryEnqueue(i) ? 1 : 0;
            check += ring.TryDequeue(out var value) ? value : 0;
        }

        _check = check;
    }

    [Benchmark]
    public void SingleSlotBuffer()
    {
        var ring = new SingleSlot<int>();
        var check = 0L;

        for (var i = 0; i < Iterations; i++)
        {
            check += ring.TryEnqueue(i) ? 1 : 0;
            check += ring.TryDequeue(out var value) ? value : 0;
        }

        _check = check;
    }
}

/// <summary>
///     Fill to capacity, then drain, repeated: batch enqueue/dequeue at capacity 1.
/// </summary>
[MemoryDiagnoser]
[DisassemblyDiagnoser(
    maxDepth: 3,
    printSource: true,
    printInstructionAddresses: true,
    exportCombinedDisassemblyReport: true,
    exportDiff: true)]
[Config(typeof(RingBufferBenchmarks.Config))]
public class RingBufferFillDrainBenchmarks
{
    private const int Capacity = 1;

    [Params(1_000_000)]
    public int Iterations { get; set; }

    private long _check;

    private int[] _buffer = null!;

    [GlobalSetup]
    public void Setup() => _buffer = new int[Capacity];

    [Benchmark(Baseline = true)]
    public void RingBuffer()
    {
        var ring = new RingBuffer<int>(_buffer);
        var check = 0L;

        for (var i = 0; i < Iterations; i++)
        {
            for (var j = 0; j < Capacity; j++)
                check += ring.TryEnqueue(i + j) ? 1 : 0;

            for (var j = 0; j < Capacity; j++)
                check += ring.TryDequeue(out var value) ? value : 0;
        }

        _check = check;
    }

    [Benchmark]
    public void SingleSlotBuffer()
    {
        var ring = new SingleSlot<int>();
        var check = 0L;

        for (var i = 0; i < Iterations; i++)
        {
            for (var j = 0; j < Capacity; j++)
                check += ring.TryEnqueue(i + j) ? 1 : 0;

            for (var j = 0; j < Capacity; j++)
                check += ring.TryDequeue(out var value) ? value : 0;
        }

        _check = check;
    }
}

/// <summary>
///     Overwrite-only enqueue loop with a tail read each iteration, at capacity 1.
/// </summary>
[MemoryDiagnoser]
[DisassemblyDiagnoser(
    maxDepth: 3,
    printSource: true,
    printInstructionAddresses: true,
    exportCombinedDisassemblyReport: true,
    exportDiff: true)]
[Config(typeof(RingBufferBenchmarks.Config))]
public class RingBufferOverwriteBenchmarks
{
    private const int Capacity = 1;

    [Params(1_000_000)]
    public int Iterations { get; set; }

    private long _check;

    private int[] _buffer = null!;

    [GlobalSetup]
    public void Setup() => _buffer = new int[Capacity];

    [Benchmark(Baseline = true)]
    public void RingBuffer()
    {
        var ring = new RingBuffer<int>(_buffer);
        var check = 0L;

        for (var i = 0; i < Iterations; i++)
        {
            ring.EnqueueOverwrite(i);
            check += ring.PeekLast();
        }

        _check = check;
    }

    [Benchmark]
    public void SingleSlotBuffer()
    {
        var ring = new SingleSlot<int>();
        var check = 0L;

        for (var i = 0; i < Iterations; i++)
        {
            ring.EnqueueOverwrite(i);
            check += ring.PeekLast();
        }

        _check = check;
    }
}

internal sealed class RingBufferBenchmarks
{
    internal sealed class Config : ManualConfig
    {
        public Config()
        {
            AddLogicalGroupRules(BenchmarkLogicalGroupRule.ByParams);
            AddJob(Job.Default
                .WithWarmupCount(5)
                .WithMinIterationCount(7)
                .WithMaxIterationCount(15));
        }
    }
}
