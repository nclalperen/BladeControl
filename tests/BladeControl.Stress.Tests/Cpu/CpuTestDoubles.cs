using System.Collections.Concurrent;
using BladeControl.Stress.Cpu;

namespace BladeControl.Stress.Tests.Cpu;

internal static class InventedCores
{
    /// <summary>Eight fast cores with two logical processors, sixteen efficient ones with one.</summary>
    internal static IReadOnlyList<CpuCore> Laptop() =>
    [
        .. Enumerable.Range(0, 8).Select(core => new CpuCore(1, 0, 0b11UL << (2 * core))),
        .. Enumerable.Range(16, 16).Select(processor => new CpuCore(0, 0, 1UL << processor))
    ];

    internal static IReadOnlyList<CpuCore> Single(int count) =>
        [.. Enumerable.Range(0, count).Select(processor => new CpuCore(0, 0, 1UL << processor))];
}

/// <summary>Plays Windows. Changes nothing on the threads and writes down what was asked.</summary>
internal sealed class PretendCpuPlatform : ICpuPlatform
{
    private readonly ConcurrentBag<Pause> _made = [];
    private int _pins;

    internal IReadOnlyList<CpuCore>? Cores { get; init; } = InventedCores.Single(2);

    internal bool FullSpeedWorks { get; init; } = true;

    internal bool PriorityWorks { get; init; } = true;

    /// <summary>The thread that Windows refuses a place, counted from 1, or 0 for none.</summary>
    internal int PinThatFails { get; init; }

    internal bool PauseThrows { get; init; }

    /// <summary>Pauses last until the stop and not a moment.</summary>
    internal bool PausesOnlyEndByStop { get; init; }

    /// <summary>What each thread did, by its number.</summary>
    internal ConcurrentQueue<(int Thread, string What)> Steps { get; } = new();

    /// <summary>How many pauses each thread has begun. A thread in a pause is in no block.</summary>
    internal long[] PausesOfEach() => [.. _made.Select(pause => pause.Begun)];

    public IReadOnlyList<CpuCore>? ReadCores() => Cores;

    public bool KeepFullSpeed()
    {
        Note("full speed");
        return FullSpeedWorks;
    }

    public void LowerPriority() => Note("lower priority");

    public bool HasLowestPriority()
    {
        Note("read priority");
        return PriorityWorks;
    }

    public bool Pin(CpuPlace place)
    {
        Note("pin");
        return Interlocked.Increment(ref _pins) != PinThatFails;
    }

    public ICpuPause CreatePause(WaitHandle stop)
    {
        var pause = new Pause(this, stop);
        _made.Add(pause);
        return pause;
    }

    internal void Note(string what) => Steps.Enqueue((Environment.CurrentManagedThreadId, what));

    private sealed class Pause(PretendCpuPlatform platform, WaitHandle stop) : ICpuPause
    {
        private long _begun;

        internal long Begun => Interlocked.Read(ref _begun);

        public void Wait(TimeSpan time)
        {
            if (platform.PauseThrows)
            {
                throw new InvalidOperationException("The pretend pause failed.");
            }

            _ = Interlocked.Increment(ref _begun);
            _ = platform.PausesOnlyEndByStop ? stop.WaitOne() : stop.WaitOne(1);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Work that takes no time worth naming, and goes wrong when a test wants it.</summary>
internal sealed class PretendCpuWork : ICpuWork
{
    private const ulong Right = 7;

    private long _runs;

    internal long WrongFrom { get; init; } = long.MaxValue;

    internal long ThrowsFrom { get; init; } = long.MaxValue;

    internal Action? OnRun { get; init; }

    internal long Runs => Interlocked.Read(ref _runs);

    public ulong Expected => Right;

    public ulong Run()
    {
        long run = Interlocked.Increment(ref _runs);
        OnRun?.Invoke();
        if (run >= ThrowsFrom)
        {
            throw new InvalidOperationException("The pretend work failed.");
        }

        return run >= WrongFrom ? Right + 1 : Right;
    }
}

/// <summary>The real Windows, with at most this many of the machine's cores.</summary>
internal sealed class FewCores(int count) : ICpuPlatform
{
    private readonly WindowsCpuPlatform _windows = new();
    private long _pauses;

    internal long Pauses => Interlocked.Read(ref _pauses);

    public IReadOnlyList<CpuCore>? ReadCores() =>
        _windows.ReadCores() is { } cores ? [.. cores.Take(count)] : null;

    public bool KeepFullSpeed() => _windows.KeepFullSpeed();

    public void LowerPriority() => _windows.LowerPriority();

    public bool HasLowestPriority() => _windows.HasLowestPriority();

    public bool Pin(CpuPlace place) => _windows.Pin(place);

    public ICpuPause CreatePause(WaitHandle stop) => new Pause(this, _windows.CreatePause(stop));

    private sealed class Pause(FewCores platform, ICpuPause inner) : ICpuPause
    {
        public void Wait(TimeSpan time)
        {
            _ = Interlocked.Increment(ref platform._pauses);
            inner.Wait(time);
        }

        public void Dispose() => inner.Dispose();
    }
}

/// <summary>The real work, with a look at it from inside the working thread before each block.</summary>
internal sealed class WatchedCpuWork(Action look) : ICpuWork
{
    private readonly CpuWork _work = CpuWork.ForThisProcessor();

    public ulong Expected => _work.Expected;

    public ulong Run()
    {
        look();
        return _work.Run();
    }
}
