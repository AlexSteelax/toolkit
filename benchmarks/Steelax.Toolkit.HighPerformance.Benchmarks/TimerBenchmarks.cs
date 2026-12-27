using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using Steelax.Toolkit.HighPerformance.Threading;

namespace Steelax.Toolkit.HighPerformance.Benchmarks;

/// <summary>
///     Стоимость операций жизненного цикла таймера: стандартный <see cref="TimeProvider.System"/>
///     против <see cref="DedicatedTimerProvider"/> (выделенный планировщик на фоновом потоке).
///     <c>Change</c> измеряет отложения (новый дедлайн позже прежнего) — быстрый путь без блокировок.
/// </summary>
[MemoryDiagnoser]
[ThreadingDiagnoser]
[Config(typeof(Config))]
public class TimerBenchmarks
{
    public const int ChangeCount = 100_000;
    public const int CreateCount = 10_000;

    private readonly TimeProvider _system = TimeProvider.System;
    private readonly DedicatedTimerProvider _dedicated = DedicatedTimerProvider.Shared;

    private ITimer[] _systemPool = [];
    private ITimer[] _dedicatedPool = [];

    [GlobalSetup]
    public void Setup()
    {
        _systemPool = CreatePool(_system);
        _dedicatedPool = CreatePool(_dedicated);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var timer in _systemPool)
            timer.Dispose();

        foreach (var timer in _dedicatedPool)
            timer.Dispose();
    }

    private static ITimer[] CreatePool(TimeProvider provider)
    {
        var pool = new ITimer[200];

        for (int i = 0; i < pool.Length; i++)
        {
            pool[i] = provider.CreateTimer(
                static _ => { },
                null,
                TimeSpan.FromMilliseconds(10_000),
                Timeout.InfiniteTimeSpan);
        }

        return pool;
    }

    [Benchmark]
    public void SystemTimer_Change()
    {
        var pool = _systemPool;

        for (int i = 0; i < ChangeCount; i++)
        {
            pool[i % pool.Length].Change(
                TimeSpan.FromMilliseconds(10_000 + i),
                Timeout.InfiniteTimeSpan);
        }
    }

    [Benchmark]
    public void DedicatedTimer_Change()
    {
        var pool = _dedicatedPool;

        for (int i = 0; i < ChangeCount; i++)
        {
            pool[i % pool.Length].Change(
                TimeSpan.FromMilliseconds(10_000 + i),
                Timeout.InfiniteTimeSpan);
        }
    }

    [Benchmark]
    public void SystemTimer_CreateDispose()
    {
        for (int i = 0; i < CreateCount; i++)
        {
            var timer = _system.CreateTimer(static _ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Dispose();
        }
    }

    [Benchmark]
    public void DedicatedTimer_CreateDispose()
    {
        for (int i = 0; i < CreateCount; i++)
        {
            var timer = _dedicated.CreateTimer(static _ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Dispose();
        }
    }

    private sealed class Config : ManualConfig
    {
        public Config()
        {
            AddLogicalGroupRules(BenchmarkLogicalGroupRule.ByParams);
            AddJob(Job.Default
                .WithWarmupCount(5)
                .WithMinIterationCount(10)
                .WithMaxIterationCount(50));
        }
    }
}
