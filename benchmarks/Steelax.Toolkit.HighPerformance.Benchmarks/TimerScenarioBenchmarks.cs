using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using Steelax.Toolkit.HighPerformance.Threading;

namespace Steelax.Toolkit.HighPerformance.Benchmarks;

/// <summary>
///     Интеграционные сценарии таймеров: пакетное срабатывание 200 таймеров, джиттер под голоданием
///     ThreadPool и конкурентное перепланирование. Каждый сценарий выполняется один раз (один прогон).
/// </summary>
[MemoryDiagnoser]
[ThreadingDiagnoser]
[Config(typeof(Config))]
public class TimerScenarioBenchmarks
{
    private readonly TimeProvider _system = TimeProvider.System;
    private readonly DedicatedTimerProvider _dedicated = DedicatedTimerProvider.Shared;

    // ----- 1. Пакетное срабатывание (Throughput + Allocations на тиках) -----

    [Benchmark]
    public void SystemTimer_FireThroughput() => FireThroughput(_system);

    [Benchmark]
    public void DedicatedTimer_FireThroughput() => FireThroughput(_dedicated);

    private void FireThroughput(TimeProvider provider)
    {
        const int timerCount = 200;
        const int ticksPerTimer = 50;
        const int totalFires = timerCount * ticksPerTimer;

        long allocBefore = GC.GetTotalAllocatedBytes();
        long workItemsBefore = ThreadPool.CompletedWorkItemCount;

        var state = new BenchmarkState();
        var start = Stopwatch.GetTimestamp();

        var pool = new ITimer[timerCount];
        for (int i = 0; i < timerCount; i++)
        {
            pool[i] = provider.CreateTimer(
                static s => Interlocked.Increment(ref ((BenchmarkState)s!).Fired),
                state,
                TimeSpan.FromMilliseconds(15),
                TimeSpan.FromMilliseconds(15));
        }

        bool firedAll = SpinWait.SpinUntil(
            () => Volatile.Read(ref state.Fired) >= totalFires,
            TimeSpan.FromSeconds(15));
        var elapsed = Stopwatch.GetElapsedTime(start);

        foreach (var timer in pool)
            timer.Dispose();

        long allocAfter = GC.GetTotalAllocatedBytes();
        long workItemsAfter = ThreadPool.CompletedWorkItemCount;

        Trace.WriteLine(
            $"firedAll={firedAll} elapsedMs={elapsed.TotalMilliseconds:F1} " +
            $"allocBytes={allocAfter - allocBefore} threadPoolWorkItems={workItemsAfter - workItemsBefore}");
    }

    // ----- 2. Джиттер под голоданием ThreadPool (Latency / Jitter) -----

    [Benchmark]
    public void SystemTimer_JitterUnderStarvation() => JitterUnderStarvation(_system);

    [Benchmark]
    public void DedicatedTimer_JitterUnderStarvation() => JitterUnderStarvation(_dedicated);

    private void JitterUnderStarvation(TimeProvider provider)
    {
        const int ticks = 50;
        const int periodMs = 5;

        var fired = new long[ticks];
        int index = 0;

        using var cts = new CancellationTokenSource();
        var starvers = Enumerable.Range(0, Environment.ProcessorCount * 4)
            .Select(_ => Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                    Thread.Sleep(20);
            }))
            .ToArray();

        var timer = provider.CreateTimer(
            _ =>
            {
                int i = Interlocked.Increment(ref index) - 1;
                if (i < ticks)
                    fired[i] = Stopwatch.GetTimestamp();
            },
            null,
            TimeSpan.FromMilliseconds(periodMs),
            TimeSpan.FromMilliseconds(periodMs));

        long t0 = Stopwatch.GetTimestamp();
        bool done = SpinWait.SpinUntil(
            () => Volatile.Read(ref index) >= ticks,
            TimeSpan.FromSeconds(15));

        timer.Dispose();
        cts.Cancel();
        Task.WaitAll(starvers);

        if (!done)
        {
            Trace.WriteLine("timed out waiting for ticks");
            return;
        }

        long periodTicks = Stopwatch.Frequency / (1000 / periodMs);
        var deltas = new double[ticks];
        for (int i = 0; i < ticks; i++)
        {
            long expected = t0 + (i + 1) * periodTicks;
            deltas[i] = (fired[i] - expected) * 1000.0 / Stopwatch.Frequency;
        }

        Array.Sort(deltas);
        double mean = deltas.Average();
        double p95 = deltas[(int)(ticks * 0.95)];
        double p99 = deltas[(int)(ticks * 0.99)];
        double max = deltas[^1];

        Trace.WriteLine(
            $"meanMs={mean:F2} p95Ms={p95:F2} p99Ms={p99:F2} maxMs={max:F2}");
    }

    // ----- 3. Конкурентный Change с нескольких потоков -----

    [Benchmark]
    public void SystemTimer_ConcurrentChange() => ConcurrentChange(_system);

    [Benchmark]
    public void DedicatedTimer_ConcurrentChange() => ConcurrentChange(_dedicated);

    private void ConcurrentChange(TimeProvider provider)
    {
        const int timerCount = 200;
        const int changesPerThread = 10_000;
        const int threads = 8;

        var pool = new ITimer[timerCount];
        for (int i = 0; i < timerCount; i++)
        {
            pool[i] = provider.CreateTimer(static _ => { }, null, TimeSpan.FromMilliseconds(10_000), Timeout.InfiniteTimeSpan);
        }

        var start = Stopwatch.GetTimestamp();

        var workers = Enumerable.Range(0, threads)
            .Select(worker => Task.Run(() =>
            {
                var rng = new Random(worker);
                for (int i = 0; i < changesPerThread; i++)
                {
                    var timer = pool[rng.Next(pool.Length)];
                    timer.Change(
                        TimeSpan.FromMilliseconds(i % 2 == 0 ? 1 : 50),
                        Timeout.InfiniteTimeSpan);
                }
            }))
            .ToArray();

        Task.WaitAll(workers);

        var elapsed = Stopwatch.GetElapsedTime(start);

        foreach (var timer in pool)
            timer.Dispose();

        Trace.WriteLine(
            $"elapsedMs={elapsed.TotalMilliseconds:F1} " +
            $"changesPerSec={(long)(threads * changesPerThread / elapsed.TotalSeconds)}");
    }

    private sealed class BenchmarkState
    {
        public int Fired;
    }

    private sealed class Config : ManualConfig
    {
        public Config()
        {
            AddLogicalGroupRules(BenchmarkLogicalGroupRule.ByParams);
            AddJob(Job.Default
                .WithWarmupCount(1)
                .WithMinIterationCount(1)
                .WithMaxIterationCount(2));
        }
    }
}
